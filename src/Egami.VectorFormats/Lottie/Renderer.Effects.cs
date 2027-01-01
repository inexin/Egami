using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

internal sealed partial class Renderer
{
    /// <summary>How many pixels of a layer an effect runs on count as one point of work.</summary>
    private const long PixelsPerWork = 16;

    // One step of a layer's filter: an operation, or a shadow that is made once the layer's size is known.
    private readonly record struct FilterStep(Action<RasterOps>? Apply, ShadowStep? Shadow);

    // Set while a BoundsCanvas is drawn on, so that the layers with effects inside are not measured a second time.
    private bool _measuring;

    /// <summary>
    /// Draws a layer through its first <paramref name="count"/> effects: the first of the list works on the layer's own pixels,
    /// each later one on what those before it gave. <paramref name="world"/> is the layer's transform where the effects work in
    /// the composition's space (shapes and text), and <see langword="null"/> where they work in the layer's (pictures and solids).
    /// </summary>
    private void DrawEffects(Canvas canvas, Layer layer, int count, double frame, Matrix3x2? world)
    {
        if (count == 0)
        {
            // A Transform effect may have scaled the canvas until the layer's place on it is past any number.
            if (world is Matrix3x2 place && !IsFinite(place * canvas.Matrix))
            {
                return;
            }

            (int Count, Open Held) body = Save(canvas);
            if (world is Matrix3x2 matrix)
            {
                canvas.Concat(matrix);
            }

            DrawBody(canvas, layer, frame, 1);
            Restore(canvas, body);
            return;
        }

        Effect effect = layer.Effects[count - 1];
        Count(1);
        (int Count, Open Held) saved = Save(canvas);
        switch (effect.Kind)
        {
            case EffectKind.Transform:
                {
                    Matrix3x2 matrix = TransformEffect(effect, frame);
                    float opacity = Math.Clamp(effect.Number(8, frame, 100) / 100, 0, 1);
                    // Each effect's matrix may be finite and their product not: then nothing of the layer shows.
                    if (opacity > 0 && IsFinite(matrix * canvas.Matrix))
                    {
                        canvas.Concat(matrix);
                        if (opacity < 1)
                        {
                            CountLayer(canvas);
                            canvas.SaveLayer(opacity);
                        }

                        DrawEffects(canvas, layer, count - 1, frame, world);
                    }

                    break;
                }

            case EffectKind.RadialWipe:
                if (Wipe(canvas, effect, frame))
                {
                    DrawEffects(canvas, layer, count - 1, frame, world);
                }

                break;

            case EffectKind.Stroke:
                {
                    // 1 over the layer, 2 by itself, 3 the layer only where the stroke is.
                    int style = (int)MathF.Round(effect.Number(10, frame, 1));
                    if (style == 3)
                    {
                        SaveMasked(canvas, new LayerOptions(), (renderer, to) => renderer.StrokeMasks(to, layer, effect, frame, world), SoftMaskKind.Alpha);
                        DrawEffects(canvas, layer, count - 1, frame, world);
                    }
                    else
                    {
                        if (style != 2)
                        {
                            DrawEffects(canvas, layer, count - 1, frame, world);
                        }

                        StrokeMasks(canvas, layer, effect, frame, world);
                    }

                    break;
                }

            default:
                {
                    // Effects on pixels that follow one another run on one layer.
                    int first = count - 1;
                    while (first > 0 && layer.Effects[first - 1].IsFilter)
                    {
                        first--;
                    }

                    List<FilterStep> steps = [];
                    for (int i = first; i < count; i++)
                    {
                        Effect filter = layer.Effects[i];
                        if (filter.Kind == EffectKind.DropShadow)
                        {
                            if (EffectFilters.Shadow(filter, frame, canvas.Matrix) is ShadowStep shadow)
                            {
                                steps.Add(new FilterStep(null, shadow));
                            }
                        }
                        else if (EffectFilters.Of(filter, frame, canvas.Matrix) is Action<RasterOps> step)
                        {
                            steps.Add(new FilterStep(step, null));
                        }
                    }

                    var around = (_window, _filtered);
                    if (steps.Count > 0 && !SaveFiltered(canvas, layer, first, count, frame, world, steps))
                    {
                        break;
                    }

                    DrawEffects(canvas, layer, first, frame, world);
                    (_window, _filtered) = around;
                    break;
                }
        }

        Restore(canvas, saved);
    }

    // Starts the layer the effects from first to count run on, no larger than what they can change; false where that is nothing.
    private bool SaveFiltered(Canvas canvas, Layer layer, int first, int count, double frame, Matrix3x2? world, List<FilterStep> steps)
    {
        // The size of the layer the steps run on, set before it is made.
        int width = 0, height = 0;
        void Filter(RasterOps ops)
        {
            foreach (FilterStep step in steps)
            {
                if (step.Shadow is ShadowStep shadow)
                {
                    shadow.Apply(ops, width, height);
                }
                else
                {
                    step.Apply!(ops);
                }
            }
        }

        bool fills = false;
        for (int i = first; i < count; i++)
        {
            fills |= EffectFilters.FillsEmptyPixels(layer.Effects[i], frame);
        }

        OperationReach? total = TotalReach(steps, out bool shadows);
        if (_measuring)
        {
            BoundsCanvas bounds = (BoundsCanvas)canvas;
            if (fills)
            {
                bounds.Anywhere();
            }

            bounds.NextReach = total;
            canvas.SaveLayer(new LayerOptions { Filter = Filter });
            return true;
        }

        Matrix3x2 matrix = canvas.Matrix;
        RectF shown = Shown(canvas), area = shown;
        // The drawing that follows counts what measuring did, so it is not counted twice; a layer left out keeps it. Inside
        // another layer with effects the measuring is work beside that drawing's, and stays counted.
        long before = _work;
        if (!fills && total is OperationReach reach && Measure(canvas, layer, first, frame, world) is RectF content)
        {
            // What the content reaches, grown by the filters' reach: the pixels beyond stay empty whatever the filters do.
            float x = reach.X + 1, y = reach.Y + 1;
            RectF grown = content.IsEmpty ? content : content.Inflate(x, y).Intersect(shown.Inflate(x, y));
            if (!grown.IntersectsWith(shown))
            {
                return false;
            }

            if (shadows)
            {
                // A shadow reads far to one side, so the layer holds what the clip shows and the content that can reach it: not
                // the room between them.
                if (ShadowArea(steps, content, shown) is not RectF needed)
                {
                    return false;
                }

                grown = needed;
            }

            area = RectF.FromEdges(MathF.Floor(grown.X), MathF.Floor(grown.Y), MathF.Ceiling(grown.Right), MathF.Ceiling(grown.Bottom));
        }

        if (!_filtered)
        {
            _work = before;
        }

        // Every step works over the whole layer, and a shadow in a buffer of its own around that, one after another. The work
        // is that of what the picture shows; what the layer and its shadows' buffers take beside that counts with the layers'
        // pixels, so that neither a small layer in a large picture nor one inside a wide filter is charged for the room around
        // what shows.
        width = (int)Math.Min(area.Width, int.MaxValue);
        height = (int)Math.Min(area.Height, int.MaxValue);
        RectF visible = area.Intersect(canvas.DeviceClipBounds);
        double pixels = visible.Width * (double)visible.Height;
        double whole = area.Width * (double)area.Height, beside = 0, buffer = 0;
        foreach (FilterStep step in steps)
        {
            beside += whole - pixels;
            if (step.Shadow is ShadowStep shadow)
            {
                double plane = shadow.BufferPixels(width, height);
                buffer = Math.Max(buffer, plane);

                // The buffer holds one channel of the four.
                beside += (plane - whole) / 4;
            }
        }

        _filtered = true;
        Hold(whole, _pixelBytes);

        // The buffer lives only while the layer is filtered, when the layers inside it are gone again.
        long beyond = (long)Math.Min(buffer, long.MaxValue / 128);
        CheckHeld(new Open(_held.Pixels + beyond, Plus(_held.Bytes, beyond, _pixelBytes)));
        Count(double.IsFinite(pixels) ? (long)Math.Min(pixels / PixelsPerWork, int.MaxValue) * steps.Count : 0);
        CountPixels(double.IsFinite(beside) ? (long)Math.Clamp(beside, 0, long.MaxValue / 64) : long.MaxValue / 64);
        if (shadows || _window is not null || area.X < shown.X || area.Y < shown.Y || area.Right > shown.Right || area.Bottom > shown.Bottom)
        {
            _window = area;
        }

        // The bounds are in device pixels, so the layer starts under no transform.
        canvas.SetMatrix(Matrix3x2.Identity);
        canvas.SaveLayer(new LayerOptions { Bounds = area, Filter = steps.Count > 0 ? Filter : null });
        canvas.SetMatrix(matrix);
        return true;
    }

    // The device rectangle a layer with drop shadows needs: what of the result the clip shows and, step by step back from it,
    // what each step reads that has something in it. A shadow that can put nothing where it is needed is taken out of the chain; null where
    // that leaves nothing to show, as of a shadow alone.
    private static RectF? ShadowArea(List<FilterStep> steps, RectF content, RectF shown)
    {
        while (true)
        {
            // What has something in it before each step, and what must be read before each to make what follows needs.
            RectF[] filled = new RectF[steps.Count + 1], needed = new RectF[steps.Count + 1];
            filled[0] = content;
            for (int i = 0; i < steps.Count; i++)
            {
                RectF from = filled[i];
                if (steps[i].Shadow is ShadowStep shadow)
                {
                    RectF cast = from.IsEmpty ? from : Moved(from, shadow.Offset).Inflate(shadow.Soft, shadow.Soft);
                    filled[i + 1] = shadow.Only ? cast : from.Union(cast);
                }
                else
                {
                    OperationReach by = RasterOps.Reach(steps[i].Apply!)!.Value;
                    filled[i + 1] = from.IsEmpty ? from : from.Inflate(by.X, by.Y);
                }
            }

            // The layer starts from what the chain can put inside the clip, not from all the clip shows.
            needed[steps.Count] = shown;
            RectF area = filled[steps.Count].Intersect(shown);
            int idle = -1;
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                RectF to = needed[i + 1], margin;
                if (steps[i].Shadow is ShadowStep shadow)
                {
                    RectF read = Moved(to, -shadow.Offset).Inflate(shadow.Soft, shadow.Soft);
                    needed[i] = shadow.Only ? read : to.Union(read);
                    margin = filled[i].IsEmpty ? filled[i] : filled[i].Inflate(shadow.Soft, shadow.Soft);
                    // The last one, going back, that casts nothing where it is needed.
                    if (filled[i].IsEmpty || !Moved(filled[i], shadow.Offset).Inflate(shadow.Soft, shadow.Soft).IntersectsWith(to))
                    {
                        idle = i;
                    }
                }
                else
                {
                    OperationReach by = RasterOps.Reach(steps[i].Apply!)!.Value;
                    needed[i] = to.Inflate(by.X, by.Y);
                    margin = filled[i].IsEmpty ? filled[i] : filled[i].Inflate(by.X, by.Y);
                }

                RectF held = margin.IsEmpty ? margin : margin.Intersect(needed[i]);
                if (!held.IsEmpty)
                {
                    area = area.Union(held);
                }
            }

            if (idle < 0)
            {
                return area.IsEmpty ? null : area;
            }

            if (steps[idle].Shadow!.Value.Only)
            {
                return null;
            }

            steps.RemoveAt(idle);
        }
    }

    private static RectF Moved(RectF rect, Vector2 by) => new(rect.X + by.X, rect.Y + by.Y, rect.Width, rect.Height);

    // How far the steps read past each pixel together, or null where one does not tell.
    private static OperationReach? TotalReach(List<FilterStep> steps, out bool shadows)
    {
        int x = 0, y = 0;
        shadows = false;
        foreach (FilterStep step in steps)
        {
            shadows |= step.Shadow is not null;
            if ((step.Shadow?.Reach ?? RasterOps.Reach(step.Apply!)) is not OperationReach reach)
            {
                return null;
            }

            x = (int)Math.Min((long)x + reach.X, int.MaxValue / 4);
            y = (int)Math.Min((long)y + reach.Y, int.MaxValue / 4);
        }

        return new OperationReach(x, y);
    }

    // The device rectangle the layer with its first effects draws in, or null where that is not known.
    private RectF? Measure(Canvas canvas, Layer layer, int count, double frame, Matrix3x2? world)
    {
        using BoundsCanvas bounds = new(canvas.Width, canvas.Height);
        bounds.SetMatrix(canvas.Matrix);

        _measuring = true;
        try
        {
            DrawEffects(bounds, layer, count, frame, world);
        }
        finally
        {
            // A limit thrown here unwinds through the canvas drawn on, which still draws its mattes.
            _measuring = false;
        }

        return bounds.Extent;
    }

    private static Matrix3x2 TransformEffect(Effect effect, double frame)
    {
        const float Radians = MathF.PI / 180;
        Vector2 anchor = effect.Point(0, frame), position = effect.Point(1, frame, anchor);
        float height = effect.Number(3, frame, 100) / 100;
        float width = effect.Number(2, frame) != 0 ? height : effect.Number(4, frame, 100) / 100;
        float skew = effect.Number(5, frame) * Radians;
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(-anchor) * Matrix3x2.CreateScale(width, height);
        if (skew != 0)
        {
            matrix *= Transform.Skewing(skew, effect.Number(6, frame) * Radians);
        }

        return matrix * Matrix3x2.CreateRotation(effect.Number(7, frame) * Radians) * Matrix3x2.CreateTranslation(position);
    }

    // Cuts away a slice of a clock about a centre; false where nothing is left.
    private bool Wipe(Canvas canvas, Effect effect, double frame)
    {
        float done = effect.Number(0, frame) / 100;
        if (done >= 1)
        {
            return false;
        }

        if (!(done > 0))
        {
            return true;
        }

        // Angles are a compass's. 1 wipes clockwise from the start, 2 the other way, 3 both ways from it.
        float start = effect.Number(1, frame) % 360;
        float from = (int)MathF.Round(effect.Number(3, frame, 1)) switch
        {
            2 => start - (360 * done),
            3 => start - (180 * done),
            _ => start,
        };
        Vector2 center = effect.Point(2, frame);
        RectF shown = canvas.LocalClipBounds;
        if (_window is RectF window && Matrix3x2.Invert(canvas.Matrix, out Matrix3x2 inverse))
        {
            // A layer with a shadow holds what lies past the picture, which the slice has to reach too.
            shown = shown.Union(OnDevice(inverse, window));
        }

        float radius = (2 * (shown.Width + shown.Height + Vector2.Distance(center, new Vector2(shown.X, shown.Y)))) + 4096;
        if (!float.IsFinite(radius))
        {
            return true;
        }

        float left = 360 * (1 - done);
        int steps = (int)MathF.Ceiling(left / 45) + 1;
        PathBuilder builder = new();
        builder.MoveTo(center);
        for (int i = 0; i <= steps; i++)
        {
            float angle = (from + (360 * done) + (left * i / steps)) * (MathF.PI / 180);
            builder.LineTo(center + (new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * radius));
        }

        builder.Close();
        Drawing.Path kept = builder.ToPath();
        Count(steps);
        float sigma = effect.Number(4, frame) * 0.38f * MathF.Sqrt(MathF.Abs(canvas.Matrix.GetDeterminant()));
        if (sigma > 0.05f && float.IsFinite(sigma))
        {
            SolidPaint soft = White with { Blur = new MaskBlur(Math.Min(sigma, MaskBlur.MaxSigma)) };
            SaveMasked(canvas, new LayerOptions(), (_, to) => to.FillPath(kept, soft), SoftMaskKind.Alpha);
        }
        else
        {
            canvas.ClipPath(kept);
        }

        return true;
    }

    // The stroke effect paints along the layer's masks, whatever their modes.
    private void StrokeMasks(Canvas canvas, Layer layer, Effect effect, double frame, Matrix3x2? world)
    {
        float size = effect.Number(4, frame, 2);
        float width = 2 * size;
        float opacity = Math.Clamp(effect.Number(6, frame, 1), 0, 1);
        if (!(width > 0) || opacity <= 0 || layer.MaskShapes.Length == 0)
        {
            return;
        }

        bool all = effect.Number(1, frame) != 0;
        int one = (int)MathF.Round(effect.Number(0, frame, 1)) - 1;
        List<Contour> contours = [];
        for (int i = 0; i < layer.MaskShapes.Length; i++)
        {
            if ((all || i == one) && Contour.From(layer.MaskShapes[i].Evaluate(frame)) is Contour contour)
            {
                Count(contour.Points.Count);
                contours.Add(contour);
            }
        }

        float start = effect.Number(7, frame), end = effect.Number(8, frame, 100);
        if (start != 0 || end != 100)
        {
            contours = Trimmer.Trim(contours, start, end, 0, effect.Number(2, frame) != 0);
        }

        PathBuilder builder = new();
        foreach (Contour contour in contours)
        {
            contour.AddTo(builder);
        }

        Drawing.Path path = builder.ToPath();
        if (path.IsEmpty || !path.Bounds.IsFinite)
        {
            return;
        }

        // The brush is stamped along the path; stamps further apart than they are wide show as dots.
        float gap = width * effect.Number(9, frame, 15) / 100;
        if (world is Matrix3x2 place && !IsFinite(place * canvas.Matrix))
        {
            return;
        }

        int saved = canvas.Save();
        if (world is Matrix3x2 matrix)
        {
            canvas.Concat(matrix);
        }

        RgbaF32 color = effect.Color(3, frame, 1);
        DashPattern? dots = gap > width ? new DashPattern([0.01f, gap]) : null;
        if (dots is not null)
        {
            CountDashes(contours, dots);
        }

        canvas.StrokePath(
            path,
            new Stroke(width) { Cap = LineCap.Round, Join = LineJoin.Round, Dash = dots },
            new SolidPaint(color with { A = opacity }));
        canvas.RestoreToCount(saved);
    }
}
