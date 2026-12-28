using Egami;
using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>Where a run writes, what a save leaves out, and what options given as words mean.</summary>
public sealed class PipelineOutputTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private const string Jpeg = "jpeg/duck-420.jpg";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("png", "convert", "photos/**/*.png", "-o", "web/{dir}/")]
    [InlineData("png", "run", "photos/**/*.png", "invert", "+", "save", "web/{dir}/")]
    [InlineData("svg", "trace", "photos/**/*.png", "-o", "web/{dir}/")]
    public void AFolderOutputMayHoldPlaceholders(string extension, params string[] args)
    {
        _tool.Copy(Png, "photos/a/x.png");
        _tool.Copy(Png, "photos/b/x.png");

        Succeeded(args);

        Assert.True(File.Exists(_tool.PathOf($"web/a/x.{extension}")));
        Assert.True(File.Exists(_tool.PathOf($"web/b/x.{extension}")));
    }

    [Fact]
    public void BracesInAFolderOutputAreUnescaped()
    {
        string png = _tool.Copy(Png);

        Succeeded("convert", png, "-o", "out{{1}}/");

        Assert.True(File.Exists(_tool.PathOf($"out{{1}}/{png}")));
    }

    [Fact]
    public void AFontFolderOutputMayHoldPlaceholders()
    {
        _tool.Copy("../fonts/NotoSans-Regular.ttf", "a/x.ttf");

        Succeeded("font", "convert", "a/x.ttf", "-o", "web/{name}/");

        Assert.True(File.Exists(_tool.PathOf("web/x/x.woff2")));
    }

    [Fact]
    public void StripAppliesToItsOwnSaveOnly()
    {
        using (Raster<Rgba8> raster = Raster.Create<Rgba8>(8, 8))
        {
            raster.Metadata.Text.Add(new TextEntry("Title", "kept"));
            raster.Save(_tool.PathOf("in.png"));
        }

        Succeeded("run", "in.png", "save", "bare.png", "--strip", "+", "save", "full.png");

        Assert.Empty(TextOf("bare.png"));
        Assert.Single(TextOf("full.png"));
    }

    [Fact]
    public void StripLeavesOutGeoReferenceAndOtherTiffTags()
    {
        const int Tag = 65000;
        using (Raster<Gray16> raster = Raster.Create<Gray16>(8, 8))
        {
            raster.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 30, -30), GeoCrs.Projected(32633));
            TiffDetails details = new();
            details.OtherTags.Add(new TiffTag(Tag, ExifType.Ascii, 5, "site\0"u8.ToArray()));
            raster.Metadata.FormatDetails = details;
            raster.Save(_tool.PathOf("in.tif"));
        }

        using (Raster read = Raster.Load(_tool.PathOf("in.tif")))
        {
            Assert.NotNull(read.Metadata.GeoReference);
            Assert.Contains(((TiffDetails)read.Metadata.FormatDetails!).OtherTags, t => t.Id == Tag);
        }

        Succeeded("convert", "in.tif", "-o", "out.tif", "--strip");

        using Raster stripped = Raster.Load(_tool.PathOf("out.tif"));
        Assert.Null(stripped.Metadata.GeoReference);
        Assert.DoesNotContain(((TiffDetails)stripped.Metadata.FormatDetails!).OtherTags, t => t.Id == Tag);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("yes")]
    [InlineData("ON")]
    public void LosslessTakesAnyWordForYes(string word)
    {
        string png = _tool.Copy(Png);

        Succeeded("run", png, "save", "out.jpg", "--lossless", word);

        Assert.True(File.ReadAllBytes(_tool.PathOf("out.jpg")).AsSpan().IndexOf([(byte)0xFF, (byte)0xC3]) >= 0);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("yes")]
    public void StripKeepsTheColorProfileForAnyWordForYes(string word)
    {
        using (Raster<Rgba8> raster = Raster.Create<Rgba8>(8, 8))
        {
            raster.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
            raster.Metadata.Text.Add(new TextEntry("Title", "gone"));
            raster.Save(_tool.PathOf("in.png"));
        }

        Succeeded("run", "in.png", "save", "out.png", "--strip", word);

        using Raster stripped = Raster.Load(_tool.PathOf("out.png"));
        Assert.False(stripped.Metadata.IccProfile.IsEmpty);
        Assert.Empty(stripped.Metadata.Text);
    }

    [Theory]
    [InlineData("cover", "64x96<", "64x96")]
    [InlineData("pad", "64x96<", "64x96")]
    [InlineData("cover", "16x8^", "16x8")]
    [InlineData("pad", "16x8^", "16x8")]
    public void CoverAndPadDoNotStretchWithASizeFlag(string fit, string flagged, string plain)
    {
        string png = _tool.Copy(Png);

        Succeeded("run", png, "resize", flagged, "--fit", fit, "+", "save", "flagged.png");
        Succeeded("run", png, "resize", plain, "--fit", fit, "+", "save", "plain.png");

        Assert.Equal(File.ReadAllBytes(_tool.PathOf("plain.png")), File.ReadAllBytes(_tool.PathOf("flagged.png")));
    }

    [Theory]
    [InlineData("cover", "8x16<")]
    [InlineData("pad", "40x16<")]
    public void OnlyEnlargeLeavesALargerPictureAsItIs(string fit, string size)
    {
        string png = _tool.Copy(Png);

        Succeeded("run", png, "resize", size, "--fit", fit, "+", "save", "out.png");

        RasterInfo info = Raster.Probe(_tool.PathOf("out.png"));
        Assert.Equal((32, 32), (info.Width, info.Height));
    }

    [Fact]
    public void SeveralInputsDoNotShareStandardOutput()
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Png, "b.png");

        ToolRun run = _tool.Run("run", "a.png", "b.png", "invert", "+", "save", "-", "--format", "png");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Empty(run.Bytes);
    }

    private TextEntry[] TextOf(string name)
    {
        using Raster raster = Raster.Load(_tool.PathOf(name));
        return [.. raster.Metadata.Text];
    }

    private void Succeeded(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);
    }
}
