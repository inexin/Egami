using System.Numerics;

namespace Egami.VectorFormats.Lottie;

// The specification (1.0.1) has no text; the range selector's shapes follow lottie-web (MIT, see THIRD-PARTY-NOTICES.md).

/// <summary>How one letter looks at one moment.</summary>
internal struct LetterLook
{
    public Matrix3x2 Matrix;
    public float Opacity;
    public Vector3? Fill;
    public Vector3? Stroke;
    public float StrokeWidth;
}

/// <summary>Where a text's letters stand and how its animators change them, at one frame.</summary>
internal static class TextAnimation
{
    public static LetterLook[] At(TextData data, TextDocument document, TextSetting setting, double frame)
    {
        TextLetter[] letters = setting.Letters;
        LetterLook[] looks = new LetterLook[letters.Length];
        float[][] amounts = new float[data.Animators.Length][];
        for (int j = 0; j < amounts.Length; j++)
        {
            amounts[j] = Amounts(data.Animators[j].Selector, letters, frame);
        }

        // Tracking that animators add moves the letters along, and the line about its justification.
        float[] extra = new float[letters.Length];
        float[] added = new float[setting.LineWidths.Length];
        for (int i = 0; i < letters.Length; i++)
        {
            float tracking = 0;
            for (int j = 0; j < data.Animators.Length; j++)
            {
                if (data.Animators[j].Tracking is Animatable t)
                {
                    tracking += t.Scalar(frame) * amounts[j][i];
                }
            }

            int line = letters[i].Line;
            extra[i] = added[line];
            added[line] += tracking;
            if (i == 0 || letters[i - 1].Line != line)
            {
                added[line] = tracking;
                extra[i] = 0;
            }
        }

        Vector2 align = data.Alignment.Vector(frame);
        float[] groupStart = new float[letters.Length], groupWidth = new float[letters.Length];
        Group(data.Grouping, letters, groupStart, groupWidth);
        float widest = 0;
        foreach (float width in setting.LineWidths)
        {
            widest = Math.Max(widest, width);
        }

        for (int i = 0; i < letters.Length; i++)
        {
            TextLetter letter = letters[i];
            LetterLook look = new() { Opacity = 1, Fill = document.Fill, Stroke = document.Stroke, StrokeWidth = document.StrokeWidth };
            Vector2 anchor = default, position = default, scale = Vector2.One;
            Matrix3x2 turn = Matrix3x2.Identity;
            for (int j = 0; j < data.Animators.Length; j++)
            {
                TextAnimator animator = data.Animators[j];
                float m = amounts[j][i];
                anchor += (animator.Anchor?.Vector(frame) ?? default) * m;
                position += (animator.Position?.Vector(frame) ?? default) * m;
                if (animator.Scale is Animatable s)
                {
                    scale *= Vector2.One + (((s.Vector(frame, new Vector2(100, 100)) / 100) - Vector2.One) * m);
                }

                float skew = (animator.Skew?.Scalar(frame) ?? 0) * m * (MathF.PI / 180);
                if (skew != 0)
                {
                    turn *= Transform.Skewing(skew, (animator.SkewAxis?.Scalar(frame) ?? 0) * m * (MathF.PI / 180));
                }

                turn *= Matrix3x2.CreateRotation((animator.Rotation?.Scalar(frame) ?? 0) * m * (MathF.PI / 180));
                if (animator.Opacity is Animatable o)
                {
                    look.Opacity += ((o.Scalar(frame, 100) / 100) - look.Opacity) * Math.Clamp(m, 0, 1);
                }

                look.Fill = Recolor(look.Fill, animator.Fill, frame, m);
                look.Stroke = Recolor(look.Stroke, animator.Stroke, frame, m);
                look.StrokeWidth += (animator.StrokeWidth?.Scalar(frame) ?? 0) * m;
                if (look.Fill is Vector3 fill && (animator.Hue ?? animator.Saturation ?? animator.Brightness) is not null)
                {
                    look.Fill = Shift(fill, (animator.Hue?.Scalar(frame) ?? 0) * m, (animator.Saturation?.Scalar(frame) ?? 0) * m / 100, (animator.Brightness?.Scalar(frame) ?? 0) * m / 100);
                }
            }

            int line = letter.Line;
            float lineWidth = setting.LineWidths[line];
            float free = (document.BoxSize?.X ?? widest) - lineWidth;
            float from = document.BoxSize is null ? -widest : 0;
            float shift = document.Justify switch
            {
                1 => from + free - added[line],
                2 => (from / 2) + (free / 2) - (added[line] / 2),
                _ => 0,
            };
            Vector2 pen = new(letter.X + extra[i] + shift, (line * document.LineHeight) - document.BaselineShift);
            if (document.BoxSize is not null)
            {
                pen += document.BoxPosition + new Vector2(0, setting.Ascent);
            }

            // Letters turn and scale about the middle of their group's baseline, moved by the alignment.
            Vector2 about = new(
                groupStart[i] + (groupWidth[i] / 2) - letter.X + (align.X * groupWidth[i] / 200),
                align.Y * document.Size * 1.2f * 0.714f / 100);
            look.Matrix = Matrix3x2.CreateTranslation(-about - anchor) * Matrix3x2.CreateScale(scale) * turn * Matrix3x2.CreateTranslation(position + about + pen);
            looks[i] = look;
        }

        return looks;
    }

    private static Vector3? Recolor(Vector3? color, Animatable? to, double frame, float amount)
    {
        if (color is not Vector3 from || to is null)
        {
            return color;
        }

        Span<float> value = [0, 0, 0];
        to.Evaluate(frame, value);
        return Vector3.Clamp(Vector3.Lerp(from, new Vector3(value[0], value[1], value[2]), amount), Vector3.Zero, Vector3.One);
    }

    // Turns the hue by degrees and adds to the saturation and the brightness.
    private static Vector3 Shift(Vector3 color, float hue, float saturation, float brightness)
    {
        float max = MathF.Max(color.X, MathF.Max(color.Y, color.Z)), min = MathF.Min(color.X, MathF.Min(color.Y, color.Z)), span = max - min;
        float h = span == 0 ? 0
            : max == color.X ? (color.Y - color.Z) / span
            : max == color.Y ? ((color.Z - color.X) / span) + 2
            : ((color.X - color.Y) / span) + 4;
        float s = max == 0 ? 0 : span / max;
        h = (h / 6) + (hue / 360);
        h -= MathF.Floor(h);
        s = Math.Clamp(s + saturation, 0, 1);
        float v = Math.Clamp(max + brightness, 0, 1);
        float Channel(float n)
        {
            float k = (n + (h * 6)) % 6;
            return v - (v * s * Math.Clamp(MathF.Min(k, 4 - k), 0, 1));
        }

        return new Vector3(Channel(5), Channel(3), Channel(1));
    }

    // Where each letter's group starts and how wide it is, along the line.
    private static void Group(int grouping, TextLetter[] letters, float[] start, float[] width)
    {
        int first = 0;
        for (int i = 0; i < letters.Length; i++)
        {
            bool ends = grouping switch
            {
                2 => letters[i].IsSpace || i + 1 == letters.Length || letters[i + 1].IsSpace || letters[i + 1].Line != letters[i].Line,
                3 or 4 => i + 1 == letters.Length || letters[i + 1].Line != letters[i].Line,
                _ => true,
            };
            if (!ends)
            {
                continue;
            }

            float left = float.MaxValue, right = float.MinValue;
            for (int k = first; k <= i; k++)
            {
                left = MathF.Min(left, letters[k].X);
                right = MathF.Max(right, letters[k].X + letters[k].Advance);
            }

            for (int k = first; k <= i; k++)
            {
                start[k] = left;
                width[k] = right - left;
            }

            first = i + 1;
        }
    }

    // How much of its animator each letter takes, by the range selector.
    private static float[] Amounts(TextSelector selector, TextLetter[] letters, double frame)
    {
        int[] unit = new int[letters.Length];
        int units = 0;
        for (int i = 0; i < letters.Length; i++)
        {
            unit[i] = units;
            bool lineEnd = i + 1 == letters.Length || letters[i + 1].Line != letters[i].Line;
            bool ends = selector.Based switch
            {
                2 => !letters[i].IsSpace,
                3 => !letters[i].IsSpace && (lineEnd || letters[i + 1].IsSpace),
                4 => lineEnd,
                _ => true,
            };
            units += ends ? 1 : 0;
        }

        if (selector.Random && units > 1)
        {
            // One order for every frame and run.
            int[] order = [.. Enumerable.Range(0, units)];
            new Random(units).Shuffle(order);
            for (int i = 0; i < unit.Length; i++)
            {
                unit[i] = order[Math.Min(unit[i], units - 1)];
            }
        }

        float divisor = selector.ByIndex ? 1 : 100f / Math.Max(1, units);
        float offset = selector.Offset.Scalar(frame) / divisor;
        float s = (selector.Start.Scalar(frame) / divisor) + offset;
        float e = (selector.End is Animatable end ? end.Scalar(frame) / divisor : units) + offset;
        if (s > e)
        {
            (s, e) = (e, s);
        }

        float high = selector.EaseHigh.Scalar(frame) / 100, low = selector.EaseLow.Scalar(frame) / 100;
        Easing? easing = high == 0 && low == 0 ? null : new Easing(Math.Max(low, 0), Math.Max(-low, 0), 1 - Math.Max(high, 0), 1 + Math.Min(high, 0));
        float smooth = Math.Max(1e-8f, selector.Smoothness.Scalar(frame, 100) / 100);
        float amount = selector.Amount.Scalar(frame, 100) / 100;

        float[] result = new float[letters.Length];
        for (int i = 0; i < letters.Length; i++)
        {
            float mult = Weight(selector.Shape, unit[i], s, e);
            if (easing is Easing curve)
            {
                mult = curve.At(mult);
            }

            if (smooth != 1)
            {
                mult = Math.Clamp((mult - (0.5f - (smooth * 0.5f))) / smooth, 0, 1);
            }

            result[i] = float.IsFinite(mult * amount) ? mult * amount : 0;
        }

        return result;
    }

    private static float Weight(int shape, float index, float s, float e)
    {
        float span = e - s;
        float ramp = span == 0 ? (index >= e ? 1 : 0) : Math.Clamp((0.5f + index - s) / span, 0, 1);
        switch (shape)
        {
            case 2:
                return ramp;
            case 3:
                return 1 - ramp;
            case 4:
                return span == 0 ? 0 : ramp < 0.5f ? ramp * 2 : 2 - (ramp * 2);
            case 5:
            case 6:
                {
                    if (span == 0)
                    {
                        return 0;
                    }

                    float at = Math.Clamp(index + 0.5f - s, 0, span);
                    if (shape == 6)
                    {
                        return (1 + MathF.Cos(MathF.PI + (MathF.Tau * at / span))) / 2;
                    }

                    float x = at - (span / 2), half = span / 2;
                    return MathF.Sqrt(Math.Max(0, 1 - (x * x / (half * half))));
                }

            default:
                if (index < MathF.Floor(s))
                {
                    return 0;
                }

                return Math.Clamp(index - s < 0 ? MathF.Min(e, 1) - (s - index) : e - index, 0, 1);
        }
    }
}
