using Egami.Formats.Extended.Tests.OpenRaster;
using Egami.Formats.Extended.Tests.PaintNet;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>A load of a layered file stops when it is cancelled, though its bytes have all been read.</summary>
public class LayeredCancellationTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    [Fact]
    public async Task AStoredPictureStopsDecoding()
    {
        using Raster<Rgba8> picture = OraFile.Pattern(400, 400, 1);
        byte[] file = OraFile.Create(400, 400, "", [("mergedimage.png", OraFile.PngOf(picture))]);

        await Cancelled(file);
    }

    [Fact]
    public async Task LayersAfterTheCurrentOneAreNotDecoded()
    {
        // The second layer to decode is damaged, so decoding it would report that instead.
        byte[] file = OraFile.Create(
            8,
            8,
            """<layer src="data/bad.png"/><layer src="data/good.png"/>""",
            [("data/good.png", OraFile.Png(8, 8, new Rgba8(1, 2, 3, 255))), ("data/bad.png", OraFile.Png(8, 8, new Rgba8(1, 2, 3, 255))[..45])]);

        await Assert.ThrowsAsync<CorruptDataException>(() => Raster.LoadAsync(new MemoryStream(file), Context, Strict, TestContext.Current.CancellationToken));
        await Cancelled(file);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task APaintNetLoadStopsBetweenChunksAndLayers(int layers)
    {
        PdnFile document = new(4, 4) { ChunkSize = 32 };
        for (int i = 0; i < layers; i++)
        {
            document.Layers.Add(new PdnEntry { Pixels = new byte[4 * 4 * 4] });
        }

        // The file's last chunk is damaged, which decoding it would report: its deflate data starts with a reserved block type.
        byte[] file = document.Build();
        file[file.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0x1F, 0x8B, 0x08]) + 10] = 0x07;

        await Assert.ThrowsAsync<CorruptDataException>(() => Raster.LoadAsync(new MemoryStream(file), Context, Strict, TestContext.Current.CancellationToken));
        await Cancelled(file);
    }

    private static async Task Cancelled(byte[] file)
    {
        using CancellationTokenSource cancel = new();
        EgamiContext context = Context with { Memory = new WatchedMemory { Allocating = cancel.Cancel } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.LoadAsync(new MemoryStream(file), context, Strict, cancel.Token));
    }
}
