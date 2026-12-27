using System.Buffers.Binary;

using Egami.Formats;
using Egami.Pixels;

namespace Egami.Tests.Formats.Bmp;

/// <summary>32-bit files with unused alpha bytes, whole or cut, and the budget for a stream of unknown length.</summary>
public class BmpRecoveryTests
{
    [Fact]
    public void ACutFileWithUnusedAlphaKeepsItsRowsVisible()
    {
        byte[] data = Bmp(32, 4, 4, [.. Enumerable.Repeat<byte[]>([10, 20, 30, 0], 16).SelectMany(p => p)]);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data.AsMemory(0, data.Length - 32));

        Assert.Equal(new Rgba8(30, 20, 10, 255), raster.Row(3)[0]);
        Assert.Equal(default, raster.Row(0)[0]);
    }

    [Fact]
    public void UnusedAlphaKeepsColorInPremultipliedPixelsFromAForwardOnlyStream()
    {
        byte[] data = Bmp(32, 2, 2, [.. Enumerable.Repeat<byte[]>([10, 20, 30, 0], 4).SelectMany(p => p)]);

        using Raster<PremulBgra8> raster = Raster.Load<PremulBgra8>(new ForwardOnly(data));

        Assert.Equal(new PremulBgra8(10, 20, 30, 255), raster.Row(0)[0]);
        Assert.Equal(new PremulBgra8(10, 20, 30, 255), raster.Row(1)[1]);
    }

    [Fact]
    public void AlphaFoundOnALaterRowStillCounts()
    {
        // Stored bottom row first: the first stored row's alpha is 0, the second's is not.
        byte[] data = Bmp(32, 1, 2, [10, 20, 30, 0, 40, 50, 60, 255]);

        using Raster<PremulBgra8> raster = Raster.Load<PremulBgra8>(new ForwardOnly(data));

        Assert.Equal(default, raster.Row(1)[0]);
        Assert.Equal(new PremulBgra8(40, 50, 60, 255), raster.Row(0)[0]);
    }

    [Fact]
    public void AHuffmanStreamIsHeldToTheBudgetAsItArrives()
    {
        byte[] head = Bmp(1, 8, 8, [0, 0, 0, 0, 255, 255, 255, 0], compression: 3);
        ForwardOnly stream = new([.. head, .. new byte[4 << 20]]);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 256 << 10 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(stream, context));

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        Assert.InRange(stream.Consumed, 0, 1 << 20);
    }

    private static byte[] Bmp(int bits, int width, int height, byte[] body, int compression = 0)
    {
        byte[] data = new byte[54 + body.Length];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), bits == 1 ? 62 : 54);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), (short)bits);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(30), compression);
        body.CopyTo(data, 54);
        return data;
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public long Consumed => base.Position;

        public override bool CanSeek => false;
    }
}
