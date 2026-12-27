using System.Numerics;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Finds Data Matrix symbols: each large dark component's minimum-area rectangle gives four sides; each side's edge is found by
/// walking in from outside and fitted as a line; the two straight, solid sides are the L finder and fix the orientation; the
/// L's arm ends and the position of the fourth corner with the most regular clock tracks give the corners under perspective;
/// the period of the clock tracks counts the modules; a perspective transform samples the grid.
/// </summary>
internal static class DataMatrixDetector
{
    /// <summary>
    /// Finds the symbols among the components, largest first. A component centered inside a symbol already found, in this
    /// search or in <paramref name="found"/> (image coordinates; the first pass's symbols in the inverted pass), is part of that
    /// symbol and not looked at.
    /// </summary>
    public static List<Found> Detect(BitImage bits, List<Component> components, Vector2 offset, IEnumerable<Vector2[]>? found = null)
    {
        var results = new List<Found>();
        var claimed = found is null ? [] : found.Select(q => q.Select(p => p - offset).ToArray()).ToList();
        foreach (Component component in components.Take(200))
        {
            if (component.Count < 40 || IsBar(component))
            {
                continue;
            }

            var center = new Vector2((component.Left + component.Right) / 2f, (component.Top + component.Bottom) / 2f);
            if (claimed.Any(q => Search.Inside(q, center)))
            {
                continue;
            }

            if (DetectOne(bits, component) is Found symbol)
            {
                claimed.Add(symbol.Corners);
                results.Add(symbol with { Corners = [.. symbol.Corners.Select(p => p + offset)] });
            }
        }

        return results;
    }

    /// <summary>
    /// Whether a shape is too thin for a Data Matrix, so that the bars of linear and stacked symbols are not looked at. The
    /// longest DMRE symbols are as thin as 8 : 144, but unlike a bar they are not solid.
    /// </summary>
    private static bool IsBar(Component component)
    {
        int shorter = Math.Min(component.Width, component.Height), longer = Math.Max(component.Width, component.Height);
        return shorter < longer * 0.12f && (shorter < 8 || shorter < longer * 0.045f || component.Count > (long)shorter * longer * 0.85f);
    }

    private static Found? DetectOne(BitImage bits, Component component)
    {
        Vector2[] rectangle = Shapes.MinimumRectangle(Shapes.Hull(component.Ends));
        if (rectangle.Length != 4)
        {
            return null;
        }

        // Each side's edge line and how solid it is (the share of positions where the edge is at the line).
        var lines = new (Vector2 Point, Vector2 Direction)[4];
        float[] solidity = new float[4];
        Vector2 middle = (rectangle[0] + rectangle[2]) / 2;
        for (int s = 0; s < 4; s++)
        {
            if (Edge(bits, rectangle[s], rectangle[(s + 1) % 4], middle) is not (var line, float solid))
            {
                return null;
            }

            (lines[s], solidity[s]) = (line, solid);
        }

        // The L: the two adjacent sides that are most solid.
        int best = -1;
        float bestScore = 0;
        for (int s = 0; s < 4; s++)
        {
            float score = solidity[s] + solidity[(s + 1) % 4];
            if (score > bestScore)
            {
                (best, bestScore) = (s, score);
            }
        }

        // The L is clearly more solid than the clock track opposite it.
        if (bestScore < 1.2f || bestScore < solidity[(best + 2) % 4] + solidity[(best + 3) % 4] + 0.3f)
        {
            return null;
        }

        // Corners from adjacent lines; corner k is where side k - 1 meets side k.
        var corners = new Vector2[4];
        for (int k = 0; k < 4; k++)
        {
            if (Shapes.Intersect(lines[(k + 3) % 4], lines[k]) is not Vector2 c)
            {
                return null;
            }

            corners[k] = c;
        }

        // The L corner joins sides best and best + 1: corner best + 1. Clockwise from it in the image: the next corners.
        int l = (best + 1) % 4;
        bool clockwise = Clockwise(corners);
        Vector2 cornerL = corners[l];
        Vector2 next = corners[(l + 1) % 4], previous = corners[(l + 3) % 4], opposite = corners[(l + 2) % 4];
        if (!clockwise)
        {
            (next, previous) = (previous, next);
        }

        // Upright: bottom-left is the L corner, top-left follows it clockwise, bottom-right precedes it. The L's arms give
        // top-left and bottom-right where their dark ends; the fourth corner is searched for the most regular clock tracks.
        Vector2 bottomLeft = cornerL;
        Vector2 topLeft = ArmEnd(bits, cornerL, next, opposite) ?? next, bottomRight = ArmEnd(bits, cornerL, previous, opposite) ?? previous;
        // The rectangle's corners first; the searched fourth corner only when they do not read.
        for (int candidate = 0; candidate < 2; candidate++)
        {
            Vector2 upperLeft = next, upperRight = opposite, lowerRight = previous;
            if (candidate == 1)
            {
                if (BestFourth(bits, topLeft, bottomRight, bottomLeft, topLeft + bottomRight - bottomLeft) is not Vector2 topRight)
                {
                    break;
                }

                (upperLeft, upperRight, lowerRight) = (topLeft, topRight, bottomRight);
            }

            foreach (bool mirrored in (ReadOnlySpan<bool>)[false, true])
            {
                Vector2 tl = mirrored ? lowerRight : upperLeft, br = mirrored ? upperLeft : lowerRight;
                int columns = 2 * Clock(bits, tl, upperRight, bottomLeft, br, top: true);
                int rows = 2 * Clock(bits, tl, upperRight, bottomLeft, br, top: false);
                if (columns < 10 || rows < 8)
                {
                    continue;
                }

                foreach ((int dc, int dr) in (ReadOnlySpan<(int, int)>)[(0, 0), (2, 0), (0, 2), (-2, 0), (0, -2), (2, 2), (-2, -2)])
                {
                    int c = columns + dc, r = rows + dr;
                    if (c < 10 || r < 8)
                    {
                        continue;
                    }

                    var transform = Perspective.QuadToQuad([new(0, 0), new(c, 0), new(c, r), new(0, r)], [tl, upperRight, br, bottomLeft]);
                    if (!FinderLooksRight(bits, transform, c, r))
                    {
                        continue;
                    }

                    BarcodeModules? sampled = transform.Sample(bits, c, r);
                    if (sampled is BarcodeModules grid && DataMatrixDecoder.Decode(grid) is DecodedData data)
                    {
                        return new Found(mirrored ? data with { Mirrored = true } : data, [tl, upperRight, br, bottomLeft]);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the border is mostly right under a transform: the L (left column and bottom row) dark, the clock tracks (top row
    /// and right column) alternating. A grid placed off the symbol, or with the wrong module count, gets far more of them wrong
    /// than a readable one, and sampling and decoding it would only fail later.
    /// </summary>
    private static bool FinderLooksRight(BitImage bits, Perspective transform, int columns, int rows)
    {
        int wrong = 0;
        bool Dark(float x, float y)
        {
            Vector2 p = transform.Map(x, y);
            return bits.IsDark((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y));
        }

        for (int x = 0; x < columns; x++)
        {
            wrong += (Dark(x + 0.5f, rows - 0.5f) ? 0 : 1) + (Dark(x + 0.5f, 0.5f) != ((x & 1) == 0) ? 1 : 0);
        }

        for (int y = 0; y < rows; y++)
        {
            wrong += (Dark(0.5f, y + 0.5f) ? 0 : 1) + (Dark(columns - 0.5f, y + 0.5f) != ((y & 1) == 1) ? 1 : 0);
        }

        return wrong * 3 <= (columns + rows) * 2;
    }

    private static bool Clockwise(Vector2[] q)
    {
        float area = 0;
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = q[i], b = q[(i + 1) % 4];
            area += (a.X * b.Y) - (b.X * a.Y);
        }

        return area > 0;
    }

    /// <summary>
    /// The edge along a side of the rectangle: from points spaced along it, walks inward to the first dark pixel, keeps the
    /// nearer half of those hits and fits a line; also returns the share of hits close to the line (1 for a solid side).
    /// </summary>
    private static ((Vector2, Vector2), float)? Edge(BitImage bits, Vector2 a, Vector2 b, Vector2 middle)
    {
        Vector2 along = b - a;
        float length = along.Length();
        if (length < 8)
        {
            return null;
        }

        Vector2 inward = Vector2.Normalize(new Vector2(-along.Y, along.X));
        if (Vector2.Dot(middle - a, inward) < 0)
        {
            inward = -inward;
        }

        int samples = Math.Clamp((int)(length / 2), 12, 80);
        float reach = length * 0.25f;
        var hits = new List<(Vector2 Point, float Depth)>();
        for (int i = 1; i < samples; i++)
        {
            if (hits.Count + (samples - i) < samples / 3)
            {
                return null;
            }

            // A hit is the first dark pixel after a light one: a ray that starts on a dark background outside the label has
            // no edge to find there.
            Vector2 start = a + (along * ((float)i / samples)) - (inward * 2);
            bool light = false;
            for (float d = 0; d < reach; d += 0.5f)
            {
                Vector2 p = start + (inward * d);
                if (!bits.IsDark((int)p.X, (int)p.Y))
                {
                    light = true;
                }
                else if (light)
                {
                    hits.Add((p, d));
                    break;
                }
            }
        }

        if (hits.Count < samples / 3)
        {
            return null;
        }

        // The edge line by consensus: of lines through a hit near each end, the one most hits lie on (the outer one on a clock
        // track, where half the hits go a module deeper), refitted to its inliers.
        int third = Math.Max(1, hits.Count / 3);
        (Vector2 Point, Vector2 Normal)? consensus = null;
        int nearCount = 0;
        float nearDepth = float.MaxValue;
        for (int i = 0; i < third; i += Math.Max(1, third / 8))
        {
            for (int j = hits.Count - third; j < hits.Count; j += Math.Max(1, third / 8))
            {
                Vector2 p = hits[i].Point, q = hits[j].Point;
                if (Vector2.DistanceSquared(p, q) < 16)
                {
                    continue;
                }

                // The inliers' count and mean depth; on a tie in count, the shallower line wins.
                Vector2 d = Vector2.Normalize(q - p), n = new(-d.Y, d.X);
                int count = 0;
                double depth = 0;
                foreach ((Vector2 point, float hitDepth) in hits)
                {
                    if (MathF.Abs(Vector2.Dot(point - p, n)) <= 1.5f)
                    {
                        count++;
                        depth += hitDepth;
                    }
                }

                float mean = count == 0 ? float.MaxValue : (float)(depth / count);
                if (count > nearCount || (count == nearCount && count > 0 && mean < nearDepth))
                {
                    (consensus, nearCount, nearDepth) = ((p, n), count, mean);
                }
            }
        }

        List<Vector2> near = [];
        if (consensus is (Vector2 origin0, Vector2 normal0))
        {
            foreach ((Vector2 point, _) in hits)
            {
                if (MathF.Abs(Vector2.Dot(point - origin0, normal0)) <= 1.5f)
                {
                    near.Add(point);
                }
            }
        }

        if (near.Count < 4 || Shapes.FitLine(near) is not (Vector2, Vector2) line)
        {
            return null;
        }

        // Refit twice with the hits within 2 pixels of the line.
        for (int pass = 0; pass < 2; pass++)
        {
            Vector2 n = new(-line.Item2.Y, line.Item2.X), origin = line.Item1;
            List<Vector2> inliers = [.. hits.Where(h => MathF.Abs(Vector2.Dot(h.Point - origin, n)) <= 2).Select(h => h.Point)];
            if (inliers.Count < near.Count || Shapes.FitLine(inliers) is not (Vector2, Vector2) refit)
            {
                break;
            }

            (near, line) = (inliers, refit);
        }

        // Solidity: the dark share along the fitted edge, 1.5 and 2.5 pixels inside it, between 10 % and 90 % of its length.
        Vector2 direction = line.Item2, normal = Vector2.Dot(new Vector2(-direction.Y, direction.X), inward) > 0 ? new Vector2(-direction.Y, direction.X) : new Vector2(direction.Y, -direction.X);
        float ta = Vector2.Dot(a - line.Item1, direction), tb = Vector2.Dot(b - line.Item1, direction);
        int dark = 0, total = 0;
        foreach (float inset in (ReadOnlySpan<float>)[1.5f, 2.5f])
        {
            for (int i = 0; i <= 40; i++)
            {
                float t = ta + ((tb - ta) * (0.1f + (0.8f * i / 40)));
                Vector2 p = line.Item1 + (direction * t) + (normal * inset);
                dark += bits.IsDark((int)p.X, (int)p.Y) ? 1 : 0;
                total++;
            }
        }

        return (line, (float)dark / total);
    }

    /// <summary>Where the solid arm from the L corner toward an end stops being dark, walking 1.5 pixels inside it.</summary>
    private static Vector2? ArmEnd(BitImage bits, Vector2 corner, Vector2 end, Vector2 opposite)
    {
        Vector2 along = end - corner;
        float length = along.Length();
        if (length < 8)
        {
            return null;
        }

        Vector2 direction = along / length, inward = Vector2.Normalize(opposite - corner - (direction * Vector2.Dot(opposite - corner, direction)));
        float last = -1;
        int gap = 0;
        for (float t = 0; t < length * 1.3f; t += 0.5f)
        {
            Vector2 p = corner + (direction * t) + (inward * 1.5f);
            if (bits.IsDark((int)p.X, (int)p.Y))
            {
                last = t;
                gap = 0;
            }
            else if (++gap > 4)
            {
                break;
            }
        }

        return last < length * 0.6f ? null : corner + (direction * (last + 0.5f));
    }

    /// <summary>
    /// Searches around an estimate of the corner opposite the L for the position whose two clock tracks (from top-left and to
    /// bottom-right) have the most runs of a regular length: a track that drifts into the data loses its rhythm.
    /// </summary>
    private static Vector2? BestFourth(BitImage bits, Vector2 topLeft, Vector2 bottomRight, Vector2 bottomLeft, Vector2 estimate)
    {
        // The module size from the first runs of the top clock track, where it is still on the edge.
        float module = FirstRuns(bits, topLeft, estimate, Vector2.Normalize(bottomLeft - topLeft));
        if (module <= 0)
        {
            return null;
        }

        // Every second position of a 13 x 13 grid a third of a module apart, then the eight around the best of those.
        Vector2? best = null;
        int bestScore = -1, bestX = 0, bestY = 0;
        void Try(int dx, int dy)
        {
            Vector2 candidate = estimate + (new Vector2(dx, dy) * (module / 3));
            int score = Regular(bits, topLeft, candidate, Vector2.Normalize(bottomLeft - topLeft) * (module / 2))
                + Regular(bits, candidate, bottomRight, Vector2.Normalize(topLeft - candidate) * (module / 2));
            if (score > bestScore)
            {
                (best, bestScore, bestX, bestY) = (candidate, score, dx, dy);
            }
        }

        for (int dy = -6; dy <= 6; dy += 2)
        {
            for (int dx = -6; dx <= 6; dx += 2)
            {
                Try(dx, dy);
            }
        }

        int cx = bestX, cy = bestY;
        for (int dy = cy - 1; dy <= cy + 1; dy++)
        {
            for (int dx = cx - 1; dx <= cx + 1; dx++)
            {
                if ((dx != cx || dy != cy) && Math.Abs(dx) <= 6 && Math.Abs(dy) <= 6)
                {
                    Try(dx, dy);
                }
            }
        }

        return best;
    }

    /// <summary>The mean length of the first four runs along a line shifted inward by 1.5 pixels: about one module.</summary>
    private static float FirstRuns(BitImage bits, Vector2 from, Vector2 to, Vector2 inward)
    {
        Span<int> runs = stackalloc int[6];
        int count = Runs(bits, from + (inward * 1.5f), to + (inward * 1.5f), runs);
        return count < 6 ? 0 : (runs[1] + runs[2] + runs[3] + runs[4]) / 4f;
    }

    /// <summary>The number of runs along a line within 40 % of the median run length.</summary>
    private static int Regular(BitImage bits, Vector2 from, Vector2 to, Vector2 shift)
    {
        int steps = (int)Vector2.Distance(from + shift, to + shift);
        Span<int> runs = steps < 1024 ? stackalloc int[steps + 1] : new int[steps + 1];
        int count = Runs(bits, from + shift, to + shift, runs);
        if (count < 4)
        {
            return 0;
        }

        runs = runs[..count];
        Span<int> sorted = count <= 1024 ? stackalloc int[count] : new int[count];
        runs.CopyTo(sorted);
        sorted.Sort();
        int median = sorted[count / 2], regular = 0;
        foreach (int r in runs)
        {
            regular += MathF.Abs(r - median) <= median * 0.4f ? 1 : 0;
        }

        return regular;
    }

    /// <summary>
    /// The run lengths of dark and light along a line, one sample a pixel; fills <paramref name="runs"/> as far as it reaches and
    /// returns the number of runs, which may be more.
    /// </summary>
    private static int Runs(BitImage bits, Vector2 from, Vector2 to, Span<int> runs)
    {
        int steps = (int)Vector2.Distance(from, to), count = 0;
        bool previous = false;
        for (int i = 0; i <= steps; i++)
        {
            Vector2 p = Vector2.Lerp(from, to, (float)i / Math.Max(steps, 1));
            bool dark = bits.IsDark((int)p.X, (int)p.Y);
            if (count > 0 && dark == previous)
            {
                if (count <= runs.Length)
                {
                    runs[count - 1]++;
                }
            }
            else
            {
                if (count < runs.Length)
                {
                    runs[count] = 1;
                }

                count++;
                previous = dark;
            }
        }

        return count;
    }

    /// <summary>The mean depth of the hits among the points: lower is nearer the outside.</summary>
    /// <summary>
    /// Counts the dark modules of the clock track along the top (or right) side: lines just inside the edge, at several insets,
    /// each give a count; a count is believed only from insets inside its own first module, and the most common one wins.
    /// </summary>
    private static int Clock(BitImage bits, Vector2 topLeft, Vector2 topRight, Vector2 bottomLeft, Vector2 bottomRight, bool top)
    {
        Vector2 from = top ? topLeft : topRight, to = top ? topRight : bottomRight;
        Vector2 inward = Vector2.Normalize(top ? bottomLeft - topLeft : topLeft - topRight);
        float side = Vector2.Distance(from, to);
        Span<int> counts = stackalloc int[10], votes = stackalloc int[10];
        int distinct = 0;
        foreach (float inset in (ReadOnlySpan<float>)[1, 1.5f, 2, 2.5f, 3, 4, 5, 6, 8, 10])
        {
            int runs = DarkRuns(bits, from + (inward * inset), to + (inward * inset));
            if (runs >= 4 && inset < 0.6f * side / (2 * runs))
            {
                int at = counts[..distinct].IndexOf(runs);
                if (at < 0)
                {
                    (at, counts[distinct], votes[distinct]) = (distinct, runs, 0);
                    distinct++;
                }

                votes[at]++;
            }
        }

        int count = 0, most = 0;
        for (int i = 0; i < distinct; i++)
        {
            if (votes[i] > most || (votes[i] == most && counts[i] > count))
            {
                (count, most) = (counts[i], votes[i]);
            }
        }

        return count;
    }

    /// <summary>
    /// The number of dark runs along a line, from their period rather than their count, so a split or merged run does not
    /// change it: runs and gaps shorter than a pixel are noise; the period is the mean of the start-to-start distances near
    /// their median.
    /// </summary>
    private static int DarkRuns(BitImage bits, Vector2 from, Vector2 to)
    {
        int steps = (int)(Vector2.Distance(from, to) * 2) + 1;
        Span<int> buffer = steps < 2048 ? stackalloc int[(steps / 2) + 2] : new int[(steps / 2) + 2];
        int found = 0;
        int runStart = -1, lightRun = 0;
        for (int i = 0; i <= steps; i++)
        {
            Vector2 p = Vector2.Lerp(from, to, (float)i / steps);
            if (bits.IsDark((int)p.X, (int)p.Y))
            {
                if (runStart < 0)
                {
                    runStart = i;
                }

                lightRun = 0;
            }
            else if (runStart >= 0 && ++lightRun >= 2)
            {
                // A dark run of at least two samples (a pixel) counts.
                if (i - lightRun - runStart + 1 >= 2)
                {
                    buffer[found++] = runStart;
                }

                runStart = -1;
            }
        }

        if (runStart >= 0 && steps - runStart + 1 >= 2)
        {
            buffer[found++] = runStart;
        }

        if (found < 4)
        {
            return found;
        }

        ReadOnlySpan<int> starts = buffer[..found];
        Span<int> periods = found <= 1024 ? stackalloc int[found - 1] : new int[found - 1];
        for (int i = 1; i < found; i++)
        {
            periods[i - 1] = starts[i] - starts[i - 1];
        }

        Span<int> sorted = found <= 1024 ? stackalloc int[found - 1] : new int[found - 1];
        periods.CopyTo(sorted);
        sorted.Sort();
        int median = sorted[periods.Length / 2], regular = 0;
        long sum = 0;
        foreach (int d in periods)
        {
            if (d >= median * 0.6f && d <= median * 1.4f)
            {
                regular++;
                sum += d;
            }
        }

        if (regular < periods.Length * 0.6f)
        {
            return found;
        }

        // The first run starts at the line's start; the count is the span to the last regular start over the period, plus one.
        float period = (float)((double)sum / regular);
        return (int)MathF.Round((starts[^1] - starts[0]) / period) + 1;
    }
}
