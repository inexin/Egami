using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Drawing.Geometry;

/// <summary>
/// Strokes with a <see cref="WidthProfile"/>: the outline of the discs centred on the path, their radius the profile's. The
/// flattened contour is cut again where the width curve bends. Between two samples a distance L apart whose radii differ by Δr, the
/// discs are covered by the two tangent lines of the end circles: with k = Δr / L, t the direction and n the normal, they touch at
/// p + r (−k t ± √(1 − k²) n). A sample whose disc lies inside a neighbour's gets no side point. Each side runs forward through
/// its samples (the other side backwards); where two segments' tangent points leave a gap on the outer side the sample's circle
/// fills it (or the pen's join, at a corner of the path), and where they overlap the outline goes through the centre, whose small
/// loop winds the same way as the stroke.
/// </summary>
internal static partial class Stroker
{
    /// <summary>More samples than this between two stops on one straight piece add nothing anyone can see.</summary>
    private const int MaxCuts = 1024;

    /// <summary>How many points back an inner corner looks for the crossing that ends its loop.</summary>
    private const int MaxTrim = 32;

    /// <summary>A side piece this steep is the edge of the bigger disc at its end: a width step, or as good as one.</summary>
    private const float StepSlope = 0.999f;

    private static void VariableContour(List<Vector2> points, List<bool> smooth, bool closed, Stroke stroke, float half, float tolerance, VariableBuffers buffers, PathBuilder builder)
    {
        if (points.Count == 0)
        {
            return;
        }

        WidthProfile profile = stroke.Widths!;
        float scale = half * profile.MaxWidth, width = stroke.Width;
        if (closed && points.Count > 2 && Vector2.DistanceSquared(points[^1], points[0]) <= (Epsilon * scale) * (Epsilon * scale))
        {
            points.RemoveAt(points.Count - 1);
            smooth.RemoveAt(smooth.Count - 1);
        }

        bool ring = closed;
        if (closed && points.Count > 1)
        {
            // Round to the start again. A closed contour of two points goes out and back: an open line with joins where caps
            // would be.
            points.Add(points[0]);
            smooth.Add(smooth[0]);
            closed = points.Count > 3;
        }

        WidthCurve curve = buffers.Fixed ?? Lay(points, ring, profile, buffers);
        if (buffers.LayOnly)
        {
            return;
        }

        if (points.Count == 1)
        {
            (float left, float right) = curve.WidthsAt(0);
            UnevenDot(points[0], stroke.Cap, width * left, width * right, tolerance, builder);
            return;
        }

        List<WidthSample> kept = buffers.Kept, keptLeft = kept;
        Sample(points, smooth, curve, true, width, scale, tolerance, buffers.Samples);
        Cover(buffers.Samples, Epsilon * scale, kept);
        if (!curve.Even)
        {
            Sample(points, smooth, curve, false, width, scale, tolerance, buffers.Samples);
            keptLeft = buffers.KeptLeft;
            Cover(buffers.Samples, Epsilon * scale, keptLeft);
        }

        if (kept.Count < 2 || keptLeft.Count < 2)
        {
            // One disc covers the whole stroke. A contour with length has that disc for its outline, whatever the caps.
            UnevenDot(kept[0].Point, points.Count > 1 ? LineCap.Round : stroke.Cap, keptLeft[0].Radius, kept[0].Radius, tolerance, builder);
            return;
        }

        List<Vector2> forward = buffers.Forward, back = buffers.Back;
        List<WidthSample> reversed = buffers.Reversed;
        reversed.Clear();
        for (int i = keptLeft.Count - 1; i >= 0; i--)
        {
            reversed.Add(keptLeft[i]);
        }

        if (closed && kept.Count > 2 && keptLeft.Count > 2)
        {
            Ring(kept, stroke, tolerance, forward);
            Append(builder, forward);
            builder.Close();
            Ring(reversed, stroke, tolerance, back);
            Append(builder, back);
            builder.Close();
            return;
        }

        Segment first = Segment.Between(kept[0], kept[1]), last = Segment.Between(kept[^2], kept[^1]);
        Segment firstLeft = Segment.Between(keptLeft[0], keptLeft[1]), lastLeft = Segment.Between(keptLeft[^2], keptLeft[^1]);
        Side(kept, stroke, tolerance, forward);
        Side(reversed, stroke, tolerance, back);
        if (stroke.Cap == LineCap.Round && curve.Even)
        {
            RoundCap(forward, kept[^1], last, tolerance);
            RoundCap(back, kept[0], first.Reversed(), tolerance);
        }
        else
        {
            // Both ends are cut across at the end point: each side stops on that line.
            FlatEnd(forward, kept[^1], last.Direction, last.Normal, last.Slope, tolerance);
            FlatStart(back, keptLeft[^1], lastLeft.Direction, -lastLeft.Normal, lastLeft.Slope, tolerance);
            FlatEnd(back, keptLeft[0], -firstLeft.Direction, -firstLeft.Normal, -firstLeft.Slope, tolerance);
            FlatStart(forward, kept[0], -first.Direction, first.Normal, -first.Slope, tolerance);
            if (!curve.Even)
            {
                UnevenCap(forward, stroke.Cap, kept[^1].Point, last.Direction, last.Normal, kept[^1].Radius, keptLeft[^1].Radius, tolerance);
                UnevenCap(back, stroke.Cap, kept[0].Point, -first.Direction, -first.Normal, keptLeft[0].Radius, kept[0].Radius, tolerance);
            }
            else if (stroke.Cap == LineCap.Square)
            {
                SquareCap(forward, kept[^1], last.Direction, last.Normal);
                SquareCap(back, kept[0], -first.Direction, -first.Normal);
            }
        }

        Append(builder, forward);
        foreach (Vector2 point in back)
        {
            builder.LineTo(point);
        }

        builder.Close();
    }

    /// <summary>Lays the profile on a contour, its points' distances measured along the flattened pieces.</summary>
    private static WidthCurve Lay(List<Vector2> points, bool closed, WidthProfile profile, VariableBuffers buffers)
    {
        List<double> distances = buffers.Distances;
        distances.Clear();
        double total = 0;
        distances.Add(0);
        for (int i = 1; i < points.Count; i++)
        {
            total += Vector2.Distance(points[i - 1], points[i]);
            distances.Add(total);
        }

        List<double> anchors = buffers.AnchorDistances;
        anchors.Clear();
        foreach (int anchor in buffers.Anchors)
        {
            anchors.Add(distances[Math.Min(anchor, distances.Count - 1)]);
        }

        buffers.Curve.Lay(profile, total, CollectionsMarshal.AsSpan(anchors), buffers.PointBase, closed);
        buffers.Laid = true;
        return buffers.Curve;
    }

    /// <summary>The end of an uneven stroke: a half disc or a square spanning both sides.</summary>
    private static void UnevenCap(List<Vector2> side, LineCap cap, Vector2 point, Vector2 direction, Vector2 normal, float near, float far, float tolerance)
    {
        float radius = (near + far) / 2;
        if (cap == LineCap.Round)
        {
            ArcSweep(side, point + ((near - far) / 2 * normal), normal, -MathF.PI, radius, tolerance);
        }
        else if (cap == LineCap.Square)
        {
            side.Add(point + (near * normal) + (radius * direction));
            side.Add(point - (far * normal) + (radius * direction));
        }
    }

    /// <summary>A contour of no length: the cap's dot, across both sides, facing along x as SVG says.</summary>
    private static void UnevenDot(Vector2 point, LineCap cap, float left, float right, float tolerance, PathBuilder builder)
    {
        float radius = (left + right) / 2;
        if (radius > 0)
        {
            Dot(point + new Vector2(0, (right - left) / 2), cap, radius, MathF.Max(tolerance, radius * 1e-5f), builder);
        }
    }

    private static void Append(PathBuilder builder, List<Vector2> points)
    {
        builder.MoveTo(points[0]);
        for (int i = 1; i < points.Count; i++)
        {
            builder.LineTo(points[i]);
        }
    }

    /// <summary>One side's radii at the contour's points, cut at the profile's stops and wherever its curve bends more than the tolerance allows.</summary>
    private static void Sample(List<Vector2> points, List<bool> smooth, WidthCurve curve, bool right, float width, float scale, float tolerance, List<WidthSample> samples)
    {
        samples.Clear();
        double total = 0;
        for (int i = 1; i < points.Count; i++)
        {
            total += Vector2.Distance(points[i - 1], points[i]);
        }

        int stop = curve.StartStop();
        (float A, float B, float C, float D) piece = curve.Piece(right, stop);
        double position = 0, run = 0;
        float epsilon = Epsilon * scale;
        samples.Add(new(points[0], width * WidthCurve.Value(piece, curve.Parameter(stop, 0)), smooth[0]));
        for (int i = 1; i < points.Count; i++)
        {
            double length = Vector2.Distance(points[i - 1], points[i]);
            run += length;
            (Vector2 A, Vector2 B, double From, double Span) line = (points[i - 1], points[i], (run - length) / total, length / total);
            double end = run / total;

            // Stops on this piece of the contour: cut at each. Two at one position give two samples at one point, a step.
            while (stop + 1 < curve.Count && curve.At(stop + 1) <= end)
            {
                double at = curve.At(stop + 1);
                Cut(samples, piece, curve, stop, position, at, line, width, tolerance);
                AddSample(samples, new(At(line, at), width * WidthCurve.Value(piece, curve.Parameter(stop, at)), true), epsilon);
                position = at;
                piece = curve.Piece(right, ++stop);
            }

            Cut(samples, piece, curve, stop, position, end, line, width, tolerance);
            AddSample(samples, new(points[i], width * WidthCurve.Value(piece, curve.Parameter(stop, end)), smooth[i]), epsilon);
            position = end;
        }
    }

    /// <summary>
    /// Adds a sample. Those at one point (a stop on a vertex, a step) are smooth only when all are: a corner of the path stays one,
    /// whichever of them is kept.
    /// </summary>
    private static void AddSample(List<WidthSample> samples, WidthSample sample, float epsilon)
    {
        for (int i = samples.Count - 1; i >= 0 && Vector2.DistanceSquared(samples[i].Point, sample.Point) <= epsilon * epsilon; i--)
        {
            bool smooth = samples[i].Smooth && sample.Smooth;
            samples[i] = samples[i] with { Smooth = smooth };
            sample = sample with { Smooth = smooth };
        }

        samples.Add(sample);
    }

    private static Vector2 At((Vector2 A, Vector2 B, double From, double Span) line, double position)
        => Vector2.Lerp(line.A, line.B, (float)Math.Clamp((position - line.From) / line.Span, 0, 1));

    /// <summary>Adds the samples strictly between two positions that keep the radius within the tolerance of the width curve.</summary>
    private static void Cut(List<WidthSample> samples, (float A, float B, float C, float D) piece, WidthCurve curve, int stop, double from, double to, (Vector2 A, Vector2 B, double From, double Span) line, float width, float tolerance)
    {
        if ((piece.C == 0 && piece.D == 0) || !(to > from) || !(line.Span > 0))
        {
            return;
        }

        // A chord misses a curve by at most its second derivative times the step squared, over 8.
        float t0 = curve.Parameter(stop, from), t1 = curve.Parameter(stop, to);
        float bend = width * MathF.Max(MathF.Abs((2 * piece.C) + (6 * piece.D * t0)), MathF.Abs((2 * piece.C) + (6 * piece.D * t1)));
        int n = (int)Math.Clamp(Math.Ceiling((t1 - t0) * Math.Sqrt(bend / (8 * tolerance))), 1, MaxCuts);
        for (int k = 1; k < n; k++)
        {
            double at = from + ((to - from) * k / n);
            samples.Add(new(At(line, at), width * WidthCurve.Value(piece, curve.Parameter(stop, at)), true));
        }
    }

    /// <summary>
    /// Leaves out the samples whose discs lie inside a neighbour's, and adds the sample where the path's disc leaves or enters that
    /// neighbour's, so every two samples left differ in radius by no more than their distance. The two ends stay.
    /// </summary>
    private static void Cover(List<WidthSample> samples, float epsilon, List<WidthSample> kept)
    {
        kept.Clear();
        kept.Add(samples[0]);
        bool pending = false;
        WidthSample inside = default;
        for (int i = 1; i < samples.Count; i++)
        {
            WidthSample next = samples[i], top = kept[^1];
            if (i < samples.Count - 1 && Contains(top, next, epsilon))
            {
                pending = true;
                inside = next;
                continue;
            }

            if (pending)
            {
                pending = false;
                if (!Contains(top, next, epsilon))
                {
                    Push(kept, Boundary(top, inside, next), epsilon);
                }
            }

            WidthSample popped = default;
            bool any = false;
            while (kept.Count > 1 && Contains(next, kept[^1], epsilon))
            {
                popped = kept[^1];
                kept.RemoveAt(kept.Count - 1);
                any = true;
            }

            if (any && !Contains(next, kept[^1], epsilon))
            {
                Push(kept, Boundary(next, popped, kept[^1]), epsilon);
            }

            Push(kept, next, epsilon);
        }
    }

    private static void Push(List<WidthSample> kept, WidthSample sample, float epsilon)
    {
        WidthSample top = kept[^1];
        if (Vector2.DistanceSquared(top.Point, sample.Point) > epsilon * epsilon)
        {
            kept.Add(sample);
        }
        else if (sample.Radius > top.Radius)
        {
            kept[^1] = sample;
        }
    }

    private static bool Contains(WidthSample outer, WidthSample inner, float epsilon)
        => Vector2.Distance(outer.Point, inner.Point) + inner.Radius < outer.Radius - epsilon;

    /// <summary>The sample on the way from one inside <paramref name="disc"/> to one outside it where its disc touches the big one's edge.</summary>
    private static WidthSample Boundary(WidthSample disc, WidthSample inside, WidthSample outside)
    {
        // Distance to the centre plus radius is convex along the way, so it crosses the big radius once.
        float low = 0, high = 1;
        for (int i = 0; i < 24; i++)
        {
            float mid = (low + high) / 2;
            float reach = Vector2.Distance(disc.Point, Vector2.Lerp(inside.Point, outside.Point, mid)) + inside.Radius + ((outside.Radius - inside.Radius) * mid);
            if (reach > disc.Radius)
            {
                high = mid;
            }
            else
            {
                low = mid;
            }
        }

        return new(Vector2.Lerp(inside.Point, outside.Point, high), inside.Radius + ((outside.Radius - inside.Radius) * high), true);
    }

    /// <summary>One side of an open contour, from the first sample's tangent point to the last's.</summary>
    private static void Side(List<WidthSample> samples, Stroke stroke, float tolerance, List<Vector2> side)
    {
        side.Clear();
        Segment before = Segment.Between(samples[0], samples[1]);
        side.Add(samples[0].Point + (samples[0].Radius * before.Tangent));
        for (int i = 1; i < samples.Count - 1; i++)
        {
            Segment after = Segment.Between(samples[i], samples[i + 1]);
            Corner(side, samples[i], before, after, samples[i + 1], stroke, tolerance);
            before = after;
        }

        side.Add(samples[^1].Point + (samples[^1].Radius * before.Tangent));
    }

    /// <summary>One side of a closed contour, whose last sample lies on the first; unequal radii there make a straight step.</summary>
    private static void Ring(List<WidthSample> samples, Stroke stroke, float tolerance, List<Vector2> side)
    {
        side.Clear();
        int n = samples.Count;
        Segment closing = Segment.Between(samples[n - 2], samples[n - 1]), before = Segment.Between(samples[0], samples[1]);
        WidthSample start = samples[0], end = samples[n - 1];
        bool step = MathF.Abs(start.Radius - end.Radius) > Epsilon * MathF.Max(start.Radius, end.Radius);
        if (step)
        {
            side.Add(start.Point + (start.Radius * before.Tangent));
        }
        else
        {
            Corner(side, start, closing, before, samples[1], stroke, tolerance);
        }

        for (int i = 1; i < n - 1; i++)
        {
            Segment after = Segment.Between(samples[i], samples[i + 1]);
            Corner(side, samples[i], before, after, samples[i + 1], stroke, tolerance);
            before = after;
        }

        if (step)
        {
            side.Add(end.Point + (end.Radius * before.Tangent));
        }
    }

    /// <summary>The end of the incoming side line, whatever joins it to the outgoing one, and that line's start.</summary>
    private static void Corner(List<Vector2> side, WidthSample at, Segment before, Segment after, WidthSample next, Stroke stroke, float tolerance)
    {
        Vector2 point = at.Point, d0 = before.Direction, d1 = after.Direction, u0 = before.Tangent, u1 = after.Tangent;
        float radius = at.Radius;
        float cross = (d0.X * d1.Y) - (d0.Y * d1.X), dot = Vector2.Dot(d0, d1);
        bool straight = MathF.Abs(cross) < 1e-6f;

        // How far the side's direction from the centre turns: the path's turn and the change of tilt. Negative opens a gap.
        float turn = straight ? (dot > 0 ? 0 : -MathF.PI) : MathF.Atan2(cross, dot);
        float sweep = turn + after.Angle - before.Angle;
        Vector2 a = point + (radius * u0), b = point + (radius * u1);
        if (MathF.Abs(sweep) < 1e-4f)
        {
            side.Add(b);
            return;
        }

        float cosine = Vector2.Dot(u0, u1);
        if (sweep > 0)
        {
            // The two side lines cross r tan(sweep / 2) before their tangent points; when both reach that far, that is the corner.
            if (sweep < 3 && radius * MathF.Tan(sweep / 2) <= 0.5f * MathF.Min(before.Reach, after.Reach))
            {
                side.Add(point + (radius / (1 + cosine) * (u0 + u1)));
                return;
            }

            // Further back, then: the outgoing side line may cross one of the last few pieces of this side, which ends the loop there.
            side.Add(a);
            if (sweep < 3 && Trim(side, point, radius, b, next.Point + (next.Radius * u1)))
            {
                return;
            }

            side.Add(point);
            side.Add(b);
            return;
        }

        side.Add(a);
        LineJoin join = at.Smooth || (straight && dot > 0) ? LineJoin.Round : stroke.Join;

        // At a width step the tilted side is the big disc's own edge, not a line to join: round that part, and give the pen's
        // join to the path's turn alone.
        float tiltOut = 0;
        bool stepIn = before.Slope > StepSlope, stepOut = after.Slope < -StepSlope;
        if (join != LineJoin.Round && (stepIn || stepOut))
        {
            if (!(turn < 0))
            {
                join = LineJoin.Round;
            }
            else
            {
                if (stepIn)
                {
                    ArcSweep(side, point, u0, -before.Angle, radius, tolerance);
                    u0 = before.Normal;
                }

                if (stepOut)
                {
                    tiltOut = after.Angle;
                    u1 = after.Normal;
                    b = point + (radius * u1);
                }

                sweep = turn + (stepOut ? 0 : after.Angle) - (stepIn ? 0 : before.Angle);
                cosine = Vector2.Dot(u0, u1);
            }
        }

        switch (join)
        {
            case LineJoin.Round:
                ArcSweep(side, point, u0, sweep, radius, tolerance);
                break;
            case LineJoin.Miter:
                {
                    float cosHalf = MathF.Sqrt(MathF.Max(0, (1 + cosine) / 2));
                    if (sweep > -MathF.PI && cosHalf > 1e-6f && 1 / cosHalf <= stroke.MiterLimit)
                    {
                        side.Add(point + (Vector2.Normalize(u0 + u1) * (radius / cosHalf)));
                    }

                    side.Add(b);
                    break;
                }

            default:
                side.Add(b);
                break;
        }

        if (tiltOut != 0)
        {
            ArcSweep(side, point, u1, tiltOut, radius, tolerance);
        }
    }

    /// <summary>
    /// Cuts the loop an inner corner makes where the outgoing side line, from <paramref name="from"/> to <paramref name="to"/>,
    /// crosses a piece of the side already drawn near the corner. The loop would be filled anyway; without it no edge lies inside
    /// the stroke, where exact-area coverage counts an overlap twice.
    /// </summary>
    private static bool Trim(List<Vector2> side, Vector2 corner, float radius, Vector2 from, Vector2 to)
    {
        Vector2 line = to - from;
        float reach = 4 * radius * radius;
        for (int j = side.Count - 2; j >= Math.Max(0, side.Count - MaxTrim); j--)
        {
            Vector2 a = side[j], piece = side[j + 1] - a;
            if (Vector2.DistanceSquared(a, corner) > reach)
            {
                break;
            }

            // Only a crossing that turns the way the corner does.
            float cross = (piece.X * line.Y) - (piece.Y * line.X);
            if (!(cross > 0))
            {
                continue;
            }

            Vector2 gap = from - a;
            float t = ((gap.X * line.Y) - (gap.Y * line.X)) / cross, u = ((gap.X * piece.Y) - (gap.Y * piece.X)) / cross;
            if (t >= 0 && t <= 1 && u >= 0 && u <= 1)
            {
                side.RemoveRange(j + 1, side.Count - j - 1);
                side.Add(a + (t * piece));
                return true;
            }
        }

        return false;
    }

    /// <summary>The points of an arc after its start, turning by <paramref name="sweep"/> radians from direction <paramref name="from"/>.</summary>
    private static void ArcSweep(List<Vector2> side, Vector2 center, Vector2 from, float sweep, float radius, float tolerance)
    {
        if (!(radius > 0))
        {
            return;
        }

        double step = radius > tolerance ? Math.Max(2 * Math.Acos(1 - ((double)tolerance / radius)), 1e-3) : Math.PI / 2;
        int n = Math.Max(1, (int)Math.Min(256, Math.Ceiling(Math.Abs(sweep) / step)));
        double a0 = Math.Atan2(from.Y, from.X);
        for (int i = 1; i <= n; i++)
        {
            (double s, double c) = Math.SinCos(a0 + ((double)sweep * i / n));
            side.Add(center + new Vector2((float)(radius * c), (float)(radius * s)));
        }
    }

    /// <summary>The round cap: the end circle from one tangent point, through the direction of travel, to the other.</summary>
    private static void RoundCap(List<Vector2> side, WidthSample end, Segment segment, float tolerance)
        => ArcSweep(side, end.Point, segment.Tangent, -(MathF.PI + (2 * segment.Angle)), end.Radius, tolerance);

    /// <summary>
    /// Ends a side on the line across the end point, for butt and square caps: a widening stroke goes round its end circle up to
    /// the normal, a narrowing one is cut where it crosses the line.
    /// </summary>
    private static void FlatEnd(List<Vector2> side, WidthSample end, Vector2 direction, Vector2 normal, float slope, float tolerance)
    {
        if (slope >= 0)
        {
            ArcSweep(side, end.Point, (-slope * direction) + (MathF.Sqrt(1 - (slope * slope)) * normal), -MathF.Asin(slope), end.Radius, tolerance);
            return;
        }

        Vector2 beyond = side[^1];
        while (side.Count > 1 && Vector2.Dot(side[^1] - end.Point, direction) > 0)
        {
            beyond = side[^1];
            side.RemoveAt(side.Count - 1);
        }

        side.Add(Crossing(side[^1], beyond, end, direction, normal));
    }

    /// <summary>The same for the start of the side that leaves the end point's cap.</summary>
    private static void FlatStart(List<Vector2> side, WidthSample end, Vector2 direction, Vector2 normal, float slope, float tolerance)
    {
        if (slope >= 0)
        {
            if (end.Radius > 0 && slope > 0)
            {
                // From the normal round to the tangent point the side starts at.
                List<Vector2> arc = [end.Point + (end.Radius * normal)];
                ArcSweep(arc, end.Point, normal, -MathF.Asin(slope), end.Radius, tolerance);
                side.InsertRange(0, arc);
            }

            return;
        }

        int drop = 0;
        while (drop < side.Count - 1 && Vector2.Dot(side[drop] - end.Point, direction) > 0)
        {
            drop++;
        }

        Vector2 first = Crossing(side[drop], side[Math.Max(drop - 1, 0)], end, direction, normal);
        side.RemoveRange(0, drop);
        side.Insert(0, first);
    }

    private static Vector2 Crossing(Vector2 behind, Vector2 beyond, WidthSample end, Vector2 direction, Vector2 normal)
    {
        float from = Vector2.Dot(behind - end.Point, direction), to = Vector2.Dot(beyond - end.Point, direction);
        return from < 0 && to > 0 ? Vector2.Lerp(behind, beyond, from / (from - to)) : end.Point + (end.Radius * normal);
    }

    private static void SquareCap(List<Vector2> side, WidthSample end, Vector2 direction, Vector2 normal)
    {
        side.Add(end.Point + (end.Radius * (normal + direction)));
        side.Add(end.Point + (end.Radius * (direction - normal)));
    }

    /// <summary>A point of the contour with the stroke's radius there; <paramref name="Smooth"/> where no join of the pen's belongs.</summary>
    private readonly record struct WidthSample(Vector2 Point, float Radius, bool Smooth);

    /// <summary>The straight piece between two samples, travelled from the first.</summary>
    /// <param name="Direction">The unit direction.</param>
    /// <param name="Slope">The radius's change over the distance, within −1 and 1.</param>
    /// <param name="Reach">The length of the side line between the two tangent points.</param>
    private readonly record struct Segment(Vector2 Direction, float Slope, float Reach)
    {
        public Vector2 Normal => Stroker.Normal(Direction);

        /// <summary>Gets the direction from a centre to the point where the side line touches its circle.</summary>
        public Vector2 Tangent => (-Slope * Direction) + (MathF.Sqrt(1 - (Slope * Slope)) * Normal);

        /// <summary>Gets how far <see cref="Tangent"/> is turned from the normal, backwards where the stroke widens.</summary>
        public float Angle => MathF.Asin(Slope);

        public static Segment Between(WidthSample a, WidthSample b)
        {
            float length = Vector2.Distance(a.Point, b.Point);
            float slope = Math.Clamp((b.Radius - a.Radius) / length, -1, 1);
            return new(Vector2.Normalize(b.Point - a.Point), slope, length * MathF.Sqrt(1 - (slope * slope)));
        }

        public Segment Reversed() => new(-Direction, -Slope, Reach);
    }

    private sealed class VariableBuffers
    {
        public List<WidthSample> Samples { get; } = [];

        public List<WidthSample> Kept { get; } = [];

        public List<WidthSample> KeptLeft { get; } = [];

        public List<WidthSample> Reversed { get; } = [];

        public List<Vector2> Forward { get; } = [];

        public List<Vector2> Back { get; } = [];

        public List<double> Distances { get; } = [];

        /// <summary>Gets the current contour's points that start or end a segment, as indices into its flattened points.</summary>
        public List<int> Anchors { get; } = [];

        public List<double> AnchorDistances { get; } = [];

        /// <summary>Gets or sets how many such points the contours before this one have.</summary>
        public int PointBase { get; set; }

        /// <summary>Gets or sets the curve the next contour is laid on.</summary>
        public WidthCurve Curve { get; set; } = new();

        /// <summary>Gets or sets the whole contour's curve while its dashes are outlined.</summary>
        public WidthCurve Whole { get; set; } = new();

        /// <summary>Gets or sets a dash's curve, used in place of laying the profile.</summary>
        public WidthCurve? Fixed { get; set; }

        /// <summary>Gets or sets whether contours are only measured: the profile is laid, nothing is outlined.</summary>
        public bool LayOnly { get; set; }

        public bool Laid { get; set; }

        /// <summary>Starts a contour, counting the points of the one <paramref name="after"/> which it comes.</summary>
        public void Begin(bool after)
        {
            if (after)
            {
                End();
            }

            Anchors.Clear();
            Anchors.Add(0);
        }

        /// <summary>Counts the last contour's points.</summary>
        public void End() => PointBase += Anchors.Count;
    }
}
