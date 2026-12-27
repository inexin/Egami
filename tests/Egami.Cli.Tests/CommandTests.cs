using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>What single commands read, keep and refuse.</summary>
public sealed class CommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void CompareLooksAtEveryFrame()
    {
        Animation("a.gif", 0, 0);
        Animation("b.gif", 0, 255);

        ToolRun run = _tool.Run("compare", "a.gif", "b.gif", "--metric", "ae", "--diff", "d.png");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Equal("64", run.Text.Trim());
        using Raster<Rgba8> diff = Raster.Load<Rgba8>(_tool.PathOf("d.png"));
        Assert.Equal(0, diff.GetPixel(0, 0).G);
        Assert.Contains("\"identical\": false", _tool.Run("compare", "a.gif", "b.gif", "--json").Text, StringComparison.Ordinal);
        Assert.Equal(0, _tool.Run("compare", "a.gif", "a.gif").Code);
    }

    [Fact]
    public void CompareTellsFrameCountsApart()
    {
        Animation("one.gif", 0);
        Animation("two.gif", 0, 0);

        ToolRun run = _tool.Run("compare", "one.gif", "two.gif");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("frames", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void AShortAnonymizerKeyIsRefused(int length)
    {
        File.WriteAllBytes(_tool.PathOf("short.key"), new byte[length]);
        File.WriteAllBytes(_tool.PathOf("scan.dcm"), [0]);

        ToolRun run = _tool.Run("dicom", "anonymize", "scan.dcm", "-o", "out.dcm", "--key", "short.key");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("at least 16", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.dcm")));
    }

    // Frames of 8x8 pixels, each one gray level.
    private void Animation(string name, params byte[] levels)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8, new Rgba8(levels[0], levels[0], levels[0], 255));
        foreach (byte level in levels.AsSpan(1))
        {
            using Raster<Rgba8> frame = Raster.Create<Rgba8>(8, 8, new Rgba8(level, level, level, 255));
            image.Frames.Add(frame.Frames[0]);
        }

        image.Save(_tool.PathOf(name));
    }
}
