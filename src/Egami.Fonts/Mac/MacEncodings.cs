using System.Collections.Concurrent;
using System.Text;

using Egami.Fonts.Tables;

namespace Egami.Fonts.Mac;

/// <summary>
/// The Mac OS text encodings that name and character map records use, numbered as the Text Encoding Converter's base encodings
/// (<c>kTextEncodingMacRoman</c> and so on in Apple's TextCommon.h).
/// </summary>
internal enum MacEncoding
{
    Roman = 0,
    Japanese = 1,
    ChineseTraditional = 2,
    Korean = 3,
    Arabic = 4,
    Hebrew = 5,
    Greek = 6,
    Cyrillic = 7,
    Thai = 21,
    ChineseSimplified = 25,
    CentralEuropean = 29,
    Turkish = 35,
    Croatian = 36,
    Icelandic = 37,
    Romanian = 38,
    Ukrainian = 152,
}

/// <summary>
/// Which text encoding a Macintosh name record or cmap subtable uses: its encoding id is a Script Manager script code, and the
/// Roman and Cyrillic scripts have variants that the Macintosh language picks.
/// </summary>
internal static class MacScripts
{
    // Script codes whose encoding has the same number among those with tables here.
    private static readonly HashSet<int> s_sameNumber = [1, 2, 3, 4, 5, 6, 7, 21, 25, 29];

    // The Macintosh language codes of the name table (Apple's TrueType Reference Manual, "Language Codes").
    private const int Icelandic = 15, Turkish = 17, Croatian = 18, Romanian = 37, Ukrainian = 45;

    /// <summary>
    /// Gets the encoding of text in script <paramref name="script"/> (a name record's encoding id, or a cmap subtable's) in Macintosh
    /// language <paramref name="language"/>: Roman is Icelandic, Turkish, Croatian or Romanian for those languages, Cyrillic is
    /// Ukrainian for Ukrainian. Null for a script without a table here (Devanagari, Gurmukhi and the others).
    /// </summary>
    public static MacEncoding? Encoding(int script, int language) => script switch
    {
        0 => language switch
        {
            Icelandic => MacEncoding.Icelandic,
            Turkish => MacEncoding.Turkish,
            Croatian => MacEncoding.Croatian,
            Romanian => MacEncoding.Romanian,
            _ => MacEncoding.Roman,
        },
        7 when language == Ukrainian => MacEncoding.Ukrainian,
        _ when s_sameNumber.Contains(script) => (MacEncoding)script,
        _ => null,
    };
}

/// <summary>
/// The codes of one Mac OS text encoding and the Unicode they stand for, both ways: Roman is <see cref="MacRoman"/>; the others are read
/// once from .NET's Mac code pages into tables of every one- and two-byte code, with Apple's mapping where the two differ. Ported from
/// ClassicMac (the maintainer's own MIT project), which decodes every Mac script this way.
/// </summary>
internal sealed class MacCodeTable
{
    private const char Replacement = '�';

    private static readonly Dictionary<MacEncoding, int> s_codePages = new()
    {
        [MacEncoding.Japanese] = 10001,
        [MacEncoding.ChineseTraditional] = 10002,
        [MacEncoding.Korean] = 10003,
        [MacEncoding.Arabic] = 10004,
        [MacEncoding.Hebrew] = 10005,
        [MacEncoding.Greek] = 10006,
        [MacEncoding.Cyrillic] = 10007,
        [MacEncoding.ChineseSimplified] = 10008,
        [MacEncoding.Romanian] = 10010,
        [MacEncoding.Ukrainian] = 10017,
        [MacEncoding.Thai] = 10021,
        [MacEncoding.CentralEuropean] = 10029,
        [MacEncoding.Icelandic] = 10079,
        [MacEncoding.Turkish] = 10081,
        [MacEncoding.Croatian] = 10082,
    };

    private static readonly ConcurrentDictionary<MacEncoding, MacCodeTable> s_tables = new();

    private readonly bool _roman;
    private readonly string?[] _single = new string?[256];
    private readonly bool[] _lead = new bool[256];
    private readonly Dictionary<int, string> _double = [];
    private readonly Dictionary<int, int> _reverse = [];

    private MacCodeTable(bool roman)
    {
        _roman = roman;
    }

    /// <summary>Gets the table of an encoding, built on first use.</summary>
    public static MacCodeTable For(MacEncoding encoding) => s_tables.GetOrAdd(encoding, Build);

    /// <summary>
    /// Decodes the bytes of a name. A code the encoding does not define, and a lead byte without a valid second byte, become U+FFFD; the
    /// byte after such a lead byte is read on its own.
    /// </summary>
    public string Decode(ReadOnlySpan<byte> bytes)
    {
        if (_roman)
        {
            return MacRoman.Decode(bytes);
        }

        var text = new StringBuilder(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (_lead[b])
            {
                if (i + 1 < bytes.Length && _double.TryGetValue((b << 8) | bytes[i + 1], out string? pair))
                {
                    text.Append(pair);
                    i++;
                }
                else
                {
                    text.Append(Replacement);
                }

                continue;
            }

            text.Append(_single[b] ?? "�");
        }

        return text.ToString();
    }

    /// <summary>Gets the code point a code stands for, or -1 when the code is undefined or stands for more than one character.</summary>
    /// <param name="code">A byte, or a lead byte and a trail byte as <c>lead &lt;&lt; 8 | trail</c>.</param>
    public int CodePointOf(int code)
    {
        if (_roman)
        {
            return (uint)code < 256 ? MacRoman.ToChar((byte)code) : -1;
        }

        string? text = (uint)code < 256 ? _single[code] : _double.GetValueOrDefault(code);
        return SingleCodePoint(text);
    }

    /// <summary>Gets the code that stands for a code point, a byte or a lead and trail byte as <c>lead &lt;&lt; 8 | trail</c>, or -1 when there is none.</summary>
    public int CodeOf(int codePoint) => _roman ? MacRoman.FromCodePoint(codePoint) : _reverse.GetValueOrDefault(codePoint, -1);

    private static int SingleCodePoint(string? text)
    {
        if (text is null || text.Length == 0 || text[0] == Replacement)
        {
            return -1;
        }

        if (char.IsHighSurrogate(text[0]) && text.Length == 2 && char.IsLowSurrogate(text[1]))
        {
            return char.ConvertToUtf32(text[0], text[1]);
        }

        return text.Length == 1 ? text[0] : -1;
    }

    // Every code of the code page: a byte the decoder holds back is a lead byte, and each of its pairs is tried; a code the code page
    // refuses is undefined.
    private static MacCodeTable Build(MacEncoding encoding)
    {
        if (encoding == MacEncoding.Roman)
        {
            return new MacCodeTable(roman: true);
        }

        Encoding codePage = CodePagesEncodingProvider.Instance.GetEncoding(s_codePages[encoding], EncoderFallback.ReplacementFallback, new DecoderReplacementFallback("�"))
            ?? throw new InvalidOperationException($"The code page of Mac encoding {encoding} is not available.");
        var table = new MacCodeTable(roman: false);
        Span<byte> one = stackalloc byte[1];
        Span<char> chars = stackalloc char[4];
        for (int b = 0; b < 256; b++)
        {
            one[0] = (byte)b;
            Decoder decoder = codePage.GetDecoder();
            int count = decoder.GetChars(one, chars, flush: false);
            if (count == 0)
            {
                table._lead[b] = true;
            }
            else
            {
                string text = new(chars[..count]);
                table._single[b] = text.Contains(Replacement, StringComparison.Ordinal) ? null : text;
            }
        }

        Span<byte> two = stackalloc byte[2];
        for (int lead = 0; lead < 256; lead++)
        {
            if (!table._lead[lead])
            {
                continue;
            }

            for (int trail = 0; trail < 256; trail++)
            {
                two[0] = (byte)lead;
                two[1] = (byte)trail;
                string text = codePage.GetString(two);

                // A pair the code page refuses decodes as U+FFFD, followed by the trail byte's own text.
                if (text.Length is 1 or 2 && !text.Contains(Replacement, StringComparison.Ordinal))
                {
                    table._double[(lead << 8) | trail] = text;
                }
            }
        }

        // Apple's mapping where it differs: a two-byte code makes its first byte a lead byte; a one-byte code is a character of its own.
        foreach ((int code, string text) in MacEncodingCorrections.All.GetValueOrDefault(encoding, []))
        {
            if (code > 0xFF)
            {
                table._lead[code >> 8] = true;
                table._double[code] = text;
            }
            else
            {
                table._lead[code] = false;
                table._single[code] = text;
            }
        }

        for (int code = 0; code < 256; code++)
        {
            if (SingleCodePoint(table._single[code]) is int codePoint and >= 0)
            {
                table._reverse.TryAdd(codePoint, code);
            }
        }

        foreach ((int code, string text) in table._double.OrderBy(p => p.Key))
        {
            if (SingleCodePoint(text) is int codePoint and >= 0)
            {
                table._reverse.TryAdd(codePoint, code);
            }
        }

        return table;
    }
}
