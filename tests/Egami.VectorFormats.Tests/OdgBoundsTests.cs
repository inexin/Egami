using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Tests;

/// <summary>What a drawing may hold and ask for as a whole, and values far out of range.</summary>
public class OdgBoundsTests
{
    private const string Argon2 = "urn:org:documentfoundation:names:experimental:office:manifest:argon2id";

    private static readonly EgamiContext s_small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

    private static readonly VectorRenderOptions s_mm = new() { Dpi = 25.4f };

    private static VectorDrawing LoadSmall(byte[] data, string? password = null) =>
        VectorDrawing.Load(data, new VectorLoadOptions { Context = s_small, Password = password });

    private static OdgDocument Read(byte[] data, EgamiContext? context = null) => OdgReader.Read(data, null, context ?? EgamiContext.Default, new OdgReport());

    private static string Graphic(string name, string properties) =>
        $"<style:style style:name=\"{name}\" style:family=\"graphic\"><style:graphic-properties {properties}/></style:style>";

    private static void Draws(string shapes, string automatic = "", string styles = "")
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(shapes, automatic, styles));
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>();
    }

    private static string Manifest(IEnumerable<string> names, string algorithm, string derivation) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" "
        + "xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\">"
        + string.Concat(names.Select(n => $"<manifest:file-entry manifest:full-path=\"{n}\"><manifest:encryption-data>"
            + $"<manifest:algorithm manifest:algorithm-name=\"{algorithm}\" manifest:initialisation-vector=\"AAAAAAAAAAA=\"/>"
            + $"<manifest:key-derivation manifest:key-derivation-name=\"{derivation}\" manifest:salt=\"AAAAAAAAAAAAAAAAAAAAAA==\"/>"
            + "</manifest:encryption-data></manifest:file-entry>"))
        + "</manifest:manifest>";

    [Fact]
    public void TheArgon2idWorkOfAllFilesTogetherIsLimited()
    {
        string[] names = [.. Enumerable.Range(0, 9).Select(i => "f" + i)];
        Dictionary<string, byte[]> files = names.ToDictionary(n => n, _ => new byte[64]);
        string manifest = Manifest(names, "Blowfish CFB", Argon2 + "\" loext:argon2-iterations=\"4\" loext:argon2-memory=\"262144\" loext:argon2-lanes=\"1");
        byte[] data = OdgFiles.Zip(Odf.OdfNames.GraphicsMediaType, files, manifest);

        // The limit is checked before the password, so no key is ever derived.
        Assert.Throws<LimitExceededException>(() => VectorDrawing.Load(data));
    }

    [Fact]
    public void AnArgon2idKeyShorterThanTheHashGivesIsCorrupt()
    {
        string manifest = Manifest(["f"], "Blowfish CFB", Argon2 + "\" manifest:key-size=\"1\" loext:argon2-iterations=\"1\" loext:argon2-memory=\"8\" loext:argon2-lanes=\"1");
        byte[] data = OdgFiles.Zip(Odf.OdfNames.GraphicsMediaType, new Dictionary<string, byte[]> { ["f"] = new byte[64] }, manifest);

        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(data, new VectorLoadOptions { Password = "x" }));
    }

    [Fact]
    public void DecryptedFilesAreLimitedTogether()
    {
        Dictionary<string, byte[]> files = OdgFiles.Unzip(OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"/>"));
        for (int i = 0; i < 4; i++)
        {
            files["Pictures/zeros" + i] = new byte[400_000];
        }

        byte[] data = OdgFiles.Encrypt(files, "secret", OdgCipher.AesCbc);

        Assert.Throws<LimitExceededException>(() => LoadSmall(data, "secret"));
        Assert.Single(VectorDrawing.Load(data, new VectorLoadOptions { Password = "secret" }).Pages);
    }

    [Theory]
    [InlineData(150_000, 0)]
    [InlineData(1, 5000)]
    public void TheNodesAndAttributesOfTheXmlAreLimited(int elements, int attributes)
    {
        StringBuilder shapes = new();
        for (int i = 0; i < elements; i++)
        {
            shapes.Append("<a");
            for (int a = 0; a < attributes; a++)
            {
                shapes.Append(CultureInfo.InvariantCulture, $" draw:a{a}=\"\"");
            }

            shapes.Append("/>");
        }

        Assert.Throws<LimitExceededException>(() => LoadSmall(OdgFiles.FlatPage(shapes.ToString())));
    }

    [Theory]
    [InlineData("<draw:polygon svg:width=\"1cm\" svg:height=\"1cm\" svg:viewBox=\"0 0 10 10\" draw:points=\"0,0 1e39,0 0,10\"/>")]
    [InlineData("<draw:polygon svg:width=\"1cm\" svg:height=\"1cm\" svg:viewBox=\"0 0 1e-30 1\" draw:points=\"0,0 1e10,0 0,10\"/>")]
    [InlineData("<draw:path svg:width=\"1cm\" svg:height=\"1cm\" svg:viewBox=\"0 0 1e-30 1\" svg:d=\"M 0 0 L 1e10 0 0 1 Z\"/>")]
    [InlineData("<draw:custom-shape svg:width=\"1cm\" svg:height=\"1cm\"><draw:enhanced-geometry draw:enhanced-path=\"M 0 0 L 1e45 0 0 10 Z N\"/></draw:custom-shape>")]
    [InlineData("<draw:connector svg:x1=\"0cm\" svg:y1=\"0cm\" svg:x2=\"1cm\" svg:y2=\"1cm\" svg:d=\"M 0 0 L 1e45 1e45\"/>")]
    public void OutlinePointsOutOfRangeDoNotStopTheDrawing(string shape) => Draws(shape);

    [Fact]
    public void AMarkerOutOfRangeIsLeftOut() => Draws(
        "<draw:line draw:style-name=\"gr1\" svg:x1=\"0cm\" svg:y1=\"0cm\" svg:x2=\"1cm\" svg:y2=\"1cm\"/>",
        Graphic("gr1", "draw:marker-start=\"m\""),
        "<draw:marker draw:name=\"m\" svg:viewBox=\"0 0 1e-30 1\" svg:d=\"M 0 0 L 1e10 0 0 1 Z\"/>");

    [Theory]
    [InlineData("<draw:line svg:x1=\"1e39pt\" svg:y1=\"0pt\" svg:x2=\"1cm\" svg:y2=\"1cm\"/>")]
    [InlineData("<draw:connector svg:x1=\"1e39pt\" svg:y1=\"0pt\" svg:x2=\"1cm\" svg:y2=\"1cm\"/>")]
    [InlineData("<draw:circle svg:cx=\"1cm\" svg:cy=\"1cm\" svg:r=\"1e39pt\"/>")]
    [InlineData("<draw:circle draw:kind=\"arc\" draw:start-angle=\"1e39\" svg:width=\"1cm\" svg:height=\"1cm\"/>")]
    [InlineData("<draw:caption svg:width=\"1cm\" svg:height=\"1cm\" draw:caption-point-x=\"1e39pt\" draw:caption-point-y=\"1cm\"/>")]
    [InlineData("<draw:line svg:x1=\"3e38pt\" svg:y1=\"0pt\" svg:x2=\"3e38pt\" svg:y2=\"1cm\"/>")]
    [InlineData("<draw:rect svg:x=\"3e38pt\" svg:y=\"0\" svg:width=\"1cm\" svg:height=\"1cm\"/>")]
    [InlineData("<draw:rect svg:width=\"1cm\" svg:height=\"1cm\" draw:transform=\"scale(3e38)\"/>")]
    public void ValuesOutOfRangeDoNotStopTheDrawing(string shape) => Draws(shape);

    [Fact]
    public void AGradientAngleOfAnySizeDraws() => Draws(
        "<draw:rect draw:style-name=\"gr1\" svg:width=\"10mm\" svg:height=\"10mm\"/>",
        Graphic("gr1", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\""),
        "<draw:gradient draw:name=\"g\" draw:style=\"ellipsoid\" draw:angle=\"1e39deg\"/>");

    [Fact]
    public void ARadialGradientOnAVeryWideShapeDraws() => Draws(
        "<draw:rect draw:style-name=\"gr1\" svg:width=\"1e25pt\" svg:height=\"1cm\"/>",
        Graphic("gr1", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\""),
        "<draw:gradient draw:name=\"g\" draw:style=\"radial\"/>");

    private static byte[] Png(int size)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(size, size);
        using MemoryStream stream = new();
        raster.Save(stream, PngFormat.Info);
        return stream.ToArray();
    }

    private static string Frame(string href) =>
        $"<draw:page draw:master-page-name=\"Default\"><draw:frame svg:width=\"10mm\" svg:height=\"10mm\"><draw:image xlink:href=\"{href}\"/></draw:frame></draw:page>";

    [Fact]
    public void ThePicturesOfADrawingAreLimitedTogether()
    {
        byte[] png = Png(256);
        string pages = string.Concat(Enumerable.Range(0, 6).Select(i => Frame($"Pictures/{i}.png")));
        Dictionary<string, byte[]> files = Enumerable.Range(0, 6).ToDictionary(i => $"Pictures/{i}.png", _ => png);

        OdgDocument document = Read(OdgFiles.Package(pages, files: files), s_small);

        int pictures = document.Pages.Count(p => p.Items.OfType<OdgShape>().Any(s => s.Picture is not null));
        Assert.InRange(pictures, 1, 4);
    }

    [Fact]
    public void OnePictureNamedTwoWaysIsDecodedOnce()
    {
        byte[] data = OdgFiles.Package(Frame("Pictures/a.png") + Frame("./Pictures/a.png"), files: new Dictionary<string, byte[]> { ["Pictures/a.png"] = Png(4) });
        OdgDocument document = Read(data);

        OdgShape[] shapes = [.. document.Pages.SelectMany(p => p.Items).Cast<OdgShape>()];
        Assert.Same(shapes[0].Picture!.Picture, shapes[1].Picture!.Picture);
    }

    [Fact]
    public void AnInlineFillImageIsDecodedOnce()
    {
        byte[] data = OdgFiles.FlatPage(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"1cm\" svg:height=\"1cm\"/><draw:rect draw:style-name=\"gr2\" svg:width=\"1cm\" svg:height=\"1cm\"/>",
            Graphic("gr1", "draw:fill=\"bitmap\" draw:fill-image-name=\"i\"") + Graphic("gr2", "draw:fill=\"bitmap\" draw:fill-image-name=\"i\""),
            $"<draw:fill-image draw:name=\"i\"><office:binary-data>{Convert.ToBase64String(Png(4))}</office:binary-data></draw:fill-image>");

        OdgShape[] shapes = [.. Read(data).Pages[0].Items.Cast<OdgShape>()];

        Assert.Same(((OdgBitmapFill)shapes[0].Fill!.Fill).Picture, ((OdgBitmapFill)shapes[1].Fill!.Fill).Picture);
    }

    [Fact]
    public void ThePointsOfAllShapesAreLimited()
    {
        string shapes = string.Concat(Enumerable.Repeat("<draw:regular-polygon draw:corners=\"1000\" draw:concave=\"true\" svg:width=\"1cm\" svg:height=\"1cm\"/>", 60));

        Assert.Throws<LimitExceededException>(() => LoadSmall(OdgFiles.FlatPage(shapes)));
    }

    [Fact]
    public void ShapesShareTheirDashPattern()
    {
        byte[] data = OdgFiles.FlatPage(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"1cm\" svg:height=\"1cm\"/><draw:rect draw:style-name=\"gr2\" svg:width=\"1cm\" svg:height=\"1cm\"/>",
            Graphic("gr1", "draw:stroke=\"dash\" draw:stroke-dash=\"d\"") + Graphic("gr2", "draw:stroke=\"dash\" draw:stroke-dash=\"d\""),
            "<draw:stroke-dash draw:name=\"d\" draw:dots1=\"1000\" draw:dots2=\"1000\"/>");

        OdgShape[] shapes = [.. Read(data).Pages[0].Items.Cast<OdgShape>()];

        Assert.Same(shapes[0].Stroke!.Dash, shapes[1].Stroke!.Dash);
    }

    [Fact]
    public void TheTextOfADrawingIsLimited()
    {
        string spaces = string.Concat(Enumerable.Repeat("<text:s text:c=\"1000\"/>", 1100));

        Assert.Throws<LimitExceededException>(() => LoadSmall(OdgFiles.FlatPage($"<draw:rect svg:width=\"1cm\" svg:height=\"1cm\"><text:p>a{spaces}</text:p></draw:rect>")));
    }

    private static string MasterField(int shapes, string field) =>
        string.Concat(Enumerable.Repeat("<draw:rect svg:width=\"1cm\" svg:height=\"1cm\"/>", shapes))
        + $"<draw:g><draw:rect svg:width=\"1cm\" svg:height=\"1cm\"><text:p>{field}</text:p></draw:rect></draw:g>";

    private static string PagesOfTheMaster(int pages) =>
        string.Concat(Enumerable.Repeat("<draw:page draw:master-page-name=\"Default\"/>", pages));

    [Fact]
    public void PagesShareTheirMasterPagesItemsWhereItHasAField()
    {
        static long Allocated(string field)
        {
            byte[] data = OdgFiles.Flat(PagesOfTheMaster(2000), masters: MasterField(5000, field));
            long before = GC.GetAllocatedBytesForCurrentThread();
            VectorDrawing.Load(data);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        long more = Allocated("<text:page-number>1</text:page-number>") - Allocated("1");

        // A copy of the list for each page would be 80 MB.
        Assert.True(more < 10_000_000, $"A field took {more:N0} bytes more.");
    }

    [Fact]
    public void AMasterPagesFieldInAGroupShowsEachPagesNumber()
    {
        OdgDocument document = Read(OdgFiles.Flat(PagesOfTheMaster(3), masters: MasterField(1, "<text:page-number>9</text:page-number>")));

        static string Said(OdgPage page) =>
            ((OdgShape)((OdgGroup)page.MasterItems[1]).Items[0]).Text!.Paragraphs[0].Runs[0].Text;
        Assert.Equal(["1", "2", "3"], document.Pages.Select(Said));
        Assert.Same(document.Pages[0].MasterItems[0], document.Pages[2].MasterItems[0]);
    }

    [Fact]
    public void TheTextAMasterPagesFieldShowsCountsForEveryPage()
    {
        string field = $"<text:page-number>1</text:page-number>{new string('a', 2000)}";
        byte[] data = OdgFiles.Flat(PagesOfTheMaster(600), masters: MasterField(0, field));

        Assert.Throws<LimitExceededException>(() => LoadSmall(data));
    }

    [Fact]
    public void ThePropertiesOfAllStylesAreLimited()
    {
        string attributes = string.Concat(Enumerable.Range(0, 3000).Select(i => $" draw:a{i}=\"\""));
        string automatic = string.Concat(Enumerable.Range(0, 60).Select(i => $"<style:style style:name=\"s{i}\" style:family=\"graphic\"/>"));
        string shapes = string.Concat(Enumerable.Range(0, 60).Select(i => $"<draw:rect draw:style-name=\"s{i}\" svg:width=\"1cm\" svg:height=\"1cm\"/>"));
        byte[] data = OdgFiles.FlatPage(shapes, automatic, $"<style:default-style style:family=\"graphic\"><style:graphic-properties{attributes}/></style:default-style>");

        Assert.Throws<LimitExceededException>(() => LoadSmall(data));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyShapesOfOneLargeStyleLoadInTime()
    {
        string children = string.Concat(Enumerable.Repeat("<draw:a/>", 100_000));
        string shapes = string.Concat(Enumerable.Repeat("<draw:rect draw:style-name=\"g\"><text:p>x</text:p></draw:rect>", 20_000));
        byte[] data = OdgFiles.FlatPage(shapes, $"<style:style style:name=\"g\" style:family=\"graphic\">{children}</style:style>");

        Stopwatch watch = Stopwatch.StartNew();
        VectorDrawing.Load(data);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Loading took {watch.Elapsed}.");
    }

    [Theory]
    [InlineData("<text:p>a&#xFFFC;b</text:p>")]
    [InlineData("<text:list text:style-name=\"L\"><text:list-item><text:p>a</text:p></text:list-item></text:list>")]
    public void AnObjectReplacementCharacterInTextDraws(string text) => Draws(
        $"<draw:rect svg:width=\"5cm\" svg:height=\"2cm\">{text}</draw:rect>",
        "<text:list-style style:name=\"L\"><text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"&#xFFFC;\"/></text:list-style>");

    [Theory]
    [InlineData("fo:line-height=\"1e38pt\"", "")]
    [InlineData("fo:line-height=\"1e42%\"", "")]
    [InlineData("fo:text-indent=\"3e37pt\"", "")]
    [InlineData("fo:margin-left=\"1e40pt\"", "draw:auto-grow-width=\"true\"")]
    public void ParagraphLengthsOutOfRangeDraw(string paragraph, string graphic) => Draws(
        "<draw:rect draw:style-name=\"gr1\" svg:width=\"5cm\" svg:height=\"2cm\"><text:p text:style-name=\"P\">text</text:p></draw:rect>",
        Graphic("gr1", graphic) + $"<style:style style:name=\"P\" style:family=\"paragraph\"><style:paragraph-properties {paragraph}/></style:style>");

    [Fact]
    public void LetterSpacingStaysNearTheFontsSize()
    {
        byte[] data = OdgFiles.FlatPage(
            "<draw:rect svg:width=\"5cm\" svg:height=\"2cm\"><text:p><text:span text:style-name=\"T\">ab</text:span></text:p></draw:rect>",
            "<style:style style:name=\"T\" style:family=\"text\"><style:text-properties fo:letter-spacing=\"1e20pt\" style:text-underline-style=\"dotted\"/></style:style>");

        // Read first: the spacing must be in range before anything is drawn.
        OdgShape shape = (OdgShape)Read(data).Pages[0].Items[0];
        OdgRunStyle style = shape.Text!.Paragraphs[0].Runs[0].Style;
        Assert.InRange(style.LetterSpacing, 0, 10 * style.Size);

        using Raster<Rgba8> raster = VectorDrawing.Load(data).Pages[0].Rasterize<Rgba8>();
    }

    [Fact]
    public void WithoutAnyFontTheShapesAreStillDrawn()
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(
            "<draw:rect draw:style-name=\"gr1\" svg:width=\"20mm\" svg:height=\"20mm\"><text:list><text:list-item><text:p>word</text:p></text:list-item></text:list></draw:rect>",
            Graphic("gr1", "draw:fill=\"solid\" draw:fill-color=\"#ff0000\"")));

        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(s_mm with { Fonts = new FontCollection() });

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(10, 10));
    }
}
