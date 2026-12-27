using System.Buffers.Binary;

using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.Extended.Tests;

/// <summary>The palettes of PCX: the one some versions do not store, and the one that decides whether a file is gray.</summary>
public class PcxPaletteTests
{
    private static readonly EgamiContext Context = new EgamiContext().WithPcx();

    [Theory]
    [InlineData(0, 1, 4)]
    [InlineData(3, 1, 4)]
    [InlineData(3, 4, 1)]
    public void AVersionWithoutAPaletteUsesTheStandardEgaColors(int version, int planes, int bits)
    {
        // Sixteen pixels, one of each index, in four planes of 1 bit or one plane of 4 bits.
        const int Width = 16;
        int line = ((Width * bits) + 7) / 8;
        byte[] data = new byte[128 + (line * planes)];
        data[0] = 0x0A;
        data[1] = (byte)version;
        data[3] = (byte)bits;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), Width - 1);
        data[65] = (byte)planes;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(66), (ushort)line);
        for (int x = 0; x < Width; x++)
        {
            for (int p = 0; p < planes; p++)
            {
                if (planes == 1)
                {
                    data[128 + (x / 2)] |= (byte)(x << (x % 2 == 0 ? 4 : 0));
                }
                else if ((x & (1 << p)) != 0)
                {
                    data[128 + (p * line) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(data, Context);

        Rgb8[] ega =
        [
            new(0x00, 0x00, 0x00), new(0x00, 0x00, 0xAA), new(0x00, 0xAA, 0x00), new(0x00, 0xAA, 0xAA),
            new(0xAA, 0x00, 0x00), new(0xAA, 0x00, 0xAA), new(0xAA, 0x55, 0x00), new(0xAA, 0xAA, 0xAA),
            new(0x55, 0x55, 0x55), new(0x55, 0x55, 0xFF), new(0x55, 0xFF, 0x55), new(0x55, 0xFF, 0xFF),
            new(0xFF, 0x55, 0x55), new(0xFF, 0x55, 0xFF), new(0xFF, 0xFF, 0x55), new(0xFF, 0xFF, 0xFF),
        ];
        Assert.Equal(ega, raster.Row(0).ToArray());
    }

    [Theory]
    [InlineData(true, false, "Gray")]
    [InlineData(true, true, "Rgb")]
    [InlineData(false, false, "Rgb")]
    [InlineData(false, true, "Rgb")]
    public async Task AFileIsGrayOnlyWhenTheHeaderAndThePaletteAre(bool grayHeader, bool colorPalette, string order)
    {
        // Small files, and files longer than the first read of an asynchronous probe.
        foreach (int height in (int[])[2, 300])
        {
            byte[] data = EightBit(256, height, grayHeader, colorPalette);
            PixelChannelOrder expected = Enum.Parse<PixelChannelOrder>(order);

            using (Raster raster = Raster.Load(data, Context))
            {
                Assert.Equal(expected, raster.Layout.ChannelOrder);
            }

            using (Raster<Rgb8> raster = Raster.Load<Rgb8>(data, Context))
            {
                Assert.Equal(colorPalette ? new Rgb8(200, 100, 50) : new Rgb8(200, 200, 200), raster.Row(0)[200]);
            }

            Assert.Equal(expected, Raster.Probe(data, Context).Layout.ChannelOrder);
            Assert.Equal(expected, Raster.Probe(new ForwardOnlyStream(data), Context).Layout.ChannelOrder);
            Assert.Equal(expected, (await Raster.ProbeAsync(new MemoryStream(data), Context, cancellationToken: TestContext.Current.CancellationToken)).Layout.ChannelOrder);
            if (height == 2)
            {
                RasterInfo info = await Raster.ProbeAsync(new ForwardOnlyStream(data), Context, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(expected, info.Layout.ChannelOrder);
            }

            using RasterDecoder decoder = RasterDecoder.Open(new ForwardOnlyStream(data), Context);
            Assert.Equal(expected, decoder.Info.Layout.ChannelOrder);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAsynchronousProbeOfAStreamThatCannotSeekReportsTheHeaderPastItsFirstRead(bool rle)
    {
        // Every index is below 0xC0, so the pixels read the same run-length coded or not.
        byte[] data = EightBit(192, 600, grayHeader: true, colorPalette: false);
        data[2] = (byte)(rle ? 1 : 0);

        // Pixels that look like a color palette, where the first 64 KB end.
        data[65536 - 769] = 0x0C;

        RasterInfo info = await Raster.ProbeAsync(new ForwardOnlyStream(data), Context, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PixelChannelOrder.Gray, info.Layout.ChannelOrder);
        using Raster raster = Raster.Load(data, Context);
        Assert.Equal(PixelChannelOrder.Gray, raster.Layout.ChannelOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AColorFileOfTheLengthOfTheFirstReadIsStillColor(bool rle)
    {
        // Bytes no reader looks at, between the pixels and the palette, bring the file to 64 KB.
        byte[] whole = EightBit(192, 300, grayHeader: true, colorPalette: true);
        byte[] data = new byte[65536];
        whole.AsSpan(0, whole.Length - 769).CopyTo(data);
        whole.AsSpan(whole.Length - 769).CopyTo(data.AsSpan(data.Length - 769));
        data[2] = (byte)(rle ? 1 : 0);

        RasterInfo info = await Raster.ProbeAsync(new MemoryStream(data), Context, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PixelChannelOrder.Rgb, info.Layout.ChannelOrder);
        Assert.Equal(PixelChannelOrder.Rgb, Raster.Probe(data, Context).Layout.ChannelOrder);
    }

    /// <summary>An 8-bit file without run-length coding whose pixel (x, y) is index x, with a palette at its end.</summary>
    private static byte[] EightBit(int width, int height, bool grayHeader, bool colorPalette)
    {
        byte[] data = new byte[128 + (width * height) + 769];
        data[0] = 0x0A;
        data[1] = 5;
        data[3] = 8;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)(width - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), (ushort)(height - 1));
        data[65] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(66), (ushort)width);
        data[68] = (byte)(grayHeader ? 2 : 1);
        for (int i = 0; i < width * height; i++)
        {
            data[128 + i] = (byte)(i % width);
        }

        int palette = data.Length - 768;
        data[palette - 1] = 0x0C;
        for (int i = 0; i < 256; i++)
        {
            data[palette + (i * 3)] = (byte)i;
            data[palette + (i * 3) + 1] = (byte)(colorPalette ? i / 2 : i);
            data[palette + (i * 3) + 2] = (byte)(colorPalette ? i / 4 : i);
        }

        return data;
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}
