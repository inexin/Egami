using System.Globalization;

namespace Egami.Drawing;

/// <summary>
/// The shape of a <see cref="RoundRect"/> corner, as CSS Borders 4 <c>corner-shape</c> defines it: a quarter of the superellipse
/// x^(2^K) + y^(2^K) = 1 inside the corner's radii. <see cref="Round"/> (K = 1, also the default value) is the ellipse;
/// a larger K is squarer and <see cref="Square"/> (K = ∞) the sharp corner; <see cref="Bevel"/> (K = 0) is a straight line; a
/// negative K curves inwards, with <see cref="Scoop"/> (K = −1) the inverted ellipse and <see cref="Notch"/> (K = −∞) the inverted
/// sharp corner. Between −1 and 0 the curve is the one CSS draws: it passes through the superellipse's 45-degree point and turns
/// into the bevel as K reaches 0.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="cornerShapes"/>
/// </example>
public readonly struct CornerShape : IEquatable<CornerShape>
{
    private const int OneBits = 0x3F80_0000;

    // K's bits with those of 1 taken out, so the default value is Round.
    private readonly int _bits;

    private CornerShape(float k) => _bits = BitConverter.SingleToInt32Bits(k) ^ OneBits;

    /// <summary>Gets the elliptical corner, K = 1: the default value.</summary>
    public static CornerShape Round => default;

    /// <summary>Gets the squircle corner, K = 2: between round and square.</summary>
    public static CornerShape Squircle => new(2);

    /// <summary>Gets the sharp corner, K = ∞.</summary>
    public static CornerShape Square => new(float.PositiveInfinity);

    /// <summary>Gets the straight diagonal corner, K = 0.</summary>
    public static CornerShape Bevel => new(0);

    /// <summary>Gets the inward elliptical corner, K = −1.</summary>
    public static CornerShape Scoop => new(-1);

    /// <summary>Gets the inward right-angled corner, K = −∞.</summary>
    public static CornerShape Notch => new(float.NegativeInfinity);

    /// <summary>Gets the superellipse parameter K.</summary>
    public float K => BitConverter.Int32BitsToSingle(_bits ^ OneBits);

    /// <summary>Gets a value indicating whether the corner curves inwards: K is below 0.</summary>
    public bool IsConcave => K < 0;

    /// <summary>Returns whether two shapes have the same K.</summary>
    /// <param name="left">The first shape.</param>
    /// <param name="right">The second shape.</param>
    /// <returns><see langword="true"/> if they are equal.</returns>
    public static bool operator ==(CornerShape left, CornerShape right) => left._bits == right._bits;

    /// <summary>Returns whether two shapes differ in K.</summary>
    /// <param name="left">The first shape.</param>
    /// <param name="right">The second shape.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(CornerShape left, CornerShape right) => left._bits != right._bits;

    /// <summary>Returns the corner of a superellipse parameter: CSS <c>superellipse(k)</c>.</summary>
    /// <param name="k">The parameter; positive or negative infinity for <see cref="Square"/> or <see cref="Notch"/>.</param>
    /// <returns>The shape.</returns>
    /// <exception cref="ArgumentException"><paramref name="k"/> is not a number.</exception>
    public static CornerShape Superellipse(float k)
    {
        if (float.IsNaN(k))
        {
            throw new ArgumentException("The superellipse parameter must be a number.", nameof(k));
        }

        return new CornerShape(k == 0 ? 0 : k);
    }

    /// <summary>
    /// Interpolates between two shapes as CSS animations do ("superellipse interpolation"): linearly in where the curve crosses
    /// the corner's diagonal, not in K, so a change from <see cref="Bevel"/> to <see cref="Square"/> moves at an even pace.
    /// </summary>
    /// <param name="from">The shape at 0.</param>
    /// <param name="to">The shape at 1.</param>
    /// <param name="amount">How far from <paramref name="from"/> towards <paramref name="to"/>; values that would pass
    /// <see cref="Notch"/> or <see cref="Square"/> stop there.</param>
    /// <returns>The shape in between.</returns>
    /// <exception cref="ArgumentException"><paramref name="amount"/> is not finite.</exception>
    public static CornerShape Lerp(CornerShape from, CornerShape to, float amount)
    {
        if (!float.IsFinite(amount))
        {
            throw new ArgumentException("The amount must be finite.", nameof(amount));
        }

        if (amount == 0 || from == to)
        {
            return from;
        }

        if (amount == 1)
        {
            return to;
        }

        double a = HalfCorner(from.K), b = HalfCorner(to.K);
        double value = Math.Clamp(a + ((b - a) * amount), 0, 1);
        if (value <= 0)
        {
            return Notch;
        }

        if (value >= 1)
        {
            return Square;
        }

        if (value == 0.5)
        {
            return Bevel;
        }

        double k = Math.Log2(Math.Log(0.5) / Math.Log(value < 0.5 ? 1 - value : value));
        return Superellipse((float)(value < 0.5 ? -k : k));
    }

    /// <inheritdoc/>
    public bool Equals(CornerShape other) => this == other;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is CornerShape other && this == other;

    /// <inheritdoc/>
    public override int GetHashCode() => _bits;

    /// <summary>Returns the CSS value: a keyword, or <c>superellipse(k)</c>.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => K switch
    {
        1 => "round",
        2 => "squircle",
        0 => "bevel",
        -1 => "scoop",
        float.PositiveInfinity => "square",
        float.NegativeInfinity => "notch",
        float k => string.Create(CultureInfo.InvariantCulture, $"superellipse({k})"),
    };

    /// <summary>
    /// CSS's "normalized superellipse half corner": how far along the corner's diagonal the curve runs, 0 for notch, 0.5 for bevel
    /// and 1 for square.
    /// </summary>
    internal static double HalfCorner(double k)
    {
        if (double.IsInfinity(k))
        {
            return k > 0 ? 1 : 0;
        }

        double convex = Math.Pow(0.5, 1 / Math.Pow(2, Math.Abs(k)));
        return k < 0 ? 1 - convex : convex;
    }
}

/// <summary>The <see cref="CornerShape"/> of each corner of a <see cref="RoundRect"/>, clockwise from the top-left.</summary>
/// <param name="TopLeft">The top-left corner's shape.</param>
/// <param name="TopRight">The top-right corner's shape.</param>
/// <param name="BottomRight">The bottom-right corner's shape.</param>
/// <param name="BottomLeft">The bottom-left corner's shape.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="cornerShapes"/>
/// </example>
public readonly record struct CornerShapes(CornerShape TopLeft, CornerShape TopRight, CornerShape BottomRight, CornerShape BottomLeft)
{
    /// <summary>Initializes a new instance of the <see cref="CornerShapes"/> struct with one shape for every corner.</summary>
    /// <param name="all">The shape of every corner.</param>
    public CornerShapes(CornerShape all)
        : this(all, all, all, all)
    {
    }

    /// <summary>Gets four round corners: the default value.</summary>
    public static CornerShapes Round => default;

    /// <summary>Gets the shape of corner <paramref name="index"/>: 0 top-left, then clockwise.</summary>
    internal CornerShape Corner(int index) => index switch { 0 => TopLeft, 1 => TopRight, 2 => BottomRight, _ => BottomLeft };
}
