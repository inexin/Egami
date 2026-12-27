using Egami.Fonts.Color;
using Egami.Fonts.Parsing;
using Egami.Fonts.Subsetting;
using Egami.Pixels;

namespace Egami.Fonts.TeX;

// PK and GF glyphs: the pixels as outlines, so the font scales and embeds, and the bitmaps themselves as an EBLC and EBDT
// strike at the size's pixels per em.
internal sealed partial class TexTypefaceBuilder
{
    private long _pixels;

    private EmbeddedBitmap? DrawBitmap(int code, OutlineRecorder outline)
    {
        TexBitmapFont bitmaps = _font.BitmapFont!;
        double pixelsPerEm = bitmaps.HorizontalPixelsPerPoint * bitmaps.DesignSize.Value;
        if (!(pixelsPerEm > 0) || !bitmaps.TryGetGlyph(code, out TexBitmapGlyph? glyph))
        {
            _limits |= TexTypefaceLimits.MissingGlyphs;
            return null;
        }

        // All the characters together may be as large as one frame.
        SafetyLimits limits = (_font.Library.LoadOptions.Context ?? _font.Library.LoadOptions.EffectiveContext).Limits;
        _pixels += (long)glyph.MaskWidth * glyph.MaskHeight;
        if (_pixels > limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limits.MaxPixels, _pixels);
        }

        using Raster<Gray8>? mask = glyph.CreateMask(_font.Library.LoadOptions.Context);
        if (mask is null)
        {
            return null;
        }

        // A device may have other pixels down than across, as a 240 by 216 dpi printer has.
        float unit = (float)(UnitsPerEm / pixelsPerEm);
        float unitY = (float)(UnitsPerEm / (VerticalPixelsPerPoint(bitmaps) * bitmaps.DesignSize.Value));
        int width = mask.Width, height = mask.Height, rowBytes = (width + 7) / 8;

        // The strike holds no glyph over 255 pixels either way, so a larger one needs its outline only.
        byte[] bits = width <= 255 && height <= 255 ? new byte[rowBytes * height] : [];

        // Runs of ink; a run the rows below repeat makes one rectangle with them.
        var open = new Dictionary<(int Left, int Right), int>();
        var now = new HashSet<(int Left, int Right)>();
        for (int y = 0; y <= height; y++)
        {
            now.Clear();
            if (y < height)
            {
                Span<Gray8> row = mask.Row(y);
                for (int x = 0, start = -1; x <= width; x++)
                {
                    if (x < width && row[x].L >= 128)
                    {
                        if (bits.Length > 0)
                        {
                            bits[(y * rowBytes) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        }

                        start = start < 0 ? x : start;
                    }
                    else if (start >= 0)
                    {
                        now.Add((start, x));
                        start = -1;
                    }
                }
            }

            foreach (((int Left, int Right) run, int top) in open.ToArray())
            {
                if (!now.Contains(run))
                {
                    Rectangle(
                        outline, (run.Left - glyph.XOffset) * unit, (glyph.YOffset + 1 - y) * unitY,
                        (run.Right - glyph.XOffset) * unit, (glyph.YOffset + 1 - top) * unitY);
                    open.Remove(run);
                }
            }

            foreach ((int Left, int Right) run in now)
            {
                open.TryAdd(run, y);
            }
        }

        return new EmbeddedBitmap(width, height, -glyph.XOffset, glyph.YOffset + 1, 0, bits);
    }

    private static double VerticalPixelsPerPoint(TexBitmapFont bitmaps) =>
        bitmaps.VerticalPixelsPerPoint > 0 ? bitmaps.VerticalPixelsPerPoint : bitmaps.HorizontalPixelsPerPoint;

    // One strike of 1-bit glyphs with small metrics (image format 1, index format 1), when its size and theirs fit its bytes.
    private void AddStrike(SortedDictionary<uint, byte[]> tables)
    {
        if (_font.Kind != TexFontKind.Bitmap)
        {
            return;
        }

        TexBitmapFont bitmaps = _font.BitmapFont!;
        double pixelsPerEm = Math.Round(bitmaps.HorizontalPixelsPerPoint * bitmaps.DesignSize.Value);
        double pixelsPerEmDown = Math.Round(VerticalPixelsPerPoint(bitmaps) * bitmaps.DesignSize.Value);
        if (pixelsPerEm is not (>= 1 and <= 255) || pixelsPerEmDown is not (>= 1 and <= 255))
        {
            _limits |= TexTypefaceLimits.NoBitmapStrike;
            return;
        }

        int count = _glyphs.Count;
        var data = new ByteWriter();
        data.U32(0x00020000);
        var offsets = new List<int>(count) { 0 };
        int above = 0, below = 0, widest = 0;
        for (int g = 1; g < count; g++)
        {
            if (_glyphs[g].Bitmap is { } bitmap)
            {
                int advance = (int)Math.Round(_glyphs[g].Advance * pixelsPerEm / UnitsPerEm);
                if (bitmap.Width <= 255 && bitmap.Height <= 255 && bitmap.BearingX is >= -128 and <= 127 &&
                    bitmap.BearingY is >= -128 and <= 127 && advance is >= 0 and <= 255)
                {
                    data.U8(bitmap.Height);
                    data.U8(bitmap.Width);
                    data.U8(bitmap.BearingX);
                    data.U8(bitmap.BearingY);
                    data.U8(advance);
                    data.Bytes(bitmap.Coverage);
                    above = Math.Max(above, bitmap.BearingY);
                    below = Math.Max(below, bitmap.Height - bitmap.BearingY);
                    widest = Math.Max(widest, bitmap.Width);
                }
                else
                {
                    _limits |= TexTypefaceLimits.NoBitmapStrike;
                }
            }

            offsets.Add(data.Length - 4);
        }

        if (data.Length == 4)
        {
            return;
        }

        const int Header = 8, SizeRecord = 48, ArrayRecord = 8;
        int subtable = 8 + (4 * offsets.Count);
        var location = new ByteWriter();
        location.U32(0x00020000);
        location.U32(1);
        location.U32(Header + SizeRecord);
        location.U32((uint)(ArrayRecord + subtable));
        location.U32(1);
        location.U32(0);
        for (int direction = 0; direction < 2; direction++)
        {
            location.U8(above);
            location.U8(-Math.Min(below, 127));
            location.U8(widest);
            for (int i = 0; i < 9; i++)
            {
                location.U8(0);
            }
        }

        location.U16(1);
        location.U16(count - 1);
        location.U8((int)pixelsPerEm);
        location.U8((int)pixelsPerEmDown);
        location.U8(1); // Bit depth.
        location.U8(1); // Horizontal metrics.
        location.U16(1);
        location.U16(count - 1);
        location.U32(ArrayRecord);
        location.U16(1); // Index format.
        location.U16(1); // Image format.
        location.U32(4);
        foreach (int offset in offsets)
        {
            location.U32((uint)offset);
        }

        tables[Tag("EBLC")] = location.ToArray();
        tables[Tag("EBDT")] = data.ToArray();
    }
}
