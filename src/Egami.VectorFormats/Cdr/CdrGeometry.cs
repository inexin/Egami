using System.Numerics;

using Egami.Drawing;

namespace Egami.VectorFormats.Cdr;

/// <summary>
/// The outlines of CorelDRAW objects in their own space, in inches with y up (cdr-format-note.md, 4): rectangles with their
/// corners, ellipses, arcs and pies, curves and paths, polygons and stars, and splines.
/// </summary>
internal static class CdrGeometry
{
    /// <summary>Kappa, the control distance of a cubic Bézier quarter ellipse, as a share of the radius.</summary>
    private const float Kappa = 0.5522847498f;

    /// <summary>The most points a path record may hold.</summary>
    private const int MaxPoints = 1_000_000;

    /// <summary>The most elements a polygon or star builds (4.4).</summary>
    private const int MaxPolygonPoints = 16384;

    /// <summary>The most base points a polygon or star walks: points that merge add nothing, so the elements alone do not end it.</summary>
    private const int MaxPolygonSteps = 16 * MaxPolygonPoints;

    /// <summary>The largest size or radius factor, in inches: far past any page, and short of what overflows a float once placed.</summary>
    private const double MaxExtent = 1e6;

    /// <summary>Reads a rectangle (4.1) and builds its outline: corners round, scalloped or chamfered.</summary>
    public static Path Rectangle(ref CdrData data)
    {
        int v = data.Version;
        double w, h, sx = 1, sy = 1;
        double r0, r1, r2, r3;
        int corner = 0;
        if (v >= 1500)
        {
            w = data.F64() / 254000;
            h = data.F64() / 254000;
            sx = data.F64();
            sy = data.F64();
            sx = sx == 0 ? 1 : sx;
            sy = sy == 0 ? 1 : sy;
            bool relative = data.U8() == 0;
            data.Skip(7);
            r3 = data.F64();
            corner = data.U8();
            data.Skip(15);
            r2 = data.F64();
            data.Skip(16);
            r1 = data.F64();
            data.Skip(16);
            r0 = data.F64();
            double scale = relative ? Math.Min(Math.Abs(w * sx) / 2, Math.Abs(h * sy) / 2) : 1 / 254000.0;
            (r0, r1, r2, r3) = (r0 * scale, r1 * scale, r2 * scale, r3 * scale);
        }
        else
        {
            w = data.Coord();
            h = data.Coord();
            if (v >= 900)
            {
                r3 = data.Coord();
                r2 = data.Coord();
                r1 = data.Coord();
                r0 = data.Coord();
            }
            else
            {
                r0 = r1 = r2 = r3 = data.Coord();
            }
        }

        CheckExtent(w, h);
        return RoundedRectangle(w, h, [Math.Abs(r0), Math.Abs(r1), Math.Abs(r2), Math.Abs(r3)], sx, sy, corner);
    }

    /// <summary>
    /// A rectangle from (0, 0) to (w, h) with corner radii r0 at (0, 0), r1 at (0, h), r2 at (w, h) and r3 at (w, 0), the radii
    /// lengths after the object's transform, so divided by its scale here.
    /// </summary>
    public static Path RoundedRectangle(double w, double h, double[] radii, double sx, double sy, int corner)
    {
        PathBuilder builder = new();
        float fw = (float)w, fh = (float)h;
        float sh = Math.Sign(fh) == 0 ? -1 : Math.Sign(fh), sw = Math.Sign(fw) == 0 ? 1 : Math.Sign(fw);
        float Rx(int i) => Math.Min((float)(radii[i] / Math.Abs(sx)), Math.Abs(fw) / 2) * sw;
        float Ry(int i) => Math.Min((float)(radii[i] / Math.Abs(sy)), Math.Abs(fh) / 2) * sh;

        // Corners in order: start below (0, 0), down the left edge to corner 1, along to corner 2, up to corner 3, back to corner 0.
        builder.MoveTo(new Vector2(0, Ry(0)));
        Corner(builder, new Vector2(0, fh - Ry(1)), new Vector2(0, fh), new Vector2(Rx(1), fh), corner);
        Corner(builder, new Vector2(fw - Rx(2), fh), new Vector2(fw, fh), new Vector2(fw, fh - Ry(2)), corner);
        Corner(builder, new Vector2(fw, Ry(3)), new Vector2(fw, 0), new Vector2(fw - Rx(3), 0), corner);
        Corner(builder, new Vector2(Rx(0), 0), new Vector2(0, 0), new Vector2(0, Ry(0)), corner);
        builder.Close();
        return builder.ToPath(FillRule.EvenOdd);
    }

    /// <summary>A line to <paramref name="from"/>, then the corner at <paramref name="at"/> to <paramref name="to"/>.</summary>
    private static void Corner(PathBuilder builder, Vector2 from, Vector2 at, Vector2 to, int kind)
    {
        builder.LineTo(from);
        if (from == to || (from == at && at == to))
        {
            return;
        }

        switch (kind)
        {
            case 2:
                builder.LineTo(to);
                break;
            case 1:
                {
                    // Scalloped: the quarter curve bent inwards, centred on the corner.
                    Vector2 inner = from + to - at;
                    builder.CubicTo(from + ((inner - from) * Kappa), to + ((inner - to) * Kappa), to);
                    break;
                }

            default:
                builder.CubicTo(from + ((at - from) * Kappa), to + ((at - to) * Kappa), to);
                break;
        }
    }

    private static void CheckExtent(double x, double y)
    {
        if (!(Math.Abs(x) <= MaxExtent && Math.Abs(y) <= MaxExtent))
        {
            throw new CdrTruncatedException("its size is out of range");
        }
    }

    /// <summary>Reads an ellipse, arc or pie (4.2).</summary>
    public static Path Ellipse(ref CdrData data, out bool closed)
    {
        double x = data.Coord(), y = data.Coord();
        double a1 = data.Angle(), a2 = data.Angle();
        bool pie = data.Word() != 0;
        float cx = (float)(x / 2), cy = (float)(y / 2), rx = Math.Abs(cx), ry = Math.Abs(cy);
        a1 = Normalize(a1);
        a2 = Normalize(a2);
        closed = true;
        if (Math.Abs(a1 - a2) < 1e-6 || Math.Abs(Math.Abs(a1 - a2) - (2 * Math.PI)) < 1e-6)
        {
            return Path.Oval(new RectF(cx - rx, cy - ry, 2 * rx, 2 * ry)).WithFillRule(FillRule.EvenOdd);
        }

        if (a2 < a1)
        {
            a2 += 2 * Math.PI;
        }

        // The point at angle t is (cx + rx cos t, cy - ry sin t), as LibreOffice draws CorelDRAW's arcs.
        PathBuilder builder = new();
        Vector2 Point(double t) => new(cx + (rx * (float)Math.Cos(t)), cy - (ry * (float)Math.Sin(t)));
        builder.MoveTo(Point(a1));
        int parts = Math.Max(1, (int)Math.Ceiling((a2 - a1) / (Math.PI / 2)));
        double step = (a2 - a1) / parts;
        for (int i = 0; i < parts; i++)
        {
            double t0 = a1 + (i * step), t1 = t0 + step;
            float k = (float)(4.0 / 3 * Math.Tan(step / 4));
            Vector2 p0 = Point(t0), p1 = Point(t1);
            Vector2 d0 = new(-rx * (float)Math.Sin(t0), -ry * (float)Math.Cos(t0));
            Vector2 d1 = new(-rx * (float)Math.Sin(t1), -ry * (float)Math.Cos(t1));
            builder.CubicTo(p0 + (d0 * k), p1 - (d1 * k), p1);
        }

        if (pie)
        {
            builder.LineTo(new Vector2(cx, cy));
            builder.Close();
        }

        closed = pie;
        return builder.ToPath(FillRule.EvenOdd);
    }

    private static double Normalize(double angle)
    {
        angle %= 2 * Math.PI;
        return angle < 0 ? angle + (2 * Math.PI) : angle;
    }

    /// <summary>Reads a point list: the count, 2 bytes, the points and their type bytes (4.3).</summary>
    public static Path Curve(ref CdrData data, out bool closed, int skipBeforePoints = 0)
    {
        int count = data.U16();
        data.Skip(2 + skipBeforePoints);
        return Points(ref data, count, out closed);
    }

    /// <summary>Reads a path object (4.6): skip 4, two counts, skip 16, the points and their types.</summary>
    public static Path NewPath(ref CdrData data, out bool closed)
    {
        data.Skip(4);
        int count = data.U16() + data.U16();
        data.Skip(16);
        return Points(ref data, count, out closed);
    }

    /// <summary>Reads <paramref name="count"/> points and then as many type bytes.</summary>
    public static Path Points(ref CdrData data, int count, out bool closed)
    {
        int size = data.Wide ? 8 : 4;
        count = Math.Min(Math.Min(count, MaxPoints), data.Remaining / (size + 1));
        Vector2[] points = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = new Vector2((float)data.Coord(), (float)data.Coord());
        }

        return CdrPaths.FromPoints(points, data.Bytes(count), out closed);
    }

    /// <summary>
    /// A polygon or star (4.4): the base segment from the geometry turned round the centre for each corner, scaled by the
    /// radii and moved to the centre.
    /// </summary>
    public static Path Polygon(ref CdrData geometry, ref CdrData parameters, out int built)
    {
        built = 0;
        int count = geometry.U16();
        geometry.Skip(2);
        int size = geometry.Wide ? 8 : 4;
        count = Math.Min(Math.Min(count, MaxPoints), geometry.Remaining / (size + 1));
        Vector2[] base_ = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            base_[i] = new Vector2((float)geometry.Coord(), (float)geometry.Coord());
        }

        byte[] types = geometry.Bytes(count).ToArray();
        int v = parameters.Version;
        if (v < 1300)
        {
            parameters.Skip(4);
        }

        uint corners = parameters.U32(), k = parameters.U32(), k2 = parameters.U32();
        if (v >= 1300)
        {
            parameters.Skip(4);
        }

        double rx = parameters.F64(), ry = parameters.F64();
        double cx = parameters.Coord(), cy = parameters.Coord();
        CheckExtent(rx, ry);
        uint step = k > 1 ? k : k2;
        if (corners == 0 || corners > MaxPolygonPoints || count == 0)
        {
            return Path.Empty;
        }

        List<Vector2> points = [];
        List<byte> kinds = [];
        double angle = 2 * Math.PI / corners;
        long steps = 0;
        void Append(Vector2[] segment, int turnSteps, double unit)
        {
            double t = turnSteps * unit;
            float c = (float)Math.Cos(t), s = (float)Math.Sin(t);
            steps += segment.Length;
            for (int i = 0; i < segment.Length; i++)
            {
                Vector2 p = segment[i];
                Vector2 q = new((c * p.X) + (s * p.Y), (-s * p.X) + (c * p.Y));
                byte type = types[i];
                bool move = (type & 0xC0) == 0;
                if (move && points.Count > 0 && Vector2.DistanceSquared(points[^1], q) < 1e-10f)
                {
                    continue;
                }

                if (move && points.Count > 0)
                {
                    type = 0x40;
                }

                points.Add(q);
                kinds.Add((byte)(type & ~0x08));
            }
        }

        if (step != 0 && corners % step != 0)
        {
            for (int i = 0; i < corners && points.Count < MaxPolygonPoints && steps < MaxPolygonSteps; i++)
            {
                Append(base_, (int)(i * step), angle);
            }

            Close(kinds);
        }
        else
        {
            int loops = (int)Math.Max(1, step);
            for (int loop = 0; loop < loops && points.Count < MaxPolygonPoints && steps < MaxPolygonSteps; loop++)
            {
                int first = points.Count;
                for (int i = 0; i < corners / loops && points.Count < MaxPolygonPoints && steps < MaxPolygonSteps; i++)
                {
                    Append(base_, (int)(loop + (i * loops)), angle);
                }

                if (points.Count > first)
                {
                    kinds[first] = (byte)(kinds[first] & ~0xC0);
                    Close(kinds);
                }
            }
        }

        Matrix3x2 place = Matrix3x2.CreateScale((float)rx, (float)ry) * Matrix3x2.CreateTranslation((float)cx, (float)cy);
        for (int i = 0; i < points.Count; i++)
        {
            points[i] = Vector2.Transform(points[i], place);
        }

        built = points.Count;
        return CdrPaths.FromPoints(points.ToArray(), kinds.ToArray(), out _);

        static void Close(List<byte> kinds)
        {
            if (kinds.Count > 0)
            {
                kinds[^1] |= 0x08;
            }
        }
    }

    /// <summary>
    /// A spline (4.5, <c>ppdt</c>): runs between knots become lines, quadratic Béziers or clamped uniform cubic B-splines.
    /// </summary>
    public static Path Spline(ref CdrData data)
    {
        int count = data.U16();
        data.Skip(4);
        int size = data.Wide ? 8 : 4;
        count = Math.Min(Math.Min(count, MaxPoints), data.Remaining / (size + 4));
        Vector2[] points = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = new Vector2((float)data.Coord(), (float)data.Coord());
        }

        uint[] knots = new uint[count];
        for (int i = 0; i < count; i++)
        {
            knots[i] = data.U32();
        }

        PathBuilder builder = new();
        if (count == 0)
        {
            return Path.Empty;
        }

        builder.MoveTo(points[0]);
        int start = 0;
        for (int i = 1; i < count; i++)
        {
            if (knots[i] != 0 || i == count - 1)
            {
                Run(builder, points.AsSpan(start, i - start + 1));
                start = i;
            }
        }

        return builder.ToPath(FillRule.EvenOdd);
    }

    private static void Run(PathBuilder builder, ReadOnlySpan<Vector2> run)
    {
        switch (run.Length)
        {
            case < 2:
                return;
            case 2:
                builder.LineTo(run[1]);
                return;
            case 3:
                builder.QuadTo(run[1], run[2]);
                return;
        }

        // A clamped uniform cubic B-spline: knots 0,0,0,0,1,...,m,m,m,m. Each span's Bezier points are its blossom at the
        // span's two knots, taken from the four control points that reach it, so a run takes time in proportion to its length.
        int m = run.Length - 3;
        for (int span = 0; span < m; span++)
        {
            double a = span, b = span + 1;
            builder.CubicTo(Blossom(run, span, a, a, b), Blossom(run, span, a, b, b), Blossom(run, span, b, b, b));
        }
    }

    /// <summary>The blossom of one span of a clamped uniform cubic B-spline at three values, by de Boor's steps.</summary>
    private static Vector2 Blossom(ReadOnlySpan<Vector2> run, int span, double u1, double u2, double u3)
    {
        int m = run.Length - 3;
        Span<Vector2> d = [run[span], run[span + 1], run[span + 2], run[span + 3]];
        for (int r = 1; r <= 3; r++)
        {
            double u = r == 1 ? u1 : r == 2 ? u2 : u3;
            for (int j = 3; j >= r; j--)
            {
                double from = Math.Clamp(span + j - 3, 0, m), to = Math.Clamp(span + j + 1 - r, 0, m);
                float t = to > from ? (float)((u - from) / (to - from)) : 0;
                d[j] = ((1 - t) * d[j - 1]) + (t * d[j]);
            }
        }

        return d[3];
    }
}
