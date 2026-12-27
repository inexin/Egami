using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Fonts.Subsetting;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>That subsets and instances read back as the face they are cut from, and what they cost.</summary>
public class SubsetOutputTests
{
    private const int Dicts = 300;

    [Fact]
    public void ACff2SubsetNamesMoreThan256FontDicts()
    {
        Typeface face = ManyFontDicts();
        FontSubset subset = FontSubsetter.Subset(face, Glyphs(Dicts), new SubsetOptions { KeepVariations = true });
        Typeface written = subset.ToTypeface();
        Assert.Equal(Dicts - 1, written.Cff!.FontDictOf(Dicts - 1));
        AssertSameBox(face, Dicts - 1, written, subset.GlyphMap[Dicts - 1]);
    }

    [Fact]
    public void AStaticSubsetWritesAlikeFontDictsOnce()
    {
        Typeface face = ManyFontDicts();
        FontSubset subset = FontSubsetter.Subset(face, Glyphs(Dicts));
        AssertSameBox(face, Dicts - 1, subset.ToTypeface(), subset.GlyphMap[Dicts - 1]);
    }

    [Fact]
    public void AStaticSubsetOfMoreThan256UnlikeFontDictsIsRefused()
    {
        Typeface face = ManyFontDicts(unlike: true);
        Assert.Throws<NotSupportedException>(() => FontSubsetter.Subset(face, Glyphs(Dicts)));
        Assert.NotEmpty(FontSubsetter.Subset(face, Glyphs(Dicts), new SubsetOptions { KeepVariations = true }).Data.ToArray());
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ASubroutineCalledVeryOftenStaysASubroutine()
    {
        // 40,000 calls of 58,000 bytes, 40 to a glyph: the bytes inlining them would write do not fit an int. The numbers are 16.16 fractions,
        // which the writer keeps in five bytes.
        const int Glyphs = 1000;
        byte[] body = Repeat(240, Join(Repeat(48, 255, 0, 1, 0x80, 0), [5]));
        byte[] glyph = Join(Numbers(10, 10), [21], Repeat(40, Call(0, global: true)));
        byte[][] charStrings = [.. Enumerable.Repeat(glyph, Glyphs)];
        Typeface face = Typeface.FromMemory(MadeFonts.OpenTypeCff2(Glyphs, MadeFonts.Cff2(charStrings, [body])));
        FontSubset subset = FontSubsetter.Subset(face, SubsetTestFonts.Glyphs(Glyphs));
        Assert.True(subset.Data.Length < 1_000_000, $"{subset.Data.Length} bytes");
    }

    [Fact]
    public void StemsInASubroutineLeaveRoomForTheWidth()
    {
        // 24 stems in a subroutine that two glyphs of another width than the rest call first: 48 operands and the width.
        byte[] stems = Join(Repeat(48, 140), [18], Numbers(10, 10), [21], Numbers(200, 100), [5]);
        byte[] plain = Join(Numbers(10, 10), [21], Numbers(100, 100), [5]);
        byte[] cff2 = MadeFonts.Cff2([plain, plain, Call(0, global: true), Call(0, global: true), plain], [stems]);
        var tables = new List<(string, byte[])>
        {
            ("head", MadeFonts.Head()), ("maxp", Join(U32(0x00005000), U16(5))), ("hhea", MadeFonts.Hhea(5)),
            ("hmtx", Join([.. ((int[])[500, 500, 600, 600, 500]).Select(a => Join(U16(a), U16(0)))])), ("cmap", MadeFonts.Cmap()), ("CFF2", cff2),
        };
        Typeface face = Typeface.FromMemory(MadeFonts.Sfnt(0x4F54544F, [.. tables]));
        FontSubset subset = FontSubsetter.Subset(face, Glyphs(5));
        Typeface written = subset.ToTypeface();
        AssertSameBox(face, 2, written, subset.GlyphMap[2]);
        Assert.Equal(600, written.GetAdvance(subset.GlyphMap[3]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASymbolFontsSubsetStillMapsTheCharactersAskedFor(bool characters)
    {
        Typeface face = TestFonts.Load("derived/NotoSans-symbol.ttf");
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, ['A']), new SubsetOptions { Characters = characters ? ['A'] : null });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetGlyph('A', out ushort glyph));
        Assert.Equal(subset.GlyphMap[face.GetGlyph('A')], glyph);
        Assert.Equal(glyph, written.GetGlyph(0xF041));
    }

    [Fact]
    public void CompositesThatExpandPastAnyRealFontAreRefused()
    {
        // One glyph of 65,536 points, one of 16 copies of it, and composites of that: a little over a million points each.
        byte[] large = Join(U16(1), U16(0), U16(0), U16(0), U16(0), U16(0xFFFF), U16(0), Repeat(256, 0x39, 255));
        var glyphs = new List<byte[]> { Box(), large, MadeFonts.Composite([.. Enumerable.Repeat(1, 16)]) };
        glyphs.AddRange(Enumerable.Repeat(MadeFonts.Composite([2]), 70));
        Dictionary<string, byte[]> tables = TrueType(glyphs);
        tables["fvar"] = Fvar(1);
        tables["gvar"] = EmptyGvar(1, glyphs.Count);
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face.WithVariations(FontVariation.Weight(900)), Glyphs(glyphs.Count)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAdvanceTheVariationTakesBelowZeroIsZero(bool gvar)
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["hmtx"] = Repeat(2, Join(U16(100), U16(0)));
        tables["fvar"] = Fvar(1);
        if (gvar)
        {
            // Glyph 1's right phantom point, the second after its four points, moves 120 to the left.
            byte[] data = Join(U16(1), U16(10), U16(6), U16(0x8000 | 0x2000), U16(0x4000), [0, 0x84, 0x00, 0x88, 0x81, 0x87]);
            tables["gvar"] = Gvar(1, [0, 0, data.Length], data);
        }
        else
        {
            tables["HVAR"] = Hvar(Store(1, [[0, 0x4000, 0x4000]], ([0], 2, [0, unchecked((byte)-120)])));
        }

        Typeface face = Load(tables).WithVariations(FontVariation.Weight(900));
        Assert.Equal(-20, face.GetAdvance(1));
        FontSubset subset = FontSubsetter.Subset(face, Glyphs(2));
        Assert.Equal(0, subset.ToTypeface().GetAdvance(1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGlyphOfNoContoursNeedsOnlyItsHeader(bool variable)
    {
        Dictionary<string, byte[]> tables = TrueType([Box(), new byte[10]]);
        if (variable)
        {
            tables["fvar"] = Fvar(1);
            tables["gvar"] = EmptyGvar(1, 2);
        }

        Typeface face = variable ? Load(tables).WithVariations(FontVariation.Weight(900)) : Load(tables);
        FontSubset subset = FontSubsetter.Subset(face, [(ushort)1], new SubsetOptions { DropHinting = true });
        Assert.True(subset.ToTypeface().GetGlyphExtents(subset.GlyphMap[1]).IsEmpty);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyDistinctWidthsAreChosenBetweenQuickly()
    {
        const int Count = 65_000;
        byte[] cff2 = MadeFonts.Cff2([.. Enumerable.Repeat(Array.Empty<byte>(), Count)]);
        byte[] hmtx = Join([.. Enumerable.Range(0, Count).Select(i => Join(U16(100 + i), U16(0)))]);
        Typeface face = Typeface.FromMemory(MadeFonts.Sfnt(
            0x4F54544F,
            ("head", MadeFonts.Head()), ("maxp", Join(U32(0x00005000), U16(Count))), ("hhea", MadeFonts.Hhea(Count)), ("hmtx", hmtx), ("cmap", MadeFonts.Cmap()), ("CFF2", cff2)));
        var watch = Stopwatch.StartNew();
        FontSubset subset = FontSubsetter.Subset(face, Glyphs(Count));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"{watch.Elapsed}");
        Assert.Equal(100 + Count - 1, subset.ToTypeface().GetAdvance(Count - 1));
    }

    [Fact]
    public void AnInnerCompositeMatchesItsOwnPoints()
    {
        // The inner composite's second component puts its point 2 on the composite's point 0, wherever the composite lies.
        byte[] inner = Join(U16(0xFFFF), U16(0), U16(0), U16(500), U16(700), U16(0x0001 | 0x0002 | 0x0020), U16(1), U16(0), U16(0), U16(0x0001), U16(1), U16(0), U16(2));
        byte[] outer = Join(U16(0xFFFF), U16(0), U16(0), U16(1500), U16(1000), U16(0x0001 | 0x0002 | 0x0020), U16(1), U16(200), U16(300), U16(0x0001 | 0x0002), U16(2), U16(1000), U16(0));
        Dictionary<string, byte[]> tables = TrueType([Box(), Box(), inner, outer]);
        Assert.Equal((200, -1000, 1500, 700), Ink(Load(tables), 3));

        tables["fvar"] = Fvar(1);
        tables["gvar"] = EmptyGvar(1, 4);
        Assert.Equal((200, -1000, 1500, 700), Ink(Load(tables).WithVariations(FontVariation.Weight(900)), 3));
    }

    // The box of a glyph's drawn outline, in font units of a 1000 unit em, y down.
    private static (float Left, float Top, float Right, float Bottom) Ink(Typeface face, ushort glyph)
    {
        var box = new Extents();
        Assert.True(face.GetGlyphOutline(glyph, box));
        return (box.Left, -box.High, box.Right, -box.Low);
    }

    private sealed class Extents : IGlyphOutlineSink
    {
        public float Left = float.MaxValue, Low = float.MaxValue, Right = float.MinValue, High = float.MinValue;

        public void MoveTo(float x, float y) => Add(x, y);

        public void LineTo(float x, float y) => Add(x, y);

        public void QuadTo(float cx, float cy, float x, float y) => Add(x, y);

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Add(x, y);

        public void Close()
        {
        }

        private void Add(float x, float y) => (Left, Low, Right, High) = (MathF.Min(Left, x), MathF.Min(Low, y), MathF.Max(Right, x), MathF.Max(High, y));
    }

    [Fact]
    public void AStoreSetHoldsNoMoreRowsThanItsCountCanSay()
    {
        // Two sets of 40,000 rows over one region, merged: each row moves by its index's low byte.
        byte[] rows = [.. Enumerable.Range(0, 40_000).Select(i => (byte)((i % 100) + 1))];
        byte[] data = Join([0, 0], Store(1, [[0, 0x4000, 0x4000]], ([0], 40_000, rows), ([0], 40_000, rows)));
        StoreCut cut = StoreCut.Read(data, 2, 0, pins: null, regroup: true);
        var index = new uint[80_000];
        byte[] table = new byte[80_000 * 6];
        var at = new List<int>();
        for (int i = 0; i < 80_000; i++)
        {
            index[i] = cut.Add(((uint)(i / 40_000) << 16) | (uint)(i % 40_000));
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(i * 6), index[i]);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan((i * 6) + 4), 0x8000);
            at.Add(i * 6);
        }

        cut.Patch(table, at);
        var written = Variations.ItemVariationStore.Read(cut.Write(), 0, 0);
        float[] scalars = written.ComputeScalars([1f]);
        for (int i = 0; i < 80_000; i++)
        {
            Assert.Equal(((i % 40_000) % 100) + 1, written.GetDelta(BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 6)), scalars));
        }
    }

    // A call of subroutine 0 of 1, its number biased by 107.
    private static byte[] Call(int index, bool global) => [(byte)(index - 107 + 139), global ? (byte)29 : (byte)10];

    // A CFF2 face over one axis of 300 glyphs, each with a font dict of its own; the last one's alone has a subroutine. Unlike font dicts differ
    // in their StdHW too.
    private static Typeface ManyFontDicts(bool unlike = false)
    {
        byte[] subr = Join(Numbers(10, 10), [21], Numbers(200, 300), [5]);
        byte[] dict = Join(MadeFonts.DictInt(6), [19]);
        byte[] privates = Join(dict, MadeFonts.Index([subr], cff2: true));
        byte[][] charStrings = [.. Enumerable.Repeat(Join(Numbers(10, 10), [21], Numbers(100, 100), [5]), Dicts)];
        charStrings[^1] = Call(0, global: false);
        (int, int)[] dicts = [.. Enumerable.Repeat((0, 0), Dicts - 1), (0, dict.Length)];
        if (unlike)
        {
            const int Size = 6;
            privates = Join([.. Enumerable.Range(1, Dicts - 1).Select(i => Join(MadeFonts.DictInt(i), [10])), privates]);
            dicts = [.. Enumerable.Range(0, Dicts - 1).Select(i => (Size * i, Size)), (Size * (Dicts - 1), dict.Length)];
        }
        byte[] fdSelect = Join([4], U32(Dicts), Join([.. Enumerable.Range(0, Dicts).Select(g => Join(U32(g), U16(g)))]), U32(Dicts));
        byte[] cff2 = MadeFonts.Cff2(charStrings, fontDicts: dicts, privates: privates, fdSelect: fdSelect);
        return Typeface.FromMemory(MadeFonts.Sfnt(
            0x4F54544F,
            ("head", MadeFonts.Head()), ("maxp", Join(U32(0x00005000), U16(Dicts))), ("hhea", MadeFonts.Hhea(Dicts)), ("hmtx", MadeFonts.Hmtx(Dicts)),
            ("cmap", MadeFonts.Cmap()), ("CFF2", cff2), ("fvar", Fvar(1))));
    }

    private static void AssertSameBox(Typeface face, int glyph, Typeface written, int now)
    {
        GlyphExtents expected = face.GetGlyphExtents((ushort)glyph), actual = written.GetGlyphExtents((ushort)now);
        Assert.False(expected.IsEmpty);
        Assert.Equal((expected.XMin, expected.YMin, expected.XMax, expected.YMax), (actual.XMin, actual.YMin, actual.XMax, actual.YMax));
    }
}
