using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>The picture's coordinates, clipping, and the line, marker, filled area and arc primitives (class 4).</summary>
internal sealed partial class CgmPlayer
{
    private const int Open = -1;
    private const int Pie = 0;

    /// <summary>The dash and gap pairs' worth of length a picture may ask for; lines past it are drawn solid.</summary>
    private const double DashBudget = 500_000;

    /// <summary>The times a picture's protection regions are clipped with; past them, what they would protect is not drawn.</summary>
    private const int MaximumRegionClips = 4096;

    private readonly List<CgmPoint> _points = [];
    private readonly List<int> _flags = [];
    private CgmPath _path = new();
    private CgmPath _edges = new();
    private CgmPoint _origin;
    private double _signX = 1;
    private double _signY = 1;
    private double _scale = 1;
    private float _width;
    private float _height;
    private readonly List<Drawing.Path> _outerClips = [];
    private CgmMatrix _matrix = CgmMatrix.Identity;
    private CgmMatrix _clipMatrix = CgmMatrix.Identity;
    private int _clipSave;
    private bool _clipDirty;
    private float _clipInflate;
    private RegionLayer? _regionLayer;
    private int _regionVersion;
    private int _regionClips;
    private double _dashBudget = DashBudget;

    /// <summary>Gets the picture's width in points, known once its body has begun.</summary>
    public float Width => _width;

    /// <summary>Gets the picture's height in points.</summary>
    public float Height => _height;

    /// <summary>Gets the VDC units in an inch at the picture's size.</summary>
    public float UnitsPerInch => (float)Math.Clamp(72 / _scale, 1e-6, 1e9);

    private double LongestSide => Math.Max(_width, _height);

    /// <summary>A nominal line: a thousandth of the picture's longer side, and no thinner than a pixel at 96 DPI.</summary>
    private float Nominal => (float)Math.Max(LongestSide / 1000, 0.75);

    private void BeginBody()
    {
        if (_bodyStarted || !_inPicture)
        {
            return;
        }

        _bodyStarted = _inBody = true;
        _bodyValues = _a with { };
        double end = _realVdc ? 1 : 32767;
        (CgmPoint a, CgmPoint b) = _extent ?? (new CgmPoint(0, 0), new CgmPoint(end, end));
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double longest = Math.Max(Math.Abs(dx), Math.Abs(dy));

        // Metric: the factor is millimetres per unit. Abstract units are pixels at 96 DPI where that gives a picture of
        // 96 to 4096 pixels; otherwise the longer side is 1024 pixels.
        _scale = _metric ? _metricFactor * 72 / 25.4 : longest is >= 96 and <= 4096 ? 0.75 : 768 / longest;
        _scale = double.IsFinite(_scale) && _scale > 0 ? _scale : 1;
        _width = (float)Math.Clamp(Math.Abs(dx) * _scale, 1e-3, 1e7);
        _height = (float)Math.Clamp(Math.Abs(dy) * _scale, 1e-3, 1e7);
        _origin = a;
        _signX = Math.Sign(dx);
        _signY = Math.Sign(dy);
        // In a broken file the body may start while a segment or a structure has taken the canvas away.
        if ((_canvas ?? _hidden ?? _veiled) is not Canvas canvas)
        {
            return;
        }

        RectF frame = new(0, 0, _width, _height);
        canvas.ClipRect(frame, ClipOp.Intersect, antialias: false);
        if (_background is CgmColour background)
        {
            canvas.FillRect(frame, new SolidPaint(Resolve(background)) { Antialias = false });
        }

        _clipSave = canvas.Save();
        _regionLayer = null;
        _clipDirty = true;
    }

    /// <summary>A point of the elements now being read, through the segment transformation in force.</summary>
    private Vector2 Map(CgmPoint p) => MapPlain(_matrix.Apply(p));

    private Vector2 MapPlain(CgmPoint p)
    {
        double x = (p.X - _origin.X) * _signX * _scale, y = _height - ((p.Y - _origin.Y) * _signY * _scale);
        return new Vector2(Clamp(x), Clamp(y));

        static float Clamp(double v) => double.IsFinite(v) ? (float)Math.Clamp(v, -1e7, 1e7) : 0;
    }

    private void ClipChanged() => _clipDirty = true;

    /// <summary>
    /// The CLIP RECTANGLE in force as a path, or null where clipping is off. <paramref name="inflate"/> widens it, for locus
    /// clipping, where a line or marker whose place is inside keeps its whole width.
    /// </summary>
    private Drawing.Path? ClipQuad(float inflate = 0)
    {
        if (!_a.ClipOn || _a.ClipRectangle is not (CgmPoint a, CgmPoint b))
        {
            return null;
        }

        Span<Vector2> corners =
        [
            MapPlain(_clipMatrix.Apply(a)), MapPlain(_clipMatrix.Apply(new CgmPoint(b.X, a.Y))),
            MapPlain(_clipMatrix.Apply(b)), MapPlain(_clipMatrix.Apply(new CgmPoint(a.X, b.Y))),
        ];
        PathBuilder builder = new();
        if (inflate > 0)
        {
            Vector2 low = Vector2.Min(corners[0], corners[2]) - new Vector2(inflate);
            Vector2 high = Vector2.Max(corners[0], corners[2]) + new Vector2(inflate);
            (corners[0], corners[1], corners[2], corners[3]) = (low, new Vector2(high.X, low.Y), high, new Vector2(low.X, high.Y));
        }

        builder.MoveTo(corners[0]);
        for (int i = 1; i < corners.Length; i++)
        {
            builder.LineTo(corners[i]);
        }

        builder.Close();
        return builder.ToPath(FillRule.EvenOdd);
    }

    private void EnsureClip(float inflate = 0)
    {
        if (!_clipDirty && inflate == _clipInflate)
        {
            return;
        }

        _clipDirty = false;
        _clipInflate = inflate;
        Canvas canvas = _canvas!;
        bool antialias = _options!.Antialias;

        // The protection regions lie under the CLIP RECTANGLE, so their masks are kept while only it changes.
        if (_regionLayer is { } kept && kept.Canvas == canvas && kept.Version == _regionVersion
            && kept.Protection.AsSpan().SequenceEqual(_a.Protection)
            && kept.Outer.AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(_outerClips), ReferenceEqualityComparer.Instance))
        {
            canvas.RestoreToCount(kept.Above);
            canvas.Save();
        }
        else
        {
            canvas.RestoreToCount(_clipSave);
            _clipSave = canvas.Save();
            foreach (Drawing.Path outer in _outerClips)
            {
                canvas.ClipPath(outer, ClipOp.Intersect, antialias);
            }

            _regionLayer = null;
            if (_a.Protection.Length > 0)
            {
                ClipToRegions(canvas, antialias);
                _regionLayer = new RegionLayer(canvas, _a.Protection, [.. _outerClips], _regionVersion, canvas.Save());
            }
        }

        if (ClipQuad(inflate) is Drawing.Path clip)
        {
            canvas.ClipPath(clip, ClipOp.Intersect, antialias);
        }
    }

    private void ClipToRegions(Canvas canvas, bool antialias)
    {
        foreach ((int index, int indicator) in _a.Protection)
        {
            if (!_regions.TryGetValue(index, out Drawing.Path? region))
            {
                continue;
            }

            if (_regionClips >= MaximumRegionClips)
            {
                NotApplied("protection regions changed this often are not clipped again; what they protect is left out");
                canvas.ClipRect(default, ClipOp.Intersect, antialias: false);
                return;
            }

            _regionClips++;
            canvas.ClipPath(region, indicator == 3 ? ClipOp.Difference : ClipOp.Intersect, antialias);
        }
    }

    /// <summary>What the clips under the CLIP RECTANGLE were made from, and the save count above them.</summary>
    private sealed record RegionLayer(Canvas Canvas, (int Index, int Indicator)[] Protection, Drawing.Path[] Outer, int Version, int Above);

    private void Primitive(CgmElement element)
    {
        if (!_inPicture)
        {
            NotApplied("outside a picture");
            return;
        }

        switch (element.Id)
        {
            case 1: // POLYLINE
            case 2: // DISJOINT POLYLINE
                Lines(disjoint: element.Id == 2);
                break;
            case 3:
                Markers();
                break;
            case 4:
                Text();
                break;
            case 5:
                RestrictedText();
                break;
            case 6:
                AppendText();
                break;
            case 7:
                Polygon();
                break;
            case 8:
                PolygonSet();
                break;
            case 11:
                Rectangle();
                break;
            case 12: // CIRCLE
                {
                    CgmPoint centre = _reader.ReadPoint();
                    double radius = Math.Abs(_reader.ReadVdc());
                    if (_canvas is not null)
                    {
                        Arc(centre, new CgmPoint(radius, 0), new CgmPoint(0, radius), 0, Math.Tau, Pie + 1);
                    }

                    break;
                }

            case 13:
            case 14:
                ThreePointArc(close: element.Id == 14);
                break;
            case 15:
            case 16:
            case 20:
                CentreArc(close: element.Id == 16, reversed: element.Id == 20);
                break;
            case 17: // ELLIPSE
                {
                    CgmPoint centre = _reader.ReadPoint(), first = _reader.ReadPoint(), second = _reader.ReadPoint();
                    if (_canvas is not null)
                    {
                        Arc(centre, first - centre, second - centre, 0, Math.Tau, Pie + 1);
                    }

                    break;
                }

            case 18:
            case 19:
                EllipticalArc(close: element.Id == 19);
                break;
            case 21:
                ConnectEdge();
                break;
            case 9:
                CellArray();
                break;
            case 10: // GENERALIZED DRAWING PRIMITIVE
                NotDrawn(element);
                break;
            case 22:
                HyperbolicArc();
                break;
            case 23:
                ParabolicArc();
                break;
            case 24: // NON-UNIFORM B-SPLINE and its rational form
            case 25:
                Spline(rational: element.Id == 25);
                break;
            case 26:
                PolyBezier();
                break;
            case 27:
                PolySymbol();
                break;
            case 28: // BITONAL TILE and TILE
            case 29:
                Tile(bitonal: element.Id == 28);
                break;
            default:
                Unknown(element);
                break;
        }
    }

    private void ReadPoints()
    {
        _points.Clear();
        while (_reader.HasMore)
        {
            _points.Add(_reader.ReadPoint());
        }
    }

    private void Lines(bool disjoint)
    {
        ReadPoints();
        if (_canvas is null || _points.Count == 0)
        {
            return;
        }

        CgmPath path = _path.Reset();
        if (disjoint)
        {
            for (int i = 0; i + 1 < _points.Count; i += 2)
            {
                path.MoveTo(Map(_points[i]));
                path.LineTo(Map(_points[i + 1]));
            }
        }
        else
        {
            path.MoveTo(Map(_points[0]));
            for (int i = 1; i < _points.Count; i++)
            {
                path.LineTo(Map(_points[i]));
            }
        }

        StrokeLine(path, Map(_points[0]));
    }

    /// <summary>Strokes a line primitive; one of no length is a dot as wide as the line.</summary>
    private void StrokeLine(CgmPath path, Vector2 first)
    {
        if (_figure is Figure figure)
        {
            FigureLine(figure, path);
            return;
        }

        if (_compound is (CgmPath compound, _, _))
        {
            compound.Append(path, join: true);
            return;
        }

        CgmStroke style = LineStyle(edge: false);
        EnsureClip(_a.LineClipMode == 0 ? style.Width / 2 : 0);
        if (path.Length > 0)
        {
            StrokeStyled(path, style);
        }
        else
        {
            _canvas!.FillCircle(first, Math.Max(style.Width, Nominal) / 2, Paint(style.Colour));
        }
    }

    private void Markers()
    {
        ReadPoints();
        if (_canvas is null || _points.Count == 0)
        {
            return;
        }

        bool found = (_a.Bundled & (7 << 3)) != 0 && _markerBundles.ContainsKey(_a.MarkerBundle);
        CgmMarkerBundle bundle = found ? _markerBundles[_a.MarkerBundle] : default;
        int type = found && IsBundled(3) ? bundle.Type : _a.MarkerType;
        float size = found && IsBundled(4)
            ? Points(bundle.Size, bundle.Mode, marker: true)
            : Points(_a.MarkerSize, _markerMode, marker: true);
        SolidPaint paint = Paint(found && IsBundled(5) ? bundle.Colour : _a.MarkerColour);

        if (type is < 1 or > 5)
        {
            NotApplied("marker types other than 1 to 5 are drawn as asterisks");
        }

        // By locus, a marker whose position is inside is drawn whole and one outside not at all.
        bool locus = _a.MarkerClipMode == 0;
        EnsureClip(locus ? size : 0);
        Drawing.Path? within = locus ? ClipQuad() : null;
        CgmPath path = _path.Reset();
        float half = size / 2, side = size * 0.35355f;
        foreach (CgmPoint point in _points)
        {
            Vector2 p = Map(point);
            if (within is not null && !within.Contains(p))
            {
                continue;
            }

            switch (type)
            {
                case 1: // dot
                    path.AddCircle(p, Nominal / 2);
                    break;
                case 4: // circle
                    path.AddCircle(p, half);
                    break;
                case 5: // cross: as wide and as high as the size, like the plus
                    Segment(path, p, new Vector2(half, half));
                    Segment(path, p, new Vector2(half, -half));
                    break;
                default: // plus, and the asterisk every other type falls back to
                    Segment(path, p, new Vector2(half, 0));
                    Segment(path, p, new Vector2(0, half));
                    if (type != 2)
                    {
                        Segment(path, p, new Vector2(side, side));
                        Segment(path, p, new Vector2(side, -side));
                    }

                    break;
            }
        }

        if (type == 1)
        {
            _canvas.FillPath(path.ToPath(), paint);
        }
        else
        {
            _canvas.StrokePath(path.ToPath(), new Stroke(Nominal), paint);
        }

        static void Segment(CgmPath path, Vector2 centre, Vector2 reach)
        {
            path.MoveTo(centre - reach);
            path.LineTo(centre + reach);
        }
    }

    /// <summary>Draws a filled area: the interior as the fill attributes say, then the edge over it.</summary>
    private void FillArea(CgmPath area, CgmPath edges)
    {
        if (_figure is Figure figure)
        {
            FigureArea(figure, area, edges);
            return;
        }

        EnsureClip();
        FillInterior(area);
        if (_a.EdgeVisible && edges.Length > 0)
        {
            CgmStroke style = LineStyle(edge: true);
            EnsureClip(_a.EdgeClipMode == 0 ? style.Width / 2 : 0);
            StrokeStyled(edges, style);
        }
    }

    private void Polygon()
    {
        ReadPoints();
        if (_canvas is null || _points.Count < 2)
        {
            return;
        }

        CgmPath path = _path.Reset();
        path.MoveTo(Map(_points[0]));
        for (int i = 1; i < _points.Count; i++)
        {
            path.LineTo(Map(_points[i]));
        }

        path.Close();
        FillArea(path, path);
    }

    private void Rectangle()
    {
        CgmPoint a = _reader.ReadPoint(), b = _reader.ReadPoint();
        if (_canvas is null)
        {
            return;
        }

        CgmPath path = _path.Reset();
        path.MoveTo(Map(a));
        path.LineTo(Map(new CgmPoint(b.X, a.Y)));
        path.LineTo(Map(b));
        path.LineTo(Map(new CgmPoint(a.X, b.Y)));
        path.Close();
        FillArea(path, path);
    }

    private void PolygonSet()
    {
        _points.Clear();
        _flags.Clear();
        while (_reader.HasMore)
        {
            _points.Add(_reader.ReadPoint());
            _flags.Add(_reader.ReadEnum(["INVIS", "VIS", "CLOSEINVIS", "CLOSEVIS"]));
        }

        if (_canvas is null || _points.Count < 2)
        {
            return;
        }

        // A flag speaks of the edge leaving its point: to the next point, or back to where its polygon began.
        CgmPath area = _path.Reset(), edges = _edges.Reset();
        int start = 0;
        for (int i = 0; i < _points.Count; i++)
        {
            if (_flags[i] < 2 && i < _points.Count - 1)
            {
                continue;
            }

            area.MoveTo(Map(_points[start]));
            bool all = true;
            for (int j = start; j <= i; j++)
            {
                all &= (_flags[j] & 1) != 0;
                if (j > start)
                {
                    area.LineTo(Map(_points[j]));
                }
            }

            area.Close();
            bool down = false;
            for (int j = start; j <= i; j++)
            {
                if ((_flags[j] & 1) == 0)
                {
                    down = false;
                    continue;
                }

                if (!down)
                {
                    edges.MoveTo(Map(_points[j]));
                    down = true;
                }

                if (j < i)
                {
                    edges.LineTo(Map(_points[j + 1]));
                }
                else if (all)
                {
                    edges.Close();
                }
                else
                {
                    edges.LineTo(Map(_points[start]));
                }
            }

            start = i + 1;
        }

        FillArea(area, edges);
    }

    /// <summary>
    /// Adds the part of the ellipse centre + first cos t + second sin t from <paramref name="start"/> through
    /// <paramref name="sweep"/> radians, as cubic curves of at most a quarter turn each.
    /// </summary>
    private void AddArc(CgmPath path, CgmPoint centre, CgmPoint first, CgmPoint second, double start, double sweep)
    {
        int pieces = Math.Clamp((int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - 1e-9), 1, 4);
        double step = sweep / pieces, k = 4.0 / 3 * Math.Tan(step / 4);
        CgmPoint from = At(start), tangent = Along(start);
        path.MoveTo(Map(from));
        for (int i = 1; i <= pieces; i++)
        {
            double t = start + (i * step);
            CgmPoint to = At(t), next = Along(t);
            path.CubicTo(Map(from + (tangent * k)), Map(to - (next * k)), Map(to));
            (from, tangent) = (to, next);
        }

        CgmPoint At(double t) => centre + (first * Math.Cos(t)) + (second * Math.Sin(t));

        CgmPoint Along(double t) => (second * Math.Cos(t)) - (first * Math.Sin(t));
    }

    /// <summary>Draws an arc: a line when open, else a filled area closed as a pie or with its chord.</summary>
    private void Arc(CgmPoint centre, CgmPoint first, CgmPoint second, double start, double sweep, int closure)
    {
        CgmPath path = _path.Reset();
        AddArc(path, centre, first, second, start, sweep);
        if (closure == Open)
        {
            StrokeLine(path, Map(centre + (first * Math.Cos(start)) + (second * Math.Sin(start))));
            return;
        }

        if (closure == Pie && Math.Abs(sweep) < Math.Tau)
        {
            path.LineTo(Map(centre));
        }

        path.Close();
        FillArea(path, path);
    }

    private static double Positive(double angle)
    {
        double turned = angle % Math.Tau;
        return turned < 0 ? turned + Math.Tau : turned;
    }

    private int ReadClosure() => _reader.ReadEnum(["PIE", "CHORD"]) == 0 ? Pie : Pie + 1;

    private void ThreePointArc(bool close)
    {
        CgmPoint start = _reader.ReadPoint(), middle = _reader.ReadPoint(), end = _reader.ReadPoint();
        int closure = close ? ReadClosure() : Open;
        if (_canvas is null)
        {
            return;
        }

        CgmPoint b = middle - start, c = end - start;
        if (start == end && b.Length > 0)
        {
            // The same start and end: the whole circle whose diameter runs from them to the middle point.
            CgmPoint half = b * 0.5;
            Arc(start + half, new CgmPoint(-half.X, -half.Y), new CgmPoint(half.Y, -half.X), 0, Math.Tau, close ? Pie + 1 : Open);
            return;
        }

        double cross = (b.X * c.Y) - (b.Y * c.X);
        if (Math.Abs(cross) <= 1e-9 * b.Length * c.Length)
        {
            CgmPath line = _path.Reset();
            line.MoveTo(Map(start));
            line.LineTo(Map(middle));
            line.LineTo(Map(end));
            StrokeLine(line, Map(start));
            return;
        }

        double b2 = (b.X * b.X) + (b.Y * b.Y), c2 = (c.X * c.X) + (c.Y * c.Y);
        CgmPoint centre = start + new CgmPoint(((c.Y * b2) - (b.Y * c2)) / (2 * cross), ((b.X * c2) - (c.X * b2)) / (2 * cross));
        CgmPoint from = start - centre, via = middle - centre, to = end - centre;
        double radius = from.Length, angle = Math.Atan2(from.Y, from.X);
        double sweep = Positive(Math.Atan2(to.Y, to.X) - angle);
        if (Positive(Math.Atan2(via.Y, via.X) - angle) > sweep)
        {
            sweep -= Math.Tau;
        }

        Arc(centre, new CgmPoint(radius, 0), new CgmPoint(0, radius), angle, sweep, closure);
    }

    private void CentreArc(bool close, bool reversed)
    {
        CgmPoint centre = _reader.ReadPoint(), start = _reader.ReadPoint(), end = _reader.ReadPoint();
        double radius = Math.Abs(_reader.ReadVdc());
        int closure = close ? ReadClosure() : Open;
        if (_canvas is null)
        {
            return;
        }

        // Positive angles turn from +x to +y in VDC; rays that coincide give the whole circle.
        double from = Math.Atan2(start.Y, start.X), to = Math.Atan2(end.Y, end.X);
        double sweep = Positive(reversed ? from - to : to - from);
        sweep = sweep == 0 ? Math.Tau : sweep;
        Arc(centre, new CgmPoint(radius, 0), new CgmPoint(0, radius), from, reversed ? -sweep : sweep, closure);
    }

    private void EllipticalArc(bool close)
    {
        CgmPoint centre = _reader.ReadPoint(), first = _reader.ReadPoint() - centre, second = _reader.ReadPoint() - centre;
        CgmPoint start = _reader.ReadPoint(), end = _reader.ReadPoint();
        int closure = close ? ReadClosure() : Open;
        if (_canvas is null)
        {
            return;
        }

        double determinant = (first.X * second.Y) - (first.Y * second.X);
        if (Math.Abs(determinant) <= 1e-9 * first.Length * second.Length)
        {
            CgmPath line = _path.Reset();
            line.MoveTo(Map(centre + first));
            line.LineTo(Map(centre));
            line.LineTo(Map(centre + second));
            StrokeLine(line, Map(centre));
            return;
        }

        // The parameter at which a ray from the centre meets the ellipse; it always runs from the first radius to the second.
        double Parameter(CgmPoint d) => Math.Atan2(
            ((first.X * d.Y) - (first.Y * d.X)) / determinant,
            ((d.X * second.Y) - (d.Y * second.X)) / determinant);

        double from = Parameter(start), sweep = Positive(Parameter(end) - from);
        Arc(centre, first, second, from, sweep == 0 ? Math.Tau : sweep, closure);
    }
}
