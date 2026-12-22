using System.IO.Compression;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>Draws an object's data into a region's pixel buffer (EN 300 743 7.2.5 and clause 9).</summary>
internal static class DvbObject
{
    /// <summary>
    /// Draws one field: pixel-data sub-blocks of run-length coded lines, every other line of the region from
    /// (<paramref name="left"/>, <paramref name="top"/>). Returns <see langword="false"/> when the data is damaged.
    /// </summary>
    public static bool DrawField(ReadOnlySpan<byte> data, DvbRegion region, int left, int top, bool nonModifying)
    {
        // The map tables hold until the data itself replaces them (clause 10.4 to 10.6).
        Span<byte> map24 = [0x0, 0x7, 0x8, 0xF];
        Span<byte> map28 = [0x00, 0x77, 0x88, 0xFF];
        Span<byte> map48 = stackalloc byte[16];
        for (int i = 0; i < 16; i++)
        {
            map48[i] = (byte)(i * 0x11);
        }

        Line line = new(region, left, top, nonModifying);
        while (!data.IsEmpty && line.Y < region.Height)
        {
            int type = data[0];
            data = data[1..];
            switch (type)
            {
                case 0x10:
                    // A region shallower than the codes takes their first bit and whether the next three are set.
                    if (!Codes2(ref data, ref line, region.Depth switch { 1 => default, 2 => map24, _ => map28 }))
                    {
                        return false;
                    }

                    break;
                case 0x11:
                    if (!Codes4(ref data, ref line, region.Depth == 3 ? map48 : default))
                    {
                        return false;
                    }

                    break;
                case 0x12:
                    if (!Codes8(ref data, ref line))
                    {
                        return false;
                    }

                    break;
                case 0x20:
                    if (data.Length < 2)
                    {
                        return false;
                    }

                    (map24[0], map24[1], map24[2], map24[3]) = ((byte)(data[0] >> 4), (byte)(data[0] & 15), (byte)(data[1] >> 4), (byte)(data[1] & 15));
                    data = data[2..];
                    break;
                case 0x21:
                    if (data.Length < 4)
                    {
                        return false;
                    }

                    data[..4].CopyTo(map28);
                    data = data[4..];
                    break;
                case 0x22:
                    if (data.Length < 16)
                    {
                        return false;
                    }

                    data[..16].CopyTo(map48);
                    data = data[16..];
                    break;
                case 0xF0:
                    line.End();
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Draws a progressively coded object: a zlib stream of PNG-filtered lines of 8 bit entries (7.2.5.3 and annex E).
    /// Returns <see langword="false"/> when the data is damaged.
    /// </summary>
    public static bool DrawProgressive(byte[] data, int offset, int count, int width, int height, DvbRegion region, int left, int top, bool nonModifying)
    {
        using ZLibStream zlib = new(new MemoryStream(data, offset, count, writable: false), CompressionMode.Decompress);
        byte[] line = new byte[width + 1], previous = new byte[width + 1];
        int last = region.Depth switch { 1 => 3, 2 => 15, _ => 255 };
        Line target = new(region, left, top, nonModifying);
        for (int y = 0; y < height && target.Y < region.Height; y++)
        {
            try
            {
                if (zlib.ReadAtLeast(line, line.Length, throwOnEndOfStream: false) < line.Length)
                {
                    return false;
                }
            }
            catch (InvalidDataException)
            {
                return false;
            }

            if (line[0] > 4)
            {
                return false;
            }

            Unfilter(line[0], line.AsSpan(1), previous.AsSpan(1));
            foreach (byte value in line.AsSpan(1))
            {
                target.Put(value & last, 1);
            }

            target.NextLine(1);
            (line, previous) = (previous, line);
        }

        return true;
    }

    // PNG's filters with one byte per pixel.
    private static void Unfilter(int filter, Span<byte> line, ReadOnlySpan<byte> above)
    {
        int left = 0, upperLeft = 0;
        for (int i = 0; i < line.Length; i++)
        {
            int up = above[i];
            int predicted = filter switch
            {
                1 => left,
                2 => up,
                3 => (left + up) >> 1,
                4 => Paeth(left, up, upperLeft),
                _ => 0,
            };
            line[i] = (byte)(line[i] + predicted);
            left = line[i];
            upperLeft = up;
        }

        static int Paeth(int a, int b, int c)
        {
            int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - (2 * c));
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    private static bool Codes2(ref ReadOnlySpan<byte> data, ref Line line, scoped ReadOnlySpan<byte> map)
    {
        Bits bits = new(data);
        while (true)
        {
            int color = bits.Read(2), length = 1;
            if (color == 0)
            {
                if (bits.Read(1) == 1)
                {
                    length = bits.Read(3) + 3;
                    color = bits.Read(2);
                }
                else if (bits.Read(1) == 0)
                {
                    switch (bits.Read(2))
                    {
                        case 0:
                            data = data[bits.Bytes..];
                            return !bits.Over;
                        case 1:
                            length = 2;
                            break;
                        case 2:
                            length = bits.Read(4) + 12;
                            color = bits.Read(2);
                            break;
                        default:
                            length = bits.Read(8) + 29;
                            color = bits.Read(2);
                            break;
                    }
                }
            }

            if (bits.Over)
            {
                return false;
            }

            line.Put(map.IsEmpty ? color : map[color], length);
        }
    }

    private static bool Codes4(ref ReadOnlySpan<byte> data, ref Line line, scoped ReadOnlySpan<byte> map)
    {
        Bits bits = new(data);
        int depth = line.Depth;
        while (true)
        {
            int color = bits.Read(4), length = 1;
            if (color == 0)
            {
                if (bits.Read(1) == 0)
                {
                    int run = bits.Read(3);
                    if (run == 0)
                    {
                        data = data[bits.Bytes..];
                        return !bits.Over;
                    }

                    length = run + 2;
                }
                else if (bits.Read(1) == 0)
                {
                    length = bits.Read(2) + 4;
                    color = bits.Read(4);
                }
                else
                {
                    switch (bits.Read(2))
                    {
                        case 0:
                            break;
                        case 1:
                            length = 2;
                            break;
                        case 2:
                            length = bits.Read(4) + 9;
                            color = bits.Read(4);
                            break;
                        default:
                            length = bits.Read(8) + 25;
                            color = bits.Read(4);
                            break;
                    }
                }
            }

            if (bits.Over)
            {
                return false;
            }

            if (depth == 1)
            {
                color = (color & 8) >> 2 | ((color & 7) != 0 ? 1 : 0);
            }

            line.Put(map.IsEmpty ? color : map[color], length);
        }
    }

    private static bool Codes8(ref ReadOnlySpan<byte> data, ref Line line)
    {
        int at = 0, depth = line.Depth;
        while (at < data.Length)
        {
            int color = data[at++], length = 1;
            if (color == 0)
            {
                if (at >= data.Length)
                {
                    break;
                }

                int flags = data[at++];
                length = flags & 0x7F;
                if ((flags & 0x80) != 0)
                {
                    if (at >= data.Length)
                    {
                        break;
                    }

                    color = data[at++];
                }
                else if (length == 0)
                {
                    data = data[at..];
                    return true;
                }
            }

            // Shallower regions: the first bit and whether the next three are set (2 bit), or the first four bits (4 bit).
            color = depth switch { 1 => (color & 0x80) >> 6 | ((color & 0x70) != 0 ? 1 : 0), 2 => color >> 4, _ => color };
            line.Put(color, length);
        }

        return false;
    }

    /// <summary>Where the next pixel of an object goes.</summary>
    private struct Line(DvbRegion region, int left, int top, bool nonModifying)
    {
        private readonly int _left = left;
        private int _x = left;

        public int Y { get; private set; } = top;

        public readonly int Depth => region.Depth;

        public void Put(int color, int length)
        {
            int to = Math.Min(_x + length, region.Width);

            // Entry 1 leaves what is there when the object says so.
            if (to > _x && Y < region.Height && !(nonModifying && color == 1))
            {
                region.Pixels.AsSpan((Y * region.Width) + _x, to - _x).Fill((byte)color);
            }

            _x = Math.Min(_x + length, region.Width);
        }

        // A field has every other line.
        public void End() => NextLine(2);

        public void NextLine(int step)
        {
            _x = _left;
            Y += step;
        }
    }

    /// <summary>Reads bits, first bit first; past the end they are zero and <see cref="Over"/> is set.</summary>
    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;

        public bool Over { get; private set; }

        /// <summary>Gets the bytes read, the last one whole.</summary>
        public readonly int Bytes => Math.Min((_at + 7) >> 3, _data.Length);

        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++, _at++)
            {
                if (_at >> 3 >= _data.Length)
                {
                    Over = true;
                    value <<= 1;
                    continue;
                }

                value = value << 1 | (_data[_at >> 3] >> (7 - (_at & 7)) & 1);
            }

            return value;
        }
    }
}
