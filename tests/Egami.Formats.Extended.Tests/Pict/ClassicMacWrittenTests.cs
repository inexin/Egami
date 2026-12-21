using Egami.Formats.Extended.Pict;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>
/// Pictures ClassicMac's writer made (tests/images/pict/written): Egami reads them as the pixels they were made from, and writes
/// the same bytes for the same pixels and options.
/// </summary>
public class ClassicMacWrittenTests
{
    private static Raster<Rgba8> Make(int w, int h, Func<int, int, Rgba8> f)
    {
        var raster = Raster.Create<Rgba8>(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                raster.Row(y)[x] = f(x, y);
            }
        }

        return raster;
    }

    private static Rgba8 Pal(int k, int n) => new((byte)(k * 255 / Math.Max(1, n - 1)), (byte)(255 - k * 7), (byte)(k * 31 % 256), 255);

    private static Raster<Rgba8> Indexed(int n, int w, int h, int stepX, int stepY) => Make(w, h, (x, y) => Pal((x * stepX + y * stepY) % n, n));

    private static Rgba8 Direct(int x, int y) => new((byte)(x * 7), (byte)(y * 21 + x), (byte)(255 - x * 5), 255);

    private static Rgba8 White => new(255, 255, 255, 255);

    private static Rgba8 Black => new(0, 0, 0, 255);

    public static TheoryData<string> Names => new()
    {
        "bw-21x9", "indexed1-21x9", "indexed2-37x11", "indexed4-37x11", "indexed8-37x11", "rgb555-37x11", "rgb888-37x11",
        "argb8888-37x11", "rgb888-144dpi-icc", "rgb888-4200x2-strips", "rgb888-incompressible-32x2",
    };

    private static (Raster<Rgba8> Raster, PictWriterOptions Options) Source(string name)
    {
        byte[] icc = [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 11))];
        switch (name)
        {
            case "bw-21x9":
                return (Make(21, 9, (x, y) => (x * 3 + y) % 5 < 2 ? Black : White), new() { PixelFormat = PictPixelFormat.Indexed1 });
            case "indexed1-21x9":
                return (Make(21, 9, (x, y) => Pal((x + y) % 2, 2)), new() { PixelFormat = PictPixelFormat.Indexed1 });
            case "indexed2-37x11":
                return (Indexed(4, 37, 11, 5, 3), new() { PixelFormat = PictPixelFormat.Indexed2 });
            case "indexed4-37x11":
                return (Indexed(16, 37, 11, 5, 3), new() { PixelFormat = PictPixelFormat.Indexed4 });
            case "indexed8-37x11":
                return (Indexed(200, 37, 11, 5, 3), new() { PixelFormat = PictPixelFormat.Indexed8 });
            case "rgb555-37x11":
                return (Make(37, 11, Direct), new() { PixelFormat = PictPixelFormat.Rgb555 });
            case "rgb888-37x11":
                return (Make(37, 11, Direct), new() { PixelFormat = PictPixelFormat.Rgb888 });
            case "argb8888-37x11":
                return (Make(37, 11, (x, y) => new Rgba8((byte)(x * 7), (byte)(y * 21 + x), (byte)(255 - x * 5), (byte)(x * 6 + y))), new() { PixelFormat = PictPixelFormat.Argb8888 });
            case "rgb888-144dpi-icc":
                var raster = Make(37, 11, Direct);
                raster.Metadata.Resolution = new Egami.Metadata.Resolution(144, 144, Egami.Metadata.ResolutionUnit.PerInch);
                raster.Metadata.IccProfile = icc;
                return (raster, new() { PixelFormat = PictPixelFormat.Rgb888 });
            case "rgb888-4200x2-strips":
                return (Make(4200, 2, (x, y) => new Rgba8((byte)(x & 0xF8), (byte)((x >> 8) << 3), (byte)(y * 8), 255)), new() { PixelFormat = PictPixelFormat.Rgb888 });
            case "rgb888-incompressible-32x2":
                return (Make(32, 2, (x, y) => new Rgba8((byte)((y * 32 + x) * 7), (byte)((y * 32 + x) * 13 + 1), (byte)((y * 32 + x) * 29 + 2), 255)), new() { PixelFormat = PictPixelFormat.Rgb888, FileHeader = false });
            default:
                throw new ArgumentException(name);
        }
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "pict", "written", name + ".pict"));

    [Theory]
    [MemberData(nameof(Names))]
    public void Egami_reads_what_ClassicMac_wrote(string name)
    {
        (Raster<Rgba8> source, _) = Source(name);
        using Raster<Rgba8> expected = source;
        using Raster<Rgba8> read = Raster.Load<Rgba8>(Fixture(name), PictFormat.Info, options: new PictReaderOptions { PreserveAlpha = true, Resolution = PictResolution.Native });

        Assert.Equal((expected.Width, expected.Height), (read.Width, read.Height));
        bool lossy = name.StartsWith("rgb555", StringComparison.Ordinal);
        for (int y = 0; y < expected.Height; y++)
        {
            Span<Rgba8> e = expected.Row(y), a = read.Row(y);
            for (int x = 0; x < expected.Width; x++)
            {
                Rgba8 want = lossy ? new Rgba8((byte)((e[x].R >> 3 << 3) | (e[x].R >> 5)), (byte)((e[x].G >> 3 << 3) | (e[x].G >> 5)), (byte)((e[x].B >> 3 << 3) | (e[x].B >> 5)), 255) : e[x];
                Assert.True(want == a[x], $"{name} ({x}, {y}): {want} became {a[x]}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Egami_writes_the_bytes_ClassicMac_wrote(string name)
    {
        (Raster<Rgba8> source, PictWriterOptions options) = Source(name);
        using Raster<Rgba8> raster = source;
        using var ms = new MemoryStream();

        raster.Save(ms, PictFormat.Info, options);

        Assert.Equal(Fixture(name), ms.ToArray());
    }
}
