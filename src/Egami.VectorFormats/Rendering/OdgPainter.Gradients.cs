using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Rendering;

/// <summary>
/// ODF gradients (ODF 1.3 Part 3, 16.40.1, draw:gradient): linear and axial along the angle, radial and ellipsoid around the
/// centre, square and rectangular as nested rectangles; the border keeps the start colour over a share of the way, and a step
/// count draws bands.
/// </summary>
internal static partial class OdgPainter
{
    /// <summary>How many bands a smooth square or rectangular gradient is drawn with.</summary>
    private const int SmoothBands = 96;

    private static void FillGradient(Canvas canvas, Path path, OdgGradient gradient, RectF box, float opacity)
    {
        GradientStop[] stops = gradient.Steps > 1 ? Stepped(gradient.Stops, gradient.Steps) : gradient.Stops;
        float border = Math.Clamp(gradient.Border, 0, 0.999f);
        float angle = gradient.Angle * MathF.PI / 180;
        Vector2 centre = new(box.X + (gradient.CenterX * box.Width), box.Y + (gradient.CenterY * box.Height));
        switch (gradient.Style)
        {
            case "axial":
            case "linear":
                {
                    // An angle of 0 runs from the top down; the gradient turns counter-clockwise on the page.
                    Vector2 direction = new(MathF.Sin(angle), MathF.Cos(angle));
                    Vector2 middle = box.Center;
                    float half = (MathF.Abs(box.Width / 2 * direction.X) + MathF.Abs(box.Height / 2 * direction.Y));
                    if (!(half > 0))
                    {
                        canvas.FillPath(path, new SolidPaint(stops[0].Color) { Opacity = opacity });
                        return;
                    }

                    GradientStop[] placed = gradient.Style == "axial" ? Axial(stops, border) : Bordered(stops, border);
                    canvas.FillPath(path, new LinearGradient(middle - (direction * half), middle + (direction * half), placed) { Opacity = opacity });
                    return;
                }

            case "conical":
                {
                    // CorelDRAW's conical fountain: the first colour along the angle (counter-clockwise from the x axis), the
                    // last opposite it, the same both ways round.
                    GradientStop[] around = new GradientStop[stops.Length * 2];
                    for (int i = 0; i < stops.Length; i++)
                    {
                        around[i] = new GradientStop(stops[i].Offset / 2, stops[i].Color);
                        around[^(i + 1)] = new GradientStop(1 - (stops[i].Offset / 2), stops[i].Color);
                    }

                    float start = -gradient.Angle;
                    canvas.FillPath(path, new SweepGradient(centre, start, start + 360, around) { Opacity = opacity });
                    return;
                }

            case "radial":
                {
                    float radius = MathF.Sqrt((box.Width * box.Width) + (box.Height * box.Height)) / 2;
                    if (!(radius > 0))
                    {
                        return;
                    }

                    canvas.FillPath(path, new RadialGradient(centre, radius, Inward(stops, border)) { Opacity = opacity });
                    return;
                }

            case "ellipsoid":
                {
                    float rx = box.Width / 2 * MathF.Sqrt(2), ry = box.Height / 2 * MathF.Sqrt(2);
                    if (!(rx > 0 && ry > 0))
                    {
                        return;
                    }

                    canvas.FillPath(path, new RadialGradient(Vector2.Zero, 1, Inward(stops, border))
                    {
                        Opacity = opacity,
                        LocalMatrix = Matrix3x2.CreateScale(rx, ry) * Matrix3x2.CreateRotation(-angle) * Matrix3x2.CreateTranslation(centre),
                    });
                    return;
                }

            default:
                Banded(canvas, path, gradient, stops, box, centre, angle, border, opacity);
                return;
        }
    }

    /// <summary>A square or rectangular gradient: rectangles from the start colour outside to the end colour at the centre.</summary>
    private static void Banded(Canvas canvas, Path path, OdgGradient gradient, GradientStop[] stops, RectF box, Vector2 centre, float angle, float border, float opacity)
    {
        float hx = box.Width / 2, hy = box.Height / 2;
        if (gradient.Style == "square")
        {
            hx = hy = Math.Max(hx, hy);
        }

        // The turned rectangles must still cover the box, and so must rectangles about a centre away from the middle.
        float cos = MathF.Abs(MathF.Cos(angle)), sin = MathF.Abs(MathF.Sin(angle));
        (hx, hy) = ((hx * cos) + (hy * sin), (hx * sin) + (hy * cos));
        hx += MathF.Abs(centre.X - box.Center.X);
        hy += MathF.Abs(centre.Y - box.Center.Y);
        if (!(hx > 0 && hy > 0))
        {
            return;
        }

        int bands = gradient.Steps > 1 ? gradient.Steps : SmoothBands;
        int count = canvas.Save();
        try
        {
            canvas.ClipPath(path);
            if (opacity < 1)
            {
                canvas.SaveLayer(opacity);
            }

            canvas.FillPath(path, new SolidPaint(stops[0].Color));
            canvas.Concat(Matrix3x2.CreateRotation(-angle, centre));
            for (int i = 0; i < bands; i++)
            {
                float t = (float)i / bands;
                float scale = (1 - border) * (1 - t);
                RgbaF32 color = gradient.Steps > 1 ? Sample(stops, (i + 0.5f) / bands) : Sample(stops, t);
                canvas.FillRect(new RectF(centre.X - (hx * scale), centre.Y - (hy * scale), 2 * hx * scale, 2 * hy * scale), new SolidPaint(color));
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>Stops moved so the start colour holds over the border share, then runs to the end.</summary>
    private static GradientStop[] Bordered(GradientStop[] stops, float border)
    {
        if (border <= 0)
        {
            return stops;
        }

        GradientStop[] placed = new GradientStop[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            placed[i] = new GradientStop(Math.Clamp(border + (stops[i].Offset * (1 - border)), 0, 1), stops[i].Color);
        }

        return placed;
    }

    /// <summary>An axial gradient's stops: the start colour at both ends, the end colour along the middle.</summary>
    private static GradientStop[] Axial(GradientStop[] stops, float border)
    {
        GradientStop[] placed = new GradientStop[stops.Length * 2];
        for (int i = 0; i < stops.Length; i++)
        {
            float offset = Math.Clamp((border + (stops[i].Offset * (1 - border))) / 2, 0, 0.5f);
            placed[i] = new GradientStop(offset, stops[i].Color);
            placed[^(i + 1)] = new GradientStop(1 - offset, stops[i].Color);
        }

        return placed;
    }

    /// <summary>A radial gradient's stops from its centre: the end colour at the centre, the start colour from the border out.</summary>
    private static GradientStop[] Inward(GradientStop[] stops, float border)
    {
        GradientStop[] placed = new GradientStop[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            GradientStop stop = stops[stops.Length - 1 - i];
            placed[i] = new GradientStop(Math.Clamp((1 - border) * (1 - stop.Offset), 0, 1), stop.Color);
        }

        return placed;
    }

    /// <summary>Stops for a gradient drawn in bands: each band one colour, the first the start colour and the last the end colour.</summary>
    private static GradientStop[] Stepped(GradientStop[] stops, int steps)
    {
        GradientStop[] placed = new GradientStop[steps * 2];
        for (int k = 0; k < steps; k++)
        {
            RgbaF32 color = Sample(stops, steps == 1 ? 0 : (float)k / (steps - 1));
            placed[2 * k] = new GradientStop((float)k / steps, color);
            placed[(2 * k) + 1] = new GradientStop((float)(k + 1) / steps, color);
        }

        return placed;
    }

    /// <summary>The colour a gradient's stops give at <paramref name="t"/>.</summary>
    private static RgbaF32 Sample(GradientStop[] stops, float t)
    {
        if (t <= stops[0].Offset)
        {
            return stops[0].Color;
        }

        for (int i = 1; i < stops.Length; i++)
        {
            if (t <= stops[i].Offset)
            {
                GradientStop a = stops[i - 1], b = stops[i];
                float span = b.Offset - a.Offset;
                float f = span > 0 ? (t - a.Offset) / span : 1;
                return new RgbaF32(
                    a.Color.R + ((b.Color.R - a.Color.R) * f),
                    a.Color.G + ((b.Color.G - a.Color.G) * f),
                    a.Color.B + ((b.Color.B - a.Color.B) * f),
                    a.Color.A + ((b.Color.A - a.Color.A) * f));
            }
        }

        return stops[^1].Color;
    }
}
