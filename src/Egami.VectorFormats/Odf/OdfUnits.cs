using System.Globalization;

using Egami.Pixels;

namespace Egami.VectorFormats.Odf;

/// <summary>ODF's value syntaxes (ODF 1.3 Part 3, 18): lengths, percentages, angles and colours.</summary>
internal static class OdfUnits
{
    /// <summary>The longest length read, in points (3.5 km), and the largest percentage; further out is brought back to it.</summary>
    public const double MaxMagnitude = 1e7;

    /// <summary>A length such as "2.5cm", "12pt" or "0.5in" in points, or null when it is not one.</summary>
    public static double? Length(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ReadOnlySpan<char> s = value.AsSpan().Trim();
        int end = 0;
        while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] is '.' or '-' or '+' or 'e' or 'E'))
        {
            // An exponent's "e" is part of the number only when a digit or sign follows; "em" is a unit.
            if (s[end] is 'e' or 'E' && (end + 1 >= s.Length || !(char.IsAsciiDigit(s[end + 1]) || s[end + 1] is '-' or '+')))
            {
                break;
            }

            end++;
        }

        if (end == 0 || !double.TryParse(s[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
        {
            return null;
        }

        ReadOnlySpan<char> unit = s[end..].Trim();
        double scale = unit switch
        {
            "pt" => 1,
            "in" or "inch" => 72,
            "cm" => 72 / 2.54,
            "mm" => 72 / 25.4,
            "pc" => 12,
            "px" => 0.75,
            "" => 1,
            _ => double.NaN,
        };

        return double.IsNaN(scale) ? null : Math.Clamp(number * scale, -MaxMagnitude, MaxMagnitude);
    }

    /// <summary>A percentage such as "150%" as a number (150), or null when it is not one.</summary>
    public static double? Percent(string? value)
    {
        if (value is null)
        {
            return null;
        }

        ReadOnlySpan<char> s = value.AsSpan().Trim();
        return s.EndsWith('%') && double.TryParse(s[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
            ? Math.Clamp(number, -MaxMagnitude, MaxMagnitude)
            : null;
    }

    /// <summary>A number, or null.</summary>
    public static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number : null;

    /// <summary>A whole number, or null.</summary>
    public static int? Int(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : null;

    /// <summary>
    /// An angle in degrees: a number with a deg, rad or grad unit, or a bare number, which ODF 1.2's gradients and hatches give
    /// in tenths of a degree (<paramref name="tenths"/>) and other attributes in degrees. Whole turns are taken off.
    /// </summary>
    public static double? Degrees(string? value, bool tenths)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string text = value.Trim();
        double scale = 1;
        if (text.EndsWith("deg", StringComparison.Ordinal))
        {
            text = text[..^3];
        }
        else if (text.EndsWith("grad", StringComparison.Ordinal))
        {
            text = text[..^4];
            scale = 0.9;
        }
        else if (text.EndsWith("rad", StringComparison.Ordinal))
        {
            text = text[..^3];
            scale = 180 / Math.PI;
        }
        else if (tenths)
        {
            scale = 0.1;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number * scale)
            ? number * scale % 360
            : null;
    }

    /// <summary>A colour "#RRGGBB" (or "#RGB"), or null; "transparent" and others are null too.</summary>
    public static Rgba8? Color(string? value)
    {
        if (value is null)
        {
            return null;
        }

        ReadOnlySpan<char> s = value.AsSpan().Trim();
        if (s.Length == 4 && s[0] == '#')
        {
            s = new string([s[1], s[1], s[2], s[2], s[3], s[3]]);
        }
        else if (s.Length == 7 && s[0] == '#')
        {
            s = s[1..];
        }
        else
        {
            return null;
        }

        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)
            ? new Rgba8((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255)
            : null;
    }
}
