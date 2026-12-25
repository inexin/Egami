using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;
using Egami.VectorFormats.Odg;
using Egami.VectorFormats.Rendering;

namespace Egami.VectorFormats.Tests;

/// <summary>Shapes and text drawn as ODF and LibreOffice mean them; at 25.4 DPI one pixel is a millimetre.</summary>
public class OdgFidelityTests
{
    private static readonly VectorRenderOptions s_mm = new() { Dpi = 25.4f };

    private const string Black = "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:stroke=\"none\"";

    private static string Graphic(string name, string properties) =>
        $"<style:style style:name=\"{name}\" style:family=\"graphic\"><style:graphic-properties {properties}/></style:style>";

    private static FontCollection Noto()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf"));
        return fonts;
    }

    private static Raster<Rgba8> Draw(string shapes, string automatic = "", string styles = "", VectorRenderOptions? options = null) =>
        VectorDrawing.Load(OdgFiles.FlatPage(shapes, automatic, styles)).Pages[0].Rasterize<Rgba8>(options ?? s_mm);

    private static bool Dark(Rgba8 pixel) => pixel.R < 96 && pixel.G < 96 && pixel.B < 96;

    private static bool Light(Rgba8 pixel) => pixel.R > 192 && pixel.G > 192 && pixel.B > 192;

    private static int Count(Raster<Rgba8> raster, Func<Rgba8, bool> match)
    {
        int count = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                count += match(raster.GetPixel(x, y)) ? 1 : 0;
            }
        }

        return count;
    }

    private static string Custom(string size, string geometry) =>
        $"<draw:custom-shape draw:style-name=\"gr1\" {size}><draw:enhanced-geometry {geometry}</draw:enhanced-geometry></draw:custom-shape>";

    [Fact]
    public void AnEmptyViewBoxIsTheShapesSizeInHundredthsOfAMillimetre()
    {
        using Raster<Rgba8> raster = Draw(
            Custom("svg:width=\"100mm\" svg:height=\"50mm\"",
                "svg:viewBox=\"0 0 0 0\" draw:enhanced-path=\"M 0 0 L ?f0 0 ?f0 ?f1 0 ?f1 Z N\">"
                + "<draw:equation draw:name=\"f0\" draw:formula=\"logwidth\"/><draw:equation draw:name=\"f1\" draw:formula=\"logheight\"/>"),
            Graphic("gr1", Black));

        Assert.True(Dark(raster.GetPixel(95, 45)));
    }

    [Theory]
    [InlineData("M 10800 0 X 21600 10800 10800 21600 L 0 21600 0 0 Z N")]
    [InlineData("M 0 10800 Y 10800 0 21600 10800 10800 21600 L 0 21600 Z N")]
    public void FurtherQuadrantsStartAlongTheOtherAxis(string path)
    {
        using Raster<Rgba8> raster = Draw(
            Custom("svg:width=\"100mm\" svg:height=\"50mm\"", $"svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"{path}\">"),
            Graphic("gr1", Black));

        // Inside the round right end, down and to the right of the centre.
        Assert.True(Dark(raster.GetPixel(83, 41)));
    }

    [Fact]
    public void AStretchPointKeepsCornersRound()
    {
        using Raster<Rgba8> raster = Draw(
            Custom("svg:width=\"100mm\" svg:height=\"20mm\"",
                "svg:viewBox=\"0 0 21600 21600\" draw:path-stretchpoint-x=\"10800\" draw:path-stretchpoint-y=\"10800\" "
                + "draw:enhanced-path=\"M 3600 0 X 0 3600 L 0 18000 Y 3600 21600 L 18000 21600 X 21600 18000 L 21600 3600 Y 18000 0 Z N\">"),
            Graphic("gr1", Black));

        // A corner 3.3 mm round leaves this filled; one stretched to 16.7 mm does not.
        Assert.True(Dark(raster.GetPixel(3, 0)));
        Assert.True(Dark(raster.GetPixel(96, 0)));
        Assert.True(Light(raster.GetPixel(0, 0)));
    }

    private const string AutoColour =
        "<style:style style:name=\"standard\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"none\"/>"
        + "<style:text-properties style:use-window-font-color=\"true\" loext:opacity=\"0%\" fo:font-size=\"36pt\"/></style:style>";

    private static string Box(string fill, string text) =>
        Graphic("gr1", fill).Replace("style:family=\"graphic\"", "style:family=\"graphic\" style:parent-style-name=\"standard\"", StringComparison.Ordinal) + text;

    private static Raster<Rgba8> DrawText(string fill, string textStyle = "") => Draw(
        "<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"><text:p><text:span text:style-name=\"T\">MMMM</text:span></text:p></draw:rect>",
        Box(fill, $"<style:style style:name=\"T\" style:family=\"text\"><style:text-properties {textStyle}/></style:style>"),
        AutoColour);

    [Fact]
    public void TextInTheAutomaticColourIsDrawn()
    {
        using Raster<Rgba8> onLight = DrawText("draw:fill=\"solid\" draw:fill-color=\"#729fcf\"");
        using Raster<Rgba8> onDark = DrawText("draw:fill=\"solid\" draw:fill-color=\"#333333\"");

        Assert.True(Count(onLight, Dark) > 20);
        Assert.True(Count(onDark, Light) > 20);
    }

    [Fact]
    public void AColourOfItsOwnReplacesTheAutomaticOne()
    {
        using Raster<Rgba8> raster = DrawText("draw:fill=\"none\"", "fo:color=\"#ff0000\"");

        Assert.True(Count(raster, p => p.R > 192 && p.G < 64 && p.B < 64) > 20);
    }

    [Theory]
    [InlineData("<text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"-\"><style:list-level-properties text:space-before=\"3mm\" text:min-label-width=\"6mm\"/></text:list-level-style-bullet>")]
    [InlineData("<text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"-\"><style:list-level-properties><style:list-level-label-alignment fo:margin-left=\"9mm\" fo:text-indent=\"-6mm\"/></style:list-level-properties></text:list-level-style-bullet>")]
    public void AListLabelStandsBeforeTheTextWhenTheShapesStyleSetsAZeroMargin(string level)
    {
        byte[] data = OdgFiles.FlatPage(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"5cm\" svg:height=\"2cm\"><text:list text:style-name=\"L\"><text:list-item><text:p>a</text:p></text:list-item></text:list></draw:rect>",
            $"<style:style style:name=\"gr1\" style:family=\"graphic\"><style:paragraph-properties fo:margin-left=\"0mm\"/></style:style><text:list-style style:name=\"L\">{level}</text:list-style>");

        OdgShape shape = (OdgShape)OdgReader.Read(data, null, EgamiContext.Default, new OdgReport()).Pages[0].Items[0];
        OdgParagraph paragraph = shape.Text!.Paragraphs[0];

        Assert.Equal(3 * 72 / 25.4, paragraph.LabelIndent, 0.01);
        Assert.Equal(9 * 72 / 25.4, paragraph.MarginLeft, 0.01);
    }

    [Fact]
    public void ALineHeightOfAHundredPercentIsTheFontsOwn()
    {
        static Raster<Rgba8> Lines(string paragraph) => Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"><text:p text:style-name=\"P\">M<text:line-break/>M<text:line-break/>M</text:p></draw:rect>",
            Graphic("gr1", "draw:fill=\"none\" draw:stroke=\"none\"")
                + $"<style:style style:name=\"P\" style:family=\"paragraph\"><style:paragraph-properties {paragraph}/><style:text-properties fo:font-family=\"Noto Sans\"/></style:style>",
            options: s_mm with { Fonts = Noto() });

        using Raster<Rgba8> single = Lines("fo:line-height=\"100%\"");
        using Raster<Rgba8> plain = Lines("");

        for (int y = 0; y < plain.Height; y++)
        {
            for (int x = 0; x < plain.Width; x++)
            {
                Assert.Equal(plain.GetPixel(x, y), single.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void ASpaceInFittedTextTakesItsWidth()
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(""));
        VectorRenderOptions options = s_mm with { Fonts = Noto() };

        int RightEdge(string text)
        {
            OdgRunStyle style = new("Noto Sans", 36, 400, false, new RgbaF32(0, 0, 0, 1), default, default, 0, 0, null, false);
            OdgText placed = new() { Area = new RectF(5, 40, 200, 40), Places = [.. new OdgCharacterPlace[text.Length]] };
            OdgParagraph paragraph = new() { Style = style };
            paragraph.Runs.Add(new OdgRun(text, style));
            placed.Paragraphs.Add(paragraph);
            OdgShape shape = new() { Box = new RectF(0, 0, 200, 40), Text = placed };

            using Raster<Rgba8> raster = Raster.Create<Rgba8>(400, 200);
            using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
            canvas.Clear(new Rgba8(255, 255, 255, 255));
            OdgPainter.PaintItems(canvas, [shape], new OdgRenderContext(options, drawing, new OdgReport()), 0);
            for (int x = raster.Width - 1; x >= 0; x--)
            {
                for (int y = 0; y < raster.Height; y++)
                {
                    if (Dark(raster.GetPixel(x, y)))
                    {
                        return x;
                    }
                }
            }

            return -1;
        }

        Assert.True(RightEdge("I I") > RightEdge("II") + 5);
    }

    [Theory]
    [InlineData("<draw:frame draw:style-name=\"gr1\" svg:width=\"5cm\" svg:height=\"2cm\"><draw:text-box><text:p>a</text:p></draw:text-box></draw:frame>", true)]
    [InlineData("<draw:rect draw:style-name=\"gr1\" svg:width=\"5cm\" svg:height=\"2cm\"><text:p>a</text:p></draw:rect>", false)]
    public void ATextBoxWrapsWhateverTheWrapOptionSays(string shape, bool wraps)
    {
        byte[] data = OdgFiles.FlatPage(shape, Graphic("gr1", "fo:wrap-option=\"no-wrap\""));

        OdgShape read = (OdgShape)OdgReader.Read(data, null, EgamiContext.Default, new OdgReport()).Pages[0].Items[0];

        Assert.Equal(wraps, read.Text!.Wrap);
    }

    [Fact]
    public void ShadowBlurGrowsWithTheResolution()
    {
        const string Shapes = "<draw:rect draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"30mm\" svg:height=\"30mm\"/>";
        string style = Graphic("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ffffff\" draw:stroke=\"none\" draw:shadow=\"visible\" "
            + "draw:shadow-offset-x=\"30mm\" draw:shadow-offset-y=\"0mm\" draw:shadow-color=\"#000000\" loext:shadow-blur=\"8mm\"");

        using Raster<Rgba8> coarse = Draw(Shapes, style);
        using Raster<Rgba8> fine = Draw(Shapes, style, options: new VectorRenderOptions { Dpi = 254 });

        // 3 mm outside the shadow's right edge, the same shade at either resolution.
        Assert.InRange(fine.GetPixel(730, 250).R - coarse.GetPixel(73, 25).R, -20, 20);
    }
}
