using Egami.Drawing.Geometry;

namespace Egami.Drawing;

/// <summary>
/// The dashes of a stroke: lengths of drawn and skipped stretches in turn, in path units, and where in the pattern each contour
/// starts, as PDF's <c>d</c>, SVG's <c>stroke-dasharray</c> and <c>stroke-dashoffset</c>, and Skia's dash effect define them. An
/// odd number of lengths repeats once to make an even one, as SVG says, and a pattern whose lengths add up to 0 draws a solid line.
/// Each dash is an open piece of the path that follows its curves and gets the stroke's caps; the pattern starts afresh on each
/// contour.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="dashes"/>
/// </example>
public sealed record class DashPattern
{
    /// <summary>More dashes than this on one path are not drawn as dashes: the stroke is solid instead, as in Skia.</summary>
    internal const int MaxDashes = 1_000_000;

    private readonly float[] _intervals;

    /// <summary>Initializes a new instance of the <see cref="DashPattern"/> class.</summary>
    /// <param name="intervals">The lengths: drawn, skipped, drawn, skipped and so on.</param>
    /// <param name="phase">How far into the pattern each contour starts; negative values count back from the pattern's end.</param>
    /// <exception cref="ArgumentException"><paramref name="intervals"/> is empty, or a length is negative or not finite.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="phase"/> is not finite.</exception>
    public DashPattern(ReadOnlySpan<float> intervals, float phase = 0)
    {
        if (intervals.IsEmpty)
        {
            throw new ArgumentException("A dash pattern needs at least one length.", nameof(intervals));
        }

        foreach (float length in intervals)
        {
            if (!(length >= 0 && float.IsFinite(length)))
            {
                throw new ArgumentException("Dash lengths must be finite and not negative.", nameof(intervals));
            }
        }

        if (!float.IsFinite(phase))
        {
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "The phase must be finite.");
        }

        _intervals = intervals.ToArray();
        Phase = phase;
    }

    /// <summary>Gets the lengths as given: drawn, skipped, drawn, skipped and so on.</summary>
    public IReadOnlyList<float> Intervals => Array.AsReadOnly(_intervals);

    /// <summary>Gets how far into the pattern each contour starts.</summary>
    public float Phase { get; }

    /// <summary>
    /// Returns the pattern with every length and the phase multiplied by a factor: give lengths in stroke widths and scale by the
    /// width, as Office's dash styles measure them.
    /// </summary>
    /// <param name="factor">The factor, such as the stroke's width.</param>
    /// <returns>The scaled pattern.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factor"/> is negative or not finite.</exception>
    public DashPattern Scaled(float factor)
    {
        if (!(factor >= 0 && float.IsFinite(factor)))
        {
            throw new ArgumentOutOfRangeException(nameof(factor), factor, "The factor must be finite and not negative.");
        }

        float[] scaled = new float[_intervals.Length];
        for (int i = 0; i < scaled.Length; i++)
        {
            scaled[i] = _intervals[i] * factor;
        }

        return new DashPattern(scaled, Phase * factor);
    }

    /// <inheritdoc/>
    public bool Equals(DashPattern? other) => other is not null && Phase.Equals(other.Phase) && _intervals.AsSpan().SequenceEqual(other._intervals);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Phase);
        foreach (float length in _intervals)
        {
            hash.Add(length);
        }

        return hash.ToHashCode();
    }

    /// <summary>Returns the path cut into its dashes, each an open contour; the path itself when the pattern is solid or would make too many.</summary>
    internal Path Apply(Path path, float squareDotWidth = 0)
    {
        if (!TryPlan(path, out double[] lengths, out double phase, out PathMeasure? measure))
        {
            return path;
        }

        PathBuilder builder = new();
        foreach (ContourMeasure contour in measure!.Contours)
        {
            foreach ((double from, double to) in Stretches(contour.ExactLength, lengths, phase))
            {
                if (to > from)
                {
                    contour.AddSegment(builder, from, to, startWithMove: true);
                }
                else
                {
                    AddDot(builder, contour, (float)from, squareDotWidth);
                }
            }
        }

        // A contour of no length is not measured; it stays a dot where the pattern is on at its start.
        if (measure.Dots is { } dots && IsOnAtStart(lengths, phase))
        {
            foreach (System.Numerics.Vector2 dot in dots)
            {
                builder.MoveTo(dot).LineTo(dot);
            }
        }

        return builder.ToPathUnchecked(path.FillRule);
    }

    /// <summary>
    /// Adds a zero-length dash, a dot that round and square caps draw. With square caps as wide as
    /// <paramref name="squareDotWidth"/> it is given a very small length along the contour, so the square turns with it.
    /// </summary>
    internal static void AddDot(PathBuilder builder, ContourMeasure contour, float at, float squareDotWidth)
    {
        System.Numerics.Vector2 dot = contour.GetPosition(at), half = default;
        if (squareDotWidth > 0)
        {
            // Long enough for the stroker to see, and many float steps long where floats are coarse, far from the origin. Where
            // that would show beside the width, the dot stays a point and its square upright.
            float far = MathF.Max(MathF.Abs(dot.X), MathF.Abs(dot.Y));
            float length = MathF.Max(MathF.Max(squareDotWidth * 1e-4f, 1e-4f), (MathF.BitIncrement(far) - far) * 64);
            if (length <= squareDotWidth * 0.05f)
            {
                half = contour.GetTangent(at) * length;
            }
        }

        builder.MoveTo(dot - half).LineTo(dot + half);
    }

    /// <summary>Whether a contour's start, at <paramref name="phase"/> in the pattern, lies in a dash.</summary>
    internal static bool IsOnAtStart(double[] lengths, double phase)
    {
        int index = 0;
        while (phase > 0 && phase >= lengths[index])
        {
            phase -= lengths[index];
            index = (index + 1) % lengths.Length;
        }

        return index % 2 == 0;
    }

    /// <summary>
    /// The pattern's lengths, evened out, and the phase within one repeat; <see langword="false"/> when the path is drawn solid,
    /// because the pattern is or would make too many dashes.
    /// </summary>
    internal bool TryPlan(Path path, out double[] lengths, out double phase, out PathMeasure? measure)
    {
        measure = null;
        // An odd count repeats to make an even one; lengths add up in double so a long pattern keeps its precision.
        int count = _intervals.Length % 2 == 0 ? _intervals.Length : 2 * _intervals.Length;
        lengths = new double[count];
        phase = 0;
        double period = 0;
        for (int i = 0; i < count; i++)
        {
            lengths[i] = _intervals[i % _intervals.Length];
            period += lengths[i];
        }

        if (!(period > 0) || path.IsEmpty)
        {
            return false;
        }

        double total = 0;
        measure = new PathMeasure(path);
        foreach (ContourMeasure contour in measure.Contours)
        {
            total += Math.Ceiling(contour.ExactLength / period) * (count / 2);
        }

        if (total > MaxDashes)
        {
            return false;
        }

        phase = Phase % period;
        if (phase < 0)
        {
            phase += period;
        }

        return true;
    }

    /// <summary>The drawn stretches of a contour, as distances from its start; one of no length is a dot.</summary>
    internal static IEnumerable<(double From, double To)> Stretches(double length, double[] lengths, double phase)
    {
        // Find where the phase falls in the pattern.
        int index = 0, count = lengths.Length;
        double left = phase;
        while (left > 0 && left >= lengths[index])
        {
            left -= lengths[index];
            index = (index + 1) % count;
        }

        double distance = -left;
        while (distance <= length)
        {
            double end = distance + lengths[index];
            if (index % 2 == 0 && end >= 0)
            {
                double from = Math.Max(0, distance), to = Math.Min(length, end);
                if (to > from || lengths[index] == 0)
                {
                    yield return (from, Math.Max(from, to));
                }
            }

            distance = end;
            index = (index + 1) % count;
        }
    }
}
