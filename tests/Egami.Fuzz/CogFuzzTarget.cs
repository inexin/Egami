using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Fuzz;

/// <summary>
/// The cog fuzz target (COG stage B). The input is checked as a file with <see cref="TiffImage.CheckCloudOptimized(Stream)"/>,
/// which may fail only with an <see cref="EgamiException"/>. Its first bytes then choose a small image (pixel type, size, tile
/// size, compression, overview filter and count, no-data value) whose samples are the rest of the input, written as a Cloud
/// Optimized GeoTIFF three ways: in memory on one thread, on three threads, and spilled to a temporary file at a size the input
/// picks. The three files must be the same, pass the check, and load back to the image's samples.
/// </summary>
internal static class CogFuzzTarget
{
    private static readonly EgamiContext s_one = EgamiContext.Default with
    {
        MaxParallelism = 1,
        Limits = SafetyLimits.Default with { MaxPixels = 1 << 20, MaxTotalBytes = 64L * 1024 * 1024, MaxMetadataBytes = 1024 * 1024 },
    };

    private static readonly EgamiContext s_three = s_one with { MaxParallelism = 3 };

    private static readonly TiffCompression[] s_compressions =
        [TiffCompression.None, TiffCompression.Deflate, TiffCompression.Lzw, TiffCompression.Zstd, TiffCompression.PackBits];

    private static readonly ResampleFilter?[] s_filters = [null, ResampleFilter.Nearest, ResampleFilter.Bilinear, ResampleFilter.Lanczos3];

    public static void Run(byte[] data)
    {
        try
        {
            _ = TiffImage.CheckCloudOptimized(new MemoryStream(data)).IsCloudOptimized;
        }
        catch (EgamiException)
        {
        }

        if (data.Length > 8)
        {
            switch (data[0] % 5)
            {
                case 0: Write<Gray8>(data); break;
                case 1: Write<Gray16>(data); break;
                case 2: Write<GrayF32>(data); break;
                case 3: Write<Rgba8>(data); break;
                default: Write<Rgb8>(data); break;
            }
        }
    }

    private static void Write<TPixel>(byte[] data)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = 1 + (data[1] % 96);
        int height = 1 + (data[2] % 96);
        int tile = 16 << (data[3] % 3);
        TiffCompression compression = s_compressions[data[4] % s_compressions.Length];
        ResampleFilter? filter = s_filters[data[5] % s_filters.Length];
        int? count = (data[6] >> 4) % 4 is var c && c < 3 ? null : 2;
        double? noData = (data[6] & 3) switch
        {
            0 => null,
            1 => data[7],
            2 => typeof(TPixel) == typeof(GrayF32) ? double.NaN : 0,
            _ => typeof(TPixel) == typeof(Gray16) ? (data[7] << 8) | data[7] : data[7],
        };

        using Raster<TPixel> source = Raster.Create<TPixel>(width, height, s_one);
        Span<byte> pixels = System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.Row(0));
        int rowBytes = pixels.Length;
        int at = 8;
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.Row(y));
            for (int i = 0; i < rowBytes; i++)
            {
                row[i] = data[at];
                at = at + 1 < data.Length ? at + 1 : 8;
            }
        }

        if (typeof(TPixel) == typeof(GrayF32))
        {
            // Samples keep to finite values and NaN, which a no-data mask must also leave out.
            for (int y = 0; y < height; y++)
            {
                Span<GrayF32> row = System.Runtime.InteropServices.MemoryMarshal.Cast<TPixel, GrayF32>(source.Row(y));
                for (int x = 0; x < width; x++)
                {
                    if (float.IsInfinity(row[x].L))
                    {
                        row[x] = new GrayF32(float.NaN);
                    }
                }
            }
        }

        source.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(4326));
        source.Metadata.GeoReference.NoData = noData;
        TiffWriterOptions serial = new() { CloudOptimized = true, TileSize = tile, Compression = compression, OverviewFilter = filter, OverviewCount = count };
        byte[] expected = Save(source, serial);
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(new MemoryStream(expected));
        if (!check.IsCloudOptimized)
        {
            throw new InvalidOperationException("A COG Egami wrote fails the check: " + string.Join("; ", check.Errors));
        }

        using Raster<TPixel> threads = Raster.Create<TPixel>(width, height, s_three);
        for (int y = 0; y < height; y++)
        {
            source.Row(y).CopyTo(threads.Row(y));
        }

        threads.Metadata.GeoReference = source.Metadata.GeoReference.Copy();
        TiffWriterOptions parallel = new()
        {
            CloudOptimized = true,
            TileSize = tile,
            Compression = compression,
            OverviewFilter = filter,
            OverviewCount = count,
            ParallelCompression = true,
        };
        if (!expected.AsSpan().SequenceEqual(Save(threads, parallel)))
        {
            throw new InvalidOperationException("Three threads wrote another file.");
        }

        TiffWriterOptions spilled = new()
        {
            CloudOptimized = true,
            TileSize = tile,
            Compression = compression,
            OverviewFilter = filter,
            OverviewCount = count,
            SpillBytes = data[7] * 16,
        };
        if (!expected.AsSpan().SequenceEqual(Save(source, spilled)))
        {
            throw new InvalidOperationException("A spilled save wrote another file.");
        }

        using Raster<TPixel> loaded = Raster.Load<TPixel>(expected, s_one);
        for (int y = 0; y < height; y++)
        {
            if (!System.Runtime.InteropServices.MemoryMarshal.AsBytes(loaded.Row(y)).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(source.Row(y))))
            {
                throw new InvalidOperationException($"Row {y} loads back changed.");
            }
        }
    }

    private static byte[] Save(Raster raster, TiffWriterOptions options)
    {
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info, options);
        return file.ToArray();
    }
}
