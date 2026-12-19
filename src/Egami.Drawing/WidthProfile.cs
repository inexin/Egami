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

/// <summary>A width at a position along a contour, for a <see cref="WidthProfile"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="variableWidth"/>
/// </example>
public readonly record struct WidthStop
{
    /// <summary>Initializes a new instance of the <see cref="WidthStop"/> struct.</summary>
    /// <param name="position">Where the width holds, as a fraction of the contour's length: 0 its start, 1 its end.</param>
    /// <param name="width">The width there, as a multiple of <see cref="Stroke.Width"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is not finite, or <paramref name="width"/> is negative or not finite.</exception>
    public WidthStop(float position, float width)
    {
        Position = float.IsFinite(position) ? position : throw new ArgumentOutOfRangeException(nameof(position), position, "A stop's position must be finite.");
        Width = width >= 0 && float.IsFinite(width) ? width : throw new ArgumentOutOfRangeException(nameof(width), width, "A stop's width must be finite and not negative.");
    }

    /// <summary>Gets where the width holds, as a fraction of the contour's length.</summary>
    public float Position { get; }

    /// <summary>Gets the width, as a multiple of <see cref="Stroke.Width"/>.</summary>
    public float Width { get; }
}

/// <summary>
/// How a stroke's width changes along each contour of a path: tapered ends, swelling brush lines, pen pressure. Set it as
/// <see cref="Stroke.Widths"/>. Its widths are multiples of <see cref="Stroke.Width"/>, so one profile serves pens of any size.
/// The stroke is what a round pen leaves when it grows and shrinks along the path: everything covered by the discs centred on the
/// path whose diameter is the width there. Instances are immutable.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="variableWidth"/>
/// </example>
public sealed record class WidthProfile
{
    private readonly WidthStop[] _stops;
    private readonly WidthInterpolation _interpolation;

    private WidthProfile(WidthStop[] stops)
    {
        _stops = stops;
        IsOne = true;
        foreach (WidthStop stop in stops)
        {
            MaxWidth = MathF.Max(MaxWidth, stop.Width);
            IsOne &= stop.Width == 1;
        }
    }

    /// <summary>
    /// Gets the stops, in order along the contour. Before the first stop the width is the first's, after the last it is the
    /// last's; two stops at one position make a step.
    /// </summary>
    public IReadOnlyList<WidthStop> Stops => Array.AsReadOnly(_stops);

    /// <summary>Gets how the width goes from stop to stop. Defaults to <see cref="WidthInterpolation.Smooth"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public WidthInterpolation Interpolation
    {
        get => _interpolation;
        init => _interpolation = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, null);
    }

    /// <summary>Gets the widest width, as a multiple of the pen's.</summary>
    internal float MaxWidth { get; }

    /// <summary>Gets a value indicating whether every width is 1, so the profile changes nothing.</summary>
    internal bool IsOne { get; }

    /// <summary>
    /// Returns a profile with widths at positions along each contour, given as fractions of its length. On a closed contour give
    /// positions 0 and 1 the same width; otherwise the width takes a step at the contour's start.
    /// </summary>
    /// <param name="stops">The stops, their positions from 0 to 1 and not decreasing.</param>
    /// <returns>The profile.</returns>
    /// <exception cref="ArgumentException">There are no stops, or a position is outside 0 to 1 or below the one before it.</exception>
    public static WidthProfile Create(params ReadOnlySpan<WidthStop> stops)
    {
        if (stops.IsEmpty)
        {
            throw new ArgumentException("A width profile needs at least one stop.", nameof(stops));
        }

        float last = 0;
        foreach (WidthStop stop in stops)
        {
            if (!(stop.Position >= last && stop.Position <= 1))
            {
                throw new ArgumentException("Stop positions must run from 0 to 1 and not decrease.", nameof(stops));
            }

            last = stop.Position;
        }

        return new WidthProfile(stops.ToArray());
    }

    /// <inheritdoc/>
    public bool Equals(WidthProfile? other) => other is not null && _interpolation == other._interpolation && _stops.AsSpan().SequenceEqual(other._stops);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(_interpolation);
        foreach (WidthStop stop in _stops)
        {
            hash.Add(stop);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// The width between stops <paramref name="i"/> and i + 1 as a cubic of t, 0 at the one and 1 at the other:
    /// a + t (b + t (c + t d)). <paramref name="i"/> −1 and the last stop's index are the held ends.
    /// </summary>
    internal (float A, float B, float C, float D) Piece(int i)
    {
        if (i < 0 || i >= _stops.Length - 1)
        {
            return (_stops[Math.Max(i, 0)].Width, 0, 0, 0);
        }

        float a = _stops[i].Width, b = _stops[i + 1].Width, rise = b - a;
        float h = _stops[i + 1].Position - _stops[i].Position;
        if (_interpolation == WidthInterpolation.Linear || h <= 0)
        {
            return (a, rise, 0, 0);
        }

        // The end slopes, times the interval's length: the cubic Hermite in t.
        float secant = rise / h;
        float m0 = Slope(i, secant) * h, m1 = Slope(i + 1, secant) * h;
        return (a, m0, (3 * rise) - (2 * m0) - m1, m0 + m1 - (2 * rise));
    }

    /// <summary>
    /// The slope at a stop: the weighted harmonic mean of the secants on both sides, 0 where they differ in sign, which keeps the
    /// curve monotone between stops (Fritsch and Butland, 1984). At an end or beside a step it is the piece's own secant.
    /// </summary>
    private float Slope(int i, float own)
    {
        if (i == 0 || i == _stops.Length - 1)
        {
            return own;
        }

        float h0 = _stops[i].Position - _stops[i - 1].Position, h1 = _stops[i + 1].Position - _stops[i].Position;
        if (h0 <= 0 || h1 <= 0)
        {
            return own;
        }

        float d0 = (_stops[i].Width - _stops[i - 1].Width) / h0, d1 = (_stops[i + 1].Width - _stops[i].Width) / h1;
        if (!(d0 * d1 > 0))
        {
            return 0;
        }

        float w0 = (2 * h1) + h0, w1 = h1 + (2 * h0);
        return (w0 + w1) / ((w0 / d0) + (w1 / d1));
    }
}
