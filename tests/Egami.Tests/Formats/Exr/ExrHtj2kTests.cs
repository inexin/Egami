using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Exr;

namespace Egami.Tests.Formats.Exr;

/// <summary>HTJ2K blocks OpenEXR wrote, damaged. ExrDecodeTests checks what the undamaged files decode to.</summary>
public class ExrHtj2kTests
{
    private static readonly byte[] Rgb = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "exr", "htj2k32-rgb.exr"));

    [Theory]
    [InlineData("magic")]
    [InlineData("header-length")]
    [InlineData("channel-count")]
    [InlineData("map-repeats")]
    [InlineData("map-past-end")]
    [InlineData("no-codestream")]
    [InlineData("cut-codestream")]
    [InlineData("image-width")]
    [InlineData("sample-depth")]
    [InlineData("nlt-type")]
    public void RefusesDamagedBlocks(string damage)
    {
        byte[] file = (byte[])Rgb.Clone();

        // The first block: its size, then HT, a header length of 8, 3 channels and their map.
        int block = file.AsSpan().IndexOf("HT\0\0\0\u0008\0\u0003"u8);
        Span<byte> size = file.AsSpan(block - 4, 4);
        Span<byte> data = file.AsSpan(block);
        int codestream = 14;
        int nlt = data.IndexOf(new byte[] { 0xFF, 0x76, 0, 6 });
        switch (damage)
        {
            case "magic":
                data[0] = (byte)'X';
                break;
            case "header-length":
                data[2] = 0xFF;
                break;
            case "channel-count":
                data[7] = 2;
                break;
            case "map-repeats":
                data[11] = data[9];
                break;
            case "map-past-end":
                data[9] = 3;
                break;
            case "no-codestream":
                BinaryPrimitives.WriteInt32LittleEndian(size, codestream);
                break;
            case "cut-codestream":
                BinaryPrimitives.WriteInt32LittleEndian(size, BinaryPrimitives.ReadInt32LittleEndian(size) / 2);
                break;
            case "image-width":
                data[codestream + 11]--;
                break;
            case "sample-depth":
                // SIZ's first Ssiz: signed 16 bits to signed 15.
                data[codestream + 42] = 0x8E;
                break;
            default:
                data[nlt + 7] = 4;
                break;
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    /// <summary>The codestream's samples must be of the channel's type, here 16 bits against a float channel.</summary>
    [Fact]
    public void RefusesSamplesOfAnotherTypeThanTheChannel()
    {
        byte[] file = (byte[])Rgb.Clone();
        int type = file.AsSpan().IndexOf("G\0\u0001\0\0\0"u8) + 2;
        file[type] = (byte)ExrPixelType.Float;

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    /// <summary>Samples of 32 bits are read inside an OpenEXR block only; JPEG 2000 files stop at 30.</summary>
    [Fact]
    public void RefusesA32BitCodestreamOnItsOwn()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "exr", "htj2k32-uint.exr"));
        int block = file.AsSpan().IndexOf("HT\0\0\0\u0004\0\u0001"u8);
        int size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(block - 4));

        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => Raster.Load(file.AsSpan(block + 10, size - 10).ToArray()).Dispose());
        Assert.Contains("30 bits", e.Message);
    }

    /// <summary>The NLT marker is read inside an OpenEXR block only.</summary>
    [Fact]
    public void RefusesTheSameCodestreamOnItsOwn()
    {
        int block = Rgb.AsSpan().IndexOf("HT\0\0\0\u0008\0\u0003"u8);
        int size = BinaryPrimitives.ReadInt32LittleEndian(Rgb.AsSpan(block - 4));

        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(Rgb.AsSpan(block + 14, size - 14).ToArray()).Dispose());
    }
}
