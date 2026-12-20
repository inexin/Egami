using System.IO.Compression;
using System.Text.Json;

using Egami.Analysis;
using Egami.Cli.Host;
using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>Stage C: compare, stats, frames, metadata, color, text, overlay and montage.</summary>
public sealed class MoreCommandTests : IDisposable
{
    private const string Duck = "jpeg/duck-420.jpg";
    private const string Png = "pngsuite/basn6a08.png";
    private const string Animation = "gif/loop-3.gif";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void OcrWritesTextHocrAndAltoFromTheEngineCommand()
    {
        using (Raster<Rgb8> page = Raster.Create<Rgb8>(400, 200, new Rgb8(255, 255, 255)))
        {
            page.Save(_tool.PathOf("page.png"));
        }

        // A stand-in OCR program: it copies a fixed hOCR file to where the engine reads it.
        File.WriteAllText(_tool.PathOf("fixed.hocr"), """
            <html><body><div class="ocr_page" title="bbox 0 0 400 200">
            <span class="ocr_line" title="bbox 20 20 300 60"><span class="ocrx_word" title="bbox 20 20 120 60; x_wconf 96">Hello</span> <span class="ocrx_word" title="bbox 140 20 300 60; x_wconf 90">scanner</span></span>
            </div></body></html>
            """);
        string hocr = _tool.PathOf("fixed.hocr");
        string engine = OperatingSystem.IsWindows() ? $"cmd /c copy /y \"{hocr}\" {{output}}.hocr" : $"cp \"{hocr}\" {{output}}.hocr";

        ToolRun text = _tool.Run("ocr", "page.png", "--engine-command", engine);
        Assert.True(text.Code == 0, text.Error);
        Assert.Equal("Hello scanner\n", text.Text.Lines());

        Expect(0, _tool.Run("ocr", "page.png", "--engine-command", engine, "-o", "out/{name}.hocr"));
        using (FileStream read = File.OpenRead(_tool.PathOf("out/page.hocr")))
        {
            Ocr.OcrResult page = Assert.Single(Ocr.Hocr.Read(read));
            Assert.Equal("Hello scanner", page.Text);
            Assert.Equal(0.96, page.Lines[0].Words[0].Confidence!.Value, 3);
        }

        Expect(0, _tool.Run("ocr", "page.png", "--engine-command", engine, "-o", "page-alto.xml"));
        using (FileStream read = File.OpenRead(_tool.PathOf("page-alto.xml")))
        {
            Assert.Equal("Hello scanner", Assert.Single(Ocr.Alto.Read(read)).Text);
        }

        Expect(ExitCodes.Usage, _tool.Run("ocr", "page.png"));
        Expect(ExitCodes.Usage, _tool.Run("ocr", "page.png", "--engine-command", engine, "--as", "pdf"));
        Expect(ExitCodes.Failed, _tool.Run("ocr", "page.png", "--engine-command", "no-such-ocr-program-here {image} {output}"));
    }

    [Fact]
    public void OcrReadsADjVuFilesHiddenTextWithoutAnEngine()
    {
        _tool.Copy("djvu/text-bundled.djvu", "book.djvu");
        ToolRun text = _tool.Run("ocr", "book.djvu");
        Assert.True(text.Code == 0, text.Error);
        Assert.StartsWith("by pages bilevel The", text.Text);

        Expect(0, _tool.Run("ocr", "book.djvu", "-o", "book.hocr"));
        using (FileStream read = File.OpenRead(_tool.PathOf("book.hocr")))
        {
            Assert.Equal(3, Ocr.Hocr.Read(read).Count);
        }

        _tool.Copy(Png, "page.png");
        Expect(ExitCodes.Usage, _tool.Run("ocr", "book.djvu", "page.png"));
    }

    [Fact]
    public void CompareExitsWithOneOnADifference()
    {
        string duck = _tool.Copy(Duck);
        Expect(0, _tool.Run("convert", duck, "-o", "low.jpg", "--quality", "40"));
        ToolRun same = _tool.Run("compare", duck, duck);
        Assert.True(same.Code == 0, same.Error);
        Assert.Equal("0\n", same.Text.Lines());

        ToolRun differ = _tool.Run("compare", duck, "low.jpg");
        Assert.Equal(ExitCodes.Failed, differ.Code);
        using Raster a = Raster.Load(_tool.PathOf(duck));
        using Raster b = Raster.Load(_tool.PathOf("low.jpg"));
        CompareResult expected = Raster.Compare(a, b);
        Assert.Equal(expected.Overall.Rmse.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + "\n", differ.Text.Lines());

        Expect(0, _tool.Run("compare", duck, "low.jpg", "--metric", "psnr", "--threshold", "25"));
        Expect(ExitCodes.Failed, _tool.Run("compare", duck, "low.jpg", "--metric", "psnr", "--threshold", "60"));
        Expect(0, _tool.Run("compare", duck, "low.jpg", "--metric", "ssim", "--threshold", "0.8"));

        Expect(ExitCodes.Failed, _tool.Run("compare", duck, "low.jpg", "--diff", "diff.png"));
        Assert.Equal((320, 240), Size(Raster.Probe(_tool.PathOf("diff.png"))));

        ToolRun json = _tool.Run("compare", duck, "low.jpg", "--json");
        using JsonDocument document = JsonDocument.Parse(json.Text);
        Assert.False(document.RootElement.GetProperty("identical").GetBoolean());
        Assert.True(document.RootElement.GetProperty("overall").GetProperty("ssim").GetDouble() < 1);
    }

    [Fact]
    public void CompareRefusesDifferentSizes()
    {
        string duck = _tool.Copy(Duck);
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("compare", duck, png);
        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("differ in size", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void StatsMatchTheLibrary()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("stats", png, "--json", "--all");
        Assert.Equal(0, run.Code);
        using JsonDocument document = JsonDocument.Parse(run.Text);
        JsonElement file = document.RootElement.GetProperty("files")[0];
        using Raster image = Raster.Load(_tool.PathOf(png));
        RasterStatistics stats = image.Statistics();
        Assert.Equal(stats.Red.Mean, file.GetProperty("channels").GetProperty("red").GetProperty("mean").GetDouble(), 9);
        Assert.Equal(image.CountColors(), file.GetProperty("colors").GetInt64());
        Assert.Equal(image.Signature(), file.GetProperty("signature").GetString());
        Assert.False(file.GetProperty("opaque").GetBoolean());
    }

    [Fact]
    public void FramesSplitAndJoinRoundTrip()
    {
        string gif = _tool.Copy(Animation);
        ToolRun split = _tool.Run("frames", "split", gif, "-o", "f/{frame:00}.png", "--delays", "f/delays.txt");
        Assert.Equal(0, split.Code);
        using Raster original = Raster.Load(_tool.PathOf(gif));
        Assert.Equal(original.FrameCount, Directory.GetFiles(_tool.PathOf("f"), "*.png").Length);

        ToolRun join = _tool.Run("frames", "join", "f/*.png", "-o", "back.gif", "--delays", "f/delays.txt", "--loop", "3");
        Assert.Equal(0, join.Code);
        using Raster back = Raster.Load(_tool.PathOf("back.gif"));
        Assert.Equal(original.FrameCount, back.FrameCount);
        Assert.Equal(3, back.Metadata.LoopCount);
        Assert.True(Raster.Compare(original, back).IsIdentical);
        Assert.Equal(original.Signature(), back.Signature());

        Expect(ExitCodes.Usage, _tool.Run("frames", "split", gif, "-o", "same.png"));
    }

    [Fact]
    public void LayersWritesEachLayerAndAList()
    {
        _tool.Copy("psd/layered-rgb8.psd", "doc.psd");
        Expect(0, _tool.Run("layers", "doc.psd", "out"));
        using System.Text.Json.JsonDocument list = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(_tool.PathOf("out/layers.json")));
        System.Text.Json.JsonElement layers = list.RootElement.GetProperty("layers");
        using Egami.Formats.Psd.PsdDocument document = Egami.Formats.Psd.PsdImage.ReadLayers(_tool.PathOf("doc.psd"));
        Assert.Equal(document.Layers.Count, layers.GetArrayLength());
        System.Text.Json.JsonElement masked = layers.EnumerateArray().Single(l => l.GetProperty("name").GetString() == "Masked");
        Assert.Equal((30, 4, "norm"), (masked.GetProperty("x").GetInt32(), masked.GetProperty("y").GetInt32(), masked.GetProperty("blendMode").GetString()));
        using Raster image = Raster.Load(_tool.PathOf(Path.Combine("out", masked.GetProperty("image").GetString()!)));
        Assert.Equal((24, 20), (image.Width, image.Height));
        Assert.True(File.Exists(_tool.PathOf(Path.Combine("out", masked.GetProperty("mask").GetProperty("image").GetString()!))));
        Assert.Equal("group", layers.EnumerateArray().Single(l => l.GetProperty("name").GetString() == "Isolated").GetProperty("kind").GetString());

        _tool.Copy("psd/layered-cmyk8.psd", "cmyk.psd");
        Expect(0, _tool.Run("layers", "cmyk.psd", "cmyk"));
        Assert.Equal(4, Directory.GetFiles(_tool.PathOf("cmyk"), "*.png").Length);  // three layers and one mask
    }

    [Fact]
    public void LayersAndInfoReadTheOtherLayeredFormats()
    {
        using (Raster<Rgba8> red = Raster.Create<Rgba8>(4, 3))
        using (ZipArchive zip = ZipFile.Open(_tool.PathOf("doc.ora"), ZipArchiveMode.Create))
        {
            red.Row(0).Fill(new Rgba8(255, 0, 0, 255));
            Entry(zip, "mimetype", "image/openraster"u8.ToArray(), CompressionLevel.NoCompression);
            Entry(zip, "stack.xml", """<image w="8" h="6"><stack><stack name="group" isolation="auto" opacity="0.5"><layer name="red" src="a.png" x="2" composite-op="krita:allanon"/></stack></stack></image>"""u8.ToArray(), CompressionLevel.Optimal);
            using MemoryStream png = new();
            red.Save(png, PngFormat.Info);
            Entry(zip, "a.png", png.ToArray(), CompressionLevel.Optimal);
        }

        Expect(0, _tool.Run("layers", "doc.ora", "out"));
        using JsonDocument list = JsonDocument.Parse(File.ReadAllBytes(_tool.PathOf("out/layers.json")));
        Assert.Equal("OpenRaster", list.RootElement.GetProperty("format").GetString());
        JsonElement layer = list.RootElement.GetProperty("layers").EnumerateArray().Single(l => l.GetProperty("name").GetString() == "red");
        Assert.Equal(("layer", 2, "krita:allanon"), (layer.GetProperty("kind").GetString(), layer.GetProperty("x").GetInt32(), layer.GetProperty("blendMode").GetString()));
        using (Raster image = Raster.Load(_tool.PathOf(Path.Combine("out", layer.GetProperty("image").GetString()!))))
        {
            Assert.Equal((4, 3), (image.Width, image.Height));
        }

        ToolRun info = _tool.Run("info", "doc.ora");
        Expect(0, info);
        Assert.Contains("OpenRaster 8x6, 2 layers,", info.Text, StringComparison.Ordinal);

        static void Entry(ZipArchive zip, string name, byte[] data, CompressionLevel level)
        {
            using Stream stream = zip.CreateEntry(name, level).Open();
            stream.Write(data);
        }
    }

    [Fact]
    public void FramesJoinTakesADelayOrRate()
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Png, "b.png");
        Expect(0, _tool.Run("frames", "join", "a.png", "b.png", "-o", "anim.png", "--fps", "25"));
        using Raster<Rgba8> animation = Raster.Load<Rgba8>(_tool.PathOf("anim.png"));
        Assert.Equal(2, animation.FrameCount);
        Assert.Equal(TimeSpan.FromMilliseconds(40), animation.Frames[1].Metadata.Delay);
        Expect(ExitCodes.Usage, _tool.Run("frames", "join", "a.png", "b.png", "-o", "x.gif", "--delay", "soon"));
        _tool.Copy(Duck, "c.jpg");
        Expect(ExitCodes.Usage, _tool.Run("frames", "join", "a.png", "c.jpg", "-o", "x.gif"));
    }

    [Fact]
    public void MetadataStripCopyAndShow()
    {
        string tagged = _tool.Copy("metadata/synthetic/im-exif.png", "tagged.png");
        ToolRun show = _tool.Run("metadata", "show", tagged, "--json");
        Assert.Equal(0, show.Code);
        using (JsonDocument document = JsonDocument.Parse(show.Text))
        {
            Assert.Contains("exif", document.RootElement.GetProperty("files")[0].GetProperty("metadata").GetProperty("blocks").EnumerateArray().Select(b => b.GetString()));
        }

        Expect(0, _tool.Run("metadata", "strip", tagged, "-o", "bare.png"));
        using (Raster bare = Raster.Load(_tool.PathOf("bare.png")))
        {
            Assert.Null(bare.Metadata.Exif);
            using Raster source = Raster.Load(_tool.PathOf(tagged));
            Assert.True(Raster.Compare(source, bare).IsIdentical);
        }

        Expect(0, _tool.Run("metadata", "copy", "bare.png", "--from", tagged, "--only", "exif", "-o", "again.png"));
        using (Raster again = Raster.Load(_tool.PathOf("again.png")))
        {
            Assert.NotNull(again.Metadata.Exif);
        }

        Expect(ExitCodes.Usage, _tool.Run("metadata", "strip", tagged, "-o", "x.png", "--keep", "gps"));
    }

    [Fact]
    public void JpegStripsWithoutDecoding()
    {
        string jpeg = _tool.Copy("metadata/synthetic/iptc-latin1.jpg", "tagged.jpg");
        Expect(0, _tool.Run("metadata", "strip", jpeg, "-o", "bare.jpg"));
        using MemoryStream expected = new();
        using (FileStream source = File.OpenRead(_tool.PathOf(jpeg)))
        {
            Formats.Jpeg.JpegTransform.Apply(source, expected, new Formats.Jpeg.JpegTransformOptions { CopyMetadata = false });
        }

        Assert.Equal(expected.ToArray(), File.ReadAllBytes(_tool.PathOf("bare.jpg")));
    }

    [Fact]
    public void ColorConvertsProfiles()
    {
        string png = _tool.Copy(Png);
        Expect(0, _tool.Run("color", png, "-o", "p3.png", "--to", "display-p3", "--intent", "relative-colorimetric"));
        using Raster expected = Raster.Load(_tool.PathOf(png));
        expected.Apply(ops => ops.ConvertColor(ColorProfile.DisplayP3, new ColorTransformOptions { Intent = RenderingIntent.RelativeColorimetric }), TestContext.Current.CancellationToken);
        using MemoryStream bytes = new();
        expected.Save(bytes, PngFormat.Info);
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(_tool.PathOf("p3.png")));
    }

    [Fact]
    public void TextAndOverlayDrawOnTheImage()
    {
        string duck = _tool.Copy(Duck);
        Expect(0, _tool.Run("text", duck, "(c) 2026 Egami", "-o", "text.png", "--anchor", "bottom-left", "--color", "yellow"));
        using Raster original = Raster.Load(_tool.PathOf(duck));
        using Raster text = Raster.Load(_tool.PathOf("text.png"));
        Assert.False(Raster.Compare(original, text).IsIdentical);
        CompareResult top = Raster.Compare(original, text, new CompareOptions { Region = new Rect(0, 0, 320, 120) });
        Assert.True(top.IsIdentical);

        // The same text twice gives the same bytes: the bundled font makes it independent of the machine.
        Expect(0, _tool.Run("text", duck, "(c) 2026 Egami", "-o", "again.png", "--anchor", "bottom-left", "--color", "yellow"));
        Assert.Equal(File.ReadAllBytes(_tool.PathOf("text.png")), File.ReadAllBytes(_tool.PathOf("again.png")));

        string logo = _tool.Copy(Png, "logo.png");
        Expect(0, _tool.Run("overlay", duck, logo, "-o", "overlay.png", "--anchor", "top-left", "--margin", "4"));
        using Raster expected = Raster.Load(_tool.PathOf(duck));
        using Raster mark = Raster.Load(_tool.PathOf(logo));
        expected.Apply(ops => ops.DrawImage(mark, new Point(4, 4), Operations.BlendMode.SourceOver), TestContext.Current.CancellationToken);
        using MemoryStream bytes = new();
        expected.Save(bytes, PngFormat.Info);
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(_tool.PathOf("overlay.png")));
    }

    [Fact]
    public void MontageLaysOutAGrid()
    {
        for (int i = 0; i < 5; i++)
        {
            _tool.Copy(Png, $"t{i}.png");
        }

        ToolRun run = _tool.Run("montage", "t*.png", "-o", "sheet.png", "--tile", "40x40", "--columns", "3", "--spacing", "5", "--labels");
        Assert.Equal(0, run.Code);
        RasterInfo sheet = Raster.Probe(_tool.PathOf("sheet.png"));
        Assert.Equal((3 * 40) + (2 * 5), sheet.Width);
        Assert.True(sheet.Height > (2 * 40) + 5);
    }

    [Fact]
    public void MontageCutsLongLabelsWhereAsked()
    {
        _tool.Copy(Png, "a-very-long-holiday-photo-name-0031.png");
        _tool.Copy(Png, "another-very-long-holiday-photo-name-0032.png");
        foreach (string at in new[] { "end", "start", "middle", "path" })
        {
            ToolRun run = _tool.Run("montage", "a*.png", "-o", $"sheet-{at}.png", "--tile", "60x40", "--labels", "--ellipsis-at", at);
            Assert.Equal(0, run.Code);
        }

        Assert.False(File.ReadAllBytes(_tool.PathOf("sheet-end.png")).AsSpan().SequenceEqual(File.ReadAllBytes(_tool.PathOf("sheet-start.png"))));
        ToolRun wrong = _tool.Run("montage", "a*.png", "-o", "x.png", "--labels", "--ellipsis-at", "left");
        Assert.Equal(ExitCodes.Usage, wrong.Code);
        Assert.Contains("--ellipsis-at must be", wrong.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void GifSaysWhatItCannotWrite()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("convert", png, "-o", "x.svg");
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("can read SVG but not write it", run.Error, StringComparison.Ordinal);
        Assert.NotNull(GifFormat.Info.Writer);
    }

    private static (int, int) Size(RasterInfo info) => (info.Width, info.Height);

    private static void Expect(int code, ToolRun run) => Assert.True(run.Code == code, $"exit {run.Code}, expected {code}: {run.Error}");
}
