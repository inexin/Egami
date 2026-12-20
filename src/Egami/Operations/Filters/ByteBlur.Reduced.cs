using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The fast blur at a reduced size, for large σ. Along an axis with factor f (2, 4 or 8) the image is scaled down with a triangle
/// filter of 2f taps over blocks of f pixels, its edge pixels repeated at full size first; the three extended boxes run on that
/// small image with the variance the two resamplings leave over; and it is scaled back up linearly. The result stays within a
/// level of the boxes at full size from the σ of <see cref="ReducedFactor"/> up (measured; block averages alias too much for
/// that). The small image is one float plane per channel. Every small row and every output row is made on its own, so the result
/// is the same at any thread count.
/// </summary>
internal static partial class ByteBlur
{
    /// <summary>The cells before the image's first block: enough that the first cell reads nothing but the edge pixel.</summary>
    private const int LeadCells = 2;

    /// <summary>The cells an axis holds on top of its blocks: <see cref="LeadCells"/> before and after.</summary>
    private const int ExtraCells = 2 * LeadCells;

    /// <summary>
    /// Returns the factor the fast blur scales an axis down by for a Gaussian of <paramref name="sigma"/>: 1 (none), 2, 4 or 8.
    /// Linear light needs a larger σ for each, since its dark values are magnified by the encoding.
    /// </summary>
    internal static int ReducedFactor(double sigma, bool linear)
    {
        if (sigma >= (linear ? 72 : 32))
        {
            return 8;
        }

        if (sigma >= (linear ? 48 : 16))
        {
            return 4;
        }

        return sigma >= (linear ? 24 : 8) ? 2 : 1;
    }

    /// <summary>Returns the passes to run on an axis scaled down by <paramref name="factor"/> for a Gaussian of <paramref name="sigma"/> overall.</summary>
    internal static BoxCascade ReducedCascade(double sigma, int factor)
    {
        if (factor == 1)
        {
            return BoxCascade.For(sigma);
        }

        // The triangle's variance and the linear interpolation's are part of the whole; the boxes make up the rest.
        int[] taps = Taps(factor);
        double total = 0, spread = 0;
        for (int i = 0; i < taps.Length; i++)
        {
            double d = i + 0.5 - factor;
            total += taps[i];
            spread += taps[i] * d * d;
        }

        double removed = (spread / total) + (((factor * factor) - 1) / 12.0);
        return BoxCascade.For(Math.Sqrt((sigma * sigma) - removed) / factor);
    }

    /// <summary>Returns how far past a pixel an axis scaled down by <paramref name="factor"/> reads, with <paramref name="cascade"/> on the small image.</summary>
    internal static int ReducedReach(BoxCascade cascade, int factor) => factor == 1 ? cascade.Reach : (cascade.Reach + 3) * factor;

    /// <summary>The downscaling weights of a factor: 1, 3, ..., 2f − 1, 2f − 1, ..., 1 over 2f taps; a single tap for factor 1.</summary>
    private static int[] Taps(int factor)
    {
        if (factor == 1)
        {
            return [1];
        }

        int[] taps = new int[2 * factor];
        for (int i = 0; i < factor; i++)
        {
            taps[i] = taps[(2 * factor) - 1 - i] = (2 * i) + 1;
        }

        return taps;
    }

    /// <summary>One axis of a reduced blur.</summary>
    internal readonly struct Axis
    {
        internal Axis(int length, int factor)
        {
            Length = length;
            Factor = factor;
            Weights = Taps(factor);
            Cells = ((length + factor - 1) / factor) + ExtraCells;

            // The pixel cell 0's first tap falls on: LeadCells blocks before the image, and the triangle half a block before that.
            First = -(LeadCells * factor) - (factor / 2);
        }

        internal int Length { get; }

        internal int Factor { get; }

        internal int[] Weights { get; }

        internal int Cells { get; }

        internal int First { get; }

        /// <summary>Gets the pixels a line needs to hold every cell's taps, from <see cref="First"/> on.</summary>
        internal int PaddedLength => ((Cells - 1) * Factor) + Weights.Length;

        internal float Total => Weights.Sum();

        /// <summary>Returns the cell before output pixel <paramref name="x"/> and how far it is towards the next one.</summary>
        internal int Cell(int x, out float towardsNext)
        {
            float u = ((x + 0.5f) / Factor) - 0.5f + LeadCells;
            int cell = (int)u;
            towardsNext = u - cell;
            return cell;
        }
    }

    /// <summary>
    /// Blurs <paramref name="source"/> into <paramref name="destination"/> at a reduced size, as <see cref="Run{TPixel}"/> does at
    /// full size; a factor of 1 leaves that axis at full size.
    /// </summary>
    internal static void RunReduced<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<TPixel> destination, double sigmaX, double sigmaY, int factorX, int factorY,
        Colors.LinearCurve? curve, IPixelMemorySource memory, int maxParallelism, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = source.Width, height = source.Height, channels = Unsafe.SizeOf<TPixel>(), alpha = StoredRows<TPixel>.AlphaByte;
        Axis across = new(width, factorX), down = new(height, factorY);
        bool opaque = true;
        for (int v = 0; v < height && alpha >= 0 && opaque; v++)
        {
            opaque = Opaque(MemoryMarshal.AsBytes(source.Row(v)), channels, alpha);
        }

        // An opaque image's alpha stays 255, so it needs no plane; a lone alpha channel is what is blurred.
        int skip = opaque && channels > 1 ? alpha : -1;
        bool premultiply = !opaque && channels > 1;
        PixelPlane<GrayF32>?[] planes = new PixelPlane<GrayF32>?[channels];
        try
        {
            for (int c = 0; c < channels; c++)
            {
                if (c != skip)
                {
                    planes[c] = PixelPlane.Allocate<GrayF32>(across.Cells, down.Cells, memory);
                }
            }

            float[]? linear = curve?.LinearFrom8Times255;
            long bytes = (long)width * height * channels;
            Chunks.Run(down.Cells, bytes, maxParallelism, (start, end) =>
            {
                if (linear is null && !premultiply)
                {
                    DownBytes(source, planes, across, down, start, end, cancellationToken);
                }
                else
                {
                    DownFloats(source, planes, across, down, linear, premultiply ? alpha : -1, start, end, cancellationToken);
                }
            }, cancellationToken);

            BoxCascade x = ReducedCascade(sigmaX, factorX), y = ReducedCascade(sigmaY, factorY);
            foreach (PixelPlane<GrayF32>? plane in planes)
            {
                if (plane is not null)
                {
                    Run(plane, x, y, maxParallelism, cancellationToken);
                }
            }

            Chunks.Run(height, bytes, maxParallelism, (start, end) =>
            {
                Upscaler up = new(planes, across, down);
                try
                {
                    float[] interleaved = ArrayPool<float>.Shared.Rent(width * channels);
                    bool pack = curve is null && opaque && channels == 4;
                    try
                    {
                        for (int row = start; row < end; row++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            up.Make(row);
                            Span<byte> target = MemoryMarshal.AsBytes(destination.Row(row));
                            if (pack)
                            {
                                up.Pack(target, alpha);
                                continue;
                            }

                            Span<float> values = interleaved.AsSpan(0, width * channels);
                            up.Interleave(values);
                            if (curve is null)
                            {
                                Narrow(values, target, channels, opaque ? -1 : alpha, alpha);
                            }
                            else
                            {
                                Encode(values, target, channels, opaque ? -1 : alpha, alpha, curve);
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(interleaved);
                    }
                }
                finally
                {
                    up.Dispose();
                }
            }, cancellationToken);

        }
        finally
        {
            foreach (PixelPlane<GrayF32>? plane in planes)
            {
                plane?.Dispose();
            }
        }
    }

    /// <summary>Blurs a float plane of one value per pixel in place at a reduced size (DropShadow's alpha).</summary>
    internal static void RunReduced(
        PixelPlane<GrayF32> plane, double sigmaX, double sigmaY, int factorX, int factorY, IPixelMemorySource memory,
        int maxParallelism, CancellationToken cancellationToken)
    {
        using ReducedAlpha reduced = Reduce(plane, null, plane.Width, plane.Height, sigmaX, sigmaY, factorX, factorY, memory, maxParallelism, cancellationToken);
        Chunks.Run(plane.Height, (long)plane.Width * plane.Height * 4, maxParallelism, (start, end) =>
        {
            Upscaler up = reduced.Reader();
            try
            {
                for (int row = start; row < end; row++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    up.Make(row);
                    up.Channel(0).CopyTo(MemoryMarshal.Cast<GrayF32, float>(plane.Row(row)));
                }
            }
            finally
            {
                up.Dispose();
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Scales a plane of <paramref name="width"/> × <paramref name="height"/> down and blurs it: the rows of
    /// <paramref name="plane"/>, or those <paramref name="filler"/> makes, so that no plane at full size is needed.
    /// </summary>
    internal static ReducedAlpha Reduce(
        PixelPlane<GrayF32>? plane, BandFiller? filler, int width, int height, double sigmaX, double sigmaY, int factorX, int factorY,
        IPixelMemorySource memory, int maxParallelism, CancellationToken cancellationToken)
    {
        Axis across = new(width, factorX), down = new(height, factorY);
        PixelPlane<GrayF32> small = PixelPlane.Allocate<GrayF32>(across.Cells, down.Cells, memory);
        try
        {
            PixelPlane<GrayF32>?[] planes = [small];
            Chunks.Run(down.Cells, (long)width * height * 4, maxParallelism, (start, end) =>
            {
                int slots = down.Weights.Length;
                int[] held = new int[slots];
                held.AsSpan().Fill(-1);
                float[] rows = ArrayPool<float>.Shared.Rent(filler is null ? 1 : slots * width);
                float[] sum = ArrayPool<float>.Shared.Rent(width);
                float[] line = ArrayPool<float>.Shared.Rent(across.PaddedLength);
                try
                {
                    float norm = 1 / (across.Total * down.Total);
                    for (int cell = start; cell < end; cell++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        sum.AsSpan(0, width).Clear();
                        int top = (cell * down.Factor) + down.First;
                        for (int j = 0; j < slots; j++)
                        {
                            int v = Math.Clamp(top + j, 0, height - 1);
                            if (filler is null)
                            {
                                Accumulate(MemoryMarshal.Cast<GrayF32, float>(plane!.Row(v)), down.Weights[j], sum.AsSpan(0, width));
                                continue;
                            }

                            int slot = v % slots;
                            if (held[slot] != v)
                            {
                                // The missing rows from v on, as many as the ring holds in one piece and the taps still reach.
                                int count = Math.Max(1, Math.Min(Math.Min(slots - slot, height - v), top + slots - v));
                                filler.Fill(v, count, rows.AsSpan(slot * width, count * width), width, height);
                                for (int k = 0; k < count; k++)
                                {
                                    held[slot + k] = v + k;
                                }
                            }

                            Accumulate(rows.AsSpan(slot * width, width), down.Weights[j], sum.AsSpan(0, width));
                        }

                        AcrossFloats(sum.AsSpan(0, width), line, planes, across, cell, norm);
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(rows);
                    ArrayPool<float>.Shared.Return(sum);
                    ArrayPool<float>.Shared.Return(line);
                }
            }, cancellationToken);

            Run(small, ReducedCascade(sigmaX, factorX), ReducedCascade(sigmaY, factorY), maxParallelism, cancellationToken);
            return new ReducedAlpha(planes, across, down);
        }
        catch
        {
            small.Dispose();
            throw;
        }
    }

    /// <summary>A blurred plane held at its reduced size; each thread scales the rows it needs with its own <see cref="Upscaler"/>.</summary>
    internal sealed class ReducedAlpha : IDisposable
    {
        private readonly PixelPlane<GrayF32>?[] _planes;
        private readonly Axis _across;
        private readonly Axis _down;

        internal ReducedAlpha(PixelPlane<GrayF32>?[] planes, Axis across, Axis down)
        {
            _planes = planes;
            _across = across;
            _down = down;
        }

        internal Upscaler Reader() => new(_planes, _across, _down);

        public void Dispose() => _planes[0]!.Dispose();
    }

    /// <summary>Makes small rows from bytes that need no premultiplying and no curve: the taps down sum exactly in 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DownBytes<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<GrayF32>?[] planes, Axis across, Axis down, int start, int end, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = planes.Length, rowBytes = across.Length * channels, height = down.Length;
        ushort[] sum = ArrayPool<ushort>.Shared.Rent(rowBytes);
        ushort[] line = ArrayPool<ushort>.Shared.Rent((across.PaddedLength * channels) + Vector128<ushort>.Count);
        try
        {
            float norm = 1 / (across.Total * down.Total);
            for (int cell = start; cell < end; cell++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sum.AsSpan(0, rowBytes).Clear();
                for (int j = 0; j < down.Weights.Length; j++)
                {
                    // 255 × the taps' total, at most 128, fits 16 bits.
                    int v = Math.Clamp((cell * down.Factor) + down.First + j, 0, height - 1);
                    AccumulateBytes(MemoryMarshal.AsBytes(source.Row(v)), (ushort)down.Weights[j], sum.AsSpan(0, rowBytes));
                }

                Pad<ushort>(sum.AsSpan(0, rowBytes), line, across, channels);
                AcrossWords(line, planes, across, cell, norm);
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(sum);
            ArrayPool<ushort>.Shared.Return(line);
        }
    }

    /// <summary>
    /// Makes small rows through floats: colors decoded by <paramref name="linear"/> when there is one, and premultiplied by the
    /// alpha channel <paramref name="alpha"/> unless it is −1. Each source row converts once, kept while the taps reach it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DownFloats<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<GrayF32>?[] planes, Axis across, Axis down, float[]? linear, int alpha, int start, int end,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = planes.Length, length = across.Length * channels, height = down.Length, slots = down.Weights.Length;
        int alphaByte = StoredRows<TPixel>.AlphaByte;
        float[] rows = ArrayPool<float>.Shared.Rent(slots * length);
        int[] held = new int[slots];
        held.AsSpan().Fill(-1);
        float[] sum = ArrayPool<float>.Shared.Rent(length);
        float[] line = ArrayPool<float>.Shared.Rent(across.PaddedLength * channels);
        try
        {
            float norm = 1 / (across.Total * down.Total);
            for (int cell = start; cell < end; cell++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sum.AsSpan(0, length).Clear();
                for (int j = 0; j < slots; j++)
                {
                    int v = Math.Clamp((cell * down.Factor) + down.First + j, 0, height - 1);
                    Span<float> row = rows.AsSpan((v % slots) * length, length);
                    if (held[v % slots] != v)
                    {
                        Convert(MemoryMarshal.AsBytes(source.Row(v)), row, channels, alphaByte, alpha >= 0, linear);
                        held[v % slots] = v;
                    }

                    Accumulate(row, down.Weights[j], sum.AsSpan(0, length));
                }

                AcrossFloats(sum.AsSpan(0, length), line, planes, across, cell, norm);
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rows);
            ArrayPool<float>.Shared.Return(sum);
            ArrayPool<float>.Shared.Return(line);
        }
    }

    /// <summary>A row of bytes as floats of 0..255: colors through <paramref name="linear"/> and times alpha, as asked.</summary>
    private static void Convert(ReadOnlySpan<byte> bytes, Span<float> values, int channels, int alpha, bool premultiply, float[]? linear)
    {
        for (int p = 0; p + channels <= bytes.Length; p += channels)
        {
            float share = premultiply ? bytes[p + alpha] * (1f / 255) : 1;
            for (int c = 0; c < channels; c++)
            {
                int b = bytes[p + c];
                values[p + c] = c == alpha ? b : (linear is null ? b : linear[b]) * share;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AccumulateBytes(ReadOnlySpan<byte> row, ushort weight, Span<ushort> sum)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            Vector<ushort> w = new(weight);
            ref byte from = ref MemoryMarshal.GetReference(row);
            ref ushort to = ref MemoryMarshal.GetReference(sum);
            for (int end = Math.Min(row.Length, sum.Length) - Vector<byte>.Count; i <= end; i += Vector<byte>.Count)
            {
                Vector.Widen(Vector.LoadUnsafe(ref from, (nuint)i), out Vector<ushort> low, out Vector<ushort> high);
                nuint second = (nuint)(i + Vector<ushort>.Count);
                (Vector.LoadUnsafe(ref to, (nuint)i) + (low * w)).StoreUnsafe(ref to, (nuint)i);
                (Vector.LoadUnsafe(ref to, second) + (high * w)).StoreUnsafe(ref to, second);
            }
        }

        for (; i < sum.Length; i++)
        {
            sum[i] += (ushort)(row[i] * weight);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Accumulate(ReadOnlySpan<float> row, float weight, Span<float> sum)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            Vector<float> w = new(weight);
            ref float from = ref MemoryMarshal.GetReference(row);
            ref float to = ref MemoryMarshal.GetReference(sum);
            for (int end = Math.Min(row.Length, sum.Length) - Vector<float>.Count; i <= end; i += Vector<float>.Count)
            {
                (Vector.LoadUnsafe(ref to, (nuint)i) + (Vector.LoadUnsafe(ref from, (nuint)i) * w)).StoreUnsafe(ref to, (nuint)i);
            }
        }

        for (; i < sum.Length; i++)
        {
            sum[i] += row[i] * weight;
        }
    }

    /// <summary>Lays a row out from the first tap of cell 0 to the last of the last cell, repeating its end pixels.</summary>
    private static void Pad<T>(ReadOnlySpan<T> row, Span<T> line, Axis axis, int channels)
        where T : unmanaged
    {
        int lead = -axis.First, total = axis.PaddedLength, width = axis.Length;
        row.CopyTo(line[(lead * channels)..]);
        for (int i = 0; i < lead; i++)
        {
            row[..channels].CopyTo(line[(i * channels)..]);
        }

        for (int i = lead + width; i < total; i++)
        {
            row[((width - 1) * channels)..].CopyTo(line[(i * channels)..]);
        }
    }

    /// <summary>
    /// The taps across every planed channel of a padded line of 16-bit sums, into the small rows <paramref name="cell"/>: with
    /// three or four channels a pixel's channels are weighed as one vector. The line reads a value past its last pixel.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AcrossWords(ushort[] line, PixelPlane<GrayF32>?[] planes, Axis across, int cell, float norm)
    {
        int channels = planes.Length, factor = across.Factor;
        int[] weights = across.Weights;
        if (channels >= 3 && Vector128.IsHardwareAccelerated && ((across.PaddedLength - 1) * channels) + 8 <= line.Length)
        {
            Span<float> c0 = Target(planes[0], cell), c1 = Target(planes[1], cell), c2 = Target(planes[2], cell);
            Span<float> c3 = channels > 3 ? Target(planes[3], cell) : default;
            ref ushort from = ref MemoryMarshal.GetArrayDataReference(line);
            Vector128<float> scale = Vector128.Create(norm);
            for (int x = 0; x < across.Cells; x++)
            {
                nuint at = (nuint)(x * factor * channels);
                Vector128<int> total = Vector128<int>.Zero;
                for (int i = 0; i < weights.Length; i++)
                {
                    Vector128<ushort> pixel = Vector128.LoadUnsafe(ref from, at + (nuint)(i * channels));
                    total += Vector128.WidenLower(pixel).AsInt32() * Vector128.Create(weights[i]);
                }

                Vector128<float> made = Vector128.ConvertToSingle(total) * scale;
                if (!c0.IsEmpty)
                {
                    c0[x] = made.GetElement(0);
                }

                if (!c1.IsEmpty)
                {
                    c1[x] = made.GetElement(1);
                }

                if (!c2.IsEmpty)
                {
                    c2[x] = made.GetElement(2);
                }

                if (!c3.IsEmpty)
                {
                    c3[x] = made.GetElement(3);
                }
            }

            return;
        }

        for (int c = 0; c < channels; c++)
        {
            Span<float> target = Target(planes[c], cell);
            for (int x = 0; x < target.Length; x++)
            {
                int at = (x * factor * channels) + c, sum = 0;
                for (int i = 0; i < weights.Length; i++)
                {
                    sum += line[at + (i * channels)] * weights[i];
                }

                target[x] = sum * norm;
            }
        }
    }

    /// <summary>Row <paramref name="cell"/> of a channel's small plane; empty for a channel without one.</summary>
    private static Span<float> Target(PixelPlane<GrayF32>? plane, int cell) =>
        plane is null ? default : MemoryMarshal.Cast<GrayF32, float>(plane.Row(cell));

    /// <summary>The taps across every planed channel of a row of float sums, into the small rows <paramref name="cell"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AcrossFloats(ReadOnlySpan<float> sum, float[] line, PixelPlane<GrayF32>?[] planes, Axis across, int cell, float norm)
    {
        int channels = planes.Length, factor = across.Factor;
        Pad<float>(sum, line, across, channels);
        int[] weights = across.Weights;
        if (channels == 1 && factor > 1 && Vector128.IsHardwareAccelerated)
        {
            // Four taps at a time: 2f of them is a multiple of four.
            Span<float> target = Target(planes[0], cell);
            Span<Vector128<float>> taps = stackalloc Vector128<float>[weights.Length / 4];
            for (int i = 0; i < taps.Length; i++)
            {
                taps[i] = Vector128.Create(weights[4 * i], weights[(4 * i) + 1], weights[(4 * i) + 2], (float)weights[(4 * i) + 3]);
            }

            for (int x = 0; x < target.Length; x++)
            {
                Vector128<float> total = Vector128<float>.Zero;
                for (int i = 0; i < taps.Length; i++)
                {
                    total += Vector128.Create(line.AsSpan((x * factor) + (4 * i), 4)) * taps[i];
                }

                target[x] = Vector128.Sum(total) * norm;
            }

            return;
        }

        for (int c = 0; c < channels; c++)
        {
            Span<float> target = Target(planes[c], cell);
            for (int x = 0; x < target.Length; x++)
            {
                int at = (x * factor * channels) + c;
                float total = 0;
                for (int i = 0; i < weights.Length; i++)
                {
                    total += line[at + (i * channels)] * weights[i];
                }

                target[x] = total * norm;
            }
        }
    }

    /// <summary>One thread's scaling up: for an output row, each planed channel blended between two small rows, then across.</summary>
    internal struct Upscaler : IDisposable
    {
        private readonly PixelPlane<GrayF32>?[] _planes;
        private readonly Axis _across;
        private readonly Axis _down;
        private readonly float[] _line;
        private readonly float[] _values;
        private readonly int _stride;
        private readonly Vector256<int> _cells8;
        private readonly Vector256<float> _weights8;
        private readonly Vector128<int> _cells4;
        private readonly Vector128<float> _weights4;

        internal Upscaler(PixelPlane<GrayF32>?[] planes, Axis across, Axis down)
        {
            _planes = planes;
            _across = across;
            _down = down;
            _stride = across.Length;
            _line = ArrayPool<float>.Shared.Rent(across.Cells + 8);
            _values = ArrayPool<float>.Shared.Rent(planes.Length * across.Length);

            // A run of eight output pixels starts a whole number of blocks on, since 8 is a multiple of every factor: its cells,
            // counted from the first pixel's, and its weights are the same for every run.
            Span<int> cells = stackalloc int[8];
            Span<float> weights = stackalloc float[8];
            int first = across.Cell(0, out _);
            for (int k = 0; k < 8; k++)
            {
                cells[k] = across.Cell(k, out weights[k]) - first;
            }

            _cells8 = Vector256.Create<int>(cells);
            _weights8 = Vector256.Create<float>(weights);

            // Four pixels start a whole number of blocks on for factors 1, 2 and 4; a factor of 8 has its second run half a block on,
            // so the 128-bit path steps eight pixels with the two halves.
            _cells4 = _cells8.GetLower();
            _weights4 = _weights8.GetLower();
        }

        /// <summary>Gets channel <paramref name="channel"/>'s values of the last row made.</summary>
        internal readonly Span<float> Channel(int channel) => _values.AsSpan(channel * _stride, _stride);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal readonly void Make(int row)
        {
            int cell = _down.Cell(row, out float towards);
            for (int c = 0; c < _planes.Length; c++)
            {
                if (_planes[c] is not { } plane)
                {
                    Channel(c).Clear();
                    continue;
                }

                ReadOnlySpan<float> above = MemoryMarshal.Cast<GrayF32, float>(plane.Row(cell));
                ReadOnlySpan<float> below = MemoryMarshal.Cast<GrayF32, float>(plane.Row(cell + 1));
                Span<float> line = _line.AsSpan(0, _across.Cells + 8);
                int i = 0;
                if (Vector.IsHardwareAccelerated)
                {
                    Vector<float> w = new(towards);
                    for (; i <= above.Length - Vector<float>.Count; i += Vector<float>.Count)
                    {
                        Vector<float> a = new(above[i..]);
                        (a + ((new Vector<float>(below[i..]) - a) * w)).CopyTo(line[i..]);
                    }
                }

                for (; i < above.Length; i++)
                {
                    line[i] = above[i] + ((below[i] - above[i]) * towards);
                }

                line[above.Length..].Clear();
                Spread(line, Channel(c));
            }
        }

        /// <summary>Blends each output pixel from the two cells of <paramref name="line"/> around it.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private readonly void Spread(ReadOnlySpan<float> line, Span<float> target)
        {
            int x = 0, factor = _across.Factor, first = _across.Cell(0, out _);
            if (Vector256.IsHardwareAccelerated)
            {
                ref float from = ref MemoryMarshal.GetReference(line);
                ref float to = ref MemoryMarshal.GetReference(target);
                Vector256<int> next = _cells8 + Vector256<int>.One;
                int shift = BitOperations.Log2((uint)factor);
                for (; x <= target.Length - 8; x += 8)
                {
                    Vector256<float> cells = Vector256.LoadUnsafe(ref from, (nuint)(first + (x >> shift)));
                    Vector256<float> a, b;
                    if (Avx2.IsSupported)
                    {
                        a = Avx2.PermuteVar8x32(cells, _cells8);
                        b = Avx2.PermuteVar8x32(cells, next);
                    }
                    else
                    {
                        a = Vector256.Shuffle(cells, _cells8);
                        b = Vector256.Shuffle(cells, next);
                    }

                    (a + ((b - a) * _weights8)).StoreUnsafe(ref to, (nuint)x);
                }
            }
            else if (Vector128.IsHardwareAccelerated && factor < 8)
            {
                ref float from = ref MemoryMarshal.GetReference(line);
                ref float to = ref MemoryMarshal.GetReference(target);
                Vector128<int> next = _cells4 + Vector128<int>.One;
                for (; x <= target.Length - 4; x += 4)
                {
                    Vector128<float> cells = Vector128.LoadUnsafe(ref from, (nuint)(first + (x / factor)));
                    Vector128<float> a = Vector128.Shuffle(cells, _cells4), b = Vector128.Shuffle(cells, next);
                    (a + ((b - a) * _weights4)).StoreUnsafe(ref to, (nuint)x);
                }
            }

            for (; x < target.Length; x++)
            {
                int cell = _across.Cell(x, out float towards);
                target[x] = line[cell] + ((line[cell + 1] - line[cell]) * towards);
            }
        }

        /// <summary>Puts the channels of the last row made side by side.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal readonly void Interleave(Span<float> pixels)
        {
            int channels = _planes.Length;
            for (int c = 0; c < channels; c++)
            {
                ReadOnlySpan<float> values = Channel(c);
                for (int x = 0; x < values.Length; x++)
                {
                    pixels[(x * channels) + c] = values[x];
                }
            }
        }

        /// <summary>Rounds the three color channels of an opaque four-byte row straight into its bytes, alpha 255.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal readonly void Pack(Span<byte> row, int alpha)
        {
            // The alpha channel was not planed: its values are zero, and its byte is set.
            Span<uint> pixels = MemoryMarshal.Cast<byte, uint>(row);
            uint set = 0xFFu << (alpha * 8);
            ReadOnlySpan<float> c0 = Channel(0), c1 = Channel(1), c2 = Channel(2), c3 = Channel(3);
            int x = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<uint> bits = Vector256.Create(set);
                for (; x <= pixels.Length - 8; x += 8)
                {
                    Vector256<int> a = Round(Vector256.Create(c0[x..])), b = Round(Vector256.Create(c1[x..]));
                    Vector256<int> c = Round(Vector256.Create(c2[x..])), d = Round(Vector256.Create(c3[x..]));
                    Vector256<uint> packed = (a | (b << 8) | (c << 16) | (d << 24)).AsUInt32() | bits;
                    packed.CopyTo(pixels[x..]);
                }
            }
            else if (Vector128.IsHardwareAccelerated)
            {
                Vector128<uint> bits = Vector128.Create(set);
                for (; x <= pixels.Length - 4; x += 4)
                {
                    Vector128<int> a = Round(Vector128.Create(c0[x..])), b = Round(Vector128.Create(c1[x..]));
                    Vector128<int> c = Round(Vector128.Create(c2[x..])), d = Round(Vector128.Create(c3[x..]));
                    Vector128<uint> packed = (a | (b << 8) | (c << 16) | (d << 24)).AsUInt32() | bits;
                    packed.CopyTo(pixels[x..]);
                }
            }

            for (; x < pixels.Length; x++)
            {
                pixels[x] = (uint)(Round(c0[x]) | (Round(c1[x]) << 8) | (Round(c2[x]) << 16) | (Round(c3[x]) << 24)) | set;
            }
        }

        public readonly void Dispose()
        {
            // A default one, never made, holds nothing.
            if (_line is not null)
            {
                ArrayPool<float>.Shared.Return(_line);
                ArrayPool<float>.Shared.Return(_values);
            }
        }
    }
}
