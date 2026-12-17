using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Gif;
using Egami.Formats.Ico;
using Egami.Formats.Png;
using Egami.Formats.Psd;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;
using Egami.Tests.Formats.Png;

namespace Egami.Tests.Quantization;

/// <summary>Palette indices as files store them: <see cref="IndexedImage.Load(Stream, EgamiContext?, ReaderOptions?)"/> and <see cref="IndexedAnimation"/>.</summary>
public class IndexedLoadTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    public static TheoryData<string> Files() =>
    [
        .. Directory.EnumerateFiles(Images, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".png" or ".gif" or ".apng" or ".bmp" or ".tga" or ".tif" or ".tiff" or ".ico" or ".cur" or ".psd")
            .Select(f => Path.GetRelativePath(Images, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("fuzz/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Every file of a format with palettes, whole and cut at three places: an indexed load succeeds exactly when the file has a palette, and
    /// its colors are Load's pixels, with the same warnings.
    /// </summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void ColorsAreThoseOfLoad(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        foreach (int length in (int[])[file.Length, file.Length * 3 / 4, file.Length / 2, file.Length / 4])
        {
            byte[] data = file.AsSpan(0, length).ToArray();
            using Raster<Rgba8>? loaded = TryLoad(data);
            if (loaded is null)
            {
                continue;
            }

            bool indexed = IsPalette(data);
            if (!indexed)
            {
                Assert.Throws<NotSupportedException>(() => IndexedImage.Load(data));
                continue;
            }

            // An APNG whose default image is not a frame loads as its first frame, which IndexedImage does not.
            if (loaded.Metadata.FormatDetails is PngDetails { DefaultImageIsFrame: false })
            {
                continue;
            }

            using IndexedImage image = IndexedImage.Load(data);
            using Raster<Rgba8> colors = image.ToRaster();
            AssertSame(loaded, colors, $"{name} cut to {length}");
            if (length == file.Length)
            {
                Assert.Equal(loaded.Metadata.Warnings, image.Metadata.Warnings);
            }
        }
    }

    /// <summary>Every file's frames as stored: as many as Load gives, each inside the canvas with indices for its size.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void AnimationHasEveryFrame(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Images, name));
        using Raster<Rgba8>? loaded = TryLoad(data);
        if (loaded is null || Path.GetExtension(name) is not (".png" or ".gif" or ".apng") || !IsPalette(data))
        {
            return;
        }

        using IndexedAnimation animation = IndexedAnimation.Load(data);
        Assert.Equal(loaded.FrameCount, animation.Frames.Count);
        Assert.Equal((loaded.Width, loaded.Height), (animation.CanvasWidth, animation.CanvasHeight));
        Assert.Equal(loaded.Metadata.LoopCount, animation.LoopCount);
        for (int i = 0; i < animation.Frames.Count; i++)
        {
            IndexedAnimationFrame frame = animation.Frames[i];
            Assert.Equal(frame.Image.Width * frame.Image.Height, frame.Image.Indices.Length);
            if (animation.Frames.Count > 1)
            {
                Assert.Equal(loaded.Frames[i].Metadata.Delay, frame.Duration);
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(8, true)]
    public void PngKeepsIndicesAndPaletteAsStored(int depth, bool interlaced)
    {
        // Every entry the same color but one: the indices must still come back as written.
        int count = 1 << depth;
        byte[] palette = new byte[count * 3];
        palette[3] = 200;
        PngBuilder builder = new(19, 13, PngColorType.Palette, depth) { Palette = palette, Transparency = [255, 10], Interlaced = interlaced };
        for (int i = 0; i < builder.Samples.Length; i++)
        {
            builder.Samples[i] = (i * 7) % count;
        }

        byte[] file = builder.Build();
        using IndexedImage image = IndexedImage.Load(file);
        Assert.Equal(depth, image.BitsPerIndex);
        Assert.Equal(depth, Raster.Probe(file).BitsPerIndex);
        Assert.Equal(count, image.Palette.Count);
        Assert.Equal(new Rgba8(200, 0, 0, 10), image.Palette.Colors[1]);
        Assert.Null(image.Palette.TransparentIndex);
        Assert.Equal(builder.Samples.Select(s => (byte)s), image.Indices.ToArray());
    }

    [Fact]
    public void PngIndexPastThePaletteStaysAndWarns()
    {
        PngBuilder builder = new(4, 1, PngColorType.Palette, 8) { Palette = [1, 2, 3] };
        builder.Samples[2] = 9;
        byte[] file = builder.Build();

        using IndexedImage image = IndexedImage.Load(file);
        using Raster<Rgba8> colors = image.ToRaster();

        Assert.Equal((byte)9, image.Indices[2]);
        Assert.Equal(Rgba8.Black, colors.Frames[0].Row(0)[2]);
        Assert.Equal("Png.IndexOutOfRange", Assert.Single(image.Metadata.Warnings).Id);
        Assert.Throws<CorruptDataException>(() => IndexedImage.Load(file, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
    }

    [Fact]
    public void GifFramesKeepTheirOwnRectangleAndPalette()
    {
        byte[] file = Gif(
            [Rgb(10, 0, 0), Rgb(20, 0, 0)],
            new GifImage(0, 0, 2, 2, [], [0, 1, 1, 0], Transparent: 1),
            new GifImage(1, 1, 3, 1, [Rgb(0, 30, 0), Rgb(0, 40, 0), Rgb(0, 50, 0), Rgb(0, 60, 0)], [3, 2, 1]));

        using IndexedAnimation animation = IndexedAnimation.Load(file);

        Assert.Equal((4, 3, 2), (animation.CanvasWidth, animation.CanvasHeight, animation.GlobalPalette!.Count));
        Assert.Equal(1, animation.BackgroundIndex);
        IndexedAnimationFrame first = animation.Frames[0], second = animation.Frames[1];
        Assert.Equal((0, 0, 2, 2), (first.X, first.Y, first.Image.Width, first.Image.Height));
        Assert.Equal(1, first.Image.Palette.TransparentIndex);
        Assert.Equal(new Rgba8(20, 0, 0, 0), first.Image.Palette.Colors[1]);
        Assert.Equal((1, 1, 3, 1), (second.X, second.Y, second.Image.Width, second.Image.Height));
        Assert.Equal([3, 2, 1], second.Image.Indices.ToArray());
        Assert.Equal(4, second.Image.Palette.Count);
        Assert.Equal(2, second.Image.BitsPerIndex);
        Assert.Null(second.Image.Palette.TransparentIndex);

        using IndexedAnimation last = IndexedAnimation.Load(file, options: new ReaderOptions { Frames = ^1.. });
        Assert.Equal(1, Assert.Single(last.Frames).X);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    [InlineData(-1, 9)]
    public void GifFirstFrameFillsTheCanvas(int transparent, int background)
    {
        byte[] file = Gif([Rgb(10, 0, 0), Rgb(20, 0, 0)], new GifImage(1, 1, 2, 1, [], [0, 0], transparent));
        file[11] = (byte)background;

        using IndexedImage image = IndexedImage.Load(file);
        using Raster<Rgba8> colors = image.ToRaster();
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file);

        int outside = transparent >= 0 ? transparent : background < 2 ? background : 0;
        Assert.Equal((4, 3), (image.Width, image.Height));
        Assert.Equal([outside, outside, outside, outside], image.Row(0).ToArray().Select(i => (int)i));
        Assert.Equal([outside, 0, 0, outside], image.Row(1).ToArray().Select(i => (int)i));
        AssertSame(loaded, colors, "partial first frame");
    }

    [Fact]
    public void OtherImagesAreRefused()
    {
        using Raster<Rgba8> raster = Raster.Create(4, 4, Rgba8.Red);
        foreach (FormatInfo format in (FormatInfo[])[PngFormat.Info, Egami.Formats.Jpeg.JpegFormat.Info])
        {
            using MemoryStream stream = new();
            raster.Save(stream, format);
            NotSupportedException error = Assert.Throws<NotSupportedException>(() => IndexedImage.Load(stream.ToArray()));
            Assert.Contains("ToIndexed", error.Message, StringComparison.Ordinal);
            Assert.Throws<NotSupportedException>(() => IndexedAnimation.Load(stream.ToArray()));
            Assert.Null(Raster.Probe(stream.ToArray()).BitsPerIndex);
        }
    }

    [Fact]
    public void OptionsThatReshapeAreRefused()
    {
        byte[] file = Gif([Rgb(1, 2, 3), Rgb(4, 5, 6)], new GifImage(0, 0, 4, 3, [], new byte[12]));

        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(file, options: new ReaderOptions { MinimumSize = new Size(1, 1) }));
        Assert.Throws<NotSupportedException>(() => IndexedAnimation.Load(file, options: new ReaderOptions { Region = new Rect(0, 0, 1, 1) }));
        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(file, options: new ReaderOptions { Frames = 1.. }));
    }

    [Fact]
    public void LimitsApply()
    {
        byte[] file = Gif([Rgb(1, 2, 3), Rgb(4, 5, 6)], new GifImage(0, 0, 4, 3, [], new byte[12]), new GifImage(0, 0, 4, 3, [], new byte[12]));
        EgamiContext few = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 1 } };
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 20 } };

        Assert.Throws<LimitExceededException>(() => IndexedAnimation.Load(file, few));
        Assert.Throws<LimitExceededException>(() => IndexedAnimation.Load(file, small));
    }

    [Fact]
    public void ToIndexedSaysEightBitsAndTheImageCanBeDisposed()
    {
        using Raster<Rgba8> raster = Raster.Create(3, 2, Rgba8.Red);
        IndexedImage image = raster.ToIndexed();

        Assert.Equal(8, image.BitsPerIndex);
        Assert.Empty(image.Metadata.Warnings);
        using (Raster<Rgba8> colors = image.ToRaster())
        {
            Assert.Equal(Rgba8.Red, colors.Frames[0].Row(1)[2]);
        }

        image.Dispose();
        Assert.Throws<ObjectDisposedException>(() => image.Indices.Length);
        Assert.Throws<ObjectDisposedException>(image.ToRaster);
    }

    private static byte[] Rgb(byte r, byte g, byte b) => [r, g, b];

    private static bool IsPalette(byte[] data)
    {
        try
        {
            return Raster.Probe(data).BitsPerIndex is not null;
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException)
        {
            return false;
        }
    }

    /// <summary>A format's details give the palette an indexed load gives, without its alpha.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void DetailsHoldThePalette(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Images, name));
        using Raster<Rgba8>? loaded = TryLoad(data);
        if (loaded is null || !IsPalette(data))
        {
            return;
        }

        ReadOnlyMemory<Rgb8>? details = loaded.Metadata.FormatDetails switch
        {
            BmpDetails bmp => bmp.Palette,
            TgaDetails tga => tga.Palette,
            TiffDetails tiff => tiff.Palette,
            IcoDetails ico => ico.Palette,
            PsdDetails psd => psd.Palette,
            _ => default(ReadOnlyMemory<Rgb8>?),
        };
        if (details is not ReadOnlyMemory<Rgb8> palette)
        {
            return;
        }

        using IndexedImage image = IndexedImage.Load(data);
        Assert.Equal(image.Palette.Colors.Select(c => new Rgb8(c.R, c.G, c.B)), palette.ToArray().Take(image.Palette.Count));
    }

    [Fact]
    public void BmpRunsThatSkipPixelsShowThemBlack()
    {
        // 6 x 3, RLE8, bottom row first: two pixels, a delta of 1 right and 1 up, two pixels, end of bitmap.
        byte[] data = Bmp(6, 3, 8, 1, 2, [255, 0, 0, 0, 255, 0], [2, 1, 0, 2, 1, 1, 2, 1, 0, 1]);
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(data);
        using IndexedImage image = IndexedImage.Load(data);
        using Raster<Rgba8> colors = image.ToRaster();

        AssertSame(loaded, colors, "RLE with a delta");
        Assert.Equal([1, 1, 0, 0, 0, 0], image.Row(2).ToArray());
        Assert.Equal([0, 0, 0, 1, 1, 0], image.Row(1).ToArray());
        Assert.Equal(Rgba8.Black, colors.Frames[0].Row(0)[0]);
    }

    [Theory]
    [InlineData(false, 0x00)]
    [InlineData(false, 0x20)]
    [InlineData(false, 0x30)]
    [InlineData(true, 0x10)]
    public void TgaColorMapThatStartsLaterKeepsThePixelValues(bool rle, int origin)
    {
        // A map of 2 entries starting at 3; one pixel value below it.
        byte[] pixels = [3, 4, 1, 4, 4, 3];
        byte[] body = rle ? [0x82, 3, 0x02, 1, 4, 4] : pixels;
        byte[] data =
        [
            0, 1, (byte)(rle ? 9 : 1), 3, 0, 2, 0, 24, 0, 0, 0, 0, 3, 0, 2, 0, 8, (byte)origin,
            10, 20, 30, 40, 50, 60,
            .. body,
        ];
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(data, TgaFormat.Info);
        using IndexedImage image = IndexedImage.Load(data, TgaFormat.Info);
        using Raster<Rgba8> colors = image.ToRaster();

        AssertSame(loaded, colors, "TGA color map from 3");
        Assert.Equal(5, image.Palette.Count);
        Assert.Equal(Rgba8.Black, image.Palette.Colors[0]);
        Assert.Equal(new Rgba8(30, 20, 10, 255), image.Palette.Colors[3]);
        Assert.Contains(image.Metadata.Warnings, w => w.Id == "Tga.IndexOutOfRange");
        Assert.Equal(loaded.Metadata.Warnings, image.Metadata.Warnings);
    }

    /// <summary>A bottom-up BMP with a BITMAPINFOHEADER, a BGR0 color table and the given pixel data.</summary>
    private static byte[] Bmp(int width, int height, int bits, int compression, int colors, byte[] bgr, byte[] pixels)
    {
        int offset = 14 + 40 + (colors * 4);
        byte[] data = new byte[offset + pixels.Length];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), offset);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        data[26] = 1;
        data[28] = (byte)bits;
        data[30] = (byte)compression;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(46), colors);
        for (int i = 0; i < colors; i++)
        {
            bgr.AsSpan(i * 3, 3).CopyTo(data.AsSpan(54 + (i * 4)));
        }

        pixels.CopyTo(data.AsSpan(offset));
        return data;
    }

    private static Raster<Rgba8>? TryLoad(byte[] data)
    {
        try
        {
            return Raster.Load<Rgba8>(data);
        }
        catch (Exception e) when (e is CorruptDataException or LimitExceededException or UnsupportedFormatException)
        {
            return null;
        }
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual, string what)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Frames[0].Row(y).SequenceEqual(actual.Frames[0].Row(y)), $"{what}: row {y} differs.");
        }
    }

    /// <summary>A 4 × 3 GIF with a 2-color global table; images are LZW-coded with a clear code before every pixel.</summary>
    private static byte[] Gif(byte[][] global, params GifImage[] images)
    {
        List<byte> file = [.. "GIF89a"u8, 4, 0, 3, 0, 0x80, 1, 0, .. global.SelectMany(c => c)];
        foreach (GifImage image in images)
        {
            file.AddRange([0x21, 0xF9, 4, (byte)(image.Transparent >= 0 ? 1 : 0), 5, 0, (byte)Math.Max(image.Transparent, 0), 0]);
            byte[] descriptor = new byte[10];
            descriptor[0] = 0x2C;
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(1), (ushort)image.X);
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(3), (ushort)image.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(5), (ushort)image.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor.AsSpan(7), (ushort)image.Height);
            descriptor[9] = image.Local.Length > 0 ? (byte)(0x80 | (int.Log2(image.Local.Length) - 1)) : (byte)0;
            file.AddRange(descriptor);
            file.AddRange(image.Local.SelectMany(c => c));

            // Minimum code size 2: clear is 4, end is 5, and every code is 3 bits while the table stays empty.
            List<byte> data = [];
            int bits = 0, filled = 0;
            foreach (int code in image.Indices.SelectMany(i => new[] { 4, (int)i }).Append(5))
            {
                bits |= code << filled;
                filled += 3;
                while (filled >= 8)
                {
                    data.Add((byte)bits);
                    bits >>= 8;
                    filled -= 8;
                }
            }

            if (filled > 0)
            {
                data.Add((byte)bits);
            }

            file.AddRange([2, (byte)data.Count, .. data, 0]);
        }

        file.Add(0x3B);
        return [.. file];
    }

    private sealed record GifImage(int X, int Y, int Width, int Height, byte[][] Local, byte[] Indices, int Transparent = -1);
}
