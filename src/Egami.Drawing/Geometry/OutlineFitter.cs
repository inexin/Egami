using System.Numerics;

using Egami.Drawing.Tracing;

namespace Egami.Drawing.Geometry;

/// <summary>
/// The outline of a variable-width stroke as curves, for backends that write vectors: the flattened outline is cut at its
/// corners and long straight pieces, which stay lines, and each run between them is fitted with cubics by the tracing fitter
/// (Schneider's algorithm), with tangents that carry straight on from one piece to the next.
/// </summary>
internal static class OutlineFitter
{
    // The flattening and fitting tolerances in device units: together they keep an edge within two levels of 255 of its place.
    private const float Flatten = 0.0025f;
    private const double Fit = 0.006;

    /// <summary>A turn between two pieces of the outline above this is a corner, not a curve's flattening.</summary>
    private const double Corner = 0.35;

    // A turn above the first that is this many times its neighbours' is a corner too (a small step in the width).
    private const double Kink = 0.06;

    private const double Alone = 3;

    // In fitting tolerances: the most a flattened curve turns at a point, times the shorter piece there.
    private const double Bend = 6;

    /// <summary>A piece this many times longer than a neighbour is straight in itself, when it is also long for the tolerance.</summary>
    private const double Long = 3;

    // In fitting tolerances: a straight piece is at least this long, and a neighbour shorter than the second is only the step
    // from one flattened piece to the next, which says nothing about the run.
    private const double ShortLine = 100;

    private const double Step = 60;

    /// <summary>The outline of a profiled stroke around <paramref name="path"/>, to be drawn <paramref name="scale"/> times its size.</summary>
    internal static Path Outline(Path path, Stroke stroke, float scale)
    {
        scale = float.IsFinite(scale) && scale > 1e-6f ? scale : 1e-6f;
        return FitPolygons(Stroker.Outline(path, stroke, Flatten / scale), Fit / scale);
    }

    /// <summary>Fits curves to closed polygons, within <paramref name="tolerance"/>.</summary>
    internal static Path FitPolygons(Path polygons, double tolerance)
    {
        PathBuilder builder = new();
        List<Vec> points = [];
        int p = 0;
        foreach (PathVerb verb in polygons.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    Contour(points, tolerance, builder);
                    points.Clear();
                    goto case PathVerb.Line;
                case PathVerb.Line:
                    {
                        Vector2 next = polygons.Points[p++];
                        Vec point = new(next.X, next.Y);

                        Add(points, point, tolerance);
                        break;
                    }

                default:
                    break;
            }
        }

        Contour(points, tolerance, builder);
        return builder.ToPathUnchecked();
    }

    /// <summary>
    /// Adds a point, leaving out what a curve cannot be read from: points on top of one another, and the little steps along the
    /// edge from one flattened piece to the next, whose middle point lies on the line past it.
    /// </summary>
    private static void Add(List<Vec> points, Vec point, double tolerance)
    {
        if (points.Count > 0 && (point - points[^1]).Length <= tolerance / 2)
        {
            return;
        }

        if (points.Count > 1 && (points[^1] - points[^2]).Length <= Step * tolerance)
        {
            Vec across = point - points[^2], step = points[^1] - points[^2];
            double along = Vec.Dot(step, across), length = Vec.Dot(across, across);
            if (along > 0 && along < length && Math.Abs(Vec.Cross(step, across)) <= tolerance / 4 * Math.Sqrt(length))
            {
                points.RemoveAt(points.Count - 1);
            }
        }

        points.Add(point);
    }

    private static void Contour(List<Vec> points, double tolerance, PathBuilder builder)
    {
        while (points.Count > 1 && (points[^1] - points[0]).Length <= tolerance / 2)
        {
            points.RemoveAt(points.Count - 1);
        }

        int n = points.Count;
        if (n < 3)
        {
            return;
        }

        // Piece i runs from point i to point i + 1; a break at a point ends one fitted run and starts the next.
        Vec[] direction = new Vec[n];
        double[] length = new double[n];
        for (int i = 0; i < n; i++)
        {
            Vec step = points[(i + 1) % n] - points[i];
            length[i] = step.Length;
            direction[i] = step.Normalize();
        }

        bool[] line = new bool[n], corner = new bool[n];
        double[] turn = new double[n];
        for (int i = 0; i < n; i++)
        {
            turn[i] = Turn(direction[(i + n - 1) % n], direction[i]);
        }

        for (int i = 0; i < n; i++)
        {
            // A sharp turn, or a lesser one that stands alone: a curve's flattening turns about as much at each of its points.
            double before = turn[(i + n - 1) % n], after = turn[(i + 1) % n];
            // Or a turn between pieces too long to be a curve's flattening: a curve through it would leave their lines.
            corner[i] = turn[i] > Corner || (turn[i] > Kink && turn[i] > Alone * Math.Max(before > Corner ? 0 : before, after > Corner ? 0 : after))
                || turn[i] * Math.Min(length[(i + n - 1) % n], length[i]) > Bend * tolerance;
        }

        for (int i = 0; i < n; i++)
        {
            // What lies past a corner says nothing about the curve on this side of it.
            double beside = Math.Max(Neighbour(length, corner, i, -1), Neighbour(length, corner, i, 1));
            line[i] = length[i] > ShortLine * tolerance && length[i] > Long * beside;
        }

        List<int> breaks = [];
        for (int i = 0; i < n; i++)
        {
            if (corner[i] || line[i] || line[(i + n - 1) % n])
            {
                breaks.Add(i);
            }
        }

        // A smooth loop with no break is fitted as two halves.
        if (breaks.Count == 0)
        {
            breaks.Add(0);
            breaks.Add(n / 2);
        }
        else if (breaks.Count == 1)
        {
            breaks.Add((breaks[0] + (n / 2)) % n);
            breaks.Sort();
        }

        // A stroke's caps and sides are long smooth runs: worth many tries before a split.
        CurveSettings settings = new(tolerance, Math.PI, true, false, Retries: 1000, Rounds: 24);
        List<CurveSegment> segments = [];
        builder.MoveTo(Point(points[breaks[0]]));
        for (int k = 0; k < breaks.Count; k++)
        {
            int from = breaks[k], to = breaks[(k + 1) % breaks.Count];
            int count = ((to - from + n - 1) % n) + 1;
            if (count == 1)
            {
                builder.LineTo(Point(points[to]));
                continue;
            }

            // The middle of each piece joins the run, so that the curve cannot bulge between points far apart.
            Vec[] run = new Vec[(2 * count) + 1];
            for (int i = 0; i <= count; i++)
            {
                run[2 * i] = points[(from + i) % n];
            }

            for (int i = 1; i < run.Length; i += 2)
            {
                run[i] = (run[i - 1] + run[i + 1]) * 0.5;
            }

            int first = from, last = (to + n - 1) % n;
            Vec leaving = !corner[from] ? Meeting(direction, line, first, (first + n - 1) % n, (first + 1) % n)
                : corner[(first + 1) % n] ? direction[first] : Carried(direction[first], direction[(first + 1) % n]);
            Vec arriving = !corner[to] ? Meeting(direction, line, last, to, (last + n - 1) % n)
                : corner[last] ? direction[last] : -Carried(-direction[last], -direction[(last + n - 1) % n]);
            segments.Clear();
            CubicFitter.Schneider(run, leaving, -arriving, settings, segments);

            // Where curves would take more points than the lines they stand for, the lines stay.
            if (segments.Sum(s => s.IsCubic ? 3 : 1) >= count)
            {
                for (int i = 2; i < run.Length; i += 2)
                {
                    builder.LineTo(Point(run[i]));
                }

                continue;
            }

            foreach (CurveSegment segment in segments)
            {
                if (segment.IsCubic)
                {
                    builder.CubicTo(Point(segment.C1), Point(segment.C2), Point(segment.End));
                }
                else
                {
                    builder.LineTo(Point(segment.End));
                }
            }
        }

        builder.Close();
    }

    /// <summary>
    /// The longer of the next two pieces one way round, up to a corner: flattened pieces can alternate with little steps, so one
    /// neighbour alone says too little.
    /// </summary>
    private static double Neighbour(double[] length, bool[] corner, int piece, int way)
    {
        int n = length.Length;
        double longest = 0;
        for (int k = 1; k <= 2; k++)
        {
            int i = (piece + (way * k) + n) % n;
            if (corner[way > 0 ? i : (i + 1) % n])
            {
                break;
            }

            longest = Math.Max(longest, length[i]);
        }

        return longest;
    }

    /// <summary>
    /// The tangent at a smooth break, along travel, for the run whose end piece is <paramref name="own"/>: a straight neighbour's
    /// own direction, else the mean of the two pieces that meet there.
    /// </summary>
    private static Vec Meeting(Vec[] direction, bool[] line, int own, int across, int inward)
        => line[across] ? direction[across] : line[own] ? direction[own] : (direction[own] + direction[across]).Normalize();

    /// <summary>The tangent at a corner: the end piece's direction carried on by half its turn to the next one inwards.</summary>
    private static Vec Carried(Vec end, Vec inward)
    {
        Vec carried = (end + ((end - inward) * 0.5)).Normalize();
        return carried == default ? end : carried;
    }

    private static double Turn(Vec a, Vec b) => Math.Atan2(Math.Abs(Vec.Cross(a, b)), Vec.Dot(a, b));

    private static Vector2 Point(Vec v) => new((float)v.X, (float)v.Y);
}
