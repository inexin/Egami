using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
using Egami.Formats.Jbig2;

namespace Egami.Benchmarks;

/// <summary>
/// JBIG2 encode of DjVu pages (tests/images/djvu): the page's mask as one generic region, and the page's own JB2 shapes and
/// blits as a symbol dictionary and text region (with a shared dictionary's shapes as globals, coded once in setup).
/// </summary>
[MemoryDiagnoser]
public class Jbig2EncoderBenchmarks
{
    private byte[] _rows = [];
    private Jbig2Page _page = new(1, 1);
    private List<Jbig2Symbol>? _shared;

    [Params("letter.djvu", "shared.djvu")]
    public string File { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "tests", "images", "djvu")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        using DjVuBook book = DjVuBook.Open(Path.Combine(root, "tests", "images", "djvu", File), EgamiContext.Default.WithDjVu());
        using DjVuPage page = book.ReadPage(0);
        _shared = page.SharedShapes is null ? null : [.. page.SharedShapes.Shapes.Select(Symbol)];
        _page = new Jbig2Page(page.Width, page.Height) { Resolution = page.Resolution };
        foreach (DjVuShape shape in page.Shapes)
        {
            _page.Symbols.Add(Symbol(shape));
        }

        int stride = (page.Width + 7) / 8;
        _rows = new byte[stride * page.Height];
        foreach (DjVuBlit blit in page.Blits)
        {
            _page.Placements.Add(new Jbig2Placement(blit.Shape, blit.X, blit.Y));
            DjVuShape shape = page.ShapeOf(blit);
            int shapeStride = (shape.Width + 7) / 8;
            for (int sy = 0; sy < shape.Height; sy++)
            {
                for (int sx = 0; sx < shape.Width; sx++)
                {
                    int x = blit.X + sx, y = blit.Y + sy;
                    if ((uint)x < (uint)page.Width && (uint)y < (uint)page.Height && ((shape.Rows.Span[(sy * shapeStride) + (sx >> 3)] >> (7 - (sx & 7))) & 1) != 0)
                    {
                        _rows[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
        }
    }

    [Benchmark(Baseline = true)]
    public int Generic() => Jbig2Encoder.Encode(_rows, _page.Width, _page.Height).Length;

    [Benchmark]
    public int Symbols() => Jbig2Encoder.Encode(_page, _shared).Length;

    private static Jbig2Symbol Symbol(DjVuShape shape)
    {
        return shape.Width == 0 ? new Jbig2Symbol(1, 1, new byte[1]) : new Jbig2Symbol(shape.Width, shape.Height, shape.Rows);
    }
}
