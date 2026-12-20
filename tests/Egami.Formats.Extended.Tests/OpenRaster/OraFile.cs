using System.IO.Compression;
using System.Text;

using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.OpenRaster;

/// <summary>Makes small OpenRaster files for the tests.</summary>
internal static class OraFile
{
    /// <summary>Returns a file whose stack.xml holds <paramref name="layers"/> in the root stack, with the given entries.</summary>
    public static byte[] Create(int width, int height, string layers, IEnumerable<(string Name, byte[] Data)> entries, string imageAttributes = "") =>
        Zip(
            [
                ("stack.xml", Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><image version="0.0.6" w="{width}" h="{height}"{imageAttributes}><stack>{layers}</stack></image>""")),
                .. entries,
            ]);

    /// <summary>Returns a ZIP with the stored <c>mimetype</c> entry first, then <paramref name="entries"/>.</summary>
    public static byte[] Zip(IEnumerable<(string Name, byte[] Data)> entries, string mimetype = "image/openraster")
    {
        using MemoryStream file = new();
        using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (Stream type = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            {
                type.Write(Encoding.ASCII.GetBytes(mimetype));
            }

            foreach ((string name, byte[] data) in entries)
            {
                using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                entry.Write(data);
            }
        }

        return file.ToArray();
    }

    /// <summary>Returns a raster whose pixel at x, y is <paramref name="pixel"/> of it.</summary>
    public static Raster<TPixel> Raster<TPixel>(int width, int height, Func<int, int, TPixel> pixel)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Egami.Raster.Create<TPixel>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<TPixel> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = pixel(x, y);
            }
        }

        return raster;
    }

    /// <summary>Returns a seeded pattern of all kinds of color and alpha, clear and opaque among them.</summary>
    public static Raster<Rgba8> Pattern(int width, int height, int seed)
    {
        Random random = new(seed);
        return Raster(width, height, (x, y) => new Rgba8(
            (byte)random.Next(256),
            (byte)random.Next(256),
            (byte)random.Next(256),
            ((x + y) % 5) switch { 0 => (byte)0, 1 => (byte)255, _ => (byte)random.Next(256) }));
    }

    public static TPixel Pixel<TPixel>(this Raster<TPixel> raster, int x, int y)
        where TPixel : unmanaged, IPixelType<TPixel> => raster.Row(y)[x];

    public static byte[] PngOf(Raster raster)
    {
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    public static byte[] Png<TPixel>(int width, int height, TPixel color)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using Raster<TPixel> raster = Raster(width, height, (_, _) => color);
        return PngOf(raster);
    }
}
