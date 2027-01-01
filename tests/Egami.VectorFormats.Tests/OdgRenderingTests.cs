using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.VectorFormats.Odg;
using Egami.VectorFormats.Rendering;

namespace Egami.VectorFormats.Tests;

/// <summary>Pictures, text, lists, fields, fills and effects of OpenDocument drawings; at 25.4 DPI one pixel is a millimetre.</summary>
public class OdgRenderingTests
{
    private static readonly VectorRenderOptions s_mm = new() { Dpi = 25.4f };

    private const string NoLook = "draw:fill=\"none\" draw:stroke=\"none\"";

    private static string Graphic(string name, string properties, string text = "") =>
        $"<style:style style:name=\"{name}\" style:family=\"graphic\"><style:graphic-properties {properties}/>{text}</style:style>";

    private static string ParagraphStyle(string name, string paragraph = "", string text = "") =>
        $"<style:style style:name=\"{name}\" style:family=\"paragraph\"><style:paragraph-properties {paragraph}/><style:text-properties {text}/></style:style>";

    private static FontCollection Noto()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf"));
        return fonts;
    }

    private static Raster<Rgba8> Draw(string shapes, string automatic = "", VectorRenderOptions? options = null) =>
        VectorDrawing.Load(OdgFiles.FlatPage(shapes, automatic)).Pages[0].Rasterize<Rgba8>(options ?? s_mm);

    private static OdgDocument Read(byte[] data) => OdgReader.Read(data, null, EgamiContext.Default, new OdgReport());

    private static OdgShape Shape(string shapes, string automatic = "", string styles = "") =>
        (OdgShape)Read(OdgFiles.FlatPage(shapes, automatic, styles)).Pages[0].Items[0];

    private static bool Dark(Rgba8 pixel) => pixel.R < 96 && pixel.G < 96 && pixel.B < 96;

    private static List<(int X, int Y)> DarkPixels(Raster<Rgba8> raster)
    {
        List<(int X, int Y)> found = [];
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                if (Dark(raster.GetPixel(x, y)))
                {
                    found.Add((x, y));
                }
            }
        }

        return found;
    }

    private static string Frame(byte[] picture) =>
        "<draw:frame draw:style-name=\"gr1\" svg:x=\"0mm\" svg:y=\"0mm\" svg:width=\"40mm\" svg:height=\"20mm\">"
        + $"<draw:image><office:binary-data>{Convert.ToBase64String(picture)}</office:binary-data></draw:image></draw:frame>";

    private static byte[] Svg(string content) => Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\" viewBox=\"0 0 100 100\">{content}</svg>");

    private static byte[] RedPng()
    {
        using Raster<Rgba8> red = Raster.Create<Rgba8>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            red.Row(y).Fill(new Rgba8(255, 0, 0, 255));
        }

        using MemoryStream png = new();
        red.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    [Fact]
    public void APackageWhoseHeadersClaimMoreThanTheLimitTogetherIsRefused()
    {
        Dictionary<string, byte[]> files = new() { ["a.bin"] = new byte[10], ["b.bin"] = new byte[10] };
        byte[] package = OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"/>", files: files);

        // Each central directory header's uncompressed size (its bytes 24 to 27) is set to 600,000.
        for (int i = 0; i + 46 <= package.Length; i++)
        {
            if (package.AsSpan(i, 4).SequenceEqual("PK\u0001\u0002"u8))
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(i + 24), 600_000);
            }
        }

        EgamiContext context = EgamiContext.Default with { Limits = EgamiContext.Default.Limits with { MaxTotalBytes = 1_000_000 } };

        Assert.Throws<LimitExceededException>(() => VectorDrawing.Load(package, new VectorLoadOptions { Context = context }));
    }

    [Theory]
    [InlineData("svg:x=\"20mm\" svg:y=\"5mm\" svg:width=\"0mm\" svg:height=\"30mm\" svg:viewBox=\"0 0 0 3000\" svg:d=\"M0 0 L0 3000\"", 20, 45)]
    [InlineData("svg:x=\"5mm\" svg:y=\"20mm\" svg:width=\"30mm\" svg:height=\"0mm\" svg:viewBox=\"0 0 3000 0\" svg:d=\"M0 0 L3000 0\"", 60, 20)]
    public void AStraightLineWithAFlatViewBoxKeepsItsLength(string path, int pastX, int pastY)
    {
        using Raster<Rgba8> raster = Draw(
            $"<draw:path draw:style-name=\"gr1\" {path}/>",
            Graphic("gr1", "draw:fill=\"none\" draw:stroke=\"solid\" svg:stroke-color=\"#000000\" svg:stroke-width=\"2mm\""));

        Assert.True(Dark(raster.GetPixel(20, 20)));
        Assert.False(Dark(raster.GetPixel(pastX, pastY)));
    }

    [Fact]
    public void AnSvgPicturesOwnSizeIsInPoints()
    {
        OdgShape shape = Shape(Frame(Svg("<rect width=\"100\" height=\"100\"/>")));

        Assert.Equal(75, shape.Picture!.Picture.Size.X, 0.01);
        Assert.Equal(75, shape.Picture.Picture.Size.Y, 0.01);
    }

    [Fact]
    public void AnSvgPictureFillsItsFrame()
    {
        using Raster<Rgba8> raster = Draw(Frame(Svg("<rect width=\"100\" height=\"100\"/>")));

        Assert.True(Dark(raster.GetPixel(2, 10)));
        Assert.True(Dark(raster.GetPixel(37, 10)));
        Assert.False(Dark(raster.GetPixel(45, 10)));
    }

    [Fact]
    public void AnSvgPicturesTextUsesTheFontsGiven()
    {
        string shapes = Frame(Svg("<text x=\"5\" y=\"70\" font-family=\"Noto Sans\" font-size=\"60\">MM</text>"));

        using Raster<Rgba8> none = Draw(shapes, Graphic("gr1", NoLook), s_mm with { Fonts = new FontCollection() });
        using Raster<Rgba8> noto = Draw(shapes, Graphic("gr1", NoLook), s_mm with { Fonts = Noto() });

        Assert.Empty(DarkPixels(none));
        Assert.NotEmpty(DarkPixels(noto));
    }

    [Fact]
    public void ATransparencyGradientsOpacityStopsAreRead()
    {
        const string Gradient = "<draw:opacity draw:name=\"t\" draw:style=\"linear\" draw:start=\"100%\" draw:end=\"100%\">"
            + "<loext:opacity-stop svg:offset=\"0\" svg:stop-opacity=\"1\"/><loext:opacity-stop svg:offset=\"0.5\" svg:stop-opacity=\"0\"/>"
            + "<loext:opacity-stop svg:offset=\"1\" svg:stop-opacity=\"1\"/></draw:opacity>";

        OdgShape shape = Shape(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"20mm\" svg:height=\"10mm\"/>",
            Graphic("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:opacity-name=\"t\""),
            Gradient);

        OdgGradient mask = shape.Fill!.Transparency!;
        Assert.Equal(3, mask.Stops.Length);
        Assert.Equal(0, mask.Stops[1].Color.R, 0.001);
    }

    [Fact]
    public void AMirroredCustomShapesTextAreaMirrorsWithIt()
    {
        OdgShape shape = Shape(
            "<draw:custom-shape draw:style-name=\"gr1\" svg:width=\"40mm\" svg:height=\"20mm\"><text:p>a</text:p>"
                + "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:mirror-horizontal=\"true\" draw:text-areas=\"0 0 10800 21600\" draw:enhanced-path=\"M 0 0 L 21600 0 21600 21600 0 21600 Z N\"/></draw:custom-shape>",
            Graphic("gr1", "fo:padding-left=\"0mm\" fo:padding-right=\"0mm\""));

        Assert.Equal(shape.Box.Width / 2, shape.Text!.Area.X, 0.01);
        Assert.Equal(shape.Box.Width / 2, shape.Text.Area.Width, 0.01);
    }

    [Fact]
    public void ListNumbersStartShowLevelsAndContinue()
    {
        const string List = "<text:list-style style:name=\"L\"><text:list-level-style-number text:level=\"1\" style:num-format=\"1\" text:start-value=\"3\"/>"
            + "<text:list-level-style-number text:level=\"2\" style:num-format=\"a\" text:display-levels=\"2\" style:num-suffix=\".\"/></text:list-style>";

        OdgShape shape = Shape(
            "<draw:rect svg:width=\"50mm\" svg:height=\"40mm\">"
                + "<text:list text:style-name=\"L\"><text:list-item><text:p>x</text:p><text:list><text:list-item><text:p>y</text:p></text:list-item></text:list></text:list-item></text:list>"
                + "<text:list text:style-name=\"L\" text:continue-numbering=\"true\"><text:list-item><text:p>z</text:p></text:list-item></text:list></draw:rect>",
            List);

        Assert.Equal(["3", "3.a.", "4"], shape.Text!.Paragraphs.Select(p => p.Label));
    }

    [Theory]
    [InlineData("<text:p text:style-name=\"P\">a</text:p>")]
    [InlineData("<text:p><text:span text:style-name=\"S\">a</text:span></text:p>")]
    public void APercentageFontSizeIsTakenOnce(string paragraph)
    {
        OdgShape shape = Shape(
            $"<draw:rect draw:style-name=\"gr1\" svg:width=\"50mm\" svg:height=\"40mm\">{paragraph}</draw:rect>",
            Graphic("gr1", NoLook, "<style:text-properties fo:font-size=\"20pt\"/>")
                + ParagraphStyle("P", text: "fo:font-size=\"50%\"")
                + "<style:style style:name=\"S\" style:family=\"text\"><style:text-properties fo:font-size=\"50%\"/></style:style>");

        Assert.Equal(10, shape.Text!.Paragraphs[0].Runs[0].Style.Size, 0.001);
    }

    [Fact]
    public void PageFieldsShowEachPagesNumbers()
    {
        const string Field = "<draw:frame svg:width=\"40mm\" svg:height=\"10mm\"><draw:text-box><text:p><text:page-number>&lt;number&gt;</text:page-number>/<text:page-count>9</text:page-count></text:p></draw:text-box></draw:frame>";
        const string Page = "<draw:page draw:master-page-name=\"Default\">" + Field + "</draw:page>";

        OdgDocument document = Read(OdgFiles.Flat(Page + Page, masters: Field));

        static string Said(IReadOnlyList<OdgItem> items) => string.Concat(((OdgShape)items[0]).Text!.Paragraphs[0].Runs.Select(r => r.Text));
        Assert.Equal("1/2", Said(document.Pages[0].MasterItems));
        Assert.Equal("2/2", Said(document.Pages[1].MasterItems));
        Assert.Equal("1/2", Said(document.Pages[0].Items));
        Assert.Equal("2/2", Said(document.Pages[1].Items));
    }

    [Fact]
    public void APageNumberWithoutAFormatTakesItsPageLayouts()
    {
        const string Field = "<draw:frame svg:width=\"40mm\" svg:height=\"10mm\"><draw:text-box><text:p><text:page-number>9</text:page-number>/<text:page-number style:num-format=\"1\">9</text:page-number></text:p></draw:text-box></draw:frame>";
        const string Page = "<draw:page draw:master-page-name=\"Default\">" + Field + "</draw:page>";
        string file = System.Text.Encoding.UTF8.GetString(OdgFiles.Flat(Page + Page));

        OdgDocument document = Read(System.Text.Encoding.UTF8.GetBytes(file.Replace("fo:page-width=", "style:num-format=\"i\" fo:page-width=", StringComparison.Ordinal)));

        static string Said(IReadOnlyList<OdgItem> items) => string.Concat(((OdgShape)items[0]).Text!.Paragraphs[0].Runs.Select(r => r.Text));
        Assert.Equal("ii/2", Said(document.Pages[1].Items));
    }

    [Fact]
    public void AnEmptyNumberFormatWritesNoPageNumber()
    {
        const string Field = "<draw:frame svg:width=\"40mm\" svg:height=\"10mm\"><draw:text-box><text:p><text:page-number>9</text:page-number>/<text:page-count style:num-format=\"\">9</text:page-count></text:p></draw:text-box></draw:frame>";
        const string Page = "<draw:page draw:master-page-name=\"Default\">" + Field + "</draw:page>";
        string file = System.Text.Encoding.UTF8.GetString(OdgFiles.Flat(Page + Page));

        OdgDocument document = Read(System.Text.Encoding.UTF8.GetBytes(file.Replace("fo:page-width=", "style:num-format=\"\" fo:page-width=", StringComparison.Ordinal)));

        static string Said(IReadOnlyList<OdgItem> items) => string.Concat(((OdgShape)items[0]).Text!.Paragraphs[0].Runs.Select(r => r.Text));
        Assert.Equal("/", Said(document.Pages[1].Items));
    }

    [Fact]
    public void TheNearerStylesFontWins()
    {
        OdgShape shape = Shape(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"50mm\" svg:height=\"40mm\"><text:p text:style-name=\"P\">a</text:p></draw:rect>",
            Graphic("gr1", NoLook, "<style:text-properties style:font-name=\"Far\"/>") + ParagraphStyle("P", text: "fo:font-family=\"Near\""));

        Assert.Equal("Near", shape.Text!.Paragraphs[0].Runs[0].Style.Family);
    }

    [Fact]
    public void APageCanHideItsMastersBackground()
    {
        const string Styles = "<style:style style:name=\"mdp\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\"/></style:style>"
            + "<style:style style:name=\"dp\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:background-visible=\"false\"/></style:style>";
        string xml = Encoding.UTF8.GetString(OdgFiles.Flat(
                "<draw:page draw:master-page-name=\"Default\"/><draw:page draw:master-page-name=\"Default\" draw:style-name=\"dp\"/>",
                automatic: Styles))
            .Replace("style:page-layout-name=\"PM1\"", "style:page-layout-name=\"PM1\" draw:style-name=\"mdp\"", StringComparison.Ordinal);

        OdgDocument document = Read(Encoding.UTF8.GetBytes(xml));

        Assert.NotNull(document.Pages[0].Background);
        Assert.Null(document.Pages[1].Background);
    }

    [Fact]
    public void AShapesTextStyleSetsItsTextsStyle()
    {
        OdgShape shape = Shape(
            "<draw:rect draw:text-style-name=\"P\" svg:width=\"50mm\" svg:height=\"40mm\"><text:p>a</text:p></draw:rect>",
            ParagraphStyle("P", "fo:text-align=\"end\"", "fo:font-size=\"30pt\""));

        OdgParagraph paragraph = shape.Text!.Paragraphs[0];
        Assert.Equal(30, paragraph.Runs[0].Style.Size, 0.001);
        Assert.Equal(Egami.Fonts.Layout.TextAlign.End, paragraph.Align);
    }

    [Fact]
    public void ACharacterOutlinesDashesAreAsLongAsGiven()
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(""));
        VectorRenderOptions options = s_mm with { Fonts = Noto() };

        int Painted(DashPattern? dash)
        {
            OdgRunStyle style = new("Noto Sans", 72, 400, false, new RgbaF32(0, 0, 0, 0), default, default, 0, 0, null, false)
            {
                Outline = new OdgStroke(new RgbaF32(0, 0, 0, 1), 4, LineCap.Butt, LineJoin.Miter, dash, null, null),
            };
            OdgText text = new() { Area = new RectF(5, 5, 100, 100) };
            OdgParagraph paragraph = new() { Style = style };
            paragraph.Runs.Add(new OdgRun("O", style));
            text.Paragraphs.Add(paragraph);
            OdgShape shape = new() { Box = new RectF(0, 0, 100, 100), Text = text };

            using Raster<Rgba8> raster = Raster.Create<Rgba8>(200, 200);
            using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
            canvas.Clear(new Rgba8(255, 255, 255, 255));
            OdgPainter.PaintItems(canvas, [shape], new OdgRenderContext(options, drawing, new OdgReport()), 0);
            return DarkPixels(raster).Count;
        }

        // A dash longer than any contour draws the whole outline.
        Assert.Equal(Painted(null), Painted(new DashPattern([1000, 1000])));
    }

    [Fact]
    public void MinimumLineHeightAddsRoomAboveAndLineSpacingBelow()
    {
        static (int Top, int Bottom) Lines(string paragraph)
        {
            using Raster<Rgba8> raster = Draw(
                "<draw:rect draw:style-name=\"gr1\" svg:width=\"100mm\" svg:height=\"50mm\"><text:p text:style-name=\"P\">M<text:line-break/>M</text:p></draw:rect>",
                Graphic("gr1", NoLook) + ParagraphStyle("P", paragraph, "fo:font-family=\"Noto Sans\" fo:font-size=\"20pt\""),
                s_mm with { Fonts = Noto() });
            List<(int X, int Y)> dark = DarkPixels(raster);
            return (dark.Min(p => p.Y), dark.Max(p => p.Y));
        }

        (int top, int bottom) = Lines("");
        (int atLeastTop, int atLeastBottom) = Lines("style:line-height-at-least=\"15mm\"");
        (int spacedTop, int spacedBottom) = Lines("style:line-spacing=\"5mm\"");

        // 20 pt Noto Sans sets lines 9.6 mm high.
        Assert.InRange(atLeastTop - top, 4, 7);
        Assert.InRange(atLeastBottom - bottom, 9, 12);
        Assert.InRange(spacedTop - top, -1, 1);
        Assert.InRange(spacedBottom - bottom, 4, 6);
    }

    [Fact]
    public void ATranslucentShadowIsOneSilhouette()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:rect draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"30mm\" svg:height=\"30mm\"/>",
            Graphic("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ffffff\" draw:stroke=\"solid\" svg:stroke-color=\"#ffffff\" svg:stroke-width=\"6mm\" "
                + "draw:shadow=\"visible\" draw:shadow-offset-x=\"50mm\" draw:shadow-offset-y=\"0mm\" draw:shadow-color=\"#000000\" draw:shadow-opacity=\"50%\""));

        // Under the stroke where it overlaps the fill, under the fill alone, and under the stroke alone.
        Assert.Equal(raster.GetPixel(75, 25), raster.GetPixel(61, 25));
        Assert.Equal(raster.GetPixel(75, 25), raster.GetPixel(58, 25));
    }

    [Fact]
    public void ATranslucentGlowIsOneShape()
    {
        using Raster<Rgba8> raster = Draw(
            "<draw:custom-shape draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"5mm\" svg:width=\"40mm\" svg:height=\"40mm\">"
                + "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"M 0 10800 L 21600 10800 N M 10800 0 L 10800 21600 N\"/></draw:custom-shape>",
            Graphic("gr1", NoLook + " loext:glow-radius=\"3mm\" loext:glow-color=\"#000000\" loext:glow-transparency=\"50%\""));

        // Where the two lines cross, and on one of them: one shade, but for the blur's soft edges.
        Assert.InRange(raster.GetPixel(30, 25).R - raster.GetPixel(18, 25).R, -12, 12);
    }

    [Fact]
    public void ATransparencyGradientReachesAShapeOutsideItsBox()
    {
        using Raster<Rgba8> raster = VectorDrawing.Load(OdgFiles.FlatPage(
                "<draw:custom-shape draw:style-name=\"gr1\" svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"20mm\">"
                    + "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"M 0 0 L 43200 0 43200 21600 0 21600 Z N\"/></draw:custom-shape>",
                Graphic("gr1", "draw:fill=\"solid\" draw:fill-color=\"#000000\" draw:stroke=\"none\" draw:opacity-name=\"t\""),
                "<draw:opacity draw:name=\"t\" draw:style=\"linear\" draw:start=\"100%\" draw:end=\"99%\"/>"))
            .Pages[0].Rasterize<Rgba8>(s_mm);

        Assert.True(Dark(raster.GetPixel(20, 20)));
        Assert.True(Dark(raster.GetPixel(45, 20)));
    }

    [Theory]
    [InlineData("greyscale", false)]
    [InlineData("greyscale", true)]
    [InlineData("mono", false)]
    [InlineData("watermark", true)]
    public void AColorModeAppliesToEveryKindOfPicture(string mode, bool svg)
    {
        byte[] picture = svg ? Svg("<rect width=\"100\" height=\"100\" fill=\"#ff0000\"/>") : RedPng();

        using Raster<Rgba8> raster = Draw(Frame(picture), Graphic("gr1", $"draw:color-mode=\"{mode}\""));

        Rgba8 pixel = raster.GetPixel(20, 10);
        Assert.Equal((pixel.R, pixel.R), (pixel.G, pixel.B));
        Assert.True(pixel.R < 250);
    }
}
