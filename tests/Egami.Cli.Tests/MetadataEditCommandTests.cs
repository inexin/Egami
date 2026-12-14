using System.Text.Json;

using Egami.Cli.Commands;
using Egami.Cli.Host;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Metadata;

namespace Egami.Cli.Tests;

/// <summary><c>egami metadata set</c>, and strip and copy where they edit a file without re-encoding it.</summary>
public sealed class MetadataEditCommandTests : IDisposable
{
    private const string Duck = "jpeg/duck-420.jpg";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void TheListOfEditableFormatsIsTheReadersThatCanEdit()
    {
        foreach (FormatInfo format in CliSession.Base.Formats)
        {
            object? reader = typeof(FormatInfo).GetProperty("Reader", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(format);
            bool editor = reader?.GetType().GetInterfaces().Any(i => i.Name == "IMetadataEditor") == true;
            Assert.True(editor == MetadataEdits.Editable(format), format.Name);
        }
    }

    [Theory]
    [InlineData("jpeg/duck-420.jpg")]
    [InlineData("pngsuite/basn6a08.png")]
    [InlineData("gif/loop-3.gif")]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("heic/duck-hm-thumb.heic")]
    [InlineData("tiff/bilevel-g3.tif")]
    [InlineData("webp/anim-lossless.webp")]
    [InlineData("jxl/camera-sony-rx1rm2-709-d1.jxl")]
    [InlineData("psd/bitmap-rle.psd")]
    [InlineData("fuzz/raw-seeds/linearraw.dng")]
    public void SetWritesEveryValueWithoutReencoding(string image)
    {
        string name = _tool.Copy(image);
        string output = "out" + Path.GetExtension(name);
        ToolRun run = _tool.Run(
            "metadata", "set", name, "-o", output, "--copyright", "Ada Lovelace", "--artist", "Ada", "--artist", "Grace", "--description", "A test",
            "--date-taken", "2026-05-17T14:30:00+02:00", "--keywords", "sea, sky", "--keywords", "sand", "--rating", "4");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("edited without re-encoding", run.Text, StringComparison.Ordinal);
        RasterMetadata read = Raster.ReadMetadata(_tool.PathOf(output), CliSession.Base);
        Assert.Equal("Ada Lovelace", read.XmpData!.Rights);
        Assert.Equal(["Ada", "Grace"], read.XmpData.Creators);
        Assert.Equal(["sea", "sky", "sand"], read.XmpData.Keywords);
        Assert.Equal(4, read.XmpData.Rating);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Tool.Images, image)), File.ReadAllBytes(_tool.PathOf(name)));
        if (!image.StartsWith("gif/", StringComparison.Ordinal))
        {
            Assert.Equal(new DateTime(2026, 5, 17, 14, 30, 0), read.Exif!.DateTaken);
        }
        else
        {
            Assert.Contains("Metadata.ExifNotStored", run.Error, StringComparison.Ordinal);
        }

        if (!image.StartsWith("heic/", StringComparison.Ordinal))
        {
            using Raster before = Raster.Load(_tool.PathOf(name), CliSession.Base);
            using Raster after = Raster.Load(_tool.PathOf(output), CliSession.Base);
            Assert.True(Raster.Compare(before, after).IsIdentical);
        }
    }

    [Fact]
    public void SetInPlaceReplacesTheFileAndLeavesNothingBeside()
    {
        string name = _tool.Copy(Duck, "my duck {1}.jpg");
        ToolRun refused = _tool.Run("metadata", "set", name, "--copyright", "Ada");
        Assert.Equal(ExitCodes.Usage, refused.Code);
        Assert.Contains("No output", refused.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Usage, _tool.Run("metadata", "set", name, "-o", "my duck {{1}}.jpg", "--copyright", "Ada").Code);

        ToolRun run = _tool.Run("metadata", "set", name, "--in-place", "--copyright", "Ada");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal("Ada", Raster.ReadMetadata(_tool.PathOf(name)).XmpData!.Rights);
        Assert.Equal([name], Directory.GetFiles(_tool.Folder).Select(Path.GetFileName));

        // Nothing to change leaves the file alone.
        DateTime written = File.GetLastWriteTimeUtc(_tool.PathOf(name));
        ToolRun again = _tool.Run("metadata", "set", name, "--in-place", "--copyright", "Ada");
        Assert.Contains("nothing to change", again.Text, StringComparison.Ordinal);
        Assert.Equal(written, File.GetLastWriteTimeUtc(_tool.PathOf(name)));
    }

    [Fact]
    public void SetRemovesValuesAndThePosition()
    {
        string name = _tool.Copy(Duck);
        Assert.Equal(0, _tool.Run("metadata", "set", name, "--in-place", "--copyright", "Ada", "--keywords", "a", "--rating", "3", "--orientation", "rotate90").Code);
        Assert.Equal(ImageOrientation.Rotate90, Raster.ReadMetadata(_tool.PathOf(name)).Exif!.Orientation);
        Raster.EditMetadata(_tool.PathOf(name), m =>
        {
            m.Exif!.Set(ExifKey.GpsLatitudeRef, "N");
            m.Exif.Set(ExifKey.GpsLatitude, new ExifFraction(60, 1), new ExifFraction(0, 1), new ExifFraction(0, 1));
            m.Exif.Set(ExifKey.GpsLongitudeRef, "E");
            m.Exif.Set(ExifKey.GpsLongitude, new ExifFraction(10, 1), new ExifFraction(0, 1), new ExifFraction(0, 1));
        });
        Assert.NotNull(Raster.ReadMetadata(_tool.PathOf(name)).Exif!.Location);

        ToolRun run = _tool.Run("metadata", "set", name, "--in-place", "--copyright", "", "--keywords", "", "--rating", "", "--orientation", "6", "--remove-gps");
        Assert.True(run.Code == 0, run.Error);
        RasterMetadata read = Raster.ReadMetadata(_tool.PathOf(name));
        Assert.Null(read.XmpData?.Rights);
        Assert.Empty(read.XmpData?.Keywords ?? []);
        Assert.Null(read.XmpData?.Rating);
        Assert.Null(read.Exif!.Location);
        Assert.Equal(ImageOrientation.Rotate90, read.Exif.Orientation);
    }

    [Theory]
    [InlineData("--rating", "6")]
    [InlineData("--rating", "five")]
    [InlineData("--orientation", "0")]
    [InlineData("--orientation", "9")]
    [InlineData("--orientation", "sideways")]
    [InlineData("--date-taken", "yesterday")]
    [InlineData("--date-taken", "2026-13-01")]
    [InlineData("--date-taken", "2026-05-17Z")]
    [InlineData("--date-taken", "2026-05-17T14:30+15:00")]
    public void BadValuesAreUsageErrorsAndTouchNothing(string option, string value)
    {
        string name = _tool.Copy(Duck);
        ToolRun run = _tool.Run("metadata", "set", name, "--in-place", "--copyright", "Ada", option, value);
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Tool.Images, Duck)), File.ReadAllBytes(_tool.PathOf(name)));
    }

    [Fact]
    public void SetAsksForSomethingToSetAndTakesEachValueOnce()
    {
        string name = _tool.Copy(Duck);
        Assert.Equal(ExitCodes.Usage, _tool.Run("metadata", "set", name, "--in-place").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("metadata", "set", name, "--in-place", "--copyright", "a", "--copyright", "b").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("metadata", "set", name, "-o", "other.png", "--copyright", "a").Code);
        Assert.False(File.Exists(_tool.PathOf("other.png")));
    }

    [Fact]
    public void ARefusedFileFailsAndKeepsItsBytes()
    {
        _tool.Copy("bmp/" + Path.GetFileName(Directory.GetFiles(Path.Combine(Tool.Images, "bmp"), "*.bmp").Order().First()), "a.bmp");
        byte[] before = File.ReadAllBytes(_tool.PathOf("a.bmp"));
        ToolRun run = _tool.Run("metadata", "set", "a.bmp", "--in-place", "--copyright", "Ada");
        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("BMP", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("a.bmp")));

        // A damaged file fails part way, and no temporary file is left.
        File.WriteAllBytes(_tool.PathOf("broken.jpg"), File.ReadAllBytes(Path.Combine(Tool.Images, Duck))[..100]);
        Assert.Equal(ExitCodes.Failed, _tool.Run("metadata", "set", "broken.jpg", "--in-place", "--copyright", "Ada").Code);
        Assert.Equal(ExitCodes.Failed, _tool.Run("metadata", "set", "broken.jpg", "-o", "fixed.jpg", "--copyright", "Ada").Code);
        Assert.Equal(100, new FileInfo(_tool.PathOf("broken.jpg")).Length);
        Assert.Equal(["a.bmp", "broken.jpg"], Directory.GetFiles(_tool.Folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void SetRunsOverSeveralFilesAndStandardOutput()
    {
        _tool.Copy(Duck, "a.jpg");
        _tool.Copy(Duck, "b.jpg");
        ToolRun run = _tool.Run("metadata", "set", "a.jpg", "b.jpg", "-o", "out/{name}.jpg", "--copyright", "Ada");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(2, run.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal("Ada", Raster.ReadMetadata(_tool.PathOf("out/b.jpg")).XmpData!.Rights);

        ToolRun piped = _tool.Run("metadata", "set", "a.jpg", "-o", "-", "--copyright", "Ada");
        Assert.Equal("Ada", Raster.ReadMetadata(piped.Bytes).XmpData!.Rights);
        Assert.Contains("edited without re-encoding", piped.Error, StringComparison.Ordinal);
        Assert.Empty(piped.Text);
    }

    [Fact]
    public void StripAndCopyEditAJpegInPlaceAndSayWhichPathRan()
    {
        string name = _tool.Copy("metadata/synthetic/iptc-latin1.jpg", "tagged.jpg");
        Assert.Equal(0, _tool.Run("metadata", "set", name, "--in-place", "--description", "A duck").Code);
        ToolRun kept = _tool.Run("metadata", "strip", name, "-o", "kept.jpg", "--keep", "iptc");
        Assert.True(kept.Code == 0, kept.Error);
        Assert.Contains("edited without re-encoding", kept.Text, StringComparison.Ordinal);
        Assert.NotNull(Raster.ReadMetadata(_tool.PathOf("kept.jpg")).Iptc);

        Assert.Equal(0, _tool.Run("metadata", "strip", name, "-o", "bare.jpg").Code);
        Assert.Null(Raster.ReadMetadata(_tool.PathOf("bare.jpg")).Iptc);

        ToolRun copied = _tool.Run("metadata", "copy", "bare.jpg", "--from", name, "--only", "iptc", "--in-place");
        Assert.True(copied.Code == 0, copied.Error);
        Assert.NotNull(Raster.ReadMetadata(_tool.PathOf("bare.jpg")).Iptc);
        using (Raster before = Raster.Load(_tool.PathOf(name)))
        using (Raster after = Raster.Load(_tool.PathOf("bare.jpg")))
        {
            Assert.True(Raster.Compare(before, after).IsIdentical);
        }

        ToolRun again = _tool.Run("metadata", "strip", name, "-o", "again.png");
        Assert.Contains("re-encoded", again.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyAStripThatKeepsNothingDropsTheImagesAfterTheFirst()
    {
        string name = _tool.Copy("gainmap/uhdr-default.jpg", "hdr.jpg");
        Assert.Equal(0, _tool.Run("metadata", "strip", name, "-o", "kept.jpg", "--keep", "icc").Code);
        using (Raster kept = Raster.Load(_tool.PathOf("kept.jpg")))
        {
            Assert.NotNull(((JpegDetails)kept.Metadata.FormatDetails!).MultiPicture);
        }

        ToolRun run = _tool.Run("metadata", "strip", name, "--in-place");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("removed other data", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Warning", run.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Null(((JpegDetails)Raster.ReadMetadata(_tool.PathOf(name)).FormatDetails!).MultiPicture);
        Assert.Equal([0xFF, 0xD9], File.ReadAllBytes(_tool.PathOf(name))[^2..]);

        // Bytes after the image and no metadata left to change: still written.
        long clean = new FileInfo(_tool.PathOf(name)).Length;
        File.AppendAllText(_tool.PathOf(name), "trailer");
        ToolRun again = _tool.Run("metadata", "strip", name, "--in-place");
        Assert.Contains("edited without re-encoding; removed other data", again.Text, StringComparison.Ordinal);
        Assert.Equal(clean, new FileInfo(_tool.PathOf(name)).Length);
        Assert.Contains("nothing to change", _tool.Run("metadata", "strip", name, "--in-place").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ShowReadsAHeicFileWithoutADecoder()
    {
        string name = _tool.Copy("heic/duck-hm-thumb.heic");
        ToolRun run = _tool.Run("metadata", "show", name, "--json");
        Assert.True(run.Code == 0, run.Error);
        using JsonDocument document = JsonDocument.Parse(run.Text);
        Assert.Equal(1, document.RootElement.GetProperty("files").GetArrayLength());
    }
}
