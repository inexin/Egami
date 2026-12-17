using System.Numerics;

using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Layout;

/// <summary><see cref="ParagraphStyle.TextIndent"/>, as CSS <c>text-indent</c>.</summary>
public sealed class TextIndentTests
{
    private const string Words = "Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau.";

    private static ParagraphStyle Style => ParagraphTests.Style("NotoSans-Regular.ttf");

    private static TextLayout Layout(string text, ParagraphStyle style, float width) => Paragraph.Create(text, style).Layout(width);

    public static TheoryData<float, bool, bool, TextAlign, TextDirection> Indents()
    {
        var data = new TheoryData<float, bool, bool, TextAlign, TextDirection>();
        foreach (TextDirection direction in (TextDirection[])[TextDirection.LeftToRight, TextDirection.RightToLeft])
        {
            foreach (TextAlign align in (TextAlign[])[TextAlign.Start, TextAlign.Center, TextAlign.End, TextAlign.Justify, TextAlign.Left, TextAlign.Right])
            {
                foreach (float size in (float[])[40, -30])
                {
                    foreach (bool hanging in (bool[])[false, true])
                    {
                        data.Add(size, hanging, false, align, direction);
                        data.Add(size, hanging, true, align, direction);
                    }
                }
            }
        }

        return data;
    }

    // An indented line is the line a flow without an indent gives for the room, moved in from the start edge.
    [Theory]
    [MemberData(nameof(Indents))]
    public void AnIndentedLineFillsTheRoomBesideTheIndent(float size, bool hanging, bool eachLine, TextAlign align, TextDirection direction)
    {
        const float Width = 200;
        const string Text = Words + "\n" + Words + "\u2028Short.";
        ParagraphStyle plain = Style with { Align = align, Direction = direction };
        TextLayout layout = Layout(Text, plain with { TextIndent = new TextIndent(size, hanging, eachLine) }, Width);
        LineFlow expected = Paragraph.Create(Text, plain).CreateFlow();

        foreach (TextLine line in layout.Lines)
        {
            bool first = line.Start == 0 || (eachLine && Text[line.Start - 1] is '\n' or '\u2028');
            float indent = first != hanging ? size : 0;
            TextLine other = expected.NextLine(Width - indent)!;

            Assert.Equal((other.Start, other.Length), (line.Start, line.Length));
            Assert.Equal(other.Width, line.Width, 2);
            Assert.Equal(other.Left + (direction == TextDirection.LeftToRight ? indent : 0), line.Left, 2);
            if (direction == TextDirection.LeftToRight)
            {
                // Right-to-left lines have their hanging spaces left of the content.
                Assert.Equal(line.Left, line.Runs.Min(r => r.X), 2);
            }
        }

        Assert.True(expected.IsComplete);
    }

    [Fact]
    public void AZeroSizeChangesNothing()
    {
        TextLayout plain = Layout(Words, Style, 200);
        TextLayout zero = Layout(Words, Style with { TextIndent = new TextIndent(0, Hanging: true, EachLine: true) }, 200);

        Assert.Equal(plain.Lines.Select(l => (l.Start, l.Left, l.Width)), zero.Lines.Select(l => (l.Start, l.Left, l.Width)));
    }

    [Fact]
    public void ASizeThatIsNotFiniteIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParagraphStyle { TextIndent = new TextIndent(float.NaN) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParagraphStyle { TextIndent = new TextIndent(float.PositiveInfinity) });
        Assert.Equal(TextIndent.None, ParagraphStyle.Default.TextIndent);
    }

    // CSS Text 3: tab stops count from the box's start content edge (WPT text-indent-tab-positions-001).
    [Theory]
    [InlineData(20, TextDirection.LeftToRight)]
    [InlineData(-20, TextDirection.LeftToRight)]
    [InlineData(20, TextDirection.RightToLeft)]
    [InlineData(-20, TextDirection.RightToLeft)]
    public void TabStopsStayWhereTheyAre(float size, TextDirection direction)
    {
        ParagraphStyle style = Style with { Direction = direction, TextIndent = new TextIndent(size), TabStops = [new TabStop(60), new TabStop(120, TabAlignment.End)] };
        TextLayout layout = Layout("a\tb\tc\td\u2028a\tb\tc\td", style, 400);

        // Each word after a tab, on the indented line and on the next.
        float[] first = [.. layout.Lines[0].Runs.Where(r => r.Kind == LayoutRunKind.Text).Select(r => r.X)];
        float[] second = [.. layout.Lines[1].Runs.Where(r => r.Kind == LayoutRunKind.Text).Select(r => r.X)];
        int start = direction == TextDirection.LeftToRight ? 1 : 0;
        for (int i = start; i < start + 3; i++)
        {
            Assert.Equal(second[i], first[i], 3);
        }
    }

    [Fact]
    public void AnOutdentBeforeTheEdgeTabsToTheEdge()
    {
        // The second stop of WPT text-indent-tab-positions-001's outdent: from before the edge a tab reaches the edge.
        ParagraphStyle style = Style with { TextIndent = new TextIndent(-30) };
        TextLayout layout = Layout("a\tb", style, 400);

        Assert.Equal(0, layout.Lines[0].Runs[^1].X, 3);
    }

    [Theory]
    [InlineData(25, TextDirection.LeftToRight)]
    [InlineData(-25, TextDirection.LeftToRight)]
    [InlineData(25, TextDirection.RightToLeft)]
    [InlineData(-25, TextDirection.RightToLeft)]
    public void WithoutWrappingTheBoxHoldsTheWidestIndentAndLine(float size, TextDirection direction)
    {
        ParagraphStyle style = Style with { Direction = direction };
        TextLayout plain = Layout("A long first line\nshort", style, float.PositiveInfinity);
        TextLayout layout = Layout("A long first line\nshort", style with { TextIndent = new TextIndent(size) }, float.PositiveInfinity);

        float width = Math.Max(plain.Lines[0].Width + size, plain.Lines[1].Width);
        Assert.Equal(width, layout.Width, 2);
        Assert.Equal(width, layout.MaxIntrinsicWidth, 2);
        TextLine line = layout.Lines[0];
        Assert.Equal(direction == TextDirection.LeftToRight ? size : width - size - line.Width, line.Left, 2);
    }

    [Theory]
    [InlineData(37.3f, false)]
    [InlineData(-37.3f, false)]
    [InlineData(37.3f, true)]
    [InlineData(1234.56f, false)]
    public void TheIntrinsicWidthsHoldTheTextWithItsIndent(float size, bool hanging)
    {
        ParagraphStyle style = Style with { TextIndent = new TextIndent(size, hanging) };
        Paragraph paragraph = Paragraph.Create("Incomprehensibilities and\nso on", style);
        TextLayout wide = paragraph.Layout(float.PositiveInfinity);

        Assert.Equal(2, paragraph.Layout(wide.MaxIntrinsicWidth).Lines.Count);
        foreach (TextLine line in paragraph.Layout(wide.MinIntrinsicWidth).Lines)
        {
            Assert.True(line.Left + line.Width <= wide.MinIntrinsicWidth + 0.01f);
        }
    }

    public static TheoryData<LineFill, bool, float> Fills()
    {
        var data = new TheoryData<LineFill, bool, float>();
        foreach (LineFill fill in Enum.GetValues<LineFill>())
        {
            foreach (bool hanging in (bool[])[false, true])
            {
                data.Add(fill, hanging, 60);
                data.Add(fill, hanging, -40);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Fills))]
    public void EveryFillKeepsItsLinesInTheirRoom(LineFill fill, bool hanging, float size)
    {
        const string Text = "One two three four five six seven eight nine.\nTen eleven twelve thirteen fourteen fifteen.";
        // Wide enough for the longest word beside the indent.
        for (int width = 160; width <= 450; width += 17)
        {
            var indent = new TextIndent(size, hanging, EachLine: true);
            TextLayout layout = Layout(Text, Style with { LineFill = fill, TextIndent = indent }, width);
            foreach (TextLine line in layout.Lines)
            {
                bool first = line.Start == 0 || Text[line.Start - 1] == '\n';
                Assert.Equal(first != hanging ? size : 0, line.Left, 2);
                Assert.True(line.Left + line.Width <= width + 0.01f, $"{fill} at {width}: {line.Left} + {line.Width}");
            }
        }
    }

    [Fact]
    public void BalancedLinesEvenOutTheRoomTheyHave()
    {
        // The first line's room is 140, the others' 200: balancing leaves the same space on each.
        ParagraphStyle style = Style with { LineFill = LineFill.Balanced, TextIndent = new TextIndent(60) };
        TextLayout layout = Layout("aa aa aa aa aa aa aa aa aa aa aa aa aa aa aa aa aa aa", style, 200);
        float[] left = [.. layout.Lines.Select(l => 200 - l.Left - l.Width)];

        Assert.True(layout.Lines.Count > 1);
        Assert.True(layout.Lines[0].Width < layout.Lines[1].Width);
        Assert.True(left.Max() - left.Min() < 30, string.Join(' ', left));
    }

    [Theory]
    [InlineData(LineFill.Greedy)]
    [InlineData(LineFill.Optimal)]
    public void AFlowKnowsItsFirstLinesAfterRewindingAndResetting(LineFill fill)
    {
        ParagraphStyle style = Style with { LineFill = fill, TextIndent = new TextIndent(30) };
        LineFlow flow = Paragraph.Create(Words, style).CreateFlow();
        flow.FollowingWidth = 180;
        TextLine first = flow.NextLine(200)!;
        TextLine second = flow.NextLine(180)!;

        flow.Rewind(second.Start);
        TextLine again = flow.NextLine(180)!;
        flow.Reset();
        TextLine restarted = flow.NextLine(200)!;

        Assert.Equal((30, 0, 0), (first.Left, second.Left, again.Left));
        Assert.Equal((second.Start, second.Length), (again.Start, again.Length));
        Assert.Equal((first.Start, first.Length, first.Left), (restarted.Start, restarted.Length, restarted.Left));
        Assert.True(first.Left + first.Width <= 200);
        Assert.True(second.Width <= 180);
    }

    [Fact]
    public void AFlowWithoutWrappingStillIndents()
    {
        ParagraphStyle style = Style with { TextIndent = new TextIndent(30) };
        TextLine line = Paragraph.Create("Short", style).CreateFlow().NextLine(float.PositiveInfinity)!;

        Assert.Equal(30, line.Left);
    }

    [Theory]
    [InlineData(EllipsisPosition.End)]
    [InlineData(EllipsisPosition.Start)]
    [InlineData(EllipsisPosition.Middle)]
    [InlineData(EllipsisPosition.Path)]
    public void TheCutLineFitsItsOwnRoom(EllipsisPosition position)
    {
        const string Text = "one/two three four five six seven eight nine ten eleven twelve/thirteen.txt";
        foreach (bool hanging in (bool[])[false, true])
        {
            foreach (int lines in (int[])[1, 2])
            {
                ParagraphStyle style = Style with { MaxLines = lines, EllipsisPosition = position, TextIndent = new TextIndent(90, hanging) };
                TextLayout layout = Layout(Text, style, 200);
                TextLine last = layout.Lines[^1];
                float indent = (lines == 1) != hanging ? 90 : 0;

                Assert.True(last.Ellipsized);
                Assert.Equal(indent, last.Left, 2);
                Assert.True(last.Left + last.Width <= 200.01f, $"{position} {hanging} {lines}: {last.Left} + {last.Width}");
                Assert.True(last.Width > 200 - indent - 60, $"{position} {hanging} {lines}: {last.Width}");
            }
        }
    }

    [Fact]
    public void MaxHeightCutsTheIndentedLinesRoomNotTheNextOnes()
    {
        // The line after the last kept one has other room; the ellipsis fits the kept one's.
        ParagraphStyle style = Style with { MaxHeight = 30, TextIndent = new TextIndent(90) };
        TextLayout layout = Layout(Words, style, 200);
        TextLine line = Assert.Single(layout.Lines);

        Assert.True(line.Ellipsized);
        Assert.True(line.Left + line.Width <= 200.01f);
    }

    [Fact]
    public void AStopHangsPastTheIndentedLine()
    {
        ParagraphStyle style = Style with { HangingPunctuation = HangingPunctuation.ForceEnd, Align = TextAlign.Right, TextIndent = new TextIndent(30) };
        TextLayout layout = Layout("Stop.", style, 200);
        TextLine line = layout.Lines[0];

        Assert.Equal(200, line.Left + line.Width, 2);
        Assert.True(line.Runs[^1].X + line.Runs[^1].Advance > 200);
    }

    [Fact]
    public void VerticalLinesIndentFromTheTop()
    {
        ParagraphStyle style = Style with { WritingMode = WritingMode.VerticalRl, TextIndent = new TextIndent(24) };
        TextLayout layout = Layout(Words, style, 200);

        Assert.Equal(24, layout.Lines[0].Left);
        Assert.Equal(0, layout.Lines[1].Left);
        Assert.Equal(24, layout.Lines[0].Runs[0].X);
        Assert.True(layout.Lines[0].Runs[0].Glyphs!.Positions[0].Y >= 24 - 0.5f);
    }

    [Fact]
    public void CaretsAndHitsFollowTheIndent()
    {
        TextLayout layout = Layout(Words, Style with { TextIndent = new TextIndent(50) }, 200);
        TextLine first = layout.Lines[0];

        Assert.Equal(50, layout.GetCaret(new TextPosition(0)).Primary.X);
        Assert.Equal(0, layout.HitTest(new Vector2(5, first.Top + 1)).Index);
        Assert.Equal(50, layout.GetSelectionRects(0, 3)[0].Left);
    }

    [Fact]
    public void RubyAndEmphasisMoveWithTheLine()
    {
        RichText text = new(
            "Ruby and marks",
            [new StyleSpan(9, 5, new TextStyle { Emphasis = new TextEmphasis() })],
            null,
            [new RubyAnnotation(0, 4, "over")]);
        ParagraphStyle plain = Style;
        TextLine before = Paragraph.Create(text, plain).Layout(400).Lines[0];
        TextLine after = Paragraph.Create(text, plain with { TextIndent = new TextIndent(35) }).Layout(400).Lines[0];

        Assert.NotEmpty(before.AnnotationRuns);
        Assert.Equal(before.AnnotationRuns.Select(r => MathF.Round(r.X + 35, 2)), after.AnnotationRuns.Select(r => MathF.Round(r.X, 2)));
    }

    [Fact]
    public void CharacterCellsMoveWithTheLine()
    {
        ParagraphStyle style = Style with { CharacterStep = 14 };
        TextLine before = Layout("Cells", style, 400).Lines[0];
        TextLine after = Layout("Cells", style with { TextIndent = new TextIndent(9) }, 400).Lines[0];

        Assert.Equal(before.Width, after.Width, 3);
        Assert.Equal(before.Runs[0].X + 9, after.Runs[0].X, 3);
    }
}
