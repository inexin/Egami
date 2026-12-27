using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Rendering;

/// <summary>
/// Draws a page read by <see cref="OdgReader"/>: the background, the master page's shapes and the page's own, each filled,
/// stroked, shadowed and with its picture and text, through the public canvas API only.
/// </summary>
internal static partial class OdgPainter
{
    /// <summary>The most lines a hatch draws in one direction; a finer hatch over a larger shape is drawn as its colour.</summary>
    private const int MaxHatchLines = 4000;

    /// <summary>The deepest groups are drawn.</summary>
    private const int MaxDepth = 64;

    public static void Paint(Canvas canvas, OdgPage page, OdgRenderContext render)
    {
        if (page.Background is { } background)
        {
            RectF area = new(0, 0, page.Size.X, page.Size.Y);
            if (!page.BackgroundFull)
            {
                (float left, float top, float right, float bottom) = page.Margins;
                area = new RectF(left, top, Math.Max(0, page.Size.X - left - right), Math.Max(0, page.Size.Y - top - bottom));
            }

            FillArea(canvas, Path.Rect(area), background, area, render);
        }

        foreach (OdgItem item in page.MasterItems)
        {
            DrawItem(canvas, item, render, 0);
        }

        foreach (OdgItem item in page.Items)
        {
            DrawItem(canvas, item, render, 0);
        }
    }

    /// <summary>Draws items in order, as a page draws its own; for pictures made of items, such as a CorelDRAW vector pattern.</summary>
    public static void PaintItems(Canvas canvas, IReadOnlyList<OdgItem> items, OdgRenderContext render, int depth)
    {
        foreach (OdgItem item in items)
        {
            DrawItem(canvas, item, render, depth);
        }
    }

    private static void DrawItem(Canvas canvas, OdgItem item, OdgRenderContext render, int depth)
    {
        if (depth > MaxDepth || render.IsHidden(item.Layer))
        {
            return;
        }

        switch (item)
        {
            case OdgGroup group:
                int count = canvas.Save();
                try
                {
                    if (group.Clip is { } clip)
                    {
                        canvas.ClipPath(clip);
                    }

                    foreach (OdgItem child in group.Items)
                    {
                        DrawItem(canvas, child, render, depth + 1);
                    }
                }
                finally
                {
                    canvas.RestoreToCount(count);
                }

                break;
            case OdgShape shape:
                DrawShape(canvas, shape, render);
                break;
        }
    }

    private static void DrawShape(Canvas canvas, OdgShape shape, OdgRenderContext render)
    {
        // A blur's sigma is in device pixels: the page's scale takes points to them.
        float pixelsPerPoint = shape.Shadow is null && shape.Glow is null ? 1 : MathF.Sqrt(Math.Abs(canvas.Matrix.GetDeterminant()));
        if (shape.Shadow is { } shadow)
        {
            DrawShadow(canvas, shape, shadow, pixelsPerPoint);
        }

        int count = canvas.Save();
        try
        {
            canvas.Concat(shape.Transform);
            if (shape.Glow is { } glow)
            {
                DrawGlow(canvas, shape, glow, pixelsPerPoint);
            }

            if (shape.StrokeBehind)
            {
                StrokeShape(canvas, shape);
            }

            if (shape.Fill is { } fill)
            {
                foreach (OdgOutline outline in shape.Outlines)
                {
                    if (outline.Fill)
                    {
                        FillArea(canvas, outline.Path, fill, shape.Box, render);
                        if (outline.Shade != 0)
                        {
                            // Custom shapes' darker and lighter parts (the H, I, J and K path commands).
                            float shade = Math.Clamp(outline.Shade, -1, 1);
                            RgbaF32 tint = shade < 0 ? new RgbaF32(0, 0, 0, -shade) : new RgbaF32(1, 1, 1, shade);
                            canvas.FillPath(outline.Path, new SolidPaint(tint) { Opacity = fill.Opacity });
                        }
                    }
                }
            }

            if (shape.Picture is { } picture)
            {
                DrawPicture(canvas, picture, render);
            }

            if (!shape.StrokeBehind)
            {
                StrokeShape(canvas, shape);
            }

            if (shape.Text is { } text)
            {
                DrawText(canvas, text, render);
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    private static void StrokeShape(Canvas canvas, OdgShape shape)
    {
        if (shape.Stroke is not { } stroke)
        {
            return;
        }

        foreach (OdgOutline outline in shape.Outlines)
        {
            if (outline.Stroke)
            {
                StrokeOutline(canvas, outline.Path, stroke, shape.Open);
            }
        }

        if (shape.Guides is { } guides)
        {
            foreach (Path guide in guides)
            {
                StrokeOutline(canvas, guide, stroke with { Start = null, End = null }, open: false);
            }
        }
    }

    /// <summary>The shape's silhouette in the shadow colour, moved by the offset on the page and blurred.</summary>
    private static void DrawShadow(Canvas canvas, OdgShape shape, OdgShadow shadow, float pixelsPerPoint)
    {
        // Parts that overlap make one silhouette: a translucent shadow is drawn opaque, then faded as a whole.
        int parts = shape.Outlines.Sum(o => (o.Fill && shape.Fill is not null ? 1 : 0) + (o.Stroke && shape.Stroke is not null ? 1 : 0))
            + (shape.Picture is not null && shape.Fill is null ? 1 : 0);
        bool together = shadow.Color.A < 1 && parts > 1;
        Paint paint = new SolidPaint(together ? Opaque(shadow.Color) : shadow.Color)
        {
            Blur = Softness(shadow.Blur, pixelsPerPoint),
        };

        int count = canvas.Save();
        try
        {
            canvas.Translate(shadow.Offset.X, shadow.Offset.Y);
            canvas.Concat(shape.Transform);
            if (together)
            {
                SaveTranslucent(canvas, shape, shadow.Color.A, shadow.Blur, shape.Stroke?.Width ?? 0);
            }

            foreach (OdgOutline outline in shape.Outlines)
            {
                if (outline.Fill && shape.Fill is not null)
                {
                    canvas.FillPath(outline.Path, paint);
                }

                if (outline.Stroke && shape.Stroke is { } stroke)
                {
                    canvas.StrokePath(outline.Path, ToStroke(stroke), paint);
                }
            }

            if (shape.Picture is { } picture && shape.Fill is null)
            {
                canvas.FillRect(picture.Destination, paint);
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>A glow: the outline widened by the radius in the glow colour, softened, behind the shape.</summary>
    private static void DrawGlow(Canvas canvas, OdgShape shape, OdgGlow glow, float pixelsPerPoint)
    {
        int parts = shape.Outlines.Sum(o => o.Fill && shape.Fill is not null ? 2 : 1);
        bool together = glow.Color.A < 1 && parts > 1;
        Paint paint = new SolidPaint(together ? Opaque(glow.Color) : glow.Color) { Blur = Softness(glow.Radius, pixelsPerPoint) };
        Stroke wide = new(glow.Radius * 2) { Join = LineJoin.Round, Cap = LineCap.Round };
        int count = canvas.Save();
        try
        {
            if (together)
            {
                SaveTranslucent(canvas, shape, glow.Color.A, glow.Radius, glow.Radius * 2);
            }

            foreach (OdgOutline outline in shape.Outlines)
            {
                if (outline.Fill && shape.Fill is not null)
                {
                    canvas.FillPath(outline.Path, paint);
                }

                canvas.StrokePath(outline.Path, wide, paint);
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    private static RgbaF32 Opaque(RgbaF32 color) => new(color.R, color.G, color.B, 1);

    /// <summary>A layer at an opacity, big enough for a shape's outlines stroked at a width and blurred by a radius.</summary>
    private static void SaveTranslucent(Canvas canvas, OdgShape shape, float opacity, float blur, float width)
    {
        RectF bounds = shape.Box;
        foreach (OdgOutline outline in shape.Outlines)
        {
            bounds = bounds.Union(outline.Path.Bounds);
        }

        if (shape.Picture is { } picture)
        {
            bounds = bounds.Union(picture.Destination);
        }

        float reach = (3 * Math.Max(0, blur)) + (4 * Math.Max(0, width)) + 2;
        canvas.SaveLayer(new LayerOptions { Opacity = opacity, Bounds = bounds.Inflate(reach, reach) });
    }

    /// <summary>The blur of a shadow or glow radius in points, or null for none.</summary>
    private static MaskBlur? Softness(float radius, float pixelsPerPoint)
    {
        float sigma = radius / 2 * pixelsPerPoint;
        return sigma > 0 ? new MaskBlur(Math.Min(sigma, MaskBlur.MaxSigma)) : null;
    }

    private static Stroke ToStroke(OdgStroke stroke) => new(stroke.Width)
    {
        Cap = stroke.Cap,
        Join = stroke.Join,
        Dash = stroke.Dash,
    };

    /// <summary>Strokes an outline; an open one gets its line ends, the line drawn short of them so it does not show past their tips.</summary>
    private static void StrokeOutline(Canvas canvas, Path path, OdgStroke stroke, bool open)
    {
        Paint paint = new SolidPaint(stroke.Color);
        if (!open || (stroke.Start is null && stroke.End is null))
        {
            canvas.StrokePath(path, ToStroke(stroke), paint);
            return;
        }

        PathMeasure measure = new(path);
        IReadOnlyList<ContourMeasure> contours = measure.Contours;
        if (contours.Count == 0)
        {
            canvas.StrokePath(path, ToStroke(stroke), paint);
            return;
        }

        ContourMeasure first = contours[0], last = contours[^1];
        float trimStart = stroke.Start is { Center: false } s ? s.Length / 2 : 0;
        float trimEnd = stroke.End is { Center: false } e ? e.Length / 2 : 0;
        PathBuilder builder = new();
        for (int i = 0; i < contours.Count; i++)
        {
            ContourMeasure contour = contours[i];
            float from = contour == first ? Math.Min(trimStart, contour.Length) : 0;
            float to = contour == last ? Math.Max(from, contour.Length - trimEnd) : contour.Length;
            if (to > from)
            {
                contour.AddSegment(builder, from, to);
            }
        }

        canvas.StrokePath(builder.ToPath(), ToStroke(stroke), paint);
        if (stroke.Start is { } start && first.Length > 0)
        {
            // The marker's body points along the line, from its start.
            DrawMarker(canvas, start, first.GetPosition(0), first.GetTangent(0), paint);
        }

        if (stroke.End is { } end && last.Length > 0)
        {
            DrawMarker(canvas, end, last.GetPosition(last.Length), -last.GetTangent(last.Length), paint);
        }
    }

    /// <summary>Draws a line end with its tip at <paramref name="point"/>, its body along <paramref name="inward"/>.</summary>
    private static void DrawMarker(Canvas canvas, OdgMarker marker, Vector2 point, Vector2 inward, Paint paint)
    {
        if (!(inward.LengthSquared() > 0) || !float.IsFinite(inward.X) || !float.IsFinite(inward.Y))
        {
            return;
        }

        inward = Vector2.Normalize(inward);
        Vector2 tip = marker.Center ? point - (inward * (marker.Length / 2)) : point;
        float angle = MathF.Atan2(-inward.X, inward.Y);
        canvas.FillPath(marker.Shape.Transform(Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(tip)), paint);
    }

    /// <summary>Fills an area with a fill look: its fill, at its opacity or through its transparency gradient.</summary>
    private static void FillArea(Canvas canvas, Path path, OdgFillLook look, RectF box, OdgRenderContext render)
    {
        if (look.Opacity <= 0)
        {
            return;
        }

        if (look.Transparency is { } transparency)
        {
            OdgGradient mask = transparency;
            int count = canvas.SaveLayer(new LayerOptions
            {
                Opacity = look.Opacity,
                Bounds = path.Bounds,

                // A custom shape may reach outside its box, where the gradient carries on.
                Mask = new SoftMask(m => FillGradient(m, Path.Rect(box.Union(path.Bounds).Inflate(1, 1)), mask, box, 1), SoftMaskKind.Luminosity),
            });

            try
            {
                Fill(canvas, path, look.Fill, box, 1, render);
            }
            finally
            {
                canvas.RestoreToCount(count);
            }

            return;
        }

        Fill(canvas, path, look.Fill, box, look.Opacity, render);
    }

    private static void Fill(Canvas canvas, Path path, OdgFill fill, RectF box, float opacity, OdgRenderContext render)
    {
        switch (fill)
        {
            case OdgSolidFill solid:
                canvas.FillPath(path, new SolidPaint(solid.Color) { Opacity = opacity });
                break;
            case OdgGradientFill gradient:
                FillGradient(canvas, path, gradient.Gradient, box, opacity);
                break;
            case OdgHatchFill hatch:
                FillHatch(canvas, path, hatch, box, opacity);
                break;
            case OdgBitmapFill bitmap:
                FillBitmap(canvas, path, bitmap, box, opacity, render);
                break;
        }
    }

    /// <summary>A hatch: lines of the hatch colour from the box's corner at its angle and distance, clipped to the area.</summary>
    private static void FillHatch(Canvas canvas, Path path, OdgHatchFill hatch, RectF box, float opacity)
    {
        int count = canvas.Save();
        try
        {
            canvas.ClipPath(path);
            if (opacity < 1)
            {
                canvas.SaveLayer(opacity);
            }

            if (hatch.Background is { } background)
            {
                canvas.FillPath(path, new SolidPaint(background));
            }

            float reach = MathF.Sqrt((box.Width * box.Width) + (box.Height * box.Height));
            int lines = (int)MathF.Ceiling(reach / hatch.Distance);
            if (lines > MaxHatchLines)
            {
                canvas.FillPath(path, new SolidPaint(hatch.Color) { Opacity = 0.5f });
                return;
            }

            // A triple hatch adds the lines halfway between the two sets clockwise of its angle, as LibreOffice draws it.
            ReadOnlySpan<float> turns = hatch.Directions switch { 1 => [0f], 2 => [0f, 90f], _ => [0f, 90f, -45f] };
            PathBuilder builder = new();
            foreach (float turn in turns)
            {
                // Counter-clockwise on the y-down page: an angle of 0 draws horizontal lines.
                float a = (hatch.Angle + turn) * MathF.PI / 180;
                Vector2 along = new(MathF.Cos(a), -MathF.Sin(a));
                Vector2 across = new(-along.Y, along.X);

                // Each set of lines starts at the box's corner furthest back across them, as LibreOffice draws them.
                Vector2 origin = new(box.Left, box.Top);
                foreach (Vector2 corner in (ReadOnlySpan<Vector2>)[new(box.Right, box.Top), new(box.Left, box.Bottom), new(box.Right, box.Bottom)])
                {
                    if (Vector2.Dot(corner, across) < Vector2.Dot(origin, across) - 1e-3f)
                    {
                        origin = corner;
                    }
                }

                for (int k = 0; k <= lines; k++)
                {
                    Vector2 p = origin + (across * (k * hatch.Distance));
                    builder.MoveTo(p - (along * reach)).LineTo(p + (along * reach));
                }
            }

            canvas.StrokePath(builder.ToPath(), new Stroke(0), new SolidPaint(hatch.Color));
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>A bitmap fill: the picture stretched over the box, placed once, or tiled from its reference point.</summary>
    private static void FillBitmap(Canvas canvas, Path path, OdgBitmapFill bitmap, RectF box, float opacity, OdgRenderContext render)
    {
        OdgPicture picture = bitmap.Picture;
        Paint? paint = opacity < 1 ? new SolidPaint(new RgbaF32(0, 0, 0, 1)) { Opacity = opacity } : null;
        Vector2 own = picture.Size;
        if (!(own.X > 0 && own.Y > 0))
        {
            own = new Vector2(box.Width, box.Height);
        }

        Vector2 tile = bitmap.Size is { } size ? (bitmap.SizeIsPercent ? own * size : size) : own;
        if (!(tile.X > 0.01f && tile.Y > 0.01f) || !float.IsFinite(tile.X) || !float.IsFinite(tile.Y))
        {
            return;
        }

        int count = canvas.Save();
        try
        {
            canvas.ClipPath(path);
            if (bitmap.Mode == OdgBitmapMode.Stretch)
            {
                picture.Draw(canvas, box, null, paint, render);
                return;
            }

            Vector2 origin = new(
                box.X + (bitmap.RefPoint.X * (box.Width - tile.X)) + (bitmap.Offset.X * tile.X),
                box.Y + (bitmap.RefPoint.Y * (box.Height - tile.Y)) + (bitmap.Offset.Y * tile.Y));
            if (bitmap.Mode == OdgBitmapMode.NoRepeat)
            {
                picture.Draw(canvas, new RectF(origin.X, origin.Y, tile.X, tile.Y), null, paint, render);
                return;
            }

            if (bitmap.TileOffset != Vector2.Zero)
            {
                render.Report.Warn("Odg.TileOffset", "Bitmap fills with offset rows or columns (draw:tile-repeat-offset) are tiled in a plain grid.");
            }

            Paint tiles;
            if (picture.AsRaster() is { } raster)
            {
                tiles = new ImagePaint(raster, TileMode.Repeat, TileMode.Repeat)
                {
                    LocalMatrix = Matrix3x2.CreateScale(tile.X / raster.Width, tile.Y / raster.Height) * Matrix3x2.CreateTranslation(origin),
                    Opacity = opacity,
                };
            }
            else
            {
                using PictureRecorder recorder = new(new RectF(0, 0, tile.X, tile.Y));
                picture.Draw(recorder, new RectF(0, 0, tile.X, tile.Y), null, null, render);
                tiles = new PicturePaint(recorder.Finish(), TileMode.Repeat, TileMode.Repeat, new RectF(0, 0, tile.X, tile.Y))
                {
                    LocalMatrix = Matrix3x2.CreateTranslation(origin),
                    Opacity = opacity,
                };
            }

            canvas.FillPath(path, tiles);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>A frame's picture: cropped, mirrored, at its opacity and colour mode.</summary>
    private static void DrawPicture(Canvas canvas, OdgPictureLook look, OdgRenderContext render)
    {
        float opacity = look.Opacity;
        if (look.Mode == OdgColorMode.Watermark)
        {
            // LibreOffice's watermark mode is a pale copy: drawn faint over the paper.
            opacity *= 0.35f;
        }

        // The colour mode is applied to a layer, so that it reaches vector pictures as well as raster ones.
        bool grey = look.Mode is OdgColorMode.Greyscale or OdgColorMode.Mono or OdgColorMode.Watermark;
        if (look.Mode == OdgColorMode.Mono)
        {
            render.Report.Warn("Odg.MonoPicture", "Black and white pictures (draw:color-mode mono) are drawn in greys.");
        }

        Paint? paint = !grey && opacity < 1 ? new SolidPaint(new RgbaF32(0, 0, 0, 1)) { Opacity = opacity } : null;

        RectF destination = look.Destination;
        int count = canvas.Save();
        try
        {
            if (look.MirrorX || look.MirrorY)
            {
                Vector2 centre = destination.Center;
                canvas.Concat(Matrix3x2.CreateScale(look.MirrorX ? -1 : 1, look.MirrorY ? -1 : 1, centre));
            }

            if (grey)
            {
                canvas.SaveLayer(new LayerOptions
                {
                    Opacity = opacity,
                    Bounds = destination,
                    Filter = ops => ops.ApplyFilter(ColorFilter.Matrix(ColorMatrix.Grayscale())),
                });
            }

            look.Picture.Draw(canvas, destination, look.Crop, paint, render);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }
}
