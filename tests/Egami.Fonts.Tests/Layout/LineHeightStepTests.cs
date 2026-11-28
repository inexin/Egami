using Egami.Fonts.Layout;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Line boxes rounded up to a step (<see cref="ParagraphStyle.LineHeightStep"/>) and decorations that leave out a
/// line's trailing spaces (<see cref="TextDecoration.SkipTrailingSpaces"/>).</summary>
public sealed class LineHeightStepTests
{
    private static readonly ParagraphStyle Sans = ParagraphTests.Style("NotoSans-Regular.ttf");

    [Fact]
    public void LinesRoundUpToTheStepWithTheExtraSplitEvenly()
    {
        TextLayout plain = Paragraph.Create("Line", Sans).Layout(200);
        TextLayout stepped = Paragraph.Create("Line", Sans with { LineHeightStep = 30 }).Layout(200);

        TextLine before = plain.Lines[0], after = stepped.Lines[0];
        Assert.True(before.Height < 30);
        Assert.Equal(30, after.Height, 3);
        float extra = 30 - before.Height;
        Assert.Equal(before.Ascent + (extra / 2), after.Ascent, 3);
        Assert.Equal(before.Descent + (extra / 2), after.Descent, 3);
    }

    [Fact]
    public void TallLinesTakeWholeSteps()
    {
        RichText text = new("small BIG", [new StyleSpan(6, 3, new TextStyle { Size = 40 })]);
        TextLayout layout = Paragraph.Create(text, Sans with { LineHeightStep = 18 }).Layout(500);

        Assert.True(layout.Lines[0].Height > 36);
        Assert.Equal(0, layout.Lines[0].Height % 18, 3);
    }

    [Fact]
    public void ALineAlreadyAWholeNumberOfStepsKeepsItsHeight()
    {
        ParagraphStyle style = Sans with { DefaultStyle = Sans.DefaultStyle with { LineHeight = LineHeight.Absolute(40) } };
        TextLine plain = Paragraph.Create("Line", style).Layout(200).Lines[0];
        TextLine stepped = Paragraph.Create("Line", style with { LineHeightStep = 20 }).Layout(200).Lines[0];

        Assert.Equal((plain.Ascent, plain.Height), (stepped.Ascent, stepped.Height));
    }

    [Fact]
    public void EveryLineStepsAndMaxHeightCountsSteppedLines()
    {
        ParagraphStyle style = Sans with { LineHeightStep = 25, MaxHeight = 60 };
        TextLayout layout = Paragraph.Create("one two three four five six seven eight", style).Layout(60);

        Assert.Equal(2, layout.Lines.Count);
        Assert.All(layout.Lines, l => Assert.Equal(25, l.Height, 3));
        Assert.Equal(25, layout.Lines[1].Top, 3);
        Assert.True(layout.DidExceed);
    }

    [Fact]
    public void AForcedStrutIsSteppedToo()
    {
        Strut strut = new() { Size = 16, LineHeight = LineHeight.Absolute(30), Force = true };
        TextLine line = Paragraph.Create("Line", Sans with { Strut = strut, LineHeightStep = 20 }).Layout(200).Lines[0];

        Assert.Equal(40, line.Height, 3);
        Assert.Equal(26, line.Ascent, 3);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void StepMustBePositive(float step)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Sans with { LineHeightStep = step });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrailingSpacesAreLeftUndecoratedWhenAsked(bool skip)
    {
        TextStyle underlined = new() { Decoration = new TextDecoration { SkipTrailingSpaces = skip } };
        Paragraph wrapped = Paragraph.Create(new RichText("word word   ", [new StyleSpan(0, 12, underlined)]), Sans);
        Paragraph broken = Paragraph.Create(new RichText("word   \nnext", [new StyleSpan(0, 12, underlined)]), Sans);

        TextLayout one = wrapped.Layout(500);
        TextLayout two = broken.Layout(500);
        float wordsRight = Right(one, 0, 9);
        float wordRight = Right(two, 0, 4);

        Assert.Equal(skip, Math.Abs(UnderlineRight(one, 0) - wordsRight) < 0.01f);
        Assert.Equal(skip, Math.Abs(UnderlineRight(two, 0) - wordRight) < 0.01f);
        Assert.True(UnderlineRight(one, 0) >= wordsRight - 0.01f);
    }

    [Fact]
    public void ATabAtTheEndOfALineStaysDecorated()
    {
        TextStyle underlined = new() { Decoration = new TextDecoration { SkipTrailingSpaces = true } };
        TextLayout layout = Paragraph.Create(new RichText("Name:\t ", [new StyleSpan(0, 7, underlined)]), Sans).Layout(500);
        LayoutRun tab = layout.Lines[0].Runs.Single(r => r.Kind == LayoutRunKind.Tab);

        Assert.Equal(tab.X + tab.Advance, UnderlineRight(layout, 0), 2);
    }

    [Fact]
    public void NoBreakSpacesStayDecorated()
    {
        TextStyle underlined = new() { Decoration = new TextDecoration { SkipTrailingSpaces = true } };
        TextLayout layout = Paragraph.Create(new RichText("word ", [new StyleSpan(0, 5, underlined)]), Sans).Layout(500);

        Assert.True(UnderlineRight(layout, 0) > Right(layout, 0, 4) + 1);
    }

    private static float UnderlineRight(TextLayout layout, int line)
    {
        return layout.Decorations.Where(d => d.LineIndex == line && d.Line == TextDecorationLines.Underline).SelectMany(d => d.Segments).Max(s => s.Right);
    }

    /// <summary>The right edge of the glyphs for UTF-16 indexes [start, end) on a line.</summary>
    private static float Right(TextLayout layout, int start, int end)
    {
        return LineBoxTests.Clusters(layout).Where(c => c.Key >= start && c.Key < end).Max(c => c.Value.Right);
    }
}
