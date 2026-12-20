using System.Numerics;

namespace Egami.Formats.Extended.Layers.Filters;

/// <summary>Hue (degrees), saturation and lightness or value of RGB colors, by the usual hexagon formulas.</summary>
internal static class Hsl
{
    public static (float H, float S, float L) From(Vector3 c)
    {
        float max = Math.Max(c.X, Math.Max(c.Y, c.Z)), min = Math.Min(c.X, Math.Min(c.Y, c.Z));
        float l = (max + min) / 2, chroma = max - min;
        float range = 1 - MathF.Abs((2 * l) - 1);
        return chroma <= 1e-6f || range <= 1e-6f ? (0, 0, l) : (Hue(c, max, chroma), Math.Min(chroma / range, 1), l);
    }

    public static (float H, float S, float V) FromHsv(Vector3 c)
    {
        float max = Math.Max(c.X, Math.Max(c.Y, c.Z)), chroma = max - Math.Min(c.X, Math.Min(c.Y, c.Z));
        return chroma <= 1e-6f || max <= 1e-6f ? (0, 0, max) : (Hue(c, max, chroma), Math.Min(chroma / max, 1), max);
    }

    public static Vector3 To(float h, float s, float l) => FromChroma(h, (1 - MathF.Abs((2 * l) - 1)) * s, l, lightness: true);

    public static Vector3 ToHsv(float h, float s, float v) => FromChroma(h, v * s, v, lightness: false);

    private static float Hue(Vector3 c, float max, float chroma)
    {
        float h = max == c.X ? (c.Y - c.Z) / chroma : max == c.Y ? ((c.Z - c.X) / chroma) + 2 : ((c.X - c.Y) / chroma) + 4;
        return ((h * 60) + 360) % 360;
    }

    private static Vector3 FromChroma(float h, float chroma, float level, bool lightness)
    {
        float sector = h / 60, x = chroma * (1 - MathF.Abs((sector % 2) - 1));
        Vector3 rgb = ((int)sector % 6) switch
        {
            0 => new(chroma, x, 0),
            1 => new(x, chroma, 0),
            2 => new(0, chroma, x),
            3 => new(0, x, chroma),
            4 => new(x, 0, chroma),
            _ => new(chroma, 0, x),
        };
        return rgb + new Vector3(lightness ? level - (chroma / 2) : level - chroma);
    }
}
