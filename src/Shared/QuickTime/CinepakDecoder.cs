using System;
using System.Buffers.Binary;

namespace Egami.QuickTime;

// 'cvid' (Cinepak), after Dr. Tim Ferguson's description: a frame header (flags, 24-bit length, width, height, strip
// count), then strips (id, size, rect) of chunks. A strip's or chunk's header is one byte of id and 24 bits of size
// (the second id byte of the description is 0 while the size fits 16 bits). Codebook chunks (0x20xx) fill the V4 (bit 0x0200 clear) or V1
// codebook with 2x2 entries: four luma values plus signed U and V (6 bytes), or four values only (bit 0x0400: grayscale
// or palette indices); bit 0x0100 marks a partial update gated by 32-bit masks. Vector chunks cover the strip's 4x4
// blocks in raster order: 0x3000 with a mask bit per block (1: four V4 indices, 0: one V1 index), 0x3100 with a skip bit
// before each, 0x3200 V1 only. A V1 entry is scaled up 2x; color is R = Y + 2V, G = Y - U/2 - V (U/2 truncated),
// B = Y + 2U.
//
// Each strip number keeps its codebooks from frame to frame. With bit 0 of the frame flags clear, a strip after the
// first starts from the codebooks of the strip before it. Strips past the last book share it, so a damaged strip count
// cannot take much memory; with one book every strip reads and writes the same, as a still picture is read.
internal sealed class CinepakDecoder(int books)
{
    public const int MaxBooks = 32;

    private readonly Entry[]?[] _v4 = new Entry[]?[books];
    private readonly Entry[]?[] _v1 = new Entry[]?[books];

    private struct Entry
    {
        public byte Y0, Y1, Y2, Y3;
        public sbyte U, V;
    }

    public void Reset()
    {
        for (int i = 0; i < _v4.Length; i++)
        {
            _v4[i]?.AsSpan().Clear();
            _v1[i]?.AsSpan().Clear();
        }
    }

    // data is at least 10 bytes. palette is for depths up to 8; gray makes a value a level.
    public void Decode<TCanvas>(ReadOnlySpan<byte> data, RgbaColor[]? palette, bool gray, TCanvas canvas)
        where TCanvas : struct, IQuickTimeCanvas
    {
        bool carry = (data[0] & 1) == 0;
        int strips = Word(data, 8);
        int p = 10, top = 0;
        for (int s = 0; s < strips && p + 12 <= data.Length; s++)
        {
            int slot = Math.Min(s, _v4.Length - 1);
            Entry[] v4 = _v4[slot] ??= new Entry[256];
            Entry[] v1 = _v1[slot] ??= new Entry[256];
            if (carry && s > 0 && s < _v4.Length)
            {
                _v4[slot - 1].CopyTo(v4.AsSpan());
                _v1[slot - 1].CopyTo(v1.AsSpan());
            }

            int size = Size(data, p);
            int y1 = Word(data, p + 4), y2 = Word(data, p + 8);
            int x2 = Word(data, p + 10);
            int stripHeight = y2 - y1;
            if (stripHeight <= 0)
            {
                stripHeight = canvas.Height - top;
            }

            int end = Math.Min(data.Length, p + size);
            int c = p + 12;
            while (c + 4 <= end)
            {
                int id = data[c] << 8;
                int chunkSize = Size(data, c);
                if (chunkSize < 4)
                {
                    break;
                }

                int chunkEnd = Math.Min(end, c + chunkSize);
                ReadOnlySpan<byte> chunk = data[(c + 4)..chunkEnd];
                if ((id & 0xF000) == 0x2000)
                {
                    ReadCodebook((id & 0x0200) != 0 ? v1 : v4, chunk, (id & 0x0400) != 0, (id & 0x0100) != 0);
                }
                else if ((id & 0xF000) == 0x3000)
                {
                    Vectors(canvas, chunk, id, v4, v1, top, stripHeight, Math.Min(x2 > 0 ? x2 : canvas.Width, canvas.Width), palette, gray);
                }

                c = chunkEnd;
            }

            top += stripHeight;
            p += Math.Max(size, 12);
        }
    }

    private static int Word(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

    // The 24-bit size of the strip or chunk whose header starts at a byte.
    private static int Size(ReadOnlySpan<byte> data, int at) => (data[at + 1] << 16) | Word(data, at + 2);

    private static void ReadCodebook(Entry[] book, ReadOnlySpan<byte> chunk, bool fourBytes, bool partial)
    {
        int entrySize = fourBytes ? 4 : 6, p = 0;
        if (!partial)
        {
            for (int index = 0; p + entrySize <= chunk.Length && index < 256; index++, p += entrySize)
            {
                book[index] = ReadEntry(chunk[p..], fourBytes);
            }

            return;
        }

        for (int index = 0; p + 4 <= chunk.Length && index < 256;)
        {
            uint mask = BinaryPrimitives.ReadUInt32BigEndian(chunk[p..]);
            p += 4;
            for (int bit = 31; bit >= 0 && index < 256; bit--, index++)
            {
                if ((mask >> bit & 1) != 0)
                {
                    if (p + entrySize > chunk.Length)
                    {
                        return;
                    }

                    book[index] = ReadEntry(chunk[p..], fourBytes);
                    p += entrySize;
                }
            }
        }
    }

    private static Entry ReadEntry(ReadOnlySpan<byte> data, bool fourBytes)
    {
        var e = new Entry { Y0 = data[0], Y1 = data[1], Y2 = data[2], Y3 = data[3] };
        if (!fourBytes)
        {
            e.U = (sbyte)data[4];
            e.V = (sbyte)data[5];
        }

        return e;
    }

    // A vector chunk, read in order: a 32-bit mask before each 32 flags, then the codebook indices.
    private static void Vectors<TCanvas>(TCanvas canvas, ReadOnlySpan<byte> data, int id, Entry[] v4, Entry[] v1, int top,
        int height, int width, RgbaColor[]? palette, bool gray)
        where TCanvas : struct, IQuickTimeCanvas
    {
        int blocksWide = (width + 3) / 4, blocks = blocksWide * ((height + 3) / 4);
        var chunk = new QuickTimeReader(data, 0);
        uint mask = 0;
        int bits = 0;
        for (int block = 0; block < blocks && chunk.Remaining > 0; block++)
        {
            int bx = block % blocksWide * 4, by = top + block / blocksWide * 4;
            bool useV4 = false;
            if (id != 0x3200)
            {
                int flag = NextBit(ref chunk, ref mask, ref bits);
                if (flag < 0)
                {
                    return;
                }

                if (id == 0x3100)
                {
                    if (flag == 0)
                    {
                        continue;
                    }

                    flag = NextBit(ref chunk, ref mask, ref bits);
                    if (flag < 0)
                    {
                        return;
                    }
                }

                useV4 = flag != 0;
            }

            if (useV4)
            {
                if (chunk.Remaining < 4)
                {
                    return;
                }

                ReadOnlySpan<byte> four = chunk.ReadBytes(4);
                for (int q = 0; q < 4; q++)
                {
                    Put2x2(canvas, bx + ((q & 1) * 2), by + ((q >> 1) * 2), v4[four[q]], palette, gray);
                }
            }
            else
            {
                if (chunk.Remaining < 1)
                {
                    return;
                }

                Entry e = v1[chunk.ReadByte()];
                for (int q = 0; q < 4; q++)
                {
                    byte y = q switch { 0 => e.Y0, 1 => e.Y1, 2 => e.Y2, _ => e.Y3 };
                    var solid = new Entry { Y0 = y, Y1 = y, Y2 = y, Y3 = y, U = e.U, V = e.V };
                    Put2x2(canvas, bx + ((q & 1) * 2), by + ((q >> 1) * 2), solid, palette, gray);
                }
            }
        }
    }

    // The next flag, or -1 when the chunk ends before the mask that holds it.
    private static int NextBit(ref QuickTimeReader chunk, ref uint mask, ref int bits)
    {
        if (bits == 0)
        {
            if (chunk.Remaining < 4)
            {
                return -1;
            }

            mask = chunk.ReadUInt32();
            bits = 32;
        }

        bits--;
        return (int)(mask >> bits) & 1;
    }

    private static void Put2x2<TCanvas>(TCanvas canvas, int x, int y, Entry e, RgbaColor[]? palette, bool gray)
        where TCanvas : struct, IQuickTimeCanvas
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
                c = new RgbaColor(Clamp(lum + (2 * e.V)), Clamp(lum - (e.U / 2) - e.V), Clamp(lum + (2 * e.U)));
            }

            canvas.Set(x + (k & 1), y + (k >> 1), c);
        }
    }

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);
}
