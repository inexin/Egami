using Egami.Formats.Extended.Layers;
using Egami.Tests.Memory;

namespace Egami.Formats.Extended.Tests.Xcf;

/// <summary>
/// XCF's allocation budget: a flattening Load and Flatten of run-length tiles allocate the same for 10 rows as for 3,000,
/// since the file's bytes, tiles, pixels and canvases come from the pools and the memory source. The layers are flat colors,
/// so the file itself stays small. (zlib tiles allocate an inflater each.)
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class XcfAllocationTests
{
    [Fact]
    public void LoadAndFlattenAllocateTheSameForTenRowsAndThousands()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();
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

    [Fact]
    public void AFlatteningWithFiltersAllocatesInProportionToTheFilteredPixels()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext context = EgamiContext.Default.WithExtendedFormats();
        byte[] small = Filtered(10), large = Filtered(1000);
        long few = AllocationMeter.Fewest(() => Raster.Load(new MemoryStream(small), context).Dispose());
        long many = AllocationMeter.Fewest(() => Raster.Load(new MemoryStream(large), context).Dispose());
        double each = (many - few) / (300 * 990.0);

        TestContext.Current.TestOutputHelper!.WriteLine($"{few:N0} bytes for 10 rows, {many:N0} for 1,000: {each:N1} a pixel.");

        // Two filtered layers, each 16 bytes a pixel to work in and 16 for the result.
        Assert.True(each < 80, $"A pixel of a filtered flattening allocated {each:N1} bytes.");
    }

    private static byte[] Filtered(int height)
    {
        XcfFile file = new(300, height) { Version = 22 };
        foreach (string operation in (string[])["gegl:gaussian-blur", "gegl:invert-gamma"])
        {
            XcfEntry layer = new() { Name = operation, Width = 300, Height = height, Pixels = [.. Enumerable.Repeat((byte)200, 300 * height * 4)] };
            layer.Effects.Add(new XcfEffect(operation, operation));
            file.Layers.Add(layer);
        }

        return file.Build();
    }

    private static byte[] Layered(int height)
    {
        XcfFile file = new(300, height);
        foreach ((int mode, byte value) in new[] { (30, (byte)128), (28, (byte)200) })
        {
            byte[] pixels = new byte[300 * height * 4];
            pixels.AsSpan().Fill(value);
            file.Layers.Add(new XcfEntry { Width = 300, Height = height, Mode = mode, Pixels = pixels, Mask = mode == 30 ? [.. pixels.Where((_, i) => i % 4 == 0)] : null });
        }

        return file.Build();
    }
}
