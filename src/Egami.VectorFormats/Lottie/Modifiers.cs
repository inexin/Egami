using System.Numerics;

using Egami.Drawing;

namespace Egami.VectorFormats.Lottie;

// The specification (1.0.1) stops short of these modifiers. Repeater and merge paths do what Skottie and After Effects do;
// zigzag, rounded corners and pucker and bloat follow lottie-web (MIT, see THIRD-PARTY-NOTICES.md).

/// <summary>The modifiers that reshape the outlines gathered for a style.</summary>
internal static class Modifiers
{
    /// <summary>How many copies one repeater makes at most.</summary>
    public const int MaxCopies = 1024;

    // How long a corner's handles are, of the way to the corner: near a quarter circle.
    private const float Kappa = 0.5519f;

    /// <summary>How many points the outlines of one style may hold.</summary>
    public const int MaxPoints = 1_000_000;

    /// <summary>How many points merging and offsetting take, whose work grows with the square of them.</summary>
    public const int MaxBooleanPoints = 20_000;

    public static bool Is(ShapeKind kind) => kind is ShapeKind.Trim or ShapeKind.Repeater or ShapeKind.MergePaths or ShapeKind.OffsetPaths or ShapeKind.ZigZag
        or ShapeKind.RoundCorners or ShapeKind.PuckerBloat;

    public static long Points(List<Contour> contours)
    {
        long points = 0;
        foreach (Contour contour in contours)
        {
            points += contour.Points.Count;
        }

        return points;
    }

    public static void Check(long points, int most = MaxPoints)
    {
        if (points > most)
        {
            throw new LimitExceededException("MaxOutlinePoints", most, points);
        }
    }

    public static int Copies(ShapeItem repeater, double frame)
        => (int)Math.Clamp(MathF.Round(repeater.Copies.Scalar(frame)), 0, MaxCopies);

    /// <summary>Where copy number <paramref name="copy"/> of a repeater stands.</summary>
    public static Matrix3x2 CopyMatrix(ShapeItem repeater, double frame, int copy)
    {
        float t = repeater.Offset.Scalar(frame) + copy;
        Transform transform = repeater.Transform;
        Vector2 anchor = transform.Anchor.Vector(frame);
        Vector2 position = transform.Position?.Vector(frame) ?? default;
        Vector2 scale = transform.Scale.Vector(frame) / 100;
        return Matrix3x2.CreateTranslation(-anchor)
            * Matrix3x2.CreateScale(MathF.Pow(scale.X, t), MathF.Pow(scale.Y, t))
            * Matrix3x2.CreateRotation(t * transform.Rotation.Scalar(frame) * (MathF.PI / 180))
            * Matrix3x2.CreateTranslation((position * t) + anchor);
    }

    public static float CopyOpacity(ShapeItem repeater, double frame, int copy, int copies)
    {
        float start = Math.Clamp(repeater.StartOpacity.Scalar(frame, 100) / 100, 0, 1);
        float end = Math.Clamp(repeater.EndOpacity.Scalar(frame, 100) / 100, 0, 1);

        // After Effects divides by the count, so the last copy stops one step short of the end opacity.
        return copies > 1 ? start + ((end - start) * copy / copies) : start;
    }

    public static List<Contour> Repeat(List<Contour> contours, ShapeItem repeater, double frame)
    {
        int copies = Copies(repeater, frame);
        Check(Points(contours) * copies);
        List<Contour> result = [];
        for (int k = 0; k < copies; k++)
        {
            Matrix3x2 matrix = CopyMatrix(repeater, frame, k);
            foreach (Contour contour in contours)
            {
                result.Add(contour.Transform(matrix));
            }
        }

        return result;
    }

    /// <summary>
    /// Joins the paths' areas: 1 one after another, 2 union, 3 the first less the rest, 4 intersection, 5 exclusion. Each path
    /// counts by itself, also those of one group, as in After Effects.
    /// </summary>
    public static List<Contour> Merge(List<Contour> contours, int mode)
    {
        if (mode is < 2 or > 5 || contours.Count == 0)
        {
            // Merged one after another the paths stay as drawn, and count as one path from here on.
            object compound = new();
            foreach (Contour contour in contours)
            {
                contour.Compound = compound;
            }

            return contours;
        }

        Check(Points(contours), MaxBooleanPoints);
        PathOp op = mode switch { 2 => PathOp.Union, 3 => PathOp.Difference, 4 => PathOp.Intersect, _ => PathOp.Xor };
        List<Path> shapes = [];
        foreach (IGrouping<object, Contour> area in Areas(contours))
        {
            Path path = ToPath(area);
            if (!path.Bounds.IsFinite)
            {
                return contours;
            }

            shapes.Add(path);
        }

        return FromPath(Path.Combine(shapes, op));
    }

    private static IEnumerable<IGrouping<object, Contour>> Areas(List<Contour> contours) => contours.GroupBy(c => c.Compound ?? c);

    /// <summary>Grows each path's area by <paramref name="amount"/>, or shrinks it.</summary>
    public static List<Contour> Offset(List<Contour> contours, float amount, LineJoin join, float miterLimit)
    {
        if (amount == 0 || !float.IsFinite(amount))
        {
            return contours;
        }

        Check(Points(contours), MaxBooleanPoints);
        List<Contour> result = [];
        foreach (IGrouping<object, Contour> area in Areas(contours))
        {
            Path path = ToPath(area);
            if (!path.Bounds.IsFinite)
            {
                continue;
            }

            // An open path has no inside to grow: it goes out along one side and back along the other, as a pen would draw it,
            // its ends rounded where the corners are.
            float limit = Math.Max(1, miterLimit);
            Path offset = area.Any(c => c.Closed)
                ? path.Inflate(amount, join, limit)
                : new Stroke(2 * MathF.Abs(amount)) { Join = join, MiterLimit = limit, Cap = join == LineJoin.Round ? LineCap.Round : LineCap.Butt }.ToPath(path, simplify: true);
            result.AddRange(FromPath(offset));
        }

        return result;
    }

    public static List<Contour> ZigZag(List<Contour> contours, float amplitude, int ridges, bool smooth)
    {
        if (amplitude == 0 || !float.IsFinite(amplitude))
        {
            return contours;
        }

        Check(Points(contours) * (ridges + 1));
        List<Contour> result = [];
        foreach (Contour contour in contours)
        {
            if (contour.Segments == 0)
            {
                result.Add(contour);
                continue;
            }

            result.Add(ZigZag(contour, amplitude, ridges, smooth));
        }

        return result;
    }

    // Each corner and each of the ridges between two corners is pushed out from the outline, one way and the other in turn.
    private static Contour ZigZag(Contour contour, float amplitude, int ridges, bool smooth)
    {
        List<Vector2> p = contour.Points;
        int segments = contour.Segments;
        int vertices = contour.Closed ? segments : segments + 1;
        List<Vector2> points = new((segments * (ridges + 1) * 3) + 1);
        Vector2 outHandle = default;

        void Add(Vector2 point, Vector2 normal, float direction, float inLength, float outLength)
        {
            Vector2 at = point + (normal * (direction * amplitude));
            Vector2 tangent = new(-normal.Y, normal.X);
            if (points.Count > 0)
            {
                points.Add(outHandle);
                points.Add(at - (tangent * inLength));
            }

            points.Add(at);
            outHandle = at + (tangent * outLength);
        }

        void Corner(int k, float direction)
        {
            int at = k % vertices;
            Vector2 point = p[at * 3];
            Vector2 previous = p[((at + vertices - 1) % vertices) * 3];
            Vector2 next = p[((at + 1) % vertices) * 3];
            float inLength = smooth ? Vector2.Distance(point, previous) / ((ridges + 1) * 2) : 0;
            float outLength = smooth ? Vector2.Distance(point, next) / ((ridges + 1) * 2) : 0;
            Add(point, Normal(next - previous), direction, inLength, outLength);
        }

        float direction = -1;
        Corner(0, direction);
        for (int s = 0; s < segments; s++)
        {
            Vector2 p0 = p[s * 3], p1 = p[(s * 3) + 1], p2 = p[(s * 3) + 2], p3 = p[(s * 3) + 3];
            float length = smooth ? Vector2.Distance(p0, p3) / ((ridges + 1) * 2) : 0;
            direction = -direction;
            for (int i = 0; i < ridges; i++)
            {
                float t = (i + 1f) / (ridges + 1), u = 1 - t;
                // A straight side is divided evenly: its handles lie on its ends, which would bunch the ridges toward them.
                bool straight = p1 == p0 && p2 == p3;
                Vector2 point = straight
                    ? Vector2.Lerp(p0, p3, t)
                    : (p0 * (u * u * u)) + (p1 * (3 * u * u * t)) + (p2 * (3 * u * t * t)) + (p3 * (t * t * t));
                Vector2 slope = straight ? p3 - p0 : ((p1 - p0) * (u * u)) + ((p2 - p1) * (2 * u * t)) + ((p3 - p2) * (t * t));
                Add(point, Normal(slope), direction, length, length);
                direction = -direction;
            }

            Corner(s + 1, direction);
        }

        if (contour.Closed && points[^1] != points[0])
        {
            // An odd number of turns round the outline leaves the last corner on the other side of the first: a straight side
            // joins them, so the closed outline ends where it starts.
            points.AddRange([points[^1], points[0], points[0]]);
        }

        return new Contour(points, contour.Closed) { Compound = contour.Compound };
    }

    /// <summary>Rounds the sharp corners, those without handles; a corner gives way at most to the middle of its sides.</summary>
    public static List<Contour> RoundCorners(List<Contour> contours, float radius)
    {
        if (!(radius > 0))
        {
            return contours;
        }

        Check(Points(contours) * 3);
        List<Contour> result = [];
        foreach (Contour contour in contours)
        {
            BezierShape shape = contour.ToShape();
            Vector2[] v = shape.Vertices;
            int n = v.Length;
            List<Vector2> vertices = new(n * 2), inTangents = new(n * 2), outTangents = new(n * 2);

            void Add(Vector2 vertex, Vector2 into, Vector2 from)
            {
                vertices.Add(vertex);
                inTangents.Add(into);
                outTangents.Add(from);
            }

            for (int k = 0; k < n; k++)
            {
                bool end = !shape.Closed && (k == 0 || k == n - 1);
                if (end || shape.InTangents[k] != default || shape.OutTangents[k] != default)
                {
                    Add(v[k], shape.InTangents[k], shape.OutTangents[k]);
                    continue;
                }

                // The corner gives two points, one on each side, with handles toward where it was.
                Vector2 before = Toward(v[k], v[(k + n - 1) % n], radius), after = Toward(v[k], v[(k + 1) % n], radius);
                Add(before, default, (v[k] - before) * Kappa);
                Add(after, (v[k] - after) * Kappa, default);
            }

            if (Contour.From(new BezierShape([.. vertices], [.. inTangents], [.. outTangents], shape.Closed)) is Contour rounded)
            {
                rounded.Compound = contour.Compound;
                result.Add(rounded);
            }
        }

        return result;
    }

    private static Vector2 Toward(Vector2 from, Vector2 to, float length)
    {
        float distance = Vector2.Distance(from, to);
        return distance > 0 ? Vector2.Lerp(from, to, MathF.Min(distance / 2, length) / distance) : from;
    }

    /// <summary>
    /// Draws the vertices toward their middle and pushes the handles away for a positive <paramref name="amount"/> (1 is all the
    /// way), the other way around for a negative one.
    /// </summary>
    public static List<Contour> PuckerBloat(List<Contour> contours, float amount)
    {
        if (amount == 0 || !float.IsFinite(amount))
        {
            return contours;
        }

        List<Contour> result = [];
        foreach (Contour contour in contours)
        {
            if (contour.Segments == 0)
            {
                result.Add(contour);
                continue;
            }

            // The middle of the outline's own box, as Skottie has it and After Effects draws.
            RectF box = ToPath([contour]).TightBounds;
            if (!box.IsFinite)
            {
                result.Add(contour);
                continue;
            }

            Vector2 center = new(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            List<Vector2> points = new(contour.Points.Count);
            for (int i = 0; i < contour.Points.Count; i++)
            {
                // Every third point is a vertex, the two between are handles.
                points.Add(Vector2.Lerp(contour.Points[i], center, i % 3 == 0 ? amount : -amount));
            }

            result.Add(new Contour(points, contour.Closed) { Compound = contour.Compound });
        }

        return result;
    }

    // The unit vector a quarter turn back from a direction; to the right of a flat one where it has none.
    private static Vector2 Normal(Vector2 direction)
    {
        float length = direction.Length();
        return length > 1e-6f ? new Vector2(direction.Y, -direction.X) / length : new Vector2(1, 0);
    }

    private static Path ToPath(IEnumerable<Contour> contours)
    {
        PathBuilder builder = new();
        foreach (Contour contour in contours)
        {
            contour.AddTo(builder);
        }

        return builder.ToPath();
    }

    // The outlines of a path as contours of one compound area.
    private static List<Contour> FromPath(Path path)
    {
        object compound = new();
        List<Contour> result = [];
        List<Vector2> points = [];
        ReadOnlySpan<Vector2> from = path.Points;
        int at = 0;

        void End(bool closed)
        {
            if (points.Count > 1)
            {
                // A closed contour's last piece is the line back to its start.
                if (closed && points[^1] != points[0])
                {
                    Vector2 start = points[0], last = points[^1];
                    points.Add(last);
                    points.Add(start);
                    points.Add(start);
                }

                result.Add(new Contour(points, closed) { Compound = compound });
            }

            points = [];
        }

        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    End(false);
                    points.Add(from[at++]);
                    break;
                case PathVerb.Line:
                    points.Add(points[^1]);
                    points.Add(from[at]);
                    points.Add(from[at++]);
                    break;
                case PathVerb.Quad:
                    {
                        Vector2 start = points[^1], control = from[at++], end = from[at++];
                        points.Add(start + ((control - start) * (2f / 3)));
                        points.Add(end + ((control - end) * (2f / 3)));
                        points.Add(end);
                        break;
                    }

                case PathVerb.Cubic:
                    points.Add(from[at++]);
                    points.Add(from[at++]);
                    points.Add(from[at++]);
                    break;
                default:
                    End(true);
                    break;
            }
        }

        End(false);
        return result;
    }
}
