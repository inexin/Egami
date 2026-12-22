using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

internal sealed partial class Renderer
{
    /// <summary>How many pixels of a layer an effect runs on count as one point of work.</summary>
    private const long PixelsPerWork = 16;

    /// <summary>
    /// Draws a layer through its first <paramref name="count"/> effects: the first of the list works on the layer's own pixels,
    /// each later one on what those before it gave. <paramref name="world"/> is the layer's transform where the effects work in
    /// the composition's space (shapes and text), and <see langword="null"/> where they work in the layer's (pictures and solids).
    /// </summary>
    private void DrawEffects(Canvas canvas, Layer layer, int count, double frame, Matrix3x2? world)
    {
        if (count == 0)
        {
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
        int saved = canvas.Save();
        switch (effect.Kind)
        {
            case EffectKind.Transform:
                {
                    Matrix3x2 matrix = TransformEffect(effect, frame);
                    float opacity = Math.Clamp(effect.Number(8, frame, 100) / 100, 0, 1);
                    if (opacity > 0 && IsFinite(matrix))
                    {
                        canvas.Concat(matrix);
                        if (opacity < 1)
                        {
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

                    List<Action<RasterOps>> steps = [];
                    for (int i = first; i < count; i++)
                    {
                        if (EffectFilters.Of(layer.Effects[i], frame, canvas.Matrix) is Action<RasterOps> step)
                        {
                            steps.Add(step);
                        }
                    }

                    if (steps.Count > 0)
                    {
                        RectF shown = canvas.LocalClipBounds;
                        double pixels = shown.Width * shown.Height * Math.Abs(canvas.Matrix.GetDeterminant());
                        Count(double.IsFinite(pixels) ? (long)Math.Min(pixels / PixelsPerWork, int.MaxValue) * steps.Count : 0);
                        canvas.SaveLayer(new LayerOptions
                        {
                            Filter = ops =>
                            {
                                foreach (Action<RasterOps> step in steps)
                                {
                                    step(ops);
                                }
                            },
                        });
                    }

                    DrawEffects(canvas, layer, first, frame, world);
                    break;
                }
        }

        canvas.RestoreToCount(saved);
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
        int saved = canvas.Save();
        if (world is Matrix3x2 matrix)
        {
            canvas.Concat(matrix);
        }

        RgbaF32 color = effect.Color(3, frame, 1);
        canvas.StrokePath(
            path,
            new Stroke(width) { Cap = LineCap.Round, Join = LineJoin.Round, Dash = gap > width ? new DashPattern([0.01f, gap]) : null },
            new SolidPaint(color with { A = opacity }));
        canvas.RestoreToCount(saved);
    }
}
