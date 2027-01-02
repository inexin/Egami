using Egami.Drawing;
using Egami.Fonts;

namespace Egami.Svg.Tests;

/// <summary>Decoration lines of text that textLength fits inside or around a tspan.</summary>
public sealed class TextDecorationLengthTests
{
    private static readonly Lazy<SvgFontOptions> s_fonts = new(() =>
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(TestSvg.Root, "tests", "svg", "resvg", "fonts", "NotoSans-Regular.ttf"));
        return new SvgFontOptions { Collection = fonts, UseSystemFonts = false, DefaultFamily = "Noto Sans" };
    });

    // The decoration lines, left to right: they are the flat paths (a turned piece a little less so), unlike stretched glyphs.
    private static List<RectF> Lines(string body)
    {
        SvgDocument document = SvgDocument.Parse(
            $"<svg xmlns='http://www.w3.org/2000/svg' width='500' height='100' font-family='Noto Sans' font-size='20'>{body}</svg>",
            new SvgLoadOptions { Fonts = s_fonts.Value });
        List<RectF> lines = [];
        void Walk(SvgNode node)
        {
            if (node is SvgPath path && (path.Bounds.Height < 6 || path.Bounds.Width < 2))
            {
                lines.Add(path.Bounds);
            }
            else if (node is SvgGroup group)
            {
                foreach (SvgNode child in group.Children)
                {
                    Walk(child);
                }
            }
        }

        Walk(document.RenderTree);
        return [.. lines.OrderBy(line => line.X)];
    }

    [Theory]
    [InlineData("underline", "", "")]
    [InlineData("underline", "", "spacingAndGlyphs")]
    [InlineData("underline", "textLength='400'", "")]
    [InlineData("underline", "textLength='400'", "spacingAndGlyphs")]
    [InlineData("overline", "textLength='400'", "")]
    [InlineData("line-through", "", "")]
    public void ALineDeclaredAroundAFittedSpanRunsOnAfterIt(string decoration, string outer, string adjust)
    {
        string fit = adjust.Length == 0 ? "" : $"lengthAdjust='{adjust}'";

        List<RectF> lines = Lines($"<text y='50' {outer} text-decoration='{decoration}'><tspan textLength='100' {fit}>ab</tspan>cd</text>");

        Assert.Equal(2, lines.Count);
        Assert.Equal(lines[1].X, lines[0].Right, 1);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "spacingAndGlyphs")]
    [InlineData("textLength='400'", "")]
    [InlineData("textLength='400'", "spacingAndGlyphs")]
    public void ALineDeclaredOnAFittedSpanIsAsLongAsItsLength(string outer, string adjust)
    {
        string fit = adjust.Length == 0 ? "" : $"lengthAdjust='{adjust}'";

        List<RectF> lines = Lines($"<text y='50' {outer}><tspan textLength='100' {fit} text-decoration='underline'>ab</tspan>cd</text>");

        Assert.Equal(100, Assert.Single(lines).Width, 0);
    }

    public static TheoryData<bool, string, bool, string, string> Combinations()
    {
        TheoryData<bool, string, bool, string, string> data = [];
        foreach (bool path in new[] { false, true })
        {
            foreach (string shift in new[] { "", "dx='0 0 5'", "dy='0 0 3'", "rotate='0 0 0.1 0'" })
            {
                foreach (bool twice in new[] { false, true })
                {
                    foreach (string outer in new[] { "", "textLength='400'", "textLength='400' lengthAdjust='spacingAndGlyphs'" })
                    {
                        data.Add(path, shift, twice, outer, "");
                        data.Add(path, shift, twice, outer, "lengthAdjust='spacingAndGlyphs'");
                    }
                }
            }
        }

        return data;
    }

    // Straight or on a straight path, with the character after the span shifted or not, the line declared on the span as well or
    // not, textLength on the text too or not, and both ways of fitting.
    [Theory]
    [MemberData(nameof(Combinations))]
    public void ALineAroundAFittedSpanHasNoHoleOfItsOwn(bool path, string shift, bool twice, string outer, string adjust)
    {
        string inner = $"<tspan textLength='100' {adjust} {(twice ? "text-decoration='underline'" : "")}>ab</tspan>cd";
        string content = path ? $"<textPath href='#p'>{inner}</textPath>" : inner;

        List<RectF> lines = Lines($"<path id='p' d='M0 50 H500' fill='none'/><text {(path ? "" : "y='50'")} {shift} {outer} text-decoration='underline'>{content}</text>");

        // Only dx leaves a gap, as wide as it says.
        Assert.Equal(2, lines.Count);
        Assert.InRange(lines[1].X - lines[0].Right - (shift.StartsWith("dx", StringComparison.Ordinal) ? 5 : 0), -0.6f, 0.6f);
    }

    [Theory]
    [InlineData("<g text-decoration='underline'><text y='50'><tspan textLength='100' text-decoration='underline'>ab</tspan>cd</text></g>")]
    [InlineData("<text y='50'><tspan text-decoration='underline'><tspan textLength='100' text-decoration='underline'>ab</tspan>cd</tspan></text>")]
    public void ALineDeclaredOutsideBothSpansRunsOn(string body)
    {
        List<RectF> lines = Lines(body);

        Assert.Equal(2, lines.Count);
        Assert.Equal(lines[1].X, lines[0].Right, 1);
    }

    [Fact]
    public void TwoSpansThatEachDeclareALineKeepThemApart()
    {
        List<RectF> lines = Lines("<text y='50'><tspan textLength='100' text-decoration='underline'>ab</tspan><tspan text-decoration='underline'>cd</tspan></text>");

        Assert.Equal(2, lines.Count);
        Assert.Equal(100, lines[0].Width, 0);
        Assert.True(lines[1].X > lines[0].Right + 10);
    }

    [Theory]
    [InlineData("")]
    [InlineData("textLength='400'")]
    public void ALineOnAPathEndsWithTheLastCharacterThePathHolds(string outer)
    {
        // The path ends inside the space left after the span, or just after it: the characters after it are not drawn.
        List<RectF> lines = Lines(
            $"<path id='p' d='M0 50 H103' fill='none'/><text {outer} text-decoration='underline'><textPath href='#p'><tspan textLength='100'>ab</tspan>cd</textPath></text>");

        Assert.Equal(100, lines[0].Right, 0);
    }

    [Theory]
    [InlineData("underline", "hidden")]
    [InlineData("overline", "hidden")]
    [InlineData("line-through", "hidden")]
    [InlineData("underline", "collapse")]
    public void ALineDoesNotReachForAHiddenSpan(string decoration, string visibility)
    {
        List<RectF> lines = Lines($"<text y='50' text-decoration='{decoration}'><tspan textLength='100'>ab</tspan><tspan visibility='{visibility}'>cd</tspan></text>");

        Assert.Equal(100, Assert.Single(lines).Width, 0);
    }

    [Theory]
    [InlineData("y='50'", "y='50'", "")]
    [InlineData("y='50'", "y='50'", "text-anchor='start' dx='5'")]
    [InlineData("y='5' writing-mode='tb'", "x='0'", "")]
    public void ALineRunsOnIntoTextThatGoesOnFromTheSpan(string text, string next, string more)
    {
        bool vertical = text.Contains("tb", StringComparison.Ordinal);
        string placed = vertical ? $"x='50' {text}" : text;

        List<RectF> lines = Lines($"<text {placed} text-decoration='underline'><tspan textLength='60'>ab</tspan><tspan {(vertical ? "x='50'" : next)} {more}>cd</tspan></text>");

        Assert.Equal(2, lines.Count);
        float gap = more.Contains("dx", StringComparison.Ordinal) ? 5 : 0;
        RectF[] along = [.. lines.OrderBy(line => vertical ? line.Y : line.X)];
        Assert.Equal(gap, vertical ? along[1].Y - along[0].Bottom : along[1].X - along[0].Right, 0);
    }

    [Theory]
    [InlineData("x='200'")]
    [InlineData("x='200' y='50'")]
    [InlineData("y='70' visibility='hidden'")]
    public void ALineEndsWithTheSpanBeforeTextPlacedElsewhere(string next)
    {
        List<RectF> lines = Lines($"<text y='50' text-decoration='underline'><tspan textLength='100'>ab</tspan><tspan {next}>cd</tspan></text>");

        Assert.Equal(100, lines[0].Width, 0);
    }

    [Fact]
    public void ALineAroundAFittedSpanThatEndsTheTextEndsWithIt() =>
        Assert.Equal(100, Assert.Single(Lines("<text y='50' text-decoration='underline'><tspan textLength='100'>ab</tspan></text>")).Width, 0);
}
