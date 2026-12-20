using Egami.Operations;

namespace Egami.Formats.Extended.Krita;

/// <summary>
/// Krita's <c>compositeop</c> names: Egami's mode where the formula is the same (the Krita manual's blending mode pages), else
/// a formula of the backdrop and source values that only the flattening of a Krita file uses.
/// </summary>
internal static class KritaModes
{
    private static readonly Func<float, float, float> PhotoshopSoftLight = static (d, s) =>
        s <= 0.5f ? d - ((1 - (2 * s)) * d * (1 - d)) : d + (((2 * s) - 1) * (MathF.Sqrt(Math.Max(d, 0)) - d));

    private static readonly Func<float, float, float> Allanon = static (d, s) => (d + s) / 2;
    private static readonly Func<float, float, float> GeometricMean = static (d, s) => MathF.Sqrt(Math.Max(d * s, 0));
    private static readonly Func<float, float, float> GrainExtract = static (d, s) => Math.Clamp(d - s + 0.5f, 0, 1);
    private static readonly Func<float, float, float> GrainMerge = static (d, s) => Math.Clamp(d + s - 0.5f, 0, 1);

    // As Photoshop's, but two values that add up to exactly white stay black, as files Krita wrote show.
    private static readonly Func<float, float, float> HardMix = static (d, s) => d + s > 1.00001f ? 1 : 0;

    // In float documents these keep what reaches past 0 and 1 until it is composited, as files Krita wrote show.
    private static readonly Func<float, float, float> FloatAdd = static (d, s) => d + s;
    private static readonly Func<float, float, float> FloatSubtract = static (d, s) => d - s;
    private static readonly Func<float, float, float> FloatLinearLight = static (d, s) => d + (2 * s) - 1;

    /// <summary>
    /// Returns a layer's mode and formula in a document of 8 or 16 bits, or of floats with <paramref name="floating"/>, where
    /// a few modes have both: the formula is what draws, the mode what they are called.
    /// </summary>
    public static (BlendMode? Mode, Func<float, float, float>? Formula) Of(string name, bool floating) => (floating, name) switch
    {
        (true, "add" or "linear_dodge") => (BlendMode.Add, FloatAdd),
        (true, "subtract") => (BlendMode.Subtract, FloatSubtract),
        (true, "linear light" or "linear_light") => (BlendMode.LinearLight, FloatLinearLight),
        _ => Of(name),
    };

    /// <summary>Returns whether a mode weighs colors by Rec. 601's luma, not the W3C's weights, as files Krita wrote show.</summary>
    public static bool UsesVideoLuma(string name) => name is "hue" or "saturation" or "color" or "luminize" or "darker color" or "lighter color";

    public static (BlendMode? Mode, Func<float, float, float>? Formula) Of(string name) => name switch
    {
        "normal" => (BlendMode.SourceOver, null),
        "multiply" => (BlendMode.Multiply, null),
        "screen" => (BlendMode.Screen, null),
        "overlay" => (BlendMode.Overlay, null),
        "darken" => (BlendMode.Darken, null),
        "lighten" => (BlendMode.Lighten, null),
        "dodge" => (BlendMode.ColorDodge, null),
        "burn" => (BlendMode.ColorBurn, null),
        "hard_light" => (BlendMode.HardLight, null),
        "soft_light_svg" => (BlendMode.SoftLight, null),
        "soft_light" => (null, PhotoshopSoftLight),
        "diff" or "equivalence" => (BlendMode.Difference, null),
        "exclusion" => (BlendMode.Exclusion, null),
        "add" or "linear_dodge" => (BlendMode.Add, null),
        "subtract" => (BlendMode.Subtract, null),
        "divide" => (BlendMode.Divide, null),
        "linear_burn" => (BlendMode.LinearBurn, null),
        "linear light" or "linear_light" => (BlendMode.LinearLight, null),
        "vivid_light" => (BlendMode.VividLight, null),
        "pin_light" => (BlendMode.PinLight, null),
        "hard_mix_photoshop" => (null, HardMix),
        "darker color" => (BlendMode.DarkerColor, null),
        "lighter color" => (BlendMode.LighterColor, null),
        "dissolve" => (BlendMode.Dissolve, null),
        "hue" => (BlendMode.Hue, null),
        "saturation" => (BlendMode.Saturation, null),
        "color" => (BlendMode.Color, null),
        "luminize" => (BlendMode.Luminosity, null),
        "erase" => (BlendMode.DestinationOut, null),
        "behind" => (BlendMode.DestinationOver, null),
        "destination-in" => (BlendMode.DestinationIn, null),
        "destination-atop" => (BlendMode.DestinationAtop, null),
        "copy" => (BlendMode.Source, null),
        "allanon" => (null, Allanon),
        "geometric_mean" => (null, GeometricMean),
        "grain_extract" => (null, GrainExtract),
        "grain_merge" => (null, GrainMerge),
        _ => (null, null),
    };
}
