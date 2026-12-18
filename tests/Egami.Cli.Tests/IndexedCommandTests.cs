using System.Text.Json;

using Egami.Quantization;

namespace Egami.Cli.Tests;

/// <summary>Palette indices in the CLI: <c>convert</c> keeps them between indexed formats, and <c>info</c> shows their depth and palette size.</summary>
public sealed class IndexedCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("bmp")]
    [InlineData("tga")]
    [InlineData("tif")]
    [InlineData("gif")]
    [InlineData("png")]
    public void ConvertKeepsTheIndicesAndPalette(string extension)
    {
        string source = _tool.Copy("pngsuite/basn3p04.png");
        ToolRun run = _tool.Run("convert", source, "-o", $"out.{extension}");
        Assert.True(run.Code == 0, run.Error);

        using IndexedImage original = IndexedImage.Load(_tool.PathOf(source));
        using IndexedImage converted = IndexedImage.Load(_tool.PathOf($"out.{extension}"));
        Assert.True(original.Indices.SequenceEqual(converted.Indices));
        for (int i = 0; i < original.Palette.Count; i++)
        {
            Assert.Equal(original.Palette.Colors[i].R, converted.Palette.Colors[i].R);
            Assert.Equal(original.Palette.Colors[i].G, converted.Palette.Colors[i].G);
            Assert.Equal(original.Palette.Colors[i].B, converted.Palette.Colors[i].B);
        }
    }

    [Fact]
    public void ConvertGoesThroughColorsWhenTheSettingsAskForThem()
    {
        string source = _tool.Copy("pngsuite/basn3p04.png");
        ToolRun run = _tool.Run("convert", source, "-o", "out.bmp", "--set", "bmp.pixel-format=bgr24");
        Assert.True(run.Code == 0, run.Error);
        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(_tool.PathOf("out.bmp")));

        Assert.Equal(0, _tool.Run("convert", source, "-o", "out.jpg").Code);
        Assert.Equal(0, _tool.Run("convert", source, "-o", "turned.png", "--auto-orient").Code);
    }

    [Fact]
    public void InfoShowsTheIndexDepthAndPaletteSize()
    {
        string indexed = _tool.Copy("pngsuite/basn3p04.png");
        string colors = _tool.Copy("pngsuite/basn6a08.png");
        ToolRun text = _tool.Run("info", indexed, colors);
        Assert.Equal(0, text.Code);
        string[] lines = text.Text.Lines().Split('\n');
        Assert.Contains(lines, l => l.Contains("4-bit palette indices, 15 colors", StringComparison.Ordinal));
        Assert.DoesNotContain(lines.Where(l => l.Contains("basn6a08", StringComparison.Ordinal)), l => l.Contains("indices", StringComparison.Ordinal));

        JsonElement files = JsonDocument.Parse(_tool.Run("info", indexed, colors, "--json").Text).RootElement.GetProperty("files");
        Assert.Equal(4, files[0].GetProperty("bitsPerIndex").GetInt32());
        Assert.Equal(15, files[0].GetProperty("paletteColors").GetInt32());
        Assert.False(files[1].TryGetProperty("bitsPerIndex", out _));
        Assert.False(files[1].TryGetProperty("paletteColors", out _));
    }
}
