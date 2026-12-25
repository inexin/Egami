using Egami.Fonts.Cff;

namespace Egami.Fonts.Tests;

/// <summary>What the CFF reader, the color tables and loading a whole collection check and bound.</summary>
public class CffAndColorLimitTests
{
    private static readonly byte[] s_empty = [];

    [Fact]
    public void FontDictsAtOnePlaceShareTheParsedPrivateDict()
    {
        byte[] privates = [139, 20];
        byte[] font = MadeFonts.Cff2([s_empty], fontDicts: [(0, 2), (0, 2), (0, 2)], privates: privates, fdSelect: [0, 0]);

        CffFont cff = CffFont.Read(font, 0);

        Assert.Same(cff.Privates[0].Dict, cff.Privates[2].Dict);
    }

    [Fact]
    public void OverlappingPrivateDictsShareOneByteBudget()
    {
        // 200 Private DICTs of 40,000 bytes, each two bytes further into the same data.
        byte[] privates = [.. Enumerable.Range(0, 60_000).Select(i => (byte)(i % 100 == 99 ? 20 : 139))];
        (int, int)[] fontDicts = [.. Enumerable.Range(0, 200).Select(i => (i * 2, 40_000))];
        byte[] font = MadeFonts.Cff2([s_empty], fontDicts: fontDicts, privates: privates, fdSelect: [0, 0]);

        Assert.Throws<CorruptDataException>(() => CffFont.Read(font, 0));
    }

    [Fact]
    public void ACffWithMoreFontDictsThanCanBeSelectedIsRefused()
    {
        byte[] charStrings = MadeFonts.Index([[14]]);
        byte[] fdArray = MadeFonts.Index([.. Enumerable.Repeat(s_empty, 300)]);
        byte[] header = [1, 0, 4, 4];
        byte[] names = MadeFonts.Index([[65]]);
        byte[] strings = MadeFonts.Index([]);

        // Top DICT: ROS, CharStrings, FDArray, FDSelect.
        const int TopLength = 17 + 6 + 7 + 7;
        int charStringsAt = header.Length + names.Length + MadeFonts.Index([new byte[TopLength]]).Length + (2 * strings.Length);
        int fdArrayAt = charStringsAt + charStrings.Length;
        int fdSelectAt = fdArrayAt + fdArray.Length;
        byte[] top = Be.Join(
            MadeFonts.DictInt(0), MadeFonts.DictInt(0), MadeFonts.DictInt(0), [12, 30],
            MadeFonts.DictInt(charStringsAt), [17],
            MadeFonts.DictInt(fdArrayAt), [12, 36],
            MadeFonts.DictInt(fdSelectAt), [12, 37]);
        byte[] font = Be.Join(header, names, MadeFonts.Index([top]), strings, strings, charStrings, fdArray, [0, 0]);

        var e = Assert.Throws<CorruptDataException>(() => CffFont.Read(font, 0));
        Assert.Contains("font dicts", e.Message);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MaxValue - 1)]
    public void AVariationStoreFarPastTheDataIsCorrupt(int offset)
    {
        byte[] font = MadeFonts.Cff2([s_empty], storeOffset: offset);

        Assert.Throws<CorruptDataException>(() => CffFont.Read(font, 0));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void FdSelectRangesMustAscend(int format)
    {
        byte[] select = format == 3
            ? new Be().U8(3).U16(2).U16(0).U8(0).U16(3).U8(0).U16(1).ToArray()
            : new Be().U8(4).U32(2).U32(0).U16(0).U32(3).U16(0).U32(1).ToArray();
        byte[] font = MadeFonts.Cff2([s_empty, s_empty, s_empty], fdSelect: select);

        Assert.Throws<CorruptDataException>(() => CffFont.Read(font, 0));
    }

    [Fact]
    public void OneGlyphDrawsABoundedNumberOfLines()
    {
        // A subroutine of 513 numbers and an hlineto, called 1,500 times: some 770,000 lines.
        byte[] lines = [.. Enumerable.Repeat((byte)140, 513), 6];
        byte[] glyph = [.. Enumerable.Range(0, 1500).SelectMany(_ => new byte[] { 32, 29 })];
        Typeface face = Typeface.FromMemory(MadeFonts.OpenTypeCff2(1, MadeFonts.Cff2([glyph], globals: [lines])), 0, new FontLoadOptions { Strict = true });

        Assert.Throws<CorruptDataException>(() => face.GetGlyphOutline(0, new TextSink()));
    }

    [Fact]
    public void AColorGlyphReadsABoundedNumberOfPaints()
    {
        // 20 composite paints whose two parts are the next one: a million paints when read out.
        var colr = new Be().U16(1).U16(0).U32(34).U32(34).U16(0).U32(34).U32(0).U32(0).U32(0).U32(0);
        colr.U32(1).U16(1).U32(10);
        for (int i = 0; i < 20; i++)
        {
            colr.U8(32).U24(8).U8(3).U24(8);
        }

        colr.U8(2).U16(0).U16(0x4000);
        var seen = new List<EgamiDiagnostic>();
        Typeface face = Typeface.FromMemory(
            MadeFonts.TrueType([[], MadeFonts.Triangle()], ("COLR", colr.ToArray()), ("CPAL", Cpal(1, 1, [0]))),
            0,
            new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } });

        Assert.True(face.TryGetColorGlyph(1, null, out ColorGlyph? glyph));

        Assert.InRange(Count(Assert.IsType<PaintColorGlyph>(glyph).Paint), 1, 210_000);
        Assert.Contains(seen, d => d.Message.Contains("too many paints"));
    }

    [Fact]
    public void ColorPalettesShareTheColorRecords()
    {
        const int Entries = 1000;
        byte[] cpal = Cpal(Entries, 2000, [.. Enumerable.Range(0, 2000).Select(_ => 0)]);
        Typeface face = Typeface.FromMemory(MadeFonts.TrueType([[], MadeFonts.Triangle()], ("CPAL", cpal)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<FontPaletteInfo> palettes = face.Palettes;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(2000, palettes.Count);
        Assert.Equal(Entries, palettes[1999].Colors.Count);
        Assert.InRange(allocated, 0, 2_000_000);
    }

    [Fact]
    public void ACollectionOfTooManyFacesIsNotLoadedAtOnce()
    {
        byte[] data = MadeFonts.Collection(3000, MadeFonts.TrueTypeTables([[]]));

        Assert.Throws<UnsupportedFormatException>(() => FontLoader.LoadAll(data));
        Assert.Equal(2999, Typeface.FromMemory(data, 2999).FaceIndex);
    }

    [Fact]
    public void ACollectionListingTooManyTablesIsNotLoadedAtOnce()
    {
        (string, byte[])[] tables = [.. MadeFonts.TrueTypeTables([[]]), .. Enumerable.Range(0, 12_000).Select(i => ($"{i:x4}", s_empty))];
        byte[] data = MadeFonts.Collection(100, tables);

        Assert.Throws<UnsupportedFormatException>(() => FontLoader.LoadAll(data));
    }

    private static int Count(ColorPaint paint) => paint switch
    {
        ColorCompositePaint c => 1 + Count(c.Source) + Count(c.Backdrop),
        _ => 1,
    };

    private static byte[] Cpal(int entries, int palettes, int[] first)
    {
        var w = new Be().U16(0).U16(entries).U16(palettes).U16(entries).U32(12 + (2 * palettes));
        foreach (int index in first)
        {
            w.U16(index);
        }

        return w.Zeros(4 * entries).ToArray();
    }
}
