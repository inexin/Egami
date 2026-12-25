using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Egami.Fonts.Type1;

// Glyph names to characters by the Adobe Glyph List Specification (version 2.9), without its clause for the Zapf Dingbats list.
internal static partial class AdobeGlyphNames
{
    private static readonly Lazy<FrozenDictionary<string, string>> s_list = new(Read);

    /// <summary>
    /// The characters a glyph name stands for, empty for a name that says none; past <paramref name="maxLength"/> characters the
    /// rest of the name is not read.
    /// </summary>
    public static string ToText(ReadOnlySpan<char> name, int maxLength = int.MaxValue)
    {
        int period = name.IndexOf('.');
        if (period >= 0)
        {
            name = name[..period];
        }

        FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> list = s_list.Value.GetAlternateLookup<ReadOnlySpan<char>>();
        // One component, as almost every name is, allocates nothing for a listed glyph.
        string text = string.Empty;
        StringBuilder? several = null;
        foreach (Range part in name.Split('_'))
        {
            ReadOnlySpan<char> component = name[part];
            string characters = list.TryGetValue(component, out string? listed) ? listed : FromNumber(component);
            if (several is not null)
            {
                several.Append(characters);
            }
            else if (text.Length == 0)
            {
                text = characters;
            }
            else if (characters.Length > 0)
            {
                several = new StringBuilder(text).Append(characters);
            }

            if ((several?.Length ?? text.Length) > maxLength)
            {
                break;
            }
        }

        return several?.ToString() ?? text;
    }

    /// <summary>The single code point a glyph name stands for, or -1 for none or several.</summary>
    public static int ToCodePoint(string name)
    {
        string text = ToText(name, 2);
        return text.Length == 1 ? text[0]
            : text.Length == 2 && char.IsSurrogatePair(text[0], text[1]) ? char.ConvertToUtf32(text[0], text[1])
            : -1;
    }

    // "uni" and groups of four uppercase hex digits, or "u" and four to six of them; surrogates are not characters.
    private static string FromNumber(ReadOnlySpan<char> name)
    {
        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length > 3 && (name.Length - 3) % 4 == 0)
        {
            Span<char> units = name.Length <= 3 + 64 ? stackalloc char[16] : new char[(name.Length - 3) / 4];
            int count = 0;
            for (int at = 3; at < name.Length; at += 4)
            {
                int unit = Hex(name.Slice(at, 4));
                if (unit < 0 || unit is >= 0xD800 and <= 0xDFFF)
                {
                    return string.Empty;
                }

                units[count++] = (char)unit;
            }

            return new string(units[..count]);
        }

        if (name.Length is >= 5 and <= 7 && name[0] == 'u')
        {
            int code = Hex(name[1..]);
            if (code is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF))
            {
                return char.ConvertFromUtf32(code);
            }
        }

        return string.Empty;
    }

    private static int Hex(ReadOnlySpan<char> digits)
    {
        foreach (char c in digits)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'A' and <= 'F')))
            {
                return -1;
            }
        }

        return int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static FrozenDictionary<string, string> Read()
    {
        var list = new Dictionary<string, string>(4300, StringComparer.Ordinal);
        foreach (Range line in Data.AsSpan().Split('\n'))
        {
            ReadOnlySpan<char> entry = Data.AsSpan()[line];
            int semicolon = entry.IndexOf(';');
            if (semicolon < 0)
            {
                continue;
            }

            ReadOnlySpan<char> codes = entry[(semicolon + 1)..];
            string text = string.Empty;
            foreach (Range code in codes.Split(' '))
            {
                text += (char)Hex(codes[code]);
            }

            list.Add(entry[..semicolon].ToString(), text);
        }

        return list.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
