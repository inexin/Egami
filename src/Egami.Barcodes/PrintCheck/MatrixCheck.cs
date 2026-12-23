using System.Numerics;

using Egami.Barcodes.Matrix;
using Egami.Barcodes.Reading;

namespace Egami.Barcodes.PrintCheck;

/// <summary>
/// Checks one QR Code, Micro QR Code or Data Matrix the reader found: fits its grid to the edges in the picture, reads each
/// module through a round spot and scores the symbol as a whole. Module coordinates run from (0, 0) at the symbol's top left
/// to (width, height); a module's center is at its column and row plus one half.
/// </summary>
internal sealed class MatrixCheck
{
    private const int Bins = 1000, Around = 4;

    private readonly ReflectanceImage _image;
    private readonly BarcodeResult _barcode;
    private readonly int _width, _height, _quiet;

    // Maps the reader's module coordinates to the picture, and the fitted grid's correction to them: du and dv as
    // a0 + a1 u + a2 v + a3 u v, with u and v from -0.5 to 0.5 across the symbol.
    private readonly Perspective _transform;
    private readonly double[] _du = new double[4], _dv = new double[4];
    private bool _swap;
    private double _spot;

    // The last module values the edges were looked for in, and those edges; each fit fills them again.
    private readonly float[] _centers;
    private readonly List<(bool Vertical, double Line, double Along, double At, int Sign)> _edges;

    private MatrixCheck(ReflectanceImage image, BarcodeResult barcode, Size size)
    {
        _image = image;
        _barcode = barcode;
        (_width, _height) = (size.Width, size.Height);
        _quiet = barcode.Format switch { BarcodeFormat.Qr => 4, BarcodeFormat.MicroQr => 2, _ => 1 };
        _transform = Perspective.QuadToQuad(
            [new(0, 0), new(_width, 0), new(_width, _height), new(0, _height)],
            barcode.Corners.ToArray());
        _centers = new float[_width * _height];
        _edges = new(_width * _height * 5 / 4);
    }

    public static BarcodePrintCheck Run(ReflectanceImage image, BarcodeResult barcode, BarcodePrintCheckOptions options, double? dotsPerInch)
    {
        if (barcode.Inverted)
        {
            return new BarcodePrintCheck(barcode, BarcodePrintIssue.LightOnDark);
        }

        return barcode.SymbolSize is Size size && barcode.Corners.Count == 4
            ? new MatrixCheck(image, barcode, size).Check(options, dotsPerInch)
            : new BarcodePrintCheck(barcode, BarcodePrintIssue.NotMeasurable);
    }

    private BarcodePrintCheck Check(BarcodePrintCheckOptions options, double? dotsPerInch)
    {
        (double across, double down) = Pitch();
        double module = (across + down) / 2;
        if (!(module >= PrintLimits.MinimumModuleWidth))
        {
            return new BarcodePrintCheck(_barcode, BarcodePrintIssue.TooFewPixels) { BarWidth = module };
        }

        // 80 % of the module (GS1 General Specifications); of the given one when both it and the resolution are known.
        bool estimated = options.BarWidthMillimeters is null && dotsPerInch is null;
        _spot = options.BarWidthMillimeters is double mm && dotsPerInch is double dpi
            ? Math.Min(PrintLimits.EstimatedSpot * mm / 25.4 * dpi, 4 * module)
            : PrintLimits.EstimatedSpot * module;

        var none = new BarcodePrintCheck(_barcode, BarcodePrintIssue.NotMeasurable);
        if (!Contrast(out double contrast, out double threshold))
        {
            return none;
        }

        Align(threshold);
        Fit(threshold);
        Fit(threshold);
        if (!Contrast(out contrast, out threshold))
        {
            return none;
        }

        // The modules through the spot, and the decode with the one threshold halfway between lightest and darkest.
        float[] values = new float[_width * _height];
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                values[(y * _width) + x] = At(x + 0.5, y + 0.5);
            }
        }

        if (!options.AcceptClipped && Clipped(values, threshold))
        {
            return new BarcodePrintCheck(_barcode, BarcodePrintIssue.Clipped) { BarWidth = module };
        }

        PrintTrace? trace = Decode(values, threshold);
        bool decoded = trace is not null;

        // For the other measurements, what the symbol should be: from another threshold when the one does not read.
        foreach (double step in (ReadOnlySpan<double>)[-0.1, 0.1, -0.2, 0.2, -0.3, 0.3])
        {
            trace ??= Decode(values, threshold + (step * contrast));
        }

        var measurements = new List<BarcodePrintMeasurement>
        {
            new(BarcodePrintParameter.Decode, decoded ? 1 : 0, decoded ? 4 : 0),
            new(BarcodePrintParameter.SymbolContrast, contrast, PrintLimits.Score(BarcodePrintParameter.SymbolContrast, contrast)),
        };
        if (trace is not null)
        {
            Measure(trace, values, threshold, contrast, measurements);
        }

        double score = 4;
        foreach (BarcodePrintMeasurement measurement in measurements)
        {
            score = Math.Min(score, measurement.Score);
        }

        return new BarcodePrintCheck(_barcode, [], [.. measurements], score)
        {
            BarWidth = module,
            SpotDiameter = _spot,
            SpotEstimated = estimated,
            Calibrated = options.Calibration is not null,
        };
    }

    // ---- The grid ----

    private Vector2 Map(double u, double v) => _transform.Map((float)u, (float)v);

    /// <summary>The point of the reader's module coordinates that a point of the fitted grid lies at.</summary>
    private (double U, double V) Warp(double u, double v)
    {
        double s = (u / _width) - 0.5, t = (v / _height) - 0.5;
        return (u + _du[0] + (_du[1] * s) + (_du[2] * t) + (_du[3] * s * t), v + _dv[0] + (_dv[1] * s) + (_dv[2] * t) + (_dv[3] * s * t));
    }

    private Vector2 Point(double u, double v)
    {
        (double a, double b) = Warp(u, v);
        return Map(a, b);
    }

    private (double Across, double Down) Pitch() => (
        Vector2.Distance(Point(0, _height / 2.0), Point(_width, _height / 2.0)) / _width,
        Vector2.Distance(Point(_width / 2.0, 0), Point(_width / 2.0, _height)) / _height);

    private float At(double u, double v) => _image.Disk(Point(u, v), _spot);

    /// <summary>
    /// Symbol contrast: the average of the lightest 1% of the symbol and its quiet zone less that of the darkest 1%, and the
    /// threshold halfway between the two.
    /// </summary>
    private bool Contrast(out double contrast, out double threshold)
    {
        Span<int> histogram = stackalloc int[Bins + 1];
        int count = 0;
        for (double v = -_quiet + (1.0 / 6); v < _height + _quiet; v += 1.0 / 3)
        {
            for (double u = -_quiet + (1.0 / 6); u < _width + _quiet; u += 1.0 / 3)
            {
                Vector2 point = Point(u, v);
                if (_image.Contains(point))
                {
                    histogram[Math.Clamp((int)((_image.Disk(point, _spot) * (Bins / 100f)) + 0.5f), 0, Bins)]++;
                    count++;
                }
            }
        }

        contrast = threshold = 0;
        if (count < 100)
        {
            return false;
        }

        double low = Tail(histogram, count / 100, 0, 1), high = Tail(histogram, count / 100, Bins, -1);
        contrast = high - low;
        threshold = (high + low) / 2;
        return contrast > 1;
    }

    /// <summary>The average of the <paramref name="count"/> values at one end of the histogram, in percent.</summary>
    private static double Tail(ReadOnlySpan<int> histogram, int count, int from, int step)
    {
        double sum = 0;
        int left = count;
        for (int i = from; left > 0 && i >= 0 && i <= Bins; i += step)
        {
            int take = Math.Min(left, histogram[i]);
            sum += take * (double)i;
            left -= take;
        }

        return sum / count * 100 / Bins;
    }

    /// <summary>
    /// Moves each corner of the grid by up to half a module to where the module centers of its quarter are furthest from the
    /// threshold: the reader needs only the right side of it, and its corner can be far enough off to mistake an edge.
    /// </summary>
    private void Align(double threshold)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            foreach ((int s, int t) in (ReadOnlySpan<(int, int)>)[(-1, -1), (1, -1), (1, 1), (-1, 1)])
            {
                double best = Clearness(threshold, s, t);
                (double U, double V) move = default;
                foreach (double du in (ReadOnlySpan<double>)[0, -0.25, 0.25, -0.5, 0.5])
                {
                    foreach (double dv in (ReadOnlySpan<double>)[0, -0.25, 0.25, -0.5, 0.5])
                    {
                        Move(s, t, du, dv);
                        double clearness = Clearness(threshold, s, t);
                        Move(s, t, -du, -dv);

                        // Only a clear gain moves a corner: a sharp picture reads alike over much of a module.
                        if (clearness > best * 1.005)
                        {
                            (best, move) = (clearness, (du, dv));
                        }
                    }
                }

                Move(s, t, move.U, move.V);
            }
        }
    }

    /// <summary>Adds a move of one corner (s and t are -1 or 1) to the correction, fading to nothing at the other three.</summary>
    private void Move(int s, int t, double du, double dv)
    {
        foreach ((double[] a, double d) in (ReadOnlySpan<(double[], double)>)[(_du, du), (_dv, dv)])
        {
            a[0] += d / 4;
            a[1] += d * s / 2;
            a[2] += d * t / 2;
            a[3] += d * s * t;
        }
    }

    private double Clearness(double threshold, int s, int t)
    {
        double sum = 0;
        for (int y = t < 0 ? 0 : _height / 2; y < (t < 0 ? (_height + 1) / 2 : _height); y++)
        {
            for (int x = s < 0 ? 0 : _width / 2; x < (s < 0 ? (_width + 1) / 2 : _width); x++)
            {
                sum += Math.Abs((_image.At(Point(x + 0.5, y + 0.5)) * 100) - threshold);
            }
        }

        return sum;
    }

    /// <summary>
    /// Finds where each edge between a light and a dark module lies and moves the grid to fit them by least squares. The edges
    /// of dark modules that are all too large or too small move in opposite directions, so that growth is fitted apart.
    /// </summary>
    private void Fit(double threshold)
    {
        var across = new LeastSquares();
        var down = new LeastSquares();
        foreach ((bool vertical, double line, double along, double at, int sign) in Edges(threshold))
        {
            (double u, double v) = vertical ? (line, along) : (along, line);
            (double a, double b) = vertical ? Warp(at, along) : Warp(along, at);
            double s = (u / _width) - 0.5, t = (v / _height) - 0.5;
            (vertical ? across : down).Add([1, s, t, s * t, sign], vertical ? a - u : b - v);
        }

        across.Solve(_du);
        down.Solve(_dv);
    }

    /// <summary>
    /// The edges between neighboring modules that differ: whether the edge runs down, the grid line it should lie on, where it
    /// is along that line, where it was found across it, and +1 when its dark side is before it, -1 when after.
    /// </summary>
    private List<(bool Vertical, double Line, double Along, double At, int Sign)> Edges(double threshold)
    {
        float[] values = _centers;
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                values[(y * _width) + x] = At(x + 0.5, y + 0.5);
            }
        }

        var edges = _edges;
        edges.Clear();
        Span<float> samples = stackalloc float[9];
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                bool dark = values[(y * _width) + x] < threshold;
                foreach (bool vertical in (ReadOnlySpan<bool>)[true, false])
                {
                    if (vertical ? x + 1 >= _width : y + 1 >= _height)
                    {
                        continue;
                    }

                    if ((values[vertical ? (y * _width) + x + 1 : ((y + 1) * _width) + x] < threshold) == dark)
                    {
                        continue;
                    }

                    // From one center to the next; the crossing of the threshold nearest the middle.
                    double best = double.NaN;
                    for (int i = 0; i < samples.Length; i++)
                    {
                        double step = i / (samples.Length - 1.0);
                        samples[i] = vertical ? At(x + 0.5 + step, y + 0.5) : At(x + 0.5, y + 0.5 + step);
                        if (i > 0 && (samples[i - 1] < threshold) != (samples[i] < threshold))
                        {
                            double found = (i - 1 + ((threshold - samples[i - 1]) / (samples[i] - samples[i - 1]))) / (samples.Length - 1.0);
                            if (double.IsNaN(best) || Math.Abs(found - 0.5) < Math.Abs(best - 0.5))
                            {
                                best = found;
                            }
                        }
                    }

                    if (!double.IsNaN(best))
                    {
                        edges.Add(vertical
                            ? (true, x + 1, y + 0.5, x + 0.5 + best, dark ? 1 : -1)
                            : (false, y + 1, x + 0.5, y + 0.5 + best, dark ? 1 : -1));
                    }
                }
            }
        }

        return edges;
    }

    // ---- Decoding ----

    private PrintTrace? Decode(float[] values, double threshold)
    {
        bool[] cells = new bool[values.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = values[i] < threshold;
        }

        BarcodeModules grid = BarcodeModules.Wrap(_width, _height, cells);
        foreach (bool swap in (ReadOnlySpan<bool>)[false, true])
        {
            if (swap && _width != _height)
            {
                break;
            }

            BarcodeModules oriented = swap ? QrDecoder.Transpose(grid) : grid;
            var trace = new PrintTrace();
            DecodedData? data = _barcode.Format switch
            {
                BarcodeFormat.Qr => QrDecoder.Decode(oriented, trace),
                BarcodeFormat.MicroQr => MicroQrDecoder.Decode(oriented, trace),
                _ => DataMatrixDecoder.Decode(oriented, trace),
            };
            if (data is not null && data.Text == _barcode.Text)
            {
                _swap = swap;
                return trace;
            }
        }

        return null;
    }

    private bool Clipped(float[] values, double threshold)
    {
        var light = new List<byte>();
        var dark = new List<byte>();
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                (values[(y * _width) + x] < threshold ? dark : light).Add(_image.Value(Point(x + 0.5, y + 0.5)));
            }
        }

        if (light.Count == 0 || dark.Count == 0)
        {
            return false;
        }

        light.Sort();
        dark.Sort();
        return light[light.Count / 2] == 255 && dark[dark.Count / 2] == 0;
    }

    // ---- Measurements ----

    private void Measure(PrintTrace trace, float[] values, double threshold, double contrast, List<BarcodePrintMeasurement> measurements)
    {
        // The module of the grid as read that a module of the symbol, turned the way the decoder reads it, is.
        int Read(int module) => _swap ? ((module % _width) * _width) + (module / _width) : module;

        // Each codeword's modulation is that of its weakest module; one that reads wrong has none.
        var blocks = new List<(double[] Modulations, int CheckCount)>();
        double unused = 100;
        foreach (PrintBlock block in trace.Blocks)
        {
            double[] modulations = new double[block.Modules.Length / 8];
            for (int c = 0; c < modulations.Length; c++)
            {
                double weakest = 200;
                for (int bit = 0; bit < 8; bit++)
                {
                    int module = block.Modules[(c * 8) + bit];
                    if (module < 0)
                    {
                        continue;
                    }

                    float value = values[Read(module)];
                    bool right = (value < threshold) == trace.Dark[module];
                    weakest = Math.Min(weakest, right ? 200 * Math.Abs(value - threshold) / contrast : 0);
                }

                modulations[c] = weakest;
            }

            blocks.Add((modulations, block.CheckCount));
            unused = Math.Min(unused, Unused(block.Errors, block.CheckCount));
        }

        (double modulation, double modulationScore) = Modulation(blocks);
        measurements.Add(new(BarcodePrintParameter.Modulation, modulation, modulationScore));
        measurements.Add(new(BarcodePrintParameter.UnusedErrorCorrection, unused, PrintLimits.Score(BarcodePrintParameter.UnusedErrorCorrection, unused)));

        (double damage, double damageScore) = Damage(trace, values, threshold);
        measurements.Add(new(BarcodePrintParameter.FixedPatternDamage, damage, damageScore));

        (double across, double down) = Pitch();
        double axial = Math.Abs(across - down) / ((across + down) / 2) * 100;
        measurements.Add(new(BarcodePrintParameter.AxialNonuniformity, axial, PrintLimits.Score(BarcodePrintParameter.AxialNonuniformity, axial)));

        (double grid, double growth) = Grid(threshold);
        measurements.Add(new(BarcodePrintParameter.GridNonuniformity, grid, PrintLimits.Score(BarcodePrintParameter.GridNonuniformity, grid)));
        measurements.Add(new(BarcodePrintParameter.PrintGrowth, growth, PrintLimits.Score(BarcodePrintParameter.PrintGrowth, Math.Abs(growth))));
    }

    private static double Unused(int errors, int checkCount) => Math.Max(0, 100 - (200.0 * errors / checkCount));

    /// <summary>
    /// The modulation grade: the highest grade such that, counting every codeword under it as an error, the unused error
    /// correction still earns that grade. The value is the weakest codeword counted as good at that grade.
    /// </summary>
    private static (double Value, double Score) Modulation(List<(double[] Modulations, int CheckCount)> blocks)
    {
        var levels = new SortedSet<double> { 4 };
        foreach ((double[] modulations, _) in blocks)
        {
            foreach (double m in modulations)
            {
                levels.Add(PrintLimits.MatrixModulation(m));
            }
        }

        double best = 0;
        foreach (double level in levels.Reverse())
        {
            if (level <= best)
            {
                break;
            }

            double unused = 100;
            foreach ((double[] modulations, int checkCount) in blocks)
            {
                int under = modulations.Count(m => PrintLimits.MatrixModulation(m) < level);
                unused = Math.Min(unused, Unused(under, checkCount));
            }

            best = Math.Max(best, Math.Min(level, PrintLimits.Score(BarcodePrintParameter.UnusedErrorCorrection, unused)));
        }

        double value = 200;
        foreach ((double[] modulations, _) in blocks)
        {
            foreach (double m in modulations)
            {
                if (PrintLimits.MatrixModulation(m) >= best)
                {
                    value = Math.Min(value, m);
                }
            }
        }

        return (Math.Min(value, 100), best);
    }

    /// <summary>
    /// The largest distance from the fitted grid of the edges around a part of the symbol, in percent of a module, and by how
    /// much dark modules are too large (or too small, when negative), the worse of across and down, in percent of a module.
    /// </summary>
    private (double Grid, double Growth) Grid(double threshold)
    {
        var edges = Edges(threshold);
        Span<double> growth = stackalloc double[2], count = stackalloc double[2];
        foreach ((bool vertical, double line, _, double at, int sign) in edges)
        {
            growth[vertical ? 0 : 1] += sign * (at - line);
            count[vertical ? 0 : 1]++;
        }

        for (int axis = 0; axis < 2; axis++)
        {
            growth[axis] = count[axis] > 0 ? growth[axis] / count[axis] : 0;
        }

        // Averaged over cells of a few modules, so that one edge's noise is not taken for a misplaced module.
        int columns = (_width + Around - 1) / Around, rows = (_height + Around - 1) / Around;
        var sums = new (double U, double V, int Us, int Vs)[columns * rows];
        foreach ((bool vertical, double line, double along, double at, int sign) in edges)
        {
            (double u, double v) = vertical ? (line, along) : (along, line);
            int cell = (Math.Min((int)v / Around, rows - 1) * columns) + Math.Min((int)u / Around, columns - 1);
            double offset = at - line - (sign * growth[vertical ? 0 : 1]);
            sums[cell] = vertical
                ? (sums[cell].U + offset, sums[cell].V, sums[cell].Us + 1, sums[cell].Vs)
                : (sums[cell].U, sums[cell].V + offset, sums[cell].Us, sums[cell].Vs + 1);
        }

        double worst = 0;
        foreach ((double u, double v, int us, int vs) in sums)
        {
            double du = us >= 3 ? u / us : 0, dv = vs >= 3 ? v / vs : 0;
            worst = Math.Max(worst, Math.Sqrt((du * du) + (dv * dv)));
        }

        double larger = Math.Abs(growth[0]) >= Math.Abs(growth[1]) ? growth[0] : growth[1];
        return (worst * 100, larger * 200);
    }

    // ---- Fixed patterns ----

    /// <summary>
    /// The score of the parts that are the same in every symbol, the worst of them, and the share of their modules that read
    /// wrong, in percent.
    /// </summary>
    private (double Value, double Score) Damage(PrintTrace trace, float[] values, double threshold)
    {
        var parts = new Parts(this, trace, values, threshold);
        double score = _barcode.Format switch
        {
            BarcodeFormat.Qr => parts.Qr(),
            BarcodeFormat.MicroQr => parts.MicroQr(),
            _ => parts.DataMatrix(),
        };
        return (parts.Total == 0 ? 0 : 100.0 * parts.Wrong / parts.Total, PrintLimits.Round(score));
    }

    private sealed class Parts(MatrixCheck check, PrintTrace trace, float[] values, double threshold)
    {
        public int Total { get; private set; }

        public int Wrong { get; private set; }

        private int W => check._width;

        private int H => check._height;

        /// <summary>Whether a module reads dark, in the symbol's own orientation; outside the symbol is the quiet zone.</summary>
        private bool Dark(int x, int y)
        {
            if (check._swap)
            {
                (x, y) = (y, x);
            }

            return x >= 0 && x < check._width && y >= 0 && y < check._height
                ? values[(y * check._width) + x] < threshold
                : check.At(x + 0.5, y + 0.5) < threshold;
        }

        /// <summary>Whether a module reads wrong; one of the quiet zone that the picture does not hold does.</summary>
        private bool IsWrong(int x, int y)
        {
            bool inside = x >= 0 && x < W && y >= 0 && y < H;
            bool wrong = inside
                ? Dark(x, y) != trace.Dark[(y * W) + x]
                : !check._image.Contains(check.Point((check._swap ? y : x) + 0.5, (check._swap ? x : y) + 0.5)) || Dark(x, y);
            Total++;
            Wrong += wrong ? 1 : 0;
            return wrong;
        }

        private int Count(int left, int top, int right, int bottom)
        {
            int wrong = 0;
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    wrong += IsWrong(x, y) ? 1 : 0;
                }
            }

            return wrong;
        }

        public double Qr()
        {
            // Each finder with its separator and the quiet zone beside it.
            double score = Math.Min(
                PrintLimits.ModuleErrors(Count(-4, -4, 8, 8)),
                Math.Min(PrintLimits.ModuleErrors(Count(W - 8, -4, W + 4, 8)), PrintLimits.ModuleErrors(Count(-4, H - 8, 8, H + 4))));
            score = Math.Min(score, PrintLimits.Timing(100.0 * Count(8, 6, W - 8, 7) / (W - 16)));
            score = Math.Min(score, PrintLimits.Timing(100.0 * Count(6, 8, 7, H - 8) / (H - 16)));

            int version = (W - 17) / 4;
            int[] positions = QrMatrix.AlignmentPositions(version);
            int patterns = 0, damaged = 0;
            foreach (int cy in positions)
            {
                foreach (int cx in positions)
                {
                    int last = positions[^1];
                    if (!((cx == 6 && cy == 6) || (cx == last && cy == 6) || (cx == 6 && cy == last)))
                    {
                        patterns++;
                        damaged += Count(cx - 2, cy - 2, cx + 3, cy + 3) > 0 ? 1 : 0;
                    }
                }
            }

            if (patterns > 0)
            {
                score = Math.Min(score, PrintLimits.Alignment(100.0 * damaged / patterns));
            }

            // Two copies each of the format and the version information; a kind's grade is the average of its copies'.
            int first = 0, second = 0;
            foreach ((int x, int y) in (ReadOnlySpan<(int, int)>)[(0, 8), (1, 8), (2, 8), (3, 8), (4, 8), (5, 8), (7, 8), (8, 8), (8, 7), (8, 5), (8, 4), (8, 3), (8, 2), (8, 1), (8, 0)])
            {
                first += IsWrong(x, y) ? 1 : 0;
            }

            for (int i = 14; i >= 0; i--)
            {
                second += (i >= 8 ? IsWrong(8, H - 15 + i) : IsWrong(W - 1 - i, 8)) ? 1 : 0;
            }

            score = Math.Min(score, (PrintLimits.ModuleErrors(first) + PrintLimits.ModuleErrors(second)) / 2);
            if (version >= 7)
            {
                score = Math.Min(score, (PrintLimits.ModuleErrors(Count(W - 11, 0, W - 8, 6)) + PrintLimits.ModuleErrors(Count(0, H - 11, 6, H - 8))) / 2);
            }

            return score;
        }

        public double MicroQr()
        {
            double score = PrintLimits.ModuleErrors(Count(-2, -2, 8, 8));
            score = Math.Min(score, PrintLimits.Timing(100.0 * Count(8, 0, W, 1) / (W - 8)));
            score = Math.Min(score, PrintLimits.Timing(100.0 * Count(0, 8, 1, H) / (H - 8)));
            return Math.Min(score, PrintLimits.ModuleErrors(Count(1, 8, 9, 9) + Count(8, 1, 9, 8)));
        }

        public double DataMatrix()
        {
            DataMatrixTables.Size size = DataMatrixTables.Sizes.First(s => s.Rows == H && s.Columns == W);
            int regionWidth = size.RegionColumns, regionHeight = size.RegionRows;

            // The solid sides and the quiet zones beside them, then the same for the clock tracks. A symbol of several data
            // regions has solid lines and clock tracks inside it too.
            double left = Side(0, 0, 0, 1, H), bottom = Side(0, H - 1, 1, 0, W);
            double leftQuiet = Side(-1, 0, 0, 1, H), bottomQuiet = Side(0, H, 1, 0, W);
            double top = Clock(0, 0, 1, 0, W, 0, -1), right = Clock(W - 1, 0, 0, 1, H, 1, 0);
            double inside = 4;
            for (int x = regionWidth; x < W; x += regionWidth)
            {
                inside = Math.Min(inside, Math.Min(Side(x, 0, 0, 1, H), Track(x - 1, 0, 0, 1, H)));
            }

            for (int y = regionHeight; y < H; y += regionHeight)
            {
                inside = Math.Min(inside, Math.Min(Side(0, y - 1, 1, 0, W), Track(0, y, 1, 0, W)));
            }

            double average = (Math.Min(top, right) + left + bottom + leftQuiet + bottomQuiet) / 5;
            double parts = Math.Min(Math.Min(left, bottom), Math.Min(leftQuiet, bottomQuiet));
            return Math.Min(Math.Min(parts, inside), Math.Min(Math.Min(top, right), PrintLimits.Average(average)));
        }

        /// <summary>A line of modules that are all the same: the share that read wrong; four wrong in a row fail it.</summary>
        private double Side(int x, int y, int dx, int dy, int length)
        {
            int wrong = 0, run = 0, longest = 0;
            for (int i = 0; i < length; i++)
            {
                if (IsWrong(x + (i * dx), y + (i * dy)))
                {
                    wrong++;
                    longest = Math.Max(longest, ++run);
                }
                else
                {
                    run = 0;
                }
            }

            return longest >= 4 ? 0 : PrintLimits.Side(100.0 * wrong / length);
        }

        /// <summary>A clock track passes when at least three of every five modules in a row read right.</summary>
        private double Track(int x, int y, int dx, int dy, int length)
        {
            Span<bool> last = stackalloc bool[5];
            int wrong = 0;
            double score = 4;
            for (int i = 0; i < length; i++)
            {
                wrong -= last[i % 5] ? 1 : 0;
                last[i % 5] = IsWrong(x + (i * dx), y + (i * dy));
                wrong += last[i % 5] ? 1 : 0;
                if (wrong > 2)
                {
                    score = 0;
                }
            }

            return score;
        }

        /// <summary>
        /// An outer clock track with its quiet zone: the track, the quiet zone's modules, and the changes between light and
        /// dark along the quiet zone as a share of those along the track.
        /// </summary>
        private double Clock(int x, int y, int dx, int dy, int length, int outX, int outY)
        {
            int clock = 0, quiet = 0;
            for (int i = 1; i < length; i++)
            {
                clock += Dark(x + (i * dx), y + (i * dy)) != Dark(x + ((i - 1) * dx), y + ((i - 1) * dy)) ? 1 : 0;
                quiet += Dark(x + outX + (i * dx), y + outY + (i * dy)) != Dark(x + outX + ((i - 1) * dx), y + outY + ((i - 1) * dy)) ? 1 : 0;
            }

            double ratio = clock == 0 ? 100 : 100.0 * quiet / clock;
            return Math.Min(Track(x, y, dx, dy, length), Math.Min(PrintLimits.Transitions(ratio), Side(x + outX, y + outY, dx, dy, length)));
        }
    }

    /// <summary>Least squares of five unknowns by the normal equations.</summary>
    private sealed class LeastSquares
    {
        private const int N = 5;
        private readonly double[] _matrix = new double[N * (N + 1)];

        public void Add(ReadOnlySpan<double> row, double value)
        {
            for (int i = 0; i < N; i++)
            {
                for (int j = 0; j < N; j++)
                {
                    _matrix[(i * (N + 1)) + j] += row[i] * row[j];
                }

                _matrix[(i * (N + 1)) + N] += row[i] * value;
            }
        }

        /// <summary>Fills the first four unknowns; a little weight holds those the edges do not settle at zero.</summary>
        public void Solve(Span<double> result)
        {
            double[] m = (double[])_matrix.Clone();
            for (int i = 0; i < N; i++)
            {
                m[(i * (N + 1)) + i] += 1e-6;
            }

            for (int c = 0; c < N; c++)
            {
                for (int r = c + 1; r < N; r++)
                {
                    double factor = m[(r * (N + 1)) + c] / m[(c * (N + 1)) + c];
                    for (int k = c; k <= N; k++)
                    {
                        m[(r * (N + 1)) + k] -= factor * m[(c * (N + 1)) + k];
                    }
                }
            }

            Span<double> x = stackalloc double[N];
            for (int r = N - 1; r >= 0; r--)
            {
                double sum = m[(r * (N + 1)) + N];
                for (int k = r + 1; k < N; k++)
                {
                    sum -= m[(r * (N + 1)) + k] * x[k];
                }

                x[r] = sum / m[(r * (N + 1)) + r];
            }

            x[..4].CopyTo(result);
        }
    }
}
