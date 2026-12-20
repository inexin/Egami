using System.Numerics;

namespace Egami.Drawing.Geometry;

/// <summary>
/// Shaped round rectangles as CSS Borders 4 draws them ("Rendering 'corner-shape'" and "Constraining opposite radii"): the outline,
/// the border contour path at insets, and the opposite corner scale factor. Corners are numbered clockwise from the top-left.
/// </summary>
internal static class CornerContour
{
    // How close the boolean operation's points and edges are when they count as one, in path units.
    private const float Tolerance = 0.01f;

    /// <summary>Adds the outline of a round rectangle with shaped corners as a closed contour.</summary>
    internal static void Add(PathBuilder path, in RoundRect roundRect, PathDirection direction)
    {
        Span<D2> start = stackalloc D2[4], end = stackalloc D2[4], outer = stackalloc D2[4];
        Span<bool> curved = stackalloc bool[4];
        RectF b = roundRect.Bounds;
        for (int i = 0; i < 4; i++)
        {
            (D2 corner, D2 v3, D2 v2) = Frame(i, b);
            Vector2 r = roundRect.Radii[i];
            float k = roundRect.Shapes.Corner(i).K;

            // A square shape is the sharp corner, as no radius is.
            curved[i] = r != Vector2.Zero && k < CornerCurves.SharpK;
            (double startRadius, double endRadius) = curved[i] ? Radii(i, r) : (0, 0);
            outer[i] = corner;
            start[i] = corner + (v3 * endRadius);
            end[i] = corner + (v2 * startRadius);
        }

        path.MoveTo(end[0].ToVector2());
        for (int i = 0; i < 4; i++)
        {
            if (direction == PathDirection.Clockwise)
            {
                int c = (i + 1) % 4;
                path.LineTo(start[c].ToVector2());
                if (curved[c])
                {
                    Curve(path, start[c], end[c], outer[c], roundRect.Shapes.Corner(c).K);
                }
            }
            else
            {
                int c = (4 - i) % 4;
                if (curved[c])
                {
                    Curve(path, end[c], start[c], outer[c], roundRect.Shapes.Corner(c).K);
                }

                path.LineTo(end[(c + 3) % 4].ToVector2());
            }
        }

        path.Close();
    }

    /// <summary>CSS's "border contour path": the outline at signed insets from the edges, positive inward.</summary>
    internal static Path Inset(in RoundRect roundRect, float top, float right, float bottom, float left)
    {
        RectF border = roundRect.Bounds;
        RectF target = RectF.FromEdges(border.Left + left, border.Top + top, border.Right - right, border.Bottom - bottom);
        if (roundRect.IsEmpty || !(target.Width > 0 && target.Height > 0))
        {
            return new PathBuilder().ToPath();
        }

        if (top == 0 && right == 0 && bottom == 0 && left == 0)
        {
            return Path.RoundRect(roundRect);
        }

        // Each corner's x and y inset, adjusted for outsets; left or right and top or bottom by the corner.
        Span<D2> inset = stackalloc D2[4];
        for (int i = 0; i < 4; i++)
        {
            float x = i is 0 or 3 ? left : right, y = i < 2 ? top : bottom;
            inset[i] = AdjustedInset(border, roundRect.Radii[i], x, y);
        }

        if (!roundRect.HasShapedCorners && Plain(roundRect, target, inset) is Path plain)
        {
            return plain;
        }

        List<Path>? inputs = null;
        double far = 4.0 * (border.Width + (double)border.Height + Math.Abs(top) + Math.Abs(right) + Math.Abs(bottom) + Math.Abs(left));
        var clip = new PathBuilder();
        for (int i = 0; i < 4; i++)
        {
            clip.Reset();
            if (ClipOut(clip, roundRect, i, target, inset[i], far))
            {
                (inputs ??= [Path.Rect(target)]).Add(clip.ToPath());
            }
        }

        return inputs is null ? Path.Rect(target) : Path.Combine(inputs, PathOp.Difference, Tolerance);
    }

    /// <summary>
    /// CSS's "opposite corner scale factor": the largest factor at most 1 by which the radii of diagonally opposite corners can be
    /// scaled so that the corners' inner hulls do not intersect.
    /// </summary>
    internal static double OppositeFactor(RectF bounds, ReadOnlySpan<Vector2> radii, in CornerShapes shapes)
    {
        double factor = 1;
        Span<D2> a = stackalloc D2[5], b = stackalloc D2[5];
        for (int i = 0; i < 2; i++)
        {
            // Mirrored into the frame of its own corner, both diagonals are the same problem: two hulls a width and height apart.
            if (radii[i] == Vector2.Zero && radii[i + 2] == Vector2.Zero)
            {
                continue;
            }

            int na = Hull(a, radii[i], shapes.Corner(i).K);
            int nb = Hull(b, radii[i + 2], shapes.Corner(i + 2).K);
            var apart = new D2(bounds.Width, bounds.Height);

            // The hulls meet at scale s when "apart" is in s times their Minkowski sum: the largest ratio of its distance to the
            // sum's support, over the edge normals of both.
            double touch = 0;
            Separate(a[..na], a[..na], b[..nb], apart, ref touch);
            Separate(b[..nb], a[..na], b[..nb], apart, ref touch);
            factor = Math.Min(factor, touch);
        }

        return factor;
    }

    private static void Separate(ReadOnlySpan<D2> edges, ReadOnlySpan<D2> a, ReadOnlySpan<D2> b, D2 apart, ref double touch)
    {
        for (int i = 0; i < edges.Length; i++)
        {
            D2 e = edges[(i + 1) % edges.Length] - edges[i];
            if (e.LengthSquared == 0)
            {
                continue;
            }

            var normal = new D2(e.Y, -e.X);
            for (int side = 0; side < 2; side++, normal = -normal)
            {
                double distance = D2.Dot(apart, normal);
                if (distance <= 0)
                {
                    continue;
                }

                double support = Support(a, normal) + Support(b, normal);
                touch = Math.Max(touch, support > 0 ? distance / support : double.PositiveInfinity);
            }
        }
    }

    private static double Support(ReadOnlySpan<D2> points, D2 direction)
    {
        double most = double.NegativeInfinity;
        foreach (D2 p in points)
        {
            most = Math.Max(most, D2.Dot(p, direction));
        }

        return most;
    }

    // CSS's "normalized inner corner hull", measured inwards from the outer corner and scaled by the radii.
    private static int Hull(Span<D2> hull, Vector2 radius, float k)
    {
        double rx = radius.X, ry = radius.Y;
        hull[0] = default;
        hull[1] = new D2(0, ry);
        if (k >= 0)
        {
            hull[2] = new D2(rx, 0);
            return 3;
        }

        double inner = 1 - (2 * CornerShape.HalfCorner(k));
        hull[2] = new D2(inner * rx, ry);
        hull[3] = new D2(rx, inner * ry);
        hull[4] = new D2(rx, 0);
        return 5;
    }

    // The outer corner and the unit vectors along its two edges: v3 to where the curve starts, v2 to where it ends, clockwise.
    private static (D2 Corner, D2 V3, D2 V2) Frame(int corner, RectF rect) => corner switch
    {
        0 => (new D2(rect.Left, rect.Top), new D2(0, 1), new D2(1, 0)),
        1 => (new D2(rect.Right, rect.Top), new D2(-1, 0), new D2(0, 1)),
        2 => (new D2(rect.Right, rect.Bottom), new D2(0, -1), new D2(-1, 0)),
        _ => (new D2(rect.Left, rect.Bottom), new D2(1, 0), new D2(0, -1)),
    };

    // CSS names a corner's radii by the point they end at: "start radius" runs along v2 and "end radius" along v3.
    private static (double Start, double End) Radii(int corner, Vector2 r) => corner is 0 or 2 ? (r.X, r.Y) : (r.Y, r.X);

    // A corner of the outline, without insets.
    private static void Curve(PathBuilder path, D2 start, D2 end, D2 outer, float k)
    {
        D2 center = k < 0 ? outer : start + end - outer;
        D2 tangent = k is < 0 and > -1 ? outer + ((start - outer + (end - outer)) * (1 - CornerCurves.ControlPoint(k))) : default;
        CornerCurves.Add(path, start, end, center, tangent, k);
    }

    // CSS's "outset-adjusted border radius", returned as an inset: the radius less the adjusted radius.
    private static D2 AdjustedInset(RectF border, Vector2 radius, float insetX, float insetY)
    {
        if (radius == Vector2.Zero)
        {
            return new D2(insetX, insetY);
        }

        double coverage = 2 * Math.Min(radius.X / (double)border.Width, radius.Y / (double)border.Height);
        return new D2(Adjust(coverage, radius.X, insetX), Adjust(coverage, radius.Y, insetY));

        static double Adjust(double coverage, double radius, double inset)
        {
            double outset = -inset;
            if (radius > outset || coverage > 1)
            {
                return inset;
            }

            double a = 1 - (radius / outset);
            return -outset * (1 - (a * a * a * (1 - (coverage * coverage * coverage))));
        }
    }

    // Round corners with insets are again a round rectangle, unless a curve would reach past an opposite edge.
    private static Path? Plain(in RoundRect roundRect, RectF target, ReadOnlySpan<D2> inset)
    {
        Span<Vector2> r = stackalloc Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            Vector2 radius = roundRect.Radii[i];
            var reduced = new Vector2((float)(radius.X - inset[i].X), (float)(radius.Y - inset[i].Y));
            r[i] = radius == Vector2.Zero || reduced.X <= 0 || reduced.Y <= 0 ? Vector2.Zero : reduced;
        }

        var radii = new CornerRadii(r[0], r[1], r[2], r[3]);
        var inner = new RoundRect(target, radii);
        return inner.Radii == radii ? Path.RoundRect(inner) : null;
    }

    // CSS's "border-aligned corner clip-out path", closed beyond the corner. Returns false when there is nothing to clip.
    private static bool ClipOut(PathBuilder path, in RoundRect roundRect, int corner, RectF target, D2 inset, double far)
    {
        Vector2 radius = roundRect.Radii[corner];
        float k = roundRect.Shapes.Corner(corner).K;
        if (radius == Vector2.Zero || k >= CornerCurves.SharpK)
        {
            return false;
        }

        if (k <= -CornerCurves.SharpK)
        {
            k = float.NegativeInfinity;
        }

        (double startRadius, double endRadius) = Radii(corner, radius);
        (double startInset, double endInset) = corner is 1 or 3 ? (inset.Y, inset.X) : (inset.X, inset.Y);
        (D2 targetCorner, D2 v3, D2 v2) = Frame(corner, target);

        D2 originalOuter = targetCorner + (v3 * -endInset) + (v2 * -startInset);
        D2 originalStart = originalOuter + (v3 * endRadius);
        D2 originalEnd = originalOuter + (v2 * startRadius);

        double control = CornerCurves.ControlPoint(k);
        double insetDiff = Math.Clamp(endInset - startInset, -startRadius, endRadius);
        if (k <= 0 && (insetDiff == -startRadius || insetDiff == endRadius))
        {
            return false;
        }

        double startControl = control, endControl = control;
        if (insetDiff != 0)
        {
            double root = Math.Sqrt((startRadius * startRadius) + (endRadius * endRadius) - (insetDiff * insetDiff));
            double nx = (endRadius * insetDiff) + (startRadius * root);
            double ny = (-startRadius * insetDiff) + (endRadius * root);
            double bevel = startRadius * ny / ((startRadius * ny) + (endRadius * nx));
            startControl = k < 0 ? bevel * (2 * control) : 1 - ((1 - bevel) * (2 * (1 - control)));
            endControl = (2 * control) - startControl;
        }

        D2 us = new D2((1 - startControl) * startRadius, startControl * endRadius).Normalized();
        D2 ue = new D2(endControl * startRadius, (1 - endControl) * endRadius).Normalized();
        D2 startNormal = (v3 * us.X) + (v2 * us.Y);
        D2 endNormal = (v3 * ue.X) + (v2 * ue.Y);
        D2 start = originalStart + (startNormal * startInset);
        D2 end = originalEnd + (endNormal * endInset);
        var startTangent = new D2(startNormal.Y, -startNormal.X);
        var endTangent = new D2(-endNormal.Y, endNormal.X);

        D2 miterStart = start, miterEnd = end;
        if (startInset < 0)
        {
            miterStart = Intersect(start, startTangent, targetCorner, v3) ?? start;
            if (k >= 0)
            {
                start = miterStart;
            }
        }

        if (endInset < 0)
        {
            miterEnd = Intersect(end, endTangent, targetCorner, v2) ?? end;
            if (k >= 0)
            {
                end = miterEnd;
            }
        }

        double height = D2.Dot(end - start, v2);
        D2 curveOuter = end + (v2 * -height);
        D2 curveCenter = start + (v2 * height);

        D2? self = null;
        if (k < 0 && startInset < 0 && endInset < 0)
        {
            if (-endInset >= startRadius)
            {
                self = IntersectSegment(miterStart, start, miterEnd, end);
            }

            if (-startInset >= endRadius && self is null)
            {
                self = IntersectSegment(miterEnd, end, miterStart, start);
            }
        }

        path.MoveTo(miterStart.ToVector2());
        if (self is D2 crossing)
        {
            path.LineTo(crossing.ToVector2());
        }
        else if (float.IsNegativeInfinity(k))
        {
            path.LineTo(curveCenter.ToVector2());
        }
        else if (k != 0)
        {
            D2 tangent = k is < 0 and > -1 ? Intersect(start, startTangent, end, endTangent) ?? start : default;
            path.LineTo(start.ToVector2());
            CornerCurves.Add(path, start, end, k < 0 ? curveOuter : curveCenter, tangent, k);
        }

        path.LineTo(miterEnd.ToVector2())
            .LineTo((miterEnd - (v3 * far)).ToVector2())
            .LineTo((targetCorner - (v3 * far) - (v2 * far)).ToVector2())
            .LineTo((miterStart - (v2 * far)).ToVector2())
            .Close();
        return true;
    }

    // Where two lines, each a point and a direction, cross.
    private static D2? Intersect(D2 p, D2 d, D2 q, D2 e)
    {
        double cross = D2.Cross(d, e);
        return Math.Abs(cross) <= 1e-12 * d.Length * e.Length ? null : p + (d * (D2.Cross(q - p, e) / cross));
    }

    // Where the segment a–b crosses the line through c and d.
    private static D2? IntersectSegment(D2 a, D2 b, D2 c, D2 d)
    {
        D2 ab = b - a, cd = d - c;
        double cross = D2.Cross(ab, cd);
        if (Math.Abs(cross) <= 1e-12 * ab.Length * cd.Length)
        {
            return null;
        }

        double t = D2.Cross(c - a, cd) / cross;
        return t is >= 0 and <= 1 ? a + (ab * t) : null;
    }
}
