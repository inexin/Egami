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

            int body = canvas.Save();
            if (world is Matrix3x2 matrix)
            {
                canvas.Concat(matrix);
            }

            DrawBody(canvas, layer, frame, 1);
            canvas.RestoreToCount(body);
            return;
        }

        Effect effect = layer.Effects[count - 1];
        Count(1);
        long held = _held;
        int saved = canvas.Save();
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
                        CountLayer(canvas);
                        canvas.SaveLayer(new LayerOptions { Mask = new SoftMask(to => StrokeMasks(to, layer, effect, frame, world), SoftMaskKind.Alpha) });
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

                    double around = _layerArea;
                    if (steps.Count > 0 && !SaveFiltered(canvas, layer, first, count, frame, world, steps))
                    {
                        break;
                    }

                    DrawEffects(canvas, layer, first, frame, world);
                    _layerArea = around;
                    break;
                }
        }

        canvas.RestoreToCount(saved);
        _held = held;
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

        OperationReach? total = TotalReach(steps, out int spread, out bool shadows);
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
        RectF shown = canvas.DeviceClipBounds, area = shown;
        // The drawing that follows counts what measuring did, so it is not counted twice; a layer left out keeps it.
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
                // the room between them. That is the content itself where one step alone reads past its pixel.
                RectF source = content.IsEmpty ? content : (spread == 1 ? content.Inflate(1, 1) : content.Inflate(x, y)).Intersect(shown.Inflate(x, y));
                grown = source.IsEmpty ? shown : shown.Union(source);
            }

            area = RectF.FromEdges(MathF.Floor(grown.X), MathF.Floor(grown.Y), MathF.Ceiling(grown.Right), MathF.Ceiling(grown.Bottom));
        }

        _work = before;
        double pixels = area.Intersect(shown).Width * (double)area.Intersect(shown).Height;
        Count(double.IsFinite(pixels) ? (long)Math.Min(pixels / PixelsPerWork, int.MaxValue) * steps.Count : 0);

        // The layer's memory is that of its whole area, what reaches past the clip too.
        width = (int)Math.Min(area.Width, int.MaxValue);
        height = (int)Math.Min(area.Height, int.MaxValue);
        _layerArea = Math.Max(pixels, area.Width * (double)area.Height);
        Hold(canvas, _layerArea);

        // The bounds are in device pixels, so the layer starts under no transform.
        canvas.SetMatrix(Matrix3x2.Identity);
        canvas.SaveLayer(new LayerOptions { Bounds = area, Filter = Filter });
        canvas.SetMatrix(matrix);
        return true;
    }

    // How far the steps read past each pixel together, or null where one does not tell; with how many of them read past it at all.
    private static OperationReach? TotalReach(List<FilterStep> steps, out int spread, out bool shadows)
    {
        int x = 0, y = 0;
        spread = 0;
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
            spread += reach.X > 0 || reach.Y > 0 ? 1 : 0;
        }

        return new OperationReach(x, y);
    }

    // The device rectangle the layer with its first effects draws in, or null where that is not known.
    private RectF? Measure(Canvas canvas, Layer layer, int count, double frame, Matrix3x2? world)
    {
        using BoundsCanvas bounds = new(canvas.Width, canvas.Height);
        bounds.SetMatrix(canvas.Matrix);

        _measuring = true;
        DrawEffects(bounds, layer, count, frame, world);
        _measuring = false;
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
            CountLayer(canvas);
            canvas.SaveLayer(new LayerOptions { Mask = new SoftMask(to => to.FillPath(kept, soft), SoftMaskKind.Alpha) });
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
