using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Heic.Hevc;

/// <summary>The bS of a row of luma edge segments at once (H.265 8.7.2.4), eight segments at a time with AVX2.</summary>
internal static partial class HevcLoopFilter
{
    /// <summary>The segments of one call: <see cref="DeblockPairs{T}"/> goes through a row in strips of this many.</summary>
    private const int Strip = 64;

    /// <summary>
    /// Sets <paramref name="strengths"/>[i], for i below <paramref name="count"/>, to the bS of the segment at the left or top of
    /// 4x4 block <paramref name="first"/> + i * step, 0 where it has no edge: the blocks along a row, every second one for
    /// vertical edges, whose p blocks are the ones to their left, and every one for horizontal edges, whose p blocks are the ones
    /// above. <paramref name="wide"/> takes the AVX2 form for each eight.
    /// </summary>
    internal static void Strengths(HevcPicture picture, bool vertical, int first, int count, Span<byte> strengths, bool wide)
    {
        int step = vertical ? 2 : 1, offset = vertical ? 1 : picture.Width4;
        int i = 0;
        if (wide)
        {
            for (; i + 8 <= count; i += 8)
            {
                Unsafe.WriteUnaligned(ref strengths[i], EightStrengths(picture, vertical, first + (i * step), offset));
            }
        }

        byte edge = vertical ? HevcPicture.EdgeLeft : HevcPicture.EdgeTop;
        byte transform = vertical ? HevcPicture.TransformLeft : HevcPicture.TransformTop;
        for (; i < count; i++)
        {
            int q = first + (i * step);
            byte flags = picture.Flags[q];
            strengths[i] = (flags & edge) == 0 ? (byte)0 : (byte)BoundaryStrength(picture, q - offset, q, (flags & transform) != 0);
        }
    }

    /// <summary><see cref="BoundaryStrength"/> of eight segments, a byte each, 0 for those without an edge.</summary>
    private static ulong EightStrengths(HevcPicture picture, bool vertical, int q, int offset)
    {
        Load(ref MemoryMarshal.GetArrayDataReference(picture.Flags), q, offset, vertical, out Vector256<int> flagsP, out Vector256<int> flagsQ);
        Vector256<int> zero = Vector256<int>.Zero;
        Vector256<int> noEdge = Avx2.CompareEqual(flagsQ & Vector256.Create((int)(vertical ? HevcPicture.EdgeLeft : HevcPicture.EdgeTop)), zero);
        if (Avx2.MoveMask(noEdge.AsByte()) == -1)
        {
            return 0;
        }

        Load(ref MemoryMarshal.GetArrayDataReference(picture.PredFlags), q, offset, vertical, out Vector256<int> predP, out Vector256<int> predQ);
        Vector256<int> intra = Avx2.CompareEqual(predP, zero) | Avx2.CompareEqual(predQ, zero);

        // 1 at a transform block edge with luma coefficients on a side.
        Vector256<int> notTransform = Avx2.CompareEqual(flagsQ & Vector256.Create((int)(vertical ? HevcPicture.TransformLeft : HevcPicture.TransformTop)), zero);
        Vector256<int> notCoded = Avx2.CompareEqual((flagsP | flagsQ) & Vector256.Create((int)HevcPicture.Coded), zero);
        Vector256<int> one = ~(notTransform | notCoded);
        if (Avx2.MoveMask((noEdge | intra | one).AsByte()) != -1)
        {
            one |= MotionDiffers(picture, vertical, q, offset, predP, predQ);
        }

        Vector256<int> strength = Vector256.AndNot(Vector256.ConditionalSelect(intra, Vector256.Create(2), one >>> 31), noEdge);
        Vector128<short> words = Sse2.PackSignedSaturate(strength.GetLower(), strength.GetUpper());
        return Sse2.PackUnsignedSaturate(words, words).AsUInt64().ToScalar();
    }

    /// <summary>All ones where two inter sides predict from other pictures or with vectors a sample or more apart.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> MotionDiffers(HevcPicture picture, bool vertical, int q, int offset, Vector256<int> predP, Vector256<int> predQ)
    {
        Load(ref MemoryMarshal.GetArrayDataReference(picture.RefId[0]), q, offset, vertical, out Vector256<int> p0, out Vector256<int> q0);
        Load(ref MemoryMarshal.GetArrayDataReference(picture.RefId[1]), q, offset, vertical, out Vector256<int> p1, out Vector256<int> q1);
        Load(ref MemoryMarshal.GetArrayDataReference(picture.Mv[0]), q, offset, vertical, out Vector256<int> mvP0, out Vector256<int> mvQ0);
        Load(ref MemoryMarshal.GetArrayDataReference(picture.Mv[1]), q, offset, vertical, out Vector256<int> mvP1, out Vector256<int> mvQ1);
        Vector256<int> one = Vector256.Create(1);
        Vector256<int> countP = (predP & one) + (predP >>> 1), countQ = (predQ & one) + (predQ >>> 1);

        // One vector a side: the picture and vector of the list each side uses.
        Vector256<int> firstP = Avx2.CompareEqual(predP, one), firstQ = Avx2.CompareEqual(predQ, one);
        Vector256<int> single = ~Avx2.CompareEqual(Vector256.ConditionalSelect(firstP, p0, p1), Vector256.ConditionalSelect(firstQ, q0, q1))
            | Far(Vector256.ConditionalSelect(firstP, mvP0, mvP1), Vector256.ConditionalSelect(firstQ, mvQ0, mvQ1));

        // Two vectors a side: straight pairs list 0 with list 0, crossed with list 1.
        Vector256<int> straightIds = Avx2.CompareEqual(p0, q0) & Avx2.CompareEqual(p1, q1);
        Vector256<int> crossedIds = Avx2.CompareEqual(p0, q1) & Avx2.CompareEqual(p1, q0);
        Vector256<int> straight = Far(mvP0, mvQ0) | Far(mvP1, mvQ1), crossed = Far(mvP0, mvQ1) | Far(mvP1, mvQ0);
        Vector256<int> both = Vector256.ConditionalSelect(Avx2.CompareEqual(p0, p1), straight & crossed,
            Vector256.ConditionalSelect(Avx2.CompareEqual(p0, q0), straight, crossed));
        Vector256<int> pair = ~(straightIds | crossedIds) | both;

        return ~Avx2.CompareEqual(countP, countQ) | Vector256.ConditionalSelect(Avx2.CompareEqual(countP, one), single, pair);
    }

    /// <summary><see cref="Far(int, int)"/> of eight pairs of packed vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Far(Vector256<int> a, Vector256<int> b)
    {
        Vector256<short> x = a.AsInt16(), y = b.AsInt16();
        Vector256<short> apart = Avx2.SubtractSaturate(Avx2.Max(x, y), Avx2.Min(x, y));
        return ~Avx2.CompareEqual(Avx2.CompareGreaterThan(apart, Vector256.Create((short)3)).AsInt32(), Vector256<int>.Zero);
    }

    /// <summary>
    /// The values of eight segments' p and q blocks: for vertical edges the sixteen from <paramref name="q"/> - 1 on, p and q in
    /// turn, else the eight from <paramref name="q"/> - <paramref name="offset"/> and from <paramref name="q"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Load(ref byte values, int q, int offset, bool vertical, out Vector256<int> p, out Vector256<int> v)
    {
        if (vertical)
        {
            Vector128<ushort> turns = Vector128.LoadUnsafe(ref values, (nuint)(q - 1)).AsUInt16();
            p = Avx2.ConvertToVector256Int32(turns & Vector128.Create((ushort)0xFF));
            v = Avx2.ConvertToVector256Int32(turns >>> 8);
        }
        else
        {
            p = Avx2.ConvertToVector256Int32(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref values, q - offset))).AsByte());
            v = Avx2.ConvertToVector256Int32(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref values, q))).AsByte());
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Load(ref int values, int q, int offset, bool vertical, out Vector256<int> p, out Vector256<int> v)
    {
        if (vertical)
        {
            Vector256<float> a = Vector256.LoadUnsafe(ref values, (nuint)(q - 1)).AsSingle(), b = Vector256.LoadUnsafe(ref values, (nuint)(q + 7)).AsSingle();
            p = Avx2.Permute4x64(Avx.Shuffle(a, b, 0x88).AsInt64(), 0xD8).AsInt32();
            v = Avx2.Permute4x64(Avx.Shuffle(a, b, 0xDD).AsInt64(), 0xD8).AsInt32();
        }
        else
        {
            p = Vector256.LoadUnsafe(ref values, (nuint)(q - offset));
            v = Vector256.LoadUnsafe(ref values, (nuint)q);
        }
    }
}
