// The strip layout, frame geometry and colour reconstruction are translated from craft-raw (crates/raw/src/arw6.rs,
// commit 2c189086), MIT OR Apache-2.0, taken under MIT. See THIRD-PARTY-NOTICES.md.

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Egami.Formats.Extended.Raw;

/// <summary>What the ARW6 decoder needs from the raw IFD: the file's BitsPerSample, 14 for every file seen.</summary>
internal sealed record SonyArw6Tags(int Bits);

/// <summary>
/// Sony's ARW6, the Compressed and Compressed (HQ) raw of the ILCE-7RM6 and ILCE-7M5 (TIFF compression 32766): a table of
/// tiles, each holding RDD 34's picture header and 13 streams of wavelet coefficients for a mean of the greens, two chroma
/// planes and a green residual, all half the tile's size. The planes decode into one 16-bit buffer the size of the tile and
/// are turned into the colour filter array through Sony's companding curve. Tiles decode one after another, each on all
/// threads, so a load holds one tile's planes besides the image.
/// </summary>
internal static class SonyArw6
{
    private const int MaxTiles = 16;
    private const int Streams = 13;

    public static void Decode(ReadOnlyMemory<byte> strip, int bits, RawPixels pixels, EgamiInput input, ParallelOptions parallel, Action<int, string> damaged)
    {
        if (bits != 14)
        {
            throw new NotSupportedException($"Egami does not read Sony's {bits}-bit Compressed ARW mode; no sample of it was available.");
        }

        Tile[] tiles = ReadTiles(strip.Span, pixels.Width, pixels.Height);
        int largest = tiles.Max(t => t.Width * t.Height);
        input.CheckMemory(largest * 2L);
        using IMemoryOwner<byte> scratch = input.RentScratch(largest * 2);
        for (int i = 0; i < tiles.Length; i++)
        {
            parallel.CancellationToken.ThrowIfCancellationRequested();
            Tile tile = tiles[i];
            long end = i + 1 < tiles.Length ? Math.Min(tiles[i + 1].Offset, strip.Length) : strip.Length;
            if (tile.Offset >= end)
            {
                damaged(i, $"Tile {i} is missing; it reads as black.");
                continue;
            }

            Memory<byte> planes = scratch.Memory[..(tile.Width * tile.Height * 2)];
            planes.Span.Clear();
            if (DecodeTile(strip[(int)tile.Offset..(int)end], tile, planes, pixels, parallel) is string error)
            {
                damaged(i, $"Tile {i} is damaged ({error}); it reads as black.");
            }
        }
    }

    /// <summary>
    /// Reads the tile table at the strip's start: a count, 4 zero bytes, then per tile a 64-bit offset from the strip's start
    /// and its x, y, width and height, little-endian. The tiles must cover the image exactly.
    /// </summary>
    private static Tile[] ReadTiles(ReadOnlySpan<byte> strip, int width, int height)
    {
        uint count = strip.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(strip) : 0;
        if (count is 0 or > MaxTiles || strip.Length < 8 + (24 * (long)count))
        {
            throw new InvalidDataException("The ARW6 tile table is missing or damaged.");
        }

        Tile[] tiles = new Tile[count];
        long area = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            ReadOnlySpan<byte> entry = strip.Slice(8 + (24 * i), 24);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(entry);
            long x = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), y = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            long w = BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]), h = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);

            // Even positions and sizes, and a width whose level-3 bands are whole.
            if (offset <= 0 || (i > 0 && offset <= tiles[i - 1].Offset) || w <= 0 || h <= 0 || x % 2 != 0 || y % 2 != 0
                || w % 16 != 0 || h % 2 != 0 || x + w > width || y + h > height || w * h > 1 << 28)
            {
                throw new InvalidDataException("The ARW6 tile table is damaged.");
            }

            foreach (Tile other in tiles.AsSpan(0, i))
            {
                if (x < other.X + other.Width && other.X < x + w && y < other.Y + other.Height && other.Y < y + h)
                {
                    throw new InvalidDataException("The ARW6 tiles overlap.");
                }
            }

            tiles[i] = new Tile(offset, (int)x, (int)y, (int)w, (int)h);
            area += w * h;
        }

        return area == (long)width * height ? tiles : throw new InvalidDataException("The ARW6 tiles do not cover the image.");
    }

    /// <summary>Decodes one tile into <paramref name="pixels"/>, or returns what is wrong with it.</summary>
    private static string? DecodeTile(ReadOnlyMemory<byte> data, Tile tile, Memory<byte> planes, RawPixels pixels, ParallelOptions parallel)
    {
        ReadOnlySpan<byte> b = data.Span;
        int w2 = tile.Width / 2, vs = tile.Height / 2;
        Span<StreamInfo> streams = stackalloc StreamInfo[Streams];
        if (ReadHeader(b, tile, streams) is string header)
        {
            return header;
        }

        if (!TryShift(b, streams[Streams - 1], w2, out int shift))
        {
            return "its residual does not start as a tile's does";
        }

        // Two halves to a transmission unit; half n holds the plane rows 8n - 6 + shift to 8n + 1 + shift.
        int halves = 2 * ((((Math.Max(vs - 2 - shift, 0) + 7) / 8) + 2) / 2);
        HalfInfo[] index = new HalfInfo[Streams * halves];
        for (int s = 0; s < Streams; s++)
        {
            if (!ReadIndex(b, streams[s], s is >= 3 and < 12 ? 3 : 1, index.AsSpan(s * halves, halves)))
            {
                return "a stream's index is damaged";
            }

            // The lowest band is stored as differences and never quantised.
            foreach (HalfInfo half in index.AsSpan(s * halves, halves))
            {
                if (s < 3 && half.Qi != 0)
                {
                    return "its lowest band is quantised, which Egami does not read";
                }
            }
        }

        Phases phases = Phases.Of(shift);
        bool failed = false;
        RawParallel.For(0, index.Length, parallel, job =>
        {
            if (!DecodeHalf(data.Span, index[job], job / halves, job % halves, shift, phases, MemoryMarshal.Cast<byte, short>(planes.Span), w2, vs))
            {
                Volatile.Write(ref failed, true);
            }
        });

        if (failed)
        {
            return "a stream does not decode";
        }

        for (int c = 0; c < 3; c++)
        {
            Inverse(planes.Slice(c * w2 * vs * 2, w2 * vs * 2), w2, vs, phases, parallel);
        }

        Colour(planes, w2, vs, tile, pixels, parallel);
        return null;
    }

    /// <summary>
    /// Reads the tile's header: word 0 is RDD 34's Picture_info (the width, half the height, 16 bits, 3 components,
    /// 3 levels), words 3 to 7 give the streams' sizes in 16-byte words, five groups of up to three; the streams follow from
    /// word 8, each with a header word giving its index and data sizes.
    /// </summary>
    private static string? ReadHeader(ReadOnlySpan<byte> b, Tile tile, Span<StreamInfo> streams)
    {
        if (b.Length < 8 * 16)
        {
            return "it is shorter than its header";
        }

        // RDD 34, Table 5.1, after 64 reserved bits: HS 16, VS 16, 6 reserved, BBD 6, 4 reserved, NC 3, NW 3, NP 10.
        int hs = BinaryPrimitives.ReadUInt16BigEndian(b[8..]), vs = BinaryPrimitives.ReadUInt16BigEndian(b[10..]);
        uint rest = BinaryPrimitives.ReadUInt32BigEndian(b[12..]);
        if (hs != tile.Width || vs * 2 != tile.Height || ((rest >> 20) & 63) != 16 || ((rest >> 13) & 7) != 3 || ((rest >> 10) & 7) != 3 || (rest & 1023) != 0x200)
        {
            return "its picture header is not one Egami reads";
        }

        long word = 8;
        int s = 0;
        for (int group = 0; group < 5; group++)
        {
            ReadOnlySpan<byte> sizes = b.Slice((3 + group) * 16, 16);
            int count = group < 4 ? 3 : 1;
            if (sizes[0] != count)
            {
                return "a group has another number of streams";
            }

            for (int c = 0; c < count; c++)
            {
                int size = U24(sizes[(1 + (3 * c))..]);
                if ((word + size) * 16 > b.Length || size < 1)
                {
                    return "a stream lies outside it";
                }

                ReadOnlySpan<byte> head = b.Slice((int)word * 16, 16);
                int indexWords = BinaryPrimitives.ReadUInt16BigEndian(head), dataWords = U24(head[2..]);
                if ((long)indexWords + dataWords + 1 > size)
                {
                    return "a stream's sizes do not fit it";
                }

                streams[s++] = new StreamInfo((int)(word + 1) * 16, indexWords * 16, dataWords * 16);
                word += size;
            }
        }

        return null;
    }

    private static int U24(ReadOnlySpan<byte> b) => (b[0] << 16) | (b[1] << 8) | b[2];

    /// <summary>
    /// The first half's number of residual rows, less 2: where the sensor's grid of 8 rows cuts the tile (0 on the full
    /// frame, 3 on the APS-C crop). The half's lines are read while at least 8 of its bits remain, 8 at most; a line of a
    /// real plane's width costs at least 8.
    /// </summary>
    private static bool TryShift(ReadOnlySpan<byte> b, StreamInfo residual, int w2, out int shift)
    {
        shift = 0;
        if (residual.IndexLength < 2)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16BigEndian(b[residual.Index..]);
        if (length > residual.DataLength)
        {
            return false;
        }

        SonyLlvc.Bits bits = new(b.Slice(residual.Index + residual.IndexLength, length));
        int[] line = ArrayPool<int>.Shared.Rent(w2);
        int lines = 0;
        try
        {
            while (lines < 8 && (length * 8L) - bits.Used >= 8)
            {
                if (!SonyLlvc.DecodeLine(ref bits, line.AsSpan(0, w2), 0))
                {
                    return false;
                }

                lines++;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(line);
        }

        shift = lines - 2;
        return shift is >= 0 and <= 5;
    }

    /// <summary>
    /// Reads a stream's index: per transmission unit the byte length of its first half (16 bits) and the quantiser index
    /// (one 4-bit value, or three for HL, LH and HH), then the same for the second half. The halves' data follow one another.
    /// </summary>
    private static bool ReadIndex(ReadOnlySpan<byte> b, StreamInfo stream, int bands, Span<HalfInfo> halves)
    {
        int entry = 4 + bands;
        if (halves.Length / 2 * (long)entry > stream.IndexLength)
        {
            return false;
        }

        ReadOnlySpan<byte> index = b.Slice(stream.Index, stream.IndexLength);
        int at = stream.Index + stream.IndexLength, end = at + stream.DataLength;
        for (int n = 0; n < halves.Length; n++)
        {
            // The two halves of an entry are 4 + bands nibbles each.
            int nibble = (n / 2 * entry * 2) + (n % 2 * (4 + bands));
            int length = Nibbles(index, nibble, 4), qi = Nibbles(index, nibble + 4, bands);
            if (length > end - at)
            {
                return false;
            }

            halves[n] = new HalfInfo(at, length, qi);
            at += length;
        }

        return true;
    }

    private static int Nibbles(ReadOnlySpan<byte> b, int from, int count)
    {
        int value = 0;
        for (int i = from; i < from + count; i++)
        {
            value = (value << 4) | ((b[i / 2] >> (4 * (1 - (i % 2)))) & 15);
        }

        return value;
    }

    /// <summary>
    /// Decodes one half of one stream into the planes, each coefficient to its place in the interleaved layout the in-place
    /// transform works on. Streams 0 to 2 are the lowest band of the three planes, 3 to 11 their bands of levels 3, 2 and 1,
    /// and 12 is the residual. The half's lines must end in its last byte.
    /// </summary>
    private static bool DecodeHalf(ReadOnlySpan<byte> tile, HalfInfo half, int stream, int n, int shift, Phases phases, Span<short> planes, int w2, int vs)
    {
        int group = stream / 3, component = group < 4 ? stream % 3 : 3;
        Span<short> plane = planes.Slice(component * w2 * vs, w2 * vs);
        int first = Math.Clamp((8 * n) + shift - 6, 0, vs), end = Math.Clamp((8 * n) + shift + 2, 0, vs);
        SonyLlvc.Bits bits = new(tile.Slice(half.Offset, half.Length));
        int[] line = ArrayPool<int>.Shared.Rent(w2);
        try
        {
            int lines = 0;
            if (group == 4)
            {
                for (int t = first; t < end; t++, lines++)
                {
                    if (!SonyLlvc.DecodeLine(ref bits, line.AsSpan(0, w2), half.Qi))
                    {
                        return false;
                    }

                    Span<short> row = plane.Slice(t * w2, w2);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = SonyLlvc.Saturate(line[x]);
                    }
                }
            }
            else
            {
                int level = group == 0 ? 3 : 4 - group;
                int step = 1 << level, width = w2 >> level;

                // The lowest band, or HL, LH and HH: bit 0 of a band is its horizontal pass, bit 1 its vertical one.
                for (int band = group == 0 ? 0 : 1; band <= (group == 0 ? 0 : 3); band++)
                {
                    bool across = (band & 1) != 0, down = (band & 2) != 0;
                    int qi = group == 0 ? 0 : (half.Qi >> (4 * (3 - band))) & 15;
                    int x0 = across ? step / 2 : 0;
                    for (int t = first; t < end; t++)
                    {
                        if (!phases.InBand(t, level, down))
                        {
                            continue;
                        }

                        if (!SonyLlvc.DecodeLine(ref bits, line.AsSpan(0, width), qi))
                        {
                            return false;
                        }

                        lines++;

                        // The lowest band's values are differences along the line; the green mean's start from 2048.
                        int sum = component == 0 ? 2048 : 0;
                        Span<short> row = plane.Slice(t * w2, w2);
                        for (int x = 0; x < width; x++)
                        {
                            int value = line[x];
                            if (group == 0)
                            {
                                value = sum = Math.Clamp(sum + value, short.MinValue, short.MaxValue);
                            }

                            row[x0 + (x * step)] = SonyLlvc.Saturate(value);
                        }
                    }
                }
            }

            return lines == 0 ? half.Length == 0 || bits.Used == 0 : bits.Used > (half.Length * 8L) - 8;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(line);
        }
    }

    /// <summary>The three-level inverse 5/3 transform of a plane in place: each level vertical first, then horizontal.</summary>
    private static void Inverse(Memory<byte> plane, int w2, int vs, Phases phases, ParallelOptions parallel)
    {
        for (int level = 3; level >= 1; level--)
        {
            // The level's grid: its rows are those the levels before left low.
            int top = 0, rowStep = 1, rows = vs;
            for (int l = 1; l < level; l++)
            {
                top += phases[l] * rowStep;
                rows = (rows + 1 - phases[l]) / 2;
                rowStep *= 2;
            }

            int colStep = 1 << (level - 1), phase = phases[level];
            if (rows >= 2)
            {
                // The low rows from their high neighbours, then the high rows from the new low ones.
                for (int pass = 0; pass < 2; pass++)
                {
                    bool low = pass == 0;
                    int start = low ? phase : 1 - phase;
                    int y0 = top, step = rowStep, n = rows;
                    RawParallel.For(0, (rows - start + 1) / 2, parallel, k =>
                    {
                        int i = start + (2 * k);
                        Span<short> samples = MemoryMarshal.Cast<byte, short>(plane.Span);
                        int above = i == 0 ? 1 : i - 1, below = i + 1 < n ? i + 1 : i - 1;
                        SonyLlvc.LiftAcross(
                            samples.Slice((y0 + (i * step)) * w2, w2),
                            samples.Slice((y0 + (above * step)) * w2, w2),
                            samples.Slice((y0 + (below * step)) * w2, w2),
                            colStep,
                            low);
                    });
                }
            }

            int first = top, stride = rowStep;
            RawParallel.For(0, rows, parallel, i =>
                SonyLlvc.LiftAlong(MemoryMarshal.Cast<byte, short>(plane.Span).Slice((first + (i * stride)) * w2, w2), colStep));
        }
    }

    /// <summary>
    /// Turns the planes into the tile's colour filter array, in 12-bit codes mapped by the curve: the first green is the mean
    /// less the residual around it, the second is predicted from the first ones around it plus its residual, and red and
    /// blue are the chroma on the greens' mean.
    /// </summary>
    private static void Colour(Memory<byte> planes, int w2, int vs, Tile tile, RawPixels pixels, ParallelOptions parallel)
    {
        const int Band = 32;
        RawParallel.For(0, (vs + Band - 1) / Band, parallel, chunk =>
        {
            ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(planes.Span);
            int size = w2 * vs;
            int[] g1 = ArrayPool<int>.Shared.Rent(w2), next = ArrayPool<int>.Shared.Rent(w2);
            int first = chunk * Band, end = Math.Min(first + Band, vs);
            FirstGreen(samples, w2, first, g1);
            for (int j = first; j < end; j++)
            {
                if (j + 1 < vs)
                {
                    FirstGreen(samples, w2, j + 1, next);
                }
                else
                {
                    g1.AsSpan(0, w2).CopyTo(next);
                }

                ReadOnlySpan<short> c1 = samples.Slice(size + (j * w2), w2), c2 = samples.Slice((2 * size) + (j * w2), w2);
                ReadOnlySpan<short> residual = samples.Slice((3 * size) + (j * w2), w2);
                Span<ushort> top = pixels.U16Row(tile.Y + (2 * j)).Slice(tile.X, tile.Width);
                Span<ushort> bottom = pixels.U16Row(tile.Y + (2 * j) + 1).Slice(tile.X, tile.Width);
                for (int x = 0; x < w2; x++)
                {
                    int left = Math.Max(x - 1, 0);
                    int g2 = ((g1[left] + g1[x] + next[left] + next[x]) >> 2) + residual[x];
                    int mean = (Math.Clamp(g1[x], 0, 4095) + Math.Clamp(g2, 0, 4095)) >> 1;
                    top[2 * x] = Curve((2 * c1[x]) + mean);
                    top[(2 * x) + 1] = Curve(g1[x]);
                    bottom[2 * x] = Curve(g2);
                    bottom[(2 * x) + 1] = Curve((2 * c2[x]) + mean);
                }

                (g1, next) = (next, g1);
            }

            ArrayPool<int>.Shared.Return(g1);
            ArrayPool<int>.Shared.Return(next);
        });
    }

    /// <summary>Row <paramref name="j"/> of the first green: the mean less the four residuals around it, over 8.</summary>
    private static void FirstGreen(ReadOnlySpan<short> planes, int w2, int j, Span<int> green)
    {
        int size = planes.Length / 4;
        ReadOnlySpan<short> mean = planes.Slice(j * w2, w2);
        ReadOnlySpan<short> above = planes.Slice((3 * size) + (Math.Max(j - 1, 0) * w2), w2), here = planes.Slice((3 * size) + (j * w2), w2);
        for (int x = 0; x < w2; x++)
        {
            int right = Math.Min(x + 1, w2 - 1);
            green[x] = mean[x] - ((above[x] + above[right] + here[x] + here[right] + 4) >> 3);
        }
    }

    /// <summary>
    /// Sony's companding curve, 12-bit code to value on twice the 14-bit scale (black 1024, white 32766): straight lines
    /// between knots 128 apart in value, the code of knot k being 128k up to k = 11 and 356.89 + 655.646 ln(k - 6) after.
    /// Measured by craft-raw from lossless and ARW6 pairs of one scene; the file does not hold it.
    /// </summary>
    internal static ushort Curve(int code) => Table[Math.Clamp(code, 0, 4095)];

    private static readonly ushort[] Table = BuildCurve();

    private static ushort[] BuildCurve()
    {
        static double Knot(int k) => k <= 11 ? 128 * k : 356.89 + (655.646 * Math.Log(k - 6));
        ushort[] table = new ushort[4096];
        int k = 0;
        for (int code = 0; code < table.Length; code++)
        {
            while (Knot(k + 1) < code)
            {
                k++;
            }

            double from = Knot(k);
            table[code] = (ushort)Math.Floor((128 * k) + (128 * (code - from) / (Knot(k + 1) - from)) + 0.5);
        }

        return table;
    }

    private readonly record struct Tile(long Offset, int X, int Y, int Width, int Height);

    private readonly record struct StreamInfo(int Index, int IndexLength, int DataLength);

    private readonly record struct HalfInfo(int Offset, int Length, int Qi);

    /// <summary>
    /// The lifting phase of each level, which anchors the transform to the sensor's grid: whether a level's low samples are
    /// at its even rows (0) or odd ones (1).
    /// </summary>
    private readonly record struct Phases(int First, int Second, int Third)
    {
        public int this[int level] => level == 1 ? First : level == 2 ? Second : Third;

        public static Phases Of(int shift)
        {
            int first = shift % 2;
            int second = (2 + shift - first) / 2 % 2;
            int third = (((((6 + shift) % 8) - first) >> 1) - second) >> 1;
            return new Phases(first, second, third & 1);
        }

        /// <summary>Gets whether plane row <paramref name="row"/> belongs to a band of a level, vertically high or low.</summary>
        public bool InBand(int row, int level, bool high)
        {
            for (int l = 1; l < level; l++)
            {
                if ((row & 1) != this[l])
                {
                    return false;
                }

                row >>= 1;
            }

            return ((row & 1) != this[level]) == high;
        }
    }
}
