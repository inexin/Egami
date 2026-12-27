using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Tga;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Tga;

/// <summary>Premultiplied files loaded without alpha, a cut last packet in a streamed read, and pixels past 4 GB.</summary>
public class TgaAlphaTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PremultipliedAlphaIsDividedOutForPixelTypesWithoutIt(bool rle, bool forwardOnly)
    {
        byte[] head = new byte[18];
        head[2] = (byte)(rle ? 10 : 2);
        head[12] = head[14] = 1;
        head[16] = 32;
        head[17] = 0x28;
        byte[] pixels = rle ? [0x00, 0, 0, 128, 128] : [0, 0, 128, 128];
        byte[] extension = new byte[495];
        BinaryPrimitives.WriteUInt16LittleEndian(extension, 495);
        extension[494] = 4;
        byte[] footer = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(footer, head.Length + pixels.Length);
        byte[] data = [.. head, .. pixels, .. extension, .. footer, .. "TRUEVISION-XFILE.\0"u8];

        using Raster<Rgb8> raster = forwardOnly ? Raster.Load<Rgb8>(new ForwardOnly(data)) : Raster.Load<Rgb8>(data);

        Assert.Equal(new Rgb8(255, 0, 0), raster.Row(0)[0]);
    }

    [Fact]
    public void AStreamedReadRecoversACutLastPacket()
    {
        byte[] data = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0x20, 0x01, 0x10, 0x20, 0x30];

        using RasterDecoder decoder = RasterDecoder.Open(new MemoryStream(data));
        using Raster<Bgr8> row = Raster.Create<Bgr8>(1, 1);
        while (decoder.ReadRows(row) > 0)
        {
        }

        decoder.NextFrame();

        Assert.Equal(new Bgr8(0x10, 0x20, 0x30), row.Row(0)[0]);
    }

    [Fact]
    public void PixelsPastFourGigabytesAreWrittenWithoutAnExtensionArea()
    {
        const int Width = 65535, Height = 16385;
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = long.MaxValue, MaxTotalBytes = long.MaxValue } };
        Tail output = new();
        using (RasterEncoder<Bgra8> encoder = RasterEncoder.Create<Bgra8>(output, TgaFormat.Info, Width, Height, new TgaWriterOptions { PixelFormat = TgaPixelFormat.Bgra32, Rle = false }, context: context))
        {
            using Raster<Bgra8> band = Raster.Create<Bgra8>(Width, 1);
            for (int y = 0; y < Height; y++)
            {
                encoder.WriteRows(band);
            }

            encoder.Complete();
        }

        Assert.Equal(18 + (4L * Width * Height) + 26, output.Written);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(output.Last));
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    // Counts what is written and keeps the last 26 bytes, a TGA footer.
    private sealed class Tail : Stream
    {
        public long Written { get; private set; }

        public byte[] Last { get; } = new byte[26];

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Written += buffer.Length;
            if (buffer.Length >= Last.Length)
            {
                buffer[^Last.Length..].CopyTo(Last);
            }
            else
            {
                Last.AsSpan(buffer.Length).CopyTo(Last);
                buffer.CopyTo(Last.AsSpan(Last.Length - buffer.Length));
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
