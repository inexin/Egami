using System.Numerics;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Finds MaxiCodes: rows with a light center run and four rings of about equal width each side are bullseye candidates,
/// checked down the column and a diagonal; rays from the center find the rings' edges in 24 directions, whose middles fix the
/// center and an ellipse, so the affine map from the symbol's modules; the orientation modules around the bullseye give the
/// rotation, and the hexagons are sampled at their centers.
/// </summary>
internal static class MaxiCodeDetector
{
    private const float Tall = 1.1547005f, Pitch = 0.8660254f;
    private const int Directions = 24, Steps = 180;

    /// <summary>The bullseye's center in modules from the symbol's top-left corner.</summary>
    private static readonly Vector2 s_center = new(14.5f, ((32 * Pitch) + Tall) / 2);

    /// <summary>
    /// The radii, in modules, of the bullseye's ring edges from the light center outwards (ISO/IEC 16023 Figure 8): a light
    /// center as wide as a hexagon is tall, then three dark and two light rings of equal width out to 9 modules across.
    /// </summary>
    private static readonly float[] s_edges = [.. Enumerable.Range(0, 6).Select(k => (Tall + (k * (9 - Tall) / 5)) / 2)];

    /// <summary>The fixed modules around the bullseye, as offsets in modules from its center: dark, then light.</summary>
    private static readonly (Vector2[] Dark, Vector2[] Light) s_orientation = Orientation();

    /// <summary>Every module's offset in modules from the bullseye's center, row by row.</summary>
    private static readonly Vector2[] s_modules =
        [.. Enumerable.Range(0, MaxiCodeEncoder.Rows * MaxiCodeEncoder.Columns).Select(i => Module(i / MaxiCodeEncoder.Columns, i % MaxiCodeEncoder.Columns))];

    /// <summary>The sizes tried, relative to the one the rings give with the standard's proportions: nearest first.</summary>
    private static readonly float[] s_scales = [.. Enumerable.Range(0, 27).Select(k => 1 + ((k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * 0.01f)).Where(f => f is >= 0.86f and <= 1.11f)];

    /// <summary>The modules that hold the primary message, whose check is tried before the rest is sampled.</summary>
    private static readonly int[] s_primary =
        [.. Enumerable.Range(0, MaxiCodeEncoder.Rows * MaxiCodeEncoder.Columns).Where(i => MaxiCodeTables.Grid[i] is > 0 and <= 120)];

    private readonly record struct Center(Vector2 Point, float Module);

    /// <summary>Finds the symbols around bullseye centers; a center inside a symbol already found is not looked at.</summary>
    public static List<Found> Detect(BitImage bits, int effort, Vector2 offset)
    {
        var results = new List<Found>();
        foreach (Center center in Centers(bits, effort >= 7 ? 1 : 2))
        {
            if (results.Any(r => Search.Inside(r.Corners, center.Point + offset)))
            {
                continue;
            }

            if (Read(bits, center) is Found symbol)
            {
                results.Add(symbol with { Corners = [.. symbol.Corners.Select(p => p + offset)] });
            }
        }

        return results;
    }

    /// <summary>Bullseye centers: a light run with four runs of about equal width each side, across a row and down its column.</summary>
    private static List<Center> Centers(BitImage bits, int step)
    {
        var centers = new List<Center>();
        int[] buffer = new int[bits.Width + 2], starts = new int[bits.Width + 3];
        for (int y = 0; y < bits.Height; y += step)
        {
            // Runs light first (the first possibly empty): even runs are light.
            int count = Binarizer.IntRuns(bits.Row(y), buffer);
            ReadOnlySpan<int> runs = buffer.AsSpan(0, count);
            for (int i = 0, at = 0; i < count; at += runs[i++])
            {
                starts[i] = at;
            }

            for (int i = 6; i + 5 < count; i += 2)
            {
                // Four rings each side of about equal width, the center as wide or up to four times as wide (the standard's
                // bullseye has it about 1.5 times, but printers vary), and dark rings outside.
                float mean = (runs[i - 4] + runs[i - 3] + runs[i - 2] + runs[i - 1] + runs[i + 1] + runs[i + 2] + runs[i + 3] + runs[i + 4]) / 8f;
                if (mean < 1 || runs[i] < mean * 0.6f || runs[i] > mean * 4 || runs[i - 5] < mean * 0.5f || runs[i + 5] < mean * 0.5f)
                {
                    continue;
                }

                bool even = true;
                for (int k = 1; k <= 4 && even; k++)
                {
                    // Each ring about the mean, and about as wide as its partner across the center.
                    even = runs[i - k] >= mean * 0.5f && runs[i - k] <= mean * 1.6f && runs[i + k] >= mean * 0.5f && runs[i + k] <= mean * 1.6f
                        && Math.Abs(runs[i - k] - runs[i + k]) <= 1 + (mean * 0.4f);
                }

                if (!even)
                {
                    continue;
                }

                float module = mean / (s_edges[1] - s_edges[0]);
                float cx = starts[i] + (runs[i] / 2f);

                // A bullseye spans several rows: once found, it is not looked at again.
                if (centers.Any(c => Vector2.DistanceSquared(c.Point, new Vector2(cx, y)) < 4 * c.Module * c.Module))
                {
                    continue;
                }

                // A quick look down the column first: the middles of the four rings each side, dark and light in turn as across
                // the row, with one miss allowed.
                int misses = 0;
                for (int k = 1; k <= 4; k++)
                {
                    int d = (int)(starts[i + k] + (runs[i + k] / 2f) - cx);
                    misses += (bits.IsDark((int)cx, y - d) != (k % 2 == 1) ? 1 : 0) + (bits.IsDark((int)cx, y + d) != (k % 2 == 1) ? 1 : 0);
                }

                if (misses > 1)
                {
                    continue;
                }

                if (Across(bits, new Vector2(cx, y + 0.5f), new Vector2(0, 1), module) is not float cy
                    || Across(bits, new Vector2(cx, cy), new Vector2(1, 0), module) is not float refinedX
                    || Across(bits, new Vector2(refinedX, cy), new Vector2(0, 1), module) is not float refinedY)
                {
                    continue;
                }

                var point = new Vector2(refinedX, refinedY);
                if (Across(bits, point, Vector2.Normalize(new Vector2(1, 1)), module) is null
                    && Across(bits, point, Vector2.Normalize(new Vector2(1, -1)), module) is null)
                {
                    continue;
                }

                if (!centers.Any(c => Vector2.Distance(c.Point, point) < c.Module))
                {
                    centers.Add(new Center(point, module));
                }
            }
        }

        return centers;
    }

    /// <summary>
    /// Checks the bullseye along a direction through a light point: four ring edges each way, the rings of about equal width
    /// and the center as wide or up to four times as wide; returns the middle of the rings along the direction, or null.
    /// </summary>
    private static float? Across(BitImage bits, Vector2 point, Vector2 direction, float module)
    {
        Span<float> plus = stackalloc float[5], minus = stackalloc float[5];
        if (!Edges(bits, point, direction, module * 6, plus[..4]) || !Edges(bits, point, -direction, module * 6, minus[..4]))
        {
            return null;
        }

        float center = plus[0] + minus[0], mean = (plus[3] - plus[0] + minus[3] - minus[0]) / 6;
        if (mean < module * 0.5f || mean > module * 1.4f || center < mean * 0.6f || center > mean * 4)
        {
            return null;
        }

        for (int k = 1; k < 4; k++)
        {
            float a = plus[k] - plus[k - 1], b = minus[k] - minus[k - 1];
            if (a < mean * 0.5f || a > mean * 1.6f || b < mean * 0.5f || b > mean * 1.6f)
            {
                return null;
            }
        }

        return Vector2.Dot(point, direction) + ((plus[3] - minus[3] + plus[0] - minus[0]) / 4);
    }

    /// <summary>The distances from a light point to the next edges along a direction, in half-pixel steps; false when too few.</summary>
    private static bool Edges(BitImage bits, Vector2 point, Vector2 direction, float limit, Span<float> edges)
    {
        if (bits.IsDark((int)point.X, (int)point.Y))
        {
            return false;
        }

        bool dark = false;
        int found = 0;
        for (float t = 0.5f; t < limit && found < edges.Length; t += 0.5f)
        {
            Vector2 p = point + (direction * t);
            if (bits.IsDark((int)p.X, (int)p.Y) != dark)
            {
                edges[found++] = t - 0.25f;
                dark = !dark;
            }
        }

        return found == edges.Length;
    }

    /// <summary>
    /// Reads the symbol around a bullseye center, or returns null. The rings give the shape and the orientation modules the
    /// rotation, but ring widths vary between printers, so the size is searched near the rings' own: at each size and angle
    /// the primary message is sampled alone, and only when its check passes is the rest.
    /// </summary>
    private static Found? Read(BitImage bits, Center center)
    {
        if (Shape(bits, center) is not (Vector2 c, Matrix3x2 shape))
        {
            return null;
        }

        int most = s_orientation.Dark.Length + s_orientation.Light.Length;
        Span<(float Angle, bool Mirrored, int Score)> turns = stackalloc (float, bool, int)[4];
        int count = 0;
        foreach (float scale in (ReadOnlySpan<float>)[1, 0.92f, 1.08f])
        {
            foreach (bool mirrored in (ReadOnlySpan<bool>)[false, true])
            {
                (float angle, int score) = Turn(bits, c, shape, mirrored, scale);
                if (score >= most - 4)
                {
                    turns[count++] = (angle, mirrored, score);
                }
            }

            // The orientation modules are 5 to 8 modules out, so the rings' size finds them unless it is far off.
            if (count > 0)
            {
                break;
            }
        }

        if (count == 2 && turns[1].Score > turns[0].Score)
        {
            (turns[0], turns[1]) = (turns[1], turns[0]);
        }

        bool[] modules = new bool[s_modules.Length];
        for (int t = 0; t < count; t++)
        {
            (float angle, bool mirrored, _) = turns[t];
            foreach (float scale in s_scales)
            {
                foreach (float turn in (ReadOnlySpan<float>)[0, -1, 1, -2, 2])
                {
                    Matrix3x2 map = Map(c, shape, angle + turn, mirrored, scale);
                    foreach (int i in s_primary)
                    {
                        Vector2 p = Vector2.Transform(s_modules[i], map);
                        modules[i] = bits.IsDark((int)p.X, (int)p.Y);
                    }

                    if (!MaxiCodeDecoder.PrimaryChecks(modules))
                    {
                        continue;
                    }

                    for (int i = 0; i < modules.Length; i++)
                    {
                        Vector2 p = Vector2.Transform(s_modules[i], map);
                        modules[i] = bits.IsDark((int)p.X, (int)p.Y);
                    }

                    if (MaxiCodeDecoder.Decode(modules) is DecodedData data)
                    {
                        float bottom = (32 * Pitch) + Tall;
                        Vector2[] corners =
                        [
                            Vector2.Transform(-s_center, map),
                            Vector2.Transform(new Vector2(30, 0) - s_center, map),
                            Vector2.Transform(new Vector2(30, bottom) - s_center, map),
                            Vector2.Transform(new Vector2(0, bottom) - s_center, map),
                        ];
                        return new Found(data with { Mirrored = mirrored }, corners);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The bullseye's center and the linear map from modules to pixels up to a rotation, from the middles of the rings along
    /// rays in 24 directions (the middles stay put when blur or ink spread moves the edges); null when the rings are not found.
    /// </summary>
    private static (Vector2, Matrix3x2)? Shape(BitImage bits, Center center)
    {
        Vector2 c = center.Point;
        Span<float> edges = stackalloc float[5 * Directions];
        Span<bool> found = stackalloc bool[Directions];
        Span<Vector2> directions = stackalloc Vector2[Directions];
        for (int j = 0; j < Directions; j++)
        {
            float a = j * MathF.Tau / Directions;
            directions[j] = new Vector2(MathF.Cos(a), MathF.Sin(a));
        }

        // The center from the middles of opposite rays' rings, twice: least squares over the diameters.
        for (int pass = 0; pass < 3; pass++)
        {
            for (int j = 0; j < Directions; j++)
            {
                found[j] = Edges(bits, c, directions[j], center.Module * 7, edges.Slice(j * 5, 5));
            }

            if (pass == 2)
            {
                break;
            }

            float sxx = 0, sxy = 0, syy = 0;
            Vector2 sum = Vector2.Zero;
            for (int j = 0; j < Directions / 2; j++)
            {
                int o = j + (Directions / 2);
                if (!found[j] || !found[o])
                {
                    continue;
                }

                float shift = 0;
                for (int k = 0; k < 4; k++)
                {
                    shift += (edges[(j * 5) + k] + edges[(j * 5) + k + 1] - edges[(o * 5) + k] - edges[(o * 5) + k + 1]) / 4;
                }

                shift /= 4;
                Vector2 d = directions[j];
                (sxx, sxy, syy) = (sxx + (d.X * d.X), sxy + (d.X * d.Y), syy + (d.Y * d.Y));
                sum += d * shift;
            }

            float det = (sxx * syy) - (sxy * sxy);
            if (det < 0.5f)
            {
                return null;
            }

            c += new Vector2(((syy * sum.X) - (sxy * sum.Y)) / det, ((sxx * sum.Y) - (sxy * sum.X)) / det);
        }

        // The ellipse x' Q x = 1 through the ring middles, each scaled to the unit circle by its radius in modules.
        Span<float> normal = stackalloc float[9];
        Span<float> right = stackalloc float[3];
        Span<float> row = stackalloc float[3];
        normal.Clear();
        right.Clear();
        int points = 0;
        for (int j = 0; j < Directions; j++)
        {
            if (!found[j])
            {
                continue;
            }

            for (int k = 0; k < 4; k++)
            {
                // Weighted by the radius, so that each middle's error counts in pixels: the inner rings are only a few wide.
                float middle = (edges[(j * 5) + k] + edges[(j * 5) + k + 1]) / 2, radius = (s_edges[k] + s_edges[k + 1]) / 2;
                Vector2 q = directions[j] * (middle / radius);
                row[0] = q.X * q.X * radius;
                row[1] = 2 * q.X * q.Y * radius;
                row[2] = q.Y * q.Y * radius;
                for (int r = 0; r < 3; r++)
                {
                    for (int s = 0; s < 3; s++)
                    {
                        normal[(r * 3) + s] += row[r] * row[s];
                    }

                    right[r] += row[r] * radius;
                }

                points++;
            }
        }

        if (points < 32 || Solve3(normal, right) is not (float qa, float qb, float qc) || qa <= 0 || (qa * qc) - (qb * qb) <= 0)
        {
            return null;
        }

        // The map A with A A' = Q^-1, symmetric: the square root of Q^-1.
        float idet = 1 / ((qa * qc) - (qb * qb));
        float ma = qc * idet, mb = -qb * idet, mc = qa * idet;
        float root = MathF.Sqrt((ma * mc) - (mb * mb));
        float scale = MathF.Sqrt(ma + mc + (2 * root));
        float aa = (ma + root) / scale, ab = mb / scale, ac = (mc + root) / scale;

        // Up to twice as wide one way as the other, and modules of at least a pixel and a half.
        float eigenSum = ma + mc, eigenGap = MathF.Sqrt(((ma - mc) * (ma - mc)) + (4 * mb * mb));
        float large = (eigenSum + eigenGap) / 2, small = (eigenSum - eigenGap) / 2;
        if (small < 2.25f || large > small * 4)
        {
            return null;
        }

        return (c, new Matrix3x2(aa, ab, ab, ac, 0, 0));
    }

    /// <summary>
    /// The rotation that puts the most orientation modules where they belong, in whole degrees then the middle of the run of
    /// best angles; with the number of modules that agree.
    /// </summary>
    private static (float Angle, int Score) Turn(BitImage bits, Vector2 c, Matrix3x2 shape, bool mirrored, float scale)
    {
        // Every other degree: the orientation modules are 5 to 8 modules out, so a few degrees off still finds them.
        Span<int> scores = stackalloc int[Steps];
        int best = 0;
        float a11 = shape.M11 * scale, a12 = shape.M12 * scale, a21 = shape.M21 * scale, a22 = shape.M22 * scale;
        float flip = mirrored ? -1 : 1;
        for (int degree = 0; degree < Steps; degree++)
        {
            (float sin, float cos) = MathF.SinCos(degree * MathF.Tau / Steps);
            int score = 0;
            foreach (Vector2 m in s_orientation.Dark)
            {
                float x = flip * m.X, rx = (x * cos) - (m.Y * sin), ry = (x * sin) + (m.Y * cos);
                score += bits.IsDark((int)(c.X + (rx * a11) + (ry * a21)), (int)(c.Y + (rx * a12) + (ry * a22))) ? 1 : 0;
            }

            foreach (Vector2 m in s_orientation.Light)
            {
                float x = flip * m.X, rx = (x * cos) - (m.Y * sin), ry = (x * sin) + (m.Y * cos);
                score += bits.IsDark((int)(c.X + (rx * a11) + (ry * a21)), (int)(c.Y + (rx * a12) + (ry * a22))) ? 0 : 1;
            }

            scores[degree] = score;
            best = Math.Max(best, score);
        }

        // The longest run of best angles, around the circle.
        int start = 0, length = 0;
        for (int degree = 0; degree < Steps; degree++)
        {
            if (scores[degree] != best || scores[(degree + Steps - 1) % Steps] == best)
            {
                continue;
            }

            int run = 0;
            while (run < Steps && scores[(degree + run) % Steps] == best)
            {
                run++;
            }

            if (run > length)
            {
                (start, length) = (degree, run);
            }
        }

        if (length == 0)
        {
            length = Steps; // every angle the same
        }

        return ((start + ((length - 1) / 2f)) * 360f / Steps, best);
    }

    /// <summary>The map from module offsets around the bullseye to pixels: mirrored, turned, scaled, shaped and moved.</summary>
    private static Matrix3x2 Map(Vector2 c, Matrix3x2 shape, float degrees, bool mirrored, float scale)
    {
        Matrix3x2 map = Matrix3x2.CreateRotation(degrees * MathF.PI / 180) * Matrix3x2.CreateScale(scale) * shape;
        if (mirrored)
        {
            map = Matrix3x2.CreateScale(-1, 1) * map;
        }

        map.Translation = c;
        return map;
    }

    /// <summary>A module's center as an offset in modules from the bullseye's center: odd rows are half a module to the right.</summary>
    private static Vector2 Module(int row, int column) =>
        new Vector2(column + 0.5f + (0.5f * (row & 1)), (row * Pitch) + (Tall / 2)) - s_center;

    /// <summary>
    /// The orientation modules beside the bullseye that are always dark, and the modules near them that are always light: those
    /// the module sequence leaves out, outside the bullseye's rings.
    /// </summary>
    private static (Vector2[], Vector2[]) Orientation()
    {
        var dark = new List<Vector2>();
        var light = new List<Vector2>();
        ReadOnlySpan<short> sequence = MaxiCodeTables.Grid;
        for (int row = 0; row < MaxiCodeEncoder.Rows; row++)
        {
            for (int column = 0; column < MaxiCodeEncoder.Columns; column++)
            {
                Vector2 m = Module(row, column);
                if (sequence[(row * MaxiCodeEncoder.Columns) + column] != 0 || row == 0 || m.Length() < 4.5f + 0.6f)
                {
                    continue;
                }

                (MaxiCodeEncoder.Orientation.Contains((row, column)) ? dark : light).Add(m);
            }
        }

        return ([.. dark], [.. light]);
    }

    /// <summary>Solves a symmetric 3 by 3 system by Cramer's rule, or null when it is singular.</summary>
    private static (float, float, float)? Solve3(ReadOnlySpan<float> m, ReadOnlySpan<float> b)
    {
        static float Det(float a0, float a1, float a2, float b0, float b1, float b2, float c0, float c1, float c2) =>
            (a0 * ((b1 * c2) - (b2 * c1))) - (a1 * ((b0 * c2) - (b2 * c0))) + (a2 * ((b0 * c1) - (b1 * c0)));

        float det = Det(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8]);
        if (MathF.Abs(det) < 1e-12f)
        {
            return null;
        }

        return (
            Det(b[0], m[1], m[2], b[1], m[4], m[5], b[2], m[7], m[8]) / det,
            Det(m[0], b[0], m[2], m[3], b[1], m[5], m[6], b[2], m[8]) / det,
            Det(m[0], m[1], b[0], m[3], m[4], b[1], m[6], m[7], b[2]) / det);
    }
}
