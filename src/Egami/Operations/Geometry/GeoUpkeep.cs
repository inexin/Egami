using Egami.Metadata;

namespace Egami.Operations.Geometry;

/// <summary>
/// Keeps <see cref="RasterMetadata.GeoReference"/> in step with a geometry step. A step that keeps rows and columns lined up
/// with the axes (a crop, pad, resize, flip, quarter turn or transpose, alone or merged) composes into the transform and moves
/// the tie points, so every pixel keeps its place on the ground; any other step (a free-angle rotation, a skew, a perspective
/// transform, a warp, a custom step that changes the size) drops the reference, which the chain reports as
/// Operation.GeoReferenceDropped.
/// </summary>
internal static class GeoUpkeep
{
    /// <summary>Moves the reference by <paramref name="map"/>, or drops it when the step does not keep the pixel grid's axes.</summary>
    /// <param name="metadata">The metadata, whose reference is replaced.</param>
    /// <param name="map">Where the step moves input points, or null when that is unknown.</param>
    /// <param name="input">The size of the picture the step read.</param>
    public static void Apply(RasterMetadata metadata, SubjectMap? map, Size input)
    {
        if (metadata.GeoReference is GeoReference geo)
        {
            metadata.GeoReference = map is null || input.Width <= 0 || input.Height <= 0 ? null : Move(geo, map, input);
        }
    }

    /// <summary>
    /// Returns the reference moved as <paramref name="map"/> moves the picture (the same instance when nothing moves), or null
    /// when the step is not an affine map that keeps the axes.
    /// </summary>
    internal static GeoReference? Move(GeoReference geo, SubjectMap map, Size input)
    {
        // The step as an affine map of pixel positions (a pixel's centre at its index): out = o + (a b; c d) · in.
        (double ox, double oy) = map.Point(0, 0);
        (double ex, double ey) = map.Point(1, 0);
        (double fx, double fy) = map.Point(0, 1);
        double a = ex - ox, c = ey - oy, b = fx - ox, d = fy - oy;
        (double px, double py) = map.Point(input.Width, input.Height);
        double tolerance = 1e-9 * (input.Width + input.Height + Math.Abs(ox) + Math.Abs(oy));
        if (!double.IsFinite(a + b + c + d + ox + oy)
            || Math.Abs(ox + (a * input.Width) + (b * input.Height) - px) > tolerance
            || Math.Abs(oy + (c * input.Width) + (d * input.Height) - py) > tolerance)
        {
            return null;
        }

        // Only steps that keep rows and columns along the axes keep the reference; a turn by a few degrees or a skew does not.
        double size = Math.Abs(a) + Math.Abs(b) + Math.Abs(c) + Math.Abs(d);
        if (Math.Abs(b) + Math.Abs(c) <= 1e-12 * size)
        {
            b = c = 0;
        }
        else if (Math.Abs(a) + Math.Abs(d) <= 1e-12 * size)
        {
            a = d = 0;
        }
        else
        {
            return null;
        }

        double det = (a * d) - (b * c);
        if (Math.Abs(det) < 1e-300)
        {
            return null;
        }

        if (a == 1 && d == 1 && b == 0 && c == 0 && ox == 0 && oy == 0)
        {
            return geo;
        }

        // In raster space, where a pixel's centre is at index + h: r' = A (r - h) + o + h, so r = P r' + q with P = A⁻¹ and
        // q = h - P (o + h).
        double h = geo.RasterSpace == GeoRasterSpace.PixelIsPoint ? 0 : 0.5;
        double p11 = d / det, p12 = -b / det, p21 = -c / det, p22 = a / det;
        double qx = h - ((p11 * (ox + h)) + (p12 * (oy + h)));
        double qy = h - ((p21 * (ox + h)) + (p22 * (oy + h)));

        GeoReference moved = geo.Copy();
        moved.StoredMatrix = null;
        if (geo.Transform is GeoTransform t)
        {
            (double x, double y) = t.Map(qx, qy);
            GeoTransform now = new(
                x,
                y,
                (t.PixelWidth * p11) + (t.RowRotation * p21),
                (t.ColumnRotation * p12) + (t.PixelHeight * p22),
                (t.PixelWidth * p12) + (t.RowRotation * p22),
                (t.ColumnRotation * p11) + (t.PixelHeight * p21));
            moved.Transform = now;
            if (geo.TiePoints.Count == 1)
            {
                // The tie point that anchors a pixel scale moves to the new raster origin, so the file says where its first pixel lies.
                GeoTiePoint anchor = geo.TiePoints[0];
                moved.TiePoints[0] = anchor with { I = 0, J = 0, X = now.OriginX, Y = now.OriginY };
                return moved;
            }
        }

        for (int i = 0; i < moved.TiePoints.Count; i++)
        {
            GeoTiePoint p = moved.TiePoints[i];
            double u = p.I - h, v = p.J - h;
            moved.TiePoints[i] = p with { I = (a * u) + (b * v) + ox + h, J = (c * u) + (d * v) + oy + h };
        }

        return moved;
    }
}
