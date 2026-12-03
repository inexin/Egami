using System.Text;

using Egami.Formats;
using Egami.Pixels;
using Egami.VectorFormats.Odf;

namespace Egami.VectorFormats.Tests;

/// <summary>Reading drawings: kinds, pages, sizes, layers, thumbnails, warnings and broken files.</summary>
public class OdgReadTests
{
    private const string Rect = "<draw:rect svg:x=\"10mm\" svg:y=\"10mm\" svg:width=\"20mm\" svg:height=\"10mm\"/>";

    [Fact]
    public void AFlatFileReadsItsPagesAndSize()
    {
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.Flat(
            $"<draw:page draw:name=\"One\" draw:master-page-name=\"Default\">{Rect}</draw:page><draw:page draw:name=\"Two\" draw:master-page-name=\"Default\"/>"));

        Assert.Equal(VectorDrawingKind.Fodg, drawing.Kind);
        Assert.Equal(2, drawing.Pages.Count);
        Assert.Equal("One", drawing.Pages[0].Name);
        Assert.Equal("Two", drawing.Pages[1].Name);
        Assert.Equal(100 * 72 / 25.4, drawing.Pages[0].Size.X, 2);
        Assert.Equal(50 * 72 / 25.4, drawing.Pages[0].Size.Y, 2);
        Assert.Null(drawing.Thumbnail);
    }

    [Fact]
    public void APackageAndATemplateRead()
    {
        string page = $"<draw:page draw:master-page-name=\"Default\">{Rect}</draw:page>";
        Assert.Equal(VectorDrawingKind.Odg, VectorDrawing.Load(OdgFiles.Package(page)).Kind);
        Assert.Equal(VectorDrawingKind.Otg, VectorDrawing.Load(OdgFiles.Package(page, mediaType: OdfNames.GraphicsTemplateMediaType)).Kind);
    }

    [Fact]
    public void ThePackagesThumbnailIsRead()
    {
        using Raster<Rgba8> small = Raster.Create<Rgba8>(4, 3);
        using MemoryStream png = new();
        small.Save(png, Egami.Formats.Png.PngFormat.Info);
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.Package(
            "<draw:page draw:master-page-name=\"Default\"/>",
            files: new Dictionary<string, byte[]> { ["Thumbnails/thumbnail.png"] = png.ToArray() }));

        Assert.NotNull(drawing.Thumbnail);
        Assert.Equal(4, drawing.Thumbnail!.Width);
    }

    [Fact]
    public void LayersAreReadWithTheirVisibility()
    {
        string layers = "<draw:layer-set><draw:layer draw:name=\"layout\"/><draw:layer draw:name=\"Hidden\" draw:display=\"none\"/><draw:layer draw:name=\"Print\" draw:display=\"printer\" draw:protected=\"true\"/></draw:layer-set>";
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"/>", layers: layers));

        Assert.Equal(
            [new VectorLayer("layout", true, true, false), new VectorLayer("Hidden", false, false, false), new VectorLayer("Print", false, true, true)],
            drawing.Layers);
        Assert.Same(drawing.Layers, drawing.Pages[0].Layers);
    }

    [Fact]
    public void ShapesThatAreNotDrawnWarn()
    {
        string shapes = "<dr3d:scene svg:x=\"0\" svg:y=\"0\" svg:width=\"1cm\" svg:height=\"1cm\"/><draw:control svg:x=\"0\" svg:y=\"0\" svg:width=\"1cm\" svg:height=\"1cm\"/>";
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(shapes));

        Assert.Contains(drawing.Warnings, w => w.Id == "Odg.Scene3dSkipped");
        Assert.Contains(drawing.Warnings, w => w.Id == "Odg.ControlSkipped" || w.Id == "Odg.ShapeSkipped");
        Assert.All(drawing.Warnings, w => Assert.Equal("Odg", w.Source));
    }

    [Fact]
    public void ExternalAndMissingPicturesWarn()
    {
        string shapes = "<draw:frame svg:width=\"1cm\" svg:height=\"1cm\"><draw:image xlink:href=\"http://example.com/a.png\"/></draw:frame>"
            + "<draw:frame svg:width=\"1cm\" svg:height=\"1cm\"><draw:image xlink:href=\"Pictures/none.png\"/></draw:frame>";
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(shapes));

        Assert.Contains(drawing.Warnings, w => w.Id == "Odg.ExternalPicture");
        Assert.Contains(drawing.Warnings, w => w.Id == "Odg.PictureMissing");
    }

    [Fact]
    public void WarningsReachTheContextsDiagnostics()
    {
        List<EgamiDiagnostic> seen = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = seen.Add };
        _ = VectorDrawing.Load(OdgFiles.FlatPage("<dr3d:scene svg:width=\"1cm\" svg:height=\"1cm\"/>"), new VectorLoadOptions { Context = context });

        Assert.Contains(seen, w => w.Id == "Odg.Scene3dSkipped");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a drawing")]
    [InlineData("<?xml version=\"1.0\"?><office:document xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\"/>")]
    [InlineData("<?xml version=\"1.0\"?><office:document")]
    public void DataThatIsNoDrawingThrowsCorruptData(string text) =>
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void AZipThatIsNoDrawingThrowsCorruptData()
    {
        byte[] zip = OdgFiles.Zip("application/vnd.oasis.opendocument.text", new Dictionary<string, byte[]> { ["content.xml"] = Encoding.UTF8.GetBytes("<x/>") });
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(zip));
    }

    [Fact]
    public void ATruncatedPackageThrowsCorruptData()
    {
        byte[] package = OdgFiles.Package($"<draw:page draw:master-page-name=\"Default\">{Rect}</draw:page>");
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(package.AsMemory(0, package.Length / 2)));
    }

    [Fact]
    public void ADrawingWithoutPagesThrowsCorruptData() =>
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(OdgFiles.Flat("")));

    [Fact]
    public void ADocumentTypeDefinitionIsRefused() =>
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"aaaa\">]><office:document xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" office:mimetype=\"application/vnd.oasis.opendocument.graphics\">&a;</office:document>")));

    [Fact]
    public void DeeplyNestedGroupsWarnAndStop()
    {
        string groups = string.Concat(Enumerable.Repeat("<draw:g>", 200)) + Rect + string.Concat(Enumerable.Repeat("</draw:g>", 200));
        VectorDrawing drawing = VectorDrawing.Load(OdgFiles.FlatPage(groups));

        Assert.Contains(drawing.Warnings, w => w.Id == "Odg.TooDeep");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>();
    }

    [Fact]
    public void TooManyPagesBreakTheFramesLimit()
    {
        string pages = string.Concat(Enumerable.Repeat("<draw:page draw:master-page-name=\"Default\"/>", 5));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 3 } };
        Assert.Throws<LimitExceededException>(() => VectorDrawing.Load(OdgFiles.Flat(pages), new VectorLoadOptions { Context = context }));
    }

    [Fact]
    public void ALoadFromAStreamAndAFileMatchesTheBytes()
    {
        byte[] data = OdgFiles.FlatPage(Rect);
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-odg-{Guid.NewGuid():N}.fodg");
        File.WriteAllBytes(path, data);
        try
        {
            Assert.Single(VectorDrawing.Load(path).Pages);
            Assert.Single(VectorDrawing.Load(new MemoryStream(data)).Pages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AStreamPastTheByteLimitIsRefused()
    {
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100 } };
        Assert.Throws<LimitExceededException>(() => VectorDrawing.Load(new MemoryStream(OdgFiles.FlatPage(Rect)), new VectorLoadOptions { Context = context }));
    }

    [Fact]
    public void TheFormatDetectsDrawingsOnly()
    {
        FormatInfo format = VectorFormat.Odg;
        Assert.True(format.Matches(OdgFiles.FlatPage(Rect).AsSpan(0, Math.Min(4096, OdgFiles.FlatPage(Rect).Length))));
        Assert.True(format.Matches(OdgFiles.Package("<draw:page/>").AsSpan(0, 200)));
        Assert.False(format.Matches(OdgFiles.Zip("application/vnd.oasis.opendocument.text", new Dictionary<string, byte[]>()).AsSpan(0, 100)));
        Assert.False(format.Matches("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8));
    }
}
