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
                "rle " => Animation(d, data, budget),
                "rpza" => AppleVideo(d, data, budget),
                "smc " => Graphics(d, data, budget),
                "cvid" => Cinepak(d, data, budget),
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

    internal static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    // Full-range YCbCr (JFIF) with centered chroma.
    internal static RgbaColor YuvToRgb(int y, int u, int v) =>
        new RgbaColor(Clamp(y + 1.402 * v), Clamp(y - 0.344136 * u - 0.714136 * v), Clamp(y + 1.772 * u));

    // ---- the decoders shared with Egami.Video, on a blank canvas ----

    // The canvas of a picture's bitmap.
    private readonly struct BitmapCanvas(RgbaBitmap img) : IQuickTimeCanvas
    {
        public int Width => img.Width;

        public int Height => img.Height;

        public void Set(int x, int y, RgbaColor color) => QuickTimeCodecs.Set(img, x, y, color);

        public void Fill(int x, int y, int count, RgbaColor color)
        {
            for (int i = 0; i < count; i++)
            {
                Set(x + i, y, color);
            }
        }

        public void Row(int x, int y, ReadOnlySpan<byte> data, int depth, bool keepAlpha)
        {
            for (int i = 0; i < data.Length / (depth / 8); i++)
            {
                Set(x + i, y, QuickTimePixels.Pixel(data, i, depth, default, keepAlpha));
            }
        }

        public void Block(int x, int y, ReadOnlySpan<byte> indices, ReadOnlySpan<RgbaColor> palette)
        {
            for (int k = 0; k < 16; k++)
            {
                Set(x + (k & 3), y + (k >> 2), palette[indices[k] % palette.Length]);
            }
        }
    }

    private static RgbaBitmap? Animation(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (!AnimationDecoder.Supports(d.Depth))
        {
            return null;
        }

        var img = budget.CreateBitmap(d.Width, d.Height);
        AnimationDecoder.Decode(data, d.Depth, Palette(d), keepAlpha: false, new BitmapCanvas(img));
        return img;
    }

    private static RgbaBitmap? AppleVideo(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (!AppleVideoDecoder.IsFrame(data))
        {
            return null;
        }

        var img = budget.CreateBitmap(d.Width, d.Height);
        AppleVideoDecoder.Decode(data, new BitmapCanvas(img));
        return img;
    }

    private static RgbaBitmap? Graphics(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (data.Length < 4)
        {
            return null;
        }

        int total = GraphicsDecoder.Blocks(d.Width, d.Height);
        budget.Charge(total, 16);
        var indices = new byte[total * 16];
        GraphicsDecoder.Decode(data, indices, new byte[GraphicsDecoder.PairBytes], new byte[GraphicsDecoder.QuadBytes], new byte[GraphicsDecoder.OctetBytes]);
        var img = budget.CreateBitmap(d.Width, d.Height);
        GraphicsDecoder.Paint(indices, Palette(d), new BitmapCanvas(img));
        return img;
    }

    // ---- simple codecs ----

    private static RgbaBitmap? Raw(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        var img = budget.CreateBitmap(d.Width, d.Height);
        RawPictureDecoder.Decode(data, d.Depth, Palette(d), keepAlpha: false, new BitmapCanvas(img));
        return img;
    }

    private static RgbaBitmap? Cinepak(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (data.Length < 10)
        {
            return null;
        }

        var palette = d.Depth <= 8 ? Palette(d) : null;
        var img = budget.CreateBitmap(d.Width, d.Height);
        new CinepakDecoder(books: 1).Decode(data, palette, gray: d.Depth > 32, new BitmapCanvas(img));
        return img;
    }

    private static RgbaBitmap? Planar(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        int channels = PlanarDecoder.Planes(d.Depth);
        if (channels == 0 || data.Length < 2L * d.Height * channels)
        {
            return null;
        }

        budget.Charge((long)channels * d.Width * d.Height);
        var planes = new byte[channels * d.Width * d.Height];
        if (!PlanarDecoder.Unpack(data, d.Width, d.Height, planes))
        {
            return null;
        }

        var img = budget.CreateBitmap(d.Width, d.Height);
        PlanarDecoder.Paint(planes, channels, Palette(d), keepAlpha: false, new BitmapCanvas(img));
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
