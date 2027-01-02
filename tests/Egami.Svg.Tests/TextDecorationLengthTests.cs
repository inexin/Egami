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

    // The decoration lines, left to right: they are the paths of no height to speak of.
    private static List<RectF> Lines(string body)
    {
        SvgDocument document = SvgDocument.Parse(
            $"<svg xmlns='http://www.w3.org/2000/svg' width='500' height='100' font-family='Noto Sans' font-size='20'>{body}</svg>",
            new SvgLoadOptions { Fonts = s_fonts.Value });
        List<RectF> lines = [];
        void Walk(SvgNode node)
        {
            if (node is SvgPath path && path.Bounds.Height < 2)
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

    [Fact]
    public void ALineAroundAFittedSpanThatEndsTheTextEndsWithIt() =>
        Assert.Equal(100, Assert.Single(Lines("<text y='50' text-decoration='underline'><tspan textLength='100'>ab</tspan></text>")).Width, 0);
}
