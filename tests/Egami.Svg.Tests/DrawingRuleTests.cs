using System.Numerics;
using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>What shapes, clips, markers, filters, paints and references draw.</summary>
public class DrawingRuleTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'";

    private const string Dot = "<marker id='m' markerWidth='8' markerHeight='8' markerUnits='userSpaceOnUse' overflow='visible'><circle r='4' fill='red'/></marker>";

    private static string Svg(string body, string attributes = "width='100' height='100'") => $"<svg {Ns} {attributes}>{body}</svg>";

    private static Raster<Rgba8> Draw(string body, string attributes = "width='100' height='100'", SvgLoadOptions? options = null) =>
        SvgDocument.Parse(Svg(body, attributes), options).Rasterize<Rgba8>();

    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x];

    private static readonly Rgba8 Red = new(255, 0, 0, 255);
    private static readonly Rgba8 Black = new(0, 0, 0, 255);
    private static readonly Rgba8 Cyan = new(0, 255, 255, 255);

    [Theory]
    [InlineData("")]
    [InlineData("<g>")]
    public void AClippedGroupIsIsolated(string nest)
    {
        string close = nest.Length > 0 ? "</g>" : "";
        using Raster<Rgba8> r = Draw($"<rect width='100' height='100' fill='yellow'/><clipPath id='c'><rect width='50' height='50'/></clipPath><g clip-path='url(#c)'>{nest}<rect width='100' height='100' fill='cyan' style='mix-blend-mode:multiply'/>{close}</g>");
        Assert.Equal(Cyan, At(r, 25, 25));
    }

    [Fact]
    public void MarkersMidGoOnCommandVerticesOnly()
    {
        // One arc of three quarter turns: its joints are not vertices.
        using Raster<Rgba8> r = Draw(Dot + "<path d='M10 50 A40 40 0 1 1 50 90' fill='none' marker-mid='url(#m)'/>");
        Assert.Equal(0, At(r, 50, 10).A);
        Assert.Equal(0, At(r, 90, 50).A);
    }

    [Fact]
    public void MarkersMidStayOnTheVerticesAroundArcs()
    {
        using Raster<Rgba8> r = Draw(Dot + "<path d='M10 90 L10 50 a40 40 0 0 1 80 0 Z M20 20 l10 0 l0 10' fill='none' marker-mid='url(#m)'/>");
        Assert.Equal(Red, At(r, 10, 50));
        Assert.Equal(Red, At(r, 90, 50));
        Assert.Equal(Red, At(r, 30, 20));
        Assert.Equal(0, At(r, 50, 10).A);
    }

    [Theory]
    [InlineData("<rect x='10' y='10' width='50' height='50' fill='none'/>", 10, 10)]
    [InlineData("<circle cx='50' cy='50' r='20' fill='none'/>", 70, 50)]
    [InlineData("<ellipse cx='50' cy='50' rx='20' ry='10' fill='none'/>", 70, 50)]
    public void BasicShapesTakeNoMarkers(string shape, int x, int y)
    {
        using Raster<Rgba8> r = Draw($"{Dot}<g marker-start='url(#m)' marker-mid='url(#m)' marker-end='url(#m)'>{shape}</g>");
        Assert.Equal(0, At(r, x, y).A);
    }

    [Fact]
    public void AHiddenPathDrawsNoMarkers()
    {
        using Raster<Rgba8> r = Draw(Dot + "<path d='M10 10L90 90' visibility='hidden' stroke='black' marker-end='url(#m)'/>");
        Assert.Equal(0, At(r, 90, 90).A);
    }

    [Theory]
    [InlineData("userSpaceOnUse", "<rect width='50' height='100'/>")]
    [InlineData("objectBoundingBox", "<rect width='0.5' height='1'/>")]
    public void TheClipOfABoundingBoxClipIsNotScaledTwice(string units, string rect)
    {
        using Raster<Rgba8> r = Draw($"<clipPath id='a' clipPathUnits='{units}'>{rect}</clipPath><clipPath id='b' clipPathUnits='objectBoundingBox' clip-path='url(#a)'><rect width='1' height='1'/></clipPath><rect width='100' height='100' clip-path='url(#b)'/>");
        Assert.Equal(Black, At(r, 25, 50));
        Assert.Equal(0, At(r, 75, 50).A);
    }

    [Fact]
    public void ACssDropShadowIsNotCutNearTheShape()
    {
        using Raster<Rgba8> r = Draw("<rect x='10' y='10' width='20' height='20' fill='red' style='filter: drop-shadow(40px 40px 0 black)'/>");
        Assert.Equal(Black, At(r, 60, 60));
        Assert.Equal(Red, At(r, 20, 20));
    }

    [Theory]
    [InlineData("blur(20px)")]
    [InlineData("brightness(1) blur(20px)")]
    [InlineData("blur(20px) brightness(1)")]
    public void ACssBlurReachesThreeDeviations(string filter)
    {
        using Raster<Rgba8> r = Draw($"<rect x='90' y='90' width='20' height='20' fill='red' style='filter: {filter}'/>", "width='200' height='200'");
        Assert.True(At(r, 100, 68).A > 0, "above the box by more than half of it");
        Assert.True(At(r, 132, 100).A > 0, "beside the box by more than half of it");
    }

    [Theory]
    [InlineData("<rect pathLength='100' x='10' y='10' width='80' height='80' stroke-dasharray='25 75'/>")]
    [InlineData("<circle pathLength='100' cx='50' cy='50' r='40' stroke-dasharray='25 75'/>")]
    [InlineData("<path pathLength='4' d='M10 10H90V90H10Z' stroke-dasharray='1 3'/>")]
    public void PathLengthScalesDashes(string shape)
    {
        // One dash of a quarter of the outline, so the opposite side stays empty.
        using Raster<Rgba8> r = Draw($"<g fill='none' stroke='black' stroke-width='4'>{shape}</g>");
        int painted = 0;
        for (int y = 0; y < 100; y++)
        {
            foreach (Rgba8 p in r.Row(y))
            {
                painted += p.A > 128 ? 1 : 0;
            }
        }

        // A quarter of 251 to 320 units of outline, 4 wide.
        Assert.InRange(painted, 220, 360);
    }

    [Fact]
    public void PathLengthScalesStartOffset()
    {
        using Raster<Rgba8> r = Draw("<path id='p' pathLength='100' d='M0 50H200'/><text font-size='30'><textPath href='#p' startOffset='50'>II</textPath></text>", "width='200' height='100'", Fonts());
        int left = int.MaxValue;
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                left = At(r, x, y).A > 128 ? Math.Min(left, x) : left;
            }
        }

        Assert.InRange(left, 100, 112);
    }

    [Theory]
    [InlineData("style='transform:translate(50px,0)'", "")]
    [InlineData("", "<style>svg { transform: translate(50px, 0) }</style>")]
    [InlineData("style='translate:50px 0'", "")]
    public void ACssTransformMovesTheRoot(string attribute, string style)
    {
        using Raster<Rgba8> r = Draw(style + "<rect width='10' height='10'/>", "width='100' height='100' " + attribute);
        Assert.Equal(Black, At(r, 55, 5));
        Assert.Equal(0, At(r, 5, 5).A);
    }

    [Theory]
    [InlineData("style='transform:none'", "")]
    [InlineData("", "<style>rect { transform: none }</style>")]
    public void CssTransformNoneOverridesTheAttribute(string attribute, string style)
    {
        using Raster<Rgba8> r = Draw($"{style}<rect width='20' height='20' transform='translate(50,0)' {attribute}/>");
        Assert.Equal(Black, At(r, 10, 10));
        Assert.Equal(0, At(r, 60, 10).A);
    }

    [Fact]
    public void RemIsTheRootFontSize()
    {
        using Raster<Rgba8> r = Draw("<rect y='10' width='2rem' height='5' style='stroke-width:1rem' stroke='black'/><text y='60' style='font-size:4rem'>I</text>", "font-size='10' width='100' height='100'", Fonts());

        // A stroke 10 wide reaches 5 above the rect, not 8.
        Assert.Equal(Black, At(r, 10, 6));
        Assert.Equal(0, At(r, 10, 3).A);

        // Text of 40px: its capitals reach no higher than 30 above the baseline.
        for (int y = 20; y < 29; y++)
        {
            Assert.All(r.Row(y).ToArray(), p => Assert.Equal(0, p.A));
        }
    }

    [Fact]
    public void RemOnTheRootIsItsOwnFontSize()
    {
        using Raster<Rgba8> r = Draw("<rect y='20' width='50' height='10' stroke='black'/>", "width='100' height='100' style='font-size:20px; stroke-width:1rem'");
        Assert.Equal(Black, At(r, 25, 12));
    }

    [Theory]
    [InlineData("<style>circle { r: 20px }</style><circle cx='50' cy='50'/>", 50, 50)]
    [InlineData("<circle r='1' style='cx:50px; cy:50px; r:20px'/>", 50, 50)]
    [InlineData("<rect style='width:40px;height:30px'/>", 35, 25)]
    [InlineData("<ellipse style='cx:50px;cy:50px;rx:20px;ry:10px'/>", 65, 50)]
    [InlineData("<style>path { d: path('M0 0H40V40H0Z') }</style><path/>", 35, 35)]
    [InlineData("<defs><rect id='r' height='10'/></defs><use href='#r' style='x:50px; y:50px' width='10'/><rect style='x:50px;y:50px;width:10px;height:10px'/>", 55, 55)]
    [InlineData("<symbol id='s'><rect width='100' height='100'/></symbol><use href='#s' style='width:40px;height:40px'/>", 30, 30)]
    [InlineData("<svg style='x:50px;y:50px;width:20px;height:20px'><rect width='100' height='100'/></svg>", 60, 60)]
    public void GeometryMayComeFromStyle(string body, int x, int y)
    {
        using Raster<Rgba8> r = Draw(body);
        Assert.Equal(Black, At(r, x, y));
        Assert.Equal(0, At(r, 95, 5).A);
    }

    [Fact]
    public void AnImagesSizeMayComeFromStyle()
    {
        string href = "data:image/svg+xml," + Uri.EscapeDataString(Svg("<rect width='10' height='10'/>", "width='10' height='10'"));
        using Raster<Rgba8> r = Draw($"<image href=\"{href}\" style='x:50px;y:50px;width:20px;height:20px'/>");
        Assert.Equal(Black, At(r, 60, 60));
        Assert.Equal(0, At(r, 40, 40).A);
    }

    [Fact]
    public void CssDNoneDrawsNothing()
    {
        using Raster<Rgba8> r = Draw("<path d='M0 0h100v100z' style='d: none'/>");
        Assert.Equal(0, At(r, 90, 10).A);
    }

    [Fact]
    public void PercentEncodedDataUrisKeepTheirBytes()
    {
        using Raster<Rgba8> dot = Raster.Create<Rgba8>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            dot.Row(y).Fill(Red);
        }

        using MemoryStream png = new();
        dot.Save(png, Egami.Formats.Png.PngFormat.Info);
        StringBuilder href = new("data:image/png,");
        foreach (byte b in png.ToArray())
        {
            href.Append(System.Globalization.CultureInfo.InvariantCulture, $"%{b:X2}");
        }

        using Raster<Rgba8> r = Draw($"<image width='100' height='100' href='{href}'/>");
        Assert.Equal(Red, At(r, 50, 50));
    }

    private static SvgLoadOptions Fonts()
    {
        FontCollection fonts = new();
        fonts.AddFile(Path.Combine(TestSvg.Root, "tests", "svg", "resvg", "fonts", "NotoSans-Regular.ttf"));
        return new SvgLoadOptions { Fonts = new SvgFontOptions { Collection = fonts, UseSystemFonts = false, DefaultFamily = "Noto Sans" } };
    }
}
