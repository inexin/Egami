using Egami.Pixels;

namespace Egami.Colors;

/// <summary>
/// How a <see cref="HeadroomAlternate"/> turns a color into the values its gain curve is looked up with: each channel gets
/// <see cref="Component"/> times itself plus a part common to all three, divided by the sum of the six weights. A grey keeps
/// its value. Each weight is from 0 to 1 and their sum is above 0.
/// </summary>
/// <param name="Red">The weight of red.</param>
/// <param name="Green">The weight of green.</param>
/// <param name="Blue">The weight of blue.</param>
/// <param name="Max">The weight of the largest of the three.</param>
/// <param name="Min">The weight of the smallest of the three.</param>
/// <param name="Component">The weight of the channel itself. At 0 all three channels get one gain, which keeps their hue.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public readonly record struct ComponentMix(double Red, double Green, double Blue, double Max, double Min, double Component)
{
    /// <summary>Gets the mix that looks all channels up with the largest one.</summary>
    public static ComponentMix Largest { get; } = new(0, 0, 0, 1, 0, 0);

    /// <summary>Gets the mix that looks each channel up with its own value.</summary>
    public static ComponentMix PerChannel { get; } = new(0, 0, 0, 0, 0, 1);

    /// <summary>Gets the mix of a half of the largest channel and a sixth of each channel, one gain for all three.</summary>
    public static ComponentMix Balanced { get; } = new(1.0 / 6, 1.0 / 6, 1.0 / 6, 0.5, 0, 0);

    internal bool IsValid =>
        Red is >= 0 and <= 1 && Green is >= 0 and <= 1 && Blue is >= 0 and <= 1 && Max is >= 0 and <= 1 && Min is >= 0 and <= 1
        && Component is >= 0 and <= 1 && Sum > 0;

    internal double Sum => Red + Green + Blue + Max + Min + Component;
}

/// <summary>
/// One alternate rendering of a <see cref="HeadroomCurve"/>: the headroom it is made for, and the gain that turns the
/// picture into it.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public sealed class HeadroomAlternate : IEquatable<HeadroomAlternate>
{
    /// <summary>Creates an alternate rendering.</summary>
    /// <param name="headroom">Its headroom: the log2 of its brightest value over HDR reference white, 0 to 6. SDR is 0.</param>
    /// <param name="gain">The gain curve.</param>
    /// <param name="mix">What the curve is looked up with, or <see langword="null"/> for <see cref="ComponentMix.Largest"/>.</param>
    /// <exception cref="ArgumentException">The headroom or the mix is out of range.</exception>
    public HeadroomAlternate(double headroom, GainCurve gain, ComponentMix? mix = null)
    {
        ArgumentNullException.ThrowIfNull(gain);
        if (!(headroom >= 0 && headroom <= 6))
        {
            throw new ArgumentOutOfRangeException(nameof(headroom), headroom, "A headroom is from 0 to 6.");
        }

        Mix = mix ?? ComponentMix.Largest;
        if (!Mix.IsValid)
        {
            throw new ArgumentException("Each weight is from 0 to 1 and their sum is above 0.", nameof(mix));
        }

        Headroom = headroom;
        Gain = gain;
    }

    /// <summary>Gets the headroom this rendering is made for.</summary>
    public double Headroom { get; }

    /// <summary>Gets the gain curve.</summary>
    public GainCurve Gain { get; }

    /// <summary>Gets what the gain curve is looked up with.</summary>
    public ComponentMix Mix { get; }

    /// <inheritdoc/>
    public bool Equals(HeadroomAlternate? other) =>
        other is not null && Headroom == other.Headroom && Mix == other.Mix && Gain.Equals(other.Gain);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as HeadroomAlternate);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Headroom, Mix, Gain);

    // The log2 gains of a linear color: SMPTE ST 2094-50 formulas (7), (9) and (10).
    internal (double R, double G, double B) Gains(double r, double g, double b)
    {
        ComponentMix k = Mix;
        double common = (r * k.Red) + (g * k.Green) + (b * k.Blue)
            + (Math.Max(r, Math.Max(g, b)) * k.Max) + (Math.Min(r, Math.Min(g, b)) * k.Min);
        double sum = k.Sum;
        if (k.Component == 0)
        {
            double one = Gain.Evaluate(common / sum);
            return (one, one, one);
        }

        return (
            Gain.Evaluate(((r * k.Component) + common) / sum),
            Gain.Evaluate(((g * k.Component) + common) / sum),
            Gain.Evaluate(((b * k.Component) + common) / sum));
    }
}

/// <summary>
/// The headroom-adaptive tone map of SMPTE ST 2094-50: how a picture's maker wants it to look on a screen with more or less
/// room above white than the picture uses. It holds up to four alternate renderings; a screen between two of them gets a blend
/// of their gains.
/// </summary>
/// <remarks>
/// A headroom is the log2 of a brightest value over HDR reference white: 0 is SDR, 3 is eight times white. Colors are linear,
/// 1 being reference white, in <see cref="Primaries"/>.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public sealed class HeadroomCurve : IEquatable<HeadroomCurve>
{
    private const int MaxAlternates = 4;

    private readonly HeadroomAlternate[] _alternates;

    /// <summary>Creates a curve.</summary>
    /// <param name="baselineHeadroom">The headroom of the picture as stored, 0 to 6.</param>
    /// <param name="alternates">
    /// Up to 4 alternate renderings, their headrooms increasing and none equal to <paramref name="baselineHeadroom"/> (by at least
    /// 0.0001, the precision of the bytes). Every Y of a curve for more headroom is 0 or above, and for less 0 or below. With
    /// none, the picture is only clipped to the screen.
    /// </param>
    /// <param name="primaries">
    /// The primaries and white the gains are worked out in, each coordinate from 0 to 1 with the white inside the triangle;
    /// <see langword="null"/> for Rec. 2020.
    /// </param>
    /// <exception cref="ArgumentException">A rule is broken.</exception>
    public HeadroomCurve(double baselineHeadroom, IReadOnlyList<HeadroomAlternate> alternates, ColorPrimaries? primaries = null)
    {
        ArgumentNullException.ThrowIfNull(alternates);
        _alternates = [.. alternates];
        primaries ??= ColorPrimaries.Rec2020;
        if (Problem(baselineHeadroom, _alternates, primaries) is string problem)
        {
            throw new ArgumentException(problem);
        }

        BaselineHeadroom = baselineHeadroom;
        Primaries = primaries;
        Alternates = Array.AsReadOnly(_alternates);
    }

    private HeadroomCurve(double baselineHeadroom, HeadroomAlternate[] alternates)
    {
        _alternates = alternates;
        BaselineHeadroom = baselineHeadroom;
        Primaries = ColorPrimaries.Rec2020;
        Alternates = Array.AsReadOnly(alternates);
        IsStandard = true;
    }

    /// <summary>Gets the headroom of the picture as stored.</summary>
    public double BaselineHeadroom { get; }

    /// <summary>Gets the primaries and white the gains are worked out in.</summary>
    public ColorPrimaries Primaries { get; }

    /// <summary>Gets the alternate renderings, in order of headroom.</summary>
    public IReadOnlyList<HeadroomAlternate> Alternates { get; }

    /// <summary>Gets a value indicating whether this is the standard's ready-made curve (<see cref="Standard"/>).</summary>
    public bool IsStandard { get; }

    /// <summary>
    /// Returns the standard's ready-made curve (its "reference white" tone mapping) for a picture of the given headroom: an SDR
    /// rendering and one in between, worked out from the headroom alone. It takes only a few bytes.
    /// </summary>
    /// <param name="baselineHeadroom">The headroom of the picture as stored, 0 to 6, rounded to 0.0001.</param>
    /// <returns>The curve.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The headroom is out of range.</exception>
    public static HeadroomCurve Standard(double baselineHeadroom)
    {
        if (!(baselineHeadroom >= 0 && baselineHeadroom <= 6))
        {
            throw new ArgumentOutOfRangeException(nameof(baselineHeadroom), baselineHeadroom, "A headroom is from 0 to 6.");
        }

        // SMPTE ST 2094-50 C.3.8, from the headroom as the bytes hold it.
        double headroom = Math.Round(baselineHeadroom * 10000) / 10000;
        if (headroom == 0)
        {
            return new HeadroomCurve(0, []);
        }

        double part = Math.Min(headroom / Math.Log2(1000.0 / 203), 1);
        double middle = Math.Log2(8.0 / 3) * part;
        return new HeadroomCurve(
            headroom,
            [StandardAlternate(headroom, 0, 1 - (0.5 * part)), StandardAlternate(headroom, middle, 1)]);
    }

    /// <summary>Tone maps one color to a screen with the given headroom.</summary>
    /// <param name="color">A linear color in <see cref="Primaries"/>, 1 being HDR reference white. Alpha is kept.</param>
    /// <param name="headroom">The screen's headroom, 0 or above. 0 is an SDR screen.</param>
    /// <returns>The color for that screen, linear and in the same primaries. It is not clipped.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The headroom is negative or not a number.</exception>
    public RgbaF32 ToneMap(RgbaF32 color, double headroom)
    {
        float red = color.R, green = color.G, blue = color.B;
        Map(BlendFor(headroom), ref red, ref green, ref blue);
        return new RgbaF32(red, green, blue, color.A);
    }

    // SMPTE ST 2094-50 formulas (4) and (5).
    internal static void Map(in Blend blend, ref float red, ref float green, ref float blue)
    {
        double r = red, g = green, b = blue;
        (double gr, double gg, double gb) = blend.Low?.Gains(r, g, b) ?? default;
        if (blend.HighWeight != 0)
        {
            (double hr, double hg, double hb) = blend.High?.Gains(r, g, b) ?? default;
            double low = 1 - blend.HighWeight;
            gr = (low * gr) + (blend.HighWeight * hr);
            gg = (low * gg) + (blend.HighWeight * hg);
            gb = (low * gb) + (blend.HighWeight * hb);
        }

        (red, green, blue) = (Scale(r, gr), Scale(g, gg), Scale(b, gb));

        // 0 stays 0 even where steep slopes make the gain too large for a number.
        static float Scale(double value, double gain) => value == 0 ? 0 : (float)(value * Math.Pow(2, gain));
    }

    /// <inheritdoc/>
    public bool Equals(HeadroomCurve? other) =>
        other is not null && BaselineHeadroom == other.BaselineHeadroom && IsStandard == other.IsStandard
        && Primaries == other.Primaries && _alternates.AsSpan().SequenceEqual(other._alternates);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as HeadroomCurve);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(BaselineHeadroom, _alternates.Length, Primaries, IsStandard);

    // SMPTE ST 2094-50 6.2.2, and what the bytes can hold.
    internal static string? Problem(double baseline, ReadOnlySpan<HeadroomAlternate> alternates, ColorPrimaries primaries)
    {
        if (!(baseline >= 0 && baseline <= 6))
        {
            return "A headroom is from 0 to 6.";
        }

        if (alternates.Length > MaxAlternates)
        {
            return "A curve has at most 4 alternate renderings.";
        }

        double stored = Math.Round(baseline * 10000), previous = -1;
        foreach (HeadroomAlternate alternate in alternates)
        {
            ArgumentNullException.ThrowIfNull(alternate, nameof(alternates));
            double headroom = Math.Round(alternate.Headroom * 10000);
            if (headroom == stored || headroom <= previous)
            {
                return "Alternate headrooms are increasing and differ from the picture's, by 0.0001 or more.";
            }

            previous = headroom;

            // The bytes hold one sign for a whole curve.
            foreach (GainCurvePoint point in alternate.Gain.Points)
            {
                double y = Math.Round(point.Y * 10000);
                if (headroom > stored ? y < 0 : y > 0)
                {
                    return "A curve for more headroom has no Y below 0, and one for less none above 0.";
                }
            }
        }

        return IsTriangleWithWhite(primaries, 0) && IsTriangleWithWhite(primaries, 50000)
            ? null
            : "Primaries are from 0 to 1 in x and y, and the white is inside their triangle.";
    }

    // Formulas (2) and (3): the one or two renderings whose gains make up the gain at a headroom. A null rendering is the
    // picture itself (no gain).
    internal Blend BlendFor(double headroom)
    {
        if (!(headroom >= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(headroom), headroom, "A headroom is 0 or above.");
        }

        int below = 0;
        while (below < _alternates.Length && _alternates[below].Headroom < BaselineHeadroom)
        {
            below++;
        }

        // The merged list: the alternates with the picture itself at index `below`.
        int last = _alternates.Length;
        double target = Math.Clamp(headroom, HeadroomAt(0), HeadroomAt(last));
        int i = 0;
        while (i < last && HeadroomAt(i + 1) <= target)
        {
            i++;
        }

        double first = HeadroomAt(i);
        if (first == target)
        {
            return new Blend(At(i), null, 0);
        }

        // A weight that rounds up to 1 is the upper rendering alone, so that no gain is multiplied by 0.
        double weight = (target - first) / (HeadroomAt(i + 1) - first);
        return weight < 1 ? new Blend(At(i), At(i + 1), weight) : new Blend(At(i + 1), null, 0);

        HeadroomAlternate? At(int index) => index == below ? null : _alternates[index < below ? index : index - 1];

        double HeadroomAt(int index) => At(index)?.Headroom ?? BaselineHeadroom;
    }

    private static HeadroomAlternate StandardAlternate(double headroom, double alternate, double kneeY)
    {
        const double Compression = 0.65;
        const int Count = 8;
        double maxX = Math.Pow(2, headroom), maxY = Math.Pow(2, alternate);
        double midX = (1 - Compression) + (Compression * (maxY / kneeY));
        double midY = ((1 - Compression) * kneeY) + (Compression * maxY);
        var points = new GainCurvePoint[Count];
        for (int c = 0; c < Count; c++)
        {
            // Formulas (C.3) to (C.6) with the knee at x = 1. The Bernstein form gives the two end points exactly.
            double t = c / (Count - 1.0), u = 1 - t;
            double x = (u * u) + (2 * u * t * midX) + (t * t * maxX);
            double y = (u * u * kneeY) + (2 * u * t * midY) + (t * t * maxY);
            double slope = ((u * (midY - kneeY)) + (t * (maxY - midY))) / ((u * (midX - 1)) + (t * (maxX - midX)));

            // Both renderings have less headroom than the picture, so no gain is above 0; rounding may land just over it.
            points[c] = new GainCurvePoint(x, Math.Min(Math.Log2(y / x), 0), ((x * slope) - y) / (Math.Log(2) * x * y));
        }

        return new HeadroomAlternate(alternate, new GainCurve(points));
    }

    // Checked as given (steps 0) and as the bytes round them.
    private static bool IsTriangleWithWhite(ColorPrimaries primaries, double steps)
    {
        Chromaticity r = Stored(primaries.Red), g = Stored(primaries.Green), b = Stored(primaries.Blue), w = Stored(primaries.White);
        double area = Cross(r, g, b);
        return InRange(primaries.Red) && InRange(primaries.Green) && InRange(primaries.Blue) && InRange(primaries.White)
            && Math.Abs(area) > 1e-12
            && Cross(w, g, b) / area > 1e-12
            && Cross(w, b, r) / area > 1e-12
            && Cross(w, r, g) / area > 1e-12;

        Chromaticity Stored(Chromaticity c) => steps == 0 ? c : new Chromaticity(Math.Round(c.X * steps), Math.Round(c.Y * steps));

        static double Cross(Chromaticity o, Chromaticity a, Chromaticity b) =>
            ((a.X - o.X) * (b.Y - o.Y)) - ((b.X - o.X) * (a.Y - o.Y));

        static bool InRange(Chromaticity c) => c.X is >= 0 and <= 1 && c.Y is >= 0 and <= 1;
    }

    internal readonly record struct Blend(HeadroomAlternate? Low, HeadroomAlternate? High, double HighWeight);
}
