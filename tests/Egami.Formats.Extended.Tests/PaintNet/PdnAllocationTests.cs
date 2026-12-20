using Egami.Formats.Extended.Layers;
using Egami.Tests.Memory;

using Xunit;

namespace Egami.Formats.Extended.Tests.PaintNet;

/// <summary>
/// Paint.NET's allocation budget: a flattening Load and Flatten of uncompressed chunks allocate the same for 10 rows as for
/// 3,000, since the file's bytes, pixels and canvases come from the pools and the memory source. (A gzip chunk allocates an
/// inflater.)
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class PdnAllocationTests
{
    [Fact]
    public void LoadAndFlattenAllocateTheSameForTenRowsAndThousands()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext context = EgamiContext.Default.WithPaintNet();
        byte[] small = Layered(10), large = Layered(3000);
        using LayeredDocument few10 = LayeredImage.ReadLayers(new MemoryStream(small));
        using LayeredDocument many3000 = LayeredImage.ReadLayers(new MemoryStream(large));
        foreach ((string what, Action forTen, Action forThousands) in new (string, Action, Action)[]
        {
            ("A flattening Load", () => Raster.Load(new MemoryStream(small), context).Dispose(), () => Raster.Load(new MemoryStream(large), context).Dispose()),
            ("Flatten", () => few10.Flatten().Dispose(), () => many3000.Flatten().Dispose()),
        })
        {
            long few = AllocationMeter.Fewest(forTen);
            long many = AllocationMeter.Fewest(forThousands);
            TestContext.Current.TestOutputHelper!.WriteLine($"{what}: {few:N0} bytes for 10 rows, {many:N0} for 3,000.");
            Assert.True(many - few < 4096, $"{what}: 3,000 rows allocated {many:N0} bytes against {few:N0} for 10 rows.");
        }
    }

    private static byte[] Layered(int height)
    {
        PdnFile file = new(300, height) { Compressed = false };
        foreach ((int mode, byte value) in new[] { (0, (byte)128), (6, (byte)200) })
        {
            byte[] pixels = new byte[300 * height * 4];
            pixels.AsSpan().Fill(value);
            file.Layers.Add(new PdnEntry { Mode = mode, Pixels = pixels });
        }

        return file.Build();
    }
}
