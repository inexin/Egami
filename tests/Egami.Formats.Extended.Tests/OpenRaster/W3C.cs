namespace Egami.Formats.Extended.Tests.OpenRaster;

/// <summary>
/// W3C Compositing and Blending Level 1 written out from the specification, as the tests' own reference: straight colors and
/// alpha, 0 to 1.
/// </summary>
internal static class W3C
{
    /// <summary>Composites a source over a backdrop with an OpenRaster <c>composite-op</c>.</summary>
    public static (double R, double G, double B, double A) Composite(string op, (double R, double G, double B, double A) b, (double R, double G, double B, double A) s)
    {
        (double fa, double fb) = op switch
        {
            "svg:plus" or "svg:plus-lighter" => (1d, 1d),
            "svg:dst-in" => (0, s.A),
            "svg:dst-out" => (0, 1 - s.A),
            "svg:src-atop" => (b.A, 1 - s.A),
            "svg:dst-atop" => (1 - b.A, s.A),
            _ => (1, 1 - s.A),
        };
        double[] mixed = Blend(op, [b.R, b.G, b.B], [s.R, s.G, s.B]);
        double[] source = [s.R, s.G, s.B], backdrop = [b.R, b.G, b.B];
        double alpha = Math.Min(1, (s.A * fa) + (b.A * fb));
        double[] result = new double[3];
        for (int i = 0; i < 3; i++)
        {
            double cs = ((1 - b.A) * source[i]) + (b.A * mixed[i]);
            double premultiplied = Math.Min(1, (s.A * fa * cs) + (b.A * fb * backdrop[i]));
            result[i] = alpha > 0 ? Math.Min(1, premultiplied / alpha) : 0;
        }

        return (result[0], result[1], result[2], alpha);
    }

    private static double[] Blend(string op, double[] cb, double[] cs) => op switch
    {
        "svg:hue" => SetLum(SetSat(cs, Sat(cb)), Lum(cb)),
        "svg:saturation" => SetLum(SetSat(cb, Sat(cs)), Lum(cb)),
        "svg:color" => SetLum(cs, Lum(cb)),
        "svg:luminosity" => SetLum(cb, Lum(cs)),
        _ => [Separable(op, cb[0], cs[0]), Separable(op, cb[1], cs[1]), Separable(op, cb[2], cs[2])],
    };

    private static double Separable(string op, double cb, double cs) => op switch
    {
        "svg:multiply" => cb * cs,
        "svg:screen" => Screen(cb, cs),
        "svg:overlay" => HardLight(cs, cb),
        "svg:darken" => Math.Min(cb, cs),
        "svg:lighten" => Math.Max(cb, cs),
        "svg:color-dodge" => cb == 0 ? 0 : cs == 1 ? 1 : Math.Min(1, cb / (1 - cs)),
        "svg:color-burn" => cb == 1 ? 1 : cs == 0 ? 0 : 1 - Math.Min(1, (1 - cb) / cs),
        "svg:hard-light" => HardLight(cb, cs),
        "svg:soft-light" => cs <= 0.5
            ? cb - ((1 - (2 * cs)) * cb * (1 - cb))
            : cb + (((2 * cs) - 1) * ((cb <= 0.25 ? (((16 * cb) - 12) * cb + 4) * cb : Math.Sqrt(cb)) - cb)),
        "svg:difference" => Math.Abs(cb - cs),
        "svg:exclusion" => cb + cs - (2 * cb * cs),
        _ => cs,
    };

    private static double Screen(double cb, double cs) => cb + cs - (cb * cs);

    private static double HardLight(double cb, double cs) => cs <= 0.5 ? cb * (2 * cs) : Screen(cb, (2 * cs) - 1);

    private static double Lum(double[] c) => (0.3 * c[0]) + (0.59 * c[1]) + (0.11 * c[2]);

    private static double Sat(double[] c) => c.Max() - c.Min();

    private static double[] SetLum(double[] c, double l)
    {
        double d = l - Lum(c);
        double[] r = [c[0] + d, c[1] + d, c[2] + d];
        double lum = Lum(r), min = r.Min(), max = r.Max();
        for (int i = 0; i < 3; i++)
        {
            if (min < 0)
            {
                r[i] = lum + ((r[i] - lum) * lum / (lum - min));
            }

            if (max > 1)
            {
                r[i] = lum + ((r[i] - lum) * (1 - lum) / (max - lum));
            }
        }

        return r;
    }

    private static double[] SetSat(double[] c, double s)
    {
        int[] order = [.. Enumerable.Range(0, 3).OrderBy(i => c[i])];
        double[] r = new double[3];
        if (c[order[2]] > c[order[0]])
        {
            r[order[1]] = (c[order[1]] - c[order[0]]) * s / (c[order[2]] - c[order[0]]);
            r[order[2]] = s;
        }

        return r;
    }
}
