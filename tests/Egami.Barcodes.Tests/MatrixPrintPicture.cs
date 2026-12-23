using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>
/// Test pictures of 2D symbols with known answers: every module has a place, a size and a reflectance, pixels take the area
/// average, and values are linear light (200 is 100%, as <see cref="PrintCheckPicture.Options"/> calibrate), so a print check
/// measures what was drawn.
/// </summary>
internal sealed class MatrixPrintPicture
{
    private const int Samples = 8;
    private readonly bool[,] _dark;

    private MatrixPrintPicture(bool[,] dark) => _dark = dark;

    public int Columns => _dark.GetLength(0);

    public int Rows => _dark.GetLength(1);

    /// <summary>Gets or sets how many pixels a module is wide, and high.</summary>
    public double Module { get; set; } = 8;

    /// <summary>Gets or sets how far right and down of a whole pixel the symbol starts, in pixels.</summary>
    public double Phase { get; set; }

    /// <summary>Gets or sets how much taller than wide the modules are.</summary>
    public double Stretch { get; set; } = 1;

    public double Paper { get; set; } = 100;

    public double Ink { get; set; }

    public int Quiet { get; set; } = 5;

    /// <summary>Gets or sets by how much of a module every dark module is too large (negative: too small).</summary>
    public double Growth { get; set; }

    /// <summary>Gets or sets the standard deviation of a Gaussian blur, in modules.</summary>
    public double Blur { get; set; }

    /// <summary>Gets the reflectance of single modules that differ from paper or ink; outside the symbol is the quiet zone.</summary>
    public Dictionary<(int X, int Y), double> Levels { get; } = [];

    /// <summary>Gets or sets where a point of the symbol is printed, in modules; used to misplace a part of the grid.</summary>
    public Func<double, double, (double U, double V)> Misplace { get; set; } = (u, v) => (u, v);

    public static MatrixPrintPicture Of(Barcode barcode)
    {
        using Raster<Gray8> raster = barcode.ToRaster(1, new BarcodeDrawOptions { QuietZone = false });
        var dark = new bool[raster.Width, raster.Height];
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                dark[x, y] = raster.Row(y)[x].L < 128;
            }
        }

        return new MatrixPrintPicture(dark);
    }

    public bool IsDark(int x, int y) => x >= 0 && x < Columns && y >= 0 && y < Rows && _dark[x, y];

    /// <summary>Prints a module the other way.</summary>
    public void Flip(int x, int y) => Levels[(x, y)] = IsDark(x, y) ? Paper : Ink;

    private double At(double u, double v)
    {
        (u, v) = Misplace(u, v);
        int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
        if (Levels.TryGetValue((x, y), out double own))
        {
            return own;
        }

        // Grown modules: dark where any corner of a square that size around the point is; shrunk ones where all are.
        double half = Math.Abs(Growth) / 2;
        bool dark = IsDark(x, y);
        if (half > 0 && dark == (Growth < 0))
        {
            foreach ((double du, double dv) in (ReadOnlySpan<(double, double)>)[(-half, -half), (half, -half), (-half, half), (half, half)])
            {
                if (IsDark((int)Math.Floor(u + du), (int)Math.Floor(v + dv)) != dark)
                {
                    dark = !dark;
                    break;
                }
            }
        }

        return dark ? Ink : Paper;
    }

    public Raster<Gray8> Draw()
    {
        int width = (int)Math.Round((Columns + (2 * Quiet)) * Module);
        int height = (int)Math.Round((Rows + (2 * Quiet)) * Module * Stretch);
        var values = new double[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double sum = 0;
                for (int j = 0; j < Samples; j++)
                {
                    double v = ((y - Phase + ((j + 0.5) / Samples)) / (Module * Stretch)) - Quiet;
                    for (int i = 0; i < Samples; i++)
                    {
                        sum += At(((x - Phase + ((i + 0.5) / Samples)) / Module) - Quiet, v);
                    }
                }

                values[(y * width) + x] = sum / (Samples * Samples);
            }
        }

        if (Blur > 0)
        {
            values = Blurred(values, width, height, Blur * Module);
        }

        Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        raster.Metadata.ColorSpace = ColorSpaceHint.Linear;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                raster.Row(y)[x] = new Gray8((byte)Math.Clamp(Math.Round(values[(y * width) + x] * 2), 0, 255));
            }
        }

        return raster;
    }

    private static double[] Blurred(double[] values, int width, int height, double sigma)
    {
        int radius = (int)Math.Ceiling(3 * sigma);
        double[] kernel = [.. Enumerable.Range(-radius, (2 * radius) + 1).Select(k => Math.Exp(-0.5 * k * k / (sigma * sigma)))];
        double total = kernel.Sum();
        var across = new double[values.Length];
        var result = new double[values.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            double[] from = pass == 0 ? values : across, to = pass == 0 ? across : result;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    double sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int px = pass == 0 ? Math.Clamp(x + k, 0, width - 1) : x;
                        int py = pass == 0 ? y : Math.Clamp(y + k, 0, height - 1);
                        sum += kernel[k + radius] * from[(py * width) + px];
                    }

                    to[(y * width) + x] = sum / total;
                }
            }
        }

        return result;
    }
}
