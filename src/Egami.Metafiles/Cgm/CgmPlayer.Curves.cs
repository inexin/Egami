using System.Globalization;
using System.Numerics;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// The curves (ISO/IEC 8632-1 6.6.8 to 6.6.10): hyperbolic and parabolic arcs, B-splines and Bezier chains, all drawn as
/// line primitives, so figures, compound lines and compound text paths take them too.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumOrder = 32;

    /// <summary>How far, in points, a fitted cubic may stray from the spline it stands for.</summary>
    private const float CurveTolerance = 0.1f;

    private int _curveBudget = 4_000_000;

    /// <summary>PARABOLIC ARC: from the start to the end, tangent to the lines to the intersection point of its tangents.</summary>
    private void ParabolicArc()
    {
        CgmPoint corner = _reader.ReadPoint(), start = _reader.ReadPoint(), end = _reader.ReadPoint();
        if (_canvas is null)
        {
            return;
        }

        CgmPath path = _path.Reset();
        path.MoveTo(Map(start));
        path.CubicTo(Map(start + ((corner - start) * (2.0 / 3))), Map(end + ((corner - end) * (2.0 / 3))), Map(end));
        StrokeLine(path, Map(start));
    }

    /// <summary>
    /// HYPERBOLIC ARC: centre + first cosh s + second sinh s, on the branch and between the places where the rays from the
    /// centre along the start and end vectors meet it.
    /// </summary>
    private void HyperbolicArc()
    {
        CgmPoint centre = _reader.ReadPoint(), first = _reader.ReadPoint() - centre, second = _reader.ReadPoint() - centre;
        CgmPoint start = _reader.ReadPoint(), end = _reader.ReadPoint();
        double determinant = (first.X * second.Y) - (first.Y * second.X);
        if (!(Math.Abs(determinant) > 1e-9 * first.Length * second.Length))
        {
            NotApplied("a hyperbola whose radii lie in one line is not drawn");
            return;
        }

        if (!Meet(start, out int branch, out double from) || !Meet(end, out int other, out double to) || branch != other)
        {
            NotApplied("an arc whose rays do not meet one branch of the hyperbola is not drawn");
            return;
        }

        if (_canvas is null)
        {
            return;
        }

        CgmPoint along = first * branch;
        int pieces = (int)Math.Clamp(Math.Ceiling(Math.Abs(to - from) / 0.25), 1, 1024);
        double step = (to - from) / pieces;
        CgmPath path = _path.Reset();
        (CgmPoint at, CgmPoint tangent) = (At(from), Along(from));
        path.MoveTo(Map(at));
        for (int i = 1; i <= pieces; i++)
        {
            double s = from + (i * step);
            (CgmPoint next, CgmPoint turn) = (At(s), Along(s));
            path.CubicTo(Map(at + (tangent * (step / 3))), Map(next - (turn * (step / 3))), Map(next));
            (at, tangent) = (next, turn);
        }

        StrokeLine(path, path.First);

        CgmPoint At(double s) => centre + (along * Math.Cosh(s)) + (second * Math.Sinh(s));

        CgmPoint Along(double s) => (along * Math.Sinh(s)) + (second * Math.Cosh(s));

        // The ray as a mix of the two radii: it meets u^2 - v^2 = 1 only where the first radius outweighs the second.
        bool Meet(CgmPoint ray, out int side, out double s)
        {
            double a = ((ray.X * second.Y) - (ray.Y * second.X)) / determinant;
            double b = ((first.X * ray.Y) - (first.Y * ray.X)) / determinant;
            double square = (a * a) - (b * b);
            side = Math.Sign(a);
            s = square > 1e-12 * ((a * a) + (b * b)) ? Math.Asinh(b / Math.Sqrt(square)) : 0;
            return square > 1e-12 * ((a * a) + (b * b));
        }
    }

    /// <summary>POLYBEZIER: cubic curves, each with its own four points or going on from the one before.</summary>
    private void PolyBezier()
    {
        int continuity = _reader.ReadIndex();
        ReadPoints();
        if (continuity is not (1 or 2))
        {
            NotApplied("a Bezier chain is discontinuous (1) or continuous (2)");
            return;
        }

        int first = 4, step = continuity == 1 ? 4 : 3;
        if (_points.Count < first || (_points.Count - first) % step != 0)
        {
            NotApplied("points that do not make a whole curve are dropped");
        }

        if (_canvas is null || _points.Count < first)
        {
            return;
        }

        CgmPath path = _path.Reset();
        path.MoveTo(Map(_points[0]));
        path.CubicTo(Map(_points[1]), Map(_points[2]), Map(_points[3]));
        for (int i = 4; i + step <= _points.Count; i += step)
        {
            if (continuity == 1)
            {
                path.MoveTo(Map(_points[i]));
            }

            int at = i + step - 3;
            path.CubicTo(Map(_points[at]), Map(_points[at + 1]), Map(_points[at + 2]));
        }

        StrokeLine(path, path.First);
    }

    /// <summary>NON-UNIFORM B-SPLINE and its rational form, over the parameter range the element gives.</summary>
    private void Spline(bool rational)
    {
        int order = _reader.ReadInt(), count = _reader.ReadInt();
        if (order is < 1 or > MaximumOrder || count < order || count > 1 << 20)
        {
            NotApplied(string.Create(CultureInfo.InvariantCulture, $"a spline of order 1 to {MaximumOrder} with at least that many points is drawn"));
            return;
        }

        _points.Clear();
        for (int i = 0; i < count; i++)
        {
            _points.Add(_reader.ReadPoint());
        }

        double[] knots = new double[count + order];
        for (int i = 0; i < knots.Length; i++)
        {
            knots[i] = _reader.ReadReal();
        }

        double start = _reader.ReadReal(), end = _reader.ReadReal();
        double[]? weights = null;
        if (rational)
        {
            weights = new double[count];
            for (int i = 0; i < count; i++)
            {
                weights[i] = _reader.ReadReal();
            }
        }

        for (int i = 1; i < knots.Length; i++)
        {
            if (!(knots[i] >= knots[i - 1]))
            {
                NotApplied("a spline whose knots go back is not drawn");
                return;
            }
        }

        if (_canvas is null)
        {
            return;
        }

        // The curve is defined from the knot of the order up to the one past the last point.
        (start, end) = (Math.Clamp(start, knots[order - 1], knots[count]), Math.Clamp(end, knots[order - 1], knots[count]));
        CgmPath path = _path.Reset();
        for (int span = order - 1; span < count; span++)
        {
            double from = Math.Max(knots[span], start), to = Math.Min(knots[span + 1], end);
            if (to > from)
            {
                FitSpan(path, knots, weights, order, span, from, to, depth: 0);
            }
        }

        if (!path.IsEmpty)
        {
            StrokeLine(path, path.First);
        }
    }

    /// <summary>
    /// Adds one stretch of one knot span as a cubic through four of its points, halved until it follows the curve. A spline of
    /// order 4 or less that is not rational is a cubic, so it needs no halving.
    /// </summary>
    private void FitSpan(CgmPath path, double[] knots, double[]? weights, int order, int span, double from, double to, int depth)
    {
        if (_curveBudget <= 0)
        {
            NotApplied("splines beyond this many points are not drawn");
            return;
        }

        _curveBudget -= 7 * order;
        double third = (to - from) / 3;
        CgmPoint a = At(from), b = At(from + third), c = At(to - third), d = At(to);
        CgmPoint one = ((a * -5) + (b * 18) + (c * -9) + (d * 2)) * (1.0 / 6);
        CgmPoint two = ((a * 2) + (b * -9) + (c * 18) + (d * -5)) * (1.0 / 6);
        if (depth < 10)
        {
            foreach (double t in (ReadOnlySpan<double>)[1.0 / 6, 0.5, 5.0 / 6])
            {
                double u = 1 - t;
                CgmPoint fitted = (a * (u * u * u)) + (one * (3 * u * u * t)) + (two * (3 * u * t * t)) + (d * (t * t * t));
                if (Vector2.Distance(Map(fitted), Map(At(from + (t * (to - from))))) > CurveTolerance)
                {
                    double middle = from + ((to - from) / 2);
                    FitSpan(path, knots, weights, order, span, from, middle, depth + 1);
                    FitSpan(path, knots, weights, order, span, middle, to, depth + 1);
                    return;
                }
            }
        }

        Vector2 start = Map(a);
        if (path.IsEmpty || Vector2.Distance(path.Last, start) > 0.01f)
        {
            path.MoveTo(start);
        }

        path.CubicTo(Map(one), Map(two), Map(d));

        // De Boor's algorithm, on weighted points where the spline is rational.
        CgmPoint At(double t)
        {
            int degree = order - 1;
            Span<double> x = stackalloc double[order], y = stackalloc double[order], w = stackalloc double[order];
            for (int i = 0; i <= degree; i++)
            {
                int point = span - degree + i;
                w[i] = weights is null ? 1 : weights[point];
                (x[i], y[i]) = (_points[point].X * w[i], _points[point].Y * w[i]);
            }

            for (int r = 1; r <= degree; r++)
            {
                for (int i = degree; i >= r; i--)
                {
                    double left = knots[span - degree + i], right = knots[span + 1 + i - r];
                    double alpha = right > left ? (t - left) / (right - left) : 0;
                    x[i] = (x[i - 1] * (1 - alpha)) + (x[i] * alpha);
                    y[i] = (y[i - 1] * (1 - alpha)) + (y[i] * alpha);
                    w[i] = (w[i - 1] * (1 - alpha)) + (w[i] * alpha);
                }
            }

            return w[degree] == 0 ? default : new CgmPoint(x[degree] / w[degree], y[degree] / w[degree]);
        }
    }

    /// <summary>
    /// POLYSYMBOL: its symbols stand in libraries outside the file, which this reader does not have, so none is drawn.
    /// </summary>
    private void PolySymbol() =>
        Warn("Metafile.CgmElementNotDrawn", _reader.Element, "", $"{_reader.Element} names symbols of a library outside the file; they are not drawn.");
}
