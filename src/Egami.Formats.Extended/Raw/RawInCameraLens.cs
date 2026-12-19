using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The lens corrections a camera records in every raw file, expressed as the DNG opcodes a develop and a DNG writer already
/// handle: Fujifilm's distortion (tag 0xF00B) and vignetting (0xF010) tables of the raw IFD, and Panasonic's distortion words
/// (tag 0x0119). The table layouts, fits and limits are craft-raw's (see THIRD-PARTY-NOTICES.md).
/// <para>
/// Radii are measured about the centre of the recorded image (Fujifilm's crop, Panasonic's sensor borders), which the active
/// area may extend past; DNG normalises them by the distance from that centre to the farthest corner of the active area.
/// </para>
/// </summary>
internal static class RawInCameraLens
{
    private const int FujifilmDistortion = 0xF00B;
    private const int FujifilmVignetting = 0xF010;
    private const int PanasonicDistortion = 0x0119;
    private const int Samples = 1024;

    // Largest deviation of the fitted warp from Fujifilm's table, in half diagonals (about 1 px at 1440 px), and of the fitted
    // gain from the vignetting table, relative.
    private const double MaxWarpError = 0.0008;
    private const double MaxGainError = 0.025;

    /// <summary>The bodies whose tables were checked against the camera's own JPEG; others stay uncorrected.</summary>
    private static readonly HashSet<string> FujifilmModels = new(StringComparer.Ordinal)
    {
        "FinePix F770EXR", "FinePix HS30EXR", "FinePix HS33EXR", "FinePix HS50EXR", "FinePix X100", "GFX 100", "GFX 50R", "GFX 50S",
        "GFX100 II", "GFX100RF", "GFX100S", "GFX100S II", "GFX50S II", "X-A1", "X-A10", "X-A2", "X-A3", "X-A7", "X-E1",
        "X-E2", "X-E2S", "X-E3", "X-E4", "X-E5", "X-H1", "X-H2", "X-H2S", "X-M1", "X-M5", "X-Pro1", "X-Pro2", "X-Pro3", "X-S1",
        "X-S10", "X-S20", "X-T1", "X-T10", "X-T100", "X-T2", "X-T20", "X-T200", "X-T3", "X-T30", "X-T30 II", "X-T30 III", "X-T4",
        "X-T5", "X-T50", "X100F", "X100S", "X100T", "X100V", "X100VI", "X20", "X30", "X70", "XF10", "XQ2",
    };

    /// <summary>
    /// Adds a Fujifilm file's distortion and vignetting corrections. <paramref name="recorded"/> is the file's own crop in
    /// sensor coordinates, which the tables are centred on.
    /// </summary>
    public static void Fujifilm(RawFrame frame, RawIfd raw, Rect recorded)
    {
        if (frame.Opcodes3 is not null || !FujifilmModels.Contains(frame.Model.Trim()) || recorded.Width < 2 || recorded.Height < 2)
        {
            return;
        }

        Geometry geometry = new(frame.Active, recorded.X + (recorded.Width / 2.0), recorded.Y + (recorded.Height / 2.0));
        double half = Hypot(recorded.Width, recorded.Height) / 2;

        // The radius unit of the DNG opcodes, in half diagonals of the recorded image (1 when the two areas are one).
        double reach = geometry.Far / half;
        double[]? gain = null, warp = null;
        bool skipped = false;

        // Vignetting first: the table gives the illumination where the light fell, on the sensor, before the warp moves it.
        if (raw.Has(FujifilmVignetting))
        {
            if (Table(raw, FujifilmVignetting, frame.Model, half, recorded) is { } table && table.Values.All(v => v is >= 10 and <= 130))
            {
                double Gain(double u) => 100 / table.At(u * reach, 100);
                if (Enumerable.Range(0, Samples + 1).Any(i => Math.Abs(Gain(i / (double)Samples) - 1) >= 1e-4))
                {
                    gain = Vignette(Gain);
                    skipped |= gain is null;
                }
            }
            else
            {
                skipped = true;
            }
        }

        if (raw.Has(FujifilmDistortion))
        {
            // Percent: anything beyond a third is not distortion; an all-zero table has nothing to correct.
            if (Table(raw, FujifilmDistortion, frame.Model, half, recorded) is { } table && table.Values.All(v => Math.Abs(v) <= 30))
            {
                if (table.Values.Any(v => v != 0))
                {
                    double nearest = Math.Min(recorded.Width - 1, recorded.Height - 1) / Hypot(recorded.Width - 1, recorded.Height - 1);
                    warp = Zoom(table, nearest) is double zoom ? Warp(u => Source(table, zoom, u * reach) / reach) : null;
                    skipped |= warp is null;
                }
            }
            else
            {
                skipped = true;
            }
        }

        Set(frame, "Fujifilm", geometry, gain, warp, skipped);
    }

    /// <summary>
    /// Adds a Panasonic file's distortion correction, when the camera recorded it as on. <paramref name="recorded"/> is the
    /// sensor borders in sensor coordinates.
    /// </summary>
    public static void Panasonic(RawFrame frame, RawIfd ifd, Rect recorded)
    {
        const double One = 32768;
        ReadOnlySpan<byte> words = ifd.Bytes(PanasonicDistortion);
        if (frame.Opcodes3 is not null || words.Length < 26 || recorded.Width < 2 || recorded.Height < 2)
        {
            return;
        }

        // Word 7's low four bits say whether the camera corrects; 8, 4 and 11 are k2, k4 and k6; 5 is the zoom; 12 the radius.
        if ((BinaryPrimitives.ReadUInt16LittleEndian(words[14..]) & 0x000F) != 1)
        {
            return;
        }

        double k2 = BinaryPrimitives.ReadInt16LittleEndian(words[16..]) / One, k4 = BinaryPrimitives.ReadInt16LittleEndian(words[8..]) / One;
        double k6 = BinaryPrimitives.ReadInt16LittleEndian(words[22..]) / One, zoom = 1 + (BinaryPrimitives.ReadInt16LittleEndian(words[10..]) / One);
        double radius = BinaryPrimitives.ReadUInt16LittleEndian(words[24..]);
        if (k2 == 0 && k4 == 0 && k6 == 0 && zoom == 1)
        {
            return;
        }

        Geometry geometry = new(frame.Active, recorded.X + (recorded.Width / 2.0), recorded.Y + (recorded.Height / 2.0));
        double half = Hypot(recorded.Width, recorded.Height) / 2;
        double[]? warp = null;
        if (radius >= 0.5 * half && radius <= 2 * half && zoom is >= 0.75 and <= 1.25)
        {
            // A sensor point at radius r (in units of the recorded radius) appears at r (1 + k2 r² + k4 r⁴ + k6 r⁶), and the
            // camera then crops by the zoom. The warp is that map's inverse.
            double scale = radius / geometry.Far;
            double Corrected(double s)
            {
                double r = s / scale, r2 = r * r;
                return r * (1 + (r2 * (k2 + (r2 * (k4 + (r2 * k6)))))) * scale;
            }

            warp = Invert(Corrected, zoom);
        }

        Set(frame, "Panasonic", geometry, null, warp, warp is null);
    }

    private static void Set(RawFrame frame, string maker, Geometry geometry, double[]? gain, double[]? warp, bool skipped)
    {
        if (skipped)
        {
            frame.InCameraLensSkipped = $"{maker}'s lens correction data in this file is not plausible or not in a layout Egami reads; it is not applied.";
        }

        int count = (gain is null ? 0 : 1) + (warp is null ? 0 : 1);
        if (count == 0)
        {
            return;
        }

        List<byte> list = [];
        Big(list, count);
        if (gain is not null)
        {
            Opcode(list, DngOpcodes.FixVignetteRadial, [.. gain, geometry.X, geometry.Y], null);
        }

        if (warp is not null)
        {
            // One plane (no lateral chromatic aberration), radial terms only.
            Opcode(list, DngOpcodes.WarpRectilinear, [.. warp, 0, 0, geometry.X, geometry.Y], 1);
        }

        frame.Opcodes3 = [.. list];
        string what = (warp, gain) switch
        {
            (not null, not null) => "distortion, vignetting",
            (not null, null) => "distortion",
            _ => "vignetting",
        };
        frame.InCameraLens = $"{maker} in-camera: {what}";
    }

    private static void Opcode(List<byte> list, int id, ReadOnlySpan<double> values, int? planes)
    {
        Big(list, id);
        Big(list, 0x01030000); // DNG 1.3.0.0
        Big(list, 1); // optional
        Big(list, (planes is null ? 0 : 4) + (values.Length * 8));
        if (planes is int n)
        {
            Big(list, n);
        }

        Span<byte> bytes = stackalloc byte[8];
        foreach (double value in values)
        {
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
            list.AddRange(bytes);
        }
    }

    private static void Big(List<byte> list, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        list.AddRange(bytes);
    }

    /// <summary>
    /// Reads a Fujifilm table: a scale, n knot radii in half diagonals and n values, where scale × n is the recorded image's
    /// half diagonal in pixels. Returns <see langword="null"/> for another layout or scale.
    /// </summary>
    private static FujifilmTable? Table(RawIfd raw, int tag, string model, double half, Rect recorded)
    {
        if (raw.Doubles(tag, 81) is not double[] v || v.Length < 7 || v.Length % 2 != 1 || !v.All(double.IsFinite))
        {
            return null;
        }

        int n = (v.Length - 1) / 2;
        double scaled = v[0] * n;
        bool matches = Math.Abs((scaled / half) - 1) <= 0.005
            // The X-S20 writes the 40 MP bodies' half diagonal on its own uncropped 26 MP frame.
            || (model.Trim() == "X-S20" && recorded.Width == 6240 && recorded.Height == 4160 && Math.Abs((scaled / 4643) - 1) <= 0.005);
        double[] knots = v[1..(1 + n)];
        if (!(v[0] > 0) || !matches || knots[0] < 0 || knots[n - 1] is < 0.5 or > 2 || Enumerable.Range(1, n - 1).Any(i => knots[i] <= knots[i - 1]))
        {
            return null;
        }

        return new FujifilmTable(knots, v[(1 + n)..]);
    }

    /// <summary>The source radius of an output radius (half diagonals) under a distortion table and zoom.</summary>
    private static double Source(FujifilmTable table, double zoom, double r)
    {
        double s = zoom * r;
        for (int i = 0; i < 24; i++)
        {
            s = zoom * r * (1 + (table.At(s, 0) / 100));
        }

        return s;
    }

    /// <summary>The largest scale at which every border point of the output samples inside the source.</summary>
    private static double? Zoom(FujifilmTable table, double nearest)
    {
        double zoom = 1;
        for (int pass = 0; pass < 8; pass++)
        {
            double largest = double.MinValue;
            for (int i = 0; i <= 512; i++)
            {
                double r = nearest + ((1 - nearest) * i / 512);
                largest = Math.Max(largest, 1 + (table.At(Source(table, zoom, r), 0) / 100));
            }

            if (!(largest is >= 0.5 and < 2))
            {
                return null;
            }

            zoom = 1 / largest;
        }

        return zoom;
    }

    /// <summary>
    /// Fits <c>source(u) = u (k0 + k1 u² + k2 u⁴ + k3 u⁶)</c> on 0 to 1, or returns <see langword="null"/> when the map folds
    /// or the polynomial strays from it.
    /// </summary>
    private static double[]? Warp(Func<double, double> source)
    {
        double previous = -1;
        for (int i = 0; i <= Samples; i++)
        {
            double s = source(i / (double)Samples);
            if (!double.IsFinite(s) || s <= previous)
            {
                return null;
            }

            previous = s;
        }

        if (Fit(4, static (r, k) => k == 0 ? r : Math.Pow(r, (2 * k) + 1), source) is not (double[] c, double error) || error > MaxWarpError)
        {
            return null;
        }

        for (int i = 0; i <= Samples; i++)
        {
            double r2 = Math.Pow(i / (double)Samples, 2);
            if (c[0] + (r2 * ((3 * c[1]) + (r2 * ((5 * c[2]) + (r2 * 7 * c[3]))))) <= 0)
            {
                return null;
            }
        }

        return c;
    }

    /// <summary>Fits <c>gain(u) = 1 + k0 u² + … + k4 u¹⁰</c> on 0 to 1, or returns <see langword="null"/> when it strays.</summary>
    private static double[]? Vignette(Func<double, double> gain)
    {
        static double Basis(double r, int k) => Math.Pow(r, 2 * (k + 1));
        if (Fit(5, Basis, u => gain(u) - 1) is not (double[] c, double error) || error > MaxGainError)
        {
            return null;
        }

        for (int i = 0; i <= Samples; i++)
        {
            double sum = 1;
            for (int k = 0; k < c.Length; k++)
            {
                sum += c[k] * Basis(i / (double)Samples, k);
            }

            if (sum < 0.5)
            {
                return null;
            }
        }

        return c;
    }

    /// <summary>
    /// The radial warp that undoes a forward map (source radius to corrected radius) cropped by <paramref name="reach"/>:
    /// least squares over 65 output radii, accepted within 0.001 of the radius. <see langword="null"/> when the map folds.
    /// </summary>
    private static double[]? Invert(Func<double, double> corrected, double reach)
    {
        double top = 0, previous = 0;
        for (int i = 1; i <= 4096 && top == 0; i++)
        {
            double r = 3 * reach * i / 4096, v = corrected(r);
            if (double.IsNaN(v) || v <= previous)
            {
                return null;
            }

            previous = v;
            if (v >= reach)
            {
                top = r;
            }
        }

        if (top == 0)
        {
            return null;
        }

        double Source(double u)
        {
            double low = 0, high = top, target = u * reach;
            for (int i = 0; i < 60; i++)
            {
                double middle = 0.5 * (low + high);
                if (corrected(middle) < target)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return 0.5 * (low + high);
        }

        const int Points = 64;
        double[,] a = new double[4, 4];
        double[] b = new double[4], terms = new double[4];
        for (int i = 0; i <= Points; i++)
        {
            double u = i / (double)Points;
            Accumulate(a, b, terms, u, Source(u), 1);
        }

        if (Solve(a, b) is not double[] c)
        {
            return null;
        }

        for (int i = 0; i <= Points; i++)
        {
            double u = i / (double)Points, u2 = u * u;
            if (!(Math.Abs((u * (c[0] + (u2 * (c[1] + (u2 * (c[2] + (u2 * c[3]))))))) - Source(u)) <= 1e-3))
            {
                return null;
            }
        }

        return c;

        static void Accumulate(double[,] a, double[] b, double[] terms, double u, double y, double weight)
        {
            for (int k = 0; k < 4; k++)
            {
                terms[k] = Math.Pow(u, (2 * k) + 1);
            }

            for (int i = 0; i < 4; i++)
            {
                b[i] += weight * terms[i] * y;
                for (int j = 0; j < 4; j++)
                {
                    a[i, j] += weight * terms[i] * terms[j];
                }
            }
        }
    }

    /// <summary>
    /// Fits <c>target(r) ≈ Σ c_k basis(r, k)</c> on 0 to 1 with the smallest largest deviation (iteratively reweighted least
    /// squares), returning the coefficients and that deviation.
    /// </summary>
    private static (double[] Coefficients, double Error)? Fit(int count, Func<double, int, double> basis, Func<double, double> target)
    {
        double[,] rows = new double[Samples + 1, count];
        double[] y = new double[Samples + 1], weight = new double[Samples + 1], errors = new double[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            double r = i / (double)Samples;
            for (int k = 0; k < count; k++)
            {
                rows[i, k] = basis(r, k);
            }

            y[i] = target(r);
            weight[i] = 1;
        }

        (double[] Coefficients, double Error)? best = null;
        double[,] a = new double[count, count];
        for (int round = 0; round < 40; round++)
        {
            double[] b = new double[count];
            Array.Clear(a);
            for (int i = 0; i <= Samples; i++)
            {
                for (int j = 0; j < count; j++)
                {
                    b[j] += weight[i] * rows[i, j] * y[i];
                    for (int k = 0; k < count; k++)
                    {
                        a[j, k] += weight[i] * rows[i, j] * rows[i, k];
                    }
                }
            }

            if (Solve(a, b) is not double[] c)
            {
                return null;
            }

            double worst = 0;
            for (int i = 0; i <= Samples; i++)
            {
                double fit = 0;
                for (int k = 0; k < count; k++)
                {
                    fit += rows[i, k] * c[k];
                }

                errors[i] = Math.Abs(fit - y[i]);
                worst = Math.Max(worst, errors[i]);
            }

            if (best is null || worst < best.Value.Error)
            {
                best = (c, worst);
            }

            double mean = weight.Average();
            for (int i = 0; i <= Samples; i++)
            {
                weight[i] *= (0.3 + (errors[i] / Math.Max(worst, 1e-15))) / mean;
            }
        }

        return best;
    }

    /// <summary>Gaussian elimination with partial pivoting, on the caller's matrix and vector.</summary>
    private static double[]? Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int column = 0; column < n; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < n; row++)
            {
                if (Math.Abs(a[row, column]) > Math.Abs(a[pivot, column]))
                {
                    pivot = row;
                }
            }

            if (!double.IsFinite(a[pivot, column]) || Math.Abs(a[pivot, column]) < 1e-12)
            {
                return null;
            }

            for (int k = 0; k < n; k++)
            {
                (a[column, k], a[pivot, k]) = (a[pivot, k], a[column, k]);
            }

            (b[column], b[pivot]) = (b[pivot], b[column]);
            for (int row = column + 1; row < n; row++)
            {
                double factor = a[row, column] / a[column, column];
                for (int k = column; k < n; k++)
                {
                    a[row, k] -= factor * a[column, k];
                }

                b[row] -= factor * b[column];
            }
        }

        double[] x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double sum = b[i];
            for (int j = i + 1; j < n; j++)
            {
                sum -= a[i, j] * x[j];
            }

            x[i] = sum / a[i, i];
        }

        return x.All(double.IsFinite) ? x : null;
    }

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    /// <summary>The optical centre as DNG gives it (fractions of the active area) and the radius that is 1 in an opcode.</summary>
    private readonly struct Geometry
    {
        public Geometry(Rect active, double centreX, double centreY)
        {
            double x = centreX - active.X, y = centreY - active.Y;
            X = x / active.Width;
            Y = y / active.Height;
            Far = Hypot(Math.Max(x, active.Width - x), Math.Max(y, active.Height - y));
        }

        public double X { get; }

        public double Y { get; }

        public double Far { get; }
    }

    private sealed record FujifilmTable(double[] Knots, double[] Values)
    {
        /// <summary>The value at a radius: linear between knots, flat outside, running to <paramref name="axis"/> at 0.</summary>
        public double At(double r, double axis)
        {
            if (Knots[0] > 0 && r < Knots[0])
            {
                return axis + ((Values[0] - axis) * Math.Max(r / Knots[0], 0));
            }

            if (r <= Knots[0])
            {
                return Values[0];
            }

            for (int i = 1; i < Knots.Length; i++)
            {
                if (Knots[i] >= r)
                {
                    return Values[i - 1] + ((Values[i] - Values[i - 1]) * (r - Knots[i - 1]) / (Knots[i] - Knots[i - 1]));
                }
            }

            return Values[^1];
        }
    }
}
