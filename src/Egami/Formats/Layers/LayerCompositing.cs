using Egami.Pixels;

namespace Egami.Formats.Layers;

/// <summary>A layer mode as an editor composites it, beyond what <see cref="Operations.BlendMode"/> says.</summary>
internal enum LayerMode
{
    Normal,
    Dissolve,
    Behind,
    Multiply,
    Screen,
    Overlay,
    Difference,
    Addition,
    Subtract,
    Darken,
    Lighten,
    HsvHue,
    HsvSaturation,
    HslColor,
    HsvValue,
    Divide,
    Dodge,
    Burn,
    HardLight,
    SoftLight,
    GrainExtract,
    GrainMerge,
    ColorErase,
    LchHue,
    LchChroma,
    LchColor,
    LchLightness,
    VividLight,
    PinLight,
    LinearLight,
    HardMix,
    Exclusion,
    LinearBurn,
    LumaDarken,
    LumaLighten,
    Luminance,
    Erase,
    Merge,
    Split,
    Reflect,
    Glow,
    Negation,
    Xor,
}

/// <summary>Where a layer's coverage and its backdrop's end up.</summary>
internal enum CompositeMode
{
    /// <summary>Source over: both show.</summary>
    Union,

    /// <summary>Only where the backdrop is; its coverage stays.</summary>
    ClipToBackdrop,

    /// <summary>Only where the layer is; the layer's coverage becomes the result's.</summary>
    ClipToLayer,

    /// <summary>Only where both are.</summary>
    Intersection,
}

/// <summary>The space values are blended or composited in.</summary>
internal enum BlendSpace
{
    /// <summary>Linear light.</summary>
    Linear,

    /// <summary>The values as the document stores them.</summary>
    Stored,

    /// <summary>CIELAB, D50.</summary>
    Lab,

    /// <summary>sRGB encoding.</summary>
    Perceptual,
}

/// <summary>
/// How one layer composites onto its backdrop when the editor that wrote it does more than the W3C model on stored values.
/// </summary>
/// <param name="Mode">The layer mode.</param>
/// <param name="Composite">Where coverage ends up.</param>
/// <param name="Blend">The space the mode's function works in.</param>
/// <param name="CompositeIn">The space layer and backdrop are averaged in.</param>
/// <param name="Legacy">Whether the mode is one of GIMP 2.8's, whose clip to backdrop weighs the two coverages.</param>
internal sealed record LayerCompositing(LayerMode Mode, CompositeMode Composite, BlendSpace Blend, BlendSpace CompositeIn, bool Legacy = false)
{
    /// <summary>
    /// Gets whether modes that can leave 0 to 1 (addition, subtract, the dodges and burns, the grain modes) keep what they
    /// reach until it has been composited, as GIMP's current modes do.
    /// </summary>
    public bool Unclamped { get; init; }

    /// <summary>Gets whether the result differs from the backdrop where the layer is transparent.</summary>
    public bool Unbounded => Composite is CompositeMode.ClipToLayer or CompositeMode.Intersection;

    /// <summary>
    /// Returns how this layer composites as the lowest one drawn: editors give any mode but Dissolve no effect there, as there
    /// is nothing under it to blend with.
    /// </summary>
    public LayerCompositing Lowest() => Mode == LayerMode.Dissolve ? this : new(LayerMode.Normal, CompositeMode.Union, Blend, CompositeIn);
}

/// <summary>
/// The per-pixel arithmetic of <see cref="LayerCompositing"/>, written from GIMP's documents (XCF, compositing and layer
/// modes), Jens Gruschel's "Blend Modes" article (Reflect, Glow, Negation, Xor) and the Porter–Duff and W3C compositing models. Canvases hold premultiplied values in the document's own encoding.
/// </summary>
internal static class LayerComposite
{
    private const int TableSize = 4096;

    private static float[]? s_toLinear;
    private static float[]? s_toEncoded;

    /// <summary>
    /// Moves a row of premultiplied <paramref name="before"/> pixels toward <paramref name="after"/> by
    /// <paramref name="weights"/>, mixing in <paramref name="space"/>.
    /// </summary>
    public static void MixRow(BlendSpace space, ReadOnlySpan<float> after, Span<float> before, ReadOnlySpan<float> weights, bool linear)
    {
        BlendSpace stored = linear ? BlendSpace.Linear : BlendSpace.Perceptual;
        space = space == BlendSpace.Stored ? stored : space;
        for (int i = 0; i < weights.Length; i++)
        {
            float t = weights[i];
            int at = 4 * i;
            if (t <= 0)
            {
                continue;
            }

            float a = before[at + 3], b = after[at + 3];
            float alpha = a + ((b - a) * t);
            Color from = a > 0 ? Convert(new Color(before[at] / a, before[at + 1] / a, before[at + 2] / a), stored, space) * a : default;
            Color to = b > 0 ? Convert(new Color(after[at] / b, after[at + 1] / b, after[at + 2] / b), stored, space) * b : default;
            Color mixed = alpha > 0 ? Convert((from + ((to - from) * t)) / alpha, space, stored) * alpha : default;
            (before[at], before[at + 1], before[at + 2], before[at + 3]) = (mixed.R, mixed.G, mixed.B, alpha);
        }
    }

    /// <summary>Composites a row of premultiplied <paramref name="source"/> pixels onto <paramref name="destination"/>.</summary>
    /// <param name="compositing">The layer's mode and spaces.</param>
    /// <param name="source">The layer's pixels, four values each.</param>
    /// <param name="destination">The backdrop, four values each.</param>
    /// <param name="opacity">The layer's opacity.</param>
    /// <param name="linear">Whether the document stores linear light.</param>
    /// <param name="clamp">Whether the document's values stop at 0 and 1.</param>
    /// <param name="x">The canvas column of the first pixel.</param>
    /// <param name="y">The canvas row.</param>
    public static void BlendRow(LayerCompositing compositing, ReadOnlySpan<float> source, Span<float> destination, float opacity, bool linear, bool clamp, int x, int y)
    {
        BlendSpace stored = linear ? BlendSpace.Linear : BlendSpace.Perceptual;
        BlendSpace blend = compositing.Blend == BlendSpace.Stored ? stored : compositing.Blend;
        BlendSpace composite = compositing.CompositeIn == BlendSpace.Stored ? stored : compositing.CompositeIn;
        LayerMode mode = compositing.Mode;
        clamp |= compositing.Legacy;
        for (int i = 0; i + 3 < source.Length; i += 4, x++)
        {
            float coverage = source[i + 3];
            float a = coverage * opacity, b = destination[i + 3];
            if (a <= 0 && !compositing.Unbounded)
            {
                continue;
            }

            Color cs = coverage > 0 ? new Color(source[i] / coverage, source[i + 1] / coverage, source[i + 2] / coverage) : default;
            Color cb = b > 0 ? new Color(destination[i] / b, destination[i + 1] / b, destination[i + 2] / b) : default;
            Color under = Convert(cb, stored, composite), over = Convert(cs, stored, composite);
            float alpha;
            Color result;
            switch (mode)
            {
                case LayerMode.Dissolve:
                    if (Noise(x, y) >= a)
                    {
                        continue;
                    }

                    (alpha, result) = (1, over);
                    break;

                case LayerMode.Behind:
                    alpha = b + (a * (1 - b));
                    result = alpha > 0 ? ((under * b) + (over * (a * (1 - b)))) / alpha : default;
                    break;

                case LayerMode.Erase:
                    (alpha, result) = (b * (1 - a), under);
                    break;

                case LayerMode.Split:
                    (alpha, result) = (Math.Max(b - a, 0), under);
                    break;

                case LayerMode.Merge:
                    alpha = Math.Min(a + b, 1);
                    result = alpha > 0 ? ((over * a) + (under * Math.Min(b, 1 - a))) / alpha : default;
                    break;

                case LayerMode.ColorErase:
                    {
                        (Color erased, float kept) = EraseColor(Convert(cb, stored, blend), Convert(cs, stored, blend));
                        alpha = b * (1 - (a * (1 - kept)));

                        // The current mode erases that much of the layer's coverage; GIMP 2.8's blends toward what is left.
                        result = compositing.Legacy ? under + ((Convert(erased, blend, composite) - under) * a)
                            : alpha > 0 ? ((under * (1 - a)) + (Convert(erased, blend, composite) * (a * kept))) * (b / alpha) : default;
                        break;
                    }

                default:
                    {
                        Color blended = mode switch
                        {
                            LayerMode.Normal => over,
                            LayerMode.LchHue or LayerMode.LchChroma or LayerMode.LchColor or LayerMode.LchLightness =>
                                Convert(Lch(mode, Convert(cb, stored, BlendSpace.Lab), Convert(cs, stored, BlendSpace.Lab)), BlendSpace.Lab, composite),
                            LayerMode.Luminance => Convert(Luminance(Convert(cb, stored, BlendSpace.Linear), Convert(cs, stored, BlendSpace.Linear)), BlendSpace.Linear, composite),
                            _ when blend == BlendSpace.Lab =>
                                Convert(Mix(mode, Convert(cb, stored, blend) * 100, Convert(cs, stored, blend) * 100, false, false) * 0.01f, blend, composite),
                            _ => Convert(Mix(mode, Convert(cb, stored, blend), Convert(cs, stored, blend), clamp, compositing.Unclamped), blend, composite),
                        };

                        if (compositing.Legacy && compositing.Composite == CompositeMode.ClipToBackdrop && mode != LayerMode.Normal)
                        {
                            // GIMP 2.8: the backdrop keeps its coverage, and the mode's color counts by the lesser of the two.
                            float lesser = Math.Min(a, b);
                            if (lesser <= 0)
                            {
                                continue;
                            }

                            float k = lesser / (1 - ((1 - b) * (1 - lesser)));
                            (alpha, result) = (b, under + ((blended - under) * k));
                            break;
                        }

                        switch (compositing.Composite)
                        {
                            case CompositeMode.ClipToBackdrop:
                                (alpha, result) = (b, under + ((blended - under) * a));
                                break;
                            case CompositeMode.ClipToLayer:
                                (alpha, result) = (a, over + ((blended - over) * b));
                                break;
                            case CompositeMode.Intersection:
                                (alpha, result) = (a * b, blended);
                                break;
                            default:
                                alpha = a + (b * (1 - a));
                                result = alpha > 0 ? ((over * (a * (1 - b))) + (blended * (a * b)) + (under * ((1 - a) * b))) / alpha : default;
                                break;
                        }

                        break;
                    }
            }

            Color output = Convert(result, composite, stored);
            destination[i] = output.R * alpha;
            destination[i + 1] = output.G * alpha;
            destination[i + 2] = output.B * alpha;
            destination[i + 3] = alpha;
        }
    }

    /// <summary>Returns a mode's color from the backdrop's and the layer's, channel by channel or in HSV or HSL.</summary>
    private static Color Mix(LayerMode mode, Color b, Color s, bool clamp, bool unclamped)
    {
        if (unclamped)
        {
            clamp &= mode is not (LayerMode.Addition or LayerMode.Subtract or LayerMode.LinearBurn or LayerMode.LinearLight
                or LayerMode.GrainExtract or LayerMode.GrainMerge);
            switch (mode)
            {
                case LayerMode.Divide:
                    return new(Ratio(b.R, s.R), Ratio(b.G, s.G), Ratio(b.B, s.B));
                case LayerMode.Dodge:
                    return new(Ratio(b.R, 1 - s.R), Ratio(b.G, 1 - s.G), Ratio(b.B, 1 - s.B));
                case LayerMode.Burn:
                    return new(1 - Ratio(1 - b.R, s.R), 1 - Ratio(1 - b.G, s.G), 1 - Ratio(1 - b.B, s.B));
                default:
                    break;
            }
        }

        Color result = mode switch
        {
            LayerMode.Multiply => new(b.R * s.R, b.G * s.G, b.B * s.B),
            LayerMode.Screen => new(Screen(b.R, s.R), Screen(b.G, s.G), Screen(b.B, s.B)),
            LayerMode.Overlay => new(Overlay(b.R, s.R), Overlay(b.G, s.G), Overlay(b.B, s.B)),
            LayerMode.Difference => new(MathF.Abs(b.R - s.R), MathF.Abs(b.G - s.G), MathF.Abs(b.B - s.B)),
            LayerMode.Addition => new(b.R + s.R, b.G + s.G, b.B + s.B),
            LayerMode.Subtract => new(b.R - s.R, b.G - s.G, b.B - s.B),
            LayerMode.Darken => new(Math.Min(b.R, s.R), Math.Min(b.G, s.G), Math.Min(b.B, s.B)),
            LayerMode.Lighten => new(Math.Max(b.R, s.R), Math.Max(b.G, s.G), Math.Max(b.B, s.B)),
            LayerMode.Divide => new(Quotient(b.R, s.R), Quotient(b.G, s.G), Quotient(b.B, s.B)),
            LayerMode.Dodge => new(Quotient(b.R, 1 - s.R), Quotient(b.G, 1 - s.G), Quotient(b.B, 1 - s.B)),
            LayerMode.Burn => new(1 - Quotient(1 - b.R, s.R), 1 - Quotient(1 - b.G, s.G), 1 - Quotient(1 - b.B, s.B)),
            LayerMode.HardLight => new(Overlay(s.R, b.R), Overlay(s.G, b.G), Overlay(s.B, b.B)),
            LayerMode.SoftLight => new(Soft(b.R, s.R), Soft(b.G, s.G), Soft(b.B, s.B)),
            LayerMode.GrainExtract => new(b.R - s.R + 0.5f, b.G - s.G + 0.5f, b.B - s.B + 0.5f),
            LayerMode.GrainMerge => new(b.R + s.R - 0.5f, b.G + s.G - 0.5f, b.B + s.B - 0.5f),
            LayerMode.VividLight => new(Vivid(b.R, s.R), Vivid(b.G, s.G), Vivid(b.B, s.B)),
            LayerMode.PinLight => new(Pin(b.R, s.R), Pin(b.G, s.G), Pin(b.B, s.B)),
            LayerMode.LinearLight => new(b.R + (2 * s.R) - 1, b.G + (2 * s.G) - 1, b.B + (2 * s.B) - 1),
            LayerMode.HardMix => new(HardMix(b.R, s.R), HardMix(b.G, s.G), HardMix(b.B, s.B)),
            LayerMode.Exclusion => new(b.R + s.R - (2 * b.R * s.R), b.G + s.G - (2 * b.G * s.G), b.B + s.B - (2 * b.B * s.B)),
            LayerMode.LinearBurn => new(b.R + s.R - 1, b.G + s.G - 1, b.B + s.B - 1),
            LayerMode.LumaDarken => LinearLuminance(s) < LinearLuminance(b) ? s : b,
            LayerMode.LumaLighten => LinearLuminance(s) > LinearLuminance(b) ? s : b,
            LayerMode.HsvHue => HsvHue(b, s),
            LayerMode.HsvSaturation => HsvSaturation(b, s),
            LayerMode.HsvValue => HsvValue(b, s),
            LayerMode.HslColor => HslColor(b, s),
            LayerMode.Reflect => new(Reflect(b.R, s.R), Reflect(b.G, s.G), Reflect(b.B, s.B)),
            LayerMode.Glow => new(Reflect(s.R, b.R), Reflect(s.G, b.G), Reflect(s.B, b.B)),
            LayerMode.Negation => new(1 - MathF.Abs(1 - b.R - s.R), 1 - MathF.Abs(1 - b.G - s.G), 1 - MathF.Abs(1 - b.B - s.B)),
            LayerMode.Xor => new(Xor(b.R, s.R), Xor(b.G, s.G), Xor(b.B, s.B)),
            _ => s,
        };

        return clamp ? new(Math.Clamp(result.R, 0, 1), Math.Clamp(result.G, 0, 1), Math.Clamp(result.B, 0, 1)) : result;
    }

    private static float Screen(float b, float s) => 1 - ((1 - b) * (1 - s));

    private static float Overlay(float b, float s) => b < 0.5f ? 2 * b * s : 1 - (2 * (1 - b) * (1 - s));

    private static float Soft(float b, float s) => ((1 - b) * b * s) + (b * Screen(b, s));

    /// <summary>a / b within 0 to 1, where dividing by 0 gives 1, and 0 / 0 gives 0.</summary>
    private static float Quotient(float a, float b) => b > 0 ? Math.Clamp(a / b, 0, 1) : a > 0 ? 1 : 0;

    /// <summary>a / b as far as it goes; dividing by nothing gives far past 1, and 0 / 0 gives 0.</summary>
    private static float Ratio(float a, float b) => Math.Abs(b) > 1e-6f ? a / b : a > 1e-6f ? 1e6f : 0;

    /// <summary>White where the two add up to 1, with room for what premultiplying rounded off.</summary>
    private static float HardMix(float b, float s) => b + s >= 1 - 1e-5f ? 1 : 0;

    private static float Vivid(float b, float s) => s <= 0.5f ? 1 - Quotient(1 - b, 2 * s) : Quotient(b, 2 * (1 - s));

    private static float Pin(float b, float s) => s > 0.5f ? Math.Max(b, 2 * (s - 0.5f)) : Math.Min(b, 2 * s);

    /// <summary>The square of <paramref name="b"/> over what <paramref name="s"/> lacks of 1; white where it lacks nothing.</summary>
    private static float Reflect(float b, float s) => s >= 1 ? 1 : Math.Min(1, b * b / (1 - s));

    /// <summary>The bits that differ between the two 8-bit values.</summary>
    private static float Xor(float b, float s) => ((int)((Math.Clamp(b, 0, 1) * 255) + 0.5f) ^ (int)((Math.Clamp(s, 0, 1) * 255) + 0.5f)) / 255f;

    private static float Luma(Color c) => (0.2126f * c.R) + (0.7152f * c.G) + (0.0722f * c.B);

    /// <summary>The layer's hue with the backdrop's saturation and value; a gray layer has no hue to give.</summary>
    private static Color HsvHue(Color b, Color s)
    {
        float max = Max(s), min = Min(s);
        return max <= min ? b : FromHsv(Hue(s, max, max - min), Saturation(b), Max(b));
    }

    private static Color HsvSaturation(Color b, Color s)
    {
        float max = Max(b), delta = max - Min(b);
        return FromHsv(delta > 0 ? Hue(b, max, delta) : 0, Saturation(s), max);
    }

    private static Color HsvValue(Color b, Color s)
    {
        float max = Max(b), delta = max - Min(b);
        return FromHsv(delta > 0 ? Hue(b, max, delta) : 0, Saturation(b), Max(s));
    }

    /// <summary>The layer's hue and HSL saturation with the backdrop's lightness.</summary>
    private static Color HslColor(Color b, Color s)
    {
        float max = Max(s), min = Min(s), delta = max - min;
        float lightness = (Max(b) + Min(b)) / 2, own = (max + min) / 2;
        float room = 1 - MathF.Abs((2 * own) - 1);
        float saturation = delta > 0 && room > 0 ? delta / room : 0;
        float chroma = saturation * (1 - MathF.Abs((2 * lightness) - 1));
        float hue = delta > 0 ? Hue(s, max, delta) : 0;
        return FromChroma(hue, chroma, lightness - (chroma / 2));
    }

    private static float Max(Color c) => Math.Max(c.R, Math.Max(c.G, c.B));

    private static float Min(Color c) => Math.Min(c.R, Math.Min(c.G, c.B));

    private static float Saturation(Color c)
    {
        float max = Max(c);
        return max > 0 ? (max - Min(c)) / max : 0;
    }

    /// <summary>The hue in sixths of a turn, of a color whose channels differ.</summary>
    private static float Hue(Color c, float max, float delta)
    {
        float h = max <= c.R ? (c.G - c.B) / delta : max <= c.G ? 2 + ((c.B - c.R) / delta) : 4 + ((c.R - c.G) / delta);
        return h < 0 ? h + 6 : h;
    }

    private static Color FromHsv(float hue, float saturation, float value)
    {
        float chroma = value * saturation;
        return FromChroma(hue, chroma, value - chroma);
    }

    private static Color FromChroma(float hue, float chroma, float least)
    {
        float x = chroma * (1 - MathF.Abs((hue % 2) - 1));
        (float r, float g, float b) = (int)hue switch
        {
            0 => (chroma, x, 0f),
            1 => (x, chroma, 0f),
            2 => (0f, chroma, x),
            3 => (0f, x, chroma),
            4 => (x, 0f, chroma),
            _ => (chroma, 0f, x),
        };
        return new(r + least, g + least, b + least);
    }

    /// <summary>The LCh modes, on Lab values: hue and chroma are the angle and length of a and b.</summary>
    private static Color Lch(LayerMode mode, Color b, Color s)
    {
        float cb = MathF.Sqrt((b.G * b.G) + (b.B * b.B)), cs = MathF.Sqrt((s.G * s.G) + (s.B * s.B));
        switch (mode)
        {
            case LayerMode.LchLightness:
                return new(s.R, b.G, b.B);
            case LayerMode.LchColor:
                return new(b.R, s.G, s.B);
            case LayerMode.LchHue:
                // A gray layer has no hue to give.
                return cs > 1e-4f ? new(b.R, s.G * cb / cs, s.B * cb / cs) : b;
            default:
                return cb > 1e-4f ? new(b.R, b.G * cs / cb, b.B * cs / cb) : b;
        }
    }

    /// <summary>The backdrop's color at the layer's luminance, on linear values.</summary>
    private static Color Luminance(Color b, Color s)
    {
        float under = LinearLuminance(b), over = LinearLuminance(s);
        return under > 1e-6f ? b * (over / under) : new(over, over, over);
    }

    private static float LinearLuminance(Color c) => (0.2225045f * c.R) + (0.7168786f * c.G) + (0.0606169f * c.B);

    /// <summary>Takes <paramref name="key"/> out of a color: returns what is left and how much of the coverage stays.</summary>
    private static (Color Left, float Kept) EraseColor(Color c, Color key)
    {
        static float Needed(float c, float k) => c > k ? (k < 1 ? (c - k) / (1 - k) : 1) : c < k ? (k > 0 ? (k - c) / k : 1) : 0;
        float kept = Math.Clamp(Math.Max(Needed(c.R, key.R), Math.Max(Needed(c.G, key.G), Needed(c.B, key.B))), 0, 1);
        return kept > 0 ? (((c - key) / kept) + key, kept) : (c, 0);
    }

    /// <summary>Returns a fixed pseudo-random value in 0 to 1 for a canvas position, for Dissolve.</summary>
    private static float Noise(int x, int y)
    {
        uint h = unchecked(((uint)x * 0x8DA6B343u) ^ ((uint)y * 0xD8163841u));
        h = unchecked((h ^ (h >> 13)) * 0x5BD1E995u);
        return (h ^ (h >> 15)) >> 8 is var bits ? bits / 16777216f : 0;
    }

    private static Color Convert(Color c, BlendSpace from, BlendSpace to)
    {
        if (from == to)
        {
            return c;
        }

        Color linear = from switch
        {
            BlendSpace.Perceptual => new(ToLinear(c.R), ToLinear(c.G), ToLinear(c.B)),
            BlendSpace.Lab => FromLab(c),
            _ => c,
        };

        return to switch
        {
            BlendSpace.Perceptual => new(ToEncoded(linear.R), ToEncoded(linear.G), ToEncoded(linear.B)),
            BlendSpace.Lab => ToLab(linear),
            _ => linear,
        };
    }

    // Below 0 the curves go on as their straight part, and above 1 as their power.
    private static float ToLinear(float v) => v is >= 0 and <= 1
        ? Look(s_toLinear ??= Table(Srgb.ToLinear), v)
        : v < 0 ? v / 12.92f : (float)Srgb.ToLinear(v);

    private static float ToEncoded(float v) => v is >= 0.0031308f and <= 1
        ? Look(s_toEncoded ??= Table(Srgb.FromLinear), v)
        : v < 0.0031308f ? v * 12.92f : (float)Srgb.FromLinear(v);

    private static float Look(float[] table, float v)
    {
        float at = v * (TableSize - 1);
        int i = (int)at;
        return table[i] + ((table[i + 1] - table[i]) * (at - i));
    }

    private static float[] Table(Func<double, double> function)
    {
        float[] table = new float[TableSize + 1];
        for (int i = 0; i < TableSize; i++)
        {
            table[i] = (float)function(i / (double)(TableSize - 1));
        }

        table[TableSize] = table[TableSize - 1];
        return table;
    }

    // Linear sRGB to XYZ adapted to D50, and CIELAB against D50; L, a and b are kept divided by 100.
    private static Color ToLab(Color c)
    {
        static float F(float t) => t > 0.008856452f ? MathF.Cbrt(t) : (7.787037f * t) + 0.13793103f;
        float x = F(((0.4360747f * c.R) + (0.3850649f * c.G) + (0.1430804f * c.B)) / 0.96422f);
        float y = F(LinearLuminance(c));
        float z = F(((0.0139322f * c.R) + (0.0971045f * c.G) + (0.7141733f * c.B)) / 0.82521f);
        return new(((116 * y) - 16) / 100, 5 * (x - y), 2 * (y - z));
    }

    private static Color FromLab(Color lab)
    {
        static float F(float t) => t > 0.20689655f ? t * t * t : (t - 0.13793103f) / 7.787037f;
        float fy = ((lab.R * 100) + 16) / 116;
        float x = 0.96422f * F(fy + (lab.G / 5)), y = F(fy), z = 0.82521f * F(fy - (lab.B / 2));
        return new(
            (3.1338561f * x) - (1.6168667f * y) - (0.4906146f * z),
            (-0.9787684f * x) + (1.9161415f * y) + (0.0334540f * z),
            (0.0719453f * x) - (0.2289914f * y) + (1.4052427f * z));
    }

    /// <summary>Three channels of one color.</summary>
    private readonly record struct Color(float R, float G, float B)
    {
        public static Color operator +(Color a, Color b) => new(a.R + b.R, a.G + b.G, a.B + b.B);

        public static Color operator -(Color a, Color b) => new(a.R - b.R, a.G - b.G, a.B - b.B);

        public static Color operator *(Color a, float k) => new(a.R * k, a.G * k, a.B * k);

        public static Color operator /(Color a, float k) => new(a.R / k, a.G / k, a.B / k);
    }
}
