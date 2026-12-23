using System.Numerics;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>
/// Test pictures of linear barcodes with known answers: every bar and space has an exact width and reflectance, pixels take the
/// area average, and values are linear light (200 is 100%), so a print check measures what was drawn.
/// </summary>
internal sealed class PrintCheckPicture
{
    private const byte White = 200;

    private readonly List<(double From, double To, double Reflectance)> _marks = [];

    private PrintCheckPicture(double[] widths) => Widths = widths;

    /// <summary>The widths of the elements in modules, bar first.</summary>
    public double[] Widths { get; }

    public double Paper { get; set; } = 100;

    public double Ink { get; set; }

    public double QuietBefore { get; set; } = 12;

    public double QuietAfter { get; set; } = 12;

    /// <summary>Gets or sets how many pixels a module is wide.</summary>
    public double Module { get; set; } = 10;

    /// <summary>Gets the reflectance of single elements that differ from paper or ink.</summary>
    public Dictionary<int, double> Levels { get; } = [];

    public static PrintCheckPicture Of(Barcode barcode)
    {
        using Raster<Gray8> raster = barcode.ToRaster(1, new BarcodeDrawOptions { QuietZone = false });
        var widths = new List<double>();
        ReadOnlySpan<Gray8> row = raster.Row(0);
        for (int x = 0, start = 0; x <= row.Length; x++)
        {
            if (x == row.Length || (x > 0 && row[x].L != row[x - 1].L))
            {
                widths.Add(x - start);
                start = x;
            }
        }

        // The first and last modules of a DataBar are spaces.
        if (row[0].L != 0)
        {
            widths.RemoveAt(0);
        }

        if (widths.Count % 2 == 0)
        {
            widths.RemoveAt(widths.Count - 1);
        }

        return new PrintCheckPicture([.. widths]);
    }

    /// <summary>The left edge of an element, in modules from the left of the picture.</summary>
    public double Left(int element) => QuietBefore + Widths.Take(element).Sum();

    /// <summary>Moves the edge between an element and the next one, in modules.</summary>
    public void MoveEdge(int element, double by)
    {
        Widths[element] += by;
        Widths[element + 1] -= by;
    }

    /// <summary>Puts a stripe of another reflectance over a part of an element, both in modules.</summary>
    public void Mark(int element, double from, double width, double reflectance) =>
        _marks.Add((Left(element) + from, Left(element) + from + width, reflectance));

    public Raster<Gray8> Draw(int height = 60)
    {
        var spans = new List<(double From, double To, double Reflectance)>();
        double x = QuietBefore;
        for (int i = 0; i < Widths.Length; i++)
        {
            double level = Levels.TryGetValue(i, out double own) ? own : i % 2 == 0 ? Ink : Paper;
            spans.Add((x * Module, (x + Widths[i]) * Module, level));
            x += Widths[i];
        }

        spans.AddRange(_marks.Select(m => (m.From * Module, m.To * Module, m.Reflectance)));
        int width = (int)Math.Round((x + QuietAfter) * Module);
        var line = new Gray8[width];
        for (int pixel = 0; pixel < width; pixel++)
        {
            double value = Paper;
            foreach ((double from, double to, double reflectance) in spans)
            {
                double cover = Math.Min(pixel + 1, to) - Math.Max(pixel, from);
                if (cover > 0)
                {
                    // Later spans lie on top: the share they cover takes their reflectance.
                    value += Math.Min(1, cover) * (reflectance - (Covered(spans, from, pixel) ?? Paper));
                }
            }

            line[pixel] = new Gray8((byte)Math.Clamp(Math.Round(value * White / 100), 0, 255));
        }

        Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        raster.Metadata.ColorSpace = ColorSpaceHint.Linear;
        for (int y = 0; y < height; y++)
        {
            line.CopyTo(raster.Row(y));
        }

        return raster;
    }

    /// <summary>The reflectance a mark is drawn over: that of the element that holds it, or nothing for an element.</summary>
    private static double? Covered(List<(double From, double To, double Reflectance)> spans, double from, int pixel)
    {
        foreach ((double f, double t, double reflectance) in spans)
        {
            if (f < from && t > from && f <= pixel && t >= pixel + 1)
            {
                return reflectance;
            }
        }

        return null;
    }

    /// <summary>The options that read a drawn picture as it is: 200 is all the light, 0 none.</summary>
    public static BarcodePrintCheckOptions Options => new()
    {
        Calibration = new BarcodePrintCalibration(White, 1, 0, 0),
        AcceptClipped = true,
    };
}
