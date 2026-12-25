using System.Text;

using Egami.Fonts.Mac;
using Egami.Fonts.Parsing;

namespace Egami.Fonts.Tables;

/// <summary>The naming table ('name'), decoded into strings once.</summary>
internal sealed class NameTable
{
    public static readonly NameTable Empty = new([]);

    public NameTable(FontNameRecord[] records)
    {
        Records = records;
    }

    public FontNameRecord[] Records { get; }

    // Each id's English value, built for tables too long to search for every id asked.
    private Dictionary<int, string>? _english;

    /// <summary>
    /// Returns the English value of <paramref name="nameId"/>: Windows US English first, then any Windows English, then Mac English,
    /// then Unicode platform, then the first record of that id; <see langword="null"/> when there is none.
    /// </summary>
    public string? GetEnglish(int nameId)
    {
        if (Records.Length > 256)
        {
            Dictionary<int, string> english = Volatile.Read(ref _english) ?? Index();
            return english.GetValueOrDefault(nameId);
        }

        FontNameRecord? best = null;
        int bestRank = int.MaxValue;
        foreach (FontNameRecord record in Records)
        {
            if (record.NameId != nameId || record.Value.Length == 0)
            {
                continue;
            }

            int rank = Rank(record);
            if (rank < bestRank)
            {
                best = record;
                bestRank = rank;
            }
        }

        return best?.Value;
    }

    private static int Rank(FontNameRecord record) => record switch
    {
        { PlatformId: 3, LanguageId: 0x409 } => 0,
        { PlatformId: 3 } when (record.LanguageId & 0x3FF) == 0x09 => 1,
        { PlatformId: 1, EncodingId: 0, LanguageId: 0 } => 2,
        { PlatformId: 0 } => 3,
        _ => 4,
    };

    private Dictionary<int, string> Index()
    {
        var best = new Dictionary<int, (int Rank, string Value)>();
        foreach (FontNameRecord record in Records)
        {
            int rank = Rank(record);
            if (record.Value.Length != 0 && (!best.TryGetValue(record.NameId, out var held) || rank < held.Rank))
            {
                best[record.NameId] = (rank, record.Value);
            }
        }

        var english = best.ToDictionary(p => p.Key, p => p.Value.Value);
        Volatile.Write(ref _english, english);
        return english;
    }

    public static NameTable Read(ReadOnlySpan<byte> data, long offset)
    {
        var r = new FontReader(data, offset);
        ushort version = r.ReadUInt16();
        int count = r.ReadUInt16();
        int storage = r.ReadUInt16();
        var records = new List<FontNameRecord>(count);

        // Records may share their bytes. Once more has been decoded than the table holds, strings are shared by where they lie,
        // and the total stops at four tables' worth.
        long decoded = 0, maxDecoded = (4L * data.Length) + 65536;
        Dictionary<(int Encoding, int Offset, int Length), string?>? shared = null;
        for (int i = 0; i < count; i++)
        {
            ushort platform = r.ReadUInt16();
            ushort encoding = r.ReadUInt16();
            ushort language = r.ReadUInt16();
            ushort nameId = r.ReadUInt16();
            int length = r.ReadUInt16();
            int stringOffset = r.ReadUInt16();
            if (storage + stringOffset + length > data.Length)
            {
                // A record pointing past the table is dropped; the rest still read.
                continue;
            }

            string? value = null;
            (int, int, int) key = (Decoder(platform, encoding, language), stringOffset, length);
            if (shared is null || !shared.TryGetValue(key, out value))
            {
                if (decoded + length > maxDecoded)
                {
                    continue;
                }

                value = Decode(platform, encoding, language, data.Slice(storage + stringOffset, length));
                decoded += value is null ? 0 : length;
                if (decoded > data.Length)
                {
                    (shared ??= [])[key] = value;
                }
            }

            if (value is not null)
            {
                records.Add(new FontNameRecord(nameId, platform, encoding, language, value));
            }
        }

        _ = version;
        return new NameTable([.. records]);
    }

    // Which decoder a record's bytes go through: -1 for UTF-16BE, a MacEncoding, or -2 for none.
    private static int Decoder(int platform, int encoding, int language) =>
        platform == 0 || (platform == 3 && encoding is 0 or 1 or 10) ? -1
        : platform == 1 && MacScripts.Encoding(encoding, language) is MacEncoding mac ? (int)mac
        : -2;

    /// <summary>
    /// Decodes one name string: UTF-16BE for the Unicode and Windows platforms, and for the Macintosh platform the Mac OS encoding of
    /// its script and language (Roman, Japanese, Chinese, Korean, Arabic, Hebrew, Greek, Cyrillic, Thai, Central European and the
    /// Roman and Cyrillic variants); a Macintosh script without a table, and the other platforms, are skipped.
    /// </summary>
    private static string? Decode(int platform, int encoding, int language, ReadOnlySpan<byte> bytes)
    {
        int decoder = Decoder(platform, encoding, language);
        return decoder switch
        {
            -1 => Encoding.BigEndianUnicode.GetString(bytes[..(bytes.Length & ~1)]),
            -2 => null,
            _ => MacCodeTable.For((MacEncoding)decoder).Decode(bytes),
        };
    }
}

/// <summary>The Mac OS Roman character set, used by Mac name records and (1,0) cmap subtables.</summary>
internal static class MacRoman
{
    private const string High =
        "ÄÅÇÉÑÖÜáàâäãåçéè" +
        "êëíìîïñóòôöõúùûü" +
        "†°¢£§•¶ß®©™´¨≠ÆØ" +
        "∞±≤≥¥µ∂∑∏π∫ªºΩæø" +
        "¿¡¬√ƒ≈∆«»… ÀÃÕŒœ" +
        "–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ" +
        "‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ" +
        "ÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        return string.Create(bytes.Length, bytes.ToArray(), static (chars, data) =>
        {
            for (int i = 0; i < data.Length; i++)
            {
                chars[i] = ToChar(data[i]);
            }
        });
    }

    public static char ToChar(byte b) => b < 0x80 ? (char)b : High[b - 0x80];

    /// <summary>Returns the Mac Roman byte for <paramref name="codePoint"/>, or -1 when Mac Roman has none.</summary>
    public static int FromCodePoint(int codePoint)
    {
        if (codePoint < 0x80)
        {
            return codePoint;
        }

        int index = codePoint <= 0xFFFF ? High.IndexOf((char)codePoint, StringComparison.Ordinal) : -1;
        return index < 0 ? -1 : 0x80 + index;
    }
}
