using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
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

    /// <summary>Every page read as its parts (shapes, blits, layers) with <see cref="DjVuBook"/>.</summary>
    [Benchmark]
    public int ReadParts()
    {
        using DjVuBook book = DjVuBook.Open(_file, _context);
        int blits = 0;
        for (int i = 0; i < book.PageCount; i++)
        {
            using DjVuPage page = book.ReadPage(i);
            blits += page.Blits.Count;
        }

        return blits;
    }
}

/// <summary>
/// DjVu colour and gray pages (tests/images/djvu): every such file of the corpus, one thread, loaded in its natural pixel type.
/// tools/djvuref/time-ddjvu.py --colour times DjVuLibre's ddjvu on the same files.
/// </summary>
[MemoryDiagnoser]
public class DjVuColourBenchmarks
{
    private readonly EgamiContext _context = EgamiContext.Default.WithDjVu() with { MaxParallelism = 1 };
    private byte[] _file = [];

    [ParamsSource(nameof(Files))]
    public string File { get; set; } = string.Empty;

    public static IEnumerable<string> Files()
    {
        using System.Text.Json.JsonDocument manifest = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(Root(), "tests", "images", "djvu", "manifest.json")));
        foreach (System.Text.Json.JsonProperty file in manifest.RootElement.GetProperty("files").EnumerateObject())
        {
            if (file.Value.GetProperty("references")[0].GetString()!.EndsWith(".png", StringComparison.Ordinal))
            {
                yield return file.Name + ".djvu";
            }
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        _file = System.IO.File.ReadAllBytes(Path.Combine(Root(), "tests", "images", "djvu", File));
    }

    [Benchmark]
    public int LoadAll()
    {
        using RasterList pages = Raster.LoadAll(_file, _context);
        return pages.Count;
    }

    private static string Root()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "tests", "images", "djvu")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        return root;
    }
}
