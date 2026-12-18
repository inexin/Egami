using Egami.Formats;
using Egami.Formats.Ani;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Pixels;
using Egami.Tests.Formats.Ani;
using Egami.Tests.Memory;

namespace Egami.Tests;

/// <summary>
/// Managed allocations must not grow with image size: pixel memory comes from the memory source and row buffers from pools,
/// so only a fixed handful of small objects per call reach the GC.
/// </summary>
[Trait("Category", AllocationMeter.Category)]
public class AllocationTests
{
    [Theory]
    [InlineData(PngColorType.Rgba, 8)]
    [InlineData(PngColorType.Gray, 2)]
    [InlineData(PngColorType.Palette, 4)]
    [InlineData(PngColorType.Rgb, 16)]
    public void PngSaveAndLoadAllocateTheSameForTenRowsAndThousands(PngColorType colorType, int depth)
    {
        AllocationMeter.SkipUnlessOnDemand();
        PngWriterOptions options = new() { ColorType = colorType, BitDepth = depth };
        using Raster<Rgba8> small = Raster.Create(300, 10, Rgba8.Red);
        using Raster<Rgba8> large = Raster.Create(300, 3000, Rgba8.Red);
        byte[] smallFile = Save(small, options);
        byte[] largeFile = Save(large, options);

        long saveSmall = Allocated(() => Save(small, options, Stream.Null));
        long saveLarge = Allocated(() => Save(large, options, Stream.Null));
        Assert.True(saveLarge - saveSmall < 1024, $"Saving 3,000 rows allocated {saveLarge:N0} bytes against {saveSmall:N0} for 10 rows.");

        long loadSmall = Allocated(() => Raster.Load(smallFile).Dispose());
        long loadLarge = Allocated(() => Raster.Load(largeFile).Dispose());
        Assert.True(loadLarge - loadSmall < 1024, $"Loading 3,000 rows allocated {loadLarge:N0} bytes against {loadSmall:N0} for 10 rows.");
    }

    [Theory]
    [InlineData("png", 4)]
    [InlineData("png", 8)]
    [InlineData("gif", 8)]
    [InlineData("bmp", 4)]
    [InlineData("bmp", 8)]
    [InlineData("tga", 8)]
    public void IndexedLoadAllocatesTheSameForTenRowsAndThousands(string format, int depth)
    {
        AllocationMeter.SkipUnlessOnDemand();
        byte[] File(int rows)
        {
            using Raster<Rgba8> raster = Raster.Create(300, rows, Rgba8.Red);
            using MemoryStream stream = new();
            if (format == "png")
            {
                raster.Save(stream, PngFormat.Info, new PngWriterOptions { ColorType = PngColorType.Palette, BitDepth = depth });
            }
            else if (format == "gif")
            {
                raster.Save(stream, Egami.Formats.Gif.GifFormat.Info);
            }
            else if (format == "bmp")
            {
                Egami.Formats.Bmp.BmpPixelFormat indexed = depth == 4 ? Egami.Formats.Bmp.BmpPixelFormat.Indexed4 : Egami.Formats.Bmp.BmpPixelFormat.Indexed8;
                raster.Save(stream, Egami.Formats.Bmp.BmpFormat.Info, new Egami.Formats.Bmp.BmpWriterOptions { PixelFormat = indexed });
            }
            else
            {
                raster.Save(stream, Egami.Formats.Tga.TgaFormat.Info, new Egami.Formats.Tga.TgaWriterOptions { PixelFormat = Egami.Formats.Tga.TgaPixelFormat.Indexed8 });
            }

            return stream.ToArray();
        }

        byte[] smallFile = File(10);
        byte[] largeFile = File(3000);

        // Warmed up, the pool holds the indices: what reaches the GC is the palette, the metadata and the reader's state.
        long small = Allocated(() => Egami.Quantization.IndexedImage.Load(smallFile).Dispose());
        long large = Allocated(() => Egami.Quantization.IndexedImage.Load(largeFile).Dispose());
        long pixels = Allocated(() => Raster.Load(largeFile).Dispose());
        Assert.True(large - small < 1024, $"Loading 3,000 rows of indices allocated {large:N0} bytes against {small:N0} for 10 rows.");
        Assert.True(large < pixels + 4096, $"Loading indices allocated {large:N0} bytes against {pixels:N0} for a raster.");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tga")]
    [InlineData("tif")]
    public void IndexedSaveAllocatesTheSameForTenRowsAndThousands(string extension)
    {
        AllocationMeter.SkipUnlessOnDemand();
        static Egami.Quantization.IndexedImage Make(int rows)
        {
            byte[] indices = new byte[300 * rows];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = (byte)(i % 13);
            }

            return Egami.Quantization.IndexedImage.Create(300, rows, Egami.Quantization.Palette.FromColors([.. Enumerable.Range(0, 13).Select(i => new Rgba8((byte)(i * 20), (byte)(255 - (i * 20)), (byte)i, 255))]), indices);
        }

        FormatInfo format = extension switch
        {
            "png" => PngFormat.Info,
            "gif" => Egami.Formats.Gif.GifFormat.Info,
            "bmp" => Egami.Formats.Bmp.BmpFormat.Info,
            "tga" => Egami.Formats.Tga.TgaFormat.Info,
            _ => TiffFormat.Info,
        };
        using Egami.Quantization.IndexedImage small = Make(10);
        using Egami.Quantization.IndexedImage large = Make(3000);

        // Warmed up, the pool holds the carrier rows and the encoder's buffers.
        long smallBytes = Allocated(() => small.Save(Stream.Null, format));
        long largeBytes = Allocated(() => large.Save(Stream.Null, format));
        using Raster<Gray8> grayLarge = Raster.Create<Gray8>(300, 3000);
        using Raster<Gray8> graySmall = Raster.Create<Gray8>(300, 10);
        long rasterSmall = Allocated(() => graySmall.Save(Stream.Null, format));
        long rasterLarge = Allocated(() => grayLarge.Save(Stream.Null, format));
        // A format's strip tables grow with the rows for any raster; the indices add nothing to them.
        long growth = Math.Max(0, rasterLarge - rasterSmall);
        Assert.True(largeBytes - smallBytes < growth + 4096, $"Saving 3,000 rows of indices allocated {largeBytes:N0} bytes against {smallBytes:N0} for 10 rows (a gray raster grows by {growth:N0}).");
    }

    [Fact]
    public void AniStepsThatRepeatAFrameAllocateLittleEach()
    {
        AllocationMeter.SkipUnlessOnDemand();
        byte[] cursor = AniBuilder.Cursor(1, new Point(4, 4), 48);
        AniBuilder few = new() { Sequence = [.. Enumerable.Repeat(0, 4)] };
        AniBuilder many = new() { Sequence = [.. Enumerable.Repeat(0, 64)] };
        few.Frames.Add(cursor);
        many.Frames.Add(cursor);
        byte[] fewFile = few.Build();
        byte[] manyFile = many.Build();

        // The frame is decoded once; each further step costs its frame's metadata, not a decode or a managed pixel buffer.
        long loadFew = Allocated(() => Raster.Load(fewFile).Dispose());
        long loadMany = Allocated(() => Raster.Load(manyFile).Dispose());
        Assert.True((loadMany - loadFew) / 60 < 1024, $"64 steps allocated {loadMany:N0} bytes against {loadFew:N0} for 4.");
    }

    [Fact]
    public void AniSaveOfStepsThatRepeatAFrameAllocatesLittleEach()
    {
        AllocationMeter.SkipUnlessOnDemand();
        using Raster<Rgba8> few = AniWriterTests.Animation(48, [.. Enumerable.Repeat(1, 4)], [.. Enumerable.Repeat(100, 4)], [.. Enumerable.Repeat(new Point(4, 4), 4)]);
        using Raster<Rgba8> many = AniWriterTests.Animation(48, [.. Enumerable.Repeat(1, 64)], [.. Enumerable.Repeat(100, 64)], [.. Enumerable.Repeat(new Point(4, 4), 64)]);

        // A repeated frame is compared, not encoded: each further step costs its rate and sequence entries.
        long saveFew = Allocated(() => few.Save(Stream.Null, AniFormat.Info));
        long saveMany = Allocated(() => many.Save(Stream.Null, AniFormat.Info));
        Assert.True((saveMany - saveFew) / 60 < 256, $"64 steps allocated {saveMany:N0} bytes against {saveFew:N0} for 4.");
    }

    [Theory]
    [InlineData(TiffCompression.Zstd, 1, 0)]
    [InlineData(TiffCompression.Zstd, 9, 0)]
    [InlineData(TiffCompression.Zstd, 19, 0)]
    [InlineData(TiffCompression.Zstd, 9, 64)]
    [InlineData(TiffCompression.Lzma, 1, 0)]
    [InlineData(TiffCompression.Lzma, 6, 0)]
    [InlineData(TiffCompression.Lzma, 6, 64)]
    public void TiffZstdAndLzmaSaveAndLoadAllocateOnlyTheStripTables(TiffCompression compression, int level, int tile)
    {
        // The Zstandard and LZMA codecs keep their tables and buffers per thread, so a page costs its strip or tile offsets (two
        // 8-byte entries each, written and read) and nothing per byte.
        AllocationMeter.SkipUnlessOnDemand();
        TiffWriterOptions options = compression == TiffCompression.Zstd
            ? new() { Compression = compression, ZstdLevel = level, TileSize = tile }
            : new() { Compression = compression, LzmaPreset = level, TileSize = tile };
        using Raster<Rgb8> small = Formats.Tiff.TiffWriterTests.Pattern<Rgb8>(300, 64);
        using Raster<Rgb8> large = Formats.Tiff.TiffWriterTests.Pattern<Rgb8>(300, 3000);
        using MemoryStream smallFile = new();
        using MemoryStream largeFile = new();
        small.Save(smallFile, TiffFormat.Info, options);
        large.Save(largeFile, TiffFormat.Info, options);
        byte[] smallBytes = smallFile.ToArray();
        byte[] largeBytes = largeFile.ToArray();
        int units = tile > 0 ? 5 * ((3000 / tile) + 1) : 3000 / (65536 / 900) + 1;
        long allowance = 1024 + (32L * units);

        long saveSmall = Allocated(() => small.Save(Stream.Null, TiffFormat.Info, options));
        long saveLarge = Allocated(() => large.Save(Stream.Null, TiffFormat.Info, options));
        Assert.True(saveLarge - saveSmall < allowance, $"Saving 3,000 rows allocated {saveLarge:N0} bytes against {saveSmall:N0} for 64 rows.");

        long loadSmall = Allocated(() => Raster.Load(smallBytes).Dispose());
        long loadLarge = Allocated(() => Raster.Load(largeBytes).Dispose());
        Assert.True(loadLarge - loadSmall < allowance, $"Loading 3,000 rows allocated {loadLarge:N0} bytes against {loadSmall:N0} for 64 rows.");
    }

    [Theory]
    [InlineData("rgb24-444-tiles")]
    [InlineData("rgb48-lossy")]
    [InlineData("rgba64half")]
    [InlineData("rgba128float")]
    public void JpegXrLoadAllocatesLittle(string name)
    {
        AllocationMeter.SkipUnlessOnDemand();
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "jpegxr", name + ".jxr"));
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };

        // The decoder's rows, coefficients and adaptive state are pooled: what is left is a handful of small objects.
        long load = Allocated(() => Raster.Load(file, context).Dispose());
        Assert.True(load < 32 * 1024, $"Loading {name} allocated {load:N0} bytes.");
    }

    /// <summary>The fewest bytes one call allocated over several tries; see <see cref="AllocationMeter"/>.</summary>
    private static long Allocated(Action action) => AllocationMeter.Fewest(action, warmUps: 3, tries: 10);

    private static byte[] Save(Raster raster, PngWriterOptions options, Stream? output = null)
    {
        if (output is not null)
        {
            raster.Save(output, PngFormat.Info, options);
            return [];
        }

        using MemoryStream stream = new();
        raster.Save(stream, PngFormat.Info, options);
        return stream.ToArray();
    }
}
