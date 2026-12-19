using System.Buffers.Binary;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>A plane of a tile, or one band of it.</summary>
internal sealed record Arw6Plane(int Width, int Height, int[] Values)
{
    public Arw6Plane(int width, int height)
        : this(width, height, new int[width * height])
    {
    }

    public int[] Row(int y) => Values.AsSpan(y * Width, Width).ToArray();
}

/// <summary>
/// The quantiser index of each band: per plane (green mean, two chroma) the HL, LH and HH bands of levels 3, 2 and 1, and
/// the residual's. <see cref="Camera"/> holds the values camera files use.
/// </summary>
internal sealed record Arw6Quantisers(int[][] Level3, int[][] Level2, int[][] Level1, int Residual)
{
    public static Arw6Quantisers None { get; } = new(Same(0, 0, 0), Same(0, 0, 0), Same(0, 0, 0), 0);

    public static Arw6Quantisers Camera { get; } = new(Same(0, 0, 0), Same(0, 0, 1), [[1, 1, 2], [2, 2, 3], [2, 2, 3]], 2);

    private static int[][] Same(int hl, int lh, int hh) => [[hl, lh, hh], [hl, lh, hh], [hl, lh, hh]];
}

/// <summary>
/// One tile's coefficients: per plane the ten bands (0 the lowest, then HL, LH and HH of levels 3, 2 and 1) and the residual,
/// as quantised values.
/// </summary>
internal sealed record Arw6Bands(Arw6Plane[][] Planes, Arw6Plane Residual);

/// <summary>Builds ARW6 tiles and files, as craft-raw's test encoder lays them out, to make test data for the decoder.</summary>
internal static class Arw6Encoder
{
    /// <summary>The lifting phase of each level for a first-half shift.</summary>
    public static int[] Phases(int shift)
    {
        int first = shift % 2, second = (2 + shift - first) / 2 % 2;
        int third = ((((6 + shift) % 8) - first) / 2) - second;
        return [first, second, ((third / 2 % 2) + 2) % 2];
    }

    /// <summary>The forward transform of a plane: three levels, each horizontal first, then vertical with the level's phase.</summary>
    public static Arw6Plane[] Forward(Arw6Plane plane, int shift)
    {
        int[] phases = Phases(shift);
        Arw6Plane[] bands = new Arw6Plane[10];
        Arw6Plane low = plane;
        for (int level = 1; level <= 3; level++)
        {
            (Arw6Plane across, Arw6Plane details) = Split(low, 0, false);
            (Arw6Plane ll, Arw6Plane lh) = Split(across, phases[level - 1], true);
            (Arw6Plane hl, Arw6Plane hh) = Split(details, phases[level - 1], true);
            int first = 7 - (3 * (level - 1));
            (bands[first], bands[first + 1], bands[first + 2]) = (hl, lh, hh);
            low = ll;
        }

        bands[0] = low;
        return bands;
    }

    private static (Arw6Plane Low, Arw6Plane High) Split(Arw6Plane plane, int phase, bool vertical)
    {
        int lines = vertical ? plane.Width : plane.Height, length = vertical ? plane.Height : plane.Width;
        int lows = (length + 1 - phase) / 2, highs = length - lows;
        Arw6Plane low = vertical ? new(lines, lows) : new(lows, lines), high = vertical ? new(lines, highs) : new(highs, lines);
        for (int i = 0; i < lines; i++)
        {
            int[] line = [.. Enumerable.Range(0, length).Select(k => plane.Values[vertical ? (k * plane.Width) + i : (i * plane.Width) + k])];
            (int[] l, int[] h) = LlvcEncoder.Forward(line, phase);
            foreach ((Arw6Plane band, int[] values) in new[] { (low, l), (high, h) })
            {
                for (int k = 0; k < values.Length; k++)
                {
                    band.Values[vertical ? (k * band.Width) + i : (i * band.Width) + k] = values[k];
                }
            }
        }

        return (low, high);
    }

    /// <summary>The number of halves a tile's streams have.</summary>
    private static int Halves(int rows, int shift) => 2 * ((((Math.Max(rows - 2 - shift, 0) + 7) / 8) + 2) / 2);

    /// <summary>Encodes one tile of <paramref name="bands"/>, whose values are quantised already.</summary>
    public static byte[] Tile(Arw6Bands bands, int shift, Arw6Quantisers quantisers)
    {
        int[] phases = Phases(shift);
        int rows = bands.Residual.Height;
        List<(byte[] Data, int[] Qi)>[] streams = [.. Enumerable.Range(0, 13).Select(_ => new List<(byte[], int[])>())];
        for (int n = 0; n < Halves(rows, shift); n++)
        {
            // The plane rows of this half, and the rows of each level's low and high bands they make.
            int[] here = [.. Enumerable.Range((8 * n) - 6 + shift, 8).Where(t => t >= 0 && t < rows)];
            int[][] lows = new int[4][], highs = new int[4][];
            lows[0] = here;
            for (int level = 1; level <= 3; level++)
            {
                int p = phases[level - 1];
                lows[level] = [.. lows[level - 1].Where(t => t % 2 == p).Select(t => (t - p) / 2)];
                highs[level] = [.. lows[level - 1].Where(t => t % 2 != p).Select(t => (t - (1 - p)) / 2)];
            }

            for (int c = 0; c < 3; c++)
            {
                Arw6Plane[] plane = bands.Planes[c];

                // The lowest band is stored as differences along each line; the green mean's start from 2048.
                streams[c].Add((Lines(lows[3].Select(y => Differences(plane[0].Row(y), c == 0 ? 2048 : 0))), [0]));
                for (int level = 3; level >= 1; level--)
                {
                    int first = 1 + (3 * (3 - level));
                    int[] qi = (level == 3 ? quantisers.Level3 : level == 2 ? quantisers.Level2 : quantisers.Level1)[c];
                    IEnumerable<int[]> lines = lows[level].Select(y => plane[first].Row(y))
                        .Concat(highs[level].Select(y => plane[first + 1].Row(y)))
                        .Concat(highs[level].Select(y => plane[first + 2].Row(y)));
                    streams[((4 - level) * 3) + c].Add((Lines(lines), qi));
                }
            }

            streams[12].Add((Lines(here.Select(y => bands.Residual.Row(y))), [quantisers.Residual]));
        }

        byte[][] blobs = [.. streams.Select(Stream)];
        byte[] header = new byte[8 * 16];

        // Picture_info: the width, half the height, 16 bits, 3 components, 3 levels.
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)(2 * bands.Residual.Width));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), (ushort)rows);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), (16u << 20) | (3u << 13) | (3u << 10) | 0x200);
        for (int group = 0; group < 5; group++)
        {
            int count = group < 4 ? 3 : 1;
            header[(3 + group) * 16] = (byte)count;
            for (int c = 0; c < count; c++)
            {
                U24(header.AsSpan(((3 + group) * 16) + 1 + (3 * c)), blobs[(group * 3) + c].Length / 16);
            }
        }

        return [.. header, .. blobs.SelectMany(b => b)];
    }

    private static int[] Differences(int[] line, int from)
    {
        int[] differences = new int[line.Length];
        for (int x = 0; x < line.Length; x++)
        {
            differences[x] = line[x] - from;
            from = line[x];
        }

        return differences;
    }

    private static byte[] Lines(IEnumerable<int[]> lines)
    {
        LlvcEncoder encoder = new();
        foreach (int[] line in lines)
        {
            encoder.Line(line);
        }

        return encoder.ToArray();
    }

    /// <summary>One stream: its header word, its index of 16-bit lengths and 4-bit quantisers, and its data.</summary>
    private static byte[] Stream(List<(byte[] Data, int[] Qi)> halves)
    {
        List<byte> index = [], data = [];
        for (int n = 0; n < halves.Count; n += 2)
        {
            List<int> nibbles = [];
            foreach ((byte[] bytes, int[] qi) in halves.Skip(n).Take(2))
            {
                nibbles.AddRange([(bytes.Length >> 12) & 15, (bytes.Length >> 8) & 15, (bytes.Length >> 4) & 15, bytes.Length & 15]);
                nibbles.AddRange(qi);
                data.AddRange(bytes);
            }

            for (int i = 0; i < nibbles.Count; i += 2)
            {
                index.Add((byte)((nibbles[i] << 4) | nibbles[i + 1]));
            }
        }

        Pad(index);
        Pad(data);
        byte[] header = new byte[16];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)(index.Count / 16));
        U24(header.AsSpan(2), data.Count / 16);
        return [.. header, .. index, .. data];
    }

    private static void Pad(List<byte> bytes)
    {
        while (bytes.Count % 16 != 0)
        {
            bytes.Add(0);
        }
    }

    private static void U24(Span<byte> to, int value) => (to[0], to[1], to[2]) = ((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    /// <summary>The strip: the tile table, padding to 512 bytes, then the tiles back to back.</summary>
    public static byte[] Strip(params (int X, int Y, int Width, int Height, byte[] Data)[] tiles)
    {
        byte[] table = new byte[512];
        BinaryPrimitives.WriteUInt32LittleEndian(table, (uint)tiles.Length);
        long offset = table.Length;
        for (int i = 0; i < tiles.Length; i++)
        {
            Span<byte> entry = table.AsSpan(8 + (24 * i), 24);
            BinaryPrimitives.WriteInt64LittleEndian(entry, offset);
            (int x, int y, int width, int height, byte[] data) = tiles[i];
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], x);
            BinaryPrimitives.WriteInt32LittleEndian(entry[12..], y);
            BinaryPrimitives.WriteInt32LittleEndian(entry[16..], width);
            BinaryPrimitives.WriteInt32LittleEndian(entry[20..], height);
            offset += data.Length;
        }

        return [.. table, .. tiles.SelectMany(t => t.Data)];
    }

    /// <summary>A little-endian ARW: IFD0 naming the camera, and a sub-IFD whose one strip is the ARW6 data.</summary>
    public static byte[] File(int width, int height, byte[] strip, int bits = 14, bool white = true)
    {
        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, width), TiffTag.Long(257, height), TiffTag.Short(258, bits),
            TiffTag.Short(259, 32766), TiffTag.Short(262, 32803), TiffTag.Short(277, 1), TiffTag.Long(278, height),
            TiffTag.Short(33421, 2, 2), TiffTag.Bytes(33422, 0, 1, 1, 2), TiffTag.Long(0x74c7, 16, 8), TiffTag.Long(0x74c8, width - 32, height - 16)]);
        if (white)
        {
            raw.Tags.Add(TiffTag.Long(0xC61D, 16383));
        }

        raw.Units.Add(strip);
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Ascii(271, "SONY"), TiffTag.Ascii(272, "ILCE-TEST"), TiffTag.Long(256, width), TiffTag.Long(257, height)]);
        ifd0.SubIfds.Add(raw);
        return TiffBuilder.Write(ifd0);
    }
}
