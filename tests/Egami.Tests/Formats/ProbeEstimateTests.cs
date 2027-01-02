using System.Buffers.Binary;
using System.Text;

using Egami.Formats;

namespace Egami.Tests.Formats;

/// <summary>A probe's byte estimate of a huge picture stays above zero.</summary>
public class ProbeEstimateTests
{
    private static readonly EgamiContext Unbounded = new()
    {
        Limits = SafetyLimits.Default with { MaxWidth = int.MaxValue, MaxHeight = int.MaxValue, MaxPixels = long.MaxValue },
    };

    [Theory]
    [InlineData("P6 2147483647 2147483647 65535\n")]
    [InlineData("PF 2147483647 2147483647 -1.0\n")]
    public void ANetpbmEstimateStopsAtTheLargestNumber(string header)
    {
        RasterInfo info = Raster.Probe(Encoding.ASCII.GetBytes(header), Unbounded);

        Assert.Equal(long.MaxValue, info.EstimatedBytes);
    }

    [Fact]
    public void AnIcnsEstimateStopsAtTheLargestNumber()
    {
        byte[] data = new byte[16 + 64];
        "icns"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        "ic08"u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 8 + 64);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0x7F, 0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0xFF, 0xFF, 8, 6];
        png.CopyTo(data, 16);

        RasterInfo info = Raster.Probe(data, Unbounded);

        Assert.Equal(long.MaxValue, info.EstimatedBytes);
    }
}
