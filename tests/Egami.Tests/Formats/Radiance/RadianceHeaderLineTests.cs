using System.Text;

using Egami.Formats;
using Egami.Formats.Radiance;

namespace Egami.Tests.Formats.Radiance;

/// <summary>Only lines that start a variable set it, and an exposure is a positive number.</summary>
public class RadianceHeaderLineTests
{
    [Fact]
    public void IndentedLinesSetNothing()
    {
        byte[] data = [.. Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\tEXPOSURE=4.0\nEXPOSURE=0.5\n\n-Y 1 +X 1\n"), 128, 128, 128, 129];

        using Raster raster = Raster.Load(data);

        Assert.Equal(0.5, Assert.IsType<RadianceDetails>(raster.Metadata.FormatDetails).Exposure);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnExposureThatIsNotPositiveAndFiniteIsRefused(double exposure)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadianceWriterOptions { Exposure = exposure });
    }
}
