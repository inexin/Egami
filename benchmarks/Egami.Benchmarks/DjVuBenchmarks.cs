using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// DjVu bilevel pages (tests/images/djvu), one thread: a US letter page at 300 dpi coded by cjb2 lossless and lossy, and a
/// three-page bundle sharing a shape dictionary (minidjvu), loaded as Gray8. tools/djvuref/time-ddjvu.py times DjVuLibre's
/// ddjvu on the same files.
/// </summary>
[MemoryDiagnoser]
public class DjVuBenchmarks
{
    private readonly EgamiContext _context = EgamiContext.Default.WithDjVu() with { MaxParallelism = 1 };
    private byte[] _file = [];

    [Params("letter.djvu", "letter-lossy.djvu", "shared.djvu")]
    public string File { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "tests", "images", "djvu")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        _file = System.IO.File.ReadAllBytes(Path.Combine(root, "tests", "images", "djvu", File));
    }

    [Benchmark]
    public int LoadAll()
    {
        using RasterList pages = Raster.LoadAll(_file, _context);
        return pages.Count;
    }
}
