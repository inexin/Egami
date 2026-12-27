using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Drawing;

namespace Egami.Metafiles;

/// <summary>
/// <see cref="Path.Simplify"/> within a bound on its work. The solver's time grows with the pairs of segments whose bounds
/// overlap, so it has no bound for a path whose parts lie on each other, such as a glyph run drawn many times at one point.
/// A path past the budget is taken apart first: copies of its contours that every winding number can be divided by are dropped,
/// and groups of contours with bounds apart are resolved one by one.
/// </summary>
internal static class PathOverlaps
{
    /// <summary>
    /// The work, in the units of <see cref="Fits(Path)"/> (about a quarter of a microsecond each), one solver run may take beyond
    /// <see cref="BudgetPerSegment"/> for each of the path's segments. Small paths at their budget resolve in up to some tens of
    /// milliseconds (measured in Release on a desktop x64 CPU: 161 squares of side 5 in a 20 by 20 area, 29 ms; 28 circles
    /// scattered over one another, 62 ms; three circles at one place, 136 ms), large ones in up to some tens of microseconds a
    /// segment (a spiky 27,000-gon, 0.7 s).
    /// </summary>
    internal const long Budget = 120_000;

    /// <summary>
    /// The work each segment brings with it: a large drawing in one path, such as a map, overlaps itself in proportion to its
    /// size (60 units a segment for a world map of 3,500 cubic segments), while the paths the budget is for, with parts on one
    /// another, grow with the square.
    /// </summary>
    internal const long BudgetPerSegment = 128;

    /// <summary>Whether a path operation on two regions, whose work grows with the crossings of both together, is within the budget.</summary>
    internal static bool Fits(Path left, Path right) => Fits(new PathBuilder().AddPath(left).AddPath(right).ToPath());

    private const long CrossingLines = 40, Curved = 20, AlikeCurves = 400, SameCurves = 8000;

    /// <summary>
    /// Returns the path simplified as <see cref="Path.Simplify"/> does, or null when that is past the budget.
    /// <paramref name="once"/> is the path, but for one past the budget whose contours are copies, one of each
    /// (<see cref="WithoutCopies(Path)"/>).
    /// </summary>
    internal static Path? Resolve(Path path, float tolerance, out Path once)
    {
        once = path;
        if (Fits(path))
        {
            return path.Simplify(tolerance);
        }

        once = WithoutCopies(path);
        if (once != path && Fits(once))
        {
            return once.Simplify(tolerance);
        }

        List<List<Path>> islands = Islands(once.Contours, tolerance);
        if (islands.Count < 2)
        {
            return null;
        }

        // Contours whose bounds are apart do not change each other's winding numbers.
        PathBuilder joined = new();
        foreach (List<Path> island in islands)
        {
            if (island.Count == 1 && island[0].IsConvex)
            {
                joined.AddPath(island[0]);
                continue;
            }

            Path part = Join(island, path.FillRule);
            if (!Fits(part))
            {
                return null;
            }

            joined.AddPath(part.Simplify(tolerance));
        }

        return joined.ToPath();
    }

    private static Path Join(IReadOnlyList<Path> contours, FillRule rule)
    {
        PathBuilder builder = new();
        foreach (Path contour in contours)
        {
            builder.AddPath(contour);
        }

        return builder.ToPath(rule);
    }

    /// <summary>
    /// One of each contour of a nonzero path when every distinct one appears the same number of times k, which divides every
    /// winding number by k and so keeps what is nonzero; otherwise the path itself.
    /// </summary>
    internal static Path WithoutCopies(Path path)
    {
        IReadOnlyList<Path> contours = path.Contours;
        Dictionary<Path, int> counts = new(SameOutline.Instance);
        List<Path> first = [];
        foreach (Path contour in contours)
        {
            ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, contour, out bool seen);
            count++;
            if (!seen)
            {
                first.Add(contour);
            }
        }

        if (first.Count == contours.Count)
        {
            return path;
        }

        int k = counts[first[0]];
        foreach (Path contour in first)
        {
            if (counts[contour] != k)
            {
                return path;
            }
        }

        return Join(first, path.FillRule);
    }

    /// <summary>
    /// The contours in groups whose bounds are apart from every other group's by more than a margin, each in the order of the
    /// path, the groups in the order of their first contours. A sweep from the left keeps the groups it may still meet as
    /// disjoint vertical spans, sorted, so it takes O(n log n); a group's span covers its members, which may join two groups that
    /// only come near, never split one.
    /// </summary>
    private static List<List<Path>> Islands(IReadOnlyList<Path> contours, float margin)
    {
        int n = contours.Count;
        int[] order = new int[n], parent = new int[n];
        float[] lefts = new float[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = parent[i] = i;
            lefts[i] = contours[i].Bounds.Left;
        }

        Array.Sort(lefts, order);
        List<(float Top, float Bottom, float Right, int Root)> spans = [];
        foreach (int i in order)
        {
            RectF box = contours[i].Bounds;
            float top = box.Top, bottom = box.Bottom, right = box.Right;

            // The spans are disjoint and sorted, so their bottoms are sorted too: find the first that reaches down to this box.
            int lo = 0, hi = spans.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (spans[mid].Bottom + margin < top)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            int end = lo;
            for (; end < spans.Count && spans[end].Top <= box.Bottom + margin; end++)
            {
                (float Top, float Bottom, float Right, int Root) span = spans[end];
                if (span.Right + margin >= box.Left)
                {
                    parent[Find(parent, span.Root)] = Find(parent, i);
                    (top, bottom, right) = (MathF.Min(top, span.Top), MathF.Max(bottom, span.Bottom), MathF.Max(right, span.Right));
                }
            }

            // A span this box reaches that ends to its left ends there for every later box too: it is dropped.
            spans.RemoveRange(lo, end - lo);
            spans.Insert(lo, (top, bottom, right, i));
        }

        List<List<Path>> islands = [];
        Dictionary<int, List<Path>> byRoot = [];
        for (int i = 0; i < n; i++)
        {
            int root = Find(parent, i);
            if (!byRoot.TryGetValue(root, out List<Path>? island))
            {
                byRoot[root] = island = [];
                islands.Add(island);
            }

            island.Add(contours[i]);
        }

        return islands;

        static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }
    }

    private struct Box
    {
        public float Left, Top, Right, Bottom;
        public Vector2 From, To;
        public bool Curve;
    }

    /// <summary>
    /// Whether the solver's work on a path is within its budget, estimated by a sweep over the boxes of its segments that
    /// stops once it is not. A pair of boxes that overlap counts 1; lines that cross, more; pairs with a curve, more again, and
    /// most for two curves that nearly or wholly coincide, which the solver cuts apart thousands of times.
    /// </summary>
    internal static bool Fits(Path path)
    {
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<Vector2> points = path.Points;
        int most = verbs.Length + 1;
        foreach (PathVerb verb in verbs)
        {
            most += verb == PathVerb.Move ? 1 : 0; // the line that closes a contour left open
        }

        Box[] boxes = ArrayPool<Box>.Shared.Rent(most);
        float[] lefts = ArrayPool<float>.Shared.Rent(most);
        try
        {
            int n = 0, p = 0, contours = 0;
            Vector2 start = default, last = default;
            foreach (PathVerb verb in verbs)
            {
                switch (verb)
                {
                    case PathVerb.Move:
                        CloseContour(boxes, ref n, last, start);
                        start = last = points[p++];
                        contours++;
                        break;
                    case PathVerb.Line:
                        Add(boxes, ref n, last, points[p], Vector2.Min(last, points[p]), Vector2.Max(last, points[p]), curve: false);
                        last = points[p++];
                        break;
                    case PathVerb.Quad:
                        {
                            Vector2 c = points[p], e = points[p + 1];
                            Add(boxes, ref n, last, e, Vector2.Min(Vector2.Min(last, c), e), Vector2.Max(Vector2.Max(last, c), e), curve: true);
                            last = e;
                            p += 2;
                            break;
                        }

                    case PathVerb.Cubic:
                        {
                            Vector2 c1 = points[p], c2 = points[p + 1], e = points[p + 2];
                            Add(boxes, ref n, last, e, Vector2.Min(Vector2.Min(last, c1), Vector2.Min(c2, e)), Vector2.Max(Vector2.Max(last, c1), Vector2.Max(c2, e)), curve: true);
                            last = e;
                            p += 3;
                            break;
                        }

                    default:
                        CloseContour(boxes, ref n, last, start);
                        last = start;
                        break;
                }
            }

            CloseContour(boxes, ref n, last, start);

            // The solver also casts a ray for each separate piece, so many contours cost about their square.
            long limit = Budget + (BudgetPerSegment * n), work = (long)contours * contours / 16;
            if (work > limit)
            {
                return false;
            }

            for (int i = 0; i < n; i++)
            {
                lefts[i] = boxes[i].Left;
            }

            Array.Sort(lefts, boxes, 0, n);
            for (int i = 0; i < n; i++)
            {
                ref readonly Box a = ref boxes[i];
                int j = i + 1;
                for (; j < n && boxes[j].Left <= a.Right; j++)
                {
                    ref readonly Box b = ref boxes[j];
                    if (b.Top <= a.Bottom && a.Top <= b.Bottom)
                    {
                        work += Cost(in a, in b);
                        if (work > limit)
                        {
                            return false;
                        }
                    }
                }

                work += (j - i) >> 4; // the pairs looked at
                if (work > limit)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(lefts);
            ArrayPool<Box>.Shared.Return(boxes);
        }

        static void Add(Box[] boxes, ref int n, Vector2 from, Vector2 to, Vector2 min, Vector2 max, bool curve)
            => boxes[n++] = new Box { Left = min.X, Top = min.Y, Right = max.X, Bottom = max.Y, From = from, To = to, Curve = curve };

        static void CloseContour(Box[] boxes, ref int n, Vector2 last, Vector2 start)
        {
            if (last != start)
            {
                Add(boxes, ref n, last, start, Vector2.Min(last, start), Vector2.Max(last, start), curve: false);
            }
        }
    }

    private static long Cost(in Box a, in Box b)
    {
        if (a.Curve && b.Curve)
        {
            float size = MathF.Max(MathF.Max(a.Right - a.Left, a.Bottom - a.Top), MathF.Max(b.Right - b.Left, b.Bottom - b.Top));
            float apart = MathF.Max(
                MathF.Max(MathF.Abs(a.Left - b.Left), MathF.Abs(a.Top - b.Top)),
                MathF.Max(MathF.Abs(a.Right - b.Right), MathF.Abs(a.Bottom - b.Bottom)));
            return size == 0 ? Curved : apart * 1024 <= size ? SameCurves : apart * 64 <= size ? AlikeCurves : Curved;
        }

        if (a.Curve || b.Curve)
        {
            return Curved;
        }

        return Side(a.From, a.To, b.From) * Side(a.From, a.To, b.To) < 0 && Side(b.From, b.To, a.From) * Side(b.From, b.To, a.To) < 0 ? CrossingLines : 1;

        // In double: the products of very large coordinates overflow a float.
        static int Side(Vector2 from, Vector2 to, Vector2 p)
        {
            double dx = (double)to.X - from.X, dy = (double)to.Y - from.Y, ex = (double)p.X - from.X, ey = (double)p.Y - from.Y;
            return Math.Sign((dx * ey) - (dy * ex));
        }
    }

    /// <summary>Equality of two contours by their verbs and the bits of their points.</summary>
    private sealed class SameOutline : IEqualityComparer<Path>
    {
        public static readonly SameOutline Instance = new();

        public bool Equals(Path? x, Path? y)
            => x!.Verbs.SequenceEqual(y!.Verbs) && MemoryMarshal.AsBytes(x.Points).SequenceEqual(MemoryMarshal.AsBytes(y.Points));

        public int GetHashCode(Path path)
        {
            HashCode hash = default;
            hash.AddBytes(MemoryMarshal.AsBytes(path.Verbs));
            hash.AddBytes(MemoryMarshal.AsBytes(path.Points));
            return hash.ToHashCode();
        }
    }
}
