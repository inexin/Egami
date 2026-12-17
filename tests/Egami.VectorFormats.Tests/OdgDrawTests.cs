using System.Text;

using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>Drawing pages: at 25.4 DPI a test page of 100 by 50 mm is 100 by 50 pixels, one pixel a millimetre.</summary>
public class OdgDrawTests
{
    private static readonly VectorRenderOptions s_mm = new() { Dpi = 25.4f };

    private static string Style(string name, string graphic, string extra = "") =>
        $"<style:style style:name=\"{name}\" style:family=\"graphic\"><style:graphic-properties {graphic}/>{extra}</style:style>";

    private static Raster<Rgba8> Draw(string shapes, string automatic = "", string styles = "", VectorRenderOptions? options = null) =>
        VectorDrawing.Load(OdgFiles.FlatPage(shapes, automatic, styles)).Pages[0].Rasterize<Rgba8>(options ?? s_mm);

    private static bool Near(Rgba8 pixel, int r, int g, int b, int tolerance = 24) =>
        Math.Abs(pixel.R - r) <= tolerance && Math.Abs(pixel.G - g) <= tolerance && Math.Abs(pixel.B - b) <= tolerance;

    [Fact]
    public void APageRastersAtItsSizeOverWhite()
    {
        using Raster<Rgba8> raster = Draw("");
        Assert.Equal((100, 50), (raster.Width, raster.Height));
        Assert.True(Near(raster.GetPixel(50, 25), 255, 255, 255));
    }

    [Fact]
    public void ARectangleIsFilledInItsStylesColour()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"10mm\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"none\""));

        Assert.True(Near(raster.GetPixel(20, 15), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(5, 5), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(35, 15), 255, 255, 255));
    }

    [Fact]
    public void StylesInheritFromTheirParents()
    {
        string styles = Style("Base", "draw:fill=\"solid\" draw:fill-color=\"#0000ff\" draw:stroke=\"none\"");
        string automatic = "<style:style style:name=\"gr1\" style:family=\"graphic\" style:parent-style-name=\"Base\"><style:graphic-properties draw:opacity=\"100%\"/></style:style>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"10mm\"/>", automatic, styles);

        Assert.True(Near(raster.GetPixel(20, 15), 0, 0, 255));
    }

    [Fact]
    public void ATransformPlacesTheShape()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"10mm\" svg:height=\"10mm\" draw:transform=\"translate(60mm 30mm)\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#00ff00\" draw:stroke=\"none\""));

        Assert.True(Near(raster.GetPixel(65, 35), 0, 255, 0));
        Assert.True(Near(raster.GetPixel(5, 5), 255, 255, 255));
    }

    [Fact]
    public void ARotationTurnsTheShapeCounterClockwise()
    {
        // A 40 by 4 mm bar turned a quarter counter-clockwise about its corner at (50, 45) stands up from there.
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"40mm\" svg:height=\"4mm\" draw:transform=\"rotate(1.5707963267949) translate(50mm 45mm)\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:stroke=\"none\""));

        Assert.True(Near(raster.GetPixel(51, 25), 0, 0, 0));
        Assert.True(Near(raster.GetPixel(70, 43), 255, 255, 255));
    }

    [Fact]
    public void LaterShapesAreDrawnOverEarlierOnesUnlessTheZIndexSaysOtherwise()
    {
        string automatic = Style("red", "draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"none\"")
            + Style("blue", "draw:fill=\"solid\" draw:fill-color=\"#0000ff\" draw:stroke=\"none\"");
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"red\" draw:z-index=\"1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"/>"
            + "<draw:rect draw:style-name=\"blue\" draw:z-index=\"0\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"/>",
            automatic);

        Assert.True(Near(raster.GetPixel(20, 20), 255, 0, 0));
    }

    [Fact]
    public void ShapesOnAHiddenLayerAreNotDrawnUnlessTheOptionsShowIt()
    {
        string layers = "<draw:layer-set><draw:layer draw:name=\"layout\"/><draw:layer draw:name=\"Notes\" draw:display=\"none\"/></draw:layer-set>";
        string automatic = "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"none\"/></style:style>";
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.Package(
            "<draw:page draw:master-page-name=\"Default\"><draw:rect draw:layer=\"Notes\" draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"10mm\"/></draw:page>",
            automatic: automatic,
            layers: layers));

        using Raster<Rgba8> hidden = drawing.Pages[0].Rasterize<Rgba8>(s_mm);
        using Raster<Rgba8> shown = drawing.Pages[0].Rasterize<Rgba8>(s_mm with { LayerVisibility = new Dictionary<string, bool> { ["Notes"] = true } });

        Assert.True(Near(hidden.GetPixel(20, 15), 255, 255, 255));
        Assert.True(Near(shown.GetPixel(20, 15), 255, 0, 0));
    }

    [Fact]
    public void ALinearGradientRunsFromTheStartColourAtTheTop()
    {
        string automatic = Style("gr1", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\" draw:stroke=\"none\"");
        string styles = "<draw:gradient draw:name=\"g\" draw:style=\"linear\" draw:start-color=\"#000000\" draw:end-color=\"#ffffff\" draw:angle=\"0\" draw:border=\"0%\"/>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles);

        Assert.True(raster.GetPixel(50, 2).R < 40);
        Assert.True(raster.GetPixel(50, 47).R > 215);
        Assert.InRange(raster.GetPixel(50, 25).R, 100, 155);
    }

    [Fact]
    public void EveryGradientStyleDraws()
    {
        foreach (string style in new[] { "linear", "axial", "radial", "ellipsoid", "square", "rectangular" })
        {
            string automatic = Style("gr1", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\" draw:stroke=\"none\" draw:gradient-step-count=\"0\"");
            string styles = $"<draw:gradient draw:name=\"g\" draw:style=\"{style}\" draw:start-color=\"#000000\" draw:end-color=\"#ffffff\" draw:cx=\"50%\" draw:cy=\"50%\" draw:angle=\"300\" draw:border=\"10%\"/>";
            using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles);

            // Every style but linear ends in the end colour at the middle; linear passes it halfway.
            Assert.True(raster.GetPixel(50, 25).R > 90, style);
            Assert.True(raster.GetPixel(1, 1).R < 100, style);
        }
    }

    [Fact]
    public void AStepCountDrawsBands()
    {
        string automatic = Style("gr1", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\" draw:stroke=\"none\" draw:gradient-step-count=\"2\"");
        string styles = "<draw:gradient draw:name=\"g\" draw:style=\"linear\" draw:start-color=\"#000000\" draw:end-color=\"#ffffff\" draw:angle=\"0\"/>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles);

        Assert.True(raster.GetPixel(50, 20).R < 20);
        Assert.True(raster.GetPixel(50, 30).R > 235);
    }

    [Fact]
    public void AHatchDrawsLinesOverItsBackground()
    {
        string automatic = Style("gr1", "draw:fill=\"hatch\" draw:fill-hatch-name=\"h\" draw:fill-hatch-solid=\"true\" draw:fill-color=\"#ffff00\" draw:stroke=\"none\"");
        string styles = "<draw:hatch draw:name=\"h\" draw:style=\"single\" draw:color=\"#000000\" draw:distance=\"4mm\" draw:rotation=\"0\"/>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles);

        int dark = 0, yellow = 0;
        for (int y = 0; y < 50; y++)
        {
            Rgba8 p = raster.GetPixel(50, y);
            dark += p.R < 128 ? 1 : 0;
            yellow += Near(p, 255, 255, 0) ? 1 : 0;
        }

        Assert.InRange(dark, 6, 26);
        Assert.True(yellow > 20);
    }

    [Fact]
    public void ABitmapFillTilesItsPicture()
    {
        using Raster<Rgba8> tile = Raster.Create<Rgba8>(2, 2);
        tile.SetPixel(0, 0, new Rgba8(255, 0, 0, 255));
        tile.SetPixel(1, 1, new Rgba8(255, 0, 0, 255));
        tile.SetPixel(1, 0, new Rgba8(0, 0, 255, 255));
        tile.SetPixel(0, 1, new Rgba8(0, 0, 255, 255));
        using MemoryStream png = new();
        tile.Save(png, PngFormat.Info);
        string automatic = Style("gr1", "draw:fill=\"bitmap\" draw:fill-image-name=\"b\" style:repeat=\"repeat\" draw:fill-image-width=\"10mm\" draw:fill-image-height=\"10mm\" draw:fill-image-ref-point=\"top-left\" draw:stroke=\"none\"");
        string styles = $"<draw:fill-image draw:name=\"b\"><office:binary-data>{Convert.ToBase64String(png.ToArray())}</office:binary-data></draw:fill-image>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles, s_mm with { CanvasOptions = new CanvasOptions() });

        Assert.True(Near(raster.GetPixel(2, 2), 255, 0, 0, 60));
        Assert.True(Near(raster.GetPixel(7, 2), 0, 0, 255, 60));
        Assert.True(Near(raster.GetPixel(12, 2), 255, 0, 0, 60));
    }

    [Fact]
    public void OpacityBlendsTheFill()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:opacity=\"50%\" draw:stroke=\"none\""));

        Assert.InRange(raster.GetPixel(50, 25).R, 110, 145);
    }

    [Fact]
    public void ATransparencyGradientFadesTheFill()
    {
        string automatic = Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:opacity-name=\"t\" draw:stroke=\"none\"");
        string styles = "<draw:opacity draw:name=\"t\" draw:style=\"linear\" draw:start=\"0%\" draw:end=\"100%\" draw:angle=\"0\"/>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>", automatic, styles);

        Assert.True(raster.GetPixel(50, 2).R > 215);
        Assert.True(raster.GetPixel(50, 47).R < 40);
    }

    [Fact]
    public void AShadowFallsBehindAndBesideTheShape()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"none\" draw:shadow=\"visible\" draw:shadow-offset-x=\"5mm\" draw:shadow-offset-y=\"5mm\" draw:shadow-color=\"#000000\""));

        Assert.True(Near(raster.GetPixel(20, 20), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(33, 33), 0, 0, 0));
        Assert.True(Near(raster.GetPixel(12, 33), 255, 255, 255));
    }

    [Fact]
    public void ALineIsStrokedWithItsWidthAndColour()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:line draw:style-name=\"gr1\" svg:x1=\"10mm\" svg:y1=\"25mm\" svg:x2=\"90mm\" svg:y2=\"25mm\"/>",
            Style("gr1", "draw:stroke=\"solid\" svg:stroke-color=\"#0000ff\" svg:stroke-width=\"2mm\""));

        Assert.True(Near(raster.GetPixel(50, 25), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(50, 20), 255, 255, 255));
        Assert.True(Near(raster.GetPixel(5, 25), 255, 255, 255));
    }

    [Fact]
    public void ADashedLineHasGaps()
    {
        string styles = "<draw:stroke-dash draw:name=\"d\" draw:style=\"rect\" draw:dots1=\"1\" draw:dots1-length=\"5mm\" draw:distance=\"5mm\"/>";
        using Raster<Rgba8> raster = Draw(
            "<draw:line draw:style-name=\"gr1\" svg:x1=\"0mm\" svg:y1=\"25mm\" svg:x2=\"100mm\" svg:y2=\"25mm\"/>",
            Style("gr1", "draw:stroke=\"dash\" draw:stroke-dash=\"d\" svg:stroke-color=\"#000000\" svg:stroke-width=\"2mm\""),
            styles);

        Assert.True(raster.GetPixel(2, 25).R < 60);
        Assert.True(raster.GetPixel(7, 25).R > 200);
        Assert.True(raster.GetPixel(12, 25).R < 60);
    }

    [Fact]
    public void ALineEndIsDrawnAtTheEnd()
    {
        string styles = "<draw:marker draw:name=\"Arrow\" svg:viewBox=\"0 0 20 30\" svg:d=\"M10 0 L20 30 L0 30 Z\"/>";
        using Raster<Rgba8> raster = Draw(
            "<draw:line draw:style-name=\"gr1\" svg:x1=\"10mm\" svg:y1=\"25mm\" svg:x2=\"90mm\" svg:y2=\"25mm\"/>",
            Style("gr1", "draw:stroke=\"solid\" svg:stroke-color=\"#000000\" svg:stroke-width=\"0.5mm\" draw:marker-end=\"Arrow\" draw:marker-end-width=\"8mm\""),
            styles);

        // The arrow is 8 mm wide at its base, 12 mm back from the tip at 90 mm.
        Assert.True(raster.GetPixel(80, 22).R < 100);
        Assert.True(raster.GetPixel(50, 22).R > 200);
    }

    [Fact]
    public void AnEllipseAndACustomShapeFillTheirOutlineOnly()
    {
        string automatic = Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:stroke=\"none\"");
        string shapes = "<draw:ellipse draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"40mm\" svg:height=\"40mm\"/>"
            + "<draw:custom-shape draw:style-name=\"gr1\" svg:x=\"50mm\" svg:y=\"0mm\" svg:width=\"40mm\" svg:height=\"40mm\"><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"ellipse\" draw:enhanced-path=\"U 10800 10800 10800 10800 0 360 Z N\"/></draw:custom-shape>";
        using Raster<Rgba8> raster = Draw(shapes, automatic);

        Assert.True(raster.GetPixel(20, 20).R < 30);
        Assert.True(raster.GetPixel(2, 2).R > 225);
        Assert.True(raster.GetPixel(70, 20).R < 30);
        Assert.True(raster.GetPixel(52, 2).R > 225);
    }

    [Fact]
    public void APictureFrameDrawsItsInlinePicture()
    {
        using Raster<Rgba8> red = Raster.Create<Rgba8>(4, 4);
        red.Row(0).Fill(new Rgba8(255, 0, 0, 255));
        for (int y = 1; y < red.Height; y++)
        {
            red.Row(0).CopyTo(red.Row(y));
        }
        using MemoryStream png = new();
        red.Save(png, PngFormat.Info);
        string shapes = $"<draw:frame svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"><draw:image><office:binary-data>{Convert.ToBase64String(png.ToArray())}</office:binary-data></draw:image></draw:frame>";
        using Raster<Rgba8> raster = Draw(shapes);

        Assert.True(Near(raster.GetPixel(20, 20), 255, 0, 0));
        Assert.True(Near(raster.GetPixel(35, 20), 255, 255, 255));
    }

    [Fact]
    public void APictureInThePackageIsDrawn()
    {
        using Raster<Rgba8> green = Raster.Create<Rgba8>(4, 4);
        green.Row(0).Fill(new Rgba8(0, 255, 0, 255));
        for (int y = 1; y < green.Height; y++)
        {
            green.Row(0).CopyTo(green.Row(y));
        }
        using MemoryStream png = new();
        green.Save(png, PngFormat.Info);
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.Package(
            "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"><draw:image xlink:href=\"Pictures/g.png\"/></draw:frame></draw:page>",
            files: new Dictionary<string, byte[]> { ["Pictures/g.png"] = png.ToArray() }));

        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(s_mm);
        Assert.True(Near(raster.GetPixel(20, 20), 0, 255, 0));
    }

    [Fact]
    public void AnSvgPictureIsDrawn()
    {
        string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"#0000ff\"/></svg>";
        string shapes = $"<draw:frame svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\"><draw:image><office:binary-data>{Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))}</office:binary-data></draw:image></draw:frame>";
        using Raster<Rgba8> raster = Draw(shapes);

        Assert.True(Near(raster.GetPixel(20, 20), 0, 0, 255));
    }

    [Fact]
    public void TextIsDrawnInItsColour()
    {
        string automatic = Style("gr1", "draw:fill=\"none\" draw:stroke=\"none\" draw:textarea-vertical-align=\"middle\"")
            + "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:text-properties fo:font-size=\"30pt\" fo:color=\"#ff0000\" fo:font-family=\"Arial\"/></style:style>";
        using Raster<Rgba8> raster = Draw(
            "<draw:frame draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"100mm\" svg:height=\"50mm\"><draw:text-box><text:p text:style-name=\"P1\">HHHH HHHH</text:p></draw:text-box></draw:frame>",
            automatic,
            options: new VectorRenderOptions { Dpi = 72 });

        int red = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                Rgba8 p = raster.GetPixel(x, y);
                red += p.R > 200 && p.G < 60 && p.B < 60 ? 1 : 0;
            }
        }

        Assert.True(red > 200, $"{red} red pixels");
    }

    [Fact]
    public void CharacterScalingNarrowsText()
    {
        static int Right(string scale)
        {
            string automatic = Style("gr1", "draw:fill=\"none\" draw:stroke=\"none\" draw:textarea-horizontal-align=\"left\"")
                + $"<style:style style:name=\"T1\" style:family=\"text\"><style:text-properties fo:font-size=\"20pt\" fo:color=\"#000000\" fo:font-family=\"Arial\" {scale}/></style:style>";
            using Raster<Rgba8> raster = Draw(
                "<draw:frame draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"100mm\" svg:height=\"50mm\"><draw:text-box><text:p><text:span text:style-name=\"T1\">HHHHHHHH</text:span></text:p></draw:text-box></draw:frame>",
                automatic,
                options: new VectorRenderOptions { Dpi = 72 });
            int right = 0;
            for (int y = 0; y < raster.Height; y++)
            {
                for (int x = 0; x < raster.Width; x++)
                {
                    right = raster.GetPixel(x, y).R < 128 ? Math.Max(right, x) : right;
                }
            }

            return right;
        }

        int normal = Right(""), half = Right("style:text-scale=\"50%\"");
        Assert.InRange(half, (normal / 2) - 4, (normal / 2) + 4);
    }

    [Fact]
    public void HatchLinesStartAtTheBoxsBackCorner()
    {
        // Horizontal lines 10 mm apart run from the box's top edge, so with the box at 3 mm they fall on 3, 13, 23, 33 and 43 mm
        // (each hairline shared by the two pixel rows it lies between), never between.
        string automatic = Style("gr1", "draw:fill=\"hatch\" draw:fill-hatch-name=\"h\" draw:stroke=\"none\"");
        string styles = "<draw:hatch draw:name=\"h\" draw:style=\"single\" draw:color=\"#000000\" draw:distance=\"10mm\" draw:rotation=\"0\"/>";
        using Raster<Rgba8> raster = Draw("<draw:rect draw:style-name=\"gr1\" svg:y=\"3mm\" svg:width=\"100mm\" svg:height=\"47mm\"/>", automatic, styles);

        int[] dark = [.. Enumerable.Range(0, 50).Where(y => raster.GetPixel(50, y).R < 200)];
        Assert.Equal([3, 12, 13, 22, 23, 32, 33, 42, 43], dark);
    }

    [Fact]
    public void MasterPageShapesAndThePageBackgroundAreDrawn()
    {
        string automatic = Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#0000ff\" draw:stroke=\"none\"")
            + "<style:style style:name=\"dp1\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#ffff00\"/></style:style>";
        byte[] data = OdgFiles.Flat(
            "<draw:page draw:style-name=\"dp1\" draw:master-page-name=\"Default\"/>",
            automatic: automatic,
            masters: "<draw:rect draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"10mm\" svg:height=\"10mm\"/>");
        using Raster<Rgba8> raster = VectorDrawing.Load(data).Pages[0].Rasterize<Rgba8>(s_mm);

        Assert.True(Near(raster.GetPixel(5, 5), 0, 0, 255));
        Assert.True(Near(raster.GetPixel(50, 25), 255, 255, 0));
    }

    [Fact]
    public void DrawingOnARecorderAndIntoABoxWorks()
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"/>",
            Style("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ff0000\"")));
        using PictureRecorder recorder = new(new RectF(0, 0, 200, 100));
        drawing.Pages[0].Draw(recorder, new RectF(0, 0, 200, 100));
        Picture picture = recorder.Finish();
        Assert.True(picture.CallCount > 0);

        using Raster<Rgba8> raster = picture.ToRaster<Rgba8>();
        Assert.True(Near(raster.GetPixel(100, 50), 255, 0, 0));
    }

    [Fact]
    public void RasterLoadDrawsAPageThroughTheFormat()
    {
        byte[] data = OdgFiles.Flat("<draw:page draw:master-page-name=\"Default\"/><draw:page draw:master-page-name=\"Default\"/>");
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Odg);

        RasterInfo info = Raster.Probe(data, context);
        Assert.Equal(VectorFormat.Odg, info.Format);
        Assert.Equal(378, info.Width);
        Assert.Equal(189, info.Height);
        Assert.Equal(2, info.FrameCount);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context, new VectorDecodeOptions { Dpi = 25.4f, Frames = 1.. });
        Assert.Equal((100, 50), (raster.Width, raster.Height));
    }

    [Fact]
    public void TheSizeOptionsSetThePixelSize()
    {
        VectorPage page = VectorDrawing.Load(OdgFiles.FlatPage("")).Pages[0];
        using Raster<Rgba8> wide = page.Rasterize<Rgba8>(new VectorRenderOptions { Width = 200 });
        using Raster<Rgba8> tall = page.Rasterize<Rgba8>(new VectorRenderOptions { Height = 200 });
        using Raster<Rgba8> both = page.Rasterize<Rgba8>(new VectorRenderOptions { Width = 30, Height = 40 });

        Assert.Equal((200, 100), (wide.Width, wide.Height));
        Assert.Equal((400, 200), (tall.Width, tall.Height));
        Assert.Equal((30, 40), (both.Width, both.Height));
    }

    [Fact]
    public void ARasterPastTheLimitsIsRefused()
    {
        VectorPage page = VectorDrawing.Load(OdgFiles.FlatPage("")).Pages[0];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 100 } };
        Assert.Throws<LimitExceededException>(() => page.Rasterize<Rgba8>(new VectorRenderOptions { Context = context }));
    }

    // A paragraph's fo:text-indent moves its first line only; 20 mm is 20 pixels here.
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void AFirstLineIndentIsDrawn(string wrap)
    {
        string automatic = Style("gr1", $"draw:fill=\"none\" draw:stroke=\"none\" fo:wrap-option=\"{(wrap == "true" ? "wrap" : "no-wrap")}\" draw:textarea-horizontal-align=\"left\" fo:padding=\"0mm\"")
            + "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:text-indent=\"20mm\"/><style:text-properties fo:font-size=\"24pt\"/></style:style>";
        using Raster<Rgba8> raster = Draw(
            "<draw:frame draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"100mm\" svg:height=\"50mm\"><draw:text-box>"
            + "<text:p text:style-name=\"P1\">HHHH<text:line-break/>HHHH</text:p></draw:text-box></draw:frame>",
            automatic);

        Assert.InRange(FirstInk(raster, 0, 9), 20, 23);
        Assert.InRange(FirstInk(raster, 9, 18), 0, 3);
    }

    /// <summary>The leftmost column with dark ink in a band of rows.</summary>
    private static int FirstInk(Raster<Rgba8> raster, int top, int bottom)
    {
        for (int x = 0; x < raster.Width; x++)
        {
            for (int y = top; y < bottom; y++)
            {
                if (Near(raster.GetPixel(x, y), 0, 0, 0, 128))
                {
                    return x;
                }
            }
        }

        return raster.Width;
    }
}
