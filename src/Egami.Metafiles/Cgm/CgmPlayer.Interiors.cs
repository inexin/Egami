using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>The interiors of filled areas (ISO/IEC 8632-1 6.7.4.3): solid, hollow, hatch, pattern, interpolated.</summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumCells = 1 << 18;
    private const int MaximumHatchLines = 20_000;

    /// <summary>
    /// The cells a picture's pattern images may be made again for when the colour table changes, and the least one making
    /// counts, so that small patterns are bounded too.
    /// </summary>
    private const int MaximumRebuiltCells = MaximumCells * 16, SmallestRebuildCost = 1024;

    private readonly Dictionary<int, CgmHatch> _hatches = [];
    private readonly Dictionary<int, (int Columns, int Rows, CgmColour[] Cells)> _patterns = [];
    private readonly Dictionary<int, ((int Colours, float Alpha, CgmColour? Clear) Made, Raster<Rgba8> Image)> _patternImages = [];
    private readonly CgmPath _lines = new();
    private int _colourChanges;
    private int _patternCells;
    private int _rebuiltCells;
    private int _hatchLines;

    /// <summary>HATCH STYLE DEFINITION.</summary>
    private void DefineHatch()
    {
        int index = _reader.ReadIndex();
        bool cross = _reader.ReadEnum(["PARALLEL", "CROSSHATCH"]) == 1;
        CgmPoint first = new(ReadSize(_interiorMode), ReadSize(_interiorMode));
        CgmPoint second = new(ReadSize(_interiorMode), ReadSize(_interiorMode));
        double duty = ReadSize(_interiorMode);
        int count = _reader.ReadInt();
        if (index >= 0 || count is < 1 or > 64 || !(duty > 0))
        {
            NotApplied("a hatch style needs a negative index, a duty cycle and 1 to 64 lines");
            return;
        }

        int[] gaps = new int[count], types = new int[count];
        for (int i = 0; i < count; i++)
        {
            gaps[i] = Math.Max(_reader.ReadInt(), 0);
        }

        for (int i = 0; i < count; i++)
        {
            types[i] = _reader.ReadIndex();
        }

        if (_hatches.Count < MaximumDefinitions || _hatches.ContainsKey(index))
        {
            _hatches[index] = new CgmHatch(cross, first, second, _interiorMode, duty, gaps, types);
        }
    }

    /// <summary>PATTERN TABLE: an array of colours that fills the pattern box, repeated.</summary>
    private void PatternTable()
    {
        int index = _reader.ReadIndex(), columns = _reader.ReadInt(), rows = _reader.ReadInt();
        int precision = _reader.ReadLocalPrecision();
        long cells = (long)columns * rows;
        if (columns < 1 || rows < 1 || cells > MaximumCells - _patternCells || (_patterns.Count >= MaximumDefinitions && !_patterns.ContainsKey(index)))
        {
            NotApplied("a pattern table of this size is left out");
            return;
        }

        // Counted before the cells are read: a table that ends early has been allocated all the same.
        _patternCells += (int)cells;
        CgmColour[] colours = new CgmColour[cells];
        Span<uint> components = stackalloc uint[4];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                int at = (y * columns) + x;
                if (x > 0 && _reader.RowClosed())
                {
                    colours[at] = colours[at - 1];
                }
                else if (_directColour)
                {
                    for (int i = 0; i < _space.Components; i++)
                    {
                        components[i] = _reader.ReadCellValue(precision, index: false);
                    }

                    colours[at] = new CgmColour(-1, _space.Convert(components, precision));
                }
                else
                {
                    colours[at] = new CgmColour((int)Math.Min(_reader.ReadCellValue(precision, index: true), int.MaxValue), null);
                }
            }
        }

        _patterns[index] = (columns, rows, colours);
        _patternImages.Remove(index);
    }

    /// <summary>INTERPOLATED INTERIOR.</summary>
    private void InterpolatedInterior()
    {
        int style = _reader.ReadIndex();
        if (style is < 1 or > 3)
        {
            NotApplied($"interpolation style {style} is not known");
            return;
        }

        double[] geometry = new double[style == 1 ? 2 : 4];
        for (int i = 0; i < geometry.Length; i++)
        {
            geometry[i] = ReadSize(_interiorMode);
        }

        int count = _reader.ReadInt();
        if (count < 0 || count > 256 || (style != 3 && count == 0))
        {
            NotApplied("an interpolated interior needs 1 to 256 stages");
            return;
        }

        double[] stages = new double[style == 3 ? 0 : count];
        for (int i = 0; i < count; i++)
        {
            double stage = _reader.ReadReal();
            if (i < stages.Length)
            {
                stages[i] = stage;
            }
        }

        CgmColour[] colours = new CgmColour[style == 3 ? 3 : stages.Length + 1];
        for (int i = 0; i < colours.Length; i++)
        {
            colours[i] = ReadColour();
        }

        _a.Gradient = new CgmGradient(style, geometry, _interiorMode, stages, colours);
    }

    private void FillInterior(CgmPath area)
    {
        bool found = (_a.Bundled & (15 << 11)) != 0 && _fillBundles.ContainsKey(_a.FillBundle);
        CgmFillBundle bundle = found ? _fillBundles[_a.FillBundle] : default;
        int style = found && IsBundled(11) ? bundle.Style : _a.InteriorStyle;
        CgmColour colour = found && IsBundled(12) ? bundle.Colour : _a.FillColour;
        int hatch = found && IsBundled(13) ? bundle.Hatch : _a.Hatch;
        int pattern = found && IsBundled(14) ? bundle.Pattern : _a.Pattern;
        switch (style)
        {
            case 0:
                break;
            case 1:
                _canvas!.FillPath(area.ToPath(FillRule.EvenOdd), Paint(colour));
                return;
            case 2 when PatternFill(area, pattern):
                return;
            case 3:
                HatchFill(area, hatch, colour);
                return;
            case 4:
                return;
            case 5 when GeometricFill(area, pattern):
                return;
            case 6 when GradientFill(area):
                return;
            default:
                NotApplied(style is 2 or 5 or 6
                    ? "a pattern or interpolated interior that is not defined is drawn hollow"
                    : $"interior style {style} is drawn hollow");
                break;
        }

        // Hollow, and what stands in for a style that cannot be drawn: the boundary in the fill colour.
        _canvas!.StrokePath(area.ToPath(), new Stroke(Nominal), Paint(colour));
    }

    /// <summary>The fill reference point, by default the lower left corner of the default extent.</summary>
    private CgmPoint FillReference => _a.FillReference ?? default;

    /// <summary>A vector given in a specification mode, in the frame's points.</summary>
    private Vector2 FrameVector(double x, double y, CgmSizeMode mode)
    {
        if (mode == CgmSizeMode.Absolute)
        {
            CgmPoint v = _matrix.ApplyVector(new CgmPoint(x, y));
            return new Vector2((float)(v.X * _signX * _scale), (float)(-v.Y * _signY * _scale));
        }

        double unit = mode switch
        {
            CgmSizeMode.Scaled => LongestSide / 100,
            CgmSizeMode.Fractional => _width,
            _ => 72 / 25.4,
        };
        return new Vector2((float)(x * unit), (float)(-y * unit));
    }

    private bool PatternFill(CgmPath area, int index)
    {
        if (_geometricPatterns.ContainsKey(index))
        {
            return GeometricFill(area, index);
        }

        if (!_patterns.TryGetValue(index, out (int Columns, int Rows, CgmColour[] Cells) table))
        {
            return false;
        }

        // What the cells are made from: the colours, the alpha and the transparent cell colour.
        (int, float, CgmColour?) now = (_colourChanges, _a.Alpha, _a.TransparentCell);
        bool made = _patternImages.TryGetValue(index, out ((int Colours, float Alpha, CgmColour? Clear) Made, Raster<Rgba8> Image) cached);
        bool stale = !made || cached.Made != now;
        if (made && stale)
        {
            int cost = Math.Max(table.Columns * table.Rows, SmallestRebuildCost);
            if (cost > MaximumRebuiltCells - _rebuiltCells)
            {
                NotApplied("a pattern whose colours change this often keeps the ones it has");
                stale = false;
            }
            else
            {
                _rebuiltCells += cost;
            }
        }

        if (stale)
        {
            // Not disposed: a recording canvas may keep the paint that reads it.
            Raster<Rgba8> image = Raster.Create<Rgba8>(table.Columns, table.Rows);
            CellColours colours = new(this);
            for (int y = 0; y < table.Rows; y++)
            {
                Span<Rgba8> row = image.Row(y);
                for (int x = 0; x < table.Columns; x++)
                {
                    row[x] = colours.Of(table.Cells[(y * table.Columns) + x]);
                }
            }

            cached = (now, image);
            _patternImages[index] = cached;
        }

        (CgmPoint origin, CgmPoint across, CgmPoint down) = PatternBox();

        // The last row of the table lies at the fill reference point, the first at the far end of the height vector.
        Vector2 corner = Map(origin + down);
        Vector2 column = (Map(origin + down + across) - corner) / table.Columns;
        Vector2 line = (Map(origin) - corner) / table.Rows;
        Matrix3x2 local = new(column.X, column.Y, line.X, line.Y, corner.X, corner.Y);
        if (!(Math.Abs(local.GetDeterminant()) > 1e-6f))
        {
            return false;
        }

        ImagePaint paint = new(cached.Image, TileMode.Repeat, TileMode.Repeat, new SamplingOptions { Filter = ResampleFilter.Nearest })
        {
            LocalMatrix = local,
            Antialias = _options?.Antialias ?? true,
        };
        _canvas!.FillPath(area.ToPath(FillRule.EvenOdd), paint);
        return true;
    }

    /// <summary>The pattern box in VDC: the fill reference point, the width vector and the height vector.</summary>
    private (CgmPoint Origin, CgmPoint Width, CgmPoint Height) PatternBox()
    {
        double side = _realVdc ? 1 : 32767;
        if (_a.PatternSize is not (CgmPoint height, CgmPoint width))
        {
            return (FillReference, new CgmPoint(side, 0), new CgmPoint(0, side));
        }

        // The other modes give sizes on the device; they are taken back into VDC.
        if (_interiorMode != CgmSizeMode.Absolute)
        {
            double unit = _interiorMode switch
            {
                CgmSizeMode.Scaled => LongestSide / 100,
                CgmSizeMode.Fractional => _width,
                _ => 72 / 25.4,
            } / _scale;
            (height, width) = (new CgmPoint(height.X * unit * _signX, height.Y * unit * _signY),
                new CgmPoint(width.X * unit * _signX, width.Y * unit * _signY));
        }

        return (FillReference, width, height);
    }

    private void HatchFill(CgmPath area, int index, CgmColour colour)
    {
        CgmHatch hatch;
        double duty;
        if (index < 0 && _hatches.TryGetValue(index, out CgmHatch? own))
        {
            hatch = own;
            duty = own.Mode switch
            {
                CgmSizeMode.Absolute => own.Duty * _scale * _matrix.Scale,
                CgmSizeMode.Scaled => own.Duty * LongestSide / 100,
                CgmSizeMode.Fractional => own.Duty * _width,
                _ => own.Duty * 72 / 25.4,
            };
        }
        else
        {
            if (index is < 1 or > 6)
            {
                NotApplied($"hatch style {index} is not known; horizontal lines are drawn");
                index = 1;
            }

            (CgmPoint first, CgmPoint second) = index switch
            {
                2 => (new CgmPoint(0, 1), default),
                3 => (new CgmPoint(1, 1), default),
                4 => (new CgmPoint(-1, 1), default),
                5 => (new CgmPoint(1, 0), new CgmPoint(0, 1)),
                6 => (new CgmPoint(1, 1), new CgmPoint(-1, 1)),
                _ => (new CgmPoint(1, 0), default(CgmPoint)),
            };
            hatch = new CgmHatch(index >= 5, first, second, CgmSizeMode.Scaled, 1, [1], [1]);
            duty = Math.Max(LongestSide / 80, 4);
        }

        long total = 0;
        foreach (int gap in hatch.Gaps)
        {
            total += gap;
        }

        if (total == 0 || !(duty > 0))
        {
            return;
        }

        // One gap unit is the line width; the predefined styles have thin lines instead.
        float width = index < 0 ? (float)Math.Clamp(duty / total, 0.25, 1e6) : Nominal;
        Drawing.Path outline = area.ToPath(FillRule.EvenOdd);
        if (!_a.Transparent)
        {
            _canvas!.FillPath(outline, Paint(_a.Auxiliary));
        }

        // Once the lines are used up the area is filled, with no clip to pay for.
        if (_hatchLines >= MaximumHatchLines)
        {
            NotApplied("hatches too fine to draw are filled");
            _canvas!.FillPath(outline, Paint(colour));
            return;
        }

        // Lines cover only what of the area is in the picture.
        RectF bounds = outline.Bounds.Intersect(new RectF(0, 0, _width, _height));
        if (bounds.IsEmpty)
        {
            return;
        }

        int saved = _canvas!.Save();
        _canvas.ClipPath(outline, ClipOp.Intersect, _options!.Antialias);
        HatchLines(bounds, hatch, hatch.First, duty, total, width, colour);
        if (hatch.Cross)
        {
            HatchLines(bounds, hatch, hatch.Second, duty, total, width, colour);
        }

        _canvas.RestoreToCount(saved);
    }

    /// <summary>The lines of one direction across <paramref name="bounds"/>, the first through the fill reference point.</summary>
    private void HatchLines(RectF bounds, CgmHatch hatch, CgmPoint direction, double duty, long total, float width, CgmColour colour)
    {
        // The predefined styles keep their angles on the device; the file's own follow their vectors.
        Vector2 along = hatch.Mode == CgmSizeMode.Absolute
            ? FrameVector(direction.X, direction.Y, CgmSizeMode.Absolute)
            : new Vector2((float)direction.X, (float)-direction.Y);
        if (!(along.LengthSquared() > 0))
        {
            return;
        }

        along = Vector2.Normalize(along);
        Vector2 across = new(along.Y, -along.X);
        float minimum = float.MaxValue, maximum = float.MinValue, from = float.MaxValue, to = float.MinValue;
        foreach (Vector2 corner in (ReadOnlySpan<Vector2>)[
            new(bounds.X, bounds.Y), new(bounds.X + bounds.Width, bounds.Y),
            new(bounds.X, bounds.Y + bounds.Height), new(bounds.X + bounds.Width, bounds.Y + bounds.Height)])
        {
            float offset = Vector2.Dot(corner, across), place = Vector2.Dot(corner, along);
            (minimum, maximum) = (Math.Min(minimum, offset), Math.Max(maximum, offset));
            (from, to) = (Math.Min(from, place), Math.Max(to, place));
        }

        double origin = Vector2.Dot(Map(FillReference), across);
        double first = Math.Floor((minimum - width - origin) / duty), last = Math.Ceiling((maximum + width - origin) / duty);
        double count = (last - first + 1) * hatch.Gaps.Length;
        if (!(count <= MaximumHatchLines - _hatchLines))
        {
            _hatchLines = MaximumHatchLines;
            NotApplied("hatches too fine to draw are filled");
            _canvas!.FillRect(bounds, Paint(colour));
            return;
        }

        _hatchLines += (int)count;
        long before = 0;
        for (int i = 0; i < hatch.Gaps.Length; i++)
        {
            CgmPath path = _lines.Reset();
            double shift = origin + (duty * before / total);
            for (double k = first; k <= last; k++)
            {
                Vector2 on = across * (float)(shift + (k * duty));
                path.MoveTo(on + (along * from));
                path.LineTo(on + (along * to));
            }

            StrokeStyled(path, new CgmStroke(hatch.Types[i], width, colour, 2, 1, 1, 1, 0));
            before += hatch.Gaps[i];
        }
    }

    private bool GradientFill(CgmPath area)
    {
        // The default: parallel, across the default extent, one stage from the background to the foreground.
        double side = _realVdc ? 1 : 32767;
        CgmGradient gradient = _a.Gradient
            ?? new CgmGradient(1, [side, 0], CgmSizeMode.Absolute, [1], [CgmColour.Background, CgmColour.Foreground]);
        Vector2 reference = Map(FillReference);
        double[] g = gradient.Geometry;
        Vector2 one = FrameVector(g[0], g[1], gradient.Mode);
        Vector2 two = g.Length > 2 ? FrameVector(g[2], g[3], gradient.Mode) : default;
        Drawing.Path outline = area.ToPath(FillRule.EvenOdd);

        if (gradient.Style == 3)
        {
            return TriangleFill(outline, reference, one, two, gradient.Colours);
        }

        float reach = (float)gradient.Stages[^1];
        if (!(reach > 0) || !float.IsFinite(reach))
        {
            return false;
        }

        GradientStop[] stops = new GradientStop[gradient.Colours.Length];
        stops[0] = new GradientStop(0, Resolve(gradient.Colours[0]));
        float offset = 0;
        for (int i = 1; i < stops.Length; i++)
        {
            offset = Math.Clamp(Math.Max(offset, (float)gradient.Stages[i - 1] / reach), 0, 1);
            if (float.IsNaN(offset))
            {
                return false;
            }

            stops[i] = new GradientStop(offset, Resolve(gradient.Colours[i]));
        }

        Paint paint;
        if (gradient.Style == 1)
        {
            Vector2 end = reference + (one * reach);
            if (!(one.LengthSquared() > 0 && float.IsFinite(end.X) && float.IsFinite(end.Y)))
            {
                return false;
            }

            paint = new LinearGradient(reference, end, stops);
        }
        else
        {
            // The reference ellipse is the unit circle mapped by its two conjugate radii.
            Matrix3x2 local = new(one.X * reach, one.Y * reach, two.X * reach, two.Y * reach, reference.X, reference.Y);
            if (!(Math.Abs(local.GetDeterminant()) > 1e-6f && IsFinite(local)))
            {
                return false;
            }

            paint = new RadialGradient(Vector2.Zero, 1, stops) { LocalMatrix = local };
        }

        _canvas!.FillPath(outline, paint with { Antialias = _options?.Antialias ?? true });
        return true;
    }

    /// <summary>Three colours at the corners of the reference triangle, carried on by the same linear rule over the whole plane.</summary>
    private bool TriangleFill(Drawing.Path outline, Vector2 reference, Vector2 one, Vector2 two, CgmColour[] colours)
    {
        float determinant = (one.X * two.Y) - (one.Y * two.X);
        if (!(Math.Abs(determinant) > 1e-6f && float.IsFinite(determinant)))
        {
            return false;
        }

        // A grid over the area: a mesh clamps the colours at its points, so each point's colour is found by itself and only
        // the cells that cross the edge of the colour range are approximate.
        const int Cells = 32;
        RectF bounds = outline.Bounds;
        Vector2[] points = new Vector2[(Cells + 1) * (Cells + 1)];
        RgbaF32[] tones = new RgbaF32[points.Length];
        int[] indices = new int[Cells * Cells * 6];
        Vector4 a = Resolve(colours[0]).ToScaled(), b = Resolve(colours[1]).ToScaled(), c = Resolve(colours[2]).ToScaled();
        for (int y = 0, i = 0; y <= Cells; y++)
        {
            for (int x = 0; x <= Cells; x++, i++)
            {
                points[i] = new Vector2(bounds.X + (bounds.Width * x / Cells), bounds.Y + (bounds.Height * y / Cells));
                Vector2 p = points[i] - reference;
                float u = ((p.X * two.Y) - (p.Y * two.X)) / determinant, v = ((one.X * p.Y) - (one.Y * p.X)) / determinant;
                if (!(float.IsFinite(u) && float.IsFinite(v)))
                {
                    return false;
                }

                Vector4 tone = Vector4.Clamp((a * (1 - u - v)) + (b * u) + (c * v), Vector4.Zero, Vector4.One);
                tones[i] = new RgbaF32(tone.X, tone.Y, tone.Z, tone.W);
            }
        }

        for (int y = 0, i = 0; y < Cells; y++)
        {
            for (int x = 0; x < Cells; x++)
            {
                int at = (y * (Cells + 1)) + x, below = at + Cells + 1;
                (indices[i++], indices[i++], indices[i++]) = (at, at + 1, below);
                (indices[i++], indices[i++], indices[i++]) = (at + 1, below + 1, below);
            }
        }

        int saved = _canvas!.Save();
        _canvas.ClipPath(outline, ClipOp.Intersect, _options!.Antialias);
        _canvas.DrawMesh(new Mesh(MeshMode.Triangles, points, tones, indices: indices));
        _canvas.RestoreToCount(saved);
        return true;
    }

    /// <summary>Whether every element of a matrix, and its determinant, is finite.</summary>
    private static bool IsFinite(Matrix3x2 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M21) && float.IsFinite(m.M22)
        && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.GetDeterminant());
}

/// <summary>A hatch style: its directions, its duty cycle and the lines that share it.</summary>
internal sealed record CgmHatch(bool Cross, CgmPoint First, CgmPoint Second, CgmSizeMode Mode, double Duty, int[] Gaps, int[] Types);
