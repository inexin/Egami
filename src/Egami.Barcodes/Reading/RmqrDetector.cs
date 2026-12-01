using System.Numerics;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Finds Rectangular Micro QR Codes in a binarized image. Each QR finder pattern may be an rMQR symbol's finder: its four
/// corners (as for Micro QR) give a mapping of its 7 x 7 modules for each corner taken as the symbol's top left, either way
/// round. The timing pattern that must go on along row 0 rules out most of the eight; the format word beside the finder gives
/// the size and level. The mapping is then carried to the far end of the symbol one known pattern at a time (the alignment
/// columns' rings at the top and bottom, the corner patterns and the sub-finder), each found where the known modules around
/// it and the quiet zone match best near where the mapping so far puts it, and refitted by least squares to all found;
/// the grid is sampled through the last fit.
/// </summary>
internal static class RmqrDetector
{
    /// <summary>The farthest a pattern anchor is looked for from where the mapping so far puts it, in modules.</summary>
    private const float Reach = 2.5f;

    /// <summary>The farthest a timing anchor is looked for: under a module, as the timing repeats every two.</summary>
    private const float TimingReach = 0.75f;

    /// <summary>The spacing of the timing anchors along the top and bottom rows, in modules.</summary>
    private const int TimingSpacing = 6;

    /// <summary>The step of the search, in modules.</summary>
    private const float Step = 0.25f;

    /// <summary>For each version, the anchors in the order they are looked for, and the known modules around each.</summary>
    private static readonly Anchor[]?[] s_anchors = new Anchor[]?[33];

    /// <summary>
    /// A known point of the symbol (in modules), how far from the mapping's guess it is looked for, and the modules around it
    /// whose shade is known: function modules and quiet zone.
    /// </summary>
    private sealed record class Anchor(Vector2 Point, float Reach, (Vector2 Center, bool Dark)[] Known);

    public static List<Found> Detect(BitImage bits, IReadOnlyList<QrDetector.Finder> finders, Vector2 offset)
    {
        var results = new List<Found>();
        foreach (QrDetector.Finder finder in finders.Take(60))
        {
            if (finder.Count < 2 || results.Any(r => Search.Inside(r.Corners, finder.Center + offset)))
            {
                continue;
            }

            if (MicroQrDetector.Corners(bits, finder.Center, finder.Module) is Vector2[] quad && Read(bits, quad) is Found found)
            {
                results.Add(found with { Corners = [.. found.Corners.Select(p => p + offset)] });
            }
        }

        return results;
    }

    private static Found? Read(BitImage bits, Vector2[] quad)
    {
        Span<Vector2> ordered = stackalloc Vector2[4];
        for (int corner = 0; corner < 4; corner++)
        {
            foreach (bool mirrored in (ReadOnlySpan<bool>)[false, true])
            {
                for (int i = 0; i < 4; i++)
                {
                    ordered[i] = quad[(corner + (mirrored ? 4 - i : i)) & 3];
                }

                Perspective finder = Parallelogram(ordered);
                if (!TimingStarts(bits, finder) || RmqrDecoder.Format(FormatWord(bits, finder), -1) is not (int version, _))
                {
                    continue;
                }

                if (Fit(bits, finder, version) is Perspective transform
                    && transform.Sample(bits, RmqrEncoder.Width(version), RmqrEncoder.Height(version)) is BarcodeModules grid
                    && RmqrDecoder.Decode(grid) is DecodedData data)
                {
                    int width = RmqrEncoder.Width(version), height = RmqrEncoder.Height(version);
                    return new Found(mirrored ? data with { Mirrored = true } : data,
                        [transform.Map(0, 0), transform.Map(width, 0), transform.Map(width, height), transform.Map(0, height)]);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The affine mapping of the finder's 7 x 7 modules nearest its four corners: a perspective fitted to the corners alone
    /// strays fast past the finder when they are a pixel off.
    /// </summary>
    private static Perspective Parallelogram(ReadOnlySpan<Vector2> quad)
    {
        Vector2 ex = ((quad[1] - quad[0]) + (quad[2] - quad[3])) / 14, ey = ((quad[3] - quad[0]) + (quad[2] - quad[1])) / 14;
        Vector2 origin = ((quad[0] + quad[1] + quad[2] + quad[3]) / 4) - (3.5f * (ex + ey));
        return Perspective.QuadToQuad([new(0, 0), new(7, 0), new(7, 7), new(0, 7)], [origin, origin + (7 * ex), origin + (7 * (ex + ey)), origin + (7 * ey)]);
    }

    /// <summary>
    /// Whether row 0 alternates from the finder's separator, dark on even columns, from column 7 to 13 (at most one module
    /// off): every rMQR size has timing there. Not farther, as the finder's mapping strays as it goes past the finder.
    /// </summary>
    private static bool TimingStarts(BitImage bits, Perspective finder)
    {
        int wrong = 0;
        for (int x = 7; x <= 13 && wrong <= 1; x++)
        {
            wrong += Module(bits, finder, x, 0) != (x % 2 == 0 && x != 7) ? 1 : 0;
        }

        return wrong <= 1;
    }

    /// <summary>Reads the format word beside the finder.</summary>
    private static int FormatWord(BitImage bits, Perspective finder)
    {
        int word = 0;
        foreach ((int x, int y, int bit) in RmqrEncoder.FormatPositions(1, finderSide: true))
        {
            word |= (Module(bits, finder, x, y) ? 1 : 0) << bit;
        }

        return word;
    }

    /// <summary>One module by the majority of five sample points.</summary>
    private static bool Module(BitImage bits, Perspective transform, int x, int y) => MicroQrDetector.Module(bits, transform, x, y);

    /// <summary>
    /// Carries the finder's mapping across the symbol: each anchor in turn found near where the mapping puts it, then the mapping
    /// refitted to the finder's corners and the anchors found (affine until they reach 20 modules out, as a perspective fitted to
    /// points close together strays fast beyond them). Null when fewer than half the anchors are found, or none at the
    /// far end.
    /// </summary>
    private static Perspective? Fit(BitImage bits, Perspective finder, int version)
    {
        var from = new List<Vector2> { new(0, 0), new(7, 0), new(7, 7), new(0, 7) };
        var to = new List<Vector2> { finder.Map(0, 0), finder.Map(7, 0), finder.Map(7, 7), finder.Map(0, 7) };
        Anchor[] anchors = Anchors(version);
        Perspective transform = finder;
        int width = RmqrEncoder.Width(version), height = RmqrEncoder.Height(version), found = 0;
        float reach = 7;
        bool farEnd = false;
        foreach (Anchor anchor in anchors)
        {
            if (Locate(bits, transform, anchor) is not Vector2 point)
            {
                continue;
            }

            from.Add(anchor.Point);
            to.Add(point);
            found++;
            farEnd |= anchor.Point.X > width - 4;
            reach = Math.Max(reach, anchor.Point.X);
            if (Homography(from, to, width, height, projective: reach >= 20) is Perspective fitted)
            {
                transform = fitted;
            }
        }

        return found * 2 >= anchors.Length && farEnd ? transform : null;
    }

    /// <summary>
    /// Finds an anchor near where the mapping puts it: of the shifts across a square of twice <see cref="Reach"/> in steps of
    /// <see cref="Step"/>, those where the most known modules match (at least 85 %) and their mean. Null when none match well.
    /// </summary>
    private static Vector2? Locate(BitImage bits, Perspective transform, Anchor anchor)
    {
        Vector2 at = transform.Map(anchor.Point.X, anchor.Point.Y);
        Vector2 ex = transform.Map(anchor.Point.X + 1, anchor.Point.Y) - at, ey = transform.Map(anchor.Point.X, anchor.Point.Y + 1) - at;
        Span<Vector2> centers = stackalloc Vector2[anchor.Known.Length];
        for (int i = 0; i < centers.Length; i++)
        {
            Vector2 c = anchor.Known[i].Center;
            centers[i] = transform.Map(c.X, c.Y);
        }

        int steps = (int)(anchor.Reach / Step), best = -1, count = 0;
        Vector2 sum = Vector2.Zero;
        for (int j = -steps; j <= steps; j++)
        {
            for (int i = -steps; i <= steps; i++)
            {
                Vector2 shift = (ex * (i * Step)) + (ey * (j * Step));
                int score = 0;
                for (int k = 0; k < centers.Length; k++)
                {
                    Vector2 p = centers[k] + shift;
                    score += bits.IsDark((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y)) == anchor.Known[k].Dark ? 1 : 0;
                }

                if (score > best)
                {
                    (best, count, sum) = (score, 1, shift);
                }
                else if (score == best)
                {
                    (count, sum) = (count + 1, sum + shift);
                }
            }
        }

        return best * 20 >= anchor.Known.Length * 17 ? at + (sum / count) : null;
    }

    /// <summary>
    /// The projective mapping that takes the module points nearest the image points by least squares (the 8 unknowns of
    /// x' = (a x + b y + c) / (g x + h y + 1), y' = (d x + e y + f) / (g x + h y + 1) from the linear equations each pair gives,
    /// in coordinates scaled near 1), as a mapping of the symbol's corners; null when the points do not fix one.
    /// </summary>
    internal static Perspective? Homography(List<Vector2> from, List<Vector2> to, int width, int height, bool projective = true)
    {
        Vector2 mean = Vector2.Zero;
        foreach (Vector2 p in to)
        {
            mean += p;
        }

        mean /= to.Count;
        double scale = 0;
        foreach (Vector2 p in to)
        {
            scale += Vector2.Distance(p, mean);
        }

        scale = scale > 0 ? to.Count / scale : 1;
        double moduleScale = 1.0 / Math.Max(width, height);
        double[,] normal = new double[8, 9];
        Span<double> row = stackalloc double[9];
        for (int i = 0; i < from.Count; i++)
        {
            double x = from[i].X * moduleScale, y = from[i].Y * moduleScale;
            double u = (to[i].X - mean.X) * scale, v = (to[i].Y - mean.Y) * scale;
            for (int pass = 0; pass < 2; pass++)
            {
                row.Clear();
                double target = pass == 0 ? u : v;
                row[pass == 0 ? 0 : 3] = x;
                row[pass == 0 ? 1 : 4] = y;
                row[pass == 0 ? 2 : 5] = 1;
                row[6] = projective ? -x * target : 0;
                row[7] = projective ? -y * target : 0;
                row[8] = target;
                for (int r = 0; r < 8; r++)
                {
                    for (int c = 0; c < 9; c++)
                    {
                        normal[r, c] += row[r] * row[c];
                    }
                }
            }
        }

        if (!projective)
        {
            // No perspective terms: h6 = h7 = 0.
            normal[6, 6] = normal[7, 7] = 1;
        }

        // Gaussian elimination with partial pivoting.
        for (int c = 0; c < 8; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < 8; r++)
            {
                if (Math.Abs(normal[r, c]) > Math.Abs(normal[pivot, c]))
                {
                    pivot = r;
                }
            }

            if (Math.Abs(normal[pivot, c]) < 1e-12)
            {
                return null;
            }

            for (int k = 0; k < 9; k++)
            {
                (normal[c, k], normal[pivot, k]) = (normal[pivot, k], normal[c, k]);
            }

            for (int r = 0; r < 8; r++)
            {
                if (r != c)
                {
                    double factor = normal[r, c] / normal[c, c];
                    for (int k = c; k < 9; k++)
                    {
                        normal[r, k] -= factor * normal[c, k];
                    }
                }
            }
        }

        Span<double> h = stackalloc double[8];
        for (int c = 0; c < 8; c++)
        {
            h[c] = normal[c, 8] / normal[c, c];
        }

        Span<Vector2> corners = stackalloc Vector2[4];
        ReadOnlySpan<Vector2> symbol = [new(0, 0), new(width, 0), new(width, height), new(0, height)];
        for (int i = 0; i < 4; i++)
        {
            double x = symbol[i].X * moduleScale, y = symbol[i].Y * moduleScale;
            double w = (h[6] * x) + (h[7] * y) + 1;
            if (w <= 1e-6)
            {
                return null;
            }

            corners[i] = new Vector2(
                (float)((((h[0] * x) + (h[1] * y) + h[2]) / w / scale) + mean.X),
                (float)((((h[3] * x) + (h[4] * y) + h[5]) / w / scale) + mean.Y));
        }

        return Perspective.QuadToQuad(symbol, corners);
    }

    /// <summary>
    /// The anchors of a version: the bottom left corner (from 9 rows), the top and bottom ring of each alignment column from
    /// the left, then the top right corner and the sub-finder. Each knows the function and quiet zone modules within 3 modules
    /// of its point.
    /// </summary>
    private static Anchor[] Anchors(int version)
    {
        Anchor[]? anchors = Volatile.Read(ref s_anchors[version]);
        if (anchors is not null)
        {
            return anchors;
        }

        int width = RmqrEncoder.Width(version), height = RmqrEncoder.Height(version);
        bool[] dark = new bool[width * height];
        bool[] function = RmqrEncoder.FunctionMask(version, dark);
        var points = new List<(Vector2 Point, float Reach)>();
        if (height > 7)
        {
            points.Add((new Vector2(1.5f, height - 1.5f), Reach));
        }

        foreach (int c in RmqrEncoder.AlignmentColumns(width))
        {
            points.Add((new Vector2(c + 0.5f, 1.5f), Reach));
            points.Add((new Vector2(c + 0.5f, height - 1.5f), Reach));
        }

        // Timing every few modules along the top and bottom rows, so that no step reaches far past what is found.
        for (int x = 7 + (TimingSpacing / 2); x < width - 4; x += TimingSpacing)
        {
            points.Add((new Vector2(x + 0.5f, 0.5f), TimingReach));
            if (x >= 4 && (height > 7 || x >= 8))
            {
                points.Add((new Vector2(x + 0.5f, height - 0.5f), TimingReach));
            }
        }

        points.Add((new Vector2(width - 1.5f, 1.5f), Reach));
        points.Add((new Vector2(width - 2.5f, height - 2.5f), Reach));

        // Nearest the finder first.
        points.Sort((a, b) => a.Point.X.CompareTo(b.Point.X));

        anchors = new Anchor[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var known = new List<(Vector2, bool)>();
            Vector2 p = points[i].Point;
            for (int y = (int)p.Y - 3; y <= (int)p.Y + 3; y++)
            {
                for (int x = (int)p.X - 3; x <= (int)p.X + 3; x++)
                {
                    bool inside = x >= 0 && y >= 0 && x < width && y < height;
                    if (inside ? function[(y * width) + x] : x >= -2 && y >= -2 && x < width + 2 && y < height + 2)
                    {
                        known.Add((new Vector2(x + 0.5f, y + 0.5f), inside && dark[(y * width) + x]));
                    }
                }
            }

            anchors[i] = new Anchor(p, points[i].Reach, [.. known]);
        }

        Interlocked.CompareExchange(ref s_anchors[version], anchors, null);
        return s_anchors[version]!;
    }
}
