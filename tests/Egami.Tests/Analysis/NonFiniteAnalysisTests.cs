using Egami.Analysis;
using Egami.Pixels;

namespace Egami.Tests.Analysis;

/// <summary>Comparison and perceptual hashes on float pixels outside 0 to 1: infinities, NaN and HDR light.</summary>
public class NonFiniteAnalysisTests
{
    private static Raster<RgbF32> Flat(float r, float g, float b, int side = 4)
    {
        Raster<RgbF32> raster = Raster.Create<RgbF32>(side, side);
        for (int y = 0; y < side; y++)
        {
            raster.Row(y).Fill(new RgbF32(r, g, b));
        }

        return raster;
    }

    [Fact]
    public void NaNAgainstANumberCountsAsDifferent()
    {
        using Raster<RgbF32> a = Flat(float.NaN, 0, 0);
        using Raster<RgbF32> b = Flat(0.5f, 0, 0);
        CompareResult result = Raster.Compare(a, b);
        Assert.Equal(16, result.DifferentPixels);
        Assert.False(result.IsIdentical);
    }

    [Theory]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.NaN)]
    public void ImageIsIdenticalToItself(float value)
    {
        using Raster<RgbF32> a = Flat(value, 0.25f, 0);
        CompareResult result = Raster.Compare(a, a);
        Assert.Equal(0, result.DifferentPixels);
        Assert.Equal(0, result.Red.PeakError);
        Assert.Equal(0, result.Red.Mse);
        Assert.True(result.IsIdentical);
    }

    [Theory]
    [InlineData(200f)]
    [InlineData(40000f)]
    public void HdrPixelsHashAsTheirClampedCopy(float bright)
    {
        using Raster<RgbF32> hdr = Flat(0, 0, 0, 64);
        using Raster<RgbF32> clamped = Flat(0, 0, 0, 64);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                if (((x / 8) + (y / 16)) % 3 == 0)
                {
                    hdr.Row(y)[x] = new RgbF32(bright, bright, bright);
                    clamped.Row(y)[x] = new RgbF32(1, 1, 1);
                }
                else if (x > 40)
                {
                    hdr.Row(y)[x] = new RgbF32(-bright, -bright, -bright);
                }
            }
        }

        Assert.Equal(PerceptualHash.Difference(clamped), PerceptualHash.Difference(hdr));
        Assert.Equal(PerceptualHash.Dct(clamped), PerceptualHash.Dct(hdr));
    }
}
