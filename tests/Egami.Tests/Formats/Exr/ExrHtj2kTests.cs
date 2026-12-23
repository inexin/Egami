using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Exr;

namespace Egami.Tests.Formats.Exr;

/// <summary>HTJ2K and LJ2K blocks OpenEXR wrote, damaged. ExrDecodeTests checks what the undamaged files decode to.</summary>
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
    [InlineData("version")]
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
            case "version":
                // HL is LJ2K's header only.
                data[1] = (byte)'L';
                break;
            default:
                data[nlt + 7] = 4;
                break;
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("padded-width")]
    [InlineData("table-points")]
    [InlineData("table-bits")]
    [InlineData("table-range")]
    [InlineData("table-depth")]
    [InlineData("table-reversible")]
    public void RefusesDamagedLj2kBlocks(string damage)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "exr", "lj2k-rgb.exr"));
        Span<byte> data = file.AsSpan(file.AsSpan().IndexOf("HL\0\0\0\u0008\0\u0003"u8));
        const int Codestream = 14;

        // The first NLT marker: length 1043, then Cnlt, BDnlt, Tnlt, points less one, both ends, the bits and the points.
        int nlt = data.IndexOf(new byte[] { 0xFF, 0x76, 0x04, 0x13 });
        switch (damage)
        {
            case "magic":
                data[1] = (byte)'Q';
                break;
            case "padded-width":
                data[Codestream + 11]--;
                break;
            case "table-points":
                data[nlt + 9]++;
                break;
            case "table-bits":
                data[nlt + 18] = 8;
                break;
            case "table-range":
                data.Slice(nlt + 10, 4).Fill(0xFF);
                break;
            case "table-depth":
                data[nlt + 6] = 0x8E;
                break;
            default:
                // COD's last byte: the reversible wavelet, which cannot undo the table.
                data[data.IndexOf(new byte[] { 0xFF, 0x52 }) + 13] = 1;
                break;
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    /// <summary>LJ2K pads its codestreams, 91 x 75 to 97 x 97 here: the limits are the picture's, not the padded one's.</summary>
    [Fact]
    public void LoadsLj2kAtThePicturesOwnLimits()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "exr", "lj2k-rgb.exr"));
        ExrReaderOptions options = new() { Recovery = RecoveryMode.Strict };
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxWidth = 91, MaxHeight = 75, MaxPixels = 91 * 75 } };

        using Raster raster = Raster.Load(file, context, options);

        Assert.Equal((91, 75), (raster.Width, raster.Height));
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
