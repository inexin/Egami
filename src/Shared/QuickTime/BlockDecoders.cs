using System;
using System.Buffers.Binary;

namespace Egami.QuickTime;

// 'rle ' (Animation): a u32 chunk size (bit 31 set: pass the chunk over), an s16 count of the header bytes that
// follow (0: every line; else the starting line at +6 and the line count at +10, 0 meaning the picture's height), then
// per line a skip byte (0 ends the frame; else skip - 1 units) and RLE codes until -1: 0 = another skip byte, n > 0 =
// n literal units, n < -1 = the next unit repeated -n times. A unit is 16 pixels at 2 bits, 8 at 4 bits, 4 at 8 bits,
// else one pixel (RGB 555, RGB, ARGB). At 2, 4 and 8 bits a skip of 0 after code 0 ends the line, and code 0 first on
// a line skips one unit more. 1 bit has no skip bytes or line ends: (skip, code) byte pairs, the skip in units of 16
// pixels, its top bit starting the next line; code 0 is one literal unit, -1 nothing, and a line starting with 0x0000
// or 0x8000 ends the frame. Skipped pixels keep what the canvas holds, and data too short for a header changes nothing.
// What Apple's decompressor does beyond that is not copied: runs past the right edge are cut off here.
internal static class AnimationDecoder
{
    // The bits of a pixel of an image description depth (33 to 40 is grayscale of 1 to 8 bits).
    public static bool Supports(int depth) => (depth > 32 ? depth - 32 : depth) is 1 or 2 or 4 or 8 or 16 or 24 or 32;

    // depth is the image description's (33 to 40 is grayscale); Supports must accept it.
    public static void Decode<TCanvas>(ReadOnlySpan<byte> data, int depth, ReadOnlySpan<RgbaColor> palette, bool keepAlpha, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        (int unitBytes, int unitPixels) = (depth > 32 ? depth - 32 : depth) switch
        {
            1 => (2, 16),
            2 => (4, 16),
            4 => (4, 8),
            8 => (4, 4),
            16 => (2, 1),
            24 => (3, 1),
            32 => (4, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(depth)),
        };
        if (data.Length < 8)
        {
            return;
        }

        // Chunks marked with bit 31 are passed over, by the length in their low 24 bits.
        int start = 0;
        while ((data[start] & 0x80) != 0)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(data[start..]) & 0xFFFFFF;
            if (length < 4 || length > data.Length - start - 8)
            {
                return;
            }

            start += length;
        }

        int extra = BinaryPrimitives.ReadInt16BigEndian(data[(start + 4)..]);
        int y = 0, lines = canvas.Height;
        if (extra != 0)
        {
            // The count is all that says where the lines' data starts.
            if (extra < 0 || start + 6 + extra > data.Length || data.Length - start < 12)
            {
                return;
            }

            y = BinaryPrimitives.ReadInt16BigEndian(data[(start + 6)..]);
            int count = BinaryPrimitives.ReadInt16BigEndian(data[(start + 10)..]);
            lines = count == 0 ? canvas.Height : count;
        }

        var reader = new QuickTimeReader(data, start + 6 + extra);
        if (unitBytes == 2 && unitPixels == 16)
        {
            DecodeOneBit(reader, y, lines, depth, palette, keepAlpha, canvas);
            return;
        }

        for (; lines > 0 && reader.Remaining > 0; lines--, y++)
        {
            int skip = reader.ReadByte();
            if (skip == 0)
            {
                break;
            }

            int x = (skip - 1) * unitPixels;
            bool first = true;                                                      // no code of this line read yet
            while (reader.Remaining > 0)
            {
                int code = (sbyte)reader.ReadByte();
                if (code == -1)
                {
                    break;
                }

                if (code == 0)
                {
                    if (reader.Remaining == 0)
                    {
                        return;
                    }

                    int next = reader.ReadByte();
                    if (unitPixels > 1)
                    {
                        if (next == 0)
                        {
                            break;
                        }

                        x += first ? unitPixels : 0;
                    }

                    x += (next - 1) * unitPixels;
                }
                else if (code > 0 && unitPixels == 1 && unitBytes >= 3)
                {
                    int count = Math.Min(code, reader.Remaining / unitBytes);
                    canvas.Row(x, y, reader.ReadBytes(count * unitBytes), depth, keepAlpha);
                    if (count < code)
                    {
                        return;
                    }

                    x += count;
                }
                else if (code > 0)
                {
                    for (int i = 0; i < code; i++, x += unitPixels)
                    {
                        if (reader.Remaining < unitBytes)
                        {
                            return;
                        }

                        PutUnit(canvas, x, y, reader.ReadBytes(unitBytes), unitPixels, depth, palette, keepAlpha);
                    }
                }
                else
                {
                    if (reader.Remaining < unitBytes)
                    {
                        return;
                    }

                    ReadOnlySpan<byte> unit = reader.ReadBytes(unitBytes);
                    if (unitPixels == 1)
                    {
                        canvas.Fill(x, y, -code, QuickTimePixels.Pixel(unit, 0, depth, palette, keepAlpha));
                        x -= code;
                        continue;
                    }

                    for (int i = 0; i < -code; i++, x += unitPixels)
                    {
                        PutUnit(canvas, x, y, unit, unitPixels, depth, palette, keepAlpha);
                    }
                }

                first = false;
            }
        }
    }

    private static void DecodeOneBit<TCanvas>(QuickTimeReader reader, int y, int lines, int depth,
        ReadOnlySpan<RgbaColor> palette, bool keepAlpha, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int x = 0;
        for (bool start = true; lines > 0 && reader.Remaining >= 2; start = false)
        {
            int skip = reader.ReadByte(), code = (sbyte)reader.ReadByte();
            bool lineStart = start;                                  // the first pair's top bit moves no line
            if (!start && (skip & 0x80) != 0)
            {
                x = 0;
                y++;
                if (--lines == 0)
                {
                    return;
                }

                lineStart = true;
            }

            if (lineStart && (skip & 0x7F) == 0 && code == 0)
            {
                return;
            }

            // Past the right edge nothing is painted; stopping there keeps x from running away.
            x = Math.Min(x + ((skip & 0x7F) * 16), canvas.Width);
            int count = code == 0 ? 1 : code == -1 ? 0 : Math.Abs(code);
            ReadOnlySpan<byte> unit = default;
            for (int i = 0; i < count; i++, x += 16)
            {
                if (code >= 0 || i == 0)
                {
                    if (reader.Remaining < 2)
                    {
                        return;
                    }

                    unit = reader.ReadBytes(2);
                }

                PutUnit(canvas, x, y, unit, 16, depth, palette, keepAlpha);
            }
        }
    }

    private static void PutUnit<TCanvas>(TCanvas canvas, int x, int y, ReadOnlySpan<byte> unit, int pixels, int depth,
        ReadOnlySpan<RgbaColor> palette, bool keepAlpha)
        where TCanvas : struct, IQuickTimeCanvas
    {
        for (int k = 0; k < pixels && x + k < canvas.Width; k++)
        {
            canvas.Set(x + k, y, QuickTimePixels.Pixel(unit, k, depth, palette, keepAlpha));
        }
    }
}

// 'rpza' (Road Pizza, Apple Video): 0xE1 and a 24-bit length, then opcodes over 4x4 blocks in raster order. RGB 555
// colors; a two-color block interpolates colors 1 and 2 as (11 A + 21 B) >> 5 and (21 A + 11 B) >> 5 per component, and
// takes 2-bit indices, most significant first, one byte per row. Skipped blocks keep what the canvas holds.
internal static class AppleVideoDecoder
{
    public static bool IsFrame(ReadOnlySpan<byte> data) => data.Length >= 4 && data[0] == 0xE1;

    // Whether the frame paints every block, so that nothing of the picture before it is left.
    public static bool PaintsEveryBlock(ReadOnlySpan<byte> data, int width, int height)
    {
        if (!IsFrame(data))
        {
            return false;
        }

        long total = (long)((width + 3) / 4) * ((height + 3) / 4), block = 0;
        var reader = new QuickTimeReader(data, 4);
        while (reader.Remaining > 0 && block < total)
        {
            int op = reader.ReadByte();
            int n = (op & 0x1F) + 1;
            int bytes;
            if ((op & 0x80) == 0)
            {
                // Color A's second byte, then color B and 2-bit indices, or the other 15 colors.
                if (reader.Remaining < 2)
                {
                    return false;
                }

                reader.ReadByte();
                bytes = (reader.Peek() & 0x80) != 0 ? 6 : 30;
                n = 1;
            }
            else if ((op & 0xE0) == 0xA0)
            {
                bytes = 2;
            }
            else if ((op & 0xE0) == 0xC0)
            {
                bytes = 4 + (4 * n);
            }
            else
            {
                return false;                                  // a skip, or the undefined 0xE0
            }

            if (reader.Remaining < bytes)
            {
                return false;
            }

            reader.ReadBytes(bytes);
            block += n;
        }

        return block >= total;
    }

    // data must be a frame (IsFrame).
    public static void Decode<TCanvas>(ReadOnlySpan<byte> data, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int blocksWide = (canvas.Width + 3) / 4, total = blocksWide * ((canvas.Height + 3) / 4);
        var reader = new QuickTimeReader(data, 4);                                     // past 0xE1 and the length
        Span<int> colors = stackalloc int[16];
        int block = 0;
        while (reader.Remaining > 0 && block < total)
        {
            int op = reader.ReadByte();
            if ((op & 0x80) == 0)
            {
                int a = ((op << 8) | reader.ReadByte()) & 0x7FFF;                         // the opcode byte starts color A
                if ((reader.Peek() & 0x80) != 0)
                {
                    FourColor(canvas, block, blocksWide, a, Word(ref reader), reader.ReadBytes(4));
                }
                else
                {
                    colors[0] = a;
                    for (int i = 1; i < 16; i++)
                    {
                        colors[i] = Word(ref reader);
                    }

                    int bx = block % blocksWide * 4, by = block / blocksWide * 4;
                    for (int i = 0; i < 16; i++)
                    {
                        canvas.Set(bx + (i & 3), by + (i >> 2), QuickTimePixels.Rgb555(colors[i]));
                    }
                }

                block++;
                continue;
            }

            int n = (op & 0x1F) + 1;
            switch (op & 0xE0)
            {
                case 0x80:
                    block += n;
                    break;
                case 0xA0:
                    {
                        RgbaColor color = QuickTimePixels.Rgb555(Word(ref reader));
                        for (int i = 0; i < n; i++, block++)
                        {
                            int bx = block % blocksWide * 4, by = block / blocksWide * 4;
                            for (int k = 0; k < 16; k++)
                            {
                                canvas.Set(bx + (k & 3), by + (k >> 2), color);
                            }
                        }

                        break;
                    }

                case 0xC0:
                    {
                        int a = Word(ref reader), b = Word(ref reader);
                        for (int i = 0; i < n; i++)
                        {
                            FourColor(canvas, block++, blocksWide, a, b, reader.ReadBytes(4));
                        }

                        break;
                    }

                default:
                    return;                                    // 0xE0: undefined
            }
        }
    }

    private static int Word(ref QuickTimeReader reader) => reader.ReadUInt16() & 0x7FFF;

    private static void FourColor<TCanvas>(TCanvas canvas, int block, int blocksWide, int a, int b, ReadOnlySpan<byte> rows)
        where TCanvas : struct, IQuickTimeCanvas
    {
        ReadOnlySpan<int> colors = [b, Mix(a, b, 11, 21), Mix(a, b, 21, 11), a];
        int bx = block % blocksWide * 4, by = block / blocksWide * 4;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                canvas.Set(bx + x, by + y, QuickTimePixels.Rgb555(colors[(rows[y] >> (6 - (2 * x))) & 3]));
            }
        }
    }

    private static int Mix(int a, int b, int wa, int wb)
    {
        int Component(int shift) => (((((a >> shift) & 31) * wa) + (((b >> shift) & 31) * wb)) >> 5) << shift;
        return Component(10) | Component(5) | Component(0);
    }
}

// 'smc ' (Graphics): a flags byte and a 24-bit length, then opcodes over 4x4 blocks of 8-bit palette indices in
// raster order, with 256-entry circular caches of 2-, 4- and 8-color sets. The indices (16 a block) are the picture:
// video keeps them, so skipped blocks stay as they were.
internal static class GraphicsDecoder
{
    public const int PairBytes = 256 * 2, QuadBytes = 256 * 4, OctetBytes = 256 * 8;

    public static int Blocks(int width, int height) => ((width + 3) / 4) * ((height + 3) / 4);

    // indices holds 16 bytes for each of Blocks(width, height); data is at least 4 bytes. changed, one flag a block,
    // gets the blocks the frame writes.
    public static void Decode(ReadOnlySpan<byte> data, byte[] indices, byte[] pairs, byte[] quads, byte[] octets, bool[]? changed = null)
    {
        int total = indices.Length / 16;
        int pairPos = 0, quadPos = 0, octetPos = 0;
        var reader = new QuickTimeReader(data, 4);                                     // past the flags and length
        int block = 0;
        while (reader.Remaining > 0 && block < total)
        {
            int op = reader.ReadByte();
            int n = (op & 0x0F) + 1;
            int start = block;
            switch (op & 0xF0)
            {
                case 0x00:
                    block += n;
                    break;
                case 0x10:
                    block += reader.ReadByte() + 1;
                    break;
                case 0x20:
                case 0x30:
                    {
                        if ((op & 0xF0) == 0x30)
                        {
                            n = reader.ReadByte() + 1;
                        }

                        for (int i = 0; i < n; i++, block++)
                        {
                            Copy(indices, block - 1, block);
                        }

                        break;
                    }

                case 0x40:
                case 0x50:
                    {
                        if ((op & 0xF0) == 0x50)
                        {
                            n = reader.ReadByte() + 1;
                        }

                        int a = block - 2, b = block - 1;
                        for (int i = 0; i < n; i++)
                        {
                            Copy(indices, a, block++);
                            Copy(indices, b, block++);
                        }

                        break;
                    }

                case 0x60:
                case 0x70:
                    {
                        if ((op & 0xF0) == 0x70)
                        {
                            n = reader.ReadByte() + 1;
                        }

                        byte c = reader.ReadByte();
                        for (int i = 0; i < n; i++, block++)
                        {
                            if (block < total)
                            {
                                indices.AsSpan(block * 16, 16).Fill(c);
                            }
                        }

                        break;
                    }

                case 0x80:
                case 0x90:
                    {
                        int set;
                        if ((op & 0xF0) == 0x80)
                        {
                            set = pairPos;
                            pairs[2 * set] = reader.ReadByte();
                            pairs[(2 * set) + 1] = reader.ReadByte();
                            pairPos = (pairPos + 1) & 255;
                        }
                        else
                        {
                            set = reader.ReadByte();
                        }

                        for (int i = 0; i < n; i++, block++)
                        {
                            int flags = reader.ReadUInt16();
                            if (block < total)
                            {
                                for (int k = 0; k < 16; k++)
                                {
                                    indices[(block * 16) + k] = pairs[(2 * set) + ((flags >> (15 - k)) & 1)];
                                }
                            }
                        }

                        break;
                    }

                case 0xA0:
                case 0xB0:
                    {
                        int set;
                        if ((op & 0xF0) == 0xA0)
                        {
                            set = quadPos;
                            reader.ReadBytes(4).CopyTo(quads.AsSpan(4 * set));
                            quadPos = (quadPos + 1) & 255;
                        }
                        else
                        {
                            set = reader.ReadByte();
                        }

                        for (int i = 0; i < n; i++, block++)
                        {
                            uint flags = reader.ReadUInt32();
                            if (block < total)
                            {
                                for (int k = 0; k < 16; k++)
                                {
                                    indices[(block * 16) + k] = quads[(4 * set) + (int)((flags >> (30 - (2 * k))) & 3)];
                                }
                            }
                        }

                        break;
                    }

                case 0xC0:
                case 0xD0:
                    {
                        int set;
                        if ((op & 0xF0) == 0xC0)
                        {
                            set = octetPos;
                            reader.ReadBytes(8).CopyTo(octets.AsSpan(8 * set));
                            octetPos = (octetPos + 1) & 255;
                        }
                        else
                        {
                            set = reader.ReadByte();
                        }

                        Span<int> nib = stackalloc int[12];
                        for (int i = 0; i < n; i++, block++)
                        {
                            // Nibbles n0..nB of the 6 bytes: pixels 0-7 are n0 n1 n2 n4 n5 n6, pixels 8-15 n8 n9 nA n3 n7 nB.
                            ReadOnlySpan<byte> six = reader.ReadBytes(6);
                            for (int k = 0; k < 6; k++)
                            {
                                nib[2 * k] = six[k] >> 4;
                                nib[(2 * k) + 1] = six[k] & 15;
                            }

                            int a = (nib[0] << 20) | (nib[1] << 16) | (nib[2] << 12) | (nib[4] << 8) | (nib[5] << 4) | nib[6];
                            int b = (nib[8] << 20) | (nib[9] << 16) | (nib[10] << 12) | (nib[3] << 8) | (nib[7] << 4) | nib[11];
                            if (block < total)
                            {
                                for (int k = 0; k < 16; k++)
                                {
                                    indices[(block * 16) + k] = octets[(8 * set) + (((k < 8 ? a : b) >> (21 - (3 * (k & 7)))) & 7)];
                                }
                            }
                        }

                        break;
                    }

                case 0xE0:
                    {
                        for (int i = 0; i < n; i++, block++)
                        {
                            ReadOnlySpan<byte> pixels = reader.ReadBytes(16);
                            if (block < total)
                            {
                                pixels.CopyTo(indices.AsSpan(block * 16));
                            }
                        }

                        break;
                    }

                default:
                    block = total;                              // 0xF0: undefined
                    start = total;
                    break;
            }

            if (changed is not null && op >= 0x20 && start < total)
            {
                changed.AsSpan(start, Math.Min(block, total) - start).Fill(true);
            }
        }
    }

    // Paints the picture the indices hold: all of it, or the blocks flagged in changed, clearing the flags.
    public static void Paint<TCanvas>(ReadOnlySpan<byte> indices, ReadOnlySpan<RgbaColor> palette, TCanvas canvas, bool[]? changed = null)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int blocksWide = (canvas.Width + 3) / 4, total = indices.Length / 16;
        for (int b = 0; b < total; b++)
        {
            if (changed is not null)
            {
                if (!changed[b])
                {
                    continue;
                }

                changed[b] = false;
            }

            canvas.Block(b % blocksWide * 4, b / blocksWide * 4, indices.Slice(b * 16, 16), palette);
        }
    }

    private static void Copy(byte[] indices, int from, int to)
    {
        if (from >= 0 && to < indices.Length / 16)
        {
            Array.Copy(indices, from * 16, indices, to * 16, 16);
        }
    }
}

// 'raw ': rows of the description's depth; the row length is taken from the data (rows are usually padded to an even
// number of bytes). A short picture paints the rows it has.
internal static class RawPictureDecoder
{
    // The bytes of one row without padding.
    public static long MinRowBytes(int width, int depth) => depth switch
    {
        16 => width * 2L,
        24 => width * 3L,
        32 => width * 4L,
        _ => ((width * (long)(depth > 32 ? depth - 32 : depth)) + 7) / 8,
    };

    public static void Decode<TCanvas>(ReadOnlySpan<byte> data, int depth, ReadOnlySpan<RgbaColor> palette, bool keepAlpha, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int width = canvas.Width, height = canvas.Height;
        int minRow = (int)MinRowBytes(width, depth);
        int perRow = data.Length / height;
        int rowBytes = perRow >= minRow && perRow <= minRow + 3 ? perRow : (minRow + 1) & ~1;
        for (int y = 0; y < height && ((long)y * rowBytes) + minRow <= data.Length; y++)
        {
            ReadOnlySpan<byte> row = data.Slice(y * rowBytes, minRow);
            if (depth is 16 or 24 or 32)
            {
                canvas.Row(0, y, row, depth, keepAlpha);
                continue;
            }

            for (int x = 0; x < width; x++)
            {
                canvas.Set(x, y, QuickTimePixels.Pixel(row, x, depth, palette, keepAlpha));
            }
        }
    }
}
