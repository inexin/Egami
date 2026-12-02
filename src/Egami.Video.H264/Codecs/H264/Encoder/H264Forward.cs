using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Simd;

namespace Egami.Video.Codecs.H264;

/// <summary>
/// The encoder's forward transforms and quantization, the inverses of the decoder's scaling (8.5.9) and transforms (8.5.12.2,
/// 8.5.13.2). The forward 4x4 core transform is W = Cf X Cf^T with Cf's rows (1, 1, 1, 1), (2, 1, −1, −2), (1, −1, −1, 1),
/// (1, −2, 2, −1); the 8x8 one uses the integer matrix whose eighth is the decoder's inverse. Their rows are orthogonal with
/// squared norms n = (4, 10, 4, 10) and (512, 578, 320, 578, ...), which makes the inverse X = Ci^T (W ∘ d d^T) Ci with
/// d = 1 / (S n), so a level Z the decoder scales by LevelScale reconstructs W when Z = W · MF / 2^qbits with
/// MF = 2^qbits · 64 d_i d_j / (LevelScale · 2^(qP/6)) (written out per table below), and an error e in W costs e² / (n_i n_j)
/// in the samples. Every quantity is an integer or a double of basic operations, so every machine quantizes alike.
/// </summary>
[SkipLocalsInit]
internal static class H264Forward
{
    /// <summary>normAdjust4x4 v[m][0..2] (8-315), as <see cref="H264Dequant"/> has them.</summary>
    private static readonly int[] V4 = [10, 16, 13, 11, 18, 14, 13, 20, 16, 14, 23, 18, 16, 25, 20, 18, 29, 23];

    /// <summary>normAdjust8x8 v[m][0..5] (8-318).</summary>
    private static readonly int[] V8 =
    [
        20, 18, 32, 19, 25, 24, 22, 19, 35, 21, 28, 26, 26, 23, 42, 24, 33, 31, 28, 25, 45, 26, 35, 33, 32, 28, 51, 30, 40, 38,
        36, 32, 58, 34, 46, 43,
    ];

    private static readonly int[] Norm4 = [4, 10, 4, 10];

    private static readonly int[] Norm8 = [512, 578, 320, 578, 512, 578, 320, 578];

    /// <summary>The 8x8 forward matrix: eight times the decoder's inverse (8-338 to 8-353 written as a matrix).</summary>
    private static readonly int[] C8 =
    [
        8, 8, 8, 8, 8, 8, 8, 8,
        12, 10, 6, 3, -3, -6, -10, -12,
        8, 4, -4, -8, -8, -4, 4, 8,
        10, -3, -12, -6, 6, 12, 3, -10,
        8, -8, -8, 8, 8, -8, -8, 8,
        6, -12, 3, 10, -10, -3, 12, -6,
        4, -8, 8, -4, -4, 8, -8, 4,
        3, -6, 10, -12, 12, -10, 6, -3,
    ];

    /// <summary>The fractional bits of a 4x4 quantizer at qP % 6 (qbits = 15 + qP / 6).</summary>
    internal const int Shift4 = 15;

    /// <summary>The fractional bits of an 8x8 quantizer (qbits = 22 + qP / 6): the 8x8 transform's coefficients are 64 times larger.</summary>
    internal const int Shift8 = 22;

    /// <summary>MF for 4x4 blocks, [m * 16 + raster position]: 2^21 d_i d_j / v.</summary>
    internal static readonly int[] Mf4 = MakeMf4();

    /// <summary>MF for 8x8 blocks, [m * 64 + raster position]: 2^30 d_i d_j / v with d = 8 / n.</summary>
    internal static readonly int[] Mf8 = MakeMf8();

    /// <summary>The largest 4x4 and 8x8 MF of each QP%6: a block whose largest |W| times it rounds to zero quantizes to all zeros.</summary>
    internal static readonly int[] MaxMf4 = [.. Enumerable.Range(0, 6).Select(m => Mf4.AsSpan(m * 16, 16).ToArray().Max())];

    /// <inheritdoc cref="MaxMf4"/>
    internal static readonly int[] MaxMf8 = [.. Enumerable.Range(0, 6).Select(m => Mf8.AsSpan(m * 64, 64).ToArray().Max())];

    /// <summary>The sample-domain weight of a squared error in each 4x4 coefficient, 1 / (n_i n_j).</summary>
    internal static readonly double[] Weight4 = [.. Enumerable.Range(0, 16).Select(p => 1.0 / (Norm4[p >> 2] * Norm4[p & 3]))];

    /// <summary>The sample-domain weight of a squared error in each 8x8 coefficient.</summary>
    internal static readonly double[] Weight8 = [.. Enumerable.Range(0, 64).Select(p => 1.0 / ((double)Norm8[p >> 3] * Norm8[p & 7]))];

    private static int V4At(int m, int pos)
    {
        int i = pos >> 2, j = pos & 3;
        return (i & 1) == 0 && (j & 1) == 0 ? V4[m * 3] : (i & 1) == 1 && (j & 1) == 1 ? V4[(m * 3) + 1] : V4[(m * 3) + 2];
    }

    private static int V8At(int m, int pos)
    {
        int i = pos >> 3, j = pos & 7;
        int k = (i % 4 == 0 && j % 4 == 0) ? 0
            : (i % 2 == 1 && j % 2 == 1) ? 1
            : (i % 4 == 2 && j % 4 == 2) ? 2
            : ((i % 4 == 0 && j % 2 == 1) || (i % 2 == 1 && j % 4 == 0)) ? 3
            : ((i % 4 == 0 && j % 4 == 2) || (i % 4 == 2 && j % 4 == 0)) ? 4 : 5;
        return V8[(m * 6) + k];
    }

    private static int[] MakeMf4()
    {
        // d = (1/4, 1/5, 1/4, 1/5): Z = 64 W d_i d_j / (v 2^(qP/6)), so MF = 2^21 d_i d_j / v.
        int[] d = [5, 4, 5, 4]; // 1 / d scaled: d_i = 1 / (4 or 5) = (5 or 4) / 20
        int[] table = new int[6 * 16];
        for (int m = 0; m < 6; m++)
        {
            for (int pos = 0; pos < 16; pos++)
            {
                long num = (1L << 21) * d[pos >> 2] * d[pos & 3];
                long den = 400L * V4At(m, pos);
                table[(m * 16) + pos] = (int)((num + (den / 2)) / den);
            }
        }

        return table;
    }

    private static int[] MakeMf8()
    {
        // Z = 256 W d_i d_j / (v 2^(qP/6)) with d = 8 / n; at qbits 22, MF = 2^30 · 64 / (n_i n_j v).
        int[] table = new int[6 * 64];
        for (int m = 0; m < 6; m++)
        {
            for (int pos = 0; pos < 64; pos++)
            {
                long num = (1L << 30) * 64;
                long den = (long)Norm8[pos >> 3] * Norm8[pos & 7] * V8At(m, pos);
                table[(m * 64) + pos] = (int)((num + (den / 2)) / den);
            }
        }

        return table;
    }

    /// <summary>The forward 4x4 core transform of a residual (raster order) in place.</summary>
    internal static void Transform4x4(Span<int> block)
    {
        Span<int> t = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a = block[(i * 4) + 0], b = block[(i * 4) + 1], c = block[(i * 4) + 2], d = block[(i * 4) + 3];
            int s03 = a + d, d03 = a - d, s12 = b + c, d12 = b - c;
            t[(i * 4) + 0] = s03 + s12;
            t[(i * 4) + 1] = (2 * d03) + d12;
            t[(i * 4) + 2] = s03 - s12;
            t[(i * 4) + 3] = d03 - (2 * d12);
        }

        for (int j = 0; j < 4; j++)
        {
            int a = t[j], b = t[4 + j], c = t[8 + j], d = t[12 + j];
            int s03 = a + d, d03 = a - d, s12 = b + c, d12 = b - c;
            block[j] = s03 + s12;
            block[4 + j] = (2 * d03) + d12;
            block[8 + j] = s03 - s12;
            block[12 + j] = d03 - (2 * d12);
        }
    }

    /// <summary>
    /// The forward 8x8 transform of a residual (raster order) in place: C8 · X · C8ᵀ, as an even/odd butterfly down the columns,
    /// then down the columns of the transpose. Integer and exact, so any order of the two passes gives the same coefficients.
    /// </summary>
    internal static void Transform8x8(Span<int> block)
    {
        if (Avx2.IsSupported)
        {
            ref int b = ref MemoryMarshal.GetReference(block);
            Vector256<int> r0 = Vector256.LoadUnsafe(ref b), r1 = Vector256.LoadUnsafe(ref b, 8), r2 = Vector256.LoadUnsafe(ref b, 16), r3 = Vector256.LoadUnsafe(ref b, 24);
            Vector256<int> r4 = Vector256.LoadUnsafe(ref b, 32), r5 = Vector256.LoadUnsafe(ref b, 40), r6 = Vector256.LoadUnsafe(ref b, 48), r7 = Vector256.LoadUnsafe(ref b, 56);
            Butterfly8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
            Transpose8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
            Butterfly8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
            Transpose8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
            r0.StoreUnsafe(ref b);
            r1.StoreUnsafe(ref b, 8);
            r2.StoreUnsafe(ref b, 16);
            r3.StoreUnsafe(ref b, 24);
            r4.StoreUnsafe(ref b, 32);
            r5.StoreUnsafe(ref b, 40);
            r6.StoreUnsafe(ref b, 48);
            r7.StoreUnsafe(ref b, 56);
            return;
        }

        if (Simd128.IsSupported)
        {
            Transform8x8Narrow(block);
            return;
        }

        Span<int> t = stackalloc int[64];
        ReadOnlySpan<int> c8 = C8;
        for (int i = 0; i < 8; i++)
        {
            for (int k = 0; k < 8; k++)
            {
                int sum = 0;
                for (int j = 0; j < 8; j++)
                {
                    sum += block[(i * 8) + j] * c8[(k * 8) + j];
                }

                t[(i * 8) + k] = sum;
            }
        }

        for (int j = 0; j < 8; j++)
        {
            for (int k = 0; k < 8; k++)
            {
                int sum = 0;
                for (int i = 0; i < 8; i++)
                {
                    sum += t[(i * 8) + j] * c8[(k * 8) + i];
                }

                block[(k * 8) + j] = sum;
            }
        }
    }

    /// <summary>
    /// <see cref="Transform8x8"/> in 128-bit vectors: the left (l) and right (r) four columns of each row, the butterfly down
    /// each half's columns, the transpose as four 4x4 ones (the off-diagonal quarters swapping), and again.
    /// </summary>
    internal static void Transform8x8Narrow(Span<int> block)
    {
        ref int b = ref MemoryMarshal.GetReference(block);
        Vector128<int> l0 = Vector128.LoadUnsafe(ref b), l1 = Vector128.LoadUnsafe(ref b, 8), l2 = Vector128.LoadUnsafe(ref b, 16), l3 = Vector128.LoadUnsafe(ref b, 24);
        Vector128<int> l4 = Vector128.LoadUnsafe(ref b, 32), l5 = Vector128.LoadUnsafe(ref b, 40), l6 = Vector128.LoadUnsafe(ref b, 48), l7 = Vector128.LoadUnsafe(ref b, 56);
        Vector128<int> r0 = Vector128.LoadUnsafe(ref b, 4), r1 = Vector128.LoadUnsafe(ref b, 12), r2 = Vector128.LoadUnsafe(ref b, 20), r3 = Vector128.LoadUnsafe(ref b, 28);
        Vector128<int> r4 = Vector128.LoadUnsafe(ref b, 36), r5 = Vector128.LoadUnsafe(ref b, 44), r6 = Vector128.LoadUnsafe(ref b, 52), r7 = Vector128.LoadUnsafe(ref b, 60);
        for (int pass = 0; pass < 2; pass++)
        {
            Butterfly8(ref l0, ref l1, ref l2, ref l3, ref l4, ref l5, ref l6, ref l7);
            Butterfly8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
            Simd128.Transpose(ref l0, ref l1, ref l2, ref l3);
            Simd128.Transpose(ref l4, ref l5, ref l6, ref l7);
            Simd128.Transpose(ref r0, ref r1, ref r2, ref r3);
            Simd128.Transpose(ref r4, ref r5, ref r6, ref r7);
            (r0, l4) = (l4, r0);
            (r1, l5) = (l5, r1);
            (r2, l6) = (l6, r2);
            (r3, l7) = (l7, r3);
        }

        l0.StoreUnsafe(ref b);
        r0.StoreUnsafe(ref b, 4);
        l1.StoreUnsafe(ref b, 8);
        r1.StoreUnsafe(ref b, 12);
        l2.StoreUnsafe(ref b, 16);
        r2.StoreUnsafe(ref b, 20);
        l3.StoreUnsafe(ref b, 24);
        r3.StoreUnsafe(ref b, 28);
        l4.StoreUnsafe(ref b, 32);
        r4.StoreUnsafe(ref b, 36);
        l5.StoreUnsafe(ref b, 40);
        r5.StoreUnsafe(ref b, 44);
        l6.StoreUnsafe(ref b, 48);
        r6.StoreUnsafe(ref b, 52);
        l7.StoreUnsafe(ref b, 56);
        r7.StoreUnsafe(ref b, 60);
    }

    /// <summary>One pass of the 8-point forward transform down four columns at once (128-bit form).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Butterfly8(ref Vector128<int> r0, ref Vector128<int> r1, ref Vector128<int> r2, ref Vector128<int> r3,
        ref Vector128<int> r4, ref Vector128<int> r5, ref Vector128<int> r6, ref Vector128<int> r7)
    {
        Vector128<int> a0 = r0 + r7, a1 = r1 + r6, a2 = r2 + r5, a3 = r3 + r4;
        Vector128<int> b0 = r0 - r7, b1 = r1 - r6, b2 = r2 - r5, b3 = r3 - r4;
        Vector128<int> s03 = a0 + a3, d03 = a0 - a3, s12 = a1 + a2, d12 = a1 - a2;
        r0 = (s03 + s12) << 3;
        r4 = (s03 - s12) << 3;
        r2 = (d03 << 3) + (d12 << 2);
        r6 = (d03 << 2) - (d12 << 3);
        r1 = (b0 * 12) + (b1 * 10) + (b2 * 6) + (b3 * 3);
        r3 = (b0 * 10) - (b1 * 3) - (b2 * 12) - (b3 * 6);
        r5 = (b0 * 6) - (b1 * 12) + (b2 * 3) + (b3 * 10);
        r7 = (b0 * 3) - (b1 * 6) + (b2 * 10) - (b3 * 12);
    }

    /// <summary>One pass of the 8-point forward transform (the rows of <see cref="C8"/>) down eight columns at once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Butterfly8(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
        ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7)
    {
        Vector256<int> a0 = r0 + r7, a1 = r1 + r6, a2 = r2 + r5, a3 = r3 + r4;
        Vector256<int> b0 = r0 - r7, b1 = r1 - r6, b2 = r2 - r5, b3 = r3 - r4;
        Vector256<int> s03 = a0 + a3, d03 = a0 - a3, s12 = a1 + a2, d12 = a1 - a2;
        r0 = (s03 + s12) << 3;
        r4 = (s03 - s12) << 3;
        r2 = (d03 << 3) + (d12 << 2);
        r6 = (d03 << 2) - (d12 << 3);
        r1 = (b0 * 12) + (b1 * 10) + (b2 * 6) + (b3 * 3);
        r3 = (b0 * 10) - (b1 * 3) - (b2 * 12) - (b3 * 6);
        r5 = (b0 * 6) - (b1 * 12) + (b2 * 3) + (b3 * 10);
        r7 = (b0 * 3) - (b1 * 6) + (b2 * 10) - (b3 * 12);
    }

    /// <summary>Transposes eight rows of eight ints.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose8(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
        ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7)
    {
        Vector256<int> t0 = Avx2.UnpackLow(r0, r1), t1 = Avx2.UnpackHigh(r0, r1), t2 = Avx2.UnpackLow(r2, r3), t3 = Avx2.UnpackHigh(r2, r3);
        Vector256<int> t4 = Avx2.UnpackLow(r4, r5), t5 = Avx2.UnpackHigh(r4, r5), t6 = Avx2.UnpackLow(r6, r7), t7 = Avx2.UnpackHigh(r6, r7);
        Vector256<int> u0 = Avx2.UnpackLow(t0.AsInt64(), t2.AsInt64()).AsInt32(), u1 = Avx2.UnpackHigh(t0.AsInt64(), t2.AsInt64()).AsInt32();
        Vector256<int> u2 = Avx2.UnpackLow(t1.AsInt64(), t3.AsInt64()).AsInt32(), u3 = Avx2.UnpackHigh(t1.AsInt64(), t3.AsInt64()).AsInt32();
        Vector256<int> u4 = Avx2.UnpackLow(t4.AsInt64(), t6.AsInt64()).AsInt32(), u5 = Avx2.UnpackHigh(t4.AsInt64(), t6.AsInt64()).AsInt32();
        Vector256<int> u6 = Avx2.UnpackLow(t5.AsInt64(), t7.AsInt64()).AsInt32(), u7 = Avx2.UnpackHigh(t5.AsInt64(), t7.AsInt64()).AsInt32();
        r0 = Avx2.Permute2x128(u0, u4, 0x20);
        r4 = Avx2.Permute2x128(u0, u4, 0x31);
        r1 = Avx2.Permute2x128(u1, u5, 0x20);
        r5 = Avx2.Permute2x128(u1, u5, 0x31);
        r2 = Avx2.Permute2x128(u2, u6, 0x20);
        r6 = Avx2.Permute2x128(u2, u6, 0x31);
        r3 = Avx2.Permute2x128(u3, u7, 0x20);
        r7 = Avx2.Permute2x128(u3, u7, 0x31);
    }

    /// <summary>
    /// The residuals (source minus prediction) of the 4x4 blocks of a <paramref name="width"/> (8 or 16) by
    /// <paramref name="height"/> area and their forward 4x4 transforms, as <see cref="Transform4x4"/> gives them: block (bx, by)
    /// in raster order at <c>coeffs[((by * width / 4) + bx) * 16]</c>. A coefficient is at most 36 · 255, so the AVX2 path works
    /// in shorts, four blocks at a time.
    /// </summary>
    internal static void ResidualTransform4x4(byte[] src, int at, int stride, byte[] pred, int predAt, int predStride, int width, int height, Span<int> coeffs)
    {
        if (Avx2.IsSupported)
        {
            ref byte rs = ref MemoryMarshal.GetArrayDataReference(src);
            ref byte rp = ref MemoryMarshal.GetArrayDataReference(pred);
            ref int rc = ref MemoryMarshal.GetReference(coeffs);
            int blocks = width / 4;
            for (int by = 0; by < height; by += width == 16 ? 4 : 8)
            {
                // Width 16: the four rows of a strip, blocks 0 and 1 in the low lane and 2 and 3 in the high one. Width 8: rows
                // y and y + 4 side by side, blocks (0, 0) and (1, 0) low, (0, 1) and (1, 1) high.
                Vector256<short> r0, r1, r2, r3;
                int s = at + (by * stride), p = predAt + (by * predStride);
                if (width == 16)
                {
                    r0 = Diff16(ref rs, s, ref rp, p);
                    r1 = Diff16(ref rs, s + stride, ref rp, p + predStride);
                    r2 = Diff16(ref rs, s + (2 * stride), ref rp, p + (2 * predStride));
                    r3 = Diff16(ref rs, s + (3 * stride), ref rp, p + (3 * predStride));
                }
                else
                {
                    int s4 = 4 * stride, p4 = 4 * predStride;
                    r0 = Diff8x2(ref rs, s, s + s4, ref rp, p, p + p4);
                    r1 = Diff8x2(ref rs, s + stride, s + stride + s4, ref rp, p + predStride, p + predStride + p4);
                    r2 = Diff8x2(ref rs, s + (2 * stride), s + (2 * stride) + s4, ref rp, p + (2 * predStride), p + (2 * predStride) + p4);
                    r3 = Diff8x2(ref rs, s + (3 * stride), s + (3 * stride) + s4, ref rp, p + (3 * predStride), p + (3 * predStride) + p4);
                }

                // Down the columns.
                Core4(ref r0, ref r1, ref r2, ref r3);

                // Each block's columns into vectors: x0 holds column 0 of two blocks per lane (rows 0 to 3 each), and so on.
                Vector256<int> a = Avx2.UnpackLow(r0, r1).AsInt32(), b = Avx2.UnpackLow(r2, r3).AsInt32();
                Vector256<int> c = Avx2.UnpackHigh(r0, r1).AsInt32(), d = Avx2.UnpackHigh(r2, r3).AsInt32();
                Vector256<long> col01A = Avx2.UnpackLow(a, b).AsInt64(), col23A = Avx2.UnpackHigh(a, b).AsInt64();
                Vector256<long> col01B = Avx2.UnpackLow(c, d).AsInt64(), col23B = Avx2.UnpackHigh(c, d).AsInt64();
                Vector256<short> x0 = Avx2.UnpackLow(col01A, col01B).AsInt16(), x1 = Avx2.UnpackHigh(col01A, col01B).AsInt16();
                Vector256<short> x2 = Avx2.UnpackLow(col23A, col23B).AsInt16(), x3 = Avx2.UnpackHigh(col23A, col23B).AsInt16();

                // Across the rows: x(j) now holds coefficient (i, j) for i = 0 to 3.
                Core4(ref x0, ref x1, ref x2, ref x3);

                // Back to raster order: rows 0 and 1, then 2 and 3, of each block.
                Vector256<int> e = Avx2.UnpackLow(x0, x1).AsInt32(), f = Avx2.UnpackLow(x2, x3).AsInt32();
                Vector256<int> g = Avx2.UnpackHigh(x0, x1).AsInt32(), h = Avx2.UnpackHigh(x2, x3).AsInt32();
                Vector256<short> rowsA01 = Avx2.UnpackLow(e, f).AsInt16(), rowsA23 = Avx2.UnpackHigh(e, f).AsInt16();
                Vector256<short> rowsB01 = Avx2.UnpackLow(g, h).AsInt16(), rowsB23 = Avx2.UnpackHigh(g, h).AsInt16();

                // Lane 0 holds blocks 0 (A) and 1 (B) of the strip, lane 1 blocks 2 and 3 (width 16) or the next row's (width 8).
                int first = (by / 4) * blocks;
                int low = first * 16, high = width == 16 ? low + 32 : low + (blocks * 16);
                Store(ref rc, low, rowsA01.GetLower(), rowsA23.GetLower());
                Store(ref rc, low + 16, rowsB01.GetLower(), rowsB23.GetLower());
                Store(ref rc, high, rowsA01.GetUpper(), rowsA23.GetUpper());
                Store(ref rc, high + 16, rowsB01.GetUpper(), rowsB23.GetUpper());
            }

            return;
        }

        Span<int> block = stackalloc int[16];
        int perRow = width / 4;
        for (int by = 0; by < height / 4; by++)
        {
            for (int bx = 0; bx < perRow; bx++)
            {
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        block[(y * 4) + x] = src[at + (((by * 4) + y) * stride) + (bx * 4) + x] - pred[predAt + (((by * 4) + y) * predStride) + (bx * 4) + x];
                    }
                }

                Transform4x4(block);
                block.CopyTo(coeffs.Slice(((by * perRow) + bx) * 16, 16));
            }
        }
    }

    // The 4-point core transform across four vectors, lane by lane.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Core4(ref Vector256<short> r0, ref Vector256<short> r1, ref Vector256<short> r2, ref Vector256<short> r3)
    {
        Vector256<short> s03 = r0 + r3, d03 = r0 - r3, s12 = r1 + r2, d12 = r1 - r2;
        r0 = s03 + s12;
        r1 = (d03 + d03) + d12;
        r2 = s03 - s12;
        r3 = d03 - (d12 + d12);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(ref int to, int at, Vector128<short> rows01, Vector128<short> rows23)
    {
        Avx2.ConvertToVector256Int32(rows01).StoreUnsafe(ref to, (nuint)at);
        Avx2.ConvertToVector256Int32(rows23).StoreUnsafe(ref to, (nuint)(at + 8));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Diff16(ref byte s, int at, ref byte p, int pAt) =>
        Avx2.Subtract(Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref s, (nuint)at)), Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref p, (nuint)pAt)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Diff8x2(ref byte s, int at0, int at1, ref byte p, int pAt0, int pAt1) =>
        Avx2.Subtract(
            Avx2.ConvertToVector256Int16(Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref s, at0)), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref s, at1))).AsByte()),
            Avx2.ConvertToVector256Int16(Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref p, pAt0)), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref p, pAt1))).AsByte()));

    /// <summary>The 4x4 Hadamard of the Intra16x16 DC coefficients (raster order, row i column j is block (j, i)) in place.</summary>
    internal static void Hadamard4x4(Span<int> c)
    {
        Span<int> t = stackalloc int[16];
        for (int i = 0; i < 4; i++)
        {
            int a = c[(i * 4) + 0], b = c[(i * 4) + 1], d = c[(i * 4) + 2], e = c[(i * 4) + 3];
            t[(i * 4) + 0] = a + b + d + e;
            t[(i * 4) + 1] = a + b - d - e;
            t[(i * 4) + 2] = a - b - d + e;
            t[(i * 4) + 3] = a - b + d - e;
        }

        for (int j = 0; j < 4; j++)
        {
            int a = t[j], b = t[4 + j], d = t[8 + j], e = t[12 + j];
            c[j] = a + b + d + e;
            c[4 + j] = a + b - d - e;
            c[8 + j] = a - b - d + e;
            c[12 + j] = a - b + d - e;
        }
    }

    /// <summary>
    /// Quantizes a value to a level with a rounding offset (a fraction of a level in 1/256: 85 for a third, as for intra blocks;
    /// 43 for a sixth, as for inter blocks).
    /// </summary>
    internal static int Quantize(long value, long mf, int qbits, int round256)
    {
        long a = Math.Abs(value) * mf;
        int level = (int)((a + ((long)round256 << (qbits - 8))) >> qbits);
        return value < 0 ? -level : level;
    }

    /// <summary>The step of a level in W units at a raster position of a 4x4 block: 2^qbits / MF.</summary>
    internal static double Step4(int qp, int pos) => Steps4[(qp * 16) + pos];

    /// <summary>The step of a level in W units at a raster position of an 8x8 block.</summary>
    internal static double Step8(int qp, int pos) => Steps8[(qp * 64) + pos];

    /// <summary>The steps of the 16 raster positions of a 4x4 block at a QP.</summary>
    internal static ReadOnlySpan<double> Steps4At(int qp) => Steps4.AsSpan(qp * 16, 16);

    /// <summary>The steps of the 64 raster positions of an 8x8 block at a QP.</summary>
    internal static ReadOnlySpan<double> Steps8At(int qp) => Steps8.AsSpan(qp * 64, 64);

    // The steps of every QP and position, worked out once (they are read for each coefficient RDOQ weighs).
    private static readonly double[] Steps4 = [.. Enumerable.Range(0, 52 * 16).Select(i => Math.ScaleB(1.0, Shift4 + (i / 16 / 6)) / Mf4[((i / 16 % 6) * 16) + (i % 16)])];
    private static readonly double[] Steps8 = [.. Enumerable.Range(0, 52 * 64).Select(i => Math.ScaleB(1.0, Shift8 + (i / 64 / 6)) / Mf8[((i / 64 % 6) * 64) + (i % 64)])];

    /// <summary>The Lagrange multiplier of squared sample error against bits at a QP (the H.264 reference model's 0.85 · 2^((QP − 12) / 3)).</summary>
    /// <remarks>2^(1/3) and 2^(2/3) are constants and the rest a power of two, so every machine gets the same value.</remarks>
    internal static double Lambda(int qp)
    {
        int e = qp - 12;
        int whole = (int)Math.Floor(e / 3.0), part = e - (whole * 3);
        double root = part switch { 0 => 1.0, 1 => 1.2599210498948732, _ => 1.5874010519681994 };
        return Math.ScaleB(0.85 * root, whole);
    }
}
