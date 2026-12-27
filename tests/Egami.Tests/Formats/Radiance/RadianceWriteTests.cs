using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Radiance;
using Egami.Pixels;

namespace Egami.Tests.Formats.Radiance;

/// <summary>Flat scanlines of the smallest values, and the primaries of pixels written as they are.</summary>
public class RadianceWriteTests
{
    [Theory]
    [InlineData(4, 0, 3e-41f, 3e-41f, 3e-41f)]
    [InlineData(4, 2, 3e-41f, 3e-41f, 3e-41f)]
    [InlineData(8, 0, 6e-41f, 6e-41f, 6e-41f)]
    [InlineData(8, 0, 5e-41f, 5e-41f, 0f)]
    public void TinyValuesInFlatRowsReadBackAsNearlyBlack(int width, int at, float r, float g, float b)
    {
        using Raster<RgbF32> raster = Raster.Create<RgbF32>(width, 1, new RgbF32(1, 1, 1));
        raster.Row(0)[at] = new RgbF32(r, g, b);

        using Raster<RgbF32> loaded = RoundTrip(raster, new RadianceWriterOptions { Compress = false });

        Assert.InRange(loaded.Row(0)[at].R, 0, 1e-38f);
        Assert.Equal(1f, loaded.Row(0)[width - 1].R, 0.01);
    }

    [Fact]
    public void WideGamutPrimariesSurviveARoundTrip()
    {
        using Raster<RgbF32> raster = Raster.Create<RgbF32>(8, 1, new RgbF32(0.5f, 0.25f, 0.125f));
        raster.Metadata.Primaries = ColorPrimaries.Rec2020;

        using Raster<RgbF32> loaded = RoundTrip(raster, new RadianceWriterOptions());

        Assert.NotNull(loaded.Metadata.Primaries);
        Assert.True(loaded.Metadata.Primaries.IsCloseTo(ColorPrimaries.Rec2020));
    }

    private static Raster<RgbF32> RoundTrip(Raster<RgbF32> raster, RadianceWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, RadianceFormat.Info, options);
        return Raster.Load<RgbF32>(stream.ToArray());
    }
}
