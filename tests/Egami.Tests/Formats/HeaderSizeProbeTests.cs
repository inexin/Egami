using System.Buffers.Binary;
using System.Text;

using Egami.Formats;
using Egami.Formats.Icns;

namespace Egami.Tests.Formats;

/// <summary>A probe checks the width and height limits, and its byte estimate never wraps.</summary>
public class HeaderSizeProbeTests
{
    [Fact]
    public void BmpProbeChecksTheSize()
    {
        byte[] data = new byte[54];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), int.MaxValue);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), int.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 24);
        AssertTooLarge(data);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void IconProbeChecksAPngEntrysSize(byte type)
    {
        byte[] data = new byte[6 + 16 + 33];
        data[2] = type;
        data[4] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 33);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(18), 22);
        Span<byte> png = data.AsSpan(22);
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }.CopyTo(png);
        BinaryPrimitives.WriteInt32BigEndian(png[16..], int.MaxValue);
        BinaryPrimitives.WriteInt32BigEndian(png[20..], int.MaxValue);
        png[24] = 8;
        png[25] = 6;
        AssertTooLarge(data);
    }

    [Theory]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 1e10 1e10\n%%EndComments\n")]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 4 3\n%%EndComments\n%ImageData: 2147483647 2147483647 8 3 0 1 1 \"beginimage\"\nbeginimage\n")]
    [InlineData("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2147483647 +X 2147483647\n")]
    public void TextHeaderProbeChecksTheSize(string text) => AssertTooLarge(Encoding.Latin1.GetBytes(text));

    [Fact]
    public void QoiProbeChecksTheSize() => AssertTooLarge([.. "qoif"u8, 255, 255, 255, 255, 255, 255, 255, 255, 4, 0]);

    [Fact]
    public void IcnsProbeLeavesThePixelLimitToTheLoad()
    {
        using Raster<Egami.Pixels.Rgba8> raster = Raster.Create<Egami.Pixels.Rgba8>(128, 128);
        using MemoryStream stream = new();
        raster.Save(stream, IcnsFormat.Info);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 100 } };

        RasterInfo info = Raster.Probe(stream.ToArray(), context);

        Assert.True(info.Width >= 16);
    }

    private static void AssertTooLarge(byte[] data) => Assert.Throws<LimitExceededException>(() => Raster.Probe(data));
}
