using Egami.Formats.Extended.Layers;
using Egami.Pixels;
using Egami.Tests.Memory;

namespace Egami.Formats.Extended.Tests.OpenRaster;

/// <summary>
/// OpenRaster's allocation budget: a flattening Load and Flatten allocate the same for 10 rows as for 3,000, since pixels and
/// canvases come from the memory source and the pools. The layers are flat colors, so the file itself stays small.
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class OpenRasterAllocationTests
{
    [Fact]
    public void LoadAndFlattenAllocateTheSameForTenRowsAndThousands()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext context = EgamiContext.Default.WithOpenRaster();
        byte[] small = Layered(10), large = Layered(3000);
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
            TestContext.Current.TestOutputHelper!.WriteLine($"{what}: {few:N0} bytes for 10 rows, {many:N0} for 3,000.");
            Assert.True(many - few < 4096, $"{what}: 3,000 rows allocated {many:N0} bytes against {few:N0} for 10 rows.");
        }
    }

    private static byte[] Layered(int height) => OraFile.Create(
        300,
        height,
        """<layer src="top.png" composite-op="svg:multiply" opacity="0.5"/><stack><layer src="bottom.png"/></stack>""",
        [("top.png", OraFile.Png(300, height, new Rgba8(10, 20, 30, 128))), ("bottom.png", OraFile.Png(300, height, new Rgba8(200, 200, 200, 255)))]);
}
