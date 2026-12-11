using System.Buffers.Binary;

using Egami.Fonts.Subsetting;
using Egami.Fonts.Tables;

namespace Egami.Fonts.Tests;

/// <summary>Subset cmaps: huge ones stay small and fast, format 13 is kept, and format 4 never overflows.</summary>
public class SubsetCmapTests
{
    private const string Blank = "harfbuzz/in-house/fonts/AdobeBlank2.ttf";

    /// <summary>AdobeBlank2 maps every code point but the surrogates and noncharacters to glyph 1 in 19 format 13 groups.</summary>
    private static int BlankMapped(int code) =>
        code is < 0xD800 or (>= 0xE000 and <= 0xFDCF) or (>= 0xFDF0 and <= 0x10FFFF) && (code & 0xFFFE) != 0xFFFE ? 1 : 0;

    [Fact]
    public void AHugeFormat13CmapStaysFormat13()
    {
        Typeface face = TestFonts.Load(Blank);
        FontSubset subset = FontSubsetter.Subset(face, [1]);
        Typeface reloaded = subset.ToTypeface();

        Assert.True(reloaded.TryGetTable(Tags.Cmap, out ReadOnlyMemory<byte> cmap));
        Assert.True(cmap.Length < 512, $"The cmap has {cmap.Length} bytes.");
        CharacterMap map = Assert.Single(reloaded.CharacterMaps);
        Assert.Equal((3, 10, 13), (map.PlatformId, map.EncodingId, map.Format));
        foreach (int code in new[] { 0, 0x41, 0xD7FF, 0xD800, 0xDFFF, 0xE000, 0xFDCF, 0xFDD0, 0xFDF0, 0xFFFD, 0xFFFE, 0xFFFF, 0x10000, 0x1F600, 0x10FFFD, 0x10FFFE })
        {
            Assert.Equal(BlankMapped(code), reloaded.GetGlyph(code));
        }

        int mapped = 0;
        reloaded.Cmap.Enumerate((code, glyph) =>
        {
            Assert.Equal(1, glyph);
            mapped++;
        });
        face.Cmap.Enumerate((_, _) => mapped--);
        Assert.Equal(0, mapped);
    }

    [Fact]
    public void AHugeCmapSubsetForTextMapsTheText()
    {
        Typeface face = TestFonts.Load(Blank);
        int[] text = [.. "Hello 😀".EnumerateRunes().Select(r => r.Value)];
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text), new SubsetOptions { Characters = text });
        Typeface reloaded = subset.ToTypeface();

        Assert.True(reloaded.TryGetTable(Tags.Cmap, out ReadOnlyMemory<byte> cmap));
        Assert.True(cmap.Length < 256, $"The cmap has {cmap.Length} bytes.");
        var codes = new List<int>();
        reloaded.Cmap.Enumerate((code, glyph) => codes.Add(code));
        Assert.Equal(text.Distinct().Order(), codes);
    }

    [Fact]
    public void Format4OverflowLeavesOnlyFormat12()
    {
        // Every other BMP code point, each to its own glyph: 32,767 segments or 64 KB of glyph array, too much for format 4.
        var ranges = new List<CmapRange>();
        for (int code = 2; code < 0xFFFE; code += 2)
        {
            ranges.Add(new CmapRange(code, code, (code % 9) + 1, false));
        }

        CmapTable read = Read(CmapWriter.Write(ranges), out List<CmapRecord> records);
        Assert.Equal([(3, 10, 12)], records.Select(r => (r.PlatformId, r.EncodingId, r.Format)));
        AssertMaps(ranges, read);
    }

    [Fact]
    public void Format4UsesTheGlyphArrayWhereSmaller()
    {
        // A run of 1,000 characters with unrelated glyphs takes one array segment, not 1,000 delta segments; a run of
        // consecutive glyphs keeps its delta.
        var ranges = new List<CmapRange>();
        for (int code = 0x400; code < 0x400 + 1000; code++)
        {
            ranges.Add(new CmapRange(code, code, ((code * 7) % 500) + 1, false));
        }

        ranges.Add(new CmapRange(0x1000, 0x1FFF, 600, false));
        ranges.Add(new CmapRange(0x3000, 0x3010, 5, true));
        byte[] cmap = CmapWriter.Write(ranges);
        CmapTable read = Read(cmap, out List<CmapRecord> records);
        Assert.Equal([(3, 1, 4)], records.Select(r => (r.PlatformId, r.EncodingId, r.Format)));
        int segments = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(records[0].Offset + 6)) / 2;
        Assert.Equal(4, segments);
        AssertMaps(ranges, read);
    }

    [Fact]
    public void AFullFormat4StaysFormat4()
    {
        // 30,000 single characters with consecutive codes and alternating glyphs: delta segments would overflow, one glyph array
        // fits.
        var ranges = new List<CmapRange>();
        for (int code = 0x100; code < 0x100 + 30000; code++)
        {
            ranges.Add(new CmapRange(code, code, (code & 1) + 1, false));
        }

        CmapTable read = Read(CmapWriter.Write(ranges), out List<CmapRecord> records);
        Assert.Equal([(3, 1, 4)], records.Select(r => (r.PlatformId, r.EncodingId, r.Format)));
        AssertMaps(ranges, read);
    }

    [Theory]
    [InlineData("NotoSans-Regular.ttf")]
    [InlineData("SourceSans3-Regular.otf")]
    [InlineData("derived/NotoSansCJK-subset.otf")]
    public void AWholeFontKeepsEveryMapping(string file)
    {
        Typeface face = TestFonts.Load(file);
        ushort[] all = [.. Enumerable.Range(0, face.GlyphCount).Select(g => (ushort)g)];
        Typeface reloaded = FontSubsetter.Subset(face, all).ToTypeface();
        var expected = new List<(int, int)>();
        face.Cmap.Enumerate((code, glyph) => expected.Add((code, glyph)));
        var actual = new List<(int, int)>();
        reloaded.Cmap.Enumerate((code, glyph) => actual.Add((code, glyph)));
        Assert.Equal(expected, actual);
    }

    private static CmapTable Read(byte[] cmap, out List<CmapRecord> records)
    {
        records = CmapRecords.Read(cmap, 0);
        return CmapTable.Read(cmap, 0, 0);
    }

    private static void AssertMaps(List<CmapRange> ranges, CmapTable read)
    {
        var expected = new List<(int, int)>();
        foreach (CmapRange r in ranges)
        {
            for (int code = r.Start; code <= r.End; code++)
            {
                expected.Add((code, r.GlyphOf(code)));
            }
        }

        var actual = new List<(int, int)>();
        read.Enumerate((code, glyph) => actual.Add((code, glyph)));
        Assert.Equal(expected, actual);
    }
}
