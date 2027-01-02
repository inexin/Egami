using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The exact Gaussian of an opaque image in 16-bit fixed point. The kernel is symmetric, so the two taps at the same distance
/// share a multiply. Weights are in 1/32768ths and add to exactly 1, and values carry 6 bits of fraction through both passes,
/// each product rounded, so the result stays within a level of the float kernel. The arithmetic is whole numbers, the same on
/// every path and at any thread count.
/// </summary>
internal static partial class ByteBlur
{
    /// <summary>The fraction bits a value carries between the passes: 255 × 2^6 twice over still fits 16 bits signed.</summary>
    private const int FixedShift = 6;

    /// <summary>
    /// Blurs <paramref name="source"/> into <paramref name="destination"/> with the symmetric kernel <paramref name="weights"/> on
    /// both axes, edges repeated, or returns <see langword="false"/> having written nothing: for a type that is not whole straight
    /// bytes, or an image with transparency, which keep the float kernel.
    /// </summary>
    internal static bool TryRunFixed<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<TPixel> destination, float[] weights, int maxParallelism, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = Unsafe.SizeOf<TPixel>(), alpha = StoredRows<TPixel>.AlphaByte;
        if (!Supports<TPixel>() || channels > 4 || FixedWeights(weights) is not { } half)
        {
            return false;
        }

        for (int v = 0; v < source.Height && alpha >= 0; v++)
        {
            if (!Opaque(MemoryMarshal.AsBytes(source.Row(v)), channels, alpha))
            {
                return false;
            }
        }

        // Each band reads a radius of rows above and below it, so bands are tall; but every thread needs one.
        int height = source.Height, radius = half.Length - 1;
        int threads = Math.Max(1, maxParallelism);
        int group = (int)Math.Clamp((height + (16L * threads) - 1) / (16L * threads), 1, Math.Max(1, radius));
        RowRunner.Run((height + group - 1) / group, (long)source.Width * channels * group, maxParallelism, (start, end) =>
        {
            FixedBand(source, destination, half, start * group, Math.Min(end * group, height), cancellationToken);
        }, cancellationToken);
        return true;
    }

    /// <summary>
    /// The kernel's center and one side in 1/32768ths, adding with the other side to exactly 32768; <see langword="null"/> when
    /// the center alone would not fit 16 bits.
    /// </summary>
    private static short[]? FixedWeights(float[] weights)
    {
        int radius = weights.Length / 2, rest = 32768;
        short[] half = new short[radius + 1];
        for (int k = 1; k <= radius; k++)
        {
            half[k] = (short)Math.Round(weights[radius + k] * 32768.0);
            rest -= 2 * half[k];
        }

        if (rest > short.MaxValue)
        {
            return null;
        }

        half[0] = (short)rest;
        return half;
    }

    /// <summary>Makes the rows from <paramref name="start"/> to <paramref name="end"/>.</summary>
    private static void FixedBand<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<TPixel> destination, short[] half, int start, int end, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = Unsafe.SizeOf<TPixel>(), width = source.Width, height = source.Height, radius = half.Length - 1;
        int rowLength = width * channels, ringRows = (2 * radius) + 1;

        // Rows are kept a whole number of vectors long, so the last vector of a row needs no tail.
        int stride = (rowLength + 63) & ~63;
        short[] ring = ArrayPool<short>.Shared.Rent(ringRows * stride);
        short[] line = ArrayPool<short>.Shared.Rent(stride + (2 * radius * channels));
        byte[] made = ArrayPool<byte>.Shared.Rent(stride);
        try
        {
            int next = start - radius;
            for (int y = start; y < end; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (; next <= y + radius; next++)
                {
                    FixedLine(MemoryMarshal.AsBytes(source.Row(Math.Clamp(next, 0, height - 1))), line, radius, channels);
                    FixedAcross(line, half, channels, ring.AsSpan(RingSlot(next, ringRows) * stride, stride));
                }

                Span<byte> row = MemoryMarshal.AsBytes(destination.Row(y));
                Span<byte> target = stride == rowLength ? row : made.AsSpan(0, stride);
                FixedDown(ring, stride, ringRows, y, half, target);
                if (stride != rowLength)
                {
                    made.AsSpan(0, rowLength).CopyTo(row);
                }
            }
        }
        finally
        {
            ArrayPool<short>.Shared.Return(ring);
            ArrayPool<short>.Shared.Return(line);
            ArrayPool<byte>.Shared.Return(made);
        }
    }

    private static int RingSlot(int virtualRow, int ringRows) => ((virtualRow % ringRows) + ringRows) % ringRows;

    /// <summary>A row of bytes with <see cref="FixedShift"/> bits of fraction, its end pixels repeated <paramref name="radius"/> times.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FixedLine(ReadOnlySpan<byte> bytes, short[] line, int radius, int channels)
    {
        int lead = radius * channels, length = bytes.Length, i = 0;
        Span<short> middle = line.AsSpan(lead, length);
        ref byte from = ref MemoryMarshal.GetReference(bytes);
        ref short to = ref MemoryMarshal.GetReference(middle);
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= length - 32; i += 32)
            {
                Vector256<byte> v = Vector256.LoadUnsafe(ref from, (nuint)i);
                (Vector256.WidenLower(v).AsInt16() << FixedShift).StoreUnsafe(ref to, (nuint)i);
                (Vector256.WidenUpper(v).AsInt16() << FixedShift).StoreUnsafe(ref to, (nuint)(i + 16));
            }
        }

        for (; i < length; i++)
        {
            middle[i] = (short)(bytes[i] << FixedShift);
        }

        for (int p = 0; p < lead; p++)
        {
            line[p] = middle[p % channels];
            line[lead + length + p] = middle[length - channels + (p % channels)];
        }
    }

    /// <summary>The horizontal pass: <paramref name="output"/>'s value i from the line's values at i + radius·channels ± k·channels.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FixedAcross(short[] line, short[] half, int channels, Span<short> output)
    {
        // The line's values past its last pixel's padding only reach output values past the row, which nothing reads.
        int radius = half.Length - 1, length = output.Length, i = 0;
        ref short center = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(line), radius * channels);
        ref short to = ref MemoryMarshal.GetReference(output);
        int readable = line.Length - (2 * radius * channels);
        if (Avx2.IsSupported)
        {
            Span<Vector256<short>> w = stackalloc Vector256<short>[radius + 1];
            for (int k = 0; k <= radius; k++)
            {
                w[k] = Vector256.Create(half[k]);
            }

            for (; i <= Math.Min(length, readable) - 64; i += 64)
            {
                ref short at = ref Unsafe.Add(ref center, i);
                Vector256<short> a = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref at), w[0]);
                Vector256<short> b = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref at, 16), w[0]);
                Vector256<short> c = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref at, 32), w[0]);
                Vector256<short> d = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref at, 48), w[0]);
                for (int k = 1; k <= radius; k++)
                {
                    ref short before = ref Unsafe.Subtract(ref at, k * channels);
                    ref short after = ref Unsafe.Add(ref at, k * channels);
                    a += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref before) + Vector256.LoadUnsafe(ref after), w[k]);
                    b += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref before, 16) + Vector256.LoadUnsafe(ref after, 16), w[k]);
                    c += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref before, 32) + Vector256.LoadUnsafe(ref after, 32), w[k]);
                    d += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref before, 48) + Vector256.LoadUnsafe(ref after, 48), w[k]);
                }

                a.StoreUnsafe(ref to, (nuint)i);
                b.StoreUnsafe(ref to, (nuint)(i + 16));
                c.StoreUnsafe(ref to, (nuint)(i + 32));
                d.StoreUnsafe(ref to, (nuint)(i + 48));
            }
        }
        else if (Ssse3.IsSupported || AdvSimd.IsSupported)
        {
            for (; i <= Math.Min(length, readable) - 16; i += 16)
            {
                ref short at = ref Unsafe.Add(ref center, i);
                Vector128<short> w = Vector128.Create(half[0]);
                Vector128<short> a = RoundedHigh(Vector128.LoadUnsafe(ref at), w);
                Vector128<short> b = RoundedHigh(Vector128.LoadUnsafe(ref at, 8), w);
                for (int k = 1; k <= radius; k++)
                {
                    w = Vector128.Create(half[k]);
                    ref short before = ref Unsafe.Subtract(ref at, k * channels);
                    ref short after = ref Unsafe.Add(ref at, k * channels);
                    a += RoundedHigh(Vector128.LoadUnsafe(ref before) + Vector128.LoadUnsafe(ref after), w);
                    b += RoundedHigh(Vector128.LoadUnsafe(ref before, 8) + Vector128.LoadUnsafe(ref after, 8), w);
                }

                a.StoreUnsafe(ref to, (nuint)i);
                b.StoreUnsafe(ref to, (nuint)(i + 8));
            }
        }

        for (; i < Math.Min(length, readable); i++)
        {
            ref short at = ref Unsafe.Add(ref center, i);
            int sum = ((at * half[0]) + 0x4000) >> 15;
            for (int k = 1; k <= radius; k++)
            {
                sum += (((Unsafe.Subtract(ref at, k * channels) + Unsafe.Add(ref at, k * channels)) * half[k]) + 0x4000) >> 15;
            }

            output[i] = (short)sum;
        }
    }

    /// <summary>(a × b + 2^14) &gt;&gt; 15 in each lane, on the 128-bit instruction sets.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> RoundedHigh(Vector128<short> a, Vector128<short> b) =>
        Ssse3.IsSupported ? Ssse3.MultiplyHighRoundScale(a, b) : AdvSimd.MultiplyRoundedDoublingSaturateHigh(a, b);

    /// <summary>The vertical pass of row <paramref name="y"/> from the ring, rounded to bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FixedDown(short[] ring, int stride, int ringRows, int y, short[] half, Span<byte> output)
    {
        int radius = half.Length - 1, i = 0;
        Span<nint> rows = stackalloc nint[ringRows];
        for (int k = 0; k < ringRows; k++)
        {
            rows[k] = (nint)RingSlot(y - radius + k, ringRows) * stride;
        }

        ref short from = ref MemoryMarshal.GetArrayDataReference(ring);
        ref byte to = ref MemoryMarshal.GetReference(output);
        ref short weights = ref MemoryMarshal.GetArrayDataReference(half);
        if (Avx2.IsSupported)
        {
            Span<Vector256<short>> w = stackalloc Vector256<short>[radius + 1];
            for (int k = 0; k <= radius; k++)
            {
                w[k] = Vector256.Create(half[k]);
            }

            Vector256<short> round = Vector256.Create((short)(1 << (FixedShift - 1)));
            for (; i <= stride - 64; i += 64)
            {
                ref short at = ref Unsafe.Add(ref from, i);
                ref short middle = ref Unsafe.Add(ref at, rows[radius]);
                Vector256<short> a = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref middle), w[0]);
                Vector256<short> b = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref middle, 16), w[0]);
                Vector256<short> c = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref middle, 32), w[0]);
                Vector256<short> d = Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref middle, 48), w[0]);
                for (int k = 1; k <= radius; k++)
                {
                    ref short above = ref Unsafe.Add(ref at, rows[radius - k]);
                    ref short below = ref Unsafe.Add(ref at, rows[radius + k]);
                    a += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref above) + Vector256.LoadUnsafe(ref below), w[k]);
                    b += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref above, 16) + Vector256.LoadUnsafe(ref below, 16), w[k]);
                    c += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref above, 32) + Vector256.LoadUnsafe(ref below, 32), w[k]);
                    d += Avx2.MultiplyHighRoundScale(Vector256.LoadUnsafe(ref above, 48) + Vector256.LoadUnsafe(ref below, 48), w[k]);
                }

                // Packing works on each 128-bit half, so the middle quarters are swapped back.
                Vector256<byte> first = Avx2.PackUnsignedSaturate((a + round) >>> FixedShift, (b + round) >>> FixedShift);
                Vector256<byte> second = Avx2.PackUnsignedSaturate((c + round) >>> FixedShift, (d + round) >>> FixedShift);
                Avx2.Permute4x64(first.AsInt64(), 0b11_01_10_00).AsByte().StoreUnsafe(ref to, (nuint)i);
                Avx2.Permute4x64(second.AsInt64(), 0b11_01_10_00).AsByte().StoreUnsafe(ref to, (nuint)(i + 32));
            }
        }
        else if (Ssse3.IsSupported || AdvSimd.IsSupported)
        {
            for (; i <= stride - 16; i += 16)
            {
                ref short at = ref Unsafe.Add(ref from, i);
                Vector128<short> w = Vector128.Create(weights);
                Vector128<short> a = RoundedHigh(Vector128.LoadUnsafe(ref Unsafe.Add(ref at, rows[radius])), w);
                Vector128<short> b = RoundedHigh(Vector128.LoadUnsafe(ref Unsafe.Add(ref at, rows[radius]), 8), w);
                for (int k = 1; k <= radius; k++)
                {
                    w = Vector128.Create(Unsafe.Add(ref weights, k));
                    ref short above = ref Unsafe.Add(ref at, rows[radius - k]);
                    ref short below = ref Unsafe.Add(ref at, rows[radius + k]);
                    a += RoundedHigh(Vector128.LoadUnsafe(ref above) + Vector128.LoadUnsafe(ref below), w);
                    b += RoundedHigh(Vector128.LoadUnsafe(ref above, 8) + Vector128.LoadUnsafe(ref below, 8), w);
                }

                Vector128<short> round = Vector128.Create((short)(1 << (FixedShift - 1)));
                Vector128.Narrow(((a + round) >>> FixedShift).AsUInt16(), ((b + round) >>> FixedShift).AsUInt16()).StoreUnsafe(ref to, (nuint)i);
            }
        }

        for (; i < stride; i++)
        {
            ref short at = ref Unsafe.Add(ref from, i);
            int sum = ((Unsafe.Add(ref at, rows[radius]) * weights) + 0x4000) >> 15;
            for (int k = 1; k <= radius; k++)
            {
                sum += (((Unsafe.Add(ref at, rows[radius - k]) + Unsafe.Add(ref at, rows[radius + k])) * Unsafe.Add(ref weights, k)) + 0x4000) >> 15;
            }

            Unsafe.Add(ref to, i) = (byte)Math.Clamp((sum + (1 << (FixedShift - 1))) >> FixedShift, 0, 255);
        }
    }
}
