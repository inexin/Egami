using System;

namespace Egami.QuickTime;

// The pixel layouts the codecs share.
internal static class QuickTimePixels
{
    public static RgbaColor Rgb555(int v) => new(Expand5((v >> 10) & 31), Expand5((v >> 5) & 31), Expand5(v & 31));

    // Pixel x of a row of depth-bit indexed or direct data. A 32-bit pixel's first byte is alpha, kept only when asked.
    public static RgbaColor Pixel(ReadOnlySpan<byte> row, int x, int depth, ReadOnlySpan<RgbaColor> palette, bool keepAlpha)
    {
        switch (depth)
        {
            case 16:
                return Rgb555((row[2 * x] << 8) | row[(2 * x) + 1]);
            case 24:
                return new RgbaColor(row[3 * x], row[(3 * x) + 1], row[(3 * x) + 2]);
            case 32:
                return new RgbaColor(row[(4 * x) + 1], row[(4 * x) + 2], row[(4 * x) + 3], keepAlpha ? row[4 * x] : (byte)255);
        }

        int bits = depth > 32 ? depth - 32 : depth;
        int bit = x * bits;
        int value = (row[bit >> 3] >> (8 - bits - (bit & 7))) & ((1 << bits) - 1);
        return value < palette.Length ? palette[value] : new RgbaColor(0, 0, 0);
    }

    private static byte Expand5(int c) => (byte)((c << 3) | (c >> 2));
}
