using System.Collections;
using System.Text.Json;

using Egami.Fonts;
using Egami.Fonts.TeX;

namespace Egami.Cli.Commands;

/// <summary>One fact of a TeX or Type 1 font file: its JSON name, its name in text, and its value.</summary>
internal readonly record struct Fact(string Name, string Label, object? Value);

/// <summary>What <c>egami font info</c> says of a TeX or Type 1 font file.</summary>
internal sealed record TexReport(string Path, string Kind, string What, int Bytes, List<Fact> Facts);

/// <summary>
/// <c>egami font info</c> for the files of TeX: TFM metrics, VF virtual fonts, PK and GF bitmaps, encoding and map files, and
/// Type 1 fonts (PFB, PFA).
/// </summary>
internal static class TexFontInfo
{
    // Lists longer than this are cut in text; JSON has them whole.
    private const int Shown = 10;

    /// <summary>The kind of a TeX or Type 1 file by its name, or for the files that say it, by its first bytes; else null.</summary>
    public static string? KindOf(string? path, ReadOnlySpan<byte> data)
    {
        string extension = path is null ? string.Empty : Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".tfm" => "tfm",
            ".enc" => "enc",
            ".map" => "map",
            _ when data is [247, 202, ..] => "vf",
            _ when data is [247, 89, ..] => "pk",
            _ when data is [247, 131, ..] => "gf",
            _ when extension == ".vf" => "vf",
            _ when extension.EndsWith("pk", StringComparison.Ordinal) && extension != ".apk" => "pk",
            _ when extension.EndsWith("gf", StringComparison.Ordinal) => "gf",
            _ when FontLoader.Probe(data).Kind == FontFileKind.Type1 => "type1",
            _ => null,
        };
    }

    /// <summary>Reads one file.</summary>
    public static TexReport Read(string display, string kind, ReadOnlyMemory<byte> data, FontLoadOptions options)
    {
        (string what, List<Fact> facts) = kind switch
        {
            "tfm" => ("TeX font metrics", Metrics(TexFontMetrics.Load(data.Span, options))),
            "vf" => ("TeX virtual font", Virtual(VirtualFont.Load(data.Span, options))),
            "pk" => ("TeX packed bitmap font", Bitmap(TexBitmapFont.Load(data.Span, options))),
            "gf" => ("TeX generic bitmap font", Bitmap(TexBitmapFont.Load(data.Span, options))),
            "enc" => ("font encoding", Encoding(TexEncoding.Load(data.Span, options))),
            "map" => ("font map", Map(TexFontMap.Load(data.Span, options))),
            _ => ("Type 1 font", Type1(Type1Font.Load(data.Span, options))),
        };
        return new TexReport(display, kind, what, data.Length, facts);
    }

    /// <summary>What a TeX installation has for a font of it, ahead of the metrics.</summary>
    public static List<Fact> Installed(TexFont font) =>
    [
        new("fontKind", "font", font.Kind.ToString()),
        new("fontFile", "font file", font.Path),
        new("mapPostScriptName", "map name", font.MapEntry?.PostScriptName),
        new("encodingFile", "encoding file", font.MapEntry?.EncodingFile),
    ];

    private static List<Fact> Metrics(TexFontMetrics metrics)
    {
        byte[] codes = [.. Enumerable.Range(0, 256).Where(c => metrics.HasCharacter((byte)c)).Select(c => (byte)c)];
        int ligatures = 0, kerns = 0;
        // A pair is read from the first rule the left character's program has for the right one: shaping every pair would
        // walk long programs and ligature chains over and over.
        foreach (byte left in codes)
        {
            foreach ((int next, TexLigKernRule rule) in metrics.Rules(left))
            {
                if (next > byte.MaxValue || !metrics.HasCharacter((byte)next))
                {
                    continue;
                }

                if (rule.IsKern)
                {
                    kerns += rule.Kern != 0 ? 1 : 0;
                }
                else if (!(rule.Op == 5 && rule.Character == left) && !(rule.Op == 6 && rule.Character == next))
                {
                    // Those two put in the character that is there already and move past it: the pair stays.
                    ligatures++;
                }
            }
        }

        return
        [
            new("designSize", "design size (pt)", metrics.DesignSize.Value),
            new("checksum", "checksum", metrics.Checksum),
            new("codingScheme", "coding scheme", metrics.CodingScheme),
            new("family", "family", metrics.FamilyName),
            new("fontType", "type", metrics.FontType.ToString()),
            new("characters", "characters", codes.Length),
            new("firstCode", "first code", metrics.FirstCode),
            new("lastCode", "last code", metrics.LastCode),
            new("ligaturePairs", "ligature pairs", ligatures),
            new("kernPairs", "kern pairs", kerns),
            new("boundaryCharacter", "boundary character", metrics.BoundaryCharacter is byte b ? (int)b : null),
            new("slant", "slant", metrics.Slant.Value),
            new("space", "space (em)", metrics.Space.Value),
            new("xHeight", "x-height (em)", metrics.XHeight.Value),
            new("quad", "quad (em)", metrics.Quad.Value),
        ];
    }

    private static List<Fact> Virtual(VirtualFont font) =>
    [
        new("comment", "comment", font.Comment),
        new("designSize", "design size (pt)", font.DesignSize.Value),
        new("checksum", "checksum", font.Checksum),
        new("characters", "characters", font.CharacterCodes.Count),
        new("fonts", "fonts used", font.Fonts.Select(f => new List<Fact>
        {
            new("number", "number", f.Number),
            new("name", "name", f.Name),
            new("scale", "scale", f.Scale.Value),
            new("designSize", "design size (pt)", f.DesignSize.Value),
        }).ToList()),
    ];

    private static List<Fact> Bitmap(TexBitmapFont font) =>
    [
        new("comment", "comment", font.Comment),
        new("designSize", "design size (pt)", font.DesignSize.Value),
        new("checksum", "checksum", font.Checksum),
        new("horizontalDpi", "horizontal dpi", Math.Round(font.HorizontalDpi, 2)),
        new("verticalDpi", "vertical dpi", Math.Round(font.VerticalDpi, 2)),
        new("glyphs", "glyphs", font.CharacterCodes.Count),
        new("specials", "specials", font.Specials.Count),
    ];

    private static List<Fact> Encoding(TexEncoding encoding) =>
    [
        new("encodingName", "name", encoding.Name),
        new("namedCodes", "codes with glyphs", encoding.Glyphs.Count(g => g != ".notdef")),
        new("glyphNames", "glyph names", encoding.Glyphs.ToList()),
    ];

    private static List<Fact> Map(TexFontMap map) =>
    [
        new("entries", "entries", map.Entries.Count),
        new("fonts", "fonts", map.Entries.Select(e => new List<Fact>
        {
            new("tfmName", "TFM", e.TfmName),
            new("postScriptName", "name", e.PostScriptName),
            new("fontFile", "font file", e.FontFile),
            new("encodingFile", "encoding file", e.EncodingFile),
            new("slant", "slant", e.Slant),
            new("extend", "extend", e.Extend),
        }).ToList()),
    ];

    private static List<Fact> Type1(Type1Font font) =>
    [
        new("fontName", "name", font.FontName),
        new("fullName", "full name", font.FullName),
        new("family", "family", font.FamilyName),
        new("weight", "weight", font.Weight),
        new("italicAngle", "italic angle", font.ItalicAngle),
        new("fixedPitch", "fixed pitch", font.IsFixedPitch),
        new("glyphs", "glyphs", font.GlyphNames.Count),
        new("standardEncoding", "standard encoding", font.UsesStandardEncoding),
        new("glyphNames", "glyph names", font.GlyphNames.ToList()),
    ];

    public static void WriteText(TextWriter output, TexReport report)
    {
        output.WriteLine($"{report.Path}: {report.What}, {report.Bytes:N0} bytes");
        foreach (Fact fact in report.Facts)
        {
            switch (fact.Value)
            {
                case null:
                    break;
                case List<List<Fact>> rows:
                    output.WriteLine($"  {fact.Label}: {rows.Count:N0}");
                    foreach (List<Fact> row in rows.Take(Shown))
                    {
                        output.WriteLine($"    {string.Join(", ", row.Where(f => f.Value is not null).Select(f => $"{f.Label} {Text(f.Value!)}"))}");
                    }

                    More(output, rows.Count);
                    break;
                case List<string> names:
                    output.WriteLine($"  {fact.Label}: {string.Join(" ", names.Where(n => n != ".notdef").Take(Shown).Select(CredentialsCommands.Safe))}{(names.Count(n => n != ".notdef") > Shown ? " ..." : string.Empty)}");
                    break;
                default:
                    output.WriteLine($"  {fact.Label}: {Text(fact.Value)}");
                    break;
            }
        }

        static void More(TextWriter output, int count)
        {
            if (count > Shown)
            {
                output.WriteLine($"    and {count - Shown:N0} more (--json lists all)");
            }
        }

        static string Text(object value) => value is bool flag ? (flag ? "yes" : "no") : value is double number
            ? number.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)
            : CredentialsCommands.Safe(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!.ReplaceLineEndings(" "));
    }

    public static void WriteJson(Utf8JsonWriter writer, TexReport report)
    {
        writer.WriteStartObject();
        writer.WriteString("path", report.Path);
        writer.WriteString("container", report.Kind);
        writer.WriteNumber("bytes", report.Bytes);
        writer.WritePropertyName("tex");
        WriteValue(writer, report.Facts);
        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case List<Fact> facts:
                writer.WriteStartObject();
                foreach (Fact fact in facts)
                {
                    writer.WritePropertyName(fact.Name);
                    WriteValue(writer, fact.Value);
                }

                writer.WriteEndObject();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case IEnumerable items:
                writer.WriteStartArray();
                foreach (object? item in items)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                break;
            case double number:
                writer.WriteNumberValue(number);
                break;
            default:
                writer.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
        }
    }
}
