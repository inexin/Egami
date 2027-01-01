using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Drawing;

namespace Egami.GdiPlus;

/// <summary>
/// A GDI+ pen's geometry, as [MS-EMFPLUS] 2.2.2.32 serializes it and System.Drawing's Pen exposes it: width and unit, caps,
/// join, dashes, alignment, compound lines and custom caps. The brush it paints with is the caller's.
/// </summary>
internal sealed class GdiPlusPen
{
    /// <summary>LineCapFlat.</summary>
    public const int CapFlat = 0;

    /// <summary>LineCapSquare.</summary>
    public const int CapSquare = 1;

    /// <summary>LineCapRound.</summary>
    public const int CapRound = 2;

    /// <summary>LineCapTriangle.</summary>
    public const int CapTriangle = 3;

    /// <summary>LineCapSquareAnchor.</summary>
    public const int CapSquareAnchor = 0x11;

    /// <summary>LineCapRoundAnchor.</summary>
    public const int CapRoundAnchor = 0x12;

    /// <summary>LineCapDiamondAnchor.</summary>
    public const int CapDiamondAnchor = 0x13;

    /// <summary>LineCapArrowAnchor.</summary>
    public const int CapArrowAnchor = 0x14;

    /// <summary>LineCapCustom: the custom cap draws the end.</summary>
    public const int CapCustom = 0xFF;

    /// <summary>LineJoinMiter.</summary>
    public const int JoinMiter = 0;

    /// <summary>LineJoinBevel.</summary>
    public const int JoinBevel = 1;

    /// <summary>LineJoinRound.</summary>
    public const int JoinRound = 2;

    /// <summary>LineJoinMiterClipped.</summary>
    public const int JoinMiterClipped = 3;

    /// <summary>DashStyleSolid.</summary>
    public const int DashSolid = 0;

    /// <summary>DashStyleCustom: <see cref="Dashes"/> holds the pattern.</summary>
    public const int DashCustom = 5;

    /// <summary>PenAlignmentCenter.</summary>
    public const int AlignCenter = 0;

    /// <summary>PenAlignmentInset.</summary>
    public const int AlignInset = 1;

    public float Width { get; init; } = 1;

    /// <summary>Gets the unit of <see cref="Width"/>, a GDI+ unit (0 world, 1 display, 2 pixel, 3 point, 4 inch, 5 document, 6 millimeter).</summary>
    public int Unit { get; init; }

    public Matrix3x2 Transform { get; init; } = Matrix3x2.Identity;

    public int StartCap { get; init; }

    public int EndCap { get; init; }

    public int Join { get; init; }

    public float MiterLimit { get; init; } = 10;

    /// <summary>Gets the dash style: 0 solid, 1 dash, 2 dot, 3 dash-dot, 4 dash-dot-dot, 5 custom.</summary>
    public int DashStyle { get; init; }

    /// <summary>Gets the dash cap: 0 flat, 2 round, 3 triangle (drawn flat).</summary>
    public int DashCap { get; init; }

    /// <summary>Gets the dash offset, in multiples of the width.</summary>
    public float DashOffset { get; init; }

    /// <summary>Gets a custom dash pattern, in multiples of the width.</summary>
    public float[]? Dashes { get; init; }

    public int Alignment { get; init; }

    /// <summary>Gets the compound line positions across the width, 0 to 1 in pairs.</summary>
    public float[]? Compound { get; init; }

    public GdiPlusCustomCap? CustomStartCap { get; init; }

    public GdiPlusCustomCap? CustomEndCap { get; init; }
}

/// <summary>A custom line cap ([MS-EMFPLUS] 2.2.2.11): an adjustable arrow, or a path to fill or stroke.</summary>
internal sealed class GdiPlusCustomCap
{
    /// <summary>Gets a value indicating whether the cap is an adjustable arrow.</summary>
    public bool Arrow { get; init; }

    public float Width { get; init; }

    public float Height { get; init; }

    public float MiddleInset { get; init; }

    public bool Filled { get; init; }

    /// <summary>Gets a path cap's outline, in units of the pen width, pointing up the y axis.</summary>
    public Path? Shape { get; init; }

    public float BaseInset { get; init; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Shape"/> is drawn at the line's end, its x axis across the line and its y axis
    /// along it, outward, in pen widths times <see cref="WidthScale"/>. Off for metafiles, which do not draw path caps.
    /// </summary>
    public bool DrawShape { get; init; }

    /// <summary>Gets how much the pen width scales the cap.</summary>
    public float WidthScale { get; init; } = 1;
}

/// <summary>What a pen draws along a path: the outline to fill, the clip an inset pen needs, and the caps at the open ends.</summary>
/// <param name="Outline">The stroke's outline, filled nonzero.</param>
/// <param name="Clip">The figure an inset pen is clipped to, or null.</param>
/// <param name="Caps">The anchor and custom caps, filled after the outline under the same clip.</param>
/// <param name="Whole">Whether a compound pen is drawn as one line, its strips being too costly to work out.</param>
internal readonly record struct GdiPlusPenOutline(Path Outline, Path? Clip, IReadOnlyList<Path> Caps, bool Whole = false);

/// <summary>
/// What one playback may still spend on path work of one kind, in the units of <see cref="GdiPlusPathCost"/> and, for compound
/// pens, the segments of their strips' outlines.
/// </summary>
internal sealed class GdiPlusWorkBudget
{
    public long Left { get; set; } = 1 << 25;

    public void Spend(long work) => Left -= work;
}

/// <summary>GDI+ pen semantics in world space: dash patterns scaled by the width, dash caps, compound lines, inset alignment and caps.</summary>
internal static class GdiPlusPens
{
    /// <summary>A width in world units that is at least one device pixel, as GDI+ never draws a pen thinner than a pixel.</summary>
    /// <param name="width">The pen's width in world units.</param>
    /// <param name="scale">Device pixels per world unit.</param>
    public static float DeviceWidth(float width, float scale) => width * scale < 1 && scale > 0 ? 1 / scale : width;

    /// <summary>
    /// How much finer than in its own units a path drawn under <paramref name="transform"/> must be flattened: the most the
    /// transform stretches a length, and at least 1, so that curves stay as close to a pixel as a fill draws them.
    /// </summary>
    public static float FlatteningScale(Matrix3x2 transform)
    {
        double a = transform.M11, b = transform.M12, c = transform.M21, d = transform.M22;
        double sum = (a * a) + (b * b) + (c * c) + (d * d), det = (a * d) - (b * c);
        double largest = Math.Sqrt((sum + Math.Sqrt(Math.Max(0, (sum * sum) - (4 * det * det)))) / 2);
        return double.IsFinite(largest) ? (float)Math.Clamp(largest, 1, MaxFlatteningScale) : 1;
    }

    // Past this a pixel is a millionth of a unit, finer than the coordinates of a drawing hold.
    private const double MaxFlatteningScale = 1e6;

    // Path operations' own tolerance, in device pixels.
    private const float OperationTolerance = 0.05f;

    /// <summary>The shortest dash and the thinnest strip, in device pixels.</summary>
    public const float MinLength = 1e-3f;

    /// <summary>The dash pattern in multiples of the width, an odd custom pattern repeated to an even length; null when solid.</summary>
    public static float[]? DashArray(GdiPlusPen pen)
    {
        float[]? dashes = pen.Dashes is { Length: > 0 } custom ? custom : pen.DashStyle switch
        {
            1 => [3, 1],
            2 => [1, 1],
            3 => [3, 1, 1, 1],
            4 => [3, 1, 1, 1, 1, 1],
            _ => null,
        };
        if (dashes is not null && dashes.Length % 2 != 0)
        {
            dashes = [.. dashes, .. dashes];
        }

        return dashes;
    }

    // The shape a line cap gives the end of a stroke; anchors of other shapes and custom caps draw their own on a flat end.
    private static int EndShape(int cap) => cap switch
    {
        GdiPlusPen.CapSquare or GdiPlusPen.CapSquareAnchor => GdiPlusPen.CapSquare,
        GdiPlusPen.CapRound or GdiPlusPen.CapRoundAnchor => GdiPlusPen.CapRound,
        GdiPlusPen.CapTriangle => GdiPlusPen.CapTriangle,
        _ => GdiPlusPen.CapFlat,
    };

    // Whether a solid pen's two ends need shapes a stroke, which has one cap for both, cannot give.
    private static bool SeparateEnds(GdiPlusPen pen) =>
        (EndShape(pen.StartCap) != EndShape(pen.EndCap) || EndShape(pen.StartCap) == GdiPlusPen.CapTriangle) && DashArray(pen) is null;

    /// <summary>The Egami stroke for a pen at a width in world units.</summary>
    public static Stroke ToStroke(GdiPlusPen pen, float width, float scale = 1)
    {
        float[]? dashes = DashArray(pen);
        LineCap cap = EndShape(dashes is not null ? pen.DashCap : pen.StartCap) switch
        {
            GdiPlusPen.CapSquare => LineCap.Square,
            GdiPlusPen.CapRound => LineCap.Round,
            _ => LineCap.Butt,
        };
        return new Stroke(width)
        {
            Cap = cap,
            Join = pen.Join switch { GdiPlusPen.JoinBevel => LineJoin.Bevel, GdiPlusPen.JoinRound => LineJoin.Round, _ => LineJoin.Miter },
            MiterLimit = Math.Max(1, pen.MiterLimit),
            Dash = dashes is null ? null : Dashes(dashes, pen.DashOffset * width, width, cap, MinLength / scale),
        };
    }

    // Apart from ToStroke, so that a solid pen allocates nothing for what the dashes' lengths are worked out from.
    private static DashPattern Dashes(float[] dashes, float offset, float width, LineCap cap, float least) =>
        new([.. dashes.Select((v, i) => DashLength(v * width, i, cap, width, least))], offset);

    /// <summary>GDI+ keeps a round or square dash cap inside the dash, so the dash shortens and the gap after it grows by the width.</summary>
    private static float DashLength(float length, int index, LineCap cap, float width, float least)
    {
        float extra = cap == LineCap.Butt ? 0 : width;
        return Math.Max(index % 2 == 0 ? length - extra : length + extra, least);
    }

    /// <summary>
    /// What a pen draws along a world-space path at a width in world units: compound lines as strips, an inset pen on a closed
    /// figure as twice the width clipped to the figure, else the plain stroke; and the anchor and custom caps at the open ends.
    /// Curves are cut for a drawing <paramref name="scale"/> times as large (<see cref="FlatteningScale"/>).
    /// </summary>
    public static GdiPlusPenOutline Outline(Path world, GdiPlusPen pen, float width, float scale = 1, GdiPlusWorkBudget? budget = null)
    {
        Stroke stroke = ToStroke(pen, width, scale);
        bool closed = world.Verbs.Contains(PathVerb.Close);
        Path outline;
        Path? clip = null;
        bool compounded = pen.Compound is { Length: >= 2 };
        if (compounded && budget is not { Left: <= 0 } && Affordable(pen.Compound!, world) && Compound(world, stroke, pen.Compound!, scale, budget) is Path strips)
        {
            outline = strips;
            compounded = false;
        }
        else if (pen.Alignment == GdiPlusPen.AlignInset && closed)
        {
            // Inset: the pen lies inside the figure, so twice the width clipped to the figure.
            clip = world;
            outline = (stroke with { Width = width * 2 }).ToPath(world, scale);
        }
        else if (SeparateEnds(pen))
        {
            // One path, so a cap and the flat end it lies against fill without a seam.
            PathBuilder builder = new PathBuilder().AddPath((stroke with { Cap = LineCap.Butt }).ToPath(world, scale));
            AddEnds(builder, world, pen, width);
            outline = builder.ToPath();
        }
        else
        {
            outline = stroke.ToPath(world, scale);
        }

        return new GdiPlusPenOutline(outline, clip, Caps(world, pen, width), compounded);
    }

    // The most strips of a compound pen, and the most strips times path points: each strip is a stroke of the whole path.
    private const int MaxStrips = 64, MaxStripPoints = 1 << 20;

    // The most segments the path caps of one outline may have together.
    private const int MaxCapSegments = 1 << 20;

    // The most segments the outlines of one stroke's strips may have together, once their curves are cut into lines.
    private const int MaxStripSegments = 1 << 19;

    private static bool Affordable(float[] compound, Path world) =>
        compound.Length / 2 <= MaxStrips && (long)(compound.Length / 2) * world.Points.Length <= MaxStripPoints;

    /// <summary>
    /// A compound pen: the strips between pairs of positions across the width, as outlines of concentric strokes. Null when an
    /// operation on them is past the path solver's budget (<see cref="GdiPlusPathCost"/>), as for a path that crosses itself
    /// over and over.
    /// </summary>
    private static Path? Compound(Path world, Stroke stroke, float[] positions, float scale, GdiPlusWorkBudget? budget)
    {
        // Counted as the outlines are made, and no more are made once they pass what one stroke may have.
        long segments = 0;
        Path Outlined(Stroke with)
        {
            Path outline = with.ToPath(world, scale);
            segments += outline.Verbs.Length;
            budget?.Spend(outline.Verbs.Length);
            return outline;
        }

        bool Affords(params ReadOnlySpan<Path> paths)
        {
            bool fits = GdiPlusPathCost.FitsTogether(out long work, paths);
            budget?.Spend(work);
            return fits;
        }

        float tolerance = OperationTolerance / scale, least = MinLength / scale;
        List<Path> strips = [];
        for (int i = 0; i + 1 < positions.Length; i += 2)
        {
            float a = (positions[i] - 0.5f) * stroke.Width, b = (positions[i + 1] - 0.5f) * stroke.Width;
            float outer = Math.Max(Math.Abs(a), Math.Abs(b)) * 2, inner = a < 0 && b > 0 ? 0 : Math.Min(Math.Abs(a), Math.Abs(b)) * 2;
            Path strip = Outlined(stroke with { Width = Math.Max(outer, least), Dash = null });
            if (segments > MaxStripSegments)
            {
                return null;
            }

            if (inner > least)
            {
                Path hole = Outlined(stroke with { Width = inner, Dash = null });
                if (segments > MaxStripSegments || !Affords(strip, hole))
                {
                    return null;
                }

                strip = strip.Difference(hole, tolerance);
            }

            strips.Add(strip);
        }

        Path lines = strips[0];
        if (strips.Count > 1)
        {
            if (!Affords(CollectionsMarshal.AsSpan(strips)))
            {
                return null;
            }

            lines = Path.Combine(strips, PathOp.Union, tolerance);
        }

        // Dashes cut all the strips where the pen's full width is cut.
        if (stroke.Dash is null)
        {
            return lines;
        }

        Path dashes = Outlined(stroke);
        return segments <= MaxStripSegments && Affords(lines, dashes) ? lines.Intersect(dashes, tolerance) : null;
    }

    // The square, round and triangle caps of each open figure's two ends, for a pen whose ends differ.
    private static void AddEnds(PathBuilder builder, Path world, GdiPlusPen pen, float width)
    {
        foreach ((Vector2 first, Vector2 next, Vector2 last, Vector2 previous) in OpenEnds(world))
        {
            AddEnd(builder, pen.StartCap, first, next, width);
            AddEnd(builder, pen.EndCap, last, previous, width);
        }

        static void AddEnd(PathBuilder builder, int cap, Vector2 end, Vector2 toward, float width)
        {
            // Anchors are drawn by Caps.
            int shape = EndShape(cap);
            if (shape == GdiPlusPen.CapFlat || cap > GdiPlusPen.CapTriangle)
            {
                return;
            }

            // Wound as the stroker winds an outline: from the normal's side, round the outside, to the other side.
            Vector2 dir = Vector2.Normalize(end - toward) * (width / 2);
            Vector2 normal = new(-dir.Y, dir.X);
            builder.MoveTo(end + normal);
            if (shape == GdiPlusPen.CapRound)
            {
                Vector2 radii = new(width / 2);
                builder.ArcTo(radii, 0, largeArc: false, clockwise: false, end + dir).ArcTo(radii, 0, largeArc: false, clockwise: false, end - normal);
            }
            else if (shape == GdiPlusPen.CapSquare)
            {
                builder.LineTo(end + normal + dir).LineTo(end - normal + dir).LineTo(end - normal);
            }
            else
            {
                builder.LineTo(end + dir).LineTo(end - normal);
            }

            builder.Close();
        }
    }

    /// <summary>
    /// The ends of each open figure: its first point and the nearest point not on it, which gives the direction there, and the
    /// same for its last. A figure that is closed or has one point only has none.
    /// </summary>
    private static List<(Vector2 First, Vector2 Next, Vector2 Last, Vector2 Previous)> OpenEnds(Path world)
    {
        List<(Vector2, Vector2, Vector2, Vector2)> ends = [];
        ReadOnlySpan<Vector2> p = world.Points;
        int at = 0, first = 0;
        bool closed = false;
        foreach (PathVerb verb in world.Verbs)
        {
            if (verb == PathVerb.Move)
            {
                Add(p[first..at], closed);
                first = at;
                closed = false;
            }

            closed |= verb == PathVerb.Close;
            at += verb switch { PathVerb.Move or PathVerb.Line => 1, PathVerb.Quad => 2, PathVerb.Cubic => 3, _ => 0 };
        }

        Add(p[first..at], closed);
        return ends;

        void Add(ReadOnlySpan<Vector2> figure, bool closed)
        {
            if (closed || figure.Length < 2)
            {
                return;
            }

            int start = 1, end = figure.Length - 2;
            while (start < figure.Length && figure[start] == figure[0])
            {
                start++;
            }

            while (end >= 0 && figure[end] == figure[^1])
            {
                end--;
            }

            if (start < figure.Length)
            {
                ends.Add((figure[0], figure[start], figure[^1], figure[end]));
            }
        }
    }

    /// <summary>The anchor caps (square, round, diamond, arrow) and custom caps at the ends of each open figure, start first.</summary>
    private static List<Path> Caps(Path world, GdiPlusPen pen, float width)
    {
        List<Path> caps = [];
        long segments = 0;
        // Most pens have neither: their paths are not walked.
        if (pen.StartCap <= GdiPlusPen.CapTriangle && pen.EndCap <= GdiPlusPen.CapTriangle)
        {
            return caps;
        }

        foreach ((Vector2 first, Vector2 next, Vector2 last, Vector2 previous) in OpenEnds(world))
        {
            Add(pen.StartCap, pen.CustomStartCap, first, next);
            Add(pen.EndCap, pen.CustomEndCap, last, previous);
        }

        return caps;

        void Add(int kind, GdiPlusCustomCap? custom, Vector2 end, Vector2 toward)
        {
            // A path cap is copied for every end it is drawn at: past what all of them may come to together, no more are made.
            bool path = kind == GdiPlusPen.CapCustom && custom is { Arrow: false, DrawShape: true, Shape: not null };
            if (path && segments + custom!.Shape!.Verbs.Length > MaxCapSegments)
            {
                return;
            }

            if (Cap(kind, custom, end, toward, width) is Path cap)
            {
                segments += path ? cap.Verbs.Length : 0;
                caps.Add(cap);
            }
        }
    }

    private static Path? Cap(int kind, GdiPlusCustomCap? custom, Vector2 end, Vector2 toward, float width)
    {
        Vector2 dir = end - toward;
        if (dir.LengthSquared() == 0)
        {
            return null;
        }

        dir = Vector2.Normalize(dir);
        Vector2 normal = new(-dir.Y, dir.X);
        float size = width * 2;
        Path? shape = kind switch
        {
            GdiPlusPen.CapSquareAnchor => Path.Polygon([end + ((normal + dir) * size / 2), end + ((normal - dir) * size / 2), end - ((normal + dir) * size / 2), end - ((normal - dir) * size / 2)]),
            GdiPlusPen.CapRoundAnchor => Path.Circle(end, size / 2),
            GdiPlusPen.CapDiamondAnchor => Path.Polygon([end + (dir * size / 2), end + (normal * size / 2), end - (dir * size / 2), end - (normal * size / 2)]),
            GdiPlusPen.CapArrowAnchor => Path.Polygon([end, end - (dir * size) + (normal * size / 2), end - (dir * size) - (normal * size / 2)]),
            _ => null,
        };
        if (kind == GdiPlusPen.CapCustom && custom is { Arrow: true } arrow)
        {
            // An adjustable arrow: its width and height in pen widths, the tip at the end of the line.
            float w = arrow.Width * width / 2, h = arrow.Height * width;
            Vector2 tip = end, baseCenter = end - (dir * h), inset = baseCenter + (dir * arrow.MiddleInset * width);
            Path head = Path.Polygon([tip, baseCenter + (normal * w), inset, baseCenter - (normal * w)]);
            shape = arrow.Filled ? head : new Stroke(width).ToPath(Path.Polygon([baseCenter + (normal * w), tip, baseCenter - (normal * w)], close: false));
        }

        if (kind == GdiPlusPen.CapCustom && custom is { Arrow: false, DrawShape: true, Shape: Path cap })
        {
            float scale = width * custom.WidthScale;
            Matrix3x2 place = new(normal.X * scale, normal.Y * scale, dir.X * scale, dir.Y * scale, end.X, end.Y);
            shape = cap.Transform(place).WithFillRule(FillRule.NonZero);
        }

        return shape;
    }
}
