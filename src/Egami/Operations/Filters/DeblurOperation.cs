using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Operations.Geometry;
using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// Undoes a blur of known point spread by Wiener's filter (N. Wiener, "Extrapolation, Interpolation, and Smoothing of Stationary
/// Time Series", 1949), run by FFT on overlapping tiles: each N × N tile is transformed, multiplied by
/// conj(H) / (|H|² + Sn / Sx) and transformed back, and its middle is kept.
/// </summary>
/// <remarks>
/// <para>
/// The picture's spectrum is modeled as falling as 1 / f², Sx = a / ω² with ω² = 4 sin²(πu / N) + 4 sin²(πv / N), the
/// discrete gradient's response, and the noise as white, Sn = σ². Under that model a picture's mean squared gradient is
/// a · Σh² + 4σ² (Parseval), so a comes from the blurred picture's own gradient energy without a transform, and the filter is
/// conj(H) / (|H|² + c · (σ² / a) · ω²), with c = <see cref="Regularization"/>: the textbook filter with a gradient penalty whose weight the picture sets. σ is given, or
/// measured by J. Immerkær's "Fast Noise Variance Estimation" (Computer Vision and Image Understanding 64(2), 1996): the mean
/// absolute response to the 3 × 3 mask that is the difference of two Laplacians, times √(π / 2) / 6.
/// </para>
/// <para>
/// Past the image the tile reads the image mirrored, which a blur that is its own mirror image leaves consistent. For any other
/// blur, such as a streak at an angle, the mirrored picture is not one the blur could have made, and the step at the border
/// would ring through the whole picture; so near the image's edges the tile blends, over twice the blur's reach, from the
/// picture toward the picture blurred once more by the same spread, which deconvolves to itself (an edge taper). Every tile's outer band then fades toward the tile's mean, so the transform, which wraps the tile around, meets
/// no step at its edges. The band is eight times the blur's reach, as a blur with zeros in its spectrum (a streak or a disc)
/// spreads the error a step leaves over long distances (six for a blur that is its own mirror image), and the margin between it and the kept middle is four more reaches.
/// Tiles are 64 to 1024 on a side, whichever costs least for the picture, and are laid out from its corner, so the result is
/// the same on one thread and many. Two channels share each complex transform, red with green and blue with alpha, on
/// premultiplied values; two opaque tiles share the blues' transform instead.
/// </para>
/// </remarks>
internal sealed partial class DeblurOperation : IRasterOperation, INeedsNewPlane, ILinearLight, Scopes.INeighbourhoodStep
{
    /// <summary>The largest tile: 1024 values on a side, six planes, 24 MB per thread.</summary>
    internal const int MaxTile = 1024;

    /// <summary>
    /// How much more the filter holds back than the 1 / f² model asks: photographs' spectra fall faster than 1 / f² at high
    /// frequencies, where the model would credit them with detail they don't have; 2 gave the best mean PSNR over Kodak's
    /// photographs blurred by Gaussians, discs and streaks.
    /// </summary>
    internal const double Regularization = 2;

    /// <summary>The least noise the filter assumes, in the working space's 0..1 units, so a clean picture still has a finite filter.</summary>
    internal const float NoiseFloor = 2e-4f;

    /// <summary>The rows measured together, so the sums add up in the same order at any thread count.</summary>
    private const int Band = 32;

    private readonly PointSpread _psf;
    private readonly DeblurOptions _options;
    private readonly Colors.LinearCurve? _curve;

    internal DeblurOperation(PointSpread psf, DeblurOptions options, Colors.LinearCurve? curve = null)
    {
        _psf = psf;
        _options = options;
        _curve = curve;
    }

    public bool UsesLinearLight => _options.ColorSpace == ColorSpace.Linear;

    /// <summary>Gets <see langword="null"/>: the filter is set from the whole picture, so a scope runs it on the whole image.</summary>
    public (int X, int Y)? Reach => null;

    public IRasterOperation WithCurve(Colors.LinearCurve curve) => new DeblurOperation(_psf, _options, curve);

    public bool NeedsNewPlane(Size input) => true;

    public Size OutputSize(Size input) => input;

    /// <summary>Mirrors <paramref name="i"/> into 0 .. <paramref name="size"/> − 1, repeating the edge pixel: c b a | a b c | c b a.</summary>
    internal static int Reflect(int i, int size)
    {
        int period = 2 * size, m = i % period;
        if (m < 0)
        {
            m += period;
        }

        return m < size ? m : period - 1 - m;
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Colors.LinearCurve? curve = UsesLinearLight ? _curve ?? Colors.LinearCurve.Srgb : null;
        RowConverter<TPixel> converter = new(curve);
        int width = input.Source.Width, height = input.Source.Height;
        Statistics stats = Statistics.Measure(input, converter, curve, measureNoise: _options.Noise is null);
        double sigma = _options.Noise is float given ? given * stats.NoiseScale : stats.Noise;
        sigma = Math.Max(sigma, NoiseFloor);
        if (_options.Method == DeblurMethod.RichardsonLucy)
        {
            RunRichardsonLucy(input, converter, sigma);
            return;
        }

        bool symmetric = IsMirrorSymmetric(_psf);
        TileLayout layout = TileLayout.For(_psf.Radius, width, height, symmetric);
        double squares = 0;
        foreach (float c in _psf.Cells)
        {
            squares += (double)c * c;
        }

        // The sharp picture's share of the gradient energy; at least a tenth of it, so noise given larger than the picture's own
        // detail holds the filter back rather than flattening the picture to its mean.
        double a = Math.Max(Math.Max(stats.Gradient - (4 * sigma * sigma), stats.Gradient / 10) / squares, 1e-10);
        using Spectrum spectrum = Spectrum.Wiener(_psf, layout.Size, Regularization * sigma * sigma / a);
        int edge = symmetric ? 0 : Math.Max(4, 2 * _psf.Radius);
        int step = layout.Step, across = (width + step - 1) / step, down = (height + step - 1) / step;
        // Tiles in pairs, the same pairs on any number of threads.
        int tiles = across * down;
        Chunks.Run((tiles + 1) / 2, (long)width * height * 64, input.Context.MaxParallelism, (start, end) =>
        {
            using Tile<TPixel> tile = new(input, converter, layout, spectrum, edge);
            for (int pair = start; pair < end; pair++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                int t = 2 * pair, u = t + 1;
                tile.Run(t % across * step, t / across * step, u < tiles ? u % across * step : -1, u / across * step);
            }
        }, input.CancellationToken);
    }

    /// <summary>
    /// Loads a row with NaN and infinite float samples read as 0, so one of them reaches only the tiles that read it and does not
    /// enter the whole picture's statistics.
    /// </summary>
    private static bool LoadFinite<TPixel>(RowConverter<TPixel> converter, ReadOnlySpan<TPixel> source, Span<float> values)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        bool opaque = converter.Load(source, values);
        if (RowConverter<TPixel>.Floating)
        {
            Span<float> row = values[..(source.Length * 4)];
            for (int i = 0; i < row.Length; i++)
            {
                if (!float.IsFinite(row[i]))
                {
                    row[i] = 0;
                }
            }
        }

        return opaque;
    }

    /// <summary>Whether the spread is its own mirror image left to right and top to bottom, so a mirrored picture is one it could have blurred.</summary>
    internal static bool IsMirrorSymmetric(PointSpread psf)
    {
        int r = psf.Radius;
        for (int y = -r; y <= r; y++)
        {
            for (int x = -r; x <= r; x++)
            {
                float c = psf[x, y];
                if (Math.Abs(c - psf[-x, y]) > 1e-6f || Math.Abs(c - psf[x, -y]) > 1e-6f)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Complex products of two pairs of planes with one spectrum, in place.</summary>
    internal static void Multiply(Span<float> re, Span<float> im, ReadOnlySpan<float> kr, ReadOnlySpan<float> ki)
    {
        Span<Vector<float>> vr = MemoryMarshal.Cast<float, Vector<float>>(re);
        Span<Vector<float>> vi = MemoryMarshal.Cast<float, Vector<float>>(im);
        ReadOnlySpan<Vector<float>> wr = MemoryMarshal.Cast<float, Vector<float>>(kr);
        ReadOnlySpan<Vector<float>> wi = MemoryMarshal.Cast<float, Vector<float>>(ki);
        for (int i = 0; i < vr.Length; i++)
        {
            Vector<float> a = vr[i], b = vi[i];
            vr[i] = (a * wr[i]) - (b * wi[i]);
            vi[i] = (a * wi[i]) + (b * wr[i]);
        }

        for (int i = vr.Length * Vector<float>.Count; i < re.Length; i++)
        {
            float a = re[i], b = im[i];
            re[i] = (a * kr[i]) - (b * ki[i]);
            im[i] = (a * ki[i]) + (b * kr[i]);
        }
    }

    /// <summary>
    /// The tiles: <see cref="Size"/> on a side; the outer <see cref="Taper"/> values fade toward the tile's mean, and the
    /// <see cref="Margin"/> (the taper and four reaches) on each side is read but not kept.
    /// </summary>
    internal readonly record struct TileLayout(int Size, int Margin, int Taper)
    {
        internal int Step => Size - (2 * Margin);

        /// <summary>
        /// The layout for a spread of reach <paramref name="radius"/>, <paramref name="symmetric"/> when it is its own mirror
        /// image: the smallest tile that keeps half its width or the whole picture, else the largest.
        /// </summary>
        internal static TileLayout For(int radius, int width, int height, bool symmetric)
        {
            int reach = Math.Max(16, 4 * radius);

            // Eight reaches of taper, six for a spread that is its own mirror image (on Kodak, as good as eight for those), less
            // for the widest spreads so the largest tile still keeps a quarter of its width.
            int taper = Math.Clamp((symmetric ? 6 : 8) * radius, 16, (MaxTile * 3 / 8) - reach);
            int margin = taper + reach;

            // The smallest tile that keeps half its width, or holds the whole picture: small tiles share the cache between threads.
            int best = 64;
            while (best < MaxTile)
            {
                int step = best - (2 * margin);
                if (step >= 16 && (step >= best / 2 || (step >= width && step >= height)))
                {
                    break;
                }

                best *= 2;
            }

            return new TileLayout(best, margin, taper);
        }
    }

    /// <summary>The filter on the tile grid, scaled by 1 / N² so the inverse transform comes out right.</summary>
    internal sealed class Spectrum : IDisposable
    {
        // The last spreads' own spectra, so a chain run on many images transforms its spread once; by value, as callers often
        // make a new spread for each call.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<TransferKey, (float[] Real, float[] Imaginary)> Transfers = new();

        private readonly int _length;
        private readonly float[] _real;
        private readonly float[] _imaginary;
        private readonly float[] _blurReal;
        private readonly float[] _blurImaginary;

        private Spectrum(int length, float[] real, float[] imaginary, float[] blurReal, float[] blurImaginary)
        {
            _length = length;
            _real = real;
            _imaginary = imaginary;
            _blurReal = blurReal;
            _blurImaginary = blurImaginary;
        }

        /// <summary>Gets the filter's real parts, times 1 / N².</summary>
        internal ReadOnlySpan<float> Real => _real.AsSpan(0, _length);

        /// <summary>Gets the filter's imaginary parts, times 1 / N².</summary>
        internal ReadOnlySpan<float> Imaginary => _imaginary.AsSpan(0, _length);

        /// <summary>Gets the blur's own spectrum's real parts, times 1 / N², for the edge taper.</summary>
        internal ReadOnlySpan<float> BlurReal => _blurReal.AsSpan(0, _length);

        /// <summary>Gets the blur's own spectrum's imaginary parts, times 1 / N².</summary>
        internal ReadOnlySpan<float> BlurImaginary => _blurImaginary.AsSpan(0, _length);

        /// <summary>Returns the spread's own spectrum H on an <paramref name="n"/> grid, times 1 / N², from a small cache.</summary>
        internal static (float[] Real, float[] Imaginary) Transfer(PointSpread psf, int n)
        {
            TransferKey key = new(psf, n);
            if (Transfers.TryGetValue(key, out (float[], float[]) known))
            {
                return known;
            }

            if (Transfers.Count >= 8)
            {
                Transfers.Clear();
            }

            return Transfers.GetOrAdd(key, static k =>
            {
                int n = k.Size, r = k.Spread.Radius;
                float[] re = new float[n * n], im = new float[n * n];
                float scale = 1f / ((float)n * n);
                for (int y = -r; y <= r; y++)
                {
                    for (int x = -r; x <= r; x++)
                    {
                        // The share landing at (x, y) sits at (x mod N, y mod N), so a point becomes the spread centered on it.
                        re[(((y + n) % n) * n) + ((x + n) % n)] = k.Spread[x, y] * scale;
                    }
                }

                Fft.For(n).Transform2D(re, im, inverse: false);
                return (re, im);
            });
        }

        /// <summary>conj(H) / (|H|² + λω²), times 1 / N², in pooled arrays that <see cref="Dispose"/> returns.</summary>
        internal static Spectrum Wiener(PointSpread psf, int n, double lambda)
        {
            (float[] hr, float[] hi) = Transfer(psf, n);
            int length = n * n;
            float[] re = ArrayPool<float>.Shared.Rent(length), im = ArrayPool<float>.Shared.Rent(length);
            double[] omega = ArrayPool<double>.Shared.Rent(n);
            for (int k = 0; k < n; k++)
            {
                double s = Math.Sin(Math.PI * k / n);
                omega[k] = 4 * s * s;
            }

            // H was stored times 1 / N²; the filter conj(H) / (|H|² + λω²) is wanted times 1 / N² too.
            double size = (double)n * n, scale = 1.0 / size;
            for (int v = 0; v < n; v++)
            {
                for (int u = 0; u < n; u++)
                {
                    int i = (v * n) + u;
                    double r = hr[i] * size, m = hi[i] * size;
                    double d = (r * r) + (m * m) + (lambda * (omega[u] + omega[v]));
                    double g = d > 0 ? scale / d : 0;
                    re[i] = (float)(r * g);
                    im[i] = (float)(-m * g);
                }
            }

            ArrayPool<double>.Shared.Return(omega);
            return new Spectrum(length, re, im, hr, hi);
        }

        public void Dispose()
        {
            ArrayPool<float>.Shared.Return(_real);
            ArrayPool<float>.Shared.Return(_imaginary);
        }

        /// <summary>A spread on a grid, compared by its shares.</summary>
        private readonly struct TransferKey(PointSpread spread, int size) : IEquatable<TransferKey>
        {
            public PointSpread Spread { get; } = spread;

            public int Size { get; } = size;

            public bool Equals(TransferKey other)
            {
                return Size == other.Size && Spread.Radius == other.Spread.Radius && Spread.Cells.SequenceEqual(other.Spread.Cells);
            }

            public override bool Equals(object? obj) => obj is TransferKey other && Equals(other);

            public override int GetHashCode()
            {
                HashCode hash = default;
                hash.Add(Size);
                hash.Add(Spread.Radius);
                ReadOnlySpan<float> cells = Spread.Cells;
                for (int i = 0; i < cells.Length; i += Math.Max(1, cells.Length / 16))
                {
                    hash.Add(cells[i]);
                }

                return hash.ToHashCode();
            }
        }
    }

    /// <summary>What the filter needs to know of the whole picture, measured in the working space.</summary>
    internal readonly record struct Statistics(double Gradient, double Noise, double NoiseScale)
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Colors.LinearCurve, float[]> Slopes = new();

        /// <summary>
        /// Measures the mean squared gradient of red, green and blue (of alpha, or CMYK black, where the colors hold next to
        /// nothing), Immerkær's noise estimate of the same when <paramref name="measureNoise"/> asks for it, and, in linear
        /// light, how much larger noise is there than in stored values: the root mean square of the curve's slope over the
        /// picture's values.
        /// </summary>
        internal static Statistics Measure<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, Colors.LinearCurve? curve, bool measureNoise)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            PixelPlane<TPixel> source = input.Source;
            int width = source.Width, height = source.Height, bands = (height + Band - 1) / Band;
            // Inks are never made linear, so noise given for them holds as it is.
            bool slopes = !measureNoise && curve is not null && !RowConverter<TPixel>.Ink;
            float[]? slopeTable = slopes ? SlopeTable(curve!) : null;
            double[] sums = ArrayPool<double>.Shared.Rent(bands * Sums);
            try
            {
                Chunks.Run(bands, (long)width * height * 16, input.Context.MaxParallelism, (start, end) =>
                {
                    float[] rows = ArrayPool<float>.Shared.Rent(width * 4 * 3);
                    try
                    {
                        for (int b = start; b < end; b++)
                        {
                            input.CancellationToken.ThrowIfCancellationRequested();
                            MeasureBand(source, converter, rows, b, measureNoise, slopeTable, sums.AsSpan(b * Sums, Sums));
                        }
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(rows);
                    }
                }, input.CancellationToken);

                Span<double> total = stackalloc double[Sums];
                total.Clear();
                for (int b = 0; b < bands; b++)
                {
                    for (int i = 0; i < Sums; i++)
                    {
                        total[i] += sums[(b * Sums) + i];
                    }
                }

                // A picture drawn in alpha or black ink alone (black on transparent) has its detail in the fourth value: the
                // colors, under a hundredth of its gradient, say nothing about how sharp or noisy it is.
                bool inFourth = (total[0] + total[1]) / 3 < (total[4] + total[5]) / 100;
                int first = inFourth ? 4 : 0, lanes = inFourth ? 1 : 3;
                double gradient = (width > 1 ? total[first] / ((double)lanes * (width - 1) * height) : 0) + (height > 1 ? total[first + 1] / ((double)lanes * width * (height - 1)) : 0);
                double noise = measureNoise && width >= 3 && height >= 3
                    ? Math.Sqrt(Math.PI / 2) * total[first + 2] / (6.0 * lanes * (width - 2) * (height - 2))
                    : 0;
                // Alpha and black ink, the fourth value, are not converted by the curve.
                double scale = slopes && !inFourth ? Math.Sqrt(total[3] / (3.0 * width * height)) : 1;
                return new Statistics(gradient, noise, scale);
            }
            finally
            {
                ArrayPool<double>.Shared.Return(sums);
            }
        }

        private const int Sums = 7;

        /// <summary>The squared slope of linear value over stored value, at 1024 linear values from 0 to 1, from a small cache.</summary>
        private static float[] SlopeTable(Colors.LinearCurve curve)
        {
            if (Slopes.TryGetValue(curve, out float[]? known))
            {
                return known;
            }

            if (Slopes.Count >= 8)
            {
                Slopes.Clear();
            }

            return Slopes.GetOrAdd(curve, NewSlopeTable);
        }

        private static float[] NewSlopeTable(Colors.LinearCurve curve)
        {
            float[] table = new float[1024];
            for (int i = 0; i < table.Length; i++)
            {
                double encoded = Math.Clamp(curve.FromLinear(i / 1023.0), 0, 1), h = 1.0 / 1024;
                double lo = Math.Max(encoded - h, 0), hi = Math.Min(encoded + h, 1);
                double slope = (curve.ToLinear(hi) - curve.ToLinear(lo)) / (hi - lo);
                table[i] = (float)(slope * slope);
            }

            return table;
        }

        private static void MeasureBand<TPixel>(PixelPlane<TPixel> source, RowConverter<TPixel> converter, float[] rows, int band, bool measureNoise, float[]? slopeTable, Span<double> sums)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            int width = source.Width, height = source.Height, stride = width * 4;
            int first = band * Band, last = Math.Min(height, first + Band);
            double gx = 0, gy = 0, immerkaer = 0, slope = 0, gx3 = 0, gy3 = 0, immerkaer3 = 0;

            // Three rows in turn: the one above, the row itself and the one below, each loaded once.
            int Slot(int y) => (y + 3) % 3 * stride;
            for (int y = Math.Max(first - 1, 0); y <= Math.Min(first + 1, height - 1); y++)
            {
                LoadFinite(converter, source.Row(y), rows.AsSpan(Slot(y), stride));
            }

            for (int y = first; y < last; y++)
            {
                if (y + 1 < height && y > first)
                {
                    LoadFinite(converter, source.Row(y + 1), rows.AsSpan(Slot(y + 1), stride));
                }

                ReadOnlySpan<float> row = rows.AsSpan(Slot(y), stride);
                for (int i = 0; i + 4 < stride; i += 4)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        float d = row[i + 4 + c] - row[i + c];
                        gx += d * d;
                    }

                    float d3 = row[i + 7] - row[i + 3];
                    gx3 += d3 * d3;
                }

                if (y + 1 < height)
                {
                    ReadOnlySpan<float> below = rows.AsSpan(Slot(y + 1), stride);
                    for (int i = 0; i < stride; i += 4)
                    {
                        for (int c = 0; c < 3; c++)
                        {
                            float d = below[i + c] - row[i + c];
                            gy += d * d;
                        }

                        float d3 = below[i + 3] - row[i + 3];
                        gy3 += d3 * d3;
                    }

                    if (measureNoise && y > 0 && width >= 3)
                    {
                        ReadOnlySpan<float> above = rows.AsSpan(Slot(y - 1), stride);
                        for (int i = 4; i + 4 < stride; i += 4)
                        {
                            for (int c = 0; c < 3; c++)
                            {
                                int l = i - 4 + c, m = i + c, r = i + 4 + c;
                                float v = above[l] - (2 * above[m]) + above[r]
                                    - (2 * (row[l] - (2 * row[m]) + row[r]))
                                    + below[l] - (2 * below[m]) + below[r];
                                immerkaer += Math.Abs(v);
                            }

                            float v3 = above[i - 1] - (2 * above[i + 3]) + above[i + 7]
                                - (2 * (row[i - 1] - (2 * row[i + 3]) + row[i + 7]))
                                + below[i - 1] - (2 * below[i + 3]) + below[i + 7];
                            immerkaer3 += Math.Abs(v3);
                        }
                    }
                }

                if (slopeTable is not null)
                {
                    for (int i = 0; i < stride; i += 4)
                    {
                        for (int c = 0; c < 3; c++)
                        {
                            slope += slopeTable[(int)((Math.Clamp(row[i + c], 0, 1) * 1023) + 0.5f)];
                        }
                    }
                }
            }

            sums[0] = gx;
            sums[1] = gy;
            sums[2] = immerkaer;
            sums[3] = slope;
            sums[4] = gx3;
            sums[5] = gy3;
            sums[6] = immerkaer3;
        }
    }

    /// <summary>
    /// One thread's tile buffers: six planes, so two opaque tiles share three transforms (red with green for each, and the two
    /// blues together) where four planes would take four.
    /// </summary>
    private sealed class Tile<TPixel> : IDisposable
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly OperationInput<TPixel> _input;
        private readonly RowConverter<TPixel> _converter;
        private readonly TileLayout _layout;
        private readonly Spectrum _spectrum;
        private readonly int _edge;
        private readonly float[][] _planes;
        private readonly float[] _row;
        private readonly int[] _columns;
        private readonly float[] _window;
        private readonly float[] _across;
        private int _lo;
        private int _hi;

        /// <summary>Rents the buffers; <paramref name="edge"/> is how far in from the image's edges the picture blends toward itself blurred once more, or 0 not to.</summary>
        internal Tile(OperationInput<TPixel> input, RowConverter<TPixel> converter, TileLayout layout, Spectrum spectrum, int edge)
        {
            _input = input;
            _converter = converter;
            _layout = layout;
            _spectrum = spectrum;
            _edge = edge;
            int n = layout.Size;
            _planes = new float[6][];
            for (int i = 0; i < _planes.Length; i++)
            {
                _planes[i] = ArrayPool<float>.Shared.Rent(n * n);
            }

            _row = ArrayPool<float>.Shared.Rent(n * 4);
            _columns = ArrayPool<int>.Shared.Rent(n);
            _window = ArrayPool<float>.Shared.Rent(n);
            _across = ArrayPool<float>.Shared.Rent(n);

            // Raised cosine from 0 at the tile's edge to 1 a taper in.
            for (int i = 0; i < n; i++)
            {
                _window[i] = Ramp(Math.Min(i, n - 1 - i), layout.Taper);
            }
        }

        /// <summary>
        /// Deblurs the output square whose top-left corner is (<paramref name="x0"/>, <paramref name="y0"/>), and the one at
        /// (<paramref name="x1"/>, <paramref name="y1"/>) with it unless <paramref name="x1"/> is negative: together when both are
        /// opaque and neither needs the edge taper, else one after the other.
        /// </summary>
        internal void Run(int x0, int y0, int x1, int y1)
        {
            bool opaque = Load(x0, y0, 0, 1, 2, 3);
            // CMYK rows count as opaque, but their fourth plane is black ink, which the pairing would overwrite.
            if (x1 >= 0 && opaque && !RowConverter<TPixel>.Ink && !Tapers(x0, y0) && !Tapers(x1, y1))
            {
                // The second tile's blue takes the place of the first's alpha, which is all ones.
                if (Load(x1, y1, 4, 5, 3, -1))
                {
                    Deconvolve(0, 1);
                    Deconvolve(2, 3);
                    Deconvolve(4, 5);
                    Store(x0, y0, 0, 1, 2, -1, opaque: true);
                    Store(x1, y1, 4, 5, 3, -1, opaque: true);
                    return;
                }

                opaque = Load(x0, y0, 0, 1, 2, 3);
            }

            Single(x0, y0, opaque);
            if (x1 >= 0)
            {
                Single(x1, y1, Load(x1, y1, 0, 1, 2, 3));
            }
        }

        public void Dispose()
        {
            foreach (float[] plane in _planes)
            {
                ArrayPool<float>.Shared.Return(plane);
            }

            ArrayPool<float>.Shared.Return(_row);
            ArrayPool<int>.Shared.Return(_columns);
            ArrayPool<float>.Shared.Return(_window);
            ArrayPool<float>.Shared.Return(_across);
        }

        /// <summary>A raised cosine: 0 at distance 0, rising to 1 at <paramref name="width"/> and beyond.</summary>
        private static float Ramp(int d, int width) => d >= width ? 1 : (float)(0.5 - (0.5 * Math.Cos(Math.PI * (d + 0.5) / width)));

        private Span<float> Plane(int i) => _planes[i].AsSpan(0, _layout.Size * _layout.Size);

        /// <summary>Whether the tile reads past the image and the spread needs the edge taper there.</summary>
        private bool Tapers(int x0, int y0)
        {
            PixelPlane<TPixel> source = _input.Source;
            int n = _layout.Size, m = _layout.Margin;
            return _edge > 0 && (x0 - m < 0 || y0 - m < 0 || x0 - m + n > source.Width || y0 - m + n > source.Height);
        }

        /// <summary>Deblurs the tile loaded in planes 0 to 3, with the edge taper where it needs it, and stores it.</summary>
        private void Single(int x0, int y0, bool opaque)
        {
            PixelPlane<TPixel> source = _input.Source;
            int n = _layout.Size, m = _layout.Margin, width = source.Width, height = source.Height;
            if (Tapers(x0, y0))
            {
                // Blurred once more, then the picture itself again where it lies inside the image, blended in over the edge band.
                Fft fft = Fft.For(n);
                for (int p = 0; p < 4; p += 2)
                {
                    fft.Transform2D(Plane(p), Plane(p + 1), inverse: false);
                    Multiply(Plane(p), Plane(p + 1), _spectrum.BlurReal, _spectrum.BlurImaginary);
                    fft.Transform2D(Plane(p), Plane(p + 1), inverse: true);
                }

                Span<float> across = _across.AsSpan(0, n);
                for (int tx = 0; tx < n; tx++)
                {
                    int x = x0 - m + tx;
                    across[tx] = x < 0 || x >= width ? 0 : Ramp(Math.Min(x, width - 1 - x), _edge);
                }

                for (int ty = 0; ty < n; ty++)
                {
                    int y = y0 - m + ty;
                    if (y >= 0 && y < height)
                    {
                        LoadRow(ty, y, 0, 1, 2, 3, blend: true, Ramp(Math.Min(y, height - 1 - y), _edge));
                    }
                }
            }

            Deconvolve(0, 1);
            Deconvolve(2, 3);
            Store(x0, y0, 0, 1, 2, 3, opaque);
        }

        /// <summary>Fades a pair of planes' outer bands toward their means, and multiplies their transform by the filter.</summary>
        private void Deconvolve(int re, int im)
        {
            Fft fft = Fft.For(_layout.Size);
            FadeToMean(Plane(re));
            FadeToMean(Plane(im));
            fft.Transform2D(Plane(re), Plane(im), inverse: false);
            Multiply(Plane(re), Plane(im), _spectrum.Real, _spectrum.Imaginary);
            fft.Transform2D(Plane(re), Plane(im), inverse: true);
        }

        /// <summary>
        /// Loads the tile around (<paramref name="x0"/>, <paramref name="y0"/>), mirrored past the image, its red, green, blue
        /// and alpha into the planes given (alpha left out when negative).
        /// </summary>
        /// <returns><see langword="true"/> if every pixel loaded is opaque.</returns>
        private bool Load(int x0, int y0, int r, int g, int b, int a)
        {
            PixelPlane<TPixel> source = _input.Source;
            int n = _layout.Size, m = _layout.Margin;
            Span<int> columns = _columns.AsSpan(0, n);

            // The columns the tile reads, mirrored past the image; they lie within one span of at most N.
            _lo = int.MaxValue;
            _hi = int.MinValue;
            for (int tx = 0; tx < n; tx++)
            {
                int x = Reflect(x0 - m + tx, source.Width);
                columns[tx] = x;
                _lo = Math.Min(_lo, x);
                _hi = Math.Max(_hi, x);
            }

            bool opaque = true;
            for (int ty = 0; ty < n; ty++)
            {
                opaque &= LoadRow(ty, Reflect(y0 - m + ty, source.Height), r, g, b, a, blend: false);
            }

            return opaque;
        }

        /// <summary>Stores the tile's kept middle from the planes given; alpha is 1 where <paramref name="a"/> is negative.</summary>
        private void Store(int x0, int y0, int r, int g, int b, int a, bool opaque)
        {
            int n = _layout.Size, m = _layout.Margin, step = _layout.Step;
            int count = Math.Min(step, _input.Source.Width - x0), rows = Math.Min(step, _input.Source.Height - y0);
            Span<float> pr = Plane(r), pg = Plane(g), pb = Plane(b);
            Span<float> pa = a >= 0 ? Plane(a) : default;
            Span<float> row = _row.AsSpan(0, n * 4);
            for (int ty = 0; ty < rows; ty++)
            {
                int at = ((ty + m) * n) + m;
                Span<float> output = row[..(count * 4)];
                for (int tx = 0; tx < count; tx++)
                {
                    output[tx * 4] = pr[at + tx];
                    output[(tx * 4) + 1] = pg[at + tx];
                    output[(tx * 4) + 2] = pb[at + tx];
                    output[(tx * 4) + 3] = a >= 0 ? pa[at + tx] : 1;
                }

                _converter.Store(output, _input.Destination.Row(y0 + ty).Slice(x0, count), opaque);
            }
        }

        /// <summary>
        /// Loads image row <paramref name="y"/> into tile row <paramref name="ty"/> of the planes given, or, with
        /// <paramref name="blend"/>, mixes it into what the row holds by <paramref name="weight"/> times the column's weight across.
        /// </summary>
        /// <returns><see langword="true"/> if every pixel loaded is opaque.</returns>
        private bool LoadRow(int ty, int y, int r, int g, int b, int a, bool blend, float weight = 1)
        {
            int n = _layout.Size, at = ty * n;
            Span<float> row = _row.AsSpan(0, n * 4);
            ReadOnlySpan<int> columns = _columns.AsSpan(0, n);
            bool opaque = LoadFinite(_converter, _input.Source.Row(y)[_lo..(_hi + 1)], row);
            Span<float> pr = _planes[r].AsSpan(at, n), pg = _planes[g].AsSpan(at, n), pb = _planes[b].AsSpan(at, n);
            Span<float> pa = a >= 0 ? _planes[a].AsSpan(at, n) : default;
            if (!blend)
            {
                for (int tx = 0; tx < n; tx++)
                {
                    int j = (columns[tx] - _lo) * 4;
                    pr[tx] = row[j];
                    pg[tx] = row[j + 1];
                    pb[tx] = row[j + 2];
                    if (a >= 0)
                    {
                        pa[tx] = row[j + 3];
                    }
                }

                return opaque;
            }

            ReadOnlySpan<float> across = _across.AsSpan(0, n);
            for (int tx = 0; tx < n; tx++)
            {
                float w = weight * across[tx];
                if (w > 0)
                {
                    int j = (columns[tx] - _lo) * 4;
                    pr[tx] += w * (row[j] - pr[tx]);
                    pg[tx] += w * (row[j + 1] - pg[tx]);
                    pb[tx] += w * (row[j + 2] - pb[tx]);
                    pa[tx] += w * (row[j + 3] - pa[tx]);
                }
            }

            return opaque;
        }

        /// <summary>Fades the plane's outer band toward the plane's mean, so its edges meet where the transform wraps it around.</summary>
        private void FadeToMean(Span<float> plane)
        {
            int n = _layout.Size, taper = _layout.Taper;
            double total = 0;
            for (int y = 0; y < n; y++)
            {
                ReadOnlySpan<Vector<float>> line = MemoryMarshal.Cast<float, Vector<float>>(plane.Slice(y * n, n));
                Vector<float> sum = Vector<float>.Zero;
                foreach (Vector<float> v in line)
                {
                    sum += v;
                }

                total += Vector.Sum(sum);
            }

            float mean = (float)(total / ((double)n * n));
            ReadOnlySpan<float> window = _window.AsSpan(0, n);
            for (int y = 0; y < n; y++)
            {
                Span<float> line = plane.Slice(y * n, n);
                float wy = window[y];
                if (wy >= 1)
                {
                    // Only the band's columns change on a middle row.
                    for (int x = 0; x < taper; x++)
                    {
                        line[x] = mean + (window[x] * (line[x] - mean));
                        int e = n - 1 - x;
                        line[e] = mean + (window[e] * (line[e] - mean));
                    }

                    continue;
                }

                for (int x = 0; x < n; x++)
                {
                    line[x] = mean + (wy * window[x] * (line[x] - mean));
                }
            }
        }
    }
}
