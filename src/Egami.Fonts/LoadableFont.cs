using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using Egami.Fonts.Parsing;
using Egami.Fonts.Subsetting;
using Egami.Fonts.Tables;
using Egami.Fonts.Woff;

namespace Egami.Fonts;

/// <summary>A font made loadable by <see cref="LoadableFont.Make"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="loadable"/>
/// </example>
public sealed class LoadableFontResult
{
    internal LoadableFontResult(byte[] data, IReadOnlyList<string> added)
    {
        Data = data;
        Added = added;
    }

    /// <summary>Gets the font as a plain sfnt file (TrueType or OpenType), with every table of the face and those added.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>
    /// Gets what was added or changed to make the font loadable, in the order done: <c>sfnt version</c>, <c>head (from bhed)</c>,
    /// <c>EBLC (from bloc)</c>, <c>EBDT (from bdat)</c>, <c>cmap (3,1)</c> or <c>cmap (3,10)</c>, <c>name (Windows)</c>, <c>OS/2</c>
    /// and <c>post</c>, and <c>sfnt tables (from Type 1)</c> first for a Type 1 font. Empty when the face had everything a Windows loader wants.
    /// </summary>
    public IReadOnlyList<string> Added { get; }
}

/// <summary>
/// Makes a Macintosh font, or any font that lacks tables Windows and other loaders insist on, load there: it adds what the font has
/// no table for, from what the font does have, as the OpenType specification describes the tables, and writes every other table
/// as it is.
/// </summary>
/// <remarks>
/// <para>
/// Mac TrueType fonts often have a Macintosh character map only, Macintosh name records only, and no OS/2 or post table. This adds
/// a Windows Unicode character map ((3,1), and (3,10) for characters beyond the Basic Multilingual Plane) built from whichever map
/// the face reads (a Mac script's codes are decoded as <see cref="Typeface.GetGlyph(int)"/> does), Windows name records
/// ((3,1,0x409) or the font's own Windows encoding and language) for the family, style, unique, full, version and PostScript names
/// it lacks, an OS/2 table (version 1) and a post table (version 3, no glyph names). The sfnt version is made 0x00010000 where the
/// font has TrueType outlines (a Mac font's is often <c>true</c>), and an Apple bitmap-only font's <c>bhed</c>, <c>bloc</c> and
/// <c>bdat</c> tables become <c>head</c>, <c>EBLC</c> and <c>EBDT</c>, which they equal in layout. Tables the font already has are
/// never changed, and a face that needs nothing is written back as it is.
/// </para>
/// <para>
/// A Type 1 font (PFB or PFA) becomes an OpenType font: its CFF conversion with the sfnt tables around it, a character map from
/// its glyph names (Adobe Glyph List) and its encoding (U+F000 plus the code), and its own widths. It has no kerning or
/// ligatures: those are in its metrics file.
/// </para>
/// <para>The result is a single font, whether the face came from a collection, a .dfont file, a suitcase or a WOFF file.</para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="loadable"/>
/// </example>
public static partial class LoadableFont
{
    private static readonly uint s_bhed = new FontTag("bhed").Value, s_bloc = new FontTag("bloc").Value, s_bdat = new FontTag("bdat").Value,
        s_eblc = new FontTag("EBLC").Value, s_ebdt = new FontTag("EBDT").Value, s_os2 = new FontTag("OS/2").Value;

    // The bits of OS/2's ulUnicodeRange for the blocks that fonts of the Mac scripts have characters in (OpenType's OS/2, table 5).
    private static readonly (int From, int To, int Bit)[] s_unicodeRanges =
    [
        (0x0020, 0x007E, 0), (0x00A0, 0x00FF, 1), (0x0100, 0x017F, 2), (0x0180, 0x024F, 3), (0x02B0, 0x02FF, 5),
        (0x0300, 0x036F, 6), (0x0370, 0x03FF, 7), (0x0400, 0x04FF, 9), (0x0590, 0x05FF, 11), (0x0600, 0x06FF, 13),
        (0x0E00, 0x0E7F, 24), (0x1100, 0x11FF, 28), (0x2000, 0x206F, 31), (0x20A0, 0x20CF, 33), (0x2100, 0x214F, 35),
        (0x2190, 0x21FF, 37), (0x2200, 0x22FF, 38), (0x25A0, 0x25FF, 45), (0x3000, 0x303F, 48), (0x3040, 0x309F, 49),
        (0x30A0, 0x30FF, 50), (0x4E00, 0x9FFF, 59), (0xAC00, 0xD7AF, 56), (0xE000, 0xF8FF, 60), (0xFB00, 0xFB4F, 62),
        (0xFB50, 0xFDFF, 63), (0xFE70, 0xFEFF, 67), (0xFF00, 0xFFEF, 68),
    ];

    /// <summary>Makes a face loadable by Windows and other loaders. See the class remarks for what is added.</summary>
    /// <param name="face">The face; a face of a collection or of a Macintosh resource fork becomes a single font.</param>
    /// <returns>The font and what was added.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is null.</exception>
    /// <exception cref="ArgumentException">The face is a bare CFF font, which has no sfnt tables.</exception>
    /// <exception cref="LimitExceededException">The font is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="loadable"/>
    /// </example>
    public static LoadableFontResult Make(Typeface face)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (face.Container == FontFileKind.Type1)
        {
            return FromType1(face);
        }

        if (face.IsBareCff)
        {
            throw new ArgumentException("A bare CFF font has no sfnt tables to make loadable; subset it to OpenType CFF first.", nameof(face));
        }

        var tables = new SortedDictionary<uint, byte[]>();
        long total = 12 + (16L * face.Tables.Count);
        foreach (TableRecord record in face.Tables)
        {
            total += WebFontDecoder.Pad4(record.Length);
            WebFontDecoder.CheckLimit(total, face.Options.EffectiveContext.Limits.MaxTotalBytes);
            tables[record.Tag.Value] = face.FileData.Span.Slice(record.Offset, record.Length).ToArray();
        }

        var added = new List<string>();
        uint version = face.SfntVersion;
        RenameAppleBitmapTables(tables, added);
        // Embedded bitmaps beside CFF outlines leave an OpenType CFF font what it is.
        bool cff = tables.ContainsKey(Tags.Cff.Value) || tables.ContainsKey(Tags.Cff2.Value);
        bool trueType = tables.ContainsKey(Tags.Glyf.Value) || (tables.ContainsKey(s_eblc) && !cff);
        if (trueType && version != 0x00010000)
        {
            version = 0x00010000;
            added.Add("sfnt version");
        }

        var characters = new SortedDictionary<int, int>();
        face.Cmap.Enumerate((code, glyph) =>
        {
            if (IsCharacter(code))
            {
                characters.TryAdd(code, glyph);
            }
        });
        if (tables.TryGetValue(Tags.Cmap.Value, out byte[]? cmap) && WithWindowsCmap(cmap, characters) is ({ } newCmap, string made))
        {
            tables[Tags.Cmap.Value] = newCmap;
            added.Add(made);
        }

        if (WithWindowsNames(face, tables.GetValueOrDefault(Tags.Name.Value)) is { } names)
        {
            tables[Tags.Name.Value] = names;
            added.Add("name (Windows)");
        }

        byte[]? head = tables.GetValueOrDefault(Tags.Head.Value), hhea = tables.GetValueOrDefault(Tags.Hhea.Value), hmtx = tables.GetValueOrDefault(Tags.Hmtx.Value);
        if (head is { Length: >= 54 } && hhea is { Length: >= 36 } && hmtx is not null)
        {
            if (!tables.ContainsKey(s_os2))
            {
                tables[s_os2] = Os2(head, hhea, hmtx, characters);
                added.Add("OS/2");
            }

            if (!tables.ContainsKey(Tags.Post.Value))
            {
                tables[Tags.Post.Value] = Post(head, hhea, hmtx);
                added.Add("post");
            }
        }

        // SfntWriter fixes head's checkSumAdjustment in place: it gets its own copy.
        if (tables.TryGetValue(Tags.Head.Value, out byte[]? own))
        {
            tables[Tags.Head.Value] = [.. own];
        }

        return new LoadableFontResult(SfntWriter.Write(version, tables), added);
    }

    // Apple's bitmap-only fonts keep head, EBLC and EBDT as bhed, bloc and bdat; the layouts are the same.
    private static void RenameAppleBitmapTables(SortedDictionary<uint, byte[]> tables, List<string> added)
    {
        (uint From, uint To, string Note)[] renames =
        [
            (s_bhed, Tags.Head.Value, "head (from bhed)"),
            (s_bloc, s_eblc, "EBLC (from bloc)"),
            (s_bdat, s_ebdt, "EBDT (from bdat)"),
        ];
        foreach ((uint from, uint to, string note) in renames)
        {
            if (tables.Remove(from, out byte[]? data))
            {
                if (tables.TryAdd(to, data))
                {
                    added.Add(note);
                }
                else
                {
                    tables[from] = data;
                }
            }
        }
    }

    // A character a Windows character map should list: not a control, a surrogate or a noncharacter.
    private static bool IsCharacter(int code) =>
        code is >= 0x20 and <= 0x10FFFF && code is not (>= 0x7F and <= 0x9F) and not (>= 0xD800 and <= 0xDFFF) and not (>= 0xFDD0 and <= 0xFDEF)
        && (code & 0xFFFE) != 0xFFFE;

    // The cmap table with a Windows Unicode subtable added, built from the characters the face maps; null when it has a Windows
    // subtable already or maps nothing.
    private static (byte[] Table, string Made)? WithWindowsCmap(byte[] cmap, SortedDictionary<int, int> characters)
    {
        if (cmap.Length < 4 || characters.Count == 0)
        {
            return null;
        }

        // Every encoding record as stored, format 14's (variation sequences) among them, which CmapRecords leaves out.
        int count = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(2)), (cmap.Length - 4) / 8);
        var records = new List<(int Platform, int Encoding, long Offset)>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> at = cmap.AsSpan(4 + (8 * i));
            records.Add((BinaryPrimitives.ReadUInt16BigEndian(at), BinaryPrimitives.ReadUInt16BigEndian(at[2..]), BinaryPrimitives.ReadUInt32BigEndian(at[4..])));
        }

        if (records.Any(r => r.Platform == 3))
        {
            return null;
        }

        // The Basic Multilingual Plane in a format 4 subtable as (3,1) when it fits, else everything in format 12 as (3,10).
        var bmp = characters.Where(c => c.Key < 0xFFFF).ToList();
        byte[]? format4 = bmp.Count == characters.Count || bmp.Count > 0 ? Format4(bmp) : null;
        var added = new List<(int Encoding, byte[] Subtable)>();
        if (format4 is not null)
        {
            added.Add((1, format4));
        }

        if (format4 is null || bmp.Count < characters.Count)
        {
            added.Add((10, Format12(characters)));
        }

        int oldHeader = 4 + (8 * count);
        int shift = 8 * added.Count;
        var w = new ByteWriter(cmap.Length + shift + added.Sum(a => a.Subtable.Length));
        w.U16(0);
        w.U16(records.Count + added.Count);
        long end = cmap.Length + shift;
        var all = new List<(int Platform, int Encoding, long Offset)>(records);

        foreach ((int encoding, byte[] subtable) in added)
        {
            all.Add((3, encoding, end));
            end += subtable.Length;
        }

        foreach ((int platform, int encoding, long offset) in all.OrderBy(r => r.Platform).ThenBy(r => r.Encoding))
        {
            w.U16(platform);
            w.U16(encoding);
            w.U32((uint)(offset >= oldHeader && offset < cmap.Length && platform != 3 ? offset + shift : offset));
        }

        w.Bytes(cmap.AsSpan(oldHeader));
        foreach ((_, byte[] subtable) in added)
        {
            w.Bytes(subtable);
        }

        return (w.ToArray(), added[0].Encoding == 1 ? "cmap (3,1)" : "cmap (3,10)");
    }

    // A format 4 subtable: a segment for each run of consecutive characters whose glyphs are consecutive too (idDelta, no range
    // offsets), then the closing 0xFFFF; null when it would not fit the format's 16-bit length.
    private static byte[]? Format4(List<KeyValuePair<int, int>> map)
    {
        var segments = new List<(int Start, int End, int Delta)>();
        foreach ((int c, int glyph) in map)
        {
            if (segments.Count > 0 && segments[^1] is var last && c == last.End + 1 && glyph == ((c + last.Delta) & 0xFFFF))
            {
                segments[^1] = (last.Start, c, last.Delta);
            }
            else
            {
                segments.Add((c, c, (glyph - c) & 0xFFFF));
            }
        }

        segments.Add((0xFFFF, 0xFFFF, 1));
        int count = segments.Count;
        if (16 + (8 * count) > 0xFFFF)
        {
            return null;
        }

        int entrySelector = 0;
        while ((2 << entrySelector) <= count)
        {
            entrySelector++;
        }

        int searchRange = 2 * (1 << entrySelector);
        var w = new ByteWriter(16 + (8 * count));
        w.U16(4);
        w.U16(16 + (8 * count));
        w.U16(0);
        w.U16(2 * count);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((2 * count) - searchRange);
        foreach ((_, int end, _) in segments)
        {
            w.U16(end);
        }

        w.U16(0);
        foreach ((int start, _, _) in segments)
        {
            w.U16(start);
        }

        foreach ((_, _, int delta) in segments)
        {
            w.U16(delta);
        }

        for (int i = 0; i < count; i++)
        {
            w.U16(0);
        }

        return w.ToArray();
    }

    // A format 12 subtable: a group for each run of consecutive characters whose glyphs are consecutive too.
    private static byte[] Format12(SortedDictionary<int, int> map)
    {
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach ((int c, int glyph) in map)
        {
            if (groups.Count > 0 && groups[^1] is var last && c == last.End + 1 && glyph == last.Glyph + (c - last.Start))
            {
                groups[^1] = (last.Start, c, last.Glyph);
            }
            else
            {
                groups.Add((c, c, glyph));
            }
        }

        var w = new ByteWriter(16 + (12 * groups.Count));
        w.U16(12);
        w.U16(0);
        w.U32((uint)(16 + (12 * groups.Count)));
        w.U32(0);
        w.U32((uint)groups.Count);
        foreach ((int start, int end, int glyph) in groups)
        {
            w.U32((uint)start);
            w.U32((uint)end);
            w.U32((uint)glyph);
        }

        return w.ToArray();
    }

    // The most records whose table keeps its strings within a 16-bit offset, room for the added ones left.
    private const int MaxNameRecords = 5400;

    // The name table with Windows records for the names the font has none of there: the family (1), style (2), unique name (3, which
    // GDI will not do without), full name (4), version (5) and PostScript name (6), from the face's own names where it has them and
    // made up from the others where not. Every record already there is kept as stored. Null when nothing is missing.
    private static byte[]? WithWindowsNames(Typeface face, byte[]? name)
    {
        var records = new List<(int Platform, int Encoding, int Language, int Id, byte[] Text)>();

        // Records may share or overlap their bytes: each slice is copied once, and the copies stop at what 16-bit offsets reach.
        var slices = new Dictionary<(int Offset, int Length), byte[]>();
        int copied = 0;
        if (name is { Length: >= 6 })
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(2)), storage = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(4));
            for (int i = 0; i < count && 6 + (12 * (i + 1)) <= name.Length && records.Count < MaxNameRecords; i++)
            {
                int at = 6 + (12 * i);
                int language = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at + 4)), length = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at + 8)), offset = BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at + 10));

                // A language tag record (format 1, 0x8000 and up) would need its tag list; it is left out.
                if (language < 0x8000 && storage + offset + length <= name.Length)
                {
                    if (!slices.TryGetValue((offset, length), out byte[]? text))
                    {
                        if (copied + length > 2 * ushort.MaxValue)
                        {
                            continue;
                        }

                        copied += length;
                        slices[(offset, length)] = text = name.AsSpan(storage + offset, length).ToArray();
                    }

                    records.Add((BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at)), BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at + 2)), language, BinaryPrimitives.ReadUInt16BigEndian(name.AsSpan(at + 6)), text));
                }
            }
        }

        var windows = records.Where(r => r.Platform == 3).ToList();

        // The names go to the language that has most of them already, en-US first among equals: a font often starts with another
        // language that has a style name alone.
        (int windowsEncoding, int windowsLanguage) = windows.Count == 0 ? (1, 0x0409) : windows
            .GroupBy(r => (r.Encoding, r.Language))
            .OrderByDescending(g => g.Select(r => r.Id).Where(id => id is >= 1 and <= 6).Distinct().Count())
            .ThenByDescending(g => g.Key.Language == 0x0409)
            .First().Key;
        var have = windows.Where(r => r.Encoding == windowsEncoding && r.Language == windowsLanguage).Select(r => r.Id).ToHashSet();

        string family = face.Name.GetEnglish(1) ?? face.FamilyName;
        int macStyle = face.Head.MacStyle;
        string style = face.Name.GetEnglish(2) ?? (macStyle & 3) switch { 1 => "Bold", 2 => "Italic", 3 => "Bold Italic", _ => "Regular" };
        string full = face.Name.GetEnglish(4) ?? (style == "Regular" ? family : family + " " + style);
        string version = face.Name.GetEnglish(5) ?? string.Create(CultureInfo.InvariantCulture, $"Version {face.Head.FontRevision:0.000}");
        string unique = face.Name.GetEnglish(3) ?? full + ": " + version;
        string postScript = face.Name.GetEnglish(6) ?? PostScriptName(style == "Regular" ? family : family + "-" + style);
        (int Id, string Text)[] wanted = [(1, family), (2, style), (3, unique), (4, full), (5, version), (6, postScript)];
        var missing = wanted.Where(w => !have.Contains(w.Id)).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        records.AddRange(missing.Select(m => (3, windowsEncoding, windowsLanguage, m.Id, Encoding.BigEndianUnicode.GetBytes(m.Text))));
        records = [.. records.OrderBy(r => r.Platform).ThenBy(r => r.Encoding).ThenBy(r => r.Language).ThenBy(r => r.Id)];
        // Strings are written once for each record, unless together they pass what the offsets reach: then records share them, and
        // one whose string would still start past it is left out.
        bool share = records.Sum(r => (long)r.Text.Length) > ushort.MaxValue;
        var shared = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        var strings = new ByteWriter(256);
        var placed = new List<(int Platform, int Encoding, int Language, int Id, int Length, int Offset)>(records.Count);

        // Where not every string fits, the Windows ones are stored first; the records stay in their order.
        if (share)
        {
            foreach ((int platform, _, _, _, byte[] text) in records)
            {
                if (platform == 3 && !shared.ContainsKey(text) && strings.Length <= ushort.MaxValue)
                {
                    shared[text] = strings.Length;
                    strings.Bytes(text);
                }
            }
        }

        foreach ((int platform, int encoding, int language, int id, byte[] text) in records)
        {
            if (!share || !shared.TryGetValue(text, out int offset))
            {
                offset = strings.Length;
                if (offset > ushort.MaxValue)
                {
                    continue;
                }

                strings.Bytes(text);
                if (share)
                {
                    shared[text] = offset;
                }
            }

            placed.Add((platform, encoding, language, id, text.Length, offset));
        }

        var header = new ByteWriter(6 + (12 * placed.Count));
        header.U16(0);
        header.U16(placed.Count);
        header.U16(6 + (12 * placed.Count));
        foreach ((int platform, int encoding, int language, int id, int length, int offset) in placed)
        {
            header.U16(platform);
            header.U16(encoding);
            header.U16(language);
            header.U16(id);
            header.U16(length);
            header.U16(offset);
        }

        header.Bytes(strings.ToArray());
        return header.ToArray();
    }

    // A PostScript name: printable ASCII without spaces or the characters PostScript reserves, at most 63.
    private static string PostScriptName(string name) =>
        new([.. name.Where(c => c is > ' ' and < '\u007F' && "[](){}<>/%".IndexOf(c, StringComparison.Ordinal) < 0).Take(63)]);

    // OS/2 version 1 (86 bytes) from head, hhea, hmtx and the characters mapped: the average advance of the glyphs that have one;
    // weight and selection from head's macStyle; the sub- and superscript and strikeout metrics at the usual fractions of the em;
    // the Unicode ranges and code pages the characters fall in; typo metrics from hhea; the Windows ascent and descent covering
    // head's bounds and hhea's.
    private static byte[] Os2(byte[] head, byte[] hhea, byte[] hmtx, SortedDictionary<int, int> characters)
    {
        int unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18)), macStyle = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(44));
        int yMin = BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(38)), yMax = BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(42));
        int ascender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4)), descender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6)), lineGap = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(8));
        int metrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
        long sum = 0;
        int advances = 0;
        for (int i = 0; i < metrics && (4 * i) + 2 <= hmtx.Length; i++)
        {
            int advance = BinaryPrimitives.ReadUInt16BigEndian(hmtx.AsSpan(4 * i));
            if (advance > 0)
            {
                sum += advance;
                advances++;
            }
        }

        int Em(double fraction) => (int)Math.Round(unitsPerEm * fraction, MidpointRounding.AwayFromZero);
        bool bold = (macStyle & 1) != 0, italic = (macStyle & 2) != 0;
        var ranges = new uint[4];
        foreach (int c in characters.Keys)
        {
            foreach ((int from, int to, int bit) in s_unicodeRanges)
            {
                if (c >= from && c <= to)
                {
                    ranges[bit / 32] |= 1u << (bit % 32);
                }
            }
        }

        var w = new ByteWriter(86);
        w.U16(1);
        w.U16(advances == 0 ? 0 : (int)Math.Round((double)sum / advances, MidpointRounding.AwayFromZero));
        w.U16(bold ? 700 : 400);
        w.U16(5);
        w.U16(0);
        w.U16(Em(0.65));
        w.U16(Em(0.6));
        w.U16(0);
        w.U16(Em(0.075));
        w.U16(Em(0.65));
        w.U16(Em(0.6));
        w.U16(0);
        w.U16(Em(0.35));
        w.U16(Em(0.05));
        w.U16(Em(0.26));
        w.U16(0);
        for (int i = 0; i < 10; i++)
        {
            w.U8(0);
        }

        foreach (uint range in ranges)
        {
            w.U32(range);
        }

        w.Bytes("    "u8);
        w.U16((italic ? 1 : 0) | (bold ? 0x20 : 0) | (!bold && !italic ? 0x40 : 0));
        w.U16(characters.Count == 0 ? 0 : Math.Min(characters.Keys.First(), 0xFFFF));
        w.U16(characters.Count == 0 ? 0 : Math.Min(characters.Keys.Last(), 0xFFFF));
        w.U16(ascender);
        w.U16(descender);
        w.U16(lineGap);
        w.U16(Math.Max(0, Math.Max(yMax, ascender)));
        w.U16(Math.Max(0, Math.Max(-yMin, -descender)));
        w.U32(CodePages(characters));
        w.U32(0);
        return w.ToArray();
    }

    // ulCodePageRange1 for the characters: Latin 1 and the Macintosh character set (bit 29) always, the others for the scripts the
    // font has characters of.
    private static uint CodePages(SortedDictionary<int, int> characters)
    {
        uint bits = 1u << 29;
        foreach (int c in characters.Keys)
        {
            bits |= c switch
            {
                >= 0x20 and <= 0x7E => 1u << 0,
                >= 0x100 and <= 0x17F => 1u << 1,
                >= 0x400 and <= 0x4FF => 1u << 2,
                >= 0x370 and <= 0x3FF => 1u << 3,
                >= 0x590 and <= 0x5FF => 1u << 5,
                >= 0x600 and <= 0x6FF => 1u << 6,
                >= 0xE00 and <= 0xE7F => 1u << 16,
                >= 0x3040 and <= 0x30FF => 1u << 17,
                >= 0x4E00 and <= 0x9FFF => 1u << 18,
                >= 0xAC00 and <= 0xD7AF => 1u << 19,
                _ => 0u,
            };
        }

        return bits;
    }

    // post version 3 (no glyph names) from head, hhea and hmtx: upright, the underline at the usual place, fixed pitch when every
    // glyph's advance is the same.
    private static byte[] Post(byte[] head, byte[] hhea, byte[] hmtx)
    {
        int unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18));
        int metrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
        var advances = new HashSet<int>();
        for (int i = 0; i < metrics && (4 * i) + 2 <= hmtx.Length; i++)
        {
            advances.Add(BinaryPrimitives.ReadUInt16BigEndian(hmtx.AsSpan(4 * i)));
        }

        var w = new ByteWriter(32);
        w.U32(0x00030000);
        w.U32(0);
        w.U16((int)-Math.Round(unitsPerEm * 0.1, MidpointRounding.AwayFromZero));
        w.U16((int)Math.Round(unitsPerEm * 0.05, MidpointRounding.AwayFromZero));
        w.U32(advances.Count == 1 ? 1u : 0u);
        for (int i = 0; i < 4; i++)
        {
            w.U32(0);
        }

        return w.ToArray();
    }
}
