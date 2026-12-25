using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Barcodes.PrintCheck;

/// <summary>
/// Checks one barcode the reader found: straightens the direction of its scan lines, finds how tall its bars are, and measures
/// ten lines across them.
/// </summary>
internal sealed class SymbolCheck
{
    private const int Lines = 10, Parameters = 8;

    private readonly ReflectanceImage _image;
    private readonly ScanProfile _profile = new() { Samples = [] };

    // The line across the middle of the reader's read: its origin at the first bar, the reading direction, and across the bars.
    private Vector2 _origin, _along, _across;

    // How far the bars reach from the origin along the reading direction, and the first and last edges' tolerance.
    private float _length;

    private BarcodePrintEdition _edition;

    // The reader's setting, to read a measured Code 39 symbol the same way again.
    private bool _code39FullAscii;

    private SymbolCheck(ReflectanceImage image) => _image = image;

    public static BarcodePrintCheck Run(ReflectanceImage image, BarcodeResult barcode, BarcodePrintCheckOptions options, double? dotsPerInch)
    {
        if (barcode.Inverted)
        {
            return new BarcodePrintCheck(barcode, BarcodePrintIssue.LightOnDark);
        }

        return new SymbolCheck(image).Check(barcode, options, dotsPerInch);
    }

    private BarcodePrintCheck Check(BarcodeResult barcode, BarcodePrintCheckOptions options, double? dotsPerInch)
    {
        _code39FullAscii = options.Reader?.Code39FullAscii ?? false;
        var none = new BarcodePrintCheck(barcode, BarcodePrintIssue.NotMeasurable);
        Vector2 from = barcode.Corners[0], to = barcode.Corners[1];

        // A stacked DataBar's read runs from one row to another; its rows are not scan lines across one set of bars.
        _length = Vector2.Distance(from, to);
        if (!(_length >= 8))
        {
            return none;
        }

        _along = (to - from) / _length;
        _across = new Vector2(-_along.Y, _along.X);

        // Row and column scans name pixels by their top-left corners; measure through their centers.
        _origin = from + (Vector2.Abs(_across) * 0.5f);
        if (!Straighten() || !FindBars(out List<float> reference))
        {
            return none;
        }

        // Not the smallest element: a void or a spot makes slivers. An eighth of a symbol's elements are narrow ones for sure.
        float[] sorted = Widths(reference).ToArray();
        sorted.AsSpan().Sort();
        float narrowest = sorted[sorted.Length / 8];
        if (narrowest < 0.6 * PrintLimits.MinimumBarWidth)
        {
            return new BarcodePrintCheck(barcode, BarcodePrintIssue.TooFewPixels) { BarWidth = narrowest };
        }

        (float top, float bottom) = Height(reference, narrowest);
        float height = bottom - top;

        // The bar width, from the middle line.
        Span<float> widths = Widths(reference);
        if (!SymbolElements.TryRead(widths, barcode, _code39FullAscii, out _, out double width) || !(width > 0))
        {
            width = narrowest;
        }

        double? millimeters = options.BarWidthMillimeters ?? (dotsPerInch is double dpi ? width / dpi * 25.4 : null);
        double spotMillimeters = millimeters is double x ? PrintLimits.Spot(x) : 0;
        bool estimated = spotMillimeters == 0;
        double spot = estimated ? PrintLimits.EstimatedSpot * narrowest : spotMillimeters / millimeters!.Value * width;

        // The bars are found the same way in both editions; the lines that are measured are cut by the edition's rules.
        _edition = options.Edition;
        _profile.Edition = _edition;
        var lines = new BarcodePrintScanLine[Lines];
        var paper = new List<byte>();
        var ink = new List<byte>();
        bool anyDecoded = false;
        for (int i = 0; i < Lines; i++)
        {
            // Evenly over the middle 80% of the bars' height.
            float offset = top + (height * (0.1f + (0.08f * (i + 0.5f))));
            if (Measure(barcode, offset, width, spot, paper, ink) is not BarcodePrintScanLine line)
            {
                return none;
            }

            lines[i] = line;
            anyDecoded |= line.Measurements[(int)BarcodePrintParameter.Decode].Value != 0;
        }

        if (width < PrintLimits.MinimumBarWidth)
        {
            return new BarcodePrintCheck(barcode, BarcodePrintIssue.TooFewPixels) { BarWidth = width };
        }

        if (!options.AcceptClipped && Median(paper) == 255 && Median(ink) == 0)
        {
            return new BarcodePrintCheck(barcode, BarcodePrintIssue.Clipped) { BarWidth = width };
        }

        // A stacked DataBar row holds only part of the symbol, so no line of it reads.
        if (!anyDecoded && barcode.Format is BarcodeFormat.DataBar or BarcodeFormat.DataBarExpanded && widths.Length < (barcode.Format == BarcodeFormat.DataBar ? 35 : 0))
        {
            return none;
        }

        var measurements = new BarcodePrintMeasurement[Parameters];
        double score = 0;
        foreach (BarcodePrintScanLine line in lines)
        {
            score += line.Score;
        }

        for (int m = 0; m < Parameters; m++)
        {
            double value = 0, mean = 0;
            foreach (BarcodePrintScanLine line in lines)
            {
                value += line.Measurements[m].Value;
                mean += line.Measurements[m].Score;
            }

            measurements[m] = new BarcodePrintMeasurement((BarcodePrintParameter)m, value / Lines, PrintLimits.Round(mean / Lines, _edition));
        }

        return new BarcodePrintCheck(barcode, lines, measurements, PrintLimits.Round(score / Lines, _edition))
        {
            BarWidth = width,
            SpotDiameter = spot,
            SpotEstimated = estimated,
            Calibrated = options.Calibration is not null,
        };
    }

    private static int Median(List<byte> values)
    {
        if (values.Count == 0)
        {
            return -1;
        }

        values.Sort();
        return values[values.Count / 2];
    }

    private static Span<float> Widths(List<float> edges)
    {
        float[] widths = new float[Math.Max(0, edges.Count - 1)];
        for (int i = 0; i < widths.Length; i++)
        {
            widths[i] = edges[i + 1] - edges[i];
        }

        return widths;
    }

    // ---- Finding the bars ----

    private const float Step = 0.25f;

    /// <summary>
    /// The edges of the line across the bars at <paramref name="offset"/> from the middle line, in pixels from the origin along
    /// it, over the reader's read and a little more. Point samples: this finds the bars, it does not measure them.
    /// </summary>
    private bool Trace(float offset, List<float> edges)
    {
        float margin = (_length * 0.06f) + 2;
        int count = (int)MathF.Ceiling((_length + (2 * margin)) / Step) + 1;
        if (_profile.Samples.Length < count)
        {
            _profile.Samples = new float[count];
        }

        Vector2 start = _origin + (_across * offset) - (_along * margin);
        if (!_image.Contains(start + (_along * margin)) || !_image.Contains(start + (_along * (margin + _length - 1))))
        {
            edges.Clear();
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            _profile.Samples[i] = _image.At(start + (_along * (i * Step))) * 100;
        }

        _profile.Count = count;
        _profile.Cut(0, count);
        edges.Clear();
        List<float> found = _profile.Edges;

        // The dark runs that reach into the read; what stands beyond it is not the symbol's.
        for (int i = 0; i + 1 < found.Count; i += 2)
        {
            float left = (found[i] * Step) - margin, right = (found[i + 1] * Step) - margin;
            if (right > 1 && left < _length - 1)
            {
                edges.Add(left);
                edges.Add(right);
            }
        }

        return edges.Count >= 6;
    }

    /// <summary>
    /// Turns the scan direction square to the bars: the edges of lines a little above and below sit where the middle line's do,
    /// shifted by the bars' lean.
    /// </summary>
    private bool Straighten()
    {
        var middle = new List<float>();
        var other = new List<float>();
        var shifts = new List<float>();
        for (float distance = 2; distance <= 32; distance *= 2)
        {
            if (!Trace(0, middle))
            {
                return false;
            }

            float tolerance = float.MaxValue;
            for (int i = 0; i + 1 < middle.Count; i++)
            {
                tolerance = MathF.Min(tolerance, middle[i + 1] - middle[i]);
            }

            tolerance = MathF.Max(0.5f, tolerance * 0.75f);
            float lean = 0;
            int sides = 0;
            foreach (float side in (ReadOnlySpan<float>)[distance, -distance])
            {
                if (Trace(side, other) && Matches(middle, other, tolerance, shifts) >= 0.85)
                {
                    shifts.Sort();
                    lean += shifts[shifts.Count / 2] / side;
                    sides++;
                }
            }

            if (sides == 0)
            {
                break;
            }

            lean /= sides;
            Vector2 along = Vector2.Normalize(_along - (_across * lean));
            var across = new Vector2(-along.Y, along.X);

            // Turn about the middle of the read.
            Vector2 center = _origin + (_along * (_length / 2));
            _origin = center - (along * (_length / 2));
            (_along, _across) = (along, across);
        }

        return true;
    }

    /// <summary>The share of the reference's edges another line has within a tolerance, with how far each is off.</summary>
    private static double Matches(List<float> reference, List<float> line, float tolerance, List<float> shifts)
    {
        shifts.Clear();
        int at = 0;
        for (int i = 0; i < reference.Count; i++)
        {
            while (at < line.Count && line[at] < reference[i] - tolerance)
            {
                at++;
            }

            // Edges alternate between falling and rising: match like with like.
            for (int j = at; j < line.Count && line[j] <= reference[i] + tolerance; j++)
            {
                if (j % 2 == i % 2)
                {
                    shifts.Add(line[j] - reference[i]);
                    break;
                }
            }
        }

        return (double)shifts.Count / reference.Count;
    }

    private bool FindBars(out List<float> reference)
    {
        reference = [];
        return Trace(0, reference);
    }

    /// <summary>How far the bars reach on either side of the middle line, stopping where a run of lines no longer match it.</summary>
    private (float Top, float Bottom) Height(List<float> reference, float narrowest)
    {
        float tolerance = MathF.Max(0.75f, narrowest * 0.6f);
        float step = MathF.Max(1, narrowest / 4);
        int allowed = (int)MathF.Ceiling(MathF.Max(3, narrowest) / step);
        var line = new List<float>();
        var shifts = new List<float>();
        Span<float> reach = stackalloc float[2];
        for (int side = 0; side < 2; side++)
        {
            float sign = side == 0 ? -1 : 1;
            int missed = 0;
            for (float offset = step; missed <= allowed; offset += step)
            {
                if (Trace(sign * offset, line) && Matches(reference, line, tolerance, shifts) >= 0.85)
                {
                    reach[side] = offset;
                    missed = 0;
                }
                else
                {
                    missed++;
                }
            }
        }

        return (-reach[0], reach[1] + 1);
    }

    // ---- Measuring ----

    private BarcodePrintScanLine? Measure(BarcodeResult barcode, float offset, double width, double spot, List<byte> paper, List<byte> ink)
    {
        (double before, double after) = PrintLimits.QuietZone(barcode.Format, barcode.AddOn is not null);

        // A format without a quiet zone still has a space beside its outer bars.
        float wantedBefore = (float)(Math.Max(before, 1) * width), wantedAfter = (float)(Math.Max(after, 1) * width);
        float beyond = (float)(2 * width) + 2;
        float step = (float)Math.Clamp(width / 16, 0.1, 0.25);
        Vector2 start = _origin + (_across * offset) - (_along * (wantedBefore + beyond));
        int count = (int)MathF.Ceiling((wantedBefore + _length + wantedAfter + (2 * beyond)) / step) + 1;
        if (count > 1 << 22)
        {
            return null;
        }

        if (_profile.Samples.Length < count)
        {
            _profile.Samples = new float[count];
        }

        // Only what lies in the picture is measured.
        int first = 0, last = count;
        while (first < last && !_image.Contains(start + (_along * (first * step))))
        {
            first++;
        }

        while (last > first && !_image.Contains(start + (_along * ((last - 1) * step))))
        {
            last--;
        }

        float[] samples = _profile.Samples;
        _image.Spot(start + (_along * (first * step)), _along, step, spot, samples.AsSpan(first, last - first));

        _profile.Count = count;

        // First over the reader's read, to find the outer bars; then over those and their quiet zones.
        float origin = wantedBefore + beyond;
        _profile.Cut(Math.Max(first, (int)((origin - (2 * width)) / step)), Math.Min(last, (int)((origin + _length + (2 * width)) / step)));
        var edges = new List<float>(_profile.Edges.Count);
        foreach (ref readonly float edge in CollectionsMarshal.AsSpan(_profile.Edges))
        {
            edges.Add(edge);
        }

        // The reader's read of a DataBar pair ends one guard bar short.
        float reach = barcode.Format is BarcodeFormat.DataBar or BarcodeFormat.DataBarExpanded ? (float)(2 * width) : 0;
        float readFrom = (origin - reach) / step, readTo = (origin + _length + reach) / step;
        Trim(edges, readFrom, readTo);
        if (edges.Count < 2)
        {
            return null;
        }

        int from = Math.Max(first, (int)(edges[0] - (wantedBefore / step))), to = Math.Min(last, (int)MathF.Ceiling(edges[^1] + (wantedAfter / step)) + 1);

        // The quiet zones: the space up to the next dark sample, or the picture's edge.
        _profile.Cut(from, to);
        float threshold = _profile.Threshold;
        float left = Space(samples, (int)MathF.Floor(edges[0]), -1, first, last, threshold);
        float right = Space(samples, (int)MathF.Ceiling(edges[^1]), 1, first, last, threshold);
        float quietFrom = edges[0] - MathF.Min(left, wantedBefore / step), quietTo = edges[^1] + MathF.Min(right, wantedAfter / step);
        from = Math.Max(first, (int)MathF.Ceiling(quietFrom));
        to = Math.Min(last, (int)MathF.Floor(quietTo) + 1);
        _profile.Cut(from, to);
        edges.Clear();
        edges.AddRange(_profile.Edges);
        Trim(edges, readFrom, readTo);
        if (edges.Count < 2)
        {
            return null;
        }

        float contrast = _profile.Lightest - _profile.Darkest;
        float lowestEdge = float.MaxValue, uneven = 0;
        float previousSpace = _profile.Highest(quietFrom, edges[0]);
        uneven = _profile.NonUniformity(quietFrom, edges[0]);
        for (int i = 0; i + 1 < edges.Count; i++)
        {
            bool bar = i % 2 == 0;
            uneven = MathF.Max(uneven, _profile.NonUniformity(edges[i], edges[i + 1]));
            float middle = (edges[i] + edges[i + 1]) / 2;
            (bar ? ink : paper).Add(_image.Value(start + (_along * (middle * step))));
            if (!bar)
            {
                previousSpace = _profile.Highest(edges[i], edges[i + 1]);
                continue;
            }

            float darkest = _profile.Lowest(edges[i], edges[i + 1]);
            float next = i + 2 < edges.Count ? _profile.Highest(edges[i + 1], edges[i + 2]) : _profile.Highest(edges[i + 1], quietTo);
            lowestEdge = MathF.Min(lowestEdge, MathF.Min(previousSpace, next) - darkest);
        }

        uneven = MathF.Max(uneven, _profile.NonUniformity(edges[^1], quietTo));

        float[] widths = new float[edges.Count - 1];
        for (int i = 0; i < widths.Length; i++)
        {
            widths[i] = (edges[i + 1] - edges[i]) * step;
        }

        bool decoded = SymbolElements.TryRead(widths, barcode, _code39FullAscii, out double decodability, out _);
        double quietBefore = left * step / width, quietAfter = right * step / width;

        // Half a pixel of room for where an edge falls.
        bool quiet = (left * step) + 0.5 >= before * width && (right * step) + 0.5 >= after * width;

        double darkestShare = _profile.Lightest > 0 ? _profile.Darkest / _profile.Lightest * 100 : 100;
        double modulation = contrast > 0 ? Math.Max(0, lowestEdge) / contrast * 100 : 0;
        double defects = contrast > 0 ? uneven / contrast * 100 : 100;
        double room = decoded ? decodability * 100 : 0;
        var measurements = new BarcodePrintMeasurement[Parameters];
        Span<(double Value, double Score)> values =
        [
            (decoded ? 1 : 0, decoded ? 4 : 0),
            (darkestShare, darkestShare <= PrintLimits.MaximumBarShare ? 4 : 0),
            (lowestEdge, lowestEdge >= PrintLimits.MinimumEdgeContrast ? 4 : 0),
            (Math.Min(quietBefore, quietAfter), quiet ? 4 : 0),
            (contrast, PrintLimits.Score(BarcodePrintParameter.SymbolContrast, contrast, _edition)),
            (modulation, PrintLimits.Score(BarcodePrintParameter.Modulation, modulation, _edition)),
            (defects, PrintLimits.Score(BarcodePrintParameter.Defects, defects, _edition)),
            (room, PrintLimits.Score(BarcodePrintParameter.Decodability, room, _edition)),
        ];
        double score = 4;
        for (int i = 0; i < Parameters; i++)
        {
            measurements[i] = new BarcodePrintMeasurement((BarcodePrintParameter)i, values[i].Value, values[i].Score);
            score = Math.Min(score, values[i].Score);
        }

        return new BarcodePrintScanLine(start + (_along * (from * step)), start + (_along * (to * step)), score, measurements);
    }

    /// <summary>Keeps the dark runs that reach into the read, from <paramref name="from"/> to <paramref name="to"/> in samples.</summary>
    private static void Trim(List<float> edges, float from, float to)
    {
        int kept = 0;
        for (int i = 0; i + 1 < edges.Count; i += 2)
        {
            if (edges[i + 1] > from + 2 && edges[i] < to - 2)
            {
                edges[kept++] = edges[i];
                edges[kept++] = edges[i + 1];
            }
        }

        edges.RemoveRange(kept, edges.Count - kept);
    }

    /// <summary>How many samples of space lie from an outer bar's edge to the next dark sample or the end of the picture.</summary>
    private static float Space(float[] samples, int at, int direction, int first, int last, float threshold)
    {
        // Past the edge's own slope.
        int i = at;
        while (i >= first && i < last && samples[i] < threshold)
        {
            i += direction;
        }

        while (i >= first && i < last && samples[i] >= threshold)
        {
            i += direction;
        }

        return Math.Abs(i - at);
    }
}
