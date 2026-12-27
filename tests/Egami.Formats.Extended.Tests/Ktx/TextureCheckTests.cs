using System.Buffers.Binary;
using System.IO.Compression;

using Egami.Formats.Extended.Dds;
using Egami.Formats.Extended.Ktx;
using Egami.Formats.Extended.Tests.Dds;
using Egami.Formats.Extended.Textures;
using Egami.Formats.Extended.Textures.Blocks;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Ktx;

/// <summary>KTX and texture checks: transfer functions, swizzles, level sizes, GL formats and partial layouts.</summary>
public class TextureCheckTests
{
    private static EgamiContext Context => TestImages.Context;

    private static EgamiContext Small => Context with { Limits = new SafetyLimits { MaxTotalBytes = 16 << 20 } };

    [Theory]
    [InlineData(KtxTextureFormat.R16)]
    [InlineData(KtxTextureFormat.Rgba16)]
    [InlineData(KtxTextureFormat.RgbaF16)]
    [InlineData(KtxTextureFormat.Bgr565)]
    public void KeepsAnSrgbRasterSrgbInFormatsWithoutAnSrgbForm(KtxTextureFormat format)
    {
        using Raster<Rgba16> raster = Raster.Create<Rgba16>(2, 2, new Rgba16(30000, 30000, 30000, 30000));
        using MemoryStream saved = new();
        raster.Save(saved, Ktx2Format.Info, new Ktx2WriterOptions { Format = format });
        byte[] file = saved.ToArray();
        int dfd = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(48));
        Assert.Equal(2, file[dfd + 14]);
        using Raster loaded = Raster.Load(file, Context);
        Assert.Equal(ColorSpaceHint.Srgb, loaded.Metadata.ColorSpace);

        // The alpha sample says it stays linear.
        int samples = (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(dfd + 10)) - 24) / 16;
        for (int i = 0; i < samples; i++)
        {
            byte channel = file[dfd + 28 + (16 * i) + 3];
            Assert.True((channel & 0xF) != 0xF || (channel & 0x10) != 0);
        }
    }

    [Theory]
    [InlineData(KtxTextureFormat.Bc4)]
    [InlineData(KtxTextureFormat.Bc5)]
    [InlineData(KtxTextureFormat.EacRg11)]
    public void LeavesUntaggedBlocksOfDataLinear(KtxTextureFormat format)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4, new Rgba8(128, 128, 255, 255));
        using MemoryStream saved = new();
        raster.Save(saved, Ktx2Format.Info, new Ktx2WriterOptions { Format = format });
        byte[] file = saved.ToArray();
        Assert.Equal(1, file[BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(48)) + 14]);
    }

    [Fact]
    public void KeepsALinearRasterLinear()
    {
        using Raster<Rgba16> raster = Raster.Create<Rgba16>(2, 2);
        raster.Metadata.ColorSpace = ColorSpaceHint.Linear;
        using MemoryStream saved = new();
        raster.Save(saved, Ktx2Format.Info);
        byte[] file = saved.ToArray();
        Assert.Equal(1, file[BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(48)) + 14]);
    }

    [Theory]
    [InlineData(16, "rrrg")]
    [InlineData(9, "000r")]
    [InlineData(9, "111r")]
    public void ResavesASwizzledLuminanceAlphaTextureWithItsAlpha(int vk, string swizzle)
    {
        byte[] data = vk == 16 ? [200, 60] : [60];
        using Raster source = Raster.Load(KtxFiles.Ktx2(vk, 1, 1, [data], keyValues: [("KTXswizzle", swizzle)]), Context);
        using MemoryStream saved = new();
        source.Save(saved, Ktx2Format.Info, new Ktx2WriterOptions { MipLevels = 1 });
        using Raster back = Raster.Load(saved.ToArray(), Context);
        Assert.Equal(KtxFiles.Floats(source), KtxFiles.Floats(back));
    }

    [Theory]
    [InlineData(16, "rrrg", true)]
    [InlineData(9, "rrr1", false)]
    public void ResavesInTheSameFormatWhereItHoldsThePixels(int vk, string swizzle, bool keepStored)
    {
        byte[] data = vk == 16 ? [200, 60] : [60];
        byte[] file = KtxFiles.Ktx2(vk, 1, 1, [data], keyValues: [("KTXswizzle", swizzle)]);
        using Raster source = Raster.Load(file, Context, new KtxReaderOptions { KeepStoredLayout = keepStored });
        using MemoryStream saved = new();
        source.Save(saved, Ktx2Format.Info, new Ktx2WriterOptions { MipLevels = 1 });
        Assert.Equal(vk, BinaryPrimitives.ReadInt32LittleEndian(saved.ToArray().AsSpan(12)) switch { 15 => 9, 22 => 16, var v => v });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ComparesASupercompressedLevelsStatedSizeWithItsImages(int scheme)
    {
        byte[] file = KtxFiles.Ktx2(37, 1, 1, [Pack(scheme, [1, 2, 3, 4])], scheme: scheme, uncompressed: [2_000_000_000]);
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, Small, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Small);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ktx2.LevelSizeWrong");
        Assert.Equal(new Rgba8(1, 2, 3, 4), raster.Row(0)[0]);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void DoesNotRentTheCompressedSizeAFileCannotHold(int scheme)
    {
        byte[] file = KtxFiles.Ktx2(37, 1, 1, [Pack(scheme, [1, 2, 3, 4])], scheme: scheme, uncompressed: [4]);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(88), 2_000_000_000);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Small);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ktx2.LevelDamaged");
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, Small, new ReaderOptions { Recovery = RecoveryMode.Strict }));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ReportsALevelThatInflatesToNothing(int scheme)
    {
        byte[] file = KtxFiles.Ktx2(37, 1, 1, [[]], scheme: scheme, uncompressed: [4]);
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Context);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ktx2.LevelShort");
    }

    [Theory]
    [InlineData(0x8059, 0x80E1, 0x8368, 4, new byte[] { 0x00, 0x00, 0xF0, 0xFF })]
    [InlineData(0x8059, 0x1908, 0x8368, 4, new byte[] { 0xFF, 0x03, 0x00, 0xC0 })]
    public void ReadsRgb10A2InBothChannelOrders(int glInternal, int glFormat, int glType, int typeSize, byte[] data)
    {
        using Raster<Rgba16> raster = Raster.Load<Rgba16>(KtxFiles.Ktx1(glType, typeSize, glFormat, glInternal, 1, 1, [data]), Context);
        Assert.Equal(new Rgba16(65535, 0, 0, 65535), raster.Row(0)[0]);
    }

    [Theory]
    [InlineData(0x805B, 0x80E1, 0x1403)] // RGBA16 as BGRA
    [InlineData(0x1908, 0x80E1, 0x1403)] // unsized BGRA, 16 bits
    [InlineData(0x1907, 0x80E0, 0x140B)] // unsized BGR, half
    [InlineData(0x881A, 0x80E1, 0x140B)] // RGBA16F as BGRA
    [InlineData(0x8814, 0x80E1, 0x1406)] // RGBA32F as BGRA
    [InlineData(0x8059, 0x80E1, 0x8036)] // RGB10_A2 as BGRA, another packing
    [InlineData(0x8059, 0x1908, 0x8036)]
    [InlineData(0x8D62, 0x80E0, 0x8363)] // RGB565 as BGR
    public void RefusesOrdersAndTypesItDoesNotMap(int glInternal, int glFormat, int glType)
    {
        byte[] file = KtxFiles.Ktx1(glType, 2, glFormat, glInternal, 1, 1, [new byte[16]]);
        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(file, Context));
    }

    [Theory]
    [InlineData(0x8058, 0x80E1, 0x1401)]
    [InlineData(0x8051, 0x80E0, 0x1401)]
    [InlineData(0x1908, 0x80E1, 0x1401)]
    [InlineData(0x8056, 0x80E1, 0x8365)]
    [InlineData(0x8057, 0x80E1, 0x8366)]
    public void StillReadsTheBgrOrdersItMaps(int glInternal, int glFormat, int glType)
    {
        using Raster raster = Raster.Load(KtxFiles.Ktx1(glType, glType == 0x1401 ? 1 : 2, glFormat, glInternal, 1, 1, [new byte[4]]), Context);
        Assert.Equal(1, raster.Width);
    }

    [Fact]
    public void LoadsAVolumeWithMipsBack()
    {
        List<Raster> slices = [.. Enumerable.Range(0, 4).Select(i => (Raster)Raster.Create<Gray8>(2, 2, new Gray8((byte)(i * 40))))];
        using Texture made = Texture.FromSlices(slices);
        List<byte> data = [];
        for (int m = 0; m < 3; m++)
        {
            int side = Math.Max(1, 2 >> m);
            for (int s = 0; s < 4 >> m; s++)
            {
                data.AddRange(Enumerable.Repeat((byte)((m * 10) + s), side * side));
            }
        }

        using Texture texture = Texture.Load(DdsFiles.Dx10(2, 2, 61, data.ToArray(), mips: 3, dimension: 4, depth: 4), Context);
        Assert.Equal((4, 3), (texture.Depth, texture.MipLevels));
        for (int m = 0; m < 3; m++)
        {
            for (int s = 0; s < texture.MipDepth(m); s++)
            {
                using Raster<Gray8> image = texture.GetImage(m, slice: s).As<Gray8>();
                Assert.Equal((m * 10) + s, image.Row(0)[0].L);
            }
        }

        using MemoryStream saved = new();
        texture.Save(saved, DdsFormat.Info);
        using Texture back = Texture.Load(saved.ToArray(), Context);
        Assert.Equal((4, 3), (back.Depth, back.MipLevels));
    }

    [Fact]
    public void LoadsAPartialCubeMapAsLayers()
    {
        // +X and -X only.
        byte[] file = DdsFiles.Masks(1, 1, DdsFiles.Luminance, 8, 0xFF, 0, 0, 0, [7, 9], caps2: 0x200 | 0x400 | 0x800);
        using Texture texture = Texture.Load(file, Context);
        Assert.Equal((false, 2, 1), (texture.IsCube, texture.Layers, texture.Faces));
        using Raster<Gray8> second = texture.GetImage(layer: 1).As<Gray8>();
        Assert.Equal(9, second.Row(0)[0].L);
        Assert.Contains(texture.GetImage().Metadata.Warnings, w => w.Id == "Dds.FacesMissing");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void KeepsBc3ColourInTheFourColourFamily(int effort)
    {
        byte[] pixels = new byte[64];
        byte[] block = new byte[16];
        for (int low = 90; low < 130; low++)
        {
            for (int gap = 1; gap <= 4; gap++)
            {
                for (int i = 0; i < 16; i++)
                {
                    byte v = (byte)(i < 8 ? low : low + gap);
                    pixels[i * 4] = pixels[(i * 4) + 1] = pixels[(i * 4) + 2] = v;
                    pixels[(i * 4) + 3] = 255;
                }

                Bc1To5Encoder.EncodeBc3(pixels, block, effort);
                ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(8));
                ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(10));
                Assert.True(c0 >= c1, $"Grey {low} and {low + gap}: endpoints {c0} and {c1}.");
            }
        }
    }

    [Fact]
    public void RefusesAnEtc1sImageSetTooLargeToEncode()
    {
        // Six 8192 x 8192 images with alpha are 50 million blocks; refused before anything is allocated for them.
        Etc1sImage[] images = [.. Enumerable.Range(0, 6).Select(_ => new Etc1sImage([], 8192, 8192, 0))];
        Assert.Throws<ArgumentException>(() => Etc1sEncoder.Encode(images, alpha: true, quality: 1, effort: 0));
    }

    private static byte[] Pack(int scheme, byte[] data)
    {
        if (scheme == 3)
        {
            using MemoryStream zlib = new();
            using (ZLibStream z = new(zlib, CompressionLevel.Optimal, leaveOpen: true))
            {
                z.Write(data);
            }

            return zlib.ToArray();
        }

        byte[] packed = new byte[Compression.Zstandard.MaxCompressedLength(data.Length)];
        return packed[..Compression.Zstandard.Compress(data, packed)];
    }
}
