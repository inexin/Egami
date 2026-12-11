using System.Buffers.Binary;
using System.Text;

using Egami.Fonts.Mac;

namespace Egami.Fonts.Tests;

/// <summary>
/// Macintosh scripts in name records and cmap subtables: the encodings of the Japanese, Chinese, Korean, Arabic, Hebrew, Greek,
/// Cyrillic, Thai and Central European scripts and the Roman and Cyrillic variants, checked against .NET's Mac code pages and Apple's
/// mapping where the two differ.
/// </summary>
public class MacScriptTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 15, 37)]
    [InlineData(0, 17, 35)]
    [InlineData(0, 18, 36)]
    [InlineData(0, 37, 38)]
    [InlineData(1, 11, 1)]
    [InlineData(2, 19, 2)]
    [InlineData(3, 23, 3)]
    [InlineData(4, 12, 4)]
    [InlineData(5, 10, 5)]
    [InlineData(6, 14, 6)]
    [InlineData(7, 32, 7)]
    [InlineData(7, 45, 152)]
    [InlineData(21, 22, 21)]
    [InlineData(25, 33, 25)]
    [InlineData(29, 25, 29)]
    public void ScriptAndLanguagePickTheEncoding(int script, int language, int expected) =>
        Assert.Equal((MacEncoding)expected, MacScripts.Encoding(script, language));

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(20)]
    [InlineData(31)]
    public void ScriptsWithoutATableHaveNone(int script) => Assert.Null(MacScripts.Encoding(script, 0));

    [Theory]
    [InlineData(1, "日本語のフォント")]
    [InlineData(2, "中文字型")]
    [InlineData(25, "中文字体")]
    [InlineData(3, "한글 글꼴")]
    [InlineData(7, "Привет, мир")]
    [InlineData(6, "Ελληνικά")]
    [InlineData(5, "שלום")]
    [InlineData(4, "مرحبا")]
    [InlineData(21, "สวัสดี")]
    [InlineData(29, "Žluťoučký kůň")]
    [InlineData(35, "Işık ğüşöç")]
    [InlineData(37, "Þórður")]
    public void NamesDecodeLikeTheirCodePage(int number, string text)
    {
        var encoding = (MacEncoding)number;
        byte[] bytes = CodePagesEncodingProvider.Instance.GetEncoding(CodePage(encoding))!.GetBytes(text);
        Assert.Equal(text, MacCodeTable.For(encoding).Decode(bytes));
    }

    [Fact]
    public void AppleMappingBeatsTheCodePageWhereTheyDiffer()
    {
        // Mac OS Japanese: 0x5C is the yen sign, 0x80 the backslash, and 0x815C an em dash (Shift-JIS has the horizontal bar).
        MacCodeTable japanese = MacCodeTable.For(MacEncoding.Japanese);
        Assert.Equal("¥\\", japanese.Decode([0x5C, 0x80]));
        Assert.Equal("—", japanese.Decode([0x81, 0x5C]));

        // The variants differ from Roman where their letters sit.
        Assert.Equal("ﬁ", MacCodeTable.For(MacEncoding.Roman).Decode([0xDE]));
        Assert.Equal("Þ", MacCodeTable.For(MacEncoding.Icelandic).Decode([0xDE]));

        MacCodeTable cyrillic = MacCodeTable.For(MacEncoding.Cyrillic), ukrainian = MacCodeTable.For(MacEncoding.Ukrainian);
        Assert.Contains(Enumerable.Range(0x80, 0x80), b => cyrillic.CodePointOf(b) != ukrainian.CodePointOf(b));
    }

    [Fact]
    public void UndefinedCodesAndBrokenPairsDecodeAsReplacementCharacters()
    {
        MacCodeTable japanese = MacCodeTable.For(MacEncoding.Japanese);

        // A lead byte at the end, and one followed by a byte that is no trail byte (which is then read on its own).
        Assert.Equal("a�", japanese.Decode([0x61, 0x93]));
        Assert.Equal("\uFFFD ", japanese.Decode([0x93, 0x20]));
        Assert.Equal(string.Empty, japanese.Decode([]));
    }

    [Fact]
    public void CodesAndCodePointsGoBothWays()
    {
        MacCodeTable japanese = MacCodeTable.For(MacEncoding.Japanese);
        Assert.Equal(0x93FA, japanese.CodeOf('日'));
        Assert.Equal('日', japanese.CodePointOf(0x93FA));
        Assert.Equal(0xB1, japanese.CodeOf(0xFF71));
        Assert.Equal(0xFF71, japanese.CodePointOf(0xB1));
        Assert.Equal(-1, japanese.CodeOf(0x1F600));
        Assert.Equal(-1, japanese.CodePointOf(0x9300));

        // Roman is the Mac Roman of old.
        MacCodeTable roman = MacCodeTable.For(MacEncoding.Roman);
        Assert.Equal(0x8A, roman.CodeOf('ä'));
        Assert.Equal('ä', roman.CodePointOf(0x8A));
        Assert.Equal(-1, roman.CodeOf('日'));
        Assert.Equal(-1, roman.CodePointOf(0x100));
    }

    [Fact]
    public void ARandomByteStringNeverThrows()
    {
        var random = new Random(1984);
        foreach (MacEncoding encoding in Enum.GetValues<MacEncoding>())
        {
            MacCodeTable table = MacCodeTable.For(encoding);
            for (int round = 0; round < 50; round++)
            {
                byte[] bytes = new byte[random.Next(0, 40)];
                random.NextBytes(bytes);
                _ = table.Decode(bytes);
            }

            for (int code = -5; code < 0x10000; code += 7)
            {
                _ = table.CodePointOf(code);
            }

            foreach (int cp in new[] { -1, 0, 0x41, 0x3042, 0x10FFFF, 0x110000 })
            {
                _ = table.CodeOf(cp);
            }
        }
    }

    [Fact]
    public void NameRecordsOfEveryScriptDecode()
    {
        byte[] japanese = CodePagesEncodingProvider.Instance.GetEncoding(10001)!.GetBytes("日本語");
        byte[] cyrillic = CodePagesEncodingProvider.Instance.GetEncoding(10007)!.GetBytes("Привет");
        byte[] korean = CodePagesEncodingProvider.Instance.GetEncoding(10003)!.GetBytes("한글");
        byte[] font = TestFonts.Bytes("NotoSans-Regular.ttf");

        // Only Macintosh records: (1,1) Japanese, (1,7) Russian, (1,3) Korean, (1,9) Devanagari (no table, skipped).
        font = WithTable(font, "name", NameTable(
            (1, 1, 11, 1, japanese), (1, 7, 32, 4, cyrillic), (1, 3, 23, 16, korean), (1, 9, 21, 1, "ignored"u8.ToArray())));
        Typeface face = Typeface.FromMemory(font);

        IReadOnlyList<FontNameRecord> names = face.GetNames();
        Assert.Equal(3, names.Count);
        Assert.Contains(names, n => (n.NameId, n.PlatformId, n.EncodingId, n.LanguageId, n.Value) == (1, 1, 1, 11, "日本語"));
        Assert.Contains(names, n => (n.NameId, n.PlatformId, n.EncodingId, n.LanguageId, n.Value) == (4, 1, 7, 32, "Привет"));
        Assert.Contains(names, n => (n.NameId, n.PlatformId, n.EncodingId, n.LanguageId, n.Value) == (16, 1, 3, 23, "한글"));
        Assert.Equal("한글", face.FamilyName);
        Assert.Equal("Привет", face.FullName);
    }

    [Fact]
    public void ANameRecordsLanguageChoosesTheRomanVariant()
    {
        byte[] font = WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "name", NameTable((1, 0, 15, 1, [0xDE, 0x61]), (1, 0, 0, 4, [0xDE, 0x61])));
        IReadOnlyList<FontNameRecord> names = Typeface.FromMemory(font).GetNames();
        Assert.Equal("Þa", names.Single(n => n.LanguageId == 15).Value);
        Assert.Equal("ﬁa", names.Single(n => n.LanguageId == 0).Value);
    }

    [Fact]
    public void AJapaneseMacCmapReachesGlyphsByUnicode()
    {
        Typeface source = TestFonts.Load("NotoSans-Regular.ttf");
        ushort a = source.GetGlyph('A'), b = source.GetGlyph('B');

        // Format 2 as Mac Japanese fonts store it: one-byte codes through sub-header 0, 0x93 as a lead byte whose sub-header maps
        // 0xFA (日) to B; the half-width katakana 0xB1 (ｱ) maps to A and 0x41 to A through sub-header 0 as well.
        byte[] cmap = Cmap((1, 1, Format2Japanese(oneByte: new() { [0x41] = a, [0xB1] = a }, lead: 0x93, first: 0xFA, glyph: b)));
        Typeface face = Typeface.FromMemory(WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", cmap));

        Assert.Equal(a, face.GetGlyph('A'));
        Assert.Equal(a, face.GetGlyph(0xFF71));
        Assert.Equal(b, face.GetGlyph('日'));
        Assert.Equal(0, face.GetGlyph('本'));
        Assert.Equal(0, face.GetGlyph(0x1F600));

        var mapped = new List<(int, int)>();
        face.Cmap.Enumerate((cp, glyph) => mapped.Add((cp, glyph)));
        Assert.Equal([(0x41, a), (0x65E5, b), (0xFF71, a)], mapped);
        Assert.Equal(b, face.Cmap.MapStored('日'));
        Assert.Equal(0, face.Cmap.MapStored('本'));
    }

    [Fact]
    public void ARomanSubtableStillWorksAndAScriptsOwnSubtableIsPreferredToIt()
    {
        Typeface source = TestFonts.Load("NotoSans-Regular.ttf");
        ushort a = source.GetGlyph('A'), b = source.GetGlyph('B');
        byte[] roman = Format0((0x41, a), (0x8A, b));
        byte[] cyrillic = Format0((0x41, a), (0x8F, b));

        // Roman alone: Mac Roman's ä (0x8A).
        Typeface plain = Typeface.FromMemory(WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", Cmap((1, 0, roman))));
        Assert.Equal(b, plain.GetGlyph('ä'));
        Assert.Equal(0, plain.GetGlyph('П'));

        // A Cyrillic subtable beside it wins: 0x8F is П (U+041F) there.
        Typeface both = Typeface.FromMemory(WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", Cmap((1, 0, roman), (1, 7, cyrillic))));
        Assert.Equal(b, both.GetGlyph('П'));
        Assert.Equal(0, both.GetGlyph('ä'));
        Assert.Equal(a, both.GetGlyph('A'));

        // A subtable of a script without a table is not used.
        Typeface none = Typeface.FromMemory(WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", Cmap((1, 9, Format0((0x41, a))))));
        Assert.Equal(0, none.GetGlyph('A'));
    }

    [Fact]
    public void DamagedMacSubtablesNeverThrowAnythingButEgamiExceptions()
    {
        Typeface source = TestFonts.Load("NotoSans-Regular.ttf");
        byte[] cmap = Cmap((1, 1, Format2Japanese(new() { [0x41] = source.GetGlyph('A') }, 0x93, 0xFA, source.GetGlyph('B'))), (1, 0, Format0((0x41, 1))));
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            byte[] damaged = [.. cmap];
            for (int i = random.Next(1, 8); i > 0; i--)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                Typeface face = Typeface.FromMemory(WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "cmap", damaged));
                _ = face.GetGlyph('A');
                _ = face.GetGlyph('日');
                face.Cmap.Enumerate((_, _) => { });
                face.Cmap.EnumerateRanges((_, _, _, _) => { });
            }
            catch (EgamiException)
            {
            }
        }
    }

    private static int CodePage(MacEncoding encoding) => encoding switch
    {
        MacEncoding.Japanese => 10001,
        MacEncoding.ChineseTraditional => 10002,
        MacEncoding.Korean => 10003,
        MacEncoding.Arabic => 10004,
        MacEncoding.Hebrew => 10005,
        MacEncoding.Greek => 10006,
        MacEncoding.Cyrillic => 10007,
        MacEncoding.ChineseSimplified => 10008,
        MacEncoding.Thai => 10021,
        MacEncoding.CentralEuropean => 10029,
        MacEncoding.Icelandic => 10079,
        MacEncoding.Turkish => 10081,
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    // A name table from (platform, encoding, language, name id, bytes) records.
    private static byte[] NameTable(params (int Platform, int Encoding, int Language, int Id, byte[] Bytes)[] records)
    {
        var storage = new List<byte>();
        var header = new List<byte> { 0, 0 };
        static void U16(List<byte> to, int v) => to.AddRange([(byte)(v >> 8), (byte)v]);
        U16(header, records.Length);
        U16(header, 6 + (12 * records.Length));
        foreach ((int platform, int encoding, int language, int id, byte[] bytes) in records)
        {
            U16(header, platform);
            U16(header, encoding);
            U16(header, language);
            U16(header, id);
            U16(header, bytes.Length);
            U16(header, storage.Count);
            storage.AddRange(bytes);
        }

        return [.. header, .. storage];
    }

    private static byte[] Format0(params (int Code, int Glyph)[] map)
    {
        byte[] table = new byte[262];
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), 262);
        foreach ((int code, int glyph) in map)
        {
            table[6 + code] = (byte)glyph;
        }

        return table;
    }

    // Format 2 with sub-header 0 for one-byte codes and sub-header 1 for the second byte of the one lead byte.
    private static byte[] Format2Japanese(Dictionary<int, ushort> oneByte, int lead, int first, ushort glyph)
    {
        const int headersAt = 6 + 512, glyphsAt = headersAt + 16;
        byte[] table = new byte[glyphsAt + 512 + 2];
        BinaryPrimitives.WriteUInt16BigEndian(table, 2);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)table.Length);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6 + (2 * lead)), 8);

        // Sub-header 0: all 256 one-byte codes, glyphs at glyphsAt. Sub-header 1: one code, after them.
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(headersAt + 2), 256);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(headersAt + 6), (ushort)(glyphsAt - (headersAt + 6)));
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(headersAt + 8), (ushort)first);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(headersAt + 10), 1);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(headersAt + 14), (ushort)(glyphsAt + 512 - (headersAt + 14)));
        foreach ((int code, ushort g) in oneByte)
        {
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(glyphsAt + (2 * code)), g);
        }

        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(glyphsAt + 512), glyph);
        return table;
    }

    // A cmap table from (platform, encoding, subtable) records, subtables one after the other.
    private static byte[] Cmap(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        var bytes = new List<byte> { 0, 0, (byte)(subtables.Length >> 8), (byte)subtables.Length };
        int at = 4 + (8 * subtables.Length);
        foreach ((int platform, int encoding, byte[] subtable) in subtables)
        {
            bytes.AddRange([(byte)(platform >> 8), (byte)platform, (byte)(encoding >> 8), (byte)encoding, (byte)(at >> 24), (byte)(at >> 16), (byte)(at >> 8), (byte)at]);
            at += subtable.Length;
        }

        foreach ((_, _, byte[] subtable) in subtables)
        {
            bytes.AddRange(subtable);
        }

        return [.. bytes];
    }

    // Rebuilds an sfnt with one table replaced: records in directory order, each table on a 4-byte boundary (checksums left at 0).
    private static byte[] WithTable(byte[] font, string tag, byte[] data)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new List<(string Tag, byte[] Data)>();
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * 16);
            string name = Encoding.Latin1.GetString(font, at, 4);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8)), length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12));
            tables.Add((name, name == tag ? data : font.AsSpan(offset, length).ToArray()));
        }

        var output = new List<byte>(font.AsSpan(0, 12).ToArray());
        int position = 12 + (16 * tables.Count);
        var body = new List<byte>();
        foreach ((string name, byte[] table) in tables)
        {
            output.AddRange(Encoding.Latin1.GetBytes(name));
            output.AddRange(new byte[4]);
            output.AddRange(BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((uint)(position + body.Count))));
            output.AddRange(BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((uint)table.Length)));
            body.AddRange(table);
            while (body.Count % 4 != 0)
            {
                body.Add(0);
            }
        }

        output.AddRange(body);
        return [.. output];
    }
}
