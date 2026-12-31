using System.Buffers.Binary;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>
/// The subsetter's checks on damaged fonts and its limits on what a font can make it do: each fails with a font exception or
/// finishes in time and memory in proportion to the font.
/// </summary>
public sealed class SubsetLimitTests
{
    private static readonly FontVariation[] Weight900 = [new FontVariation(new FontTag("wght"), 900)];
    private static readonly FontVariation[] Weight400 = [new FontVariation(new FontTag("wght"), 400)];
    private static readonly FontVariation[] Width100 = [new FontVariation(new FontTag("wdth"), 100)];

    private static SubsetOptions Pinned(FontVariation[] pins) => new() { KeepVariations = true, Variations = pins };

    private static byte[] Start => Join(Numbers(0, 0), [21]);

    /// <summary>A CFF2 glyph calling subroutine 1, which calls subroutine 0, <paramref name="outer"/> times 100.</summary>
    private static (byte[][] Glyphs, byte[][] Subrs) NestedCalls(int outer)
    {
        byte[] leaf = Join(Repeat(512, 140), [6]);
        byte[] middle = Repeat(100, CallGlobal(0));
        return ([[], Join(Start, Repeat(outer, CallGlobal(1)))], [leaf, middle]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SubroutinesThatInlineToTooMuchAreRefused(bool pinned)
    {
        (byte[][] glyphs, byte[][] subrs) = NestedCalls(90);
        Typeface face = Load(Cff2(glyphs, subrs));
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], pinned ? Pinned(Weight900) : new SubsetOptions()));
    }

    [Fact]
    public void ManyCallsOfASubroutineAreKeptOnceForEachGlyph()
    {
        byte[] leaf = Join(Numbers(1), [6]);
        byte[] glyph = Join(Start, Repeat(1000, CallGlobal(0)));
        Typeface face = Load(Cff2([[], .. Enumerable.Repeat(glyph, 200)], [leaf]));
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, Glyphs(201)));
        Assert.True(allocated < 20 << 20, $"{allocated} bytes");
        AssertDrawsAs(face, subset!.ToTypeface(), 1);
    }

    [Fact]
    public void AVsIndexAfterABlendIsRefused()
    {
        byte[] store = Store(2, [[0, 0x4000, 0x4000, 0, 0, 0], [0, 0, 0, 0, 0x4000, 0x4000], [0, 0, 0, 0, 0x2000, 0x4000]], ([1], 0, []), ([1, 2], 0, []));
        byte[] glyph = Join(Numbers(10, 5, 1), [16], Numbers(0), [21], Numbers(1), [15], Numbers(10, 5, 5, 1), [16], Numbers(0), [21]);
        Typeface face = Load(Cff2([[], glyph], store: store));
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], Pinned(Weight900)));
    }

    [Theory]
    [InlineData(34, 9)]
    [InlineData(36, 12)]
    [InlineData(35, 15)]
    [InlineData(37, 14)]
    public void AFlexWithMoreOperandsThanItTakesPinsAsItDraws(int flex, int operands)
    {
        byte[] glyph = Join(Start, Numbers([.. Enumerable.Range(1, operands)]), [12, (byte)flex]);
        Typeface face = Load(Cff2([[], glyph]));
        Typeface subset = FontSubsetter.Subset(face, [1], Pinned(Weight900)).ToTypeface();
        AssertDrawsAs(face, subset, 1);
    }

    [Fact]
    public void DroppingHintsFromAChainOfBlendsTakesMemoryInProportionToIt()
    {
        byte[] glyph = Join(Numbers(9), Repeat(3000, Join(Numbers(0, 1), [16])), Numbers(9), [21], Numbers(30, 30), [5]);
        Typeface face = Load(Cff2([[], glyph]));
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true, DropHinting = true }));
        Assert.True(allocated < 12 << 20, $"{allocated} bytes");
        AssertDrawsAs(face, subset!.ToTypeface(), 1);
    }

    [Fact]
    public void AWidthAndManyStemsInOneOperatorKeepEveryStem()
    {
        // 25 stems, whose mask is 4 bytes; with one stem fewer it would be 3, and the fourth byte read as endchar.
        byte[] glyph = Join(Repeat(50, 149), [18, 19, 0xFF, 0xFF, 0xFF, 0x0E], Numbers(100, 100), [21], Numbers(50), [6], Numbers(50), [7]);
        Dictionary<string, byte[]> tables = Cff2([[], glyph, []]);
        tables["hmtx"] = Join(U16(500), U16(0), U16(600), U16(0), U16(500), U16(0));
        Typeface face = Load(tables);
        Typeface subset = FontSubsetter.Subset(face, [1, 2]).ToTypeface();
        AssertDrawsAs(face, subset, 1);
    }

    [Fact]
    public void SelectorsSharingAVariationTableSubsetItOnce()
    {
        const int Selectors = 1000, Entries = 2000;
        Dictionary<string, byte[]> tables = Boxes(2);
        int shared = 10 + (11 * Selectors), defaults = shared + 4 + (5 * Entries);
        byte[] subtable = Join(
            U16(14), U32(defaults + 8), U32(Selectors),
            Join([.. Enumerable.Range(0, Selectors).Select(i => Join(U24(0xE0100 + i), U32(defaults), U32(shared)))]),
            U32(Entries), Join([.. Enumerable.Range(0, Entries).Select(i => Join(U24(0x4E00 + i), U16(1)))]),
            U32(1), U24(0x41), [0]);
        byte[] format12 = Format12();
        tables["cmap"] = Join(U16(0), U16(2), U16(0), U16(5), U32(20 + format12.Length), U16(3), U16(10), U32(20), format12, subtable);
        Typeface face = Load(tables);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, [1]));
        Assert.True(allocated < 4 << 20, $"{allocated} bytes");
        Assert.True(Table(subset!, "cmap").Length < 30_000, $"{Table(subset!, "cmap").Length} bytes");
        Typeface written = subset!.ToTypeface();
        foreach (int selector in new[] { 0xE0100, 0xE0100 + 500, 0xE0100 + 999, 0xE0100 + Selectors })
        {
            foreach (int code in new[] { 0x41, 0x4E00, 0x4E00 + Entries - 1, 0x42 })
            {
                Assert.Equal(face.Cmap.MapVariation(code, selector), written.Cmap.MapVariation(code, selector));
            }
        }
    }

    private static Typeface OverlappingCoverage(int ranges, int glyphs)
    {
        // A value for each of the first 20 glyphs, which every range gives the same indexes.
        byte[] single = Join(U16(2), U16(8 + 40), U16(4), U16(20), Repeat(20, U16(5)), Ranges(ranges, 0, 0xFFFF));
        Dictionary<string, byte[]> tables = Boxes(glyphs);
        tables["GPOS"] = Gpos(1, [single]);
        return Load(tables);
    }

    [Fact]
    public void OverlappingCoverageRangesKeepEachGlyphOnce()
    {
        FontSubset subset = FontSubsetter.Subset(OverlappingCoverage(3, 20), Glyphs(20), new SubsetOptions { LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        Assert.Equal(20 * 505, new Font(written, 1000).Shape(new string('A', 20)).Advance, 0.01);
    }

    private static byte[] Math(byte[] glyphInfo, byte[] variants)
    {
        int variantsAt = glyphInfo.Length == 0 ? 0 : 10 + glyphInfo.Length;
        return Join(U32(0x00010000), U16(0), U16(glyphInfo.Length == 0 ? 0 : 10), U16(variants.Length == 0 ? 0 : glyphInfo.Length == 0 ? 10 : variantsAt), glyphInfo, variants);
    }

    [Fact]
    public void MathKernsPastTheTableAreLeftOut()
    {
        const int Count = 12;
        int coverageAt = 4 + (8 * Count);
        int runAt = coverageAt + 10;
        byte[] kernInfo = Join(
            U16(coverageAt), U16(Count),
            Join([.. Enumerable.Range(0, Count).Select(i => Join(U16(runAt + (2 * i)), new byte[6]))]),
            Ranges(1, 0, Count - 1), Repeat(200, 0xFF));
        Dictionary<string, byte[]> tables = Boxes(Count);
        tables["MATH"] = Math(Join(U16(0), U16(0), U16(0), U16(8), kernInfo), []);
        Typeface face = Load(tables);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, Glyphs(Count), new SubsetOptions { LayoutClosure = true }));
        Assert.True(allocated < 2 << 20, $"{allocated} bytes");
        Assert.True(Table(subset!, "MATH").Length is > 0 and < 1000);
    }

    [Fact]
    public void AMathConstructionManyGlyphsShareIsBuiltOnce()
    {
        const int Count = 2000, Variants = 5000;
        int coverageAt = 10 + (2 * Count), constructionAt = coverageAt + 10;
        byte[] variants = Join(
            U16(0), U16(coverageAt), U16(0), U16(Count), U16(0), Repeat(Count, U16(constructionAt)),
            Ranges(1, 0, Count - 1), U16(0), U16(Variants), Repeat(Variants, Join(U16(1), U16(100))));
        Dictionary<string, byte[]> tables = Boxes(Count);
        tables["MATH"] = Math([], variants);
        Typeface face = Load(tables);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, Glyphs(Count), new SubsetOptions { LayoutClosure = true }));
        Assert.True(allocated < 12 << 20, $"{allocated} bytes");
        Assert.Equal(Variants, subset!.ToTypeface().Math!.GetVariants((ushort)(Count - 1), MathDirection.Vertical).Count);
    }

    [Fact]
    public void AKernSubtableLongerThanItsTableEndsTheTable()
    {
        Dictionary<string, byte[]> tables = Boxes(3);
        tables["kern"] = Join(U32(0x00010000), U32(2), U32(0x7FFFFFFF), U32(0), new byte[8]);
        Typeface face = Load(tables);
        FontSubsetter.Subset(face, [1, 2], new SubsetOptions { LayoutClosure = true });
        Assert.Equal(1, new Font(face, 20).Shape("AA").Glyphs[0]);
    }

    [Fact]
    public void AKernClassTableTooLargeForItsOffsetsIsDroppedBeforeItIsRead()
    {
        const int Count = 4000;
        byte[] classes = Join(U16(0), U16(Count), Join([.. Enumerable.Range(0, Count).Select(i => U16(14 + (2 * i)))]));
        Dictionary<string, byte[]> tables = Boxes(Count);
        tables["kern"] = Join(
            U16(0), U16(1), U16(0), U16((14 + classes.Length) & 0xFFFF), [2, 1],
            U16(2), U16(14), U16(14), U16(14 + classes.Length), classes);
        Typeface face = Load(tables);
        long allocated = Allocated(() => FontSubsetter.Subset(face, Glyphs(Count), new SubsetOptions { LayoutClosure = true }));
        Assert.True(allocated < 12 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void PairSubtablesOfEveryClassCountReadTheirSharedSecondClassesOnce()
    {
        const int Count = 4000, Subtables = 100;
        byte[] coverage = Ranges(1, 0, Count - 1), classes = Ranges(1, 0, Count - 1, 1);
        byte[][] subtables = [.. Enumerable.Range(0, Subtables).Select(i =>
        {
            int class2Count = 2000 + i, matrix = 2 * class2Count;
            return Join(U16(2), U16(16 + matrix), U16(0), U16(0), U16(16 + matrix + coverage.Length), U16(16 + matrix + coverage.Length),
                U16(1), U16(class2Count), new byte[matrix], coverage, classes);
        })];
        Dictionary<string, byte[]> tables = Boxes(Count);
        tables["GPOS"] = Gpos(2, subtables);
        Typeface face = Load(tables);
        long allocated = Allocated(() => FontSubsetter.Subset(face, Glyphs(Count), new SubsetOptions { LayoutClosure = true }));
        Assert.True(allocated < 150 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void GlyphsSharingTheirDataPastWhatGlyfHoldsAreRefused()
    {
        const int Pairs = 1000, Length = 20_000;
        byte[] shared = new byte[Length];
        Box().CopyTo(shared, 0);
        byte[] composite = Join(U16(-1), new byte[8], Join([.. Enumerable.Range(0, Pairs).Select(i => Join(U16(i < Pairs - 1 ? 0x23 : 3), U16(2 * i), U16(0), U16(0)))]));
        Dictionary<string, byte[]> tables = Boxes((2 * Pairs) + 1);
        tables["glyf"] = Join(shared, composite);
        tables["loca"] = Join(Repeat(Pairs, Join(U32(0), U32(Length))), U32(Length), U32(Length + composite.Length));
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [2 * Pairs]));
    }

    private static Typeface SharedVariationData(int glyphs, int length)
    {
        Dictionary<string, byte[]> tables = Boxes(glyphs);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = Gvar(2, [.. Enumerable.Range(0, glyphs + 1).Select(i => (long)(i % 2 == 0 ? 0 : length))], new byte[length]);
        return Load(tables);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlyphVariationDataThatOverlapsIsRefused(bool pinned)
    {
        Typeface face = SharedVariationData(200, 1000);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, Glyphs(200), pinned ? Pinned(Weight400) : new SubsetOptions { KeepVariations = true }));
    }

    [Fact]
    public void AGlyphWithFarMoreTuplesThanItsPointsCanUseIsRefused()
    {
        const int Points = 4000, Tuples = 4095;
        // Every point on the curve at the same place: the flag and its repeats.
        byte[] glyph = Join(U16(1), new byte[8], U16(Points - 1), U16(0), Repeat(Points / 250, 0x39, 249));
        // x, then y deltas of every point and the four phantom points, packed zeros, 64 at a time.
        byte[] axis = Join(Repeat((Points + 4) / 64, 0xBF), [(byte)(0x80 | (((Points + 4) % 64) - 1))]);
        byte[] data = Join([0], axis, axis);
        byte[] headers = Repeat(Tuples, Join(U16(data.Length), U16(0xA000), U16(0x4000), U16(0)));
        byte[] store = Join(U16(Tuples), U16(4 + headers.Length), headers, Repeat(Tuples, data));
        Dictionary<string, byte[]> tables = TrueType([Box(), glyph]);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = Gvar(2, [0, 0, store.Length], store);
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], Pinned(Width100)));
    }

    // A CFF2 glyph with 16,384 stems, so hint masks of 2,048 bytes, that runs one such mask `masks` times through subroutines.
    private static Typeface ManyHintMasks(int masks)
    {
        byte[] stems = Join(Repeat(512, 140), [18]);
        byte[] mask = Join([19], new byte[2048]);
        byte[] masking = Repeat(100, CallGlobal(1));
        byte[] glyph = Join(Repeat(64, CallGlobal(0)), Repeat(masks / 100, CallGlobal(2)), Start);
        return Load(Cff2([[], glyph], [stems, mask, masking]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HintMaskBytesCountAgainstTheSizeOfAnInlinedCharString(bool pinned)
    {
        Typeface face = ManyHintMasks(3000);
        SubsetOptions options = pinned ? Pinned(Width100) : new SubsetOptions { Variations = Weight900 };

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], options));
    }

    [Fact]
    public void DroppedHintMasksAreNotHeld()
    {
        Typeface face = ManyHintMasks(10_000);

        long allocated = Allocated(() => FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true, DropHinting = true, Variations = Width100 }));

        Assert.True(allocated < 8 << 20, $"{allocated} bytes");
    }

    // A CFF2 font whose one set names `regions` regions that vary along the first axis.
    private static Typeface ManyRegions(int regions, byte[] glyph)
    {
        short[][] list = [.. Enumerable.Range(0, regions).Select(i => new short[] { 0, (short)(1 + i), 0x4000, 0, 0, 0 })];
        return Load(Cff2([[], glyph], store: Store(2, list, ([.. Enumerable.Range(0, regions)], 0, []))));
    }

    [Fact]
    public void OperandsWithoutDeltasTakeNoRoomForEveryRegion()
    {
        Typeface face = ManyRegions(3000, Repeat(2000, Join(Numbers(1), [22])));
        FontSubset? subset = null;

        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, [1], Pinned(Width100)));

        Assert.True(allocated < 32 << 20, $"{allocated} bytes");
        Assert.Equal(2, subset!.ToTypeface().GlyphCount);
    }

    [Fact]
    public void OperatorsAfterABlendCountEveryRegionAgainstTheSizeLimit()
    {
        const int Regions = 500;
        // One blended moveto, then 10,000 plain ones.
        byte[] blended = Join(Numbers(1), Repeat(Regions, Numbers(1)), Numbers(1), [16, 22]);
        Typeface face = ManyRegions(Regions, Join(blended, Repeat(10_000, Join(Numbers(1), [22]))));

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], Pinned(Width100)));
    }

    [Fact]
    public void DroppingHintsAfterChainedBlendsHoldsEachOperandOnce()
    {
        // A set of no regions: 512 numbers, then "512 blend" 2,000 times, which gives the same 512 numbers back.
        byte[] blends = Repeat(100, Join(Numbers(512), [16]));
        byte[] glyph = Join(Start, Repeat(512, 140), Repeat(20, CallGlobal(0)), [6]);
        Typeface face = Load(Cff2([[], glyph], [blends], Store(2, [[0, 0x4000, 0x4000, 0, 0, 0]], ([], 0, []))));

        long allocated = Allocated(() => FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true, DropHinting = true }));

        Assert.True(allocated < 12 << 20, $"{allocated} bytes");
    }

    [Fact]
    public void PinnedCff2SetsAtOneOffsetAreWrittenOnce()
    {
        const int Sets = 2000, Regions = 500;
        short[][] regions = [.. Enumerable.Range(0, Regions).Select(i => new short[] { 0, (short)(1 + i), 0x4000, 0, 0, 0 })];
        byte[] store = Store(2, regions, ([.. Enumerable.Range(0, Regions)], 0, []));
        // Every set's offset is the first one's.
        byte[] shared = Join(U16(1), U32(BinaryPrimitives.ReadUInt32BigEndian(store.AsSpan(2)) + (4 * (Sets - 1))), U16(Sets), Repeat(Sets, U32(8 + (4 * Sets))), store[12..]);
        Typeface face = Load(Cff2([[], Start], store: shared));

        FontSubset subset = FontSubsetter.Subset(face, [1], Pinned(Width100));

        Assert.InRange(Table(subset, "CFF2").Length, 1, 40_000);
        Assert.Equal(2, subset.ToTypeface().GlyphCount);
    }

    [Fact]
    public void SimpleGlyphsSharingTheirDataCountTheirPointsWhenInstanced()
    {
        const int Count = 600;
        // 65,536 points on the curve at one place: the flag and its repeats, 530 bytes.
        byte[] glyph = Join(U16(1), new byte[8], U16(65535), U16(0), Repeat(256, 0x39, 255), [0, 0]);
        Dictionary<string, byte[]> tables = TrueType([.. Enumerable.Repeat(Array.Empty<byte>(), Count)]);
        tables["glyf"] = glyph;
        // Every even glyph names it.
        tables["loca"] = Join(Repeat(Count / 2, Join(U32(0), U32(glyph.Length))), U32(glyph.Length));
        tables["fvar"] = Fvar(1);
        tables["gvar"] = EmptyGvar(1, Count);
        Typeface face = Load(tables);
        ushort[] even = [.. Enumerable.Range(0, Count / 2).Select(i => (ushort)(2 * i))];

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, even, new SubsetOptions { Variations = Weight900 }));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void TuplesTimesPointsOfAllGlyphsStayInProportionToTheFont()
    {
        const int Points = 4000, Tuples = 3900;
        byte[] glyph = Join(U16(1), new byte[8], U16(Points - 1), U16(0), Repeat(Points / 250, 0x39, 249), [0, 0]);
        // Deltas for points 0 and 1 only, packed.
        byte[] data = [2, 1, 0, 1, 0x01, 5, 10, 0x01, 5, 10];
        byte[] headers = Join([.. Enumerable.Range(0, Tuples).Select(i => Join(U16(data.Length), U16(0xA000), U16(0x4000), U16(1 + i)))]);
        byte[] store = Join(U16(Tuples), U16(4 + headers.Length), headers, Repeat(Tuples, data));
        Dictionary<string, byte[]> tables = TrueType([Box(), glyph, glyph]);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = Gvar(2, [0, 0, store.Length, 2L * store.Length], Join(store, store));
        Typeface face = Load(tables);
        FontVariation[] between = [new FontVariation(new FontTag("wght"), 650)];

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1, 2], Pinned(between)));
    }

    [Fact]
    public void SharedTupleSizesPastAnIntAreRefused()
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        // 46,341 shared tuples of 46,341 axes.
        tables["gvar"] = Join(U16(1), U16(0), U16(46341), U16(46341), U32(20), U16(2), U16(1), U32(32), new byte[12]);
        Typeface face = Load(tables);

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true }));
    }

    [Fact]
    public void NamedInstancesTooSmallForTheirCoordinatesAreLeftOut()
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Join(Fvar(2, instanceCount: 1, instanceSize: 8), U16(256), U16(0), U32(400 << 16));
        tables["gvar"] = EmptyGvar(2, 2);
        FontSubset subset = FontSubsetter.Subset(Load(tables), [1], Pinned(Weight400));
        Assert.Equal(0, Table(subset, "fvar")[13]);
    }

    [Fact]
    public void StatValuesSharingATableWriteItOnce()
    {
        const int Offsets = 1000, Axes = 1000;
        byte[] table = Join(U16(4), U16(Axes), U16(0), U16(256), Repeat(Axes, Join(U16(0xFFFF), U32(0))));
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, 2);
        tables["STAT"] = Join(
            U32(0x00010001), U16(8), U16(2), U32(20), U16(Offsets), U32(36), U16(2),
            Tag("wght"), U16(256), U16(0), Tag("wdth"), U16(257), U16(1),
            Repeat(Offsets, U16(2 * Offsets)), table);
        FontSubset subset = FontSubsetter.Subset(Load(tables), [1], Pinned(Weight900));
        ReadOnlySpan<byte> stat = Table(subset, "STAT");
        Assert.Equal(36 + (2 * Offsets) + table.Length, stat.Length);
        Assert.Equal(Offsets, (stat[12] << 8) | stat[13]);
        Assert.True(stat.Slice(36, 2).SequenceEqual(stat.Slice(36 + (2 * Offsets) - 2, 2)));
        Assert.True(stat[(36 + (2 * Offsets))..].SequenceEqual(table));
    }

    [Fact]
    public void SharedTuplesTooLargeForTheTableAreRefused()
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = Join(U16(1), U16(0), U16(32768), U16(65535), U32(20), U16(2), U16(1), U32(32), new byte[12]);
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true }));
    }

    [Fact]
    public void MoreRowsThanASetHoldsGoIntoAnother()
    {
        const int Count = 40_000;
        byte[] rows = [.. Enumerable.Range(0, Count).Select(i => (byte)(1 + (i % 100)))];
        byte[] store = Store(2, [[0, 0x4000, 0x4000, 0, 0, 0]], ([0], Count, rows), ([0], Count, rows));
        Dictionary<string, byte[]> tables = TrueType([.. Enumerable.Repeat(Array.Empty<byte>(), Count)]);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, Count);
        tables["HVAR"] = Hvar(store, [.. Enumerable.Range(0, Count).Select(i => (uint)i)], [.. Enumerable.Range(0, Count).Select(i => 0x10000u | (uint)i)]);
        Typeface face = Load(tables);
        Typeface written = FontSubsetter.Subset(face, Glyphs(Count), Pinned(Width100)).ToTypeface();
        Typeface heavy = face.WithVariations(Weight900), cut = written.WithVariations(Weight900);
        foreach (ushort g in new ushort[] { 1, 99, 25_000, 39_999 })
        {
            Assert.Equal(heavy.GetAdvance(g), cut.GetAdvance(g));
        }
    }

    /// <summary>Glyphs whose HVAR rows are all one row of one set with <paramref name="columns"/> columns.</summary>
    private static Typeface OneWideRow(int glyphs, int columns, short[][] regions, int maps)
    {
        int[] indexes = [.. Enumerable.Range(0, columns).Select(i => i % regions.Length)];
        byte[] store = Store(2, regions, (indexes, 1, [.. Enumerable.Repeat((byte)1, columns)]));
        Dictionary<string, byte[]> tables = Boxes(glyphs);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, glyphs);
        tables["HVAR"] = Hvar(store, [.. Enumerable.Repeat<uint[]>([0], maps)]);
        return Load(tables);
    }

    [Fact]
    public void AWideRowSharedByEveryGlyphIsNotWrittenForEach()
    {
        Typeface face = OneWideRow(2000, 20_000, [[0, 0x4000, 0x4000, 0, 0, 0]], 1);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, Glyphs(2000), new SubsetOptions { KeepVariations = true }));
        Assert.True(allocated < 30 << 20, $"{allocated} bytes");
        Assert.Equal(face.WithVariations(Weight900).GetAdvance(1999), subset!.ToTypeface().WithVariations(Weight900).GetAdvance(1999));
    }

    [Fact]
    public void APinnedRowIsDecodedOnceForAllItsGlyphs()
    {
        const int Regions = 1000;
        short[][] regions = [.. Enumerable.Range(0, Regions).Select(i => new short[] { 0, (short)(1 + i), 0x4000, 0, 0, 0 })];
        Typeface face = OneWideRow(500, Regions, regions, 3);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, Glyphs(500), Pinned(Width100)));
        Assert.True(allocated < 16 << 20, $"{allocated} bytes");
        Assert.Equal(face.WithVariations(Weight900).GetAdvance(499), subset!.ToTypeface().WithVariations(Weight900).GetAdvance(499));
    }

    [Fact]
    public void KernSubtablesThatReadTheSamePairsOverAndOverAreRefused()
    {
        const int Count = 8000;
        // Each subtable is 14 bytes long and says it has 65,535 pairs.
        byte[] subtable = Join(U16(0), U16(14), U16(1), U16(0xFFFF), new byte[6]);
        Dictionary<string, byte[]> tables = Boxes(3);
        tables["kern"] = Join(U16(0), U16(Count), Repeat(Count, subtable));
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1, 2], new SubsetOptions { LayoutClosure = true }));
    }

    [Fact]
    public void VariationSetsAtOneOffsetAreReadOnce()
    {
        const int Sets = 2000, Columns = 1000;
        byte[] store = Store(2, [[0, 0x4000, 0x4000, 0, 0, 0]], [([.. new int[Columns]], 1, new byte[Columns])]);
        // Every set's offset is the first one's.
        byte[] shared = Join(U16(1), U32(BinaryPrimitives.ReadUInt32BigEndian(store.AsSpan(2)) + (4 * (Sets - 1))), U16(Sets), Repeat(Sets, U32(8 + (4 * Sets))), store[12..]);
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, 2);
        tables["HVAR"] = Hvar(shared, [0]);
        Typeface face = Load(tables);
        FontSubset? subset = null;
        long allocated = Allocated(() => subset = FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true }));
        Assert.True(allocated < 2 << 20, $"{allocated} bytes");
        Assert.Equal(face.WithVariations(Weight900).GetAdvance(1), subset!.ToTypeface().WithVariations(Weight900).GetAdvance(1));
    }

    [Fact]
    public void VariationSetsThatOverlapAreRefused()
    {
        const int Sets = 500, Columns = 64;
        // A set at every other byte of a run of 0x0040 reads as 64 rows of 64 words over 64 regions.
        short[][] regions = [.. Enumerable.Repeat(new short[] { 0, 0x4000, 0x4000, 0, 0, 0 }, Columns + 1)];
        int first = 8 + (4 * Sets), run = (2 * Sets) + 6 + (2 * Columns) + (2 * Columns * Columns);
        byte[] store = Join(
            U16(1), U32(first + run), U16(Sets), Join([.. Enumerable.Range(0, Sets).Select(i => U32(first + (2 * i)))]),
            Repeat(run / 2, U16(Columns)),
            U16(2), U16(regions.Length), Join([.. regions.Select(r => Join([.. r.Select(v => U16(v))]))]));
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, 2);
        tables["HVAR"] = Hvar(store, [0]);
        Typeface face = Load(tables);
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [1], new SubsetOptions { KeepVariations = true }));
    }

    private static void AssertDrawsAs(Typeface face, Typeface subset, ushort glyph)
    {
        foreach (FontVariation[] position in new[] { [], Weight900 })
        {
            Typeface full = face.WithVariations(position);
            var expected = new TextSink();
            var actual = new TextSink();
            full.GetGlyphOutline(glyph, expected);
            (position.Length > 0 && subset.IsVariable ? subset.WithVariations(position) : subset).GetGlyphOutline(glyph, actual);
            if (position.Length > 0 && !subset.IsVariable)
            {
                continue;
            }

            Assert.NotEmpty(expected.Verbs);
            Assert.Equal(expected.Verbs, actual.Verbs);
            Assert.Equal(expected.Ops.SelectMany(o => o), actual.Ops.SelectMany(o => o));
        }
    }
}
