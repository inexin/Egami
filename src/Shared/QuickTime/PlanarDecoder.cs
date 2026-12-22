using System;
using System.Buffers.Binary;

namespace Egami.QuickTime;

// '8BPS' (Planar RGB): a u16 PackBits byte count for each row of each plane, then the planes: red, green, blue, and alpha
// at 32 bits; one plane of palette indices at 8.
internal static class PlanarDecoder
{
    // The planes of a depth, 0 for one this codec does not have.
    public static int Planes(int depth) => depth switch { 8 => 1, 24 => 3, 32 => 4, _ => 0 };

    // planes holds width * height bytes for each plane; false when the data is shorter than its counts say.
    public static bool Unpack(ReadOnlySpan<byte> data, int width, int height, Span<byte> planes)
    {
        int lines = width > 0 ? planes.Length / width : 0;
        if (data.Length < 2L * lines)
        {
            return false;
        }

        int p = 2 * lines;
        for (int l = 0; l < lines; l++)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(data[(2 * l)..]);
            if (p + count > data.Length)
            {
                return false;
            }

            MacPackBits.Unpack(data.Slice(p, count), planes.Slice(l * width, width));
            p += count;
        }

        return true;
    }

    public static void Paint<TCanvas>(ReadOnlySpan<byte> planes, int count, RgbaColor[] palette, bool keepAlpha, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int width = canvas.Width, plane = width * canvas.Height;
        for (int y = 0; y < canvas.Height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                RgbaColor c = count == 1 ? palette[planes[i] % palette.Length]
                    : new RgbaColor(planes[i], planes[plane + i], planes[(2 * plane) + i],
                        count == 4 && keepAlpha ? planes[(3 * plane) + i] : (byte)255);
                canvas.Set(x, y, c);
            }
        }
    }
}
