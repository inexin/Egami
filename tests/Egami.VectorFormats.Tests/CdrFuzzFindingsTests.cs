using Egami.Pixels;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>What the CorelDRAW fuzz runs found: each must load and draw, or fail with Egami's exceptions.</summary>
public class CdrFuzzFindingsTests
{
    private static readonly byte[] s_red = Rgb(255, 0, 0);

    [Fact]
    public void NegativeAndHugeOutlineWidthsDraw()
    {
        CdrFiles w = new();
        byte[] line = Object(Loda(3, Curve((-3, 0, 0), (3, 0, 0x40)), outline: 1), w.Trfd());
        byte[] wide = Object(Loda(3, Curve((0, 0, 0), (1, 1, 0x40)), outline: 2), w.Trfd());
        foreach (int stretch in new[] { 100, 65535 })
        {
            byte[] file = w.Document(10, 5, [w.Outline(1, -0.5, s_red, stretch: stretch), w.Outline(2, 8000, s_red, stretch: stretch, start: 100)], [Page([Layer([line, wide])])]);
            using Raster<Rgba8> raster = CdrDrawTests.Draw(file);
        }
    }

    [Fact]
    public void ABrokenCompressedListIsSkipped()
    {
        // A zlib stream ZLibStream rejects with an IOException rather than an InvalidDataException.
        CdrFiles w = new();
        byte[] broken = List("cmpr", [.. U32(8), .. Zeros(20), 0x78, 0x9C, 0xFF, 0xFF, 0x00, 0x00, 0x12, 0x34, 0x78, 0x9C, 0x03, 0x00]);
        VectorDrawing drawing = VectorDrawing.Load(w.Document(10, 5, [], [Page([])], extra: [broken]));
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.CompressedSkipped");
    }
}
