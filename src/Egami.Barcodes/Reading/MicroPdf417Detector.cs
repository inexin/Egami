using System.Numerics;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Finds MicroPDF417 symbols. Scan lines in several directions find the left edge (a left row address pattern followed by a
/// codeword) and the right edge (a right row address pattern, the stop bar and the light after it); the hits on each are grouped
/// and fitted as an edge, as PDF417's start and stop patterns are. The rows are only two modules high, too low to resample
/// between the corners of the two edges as PDF417 is, so each row is read along its own line instead: every hit knows its row
/// address pattern, the hits of one row on either edge give the row's ends, and the left and right patterns of a size go up
/// together, a fixed step apart.
/// </summary>
internal static class MicroPdf417Detector
{
    /// <summary>The narrowest module a hit may have, in half-pixel samples.</summary>
    private const float MinSamples = 3;

    private readonly record struct Edge(Vector2 Top, Vector2 Bottom, float Unit, List<Pdf417Detector.Hit> Hits);

    public static List<Found> Detect(BitImage bits, LuminanceImage image, int effort, Vector2 offset)
    {
        var results = new List<Found>();
        // A hit needs a row address pattern and a codeword, 27 modules, inside a row two modules high: it holds on lines within
        // about 4 degrees of the rows. The lines turn in steps of 90 degrees below effort 5 (rows and columns, as PDF417's), 9
        // below 7 and 6 from 7; each line is read both ways.
        int spacing = effort >= 7 ? 1 : 2, turn = effort >= 7 ? 6 : effort >= 5 ? 9 : 90;
        var angles = new List<float>();
        for (int angle = 0; angle < 180; angle += turn)
        {
            angles.Add(angle);
        }

        foreach (float angle in angles)
        {
            float radians = angle * MathF.PI / 180;
            var u = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
            foreach (Found found in DetectAlong(bits, image, u, spacing))
            {
                Vector2 center = (found.Corners[0] + found.Corners[2]) / 2;
                if (!results.Any(r => Search.Inside(r.Corners, center + offset)))
                {
                    results.Add(found with { Corners = [.. found.Corners.Select(p => p + offset)] });
                }
            }
        }

        return results;
    }

    /// <summary>The symbols whose rows run along <paramref name="u"/> or against it: one scan, its lines read both ways.</summary>
    private static List<Found> DetectAlong(BitImage bits, LuminanceImage image, Vector2 u, int spacing)
    {
        List<Pdf417Detector.Hit> lefts = [], rights = [], backLefts = [], backRights = [];
        var backAt = new List<float>();
        int[] back = [];
        Pdf417Detector.Scan(bits, u, spacing, (runs, firstDark, at, origin, line) =>
        {
            Hits(runs, firstDark, at, origin, u, line, lefts, rights);

            // Backwards: the runs reversed, each starting where it ended forwards, along -u.
            int count = runs.Length;
            if (back.Length < count)
            {
                back = new int[Math.Max(count, back.Length * 2)];
            }

            backAt.Clear();
            for (int j = 0; j < count; j++)
            {
                int k = count - 1 - j;
                back[j] = runs[k];
                backAt.Add(-(at[k] + (runs[k] * 0.5f)));
            }

            Hits(back.AsSpan(0, count), (count - 1 - firstDark) % 2 == 0 ? 0 : 1, backAt, origin, -u, line, backLefts, backRights);
        });

        List<Found> results = Pair(bits, image, lefts, rights, u, spacing);
        results.AddRange(Pair(bits, image, backLefts, backRights, -u, spacing));
        return results;
    }

    /// <summary>
    /// The left and right edge hits on one scan line read along <paramref name="u"/>: a left row address pattern before a
    /// codeword, where the pattern starts, and a codeword, a right row address pattern and the stop bar, where the bar ends.
    /// </summary>
    private static void Hits(ReadOnlySpan<int> runs, int firstDark, List<float> at, Vector2 origin, Vector2 u, int line, List<Pdf417Detector.Hit> lefts, List<Pdf417Detector.Hit> rights)
    {
        for (int s = firstDark; s + 6 <= runs.Length; s += 2)
        {
            if (MicroPdf417Decoder.SideRap(runs.Slice(s, 6)) is not int rap)
            {
                continue;
            }

            // In half-pixel samples, as the runs are; the hit's module width is in pixels.
            float samples = MicroPdf417Decoder.Width(runs.Slice(s, 6)) / 10f;
            if (samples < MinSamples)
            {
                // Modules under about a pixel and a half: noise makes such patterns everywhere, and they would not read.
                continue;
            }

            if (s + 14 <= runs.Length && MicroPdf417Decoder.IsCodeword(runs.Slice(s + 6, 8), samples))
            {
                lefts.Add(new Pdf417Detector.Hit(line, origin + (u * at[s]), samples * 0.5f, rap));
            }

            // The right edge: a codeword, the right row address pattern, the stop bar and light after it. A scan line slanted
            // across the rows can cross into the next row between the codeword and the pattern and still hit.
            if (s >= 8 && s + 7 <= runs.Length && runs[s + 6] > samples * 0.3f && runs[s + 6] < samples * 2.2f
                && (s + 7 == runs.Length || runs[s + 7] > samples * 0.5f) && MicroPdf417Decoder.IsCodeword(runs.Slice(s - 8, 8), samples))
            {
                float end = s + 7 < at.Count ? at[s + 7] : at[s + 6] + (runs[s + 6] * 0.5f);
                rights.Add(new Pdf417Detector.Hit(line, origin + (u * end), samples * 0.5f, rap));
            }
        }
    }

    /// <summary>Pairs the left and right edges the hits along one direction make, and reads the rows between each pair.</summary>
    private static List<Found> Pair(BitImage bits, LuminanceImage image, List<Pdf417Detector.Hit> lefts, List<Pdf417Detector.Hit> rights, Vector2 u, int spacing)
    {
        var results = new List<Found>();
        if (lefts.Count < 3 || rights.Count < 3)
        {
            return results;
        }

        // The bars walked along the edges: every row address pattern starts with a bar of two modules or more.
        List<Edge> leftEdges = Edges(bits, lefts, u, spacing, 1);
        List<Edge> rightEdges = Edges(bits, rights, u, spacing, -10);
        foreach (Edge left in leftEdges)
        {
            Vector2 d = Vector2.Normalize(left.Bottom - left.Top), forward = new(-d.Y, d.X);
            if (Vector2.Dot(forward, u) < 0)
            {
                forward = -forward;
            }

            // The right edge: about parallel, overlapping along the mean of both edges (in perspective they lean apart), 38 to
            // 99 modules ahead and about as long; codeword columns can line up into edges that look like it, so the one most
            // like the left edge in length goes first.
            float length = Vector2.Distance(left.Top, left.Bottom);
            var candidates = new List<(Edge Edge, float Rank)>();
            foreach (Edge right in rightEdges)
            {
                Vector2 rd = Vector2.Normalize(right.Bottom - right.Top);
                float rightLength = Vector2.Distance(right.Top, right.Bottom);
                float ahead = Vector2.Dot(((right.Top + right.Bottom - left.Top - left.Bottom) / 2), forward);
                Vector2 along = Vector2.Normalize(d + (rd * MathF.Sign(Vector2.Dot(rd, d))));
                float a0 = Vector2.Dot(right.Top - left.Top, along), a1 = Vector2.Dot(right.Bottom - left.Top, along), span = Vector2.Dot(left.Bottom - left.Top, along);
                float overlap = MathF.Min(MathF.Max(a0, a1), span) - MathF.Max(MathF.Min(a0, a1), 0);
                if (ahead > left.Unit * 30 && ahead < left.Unit * 120 && MathF.Abs(Vector2.Dot(rd, d)) > 0.8f
                    && overlap > 0.5f * MathF.Min(span, MathF.Abs(a1 - a0)) && MathF.Abs(rightLength - length) < 0.3f * MathF.Max(length, rightLength))
                {
                    candidates.Add((right, MathF.Abs(rightLength - length)));
                }
            }

            foreach ((Edge right, float _) in candidates.OrderBy(c => c.Rank).Take(3))
            {
                if (ReadRows(bits, image, left.Hits, right.Hits, d, left.Unit) is Found found)
                {
                    results.Add(found);
                    break;
                }
            }
        }

        return results;
    }

    /// <summary>
    /// The fitted edges of the groups of hits, at least four rows of two modules long, each with all the hits along it: a
    /// slanted symbol's hits fall into several groups along one edge, and its rows need the hits of every row. An edge whose
    /// hits mostly belong to an edge already found is the same edge.
    /// </summary>
    private static List<Edge> Edges(BitImage bits, List<Pdf417Detector.Hit> hits, Vector2 u, int spacing, float bar)
    {
        var edges = new List<Edge>();
        var taken = new HashSet<int>();
        foreach (List<Pdf417Detector.Hit> group in Pdf417Detector.Group(hits, spacing, 1.5f, rows: 3).OrderByDescending(g => g.Count))
        {
            if (Pdf417Detector.Edge(bits, group, u, spacing, bar) is not (Vector2 top, Vector2 bottom, float unit) || Vector2.Distance(top, bottom) < unit * 6)
            {
                continue;
            }

            Vector2 d = Vector2.Normalize(bottom - top), normal = new(-d.Y, d.X);
            float length = Vector2.Distance(top, bottom), near = MathF.Max(unit, 1.5f);
            var along = new List<Pdf417Detector.Hit>();
            var indices = new List<int>();
            for (int i = 0; i < hits.Count; i++)
            {
                Vector2 offset = hits[i].Point - top;
                float t = Vector2.Dot(offset, d);
                if (MathF.Abs(Vector2.Dot(offset, normal)) <= near && t >= -unit && t <= length + unit)
                {
                    along.Add(hits[i]);
                    indices.Add(i);
                }
            }

            if (indices.Count(taken.Contains) * 2 > indices.Count)
            {
                continue;
            }

            taken.UnionWith(indices);
            edges.Add(new Edge(top, bottom, unit, along));
        }

        return edges;
    }

    /// <summary>
    /// Reads the rows between a left and a right edge: the median of each edge's hits per row address pattern is where the row
    /// meets the edge; the step between the left and right patterns whose pairs agree best on the row's vector pairs them; rows missed on
    /// either edge are interpolated from their neighbours, and each row is read along its line and beside it.
    /// </summary>
    private static Found? ReadRows(BitImage bits, LuminanceImage image, List<Pdf417Detector.Hit> lefts, List<Pdf417Detector.Hit> rights, Vector2 down, float unit)
    {
        Dictionary<int, Vector2> left = Means(lefts), right = Means(rights);
        // The step from a row's left pattern to its right one: 0, 8, 16, 32 or 48 by the size. Each step's pairs should agree on
        // the row's vector from left to right; a pair whose right end is off (a slanted line reading the next row's pattern) or
        // whose left end is a stray falls out. A wrong step pairs rows 8 or more apart, whose vectors also agree but slant: the
        // step whose vector stands most nearly square to the edges wins.
        List<(int Pattern, Vector2 Left, Vector2 Right)> rows = [];
        float squarest = float.MaxValue;
        foreach (int step in (ReadOnlySpan<int>)[0, 8, 16, 32, 48])
        {
            var pairs = new List<(int Pattern, Vector2 Left, Vector2 Right)>();
            foreach ((int l, Vector2 p) in left)
            {
                if (right.TryGetValue(((l - 1 + step) % 52) + 1, out Vector2 q))
                {
                    pairs.Add((l, p, q));
                }
            }

            if (pairs.Count < 2)
            {
                continue;
            }

            Vector2 median = new(Median(pairs.Select(x => x.Right.X - x.Left.X)), Median(pairs.Select(x => x.Right.Y - x.Left.Y)));
            List<(int, Vector2, Vector2)> agreeing = [.. pairs.Where(x => Vector2.Distance(x.Right - x.Left, median) < unit * 1.5f)];
            float slant = MathF.Abs(Vector2.Dot(Vector2.Normalize(median), down));
            if (agreeing.Count >= 2 && slant < squarest)
            {
                (rows, squarest) = (agreeing, slant);
            }
        }

        if (rows.Count < 2)
        {
            return null;
        }

        rows.Sort((a, b) => Vector2.Dot(a.Left, down).CompareTo(Vector2.Dot(b.Left, down)));
        int first = rows[0].Pattern;
        var indexed = new SortedDictionary<int, (Vector2 Left, Vector2 Right)>();
        foreach ((int pattern, Vector2 l, Vector2 r) in rows)
        {
            int index = (pattern - first + 52) % 52;
            if (index > 44)
            {
                // A row above the top one by its pattern but not by its place: a stray hit.
                continue;
            }

            indexed.TryAdd(index, (l, r));
        }

        if (indexed.Count < 2)
        {
            return null;
        }

        // Each row's ends: paired, else between the nearest paired rows above and below; a row beyond the last paired rows on
        // either side as far on as one row's step.
        int[] known = [.. indexed.Keys];
        var reader = new RowReader(bits, image, unit);

        // The hits on a slanted scan line lie low in the row on one edge and high on the other, so the line between a row's
        // ends can slant across the rows. The slant is found on the paired rows: the right end moved along the edge in half
        // modules, the move that reads the most rows wins.
        int bestTilt = 0, bestRead = -1;
        for (int tilt = -4; tilt <= 4; tilt++)
        {
            int read = 0;
            foreach (int index in known)
            {
                (Vector2 l, Vector2 r) = indexed[index];
                read += reader.Read(l, r + (down * tilt * 0.5f * unit), 0, index, binarizedOnly: true, null) ? 1 : 0;
            }

            if (read > bestRead || (read == bestRead && Math.Abs(tilt) < Math.Abs(bestTilt)))
            {
                (bestTilt, bestRead) = (tilt, read);
            }
        }

        if (bestRead == 0)
        {
            return null;
        }

        // Every row, beside its line and on the slants either side; on past the paired rows each way until two rows in a row
        // do not read.
        var lines = new List<MicroPdf417Decoder.Line>();
        bool ReadRow(int index)
        {
            (Vector2 l, Vector2 r) = Ends(indexed, known, index);
            bool any = false;
            foreach ((int tilt, float shift) in (ReadOnlySpan<(int, float)>)[(0, 0), (0, -0.5f), (0, 0.5f), (-1, 0), (1, 0)])
            {
                any |= reader.Read(l, r + (down * (bestTilt + tilt) * 0.5f * unit), shift, index, binarizedOnly: false, lines);
            }

            return any;
        }

        int top = known[0], bottom = known[^1];
        for (int index = top; index <= bottom; index++)
        {
            ReadRow(index);
        }

        for (int index = top - 1, misses = 0; misses < 2 && index > top - 44; index--)
        {
            misses = ReadRow(index) ? 0 : misses + 1;
            top = misses == 0 ? index : top;
        }

        for (int index = bottom + 1, misses = 0; misses < 2 && index < bottom + 44; index++)
        {
            misses = ReadRow(index) ? 0 : misses + 1;
            bottom = misses == 0 ? index : bottom;
        }

        if (MicroPdf417Decoder.Decode(lines, out _) is not DecodedData data)
        {
            return null;
        }

        // The corners: the outer rows' ends, half a row (one module) out.
        (Vector2 topLeft, Vector2 topRight) = Ends(indexed, known, top);
        (Vector2 bottomLeft, Vector2 bottomRight) = Ends(indexed, known, bottom);
        Vector2 half = down * unit;
        return new Found(data, [topLeft - half, topRight - half, bottomRight + half, bottomLeft + half]);
    }

    /// <summary>Reads a row along the line between its ends, from the thresholded bits and from the gray levels.</summary>
    private sealed class RowReader(BitImage bits, LuminanceImage image, float unit)
    {
        private readonly List<int> _runs = [];
        private readonly List<int> _positions = [];
        private readonly List<float> _fineRuns = [];
        private readonly List<float> _fineOffsets = [];
        private byte[] _work = [];
        private byte[] _gray = [];

        /// <summary>
        /// Reads the line from two modules before the left end to two after the right, moved across by
        /// <paramref name="shift"/> modules; adds what it reads to <paramref name="lines"/> and returns whether it read.
        /// </summary>
        public bool Read(Vector2 left, Vector2 right, float shift, int index, bool binarizedOnly, List<MicroPdf417Decoder.Line>? lines)
        {
            Vector2 along = right - left;
            float width = along.Length();
            if (width < unit * 20 || width > unit * 140)
            {
                return false;
            }

            Vector2 dir = along / width, normal = new(-dir.Y, dir.X);
            Vector2 from = left - (dir * unit * 2) + (normal * shift * unit);
            int count = (int)((width + (unit * 4)) * 2);
            if (_gray.Length < count)
            {
                _gray = new byte[count];
            }

            _runs.Clear();
            _positions.Clear();
            bool? previous = null;
            for (int i = 0; i < count; i++)
            {
                Vector2 p = from + (dir * (i * 0.5f));
                bool dark = bits.IsDark((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y));
                if (dark == previous)
                {
                    _runs[^1]++;
                }
                else
                {
                    _runs.Add(1);
                    _positions.Add(i);
                    previous = dark;
                }

                if (!binarizedOnly)
                {
                    _gray[i] = Pdf417Detector.Bilinear(image, p.X, p.Y);
                }
            }

            int firstDark = bits.IsDark((int)MathF.Floor(from.X), (int)MathF.Floor(from.Y)) ? 0 : 1;
            bool read = false;
            if (MicroPdf417Decoder.ReadLine([.. _runs], firstDark, index, [.. _positions]) is MicroPdf417Decoder.Line line)
            {
                lines?.Add(line);
                read = true;
            }

            if (binarizedOnly)
            {
                return read;
            }

            // The same line from the gray levels, with edges between samples, as PDF417 reads it.
            Binarizer.RowRuns(_gray.AsSpan(0, count), _fineRuns, _fineOffsets, ref _work);
            _runs.Clear();
            _positions.Clear();
            for (int i = 0; i < _fineRuns.Count; i++)
            {
                _runs.Add((int)MathF.Round(_fineRuns[i] * 8));
                _positions.Add((int)_fineOffsets[i]);
            }

            if (MicroPdf417Decoder.ReadLine([.. _runs], 1, index, [.. _positions]) is MicroPdf417Decoder.Line fine)
            {
                lines?.Add(fine);
                read = true;
            }

            return read;
        }
    }

    /// <summary>The median point of the hits of each row address pattern: a few stray hits do not move it.</summary>
    private static Dictionary<int, Vector2> Means(List<Pdf417Detector.Hit> hits) =>
        hits.GroupBy(h => h.Rap).ToDictionary(g => g.Key, g => new Vector2(Median(g.Select(h => h.Point.X)), Median(g.Select(h => h.Point.Y))));

    private static float Median(IEnumerable<float> values)
    {
        float[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    /// <summary>A row's ends: its own, or interpolated (or extrapolated) from the nearest paired rows.</summary>
    private static (Vector2 Left, Vector2 Right) Ends(SortedDictionary<int, (Vector2 Left, Vector2 Right)> rows, int[] known, int index)
    {
        if (rows.TryGetValue(index, out (Vector2 Left, Vector2 Right) own))
        {
            return own;
        }

        int below = Array.BinarySearch(known, index);
        below = below < 0 ? ~below : below;
        int a = Math.Clamp(below - 1, 0, known.Length - 2), b = a + 1;
        (Vector2 l0, Vector2 r0) = rows[known[a]];
        (Vector2 l1, Vector2 r1) = rows[known[b]];
        float t = (float)(index - known[a]) / (known[b] - known[a]);
        return (Vector2.Lerp(l0, l1, t), Vector2.Lerp(r0, r1, t));
    }
}
