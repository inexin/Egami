using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests;

/// <summary>
/// Damaged character maps: a bad format 14 (variation sequences) subtable costs only the variation sequences, and bad offsets
/// never throw anything but the documented exceptions.
/// </summary>
public class DamagedCmapTests
{
    private const int Selector = 0xFE00;

    // Where the fields are in the format 14 subtable that Variations builds: its one record, then its two tables.
    private const int DefaultOffsetAt = 13;
    private const int MappingOffsetAt = 17;

    [Fact]
    public void AnIntactVariationSubtableReads()
    {
        Typeface face = Typeface.FromMemory(WithCmap(Variations()), 0, new FontLoadOptions { Strict = true });

        Assert.Equal(1, face.GetGlyph('A'));
        Assert.Equal(1, face.GetGlyph('A', Selector));
        Assert.Equal(2, face.GetGlyph('B', Selector));
    }

    [Theory]
    [InlineData(DefaultOffsetAt, 0x0000_1000u)]
    [InlineData(DefaultOffsetAt, 0x7FFF_FFFFu)]
    [InlineData(DefaultOffsetAt, 0xFFFF_FFFFu)]
    [InlineData(MappingOffsetAt, 0x0000_1000u)]
    [InlineData(MappingOffsetAt, 0x7FFF_FFFFu)]
    [InlineData(MappingOffsetAt, 0xFFFF_FFFFu)]
    public void AnOffsetOutsideTheVariationSubtableCostsOnlyTheVariations(int field, uint value)
    {
        byte[] variations = Variations();
        BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(field), value);
        AssertOnlyVariationsLost(WithCmap(variations));
    }

    [Theory]
    [InlineData(DefaultOffsetAt)]
    [InlineData(MappingOffsetAt)]
    public void ATableWithoutRoomForItsCountCostsOnlyTheVariations(int field)
    {
        byte[] variations = Variations();
        BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(field), (uint)(variations.Length - 2));
        AssertOnlyVariationsLost(WithCmap(variations));
    }

    [Fact]
    public void RecordsOverTheSameEntriesAreRefused()
    {
        // 1,000 selectors whose default tables start 4 bytes apart and each claim the rest: 2 million ranges from 12 KB.
        const int records = 1000, size = 12 * 1024;
        byte[] variations = new byte[10 + (11 * records) + size];
        BinaryPrimitives.WriteUInt16BigEndian(variations, 14);
        BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(2), (uint)variations.Length);
        BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(6), records);
        for (int i = 0; i < records; i++)
        {
            int table = 10 + (11 * records) + (4 * i);
            BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(10 + (11 * i) + 3), (uint)table);
            BinaryPrimitives.WriteUInt32BigEndian(variations.AsSpan(table), uint.MaxValue);
        }

        AssertOnlyVariationsLost(WithCmap(variations));
    }

    [Theory]
    [InlineData(0x7FFF_FFFFu)]
    [InlineData(0xFFFF_FFFFu)]
    public void ASubtableOffsetPastTheTableIsSkipped(uint value)
    {
        // A second record, (0,3), pointing far past the end: the (3,1) subtable still maps and is still listed.
        byte[] cmap = Cmap((3, 1, Format4()), (0, 3, []));
        BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(16), value);
        Typeface face = Typeface.FromMemory(WithTable(Font(), "cmap", cmap), 0, new FontLoadOptions { Strict = true });

        Assert.Equal(1, face.GetGlyph('A'));
        Assert.Equal(2, face.CharacterMaps.Count);
    }

    private static void AssertOnlyVariationsLost(byte[] font)
    {
        List<EgamiDiagnostic> seen = [];
        Typeface face = Typeface.FromMemory(font, 0, new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } });

        Assert.Equal(1, face.GetGlyph('A'));
        Assert.Equal(1, face.GetGlyph('A', Selector));
        Assert.NotEqual(2, face.GetGlyph('B', Selector));
        Assert.Contains(seen, d => d.Id == "Font.BadTable" && d.Message.Contains("variation", StringComparison.Ordinal));
        Assert.Throws<CorruptDataException>(() => Typeface.FromMemory(font, 0, new FontLoadOptions { Strict = true }).GetGlyph('A'));
    }

    // Format 14 with one selector: 'A' uses its default glyph, 'B' maps to glyph 2.
    private static byte[] Variations() =>
    [
        0, 14, 0, 0, 0, 38, 0, 0, 0, 1,
        0, 0xFE, 0x00, 0, 0, 0, 21, 0, 0, 0, 29,
        0, 0, 0, 1, 0, 0, 0x41, 0,
        0, 0, 0, 1, 0, 0, 0x42, 0, 2,
    ];

    // Format 4 mapping 'A' to glyph 1.
    private static byte[] Format4() =>
    [
        0, 4, 0, 32, 0, 0, 0, 4, 0, 4, 0, 1, 0, 0,
        0, 0x41, 0xFF, 0xFF, 0, 0, 0, 0x41, 0xFF, 0xFF, 0xFF, 0xC0, 0, 1, 0, 0, 0, 0,
    ];

    // The format 14 subtable comes last, so its end is the table's end.
    private static byte[] WithCmap(byte[] variations) => WithTable(Font(), "cmap", Cmap((3, 1, Format4()), (0, 5, variations)));

    private static byte[] Font() => File.ReadAllBytes(Path.Combine(TestFonts.Root, "tests", "images", "fuzz", "font-seeds", "noto.ttf"));

    private static byte[] Cmap(params (int Platform, int Encoding, byte[] Subtable)[] subtables)
    {
        var bytes = new List<byte> { 0, 0, 0, (byte)subtables.Length };
        int at = 4 + (8 * subtables.Length);
        foreach ((int platform, int encoding, byte[] subtable) in subtables)
        {
            bytes.AddRange([0, (byte)platform, 0, (byte)encoding, (byte)(at >> 24), (byte)(at >> 16), (byte)(at >> 8), (byte)at]);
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
        var output = new byte[12 + (16 * count)];
        font.AsSpan(0, 12).CopyTo(output);
        var body = new List<byte>();
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (16 * i);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8)), length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12));
            byte[] table = Encoding.Latin1.GetString(font, at, 4) == tag ? data : font.AsSpan(offset, length).ToArray();
            font.AsSpan(at, 4).CopyTo(output.AsSpan(at));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(at + 8), (uint)(output.Length + body.Count));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(at + 12), (uint)table.Length);
            body.AddRange(table);
            body.AddRange(new byte[-body.Count & 3]);
        }

        return [.. output, .. body];
    }
}
