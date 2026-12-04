using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Simd;

namespace Egami.Video.Codecs.Vp9;

/// <summary>
/// The 8-bit form of <see cref="Vp9Transform.Forward"/>, with the same values: the column transforms run a column per 32-bit
/// lane, eight columns at a time (four for 4x4), then each eight rows are transposed so a lane holds a row, transformed, and
/// transposed back.
/// </summary>
internal static partial class Vp9TransformSimd
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Hrs(Vector256<int> value) =>
        Vector256.ShiftRightArithmetic(value + Vector256<int>.One + Vector256.ShiftRightLogical(value, 31), 2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> Hrs(Vector512<int> value) =>
        Vector512.ShiftRightArithmetic(value + Vector512<int>.One + Vector512.ShiftRightLogical(value, 31), 2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Hrs(Vector128<int> value) =>
        Vector128.ShiftRightArithmetic(value + Vector128<int>.One + Vector128.ShiftRightLogical(value, 31), 2);

    /// <summary>Gets whether <see cref="Forward"/> runs here: in 256-bit vectors, or in 128-bit ones with the shared helper.</summary>
    public static bool IsForwardSupported => UseWide || Simd128.IsSupported;

    /// <summary>Forward transforms an 8-bit residual block (rows <paramref name="stride"/> apart) into <paramref name="output"/> in raster order.</summary>
    [SkipLocalsInit]
    public static void Forward(ReadOnlySpan<short> residual, int stride, Span<int> output, int txSize, int txType)
    {
        int n = 4 << txSize;
        bool colAdst = (txType & 1) != 0 && txSize != Vp9Tables.Tx32x32;
        bool rowAdst = (txType & 2) != 0 && txSize != Vp9Tables.Tx32x32;
        if (n == 4)
        {
            Forward4(residual, stride, output, colAdst, rowAdst);
            return;
        }

        if (!UseWide)
        {
            ForwardNarrow(residual, stride, output, txSize, colAdst, rowAdst);
            return;
        }

        if (n >= 16 && Use512)
        {
            Forward512(residual, stride, output, txSize, colAdst, rowAdst);
            return;
        }

        Span<int> temp = stackalloc int[32 * 32];
        Span<Vector256<int>> input = stackalloc Vector256<int>[32];
        Span<Vector256<int>> result = stackalloc Vector256<int>[32];
        for (int c = 0; c < n; c += 8)
        {
            for (int j = 0; j < n; j++)
            {
                ReadOnlySpan<short> row = residual.Slice((j * stride) + c, 8);
                input[j] = Vector256.Create(row[0], row[1], row[2], row[3], row[4], row[5], row[6], row[7]) * 4;
            }

            ForwardTransform(input[..n], result[..n], txSize, colAdst, false);
            for (int j = 0; j < n; j++)
            {
                Vector256<int> v = result[j];
                if (txSize == Vp9Tables.Tx16x16)
                {
                    v = Vector256.ShiftRightArithmetic(v + Vector256<int>.One + Vector256.ShiftRightLogical(v, 31), 2);
                }
                else if (txSize == Vp9Tables.Tx32x32)
                {
                    v = Vector256.ShiftRightArithmetic(v + Vector256<int>.One + Vector256.ShiftRightLogical(-v, 31), 2);
                }

                v.CopyTo(temp.Slice((j * n) + c, 8));
            }
        }

        for (int r = 0; r < n; r += 8)
        {
            for (int c = 0; c < n; c += 8)
            {
                Transpose8x8(temp[((r * n) + c)..], n, input.Slice(c, 8));
            }

            ForwardTransform(input[..n], result[..n], txSize, rowAdst, true);
            if (txSize == Vp9Tables.Tx8x8)
            {
                for (int k = 0; k < n; k++)
                {
                    Vector256<int> v = result[k];
                    result[k] = Vector256.ShiftRightArithmetic(v + Vector256.ShiftRightLogical(v, 31), 1);
                }
            }

            for (int c = 0; c < n; c += 8)
            {
                TransposeBack8x8(result.Slice(c, 8), output[((r * n) + c)..], n);
            }
        }
    }

    /// <summary>
    /// <see cref="Forward"/> of a 16x16 or 32x32 block in 512-bit vectors: the columns sixteen at a time, then each sixteen rows
    /// as two sets of 8x8 transposes joined into 512-bit lanes, transformed, and split again to transpose back.
    /// </summary>
    [SkipLocalsInit]
    private static void Forward512(ReadOnlySpan<short> residual, int stride, Span<int> output, int txSize, bool colAdst, bool rowAdst)
    {
        int n = 4 << txSize;
        if (residual.Length < ((n - 1) * stride) + n || output.Length < n * n)
        {
            throw new ArgumentOutOfRangeException(nameof(residual));
        }

        Span<int> temp = stackalloc int[32 * 32];
        Span<Vector512<int>> input = stackalloc Vector512<int>[32];
        Span<Vector512<int>> result = stackalloc Vector512<int>[32];
        Span<Vector256<int>> top = stackalloc Vector256<int>[32];
        Span<Vector256<int>> bottom = stackalloc Vector256<int>[32];
        ref short r0 = ref MemoryMarshal.GetReference(residual);
        for (int c = 0; c < n; c += 16)
        {
            for (int j = 0; j < n; j++)
            {
                input[j] = Avx512F.ConvertToVector512Int32(Vector256.LoadUnsafe(ref r0, (nuint)((j * stride) + c))) * 4;
            }

            ForwardTransform(input[..n], result[..n], txSize, colAdst, false);
            for (int j = 0; j < n; j++)
            {
                Vector512<int> v = result[j];
                v = txSize == Vp9Tables.Tx16x16
                    ? Vector512.ShiftRightArithmetic(v + Vector512<int>.One + Vector512.ShiftRightLogical(v, 31), 2)
                    : Vector512.ShiftRightArithmetic(v + Vector512<int>.One + Vector512.ShiftRightLogical(-v, 31), 2);
                v.CopyTo(temp.Slice((j * n) + c, 16));
            }
        }

        for (int r = 0; r < n; r += 16)
        {
            for (int c = 0; c < n; c += 8)
            {
                Transpose8x8(temp[((r * n) + c)..], n, top.Slice(c, 8));
                Transpose8x8(temp[(((r + 8) * n) + c)..], n, bottom.Slice(c, 8));
            }

            for (int k = 0; k < n; k++)
            {
                input[k] = Vector512.Create(top[k], bottom[k]);
            }

            ForwardTransform(input[..n], result[..n], txSize, rowAdst, true);
            for (int k = 0; k < n; k++)
            {
                top[k] = result[k].GetLower();
                bottom[k] = result[k].GetUpper();
            }

            for (int c = 0; c < n; c += 8)
            {
                TransposeBack8x8(top.Slice(c, 8), output[((r * n) + c)..], n);
                TransposeBack8x8(bottom.Slice(c, 8), output[(((r + 8) * n) + c)..], n);
            }
        }
    }

    /// <summary>
    /// <see cref="Forward"/> of an 8x8 or larger block in 128-bit vectors: the columns four at a time, then each four rows
    /// transposed in 4x4 pieces so a lane holds a row, transformed, and transposed back.
    /// </summary>
    [SkipLocalsInit]
    private static void ForwardNarrow(ReadOnlySpan<short> residual, int stride, Span<int> output, int txSize, bool colAdst, bool rowAdst)
    {
        int n = 4 << txSize;
        Span<int> temp = stackalloc int[32 * 32];
        Span<Vector128<int>> input = stackalloc Vector128<int>[32];
        Span<Vector128<int>> result = stackalloc Vector128<int>[32];
        for (int c = 0; c < n; c += 4)
        {
            for (int j = 0; j < n; j++)
            {
                ReadOnlySpan<short> row = residual.Slice((j * stride) + c, 4);
                input[j] = Vector128.Create(row[0], row[1], row[2], row[3]) * 4;
            }

            ForwardTransform(input[..n], result[..n], txSize, colAdst, false);
            for (int j = 0; j < n; j++)
            {
                Vector128<int> v = result[j];
                if (txSize == Vp9Tables.Tx16x16)
                {
                    v = Vector128.ShiftRightArithmetic(v + Vector128<int>.One + Vector128.ShiftRightLogical(v, 31), 2);
                }
                else if (txSize == Vp9Tables.Tx32x32)
                {
                    v = Vector128.ShiftRightArithmetic(v + Vector128<int>.One + Vector128.ShiftRightLogical(-v, 31), 2);
                }

                v.CopyTo(temp.Slice((j * n) + c, 4));
            }
        }

        for (int r = 0; r < n; r += 4)
        {
            ReadOnlySpan<int> group = temp.Slice(r * n, 4 * n);
            for (int c = 0; c < n; c += 4)
            {
                Transpose4x4(Vector128.Create(group.Slice(c, 4)), Vector128.Create(group.Slice(n + c, 4)), Vector128.Create(group.Slice((2 * n) + c, 4)),
                    Vector128.Create(group.Slice((3 * n) + c, 4)), input.Slice(c, 4));
            }

            ForwardTransform(input[..n], result[..n], txSize, rowAdst, true);
            Span<int> outGroup = output.Slice(r * n, 4 * n);
            for (int c = 0; c < n; c += 4)
            {
                Vector128<int> t0 = result[c], t1 = result[c + 1], t2 = result[c + 2], t3 = result[c + 3];
                if (txSize == Vp9Tables.Tx8x8)
                {
                    t0 = Vector128.ShiftRightArithmetic(t0 + Vector128.ShiftRightLogical(t0, 31), 1);
                    t1 = Vector128.ShiftRightArithmetic(t1 + Vector128.ShiftRightLogical(t1, 31), 1);
                    t2 = Vector128.ShiftRightArithmetic(t2 + Vector128.ShiftRightLogical(t2, 31), 1);
                    t3 = Vector128.ShiftRightArithmetic(t3 + Vector128.ShiftRightLogical(t3, 31), 1);
                }

                Simd128.Transpose(ref t0, ref t1, ref t2, ref t3);
                t0.CopyTo(outGroup.Slice(c, 4));
                t1.CopyTo(outGroup.Slice(n + c, 4));
                t2.CopyTo(outGroup.Slice((2 * n) + c, 4));
                t3.CopyTo(outGroup.Slice((3 * n) + c, 4));
            }
        }
    }

    private static void ForwardTransform(ReadOnlySpan<Vector128<int>> input, Span<Vector128<int>> output, int txSize, bool adst, bool round)
    {
        switch (txSize)
        {
            case Vp9Tables.Tx8x8:
                if (adst)
                {
                    Fadst8(input, output);
                }
                else
                {
                    Fdct8(input, output);
                }

                break;
            case Vp9Tables.Tx16x16:
                if (adst)
                {
                    Fadst16(input, output);
                }
                else
                {
                    Fdct16(input, output);
                }

                break;
            default:
                Fdct32(input, output, round);
                break;
        }
    }

    private static void ForwardTransform(ReadOnlySpan<Vector512<int>> input, Span<Vector512<int>> output, int txSize, bool adst, bool round)
    {
        if (txSize == Vp9Tables.Tx16x16)
        {
            if (adst)
            {
                Fadst16(input, output);
            }
            else
            {
                Fdct16(input, output);
            }
        }
        else
        {
            Fdct32(input, output, round);
        }
    }

    private static void ForwardTransform(ReadOnlySpan<Vector256<int>> input, Span<Vector256<int>> output, int txSize, bool adst, bool round)
    {
        switch (txSize)
        {
            case Vp9Tables.Tx8x8:
                if (adst)
                {
                    Fadst8(input, output);
                }
                else
                {
                    Fdct8(input, output);
                }

                break;
            case Vp9Tables.Tx16x16:
                if (adst)
                {
                    Fadst16(input, output);
                }
                else
                {
                    Fdct16(input, output);
                }

                break;
            default:
                Fdct32(input, output, round);
                break;
        }
    }

    [SkipLocalsInit]
    private static void Forward4(ReadOnlySpan<short> residual, int stride, Span<int> output, bool colAdst, bool rowAdst)
    {
        Span<Vector128<int>> input = stackalloc Vector128<int>[4];
        Span<Vector128<int>> result = stackalloc Vector128<int>[4];
        for (int j = 0; j < 4; j++)
        {
            ReadOnlySpan<short> row = residual.Slice(j * stride, 4);
            input[j] = Vector128.Create(row[0], row[1], row[2], row[3]) * 16;
        }

        if (residual[0] != 0)
        {
            input[0] += Vector128.Create(1, 0, 0, 0);
        }

        if (colAdst)
        {
            Fadst4(input, result);
        }
        else
        {
            Fdct4(input, result);
        }

        Transpose4x4(result[0], result[1], result[2], result[3], input);
        if (rowAdst)
        {
            Fadst4(input, result);
        }
        else
        {
            Fdct4(input, result);
        }

        Transpose4x4(result[0], result[1], result[2], result[3], input);
        for (int j = 0; j < 4; j++)
        {
            Vector128.ShiftRightArithmetic(input[j] + Vector128<int>.One, 2).CopyTo(output.Slice(j * 4, 4));
        }
    }
}
