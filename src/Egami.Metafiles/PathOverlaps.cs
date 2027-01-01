using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Drawing;
using Egami.GdiPlus;

namespace Egami.Metafiles;

/// <summary>
/// <see cref="Path.Simplify"/> within a bound on its work. The solver's time grows with the pairs of segments whose bounds
/// overlap, so it has no bound for a path whose parts lie on each other, such as a glyph run drawn many times at one point.
/// A path past the budget is taken apart first: copies of its contours that every winding number can be divided by are dropped,
/// and groups of contours with bounds apart are resolved one by one.
/// </summary>
internal static class PathOverlaps
{
    /// <summary>Whether a path operation on two regions, whose work grows with the crossings of both together, is within the budget.</summary>
    internal static bool Fits(Path left, Path right) => GdiPlusPathCost.Fits(left, right);

    // Past a playback's budget, an operation still runs when it is this small: two rectangles or the like.
    private const int CheapVerbs = 64, CheapWork = 1024;

    /// <summary>
    /// <see cref="Fits(Path, Path)"/>, charged to what a playback may still spend; once that is spent, only an operation on a
    /// few segments that costs next to nothing.
    /// </summary>
    internal static bool Affords(GdiPlusWorkBudget budget, Path left, Path right)
    {
        bool spent = budget.Left <= 0;
        if (spent && left.Verbs.Length + right.Verbs.Length > CheapVerbs)
        {
            return false;
        }

        bool fits = GdiPlusPathCost.FitsTogether(out long work, left, right);
        budget.Spend(work);
        return fits && !(spent && work > CheapWork);
    }

    // The same for one path; without a budget only the bound on one run applies.
    private static bool Affords(GdiPlusWorkBudget? budget, Path path)
    {
        if (budget is null)
        {
            return Fits(path);
        }

        bool spent = budget.Left <= 0;
        if (spent && path.Verbs.Length > CheapVerbs)
        {
            return false;
        }

        bool fits = GdiPlusPathCost.FitsTogether(out long work, path);
        budget.Spend(work);
        return fits && !(spent && work > CheapWork);
    }

    /// <summary>Whether the solver's work on a path is within its budget (<see cref="GdiPlusPathCost"/>).</summary>
    internal static bool Fits(Path path) => GdiPlusPathCost.Fits(path);

    /// <summary>
    /// Returns the path simplified as <see cref="Path.Simplify"/> does, or null when that is past the budget.
    /// <paramref name="once"/> is the path, but for one past the budget whose contours are copies, one of each
    /// (<see cref="WithoutCopies(Path)"/>). A playback gives its <paramref name="budget"/>, which each run is charged to.
    /// </summary>
    internal static Path? Resolve(Path path, float tolerance, out Path once, GdiPlusWorkBudget? budget = null)
    {
        once = path;
        if (budget is { Left: <= 0 } && path.Verbs.Length > CheapVerbs)
        {
            return null;
        }

        if (Affords(budget, path))
        {
            return path.Simplify(tolerance);
        }

        once = WithoutCopies(path);
        if (once != path && Affords(budget, once))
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
            if (!Affords(budget, part))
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
