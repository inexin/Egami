using System.Buffers.Binary;

using Egami.Formats.Extended.Dds;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Dds;

/// <summary>Swizzled DXT5 codes, premultiplied packed formats and the mips a re-save keeps.</summary>
public class DdsCheckTests
{
    private static EgamiContext Context => TestImages.Context;

    [Theory]
    [InlineData(4, 3)]
    [InlineData(1, 4)]
    public void ResavesA420FileOfOddSizeInItsPixelFormat(int width, int height)
    {
        using Raster source = Raster.Load(DdsFiles.Dx10(width, height, 103, new byte[64]), Context);
        using MemoryStream saved = new();

        source.Save(saved, DdsFormat.Info);

        using Raster back = Raster.Load(saved.ToArray(), Context);
        Assert.Equal((width, height), (back.Width, back.Height));
        Assert.NotEqual("NV12", Assert.IsType<DdsDetails>(back.Metadata.FormatDetails).FormatName);
    }

    // One BC3 block: every pixel decodes to (33, 130, 197) with alpha 77.
    private static byte[] Block()
    {
        byte[] block = [77, 77, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        ushort colour = (4 << 11) | (32 << 5) | 24;
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(8), colour);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(10), colour);
        return block;
    }

    [Theory]
    [InlineData("RXGB", 77, 130, 197)]
    [InlineData("xGBR", 77, 130, 197)]
    [InlineData("RxBG", 33, 77, 197)]
    [InlineData("RBxG", 33, 77, 130)]
    [InlineData("xRBG", 130, 77, 197)]
    [InlineData("RGxB", 33, 130, 77)]
    [InlineData("xGxR", 77, 130, 0)]
    [InlineData("A2D5", 77, 130, 0)]
    public void UndoesSwizzledDxt5FourCCs(string code, int r, int g, int b)
    {
        using Raster raster = Raster.Load(DdsFiles.FourCCFile(4, 4, code, Block()), Context);
        Raster<Rgb8> pixels = Assert.IsType<Raster<Rgb8>>(raster);
        Assert.Equal(new Rgb8((byte)r, (byte)g, (byte)b), pixels.Row(3)[3]);
        DdsDetails details = Assert.IsType<DdsDetails>(raster.Metadata.FormatDetails);
        Assert.Equal((code, 77), (details.FourCC, details.DxgiFormat));
    }

    [Theory]
    [InlineData("xGBR", 77, 130, 197)]
    [InlineData("RxBG", 33, 77, 197)]
    [InlineData("xGxR", 77, 130, 0)]
    public void UndoesSwizzlesNamedInTheBitCountOfADxt5File(string code, int r, int g, int b)
    {
        byte[] file = DdsFiles.FourCCFile(4, 4, "DXT5", Block());
        System.Text.Encoding.ASCII.GetBytes(code).CopyTo(file, 88);
        using Raster<Rgb8> pixels = Assert.IsType<Raster<Rgb8>>(Raster.Load(file, Context));
        Assert.Equal(new Rgb8((byte)r, (byte)g, (byte)b), pixels.Row(0)[0]);
    }

    [Fact]
    public void RebuildsZOfATwoChannelSwizzle()
    {
        using Raster<Rgb8> pixels = Raster.Load<Rgb8>(DdsFiles.FourCCFile(4, 4, "A2D5", Block()), Context, new DdsReaderOptions { ReconstructNormalZ = true });
        Assert.Equal((77, 130), (pixels.Row(0)[0].R, pixels.Row(0)[0].G));
        Assert.InRange(pixels.Row(0)[0].B, 230, 245);
    }

    [Fact]
    public void ResavesASwizzledTextureWithItsOwnMips()
    {
        // 4 x 4, 2 x 2 and 1 x 1: the stored mips hold swizzled channels, so a re-save makes new ones.
        byte[] file = DdsFiles.FourCCFile(4, 4, "xGBR", [.. Block(), .. Block(), .. Block()], mips: 3);
        using Raster raster = Raster.Load(file, Context);
        using MemoryStream saved = new();
        raster.Save(saved, DdsFormat.Info);
        using Raster<Rgba8> mip = Raster.Load<Rgba8>(saved.ToArray(), Context, new DdsReaderOptions { MipLevel = 1 });
        Assert.InRange(mip.Row(0)[0].R, 70, 84);
        Assert.InRange(mip.Row(0)[0].B, 190, 205);
        Assert.Equal(255, mip.Row(0)[0].A);
    }

    [Theory]
    [InlineData(86, 0b1_01000_00000_00000, typeof(Bgra5551))]
    [InlineData(115, 0x8400, typeof(Bgra4444))]
    [InlineData(191, 0x4008, typeof(Bgra4444))]
    public void UnpremultipliesPacked16BitFormats(int dxgi, int stored, Type type)
    {
        byte[] data = [(byte)stored, (byte)(stored >> 8)];
        using Raster raster = Raster.Load(DdsFiles.Dx10(1, 1, dxgi, data, alphaMode: 2), Context);
        Assert.Equal(type, raster.GetType().GenericTypeArguments[0]);
        using Raster<Rgba8> pixel = raster.As<Rgba8>();
        Rgba8 p = pixel.Row(0)[0];
        if (dxgi == 86)
        {
            // Alpha 1 leaves the colour as it is.
            Assert.Equal((66, 255), (p.R, p.A));
        }
        else
        {
            // Red 4 of 15 under alpha 8 of 15 is half of full.
            Assert.Equal((136, 136), (p.R, p.A));
        }
    }

    [Fact]
    public void UnpremultipliesRgb10A2()
    {
        byte[] data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 341u | (2u << 30));
        using Raster<Rgb10A2> raster = Assert.IsType<Raster<Rgb10A2>>(Raster.Load(DdsFiles.Dx10(1, 1, 24, data, alphaMode: 2), Context));
        Assert.Equal(512u | (2u << 30), raster.Row(0)[0].Value);
    }

    [Fact]
    public void ClearsTheColourOfTransparentPackedPixels()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(1, 1, new Rgba8(255, 0, 0, 100));
        using MemoryStream saved = new();
        raster.Save(saved, DdsFormat.Info, new DdsWriterOptions { Format = DdsTextureFormat.Bgra5551, PremultipliedAlpha = true });
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(saved.ToArray().AsSpan(148)));

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(DdsFiles.Dx10(1, 1, 86, [0x00, 0x7C], alphaMode: 2), Context);
        Assert.Equal(new Rgba8(0, 0, 0, 0), loaded.Row(0)[0]);
    }

    [Theory]
    [InlineData(DdsTextureFormat.Bgra4444, 0x8800)]
    [InlineData(DdsTextureFormat.Bgra5551, 0xFC00)]
    [InlineData(DdsTextureFormat.Rgb10A2, 682)]
    public void PremultipliesPackedFormats(DdsTextureFormat format, int expected)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(1, 1, new Rgba8(255, 0, 0, 160));
        using MemoryStream saved = new();
        raster.Save(saved, DdsFormat.Info, new DdsWriterOptions { Format = format, PremultipliedAlpha = true });
        ReadOnlySpan<byte> data = saved.ToArray().AsSpan(148);
        if (format == DdsTextureFormat.Rgb10A2)
        {
            Assert.Equal((uint)expected | (2u << 30), BinaryPrimitives.ReadUInt32LittleEndian(data));
        }
        else if (format == DdsTextureFormat.Bgra4444)
        {
            // Alpha 9 of 15, red 15 x 9 / 15.
            Assert.Equal(0x9900, BinaryPrimitives.ReadUInt16LittleEndian(data));
        }
        else
        {
            // Alpha 1: the colour stays.
            Assert.Equal(expected, BinaryPrimitives.ReadUInt16LittleEndian(data));
        }
    }

    [Fact]
    public void MakesNewMipsAfterPixelsWereEditedInPlace()
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(16, 16, new Rgba8(0, 0, 255, 255));
        using MemoryStream first = new();
        source.Save(first, DdsFormat.Info);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(first.ToArray(), Context);

        // A write through the rows, which no operation sees, as a canvas draws.
        for (int y = 0; y < raster.Height; y++)
        {
            raster.Row(y).Fill(new Rgba8(255, 0, 0, 255));
        }

        using MemoryStream saved = new();
        raster.Save(saved, DdsFormat.Info);
        using Raster<Rgba8> mip = Raster.Load<Rgba8>(saved.ToArray(), Context, new DdsReaderOptions { MipLevel = 2 });
        Assert.Equal(new Rgba8(255, 0, 0, 255), mip.Row(0)[0]);
    }

    [Fact]
    public void KeepsTheFilesMipsForAnUntouchedRasterOfAWiderType()
    {
        // BC5 loads as Rgb8; a load as Rgba8 holds the same pixels, so the file's own mips (all of one odd value) stay.
        byte[] block = [200, 200, 0, 0, 0, 0, 0, 0, 100, 100, 0, 0, 0, 0, 0, 0];
        byte[] odd = [10, 10, 0, 0, 0, 0, 0, 0, 20, 20, 0, 0, 0, 0, 0, 0];
        byte[] file = DdsFiles.Dx10(4, 4, 83, [.. block, .. odd, .. odd], mips: 3);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Context);
        using MemoryStream saved = new();
        raster.Save(saved, DdsFormat.Info);
        Assert.Equal(file[^32..], saved.ToArray()[^32..]);
    }
}
