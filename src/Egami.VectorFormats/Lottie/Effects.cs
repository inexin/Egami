using System.Numerics;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

/// <summary>The After Effects effects that are drawn.</summary>
internal enum EffectKind
{
    Fill,
    Tint,
    Tritone,
    Stroke,
    DropShadow,
    Blur,
    Levels,
    ProLevels,
    RadialWipe,
    Transform,
}

/// <summary>One effect of a layer: its settings by their place in After Effects' list, null where the file has none.</summary>
internal sealed record Effect(EffectKind Kind, Animatable?[] Values)
{
    public float Number(int at, double frame, float fallback = 0)
        => at < Values.Length && Values[at] is Animatable value && value.Scalar(frame, fallback) is float number && float.IsFinite(number) ? number : fallback;

    public Vector2 Point(int at, double frame, Vector2 fallback = default)
    {
        Vector2 point = at < Values.Length && Values[at] is Animatable value ? value.Vector(frame, fallback) : fallback;
        return float.IsFinite(point.X) && float.IsFinite(point.Y) ? point : fallback;
    }

    /// <summary>A colour, its channels from 0 to 1.</summary>
    public RgbaF32 Color(int at, double frame, float fallback = 0)
    {
        Span<float> value = [fallback, fallback, fallback];
        if (at < Values.Length)
        {
            Values[at]?.Evaluate(frame, value);
        }

        return new RgbaF32(Unit(value[0]), Unit(value[1]), Unit(value[2]), 1);
    }

    /// <summary>Gets whether the effect changes the layer's pixels only, so that it can run on them.</summary>
    public bool IsFilter => Kind is not (EffectKind.Stroke or EffectKind.RadialWipe or EffectKind.Transform);

    private static float Unit(float value) => value > 0 ? MathF.Min(value, 1) : 0;
}

/// <summary>
/// A drop shadow at one frame. It is made into an operation when the size of its layer is known, and its reach is known here,
/// since <see cref="RasterOps.Reach"/> does not tell it.
/// </summary>
internal readonly record struct ShadowStep(Vector2 Offset, float Sigma, Rgba8 Color, bool Only)
{
    // The blur's own reach: three standard deviations, and the pixels its boxes and the offset's bilinear weights add.
    public int Soft => (int)MathF.Ceiling(3 * Sigma) + 3;

    /// <summary>About the pixels of the buffer the shadow is made in, for a layer of the given size.</summary>
    public double BufferPixels(int width, int height)
    {
        double x = Math.Min(Math.Abs(Offset.X), (double)width + Soft), y = Math.Min(Math.Abs(Offset.Y), (double)height + Soft);
        return (width + (2 * (x + Soft + 1))) * (height + (2 * (y + Soft + 1)));
    }

    /// <summary>How far the shadow reads past each pixel.</summary>
    public OperationReach Reach => new((int)MathF.Ceiling(MathF.Abs(Offset.X)) + Soft, (int)MathF.Ceiling(MathF.Abs(Offset.Y)) + Soft);

    /// <summary>Adds the shadow to the chain of a layer of the given size.</summary>
    public void Apply(RasterOps ops, int width, int height)
    {
        // An offset of more than the layer and the blur moves the whole shadow off the layer, so a longer one gives the same
        // pixels and takes more memory.
        float x = width + Soft, y = height + Soft;
        ops.DropShadow(
            Math.Clamp(Offset.X, -x, x),
            Math.Clamp(Offset.Y, -y, y),
            Sigma,
            Color,
            new DropShadowOptions { Expand = false, ShadowOnly = Only });
    }
}

/// <summary>The pixel effects as Egami operations, with their settings at one frame.</summary>
internal static class EffectFilters
{
    /// <summary>After Effects' blurriness and softness to the standard deviation of a Gaussian, as Skottie takes them.</summary>
    private const float SoftnessToSigma = 0.3f;

    /// <summary>The widest blur, in pixels; the widest kernel a one-way blur has reaches 42.</summary>
    private const float MaxSigma = 300, MaxOneWaySigma = 42;

    // The luminance weights of Rec. 709, for tint and tritone.
    private const float Red = 0.2126f, Green = 0.7152f, Blue = 0.0722f;

    /// <summary>
    /// What an effect does to the pixels at a frame, or <see langword="null"/> where it changes nothing. <paramref name="space"/>
    /// takes the effect's units to pixels.
    /// </summary>
    public static Action<RasterOps>? Of(Effect effect, double frame, Matrix3x2 space) => effect.Kind switch
    {
        EffectKind.Fill => Apply(Fill(effect, frame)),
        EffectKind.Tint => Apply(Tint(effect, frame)),
        EffectKind.Tritone => Apply(Tritone(effect, frame)),
        EffectKind.Levels => Apply(Levels(effect, frame)),
        EffectKind.ProLevels => Apply(ProLevels(effect, frame)),
        EffectKind.Blur => Blurred(effect, frame, space),
        _ => null,
    };

    /// <summary>Whether the effect gives pixels with nothing in them some opacity: Levels on the alpha channel can.</summary>
    public static bool FillsEmptyPixels(Effect effect, double frame) => effect.Kind switch
    {
        EffectKind.Levels => (int)MathF.Round(effect.Number(0, frame, 1)) == 5
            && Curve(effect, frame, 2, effect.Number(7, frame, 1) == 1, effect.Number(8, frame, 1) == 1).Evaluate(0) > 0,
        EffectKind.ProLevels => Curve(effect, frame, 31, effect.Number(37, frame, 1) == 1, effect.Number(38, frame, 1) == 1).Evaluate(0) > 0,
        _ => false,
    };

    private static float Scale(Matrix3x2 space) => MathF.Sqrt(MathF.Abs(space.GetDeterminant()));

    private static Action<RasterOps>? Apply(ColorFilter? filter)
        => filter is null || ReferenceEquals(filter, ColorFilter.Identity) ? null : ops => ops.ApplyFilter(filter);

    // Every pixel takes the colour, and keeps its own alpha times the opacity.
    private static ColorFilter Fill(Effect effect, double frame)
    {
        RgbaF32 color = effect.Color(2, frame);
        float opacity = Math.Clamp(effect.Number(6, frame, 1), 0, 1);
        return ColorFilter.Matrix(new ColorMatrix([0, 0, 0, 0, color.R, 0, 0, 0, 0, color.G, 0, 0, 0, 0, color.B, 0, 0, 0, opacity, 0]));
    }

    // Each pixel moves toward the colour between the two that its luminance picks.
    private static ColorFilter Tint(Effect effect, double frame)
    {
        RgbaF32 black = effect.Color(0, frame), white = effect.Color(1, frame, 1);
        float amount = Math.Clamp(effect.Number(2, frame, 100) / 100, 0, 1);
        if (amount == 0)
        {
            return ColorFilter.Identity;
        }

        Span<float> m = stackalloc float[20];
        m.Clear();
        ReadOnlySpan<float> from = [black.R, black.G, black.B], to = [white.R, white.G, white.B];
        for (int row = 0; row < 3; row++)
        {
            float span = (to[row] - from[row]) * amount;
            m[row * 5] = span * Red;
            m[(row * 5) + 1] = span * Green;
            m[(row * 5) + 2] = span * Blue;
            m[(row * 5) + row] += 1 - amount;
            m[(row * 5) + 4] = from[row] * amount;
        }

        m[18] = 1;
        return ColorFilter.Matrix(new ColorMatrix(m));
    }

    // Luminance picks a colour on the way from the shadows' over the midtones' to the highlights'.
    private static ColorFilter Tritone(Effect effect, double frame)
    {
        RgbaF32 high = effect.Color(0, frame, 1), middle = effect.Color(1, frame, 0.5f), low = effect.Color(2, frame);
        float amount = 1 - Math.Clamp(effect.Number(3, frame) / 100, 0, 1);
        ColorMatrix gray = new([Red, Green, Blue, 0, 0, Red, Green, Blue, 0, 0, Red, Green, Blue, 0, 0, 0, 0, 0, 1, 0]);
        ColorFilter toned = ColorFilter.Matrix(gray).Then(ColorFilter.Curves(
            ToneCurve.FromTable([low.R, middle.R, high.R]),
            ToneCurve.FromTable([low.G, middle.G, high.G]),
            ToneCurve.FromTable([low.B, middle.B, high.B])));
        return ColorFilter.Lerp(ColorFilter.Identity, toned, amount);
    }

    // The settings of one curve from their first place: input black and white, gamma, output black and white.
    private static ToneCurve Curve(Effect effect, double frame, int at, bool clipBlack, bool clipWhite)
    {
        float inBlack = effect.Number(at, frame), inWhite = effect.Number(at + 1, frame, 1), gamma = effect.Number(at + 2, frame, 1);
        float outBlack = effect.Number(at + 3, frame), outWhite = effect.Number(at + 4, frame, 1);
        if (inBlack == 0 && inWhite == 1 && gamma == 1 && outBlack == 0 && outWhite == 1)
        {
            return ToneCurve.Identity;
        }

        // Without clipping, values beyond the input range run on past the output's ends.
        float low = 0, high = 1;
        if (clipBlack)
        {
            (low, high) = outBlack <= outWhite ? (Math.Clamp(outBlack, 0, 1), high) : (low, Math.Clamp(outBlack, 0, 1));
        }

        if (clipWhite)
        {
            (low, high) = outWhite >= outBlack ? (low, Math.Clamp(outWhite, 0, 1)) : (Math.Clamp(outWhite, 0, 1), high);
        }

        float span = MathF.Abs(inWhite - inBlack) < 1e-6f ? 1e-6f : inWhite - inBlack;
        float power = 1 / Math.Max(gamma, 0.001f);
        return ToneCurve.FromFunction(
            v => Math.Clamp(outBlack + ((outWhite - outBlack) * MathF.Pow(MathF.Max(0, (v - inBlack) / span), power)), low, Math.Max(low, high)),
            1024);
    }

    private static ColorFilter Levels(Effect effect, double frame)
    {
        ToneCurve curve = Curve(effect, frame, 2, effect.Number(7, frame, 1) == 1, effect.Number(8, frame, 1) == 1);
        ToneCurve same = ToneCurve.Identity;
        return (int)MathF.Round(effect.Number(0, frame, 1)) switch
        {
            1 => ColorFilter.Curves(curve),
            2 => ColorFilter.Curves(curve, same, same),
            3 => ColorFilter.Curves(same, curve, same),
            4 => ColorFilter.Curves(same, same, curve),
            5 => ColorFilter.Curves(same, same, same, curve),
            _ => ColorFilter.Identity,
        };
    }

    // Each channel's own curve, then the one for the three colours.
    private static ColorFilter ProLevels(Effect effect, double frame)
    {
        bool black = effect.Number(37, frame, 1) == 1, white = effect.Number(38, frame, 1) == 1;
        ToneCurve all = Curve(effect, frame, 3, black, white);
        return ColorFilter.Curves(
            Curve(effect, frame, 10, black, white).Then(all),
            Curve(effect, frame, 17, black, white).Then(all),
            Curve(effect, frame, 24, black, white).Then(all),
            Curve(effect, frame, 31, black, white));
    }

    /// <summary>The drop shadow of an effect at a frame, or <see langword="null"/> where it casts none.</summary>
    public static ShadowStep? Shadow(Effect effect, double frame, Matrix3x2 space)
    {
        RgbaF32 color = effect.Color(0, frame);
        byte alpha = (byte)MathF.Round(Math.Clamp(effect.Number(1, frame, 255), 0, 255));
        bool only = effect.Number(5, frame) != 0;
        if (alpha == 0 && !only)
        {
            return null;
        }

        // The direction is a compass's: 0 is up, and it turns clockwise.
        float angle = effect.Number(2, frame) * (MathF.PI / 180);
        float distance = Math.Clamp(effect.Number(3, frame), -10_000, 10_000);
        Vector2 offset = Vector2.TransformNormal(new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * distance, space);
        // The space scales the offset past what a shadow takes.
        offset = Vector2.Clamp(offset, new Vector2(-10_000), new Vector2(10_000));
        float sigma = Math.Clamp(effect.Number(4, frame) * SoftnessToSigma * Scale(space), 0, MaxSigma);
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(sigma))
        {
            return null;
        }

        Rgba8 shade = new((byte)MathF.Round(color.R * 255), (byte)MathF.Round(color.G * 255), (byte)MathF.Round(color.B * 255), alpha);
        return new ShadowStep(offset, sigma, shade, only);
    }

    private static Action<RasterOps>? Blurred(Effect effect, double frame, Matrix3x2 space)
    {
        float sigma = effect.Number(0, frame) * SoftnessToSigma * Scale(space);
        if (!(sigma > 0.05f) || !float.IsFinite(sigma))
        {
            return null;
        }

        // 1 both ways, 2 across only, 3 up and down only.
        int ways = (int)MathF.Round(effect.Number(1, frame, 1));
        if (ways is not (2 or 3))
        {
            float both = Math.Min(sigma, MaxSigma);
            return ops => ops.Blur(both);
        }

        sigma = Math.Min(sigma, MaxOneWaySigma);

        // The blur runs along the layer's own axis, which space may have turned on the screen.
        Vector2 axis = Vector2.TransformNormal(ways == 2 ? Vector2.UnitX : Vector2.UnitY, space);
        float length = axis.Length();
        if (float.IsFinite(length) && length > 0)
        {
            axis /= length;
        }
        else
        {
            axis = ways == 2 ? Vector2.UnitX : Vector2.UnitY;
        }

        bool across = MathF.Abs(axis.Y) < 1e-3f;
        if (!across && MathF.Abs(axis.X) >= 1e-3f)
        {
            float degrees = MathF.Atan2(axis.Y, axis.X) * (180 / MathF.PI);
            float reach = MathF.Min(MathF.Ceiling(3 * sigma), 127), spread = sigma;
            return ops => ops.MotionBlur(reach, spread, degrees, centered: true);
        }

        int radius = (int)MathF.Ceiling(3 * sigma);
        float[] weights = new float[(2 * radius) + 1];
        float sum = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            float d = i - radius;
            sum += weights[i] = MathF.Exp(-d * d / (2 * sigma * sigma));
        }

        ConvolutionKernel kernel = new(across ? weights.Length : 1, across ? 1 : weights.Length, weights, sum);
        return ops => ops.Convolve(kernel, EdgeMode.Transparent);
    }
}
