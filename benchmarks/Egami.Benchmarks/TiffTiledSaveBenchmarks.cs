using BenchmarkDotNet.Attributes;

using Egami.Formats.Tiff;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// Saving a 2048 × 1536 photo-like RGB image as a tiled TIFF (256 × 256 tiles): the lossless compressions, and JPEG XL
/// (TIFF JPEG XL task 8) lossless and at distance 1, each at effort 5, on one thread and with ParallelCompression.
/// </summary>
[MemoryDiagnoser]
public class TiffTiledSaveBenchmarks
{
    private Raster<Rgb8> _photo = null!;

    [Params("Deflate", "Zstd9", "Lzw", "JxlLossless", "JxlLossy")]
    public string Codec { get; set; } = "Deflate";

    [Params(false, true)]
    public bool Parallel { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        using Raster<Rgba8> photo = BenchImages.Photo(2048, 1536);
        _photo = photo.As<Rgb8>();
        using MemoryStream file = new();
        _photo.Save(file, TiffFormat.Info, Options);
        Console.WriteLine($"// {Codec}, parallel {Parallel}: {file.Length} bytes");
    }

    [GlobalCleanup]
    public void Cleanup() => _photo.Dispose();

    private TiffWriterOptions Options => Codec switch
    {
        "Deflate" => new TiffWriterOptions { Compression = TiffCompression.Deflate, TileSize = 256, ParallelCompression = Parallel },
        "Zstd9" => new TiffWriterOptions { Compression = TiffCompression.Zstd, TileSize = 256, ParallelCompression = Parallel },
        "Lzw" => new TiffWriterOptions { Compression = TiffCompression.Lzw, TileSize = 256, ParallelCompression = Parallel },
        "JxlLossless" => new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 256, ParallelCompression = Parallel },
        _ => new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 256, JxlDistance = 1, ParallelCompression = Parallel },
    };

    [Benchmark]
    public long Encode()
    {
        using MemoryStream file = new();
        _photo.Save(file, TiffFormat.Info, Options);
        return file.Length;
    }
}
