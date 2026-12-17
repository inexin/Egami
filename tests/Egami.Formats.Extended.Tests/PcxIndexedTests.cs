using System.Buffers.Binary;

using Egami.Formats.Extended.Pcx;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Tests;

/// <summary>PCX palette indices through <see cref="IndexedImage.Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
public class PcxIndexedTests
{
    private static readonly EgamiContext Context = new EgamiContext().WithPcx();

    /// <summary>One plane of 1, 2, 4 and 8 bits and two to four 1-bit planes, whole and cut: the colors are Load's pixels.</summary>
    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 1, 2)]
    [InlineData(4, 1, 4)]
    [InlineData(8, 1, 8)]
    [InlineData(1, 2, 2)]
    [InlineData(1, 3, 4)]
    [InlineData(1, 4, 4)]
    public void KeepsIndicesAndShowsLoadsColors(int bits, int planes, int reported)
    {
        foreach (bool gray in (bool[])[false, true])
        {
            byte[] whole = Build(bits, planes, gray);
            foreach (int length in (int[])[whole.Length, bits == 8 ? whole.Length : whole.Length - 3])
            {
                byte[] data = whole[..length];
                using Raster<Rgba8> loaded = Raster.Load<Rgba8>(data, Context);
                using IndexedImage image = IndexedImage.Load(data, Context);
                using Raster<Rgba8> colors = image.ToRaster();

                Assert.Equal(reported, image.BitsPerIndex);
                Assert.Equal(reported, Raster.Probe(data, Context).BitsPerIndex);
                Assert.Equal(1 << (bits * planes), image.Palette.Count);
                for (int y = 0; y < loaded.Height; y++)
                {
                    Assert.True(loaded.Frames[0].Row(y).SequenceEqual(colors.Frames[0].Row(y)), $"gray {gray}, {length} bytes: row {y}.");
                }

                Assert.Equal(loaded.Metadata.Warnings, image.Metadata.Warnings);
                if (length == whole.Length)
                {
                    Assert.Equal((5 + 1) % (1 << (bits * planes)), image.Row(1)[1]);
                }
            }
        }
    }

    [Fact]
    public void TrueColorIsRefused()
    {
        using Raster<Rgb8> raster = Raster.Create(4, 4, new Rgb8(1, 2, 3));
        using MemoryStream stream = new();
        raster.Save(stream, PcxFormat.Info);
        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(stream.ToArray(), Context));
        Assert.Null(Raster.Probe(stream.ToArray(), Context).BitsPerIndex);
    }

    /// <summary>A 5 × 3 image without run-length coding; pixel (x, y) is index (x + 5y) modulo the colors.</summary>
    private static byte[] Build(int bits, int planes, bool gray)
    {
        const int Width = 5;
        const int Height = 3;
        int line = ((Width * bits) + 7) / 8;
        int colors = 1 << (bits * planes);
        byte[] data = new byte[128 + (line * planes * Height) + (bits == 8 ? 769 : 0)];
        data[0] = 0x0A;
        data[1] = 5;
        data[3] = (byte)bits;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), Width - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), Height - 1);
        data[65] = (byte)planes;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(66), (ushort)line);
        data[68] = (byte)(gray ? 2 : 1);
        for (int i = 0; i < 48; i++)
        {
            data[16 + i] = (byte)(i * 5);
        }

        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int index = (x + (Width * y)) % colors;
                for (int p = 0; p < planes; p++)
                {
                    int value = planes == 1 ? index : (index >> p) & 1;
                    int bit = x * bits;
                    data[128 + (((y * planes) + p) * line) + (bit >> 3)] |= (byte)(value << (8 - bits - (bit & 7)));
                }
            }
        }

        if (bits == 8)
        {
            int at = data.Length - 769;
            data[at] = 0x0C;
            for (int i = 0; i < 768; i++)
            {
                data[at + 1 + i] = (byte)(i * 7);
            }
        }

        return data;
    }
}
