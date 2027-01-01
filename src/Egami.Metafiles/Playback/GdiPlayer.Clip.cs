using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Playback;

/// <summary>
/// Clipping: GDI clips can be replaced, united or xored, which a canvas cannot undo, so the player keeps the region as a path in
/// device space and redoes one canvas clip whenever it changes (design, stage B). Region records draw regions.
/// </summary>
internal sealed partial class GdiPlayer
{
    /// <summary>The whole device, for operations that start from "no clip".</summary>
    private static Path Everything => Path.Rect(new RectF(-1e6f, -1e6f, 2e6f, 2e6f));

    /// <summary>The most clips stacked on the canvas beside the region, for intersections too costly to work out as paths.</summary>
    private const int MaxStacked = 64;

    /// <summary>Puts the current region on the canvas: back to the unclipped save, then the clips.</summary>
    private void ApplyClip()
    {
        _canvas.RestoreToCount(_clipToken);
        _clipToken = _canvas.Save();
        if (_dc.Clip is Path clip)
        {
            _canvas.ClipPath(clip, ClipOp.Intersect, antialias: !_aliased);
        }

        foreach (Path stacked in _dc.Stacked)
        {
            _canvas.ClipPath(stacked, ClipOp.Intersect, antialias: !_aliased);
        }
    }

    /// <summary>
    /// Takes the device context's clip off the canvas when a GetDC section ends: it does not clip the EMF+ records after it.
    /// </summary>
    internal void SuspendClip()
    {
        _canvas.RestoreToCount(_clipToken);
        _clipToken = _canvas.Save();
    }

    /// <summary>Puts it back, if there is one, when the next GetDC section starts.</summary>
    internal void ResumeClip()
    {
        if (_dc.Clip is not null || _dc.Stacked.Length > 0)
        {
            ApplyClip();
        }
    }

    /// <summary>
    /// Combines a device-space region with the clip: 1 RGN_AND, 2 RGN_OR, 3 RGN_XOR, 4 RGN_DIFF, 5 RGN_COPY. A null region with
    /// RGN_COPY removes the clip.
    /// </summary>
    private void CombineClip(Path? region, int mode)
    {
        if (region is not null && !Sane(region))
        {
            if (Reach(region) is Path near)
            {
                region = near;
            }
            else
            {
                Insane();
                if (mode == 5)
                {
                    // The record replaces the clip, so the old one does not stay.
                    _dc.Clip = null;
                    _dc.Stacked = [];
                    ApplyClip();
                }

                return;
            }
        }

        Path current = _dc.Clip ?? Everything;
        if (region is not null && mode is >= 1 and <= 4 && !(mode == 2 && _dc.Clip is null) && !PathOverlaps.Affords(_report.Clips, current, region))
        {
            TooCostly();
            if (mode == 1 && _dc.Stacked.Length < MaxStacked)
            {
                // An intersection needs no path operation: the canvas clips by one after the other.
                _dc.Stacked = [.. _dc.Stacked, region];
                ApplyClip();
            }

            return;
        }

        if (mode == 5)
        {
            _dc.Stacked = [];
        }

        Path? result = mode switch
        {
            1 when region is not null => current.Intersect(region),
            2 when region is not null => _dc.Clip is null ? null : current.Union(region),
            3 when region is not null => current.Xor(region),
            4 when region is not null => current.Difference(region),
            5 => region,
            _ => _dc.Clip,
        };
        _dc.Clip = result;
        ApplyClip();
    }

    /// <summary>How far from the origin a clip's edges are brought, just within what <see cref="Sane"/> accepts.</summary>
    private const float Far = 999_999;

    /// <summary>
    /// The part of a region that reaches very far which lies within <see cref="Far"/> of the origin: rectangles as GDI's whole
    /// coordinate space are cut there. Null for curves and for what cannot be cut.
    /// </summary>
    private Path? Reach(Path region)
    {
        ReadOnlySpan<Vector2> points = region.Points;
        foreach (PathVerb verb in region.Verbs)
        {
            if (verb is PathVerb.Quad or PathVerb.Cubic)
            {
                return null;
            }
        }

        foreach (Vector2 point in points)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
            {
                return null;
            }
        }

        // Upright edges stay where they are when their ends are cut one by one; slanted ones need a path operation.
        PathBuilder clamped = new();
        Vector2 last = default, start = default;
        bool upright = true;
        int p = 0;
        foreach (PathVerb verb in region.Verbs)
        {
            if (verb == PathVerb.Close)
            {
                upright &= last.X == start.X || last.Y == start.Y;
                last = start;
                clamped.Close();
                continue;
            }

            Vector2 to = points[p++], near = Vector2.Clamp(to, new Vector2(-Far), new Vector2(Far));
            if (verb == PathVerb.Move)
            {
                start = to;
                clamped.MoveTo(near);
            }
            else
            {
                upright &= last.X == to.X || last.Y == to.Y;
                clamped.LineTo(near);
            }

            last = to;
        }

        if (upright)
        {
            return clamped.ToPath(region.FillRule);
        }

        Path box = Path.Rect(new RectF(-Far, -Far, 2 * Far, 2 * Far));
        return PathOverlaps.Affords(_report.Clips, region, box) && region.Intersect(box) is Path cut && Sane(cut) ? cut : null;
    }

    /// <summary>A logical rectangle as a device region: whole pixels, the right and bottom edges excluded.</summary>
    private Path ClipRect(float l, float t, float r, float b)
    {
        if (AxisAligned)
        {
            Vector2 a = Dev(new Vector2(l, t)), c = Dev(new Vector2(r, b));
            return Path.Rect(new RectF(MathF.Min(a.X, c.X), MathF.Min(a.Y, c.Y), MathF.Abs(c.X - a.X), MathF.Abs(c.Y - a.Y)));
        }

        return Path.Polygon([Dev(new(l, t)), Dev(new(r, t)), Dev(new(r, b)), Dev(new(l, b))]);
    }

    private void IntersectClipRect(float l, float t, float r, float b) => CombineClip(ClipRect(l, t, r, b), 1);

    private void ExcludeClipRect(float l, float t, float r, float b) => CombineClip(ClipRect(l, t, r, b), 4);

    private void OffsetClip(Vector2 logical)
    {
        if (_dc.Clip is not null || _dc.Stacked.Length > 0)
        {
            Vector2 d = Vector2.TransformNormal(logical, Full);
            Matrix3x2 move = Matrix3x2.CreateTranslation(_aliased ? Snap(d) : d);
            _dc.Clip = _dc.Clip?.Transform(move);
            _dc.Stacked = [.. _dc.Stacked.Select(p => p.Transform(move))];
            ApplyClip();
        }
    }

    /// <summary>SelectClipPath: the closed path combined with the clip by the mode.</summary>
    private void SelectClipPath(int mode)
    {
        if (TakePath() is Path path)
        {
            CombineClip(path, mode);
        }
    }

    /// <summary>A WMF region object selected as the clip (it replaces the clip).</summary>
    private void SelectClipRegion(Path logical) => CombineClip(logical.Transform(Full), 5);

    /// <summary>
    /// An EMF RegionData (RGNDATAHEADER and rectangles) in reference device units, as a device-space path: empty for a region
    /// with no area, null when the data is broken.
    /// </summary>
    private Path? RegionData(ReadOnlySpan<byte> data, Matrix3x2 transform, bool clip = false)
    {
        if (data.Length < 32)
        {
            return null;
        }

        int count = (int)Math.Min(Reading.MetafileReader.U32(data, 8), (uint)((data.Length - 32) / 16));
        PathBuilder builder = new();
        for (int i = 0; i < count; i++)
        {
            int at = 32 + (i * 16);
            int l = Reading.MetafileReader.I32(data, at), t = Reading.MetafileReader.I32(data, at + 4);
            int r = Reading.MetafileReader.I32(data, at + 8), b = Reading.MetafileReader.I32(data, at + 12);
            if (r > l && b > t)
            {
                builder.AddRect(new RectF(l, t, r - l, b - t));
            }
        }

        if (builder.IsEmpty)
        {
            return Reading.MetafileReader.U32(data, 8) <= (uint)((data.Length - 32) / 16) ? Path.Empty : null;
        }

        Path rects = builder.ToPath(FillRule.NonZero).Transform(transform);
        return _aliased ? SnapPath(rects, clip ? Vector2.One : Vector2.Abs(new Vector2(transform.M11, transform.M22))) : rects;
    }

    /// <summary>
    /// Snaps a path of region rectangles to whole pixels: a scaled region edge goes to the first pixel boundary at or after the
    /// edge moved by (1 - scale) / 2, as rectangles do when a region is drawn; clip regions round to the nearest boundary
    /// (scale 1 here). Both measured against PlayEnhMetaFile.
    /// </summary>
    private static Path SnapPath(Path path, Vector2 scale)
    {
        Vector2 o = (Vector2.One - scale) / 2;
        Vector2 Snap(Vector2 p) => scale == Vector2.One ? GdiPlayer.Snap(p) : new(MathF.Ceiling(p.X + o.X - 1e-4f), MathF.Ceiling(p.Y + o.Y - 1e-4f));

        PathBuilder builder = new();
        ReadOnlySpan<Vector2> points = path.Points;
        int p = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    builder.MoveTo(Snap(points[p++]));
                    break;
                case PathVerb.Line:
                    builder.LineTo(Snap(points[p++]));
                    break;
                case PathVerb.Close:
                    builder.Close();
                    break;
                default:
                    return path;
            }
        }

        return builder.ToPath(path.FillRule);
    }

    /// <summary>The transform region rectangles use: EMF clip regions are in device units, so only the device mapping applies.</summary>
    private Matrix3x2 DeviceRegion => _device;

    private void FillRegion(Path? region, GdiBrush? brush)
    {
        if (region is null || brush is null)
        {
            return;
        }

        GdiBrush saved = _dc.Brush;
        _dc.Brush = brush;
        if (BrushPaint() is Paint paint)
        {
            _canvas.FillPath(region, paint);
        }

        _dc.Brush = saved;
    }

    /// <summary>FrameRgn: the brush along the region's border, a given width and height inside it.</summary>
    private void FrameRegion(Path? region, GdiBrush? brush, Vector2 size)
    {
        if (region is null || brush is null)
        {
            return;
        }

        Vector2 d = Vector2.Abs(Vector2.TransformNormal(size, Full));
        if (d.X <= 0 || d.Y <= 0)
        {
            return;
        }

        if (PathOverlaps.Resolve(region, 0.01f, out _, _report.Clips) is Path outline && Edges(outline, d) is Path strips
            && PathOverlaps.Affords(_report.Clips, outline, strips))
        {
            FillRegion(outline.Intersect(strips), brush);
        }
        else
        {
            TooCostly();
        }
    }

    /// <summary>
    /// What lies within <paramref name="d"/> of a region's outline, across and down: the strips a frame is cut from, so that the
    /// part of the region farther inside is what stays clear (measured against FrameRgn). Null for curved outlines.
    /// </summary>
    private static Path? Edges(Path outline, Vector2 d)
    {
        PathBuilder strips = new();
        ReadOnlySpan<Vector2> points = outline.Points;
        Vector2 start = default, last = default;
        int p = 0;
        foreach (PathVerb verb in outline.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    Strip(strips, last, start, d);
                    start = last = points[p++];
                    break;
                case PathVerb.Line:
                    Strip(strips, last, points[p], d);
                    last = points[p++];
                    break;
                case PathVerb.Close:
                    Strip(strips, last, start, d);
                    last = start;
                    break;
                default:
                    return null;
            }
        }

        Strip(strips, last, start, d);
        return strips.ToPath(FillRule.NonZero);
    }

    /// <summary>The area a box of half size <paramref name="d"/> sweeps along an edge: the hull of its corners at both ends.</summary>
    private static void Strip(PathBuilder strips, Vector2 from, Vector2 to, Vector2 d)
    {
        if (from == to)
        {
            return;
        }

        // From left to right, so that the hull's corners come in one order whichever way the edge runs.
        if (to.X < from.X || (to.X == from.X && to.Y < from.Y))
        {
            (from, to) = (to, from);
        }

        Vector2 up = new(d.X, -d.Y);
        if (to.Y >= from.Y)
        {
            strips.MoveTo(from - d).LineTo(from + up).LineTo(to + up).LineTo(to + d).LineTo(to - up).LineTo(from - up).Close();
        }
        else
        {
            strips.MoveTo(from - d).LineTo(to - d).LineTo(to + up).LineTo(to + d).LineTo(from + d).LineTo(from - up).Close();
        }
    }

    private void TooCostly() =>
        WarnOnce("Metafile.BadRecord", "A clip or region whose outlines cross too often to combine was left as it was or clipped to one part at a time.", key: "costly-region");

    private void InvertRegion(Path? region)
    {
        if (region is not null)
        {
            _canvas.FillPath(region, new SolidPaint(new Pixels.Rgba8(255, 255, 255, 255)) { Antialias = !_aliased, BlendMode = Operations.BlendMode.Difference });
        }
    }

    private void PaintRegion(Path? region) => FillRegion(region, _dc.Brush);
}
