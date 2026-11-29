using System.Globalization;

using Egami.Pixels;
using Egami.Video.Subtitles;

namespace Egami.Video.Cli.Host;

/// <summary>
/// <c>--force-style</c>, as ffmpeg's <c>force_style</c> takes it: ASS style fields with their values, separated by commas
/// (<c>FontName=Arial,FontSize=24,PrimaryColour=&amp;H0000FFFF</c>), each changing every style, or one style when written
/// <c>Style.Field</c>. Field names are the ASS script format's [V4+ Styles] names, in any case. Written from the published ASS
/// format description.
/// </summary>
internal static class ForceStyle
{
    /// <summary>The field names taken, for the refusal.</summary>
    private const string Fields = "FontName, FontSize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV and Encoding";

    /// <summary>Parses the text into a change made to every style.</summary>
    public static Func<SubtitleStyle, SubtitleStyle> Parse(string text)
    {
        List<(string? Style, Func<SubtitleStyle, SubtitleStyle> Change)> changes = [];
        foreach (string pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new UsageException($"--force-style '{pair}' is not field=value, such as FontSize=24.");
            }

            string name = pair[..equals].Trim();
            string value = pair[(equals + 1)..].Trim();
            int dot = name.LastIndexOf('.');
            string? style = dot > 0 ? name[..dot] : null;
            changes.Add((style, Change(dot > 0 ? name[(dot + 1)..] : name, value)));
        }

        return style =>
        {
            foreach ((string? name, Func<SubtitleStyle, SubtitleStyle> change) in changes)
            {
                if (name is null || string.Equals(name, style.Name, StringComparison.OrdinalIgnoreCase))
                {
                    style = change(style);
                }
            }

            return style;
        };
    }

    private static Func<SubtitleStyle, SubtitleStyle> Change(string field, string value)
    {
        switch (field.ToLowerInvariant())
        {
            case "fontname":
                return s => s with { FontName = value };
            case "fontsize":
                double size = Number(field, value);
                return s => s with { FontSize = size };
            case "primarycolour" or "primarycolor":
                Rgba8 primary = Color(field, value);
                return s => s with { PrimaryColor = primary };
            case "secondarycolour" or "secondarycolor":
                Rgba8 secondary = Color(field, value);
                return s => s with { SecondaryColor = secondary };
            case "outlinecolour" or "outlinecolor" or "tertiarycolour" or "tertiarycolor":
                Rgba8 outline = Color(field, value);
                return s => s with { OutlineColor = outline };
            case "backcolour" or "backcolor":
                Rgba8 back = Color(field, value);
                return s => s with { BackColor = back };
            case "bold":
                bool bold = Flag(field, value);
                return s => s with { Bold = bold };
            case "italic":
                bool italic = Flag(field, value);
                return s => s with { Italic = italic };
            case "underline":
                bool underline = Flag(field, value);
                return s => s with { Underline = underline };
            case "strikeout":
                bool strikeout = Flag(field, value);
                return s => s with { Strikeout = strikeout };
            case "scalex":
                double scaleX = Number(field, value);
                return s => s with { ScaleX = scaleX };
            case "scaley":
                double scaleY = Number(field, value);
                return s => s with { ScaleY = scaleY };
            case "spacing":
                double spacing = Number(field, value, negative: true);
                return s => s with { Spacing = spacing };
            case "angle":
                double angle = Number(field, value, negative: true);
                return s => s with { Angle = angle };
            case "borderstyle":
                int border = Whole(field, value);
                return border is 1 or 3 or 4
                    ? s => s with { BorderStyle = border }
                    : throw new UsageException($"--force-style BorderStyle={value}: give 1 (outline and shadow), 3 (an opaque box) or 4.");
            case "outline":
                double width = Number(field, value);
                return s => s with { Outline = width };
            case "shadow":
                double shadow = Number(field, value, negative: true);
                return s => s with { Shadow = shadow };
            case "alignment":
                int alignment = Whole(field, value);
                return alignment is >= 1 and <= 9
                    ? s => s with { Alignment = (SubtitleAlignment)alignment }
                    : throw new UsageException($"--force-style Alignment={value}: give 1 to 9, laid out as a numeric keypad (2 is bottom centre).");
            case "marginl":
                int left = Whole(field, value);
                return s => s with { MarginLeft = left };
            case "marginr":
                int right = Whole(field, value);
                return s => s with { MarginRight = right };
            case "marginv":
                int vertical = Whole(field, value);
                return s => s with { MarginVertical = vertical };
            case "encoding":
                int encoding = Whole(field, value);
                return s => s with { Encoding = encoding };
            default:
                throw new UsageException($"--force-style '{field}' is not a style field egami-video changes; it takes {Fields}.");
        }
    }

    private static double Number(string field, string value, bool negative = false)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) && (negative || number >= 0)
            ? number
            : throw new UsageException($"--force-style {field}={value}: give a number{(negative ? string.Empty : " of 0 or more")}.");
    }

    private static int Whole(string field, string value)
    {
        return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) && number >= 0
            ? number
            : throw new UsageException($"--force-style {field}={value}: give a whole number of 0 or more.");
    }

    /// <summary>ASS's flags: -1 or 1 for on, 0 for off.</summary>
    private static bool Flag(string field, string value)
    {
        return value switch
        {
            "0" => false,
            "-1" or "1" => true,
            _ => throw new UsageException($"--force-style {field}={value}: give -1 (on) or 0 (off)."),
        };
    }

    /// <summary>An ASS color, <c>&amp;HAABBGGRR</c> or <c>&amp;HBBGGRR</c> in hex or a decimal number, with alpha 00 for opaque.</summary>
    private static Rgba8 Color(string field, string value)
    {
        ReadOnlySpan<char> v = value.AsSpan().Trim().TrimEnd('&');
        bool hex = v.StartsWith("&H", StringComparison.OrdinalIgnoreCase) || v.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!(hex
            ? uint.TryParse(v[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint n)
            : uint.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out n)))
        {
            throw new UsageException($"--force-style {field}={value}: give an ASS color, &HAABBGGRR in hex, such as &H0000FFFF for yellow.");
        }

        return new Rgba8((byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(255 - (n >> 24)));
    }
}
