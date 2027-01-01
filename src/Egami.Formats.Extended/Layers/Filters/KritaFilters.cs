using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Egami.Formats.Extended.Layers.Filters;

/// <summary>
/// Krita's filters, as its own files and exports behave. They work on the layer's stored values; the settings are the
/// <c>param</c> elements of a filter's configuration, all kept as text.
/// </summary>
internal static class KritaFilters
{
    /// <summary>The colors a side of the grid a lightness curve is read through.</summary>
    public const int Grid = 33;

    /// <summary>Returns the filter, or <see langword="null"/> when Egami has none for it or for its settings.</summary>
    /// <param name="filter">The filter as the file has it.</param>
    /// <param name="gray">Whether the pixels are gray.</param>
    /// <param name="floating">Whether their values reach past 0 and 1.</param>
    /// <param name="cache">Where the filter's lightness grid is kept.</param>
    public static LayerFilter? Create(LayeredFilter filter, bool gray, bool floating, KritaFilterCache cache)
    {
        LayerFilter? made = filter.Operation switch
        {
            "gaussian blur" => GaussianBlur(filter),
            "invert" => Colors(static c => Vector3.One - c),
            "desaturate" => Desaturate(filter),

            // For gray pixels these keep their channels in another order, which no file has shown.
            "levels" when !gray => Levels(filter, cache),
            "perchannel" when !gray => Curves(filter),
            "hsvadjustment" when !gray => HueSaturation(filter),
            _ => null,
        };
        if (made is null)
        {
            return null;
        }

        Action<FilterPixels> run = made.Run;
        return made with
        {
            Run = floating ? run : pixels =>
            {
                run(pixels);
                pixels.Clamp();
            },
            Opacity = filter.Opacity,
        };
    }

    private static LayerFilter Colors(Func<Vector3, Vector3> map) => new(pixels => pixels.MapColors(map));

    private static LayerFilter? GaussianBlur(LayeredFilter filter)
    {
        float horizontal = Number(filter, "horizRadius", 5), vertical = Number(filter, "vertRadius", 5);
        if (!(horizontal >= 0 && horizontal <= 1000 && vertical >= 0 && vertical <= 1000))
        {
            return null;
        }

        // The radius is a Gaussian's of σ = 0.3 radius + 0.3, as Krita's exports fit.
        float x = horizontal > 0 ? (0.3f * horizontal) + 0.3f : 0, y = vertical > 0 ? (0.3f * vertical) + 0.3f : 0;
        return new LayerFilter(pixels => pixels.Blur(x, y, clamp: true)) { WholeCanvas = true };
    }

    private static LayerFilter? Desaturate(LayeredFilter filter)
    {
        static float Max(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z));
        static float Min(Vector3 c) => Math.Min(c.X, Math.Min(c.Y, c.Z));
        Func<Vector3, float>? value = Number(filter, "type", 0) switch
        {
            0 => static c => (Max(c) + Min(c)) / 2,
            1 => static c => Vector3.Dot(c, new Vector3(0.2126f, 0.7152f, 0.0722f)),
            2 => static c => Vector3.Dot(c, new Vector3(0.299f, 0.587f, 0.114f)),
            3 => static c => (c.X + c.Y + c.Z) / 3,
            4 => Min,
            5 => Max,
            _ => null,
        };
        return value is null ? null : Colors(c => new Vector3(value(c)));
    }

    /// <summary>
    /// Levels on each color channel, or on CIE L* alone, the color kept. A level is
    /// <c>black;white;gamma;output black;output white</c>, each 0 to 1 but gamma.
    /// </summary>
    private static LayerFilter? Levels(LayeredFilter filter, KritaFilterCache cache)
    {
        string mode = Text(filter, "mode");
        if (mode.Length == 0 || mode == "lightness")
        {
            float[]? level = filter.Settings.ContainsKey("lightness")
                ? Level(Text(filter, "lightness"))
                : [Number(filter, "blackvalue", 0) / 255, Number(filter, "whitevalue", 255) / 255, Number(filter, "gammavalue", 1), Number(filter, "outblackvalue", 0) / 255, Number(filter, "outwhitevalue", 255) / 255];
            if (level is null || level[2] <= 0)
            {
                return null;
            }

            // Krita's exports fit a color-managed transform as it is commonly precomputed: the curve as 256 entries, and the
            // whole conversion as a grid of 33 colors a side, interpolated.
            float[]? curve = Table(level);
            var levels5 = (level[0], level[1], level[2], level[3], level[4]);
            // Made when the filter first draws: a filter is also built only to see whether Egami applies it.
            return new LayerFilter(pixels =>
            {
                Vector3[] made = cache.LightnessGrid(levels5, curve, pixels.Work);
                pixels.MapColors(c => Interpolate(made, c));
            })
            { Tables = TableBytes(curve) };
        }

        if (mode != "channels")
        {
            return null;
        }

        float[]?[] levels = new float[]?[4];
        for (int i = 0; i < levels.Length; i++)
        {
            string text = Text(filter, "channel_" + i.ToString(CultureInfo.InvariantCulture));
            if (text.Length > 0 && ((levels[i] = Level(text)) is null || levels[i]![2] <= 0))
            {
                return null;
            }
        }

        float[]? red = Table(levels[0]), green = Table(levels[1]), blue = Table(levels[2]), alpha = Table(levels[3]);
        LayerFilter colors = Colors(c => new Vector3(Look(red, c.X), Look(green, c.Y), Look(blue, c.Z)));
        LayerFilter levelled = alpha is null ? colors : new LayerFilter(pixels =>
        {
            colors.Run(pixels);
            pixels.MapAlpha(a => Look(alpha, a));
        });
        return levelled with { Tables = TableBytes(red, green, blue, alpha) };

        // A level is a table of 256 entries in Krita's exports; null for one that changes nothing.
        static float[]? Table(float[]? level) => level is null or [0, 1, 1, 0, 1] ? null : [.. Enumerable.Range(0, 256).Select(i => Apply(level, i / 255f))];

        static float[]? Level(string text)
        {
            string[] parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries);
            float[] level = new float[5];
            if (parts.Length != level.Length)
            {
                return null;
            }

            for (int i = 0; i < level.Length; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out level[i]) || !float.IsFinite(level[i]))
                {
                    return null;
                }
            }

            return level;
        }

        static float Apply(float[] l, float v)
        {
            float t = Math.Clamp(l[1] != l[0] ? (v - l[0]) / (l[1] - l[0]) : v - l[0], 0, 1);
            if (l[2] != 1)
            {
                t = MathF.Pow(t, 1 / l[2]);
            }

            return l[3] + (t * (l[4] - l[3]));
        }
    }

    /// <summary>
    /// Curves: <c>curve1</c> to <c>curve4</c> for red, green, blue and alpha, then <c>curve0</c> for the three colors; points are
    /// <c>x,y;</c> pairs joined by a natural cubic spline. Krita's further curves (hue, saturation, lightness) are not applied,
    /// nor is a curve with a corner point.
    /// </summary>
    private static LayerFilter? Curves(LayeredFilter filter)
    {
        float[]?[] curves = new float[]?[8];
        for (int i = 0; i < curves.Length; i++)
        {
            string text = Text(filter, "curve" + i.ToString(CultureInfo.InvariantCulture));
            List<(double X, double Y)> points = [];
            List<double> corners = [];
            foreach (string pair in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = pair.Split(',');
                if (parts.Length < 2 || points.Count >= 1000
                    || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) || !(x >= 0 && x <= 1)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) || !(y >= 0 && y <= 1))
                {
                    return null;
                }

                points.Add((x, y));

                // A third field marks a corner, or something else the spline does not do.
                if (parts.Length > 2 && parts[2].Length > 0)
                {
                    corners.Add(x);
                }
            }

            if (points.Count == 0 || (points is [(0, 0), (1, 1)]))
            {
                continue;
            }

            // At the ends and on a straight line a corner changes nothing.
            if (corners.Count > 0 && !points.All(p => p.X == p.Y))
            {
                double first = points.Min(p => p.X), last = points.Max(p => p.X);
                if (corners.Exists(x => x > first && x < last))
                {
                    return null;
                }
            }

            // A straight line from 0 to 1 is what a curve not touched keeps, whatever its channel; others past alpha are not applied.
            if (i > 4)
            {
                if (points.All(p => p.X == p.Y))
                {
                    continue;
                }

                return null;
            }

            curves[i] = Spline(points);
        }

        LayerFilter colors = Colors(c => new Vector3(
            Look(curves[0], Look(curves[1], c.X)),
            Look(curves[0], Look(curves[2], c.Y)),
            Look(curves[0], Look(curves[3], c.Z))));
        LayerFilter curved = curves[4] is null ? colors : new LayerFilter(pixels =>
        {
            colors.Run(pixels);
            pixels.MapAlpha(a => Look(curves[4], a));
        });
        return curved with { Tables = TableBytes(curves) };
    }

    private static long TableBytes(params ReadOnlySpan<float[]?> tables)
    {
        long bytes = 0;
        foreach (float[]? table in tables)
        {
            bytes += (long)(table?.Length ?? 0) * sizeof(float);
        }

        return bytes;
    }

    /// <summary>Returns the grid's colors with their CIE L* read through the curve.</summary>
    public static Vector3[] LightnessGrid(float[]? curve)
    {
        Vector3[] grid = new Vector3[Grid * Grid * Grid];
        for (int i = 0; i < grid.Length; i++)
        {
            Vector3 lab = Lab50.From(new Vector3(i / (Grid * Grid), i / Grid % Grid, i % Grid) / (Grid - 1));
            lab.X = Look(curve, lab.X / 100) * 100;
            grid[i] = Lab50.To(lab);
        }

        return grid;
    }

    /// <summary>Reads a value from samples evenly over 0 to 1, or keeps it for no table.</summary>
    private static float Look(float[]? table, float v)
    {
        if (table is null)
        {
            return v;
        }

        float at = Math.Clamp(v, 0, 1) * (table.Length - 1);
        int i = Math.Min((int)at, table.Length - 2);
        return float.Lerp(table[i], table[i + 1], at - i);
    }

    /// <summary>Reads a color from a grid of <see cref="Grid"/> colors a side, red changing slowest, within its tetrahedron.</summary>
    private static Vector3 Interpolate(Vector3[] grid, Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * (Grid - 1);
        int r = Math.Min((int)c.X, Grid - 2), g = Math.Min((int)c.Y, Grid - 2), b = Math.Min((int)c.Z, Grid - 2);
        float x = c.X - r, y = c.Y - g, z = c.Z - b;
        int at = (((r * Grid) + g) * Grid) + b;
        const int R = Grid * Grid, G = Grid, B = 1;

        // From the cell's first corner to its last, one edge at a time, the longest share first.
        (int first, int second, float most, float middle, float least) = x >= y
            ? y >= z ? (R, G, x, y, z) : x >= z ? (R, B, x, z, y) : (B, R, z, x, y)
            : x >= z ? (G, R, y, x, z) : y >= z ? (G, B, y, z, x) : (B, G, z, y, x);
        Vector3 start = grid[at], one = grid[at + first], two = grid[at + first + second];
        return start + ((one - start) * most) + ((two - one) * middle) + ((grid[at + R + G + B] - two) * least);
    }

    /// <summary>Returns 4097 samples of the natural cubic spline through the points, flat beyond the first and last, within 0 to 1.</summary>
    private static float[] Spline(List<(double X, double Y)> points)
    {
        points.Sort((a, b) => a.X.CompareTo(b.X));
        for (int i = points.Count - 1; i > 0; i--)
        {
            if (points[i].X - points[i - 1].X < 1e-6)
            {
                points.RemoveAt(i);
            }
        }

        int n = points.Count;
        double[] second = new double[n], work = new double[n];
        for (int i = 1; i < n - 1; i++)
        {
            double left = points[i].X - points[i - 1].X, right = points[i + 1].X - points[i].X;
            double sig = left / (left + right), p = (sig * second[i - 1]) + 2;
            second[i] = (sig - 1) / p;
            double slope = ((points[i + 1].Y - points[i].Y) / right) - ((points[i].Y - points[i - 1].Y) / left);
            work[i] = ((6 * slope / (left + right)) - (sig * work[i - 1])) / p;
        }

        for (int i = n - 2; i > 0; i--)
        {
            second[i] = (second[i] * second[i + 1]) + work[i];
        }

        float[] table = new float[4097];
        int at = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double x = i / (double)(table.Length - 1), y;
            if (x <= points[0].X)
            {
                y = points[0].Y;
            }
            else if (x >= points[n - 1].X)
            {
                y = points[n - 1].Y;
            }
            else
            {
                while (x > points[at + 1].X)
                {
                    at++;
                }

                double h = points[at + 1].X - points[at].X, a = (points[at + 1].X - x) / h, b = 1 - a;
                y = (a * points[at].Y) + (b * points[at + 1].Y) + ((((a * a * a) - a) * second[at]) + (((b * b * b) - b) * second[at + 1])) * h * h / 6;
            }

            table[i] = (float)Math.Clamp(y, 0, 1);
        }

        return table;
    }

    /// <summary>
    /// Hue (degrees), saturation and lightness (percent) in HSV or HSL: the hue turns, the saturation grows by 1 + s + 2s² (or
    /// shrinks by 1 + s), and the color moves toward white or black. Colorizing gives every pixel one hue and saturation at the
    /// lightness of its luma.
    /// </summary>
    private static LayerFilter? HueSaturation(LayeredFilter filter)
    {
        float type = Number(filter, "type", 1);
        bool colorize = Text(filter, "colorize") == "true";
        if (type is not (0 or 1) || Text(filter, "compatibilityMode") == "true")
        {
            return null;
        }

        float hue = Number(filter, "h", 0), s = Number(filter, "s", 0) / 100, v = Math.Clamp(Number(filter, "v", 0) / 100, -1, 1);
        float scale = s > 0 ? 1 + s + (2 * s * s) : Math.Max(1 + s, 0);
        Vector3 Lighten(Vector3 c) => v < 0 ? c * (1 + v) : c + ((Vector3.One - c) * v);
        float turn = ((hue % 360) + 360) % 360;
        Vector3 Change(Vector3 c)
        {
            if (colorize)
            {
                return Hsl.To(turn, Math.Clamp(s, 0, 1), Math.Clamp(Vector3.Dot(Lighten(c), new Vector3(0.2126f, 0.7152f, 0.0722f)), 0, 1));
            }

            if (type == 0)
            {
                // HSV: hue and saturation, then lightness. The chroma stops at 1, not the saturation, so channels can go
                // below 0 and the lightness can bring them back; what stays below keeps its hue and value.
                (float h, float saturation, float value) = Hsl.FromHsv(c);
                c = Lighten(saturation <= 0 ? c : Hsl.ToHsv((h + turn) % 360, Math.Min(saturation * scale, 1 / value), value));
                (float max, float min) = Extremes(c);
                return min < 0 && max > 0 ? new Vector3(max) - ((new Vector3(max) - c) * (max / (max - min))) : c;
            }

            if (v >= 0)
            {
                // HSL, lighter: lightness, then hue and saturation.
                c = Lighten(c);
                (float h, float saturation, float light) = Hsl.From(c);
                return saturation <= 0 ? c : Hsl.To((h + turn) % 360, Math.Min(saturation * scale, 1), light);
            }
            else
            {
                // HSL, darker: hue and saturation, the chroma stopping at 1, then lightness, and only then the gamut.
                (float h, float saturation, float light) = Hsl.From(c);
                if (saturation > 0)
                {
                    float range = 1 - MathF.Abs((2 * light) - 1);
                    c = Hsl.To((h + turn) % 360, Math.Min(range * saturation * scale, 1) / range, light);
                }

                c = Lighten(c);
                (float max, float min) = Extremes(c);
                float middle = (max + min) / 2, most = 1 - MathF.Abs((2 * middle) - 1);
                // Values past 1 leave no gamut to bring the color into.
                return most > 0 && max - min > most ? new Vector3(middle) + ((c - new Vector3(middle)) * (most / (max - min))) : c;
            }
        }

        static (float, float) Extremes(Vector3 c) => (Math.Max(c.X, Math.Max(c.Y, c.Z)), Math.Min(c.X, Math.Min(c.Y, c.Z)));

        return Colors(Change);
    }

    private static string Text(LayeredFilter filter, string name) => filter.Settings.TryGetValue(name, out object? value) ? value as string ?? "" : "";

    private static float Number(LayeredFilter filter, string name, float fallback) =>
        float.TryParse(Text(filter, name), NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number) ? number : fallback;

    /// <summary>CIE L*a*b* under D50, from and to sRGB, as a color-managed app converts.</summary>
    private static class Lab50
    {
        private const float Epsilon = 216f / 24389, Kappa = 24389f / 27;

        public static Vector3 From(Vector3 c)
        {
            float r = FilterPixels.Decode(c.X), g = FilterPixels.Decode(c.Y), b = FilterPixels.Decode(c.Z);
            float x = F(((0.4360747f * r) + (0.3850649f * g) + (0.1430804f * b)) / 0.96422f);
            float y = F((0.2225045f * r) + (0.7168786f * g) + (0.0606169f * b));
            float z = F(((0.0139322f * r) + (0.0971045f * g) + (0.7141733f * b)) / 0.82521f);
            return new Vector3((116 * y) - 16, 500 * (x - y), 200 * (y - z));

            static float F(float t) => t > Epsilon ? MathF.Cbrt(t) : ((Kappa * t) + 16) / 116;
        }

        public static Vector3 To(Vector3 lab)
        {
            float fy = (lab.X + 16) / 116, fx = fy + (lab.Y / 500), fz = fy - (lab.Z / 200);
            float x = Inverse(fx) * 0.96422f, y = Inverse(fy), z = Inverse(fz) * 0.82521f;
            float r = (3.1338561f * x) - (1.6168667f * y) - (0.4906146f * z);
            float g = (-0.9787684f * x) + (1.9161415f * y) + (0.0334540f * z);
            float b = (0.0719453f * x) - (0.2289914f * y) + (1.4052427f * z);
            return new Vector3(Encoded(r), Encoded(g), Encoded(b));

            static float Inverse(float f) => f * f * f > Epsilon ? f * f * f : ((116 * f) - 16) / Kappa;
            static float Encoded(float v) => FilterPixels.Encode(Math.Clamp(v, 0, 1));
        }
    }
}

/// <summary>
/// The Krita filters of one document: each is made once for its operation and settings, which filters that name one settings
/// file share, and lightness grids are shared by equal levels. The lookup tables and grids kept take no more than a byte limit;
/// what does not fit is made again when it is needed.
/// </summary>
/// <param name="gray">Whether the document's pixels are gray.</param>
/// <param name="floating">Whether their values reach past 0 and 1.</param>
/// <param name="maxBytes">The most the tables and grids kept may take.</param>
internal sealed class KritaFilterCache(bool gray, bool floating, long maxBytes)
{
    // A grid takes 431 KB, so only so many are kept.
    private const int KeptGrids = 64;

    // The first grids are part of any load's cost; each one made after them counts as filter work.
    private const int FreeGrids = 8;

    private readonly ConcurrentDictionary<(string Operation, IReadOnlyDictionary<string, object> Settings), LayerFilter?> _made = new();
    private readonly Dictionary<(float, float, float, float, float), Vector3[]> _grids = [];
    private int _gridsMade;
    private long _kept;

    /// <summary>Returns how to apply a filter, or <see langword="null"/> for one Egami does not apply.</summary>
    public LayerFilter? Filter(LayeredFilter filter) => Filter(filter, out _);

    /// <summary>
    /// <see cref="Filter(LayeredFilter)"/>, with the bytes of the lookup tables this call made, for a load to count.
    /// </summary>
    public LayerFilter? Filter(LayeredFilter filter, out long tables)
    {
        tables = 0;
        if (filter.IsBlended)
        {
            return null;
        }

        var key = (filter.Operation, filter.Settings);
        if (!_made.TryGetValue(key, out LayerFilter? made))
        {
            made = KritaFilters.Create(filter, gray, floating, this);
            tables = made?.Tables ?? 0;
            if (TryKeep(tables) && !_made.TryAdd(key, made))
            {
                Interlocked.Add(ref _kept, -tables);
            }
        }

        return made is null ? null : made with { Opacity = filter.Opacity };
    }

    /// <summary>Returns the grid for a lightness curve, made from <paramref name="levels"/>.</summary>
    public Vector3[] LightnessGrid((float, float, float, float, float) levels, float[]? curve, LayerWork? work)
    {
        lock (_grids)
        {
            if (_grids.TryGetValue(levels, out Vector3[]? grid))
            {
                return grid;
            }

            if (_gridsMade >= FreeGrids)
            {
                work?.Add(KritaFilters.Grid * KritaFilters.Grid * KritaFilters.Grid);
            }

            _gridsMade++;
            grid = KritaFilters.LightnessGrid(curve);
            if (_grids.Count < KeptGrids && TryKeep((long)grid.Length * Unsafe.SizeOf<Vector3>()))
            {
                _grids.Add(levels, grid);
            }

            return grid;
        }
    }

    private bool TryKeep(long bytes)
    {
        if (Interlocked.Add(ref _kept, bytes) <= maxBytes)
        {
            return true;
        }

        Interlocked.Add(ref _kept, -bytes);
        return false;
    }
}
