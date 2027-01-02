using System.Text;

using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests.Shaping;

/// <summary>Feature settings, glyph closures, kern tables, unsafe flags, shaping limits and span checks.</summary>
public sealed class ShapingDetailTests
{
    private static readonly FontTag s_kern = new("kern");

    private static Font DejaVu => new(TestFonts.Load("DejaVuSans.ttf"), 16);

    [Theory]
    [InlineData("k\u0165rn")]
    [InlineData("ke\u0001n")]
    [InlineData("\u00E9")]
    public void AFeatureTagIsPrintableAscii(string text) => Assert.False(FontFeature.TryParse(text, out _));

    [Theory]
    [InlineData("kern[]", "kern")]
    [InlineData("\"liga\" 0", "liga=0")]
    [InlineData("liga off", "liga=0")]
    [InlineData("liga[] on", "liga")]
    [InlineData("aalt 2", "aalt=2")]
    public void FeatureSettingsAreReadAsHarfBuzzReadsThem(string text, string same) =>
        Assert.Equal(FontFeature.Parse(same), FontFeature.Parse(text));

    [Theory]
    [InlineData("liga=")]
    [InlineData("liga x")]
    public void AValueThatIsNeitherANumberNorOnOrOffIsRefused(string text) => Assert.False(FontFeature.TryParse(text, out _));

    [Fact]
    public void RunsThatDifferOnlyInAFeaturesPositionsShareAPlan()
    {
        Typeface face = Typeface.FromMemory(TestFonts.Bytes("DejaVuSans.ttf"));
        Font font = new(face, 16);
        ushort f = font.Shape("f").Glyphs[0];
        OpenTypeLayoutTables tables = OpenTypeLayoutTables.For(face);
        int before = tables.PlanCount;

        for (int start = 0; start <= 2; start += 2)
        {
            ShapingOptions options = new() { Features = [new FontFeature(new FontTag("liga"), 0, start, start + 2)] };
            GlyphRun shaped = font.Shape("fifi", options);

            // The pair in the range stays two letters, the other is a ligature.
            Assert.Equal(3, shaped.Count);
            Assert.Equal(f, shaped.Glyphs[start == 0 ? 0 : 1]);
        }

        Assert.Equal(before + 1, tables.PlanCount);
    }

    [Fact]
    public void AClassIsIntersectedApartAtARulesFirstAndLaterPositions()
    {
        // Context format 2: glyphs 10 and 11 are class 1, but only 10 is covered. The rule 1, 1 calls lookup 1 at its first
        // glyph and lookup 2 (11 to 20) at its second.
        byte[] context = new Be().U16(2).U16(12).U16(18).U16(2).U16(0).U16(28)
            .Add(Coverage(10))
            .U16(1).U16(10).U16(2).U16(1).U16(1)
            .U16(1).U16(4).U16(2).U16(2).U16(1).U16(0).U16(1).U16(1).U16(2)
            .ToArray();

        GlyphBitSet glyphs = Close(Gsub(Lookup(5, context), Lookup(1, Single(30, 31)), Lookup(1, Single(11, 20))), 10, 11);

        Assert.True(glyphs.Contains(20));
    }

    [Fact]
    public void ARuleOfClassZeroWithNoClassTableMatchesAnyGlyph()
    {
        // Chain context format 2 with no lookahead class table: the lookahead of class 0 is any glyph.
        byte[] context = new Be().U16(2).U16(16).U16(0).U16(22).U16(0).U16(2).U16(0).U16(30)
            .Add(Coverage(5))
            .U16(1).U16(5).U16(1).U16(1)
            .U16(1).U16(4).U16(0).U16(1).U16(1).U16(0).U16(1).U16(0).U16(1)
            .ToArray();

        GlyphBitSet glyphs = Close(Gsub(Lookup(6, context), Lookup(1, Single(5, 9))), 5);

        Assert.True(glyphs.Contains(9));
    }

    [Fact]
    public void TheFirstColumnOfAClassKernTableIsRead()
    {
        // Format 2: rows of one value; 'A' (glyph 1) is the only left glyph and no right glyph is listed, so all are column 0.
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["kern"] = new Be().U16(0).U16(1)
            .U16(0).U16(26).U16(0x0201)
            .U16(2).U16(14).U16(20).U16(24)
            .U16(1).U16(1).U16(24)
            .U16(0).U16(0)
            .U16(unchecked((ushort)-100))
            .ToArray();

        GlyphBuffer glyphs = TextShaper.Shape("AA", new Font(Load(tables), 1000), new ShapingOptions()).Lines[0].Runs[0].Glyphs;

        Assert.Equal(900, glyphs.Advance, 2);
    }

    [Theory]
    [InlineData(0x0000, 0x0001, 0x0003)]
    [InlineData(0x00010000, 0x0000, 0x2000)]
    public void AKernSubtableOfOtherValuesIsNotAdded(long header, int plain, int other)
    {
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["kern"] = header == 0
            ? new Be().U16(0).U16(2)
                .U16(0).U16(20).U16(plain).U16(1).U16(6).U16(0).U16(0).U16(1).U16(1).U16(unchecked((ushort)-50))
                .U16(0).U16(20).U16(other).U16(1).U16(6).U16(0).U16(0).U16(1).U16(1).U16(30)
                .ToArray()
            : new Be().U32(header).U32(2)
                .U32(22).U16(plain).U16(0).U16(1).U16(6).U16(0).U16(0).U16(1).U16(1).U16(unchecked((ushort)-50))
                .U32(22).U16(other).U16(0).U16(1).U16(6).U16(0).U16(0).U16(1).U16(1).U16(30)
                .ToArray();

        Typeface face = Load(tables);

        Assert.Equal(-50, face.TryGetTable(s_kern, out ReadOnlyMemory<byte> kern) ? KernPairs.Read(kern.Span, 0)!.Get(1, 1) : 0);
    }

    [Fact]
    public void AFailedReverseChainMarksWhatItLookedAtUnsafeToConcat()
    {
        // 'A' (glyph 1) would become glyph 2 before another glyph 2, which the text does not have.
        byte[] reverse = new Be().U16(1).U16(14).U16(0).U16(1).U16(20).U16(1).U16(2)
            .Add(Coverage(1)).Add(Coverage(2))
            .ToArray();
        Dictionary<string, byte[]> tables = Boxes(3);
        tables["GSUB"] = Gsub(Lookup(8, reverse));

        LayoutBuffer buffer = new();
        int[] codePoints = ['A', 'A'];
        int[] clusters = [0, 1];
        RunShaper.Shape(Load(tables), codePoints, clusters, new RunRequest { ProduceUnsafeToConcat = true }, buffer);

        Assert.NotEqual(0u, buffer.Info[1].Mask & LayoutBuffer.FlagUnsafeToConcat);
    }

    [Fact]
    public async Task GlyphsArePositionedWhenSubstitutionPassesItsLimits()
    {
        // 'A' becomes 1,000 glyphs, so 100 of them are more than a run may hold.
        var multiple = new Be().U16(1).U16(8 + 2002).U16(1).U16(8).U16(1000);
        for (int i = 0; i < 1000; i++)
        {
            multiple.U16(1);
        }

        multiple.Add(Coverage(1));
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["GSUB"] = Gsub(Lookup(2, multiple.ToArray()));

        Font font = new(Load(tables), 1000);

        // A thread of its own: the limit is on growing the buffer a thread keeps, which an earlier test may have grown already.
        GlyphBuffer glyphs = await Task.Factory.StartNew(
            () => TextShaper.Shape(new string('A', 100), font, new ShapingOptions()).Lines[0].Runs[0].Glyphs,
            TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.Equal(100, glyphs.Count);
        Assert.Equal(50_000, glyphs.Advance, 2);
    }

    [Fact]
    public void CoveragesOfBillionsOfGlyphsSpendTheSanitizersWork()
    {
        // A single substitution whose coverage has 32,769 ranges of every glyph.
        const int Ranges = 32_769;
        var single = new Be().U16(1).U16(6).U16(0).U16(2).U16(Ranges);
        for (int i = 0; i < Ranges; i++)
        {
            single.U16(0).U16(0xFFFF).U16(0);
        }

        Assert.False(LayoutSanitizer.SanitizeLayout(Gsub(Lookup(1, single.ToArray())), false));
    }

    [Theory]
    [InlineData(0, 5, 0, 0)]
    [InlineData(0, 5, 2, 0)]
    [InlineData(0, 0, 0, 5)]
    public void AnEmptySpanOverlapsNothing(int start, int length, int emptyStart, int emptyLength)
    {
        TextSpan[] spans = [new TextSpan(start, length), new TextSpan(emptyStart, emptyLength)];

        ShapedText shaped = TextShaper.Shape("hello", DejaVu, new ShapingOptions { Spans = spans });

        Assert.Equal(5, shaped.Lines[0].Runs.Sum(run => run.Glyphs.Count));
    }

    private static byte[] Coverage(int glyph) => new Be().U16(1).U16(1).U16(glyph).ToArray();

    private static byte[] Single(int glyph, int by) => new Be().U16(1).U16(6).U16(by - glyph).Add(Coverage(glyph)).ToArray();

    private static byte[] Lookup(int type, byte[] subtable) => new Be().U16(type).U16(0).U16(1).U16(8).Add(subtable).ToArray();

    // A GSUB whose 'ccmp' feature has the first lookup.
    private static byte[] Gsub(params byte[][] lookups)
    {
        var list = new Be().U16(lookups.Length);
        int at = 2 + (2 * lookups.Length);
        foreach (byte[] lookup in lookups)
        {
            list.U16(at);
            at += lookup.Length;
        }

        foreach (byte[] lookup in lookups)
        {
            list.Add(lookup);
        }

        return new Be().U32(0x00010000).U16(10).U16(30).U16(44)
            .U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0)
            .U16(1).Tag("ccmp").U16(8).U16(0).U16(1).U16(0)
            .Add(list.ToArray())
            .ToArray();
    }

    private static GlyphBitSet Close(byte[] gsub, params uint[] input)
    {
        var glyphs = new GlyphBitSet(100);
        foreach (uint glyph in input)
        {
            glyphs.Add(glyph);
        }

        GsubClosure.Close(new LayoutTable(gsub, false), new HashSet<uint> { 0x63636D70 }, glyphs);
        return glyphs;
    }
}
