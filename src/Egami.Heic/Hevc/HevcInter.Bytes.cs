using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Heic.Hevc;

/// <summary>
/// The sample interpolation of 8-bit pictures, whose planes hold bytes. The first filter pass needs no 32-bit sums at 8 bits:
/// every HEVC filter's sum of byte samples lies between -6,120 and 22,440, so it runs in 16 bits, with AVX2 32 samples at a time
/// (each tap pair one multiply-add of unsigned by signed bytes) and elsewhere 8 at a time with 16-bit multiplies. The second
/// pass of a two-dimensional fraction is the same as for other bit depths.
/// </summary>
internal sealed partial class HevcInter
{
    private readonly byte[] _edge8 = new byte[EdgeStride * (64 + 7)];

    /// <summary>The luma sample interpolation (8.5.3.3.3.1) from a picture of bytes, as <see cref="Luma"/> with shift1 0.</summary>
    private void LumaBytes<TDst, TWriter>(HevcPicture reference, int x0, int y0, int w, int h, int mvx, int mvy, ref TDst d, int dstStride, TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        int xFrac = mvx & 3, yFrac = mvy & 3, xInt = x0 + (mvx >> 2), yInt = y0 + (mvy >> 2);
        ref byte src = ref Source8(reference, 0, xInt - 3, yInt - 3, ((w + 7) & ~7) + 7, h + 7, out int stride);
        if (xFrac == 0 && yFrac == 0)
        {
            CopyBytes(ref Unsafe.Add(ref src, (3 * stride) + 3), stride, ref d, dstStride, w, h, writer);
        }
        else if (yFrac == 0)
        {
            Filter8Bytes(ref Unsafe.Add(ref src, 3 * stride), 1, stride, ref d, dstStride, w, h, LumaFilter[xFrac], Bias, writer);
        }
        else if (xFrac == 0)
        {
            Filter8Bytes(ref Unsafe.Add(ref src, 3), stride, stride, ref d, dstStride, w, h, LumaFilter[yFrac], Bias, writer);
        }
        else
        {
            ref short temp = ref MemoryMarshal.GetArrayDataReference(_temp);
            Filter8Bytes(ref src, 1, stride, ref temp, PredStride, w, h + 7, LumaFilter[xFrac], 0, default(PredWriter));
            Vertical8(ref temp, PredStride, ref d, dstStride, w, h, LumaFilter[yFrac], 6, Bias, writer);
        }
    }

    /// <summary>The chroma sample interpolation (8.5.3.3.3.2) from a picture of bytes, with a vector in 1/8 chroma samples.</summary>
    private void ChromaBytes<TDst, TWriter>(HevcPicture reference, int c, int x0, int y0, int w, int h, int mvx, int mvy, ref TDst d, int dstStride,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        int xFrac = mvx & 7, yFrac = mvy & 7, xInt = x0 + (mvx >> 3), yInt = y0 + (mvy >> 3);
        ref byte src = ref Source8(reference, c, xInt - 1, yInt - 1, ((w + 7) & ~7) + 3, h + 3, out int stride);
        if (xFrac == 0 && yFrac == 0)
        {
            CopyBytes(ref Unsafe.Add(ref src, stride + 1), stride, ref d, dstStride, w, h, writer);
        }
        else if (yFrac == 0)
        {
            Filter4Bytes(ref Unsafe.Add(ref src, stride), 1, stride, ref d, dstStride, w, h, ChromaFilter[xFrac], Bias, writer);
        }
        else if (xFrac == 0)
        {
            Filter4Bytes(ref Unsafe.Add(ref src, 1), stride, stride, ref d, dstStride, w, h, ChromaFilter[yFrac], Bias, writer);
        }
        else
        {
            ref short temp = ref MemoryMarshal.GetArrayDataReference(_temp);
            Filter4Bytes(ref src, 1, stride, ref temp, PredStride, w, h + 3, ChromaFilter[xFrac], 0, default(PredWriter));
            Vertical4(ref temp, PredStride, ref d, dstStride, w, h, ChromaFilter[yFrac], 6, Bias, writer);
        }
    }

    /// <summary>
    /// Gets the reference samples from (x, y), cols by rows of them: in the plane itself when they lie inside it or its
    /// margins, else copied into the edge buffer with the picture's edge samples repeated (8-228 to 8-231).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref byte Source8(HevcPicture reference, int c, int x, int y, int cols, int rows, out int stride)
    {
        int width = reference.Widths[c], height = reference.Heights[c], padX = reference.PadX[c], padY = reference.PadY[c];
        if (x >= -padX && y >= -padY && x + cols <= width + padX && y + rows <= height + padY)
        {
            stride = reference.Strides[c];
            return ref Unsafe.Add(ref reference.Samples<byte>(c), (y * stride) + x);
        }

        stride = EdgeStride;
        return ref Edge8(reference, c, x, y, cols, rows);
    }

    /// <summary>As <see cref="Edge"/>, for bytes.</summary>
    private ref byte Edge8(HevcPicture reference, int c, int x, int y, int cols, int rows)
    {
        byte[] plane = reference.Bytes[c];
        int width = reference.Widths[c], height = reference.Heights[c], stride = reference.Strides[c], origin = reference.Origins[c];
        int left = Math.Clamp(-x, 0, cols), right = Math.Clamp(x + cols - width, 0, cols - left), inside = cols - left - right;
        for (int r = 0; r < rows; r++)
        {
            int row = origin + (Math.Clamp(y + r, 0, height - 1) * stride);
            Span<byte> line = _edge8.AsSpan(r * EdgeStride, cols);
            line[..left].Fill(plane[row]);
            if (inside > 0)
            {
                plane.AsSpan(row + x + left, inside).CopyTo(line[left..]);
            }

            line[(left + inside)..].Fill(plane[row + width - 1]);
        }

        return ref MemoryMarshal.GetArrayDataReference(_edge8);
    }

    /// <summary>Full-sample positions: each sample shifted up to 14 bits, less <see cref="Bias"/>.</summary>
    private static void CopyBytes<TDst, TWriter>(ref byte src, int stride, ref TDst dst, int dstStride, int w, int h, TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        Vector128<short> bias = Vector128.Create((short)Bias);
        bool wide = Wide;
        for (int y = 0; y < h; y++)
        {
            ref byte s = ref Unsafe.Add(ref src, y * stride);
            ref TDst d = ref Unsafe.Add(ref dst, y * dstStride);
            int x = 0;
            if (wide)
            {
                for (; w - x >= 16; x += 16)
                {
                    writer.Write(ref d, x, (HevcSamples.Load16(ref s, x) << 6) - Vector256.Create((short)Bias));
                }
            }

            for (; x < w; x += 8)
            {
                writer.Write(ref d, x, (HevcSamples.Load8(ref s, x) << 6) - bias, w - x);
            }
        }
    }

    /// <summary>A pair of taps as the signed bytes <see cref="Avx2.MultiplyAddAdjacent(Vector256{byte}, Vector256{sbyte})"/> takes.</summary>
    private static Vector256<sbyte> BytePair(int first, int second) => Vector256.Create((short)((first & 0xFF) | (second << 8))).AsSByte();

    /// <summary>
    /// The 8-tap filter along rows (<paramref name="step"/> 1) or down columns (<paramref name="step"/> the stride): each output
    /// the taps times the samples at x to x + 7 * step, less <paramref name="bias"/>, without a shift.
    /// </summary>
    private static void Filter8Bytes<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        if (Wide)
        {
            Filter8BytesAvx2(ref src, step, stride, ref dst, dstStride, w, h, f, bias, writer);
        }
        else
        {
            Filter8Bytes128(ref src, step, stride, ref dst, dstStride, w, h, f, bias, writer);
        }
    }

    private static void Filter4Bytes<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        if (Wide)
        {
            Filter4BytesAvx2(ref src, step, stride, ref dst, dstStride, w, h, f, bias, writer);
        }
        else
        {
            Filter4Bytes128(ref src, step, stride, ref dst, dstStride, w, h, f, bias, writer);
        }
    }

    private static void Filter8BytesAvx2<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        Vector256<sbyte> c01 = BytePair(f[0], f[1]), c23 = BytePair(f[2], f[3]), c45 = BytePair(f[4], f[5]), c67 = BytePair(f[6], f[7]);
        Vector256<short> b = Vector256.Create((short)bias);
        nint s1 = step, s2 = 2 * s1, s3 = 3 * s1, s4 = 4 * s1, s5 = 5 * s1, s6 = 6 * s1, s7 = 7 * s1;
        for (int y = 0; y < h; y++)
        {
            ref byte row = ref Unsafe.Add(ref src, y * stride);
            ref TDst d = ref Unsafe.Add(ref dst, y * dstStride);
            int x = 0;
            for (; w - x >= 32; x += 32)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector256<byte> a0 = Load256(ref s, 0), a1 = Load256(ref s, s1), a2 = Load256(ref s, s2), a3 = Load256(ref s, s3);
                Vector256<byte> a4 = Load256(ref s, s4), a5 = Load256(ref s, s5), a6 = Load256(ref s, s6), a7 = Load256(ref s, s7);

                // The low and high halves of each lane: outputs 0 to 7 and 16 to 23, and 8 to 15 and 24 to 31.
                Vector256<short> lo = Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a0, a1), c01) + Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a2, a3), c23)
                    + Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a4, a5), c45) + Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a6, a7), c67) - b;
                Vector256<short> hi = Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a0, a1), c01) + Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a2, a3), c23)
                    + Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a4, a5), c45) + Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a6, a7), c67) - b;
                writer.Write(ref d, x, Avx2.Permute2x128(lo, hi, 0x20));
                writer.Write(ref d, x + 16, Avx2.Permute2x128(lo, hi, 0x31));
            }

            if (w - x >= 16)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<byte> a0 = Load128(ref s, 0), a1 = Load128(ref s, s1), a2 = Load128(ref s, s2), a3 = Load128(ref s, s3);
                Vector128<byte> a4 = Load128(ref s, s4), a5 = Load128(ref s, s5), a6 = Load128(ref s, s6), a7 = Load128(ref s, s7);
                Vector128<short> lo = Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a0, a1), c01.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a2, a3), c23.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a4, a5), c45.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a6, a7), c67.GetLower());
                Vector128<short> hi = Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a0, a1), c01.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a2, a3), c23.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a4, a5), c45.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a6, a7), c67.GetLower());
                writer.Write(ref d, x, Vector256.Create(lo, hi) - b);
                x += 16;
            }

            for (; x < w; x += 8)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<short> v = Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, 0), Load64(ref s, s1)), c01.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, s2), Load64(ref s, s3)), c23.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, s4), Load64(ref s, s5)), c45.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, s6), Load64(ref s, s7)), c67.GetLower());
                writer.Write(ref d, x, v - b.GetLower(), w - x);
            }
        }
    }

    private static void Filter4BytesAvx2<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        Vector256<sbyte> c01 = BytePair(f[0], f[1]), c23 = BytePair(f[2], f[3]);
        Vector256<short> b = Vector256.Create((short)bias);
        nint s1 = step, s2 = 2 * s1, s3 = 3 * s1;
        for (int y = 0; y < h; y++)
        {
            ref byte row = ref Unsafe.Add(ref src, y * stride);
            ref TDst d = ref Unsafe.Add(ref dst, y * dstStride);
            int x = 0;
            for (; w - x >= 32; x += 32)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector256<byte> a0 = Load256(ref s, 0), a1 = Load256(ref s, s1), a2 = Load256(ref s, s2), a3 = Load256(ref s, s3);
                Vector256<short> lo = Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a0, a1), c01) + Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a2, a3), c23) - b;
                Vector256<short> hi = Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a0, a1), c01) + Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a2, a3), c23) - b;
                writer.Write(ref d, x, Avx2.Permute2x128(lo, hi, 0x20));
                writer.Write(ref d, x + 16, Avx2.Permute2x128(lo, hi, 0x31));
            }

            if (w - x >= 16)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<byte> a0 = Load128(ref s, 0), a1 = Load128(ref s, s1), a2 = Load128(ref s, s2), a3 = Load128(ref s, s3);
                Vector128<short> lo = Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a0, a1), c01.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(a2, a3), c23.GetLower());
                Vector128<short> hi = Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a0, a1), c01.GetLower()) + Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(a2, a3), c23.GetLower());
                writer.Write(ref d, x, Vector256.Create(lo, hi) - b);
                x += 16;
            }

            for (; x < w; x += 8)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<short> v = Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, 0), Load64(ref s, s1)), c01.GetLower())
                    + Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(Load64(ref s, s2), Load64(ref s, s3)), c23.GetLower());
                writer.Write(ref d, x, v - b.GetLower(), w - x);
            }
        }
    }

    /// <summary>As <see cref="Filter8BytesAvx2"/>, 8 samples at a time with 16-bit multiplies.</summary>
    private static void Filter8Bytes128<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        Vector128<short> c0 = Vector128.Create((short)f[0]), c1 = Vector128.Create((short)f[1]), c2 = Vector128.Create((short)f[2]), c3 = Vector128.Create((short)f[3]);
        Vector128<short> c4 = Vector128.Create((short)f[4]), c5 = Vector128.Create((short)f[5]), c6 = Vector128.Create((short)f[6]), c7 = Vector128.Create((short)f[7]);
        Vector128<short> b = Vector128.Create((short)bias);
        nint s1 = step, s2 = 2 * s1, s3 = 3 * s1, s4 = 4 * s1, s5 = 5 * s1, s6 = 6 * s1, s7 = 7 * s1;
        for (int y = 0; y < h; y++)
        {
            ref byte row = ref Unsafe.Add(ref src, y * stride);
            ref TDst d = ref Unsafe.Add(ref dst, y * dstStride);
            for (int x = 0; x < w; x += 8)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<short> v = (HevcSamples.Load8(ref s, 0) * c0) + (HevcSamples.Load8(ref s, s1) * c1) + (HevcSamples.Load8(ref s, s2) * c2)
                    + (HevcSamples.Load8(ref s, s3) * c3) + (HevcSamples.Load8(ref s, s4) * c4) + (HevcSamples.Load8(ref s, s5) * c5)
                    + (HevcSamples.Load8(ref s, s6) * c6) + (HevcSamples.Load8(ref s, s7) * c7);
                writer.Write(ref d, x, v - b, w - x);
            }
        }
    }

    /// <summary>As <see cref="Filter4BytesAvx2"/>, 8 samples at a time with 16-bit multiplies.</summary>
    private static void Filter4Bytes128<TDst, TWriter>(ref byte src, int step, int stride, ref TDst dst, int dstStride, int w, int h, int[] f, int bias,
        TWriter writer)
        where TWriter : struct, IWriter<TDst>
    {
        Vector128<short> c0 = Vector128.Create((short)f[0]), c1 = Vector128.Create((short)f[1]), c2 = Vector128.Create((short)f[2]), c3 = Vector128.Create((short)f[3]);
        Vector128<short> b = Vector128.Create((short)bias);
        nint s1 = step, s2 = 2 * s1, s3 = 3 * s1;
        for (int y = 0; y < h; y++)
        {
            ref byte row = ref Unsafe.Add(ref src, y * stride);
            ref TDst d = ref Unsafe.Add(ref dst, y * dstStride);
            for (int x = 0; x < w; x += 8)
            {
                ref byte s = ref Unsafe.Add(ref row, x);
                Vector128<short> v = (HevcSamples.Load8(ref s, 0) * c0) + (HevcSamples.Load8(ref s, s1) * c1) + (HevcSamples.Load8(ref s, s2) * c2)
                    + (HevcSamples.Load8(ref s, s3) * c3);
                writer.Write(ref d, x, v - b, w - x);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> Load256(ref byte s, nint offset) => Unsafe.ReadUnaligned<Vector256<byte>>(ref Unsafe.Add(ref s, offset));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Load128(ref byte s, nint offset) => Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref s, offset));

    /// <summary>Eight bytes in the low half of a vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Load64(ref byte s, nint offset) => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref s, offset))).AsByte();
}
