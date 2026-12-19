namespace Egami.Drawing;

/// <summary>How a <see cref="WidthProfile"/> goes from one stop's width to the next.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="variableWidth"/>
/// </example>
public enum WidthInterpolation
{
    /// <summary>
    /// A smooth curve through the stops that never goes above the wider or below the narrower of the two it runs between (a
    /// monotone cubic, after Fritsch and Butland). The default.
    /// </summary>
    Smooth = 0,

    /// <summary>A straight change from each stop to the next.</summary>
    Linear = 1,
}

/// <summary>How a <see cref="WidthProfile"/> places its widths along a contour.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="widthKinds"/>
/// </example>
public enum WidthProfileKind
{
    /// <summary>At fractions of each contour's length (<see cref="WidthProfile.Create"/>).</summary>
    Fractions = 0,

    /// <summary>At distances from each contour's start or end (<see cref="WidthProfile.AtDistances"/>).</summary>
    Distances = 1,

    /// <summary>At the path's points, one width per point (<see cref="WidthProfile.PerPoint"/>).</summary>
    PerPoint = 2,

    /// <summary>Full width with tapered ends (<see cref="WidthProfile.Taper"/>).</summary>
    Taper = 3,
}

/// <summary>A width at a position along a contour, for a <see cref="WidthProfile"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="widthKinds"/>
/// </example>
public readonly record struct WidthStop
{
    /// <summary>Initializes a new instance of the <see cref="WidthStop"/> struct, the width half on each side of the path.</summary>
    /// <param name="position">Where the width holds: what it means is the profile's <see cref="WidthProfile.Kind"/>.</param>
    /// <param name="width">The width there, as a multiple of <see cref="Stroke.Width"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is not finite, or <paramref name="width"/> is negative or not finite.</exception>
    public WidthStop(float position, float width)
    {
        Position = float.IsFinite(position) ? position : throw new ArgumentOutOfRangeException(nameof(position), position, "A stop's position must be finite.");
        Left = Right = width >= 0 && float.IsFinite(width) ? width / 2 : throw new ArgumentOutOfRangeException(nameof(width), width, "A stop's width must be finite and not negative.");
    }

    /// <summary>Initializes a new instance of the <see cref="WidthStop"/> struct with its own width on each side of the path.</summary>
    /// <param name="position">Where the widths hold: what it means is the profile's <see cref="WidthProfile.Kind"/>.</param>
    /// <param name="left">The width left of the direction of travel, as seen on a y-down surface, as a multiple of <see cref="Stroke.Width"/>.</param>
    /// <param name="right">The width right of the direction of travel, as a multiple of <see cref="Stroke.Width"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">A value is not finite, or a width is negative.</exception>
    public WidthStop(float position, float left, float right)
    {
        Position = float.IsFinite(position) ? position : throw new ArgumentOutOfRangeException(nameof(position), position, "A stop's position must be finite.");
        Left = left >= 0 && float.IsFinite(left) ? left : throw new ArgumentOutOfRangeException(nameof(left), left, "A stop's width must be finite and not negative.");
        Right = right >= 0 && float.IsFinite(left + right) ? right : throw new ArgumentOutOfRangeException(nameof(right), right, "A stop's width must be finite and not negative.");
    }

    /// <summary>Gets where the widths hold.</summary>
    public float Position { get; }

    /// <summary>Gets the whole width, <see cref="Left"/> plus <see cref="Right"/>, as a multiple of <see cref="Stroke.Width"/>.</summary>
    public float Width => Left + Right;

    /// <summary>Gets the width left of the direction of travel.</summary>
    public float Left { get; }

    /// <summary>Gets the width right of the direction of travel.</summary>
    public float Right { get; }
}

/// <summary>
/// How a stroke's width changes along the path: widths at places along each contour, as multiples of <see cref="Stroke.Width"/>.
/// Set it as <see cref="Stroke.Widths"/> for tapered ends, swelling brush lines and lines drawn with a pressure-sensitive pen.
/// Profiles are immutable and compare by value.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="variableWidth"/>
/// </example>
public sealed record class WidthProfile
{
    private readonly WidthStop[] _stops;
    private WidthInterpolation _interpolation;

    private WidthProfile(WidthStop[] stops, WidthProfileKind kind, float taperStart = 0, float taperEnd = 0)
    {
        _stops = stops;
        Kind = kind;
        TaperStart = taperStart;
        TaperEnd = taperEnd;
        IsOne = true;
        foreach (WidthStop stop in stops)
        {
            MaxWidth = MathF.Max(MaxWidth, 2 * MathF.Max(stop.Left, stop.Right));
            IsOne &= stop.Left == 0.5f && stop.Right == 0.5f;
        }
    }

    /// <summary>Gets how the stops' positions are read.</summary>
    public WidthProfileKind Kind { get; }

    /// <summary>
    /// Gets the stops, in order along the contour. Before the first stop the width is the first's, after the last it is the
    /// last's; two stops at one position make a step. A position is a fraction of the contour's length
    /// (<see cref="WidthProfileKind.Fractions"/>), a distance in local units, negative from the contour's end
    /// (<see cref="WidthProfileKind.Distances"/> and <see cref="WidthProfileKind.Taper"/>), or a point's number
    /// (<see cref="WidthProfileKind.PerPoint"/>).
    /// </summary>
    public IReadOnlyList<WidthStop> Stops => Array.AsReadOnly(_stops);

    /// <summary>Gets how the width goes from stop to stop. Defaults to <see cref="WidthInterpolation.Smooth"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public WidthInterpolation Interpolation
    {
        get => _interpolation;
        init => _interpolation = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, null);
    }

    /// <summary>Gets the widest reach of either side, doubled: the widest width of an even profile, as a multiple of the pen's.</summary>
    internal float MaxWidth { get; }

    /// <summary>Gets a value indicating whether every width is 1, so the profile changes nothing.</summary>
    internal bool IsOne { get; }

    /// <summary>Gets the length of a <see cref="Taper"/> at the start.</summary>
    internal float TaperStart { get; }

    /// <summary>Gets the length of a <see cref="Taper"/> at the end.</summary>
    internal float TaperEnd { get; }

    /// <summary>Gets the stops without a wrapper.</summary>
    internal ReadOnlySpan<WidthStop> Span => _stops;

    /// <summary>
    /// Returns a profile with widths at positions along each contour, given as fractions of its length. On a closed contour give
    /// positions 0 and 1 the same width; otherwise the width takes a step at the contour's start.
    /// </summary>
    /// <param name="stops">The stops, their positions from 0 to 1 and not decreasing.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="ArgumentException">There are no stops, or a position is outside 0 to 1 or below the one before it.</exception>
    public static WidthProfile Create(params ReadOnlySpan<WidthStop> stops)
    {
        CheckAny(stops.IsEmpty, nameof(stops));
        float last = 0;
        foreach (WidthStop stop in stops)
        {
            if (!(stop.Position >= last && stop.Position <= 1))
            {
                throw new ArgumentException("Stop positions must run from 0 to 1 and not decrease.", nameof(stops));
            }

            last = stop.Position;
        }

        return new WidthProfile(stops.ToArray(), WidthProfileKind.Fractions);
    }

    /// <summary>
    /// Returns a profile with widths at distances in local units along each contour: a positive position counts from its start,
    /// a negative one from its end (−0f is the end itself). Where a short contour would put a stop before the one before it, the
    /// width takes a step there.
    /// </summary>
    /// <param name="stops">The stops: first those counted from the start, then those counted from the end, each group not decreasing.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="ArgumentException">There are no stops, or they are out of order.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="widthKinds"/>
    /// </example>
    public static WidthProfile AtDistances(params ReadOnlySpan<WidthStop> stops)
    {
        CheckAny(stops.IsEmpty, nameof(stops));
        for (int i = 1; i < stops.Length; i++)
        {
            float before = stops[i - 1].Position, position = stops[i].Position;
            bool fromEnd = float.IsNegative(position);
            if (float.IsNegative(before) != fromEnd ? !fromEnd : position < before)
            {
                throw new ArgumentException("Distances from the start come first, then distances from the end, each group not decreasing.", nameof(stops));
            }
        }

        return new WidthProfile(stops.ToArray(), WidthProfileKind.Distances);
    }

    /// <summary>
    /// Returns a profile with one width for each point of the path that starts or ends a segment (each move's point and each
    /// line's and curve's end point, in order through all contours), as a pen's pressure is recorded. Between two points the
    /// width goes by the distance along the segment. A path with more points than widths keeps the last width; widths left over
    /// are not used.
    /// </summary>
    /// <param name="widths">The widths, as multiples of <see cref="Stroke.Width"/>.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="ArgumentException">There are no widths.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A width is negative or not finite.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="widthKinds"/>
    /// </example>
    public static WidthProfile PerPoint(params ReadOnlySpan<float> widths)
    {
        CheckAny(widths.IsEmpty, nameof(widths));
        WidthStop[] stops = new WidthStop[widths.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            stops[i] = new WidthStop(i, widths[i]);
        }

        return new WidthProfile(stops, WidthProfileKind.PerPoint);
    }

    /// <summary>
    /// Returns a profile that grows from a point to the full width over <paramref name="start"/> units from each contour's start
    /// and shrinks to a point over its last <paramref name="end"/> units. A contour shorter than both together shares its length
    /// between them in proportion.
    /// </summary>
    /// <param name="start">The length of the taper at the start, in local units; 0 for none.</param>
    /// <param name="end">The length of the taper at the end, in local units; 0 for none.</param>
    /// <param name="easing">How the width goes over each taper: <see cref="WidthInterpolation.Smooth"/> levels off into the
    /// full width, <see cref="WidthInterpolation.Linear"/> is a straight wedge.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A length is negative or not finite, or <paramref name="easing"/> is not defined.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="widthKinds"/>
    /// </example>
    public static WidthProfile Taper(float start, float end, WidthInterpolation easing = WidthInterpolation.Smooth)
    {
        if (!(start >= 0 && float.IsFinite(start)))
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "A taper's length must be finite and not negative.");
        }

        if (!(end >= 0 && float.IsFinite(end)))
        {
            throw new ArgumentOutOfRangeException(nameof(end), end, "A taper's length must be finite and not negative.");
        }

        List<WidthStop> stops = [];
        if (start > 0)
        {
            stops.Add(new(0, 0));
            stops.Add(new(start, 1));
        }
        else
        {
            stops.Add(new(0, 1));
        }

        if (end > 0)
        {
            stops.Add(new(-end, 1));
            stops.Add(new(-0f, 0));
        }
        else
        {
            stops.Add(new(-0f, 1));
        }

        return new WidthProfile([.. stops], WidthProfileKind.Taper, start, end) { Interpolation = easing };
    }

    /// <summary>A <see cref="PerPoint"/> profile of two of this one's widths, for one line of a list of points.</summary>
    internal WidthProfile Between(int first, int second)
        => new([new(0, _stops[first].Left, _stops[first].Right), new(1, _stops[second].Left, _stops[second].Right)], WidthProfileKind.PerPoint) { Interpolation = _interpolation };

    /// <inheritdoc/>
    public bool Equals(WidthProfile? other)
    {
        if (other is null || _interpolation != other._interpolation || Kind != other.Kind || TaperStart != other.TaperStart || TaperEnd != other.TaperEnd
            || !_stops.AsSpan().SequenceEqual(other._stops))
        {
            return false;
        }

        // 0 and −0 are one number but not one place: the contour's start and its end.
        for (int i = 0; i < _stops.Length; i++)
        {
            if (float.IsNegative(_stops[i].Position) != float.IsNegative(other._stops[i].Position))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Kind);
        hash.Add(_interpolation);
        foreach (WidthStop stop in _stops)
        {
            hash.Add(stop);
        }

        return hash.ToHashCode();
    }

    private static void CheckAny(bool none, string parameter)
    {
        if (none)
        {
            throw new ArgumentException("A width profile needs at least one width.", parameter);
        }
    }
}
