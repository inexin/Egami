using Egami.Colors;
using Egami.Pixels;

namespace Egami.Fuzz;

/// <summary>
/// The st2094 target. The input is SMPTE ST 2094-50 metadata. Reading it must not throw; what reads must be written to bytes
/// that read the same, and its curve must tone map colors at any headroom.
/// </summary>
internal static class AdaptiveToneMapFuzzTarget
{
    public static void Run(byte[] data)
    {
        if (!AdaptiveToneMap.TryParse(data, out AdaptiveToneMap? toneMap))
        {
            return;
        }

        if (!AdaptiveToneMap.TryParse(toneMap.ToBytes().Span, out AdaptiveToneMap? again) || !toneMap.Equals(again))
        {
            throw new InvalidOperationException("The written metadata does not read the same.");
        }

        if (toneMap.Curve is not HeadroomCurve curve)
        {
            return;
        }

        foreach (double headroom in (ReadOnlySpan<double>)[0, 0.5, 1, 2, 3.5, 6, 100])
        {
            foreach (float value in (ReadOnlySpan<float>)[-1, 0, 0.01f, 1, 4, 64, 1000])
            {
                RgbaF32 mapped = curve.ToneMap(new RgbaF32(value, value / 2, value / 3, 1), headroom);
                if (float.IsNaN(mapped.R) || float.IsNaN(mapped.G) || float.IsNaN(mapped.B))
                {
                    throw new InvalidOperationException("A tone mapped color is not a number.");
                }
            }
        }
    }
}
