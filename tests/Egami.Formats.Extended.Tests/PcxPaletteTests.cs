using System.Buffers.Binary;

using Egami.Pixels;

namespace Egami.Formats.Extended.Tests;

/// <summary>The palette of PCX versions that store none.</summary>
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
}
