using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The Richardson-Lucy method (W. H. Richardson, "Bayesian-Based Iterative Method of Image Restoration", JOSA 62(1), 1972;
/// L. B. Lucy, "An iterative technique for the rectification of observed distributions", AJ 79(6), 1974), damped after
/// R. L. White, "Image restoration using the damped Richardson-Lucy method" (SPIE 2198, 1994).
/// </summary>
/// <remarks>
/// <para>
/// Each step blurs the estimate u by the spread, c = h ⊛ u, divides the picture d by it, and multiplies the estimate by that
/// ratio blurred by the mirrored spread: u ← u · (h̃ ⊛ (d / c)). The estimate starts as the picture itself, stays non-negative,
/// and keeps its sum. White's damping holds the ratio toward 1 where the picture and the blurred estimate already agree to
/// within the noise: with U = min(1, (d − c)² / (Tσ)²), the ratio becomes 1 + (d / c − 1) · U^(K−1) (K − (K − 1) U), K =
/// <see cref="DampingPower"/>, T = <see cref="DampingThreshold"/>, so the noise is not fitted.
/// </para>
/// <para>
/// The blurs run directly, not by FFT: a spread that is the product of a row and a column (a Gaussian, a level streak) in two
/// passes, any other by its non-zero shares, on tiles whose margin of <see cref="MarginReaches"/> reaches lets the effect of the
/// tile's edge die away before the kept middle. Past the image and past the tile the planes read mirrored, as Wiener's filter
/// does.
/// </para>
/// </remarks>
internal sealed partial class DeblurOperation
{
    /// <summary>The power K in White's damping.</summary>
    internal const int DampingPower = 10;

    /// <summary>White's threshold T, in noise standard deviations.</summary>
    internal const float DampingThreshold = 0.5f;

    /// <summary>The tile's margin, in reaches of the spread, at least 16.</summary>
    internal const int MarginReaches = 8;

    /// <summary>The widest margin, so the widest spreads still keep a tile of 256 within about 40 MB a thread.</summary>
    internal const int MaxMargin = 192;

    /// <summary>
    /// The most values in one plane: the shared array pool hands out arrays of whole powers of two, so a plane just past one
    /// would take twice the memory. Three planes of 8 MB, 24 MB a thread.
    /// </summary>
    internal const int MaxPlane = 1 << 21;

    private void RunRichardsonLucy<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, double sigma)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Kernel kernel = Kernel.For(_psf);
        int width = input.Source.Width, height = input.Source.Height;
        (int margin, int step) = LucyLayout(_psf.Radius);
        int across = (width + step - 1) / step, down = (height + step - 1) / step;
        float threshold = (float)(DampingThreshold * sigma);
        int iterations = _options.Iterations;
        Chunks.Run(across * down, (long)width * height * 4 * iterations * Math.Max(1, kernel.Cost), input.Context.MaxParallelism, (start, end) =>
        {
            using LucyTile<TPixel> tile = new(input, converter, kernel, step, margin);
            for (int t = start; t < end; t++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                tile.Run(t % across * step, t / across * step, iterations, threshold);
            }
        }, input.CancellationToken);
    }

    /// <summary>The margin of a spread of reach <paramref name="radius"/>, and the kept middle of the widest tile whose planes fit <see cref="MaxPlane"/>.</summary>
    internal static (int Margin, int Step) LucyLayout(int radius)
    {
        int margin = Math.Clamp(MarginReaches * radius, 16, MaxMargin), side = 64;
        while (LucyPlane(side + 8, radius) <= MaxPlane)
        {
            side += 8;
        }

        return (margin, side - (2 * margin));
    }

    /// <summary>The values a plane of a tile <paramref name="side"/> values across and down holds, with its border of <paramref name="pad"/>.</summary>
    internal static int LucyPlane(int side, int pad) => (LucyStride(side, pad) * side) + Vector<float>.Count;

    /// <summary>A plane's row: four values a pixel and the border, padded by a whole vector, so the blurs read and write whole vectors within the row.</summary>
    internal static int LucyStride(int side, int pad) => (((side + (2 * pad)) * 4) + (2 * Vector<float>.Count) - 1) / Vector<float>.Count * Vector<float>.Count;

    /// <summary>A spread as the blurs run it: a row and a column when it is their product, else its non-zero shares.</summary>
    internal sealed class Kernel
    {
        private Kernel(int radius, float[]? row, float[]? column, (int Dx, int Dy, float Weight)[] taps)
        {
            Radius = radius;
            Row = row;
            Column = column;
            Taps = taps;
        }

        /// <summary>Gets the spread's reach: the planes' mirrored border.</summary>
        internal int Radius { get; }

        /// <summary>Gets the shares along x, offsets −Radius to Radius, or <see langword="null"/> when the spread is not separable.</summary>
        internal float[]? Row { get; }

        /// <summary>Gets the shares along y, offsets −Radius to Radius.</summary>
        internal float[]? Column { get; }

        /// <summary>Gets the non-zero shares, when the spread is not separable.</summary>
        internal (int Dx, int Dy, float Weight)[] Taps { get; }

        /// <summary>Gets the multiplications per value of one blur.</summary>
        internal int Cost => Row is not null ? Count(Row) + Count(Column!) : Taps.Length;

        internal static Kernel For(PointSpread psf)
        {
            int r = psf.Radius, n = (2 * r) + 1;
            float[] row = new float[n], column = new float[n];
            float peak = 0;
            for (int y = -r; y <= r; y++)
            {
                for (int x = -r; x <= r; x++)
                {
                    float c = psf[x, y];
                    row[x + r] += c;
                    column[y + r] += c;
                    peak = Math.Max(peak, c);
                }
            }

            bool separable = true;
            List<(int, int, float)> taps = [];
            for (int y = -r; y <= r; y++)
            {
                for (int x = -r; x <= r; x++)
                {
                    float c = psf[x, y];
                    separable &= Math.Abs(c - (row[x + r] * column[y + r])) <= 1e-5f * peak;
                    if (c != 0)
                    {
                        taps.Add((x, y, c));
                    }
                }
            }

            return separable && Count(row) + Count(column) < taps.Count
                ? new Kernel(r, row, column, [])
                : new Kernel(r, null, null, [.. taps]);
        }

        private static int Count(float[] weights)
        {
            int count = 0;
            foreach (float w in weights)
            {
                count += w != 0 ? 1 : 0;
            }

            return count;
        }
    }

    /// <summary>
    /// One thread's planes: the picture and two estimates, the one a step reads and the one it writes, four values a pixel with
    /// mirrored columns past each side; and rings of 2R + 1 rows for what a step passes from row to row, so a step reads each plane
    /// once and the rings stay in the cache.
    /// </summary>
    private sealed class LucyTile<TPixel> : IDisposable
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly OperationInput<TPixel> _input;
        private readonly RowConverter<TPixel> _converter;
        private readonly Kernel _kernel;
        private readonly int _step;
        private readonly int _margin;
        private readonly int _pad;
        private readonly int _ring;
        private readonly int _stride;
        private readonly float[] _picture;
        private float[] _estimate;
        private float[] _next;
        private readonly float[] _blurred;
        private readonly float[] _ratios;
        private readonly float[] _line;
        private readonly float[] _row;
        private readonly int[] _columns;
        private readonly Tap[] _forward;
        private readonly Tap[] _backward;
        private readonly Tap[] _across;
        private readonly Tap[] _acrossBack;
        private readonly Tap[] _down;
        private readonly Tap[] _downBack;
        private readonly nint[] _offsets;
        private readonly Vector<float>[] _weights;
        private int _width;
        private int _height;

        internal LucyTile(OperationInput<TPixel> input, RowConverter<TPixel> converter, Kernel kernel, int step, int margin)
        {
            _input = input;
            _converter = converter;
            _kernel = kernel;
            _step = step;
            _margin = margin;
            _pad = kernel.Radius;
            _ring = (2 * _pad) + 1;
            int side = step + (2 * margin);

            _stride = LucyStride(side, _pad);
            int plane = LucyPlane(side, _pad), ring = (_stride * _ring) + Vector<float>.Count;
            _picture = ArrayPool<float>.Shared.Rent(plane);
            _estimate = ArrayPool<float>.Shared.Rent(plane);
            _next = ArrayPool<float>.Shared.Rent(plane);
            _blurred = kernel.Row is not null ? ArrayPool<float>.Shared.Rent(ring) : [];
            _ratios = ArrayPool<float>.Shared.Rent(ring);
            _line = ArrayPool<float>.Shared.Rent(_stride + Vector<float>.Count);
            _row = ArrayPool<float>.Shared.Rent(side * 4);
            _columns = ArrayPool<int>.Shared.Rent(side);
            if (kernel.Row is null)
            {
                _forward = [.. kernel.Taps.Select(t => new Tap(-t.Dy, -t.Dx * 4, t.Weight))];
                _backward = [.. kernel.Taps.Select(t => new Tap(t.Dy, t.Dx * 4, t.Weight))];
                _across = _acrossBack = _down = _downBack = [];
            }
            else
            {
                _forward = _backward = [];
                _across = Line(kernel.Row, sign: -1, vertical: false);
                _acrossBack = Line(kernel.Row, sign: 1, vertical: false);
                _down = Line(kernel.Column!, sign: -1, vertical: true);
                _downBack = Line(kernel.Column!, sign: 1, vertical: true);
            }

            int taps = Math.Max(Math.Max(_forward.Length, _across.Length), _down.Length);
            _offsets = new nint[taps];
            _weights = new Vector<float>[taps];
        }

        /// <summary>Deblurs the output square whose top-left corner is (<paramref name="x0"/>, <paramref name="y0"/>).</summary>
        internal void Run(int x0, int y0, int iterations, float threshold)
        {
            PixelPlane<TPixel> source = _input.Source;
            int m = _margin, p = _pad, imageWidth = source.Width, imageHeight = source.Height;
            int count = Math.Min(_step, imageWidth - x0), rows = Math.Min(_step, imageHeight - y0);
            _width = count + (2 * m);
            _height = rows + (2 * m);

            // The picture, mirrored past the image; columns lie within one span of the image.
            Span<int> columns = _columns.AsSpan(0, _width);
            int lo = int.MaxValue, hi = int.MinValue;
            for (int tx = 0; tx < _width; tx++)
            {
                int x = Reflect(x0 - m + tx, imageWidth);
                columns[tx] = x;
                lo = Math.Min(lo, x);
                hi = Math.Max(hi, x);
            }

            bool opaque = true;
            Span<float> row = _row.AsSpan(0, (hi - lo + 1) * 4);
            for (int ty = 0; ty < _height; ty++)
            {
                opaque &= LoadFinite(_converter, source.Row(Reflect(y0 - m + ty, imageHeight))[lo..(hi + 1)], row);
                Span<float> target = _picture.AsSpan((ty * _stride) + (p * 4), _width * 4);
                for (int tx = 0; tx < _width; tx++)
                {
                    row.Slice((columns[tx] - lo) * 4, 4).CopyTo(target.Slice(tx * 4, 4));
                }

                Span<float> estimate = _estimate.AsSpan(ty * _stride, _stride);
                target.CopyTo(estimate[(p * 4)..]);
                Mirror(estimate);
            }

            for (int i = 0; i < iterations; i++)
            {
                _input.CancellationToken.ThrowIfCancellationRequested();
                Iterate(threshold);
                (_estimate, _next) = (_next, _estimate);
            }

            for (int ty = 0; ty < rows; ty++)
            {
                Span<float> kept = _estimate.AsSpan(((ty + m) * _stride) + ((m + p) * 4), count * 4);
                _converter.Store(kept, _input.Destination.Row(y0 + ty).Slice(x0, count), opaque);
            }
        }

        public void Dispose()
        {
            ArrayPool<float>.Shared.Return(_picture);
            ArrayPool<float>.Shared.Return(_estimate);
            ArrayPool<float>.Shared.Return(_next);
            if (_blurred.Length > 0)
            {
                ArrayPool<float>.Shared.Return(_blurred);
            }

            ArrayPool<float>.Shared.Return(_ratios);
            ArrayPool<float>.Shared.Return(_line);
            ArrayPool<float>.Shared.Return(_row);
            ArrayPool<int>.Shared.Return(_columns);
        }

        private static Tap[] Line(float[] weights, int sign, bool vertical)
        {
            int r = weights.Length / 2;
            List<Tap> taps = [];
            for (int k = 0; k < weights.Length; k++)
            {
                if (weights[k] != 0)
                {
                    int d = sign * (k - r);
                    taps.Add(vertical ? new Tap(d, 0, weights[k]) : new Tap(0, d * 4, weights[k]));
                }
            }

            return [.. taps];
        }

        /// <summary>
        /// One step, row by row: the blurred estimate and the ratio run 2R rows ahead of the new estimate, which reads the ratios
        /// in the ring around its row.
        /// </summary>
        private void Iterate(float threshold)
        {
            int h = _height, r = _pad;
            bool separable = _kernel.Row is not null;
            Span<float> line = _line.AsSpan(0, _stride);
            for (int t = 0; t < h + (2 * r); t++)
            {
                if (separable && t < h)
                {
                    // The estimate's row blurred along x, into the ring.
                    Gather(_estimate, t, _across, _blurred, (t % _ring) * _stride, multiply: false, rings: false);
                }

                int y = t - r;
                if (y >= 0 && y < h)
                {
                    // The estimate blurred, then the damped ratio of the picture to it, mirrored, then (separable) blurred back along x.
                    if (separable)
                    {
                        Gather(_blurred, y, _down, _line, 0, multiply: false, rings: true);
                    }
                    else
                    {
                        Gather(_estimate, y, _forward, _line, 0, multiply: false, rings: false);
                    }

                    Ratio(line, _picture.AsSpan(y * _stride, _stride), threshold);
                    Mirror(line);
                    if (separable)
                    {
                        Gather(_line, 0, _acrossBack, _ratios, (y % _ring) * _stride, multiply: false, rings: false, single: true);
                    }
                    else
                    {
                        line.CopyTo(_ratios.AsSpan((y % _ring) * _stride, _stride));
                    }
                }

                int z = t - (2 * r);
                if (z >= 0)
                {
                    // The new estimate: the old times the ratios blurred back.
                    _estimate.AsSpan(z * _stride, _stride).CopyTo(_next.AsSpan(z * _stride, _stride));
                    Gather(_ratios, z, separable ? _downBack : _backward, _next, z * _stride, multiply: true, rings: true);
                    Mirror(_next.AsSpan(z * _stride, _stride));
                }
            }
        }

        /// <summary>
        /// Sums the taps of <paramref name="taps"/> around row <paramref name="y"/> of <paramref name="from"/> (a plane, or a ring
        /// when <paramref name="rings"/>, its rows mirrored past the tile) over the tile's columns, into the row at
        /// <paramref name="at"/> of <paramref name="to"/>, or multiplies that row by the sums.
        /// </summary>
        private void Gather(float[] from, int y, Tap[] taps, float[] to, int at, bool multiply, bool rings, bool single = false)
        {
            int start = _pad * 4, length = _width * 4, step = Vector<float>.Count, count = taps.Length;
            Span<nint> offsets = _offsets.AsSpan(0, count);
            Span<Vector<float>> weights = _weights.AsSpan(0, count);
            for (int k = 0; k < count; k++)
            {
                Tap tap = taps[k];
                int row = single ? 0 : Reflect(y + tap.Dy, _height);
                if (rings)
                {
                    row %= _ring;
                }

                offsets[k] = (row * _stride) + start + tap.Dx;
                weights[k] = new Vector<float>(tap.Weight);
            }

            ref float source = ref MemoryMarshal.GetArrayDataReference(from);
            ref float target = ref MemoryMarshal.GetArrayDataReference(to);
            nint first = at + start;
            for (int i = 0; i < length; i += step)
            {
                Vector<float> sum = Vector<float>.Zero;
                for (int k = 0; k < count; k++)
                {
                    sum += weights[k] * Vector.LoadUnsafe(ref source, (nuint)(offsets[k] + i));
                }

                nuint index = (nuint)(first + i);
                if (multiply)
                {
                    sum *= Vector.LoadUnsafe(ref target, index);
                }

                Vector.StoreUnsafe(sum, ref target, index);
            }
        }

        /// <summary>Fills a row's columns past each side of the tile with the row mirrored.</summary>
        private void Mirror(Span<float> line)
        {
            int p = _pad, w = _width;
            for (int x = 0; x < p; x++)
            {
                line.Slice((p + Reflect(x - p, w)) * 4, 4).CopyTo(line.Slice(x * 4, 4));
                int e = p + w + x;
                line.Slice((p + Reflect(e - p, w)) * 4, 4).CopyTo(line.Slice(e * 4, 4));
            }
        }

        /// <summary>Turns the blurred estimate in <paramref name="line"/> into White's damped ratio of the picture to it.</summary>
        private void Ratio(Span<float> line, ReadOnlySpan<float> picture, float threshold)
        {
            int start = _pad * 4, length = _width * 4, step = Vector<float>.Count;
            Vector<float> one = Vector<float>.One, tiny = new(1e-7f), power = new(DampingPower), lower = new(DampingPower - 1);
            Vector<float> scale = new(threshold > 0 ? 1 / (threshold * threshold) : 0);
            bool damped = threshold > 0;
            ref float d0 = ref MemoryMarshal.GetReference(picture);
            ref float c0 = ref MemoryMarshal.GetReference(line);
            for (int i = start; i < start + length; i += step)
            {
                Vector<float> d = Vector.LoadUnsafe(ref d0, (nuint)i), c = Vector.LoadUnsafe(ref c0, (nuint)i);
                Vector<float> ratio = d / Vector.Max(c, tiny);
                if (damped)
                {
                    Vector<float> e = d - c, u = Vector.Min(e * e * scale, one);
                    Vector<float> u2 = u * u, u4 = u2 * u2, u8 = u4 * u4;
                    ratio = one + ((ratio - one) * (u8 * u * (power - (lower * u))));
                }

                Vector.StoreUnsafe(ratio, ref c0, (nuint)i);
            }
        }

        /// <summary>A share: rows down, values across (four a pixel), and its weight.</summary>
        private readonly record struct Tap(int Dy, int Dx, float Weight);
    }
}
