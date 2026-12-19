namespace Egami.Drawing.Geometry;

/// <summary>
/// A <see cref="WidthProfile"/> laid on one contour (or one dash of it): stops at fractions of its length, each with a width on
/// either side, and the cubics between them. Its arrays are reused from contour to contour.
/// </summary>
internal sealed class WidthCurve
{
    private double[] _at = [];
    private float[] _left = [];
    private float[] _right = [];
    private bool _linear;

    /// <summary>Gets the number of stops.</summary>
    internal int Count { get; private set; }

    /// <summary>Gets a value indicating whether both sides are alike at every stop.</summary>
    internal bool Even { get; private set; } = true;

    /// <summary>
    /// Lays a profile on a contour of <paramref name="length"/> units. <paramref name="points"/> are the distances of the points
    /// that start or end its segments, and <paramref name="first"/> the number of the first of them in the whole path.
    /// </summary>
    internal void Lay(WidthProfile profile, double length, ReadOnlySpan<double> points, int first, bool closed)
    {
        Reset(profile.Interpolation == WidthInterpolation.Linear);
        ReadOnlySpan<WidthStop> stops = profile.Span;
        switch (profile.Kind)
        {
            case WidthProfileKind.Fractions:
                foreach (WidthStop stop in stops)
                {
                    Add(stop.Position, stop.Left, stop.Right);
                }

                break;
            case WidthProfileKind.PerPoint:
                for (int i = 0; i < points.Length; i++)
                {
                    WidthStop stop = stops[(int)Math.Min((long)first + i, stops.Length - 1)];
                    Add(length > 0 ? Math.Min(points[i] / length, 1) : 0, stop.Left, stop.Right);
                }

                // Round a closed contour the width comes back to the first point's.
                if (closed && Count > 0 && _at[Count - 1] < 1 - 1e-6)
                {
                    WidthStop start = stops[Math.Min(first, stops.Length - 1)];
                    Add(1, start.Left, start.Right);
                }

                break;
            default:
                double tapers = (double)profile.TaperStart + profile.TaperEnd;
                double shrink = tapers > length && tapers > 0 ? length / tapers : 1;
                double last = double.NegativeInfinity;
                foreach (WidthStop stop in stops)
                {
                    bool fromEnd = float.IsNegative(stop.Position);
                    double at = length > 0 ? (stop.Position * shrink / length) + (fromEnd ? 1 : 0) : fromEnd ? 1 : 0;
                    last = Math.Max(last, at);
                    Add(last, stop.Left, stop.Right);
                }

                break;
        }
    }

    /// <summary>
    /// Takes the stretch of <paramref name="whole"/> from fraction <paramref name="from"/> to <paramref name="to"/> as a dash's
    /// own curve.
    /// </summary>
    internal void Stretch(WidthCurve whole, double from, double to)
    {
        Reset(whole._linear);
        double span = to - from;
        if (!(span > 1e-12))
        {
            (float left, float right) = whole.WidthsAt(from);
            Add(0, left, right);
            return;
        }

        for (int i = 0; i < whole.Count; i++)
        {
            Add((whole._at[i] - from) / span, whole._left[i], whole._right[i]);
        }
    }

    internal double At(int stop) => _at[stop];

    /// <summary>The last stop at the contour's start, or −1 when the first one comes later.</summary>
    internal int StartStop() => StopAt(0);

    /// <summary>The widths at a fraction of the contour's length.</summary>
    internal (float Left, float Right) WidthsAt(double position)
    {
        int stop = StopAt(position);
        float t = Parameter(stop, position);
        return (Value(Piece(false, stop), t), Value(Piece(true, stop), t));
    }

    /// <summary>How far a position lies from stop <paramref name="stop"/> to the next, 0 to 1.</summary>
    internal float Parameter(int stop, double position)
    {
        if (stop < 0 || stop >= Count - 1)
        {
            return 0;
        }

        double h = _at[stop + 1] - _at[stop];
        return h > 0 ? (float)Math.Clamp((position - _at[stop]) / h, 0, 1) : 1;
    }

    internal static float Value((float A, float B, float C, float D) p, float t) => MathF.Max(0, p.A + (t * (p.B + (t * (p.C + (t * p.D))))));

    /// <summary>
    /// One side's width between stops <paramref name="i"/> and i + 1 as a cubic of t, 0 at the one and 1 at the other:
    /// a + t (b + t (c + t d)). <paramref name="i"/> −1 and the last stop's index are the held ends.
    /// </summary>
    internal (float A, float B, float C, float D) Piece(bool right, int i)
    {
        float[] w = right ? _right : _left;
        if (i < 0 || i >= Count - 1)
        {
            return (w[Math.Max(i, 0)], 0, 0, 0);
        }

        float a = w[i], b = w[i + 1], rise = b - a;
        float h = (float)(_at[i + 1] - _at[i]);
        if (_linear || h <= 0)
        {
            return (a, rise, 0, 0);
        }

        // The end slopes, times the interval's length: the cubic Hermite in t.
        float secant = rise / h;
        float m0 = Slope(w, i, secant) * h, m1 = Slope(w, i + 1, secant) * h;
        return (a, m0, (3 * rise) - (2 * m0) - m1, m0 + m1 - (2 * rise));
    }

    private int StopAt(double position)
    {
        int stop = -1;
        while (stop + 1 < Count && _at[stop + 1] <= position)
        {
            stop++;
        }

        return stop;
    }

    /// <summary>
    /// The slope at a stop: the weighted harmonic mean of the secants on both sides, 0 where they differ in sign, which keeps the
    /// curve monotone between stops (Fritsch and Butland, 1984). At an end or beside a step it is the piece's own secant.
    /// </summary>
    private float Slope(float[] w, int i, float own)
    {
        if (i == 0 || i == Count - 1)
        {
            return own;
        }

        float h0 = (float)(_at[i] - _at[i - 1]), h1 = (float)(_at[i + 1] - _at[i]);
        if (h0 <= 0 || h1 <= 0)
        {
            return own;
        }

        float d0 = (w[i] - w[i - 1]) / h0, d1 = (w[i + 1] - w[i]) / h1;
        if (!(d0 * d1 > 0))
        {
            return 0;
        }

        float w0 = (2 * h1) + h0, w1 = h1 + (2 * h0);
        return (w0 + w1) / ((w0 / d0) + (w1 / d1));
    }

    private void Reset(bool linear)
    {
        Count = 0;
        Even = true;
        _linear = linear;
    }

    private void Add(double at, float left, float right)
    {
        if (Count == _at.Length)
        {
            int size = Math.Max(8, 2 * Count);
            Array.Resize(ref _at, size);
            Array.Resize(ref _left, size);
            Array.Resize(ref _right, size);
        }

        _at[Count] = at;
        _left[Count] = left;
        _right[Count] = right;
        Even &= left == right;
        Count++;
    }
}
