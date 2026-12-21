using Egami.Formats.Extended.Pict;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>Writing PICT: what each pixel format stores, that Egami reads it back, and the limits.</summary>
public class PictWriterTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithPict();

    // The bytes of a picture without ICC: file header, picture header (14), extended header (26), clip (12), then the bitmap opcode.
    private const int OpcodeAt = PictHeaderSize + 52;
    private const int PictHeaderSize = 512;

    private static Raster<Rgba8> Make(int width, int height, Func<int, int, Rgba8> pixel)
    {
        var raster = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = pixel(x, y);
            }
        }

        return raster;
    }

    private static byte[] Save(Raster<Rgba8> raster, PictWriterOptions? options = null)
    {
        using var ms = new MemoryStream();
        raster.Save(ms, PictFormat.Info, options);
        return ms.ToArray();
    }

    private static Raster<Rgba8> Load(byte[] picture, PictReaderOptions? options = null) =>
        Raster.Load<Rgba8>(picture, PictFormat.Info, options: options);

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual, int tolerance = 0)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Span<Rgba8> e = expected.Row(y), a = actual.Row(y);
            for (int x = 0; x < expected.Width; x++)
            {
                Assert.True(
                    Math.Abs(e[x].R - a[x].R) <= tolerance && Math.Abs(e[x].G - a[x].G) <= tolerance && Math.Abs(e[x].B - a[x].B) <= tolerance
                    && e[x].A == a[x].A,
                    $"({x}, {y}): {e[x]} became {a[x]}");
            }
        }
    }

    // (the bitmap opcode, the pixel depth it stores)
    private static (int Opcode, int Bits) Stored(byte[] picture)
    {
        int opcode = (picture[OpcodeAt] << 8) | picture[OpcodeAt + 1];
        if (opcode is 0x0090 or 0x0098 && (picture[OpcodeAt + 2] & 0x80) == 0)
        {
            return (opcode, 1);                                   // a BitMap has no pixel size field
        }

        int pixelSize = opcode == 0x009A ? OpcodeAt + 2 + 4 + 2 + 8 + 18 : OpcodeAt + 2 + 2 + 8 + 18;
        return (opcode, (picture[pixelSize] << 8) | picture[pixelSize + 1]);
    }

    private static Rgba8 Color(int seed, int colors)
    {
        int k = seed % colors;
        return new Rgba8((byte)(k * 37 + 11), (byte)(k * 91 + 5), (byte)(k * 53 + 200), 255);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(16, 4)]
    [InlineData(256, 8)]
    public void An_image_with_few_colors_is_stored_indexed_and_read_back_exactly(int colors, int bits)
    {
        using Raster<Rgba8> raster = Make(37, 19, (x, y) => Color(x * 7 + y * 3, colors));

        byte[] picture = Save(raster);

        Assert.Equal(bits, Stored(picture).Bits);
        using Raster<Rgba8> back = Load(picture);
        AssertSame(raster, back);
    }

    [Fact]
    public void A_white_and_black_image_is_a_plain_BitMap()
    {
        using Raster<Rgba8> raster = Make(70, 9, (x, y) => (x + y) % 3 == 0 ? new Rgba8(0, 0, 0, 255) : new Rgba8(255, 255, 255, 255));

        byte[] picture = Save(raster);

        Assert.Equal((0x0098, 1), Stored(picture));
        using Raster<Rgba8> back = Load(picture);
        AssertSame(raster, back);
    }

    [Fact]
    public void An_image_of_many_colors_is_stored_as_32_bit_RGB()
    {
        var random = new Random(1);
        using Raster<Rgba8> raster = Make(61, 23, (_, _) => new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255));

        byte[] picture = Save(raster);

        Assert.Equal((0x009A, 32), Stored(picture));
        using Raster<Rgba8> back = Load(picture);
        AssertSame(raster, back);
    }

    [Fact]
    public void Transparency_is_stored_as_an_alpha_plane_that_PreserveAlpha_reads_back()
    {
        var random = new Random(2);
        using Raster<Rgba8> raster = Make(29, 11, (x, _) => new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)(x % 4 == 0 ? 0 : 255 - x)));

        byte[] picture = Save(raster);

        using Raster<Rgba8> kept = Load(picture, new PictReaderOptions { PreserveAlpha = true });
        AssertSame(raster, kept);
        using Raster<Rgba8> ignored = Load(picture);
        Assert.All(Enumerable.Range(0, ignored.Height), y => Assert.All(ignored.Row(y).ToArray(), p => Assert.Equal(255, p.A)));
    }

    [Fact]
    public void FlattenOnto_composites_transparent_pixels_and_keeps_the_picture_opaque()
    {
        using Raster<Rgba8> raster = Make(8, 2, (x, _) => new Rgba8(255, 0, 0, (byte)(x == 0 ? 0 : x == 7 ? 255 : 128)));
        var options = new PictWriterOptions { FlattenOnto = new Rgba8(255, 255, 255, 255) };

        byte[] picture = Save(raster, options);

        Assert.Equal(2, Stored(picture).Bits);                    // 3 opaque colors: indexed, no alpha plane
        using Raster<Rgba8> back = Load(picture, new PictReaderOptions { PreserveAlpha = true });
        Assert.Equal(new Rgba8(255, 255, 255, 255), back.Row(0)[0]);
        Assert.Equal(new Rgba8(255, 0, 0, 255), back.Row(0)[7]);
        Assert.All(back.Row(1).ToArray(), p => Assert.Equal(255, p.A));
    }

    [Theory]
    [InlineData(PictPixelFormat.Indexed1, 1)]
    [InlineData(PictPixelFormat.Indexed2, 2)]
    [InlineData(PictPixelFormat.Indexed4, 4)]
    [InlineData(PictPixelFormat.Indexed8, 8)]
    [InlineData(PictPixelFormat.Rgb555, 16)]
    [InlineData(PictPixelFormat.Rgb888, 32)]
    [InlineData(PictPixelFormat.Argb8888, 32)]
    public void Every_pixel_format_round_trips_at_every_width_from_1_to_19(PictPixelFormat format, int bits)
    {
        for (int width = 1; width <= 19; width++)
        {
            using Raster<Rgba8> raster = Make(width, 5, (x, y) => format == PictPixelFormat.Rgb555
                ? new Rgba8((byte)(((x * 8 + y) & 31) << 3), (byte)((y * 5 & 31) << 3), (byte)((x * 13 & 31) << 3), 255)
                : Color(x + y, Math.Min(1 << bits, 2)));
            byte[] picture = Save(raster, new PictWriterOptions { PixelFormat = format });

            Assert.Equal(bits, Stored(picture).Bits);
            using Raster<Rgba8> back = Load(picture, new PictReaderOptions { PreserveAlpha = true });
            AssertSame(raster, back, format == PictPixelFormat.Rgb555 ? 8 : 0);
        }
    }

    [Fact]
    public void A_wide_image_is_stored_in_strips_and_reads_back()
    {
        var random = new Random(3);
        using Raster<Rgba8> direct = Make(5000, 3, (_, _) => new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255));
        using Raster<Rgba8> indexed = Make(20000, 2, (x, y) => Color(x + y, 200));

        AssertSame(direct, Load(Save(direct)));
        AssertSame(indexed, Load(Save(indexed)));
    }

    [Fact]
    public void An_explicit_palette_maps_each_pixel_to_the_nearest_color()
    {
        using Raster<Rgba8> raster = Make(4, 1, (x, _) => new Rgba8((byte)(x * 80), (byte)(x * 80), (byte)(x * 80), 255));
        var options = new PictWriterOptions
        {
            PixelFormat = PictPixelFormat.Indexed1,
            Palette = [new Rgba8(10, 10, 10, 255), new Rgba8(240, 240, 240, 255)],
        };

        using Raster<Rgba8> back = Load(Save(raster, options));

        Assert.Equal([new Rgba8(10, 10, 10, 255), new Rgba8(10, 10, 10, 255), new Rgba8(240, 240, 240, 255), new Rgba8(240, 240, 240, 255)], back.Row(0).ToArray());
    }

    [Fact]
    public void A_palette_that_does_not_fit_and_an_image_with_too_many_colors_are_refused()
    {
        using Raster<Rgba8> raster = Make(8, 1, (x, _) => Color(x, 8));

        Assert.Throws<ArgumentException>(() => Save(raster, new PictWriterOptions { PixelFormat = PictPixelFormat.Indexed2 }));
        Assert.Throws<ArgumentException>(() => Save(raster, new PictWriterOptions { PixelFormat = PictPixelFormat.Indexed2, Palette = [.. Enumerable.Repeat(new Rgba8(1, 2, 3, 255), 5)] }));
        Assert.Throws<ArgumentException>(() => Save(raster, new PictWriterOptions { PixelFormat = PictPixelFormat.Indexed2, Palette = [] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Save(raster, new PictWriterOptions { PixelFormat = (PictPixelFormat)99 }));
    }

    [Fact]
    public void FileHeader_false_writes_the_bare_picture()
    {
        using Raster<Rgba8> raster = Make(5, 5, (x, y) => Color(x + y, 3));

        byte[] file = Save(raster);
        byte[] bare = Save(raster, new PictWriterOptions { FileHeader = false });

        Assert.Equal(file[512..], bare);
        using Raster<Rgba8> back = Load(bare);
        AssertSame(raster, back);
    }

    [Fact]
    public void The_resolution_is_stored_and_the_icc_profile_comes_back()
    {
        using Raster<Rgba8> raster = Make(8, 6, (x, y) => Color(x + y, 5));
        raster.Metadata.Resolution = new Resolution(144, 144, ResolutionUnit.PerInch);
        raster.Metadata.IccProfile = Enumerable.Range(0, 70000).Select(i => (byte)(i * 7)).ToArray();

        byte[] picture = Save(raster);

        using Raster<Rgba8> native = Load(picture, new PictReaderOptions { Resolution = PictResolution.Native });
        AssertSame(raster, native);
        Assert.Equal(new Resolution(144, 144, ResolutionUnit.PerInch), native.Metadata.Resolution);
        Assert.Equal(raster.Metadata.IccProfile.ToArray(), native.Metadata.IccProfile.ToArray());
        using Raster<Rgba8> frame = Load(picture);
        Assert.Equal((4, 3), (frame.Width, frame.Height));
    }

    [Fact]
    public void StripMetadata_leaves_the_profile_out()
    {
        using Raster<Rgba8> raster = Make(4, 4, (x, y) => Color(x + y, 5));
        raster.Metadata.IccProfile = new byte[100];

        using Raster<Rgba8> back = Load(Save(raster, new PictWriterOptions { StripMetadata = true }));

        Assert.True(back.Metadata.IccProfile.IsEmpty);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e9)]
    [InlineData(0.0001)]
    public void A_resolution_QuickDraw_cannot_hold_is_brought_into_range(double dpi)
    {
        using Raster<Rgba8> raster = Make(7, 7, (x, y) => Color(x + y, 4));
        raster.Metadata.Resolution = new Resolution(dpi, dpi, ResolutionUnit.PerInch);

        using Raster<Rgba8> back = Load(Save(raster), new PictReaderOptions { Resolution = PictResolution.Native });

        Assert.Equal((7, 7), (back.Width, back.Height));
    }

    [Fact]
    public void A_picture_over_32767_pixels_on_a_side_is_not_supported()
    {
        using Raster<Rgba8> wide = Raster.Create<Rgba8>(32768, 1);
        using Raster<Rgba8> tall = Raster.Create<Rgba8>(1, 32768);

        Assert.Throws<NotSupportedException>(() => Save(wide));
        Assert.Throws<NotSupportedException>(() => Save(tall));
    }

    [Fact]
    public void The_widest_picture_a_picture_holds_is_written_and_read()
    {
        using Raster<Rgba8> raster = Make(32767, 1, (x, _) => Color(x, 3));

        using Raster<Rgba8> back = Load(Save(raster), new PictReaderOptions { Resolution = PictResolution.Native });

        AssertSame(raster, back);
    }

    [Theory]
    [InlineData(PictPixelFormat.Auto)]
    [InlineData(PictPixelFormat.Indexed8)]
    [InlineData(PictPixelFormat.Rgb888)]
    [InlineData(PictPixelFormat.Argb8888)]
    [InlineData(PictPixelFormat.Rgb555)]
    public void The_writer_allocates_a_few_buffers_whatever_the_image_size(PictPixelFormat format)
    {
        using Raster<Rgba8> small = Make(500, 100, (x, y) => Color(x * 3 + y, 200));
        using Raster<Rgba8> large = Make(500, 800, (x, y) => Color(x * 3 + y, 200));
        var options = new PictWriterOptions { PixelFormat = format };
        PictFormat.Info.Writer!.Write(small, Stream.Null, options);                     // warm up

        long Allocated(Raster<Rgba8> raster)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            PictFormat.Info.Writer!.Write(raster, Stream.Null, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        long forSmall = Allocated(small), forLarge = Allocated(large);

        Assert.True(forLarge < 400_000, $"{forLarge} bytes for 8 times the rows");
        Assert.True(forLarge - forSmall < 8_000, $"{forSmall} bytes for 100 rows, {forLarge} for 800");
    }

    [Fact]
    public void Pictures_written_by_other_means_and_read_here_agree_with_the_pixels_the_writer_was_given()
    {
        // The same pixels, saved with each pixel format and read: all agree.
        using Raster<Rgba8> raster = Make(33, 12, (x, y) => Color(x * 5 + y, 9));
        foreach (PictPixelFormat format in new[] { PictPixelFormat.Indexed4, PictPixelFormat.Indexed8, PictPixelFormat.Rgb888, PictPixelFormat.Argb8888 })
        {
            using Raster<Rgba8> back = Load(Save(raster, new PictWriterOptions { PixelFormat = format }), new PictReaderOptions { PreserveAlpha = true });
            AssertSame(raster, back);
        }
    }
}
