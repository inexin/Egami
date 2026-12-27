using System.Text;

using Egami.Pixels;

namespace Egami.Tests.Formats.Eps;

/// <summary>Where Photoshop's binary samples begin, and what they may look like.</summary>
public class EpsDataTests
{
    [Fact]
    public void AFirstSampleOfTenSurvivesCarriageReturnLineEnds()
    {
        byte[] samples = [10, 20, 30, 40];
        string head = "%!PS-Adobe-3.0 EPSF-3.0\r%%BoundingBox: 0 0 4 1\r%%EndComments\r%ImageData: 4 1 8 1 0 4 1 \"beginimage\"\rbeginimage\r";

        using Raster<Gray8> raster = Raster.Load<Gray8>((byte[])[.. Encoding.ASCII.GetBytes(head), .. samples, .. "\r%%EOF\r"u8]);

        Assert.Equal(samples, raster.Row(0).ToArray().Select(p => p.L));
    }

    [Fact]
    public void GrayInBlocksOfOneByteLoads()
    {
        byte[] samples = [1, 2, 3, 4, 5, 6];

        using Raster<Gray8> raster = Raster.Load<Gray8>(EpsPhotoshopTests.Build("3 2 8 1 0 1 1", samples));

        Assert.Equal(samples, Enumerable.Range(0, 2).SelectMany(y => raster.Row(y).ToArray().Select(p => p.L)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SamplesThatBeginLikeAJpegAreSamples(bool hex)
    {
        byte[] samples = [255, 216, 255, .. Enumerable.Range(0, 33).Select(i => (byte)i)];
        byte[] data = hex ? Encoding.ASCII.GetBytes(Convert.ToHexString(samples)) : samples;

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(EpsPhotoshopTests.Build($"4 3 8 3 0 1 {(hex ? 2 : 1)}", data));

        Assert.Equal(new Rgb8(255, 216, 255), raster.Row(0)[0]);
        Assert.Equal(new Rgb8(30, 31, 32), raster.Row(2)[3]);
    }
}
