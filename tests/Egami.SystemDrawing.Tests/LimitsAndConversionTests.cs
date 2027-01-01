using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.SystemDrawing.Internal;

namespace Egami.SystemDrawing.Tests;

/// <summary>Area checks, memory limits on what a file may make Egami hold, and conversions between pixel formats.</summary>
public class LimitsAndConversionTests
{
    [Theory]
    [InlineData(1, 0, int.MaxValue, 1)]
    [InlineData(3, 3, int.MaxValue, 1)]
    public void AnAreaWiderThanTheBitmapIsRefused(int x, int y, int width, int height)
    {
        using Bitmap b = new(4, 4);
        Rectangle area = new(x, y, width, height);
        Assert.Throws<ArgumentException>(() => b.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb));
        Assert.Throws<ExternalException>(() => b.Clone(area, PixelFormat.Format32bppArgb));
    }

    [Fact]
    public void AnAreaTallerThanTheBitmapIsNotLocked()
    {
        // Only LockBits in the bitmap's own format: it copies nothing, so a wrong acceptance fails here and harms nothing.
        using Bitmap b = new(4, 4);
        Assert.Throws<ArgumentException>(() => b.LockBits(new Rectangle(0, 1, 1, int.MaxValue), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb));
    }

    [Fact]
    public void TiffPropertyValuesAreHeldWithinTheFileSizeAndTheMetadataLimit()
    {
        // A 1x1 TIFF whose 100 extra entries, all of one tag, each name the same 1 MB of the file.
        const int Size = 1 << 20;
        List<(int Tag, int Type, int Count, int Value)> entries =
            [(256, 3, 1, 1), (257, 3, 1, 1), (258, 3, 1, 8), (259, 3, 1, 1), (262, 3, 1, 1), (273, 4, 1, 8), (277, 3, 1, 1), (278, 3, 1, 1), (279, 4, 1, 1)];
        for (int i = 0; i < 100; i++)
        {
            entries.Add((40000, 7, Size, 8));
        }

        entries.Add((50000, 3, 1, 7));
        byte[] file = new byte[8 + Size + 2 + (entries.Count * 12) + 4];
        "II"u8.CopyTo(file);
        file[2] = 42;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 8 + Size);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8 + Size), (ushort)entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            Span<byte> entry = file.AsSpan(8 + Size + 2 + (i * 12));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)entries[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)entries[i].Type);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], entries[i].Count);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], entries[i].Value);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Image image = Image.FromStream(new MemoryStream(file));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        int[] ids = image.PropertyIdList;
        Assert.Contains(40000, ids);
        Assert.Contains(50000, ids);
        Assert.InRange(ids.Count(id => id == 40000), 1, 17);
        Assert.True(allocated < 60L << 20, $"{allocated} bytes allocated");
    }

    [Fact]
    public void AJpegWithAFillByteBeforeItsScanLoads()
    {
        byte[] jpeg = SmallJpeg();
        int scan = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        List<byte> padded = [.. jpeg[..scan], 0xFF, .. jpeg[scan..]];

        // Bytes after the picture, where a reader that takes the fill byte for the marker would land: a cut-off 16-bit table.
        int target = scan + 2 + 0xDA00;
        padded.AddRange(new byte[target - padded.Count]);
        padded.AddRange([0xFF, 0xDB, 0x00, 0x04, 0x10, 0x01]);
        using Image image = Image.FromStream(new MemoryStream([.. padded]));
        Assert.Equal(16, image.Width);
        Assert.Contains(0x5090, image.PropertyIdList);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x10)]
    public void ACutOffQuantizationTableIsLeftOut(byte precisionAndId)
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x04, precisionAndId, 0x01];
        Assert.Empty(Codecs.QuantizationTables(jpeg));
    }

    [Fact]
    public void GzipDataThatIsNotAMetafileIsRefusedFromItsFirstBytes()
    {
        byte[] data = Gzip(new byte[32 << 20]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ArgumentException>(() => Image.FromStream(new MemoryStream(data)));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 8 << 20, $"{allocated} bytes allocated");
    }

    [Fact]
    public void ACompressedMetafileLargerThanTheLimitIsRefused()
    {
        // An EMF with zeros after its end record.
        byte[] data = [.. MetafileRecording.Empty, .. new byte[1 << 20]];
        byte[] zipped = Gzip(data);
        Assert.Equal(data.Length, MetafileScan.Read(zipped, data.Length).Data.Length);
        Assert.Throws<ExternalException>(() => MetafileScan.Read(zipped, data.Length - 1));
        using Image image = Image.FromStream(new MemoryStream(zipped));
        Assert.IsType<Metafile>(image);
    }

    [Theory]
    [InlineData(new byte[] { 0x1F, 0x8B, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF })]
    public void BrokenGzipDataIsNotAnImage(byte[] data)
    {
        Assert.Throws<ArgumentException>(() => Image.FromStream(new MemoryStream(data)));
        Assert.Throws<ArgumentException>(() => new Bitmap(new MemoryStream(data)));
        Assert.Throws<ExternalException>(() => new Metafile(new MemoryStream(data)));
    }

    [Theory]
    [InlineData(PixelFormat.Format1bppIndexed)]
    [InlineData(PixelFormat.Format4bppIndexed)]
    public void SavingAFewColorsAsGifKeepsThem(PixelFormat format)
    {
        // As GDI+: the colors are mapped into the 8-bit halftone palette, which has these exactly.
        using Bitmap b = Indexed(format, [Color.FromArgb(128, 0, 0), Color.FromArgb(255, 255, 0)], [0, 1]);
        using Image saved = SaveAndLoad(b, ImageFormat.Gif);
        AssertColors(saved, 0xFF800000, 0xFFFFFF00);
    }

    [Theory]
    [InlineData(1L, 0xFF000000, 0xFF000000, 0xFF000000, 0xFFFFFFFF)]
    [InlineData(4L, 0xFF000000, 0xFF808080, 0xFF808080, 0xFF808080)]
    [InlineData(8L, 0xFF000000, 0xFF646464, 0xFF7F7F7F, 0xFF808080)] // The same depth keeps the bitmap's own palette.
    public void SavingAGrayBitmapAtAnotherTiffDepthMapsItsColors(long depth, uint first, uint second, uint third, uint fourth)
    {
        using Bitmap b = GrayRamp([0, 100, 127, 128]);
        using Image saved = SaveAsTiff(b, (Encoder.ColorDepth, depth));
        AssertColors(saved, first, second, third, fourth);
    }

    [Fact]
    public void SavingAGrayBitmapAsCcittGivesBlackAndWhiteByBrightness()
    {
        using Bitmap b = GrayRamp([1, 254, 127, 128]);
        using Image saved = SaveAsTiff(b, (Encoder.Compression, (long)EncoderValue.CompressionCCITT4));
        AssertColors(saved, 0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF);
    }

    [Theory]
    [InlineData(4L)]
    [InlineData(8L)]
    public void SavingBlackAndWhiteAtAnotherTiffDepthKeepsThem(long depth)
    {
        using Bitmap b = Indexed(PixelFormat.Format1bppIndexed, null, [0, 1]);
        using Image saved = SaveAsTiff(b, (Encoder.ColorDepth, depth));
        AssertColors(saved, 0xFF000000, 0xFFFFFFFF);
    }

    [Theory]
    [InlineData(PixelFormat.Format48bppRgb)]
    [InlineData(PixelFormat.Format64bppArgb)]
    [InlineData(PixelFormat.Format64bppPArgb)]
    public void SixteenBitGrayDoesNotConvertToOrFromTheLinearFormats(PixelFormat linear)
    {
        // GDI+ refuses these, with these exceptions.
        Rectangle all = new(0, 0, 4, 1);
        using Bitmap gray = new(4, 1, PixelFormat.Format16bppGrayScale);
        Assert.Throws<ExternalException>(() => gray.Clone(all, linear));
        Assert.Throws<ArgumentException>(() => gray.ConvertFormat(linear));
        using Bitmap other = new(4, 1, linear);
        Assert.Throws<ArgumentException>(() => other.ConvertFormat(PixelFormat.Format16bppGrayScale));
        Assert.Throws<ArgumentException>(() => other.ConvertFormat(PixelFormat.Format16bppGrayScale, DitherType.None));
    }

    [Fact]
    public void NoColorFormatConvertsToSixteenBitGray()
    {
        using Bitmap b = new(4, 1, PixelFormat.Format32bppArgb);
        Assert.Throws<ArgumentException>(() => b.ConvertFormat(PixelFormat.Format16bppGrayScale));
        Assert.Throws<ArgumentException>(() => b.ConvertFormat(PixelFormat.Format16bppGrayScale, DitherType.None));
        using Bitmap gray = new(4, 1, PixelFormat.Format16bppGrayScale);
        gray.ConvertFormat(PixelFormat.Format16bppGrayScale);
        gray.ConvertFormat(PixelFormat.Format16bppGrayScale, DitherType.None);
        Assert.Equal(PixelFormat.Format16bppGrayScale, gray.PixelFormat);
    }

    private static byte[] Gzip(byte[] data)
    {
        MemoryStream zipped = new();
        using (GZipStream zip = new(zipped, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(data);
        }

        return zipped.ToArray();
    }

    private static byte[] SmallJpeg()
    {
        using Bitmap b = new(16, 16);
        using MemoryStream jpeg = new();
        b.Save(jpeg, ImageFormat.Jpeg);
        return jpeg.ToArray();
    }

    // One row of eight pixels whose indices repeat the given ones; a null palette keeps the format's own.
    private static Bitmap Indexed(PixelFormat format, Color[]? colors, byte[] indices)
    {
        Bitmap b = new(8, 1, format);
        if (colors is not null)
        {
            ColorPalette palette = b.Palette;
            colors.CopyTo(palette.Entries, 0);
            b.Palette = palette;
        }

        BitmapData data = b.LockBits(new Rectangle(0, 0, 8, 1), ImageLockMode.WriteOnly, format);
        int bits = Image.GetPixelFormatSize(format);
        byte[] row = new byte[bits];
        for (int x = 0; x < 8; x++)
        {
            row[x * bits / 8] |= (byte)(indices[x % indices.Length] << (8 - bits - (x * bits % 8)));
        }

        Marshal.Copy(row, 0, data.Scan0, row.Length);
        b.UnlockBits(data);
        return b;
    }

    private static Bitmap GrayRamp(byte[] indices)
    {
        Color[] grays = [.. Enumerable.Range(0, 256).Select(i => Color.FromArgb(i, i, i))];
        return Indexed(PixelFormat.Format8bppIndexed, grays, indices);
    }

    private static Image SaveAndLoad(Bitmap b, ImageFormat format)
    {
        MemoryStream stream = new();
        b.Save(stream, format);
        stream.Position = 0;
        return Image.FromStream(stream);
    }

    private static Image SaveAsTiff(Bitmap b, (Encoder Setting, long Value) setting)
    {
        using EncoderParameters parameters = new(1);
        parameters.Param[0] = new EncoderParameter(setting.Setting, setting.Value);
        MemoryStream stream = new();
        b.Save(stream, ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Tiff.Guid), parameters);
        stream.Position = 0;
        return Image.FromStream(stream);
    }

    private static void AssertColors(Image image, params uint[] expected)
    {
        Bitmap b = (Bitmap)image;
        for (int x = 0; x < expected.Length; x++)
        {
            Assert.Equal((x, expected[x]), (x, (uint)b.GetPixel(x, 0).ToArgb()));
        }
    }
}
