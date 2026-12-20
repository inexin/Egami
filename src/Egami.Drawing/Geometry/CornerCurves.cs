using System.Numerics;

namespace Egami.Drawing.Geometry;

/// <summary>
/// The curve of one shaped corner (CSS Borders 4 "corner-shape"): from a start point to an end point, placed by the affine frame of
/// a center point. A unit point (x, y) is center + (end − center)·x + (start − center)·y, so the curve runs from (0, 1) to (1, 0);
/// the center is the inner one for a convex corner and the outer corner for a concave one.
/// </summary>
internal static class CornerCurves
{
    /// <summary>From this |K| on the corner is drawn square (or notched): within 0.05% of the radius of the curve.</summary>
    internal const float SharpK = 11;

    // Above this radius a half of the curve takes two cubics.
    private const double LargeRadius = 250;

    // The tangent's turn, in degrees, where the two cubics of a half meet; tools/make-corner-tables.py fits for this.
    private const double SplitDegrees = 10;

    // 4/3·tan(π/16): the handle of a cubic for an eighth of a circle.
    private const double EighthKappa = 0.265216489839544;

    /// <summary>
    /// Adds the corner's curve to a path whose current point is <paramref name="start"/>. <paramref name="tangent"/> is where the
    /// curve's end tangents meet, used only for −1 &lt; K &lt; 0.
    /// </summary>
    internal static void Add(PathBuilder path, D2 start, D2 end, D2 center, D2 tangent, float k)
    {
        D2 x = end - center, y = start - center;
        float size = MathF.Abs(k);
        if (k == 0)
        {
            path.LineTo(end.ToVector2());
        }
        else if (size >= SharpK)
        {
            path.LineTo((center + x + y).ToVector2()).LineTo(end.ToVector2());
        }
        else if (k < 0 && k > -1)
        {
            AddShallow(path, start, end, tangent);
        }
        else
        {
            double n = Math.Pow(2, size);
            double h = Math.Pow(0.5, 1 / n);
            (int node, float t) = Locate(size);
            if (node >= CornerTables.FirstQuarterNode && Math.Max(x.Length, y.Length) > LargeRadius)
            {
                AddQuarters(path, center, x, y, end, n, h, node - CornerTables.FirstQuarterNode, t);
            }
            else
            {
                ReadOnlySpan<float> table = CornerTables.Halves;
                double p = 1 - (Lerp(table[2 * node], table[(2 * node) + 2], t) * (1 - h));
                double q = Lerp(table[(2 * node) + 1], table[(2 * node) + 3], t) * (1 - h);
                Cubic(path, center, x, y, new D2(p, 1), new D2(h - q, h + q), new D2(h, h));
                path.CubicTo(At(center, x, y, new D2(h + q, h - q)), At(center, x, y, new D2(1, p)), end.ToVector2());
            }
        }
    }

    /// <summary>
    /// Returns whether a point of the corner's radius box is inside the shape, from its distances to the two box edges through the
    /// outer corner, each as a fraction of its radius. It tests the curve's equation, not the cubics.
    /// </summary>
    internal static bool Inside(double a, double b, float k)
    {
        if (k == 0)
        {
            return a + b >= 1;
        }

        if (float.IsInfinity(k))
        {
            return k > 0 || a >= 1 || b >= 1;
        }

        double n = Math.Pow(2, Math.Abs(k));
        if (k > 0)
        {
            return Math.Pow(Math.Max(1 - a, 0), n) + Math.Pow(Math.Max(1 - b, 0), n) <= 1;
        }

        if (k <= -1)
        {
            return Math.Pow(a, n) + Math.Pow(b, n) >= 1;
        }

        // −1 < K < 0: an affine image of a quarter circle from (1, 0) to (0, 1) whose end tangents meet at (d, d).
        double d = 1 - ControlPoint(k);
        double det = (2 * d) - 1;
        if (a + b < 1)
        {
            return false;
        }

        if (det < 1e-9)
        {
            return true;
        }

        double s = ((d * (d - a)) + ((1 - d) * (d - b))) / det;
        double r = ((d * (d - b)) + ((1 - d) * (d - a))) / det;
        double u = 1 - s, v = 1 - r;
        return (u * u) + (v * v) >= 1;
    }

    /// <summary>CSS's "controlPointX": how far the offset normals at the curve's ends lean, 0.5 for bevel and 1 for round.</summary>
    internal static double ControlPoint(float k)
        => Math.Clamp((CornerShape.HalfCorner(k) / (Math.Sqrt(2) - 1)) - (1 / Math.Sqrt(2)), 0, 1);

    private static void AddShallow(PathBuilder path, D2 start, D2 end, D2 tangent)
    {
        D2 x = end - tangent, y = start - tangent;
        double c = Math.Sqrt(0.5), far = c * (1 + EighthKappa), near = c * (1 - EighthKappa);

        // A unit circle point (u, v) is tangent + x·(1 − u) + y·(1 − v).
        Vector2 P(double u, double v) => (tangent + (x * (1 - u)) + (y * (1 - v))).ToVector2();
        path.CubicTo(P(1, EighthKappa), P(far, near), P(c, c));
        path.CubicTo(P(near, far), P(EighthKappa, 1), end.ToVector2());
    }

    private static void AddQuarters(PathBuilder path, D2 center, D2 x, D2 y, D2 end, double n, double h, int node, float t)
    {
        ReadOnlySpan<float> table = CornerTables.Quarters;
        Span<double> handles = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            handles[i] = Lerp(table[(4 * node) + i], table[(4 * node) + 4 + i], t);
        }

        double ratio = Math.Pow(Math.Tan(SplitDegrees * Math.PI / 180), 1 / (n - 1));
        double my = Math.Pow(1 + Math.Pow(ratio, n), -1 / n);
        D2 from = new(0, 1), mid = new(ratio * my, my), half = new(h, h);
        (double sin, double cos) = Math.SinCos(SplitDegrees * Math.PI / 180);
        D2 turn = new(cos, -sin), diagonal = new(Math.Sqrt(0.5), -Math.Sqrt(0.5));
        double first = (mid - from).Length, second = (half - mid).Length;
        D2 a1 = from + new D2(handles[0] * first, 0), a2 = mid - (turn * (handles[1] * first));
        D2 b1 = mid + (turn * (handles[2] * second)), b2 = half - (diagonal * (handles[3] * second));

        Cubic(path, center, x, y, a1, a2, mid);
        Cubic(path, center, x, y, b1, b2, half);
        Cubic(path, center, x, y, Mirror(b2), Mirror(b1), Mirror(mid));
        path.CubicTo(At(center, x, y, Mirror(a2)), At(center, x, y, Mirror(a1)), end.ToVector2());
    }

    private static void Cubic(PathBuilder path, D2 center, D2 x, D2 y, D2 a, D2 b, D2 c)
        => path.CubicTo(At(center, x, y, a), At(center, x, y, b), At(center, x, y, c));

    private static D2 Mirror(D2 p) => new(p.Y, p.X);

    private static Vector2 At(D2 center, D2 x, D2 y, D2 unit) => (center + (x * unit.X) + (y * unit.Y)).ToVector2();

    private static (int Node, float T) Locate(float size)
    {
        ReadOnlySpan<float> nodes = CornerTables.Nodes;
        int i = nodes.Length - 2;
        while (i > 0 && size < nodes[i])
        {
            i--;
        }

        return (i, (size - nodes[i]) / (nodes[i + 1] - nodes[i]));
    }

    private static double Lerp(float a, float b, float t) => a + (((double)b - a) * t);
}
