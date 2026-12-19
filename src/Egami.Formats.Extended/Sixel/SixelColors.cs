using System.Runtime.CompilerServices;

using Egami.Pixels;

namespace Egami.Formats.Extended.Sixel;

/// <summary>Sixel's colors: steps of one percent, DEC's HLS, and the VT340's default color map.</summary>
internal static class SixelColors
{
    /// <summary>The VT340's default color map (chapter 2, Table 2-3), red, green and blue in percent.</summary>
    private static ReadOnlySpan<byte> Vt340 =>
    [
        0, 0, 0, 20, 20, 80, 80, 13, 13, 20, 80, 20, 80, 20, 80, 20, 80, 80, 80, 80, 20, 53, 53, 53,
        26, 26, 26, 33, 33, 60, 60, 26, 26, 33, 60, 33, 60, 33, 60, 33, 60, 60, 60, 60, 33, 80, 80, 80,
    ];

    /// <summary>Returns a color packed as an <see cref="Rgba8"/>'s bytes.</summary>
    internal static uint Pack(byte r, byte g, byte b) => Unsafe.BitCast<Rgba8, uint>(new Rgba8(r, g, b, 255));

    internal static Rgba8 Unpack(uint color) => Unsafe.BitCast<uint, Rgba8>(color);

    /// <summary>Returns the color a register holds before anything defines it: the VT340's map for 0 to 15, else black.</summary>
    internal static uint Default(int register)
    {
        if (register is < 0 or > 15)
        {
            return Pack(0, 0, 0);
        }

        ReadOnlySpan<byte> map = Vt340;
        return Pack(FromPercent(map[register * 3]), FromPercent(map[(register * 3) + 1]), FromPercent(map[(register * 3) + 2]));
    }

    /// <summary>Returns 0 to 100 percent as 8 bits, rounded.</summary>
    internal static byte FromPercent(int percent) => (byte)(((percent * 255) + 50) / 100);

    /// <summary>Returns the nearest percent step to an 8-bit value.</summary>
    internal static int ToPercent(byte value) => ((value * 100) + 127) / 255;

    /// <summary>Returns a color rounded to the percent steps a Sixel file can give, opaque.</summary>
    internal static Rgba8 Snap(Rgba8 color) => new(FromPercent(ToPercent(color.R)), FromPercent(ToPercent(color.G)), FromPercent(ToPercent(color.B)), 255);

    /// <summary>
    /// Converts DEC's HLS: hue 0 to 360 degrees with blue at 0, red at 120 and green at 240, lightness and saturation in percent.
    /// </summary>
    internal static uint FromHls(int hue, int lightness, int saturation)
    {
        // DEC's hue is the usual one less 120 degrees.
        double h = (hue + 240) % 360 / 60.0;
        double l = lightness / 100.0;
        double chroma = (1 - Math.Abs((2 * l) - 1)) * (saturation / 100.0);
        double x = chroma * (1 - Math.Abs((h % 2) - 1));
        (double r, double g, double b) = (int)h switch
        {
            0 => (chroma, x, 0d),
            1 => (x, chroma, 0d),
            2 => (0d, chroma, x),
            3 => (0d, x, chroma),
            4 => (x, 0d, chroma),
            _ => (chroma, 0d, x),
        };
        double m = l - (chroma / 2);
        return Pack(Level(r + m), Level(g + m), Level(b + m));
    }

    private static byte Level(double value) => (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);
}
