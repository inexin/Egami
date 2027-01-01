using Egami.Fonts.Layout;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Custom kinsoku sets, hanging punctuation, punctuation trimming, autospace and the character step.</summary>
public sealed class EastAsianSpacingTests
{
    private const float Size = 20;

    private static readonly ParagraphStyle Cjk = new()
    {
        DefaultStyle = new TextStyle { FontFamilies = [ParagraphTests.Family("derived/NotoSansCJK-layout-subset.otf")], Size = Size },
    };

    private static List<int> Breaks(string text, LineBreakOptions options = default)
    {
        List<int> result = [];
        foreach (LineBreak b in LineBreaks.Enumerate(text, options))
        {
            result.Add(b.Index);
        }

        return result;
    }

    private static TextLayout Layout(string text, ParagraphStyle style, float width = 1000) => Paragraph.Create(text, style).Layout(width);

    private static float Width(string text, ParagraphStyle style) => Layout(text, style).Lines[0].Width;

    private static float FirstGlyph(TextLine line) => line.Runs[0].X + line.Runs[0].Glyphs!.Positions[0].X;

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, 20, 0)]
    [InlineData(TextSpacingTrim.Normal, 20, 0)]
    [InlineData(TextSpacingTrim.TrimAdjacent, 10, 0)]
    [InlineData(TextSpacingTrim.Normal, 20, 5)]
    [InlineData(TextSpacingTrim.Normal, 20, 0, "\u201Cab")]
    public void AMarkAtALineStartKeepsToTheCharacterGrid(TextSpacingTrim trim, float step, float spacing, string starting = "\u300C\u5927\u5927")
    {
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = step, DefaultStyle = Cjk.DefaultStyle with { LetterSpacing = spacing }, LineBreaking = new LineBreakOptions { Strictness = LineBreakStrictness.Anywhere } };
        string text = "\u5927\u5927\u300D" + starting;

        // The opening mark, trimmed against the closing one, starts the second line and stands in its cells as it did there.
        TextLine whole = Layout(text, grid).Lines[0];
        TextLayout layout = Layout(text, grid, Layout(text[..3], grid).Lines[0].Width);
        TextLine second = layout.Lines.Single(line => line.Start == 3);

        Assert.Equal(0, second.Width % step, 2);
        Assert.Equal(GlyphAt(whole, 4) - GlyphAt(whole, 3), GlyphAt(second, 1) - GlyphAt(second, 0), 2);
        Assert.Equal(whole.Width - Layout(text[..3], grid).Lines[0].Width, second.Width, 2);

        static float GlyphAt(TextLine line, int index) =>
            line.Runs.SelectMany(run => run.Glyphs!.Positions.ToArray()).ElementAt(index).X;
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, "\u201C")]
    [InlineData(TextSpacingTrim.Normal, "\u201C")]
    [InlineData(TextSpacingTrim.Normal, "\u2018")]
    public void ALineThatStartsWithAQuoteOnAGridIsAsWideAsItsGlyphs(TextSpacingTrim trim, string quote)
    {
        // The quote shares cells with the narrow text after it, which may go on to the next line.
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = Size, LineBreaking = new LineBreakOptions { Strictness = LineBreakStrictness.Anywhere } };

        for (int letters = 1; letters <= 12; letters++)
        {
            TextLayout layout = Layout("\u5927\u5927\u300D" + quote + "abcdefghijkl"[..letters], grid, 3 * Size);

            Assert.Equal(3, layout.Lines[1].Start);
            Assert.All(layout.Lines, line => Assert.Equal(line.Runs.Sum(run => run.Advance), line.Width, 2));
        }
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, "")]
    [InlineData(TextSpacingTrim.Normal, "")]
    [InlineData(TextSpacingTrim.Normal, "\u202E")]
    public void AMarkAtAColumnsStartStaysInTheMiddleOfItsColumn(TextSpacingTrim trim, string over)
    {
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = Size, WritingMode = WritingMode.VerticalRl };
        string text = over + "\u5927\u5927\u300D\u300C\u5927\u5927";

        TextLine whole = Layout(text, grid).Lines[0];
        TextLine second = Layout(text, grid, 3 * Size).Lines.Single(line => line.Start == over.Length + 3);

        Assert.Equal(Across(whole, over.Length + 3), Across(second, over.Length + 3), 2);

        static float Across(TextLine line, int cluster)
        {
            foreach (LayoutRun run in line.Runs)
            {
                int at = run.Glyphs!.Clusters.IndexOf(cluster);
                if (at >= 0)
                {
                    return run.Glyphs.Positions[at].X;
                }
            }

            throw new InvalidOperationException("No glyph for the mark.");
        }
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent)]
    [InlineData(TextSpacingTrim.Normal)]
    public void TheMinContentWidthHoldsAMarkGivenItsHalfBackAtALineStart(TextSpacingTrim trim)
    {
        ParagraphStyle style = Cjk with { SpacingTrim = trim };
        const string text = "\u5927\u300D\u300C\u5927\u3002";
        float narrowest = Layout(text, style).MinIntrinsicWidth;
        Assert.All(Layout(text, style, narrowest).Lines, line => Assert.True(line.Width <= narrowest + 0.01f, $"{line.Width} > {narrowest}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALineBrokenInsideAWordHoldsAMarkGivenItsHalfBack(bool hyphenated)
    {
        ParagraphStyle latin = AutoHyphenTests.Style(hyphens: hyphenated ? Hyphens.Auto : Hyphens.Manual);
        ParagraphStyle style = latin with
        {
            DefaultStyle = latin.DefaultStyle with { FontFamilies = [.. latin.DefaultStyle.FontFamilies!, .. Cjk.DefaultStyle.FontFamilies!] },
            LineBreaking = new LineBreakOptions { OverflowWrap = hyphenated ? OverflowWrap.Normal : OverflowWrap.Anywhere },
            SpacingTrim = TextSpacingTrim.TrimAdjacent,
        };
        const string text = "\u5927\u300D\u300Chyphenation";

        // The line the mark starts breaks the word where it would if the text began there, untrimmed.
        for (int width = 20; width <= 120; width++)
        {
            TextLayout layout = Layout(text, style, width);
            TextLine alone = Layout(text[2..], style, width).Lines[0];

            TextLine? started = layout.Lines.SingleOrDefault(line => line.Start == 2);
            if (started is not null)
            {
                Assert.True(started.Length == alone.Length, $"At {width}: {started.Length} for {alone.Length}");
                Assert.Equal(alone.Width, started.Width, 2);
            }
        }
    }

    [Theory]
    [InlineData(EllipsisPosition.End)]
    [InlineData(EllipsisPosition.Middle)]
    [InlineData(EllipsisPosition.Start)]
    public void AnEllipsizedLineHoldsAMarkGivenItsHalfBack(EllipsisPosition position)
    {
        ParagraphStyle style = Cjk with { SpacingTrim = TextSpacingTrim.TrimAdjacent, MaxLines = 2, EllipsisPosition = position };
        for (float width = 40; width <= 90; width += 1)
        {
            TextLayout layout = Layout("\u5927\u5927\u300D\u300C\u5927\u5927\u5927\u5927\u5927", style, width);

            Assert.All(layout.Lines, line => Assert.True(line.Width <= width + 0.01f, $"{line.Width} > {width}"));
            Assert.All(layout.Lines, line => Assert.Equal(line.Runs.Sum(run => run.Advance), line.Width, 2));
        }
    }

    [Fact]
    public void NoBreakBeforeReplacesTheRulesForWideCharacters()
    {
        Assert.Equal([2, 3], Breaks("\u4EBA\u300D\u4EBA"));
        Assert.Equal([1, 2, 3], Breaks("\u4EBA\u300D\u4EBA", new LineBreakOptions { NoBreakBefore = "" }));
        Assert.Equal([2], Breaks("\u4EBA\u4EBA", new LineBreakOptions { NoBreakBefore = "\u4EBA" }));

        // A small kana in the set keeps to the character before it, whatever the strictness says.
        Assert.Equal([1, 2, 3], Breaks("\u304B\u3063\u3053"));
        Assert.Equal([2, 3], Breaks("\u304B\u3063\u3053", new LineBreakOptions { NoBreakBefore = "\u3063" }));

        // Characters that are not wide keep Unicode's rules.
        Assert.Equal([2], Breaks("a)", new LineBreakOptions { NoBreakBefore = "" }));
    }

    [Fact]
    public void NoBreakAfterReplacesTheRulesForWideCharacters()
    {
        Assert.Equal([1, 3], Breaks("\u4EBA\u300C\u4EBA"));
        Assert.Equal([1, 2, 3], Breaks("\u4EBA\u300C\u4EBA", new LineBreakOptions { NoBreakAfter = "" }));
        Assert.Equal([2], Breaks("\u4EBA\u4EBA", new LineBreakOptions { NoBreakAfter = "\u4EBA" }));
    }

    [Fact]
    public void ParagraphsBreakByTheCustomSets()
    {
        // Three ideographs fit; the closing bracket after them may start the next line only without kinsoku.
        string text = "\u4EBA\u4EBA\u4EBA\u300D";
        float width = Width("\u4EBA\u4EBA\u4EBA", Cjk) + 0.5f;

        Assert.Equal(2, Layout(text, Cjk, width).Lines[1].Start);
        ParagraphStyle off = Cjk with { LineBreaking = new LineBreakOptions { NoBreakBefore = "" } };
        Assert.Equal(3, Layout(text, off, width).Lines[1].Start);
    }

    [Fact]
    public void AStopHangsOnlyWhenTheLineDoesNotFitWithoutIt()
    {
        string text = "\u4EBA\u4EBA\u4EBA\u3002";
        float three = Width("\u4EBA\u4EBA\u4EBA", Cjk);
        float width = three + 0.5f;

        Assert.Equal(2, Layout(text, Cjk, width).Lines.Count);

        TextLayout hung = Layout(text, Cjk with { HangingPunctuation = HangingPunctuation.AllowEnd }, width);
        Assert.Single(hung.Lines);
        Assert.Equal(three, hung.Lines[0].Width, 2);

        TextLayout roomy = Layout(text, Cjk with { HangingPunctuation = HangingPunctuation.AllowEnd });
        Assert.Equal(Width(text, Cjk), roomy.Lines[0].Width, 2);

        TextLayout forced = Layout(text, Cjk with { HangingPunctuation = HangingPunctuation.ForceEnd });
        Assert.Equal(three, forced.Lines[0].Width, 2);
    }

    [Fact]
    public void HangingCharactersReplaceTheStops()
    {
        string text = "\u4EBA\u4EBA\u4EBA\u300D";
        float three = Width("\u4EBA\u4EBA\u4EBA", Cjk);
        ParagraphStyle style = Cjk with
        {
            HangingPunctuation = HangingPunctuation.ForceEnd,
            HangingCharacters = "\u300D",
        };

        Assert.Equal(three, Width(text, style), 2);
        Assert.Equal(Width("\u4EBA\u4EBA\u4EBA\u3002", Cjk), Width("\u4EBA\u4EBA\u4EBA\u3002", style), 2);
    }

    [Fact]
    public void AdjacentPunctuationCollapses()
    {
        string text = "\u4EBA\u300D\u300C\u4EBA";
        float full = Width(text, Cjk);
        float half = Width("\u300D", Cjk) / 2;

        // The opening bracket after a closing one is set half-width; the closing one keeps its width before an opening
        // bracket of the same size.
        Assert.Equal(full - half, Width(text, Cjk with { SpacingTrim = TextSpacingTrim.TrimAdjacent }), 2);
        Assert.Equal(full - (2 * half), Width(text, Cjk with { SpacingTrim = TextSpacingTrim.TrimAll }), 2);
        Assert.Equal(Width("\u4EBA\u300D\u300D\u4EBA", Cjk) - half, Width("\u4EBA\u300D\u300D\u4EBA", Cjk with { SpacingTrim = TextSpacingTrim.TrimAdjacent }), 2);
        Assert.Equal(Width("\u4EBA\u300C\u4EBA", Cjk), Width("\u4EBA\u300C\u4EBA", Cjk with { SpacingTrim = TextSpacingTrim.TrimAdjacent }), 2);
    }

    [Fact]
    public void OpeningPunctuationAtALineStartIsTrimmed()
    {
        string text = "\u300C\u4EBA";
        float full = Width(text, Cjk);
        float half = Width("\u300C", Cjk) / 2;

        TextLine line = Layout(text, Cjk with { SpacingTrim = TextSpacingTrim.TrimStart }).Lines[0];
        Assert.Equal(full - half, line.Width, 2);
        TextLine plain = Layout(text, Cjk).Lines[0];
        Assert.Equal(GlyphX(plain) - half, GlyphX(line), 2);

        // space-first keeps the paragraph's first line as it is.
        Assert.Equal(full, Width(text, Cjk with { SpacingTrim = TextSpacingTrim.SpaceFirst }), 2);
    }

    private static float GlyphX(TextLine line) => line.Left + line.Runs[0].X + line.Runs[0].Glyphs!.Positions[0].X;

    [Fact]
    public void ClosingPunctuationAtALineEndIsTrimmed()
    {
        string text = "\u4EBA\u300D";
        float full = Width(text, Cjk);
        float half = Width("\u300D", Cjk) / 2;

        Assert.Equal(full - half, Width(text, Cjk with { SpacingTrim = TextSpacingTrim.TrimEnd }), 2);

        // allow-end trims only a line that would not fit otherwise.
        ParagraphStyle allow = Cjk with { SpacingTrim = TextSpacingTrim.AllowEnd };
        Assert.Equal(full, Width(text, allow), 2);
        TextLayout tight = Layout(text, allow, full - half + 0.25f);
        Assert.Single(tight.Lines);
        Assert.Equal(full - half, tight.Lines[0].Width, 2);
    }

    [Fact]
    public void AutospaceSeparatesIdeographsFromLatin()
    {
        float plain = Width("\u4EBAa1", Cjk);

        Assert.Equal(plain + (0.125f * Size), Width("\u4EBAa1", Cjk with { Autospace = TextAutospace.IdeographAlpha }), 2);
        Assert.Equal(plain + (0.25f * Size), Width("\u4EBAa\u4EBA", Cjk with { Autospace = TextAutospace.IdeographAlpha }) - Width("\u4EBAa\u4EBA", Cjk) + plain, 2);
        Assert.Equal(plain, Width("\u4EBAa1", Cjk with { Autospace = TextAutospace.IdeographNumeric }), 2);
        Assert.Equal(plain + (0.25f * Size), Width("\u4EBAa1", Cjk with { Autospace = TextAutospace.Normal, AutospaceSize = 0.25f }), 2);
    }

    [Fact]
    public void ALineEndingBetweenAnIdeographAndLatinDropsTheAutospace()
    {
        ParagraphStyle style = Cjk with { Autospace = TextAutospace.IdeographAlpha };
        float ideograph = Width("\u4EBA", Cjk);

        TextLayout layout = Layout("\u4EBAabc", style, ideograph + 1);

        Assert.Equal(1, layout.Lines[1].Start);
        Assert.Equal(ideograph, layout.Lines[0].Width, 2);
    }

    [Fact]
    public void CharactersRoundUpToTheStep()
    {
        ParagraphStyle style = Cjk with { CharacterStep = 25 };

        Assert.Equal(25, Width("\u4EBA", style), 2);
        Assert.Equal(75, Width("\u4EBA\u4EBA\u4EBA", style), 2);

        // A run of Latin letters takes whole steps as a whole.
        float latin = Width("abc", Cjk);
        Assert.Equal(25 + (MathF.Ceiling(latin / 25) * 25), Width("\u4EBAabc", style), 2);
    }

    [Fact]
    public void TheDefaultsChangeNothing()
    {
        string text = "\u300C\u4EBA\u300D\u300C\u4EBAabc\u3002";
        TextLayout plain = Layout(text, Cjk, 60);
        TextLayout same = Layout(text, Cjk with { SpacingTrim = TextSpacingTrim.SpaceAll, Autospace = TextAutospace.None, HangingPunctuation = HangingPunctuation.None }, 60);

        Assert.Equal(plain.Lines.Select(l => (l.Start, l.Width)), same.Lines.Select(l => (l.Start, l.Width)));
    }

    [Fact]
    public void JustifiedLinesCompressPunctuationToFitMore()
    {
        // Five characters, two of them ideographic commas, on a line four and a half wide: the commas give up half an em
        // between them, so all five fit, drawn the line's width.
        string text = "\u4EBA\u3001\u4EBA\u3001\u4EBA";
        float width = (4.5f * Size) + 0.5f;
        ParagraphStyle justified = Cjk with { Align = TextAlign.Justify };

        Assert.Equal(2, Layout(text, justified, width).Lines.Count);
        Assert.Equal(2, Layout(text, Cjk with { PunctuationShrink = 0.5f }, width).Lines.Count);

        TextLayout compressed = Layout(text, justified with { PunctuationShrink = 0.5f }, width);
        Assert.Single(compressed.Lines);
        Assert.Equal(width, compressed.Lines[0].Width, 1);

        // A quarter em each is not enough.
        Assert.Equal(2, Layout(text, justified with { PunctuationShrink = 0.2f }, width).Lines.Count);

        // Only the marks in the set compress: brackets give nothing.
        ParagraphStyle commas = justified with { PunctuationShrink = 0.5f, PunctuationShrinkCharacters = "\u3002" };
        Assert.Equal(2, Layout(text, commas, width).Lines.Count);
        Assert.Single(Layout(text, commas with { PunctuationShrinkCharacters = "\u3001" }, width).Lines);
    }

    [Fact]
    public void OptionsAreChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Cjk with { PunctuationShrink = 0.6f });
        Assert.Throws<ArgumentOutOfRangeException>(() => Cjk with { CharacterStep = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Cjk with { AutospaceSize = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Cjk with { AutospaceSize = float.NaN });
    }
}
