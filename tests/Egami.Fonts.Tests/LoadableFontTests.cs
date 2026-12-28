using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests;

/// <summary>Making Macintosh and other fonts loadable: the tables Windows wants, added from what the font has.</summary>
public class LoadableFontTests
{
    private static readonly FontTag s_os2 = new("OS/2");

    [Fact]
    public void AMacOnlyFontGetsEveryTableWindowsWants()
    {
        byte[] mac = MacOnly(out ushort a, out ushort b);
        Typeface before = Typeface.FromMemory(mac);
        Assert.False(before.TryGetTable(s_os2, out _));
        Assert.False(before.TryGetTable(new FontTag("post"), out _));
        Assert.DoesNotContain(before.CharacterMaps, m => m.PlatformId == 3);
        Assert.DoesNotContain(before.GetNames(), n => n.PlatformId == 3);

        LoadableFontResult result = LoadableFont.Make(before);
        Assert.Equal(["sfnt version", "cmap (3,1)", "name (Windows)", "OS/2", "post"], result.Added);

        Typeface after = Typeface.FromMemory(result.Data);
        Assert.Equal(FontFileKind.Sfnt, after.Container);
        Assert.Equal(a, after.CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 1 }).GetGlyph('A'));
        Assert.Equal(b, after.CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 1 }).GetGlyph(0xE4));
        Assert.Contains(after.CharacterMaps, m => m is { PlatformId: 1, EncodingId: 0 });
        Assert.True(after.TryGetTable(s_os2, out ReadOnlyMemory<byte> os2));
        Assert.Equal(86, os2.Length);
        Assert.True(after.TryGetTable(new FontTag("post"), out ReadOnlyMemory<byte> post));
        Assert.Equal(32, post.Length);
        Assert.Equal(0x00030000u, BinaryPrimitives.ReadUInt32BigEndian(post.Span));

        // OS/2 summarises the characters: Basic Latin and Latin-1 Supplement, weight 400, regular.
        Assert.Equal(1u | 2u, BinaryPrimitives.ReadUInt32BigEndian(os2.Span[42..]) & 3u);
        Assert.Equal(400, BinaryPrimitives.ReadUInt16BigEndian(os2.Span[4..]));
        Assert.Equal(0x40, BinaryPrimitives.ReadUInt16BigEndian(os2.Span[62..]) & 0x61);
        Assert.Equal('A', BinaryPrimitives.ReadUInt16BigEndian(os2.Span[64..]));
        Assert.Equal(0xE4, BinaryPrimitives.ReadUInt16BigEndian(os2.Span[66..]));

        // The names Windows reads: family, style, unique, full, version and PostScript, in US English.
        string?[] names = [.. Enumerable.Range(1, 6).Select(id => after.GetNames().Where(n => n is { PlatformId: 3, EncodingId: 1, LanguageId: 0x409 } && n.NameId == id).Select(n => n.Value).SingleOrDefault())];
        Assert.All(names, Assert.NotNull);
        Assert.Equal("Mac Test", names[0]);
        Assert.Equal("Regular", names[1]);
        Assert.Equal("Mac Test", names[3]);
        Assert.Equal("Mac Test: " + names[4], names[2]);
        Assert.Equal("MacTest", names[5]);
        Assert.Contains(after.GetNames(), n => n is { PlatformId: 1, NameId: 1, Value: "Mac Test" });
    }

    [Fact]
    public void TheFileSumsToTheMagicNumberAndEveryOtherTableIsKept()
    {
        byte[] mac = MacOnly(out _, out _);
        Typeface before = Typeface.FromMemory(mac);
        byte[] data = LoadableFont.Make(before).Data.ToArray();

        uint sum = 0;
        byte[] padded = [.. data, 0, 0, 0];
        for (int i = 0; i < data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(i));
        }

        Assert.Equal(0xB1B0AFBAu, sum);
        Typeface after = Typeface.FromMemory(data);
        foreach (string tag in new[] { "glyf", "loca", "maxp", "hhea", "hmtx" })
        {
            Assert.True(before.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> was));
            Assert.True(after.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> now));
            Assert.True(was.Span.SequenceEqual(now.Span), tag);
        }

        Assert.Equal(before.GlyphCount, after.GlyphCount);
        Assert.Equal(before.GetGlyph('A'), after.GetGlyph('A'));
    }

    [Fact]
    public void ALoadableFontIsWrittenBackWithNothingAdded()
    {
        Typeface face = TestFonts.Load("NotoSans-Regular.ttf");
        LoadableFontResult result = LoadableFont.Make(face);
        Assert.Empty(result.Added);
        Typeface back = Typeface.FromMemory(result.Data);
        Assert.Equal(face.GlyphCount, back.GlyphCount);
        Assert.Equal(face.FamilyName, back.FamilyName);
        Assert.Equal(face.GetGlyph('g'), back.GetGlyph('g'));
        Assert.Equal(face.GetGlyph(0x3042), back.GetGlyph(0x3042));
        Assert.Equal(face.GetAdvance(face.GetGlyph('g')), back.GetAdvance(back.GetGlyph('g')));
    }

    [Fact]
    public void AFaceOfAResourceForkBecomesAPlainSfnt()
    {
        byte[] mac = MacOnly(out _, out _);
        byte[] fork = MacFontTests.Fork((0x73666E74, 128, mac));
        Typeface face = Typeface.FromMemory(fork);
        Assert.Equal(FontFileKind.ResourceFork, face.Container);

        LoadableFontResult result = LoadableFont.Make(face);
        Assert.Equal(FontFileKind.Sfnt, FontLoader.Probe(result.Data.Span).Kind);
        Assert.Equal(FontFileKind.Sfnt, Typeface.FromMemory(result.Data).Container);
        Assert.Contains("cmap (3,1)", result.Added);
    }

    [Fact]
    public void AnAppleBitmapFontGetsItsTablesUnderTheNamesWindowsKnows()
    {
        byte[] strikes = EmbeddedStrikes.WithStrikes(TestFonts.Bytes("DejaVuSans.ttf"));
        byte[] apple = Rename(Rename(Rename(Rename(Rename(strikes, "head", "bhed"), "EBLC", "bloc"), "EBDT", "bdat"), "glyf", "xglf"), "loca", "xloc");
        Typeface face = Typeface.FromMemory(apple);

        LoadableFontResult result = LoadableFont.Make(face);
        Assert.Equal(["head (from bhed)", "EBLC (from bloc)", "EBDT (from bdat)"], result.Added.Where(a => a.Contains("from", StringComparison.Ordinal)));
        Typeface back = Typeface.FromMemory(result.Data);
        Assert.True(back.TryGetTable(new FontTag("head"), out _));
        Assert.True(back.TryGetTable(new FontTag("EBLC"), out _));
        Assert.True(back.TryGetTable(new FontTag("EBDT"), out _));
        Assert.False(back.TryGetTable(new FontTag("bhed"), out _));
        ushort a = back.GetGlyph('A');
        Assert.Equal(Typeface.FromMemory(strikes).GetEmbeddedBitmap(a, 13)!.Coverage, back.GetEmbeddedBitmap(a, 13)!.Coverage);
    }

    [Fact]
    public void CharactersBeyondThePlaneGetAFormat12SubtableToo()
    {
        byte[] source = TestFonts.Bytes("NotoSans-Regular.ttf");
        Typeface noto = Typeface.FromMemory(source);
        ushort a = noto.GetGlyph('A'), b = noto.GetGlyph('B');

        // A Unicode-platform map only: (0,4) format 12 with A and U+1F600.
        byte[] format12 = Format12((0x41, a), (0x1F600, b));
        byte[] font = WithTable(source, "cmap", Cmap((0, 4, format12)));
        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(font));

        Assert.Contains("cmap (3,1)", result.Added);
        Typeface back = Typeface.FromMemory(result.Data);
        Assert.Equal(a, back.CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 1 }).GetGlyph('A'));
        Assert.Equal(0, back.CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 1 }).GetGlyph(0x1F600));
        Assert.Equal(b, back.CharacterMaps.Single(m => m is { PlatformId: 3, EncodingId: 10 }).GetGlyph(0x1F600));
        Assert.Equal(b, back.GetGlyph(0x1F600));
    }

    [Fact]
    public void AFontWithAWindowsMapKeepsItsCmapAndNames()
    {
        byte[] source = TestFonts.Bytes("NotoSans-Regular.ttf");
        Typeface face = Typeface.FromMemory(WithoutTable(WithoutTable(source, "OS/2"), "post"));
        LoadableFontResult result = LoadableFont.Make(face);
        Assert.Equal(["OS/2", "post"], result.Added);
        Typeface back = Typeface.FromMemory(result.Data);
        Assert.Equal(face.CharacterMaps.Count, back.CharacterMaps.Count);
        Assert.Equal(face.GetNames().Count, back.GetNames().Count);
    }

    [Fact]
    public void ADamagedHeadTableIsWrittenBackWithoutThrowing()
    {
        // A head table cut to 4 bytes: the face loads with a repaired head, and the font is written with the damaged table as it is.
        byte[] font = WithTable(TestFonts.Bytes("NotoSans-Regular.ttf"), "head", [0, 1, 0, 0]);
        LoadableFontResult result = LoadableFont.Make(Typeface.FromMemory(font));
        Assert.Equal(TestFonts.Load("NotoSans-Regular.ttf").GlyphCount, Typeface.FromMemory(result.Data).GlyphCount);
    }

    [Fact]
    public void ANullFaceIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => LoadableFont.Make(null!));
    }

    // NotoSans with Mac-only cmap (1,0) format 0 for A and ä, Mac Roman name records only, no OS/2 or post, and sfnt version 'true'.
    private static byte[] MacOnly(out ushort a, out ushort b)
    {
        byte[] source = TestFonts.Bytes("NotoSans-Regular.ttf");
        Typeface noto = Typeface.FromMemory(source);
        a = noto.GetGlyph('A');
        b = noto.GetGlyph('ä');
        byte[] format0 = new byte[262];
        BinaryPrimitives.WriteUInt16BigEndian(format0.AsSpan(2), 262);
        format0[6 + 0x41] = (byte)a;
        format0[6 + 0x8A] = (byte)b;
        byte[] font = WithTable(source, "cmap", Cmap((1, 0, format0)));
        font = WithTable(font, "name", Name((1, 0, 0, 1, "Mac Test"u8.ToArray()), (1, 0, 0, 2, "Regular"u8.ToArray()), (1, 0, 0, 4, "Mac Test"u8.ToArray()), (1, 0, 0, 6, "MacTest"u8.ToArray())));
        font = WithoutTable(WithoutTable(font, "OS/2"), "post");
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x74727565);
        return font;
    }

    private static byte[] Format12(params (int Code, int Glyph)[] map)
    {
        var bytes = new List<byte>();
        void U16(int v) => bytes.AddRange([(byte)(v >> 8), (byte)v]);
        void U32(int v) => bytes.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        U16(12);
        U16(0);
        U32(16 + (12 * map.Length));
        U32(0);
        U32(map.Length);
        foreach ((int code, int glyph) in map)
        {
            U32(code);
            U32(code);
            U32(glyph);
        }

        return [.. bytes];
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

    // A name table from (platform, encoding, language, name id, bytes) records.
    private static byte[] Name(params (int Platform, int Encoding, int Language, int Id, byte[] Bytes)[] records)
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

    private static byte[] WithoutTable(byte[] font, string tag) => WithTable(font, tag, null);

    // Rebuilds an sfnt with one table replaced, or dropped when data is null: tables on 4-byte boundaries, checksums left at 0.
    internal static byte[] WithTable(byte[] font, string tag, byte[]? data)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new List<(string Tag, byte[] Data)>();
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * 16);
            string name = Encoding.Latin1.GetString(font, at, 4);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8)), length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12));
            if (name != tag)
            {
                tables.Add((name, font.AsSpan(offset, length).ToArray()));
            }
            else if (data is not null)
            {
                tables.Add((name, data));
            }
        }

        var output = new List<byte>(font.AsSpan(0, 12).ToArray());
        output[4] = (byte)(tables.Count >> 8);
        output[5] = (byte)tables.Count;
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

    // Renames a table in the directory in place; its data and the other records stay.
    private static byte[] Rename(byte[] font, string from, string to)
    {
        byte[] copy = [.. font];
        int count = BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * 16);
            if (Encoding.Latin1.GetString(copy, at, 4) == from)
            {
                Encoding.Latin1.GetBytes(to, copy.AsSpan(at, 4));
                return copy;
            }
        }

        throw new InvalidOperationException($"No {from} table.");
    }
}
