namespace Egami.Colors;

/// <summary>One control point of a <see cref="GainCurve"/>.</summary>
/// <param name="X">The input: a mixed linear color value, where 1 is HDR reference white.</param>
/// <param name="Y">The log2 of the gain at <paramref name="X"/>.</param>
/// <param name="Slope">The curve's slope at this point.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public readonly record struct GainCurvePoint(double X, double Y, double Slope);

/// <summary>
/// The gain curve of SMPTE ST 2094-50: the log2 gain as a function of a mixed color value, through up to 32 control points
/// joined by cubic pieces. Left of the first point the gain stays at its value; right of the last one the output stays level
/// (the gain falls by the log2 of how far x is past it).
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public sealed class GainCurve : IEquatable<GainCurve>
{
    private const int MaxPoints = 32;

    private readonly GainCurvePoint[] _points;

    /// <summary>Creates a curve from control points with their slopes.</summary>
    /// <param name="points">1 to 32 points, X from 0 to 64 and not decreasing, Y from -6 to 6. Points with the same X must have the same Y.</param>
    /// <exception cref="ArgumentException">The points break one of these rules, or a slope is not finite.</exception>
    public GainCurve(IReadOnlyList<GainCurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        _points = [.. points];
        if (Problem(_points) is string problem)
        {
            throw new ArgumentException(problem, nameof(points));
        }

        Points = Array.AsReadOnly(_points);
    }

    private GainCurve(GainCurvePoint[] points, bool automaticSlopes)
    {
        _points = points;
        Points = Array.AsReadOnly(points);
        HasAutomaticSlopes = automaticSlopes;
    }

    /// <summary>Gets the control points, in order of X.</summary>
    public IReadOnlyList<GainCurvePoint> Points { get; }

    /// <summary>Gets a value indicating whether the slopes follow from the points (<see cref="WithAutomaticSlopes"/>).</summary>
    public bool HasAutomaticSlopes { get; }

    /// <summary>
    /// Creates a curve whose slopes follow from its points, by the standard's piecewise cubic Hermite rule (PCHIP): it rises
    /// and falls only where the points do. Its bytes are shorter, as the slopes are not stored.
    /// </summary>
    /// <param name="points">The points, with the rules of <see cref="GainCurve(IReadOnlyList{GainCurvePoint})"/>.</param>
    /// <returns>The curve.</returns>
    /// <exception cref="ArgumentException">The points break a rule.</exception>
    public static GainCurve WithAutomaticSlopes(IReadOnlyList<(double X, double Y)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var result = new GainCurvePoint[points.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = new GainCurvePoint(points[i].X, points[i].Y, 0);
        }

        if (Problem(result) is string problem)
        {
            throw new ArgumentException(problem, nameof(points));
        }

        SetAutomaticSlopes(result);
        return new GainCurve(result, automaticSlopes: true);
    }

    /// <summary>Returns the log2 gain at <paramref name="x"/>.</summary>
    /// <param name="x">A mixed linear color value, where 1 is HDR reference white.</param>
    /// <returns>The log2 gain. It is negative infinity past a last point at 0.</returns>
    public double Evaluate(double x)
    {
        // SMPTE ST 2094-50 formulas (11) and (12).
        ReadOnlySpan<GainCurvePoint> points = _points;
        if (x < points[0].X)
        {
            return points[0].Y;
        }

        // Written so that NaN goes this way too, and comes out as NaN.
        if (!(x < points[^1].X))
        {
            return x == points[^1].X ? points[^1].Y : points[^1].Y + Math.Log2(points[^1].X / x);
        }

        int i = 0;
        while (i < points.Length - 2 && x >= points[i + 1].X)
        {
            i++;
        }

        GainCurvePoint a = points[i], b = points[i + 1];
        if (x == a.X)
        {
            return a.Y;
        }

        double h = b.X - a.X;
        double t = (x - a.X) / h;
        double ma = h * a.Slope, mb = h * b.Slope;
        double c3 = (2 * a.Y) + ma - (2 * b.Y) + mb;
        double c2 = (-3 * a.Y) + (3 * b.Y) - (2 * ma) - mb;
        return (((((c3 * t) + c2) * t) + ma) * t) + a.Y;
    }

    /// <inheritdoc/>
    public bool Equals(GainCurve? other) =>
        other is not null && HasAutomaticSlopes == other.HasAutomaticSlopes && _points.AsSpan().SequenceEqual(other._points);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as GainCurve);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_points.Length, _points[0], _points[^1], HasAutomaticSlopes);

    // SMPTE ST 2094-50 6.5.2.
    internal static string? Problem(ReadOnlySpan<GainCurvePoint> points)
    {
        if (points.Length is < 1 or > MaxPoints)
        {
            return "A gain curve has 1 to 32 control points.";
        }

        for (int i = 0; i < points.Length; i++)
        {
            GainCurvePoint p = points[i];
            if (!(p.X >= 0 && p.X <= 64))
            {
                return "A control point's X is from 0 to 64.";
            }

            if (!(p.Y >= -6 && p.Y <= 6))
            {
                return "A control point's Y is from -6 to 6.";
            }

            if (!double.IsFinite(p.Slope))
            {
                return "A control point's slope is finite.";
            }

            if (i > 0 && (p.X < points[i - 1].X || (p.X == points[i - 1].X && p.Y != points[i - 1].Y)))
            {
                return "Control points are in order of X, and points with the same X have the same Y.";
            }
        }

        return null;
    }

    // SMPTE ST 2094-50 C.3.9, formulas (C.7) to (C.10).
    private static void SetAutomaticSlopes(Span<GainCurvePoint> p)
    {
        int n = p.Length;
        Span<double> slopes = stackalloc double[MaxPoints];
        for (int i = 0; i < n; i++)
        {
            bool before = i > 0 && p[i - 1].X < p[i].X;
            bool after = i + 1 < n && p[i].X < p[i + 1].X;
            if (before && after)
            {
                double h0 = Width(p, i - 1), h1 = Width(p, i);
                double s0 = Secant(p, i - 1), s1 = Secant(p, i);
                slopes[i] = Math.Sign(s0) != Math.Sign(s1) || s0 == 0
                    ? 0
                    : 3 * (h0 + h1) * s0 * s1 / ((((2 * h0) + h1) * s0) + ((h0 + (2 * h1)) * s1));
            }
            else if (after)
            {
                slopes[i] = i + 2 < n && p[i + 1].X < p[i + 2].X
                    ? EndSlope(Width(p, i), Width(p, i + 1), Secant(p, i), Secant(p, i + 1))
                    : Secant(p, i);
            }
            else if (before)
            {
                slopes[i] = i >= 2 && p[i - 2].X < p[i - 1].X
                    ? EndSlope(Width(p, i - 1), Width(p, i - 2), Secant(p, i - 1), Secant(p, i - 2))
                    : Secant(p, i - 1);
            }
            else
            {
                slopes[i] = 0;
            }
        }

        for (int i = 0; i < n; i++)
        {
            p[i] = p[i] with { Slope = slopes[i] };
        }

        static double Width(ReadOnlySpan<GainCurvePoint> p, int i) => p[i + 1].X - p[i].X;

        static double Secant(ReadOnlySpan<GainCurvePoint> p, int i) => Width(p, i) == 0 ? 0 : (p[i + 1].Y - p[i].Y) / Width(p, i);

        // The end's interval is (h, s), the one next to it (h2, s2).
        static double EndSlope(double h, double h2, double s, double s2)
        {
            double m = ((((2 * h) + h2) * s) - (h * s2)) / (h + h2);
            if (Math.Sign(m) != Math.Sign(s))
            {
                return 0;
            }

            return Math.Sign(m) != Math.Sign(s2) && Math.Abs(m) > 3 * Math.Abs(s) ? 3 * s : m;
        }
    }
}
