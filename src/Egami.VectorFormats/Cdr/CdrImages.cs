using Egami.Formats;
using Egami.Pixels;

namespace Egami.VectorFormats.Cdr;

/// <summary>
/// An image of a CorelDRAW file (<c>bmp </c>, cdr-format-note.md, 8.1): decoded to sRGB, or for a black-and-white image (model 6)
/// its bits, which the object using it colours.
/// </summary>
internal sealed class CdrImage
{
    private readonly Dictionary<(RgbaF32 Black, RgbaF32 White), Raster<Rgba8>> _coloured = [];

    private CdrImage(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets the decoded image, or null for a black-and-white one.</summary>
    public Raster<Rgba8>? Raster { get; private init; }

    /// <summary>Gets a value indicating whether the image is wholly transparent, so it draws nothing.</summary>
    public bool IsEmpty => Raster is null && Bits is null;

    /// <summary>Gets a black-and-white image's bits, top row first, one byte per pixel (1 for white), or null.</summary>
    public byte[]? Bits { get; private init; }

    /// <summary>A black-and-white image in two colours (transparent ones allowed), made once per pair.</summary>
    public Raster<Rgba8> Colored(RgbaF32 black, RgbaF32 white, EgamiContext context, CdrBudget budget)
    {
        if (Raster is { } raster)
        {
            return raster;
        }

        ArgumentNullException.ThrowIfNull(Bits);

        lock (_coloured)
        {
            if (_coloured.TryGetValue((black, white), out Raster<Rgba8>? made))
            {
                return made;
            }

            Rgba8 b = Rgba8.FromScaled(black.ToScaled()), w = Rgba8.FromScaled(white.ToScaled());
            budget.Charge(4L * Width * Height);
            Raster<Rgba8> image = Egami.Raster.Create<Rgba8>(Width, Height, context);
            for (int y = 0; y < Height; y++)
            {
                Span<Rgba8> row = image.Row(y);
                for (int x = 0; x < Width; x++)
                {
                    row[x] = Bits[(y * Width) + x] != 0 ? w : b;
                }
            }

            _coloured[(black, white)] = image;
            return image;
        }
    }

    /// <summary>Reads a <c>bmp </c> record into its id and image.</summary>
    /// <exception cref="CdrTruncatedException">The record ends early.</exception>
    /// <exception cref="NotSupportedException">The image's pixel layout is one this reader does not decode.</exception>
    public static (uint Id, CdrImage Image) Read(ref CdrData data, CdrColors colors, EgamiContext context, CdrBudget budget)
    {
        if (data.Version < 600)
        {
            // Versions 3 to 5 (cdr-v3-v6-note.md, 9): a word id, then a whole BMP file (3, 4) or the raster block (5).
            uint small = data.U16();
            if (data.Version >= 500)
            {
                return (small, ReadBlock(ref data, colors, context, budget));
            }

            Raster<Rgba8> bmp;
            try
            {
                // One picture, its first frame, counted before it is decoded.
                byte[] file = data.Bytes(data.Remaining).ToArray();
                EgamiContext quiet = context with { Diagnostics = null };
                RasterInfo info = Egami.Raster.Probe(file, quiet);
                long pixels = (long)info.Width * info.Height;
                CheckSize(nameof(SafetyLimits.MaxWidth), context.Limits.MaxWidth, info.Width);
                CheckSize(nameof(SafetyLimits.MaxHeight), context.Limits.MaxHeight, info.Height);
                CheckSize(nameof(SafetyLimits.MaxPixels), context.Limits.MaxPixels, pixels);

                budget.Charge(4 * pixels);
                bmp = Egami.Raster.Load<Rgba8>(file, quiet, new ReaderOptions { Frames = ..1 });
                budget.Charge(Math.Max(0, (4L * bmp.Width * bmp.Height) - (4 * pixels)));
            }
            catch (EgamiException e) when (e is CorruptDataException or UnsupportedFormatException)
            {
                // One broken picture leaves the rest of the drawing: the record is left out, as a later version's would be.
                throw new NotSupportedException("its picture could not be read: " + e.Message, e);
            }

            return (small, new CdrImage(bmp.Width, bmp.Height) { Raster = bmp });
        }

        uint id = data.U32();
        data.Skip(data.Version >= 700 ? 36 : 32);
        return (id, ReadBlock(ref data, colors, context, budget));
    }

    private static void CheckSize(string limit, long most, long size)
    {
        if (size > most)
        {
            throw new LimitExceededException(limit, most, size);
        }
    }

    /// <summary>
    /// Reads Corel's raster block (8.1), which CDR <c>bmp </c> records and CMX images (cmx-format-note.md, 7.2) share: <c>RI</c>,
    /// its header, the palette and the pixels, and perhaps an alpha mask after them.
    /// </summary>
    /// <exception cref="CdrTruncatedException">The block ends early.</exception>
    /// <exception cref="NotSupportedException">The image's pixel layout is one this reader does not decode.</exception>
    public static CdrImage ReadBlock(ref CdrData data, CdrColors colors, EgamiContext context, CdrBudget budget)
    {
        ReadOnlySpan<byte> header = data.Bytes(14);
        if (header[0] != 'R' || header[1] != 'I')
        {
            throw new NotSupportedException("its image header is not one this reader knows");
        }

        uint model = data.U32();
        data.Skip(4);
        uint width = data.U32(), height = data.U32();
        data.Skip(4);
        uint bpp = data.U32();
        data.Skip(4);
        uint size = data.U32();
        data.Skip(32);
        if (width == 0 || height == 0 || width > context.Limits.MaxWidth || height > context.Limits.MaxHeight || (long)width * height > context.Limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), context.Limits.MaxPixels, (long)width * height);
        }

        int w = (int)width, h = (int)height;
        RgbaF32[]? palette = null;
        if (bpp < 24 && model is not 5 and not 6)
        {
            data.Skip(2);
            int count = data.U16();
            palette = new RgbaF32[count];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> bgr = data.Bytes(3);
                palette[i] = Pixel(model, (uint)(bgr[0] | (bgr[1] << 8) | (bgr[2] << 16)), colors);
            }
        }

        if (size > data.Remaining || size / height == 0)
        {
            throw new CdrTruncatedException("the image's pixels run past the record");
        }

        ReadOnlySpan<byte> pixels = data.Bytes((int)size);
        int stride = (int)(size / height);
        CdrImage image = new(w, h);
        if (model == 6)
        {
            if (stride * 8L < w)
            {
                throw new CdrTruncatedException("the image's rows are shorter than its width");
            }

            budget.Charge((long)w * h);
            byte[] bits = new byte[w * h];
            for (int y = 0; y < h; y++)
            {
                ReadOnlySpan<byte> row = pixels.Slice((h - 1 - y) * stride, stride);
                for (int x = 0; x < w; x++)
                {
                    bits[(y * w) + x] = (byte)((row[x >> 3] >> (7 - (x & 7))) & 1);
                }
            }

            return new CdrImage(w, h) { Bits = bits };
        }

        int bytesPerPixel = model == 5 || palette is not null ? 1 : bpp switch { 24 => 3, 32 => 4, _ => 0 };
        if (bytesPerPixel == 0 || (model != 5 && palette is null && bpp is not 24 and not 32) || (palette is not null && bpp != 8))
        {
            throw new NotSupportedException($"images of {bpp} bits per pixel in colour model {model} are not decoded");
        }

        if ((long)stride < (long)w * bytesPerPixel)
        {
            throw new CdrTruncatedException("the image's rows are shorter than its width");
        }

        budget.Charge(4L * w * h);
        Raster<Rgba8> raster = Egami.Raster.Create<Rgba8>(w, h, context);
        Dictionary<uint, Rgba8> cache = [];
        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> row = pixels.Slice((h - 1 - y) * stride, stride);
            Span<Rgba8> target = raster.Row(y);
            for (int x = 0; x < w; x++)
            {
                if (palette is not null)
                {
                    target[x] = palette.Length == 0 ? new Rgba8(0, 0, 0, 255) : Rgba8.FromScaled(palette[Math.Min(row[x], palette.Length - 1)].ToScaled());
                    continue;
                }

                if (model == 5)
                {
                    byte g = row[x];
                    target[x] = new Rgba8(g, g, g, 255);
                    continue;
                }

                ReadOnlySpan<byte> p = row.Slice(x * bytesPerPixel, bytesPerPixel);
                uint value = (uint)(p[0] | (p[1] << 8) | (p[2] << 16) | (bytesPerPixel == 4 ? p[3] << 24 : 0));
                if (model is 1 or 10 or 8 or 9 && bytesPerPixel == 3)
                {
                    target[x] = new Rgba8(p[2], p[1], p[0], 255);
                    continue;
                }

                if (!cache.TryGetValue(value, out Rgba8 converted))
                {
                    if (cache.Count > 65536)
                    {
                        cache.Clear();
                    }

                    converted = Rgba8.FromScaled(Pixel(model, value, colors).ToScaled());
                    cache[value] = converted;
                }

                target[x] = converted;
            }
        }

        // An alpha mask may follow: a second image block of one byte per pixel.
        if (data.Remaining > 78 && data.All[data.Position] == 'R' && data.All[data.Position + 1] == 'I')
        {
            data.Skip(14 + 8);
            uint mw = data.U32(), mh = data.U32();
            data.Skip(4);
            data.U32();
            data.Skip(4);
            uint msize = data.U32();
            data.Skip(32);
            if (mw == width && mh == height && msize <= data.Remaining && msize / mh >= mw)
            {
                ReadOnlySpan<byte> mask = data.Bytes((int)msize);
                int mstride = (int)(msize / mh);
                bool any = false;
                for (int y = 0; y < h; y++)
                {
                    ReadOnlySpan<byte> row = mask.Slice((h - 1 - y) * mstride, mstride);
                    Span<Rgba8> target = raster.Row(y);
                    for (int x = 0; x < w; x++)
                    {
                        target[x] = target[x] with { A = row[x] };
                        any |= row[x] != 0;
                    }
                }

                if (!any)
                {
                    raster.Dispose();
                    return new CdrImage(w, h) { Raster = null, Bits = null };
                }
            }
        }

        return new CdrImage(w, h) { Raster = raster };
    }

    /// <summary>A pixel value of an image's colour model as a colour (8.1's model table).</summary>
    private static RgbaF32 Pixel(uint model, uint value, CdrColors colors)
    {
        ushort as2 = model switch
        {
            1 or 10 or 8 or 9 => 0x05,
            2 => 0x04,
            3 => 0x03,
            4 => 0x06,
            5 => 0x09,
            6 => 0x08,
            7 => 0x07,
            11 => 0x12,
            _ => 0x05,
        };

        return colors.ToRgbOnce(new CdrColor(as2, 0, value));
    }

    /// <summary>
    /// Reads a two-colour pattern's bits (<c>bmpf</c>, 5.4): its id, then a 1-bit image whose pixels are the record's last bytes,
    /// rows to whole bytes, the first stored row the top of the tile. A set bit is 1.
    /// </summary>
    public static (uint Id, int Width, int Height, byte[] Bits) ReadPattern(ref CdrData data)
    {
        uint id = data.U32();
        int start = data.Position;
        data.U32();
        int width = data.S32(), height = data.S32();
        data.Skip(2);
        int bpp = data.U16();
        data.Skip(4);
        uint size = data.U32();
        height = height == int.MinValue ? 0 : Math.Abs(height);
        if (bpp != 1 || width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            throw new NotSupportedException("the pattern is not a 1-bit image of a sensible size");
        }

        int stride = (width + 7) / 8;
        if (size < (long)stride * height || size > data.Length - start)
        {
            size = (uint)(stride * height);
        }

        if (size > data.Length - start)
        {
            throw new CdrTruncatedException("the pattern's bits run past the record");
        }

        ReadOnlySpan<byte> pixels = data.All[(data.Length - (int)size)..];
        stride = (int)(size / height);
        byte[] bits = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bits[(y * width) + x] = (byte)((pixels[(y * stride) + (x >> 3)] >> (7 - (x & 7))) & 1);
            }
        }

        return (id, width, height, bits);
    }
}
