using System.Text;

using Egami.Metadata;
using Egami.Pixels;

using ModelContextProtocol.Client;

namespace Egami.Cli.Tests;

/// <summary>What is written over, and that a file's own text does not act on the terminal.</summary>
public sealed class OutputRuleTests : IDisposable
{
    private const string Png = "pngsuite/basn2c08.png";
    private const string Jpeg = "jpeg/duck-420.jpg";
    private const string Font = "../fonts/NotoSans-Regular.ttf";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void MontageWritesOverNoImageAndNamesItsSheetInAFolder()
    {
        string first = _tool.Copy(Png, "a.png"), second = _tool.Copy(Png, "b.png");
        byte[] before = File.ReadAllBytes(_tool.PathOf(first));

        ToolRun over = _tool.Run("montage", first, second, "-o", first);
        Assert.Equal(2, over.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(first)));

        ToolRun folder = _tool.Run("montage", first, second, "-o", "sheets/");
        Assert.True(folder.Code == 0, folder.Error);
        Assert.True(File.Exists(_tool.PathOf("sheets/montage.png")));

        ToolRun unnamed = _tool.Run("montage", first, second, "-o", "");
        Assert.True(unnamed.Code == 0, unnamed.Error);
        Assert.True(File.Exists(_tool.PathOf("montage.png")));
    }

    [Fact]
    public void AFlagSetToFalseIsOff()
    {
        string name = _tool.Copy(Png);
        byte[] before = File.ReadAllBytes(_tool.PathOf(name));

        ToolRun run = _tool.Run("run", name, "flip", "horizontal", "+", "save", name, "--in-place=false");

        Assert.NotEqual(0, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));
        Assert.True(_tool.Run("run", name, "flip", "horizontal", "+", "save", name, "--in-place=true").Code == 0);
    }

    [Theory]
    [InlineData("convert")]
    [InlineData("subset")]
    public void InPlaceKeepsAFontsFormat(string command)
    {
        _tool.Copy(Font, "a.ttf");
        byte[] before = File.ReadAllBytes(_tool.PathOf("a.ttf"));
        string[] extra = command == "subset" ? ["--text", "abc"] : [];

        ToolRun run = _tool.Run(["font", command, "a.ttf", "--in-place", "--format", "woff2", .. extra]);

        Assert.Equal(2, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("a.ttf")));
        Assert.Equal(0, _tool.Run(["font", command, "a.ttf", "--in-place", "--format", "ttf", .. extra]).Code);
    }

    [Theory]
    [InlineData("convert")]
    [InlineData("subset")]
    public void InPlaceTakesTheFormatFromTheFileWhenItsNameSaysNone(string command)
    {
        _tool.Copy(Font, "face");
        byte[] before = File.ReadAllBytes(_tool.PathOf("face"));
        string[] extra = command == "subset" ? ["--text", "abc"] : [];

        Assert.Equal(2, _tool.Run(["font", command, "face", "--in-place", "--format", "woff2", .. extra]).Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("face")));
        foreach (string[] format in (string[][])[["--format", "ttf"], []])
        {
            ToolRun run = _tool.Run(["font", command, "face", "--in-place", .. format, .. extra]);
            Assert.True(run.Code == 0, run.Error);
            Assert.Equal(before[..4], File.ReadAllBytes(_tool.PathOf("face"))[..4]);
        }
    }

    [Fact]
    public void FontInfoShowsNoControlCharactersOfTheFont()
    {
        byte[] font = File.ReadAllBytes(_tool.PathOf(_tool.Copy(Font)));
        byte[] name = Encoding.BigEndianUnicode.GetBytes("Noto Sans");
        int replaced = 0;
        for (int at = font.AsSpan().IndexOf(name); at >= 0; at = font.AsSpan().IndexOf(name), replaced++)
        {
            font[at + 1] = 0x1B;
        }

        Assert.NotEqual(0, replaced);
        File.WriteAllBytes(_tool.PathOf("a.ttf"), font);

        ToolRun run = _tool.Run("font", "info", "a.ttf");

        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("oto Sans", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', run.Text);
    }

    [Fact]
    public void MetadataShowsNoControlCharactersOfTheFile()
    {
        const string Text = "a\u001b[2J\u0007\n  exif forged";
        string name = _tool.Copy(Jpeg);
        Raster.EditMetadata(_tool.PathOf(name), m =>
        {
            m.Exif ??= new ExifData();
            m.Exif.Set(ExifKey.ImageDescription, Text);
            m.Exif.Set(ExifKey.Make, "Make\u001b]0;x");
            m.Exif.Set(ExifKey.Model, "Model\u001b[2J");
        });
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.Projected(32633) with { Citation = Text });
        // GDAL's XML holds tabs and line breaks, but no other control characters.
        const string Lines = "a\t\n  exif forged";
        geo.GdalMetadata.Add(new GdalMetadataItem("NAME\n  exif forged", Lines, Role: "role\n  exif forged"));
        using (Raster<Gray16> map = Raster.Create<Gray16>(8, 8))
        {
            map.Metadata.GeoReference = geo;
            map.Save(_tool.PathOf("map.tif"));
        }

        foreach (string[] args in (string[][])[["metadata", "show", name], ["info", name, "--all"], ["metadata", "show", "map.tif"], ["info", "map.tif"]])
        {
            ToolRun run = _tool.Run(args);
            Assert.True(run.Code == 0, run.Error);
            Assert.DoesNotContain('\u001b', run.Text);
            Assert.DoesNotContain('\u0007', run.Text);
            Assert.DoesNotContain("\n  exif forged", run.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }

        Assert.Contains("NAME", _tool.Run("metadata", "show", "map.tif").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiringATimeStampTakesAnAuthority()
    {
        string name = _tool.Copy(Png);
        _ = new SigningFiles(_tool);

        ToolRun run = _tool.Run("credentials", "sign", name, "-o", "out.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key, "--require-tsa");

        Assert.Equal(2, run.Code);
        Assert.Contains("--tsa", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }
}
