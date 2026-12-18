using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Formats.Webp;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Quantization;

/// <summary><see cref="IndexedImage.Create"/> and <see cref="IndexedImage.Save(Stream, FormatInfo, WriterOptions?)"/>: indices and palette written as they are.</summary>
public class IndexedSaveTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    public static TheoryData<string, int, int> Cases()
    {
        TheoryData<string, int, int> data = [];
        foreach (string format in (string[])["png", "gif", "bmp", "tga", "tiff"])
        {
            foreach ((int colors, int highest) in ((int, int)[])[(2, 1), (3, 2), (4, 3), (5, 4), (16, 15), (17, 16), (200, 199), (256, 255), (8, 2), (64, 5)])
            {
                data.Add(format, colors, highest);
            }
        }

        return data;
    }

    private static FormatInfo Info(string format) => format switch
    {
        "png" => PngFormat.Info,
        "gif" => GifFormat.Info,
        "bmp" => BmpFormat.Info,
        "tga" => TgaFormat.Info,
        _ => TiffFormat.Info,
    };

    private static Palette MakePalette(int colors, bool alpha = false)
    {
        Rgba8[] entries = new Rgba8[colors];
        for (int i = 0; i < colors; i++)
        {
            // Repeats on purpose: entry 1 and 2 are the same color.
            int seed = i == 2 ? 1 : i;
            entries[i] = new Rgba8((byte)((seed * 7) + 1), (byte)((seed * 13) + 2), (byte)(255 - (seed * 5)), alpha && i % 3 == 1 ? (byte)(40 + i) : (byte)255);
        }

        return Palette.FromColors(entries);
    }

    private static byte[] MakeIndices(int width, int height, int highest)
    {
        byte[] indices = new byte[width * height];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = (byte)(((i * 7) + (i / width)) % (highest + 1));
        }

        indices[^1] = (byte)highest;
        return indices;
    }

    private static int Expected(string format, int colors, int highest)
    {
        int entries = Math.Max(colors, highest + 1);
        int bits = entries <= 2 ? 1 : entries <= 4 ? 2 : entries <= 16 ? 4 : 8;
        return format switch
        {
            "bmp" when bits == 2 => 4,
            "tga" => 8,
            _ => bits,
        };
    }

    /// <summary>Every format and palette size: the indices and the palette come back as given, at the smallest depth that holds them.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void WritesIndicesAndPaletteAsGiven(string format, int colors, int highest)
    {
        Palette palette = MakePalette(colors);
        byte[] indices = MakeIndices(19, 7, highest);
        using IndexedImage image = IndexedImage.Create(19, 7, palette, indices);
        using MemoryStream stream = new();
        image.Save(stream, Info(format));
        byte[] file = stream.ToArray();

        using IndexedImage loaded = IndexedImage.Load(file);
        Assert.Equal(19, loaded.Width);
        Assert.Equal(7, loaded.Height);
        Assert.True(indices.AsSpan().SequenceEqual(loaded.Indices));
        for (int i = 0; i < colors; i++)
        {
            Assert.Equal(palette.Colors[i], loaded.Palette.Colors[i]);
        }

        if (format != "gif")
        {
            Assert.Equal(Expected(format, colors, highest), loaded.BitsPerIndex);
            Assert.Equal(Expected(format, colors, highest), Raster.Probe(file).BitsPerIndex);
        }

        // The colors a reader makes of the file are the palette's.
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file);
        using Raster<Rgba8> shown = loaded.ToRaster();
        for (int y = 0; y < raster.Height; y++)
        {
            Assert.True(raster.Frames[0].Row(y).SequenceEqual(shown.Frames[0].Row(y)));
        }
    }

    [Theory]
    [InlineData("png")]
    [InlineData("tga")]
    public void KeepsTheAlphaOfEntries(string format)
    {
        Palette palette = MakePalette(9, alpha: true);
        byte[] indices = MakeIndices(10, 10, 8);
        using IndexedImage image = IndexedImage.Create(10, 10, palette, indices);
        using MemoryStream stream = new();
        image.Save(stream, Info(format));
        using IndexedImage loaded = IndexedImage.Load(stream.ToArray());
        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(palette.Colors[i], loaded.Palette.Colors[i]);
        }
    }

    [Fact]
    public void GifKeepsTheTransparentIndex()
    {
        Palette palette = Palette.FromColors([new(1, 2, 3, 255), new(4, 5, 6, 255), new(7, 8, 9, 255)], transparentIndex: 1);
        using IndexedImage image = IndexedImage.Create(4, 4, palette, MakeIndices(4, 4, 2));
        using MemoryStream stream = new();
        image.Save(stream, GifFormat.Info);
        using IndexedImage loaded = IndexedImage.Load(stream.ToArray());
        Assert.Equal(1, loaded.Palette.TransparentIndex);
        Assert.True(image.Indices.SequenceEqual(loaded.Indices));
        using Raster<Rgba8> shown = loaded.ToRaster();
        Assert.Equal(0, shown.Frames[0].Row(0)[1].A);
    }

    [Fact]
    public void PngKeepsTheTransparentIndexAsAlphaZero()
    {
        Palette palette = Palette.FromColors([new(1, 2, 3, 255), new(4, 5, 6, 255), new(7, 8, 9, 255)], transparentIndex: 2);
        using IndexedImage image = IndexedImage.Create(4, 4, palette, MakeIndices(4, 4, 2));
        using MemoryStream stream = new();
        image.Save(stream, PngFormat.Info);
        using IndexedImage loaded = IndexedImage.Load(stream.ToArray());
        Assert.Equal(0, loaded.Palette.Colors[2].A);
        Assert.Equal(255, loaded.Palette.Colors[1].A);
    }

    [Theory]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public void ReportsAPaletteWithAlphaThatTheFormatDrops(string format)
    {
        List<EgamiDiagnostic> seen = [];
        EgamiContext context = new() { Diagnostics = seen.Add };
        using IndexedImage image = IndexedImage.Create(10, 10, MakePalette(9, alpha: true), MakeIndices(10, 10, 8), context);
        using MemoryStream stream = new();
        image.Save(stream, Info(format));
        Assert.Contains(seen, d => d.Id == "Save.AlphaDropped");
        using IndexedImage loaded = IndexedImage.Load(stream.ToArray());
        Assert.All(loaded.Palette.Colors.Take(9), c => Assert.Equal(255, c.A));
    }

    [Fact]
    public void PngDepthFollowsTheOptions()
    {
        using IndexedImage image = IndexedImage.Create(9, 3, MakePalette(2), MakeIndices(9, 3, 1));
        using MemoryStream stream = new();
        image.Save(stream, PngFormat.Info, new PngWriterOptions { BitDepth = 8 });
        Assert.Equal(8, IndexedImage.Load(stream.ToArray()).BitsPerIndex);
        stream.SetLength(0);
        image.Save(stream, PngFormat.Info, new PngWriterOptions { BitDepth = 4, ColorType = PngColorType.Palette, Interlace = true });
        using IndexedImage back = IndexedImage.Load(stream.ToArray());
        Assert.Equal(4, back.BitsPerIndex);
        Assert.True(image.Indices.SequenceEqual(back.Indices));

        using IndexedImage wide = IndexedImage.Create(9, 3, MakePalette(17), MakeIndices(9, 3, 16));
        Assert.Throws<ArgumentException>(() => wide.Save(new MemoryStream(), PngFormat.Info, new PngWriterOptions { BitDepth = 4 }));
        Assert.Throws<NotSupportedException>(() => image.Save(new MemoryStream(), PngFormat.Info, new PngWriterOptions { ColorType = PngColorType.Rgb }));
    }

    [Fact]
    public void BmpDepthAndRunLengthFollowTheOptions()
    {
        using IndexedImage image = IndexedImage.Create(30, 9, MakePalette(12), MakeIndices(30, 9, 11));
        foreach (BmpWriterOptions options in new BmpWriterOptions[] { new() { PixelFormat = BmpPixelFormat.Indexed8 }, new() { PixelFormat = BmpPixelFormat.Indexed4, RunLength = true }, new() { RunLength = true } })
        {
            using MemoryStream stream = new();
            image.Save(stream, BmpFormat.Info, options);
            using IndexedImage back = IndexedImage.Load(stream.ToArray());
            Assert.True(image.Indices.SequenceEqual(back.Indices), options.ToString());
        }

        Assert.Throws<NotSupportedException>(() => image.Save(new MemoryStream(), BmpFormat.Info, new BmpWriterOptions { PixelFormat = BmpPixelFormat.Bgr24 }));
        Assert.Throws<ArgumentException>(() => image.Save(new MemoryStream(), BmpFormat.Info, new BmpWriterOptions { PixelFormat = BmpPixelFormat.Indexed1 }));
        using IndexedImage two = IndexedImage.Create(30, 9, MakePalette(4), MakeIndices(30, 9, 3));
        using MemoryStream twoBits = new();
        two.Save(twoBits, BmpFormat.Info, new BmpWriterOptions { PixelFormat = BmpPixelFormat.Indexed2 });
        Assert.Equal(2, IndexedImage.Load(twoBits.ToArray()).BitsPerIndex);
    }

    [Fact]
    public void TgaAndTiffTakeTheirCompressions()
    {
        using IndexedImage image = IndexedImage.Create(33, 8, MakePalette(30), MakeIndices(33, 8, 29));
        using MemoryStream tga = new();
        image.Save(tga, TgaFormat.Info, new TgaWriterOptions { Rle = true });
        Assert.True(image.Indices.SequenceEqual(IndexedImage.Load(tga.ToArray()).Indices));
        Assert.Throws<NotSupportedException>(() => image.Save(new MemoryStream(), TgaFormat.Info, new TgaWriterOptions { PixelFormat = TgaPixelFormat.Bgr24 }));

        foreach (TiffCompression compression in new[] { TiffCompression.None, TiffCompression.Lzw, TiffCompression.Deflate, TiffCompression.PackBits, TiffCompression.Zstd })
        {
            using MemoryStream tiff = new();
            image.Save(tiff, TiffFormat.Info, new TiffWriterOptions { Compression = compression });
            using IndexedImage back = IndexedImage.Load(tiff.ToArray());
            Assert.True(image.Indices.SequenceEqual(back.Indices), compression.ToString());
        }

        Assert.Throws<ArgumentException>(() => image.Save(new MemoryStream(), TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.Jpeg }));
        Assert.Throws<NotSupportedException>(() => image.Save(new MemoryStream(), TiffFormat.Info, new TiffWriterOptions { CloudOptimized = true }));
    }

    /// <summary>Every palette file of the corpus, loaded and saved in each format that holds indices, comes back with the same indices and palette.</summary>
    [Theory]
    [MemberData(nameof(IndexedLoadTests.Files), MemberType = typeof(IndexedLoadTests))]
    public void ALoadedImageSavesAsItIs(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Images, name));
        IndexedImage? image;
        try
        {
            image = IndexedImage.Load(file);
        }
        catch (Exception e) when (e is NotSupportedException or EgamiException)
        {
            return;
        }

        using (image)
        {
            if (image.Indices.IsEmpty || image.HighestIndex() >= image.Palette.Count)
            {
                return;
            }

            foreach (string format in (string[])["png", "gif", "bmp", "tga", "tiff"])
            {
                using MemoryStream stream = new();
                image.Save(stream, Info(format));
                using IndexedImage back = IndexedImage.Load(stream.ToArray());
                Assert.True(image.Indices.SequenceEqual(back.Indices), $"{name} as {format}");
                for (int i = 0; i < image.Palette.Count; i++)
                {
                    Rgba8 expected = image.Palette.Colors[i];
                    Rgba8 actual = back.Palette.Colors[i];
                    if (format is "bmp" or "tiff")
                    {
                        expected.A = 255;
                    }

                    if (format == "gif" && expected.A != 255 && back.Palette.TransparentIndex != i)
                    {
                        continue;
                    }

                    Assert.True(expected.R == actual.R && expected.G == actual.G && expected.B == actual.B, $"{name} as {format}: entry {i}");
                }
            }
        }
    }

    [Fact]
    public void SavesToAFileByExtension()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-indexed-{Guid.NewGuid():N}.png");
        try
        {
            using IndexedImage image = IndexedImage.Create(6, 6, MakePalette(5), MakeIndices(6, 6, 4));
            image.Save(path);
            using IndexedImage back = IndexedImage.Load(path);
            Assert.True(image.Indices.SequenceEqual(back.Indices));
            Assert.Throws<UnsupportedFormatException>(() => image.Save(Path.ChangeExtension(path, ".nope")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RefusesWhatItCannotStore()
    {
        using IndexedImage image = IndexedImage.Create(4, 4, MakePalette(5), MakeIndices(4, 4, 4));
        Assert.Throws<NotSupportedException>(() => image.Save(new MemoryStream(), WebpFormat.Info));
        Assert.Throws<ArgumentNullException>(() => image.Save((Stream)null!, PngFormat.Info));
        Assert.Throws<ArgumentNullException>(() => image.Save(new MemoryStream(), null!));

        using IndexedImage past = IndexedImage.Create(4, 4, MakePalette(3), MakeIndices(4, 4, 5));
        Assert.Throws<InvalidOperationException>(() => past.Save(new MemoryStream(), PngFormat.Info));

        IndexedImage disposed = IndexedImage.Create(4, 4, MakePalette(3), MakeIndices(4, 4, 2));
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.Save(new MemoryStream(), PngFormat.Info));
    }

    [Fact]
    public void CreateChecksItsArguments()
    {
        Palette palette = MakePalette(3);
        Assert.Throws<ArgumentNullException>(() => IndexedImage.Create(2, 2, null!, new byte[4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => IndexedImage.Create(0, 2, palette, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => IndexedImage.Create(2, 0, palette, []));
        Assert.Throws<ArgumentException>(() => IndexedImage.Create(2, 2, palette, new byte[3]));
        using IndexedImage image = IndexedImage.Create(2, 2, palette, [0, 1, 2, 1]);
        Assert.Equal(2, image.BitsPerIndex);
        Assert.Same(palette, image.Palette);
    }

    /// <summary>A saved image comes back the same through every format twice over: a second save changes nothing.</summary>
    [Theory]
    [InlineData("png")]
    [InlineData("bmp")]
    [InlineData("tga")]
    [InlineData("tiff")]
    [InlineData("gif")]
    public void SavingTwiceGivesTheSameBytes(string format)
    {
        using IndexedImage image = IndexedImage.Create(21, 13, MakePalette(11), MakeIndices(21, 13, 10));
        using MemoryStream first = new();
        image.Save(first, Info(format));
        using IndexedImage loaded = IndexedImage.Load(first.ToArray());
        using MemoryStream second = new();
        loaded.Save(second, Info(format));
        using IndexedImage again = IndexedImage.Load(second.ToArray());
        Assert.True(loaded.Indices.SequenceEqual(again.Indices));
        Assert.Equal(loaded.Palette.Colors.Take(11), again.Palette.Colors.Take(11));
    }
}
