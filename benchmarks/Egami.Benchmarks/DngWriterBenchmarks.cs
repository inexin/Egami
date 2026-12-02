using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Formats.Extended.Raw;

namespace Egami.Benchmarks;

/// <summary>
/// DNG writing, one thread, without a preview: <see cref="RawBenchmarks"/>' 3000 × 2000 14-bit DNG converted with lossless
/// JPEG tiles, lossless JPEG XL (2 × 2 fields at Adobe's effort 7, and at 5, which Egami used before it wrote fields) and lossy JPEG XL at Adobe's mosaic distance of 0.2. The
/// comparisons with Adobe DNG Converter on real camera files live in egami-compare (DngWriteGateTests, DngJxlWriteGateTests).
/// </summary>
[MemoryDiagnoser]
public class DngWriterBenchmarks
{
    private readonly EgamiContext _context = EgamiContext.Default.WithRaw() with { MaxParallelism = 1 };
    private byte[] _file = [];
    private DngWriterOptions _options = new();

    [Params("LosslessJpeg", "JpegXl", "JpegXlEffort5", "JpegXlLossy")]
    public string Compression { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _file = RawBenchmarks.Dng();
        _options = Compression switch
        {
            "JpegXl" => new DngWriterOptions { Compression = DngCompression.JpegXl, Preview = DngPreview.None, ParallelCompression = false },
            "JpegXlEffort5" => new DngWriterOptions { Compression = DngCompression.JpegXl, JxlEffort = 5, Preview = DngPreview.None, ParallelCompression = false },
            "JpegXlLossy" => new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = 0.2f, Preview = DngPreview.None, ParallelCompression = false },
            _ => new DngWriterOptions { Preview = DngPreview.None, ParallelCompression = false },
        };
    }

    [Benchmark]
    public long Convert()
    {
        using MemoryStream input = new(_file, false);
        using MemoryStream output = new();
        RawFormat.ConvertToDng(input, output, _options, _context);
        return output.Length;
    }
}
