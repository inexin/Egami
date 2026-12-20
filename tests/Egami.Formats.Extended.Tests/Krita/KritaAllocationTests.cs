using Egami.Formats.Extended.Layers;
using Egami.Tests.Memory;

namespace Egami.Formats.Extended.Tests.Krita;

/// <summary>
/// Krita's allocation budget: a flattening Load and Flatten allocate the same whatever the number of pixels, past what each
/// tile's entry takes, since pixels, canvases and tile buffers come from the memory source and the pools.
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class KritaAllocationTests
{
    [Fact]
    public void LoadAndFlattenAllocateByTileNotByPixel()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext context = EgamiContext.Default.WithKrita();
        byte[] small = Layered(64), large = Layered(64 * 40);
        foreach ((string what, Action<byte[]> action) in new (string, Action<byte[]>)[]
        {
            ("A flattening Load", data => Raster.Load(new MemoryStream(data), context).Dispose()),
            ("ReadLayers and Flatten", data =>
            {
                using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data));
                document.Flatten().Dispose();
            }),
        })
        {
            long few = AllocationMeter.Fewest(() => action(small));
            long many = AllocationMeter.Fewest(() => action(large));
            TestContext.Current.TestOutputHelper!.WriteLine($"{what}: {few:N0} bytes for 1 tile a layer, {many:N0} for 40.");

            // Each more tile is a line in the list of tiles: under 128 bytes, against 16 KiB of pixels.
            Assert.True(many - few < 2 * 39 * 128, $"{what}: 40 tiles allocated {many:N0} bytes against {few:N0} for one.");
        }
    }

    private static byte[] Layered(int height) => KraFile.Create(
        64,
        height,
        KraFile.Layer("top", attributes: "compositeop=\"allanon\" opacity=\"128\"") + KraFile.Group(KraFile.Layer("bottom")),
        [.. KraFile.Paint("top", 64, height, 4, (_, _) => [10, 20, 30, 128]), .. KraFile.Paint("bottom", 64, height, 4, (_, _) => [200, 200, 200, 255])]);
}
