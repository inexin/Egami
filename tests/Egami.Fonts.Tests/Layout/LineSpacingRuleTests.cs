using Egami.Fonts.Layout;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Line widths and line filling with spacing, trimming, hanging, tabs, ruby and right-to-left runs.</summary>
public sealed class LineSpacingRuleTests
{
    private const float Size = 16;

    private static ParagraphStyle Style(string font, float size = Size) => new()
    {
        DefaultStyle = new TextStyle { FontFamilies = [ParagraphTests.Family(font)], Size = size },
    };

    private static ParagraphStyle Cjk => Style("derived/NotoSansCJK-layout-subset.otf");

    private static ParagraphStyle Latin => Style("NotoSans-Regular.ttf");

    private static ParagraphStyle Hebrew => Style("DejaVuSans.ttf") with { Direction = TextDirection.RightToLeft };

    private static TextLayout Layout(string text, ParagraphStyle style, float width = 100_000) => Paragraph.Create(text, style).Layout(width);

    private static float Width(string text, ParagraphStyle style) => Layout(text, style).Lines[0].Width;

    [Theory]
    [InlineData("第3", 1, 1)]
    [InlineData("12月", 0, 2)]
    public void AnUprightCombinedUnitGetsNoSpacingInsideOrAroundIt(string text, int start, int length)
    {
        ParagraphStyle style = Cjk with { WritingMode = WritingMode.VerticalRl, Autospace = TextAutospace.Normal };
        var rich = new RichText(text, [new StyleSpan(start, length, new TextStyle { CombineUpright = TextCombine.All })]);

        Assert.Equal(2 * Size, Paragraph.Create(rich, style).Layout(1000).Lines[0].Width, 2);
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("ab cd")]
    public void ASoftHyphenEndingTheTextDrawsNoHyphen(string text)
    {
        Assert.Equal(Width(text, Latin), Width(text + "\u00AD", Latin), 2);
    }

    [Fact]
    public void JustifiedIdeographsFillOptimalLinesFully()
    {
        ParagraphStyle style = Cjk with { LineFill = LineFill.Optimal, Align = TextAlign.Justify };

        TextLayout layout = Layout(new string('国', 12), style, 5 * Size);

        Assert.Equal([5, 5, 2], layout.Lines.Select(l => l.End - l.Start));
    }

    [Fact]
    public void WidthsStayExactFarIntoALongText()
    {
        string line = "abcde fghij klmno";
        string text = string.Join('\n', Enumerable.Repeat(line, 6000));

        TextLayout layout = Layout(text, Style("NotoSans-Regular.ttf", 1000));

        Assert.InRange(layout.Lines[^1].Width, layout.Lines[0].Width - 1, layout.Lines[0].Width + 1);
    }

    [Fact]
    public void TheWordLengthLimitCountsTheWholeWordOnEveryLine()
    {
        ParagraphStyle style = Latin with
        {
            DefaultStyle = Latin.DefaultStyle with { Language = "en-US" },
            Hyphenation = new HyphenationOptions { Dictionaries = HyphenationDictionaries.BuiltIn, MinWordLength = 15 },
            Hyphens = Hyphens.Auto,
        };

        TextLayout layout = Layout("internationalization", style, 60);

        // Every line but the last ends at a hyphenation point, the later ones too.
        Assert.True(layout.Lines.Count >= 3);
        Assert.All(layout.Lines.SkipLast(1), l => Assert.True(l.AutoHyphen, $"the line at {l.Start}"));
    }

    [Theory]
    [InlineData("text internationalization")]
    [InlineData("text characteristically")]
    [InlineData("text incomprehensibilities")]
    [InlineData("a uncharacteristically")]
    public void OptimalLinesKeepTheConsecutiveHyphenLimit(string text)
    {
        ParagraphStyle style = Latin with
        {
            LineFill = LineFill.Optimal,
            DefaultStyle = Latin.DefaultStyle with { Language = "en-US" },
            Hyphenation = new HyphenationOptions { Dictionaries = HyphenationDictionaries.BuiltIn, MaxConsecutiveLines = 1 },
            Hyphens = Hyphens.Auto,
        };

        for (float width = 45; width <= 140; width++)
        {
            List<TextLine> lines = [.. Layout(text, style, width).Lines];
            for (int i = 1; i < lines.Count; i++)
            {
                Assert.False(lines[i - 1].AutoHyphen && lines[i].AutoHyphen, $"width {width}: two hyphenated lines at {lines[i].Start}");
            }
        }
    }

    [Fact]
    public void AHangingStopIsNotAlsoTrimmed()
    {
        ParagraphStyle style = Cjk with { SpacingTrim = TextSpacingTrim.Normal, HangingPunctuation = HangingPunctuation.AllowEnd };
        string text = new string('国', 11) + "。" + new string('国', 6);

        TextLayout layout = Layout(text, style, 170);

        Assert.All(layout.Lines, l => Assert.True(l.Width <= 170, $"{l.Width}"));
        Assert.All(layout.Lines, l => Assert.True(l.Runs.Sum(r => r.Advance) <= 170 + Size, $"{l.Width}"));
        Assert.NotEqual(12, layout.Lines[0].End);
    }

    [Theory]
    [InlineData(TextSpacingTrim.Normal)]
    [InlineData(TextSpacingTrim.TrimAdjacent)]
    public void AnOpeningBracketStartingAWrappedLineKeepsItsFullWidth(TextSpacingTrim trim)
    {
        ParagraphStyle style = Cjk with { SpacingTrim = trim };

        TextLayout layout = Layout("国国国。「国国", style, 4 * Size);

        Assert.Equal(4, layout.Lines[1].Start);
        Assert.Equal(Width("「国国", style), layout.Lines[1].Width, 2);
    }

    [Fact]
    public void BalancedLinesWrapAnOverlongWordAsGreedyLinesDo()
    {
        ParagraphStyle style = Latin with
        {
            LineFill = LineFill.Balanced,
            LineBreaking = new LineBreakOptions { OverflowWrap = OverflowWrap.Anywhere },
        };

        TextLayout layout = Layout("aaaaaaaaaaaaaaaaaaaa bb cc", style, 55);

        Assert.All(layout.Lines, l => Assert.True(l.Width <= 55, $"{l.Width}"));
    }

    [Fact]
    public void ATabAfterWideRubyStillReachesItsStop()
    {
        ParagraphStyle style = Latin with { TabStops = [new TabStop(200)], Ruby = RubyOptions.Default with { Overhang = RubyOverhang.None } };
        var rich = new RichText("X\tabc", null, null, [new RubyAnnotation(0, 1, "mmmmmmmmmm")]);

        TextLine line = Paragraph.Create(rich, style).Layout(1000).Lines[0];

        Assert.Equal(200 + Width("abc", Latin), line.Width, 1);
    }

    [Theory]
    [InlineData(TabAlignment.End, 200f)]
    [InlineData(TabAlignment.Center, 200f)]
    public void AWrappedLinesTrailingSpaceDoesNotMoveItsTabbedText(TabAlignment alignment, float stop)
    {
        ParagraphStyle style = Latin with { TabStops = [new TabStop(stop, alignment)] };

        TextLine wrapped = Layout("a\tb c " + new string('m', 16), style, 220).Lines[0];
        TextLine alone = Layout("a\tb c", style, 220).Lines[0];

        Assert.Equal(alone.Width, wrapped.Width, 2);
        Assert.Equal(alone.Runs[^1].X, wrapped.Runs.Last(r => r.Start < 5).X, 2);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongParagraphLaysOutInLinearTime()
    {
        Paragraph paragraph = Paragraph.Create(string.Concat(Enumerable.Repeat("lorem ipsum dolor ", 50_000)), Latin);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        paragraph.Layout(600);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"{clock.Elapsed}");
    }

    [Fact]
    public void LetterSpacingKeepsRightToLeftMarksOnTheirLetters()
    {
        const string text = "\u05E9\u05B8\u05DC\u05D5\u05B9\u05DD";
        ParagraphStyle spaced = Hebrew with { DefaultStyle = Hebrew.DefaultStyle with { LetterSpacing = 4 } };

        Assert.Equal(MarkOffsets(Layout(text, Hebrew)), MarkOffsets(Layout(text, spaced)));
    }

    // Where each glyph sits from the next glyph of its cluster.
    private static List<float> MarkOffsets(TextLayout layout)
    {
        List<float> offsets = [];
        foreach (LayoutRun run in layout.Lines[0].Runs)
        {
            GlyphRun glyphs = run.Glyphs!;
            for (int g = 1; g < glyphs.Count; g++)
            {
                if (glyphs.Clusters[g] == glyphs.Clusters[g - 1])
                {
                    offsets.Add(MathF.Round(glyphs.Positions[g].X - glyphs.Positions[g - 1].X, 2));
                }
            }
        }

        Assert.NotEmpty(offsets);
        return offsets;
    }

    [Fact]
    public void TheCharacterStepCentresRightToLeftWordsInTheirCells()
    {
        ParagraphStyle style = Hebrew with { CharacterStep = 25 };

        TextLine line = Layout("\u05D0\u05D1\u05D2", style).Lines[0];

        Assert.Equal(line.Width, line.Runs.Sum(r => r.Advance), 2);
    }

    [Fact]
    public void JustifiedRightToLeftLettersAreFlushAndEvenlySpaced()
    {
        const string text = "\u05D0\u05D0\u05D0\u05D0 \u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0\u05D0";
        ParagraphStyle style = Hebrew with { Align = TextAlign.Justify, Justify = TextJustify.InterCharacter };

        TextLayout layout = Layout(text, style, 70);

        // The first line's four letters, left to right: equal steps, and the first letter ends at the line's width. The
        // trailing space hangs past the left edge.
        List<float> x = [.. layout.Lines[0].Runs
            .SelectMany(r => r.Glyphs!.Positions.ToArray().Select((p, i) => (p.X, Cluster: r.Glyphs!.Clusters[i])))
            .Where(g => g.Cluster < 4).Select(g => g.X).Order()];
        Assert.Equal(4, x.Count);
        float natural = Width("\u05D0", Hebrew);
        Assert.Equal(x[1] - x[0], x[2] - x[1], 2);
        Assert.Equal(x[2] - x[1], x[3] - x[2], 2);
        Assert.Equal(0, x[0], 1);
        Assert.Equal(70, x[3] + natural, 1);
    }

    [Theory]
    [InlineData("\u05D0\u05D1")]
    [InlineData("\u0627\u0628")]
    public void RightToLeftRubyReadsRightToLeft(string ruby)
    {
        var rich = new RichText("ab", null, null, [new RubyAnnotation(0, 2, ruby)]);

        TextLine line = Paragraph.Create(rich, Style("DejaVuSans.ttf")).Layout(1000).Lines[0];

        List<(float X, int Cluster)> glyphs = [];
        foreach (LayoutRun run in line.AnnotationRuns)
        {
            GlyphRun g = run.Glyphs!;
            for (int i = 0; i < g.Count; i++)
            {
                glyphs.Add((g.Positions[i].X, g.Clusters[i]));
            }
        }

        Assert.Equal(glyphs.Select(g => g.Cluster).OrderDescending(), glyphs.OrderBy(g => g.X).Select(g => g.Cluster));
    }
}
