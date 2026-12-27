using Egami;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>Runs alone: it reads the shared pixel pool's count of blocks not given back.</summary>
[CollectionDefinition(nameof(TextLayerTests), DisableParallelization = true)]
[Collection(nameof(TextLayerTests))]
public sealed class TextLayerTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void TextGivesItsLayerBack()
    {
        using (Raster<Rgba8> image = Raster.Create<Rgba8>(1500, 1500))
        {
            image.Save(_tool.PathOf("in.png"));
        }

        long before = PooledPixelMemorySource.Shared.Usage.LiveBytes;
        ToolRun run = _tool.Run("text", "in.png", "Hello", "-o", "out.png");

        Assert.True(run.Code == 0, run.Error);
        Assert.InRange(PooledPixelMemorySource.Shared.Usage.LiveBytes - before, long.MinValue, 1500 * 1500);
    }
}
