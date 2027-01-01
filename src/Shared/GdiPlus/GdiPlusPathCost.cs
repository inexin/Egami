using System.Buffers;
using System.Numerics;

using Egami.Drawing;

namespace Egami.GdiPlus;

/// <summary>
/// What a path operation would cost. The path solver's time grows with the pairs of segments whose bounds overlap, so it has
/// no bound for a path whose parts lie on each other: callers ask before they run it.
/// </summary>
internal static class GdiPlusPathCost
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
    public static bool Fits(Path left, Path right) => FitsTogether([left, right]);

    private const long CrossingLines = 40, Curved = 20, AlikeCurves = 400, SameCurves = 8000;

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
    public static bool Fits(Path path) => FitsTogether([path]);

    /// <summary>The same for one operation on several paths, as the union of them all is.</summary>
    public static bool FitsTogether(params ReadOnlySpan<Path> paths) => FitsTogether(out _, paths);

    /// <summary>
    /// The same, with what a budget is charged for it: the work estimated where the operation fits and will be run, else only what
    /// this look at the paths took itself, their segments and the pairs of boxes it compared.
    /// </summary>
    public static bool FitsTogether(out long work, params ReadOnlySpan<Path> paths)
    {
        work = 0;
        int most = 1;
        foreach (Path path in paths)
        {
            most += path.Verbs.Length;
            foreach (PathVerb verb in path.Verbs)
            {
                most += verb == PathVerb.Move ? 1 : 0; // the line that closes a contour left open
            }
        }

        Box[] boxes = ArrayPool<Box>.Shared.Rent(most);
        float[] lefts = ArrayPool<float>.Shared.Rent(most);
        try
        {
            int n = 0, contours = 0;
            Vector2 start = default, last = default;
            foreach (Path path in paths)
            {
                ReadOnlySpan<Vector2> points = path.Points;
                int p = 0;
                foreach (PathVerb verb in path.Verbs)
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
            }

            CloseContour(boxes, ref n, last, start);

            // The solver also casts a ray for each separate piece, so many contours cost about their square.
            long limit = Budget + (BudgetPerSegment * n), estimate = (long)contours * contours / 16, looked = 0;
            work = n;
            if (estimate > limit)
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
                        estimate += Cost(in a, in b);
                        if (estimate > limit)
                        {
                            work = n + looked + (j - i);
                            return false;
                        }
                    }
                }

                looked += j - i;
                estimate += (j - i) >> 4; // the pairs looked at
                if (estimate > limit)
                {
                    work = n + looked;
                    return false;
                }
            }

            work = estimate;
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
}
