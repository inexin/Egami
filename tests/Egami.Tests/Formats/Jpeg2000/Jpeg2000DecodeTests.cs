using Egami.Formats;
using Egami.Formats.Jpeg2000;
using Egami.Pixels;

using static Egami.Tests.Formats.Jpeg2000.J2kTestData;

namespace Egami.Tests.Formats.Jpeg2000;

/// <summary>Decoding edges: deep samples and code-blocks, tile headers, packed headers, regions, strict reads and metadata.</summary>
public class Jpeg2000DecodeTests
{
    [Theory]
    [InlineData(32767, false, 65535)]
    [InlineData(20000, true, 12768)]
    public void ARegionOfInterestBlockOfMoreThanThirtyBitPlanesDecodes(int value, bool negative, int expected)
    {
        // 17 magnitude planes and a region of interest shift of 19: the region's coefficient is coded in 34 planes.
        (int passes, byte[] block) = OneSample((long)value << 19, negative, 34);
        byte[] data = Codestream(1, 1, precision: 16, qcd: Qcd(2, 16), main: Marker(0x5E, [0, 0, 19]), tileParts: [TilePart(0, data: Packet((2, passes, block)))]);

        using Raster<Gray16> raster = Raster.Load<Gray16>(data);

        Assert.Equal(expected, raster.GetPixel(0, 0).L);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThirtyBitLosslessHighBandsDecodeExactly(bool highThroughput)
    {
        // A checkerboard of black and white at 30 bits: its only nonzero coefficient, in the HH band, takes 31 bit-planes.
        const long High = (1L << 31) - 2;
        (int Passes, byte[] Data) block = highThroughput ? (1, OneHtSample(High, negative: true)) : OneSample(High, negative: true, 31);
        int guard = highThroughput ? 1 : 3;
        int zeroPlanes = highThroughput ? 30 : 2;
        byte[] data = Codestream(2, 2, precision: 30, levels: 1, blockStyle: highThroughput ? 0x40 : 0, qcd: Qcd(guard, 30, 31, 31, 31),
            tileParts: [TilePart(0, data: [0, .. Packet(null, null, (zeroPlanes, block.Passes, block.Data))])]);

        SampleImage samples = SampleImage.Load(data);

        const int White = (1 << 30) - 1;
        Assert.Equal(new[] { 0, White }, samples.Row(0).ToArray());
        Assert.Equal(new[] { White, 0 }, samples.Row(1).ToArray());
        Assert.Empty(samples.Metadata.Warnings);
    }
}
