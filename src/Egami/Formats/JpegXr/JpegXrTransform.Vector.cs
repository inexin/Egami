using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Egami.Formats.JpegXr;

/// <content>
/// The same lifting steps on <see cref="Vector128{T}"/>: the core transform of four blocks at once, a lane to each block, and
/// the four parallel lines of a first level overlap filter. The results are those of the scalar steps.
/// </content>
internal static partial class JpegXrTransform
{
    /// <summary>Gets whether blocks are transformed four at a time.</summary>
    private static bool Vectorized => Vector128.IsHardwareAccelerated && (Sse2.IsSupported || AdvSimd.Arm64.IsSupported);

    /// <summary>The inverse transform of four 4x4 blocks of 16 coefficients, which start at the given offsets.</summary>
    public static void FirstStages(int[] buffer, int at0, int at1, int at2, int at3)
    {
        if (!Vectorized)
        {
            FirstStage(buffer, at0);
            FirstStage(buffer, at1);
            FirstStage(buffer, at2);
            FirstStage(buffer, at3);
            return;
        }

        // Turns the blocks on their side: p[k] holds coefficient k of each.
        Unsafe.SkipInit(out Block block);
        Span<Vector128<int>> p = block;
        ref int first = ref buffer.AsSpan(at0, 16)[0];
        ref int second = ref buffer.AsSpan(at1, 16)[0];
        ref int third = ref buffer.AsSpan(at2, 16)[0];
        ref int fourth = ref buffer.AsSpan(at3, 16)[0];
        for (int k = 0; k < 16; k += 4)
        {
            p[k] = Vector128.LoadUnsafe(ref first, (nuint)k);
            p[k + 1] = Vector128.LoadUnsafe(ref second, (nuint)k);
            p[k + 2] = Vector128.LoadUnsafe(ref third, (nuint)k);
            p[k + 3] = Vector128.LoadUnsafe(ref fourth, (nuint)k);
            Transpose(ref p[k], ref p[k + 1], ref p[k + 2], ref p[k + 3]);
        }

        ButterflyUp(ref p[0], ref p[1], ref p[2], ref p[3]);
        InverseOdd(ref p[5], ref p[4], ref p[7], ref p[6]);
        InverseOdd(ref p[10], ref p[8], ref p[11], ref p[9]);
        InverseOddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        Butterfly(ref p[0], ref p[4], ref p[8], ref p[12]);
        Butterfly(ref p[1], ref p[5], ref p[9], ref p[13]);
        Butterfly(ref p[2], ref p[6], ref p[10], ref p[14]);
        Butterfly(ref p[3], ref p[7], ref p[11], ref p[15]);

        for (int k = 0; k < 16; k += 4)
        {
            Transpose(ref p[k], ref p[k + 1], ref p[k + 2], ref p[k + 3]);
            p[k].StoreUnsafe(ref first, (nuint)k);
            p[k + 1].StoreUnsafe(ref second, (nuint)k);
            p[k + 2].StoreUnsafe(ref third, (nuint)k);
            p[k + 3].StoreUnsafe(ref fourth, (nuint)k);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        Vector128<long> ab = Low(a, b).AsInt64();
        Vector128<long> cd = Low(c, d).AsInt64();
        Vector128<long> upperAb = High(a, b).AsInt64();
        Vector128<long> upperCd = High(c, d).AsInt64();
        a = Low(ab, cd).AsInt32();
        b = High(ab, cd).AsInt32();
        c = Low(upperAb, upperCd).AsInt32();
        d = High(upperAb, upperCd).AsInt32();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<T> Low<T>(Vector128<T> x, Vector128<T> y)
            where T : struct
        {
            if (Sse2.IsSupported)
            {
                return typeof(T) == typeof(int) ? Sse2.UnpackLow(x.AsInt32(), y.AsInt32()).As<int, T>() : Sse2.UnpackLow(x.AsInt64(), y.AsInt64()).As<long, T>();
            }

            return typeof(T) == typeof(int) ? AdvSimd.Arm64.ZipLow(x.AsInt32(), y.AsInt32()).As<int, T>() : AdvSimd.Arm64.ZipLow(x.AsInt64(), y.AsInt64()).As<long, T>();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<T> High<T>(Vector128<T> x, Vector128<T> y)
            where T : struct
        {
            if (Sse2.IsSupported)
            {
                return typeof(T) == typeof(int) ? Sse2.UnpackHigh(x.AsInt32(), y.AsInt32()).As<int, T>() : Sse2.UnpackHigh(x.AsInt64(), y.AsInt64()).As<long, T>();
            }

            return typeof(T) == typeof(int) ? AdvSimd.Arm64.ZipHigh(x.AsInt32(), y.AsInt32()).As<int, T>() : AdvSimd.Arm64.ZipHigh(x.AsInt64(), y.AsInt64()).As<long, T>();
        }
    }

    // The first level overlap filter's four lines side by side: the steps along a line run on whole vectors, the rotations,
    // which cross the lines, on their lanes.
    private static void Post4x4Vectorized(ref int a, ref int b, ref int c, ref int d)
    {
        Vector128<int> va = Vector128.LoadUnsafe(ref a);
        Vector128<int> vb = Vector128.LoadUnsafe(ref b);
        Vector128<int> vc = Vector128.LoadUnsafe(ref c);
        Vector128<int> vd = Vector128.LoadUnsafe(ref d);
        Butterfly(ref va, ref vb, ref vc, ref vd);
        vb.StoreUnsafe(ref b);
        vc.StoreUnsafe(ref c);
        vd.StoreUnsafe(ref d);

        InverseOddOddPost(ref d, ref Unsafe.Add(ref d, 1), ref Unsafe.Add(ref d, 2), ref Unsafe.Add(ref d, 3));
        Rotate1(ref Unsafe.Add(ref c, 2), ref Unsafe.Add(ref c, 3));
        Rotate1(ref c, ref Unsafe.Add(ref c, 1));
        Rotate1(ref Unsafe.Add(ref b, 1), ref Unsafe.Add(ref b, 3));
        Rotate1(ref b, ref Unsafe.Add(ref b, 2));

        vb = Vector128.LoadUnsafe(ref b);
        vc = Vector128.LoadUnsafe(ref c);
        vd = Vector128.LoadUnsafe(ref d);
        HadamardScale(ref va, ref vd);
        Hadamard(ref va, ref vb, ref vc, ref vd);
        va.StoreUnsafe(ref a);
        vb.StoreUnsafe(ref b);
        vc.StoreUnsafe(ref c);
        vd.StoreUnsafe(ref d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Butterfly(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        Vector128<int> held = c;
        a += d;
        b -= held;
        Vector128<int> t = (a - b) >> 1;
        c = t - d;
        d = t - held;
        a -= d;
        b += c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ButterflyUp(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        Vector128<int> held = c;
        a += d;
        b -= held;
        Vector128<int> t = (a - b + Vector128<int>.One) >> 1;
        c = t - d;
        d = t - held;
        a -= d;
        b += c;
    }

    // a * 3, which has no vector multiply to spare it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Three(Vector128<int> a) => a + a + a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rotate2(ref Vector128<int> a, ref Vector128<int> b)
    {
        Vector128<int> four = Vector128.Create(4);
        a -= (Three(b) + four) >> 3;
        b += (Three(a) + four) >> 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InverseOdd(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        Vector128<int> one = Vector128<int>.One;
        b += d;
        a -= c;
        d -= b >> 1;
        c += (a + one) >> 1;
        Rotate2(ref a, ref b);
        Rotate2(ref c, ref d);
        c -= (b + one) >> 1;
        d = ((a + one) >> 1) - d;
        b += c;
        a -= d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InverseOddOdd(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        d += a;
        c -= b;
        Vector128<int> t1 = d >> 1;
        a -= t1;
        Vector128<int> t2 = c >> 1;
        b += t2;
        a -= (Three(b) + Vector128.Create(3)) >> 3;
        b += (Three(a) + Vector128.Create(3)) >> 2;
        a -= (Three(b) + Vector128.Create(4)) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        b = -b;
        c = -c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void HadamardScale(ref Vector128<int> a, ref Vector128<int> d)
    {
        a += d;
        d = (a >> 1) - d;
        a += Three(d) >> 3;
        d += Three(a) >> 4;
        d += a >> 7;
        d -= a >> 10;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Hadamard(ref Vector128<int> a, ref Vector128<int> b, ref Vector128<int> c, ref Vector128<int> d)
    {
        b -= c;
        a += (Three(d) + Vector128.Create(4)) >> 3;
        d -= b >> 1;
        c = ((a - b) >> 1) - c;
        Vector128<int> third = c;
        c = d;
        d = third;
        a -= third;
        b += c;
    }

    [InlineArray(16)]
    private struct Block
    {
        private Vector128<int> _first;
    }
}
