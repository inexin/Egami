using Egami.Pixels;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// Drawing CorelDRAW pages: at 10 DPI a test page of 10 by 5 inches is 100 by 50 pixels, one pixel a tenth of an inch, and the
/// page's centre, CorelDRAW's origin, is pixel (50, 25).
/// </summary>
public class CdrDrawTests
{
    internal static readonly VectorRenderOptions Tenth = new() { Dpi = 10 };

    private static readonly byte[] s_red = Rgb(255, 0, 0), s_blue = Rgb(0, 0, 255), s_yellow = Rgb(255, 255, 0);

    internal static Raster<Rgba8> Draw(byte[] file) => VectorDrawing.Load(file).Pages[0].Rasterize<Rgba8>(Tenth);

    private static Raster<Rgba8> DrawObjects(CdrFiles w, byte[][] resources, params byte[][] objects) =>
        Draw(w.Document(10, 5, resources, [Page([Layer(objects)])]));

    internal static bool Near(Rgba8 pixel, int r, int g, int b, int tolerance = 24) =>
        Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance;

    /// <summary>Checks the 2-inch red square at the page's centre, pixels 40 to 60 across and 15 to 35 down.</summary>
    internal static void AssertRedSquare(Raster<Rgba8> raster)
    {
        Assert.Equal((100, 50), (raster.Width, raster.Height));
        Assert.True(Near(raster.GetPixel(50, 25), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(42, 17), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(57, 32), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(37, 25), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(50, 12), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(63, 38), 255, 255, 255));
    }

    /// <summary>A drawing that uses most of what the reader reads, for the tests that break files.</summary>
    internal static byte[] Sampler(CdrFiles w)
    {
        byte[][] resources =
        [
            w.Uniform(1, s_red), w.Fountain(2, 1, 30, [(0, s_red), (100, s_blue)]), w.Outline(10, 0.02, Rgb(0, 0, 0), dashes: [3, 2], start: 100),
            Arrow(100, (0, 0, 0), (-3, 1, 0x40), (-3, -1, 0x48)), Pattern(60, [[true, false], [false, true]]),
            w.TwoColor(3, 60, 0.2, 0.2, s_red, s_yellow), Image(50, [[(255, 0, 0), (0, 0, 255)]]), PaletteColor(7, s_blue), w.Uniform(4, Color(0x19, 7)),
        ];
        byte[][] objects =
        [
            Object(Loda(1, w.Rect(2, 1, 0.2), fill: 2, outline: 10, extra: w.Transparency(300)), w.Trfd(tx: -4, ty: 1)),
            Object(Loda(2, Ellipse(1, 1, 30, 300, pie: true), fill: 3, outline: 10), w.Trfd(tx: -1, ty: 1)),
            Object(Loda(3, Curve((0, 0, 0), (0.5, 1, 0xC0), (1.5, 1, 0xC0), (2, 0, 0x80), (1, -0.5, 0x48)), fill: 1, outline: 10), w.Trfd(tx: 1, ty: 1)),
            Group(Object(Loda(0x14, Curve((0, 1, 0), (0.95, 0.31, 0x40)), fill: 1, extra: (0x2AF8, w.PolygonArguments(5, 2))), w.Trfd(tx: -3, ty: -1.5))),
            Object(Loda(5, w.ImageObject(50, 0, 0, 2, 1, (0, 0, 0), (2, 0, 0x40), (1, 1, 0x48)), outline: 10), w.Trfd(a: 0.8, b: -0.6, c: 0.6, d: 0.8, tx: 0, ty: -2)),
            Object(Loda(1, w.Rect(1, 1), fill: 4), w.Trfd(tx: 3, ty: -2)),
        ];
        return w.Document(10, 5, resources, [Page([Layer(objects)])]);
    }

    [Fact]
    public void TheSamplerDrawsWithoutWarnings()
    {
        VectorDrawing drawing = VectorDrawing.Load(Sampler(new CdrFiles()));
        Assert.Empty(drawing.Warnings);
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(Tenth);
        Assert.True(Near(raster.GetPixel(85, 40), 0, 0, 255));
    }

    [Fact]
    public void AnEllipseFillsItsBox()
    {
        CdrFiles w = new();
        using Raster<Rgba8> raster = DrawObjects(w, [w.Uniform(1, s_blue)], Object(Loda(2, Ellipse(4, 2), fill: 1), w.Trfd(tx: -2, ty: -1)));
        Assert.True(Near(raster.GetPixel(50, 25), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(32, 25), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(32, 16), 255, 255, 255));
    }

    [Fact]
    public void TheFirstObjectStoredIsOnTop()
    {
        CdrFiles w = new();
        using Raster<Rgba8> raster = DrawObjects(
            w,
            [w.Uniform(1, s_red), w.Uniform(2, s_blue)],
            Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1)),
            Group(Object(Loda(1, w.Rect(4, 4), fill: 2), w.Trfd(tx: -2, ty: -2))));

        Assert.True(Near(raster.GetPixel(50, 25), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(32, 25), 0, 0, 255));
    }

    [Fact]
    public void AHiddenLayerIsNotDrawn()
    {
        CdrFiles w = new();
        byte[] blue = Object(Loda(1, w.Rect(4, 4), fill: 2), w.Trfd(tx: -2, ty: -2));
        using Raster<Rgba8> raster = Draw(w.Document(10, 5, [w.Uniform(2, s_blue)], [Page([Layer([blue], flags: 0x100)])]));
        Assert.True(Near(raster.GetPixel(50, 25), 255, 255, 255));
    }

    [Fact]
    public void TransformsMoveScaleAndTurnObjects()
    {
        CdrFiles w = new();

        // A 1 by 0.5 inch rectangle scaled twice and turned a quarter: 1 inch wide and 2 high, its corner at (1, 0).
        using Raster<Rgba8> raster = DrawObjects(w, [w.Uniform(1, s_red)], Object(Loda(1, w.Rect(1, 0.5), fill: 1), w.Trfd(a: 0, b: -2, c: 2, d: 0, tx: 1, ty: 0)));
        Assert.True(Near(raster.GetPixel(55, 15), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(55, 28), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(45, 15), 255, 255, 255));
    }

    [Fact]
    public void UniformTransparencyLetsThePageShowThrough()
    {
        CdrFiles w = new();
        using Raster<Rgba8> raster = DrawObjects(w, [w.Uniform(1, s_red)], Object(Loda(1, w.Rect(2, 2), fill: 1, extra: w.Transparency(250)), w.Trfd(tx: -1, ty: -1)));
        Assert.True(Near(raster.GetPixel(50, 25), 255, 191, 191, 12));
    }

    [Fact]
    public void ColourModelsAreConverted()
    {
        CdrFiles w = new();
        byte[][] colors =
        [
            Cmyk(0, 100, 100, 0),
            Color(6, 120 | (200u << 16) | (255u << 24)),
            Color(9, 128),
            Color(4, 0x00FF00FF),
            Color(0x19, 7),
            Color(0x19, 8),
        ];
        byte[][] resources = [.. colors.Select((c, i) => w.Uniform((uint)(i + 1), c)), PaletteColor(7, s_blue)];
        byte[][] objects = [.. colors.Select((_, i) => Object(Loda(1, w.Rect(1, 1), fill: (uint)(i + 1)), w.Trfd(tx: -4.5 + (i * 1.5), ty: -0.5)))];
        VectorDrawing drawing = VectorDrawing.Load(w.Document(10, 5, resources, [Page([Layer(objects)])]));
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(Tenth);

        Rgba8 cmyk = raster.GetPixel(10, 25), hsb = raster.GetPixel(25, 25), grey = raster.GetPixel(40, 25);
        Rgba8 palette = raster.GetPixel(70, 25), missing = raster.GetPixel(85, 25);
        Assert.True(cmyk.R > 200 && cmyk.G < 90 && cmyk.B < 90, cmyk.ToString());
        Assert.True(hsb.G > 200 && hsb.R < 120 && hsb.B < 120, hsb.ToString());
        Assert.True(Near(grey, 128, 128, 128, 8), grey.ToString());
        Assert.True(Near(palette, 0, 0, 255), palette.ToString());
        Assert.True(Near(missing, 0, 0, 0), missing.ToString());
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.PaletteColor");
    }

    [Fact]
    public void ALinearFountainRunsAcrossTheObject()
    {
        CdrFiles w = new();
        using Raster<Rgba8> raster = DrawObjects(w, [w.Fountain(1, 1, 0, [(0, s_red), (100, s_blue)])], Object(Loda(1, w.Rect(4, 2), fill: 1), w.Trfd(tx: -2, ty: -1)));
        Rgba8 left = raster.GetPixel(31, 25), right = raster.GetPixel(69, 25);
        Assert.True(left.R > 200 && left.B < 60, left.ToString());
        Assert.True(right.B > 200 && right.R < 60, right.ToString());
    }

    [Fact]
    public void AStarLeavesItsMiddleOpen()
    {
        CdrFiles w = new();
        byte[] star = Object(Loda(0x14, Curve((0, 1, 0), (Math.Sin(4 * Math.PI / 5), Math.Cos(4 * Math.PI / 5), 0x40)), fill: 1, extra: (0x2AF8, w.PolygonArguments(5, 2))), w.Trfd(tx: 0, ty: 0));
        using Raster<Rgba8> raster = DrawObjects(w, [w.Uniform(1, s_red)], star);
        Assert.True(Near(raster.GetPixel(50, 25), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(50, 20), 255, 0, 0));
    }

    [Fact]
    public void AnImageIsPlacedAndClippedToItsOutline()
    {
        CdrFiles w = new();
        byte[] image = Object(Loda(5, w.ImageObject(50, 0, 0, 2, 1, (0, 0, 0), (2, 0, 0x40), (1, 1, 0x48))), w.Trfd(tx: -1, ty: -0.5));
        using Raster<Rgba8> raster = DrawObjects(w, [Image(50, [[(255, 0, 0), (0, 0, 255)]])], image);
        Assert.True(Near(raster.GetPixel(45, 28), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(55, 28), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(41, 21), 255, 255, 255));
    }

    [Fact]
    public void ATwoColourPatternTilesBothColours()
    {
        CdrFiles w = new();
        bool[][] checker = [.. Enumerable.Range(0, 8).Select(y => Enumerable.Range(0, 8).Select(x => (x / 4) != (y / 4)).ToArray())];
        using Raster<Rgba8> raster = DrawObjects(
            w,
            [Pattern(60, checker), w.TwoColor(1, 60, 1, 1, s_red, s_yellow)],
            Object(Loda(1, w.Rect(4, 2), fill: 1), w.Trfd(tx: -2, ty: -1)));

        int red = 0, yellow = 0;
        for (int y = 16; y < 34; y++)
        {
            for (int x = 31; x < 69; x++)
            {
                Rgba8 p = raster.GetPixel(x, y);
                red += Near(p, 255, 0, 0) ? 1 : 0;
                yellow += Near(p, 255, 255, 0) ? 1 : 0;
            }
        }

        Assert.True(red > 150 && yellow > 150, $"{red} red, {yellow} yellow");
    }

    [Fact]
    public void AnOutlineIsStrokedInItsWidthAndColour()
    {
        CdrFiles w = new();
        byte[] line = Object(Loda(3, Curve((-3, 0, 0), (3, 0, 0x40)), outline: 1), w.Trfd());
        using Raster<Rgba8> raster = DrawObjects(w, [w.Outline(1, 0.3, s_blue)], line);
        Assert.True(Near(raster.GetPixel(50, 25), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(50, 22), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(10, 25), 255, 255, 255));
    }

    [Fact]
    public void AnOutlineWithoutTheDrawFlagIsNotDrawn()
    {
        CdrFiles w = new();
        byte[] line = Object(Loda(3, Curve((-3, 0, 0), (3, 0, 0x40)), outline: 1), w.Trfd());
        using Raster<Rgba8> raster = DrawObjects(w, [w.Outline(1, 0.3, s_blue, flags: 1)], line);
        Assert.True(Near(raster.GetPixel(50, 25), 255, 255, 255));
    }

    [Fact]
    public void AnOutlineThinnerThanHalfAHundredthOfAMillimetreIsAHairline()
    {
        CdrFiles w = new();
        byte[] line = Object(Loda(3, Curve((-3, 0, 0), (3, 0, 0x40)), outline: 1), w.Trfd());
        using Raster<Rgba8> raster = DrawObjects(w, [w.Outline(1, 0.00001, s_blue)], line);
        Rgba8 a = raster.GetPixel(50, 24), b = raster.GetPixel(50, 25);
        Assert.True(Math.Min(a.R, b.R) < 128, $"{a} {b}");
    }
}
