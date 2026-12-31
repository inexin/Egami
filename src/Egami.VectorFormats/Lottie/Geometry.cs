using System.Numerics;

using Egami.Drawing;

namespace Egami.VectorFormats.Lottie;

/// <summary>
/// A run of cubic Béziers: the start point, then two control points and an end point for each segment. A closed one ends where
/// it starts.
/// </summary>
internal sealed class Contour(List<Vector2> points, bool closed)
{
    public List<Vector2> Points { get; } = points;

    public bool Closed { get; } = closed;

    public int Segments => (Points.Count - 1) / 3;

    /// <summary>
    /// Gets or sets what the outlines of one merged or offset area share, so that a later merge takes them, holes and all, as
    /// one path; <see langword="null"/> for an outline that is a path of its own.
    /// </summary>
    public object? Compound { get; set; }

    public static Contour? From(BezierShape shape)
    {
        int n = shape.Vertices.Length;
        if (n == 0)
        {
            return null;
        }

        Vector2[] v = shape.Vertices, i = shape.InTangents, o = shape.OutTangents;
        int segments = shape.Closed ? n : n - 1;
        List<Vector2> points = new(1 + (segments * 3)) { v[0] };
        for (int k = 0; k < segments; k++)
        {
            int next = (k + 1) % n;
            points.Add(v[k] + o[k]);
            points.Add(v[next] + i[next]);
            points.Add(v[next]);
        }

        return new Contour(points, shape.Closed);
    }

    /// <summary>The same outline run backwards; a closed one keeps its first point.</summary>
    public Contour Reverse()
    {
        List<Vector2> points = [.. Points];
        points.Reverse();
        return new Contour(points, Closed) { Compound = Compound };
    }

    public Contour Transform(Matrix3x2 matrix)
    {
        List<Vector2> points = new(Points.Count);
        foreach (Vector2 point in Points)
        {
            points.Add(Vector2.Transform(point, matrix));
        }

        return new Contour(points, Closed) { Compound = Compound };
    }

    /// <summary>The outline as vertices with their tangents; a closed one does not repeat its first vertex.</summary>
    public BezierShape ToShape()
    {
        int n = Closed ? Segments : Segments + 1;
        Vector2[] vertices = new Vector2[n], inTangents = new Vector2[n], outTangents = new Vector2[n];
        for (int k = 0; k < n; k++)
        {
            vertices[k] = Points[k * 3];
            if (k < Segments)
            {
                outTangents[k] = Points[(k * 3) + 1] - vertices[k];
            }

            if (k > 0)
            {
                inTangents[k] = Points[(k * 3) - 1] - vertices[k];
            }
        }

        if (Closed && n > 0)
        {
            inTangents[0] = Points[^2] - vertices[0];
        }

        return new BezierShape(vertices, inTangents, outTangents, Closed);
    }

    public void AddTo(PathBuilder builder)
    {
        // Groups, repeaters and modifiers can carry an outline past the largest number; a path takes none that has gone there.
        foreach (Vector2 point in Points)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
            {
                return;
            }
        }

        builder.MoveTo(Points[0]);
        for (int i = 1; i + 2 < Points.Count; i += 3)
        {
            builder.CubicTo(Points[i], Points[i + 1], Points[i + 2]);
        }

        if (Closed)
        {
            builder.Close();
        }
    }
}

/// <summary>The outlines of Lottie's shapes, each starting and running as the specification draws it.</summary>
internal static class ShapeGeometry
{
    /// <summary>The share of a quarter circle's radius its cubic's control points lie out.</summary>
    private const float Kappa = 0.55191502449351f;

    public const int MaxPoints = 10_000;

    public static BezierShape Ellipse(Vector2 center, Vector2 size)
    {
        float x = size.X / 2, y = size.Y / 2, cx = x * Kappa, cy = y * Kappa;
        return new BezierShape(
            [center + new Vector2(0, -y), center + new Vector2(x, 0), center + new Vector2(0, y), center + new Vector2(-x, 0)],
            [new(-cx, 0), new(0, -cy), new(cx, 0), new(0, cy)],
            [new(cx, 0), new(0, cy), new(-cx, 0), new(0, -cy)],
            true);
    }

    public static BezierShape Rectangle(Vector2 center, Vector2 size, float roundness)
    {
        float left = center.X - (size.X / 2), right = center.X + (size.X / 2), top = center.Y - (size.Y / 2), bottom = center.Y + (size.Y / 2);
        if (!(roundness > 0))
        {
            Vector2[] zero = new Vector2[4];
            return new BezierShape([new(right, top), new(right, bottom), new(left, bottom), new(left, top)], zero, zero, true);
        }

        float r = MathF.Max(0, MathF.Min(MathF.Min(size.X / 2, size.Y / 2), roundness));
        float t = r * Kappa;
        return new BezierShape(
            [new(right, top + r), new(right, bottom - r), new(right - r, bottom), new(left + r, bottom), new(left, bottom - r), new(left, top + r), new(left + r, top), new(right - r, top)],
            [new(0, -t), default, new(t, 0), default, new(0, t), default, new(-t, 0), default],
            [default, new(0, t), default, new(-t, 0), default, new(0, -t), default, new(t, 0)],
            true);
    }

    /// <summary>A star, or a polygon when <paramref name="star"/> is false: from the top, clockwise.</summary>
    public static BezierShape PolyStar(Vector2 center, int points, float rotation, float outer, float outerRoundness, float inner, float innerRoundness, bool star)
    {
        points = Math.Clamp(points, 0, MaxPoints);
        int count = star ? points * 2 : points;
        if (count == 0)
        {
            return BezierShape.Empty;
        }

        Vector2[] v = new Vector2[count], i = new Vector2[count], o = new Vector2[count];
        float step = MathF.PI * 2 / count;
        float start = (rotation * (MathF.PI / 180)) - (MathF.PI / 2);
        for (int k = 0; k < count; k++)
        {
            bool isInner = star && (k & 1) != 0;
            float radius = isInner ? inner : outer;
            float roundness = (isInner ? innerRoundness : outerRoundness) / 100;
            (float sin, float cos) = MathF.SinCos(start + (k * step));
            v[k] = center + (new Vector2(cos, sin) * radius);

            // The handles lie along the circle: a share of the quarter of the circumference each point has.
            float length = 2 * MathF.PI * radius / (4 * points) * roundness;
            o[k] = new Vector2(-sin, cos) * length;
            i[k] = -o[k];
        }

        return new BezierShape(v, i, o, true);
    }
}

/// <summary>Cuts outlines to a share of their length.</summary>
internal static class Trimmer
{
    private const int Samples = 32;

    /// <summary>
    /// The part of the outlines from <paramref name="start"/> to <paramref name="end"/> percent of their length, turned by
    /// <paramref name="offset"/> degrees (360 is the whole length). With <paramref name="sequential"/> the outlines count as one
    /// length in their order; else each is cut by itself.
    /// </summary>
    public static List<Contour> Trim(List<Contour> contours, float start, float end, float offset, bool sequential)
    {
        float a = Math.Clamp(MathF.Min(start, end) / 100, 0, 1);
        float b = Math.Clamp(MathF.Max(start, end) / 100, 0, 1);
        float span = b - a;
        if (span <= 1e-6f)
        {
            return [];
        }

        if (span >= 1 - 1e-6f)
        {
            return contours;
        }

        float from = a + (offset / 360);
        from -= MathF.Floor(from);
        List<Contour> result = [];
        if (!sequential)
        {
            foreach (Contour contour in contours)
            {
                float[] lengths = Measure(contour);
                float total = lengths[^1];
                int before = result.Count;
                Cut(contour, lengths, from * total, MathF.Min(from + span, 1) * total, result, continueFrom: null);
                if (from + span > 1)
                {
                    // On a closed outline the part past the end goes on from the start.
                    Cut(contour, lengths, 0, (from + span - 1) * total, result, contour.Closed && result.Count > before ? result[^1] : null);
                }
            }

            return result;
        }

        float[][] measured = [.. contours.Select(Measure)];
        float whole = measured.Sum(m => m[^1]);
        Range(from * whole, MathF.Min(from + span, 1) * whole, null);
        if (from + span > 1)
        {
            Range(0, (from + span - 1) * whole, contours.Count == 1 && contours[0].Closed && result.Count > 0 ? result[^1] : null);
        }

        return result;

        void Range(float x0, float x1, Contour? continueFrom)
        {
            float before = 0;
            for (int i = 0; i < contours.Count; i++)
            {
                float length = measured[i][^1];
                float low = MathF.Max(x0 - before, 0), high = MathF.Min(x1 - before, length);
                if (high > low)
                {
                    Cut(contours[i], measured[i], low, high, result, continueFrom);
                }

                before += length;
            }
        }
    }

    // The cumulative length at each sample of each segment.
    private static float[] Measure(Contour contour)
    {
        float[] lengths = new float[(contour.Segments * Samples) + 1];
        List<Vector2> p = contour.Points;
        for (int s = 0; s < contour.Segments; s++)
        {
            Vector2 previous = p[s * 3];
            for (int i = 1; i <= Samples; i++)
            {
                Vector2 point = Point(p, s * 3, i / (float)Samples);
                lengths[(s * Samples) + i] = lengths[(s * Samples) + i - 1] + Vector2.Distance(previous, point);
                previous = point;
            }
        }

        return lengths;
    }

    private static Vector2 Point(List<Vector2> p, int at, float t)
    {
        float u = 1 - t;
        return (p[at] * (u * u * u)) + (p[at + 1] * (3 * u * u * t)) + (p[at + 2] * (3 * u * t * t)) + (p[at + 3] * (t * t * t));
    }

    // Adds the piece of a contour between two lengths, as a new contour or at the end of continueFrom.
    private static void Cut(Contour contour, float[] lengths, float from, float to, List<Contour> result, Contour? continueFrom)
    {
        if (!(to - from > 1e-4f) || contour.Segments == 0)
        {
            return;
        }

        (int first, float t0) = Locate(lengths, from);
        (int last, float t1) = Locate(lengths, to);
        if (t0 >= 1 - 1e-6f && first < last)
        {
            first++;
            t0 = 0;
        }

        if (t1 <= 1e-6f && last > first)
        {
            last--;
            t1 = 1;
        }

        List<Vector2> points = continueFrom?.Points ?? [];
        Span<Vector2> piece = stackalloc Vector2[4];
        for (int s = first; s <= last; s++)
        {
            Piece(contour.Points, s * 3, s == first ? t0 : 0, s == last ? t1 : 1, piece);
            if (points.Count == 0)
            {
                points.Add(piece[0]);
            }

            points.Add(piece[1]);
            points.Add(piece[2]);
            points.Add(piece[3]);
        }

        if (continueFrom is null && points.Count > 0)
        {
            result.Add(new Contour(points, false) { Compound = contour.Compound });
        }
    }

    private static (int Segment, float T) Locate(float[] lengths, float at)
    {
        int found = Array.BinarySearch(lengths, at);
        if (found < 0)
        {
            found = ~found;
        }

        int high = Math.Clamp(found, 1, lengths.Length - 1);
        float span = lengths[high] - lengths[high - 1];
        float sample = high - 1 + (span > 0 ? Math.Clamp((at - lengths[high - 1]) / span, 0, 1) : 0);
        int segment = Math.Min((int)(sample / Samples), ((lengths.Length - 1) / Samples) - 1);
        return (segment, Math.Clamp((sample - (segment * Samples)) / Samples, 0, 1));
    }

    // The cubic between two parameters of a segment, by de Casteljau's splits.
    private static void Piece(List<Vector2> p, int at, float t0, float t1, Span<Vector2> result)
    {
        result[0] = Blossom(p, at, t0, t0, t0);
        result[1] = Blossom(p, at, t0, t0, t1);
        result[2] = Blossom(p, at, t0, t1, t1);
        result[3] = Blossom(p, at, t1, t1, t1);
    }

    private static Vector2 Blossom(List<Vector2> p, int at, float a, float b, float c)
    {
        Vector2 q0 = Vector2.Lerp(p[at], p[at + 1], a), q1 = Vector2.Lerp(p[at + 1], p[at + 2], a), q2 = Vector2.Lerp(p[at + 2], p[at + 3], a);
        Vector2 r0 = Vector2.Lerp(q0, q1, b), r1 = Vector2.Lerp(q1, q2, b);
        return Vector2.Lerp(r0, r1, c);
    }
}
