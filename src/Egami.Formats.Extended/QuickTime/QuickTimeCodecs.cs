using System;
using System.IO;

using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Tga;

namespace Egami.Formats.Extended.QuickTime;

// The QuickTime decompressors built into the core, by compressor type. Each returns an RGBA image of the
// description's size, or null for data it cannot decode. Formats: 'raw ' (uncompressed), 'rle ' (Animation),
// 'rpza' (Road Pizza / Video), 'smc ' (Graphics), 'cvid' (Cinepak), '8BPS' (Planar RGB), 'yuv2' (Component
// Video), 'YVU9' (Intel Raw), 'tga ' (Targa, through Egami's reader) and 'PNTG' (MacPaint).
internal static class QuickTimeCodecs
{
    public static RgbaBitmap? Decode(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (d.Width <= 0 || d.Height <= 0)
        {
            return null;
        }

        try
        {
            return d.CodecType switch
            {
                "raw " => Raw(d, data, budget),
                "rle " => AnimationCodec.Decode(d, data, budget),
                "rpza" => RoadPizzaCodec.Decode(d, data, budget),
                "smc " => GraphicsCodec.Decode(d, data, budget),
                "cvid" => CinepakCodec.Decode(d, data, budget),
                "8BPS" => Planar(d, data, budget),
                "yuv2" => Yuv2(d, data, budget),
                "YVU9" => Yvu9(d, data, budget),
                "tga " => EgamiImageCodec.Load(data, TgaFormat.Info, budget),
                "PNTG" => DecodeMacPaint(data),
                _ => null,
            };
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidOperationException or EndOfStreamException)
        {
            return null;                                            // corrupt data: treat as undecodable
        }
    }

    private static RgbaBitmap? DecodeMacPaint(ReadOnlyMemory<byte> data)
    {
        var reader = new BigEndianReader(data);
        return MacPaintFile.DecodeRows(reader);
    }

    // ---- shared helpers ----

    internal static RgbaColor[] Palette(PictImageDescription d) =>
        d.ColorTable ?? StandardColorTables.ForDepth(d.Depth) ?? StandardColorTables.ForId(8)!;

    internal static void Set(RgbaBitmap img, int x, int y, RgbaColor c)
    {
        if ((uint)x >= (uint)img.Width || (uint)y >= (uint)img.Height)
        {
            return;
        }

        int i = (y * img.Width + x) * 4;
        img.Pixels[i] = c.R;
        img.Pixels[i + 1] = c.G;
        img.Pixels[i + 2] = c.B;
        img.Pixels[i + 3] = c.A;
    }

    internal static RgbaColor Rgb555(int v) =>
        new RgbaColor(Expand5((v >> 10) & 31), Expand5((v >> 5) & 31), Expand5(v & 31));

    private static byte Expand5(int c) => (byte)((c << 3) | (c >> 2));

    internal static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    // Full-range YCbCr (JFIF) with centered chroma.
    internal static RgbaColor YuvToRgb(int y, int u, int v) =>
        new RgbaColor(Clamp(y + 1.402 * v), Clamp(y - 0.344136 * u - 0.714136 * v), Clamp(y + 1.772 * u));

    // Pixels of a row of depth-bit indexed or direct data.
    internal static RgbaColor Pixel(ReadOnlySpan<byte> row, int x, int depth, RgbaColor[] palette)
    {
        switch (depth)
        {
            case 16:
                return Rgb555((row[2 * x] << 8) | row[2 * x + 1]);
            case 24:
                return new RgbaColor(row[3 * x], row[3 * x + 1], row[3 * x + 2]);
            case 32:
                return new RgbaColor(row[4 * x + 1], row[4 * x + 2], row[4 * x + 3]);
        }
        int bits = depth > 32 ? depth - 32 : depth;
        int bit = x * bits;
        int value = (row[bit >> 3] >> (8 - bits - (bit & 7))) & ((1 << bits) - 1);
        return value < palette.Length ? palette[value] : new RgbaColor(0, 0, 0);
    }

    // ---- simple codecs ----

    // 'raw ': rows of the description's depth; the row length is taken from the data (rows are usually padded
    // to an even number of bytes).
    private static RgbaBitmap? Raw(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        int depth = d.Depth;
        int bits = depth > 32 ? depth - 32 : depth;
        int minRow = depth switch { 16 => d.Width * 2, 24 => d.Width * 3, 32 => d.Width * 4, _ => (d.Width * bits + 7) / 8 };
        int perRow = data.Length / d.Height;
        int rowBytes = perRow >= minRow && perRow <= minRow + 3 ? perRow : (minRow + 1) & ~1;
        var palette = Palette(d);
        var img = budget.CreateBitmap(d.Width, d.Height);
        for (int y = 0; y < d.Height && (long)y * rowBytes + minRow <= data.Length; y++)
        {
            var row = data.AsSpan(y * rowBytes, minRow);
            for (int x = 0; x < d.Width; x++)
            {
                Set(img, x, y, Pixel(row, x, depth, palette));
            }
        }
        return img;
    }

    // '8BPS': a u16 PackBits byte count per row of each plane, then the planes (red, green, blue, then alpha;
    // one plane of palette indices for 8-bit images).
    private static RgbaBitmap? Planar(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        int channels = d.Depth switch { 8 => 1, 24 => 3, 32 => 4, _ => 0 };
        if (channels == 0)
        {
            return null;
        }

        int lines = d.Height * channels;
        if (data.Length < 2 * lines)
        {
            return null;
        }

        budget.Charge((long)channels * d.Width * d.Height);
        var planes = new byte[channels * d.Width * d.Height];
        var counts = new BigEndianReader(data);                                         // a u16 byte count per line
        int p = 2 * lines;
        for (int l = 0; l < lines; l++)
        {
            int count = counts.ReadUInt16();
            if (p + count > data.Length)
            {
                return null;
            }

            MacPackBits.Unpack(data.AsSpan(p, count), planes.AsSpan(l * d.Width, d.Width));
            p += count;
        }
        var palette = Palette(d);
        var img = budget.CreateBitmap(d.Width, d.Height);
        int plane = d.Width * d.Height;
        for (int y = 0; y < d.Height; y++)
        {
            for (int x = 0; x < d.Width; x++)
            {
                int i = y * d.Width + x;
                var c = channels == 1 ? palette[planes[i] % palette.Length]
                    : new RgbaColor(planes[i], planes[plane + i], planes[2 * plane + i], channels == 4 ? planes[3 * plane + i] : (byte)255);
                Set(img, x, y, channels == 4 ? new RgbaColor(c.R, c.G, c.B) : c);
            }
        }

        return img;
    }

    // 'yuv2': Y0 U Y1 V per pixel pair, chroma as signed bytes.
    private static RgbaBitmap? Yuv2(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        int pairs = (d.Width + 1) / 2;
        var img = budget.CreateBitmap(d.Width, d.Height);
        for (int y = 0; y < d.Height; y++)
        {
            for (int k = 0; k < pairs; k++)
            {
                int o = (y * pairs + k) * 4;
                if (o + 3 >= data.Length)
                {
                    return img;
                }

                int u = (sbyte)data[o + 1], v = (sbyte)data[o + 3];
                Set(img, 2 * k, y, YuvToRgb(data[o], u, v));
                Set(img, 2 * k + 1, y, YuvToRgb(data[o + 2], u, v));
            }
        }

        return img;
    }

    // 'YVU9': a full Y plane, then V and U planes subsampled 4x4 (unsigned, centered on 128).
    private static RgbaBitmap? Yvu9(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        int w = d.Width, h = d.Height, cw = (w + 3) / 4, ch = (h + 3) / 4;
        if (data.Length < w * h + 2 * cw * ch)
        {
            return null;
        }

        var img = budget.CreateBitmap(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int c = (y / 4) * cw + x / 4;
                int v = data[w * h + c] - 128, u = data[w * h + cw * ch + c] - 128;
                Set(img, x, y, YuvToRgb(data[y * w + x], u, v));
            }
        }

        return img;
    }

}
