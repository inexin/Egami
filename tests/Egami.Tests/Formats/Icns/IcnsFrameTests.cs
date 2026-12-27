using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Icns;
using Egami.Pixels;

namespace Egami.Tests.Formats.Icns;

/// <summary>PNG entry sizes that cannot be, and what a raster of several frames saves as.</summary>
public class IcnsFrameTests
{
    [Fact]
    public void APngEntryOfSizeZeroIsDamaged()
    {
        byte[] data = Family(0, 0);

        Assert.Throws<CorruptDataException>(() => Raster.Probe(data, options: new ReaderOptions { MinimumSize = new Size(10, 10) }));
    }

    [Fact]
    public void ProbeHoldsAPngEntrysSizeToTheLimits()
    {
        byte[] data = Family(int.MaxValue, int.MaxValue);

        Assert.Throws<LimitExceededException>(() => Raster.Probe(data));
    }

    [Fact]
    public void EachEntryOfAnAnimationHoldsOneStillPicture()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(16, 16, Rgba8.White);
        raster.Frames.Add(raster.Frames[0]);
        using MemoryStream stream = new();

        raster.Save(stream, IcnsFormat.Info, new IcnsWriterOptions { Sizes = [16, 32] });

        Assert.Equal(-1, stream.ToArray().AsSpan().IndexOf("acTL"u8));
    }

    private static byte[] Family(int width, int height)
    {
        byte[] data = new byte[8 + 8 + 33];
        "icns"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        "ic07"u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 8 + 33);
        ((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R']).CopyTo(data.AsSpan(16));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(32), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(36), height);
        data[40] = 8;
        data[41] = 6;
        return data;
    }
}
