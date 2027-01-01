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
    [InlineData(TextSpacingTrim.TrimAdjacent, 20)]
    [InlineData(TextSpacingTrim.Normal, 20)]
    [InlineData(TextSpacingTrim.TrimAdjacent, 10)]
    public void AMarkAtALineStartKeepsToTheCharacterGrid(TextSpacingTrim trim, float step)
    {
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = step };
        // The opening mark is trimmed against the closing one and starts the second line, in the one cell it would have anyway.
        TextLayout layout = Layout("\u5927\u5927\u300D\u300C\u5927\u5927", grid, 3 * Size);
        TextLine second = layout.Lines[1];
        Assert.Equal(0, second.Start - layout.Lines[0].Length);
        Assert.Equal(3 * Size, second.Width, 2);
        Assert.Equal(FirstGlyph(Layout("\u300C\u5927\u5927", grid).Lines[0]), FirstGlyph(second), 2);
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, false)]
    [InlineData(TextSpacingTrim.Normal, false)]
    [InlineData(TextSpacingTrim.TrimAdjacent, true)]
    [InlineData(TextSpacingTrim.Normal, true)]
    public void ASpacedMarkAtALineStartTakesTheCellsItWouldUntrimmed(TextSpacingTrim trim, bool rightToLeft)
    {
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = Size, DefaultStyle = Cjk.DefaultStyle with { LetterSpacing = Size / 4 } };
        string over = rightToLeft ? "\u202E" : "";

        // The mark and its spacing are wider than one cell, and take one only where the mark is trimmed.
        TextLayout layout = Layout(over + "\u5927\u5927\u300D\u300C\u5927\u5927", grid, 6 * Size);
        // The line the mark starts; the override, where there is one, takes room on the lines before.
        TextLine second = layout.Lines.Single(line => line.Start == over.Length + 3);
        TextLine alone = Layout("\u300C\u5927\u5927", grid, 6 * Size).Lines[0];
        Assert.Equal(alone.Width, second.Width, 2);

        // The mark's glyph stands as far in from the edge the line starts at; right to left that is measured to its left side.
        float inset = FirstGlyph(alone) - alone.Runs[0].X;
        if (rightToLeft)
        {
            LayoutRun run = second.Runs[^1];
            Assert.Equal(inset + Size, run.Advance - run.Glyphs!.Positions[^1].X, 2);
        }
        else
        {
            Assert.Equal(inset, FirstGlyph(second) - second.Runs[0].X, 2);
        }
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, "\u201C", "a", TextAlign.Left)]
    [InlineData(TextSpacingTrim.Normal, "\u201C", "a", TextAlign.Center)]
    [InlineData(TextSpacingTrim.Normal, "\u201C", "ab", TextAlign.Right)]
    [InlineData(TextSpacingTrim.Normal, "\u201C", "abc", TextAlign.Left)]
    [InlineData(TextSpacingTrim.Normal, "\u2018", "a", TextAlign.Left)]
    public void AQuoteAtALineStartThatSharesCellsWithNarrowTextIsSetAsUntrimmed(
        TextSpacingTrim trim, string quote, string narrow, TextAlign alignment)
    {
        // A fullwidth quote is not a wide character: the grid rounds it up together with the narrow text after it.
        ParagraphStyle grid = Cjk with { SpacingTrim = trim, CharacterStep = Size, LineBreaking = new LineBreakOptions { Strictness = LineBreakStrictness.Anywhere }, Align = alignment };
        string starting = quote + narrow + "\u5927";

        TextLayout layout = Layout("\u5927\u5927\u300D" + starting, grid, 3 * Size);
        TextLine second = layout.Lines[1];
        TextLine alone = Layout(starting, grid, 3 * Size).Lines[0];

        Assert.Equal(3, second.Start);
        Assert.Equal(alone.Length, second.Length);
        Assert.Equal(alone.Width, second.Width, 2);
        Assert.Equal(Places(alone), Places(second));

        static float[] Places(TextLine line) =>
            [.. line.Runs.SelectMany(run => run.Glyphs!.Positions.ToArray().Select(at => MathF.Round(at.X, 2)))];
    }

    [Fact]
    public void AQuoteThatStartsALineInsideNarrowTextGetsItsHalfBack()
    {
        // The bracket and the quote after it share cells, and the line ends between them.
        ParagraphStyle grid = Cjk with { SpacingTrim = TextSpacingTrim.Normal, CharacterStep = Size, LineBreaking = new LineBreakOptions { Strictness = LineBreakStrictness.Anywhere } };

        TextLayout layout = Layout("\u5927\u5927(\u201Ca\u5927", grid, 3 * Size);
        TextLine second = layout.Lines[1];

        Assert.Equal(3, second.Start);
        Assert.Equal(0, second.Runs[0].X, 2);
        Assert.True(FirstGlyph(second) >= 0);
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
