using System.Text;

using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests.Shaping;

/// <summary>Run order, line heights, font fallback, glyph closures, layout tables and word lists.</summary>
public sealed class ShapingRuleTests
{
    private static readonly FontTag s_gpos = new("GPOS");
    private static readonly string[] s_fallbackFonts =
        ["DejaVuSans.ttf", "NotoSans-Regular.ttf", "Roboto-Regular.ttf", "SourceSans3-Regular.otf", "SourceSerif4-Regular.otf"];

    private static Font Font(string file = "DejaVuSans.ttf") => new(TestFonts.Load(file), 16);

    [Theory]
    [InlineData("\u05D0\u05D1\t\u05D2\u05D3", TextDirection.LeftToRight, 0)]
    [InlineData("abc\tdef", TextDirection.RightToLeft, 4)]
    public void RunsOnBothSidesOfATabKeepTheirOrder(string text, TextDirection direction, int leftmost)
    {
        ShapedText shaped = TextShaper.Shape(text, Font(), new ShapingOptions { Direction = direction });

        Assert.Equal(leftmost, shaped.Lines[0].Runs[0].Start);
    }

    [Fact]
    public void ALineOfOnlyATabIsAsHighAsAnyOther()
    {
        ShapedText shaped = TextShaper.Shape("a\n\t\nb", Font(), new ShapingOptions());

        ShapedLine first = shaped.Lines[0], tab = shaped.Lines[1];
        Assert.Equal((first.Ascent, first.Descent, first.LineHeight), (tab.Ascent, tab.Descent, tab.LineHeight));
    }

    [Theory]
    [InlineData(HyphenationFormat.LibHyphen, "UTF-8\nLEFTHYPHENMIN 4\nRIGHTHYPHENMIN 5\nhy1ph\n")]
    [InlineData(HyphenationFormat.Auto, "UTF-8\nLEFTHYPHENMIN 4\nRIGHTHYPHENMIN 5\nhy1ph\n")]
    [InlineData(HyphenationFormat.TeX, "% hyphenmins:\n%     typesetting:\n%         left: 4\n%         right: 5\n\\patterns{a1b}")]
    public void AByteOrderMarkDoesNotHideAHyphenationFilesMinimums(HyphenationFormat format, string text)
    {
        Hyphenator hyphenator = LoadHyphenator("\uFEFF" + text, format);

        Assert.Equal((4, 5), (hyphenator.MinBefore, hyphenator.MinAfter));
    }

    [Fact]
    public void AByteOrderMarkIsNotPartOfTheFirstPattern()
    {
        Hyphenator hyphenator = LoadHyphenator("\uFEFFa1b\n", HyphenationFormat.PatternList);
        Span<int> points = stackalloc int[8];

        Assert.Equal(1, hyphenator.GetPoints("abxxx", points, 1, 1));
    }

    private static Hyphenator LoadHyphenator(string text, HyphenationFormat format) =>
        Hyphenator.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)), format);

    [Fact]
    public void AddingAWordDoesNotListTheWordsAlreadyThere()
    {
        // Every 18 letter word over "ab": many words in a graph of a few dozen edges.
        WordDictionary all = WordDictionary.FromWords(Enumerable.Range(0, 1 << 18)
            .Select(n => string.Create(18, n, (chars, bits) =>
            {
                for (int i = 0; i < chars.Length; i++)
                {
                    chars[i] = (bits & (1 << i)) == 0 ? 'a' : 'b';
                }
            })));

        long before = GC.GetAllocatedBytesForCurrentThread();
        WordDictionary more = all.WithWords(["abc"]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 1 << 20);
        Assert.Equal(all.Count + 1, more.Count);
        Assert.True(more.Contains("abc"));
        Assert.True(more.Contains("ababababababababab"));
    }

    [Fact]
    public void WordsAddedToALargeDictionaryJoinItsOwn()
    {
        WordDictionary thai = WordDictionaries.LoadBuiltIn("th");
        string[] added = ["abc", "abd", "xyz", "\u0E01\u0E01\u0E01\u0E01\u0E01", thai.Graph.Words().First()];

        WordDictionary more = thai.WithWords(added);

        WordDictionary rebuilt = WordDictionary.FromWords(thai.Graph.Words().Concat(added));
        Assert.Equal(rebuilt.Count, more.Count);
        Assert.Equal(rebuilt.Graph.Words(), more.Graph.Words());
        using var saved = new MemoryStream();
        more.Save(saved);
        saved.Position = 0;
        Assert.Equal(more.Count, WordDictionary.Load(saved).Count);
    }

    [Fact]
    public void FallbackFindsAFaceThatMapsTheWholeCluster()
    {
        Typeface[] faces = [.. s_fallbackFonts
            .Select(f => TestFonts.Load(f)).OrderBy(f => f.FamilyName, StringComparer.OrdinalIgnoreCase)];
        (Typeface partial, Typeface full, int mark) = (
            from a in Enumerable.Range(0, faces.Length)
            from b in Enumerable.Range(a + 1, faces.Length - a - 1)
            from m in Enumerable.Range(0x300, 0x70)
            where faces[a].GetGlyph('q') != 0 && faces[a].GetGlyph((char)m) == 0 && faces[b].GetGlyph('q') != 0 && faces[b].GetGlyph((char)m) != 0
            select (faces[a], faces[b], m)).First();
        var fonts = new FontCollection();
        fonts.Add(partial);
        fonts.Add(full);

        bool found = new SystemFontFallback(fonts).TryResolve($"q{(char)mark}", Script.Latin, null, FontStyle.Normal, out Typeface? face);

        Assert.True(found);
        Assert.Equal(full.FamilyName, face!.FamilyName);
    }

    [Fact]
    public void FallbackPassesOverAFaceThatCannotBeLoaded()
    {
        // Roboto without its 'loca' table indexes, as its names are whole, and fails to load.
        byte[] damaged = TestFonts.Bytes("Roboto-Regular.ttf");
        int entry = damaged.AsSpan().IndexOf("loca"u8);
        "locx"u8.CopyTo(damaged.AsSpan(entry));
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "a.ttf"), damaged);
            var fonts = new FontCollection();
            fonts.AddDirectory(directory);
            fonts.AddFile(TestFonts.FontPath("SourceSans3-Regular.otf"));

            bool found = new SystemFontFallback(fonts).TryResolve("q", Script.Latin, null, FontStyle.Normal, out Typeface? face);

            Assert.True(found);
            Assert.Equal("Source Sans 3", face!.FamilyName);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TheClosureFollowsClassZeroBesideARangeAtGlyphZero()
    {
        // Glyph 50 (input class 1) before a lookahead of class 0; the lookahead classes list only glyphs 0 to 10.
        byte[] context = new Be().U16(2).U16(16).U16(22).U16(22).U16(30).U16(2).U16(0).U16(40)
            .Add(Coverage(50))
            .U16(1).U16(50).U16(1).U16(1)
            .U16(2).U16(1).U16(0).U16(10).U16(1)
            .U16(1).U16(4).U16(0).U16(1).U16(1).U16(0).U16(1).U16(0).U16(1)
            .ToArray();

        GlyphBitSet glyphs = Close(Gsub(Lookup(6, context), Lookup(1, Single(50, 60))), 50);

        Assert.True(glyphs.Contains(60));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ContextsOfManyClassesCloseInLinearTime()
    {
        const int Count = 30_000;
        var context = new Be().U16(2).U16(8 + (2 * Count)).U16(16 + (2 * Count)).U16(Count);
        for (int i = 0; i < Count; i++)
        {
            context.U16(14 + (2 * Count));
        }

        context.Add(Coverage(1)).U16(0).U16(1).U16(0).U16(Count);
        for (int i = 0; i < Count; i++)
        {
            context.U16(0xFFFF);
        }

        byte[] gsub = Gsub(Lookup(5, context.ToArray(), 60));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Close(gsub, 1);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    private static byte[] Coverage(int glyph) => new Be().U16(1).U16(1).U16(glyph).ToArray();

    private static byte[] Single(int glyph, int by) => new Be().U16(1).U16(6).U16(by - glyph).Add(Coverage(glyph)).ToArray();

    // A lookup whose offsets all point at one subtable.
    private static byte[] Lookup(int type, byte[] subtable, int times = 1)
    {
        var lookup = new Be().U16(type).U16(0).U16(times);
        for (int i = 0; i < times; i++)
        {
            lookup.U16(6 + (2 * times));
        }

        return lookup.Add(subtable).ToArray();
    }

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

    // A 'size' feature: design size 100, subfamily 1, name 256, range 80 to 120.
    private static readonly byte[] s_size = [0, 100, 0, 1, 1, 0, 0, 80, 0, 120];

    // A GPOS with a 'kern' feature and a 'size' feature whose parameters, after the feature list, are at the offset given.
    private static byte[] SizeGpos(int offset, byte[] parameters) => new Be().U32(0x00010000).U16(10).U16(32).U16(66)
        .U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(2).U16(0).U16(1)
        .U16(2).Tag("kern").U16(14).Tag("size").U16(20).U16(0).U16(1).U16(0).U16(offset).U16(0).Add(parameters)
        .U16(1).U16(4).U16(1).U16(0).U16(1).U16(8).U16(1).U16(8).U16(4).U16(50).U16(1).U16(1).U16(1)
        .ToArray();

    [Theory]
    [InlineData(4, 100, true)] // from the feature, as the specification says
    [InlineData(24, 100, true)] // from the feature list
    [InlineData(4, 0, false)] // no design size
    [InlineData(4, 200, false)] // outside its range
    public void UnsoundSizeParametersKeepTheTable(int offset, int designSize, bool kept)
    {
        byte[] parameters = [0, (byte)designSize, .. s_size.AsSpan(2)];
        byte[] gpos = SizeGpos(offset, parameters);
        Assert.True(LayoutSanitizer.SanitizeLayout(gpos, true));

        Dictionary<string, byte[]> tables = Boxes(2);
        tables["GPOS"] = gpos;
        FontSubset subset = FontSubsetter.Subset(Load(tables), Glyphs(2), new SubsetOptions { LayoutClosure = true, LayoutFeatures = [new FontTag("kern"), new FontTag("size")] });

        bool written = subset.ToTypeface().TryGetTable(s_gpos, out ReadOnlyMemory<byte> table) && table.Span.IndexOf(parameters) >= 0;
        Assert.Equal(kept, written);
    }

    [Theory]
    [InlineData(442, true)] // the table lengths of a listed font
    [InlineData(446, false)]
    public void GdefTablesKnownToBeWrongAreNotUsed(int gdefLength, bool ignored)
    {
        byte[] font = File.ReadAllBytes(Path.Combine(TestFonts.Root, "tests", "fonts", "DejaVuSans.ttf"));
        ushort quote = Typeface.FromMemory(font).GetGlyph('"');

        // Glyph classes that call the quote a mark, and empty GSUB and GPOS tables.
        byte[] gdef = new Be().U32(0x00010000).U16(12).U16(0).U16(0).U16(0).U16(2).U16(1).U16(quote).U16(quote).U16(3).ToArray();
        byte[] gsub = new Be().U32(0x00010000).U16(0).U16(0).U16(0).ToArray();
        byte[] gpos = [.. gsub];
        Array.Resize(ref gdef, gdefLength);
        Array.Resize(ref gsub, 2874);
        Array.Resize(ref gpos, 42038);
        font = LoadableFontTests.WithTable(LoadableFontTests.WithTable(LoadableFontTests.WithTable(font, "GDEF", gdef), "GSUB", gsub), "GPOS", gpos);

        Typeface face = Typeface.FromMemory(font);
        Assert.Equal(ignored, new Font(face, 16).Shape("\"a").Positions[1].X > 0);
        Assert.Equal(!ignored, face.Layout.HasGlyphClasses);

        FontSubset subset = FontSubsetter.Subset(face, [quote], new SubsetOptions { LayoutClosure = true });
        Assert.Equal(!ignored, subset.ToTypeface().Layout.HasGlyphClasses);
    }
}
