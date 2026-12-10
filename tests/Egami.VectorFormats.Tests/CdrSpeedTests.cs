using System.Diagnostics;

using Egami.Pixels;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// The speed gate of step 2.6.7 for CorelDRAW: an A4 page of a few hundred objects with fountains, patterns, dashed outlines
/// with arrowheads and transparency loads and rasterizes at 150 DPI on one thread in a median under 100 ms. The test fails only
/// past a looser bound, as CI machines vary; the output gives the median.
/// </summary>
public class CdrSpeedTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Timing")]
    public void AnA4PageLoadsAndRastersQuickly()
    {
        byte[] data = A4(new CdrFiles(1300));
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };
        VectorRenderOptions render = new() { Dpi = 150, Context = context };

        double[] times = new double[11], loads = new double[11];
        for (int i = -2; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            VectorDrawing drawing = VectorDrawing.Load(data, new VectorLoadOptions { Context = context });
            double load = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(render);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i >= 0)
            {
                times[i] = ms;
                loads[i] = load;
            }

            Assert.Equal(1240, raster.Width);
        }

        Array.Sort(times);
        Array.Sort(loads);
        double median = times[times.Length / 2];
        output.WriteLine($"CDR A4 at 150 DPI, 1 thread: median {median:F1} ms (min {times[0]:F1}, max {times[^1]:F1}), of which loading {loads[loads.Length / 2]:F1} ms");
        Assert.True(median < 400, $"median {median:F1} ms");
    }

    /// <summary>An A4 drawing (210 by 297 mm) of 300 objects in rows: rectangles, ellipses, curves and stars.</summary>
    internal static byte[] A4(CdrFiles w)
    {
        byte[] red = Rgb(220, 30, 30), blue = Rgb(30, 60, 200);
        byte[][] resources =
        [
            w.Uniform(1, red), w.Uniform(2, Cmyk(60, 0, 100, 0)), w.Fountain(3, 1, 30, [(0, red), (100, blue)]),
            w.Fountain(4, 2, 0, [(0, red), (50, Rgb(255, 220, 0)), (100, blue)], pad: 10), Pattern(60, [[true, false], [false, true]]),
            w.TwoColor(5, 60, 0.1, 0.1, red, Rgb(255, 255, 200)), w.Outline(10, 0.01, Rgb(0, 0, 0)),
            w.Outline(11, 0.02, blue, dashes: [4, 2], start: 100, end: 100), Arrow(100, (0, 0, 0), (-3, 1, 0x40), (-3, -1, 0x48)),
        ];
        List<byte[]> objects = [];
        for (int i = 0; i < 300; i++)
        {
            double x = -3.8 + (i % 10 * 0.75), y = 5.5 - (i / 10 * 0.37);
            uint fill = (uint)(1 + (i % 5));
            byte[] geometry = (i % 4) switch
            {
                0 => w.Rect(0.62, -0.28, 0.04),
                1 => Ellipse(0.62, -0.28),
                2 => Curve((0, 0, 0), (0.2, 0.2, 0xC0), (0.4, -0.3, 0xC0), (0.62, 0, 0x80), (0.3, -0.28, 0x48)),
                _ => Curve((0, 0.14, 0), (0.13, -0.04, 0x40)),
            };
            uint kind = i % 4 == 3 ? 0x14u : i % 4 == 0 ? 1u : i % 4 == 1 ? 2u : 3u;
            List<(uint, byte[])> extra = [];
            if (kind == 0x14)
            {
                extra.Add((0x2AF8, w.PolygonArguments(5, 2, 0.14, 0.14)));
            }

            if (i % 7 == 0)
            {
                extra.Add(w.Transparency(400));
            }

            objects.Add(Object(Loda(kind, geometry, fill, i % 6 == 0 ? 11u : 10u, [.. extra]), w.Trfd(tx: x, ty: y)));
            if (i % 20 == 0)
            {
                objects.Add(Object(Loda(3, Curve((0, 0, 0), (0.6, 0.1, 0x40)), outline: 11), w.Trfd(tx: x, ty: y - 0.3)));
            }
        }

        return w.Document(210 / 25.4, 297 / 25.4, resources, [Page([Layer([.. objects])])]);
    }
}
