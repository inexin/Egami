using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Simd;

namespace Egami.Formats.Webp;

/// <summary>
/// The pixel work of VP8 (RFC 6386): intra prediction (sections 12.2 and 12.3), the inverse transforms (14.3 and 14.4) and the
/// loop filters (15). Blocks are addressed in a work buffer with <see cref="Stride"/> bytes a row, so the row above and the column
/// to the left of a block are its neighbours in memory.
/// </summary>
internal static class Vp8Dsp
{
    /// <summary>The row length of the reconstruction work buffers.</summary>
    internal const int Stride = 32;

    // --- Inverse transforms ------------------------------------------------------------------------------------------------

    /// <summary>The inverse Walsh-Hadamard transform: the 16 coefficients of the Y2 block become the DC of each luma block.</summary>
    internal static void InverseWalshHadamard(ReadOnlySpan<short> input, Span<short> coefficients)
    {
        Span<int> tmp = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a0 = input[i] + input[12 + i];
            int a1 = input[4 + i] + input[8 + i];
            int a2 = input[4 + i] - input[8 + i];
            int a3 = input[i] - input[12 + i];
            tmp[i] = a0 + a1;
            tmp[8 + i] = a0 - a1;
            tmp[4 + i] = a3 + a2;
            tmp[12 + i] = a3 - a2;
        }

        for (int i = 0; i < 4; i++)
        {
            int dc = tmp[i * 4] + 3;
            int a0 = dc + tmp[(i * 4) + 3];
            int a1 = tmp[(i * 4) + 1] + tmp[(i * 4) + 2];
            int a2 = tmp[(i * 4) + 1] - tmp[(i * 4) + 2];
            int a3 = dc - tmp[(i * 4) + 3];
            coefficients[(i * 64) + 0] = (short)((a0 + a1) >> 3);
            coefficients[(i * 64) + 16] = (short)((a3 + a2) >> 3);
            coefficients[(i * 64) + 32] = (short)((a0 - a1) >> 3);
            coefficients[(i * 64) + 48] = (short)((a3 - a2) >> 3);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul1(int a) => ((a * 20091) >> 16) + a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul2(int a) => (a * 35468) >> 16;

    /// <summary>Adds the inverse DCT of a block's 16 coefficients to the 4 × 4 pixels at <paramref name="at"/>.</summary>
    internal static void InverseTransformAdd(ReadOnlySpan<short> input, Span<byte> buffer, int at, int stride = Stride)
    {
        if (Vp8TransformSimd.IsSupported)
        {
            Vp8TransformSimd.InverseTransformAdd(input, buffer, at, stride);
            return;
        }

        InverseTransformAddScalar(input, buffer, at, stride);
    }

    /// <summary>The scalar path of <see cref="InverseTransformAdd"/>; the SIMD kernel must match it exactly.</summary>
    internal static void InverseTransformAddScalar(ReadOnlySpan<short> input, Span<byte> buffer, int at, int stride = Stride)
    {
        Span<int> tmp = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a = input[i] + input[8 + i];
            int b = input[i] - input[8 + i];
            int c = Mul2(input[4 + i]) - Mul1(input[12 + i]);
            int d = Mul1(input[4 + i]) + Mul2(input[12 + i]);
            tmp[(i * 4) + 0] = a + d;
            tmp[(i * 4) + 1] = b + c;
            tmp[(i * 4) + 2] = b - c;
            tmp[(i * 4) + 3] = a - d;
        }

        for (int i = 0; i < 4; i++)
        {
            int dc = tmp[i] + 4;
            int a = dc + tmp[8 + i];
            int b = dc - tmp[8 + i];
            int c = Mul2(tmp[4 + i]) - Mul1(tmp[12 + i]);
            int d = Mul1(tmp[4 + i]) + Mul2(tmp[12 + i]);
            int row = at + (i * stride);
            buffer[row] = Clip8(buffer[row] + ((a + d) >> 3));
            buffer[row + 1] = Clip8(buffer[row + 1] + ((b + c) >> 3));
            buffer[row + 2] = Clip8(buffer[row + 2] + ((b - c) >> 3));
            buffer[row + 3] = Clip8(buffer[row + 3] + ((a - d) >> 3));
        }
    }

    /// <summary>Adds the inverse DCT of a block whose only non-zero coefficient is its DC.</summary>
    internal static void InverseTransformDcAdd(short dc, Span<byte> buffer, int at, int stride = Stride)
    {
        int add = (dc + 4) >> 3;
        if (Simd128.IsSupported)
        {
            // Saturating byte adds clamp to 0 to 255 exactly as Clip8 does.
            _ = buffer.Slice(at + (3 * stride), 4);
            ref byte p = ref Unsafe.Add(ref MemoryMarshal.GetReference(buffer), at);
            Vector128<byte> rows = Vector128.Create(
                Unsafe.ReadUnaligned<uint>(ref p), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref p, stride)),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref p, 2 * stride)), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref p, 3 * stride))).AsByte();
            Vector128<byte> amount = Vector128.Create((byte)Math.Min(Math.Abs(add), 255));
            rows = add >= 0 ? Simd128.AddSaturate(rows, amount) : Simd128.SubtractSaturate(rows, amount);
            Vector128<uint> words = rows.AsUInt32();
            Unsafe.WriteUnaligned(ref p, words.ToScalar());
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, stride), words.GetElement(1));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, 2 * stride), words.GetElement(2));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, 3 * stride), words.GetElement(3));
            return;
        }

        for (int y = 0; y < 4; y++)
        {
            int row = at + (y * stride);
            for (int x = 0; x < 4; x++)
            {
                buffer[row + x] = Clip8(buffer[row + x] + add);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte Clip8(int v) => (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    // --- Intra prediction ---------------------------------------------------------------------------------------------------

    /// <summary>The 16 × 16 and 8 × 8 prediction modes, numbered as RFC 6386 numbers them, with DC split by which edges exist.</summary>
    internal enum BlockMode
    {
        Dc,
        Vertical,
        Horizontal,
        TrueMotion,
        DcNoTop,
        DcNoLeft,
        DcNoTopLeft,
    }

    /// <summary>
    /// Predicts a square block of <paramref name="size"/> pixels (16 or 8) at <paramref name="at"/>: whole rows a store at a
    /// time, the row above loaded once, true motion in 16-bit lanes with the clamp of an unsigned saturating pack.
    /// </summary>
    internal static void PredictBlock(BlockMode mode, Span<byte> b, int at, int size)
    {
        // The corner above-left through the last row: every byte the modes read or write.
        _ = b.Slice(at - Stride - 1, (size * Stride) + size + 1);
        ref byte p = ref Unsafe.Add(ref MemoryMarshal.GetReference(b), at);
        ref byte top = ref Unsafe.Subtract(ref p, Stride);
        switch (mode)
        {
            case BlockMode.Vertical:
                if (size == 16)
                {
                    Vector128<byte> row = Vector128.LoadUnsafe(ref top);
                    for (int y = 0; y < 16; y++)
                    {
                        row.StoreUnsafe(ref Unsafe.Add(ref p, y * Stride));
                    }
                }
                else
                {
                    ulong row = Unsafe.ReadUnaligned<ulong>(ref top);
                    for (int y = 0; y < 8; y++)
                    {
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, y * Stride), row);
                    }
                }

                break;
            case BlockMode.Horizontal:
                for (int y = 0; y < size; y++)
                {
                    ref byte row = ref Unsafe.Add(ref p, y * Stride);
                    Fill(ref row, Unsafe.Subtract(ref row, 1), size);
                }

                break;
            case BlockMode.TrueMotion:
                TrueMotion(b, at, size);
                break;
            default:
                int shift = size == 16 ? 4 : 3;
                int sum = 0;
                bool hasTop = mode is BlockMode.Dc or BlockMode.DcNoLeft;
                bool hasLeft = mode is BlockMode.Dc or BlockMode.DcNoTop;
                if (hasTop && Simd128.IsSupported)
                {
                    // psadbw against zero sums each 8 bytes into its 64-bit half. An 8-byte row needs its upper half zeroed, so
                    // CreateScalar, not CreateScalarUnsafe: on Arm64 the unsafe form leaves whatever the register held there.
                    Vector128<byte> row = size == 16 ? Vector128.LoadUnsafe(ref top) : Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref top)).AsByte();
                    Vector128<ulong> sums = Simd128.SumAbsoluteDifferences(row, Vector128<byte>.Zero).AsUInt64();
                    sum = (int)(sums.ToScalar() + sums.GetElement(1));
                }
                else if (hasTop)
                {
                    for (int x = 0; x < size; x++)
                    {
                        sum += Unsafe.Add(ref top, x);
                    }
                }

                if (hasLeft)
                {
                    for (int y = 0; y < size; y++)
                    {
                        sum += Unsafe.Add(ref p, (y * Stride) - 1);
                    }
                }

                byte dc = (byte)(hasTop && hasLeft ? (sum + size) >> (shift + 1) : hasTop || hasLeft ? (sum + (size >> 1)) >> shift : 0x80);
                for (int y = 0; y < size; y++)
                {
                    Fill(ref Unsafe.Add(ref p, y * Stride), dc, size);
                }

                break;
        }
    }

    /// <summary>Sets the 16, 8 or 4 bytes at <paramref name="at"/> to <paramref name="value"/> with one store.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Fill(ref byte at, byte value, int size)
    {
        if (size == 16)
        {
            Vector128.Create(value).StoreUnsafe(ref at);
        }
        else if (size == 8)
        {
            Unsafe.WriteUnaligned(ref at, value * 0x0101010101010101UL);
        }
        else
        {
            Unsafe.WriteUnaligned(ref at, value * 0x01010101U);
        }
    }

    /// <summary>True motion (RFC 6386 section 12.2): each pixel is its column's top plus its row's left minus the corner, clamped.</summary>
    private static void TrueMotion(Span<byte> b, int at, int size)
    {
        _ = b.Slice(at - Stride - 1, (size * Stride) + size + 1);
        ref byte p = ref Unsafe.Add(ref MemoryMarshal.GetReference(b), at);
        ref byte top = ref Unsafe.Subtract(ref p, Stride);
        int corner = Unsafe.Subtract(ref top, 1);
        if (Simd128.IsSupported && size >= 8)
        {
            // The top row in 16-bit lanes; each row adds its left minus the corner and packs back with unsigned saturation,
            // which clamps to 0 to 255 as Clip8 does (the sums stay within 16 bits).
            Vector128<short> lo = Simd128.ZipLow(Vector128.LoadUnsafe(ref top), Vector128<byte>.Zero).AsInt16();
            Vector128<short> hi = Simd128.ZipHigh(Vector128.LoadUnsafe(ref top), Vector128<byte>.Zero).AsInt16();
            for (int y = 0; y < size; y++)
            {
                ref byte row = ref Unsafe.Add(ref p, y * Stride);
                Vector128<short> left = Vector128.Create((short)(Unsafe.Subtract(ref row, 1) - corner));
                Vector128<byte> o = Simd128.PackUnsignedSaturate(lo + left, hi + left);
                if (size == 16)
                {
                    o.StoreUnsafe(ref row);
                }
                else
                {
                    Unsafe.WriteUnaligned(ref row, o.AsUInt64().ToScalar());
                }
            }

            return;
        }

        for (int y = 0; y < size; y++)
        {
            ref byte row = ref Unsafe.Add(ref p, y * Stride);
            int left = Unsafe.Subtract(ref row, 1) - corner;
            for (int x = 0; x < size; x++)
            {
                Unsafe.Add(ref row, x) = Clip8(Unsafe.Add(ref top, x) + left);
            }
        }
    }

    /// <summary>The ten 4 × 4 modes, numbered as RFC 6386 numbers them (the order of its mode tree and probability tables).</summary>
    internal const int BDc = 0, BTm = 1, BVe = 2, BHe = 3, BLd = 4, BRd = 5, BVr = 6, BVl = 7, BHd = 8, BHu = 9;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Avg2(int a, int b) => (byte)((a + b + 1) >> 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Avg3(int a, int b, int c) => (byte)((a + (2 * b) + c + 2) >> 2);

    /// <summary>Predicts the 4 × 4 block at <paramref name="at"/>: the row above (and four above-right) and the column to the left are in place.</summary>
    internal static void PredictSubblock(int mode, Span<byte> b, int at)
    {
        // One check for every byte read or written, from the corner above-left to the last pixel; then no checks.
        _ = b.Slice(at - Stride - 1, (4 * Stride) + 5);
        ref byte p = ref MemoryMarshal.GetReference(b);
        int t = at - Stride;
        int x0 = Unsafe.Add(ref p, t - 1);
        int a0 = Unsafe.Add(ref p, t), a1 = Unsafe.Add(ref p, t + 1), a2 = Unsafe.Add(ref p, t + 2), a3 = Unsafe.Add(ref p, t + 3);
        int l0 = Unsafe.Add(ref p, at - 1), l1 = Unsafe.Add(ref p, at + Stride - 1), l2 = Unsafe.Add(ref p, at + (2 * Stride) - 1), l3 = Unsafe.Add(ref p, at + (3 * Stride) - 1);
        int r0 = at, r1 = at + Stride, r2 = at + (2 * Stride), r3 = at + (3 * Stride);
        switch (mode)
        {
            case BDc:
                {
                    byte dc = (byte)((a0 + a1 + a2 + a3 + l0 + l1 + l2 + l3 + 4) >> 3);
                    Fill(ref Unsafe.Add(ref p, r0), dc, 4);
                    Fill(ref Unsafe.Add(ref p, r1), dc, 4);
                    Fill(ref Unsafe.Add(ref p, r2), dc, 4);
                    Fill(ref Unsafe.Add(ref p, r3), dc, 4);
                    break;
                }

            case BTm:
                TrueMotion(b, at, 4);
                break;
            case BVe:
                {
                    int a4 = Unsafe.Add(ref p, t + 4);
                    uint row = Avg3(x0, a0, a1) | ((uint)Avg3(a0, a1, a2) << 8) | ((uint)Avg3(a1, a2, a3) << 16) | ((uint)Avg3(a2, a3, a4) << 24);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, r0), row);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, r1), row);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, r2), row);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref p, r3), row);

                    break;
                }

            case BHe:
                Fill(ref Unsafe.Add(ref p, r0), Avg3(x0, l0, l1), 4);
                Fill(ref Unsafe.Add(ref p, r1), Avg3(l0, l1, l2), 4);
                Fill(ref Unsafe.Add(ref p, r2), Avg3(l1, l2, l3), 4);
                Fill(ref Unsafe.Add(ref p, r3), Avg3(l2, l3, l3), 4);
                break;
            case BLd:
                {
                    int a4 = Unsafe.Add(ref p, t + 4), a5 = Unsafe.Add(ref p, t + 5), a6 = Unsafe.Add(ref p, t + 6), a7 = Unsafe.Add(ref p, t + 7);
                    Unsafe.Add(ref p, r0) = Avg3(a0, a1, a2);
                    Unsafe.Add(ref p, r0 + 1) = Unsafe.Add(ref p, r1) = Avg3(a1, a2, a3);
                    Unsafe.Add(ref p, r0 + 2) = Unsafe.Add(ref p, r1 + 1) = Unsafe.Add(ref p, r2) = Avg3(a2, a3, a4);
                    Unsafe.Add(ref p, r0 + 3) = Unsafe.Add(ref p, r1 + 2) = Unsafe.Add(ref p, r2 + 1) = Unsafe.Add(ref p, r3) = Avg3(a3, a4, a5);
                    Unsafe.Add(ref p, r1 + 3) = Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r3 + 1) = Avg3(a4, a5, a6);
                    Unsafe.Add(ref p, r2 + 3) = Unsafe.Add(ref p, r3 + 2) = Avg3(a5, a6, a7);
                    Unsafe.Add(ref p, r3 + 3) = Avg3(a6, a7, a7);
                    break;
                }

            case BRd:
                Unsafe.Add(ref p, r3) = Avg3(l3, l2, l1);
                Unsafe.Add(ref p, r3 + 1) = Unsafe.Add(ref p, r2) = Avg3(l2, l1, l0);
                Unsafe.Add(ref p, r3 + 2) = Unsafe.Add(ref p, r2 + 1) = Unsafe.Add(ref p, r1) = Avg3(l1, l0, x0);
                Unsafe.Add(ref p, r3 + 3) = Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r1 + 1) = Unsafe.Add(ref p, r0) = Avg3(l0, x0, a0);
                Unsafe.Add(ref p, r2 + 3) = Unsafe.Add(ref p, r1 + 2) = Unsafe.Add(ref p, r0 + 1) = Avg3(x0, a0, a1);
                Unsafe.Add(ref p, r1 + 3) = Unsafe.Add(ref p, r0 + 2) = Avg3(a0, a1, a2);
                Unsafe.Add(ref p, r0 + 3) = Avg3(a1, a2, a3);
                break;
            case BVr:
                Unsafe.Add(ref p, r3) = Avg3(l2, l1, l0);
                Unsafe.Add(ref p, r2) = Avg3(l1, l0, x0);
                Unsafe.Add(ref p, r3 + 1) = Unsafe.Add(ref p, r1) = Avg3(l0, x0, a0);
                Unsafe.Add(ref p, r2 + 1) = Unsafe.Add(ref p, r0) = Avg2(x0, a0);
                Unsafe.Add(ref p, r3 + 2) = Unsafe.Add(ref p, r1 + 1) = Avg3(x0, a0, a1);
                Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r0 + 1) = Avg2(a0, a1);
                Unsafe.Add(ref p, r3 + 3) = Unsafe.Add(ref p, r1 + 2) = Avg3(a0, a1, a2);
                Unsafe.Add(ref p, r2 + 3) = Unsafe.Add(ref p, r0 + 2) = Avg2(a1, a2);
                Unsafe.Add(ref p, r1 + 3) = Avg3(a1, a2, a3);
                Unsafe.Add(ref p, r0 + 3) = Avg2(a2, a3);
                break;
            case BVl:
                {
                    int a4 = Unsafe.Add(ref p, t + 4), a5 = Unsafe.Add(ref p, t + 5), a6 = Unsafe.Add(ref p, t + 6), a7 = Unsafe.Add(ref p, t + 7);
                    Unsafe.Add(ref p, r0) = Avg2(a0, a1);
                    Unsafe.Add(ref p, r1) = Avg3(a0, a1, a2);
                    Unsafe.Add(ref p, r2) = Unsafe.Add(ref p, r0 + 1) = Avg2(a1, a2);
                    Unsafe.Add(ref p, r1 + 1) = Unsafe.Add(ref p, r3) = Avg3(a1, a2, a3);
                    Unsafe.Add(ref p, r2 + 1) = Unsafe.Add(ref p, r0 + 2) = Avg2(a2, a3);
                    Unsafe.Add(ref p, r3 + 1) = Unsafe.Add(ref p, r1 + 2) = Avg3(a2, a3, a4);
                    Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r0 + 3) = Avg2(a3, a4);
                    Unsafe.Add(ref p, r3 + 2) = Unsafe.Add(ref p, r1 + 3) = Avg3(a3, a4, a5);
                    Unsafe.Add(ref p, r2 + 3) = Avg3(a4, a5, a6);
                    Unsafe.Add(ref p, r3 + 3) = Avg3(a5, a6, a7);
                    break;
                }

            case BHd:
                Unsafe.Add(ref p, r3) = Avg2(l3, l2);
                Unsafe.Add(ref p, r3 + 1) = Avg3(l3, l2, l1);
                Unsafe.Add(ref p, r2) = Unsafe.Add(ref p, r3 + 2) = Avg2(l2, l1);
                Unsafe.Add(ref p, r2 + 1) = Unsafe.Add(ref p, r3 + 3) = Avg3(l2, l1, l0);
                Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r1) = Avg2(l1, l0);
                Unsafe.Add(ref p, r2 + 3) = Unsafe.Add(ref p, r1 + 1) = Avg3(l1, l0, x0);
                Unsafe.Add(ref p, r1 + 2) = Unsafe.Add(ref p, r0) = Avg2(l0, x0);
                Unsafe.Add(ref p, r1 + 3) = Unsafe.Add(ref p, r0 + 1) = Avg3(l0, x0, a0);
                Unsafe.Add(ref p, r0 + 2) = Avg3(x0, a0, a1);
                Unsafe.Add(ref p, r0 + 3) = Avg3(a0, a1, a2);
                break;
            default:
                Unsafe.Add(ref p, r0) = Avg2(l0, l1);
                Unsafe.Add(ref p, r0 + 1) = Avg3(l0, l1, l2);
                Unsafe.Add(ref p, r0 + 2) = Unsafe.Add(ref p, r1) = Avg2(l1, l2);
                Unsafe.Add(ref p, r0 + 3) = Unsafe.Add(ref p, r1 + 1) = Avg3(l1, l2, l3);
                Unsafe.Add(ref p, r1 + 2) = Unsafe.Add(ref p, r2) = Avg2(l2, l3);
                Unsafe.Add(ref p, r1 + 3) = Unsafe.Add(ref p, r2 + 1) = Avg3(l2, l3, l3);
                Unsafe.Add(ref p, r2 + 2) = Unsafe.Add(ref p, r2 + 3) = (byte)l3;
                Fill(ref Unsafe.Add(ref p, r3), (byte)l3, 4);
                break;
        }
    }

    // --- Loop filters -------------------------------------------------------------------------------------------------------

    // Lookup tables over the ranges the filters reach: |i| for i in [-255, 255], i clamped to [-128, 127] for i in [-1020, 1020],
    // to [-16, 15] for i in [-112, 112], and to [0, 255] for i in [-255, 510].
    private static readonly byte[] AbsTable = BuildTable(-255, 255, Math.Abs);
    private static readonly sbyte[] SignedClipTable = BuildSigned(-1020, 1020, -128, 127);
    private static readonly sbyte[] SignedClip16Table = BuildSigned(-112, 112, -16, 15);
    private static readonly byte[] ClipTable = BuildTable(-255, 510, v => Math.Clamp(v, 0, 255));

    private static byte[] BuildTable(int from, int to, Func<int, int> f)
    {
        byte[] table = new byte[to - from + 1];
        for (int i = from; i <= to; i++)
        {
            table[i - from] = (byte)f(i);
        }

        return table;
    }

    private static sbyte[] BuildSigned(int from, int to, int min, int max)
    {
        sbyte[] table = new sbyte[to - from + 1];
        for (int i = from; i <= to; i++)
        {
            table[i - from] = (sbyte)Math.Clamp(i, min, max);
        }

        return table;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Abs(int v) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(AbsTable), v + 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SignedClip(int v) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(SignedClipTable), v + 1020);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SignedClip16(int v) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(SignedClip16Table), v + 112);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ClipPixel(int v) => Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(ClipTable), v + 255);

    /// <summary>Filters across one edge pixel position, changing p0 and q0 (the simple filter and the high-variance case).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter2(ref byte q, nint step)
    {
        int p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step), q0 = q, q1 = Unsafe.Add(ref q, step);
        int a = (3 * (q0 - p0)) + SignedClip(p1 - q1);
        int a1 = SignedClip16((a + 4) >> 3);
        int a2 = SignedClip16((a + 3) >> 3);
        Unsafe.Add(ref q, -step) = ClipPixel(p0 + a2);
        q = ClipPixel(q0 - a1);
    }

    /// <summary>The inner-edge filter: changes p1, p0, q0 and q1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter4(ref byte q, nint step)
    {
        int p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step), q0 = q, q1 = Unsafe.Add(ref q, step);
        int a = 3 * (q0 - p0);
        int a1 = SignedClip16((a + 4) >> 3);
        int a2 = SignedClip16((a + 3) >> 3);
        int a3 = (a1 + 1) >> 1;
        Unsafe.Add(ref q, -2 * step) = ClipPixel(p1 + a3);
        Unsafe.Add(ref q, -step) = ClipPixel(p0 + a2);
        q = ClipPixel(q0 - a1);
        Unsafe.Add(ref q, step) = ClipPixel(q1 - a3);
    }

    /// <summary>The macroblock-edge filter: changes three pixels on each side.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter6(ref byte q, nint step)
    {
        int p2 = Unsafe.Add(ref q, -3 * step), p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step);
        int q0 = q, q1 = Unsafe.Add(ref q, step), q2 = Unsafe.Add(ref q, 2 * step);
        int a = SignedClip((3 * (q0 - p0)) + SignedClip(p1 - q1));
        int a1 = ((27 * a) + 63) >> 7;
        int a2 = ((18 * a) + 63) >> 7;
        int a3 = ((9 * a) + 63) >> 7;
        Unsafe.Add(ref q, -3 * step) = ClipPixel(p2 + a3);
        Unsafe.Add(ref q, -2 * step) = ClipPixel(p1 + a2);
        Unsafe.Add(ref q, -step) = ClipPixel(p0 + a1);
        q = ClipPixel(q0 - a1);
        Unsafe.Add(ref q, step) = ClipPixel(q1 - a2);
        Unsafe.Add(ref q, 2 * step) = ClipPixel(q2 - a3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HighVariance(ref byte q, nint step, int threshold)
    {
        int p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step), q0 = q, q1 = Unsafe.Add(ref q, step);
        return Abs(p1 - p0) > threshold || Abs(q1 - q0) > threshold;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsFilter(ref byte q, nint step, int threshold2)
    {
        int p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step), q0 = q, q1 = Unsafe.Add(ref q, step);
        return (4 * Abs(p0 - q0)) + Abs(p1 - q1) <= threshold2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsFilter2(ref byte q, nint step, int threshold2, int interior)
    {
        int p3 = Unsafe.Add(ref q, -4 * step), p2 = Unsafe.Add(ref q, -3 * step), p1 = Unsafe.Add(ref q, -2 * step), p0 = Unsafe.Add(ref q, -step);
        int q0 = q, q1 = Unsafe.Add(ref q, step), q2 = Unsafe.Add(ref q, 2 * step), q3 = Unsafe.Add(ref q, 3 * step);
        if ((4 * Abs(p0 - q0)) + Abs(p1 - q1) > threshold2)
        {
            return false;
        }

        return Abs(p3 - p2) <= interior && Abs(p2 - p1) <= interior && Abs(p1 - p0) <= interior
            && Abs(q3 - q2) <= interior && Abs(q2 - q1) <= interior && Abs(q1 - q0) <= interior;
    }

    /// <summary>
    /// The simple filter along <paramref name="count"/> positions of an edge: <paramref name="step"/> crosses the edge (1 for a
    /// vertical edge, the stride for a horizontal one) and <paramref name="along"/> moves along it. The caller guarantees the
    /// pixels the filter reads lie inside <paramref name="p"/>.
    /// </summary>
    internal static void SimpleFilter(Span<byte> p, int at, int step, int along, int count, int threshold)
    {
        int threshold2 = (2 * threshold) + 1;
        ref byte q = ref Unsafe.Add(ref MemoryMarshal.GetReference(p), at);
        for (int i = 0; i < count; i++, q = ref Unsafe.Add(ref q, along))
        {
            if (NeedsFilter(ref q, step, threshold2))
            {
                Filter2(ref q, step);
            }
        }
    }

    /// <summary>The normal filter on a macroblock edge: the high-variance case changes one pixel a side, else three.</summary>
    internal static void MacroblockEdgeFilter(Span<byte> p, int at, int step, int along, int count, int threshold, int interior, int hevThreshold)
    {
        int threshold2 = (2 * threshold) + 1;
        ref byte q = ref Unsafe.Add(ref MemoryMarshal.GetReference(p), at);
        for (int i = 0; i < count; i++, q = ref Unsafe.Add(ref q, along))
        {
            if (NeedsFilter2(ref q, step, threshold2, interior))
            {
                if (HighVariance(ref q, step, hevThreshold))
                {
                    Filter2(ref q, step);
                }
                else
                {
                    Filter6(ref q, step);
                }
            }
        }
    }

    /// <summary>The normal filter on an inner (sub-block) edge: the high-variance case changes one pixel a side, else two.</summary>
    internal static void InnerEdgeFilter(Span<byte> p, int at, int step, int along, int count, int threshold, int interior, int hevThreshold)
    {
        int threshold2 = (2 * threshold) + 1;
        ref byte q = ref Unsafe.Add(ref MemoryMarshal.GetReference(p), at);
        for (int i = 0; i < count; i++, q = ref Unsafe.Add(ref q, along))
        {
            if (NeedsFilter2(ref q, step, threshold2, interior))
            {
                if (HighVariance(ref q, step, hevThreshold))
                {
                    Filter2(ref q, step);
                }
                else
                {
                    Filter4(ref q, step);
                }
            }
        }
    }
}
