using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// The speed gate of step 2.6.7: an A4 page of a few hundred shapes with gradients, hatches, line ends, shadows and text loads
/// and rasterizes at 150 DPI on one thread in a median under 100 ms. The test fails only past a looser bound, as CI machines
/// vary; the output gives the median.
/// </summary>
public class OdgSpeedTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Timing")]
    public void AnA4PageLoadsAndRastersQuickly()
    {
        byte[] data = A4();
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };
        VectorRenderOptions render = new() { Dpi = 150, Context = context };

        double[] times = new double[11];
        for (int i = -2; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            VectorDrawing drawing = VectorDrawing.Load(data, new VectorLoadOptions { Context = context });
            using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(render);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i >= 0)
            {
                times[i] = ms;
            }

            Assert.Equal(1240, raster.Width);
        }

        Array.Sort(times);
        double median = times[times.Length / 2];
        output.WriteLine($"A4 at 150 DPI, 1 thread: median {median:F1} ms (min {times[0]:F1}, max {times[^1]:F1})");
        Assert.True(median < 400, $"median {median:F1} ms");
    }

    /// <summary>An A4 drawing like a flow chart or a poster: 300 shapes, a third with text.</summary>
    public static byte[] A4()
    {
        StringBuilder shapes = new();
        string[] styles = ["solid", "grad", "hatch", "line", "shadow"];
        for (int i = 0; i < 300; i++)
        {
            double x = 10 + (i % 10 * 19), y = 10 + (i / 10 * 9.2);
            string style = styles[i % styles.Length];
            string xs = x.ToString(CultureInfo.InvariantCulture), ys = y.ToString(CultureInfo.InvariantCulture);
            string mid = (y + 3.5).ToString(CultureInfo.InvariantCulture), end = (x + 16).ToString(CultureInfo.InvariantCulture);
            string text = i % 3 == 0 ? $"<text:p text:style-name=\"P1\">Step {i}</text:p>" : "";
            string element = (i % 4) switch
            {
                0 => $"<draw:rect draw:style-name=\"{style}\" svg:x=\"{xs}mm\" svg:y=\"{ys}mm\" svg:width=\"16mm\" svg:height=\"7mm\" draw:corner-radius=\"1mm\">{text}</draw:rect>",
                1 => $"<draw:ellipse draw:style-name=\"{style}\" svg:x=\"{xs}mm\" svg:y=\"{ys}mm\" svg:width=\"16mm\" svg:height=\"7mm\">{text}</draw:ellipse>",
                2 => $"<draw:line draw:style-name=\"arrow\" svg:x1=\"{xs}mm\" svg:y1=\"{mid}mm\" svg:x2=\"{end}mm\" svg:y2=\"{mid}mm\"/>",
                _ => $"<draw:path draw:style-name=\"{style}\" svg:x=\"{xs}mm\" svg:y=\"{ys}mm\" svg:width=\"16mm\" svg:height=\"7mm\" svg:viewBox=\"0 0 1600 700\" svg:d=\"M0 700 C400 0 1200 0 1600 700 Z\">{text}</draw:path>",
            };
            shapes.Append(element);
        }

        string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
            + $"<office:document {OdgFiles.Namespaces} office:version=\"1.3\" office:mimetype=\"application/vnd.oasis.opendocument.graphics\">"
            + "<office:styles>"
            + "<draw:gradient draw:name=\"g\" draw:style=\"linear\" draw:start-color=\"#1e5aa8\" draw:end-color=\"#cfe3f7\" draw:angle=\"300\" draw:border=\"0%\"/>"
            + "<draw:hatch draw:name=\"h\" draw:style=\"double\" draw:color=\"#555555\" draw:distance=\"1mm\" draw:rotation=\"450\"/>"
            + "<draw:marker draw:name=\"Arrow\" svg:viewBox=\"0 0 20 30\" svg:d=\"M10 0 L20 30 L0 30 Z\"/>"
            + "<style:style style:name=\"standard\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"solid\" svg:stroke-width=\"0.3mm\" svg:stroke-color=\"#333333\" draw:fill=\"solid\" draw:fill-color=\"#729fcf\" draw:textarea-vertical-align=\"middle\"/>"
            + "<style:text-properties fo:font-family=\"Liberation Sans\" fo:font-size=\"9pt\"/></style:style>"
            + "</office:styles><office:automatic-styles>"
            + "<style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"210mm\" fo:page-height=\"297mm\" fo:margin-left=\"0mm\" fo:margin-top=\"0mm\" fo:margin-right=\"0mm\" fo:margin-bottom=\"0mm\"/></style:page-layout>"
            + Style("solid", "draw:fill-color=\"#ffd27f\"")
            + Style("grad", "draw:fill=\"gradient\" draw:fill-gradient-name=\"g\"")
            + Style("hatch", "draw:fill=\"hatch\" draw:fill-hatch-name=\"h\" draw:fill-hatch-solid=\"true\" draw:fill-color=\"#ffffff\"")
            + Style("line", "draw:fill=\"none\" draw:stroke=\"solid\" svg:stroke-width=\"0.5mm\"")
            + Style("shadow", "draw:shadow=\"visible\" draw:shadow-offset-x=\"0.8mm\" draw:shadow-offset-y=\"0.8mm\" draw:shadow-color=\"#808080\"")
            + Style("arrow", "draw:fill=\"none\" svg:stroke-width=\"0.4mm\" draw:marker-end=\"Arrow\" draw:marker-end-width=\"2.5mm\"")
            + "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:text-align=\"center\"/></style:style>"
            + "</office:automatic-styles>"
            + "<office:master-styles><style:master-page style:name=\"Default\" style:page-layout-name=\"PM1\"/></office:master-styles>"
            + $"<office:body><office:drawing><draw:page draw:name=\"A4\" draw:master-page-name=\"Default\">{shapes}</draw:page></office:drawing></office:body></office:document>";
        return Encoding.UTF8.GetBytes(xml);
    }

    private static string Style(string name, string graphic) => string.Create(
        CultureInfo.InvariantCulture,
        $"<style:style style:name=\"{name}\" style:family=\"graphic\" style:parent-style-name=\"standard\"><style:graphic-properties {graphic}/></style:style>");
}
