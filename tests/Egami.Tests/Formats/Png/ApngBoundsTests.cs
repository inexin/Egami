using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

using Egami.Pixels;

namespace Egami.Tests.Formats.Png;

/// <summary>An animation's canvas is held to the size limits, as a still image is.</summary>
public class ApngBoundsTests
{
    private static readonly EgamiContext OneMegapixel = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1_000_000 } };

    [Fact]
    public void ACanvasPastThePixelLimitIsRefused()
    {
        byte[] data = Animation(2000, 1000);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, OneMegapixel));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
        Assert.Throws<LimitExceededException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.Open(data, OneMegapixel);
        });
    }

    [Fact]
    public void ACanvasTooWideForABufferIsRefused()
    {
        byte[] data = Animation(600_000_000, 1);

        Assert.Throws<LimitExceededException>(() => Raster.Load(data));
        Assert.Throws<LimitExceededException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.Open(data);
        });
    }

    /// <summary>A two-frame APNG of the given canvas whose default image is no frame, with one 1×1 frame after it.</summary>
    private static byte[] Animation(int width, int height)
    {
        using MemoryStream file = new();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(file, "IHDR", header);
        byte[] animation = new byte[8];
        animation[3] = 1;
        Chunk(file, "acTL", animation);
        Chunk(file, "IDAT", Deflated(new byte[5]));
        byte[] control = new byte[26];
        control[7] = 1;
        control[11] = 1;
        Chunk(file, "fcTL", control);
        byte[] pixels = Deflated(new byte[5]);
        byte[] frame = new byte[4 + pixels.Length];
        frame[3] = 1;
        pixels.CopyTo(frame, 4);
        Chunk(file, "fdAT", frame);
        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    private static byte[] Deflated(byte[] data)
    {
        using MemoryStream stream = new();
        using (ZLibStream zlib = new(stream, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return stream.ToArray();
    }

    private static void Chunk(Stream file, string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        uint crc = uint.MaxValue;
        foreach (byte b in chunk.AsSpan(4, 4 + data.Length))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc >> 1) ^ (0xEDB8_8320 & (0u - (crc & 1)));
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), ~crc);
        file.Write(chunk);
    }
}
