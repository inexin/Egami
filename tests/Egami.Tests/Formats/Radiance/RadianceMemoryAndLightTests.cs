using System.Text;

using Egami.Formats.Radiance;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Radiance;

/// <summary>What a column-major load holds, and the light a save writes for rasters that are not linear.</summary>
public class RadianceMemoryAndLightTests
{
    [Fact]
    public void AColumnMajorLoadHoldsNoSecondImage()
    {
        byte[] data = Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n+X 3000 -Y 3000\n");
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster<Gray8> raster = Raster.Load<Gray8>(data, context);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((3000, 3000), (raster.Width, raster.Height));
        Assert.True(allocated < 40_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void AnEightBitRasterIsWrittenAsLinearLight()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(8, 2);
        raster.Row(0).Fill(new Rgba8(128, 128, 128, 255));
        raster.Row(1).Fill(new Rgba8(255, 255, 255, 255));

        using Raster<RgbF32> again = SaveAndLoad(raster);

        Assert.Equal(0.2159f, again.Row(0)[0].R, 0.002f);
        Assert.Equal(1f, again.Row(1)[7].G, 0.01f);
    }

    [Fact]
    public void AFloatRasterTaggedSrgbIsWrittenAsLinearLight()
    {
        using Raster<RgbF32> raster = Raster.Create<RgbF32>(8, 1);
        raster.Row(0).Fill(new RgbF32(0.5f, 0.5f, 0.5f));
        raster.Metadata.ColorSpace = ColorSpaceHint.Srgb;

        using Raster<RgbF32> again = SaveAndLoad(raster);

        Assert.Equal(0.214f, again.Row(0)[0].B, 0.002f);
    }

    [Fact]
    public void AFloatRasterThatSaysNothingIsWrittenAsItIs()
    {
        using Raster<RgbF32> raster = Raster.Create<RgbF32>(8, 1);
        raster.Row(0).Fill(new RgbF32(0.5f, 2f, 8f));

        using Raster<RgbF32> again = SaveAndLoad(raster);

        Assert.Equal(new RgbF32(0.5f, 2f, 8f), again.Row(0)[0]);
    }

    private static Raster<RgbF32> SaveAndLoad<TPixel>(Raster<TPixel> raster)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        MemoryStream stream = new();
        raster.Save(stream, RadianceFormat.Info);
        return Raster.Load<RgbF32>(stream.ToArray());
    }
}
