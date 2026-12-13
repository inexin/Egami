using System.Globalization;

namespace Egami.Fonts.TeX;

/// <summary>A TFM <c>fix_word</c>: a signed 32-bit fixed-point number with 20 bits after the binary point, kept exactly.</summary>
/// <remarks>
/// Every dimension of a TFM file but the design size and the slant is such a number in units of the design size: multiply by
/// <see cref="TexFontMetrics.DesignSize"/> for TeX points, or use <see cref="TexFontMetrics.ToPoints"/>.
/// </remarks>
/// <param name="Raw">The number times 2^20.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public readonly record struct TexFixWord(int Raw) : IComparable<TexFixWord>
{
    /// <summary>Gets the number as a <see cref="double"/>, which holds every <see cref="TexFixWord"/> exactly.</summary>
    public double Value => Raw / 1048576.0;

    /// <summary>Compares two numbers.</summary>
    /// <param name="other">The number to compare with.</param>
    /// <returns>Less than zero, zero or greater than zero as this number is less than, equal to or greater than <paramref name="other"/>.</returns>
    public int CompareTo(TexFixWord other) => Raw.CompareTo(other.Raw);

    /// <summary>Returns the number in decimal.</summary>
    /// <returns>The number, with a point as decimal separator.</returns>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Tests whether one number is less than another.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>Whether <paramref name="left"/> is less.</returns>
    public static bool operator <(TexFixWord left, TexFixWord right) => left.Raw < right.Raw;

    /// <summary>Tests whether one number is greater than another.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>Whether <paramref name="left"/> is greater.</returns>
    public static bool operator >(TexFixWord left, TexFixWord right) => left.Raw > right.Raw;

    /// <summary>Tests whether one number is less than or equal to another.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>Whether <paramref name="left"/> is not greater.</returns>
    public static bool operator <=(TexFixWord left, TexFixWord right) => left.Raw <= right.Raw;

    /// <summary>Tests whether one number is greater than or equal to another.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <returns>Whether <paramref name="left"/> is not less.</returns>
    public static bool operator >=(TexFixWord left, TexFixWord right) => left.Raw >= right.Raw;
}
