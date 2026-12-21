using System;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.QuickTime;

// 'cvid' (Cinepak): a frame header (flags, 24-bit length, width, height, strip count), then strips (id, size,
// rect) of chunks. Codebook chunks (0x20xx) fill the V4 (bit 0x0200 clear) or V1 codebook with 2x2 entries:
// four luma values plus signed U and V (6 bytes), or four values only (bit 0x0400: grayscale / palette indices);
// bit 0x0100 marks a partial update gated by 32-bit masks. Vector chunks cover the strip's 4x4 blocks in raster
// order: 0x3000 with a mask bit per block (1: four V4 indices, 0: one V1 index), 0x3100 with a skip bit before
// each, 0x3200 V1 only. A V1 entry is scaled up 2x; color is R = Y + 2V, G = Y - U/2 - V (U/2 truncated), B = Y + 2U.
internal static class CinepakCodec
{
    private struct Entry
    {
        public byte Y0, Y1, Y2, Y3;
        public sbyte U, V;
    }

    public static RgbaBitmap? Decode(PictImageDescription d, byte[] data, DecodeBudget budget)
    {
        if (data.Length < 10)
        {
            return null;
        }

        var frame = new BigEndianReader(data);
        int strips = frame.ReadUInt16At(8);
        var v4 = new Entry[256];
        var v1 = new Entry[256];
        bool palette = d.Depth <= 8, gray = d.Depth > 32;
        var colors = palette ? QuickTimeCodecs.Palette(d) : null;
        var img = budget.CreateBitmap(d.Width, d.Height);
        int p = 10, top = 0;
        for (int s = 0; s < strips && p + 12 <= data.Length; s++)
        {
            int size = frame.ReadUInt16At(p + 2);
            int y1 = frame.ReadUInt16At(p + 4), y2 = frame.ReadUInt16At(p + 8);
            int x2 = frame.ReadUInt16At(p + 10);
            int stripHeight = y2 - y1;
            if (stripHeight <= 0)
            {
                stripHeight = d.Height - top;
            }

            int end = Math.Min(data.Length, p + size);
            int c = p + 12;
            while (c + 4 <= end)
            {
                int id = frame.ReadUInt16At(c);
                int chunkSize = frame.ReadUInt16At(c + 2);
                if (chunkSize < 4)
                {
                    break;
                }

                int chunkEnd = Math.Min(end, c + chunkSize);
                var chunk = data.AsMemory(c + 4, chunkEnd - c - 4);
                if ((id & 0xF000) == 0x2000)
                {
                    ReadCodebook((id & 0x0200) != 0 ? v1 : v4, chunk.ToArray(), (id & 0x0400) != 0, (id & 0x0100) != 0);
                }
                else if ((id & 0xF000) == 0x3000)
                {
                    Vectors(img, new BigEndianReader(chunk), id, v4, v1, top, stripHeight, Math.Min(x2 > 0 ? x2 : d.Width, d.Width), colors, gray);
                }

                c = chunkEnd;
            }
            top += stripHeight;
            p += Math.Max(size, 12);
        }
        return img;
    }

    private static void ReadCodebook(Entry[] book, byte[] chunk, bool fourBytes, bool partial)
    {
        int entrySize = fourBytes ? 4 : 6, p = 0, index = 0;
        var reader = new BigEndianReader(chunk);
        Entry Read()
        {
            var e = new Entry { Y0 = chunk[p], Y1 = chunk[p + 1], Y2 = chunk[p + 2], Y3 = chunk[p + 3] };
            if (!fourBytes)
            {
                e.U = (sbyte)chunk[p + 4];
                e.V = (sbyte)chunk[p + 5];
            }
            p += entrySize;
            return e;
        }
        if (!partial)
        {
            while (p + entrySize <= chunk.Length && index < 256)
            {
                book[index++] = Read();
            }

            return;
        }
        while (p + 4 <= chunk.Length && index < 256)
        {
            uint mask = reader.ReadUInt32At(p);
            p += 4;
            for (int bit = 31; bit >= 0 && index < 256; bit--, index++)
            {
                if ((mask >> bit & 1) != 0)
                {
                    if (p + entrySize > chunk.Length)
                    {
                        return;
                    }

                    book[index] = Read();
                }
            }
        }
    }

    // A vector chunk, read in order: a 32-bit mask before each 32 flags, then the codebook indices.
    private static void Vectors(RgbaBitmap img, BigEndianReader chunk, int id, Entry[] v4, Entry[] v1, int top,
        int height, int width, RgbaColor[]? palette, bool gray)
    {
        int blocksWide = (width + 3) / 4, blocks = blocksWide * ((height + 3) / 4);
        int block = 0;
        uint mask = 0;
        int bits = 0;
        bool NextBit()
        {
            if (bits == 0)
            {
                if (chunk.Remaining < 4)
                {
                    bits = -1;
                    return false;
                }
                mask = chunk.ReadUInt32();
                bits = 32;
            }
            bits--;
            return (mask >> bits & 1) != 0;
        }

        for (; block < blocks && chunk.Remaining > 0; block++)
        {
            int bx = block % blocksWide * 4, by = top + block / blocksWide * 4;
            bool useV4;
            if (id == 0x3200)
            {
                useV4 = false;
            }
            else if (id == 0x3100)
            {
                bool changed = NextBit();
                if (bits < 0)
                {
                    return;
                }

                if (!changed)
                {
                    continue;
                }

                useV4 = NextBit();
            }
            else
            {
                useV4 = NextBit();
            }

            if (bits < 0)
            {
                return;
            }

            if (useV4)
            {
                if (chunk.Remaining < 4)
                {
                    return;
                }

                var four = chunk.ReadBytes(4);
                for (int q = 0; q < 4; q++)
                {
                    Put2x2(img, bx + (q & 1) * 2, by + (q >> 1) * 2, v4[four[q]], palette, gray);
                }
            }
            else
            {
                if (chunk.Remaining < 1)
                {
                    return;
                }

                var e = v1[chunk.ReadByte()];
                for (int q = 0; q < 4; q++)
                {
                    byte y = q switch { 0 => e.Y0, 1 => e.Y1, 2 => e.Y2, _ => e.Y3 };
                    var solid = new Entry { Y0 = y, Y1 = y, Y2 = y, Y3 = y, U = e.U, V = e.V };
                    Put2x2(img, bx + (q & 1) * 2, by + (q >> 1) * 2, solid, palette, gray);
                }
            }
        }
    }

    private static void Put2x2(RgbaBitmap img, int x, int y, Entry e, RgbaColor[]? palette, bool gray)
    {
        for (int k = 0; k < 4; k++)
        {
            int lum = k switch { 0 => e.Y0, 1 => e.Y1, 2 => e.Y2, _ => e.Y3 };
            RgbaColor c;
            if (palette != null)
            {
                c = palette[lum % palette.Length];
            }
            else if (gray)
            {
                c = new RgbaColor((byte)lum, (byte)lum, (byte)lum);
            }
            else
            {
                c = new RgbaColor(Clamp(lum + 2 * e.V), Clamp(lum - e.U / 2 - e.V), Clamp(lum + 2 * e.U));
            }

            QuickTimeCodecs.Set(img, x + (k & 1), y + (k >> 1), c);
        }
    }

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);
}
