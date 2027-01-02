using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Operations.Geometry;
using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The convolution engine behind Blur, BoxBlur, Sharpen and Convolve. Rows are loaded into float, premultiplied, and padded on
/// both sides according to the edge mode, so the inner loops never check bounds. A separable kernel filters each row horizontally
/// into a ring of rows, then sums the ring vertically; a box filter does both with running sums; any other kernel keeps the padded
/// rows in the ring and sums every tap.
/// </summary>
internal sealed class ConvolutionOperation : IRasterOperation, INeedsNewPlane, ILinearLight, Scopes.INeighbourhoodStep, Scopes.IAreaTranslatable
{
    private readonly float[]? _row;
    private readonly float[]? _column;
    private readonly float[]? _full;
    private readonly int _rx;
    private readonly int _ry;
    private readonly bool _box;
    private readonly EdgeMode _edge;
    private readonly bool _preserveAlpha;
    private readonly float _offset;
    private readonly float _sharpen;
    private readonly bool _linear;
    private readonly Colors.LinearCurve? _curve;

    // The σ of a Gaussian that may run recursively on an opaque image, or 0.
    private readonly float _recursive;

    // Whether an opaque image may run this symmetric kernel in fixed point.
    private readonly bool _fixedPoint;

    /// <summary>The rows between restarts of a box's vertical running sums; bands start only there.</summary>
    internal const int BoxRestart = 64;

    private ConvolutionOperation(
        float[]? row, float[]? column, float[]? full, int rx, int ry, bool box, EdgeMode edge, bool preserveAlpha, float offset, float sharpen, bool linear, Colors.LinearCurve? curve = null,
        float recursive = 0, bool fixedPoint = false)
    {
        _recursive = recursive;
        _fixedPoint = fixedPoint;
        _curve = curve;
        _row = row;
        _column = column;
        _full = full;
        _rx = rx;
        _ry = ry;
        _box = box;
        _edge = edge;
        _preserveAlpha = preserveAlpha;
        _offset = offset;
        _sharpen = sharpen;
        _linear = linear;
    }

    public bool UsesLinearLight => _linear;

    /// <summary>Gets the horizontal radius of the kernel.</summary>
    internal int RadiusX => _rx;

    /// <summary>Gets the vertical radius of the kernel.</summary>
    internal int RadiusY => _ry;

    /// <summary>Gets the kernel's reach, or <see langword="null"/> for wrapping edges and box means: wrapping reads the far edge, and running sums round by where they restart, so both need the whole image.</summary>
    public (int X, int Y)? Reach => _edge == EdgeMode.Wrap || _box ? null : (_rx, _ry);

    /// <summary>Gets how far the kernel reads past a pixel, for <see cref="RasterOps.Reach"/>; a wrapping edge reads the far side.</summary>
    internal (int X, int Y)? ReadReach => _edge == EdgeMode.Wrap ? null
        : _recursive > 0 ? (Math.Max(_rx, ByteBlur.RecursiveReach(_recursive)), Math.Max(_ry, ByteBlur.RecursiveReach(_recursive)))
        : (_rx, _ry);

    public IRasterOperation WithCurve(Colors.LinearCurve curve) =>
        new ConvolutionOperation(_row, _column, _full, _rx, _ry, _box, _edge, _preserveAlpha, _offset, _sharpen, _linear, curve, _recursive, _fixedPoint);

    /// <summary>
    /// Inside a scope the step runs on a band cut to the kernel's reach, which only the kernel reads exactly: the recursive filter,
    /// run at a reduced size, would see the cut as an edge and lay its blocks elsewhere.
    /// </summary>
    public IRasterOperation? InArea(Rect area) => _recursive == 0
        ? this
        : new ConvolutionOperation(_row, _column, _full, _rx, _ry, _box, _edge, _preserveAlpha, _offset, _sharpen, _linear, _curve);

    /// <summary>
    /// A Gaussian blur: radius ceil(3σ), weights normalized to sum to 1. An opaque image blurred on its encoded values runs a
    /// faster path within a level of the float kernel, unless <paramref name="kernelOnly"/>: the kernel in fixed point below
    /// σ = <see cref="ByteBlur.RecursiveFrom"/>, a recursive filter from there up.
    /// </summary>
    internal static ConvolutionOperation Gaussian(float sigma, bool linear, float sharpen = 0, bool kernelOnly = false)
    {
        float[] weights = GaussianWeights(sigma);
        int r = weights.Length / 2;
        bool faster = !kernelOnly && !linear && sharpen == 0;
        bool large = sigma >= ByteBlur.RecursiveFrom;
        return new ConvolutionOperation(weights, weights, null, r, r, box: false, EdgeMode.Clamp, preserveAlpha: false, offset: 0, sharpen, linear,
            recursive: faster && large ? sigma : 0, fixedPoint: faster && !large);
    }

    /// <summary>The mean over a (2r + 1) square, as running sums: for small radii, where whole rows read faster than strips.</summary>
    internal static ConvolutionOperation Box(int radius)
    {
        return new ConvolutionOperation(null, null, null, radius, radius, box: true, EdgeMode.Clamp, preserveAlpha: false, offset: 0, sharpen: 0, linear: false);
    }

    /// <summary>A caller's kernel, with the divisor folded into the weights.</summary>
    internal static ConvolutionOperation FromKernel(ConvolutionKernel kernel, EdgeMode edge, bool preserveAlpha)
    {
        float scale = 1 / kernel.Divisor;
        if (kernel.IsSeparable)
        {
            float[] column = [.. kernel.Column!.Select(w => w * scale)];
            return new ConvolutionOperation([.. kernel.Row!], column, null, kernel.Width / 2, kernel.Height / 2, box: false, edge, preserveAlpha, kernel.Offset, sharpen: 0, linear: false);
        }

        float[] full = new float[kernel.Width * kernel.Height];
        for (int i = 0; i < full.Length; i++)
        {
            full[i] = kernel.Values[i] * scale;
        }

        return new ConvolutionOperation(null, null, full, kernel.Width / 2, kernel.Height / 2, box: false, edge, preserveAlpha, kernel.Offset, sharpen: 0, linear: false);
    }

    /// <summary>Returns the normalized Gaussian weights for <paramref name="sigma"/>, radius ceil(3σ).</summary>
    internal static float[] GaussianWeights(float sigma)
    {
        int r = Math.Max(1, (int)Math.Ceiling(3 * sigma));
        double[] w = new double[(2 * r) + 1];
        double sum = 0;
        for (int i = -r; i <= r; i++)
        {
            w[i + r] = Math.Exp(-(i * (double)i) / (2.0 * sigma * sigma));
            sum += w[i + r];
        }

        return [.. w.Select(v => (float)(v / sum))];
    }

    /// <summary>Maps a row or column index past the border to the one an edge mode reads, or −1 for transparent.</summary>
    internal static int MapIndex(int i, int size, EdgeMode edge)
    {
        if ((uint)i < (uint)size)
        {
            return i;
        }

        switch (edge)
        {
            case EdgeMode.Clamp:
                return Math.Clamp(i, 0, size - 1);
            case EdgeMode.Wrap:
                return ((i % size) + size) % size;
            case EdgeMode.Mirror:
                int period = 2 * size;
                int m = ((i % period) + period) % period;
                return m < size ? m : period - 1 - m;
            default:
                return -1;
        }
    }

    public bool NeedsNewPlane(Size input)
    {
        return true;
    }

    public Size OutputSize(Size input)
    {
        return input;
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (_recursive > 0 && ByteBlur.TryRunRecursive(
                input.Source, input.Destination, _recursive, (IPixelMemorySource?)input.Memory ?? input.Context.Memory,
                input.Context.MaxParallelism, input.CancellationToken))
        {
            return;
        }

        if (_fixedPoint && ByteBlur.TryRunFixed(input.Source, input.Destination, _row!, input.Context.MaxParallelism, input.CancellationToken))
        {
            return;
        }

        int height = input.Source.Height;
        long rowBytes = (long)input.Source.Width * System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>();

        // One band object for the call: it holds only settings, and each band's buffers are rented inside Run, so threads share it.
        Band<TPixel> band = new(this, input);
        if (_box)
        {
            // The vertical running sums restart every BoxRestart rows, and bands are whole runs of those, so the sums, and the
            // result, are the same at any thread count.
            int blocks = (height + BoxRestart - 1) / BoxRestart;
            Chunks.Run(blocks, rowBytes * height, input.Context.MaxParallelism, (start, end) =>
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                band.Run(start * BoxRestart, Math.Min(end * BoxRestart, height));
            }, input.CancellationToken);
            return;
        }

        // Each band re-reads 2ry rows above and below it, so bands should be tall; but every thread needs one. Bands are whole
        // groups of rows, at least 16 groups each (RowRunner's minimum): groups of up to ry rows, small enough that there is a band
        // per thread.
        int threads = Math.Max(1, input.Context.MaxParallelism);
        int group = (int)Math.Clamp((height + (16L * threads) - 1) / (16L * threads), 1, Math.Max(1, _ry));
        RowRunner.Run((height + group - 1) / group, rowBytes * group, input.Context.MaxParallelism, (start, end) =>
        {
            band.Run(start * group, Math.Min(end * group, height));
        }, input.CancellationToken);
    }

    /// <summary>Runs bands of output rows; immutable, so one instance serves every thread.</summary>
    private sealed class Band<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly ConvolutionOperation _op;
        private readonly OperationInput<TPixel> _input;
        private readonly RowConverter<TPixel> _converter;
        private readonly int _width;
        private readonly int _height;
        private readonly int _ringRows;
        private readonly int _ringLength;
        private readonly int _block;
        private readonly bool _three;

        // CMYK rows carry black where other types carry alpha, so "keep alpha" must not freeze the black channel.
        private readonly bool _preserveAlpha;

        // A kernel whose weights do not sum to 1 also scales the filtered alpha, so dividing by it would undo the gain: pixels
        // whose whole window is opaque are stored as the opaque rows are.
        private readonly bool _markWindows;

        internal Band(ConvolutionOperation op, OperationInput<TPixel> input)
        {
            _op = op;
            _preserveAlpha = op._preserveAlpha && !RowConverter<TPixel>.Ink;
            _input = input;
            _converter = new RowConverter<TPixel>(op._linear ? op._curve ?? Colors.LinearCurve.Srgb : null);
            _width = input.Source.Width;
            _height = input.Source.Height;

            // Separable and box rings hold filtered rows; the full-kernel ring holds padded source rows. Box keeps one extra row,
            // the one its running sum subtracts; separable keeps the rows for a block of outputs.
            // Tall kernels on several threads make runs of blocks that share the ring through the cache, as the threads would
            // otherwise wait on memory; short ones, whose ring stays in the cache anyway, and one thread, which has the memory to
            // itself, go a block at a time. The arithmetic is the same either way.
            _block = op._column is null ? 1 : op._ry >= ConvolutionKernels.TallKernel && input.Context.MaxParallelism != 1 ? ConvolutionKernels.Run : ConvolutionKernels.Block;
            _ringRows = (2 * op._ry) + _block + (op._box ? 1 : 0);
            _three = op._column is not null && op._row is not null && op._full is null && !op._box && op._edge != EdgeMode.Transparent
                && !_preserveAlpha && op._sharpen == 0 && op._offset == 0 && RowConverter<TPixel>.FourByte && Vector128.IsHardwareAccelerated;
            _ringLength = (op._full is null ? _width : _width + (2 * op._rx)) * 4;
            // Inks carry black where alpha would be, so their windows are never marked; their rows count as opaque.
            _markWindows = !op._box && !_preserveAlpha && op._sharpen == 0 && !RowConverter<TPixel>.Ink && Math.Abs(Gain(op) - 1) > 1e-4f;
        }

        private static float Gain(ConvolutionOperation op)
        {
            float[] first = op._full ?? op._row ?? [1], second = op._full is null ? op._column ?? [1] : [1];
            return first.Sum() * second.Sum();
        }

        /// <summary>Notes for each column of a loaded row whether all the pixels the kernel reads across it are opaque.</summary>
        private void MarkWindows(ReadOnlySpan<float> line, bool rowOpaque, Span<byte> marks)
        {
            if (rowOpaque)
            {
                marks.Fill(1);
                return;
            }

            // Each pixel that lets something through clears the columns whose windows reach it, each column once.
            marks.Fill(1);
            int taps = (2 * _op._rx) + 1, cleared = 0;
            for (int x = 0; x < _width + taps - 1; x++)
            {
                if (line[(x * 4) + 3] < 1)
                {
                    int from = Math.Max(cleared, x - taps + 1), to = Math.Min(_width, x + 1);
                    if (to > from)
                    {
                        marks[from..to].Clear();
                        cleared = to;
                    }
                }
            }
        }

        /// <summary>Sets alpha to 1 in the output columns whose windows are opaque in every row the kernel reads.</summary>
        private void KeepOpaqueWindows(byte[] marks, byte[] whole, int y, Span<float> output)
        {
            Span<byte> all = whole.AsSpan(0, _width);
            all.Fill(1);
            Span<Vector<byte>> vectors = MemoryMarshal.Cast<byte, Vector<byte>>(all);
            for (int v = y - _op._ry; v <= y + _op._ry; v++)
            {
                Span<byte> row = marks.AsSpan(Slot(v) * _width, _width);
                Span<Vector<byte>> others = MemoryMarshal.Cast<byte, Vector<byte>>(row);
                for (int i = 0; i < vectors.Length; i++)
                {
                    vectors[i] &= others[i];
                }

                for (int x = vectors.Length * Vector<byte>.Count; x < _width; x++)
                {
                    all[x] &= row[x];
                }
            }

            for (int x = 0; x < all.Length; x++)
            {
                if (all[x] != 0)
                {
                    output[(x * 4) + 3] = 1;
                }
            }
        }

        internal void Run(int start, int end)
        {
            // Opaque four-byte images blur only their colors, which gives the same bytes for a quarter less work; from the first
            // row with any transparency on, the band runs all four channels.
            if (_three)
            {
                start = RunThree(start, end);
                if (start >= end)
                {
                    return;
                }
            }

            int padded = (_width + (2 * _op._rx)) * 4;
            int rowFloats = _width * 4;
            float[] ringBuffer = ArrayPool<float>.Shared.Rent(_ringRows * _ringLength);
            float[] lineBuffer = ArrayPool<float>.Shared.Rent(padded);
            float[] outBuffer = ArrayPool<float>.Shared.Rent(rowFloats * _block);
            float[] centerBuffer = ArrayPool<float>.Shared.Rent(rowFloats);
            float[] sumBuffer = ArrayPool<float>.Shared.Rent(_op._box ? rowFloats : 0);
            bool[] opaque = ArrayPool<bool>.Shared.Rent(_ringRows);
            byte[]? marks = _markWindows ? ArrayPool<byte>.Shared.Rent(_ringRows * _width) : null;
            byte[]? whole = _markWindows ? ArrayPool<byte>.Shared.Rent(_width) : null;
            try
            {
                Span<float> ring = ringBuffer.AsSpan(0, _ringRows * _ringLength);
                Span<float> line = lineBuffer.AsSpan(0, padded);
                Span<float> outputs = outBuffer.AsSpan(0, rowFloats * _block);
                Span<float> center = centerBuffer.AsSpan(0, rowFloats);
                Span<float> sums = sumBuffer.AsSpan(0, _op._box ? rowFloats : 0);
                int ry = _op._ry;
                int next = start - ry;
                for (int y0 = start; y0 < end; y0 += _block)
                {
                    int count = Math.Min(_block, end - y0);
                    for (; next <= y0 + count - 1 + ry; next++)
                    {
                        int slot = Slot(next);
                        opaque[slot] = LoadPadded(next, line);
                        if (marks is not null)
                        {
                            MarkWindows(line, opaque[slot], marks.AsSpan(slot * _width, _width));
                        }

                        Span<float> target = ring.Slice(slot * _ringLength, _ringLength);
                        if (_op._full is not null)
                        {
                            line.CopyTo(target);
                        }
                        else if (_op._box)
                        {
                            ConvolutionKernels.BoxRow(line, _op._rx, target);
                        }
                        else
                        {
                            ConvolutionKernels.Correlate(line, _op._row!, target);
                        }
                    }

                    if (_op._column is not null)
                    {
                        Vertical(ring, rowFloats, y0, count, outputs);
                    }

                    for (int j = 0; j < count; j++)
                    {
                        int y = y0 + j;
                        Span<float> output = outputs.Slice(j * rowFloats, rowFloats);
                        bool allOpaque = _op._edge != EdgeMode.Transparent && !_preserveAlpha;
                        for (int v = y - ry; v <= y + ry && allOpaque; v++)
                        {
                            allOpaque &= opaque[Slot(v)];
                        }

                        if (_op._box)
                        {
                            BoxColumn(ring, sums, y, y % BoxRestart == 0, output);
                        }
                        else if (_op._full is not null)
                        {
                            FullRow(ring, y, output);
                        }

                        if (marks is not null && !allOpaque)
                        {
                            KeepOpaqueWindows(marks, whole!, y, output);
                        }

                        Finish(y, output, center, ref allOpaque);
                        _converter.Store(output, _input.Destination.Row(y), allOpaque);
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(ringBuffer);
                ArrayPool<float>.Shared.Return(lineBuffer);
                ArrayPool<float>.Shared.Return(outBuffer);
                ArrayPool<float>.Shared.Return(centerBuffer);
                ArrayPool<float>.Shared.Return(sumBuffer);
                ArrayPool<bool>.Shared.Return(opaque);
                if (marks is not null)
                {
                    ArrayPool<byte>.Shared.Return(marks);
                    ArrayPool<byte>.Shared.Return(whole!);
                }
            }
        }

        /// <summary>
        /// The vertical pass of the rows from <paramref name="y0"/>: in a run, strip by strip over every block of it, so a strip of
        /// the ring's rows stays in the cache while the blocks read it, where whole rows would be read from memory once a block.
        /// </summary>
        private void Vertical(Span<float> ring, int rowFloats, int y0, int count, Span<float> outputs)
        {
            int ry = _op._ry;
            if (_block == ConvolutionKernels.Block)
            {
                ConvolutionKernels.VerticalBlock(ring, rowFloats, _ringRows, Slot(y0 - ry), _op._column, outputs, count);
                return;
            }

            for (int from = 0; from < rowFloats; from += ConvolutionKernels.Strip)
            {
                int to = Math.Min(rowFloats, from + ConvolutionKernels.Strip);
                for (int b = 0; b < count; b += ConvolutionKernels.Block)
                {
                    ConvolutionKernels.VerticalStrip(ring, rowFloats, _ringRows, Slot(y0 + b - ry), _op._column, outputs[(b * rowFloats)..], Math.Min(ConvolutionKernels.Block, count - b), from, to);
                }
            }
        }

        /// <summary>
        /// <see cref="Run"/> on the color channels alone, three floats a pixel, while every row it loads is opaque: each channel's
        /// sums are the four-channel path's, and an opaque row's alpha is stored as 255 whatever it sums to. Returns the first row
        /// it did not make, <paramref name="end"/> when it made them all.
        /// </summary>
        private int RunThree(int start, int end)
        {
            int rx = _op._rx, ry = _op._ry, pixels = _width + (2 * rx), rowFloats = _width * 3;
            float[] ringBuffer = ArrayPool<float>.Shared.Rent(_ringRows * rowFloats);
            float[] lineBuffer = ArrayPool<float>.Shared.Rent((pixels * 4) + (pixels * 3) + 1);
            float[] outBuffer = ArrayPool<float>.Shared.Rent(rowFloats * _block);
            float[] rowBuffer = ArrayPool<float>.Shared.Rent(_width * 4);
            try
            {
                Span<float> ring = ringBuffer.AsSpan(0, _ringRows * rowFloats);
                Span<float> line = lineBuffer.AsSpan(0, pixels * 4);
                Span<float> colors = lineBuffer.AsSpan(pixels * 4, (pixels * 3) + 1);
                Span<float> outputs = outBuffer.AsSpan(0, rowFloats * _block);
                Span<float> row = rowBuffer.AsSpan(0, _width * 4);
                int next = start - ry;
                for (int y0 = start; y0 < end; y0 += _block)
                {
                    int count = Math.Min(_block, end - y0);
                    for (; next <= y0 + count - 1 + ry; next++)
                    {
                        if (!LoadPadded(next, line))
                        {
                            return y0;
                        }

                        ConvolutionKernels.DropAlpha(line, colors);
                        ConvolutionKernels.CorrelateThree(colors[..(pixels * 3)], _op._row!, ring.Slice(Slot(next) * rowFloats, rowFloats));
                    }

                    Vertical(ring, rowFloats, y0, count, outputs);
                    for (int j = 0; j < count; j++)
                    {
                        ConvolutionKernels.AddAlpha(outputs.Slice(j * rowFloats, rowFloats), row);
                        _converter.Store(row, _input.Destination.Row(y0 + j), opaque: true);
                    }
                }

                return end;
            }
            finally
            {
                ArrayPool<float>.Shared.Return(ringBuffer);
                ArrayPool<float>.Shared.Return(lineBuffer);
                ArrayPool<float>.Shared.Return(outBuffer);
                ArrayPool<float>.Shared.Return(rowBuffer);
            }
        }

        private int Slot(int virtualRow)
        {
            return ((virtualRow % _ringRows) + _ringRows) % _ringRows;
        }

        /// <summary>Loads virtual row <paramref name="v"/> into the middle of <paramref name="line"/> and fills the side padding.</summary>
        /// <returns><see langword="true"/> if every loaded pixel is opaque.</returns>
        private bool LoadPadded(int v, Span<float> line)
        {
            int rx = _op._rx;
            Span<float> middle = line.Slice(rx * 4, _width * 4);
            int row = MapIndex(v, _height, _op._edge);
            bool opaque;
            if (row < 0)
            {
                middle.Clear();
                opaque = false;
            }
            else
            {
                opaque = _converter.Load(_input.Source.Row(row), middle);
                if (_preserveAlpha)
                {
                    _converter.Unpremultiply(middle, opaque);
                }

                if (_op._box && RowConverter<TPixel>.Floating)
                {
                    FastBlur.Bound(middle);
                }
            }

            for (int i = 1; i <= rx; i++)
            {
                Pad(line, rx - i, MapIndex(-i, _width, _op._edge));
                Pad(line, rx + _width - 1 + i, MapIndex(_width - 1 + i, _width, _op._edge));
            }

            return opaque && (rx == 0 || _op._edge != EdgeMode.Transparent);
        }

        private void Pad(Span<float> line, int at, int from)
        {
            Span<float> target = line.Slice(at * 4, 4);
            if (from < 0)
            {
                target.Clear();
            }
            else
            {
                line.Slice((_op._rx + from) * 4, 4).CopyTo(target);
            }
        }

        /// <summary>Sums the box column for row <paramref name="y"/>: from scratch every <see cref="BoxRestart"/> rows, then by sliding.</summary>
        private void BoxColumn(Span<float> ring, Span<float> sums, int y, bool first, Span<float> output)
        {
            int r = _op._ry;
            Span<Vector4> s = MemoryMarshal.Cast<float, Vector4>(sums);
            if (first)
            {
                s.Clear();
                for (int v = y - r; v <= y + r; v++)
                {
                    ReadOnlySpan<Vector4> row = MemoryMarshal.Cast<float, Vector4>(ring.Slice(Slot(v) * _ringLength, _ringLength));
                    for (int x = 0; x < s.Length; x++)
                    {
                        s[x] += row[x];
                    }
                }
            }
            else
            {
                ReadOnlySpan<Vector4> added = MemoryMarshal.Cast<float, Vector4>(ring.Slice(Slot(y + r) * _ringLength, _ringLength));
                ReadOnlySpan<Vector4> removed = MemoryMarshal.Cast<float, Vector4>(ring.Slice(Slot(y - r - 1) * _ringLength, _ringLength));
                for (int x = 0; x < s.Length; x++)
                {
                    s[x] += added[x] - removed[x];
                }
            }

            float scale = 1f / ((2 * r) + 1);
            Span<Vector4> o = MemoryMarshal.Cast<float, Vector4>(output);
            for (int x = 0; x < o.Length; x++)
            {
                o[x] = s[x] * scale;
            }
        }

        /// <summary>Sums every tap of a full kernel from the padded rows in the ring.</summary>
        private void FullRow(Span<float> ring, int y, Span<float> output)
        {
            int kw = (2 * _op._rx) + 1;
            int kh = (2 * _op._ry) + 1;
            bool firstTap = true;
            for (int ky = 0; ky < kh; ky++)
            {
                ReadOnlySpan<float> row = ring.Slice(Slot(y - _op._ry + ky) * _ringLength, _ringLength);
                for (int kx = 0; kx < kw; kx++)
                {
                    float w = _op._full![(ky * kw) + kx];
                    ConvolutionKernels.Accumulate(row.Slice(kx * 4, output.Length), w, output, firstTap);
                    firstTap = false;
                }
            }
        }

        /// <summary>Applies the offset, the sharpen blend and the kept alpha, leaving premultiplied pixels for the converter.</summary>
        private void Finish(int y, Span<float> output, Span<float> center, ref bool opaque)
        {
            Span<Vector4> o = MemoryMarshal.Cast<float, Vector4>(output);
            if (_op._sharpen != 0)
            {
                // Unsharp mask in premultiplied form: out = src + amount × (src − blur).
                bool centerOpaque = _converter.Load(_input.Source.Row(y), center);
                opaque &= centerOpaque;
                ReadOnlySpan<Vector4> c = MemoryMarshal.Cast<float, Vector4>(center);
                float amount = _op._sharpen;
                for (int x = 0; x < o.Length; x++)
                {
                    o[x] = c[x] + ((c[x] - o[x]) * amount);
                }
            }

            if (_preserveAlpha)
            {
                // The color was convolved straight; take the source pixel's alpha and premultiply by it.
                bool centerOpaque = _converter.Load(_input.Source.Row(y), center);
                _converter.Unpremultiply(center, centerOpaque);
                ReadOnlySpan<Vector4> c = MemoryMarshal.Cast<float, Vector4>(center);
                for (int x = 0; x < o.Length; x++)
                {
                    float a = c[x].W;
                    Vector4 v = o[x] + new Vector4(_op._offset, _op._offset, _op._offset, 0);
                    o[x] = new Vector4(v.X * a, v.Y * a, v.Z * a, a);
                }

                return;
            }

            if (_op._offset != 0)
            {
                // The offset is a straight color change, so in premultiplied form it scales with alpha. Rows stored without
                // dividing by alpha (opaque ones, types without alpha, inks) take it as it is.
                bool straight = opaque || TPixel.Layout.Alpha == AlphaKind.None || RowConverter<TPixel>.Ink;
                for (int x = 0; x < o.Length; x++)
                {
                    float a = straight ? 1 : o[x].W;
                    o[x] += new Vector4(_op._offset * a, _op._offset * a, _op._offset * a, 0);
                }
            }
        }
    }
}

/// <summary>The inner loops of convolution. Vector paths add in the same order as the scalar references.</summary>
internal static class ConvolutionKernels
{
    /// <summary>The output rows the vertical pass makes per read of the ring: eight accumulators fit in the vector registers.</summary>
    internal const int Block = 8;

    /// <summary>The output rows a separable band makes per filling of its ring: blocks that share their rows through the cache.</summary>
    internal const int Run = 64;

    /// <summary>The vertical radius from which a separable band works in runs of <see cref="Run"/> rows.</summary>
    internal const int TallKernel = 21;

    /// <summary>The floats of a row the vertical pass works through at a time, 256 pixels: a strip of a run's ring rows fits the L2 cache.</summary>
    internal const int Strip = 1024;

    /// <summary>
    /// The vertical pass for <paramref name="count"/> (at most <see cref="Block"/>) consecutive output rows. Output j sums ring rows
    /// <c>first + j + k</c> (mod <paramref name="ringRows"/>) times <c>weights[k]</c>, from k = 0 up, as
    /// <see cref="ResizeKernels.VerticalScalar"/> does; each ring row is read once for the whole block, which cuts memory traffic
    /// for tall kernels by the block size. <paramref name="outputs"/> holds the rows one after another.
    /// </summary>
    internal static void VerticalBlock(ReadOnlySpan<float> ring, int rowLength, int ringRows, int first, ReadOnlySpan<float> weights, Span<float> outputs, int count)
    {
        int taps = weights.Length;
        if (ring.Length < rowLength * ringRows || outputs.Length < rowLength * count || count < 1 || count > Block || taps + count - 1 > ringRows)
        {
            throw new ArgumentException("The ring or outputs are too short.");
        }

        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float o = ref MemoryMarshal.GetReference(outputs);
            Span<nuint> rows = stackalloc nuint[taps + count - 1];
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= rowLength - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                // One accumulator per output row, all in registers; output j takes ring row k with weight k − j.
                Vector256<float> a0 = Vector256<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < rows.Length; k++)
                {
                    Vector256<float> v = Vector256.LoadUnsafe(ref r, rows[k] + (nuint)i);
                    AddTap(ref a0, v, weights, k, count, 0);
                    AddTap(ref a1, v, weights, k, count, 1);
                    AddTap(ref a2, v, weights, k, count, 2);
                    AddTap(ref a3, v, weights, k, count, 3);
                    AddTap(ref a4, v, weights, k, count, 4);
                    AddTap(ref a5, v, weights, k, count, 5);
                    AddTap(ref a6, v, weights, k, count, 6);
                    AddTap(ref a7, v, weights, k, count, 7);
                }

                Store(a0, ref o, rowLength, i, count, 0);
                Store(a1, ref o, rowLength, i, count, 1);
                Store(a2, ref o, rowLength, i, count, 2);
                Store(a3, ref o, rowLength, i, count, 3);
                Store(a4, ref o, rowLength, i, count, 4);
                Store(a5, ref o, rowLength, i, count, 5);
                Store(a6, ref o, rowLength, i, count, 6);
                Store(a7, ref o, rowLength, i, count, 7);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float o = ref MemoryMarshal.GetReference(outputs);
            Span<nuint> rows = stackalloc nuint[taps + count - 1];
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= rowLength - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                // One accumulator per output row, all in registers; output j takes ring row k with weight k − j.
                Vector128<float> a0 = Vector128<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < rows.Length; k++)
                {
                    Vector128<float> v = Vector128.LoadUnsafe(ref r, rows[k] + (nuint)i);
                    AddTap(ref a0, v, weights, k, count, 0);
                    AddTap(ref a1, v, weights, k, count, 1);
                    AddTap(ref a2, v, weights, k, count, 2);
                    AddTap(ref a3, v, weights, k, count, 3);
                    AddTap(ref a4, v, weights, k, count, 4);
                    AddTap(ref a5, v, weights, k, count, 5);
                    AddTap(ref a6, v, weights, k, count, 6);
                    AddTap(ref a7, v, weights, k, count, 7);
                }

                Store(a0, ref o, rowLength, i, count, 0);
                Store(a1, ref o, rowLength, i, count, 1);
                Store(a2, ref o, rowLength, i, count, 2);
                Store(a3, ref o, rowLength, i, count, 3);
                Store(a4, ref o, rowLength, i, count, 4);
                Store(a5, ref o, rowLength, i, count, 5);
                Store(a6, ref o, rowLength, i, count, 6);
                Store(a7, ref o, rowLength, i, count, 7);
            }
        }

        for (int j = 0; j < count; j++)
        {
            ResizeKernels.VerticalScalar(ring, rowLength, ringRows, (first + j) % ringRows, weights, outputs.Slice(j * rowLength, rowLength), i);
        }
    }

    /// <summary>
    /// <see cref="VerticalBlock(ReadOnlySpan{float}, int, int, int, ReadOnlySpan{float}, Span{float}, int)"/> for the floats from
    /// <paramref name="from"/> (a multiple of eight) to <paramref name="to"/> of each row, with the same arithmetic.
    /// </summary>
    internal static void VerticalStrip(ReadOnlySpan<float> ring, int rowLength, int ringRows, int first, ReadOnlySpan<float> weights, Span<float> outputs, int count, int from, int to)
    {
        int taps = weights.Length;
        if (ring.Length < rowLength * ringRows || outputs.Length < rowLength * count || count < 1 || count > Block || taps + count - 1 > ringRows
            || from < 0 || from % 8 != 0 || to > rowLength || from > to)
        {
            throw new ArgumentException("The ring or outputs are too short.");
        }

        int i = from;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float o = ref MemoryMarshal.GetReference(outputs);
            Span<nuint> rows = stackalloc nuint[taps + count - 1];
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= to - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                // One accumulator per output row, all in registers; output j takes ring row k with weight k − j.
                Vector256<float> a0 = Vector256<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < rows.Length; k++)
                {
                    Vector256<float> v = Vector256.LoadUnsafe(ref r, rows[k] + (nuint)i);
                    AddTap(ref a0, v, weights, k, count, 0);
                    AddTap(ref a1, v, weights, k, count, 1);
                    AddTap(ref a2, v, weights, k, count, 2);
                    AddTap(ref a3, v, weights, k, count, 3);
                    AddTap(ref a4, v, weights, k, count, 4);
                    AddTap(ref a5, v, weights, k, count, 5);
                    AddTap(ref a6, v, weights, k, count, 6);
                    AddTap(ref a7, v, weights, k, count, 7);
                }

                Store(a0, ref o, rowLength, i, count, 0);
                Store(a1, ref o, rowLength, i, count, 1);
                Store(a2, ref o, rowLength, i, count, 2);
                Store(a3, ref o, rowLength, i, count, 3);
                Store(a4, ref o, rowLength, i, count, 4);
                Store(a5, ref o, rowLength, i, count, 5);
                Store(a6, ref o, rowLength, i, count, 6);
                Store(a7, ref o, rowLength, i, count, 7);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float o = ref MemoryMarshal.GetReference(outputs);
            Span<nuint> rows = stackalloc nuint[taps + count - 1];
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= to - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                // One accumulator per output row, all in registers; output j takes ring row k with weight k − j.
                Vector128<float> a0 = Vector128<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < rows.Length; k++)
                {
                    Vector128<float> v = Vector128.LoadUnsafe(ref r, rows[k] + (nuint)i);
                    AddTap(ref a0, v, weights, k, count, 0);
                    AddTap(ref a1, v, weights, k, count, 1);
                    AddTap(ref a2, v, weights, k, count, 2);
                    AddTap(ref a3, v, weights, k, count, 3);
                    AddTap(ref a4, v, weights, k, count, 4);
                    AddTap(ref a5, v, weights, k, count, 5);
                    AddTap(ref a6, v, weights, k, count, 6);
                    AddTap(ref a7, v, weights, k, count, 7);
                }

                Store(a0, ref o, rowLength, i, count, 0);
                Store(a1, ref o, rowLength, i, count, 1);
                Store(a2, ref o, rowLength, i, count, 2);
                Store(a3, ref o, rowLength, i, count, 3);
                Store(a4, ref o, rowLength, i, count, 4);
                Store(a5, ref o, rowLength, i, count, 5);
                Store(a6, ref o, rowLength, i, count, 6);
                Store(a7, ref o, rowLength, i, count, 7);
            }
        }

        // The scalar rest, as ResizeKernels.VerticalScalar sums it, up to the end of the stretch.
        for (int j = 0; j < count; j++)
        {
            Span<float> output = outputs.Slice(j * rowLength, to);
            for (int x = i; x < to; x++)
            {
                float sum = ring[((first + j) % ringRows * rowLength) + x] * weights[0];
                for (int k = 1; k < taps; k++)
                {
                    sum += ring[((first + j + k) % ringRows * rowLength) + x] * weights[k];
                }

                output[x] = sum;
            }
        }
    }

    /// <summary>Copies the colors of four-float pixels to three-float ones; <paramref name="colors"/> holds a float more, written past the last pixel.</summary>
    internal static void DropAlpha(ReadOnlySpan<float> pixels, Span<float> colors)
    {
        int count = pixels.Length / 4;
        if (colors.Length < (count * 3) + 1)
        {
            throw new ArgumentException("The colors are too short.", nameof(colors));
        }

        ref float from = ref MemoryMarshal.GetReference(pixels);
        ref float to = ref MemoryMarshal.GetReference(colors);
        int p = 0;
        if (Avx2.IsSupported)
        {
            // Two pixels a vector, their six colors moved together; the next store overwrites the two floats after them.
            Vector256<int> close = Vector256.Create(0, 1, 2, 4, 5, 6, 7, 7);
            for (; p <= count - 2 && (p * 3) + 8 <= colors.Length; p += 2)
            {
                Avx2.PermuteVar8x32(Vector256.LoadUnsafe(ref from, (nuint)(p * 4)), close).StoreUnsafe(ref to, (nuint)(p * 3));
            }
        }

        for (; p < count; p++)
        {
            Vector128.LoadUnsafe(ref from, (nuint)(p * 4)).StoreUnsafe(ref to, (nuint)(p * 3));
        }
    }

    /// <summary>Spreads three-float colors to four-float pixels, alpha 1.</summary>
    internal static void AddAlpha(ReadOnlySpan<float> colors, Span<float> pixels)
    {
        int count = colors.Length / 3;
        if (pixels.Length < count * 4)
        {
            throw new ArgumentException("The pixels are too short.", nameof(pixels));
        }

        ref float from = ref MemoryMarshal.GetReference(colors);
        ref float to = ref MemoryMarshal.GetReference(pixels);
        int p = 0;
        if (Avx2.IsSupported)
        {
            // Two pixels a vector: six colors spread to eight lanes, the alphas blended in.
            Vector256<int> open = Vector256.Create(0, 1, 2, 2, 3, 4, 5, 5);
            Vector256<float> one = Vector256<float>.One;
            for (; p + 2 < count; p += 2)
            {
                Vector256<float> spread = Avx2.PermuteVar8x32(Vector256.LoadUnsafe(ref from, (nuint)(p * 3)), open);
                Avx.Blend(spread, one, 0b1000_1000).StoreUnsafe(ref to, (nuint)(p * 4));
            }
        }

        for (; p < count - 1; p++)
        {
            Vector128.LoadUnsafe(ref from, (nuint)(p * 3)).WithElement(3, 1f).StoreUnsafe(ref to, (nuint)(p * 4));
        }

        for (; p < count; p++)
        {
            Vector128.Create(colors[p * 3], colors[(p * 3) + 1], colors[(p * 3) + 2], 1f).StoreUnsafe(ref to, (nuint)(p * 4));
        }
    }

    /// <summary><see cref="Correlate"/> on three-float pixels: <c>destination[i] = Σ weights[k] × source[i + 3k]</c>, summed from k = 0 up.</summary>
    internal static void CorrelateThree(ReadOnlySpan<float> source, ReadOnlySpan<float> weights, Span<float> destination)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated && source.Length >= destination.Length + ((weights.Length - 1) * 3))
        {
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 64; i += 64)
            {
                Vector256<float> a0 = Vector256<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < weights.Length; k++)
                {
                    nuint at = (nuint)(i + (k * 3));
                    float w = weights[k];
                    a0 += Vector256.LoadUnsafe(ref s, at) * w;
                    a1 += Vector256.LoadUnsafe(ref s, at + 8) * w;
                    a2 += Vector256.LoadUnsafe(ref s, at + 16) * w;
                    a3 += Vector256.LoadUnsafe(ref s, at + 24) * w;
                    a4 += Vector256.LoadUnsafe(ref s, at + 32) * w;
                    a5 += Vector256.LoadUnsafe(ref s, at + 40) * w;
                    a6 += Vector256.LoadUnsafe(ref s, at + 48) * w;
                    a7 += Vector256.LoadUnsafe(ref s, at + 56) * w;
                }

                a0.StoreUnsafe(ref d, (nuint)i);
                a1.StoreUnsafe(ref d, (nuint)(i + 8));
                a2.StoreUnsafe(ref d, (nuint)(i + 16));
                a3.StoreUnsafe(ref d, (nuint)(i + 24));
                a4.StoreUnsafe(ref d, (nuint)(i + 32));
                a5.StoreUnsafe(ref d, (nuint)(i + 40));
                a6.StoreUnsafe(ref d, (nuint)(i + 48));
                a7.StoreUnsafe(ref d, (nuint)(i + 56));
            }
        }
        else if (Vector128.IsHardwareAccelerated && source.Length >= destination.Length + ((weights.Length - 1) * 3))
        {
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 32; i += 32)
            {
                Vector128<float> a0 = Vector128<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < weights.Length; k++)
                {
                    nuint at = (nuint)(i + (k * 3));
                    float w = weights[k];
                    a0 += Vector128.LoadUnsafe(ref s, at) * w;
                    a1 += Vector128.LoadUnsafe(ref s, at + 4) * w;
                    a2 += Vector128.LoadUnsafe(ref s, at + 8) * w;
                    a3 += Vector128.LoadUnsafe(ref s, at + 12) * w;
                    a4 += Vector128.LoadUnsafe(ref s, at + 16) * w;
                    a5 += Vector128.LoadUnsafe(ref s, at + 20) * w;
                    a6 += Vector128.LoadUnsafe(ref s, at + 24) * w;
                    a7 += Vector128.LoadUnsafe(ref s, at + 28) * w;
                }

                a0.StoreUnsafe(ref d, (nuint)i);
                a1.StoreUnsafe(ref d, (nuint)(i + 4));
                a2.StoreUnsafe(ref d, (nuint)(i + 8));
                a3.StoreUnsafe(ref d, (nuint)(i + 12));
                a4.StoreUnsafe(ref d, (nuint)(i + 16));
                a5.StoreUnsafe(ref d, (nuint)(i + 20));
                a6.StoreUnsafe(ref d, (nuint)(i + 24));
                a7.StoreUnsafe(ref d, (nuint)(i + 28));
            }
        }

        // The rest, tap by tap, in the same order per element.
        Span<float> tail = destination[i..];
        for (int k = 0; k < weights.Length; k++)
        {
            Accumulate(source.Slice(i + (k * 3), tail.Length), weights[k], tail, k == 0);
        }
    }

    /// <summary>
    /// Correlates a padded row with 1D weights: <c>destination[i] = Σ weights[k] × source[i + 4k]</c>, summed from k = 0 up.
    /// </summary>
    internal static void Correlate(ReadOnlySpan<float> source, ReadOnlySpan<float> weights, Span<float> destination)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated && source.Length >= destination.Length + ((weights.Length - 1) * 4))
        {
            // 64 outputs at a time in eight registers, every tap summed into them before they are stored: the row is written once
            // instead of once per tap, which matters for wide kernels.
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 64; i += 64)
            {
                Vector256<float> a0 = Vector256<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < weights.Length; k++)
                {
                    nuint at = (nuint)(i + (k * 4));
                    float w = weights[k];
                    a0 += Vector256.LoadUnsafe(ref s, at) * w;
                    a1 += Vector256.LoadUnsafe(ref s, at + 8) * w;
                    a2 += Vector256.LoadUnsafe(ref s, at + 16) * w;
                    a3 += Vector256.LoadUnsafe(ref s, at + 24) * w;
                    a4 += Vector256.LoadUnsafe(ref s, at + 32) * w;
                    a5 += Vector256.LoadUnsafe(ref s, at + 40) * w;
                    a6 += Vector256.LoadUnsafe(ref s, at + 48) * w;
                    a7 += Vector256.LoadUnsafe(ref s, at + 56) * w;
                }

                a0.StoreUnsafe(ref d, (nuint)i);
                a1.StoreUnsafe(ref d, (nuint)(i + 8));
                a2.StoreUnsafe(ref d, (nuint)(i + 16));
                a3.StoreUnsafe(ref d, (nuint)(i + 24));
                a4.StoreUnsafe(ref d, (nuint)(i + 32));
                a5.StoreUnsafe(ref d, (nuint)(i + 40));
                a6.StoreUnsafe(ref d, (nuint)(i + 48));
                a7.StoreUnsafe(ref d, (nuint)(i + 56));
            }
        }
        else if (Vector128.IsHardwareAccelerated && source.Length >= destination.Length + ((weights.Length - 1) * 4))
        {
            // 32 outputs at a time in eight registers, every tap summed into them before they are stored: the row is written once
            // instead of once per tap, which matters for wide kernels.
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 32; i += 32)
            {
                Vector128<float> a0 = Vector128<float>.Zero, a1 = a0, a2 = a0, a3 = a0, a4 = a0, a5 = a0, a6 = a0, a7 = a0;
                for (int k = 0; k < weights.Length; k++)
                {
                    nuint at = (nuint)(i + (k * 4));
                    float w = weights[k];
                    a0 += Vector128.LoadUnsafe(ref s, at) * w;
                    a1 += Vector128.LoadUnsafe(ref s, at + 4) * w;
                    a2 += Vector128.LoadUnsafe(ref s, at + 8) * w;
                    a3 += Vector128.LoadUnsafe(ref s, at + 12) * w;
                    a4 += Vector128.LoadUnsafe(ref s, at + 16) * w;
                    a5 += Vector128.LoadUnsafe(ref s, at + 20) * w;
                    a6 += Vector128.LoadUnsafe(ref s, at + 24) * w;
                    a7 += Vector128.LoadUnsafe(ref s, at + 28) * w;
                }

                a0.StoreUnsafe(ref d, (nuint)i);
                a1.StoreUnsafe(ref d, (nuint)(i + 4));
                a2.StoreUnsafe(ref d, (nuint)(i + 8));
                a3.StoreUnsafe(ref d, (nuint)(i + 12));
                a4.StoreUnsafe(ref d, (nuint)(i + 16));
                a5.StoreUnsafe(ref d, (nuint)(i + 20));
                a6.StoreUnsafe(ref d, (nuint)(i + 24));
                a7.StoreUnsafe(ref d, (nuint)(i + 28));
            }
        }

        // The rest, tap by tap, in the same order per element.
        Span<float> tail = destination[i..];
        for (int k = 0; k < weights.Length; k++)
        {
            Accumulate(source.Slice(i + (k * 4), tail.Length), weights[k], tail, k == 0);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddTap(ref Vector256<float> sum, Vector256<float> v, ReadOnlySpan<float> weights, int k, int count, int j)
    {
        if (j < count && (uint)(k - j) < (uint)weights.Length)
        {
            sum += v * weights[k - j];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddTap(ref Vector128<float> sum, Vector128<float> v, ReadOnlySpan<float> weights, int k, int count, int j)
    {
        if (j < count && (uint)(k - j) < (uint)weights.Length)
        {
            sum += v * weights[k - j];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(Vector256<float> sum, ref float outputs, int rowLength, int i, int count, int j)
    {
        if (j < count)
        {
            sum.StoreUnsafe(ref outputs, (nuint)((j * rowLength) + i));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(Vector128<float> sum, ref float outputs, int rowLength, int i, int count, int j)
    {
        if (j < count)
        {
            sum.StoreUnsafe(ref outputs, (nuint)((j * rowLength) + i));
        }
    }

    /// <summary><c>destination[i] = (first ? 0 : destination[i]) + weight × source[i]</c>, with the first tap stored, not added.</summary>
    internal static void Accumulate(ReadOnlySpan<float> source, float weight, Span<float> destination, bool first)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated && source.Length >= destination.Length)
        {
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> product = Vector256.LoadUnsafe(ref s, (nuint)i) * weight;
                (first ? product : Vector256.LoadUnsafe(ref d, (nuint)i) + product).StoreUnsafe(ref d, (nuint)i);
            }
        }
        else if (Vector128.IsHardwareAccelerated && source.Length >= destination.Length)
        {
            ref float s = ref MemoryMarshal.GetReference(source);
            ref float d = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> product = Vector128.LoadUnsafe(ref s, (nuint)i) * weight;
                (first ? product : Vector128.LoadUnsafe(ref d, (nuint)i) + product).StoreUnsafe(ref d, (nuint)i);
            }
        }

        AccumulateScalar(source, weight, destination, first, i);
    }

    /// <summary>The reference for <see cref="Accumulate"/>, from element <paramref name="from"/> on.</summary>
    internal static void AccumulateScalar(ReadOnlySpan<float> source, float weight, Span<float> destination, bool first, int from = 0)
    {
        for (int i = from; i < destination.Length; i++)
        {
            float product = source[i] * weight;
            destination[i] = first ? product : destination[i] + product;
        }
    }

    /// <summary>Box-filters a row padded by <paramref name="radius"/> pixels on each side with a running sum.</summary>
    internal static void BoxRow(ReadOnlySpan<float> source, int radius, Span<float> destination)
    {
        ReadOnlySpan<Vector4> s = MemoryMarshal.Cast<float, Vector4>(source);
        Span<Vector4> d = MemoryMarshal.Cast<float, Vector4>(destination);
        int window = (2 * radius) + 1;
        float scale = 1f / window;
        Vector4 sum = Vector4.Zero;
        for (int k = 0; k < window; k++)
        {
            sum += s[k];
        }

        for (int x = 0; x < d.Length; x++)
        {
            d[x] = sum * scale;
            if (x + window < s.Length)
            {
                sum += s[x + window] - s[x];
            }
        }
    }
}
