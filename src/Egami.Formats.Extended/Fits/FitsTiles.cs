using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Formats.Extended.Fits;

/// <summary>
/// Decodes tile-compressed images, written from the FITS tiled image compression convention (Pence, Seaman and White, as the
/// FITS Standard 4.0 registers it): each table row is one tile, its <c>COMPRESSED_DATA</c> a heap array coded with Rice
/// (<c>RICE_1</c>), gzip (<c>GZIP_1</c>, and <c>GZIP_2</c> with its bytes shuffled), IRAF's PLIO line lists (<c>PLIO_1</c>) or
/// nothing (<c>NOCOMPRESS</c>). Float images are quantized integers with a scale and zero a tile, and with the convention's
/// subtractive dithering undone; a tile that could not be quantized keeps its floats in <c>GZIP_COMPRESSED_DATA</c> or
/// <c>UNCOMPRESSED_DATA</c>.
/// </summary>
internal static class FitsTiles
{
    /// <summary>The convention's flag for a missing pixel in a quantized float tile.</summary>
    private const int NullValue = -2147483647;

    /// <summary>The flag SUBTRACTIVE_DITHER_2 uses for a pixel that was exactly 0.</summary>
    private const int ZeroValue = -2147483646;

    private static readonly double[] Random = MakeRandom();

    /// <summary>The coded bytes all tiles may read together, at least; a larger file may read four times its table and heap.</summary>
    private const long MinCodedBytes = 64 << 20;

    // The elements all tiles of one decode may work through. A tile holds its elements of every plane it spans, so decoding a
    // few planes of deep tiles works through far more than it gives: at least MinElements, ElementsPerByte for each byte of the
    // memory limit, and ElementsPerValue for each value asked for. Beside its elements a tile counts PerTile and one for each axis.
    private const long MinElements = 1 << 24;
    private const int ElementsPerByte = 4, ElementsPerValue = 128, PerTile = 64;

    /// <summary>The supported compressions.</summary>
    internal static bool Supports(string? compression) => compression is "RICE_1" or "RICE_ONE" or "GZIP_1" or "GZIP_2" or "PLIO_1" or "NOCOMPRESS";

    /// <summary>Returns the sum of two byte counts, held at a ceiling no limit reaches instead of overflowing.</summary>
    internal static long Add(long a, long b) => (long)Math.Min((ulong)a + (ulong)b, long.MaxValue / 2);

    /// <summary>
    /// Returns the memory decoding takes beside the values: the table and heap, a copy of a tile's coded bytes, and one tile's
    /// integers and inflated bytes.
    /// </summary>
    internal static long DecodingBytes(FitsHdu hdu)
    {
        long elements = TileElements(Layout(hdu).Tile);
        long width = sizeof(long) + (Math.Abs(hdu.Bitpix) / 8);
        long tile = elements > long.MaxValue / 2 / width ? long.MaxValue / 2 : elements * width;
        return Add(Add(hdu.DataLength, hdu.DataLength), tile);
    }

    /// <summary>
    /// Returns the image's axes and the size of a tile along each, without the axes of length 1 after the second: they change
    /// neither the tiles nor the order of the values, and a header may hold 999 of them. Of the axes kept, those after the
    /// second are at least 2 long, so there are few, for the image's values can be counted.
    /// </summary>
    private static (long[] Axes, long[] Tile) Layout(FitsHdu hdu)
    {
        List<long> axes = [], tile = [];
        for (int i = 0; i < hdu.Axes.Count; i++)
        {
            long length = hdu.Axes[i];
            if (i >= 2 && length == 1)
            {
                continue;
            }

            long size = hdu.Header.GetInteger("ZTILE" + (i + 1).ToString(CultureInfo.InvariantCulture)) ?? (i == 0 ? length : 1);
            axes.Add(length);
            tile.Add(Math.Clamp(size, 1, Math.Max(1, length)));
        }

        return ([.. axes], [.. tile]);
    }

    private static long TileElements(long[] tile)
    {
        long elements = 1;
        foreach (long size in tile)
        {
            elements *= size;
        }

        return elements;
    }

    /// <summary>
    /// Decodes <paramref name="planeCount"/> planes of <paramref name="hdu"/> from <paramref name="firstPlane"/> into
    /// <paramref name="image"/>, the first axis fastest, reading only the tiles that hold them, from its table and heap,
    /// <paramref name="memory"/>. Returns the number of those tiles that were damaged and left NaN.
    /// </summary>
    /// <exception cref="LimitExceededException">Those tiles hold far more elements than <paramref name="limits"/> allow to work through.</exception>
    public static int Decode<T>(ReadOnlyMemory<byte> memory, FitsHdu hdu, Span<T> image, long firstPlane, long planeCount, SafetyLimits limits, CancellationToken cancellationToken)
        where T : unmanaged, IFloatingPointIeee754<T>
    {
        ReadOnlySpan<byte> data = memory.Span;

        // Tiles may point at the same bytes of the heap, so what they read together is limited, not only each one.
        long coded = Math.Max(MinCodedBytes, 4L * data.Length);
        FitsTable table = hdu.Table!;
        FitsHeader header = hdu.Header;
        (long[] axes, long[] tile) = Layout(hdu);
        int naxis = axes.Length;
        long[] tiles = new long[naxis];
        long count = 1;
        for (int i = 0; i < naxis; i++)
        {
            tiles[i] = (axes[i] + tile[i] - 1) / tile[i];
            count *= tiles[i];
        }

        // A slab is the tiles of one step along the plane axes; only the slabs that hold the wanted planes are read.
        long slab = tiles[0] * tiles[1];
        long[]? slabs = planeCount == hdu.Planes ? null : Slabs(axes, tile, tiles, firstPlane, planeCount);
        long skipped = firstPlane * axes[0] * axes[1];

        string compression = hdu.Compression ?? "";
        bool isFloat = hdu.Bitpix < 0;
        FitsColumn? compressed = Column(table, "COMPRESSED_DATA");
        FitsColumn? gzipFloats = Column(table, "GZIP_COMPRESSED_DATA");
        FitsColumn? plain = Column(table, "UNCOMPRESSED_DATA");
        FitsColumn? scaleColumn = Column(table, "ZSCALE");
        FitsColumn? zeroColumn = Column(table, "ZZERO");
        FitsColumn? blankColumn = Column(table, "ZBLANK");
        double? scaleKey = header.GetReal("ZSCALE");
        double? zeroKey = header.GetReal("ZZERO");
        long? blankKey = header.GetInteger("ZBLANK");
        bool quantized = isFloat && (scaleColumn is not null || scaleKey is not null);
        string quantize = header.GetString("ZQUANTIZ")?.Trim() ?? "NO_DITHER";
        int dither = quantize switch
        {
            "SUBTRACTIVE_DITHER_1" => 1,
            "SUBTRACTIVE_DITHER_2" => 2,
            _ => 0,
        };
        long dither0 = header.GetInteger("ZDITHER0") ?? 1;
        int blockSize = (int)Math.Clamp(Parameter(header, "BLOCKSIZE") ?? 32, 1, 1 << 16);
        int bytePix = (int)(Parameter(header, "BYTEPIX") ?? 4);
        int intBytes = quantized ? 4 : Math.Abs(hdu.Bitpix) / 8;

        long tileMax = TileElements(tile);
        if (tileMax > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), Array.MaxLength, tileMax);
        }

        long[] values = new long[(int)tileMax];
        byte[] scratch = [];
        int damaged = 0;
        TileBox box = new(axes);
        long[] at = box.At;
        long[] size = box.Size;
        long wanted = slabs is null ? count : slabs.Length * slab;
        long most = Math.Max(MinElements, Math.Max(
            limits.MaxTotalBytes > long.MaxValue / ElementsPerByte ? long.MaxValue : limits.MaxTotalBytes * ElementsPerByte,
            (long)image.Length * ElementsPerValue));
        long worked = 0, checkedAt = 0;
        for (long w = 0; w < wanted; w++)
        {
            if ((w & 255) == 0 || worked - checkedAt >= 1 << 22)
            {
                cancellationToken.ThrowIfCancellationRequested();
                checkedAt = worked;
            }

            long k = slabs is null ? w : (slabs[w / slab] * slab) + (w % slab);

            // The tile's place: tiles go along the first axis fastest.
            long rest = k;
            int n = 1;
            for (int i = 0; i < naxis; i++)
            {
                long t = rest % tiles[i];
                rest /= tiles[i];
                at[i] = t * tile[i];
                size[i] = Math.Min(tile[i], axes[i] - at[i]);
                n *= (int)size[i];
            }

            // Counted before the tile is worked through, whether it decodes or is left NaN.
            worked = Add(worked, (long)n + PerTile + naxis);
            if (worked > most)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), most, worked);
            }

            Span<long> v = values.AsSpan(0, n);
            bool ok = k < table.Rows;
            bool raw = false;
            ReadOnlyMemory<byte> bytes = default;
            char element = ' ';
            double scale = 1, zero = 0;
            long? blank = blankKey ?? (isFloat ? null : hdu.Blank);
            if (ok)
            {
                int row = (int)k;
                if (blankColumn is not null)
                {
                    blank = (long)Scalar(data, table, blankColumn, row);
                }

                scale = scaleColumn is not null ? Scalar(data, table, scaleColumn, row) : scaleKey ?? 1;
                zero = zeroColumn is not null ? Scalar(data, table, zeroColumn, row) : zeroKey ?? 0;
                ok = Heap(memory, table, compressed, row, out bytes, out element);
                if (ok && bytes.IsEmpty)
                {
                    // A tile that could not be compressed or quantized keeps its values, as they are, in one of the other columns.
                    if (gzipFloats is not null && Heap(memory, table, gzipFloats, row, out bytes, out element) && !bytes.IsEmpty)
                    {
                        raw = true;
                        ok = (coded -= bytes.Length) >= 0 && Gunzip(bytes, (long)n * (Math.Abs(hdu.Bitpix) / 8), ref scratch);
                        bytes = scratch;
                        element = Element(hdu.Bitpix);
                    }
                    else if (plain is not null && Heap(memory, table, plain, row, out bytes, out element) && !bytes.IsEmpty)
                    {
                        // A byte column holds them big endian at the image's width.
                        raw = true;
                        element = element == 'B' ? Element(hdu.Bitpix) : element;
                    }
                    else
                    {
                        ok = false;
                    }
                }
            }

            if (ok && !raw && compression != "NOCOMPRESS")
            {
                ok = (coded -= bytes.Length) >= 0;
            }

            if (ok && raw)
            {
                ok = Raw(bytes.Span, element, n, v, out bool real);
                if (ok)
                {
                    Place(image, box, skipped, v, real, real ? 1 : hdu.Scale, real ? 0 : hdu.Zero, real ? null : blank);
                }
            }
            else if (ok)
            {
                bool real = false;
                if (!bytes.IsEmpty)
                {
                    ok = compression switch
                    {
                        "RICE_1" or "RICE_ONE" => Rice(bytes.Span, v, bytePix, blockSize),
                        "GZIP_1" => Gunzip(bytes, (long)n * intBytes, ref scratch) && Integers(scratch, intBytes, n, v, hdu.Bitpix == 8 && !quantized, false),
                        "GZIP_2" => Gunzip(bytes, (long)n * intBytes, ref scratch) && Integers(scratch, intBytes, n, v, hdu.Bitpix == 8 && !quantized, true),
                        "PLIO_1" => Plio(bytes.Span, v),
                        // Uncompressed tiles in a byte column (as cfitsio writes them) hold the values big endian at the
                        // image's width (4-byte integers when quantized); a typed column holds them as its own type.
                        "NOCOMPRESS" => element == 'B'
                            ? bytes.Length >= (long)n * intBytes && Integers(bytes.Span, intBytes, n, v, hdu.Bitpix == 8 && !quantized, false)
                            : Raw(bytes.Span, element, n, v, out real),
                        _ => false,
                    };
                }

                if (ok && real)
                {
                    Place(image, box, skipped, v, true, 1, 0, null);
                }
                else if (ok && quantized)
                {
                    Dequantize(image, box, skipped, v, scale, zero, blank ?? NullValue, dither, (k + dither0 - 1) % 10000);
                }
                else if (ok && isFloat && compression is "GZIP_1" or "GZIP_2" or "NOCOMPRESS")
                {
                    // Floats that were not quantized: the bytes hold their IEEE bits (shuffled for GZIP_2), lossless.
                    if (hdu.Bitpix == -32)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            v[i] = BitConverter.DoubleToInt64Bits(BitConverter.Int32BitsToSingle((int)v[i]));
                        }
                    }

                    Place(image, box, skipped, v, true, 1, 0, null);
                }
                else if (ok)
                {
                    Place(image, box, skipped, v, false, hdu.Scale, hdu.Zero, blank);
                }
            }

            if (!ok)
            {
                damaged++;
                v.Clear();
                Fill(image, box, skipped, T.NaN);
            }
        }

        return damaged;
    }

    /// <summary>Returns the slabs that hold <paramref name="count"/> planes from <paramref name="first"/>, a few planes at most.</summary>
    private static long[] Slabs(long[] axes, long[] tile, long[] tiles, long first, long count)
    {
        SortedSet<long> slabs = [];
        for (long plane = first; plane < first + count; plane++)
        {
            long rest = plane, slab = 0, stride = 1;
            for (int i = 2; i < axes.Length; i++)
            {
                slab += rest % axes[i] / tile[i] * stride;
                rest /= axes[i];
                stride *= tiles[i];
            }

            slabs.Add(slab);
        }

        return [.. slabs];
    }

    /// <summary>
    /// Returns the convention's table of 10,000 uniform random numbers, Park and Miller's minimal standard generator from seed 1,
    /// each held at single precision as the convention's table is: the dither subtracted is that float, so values match other
    /// readers to the last bit.
    /// </summary>
    internal static double[] MakeRandom() => [.. Seeds().Select(s => (double)(float)(s / 2147483647))];

    /// <summary>The last seed of the generator, which the convention gives as a check: 1043618065.</summary>
    internal static double LastSeed => Seeds()[^1];

    private static double[] Seeds()
    {
        double[] seeds = new double[10000];
        const double A = 16807, M = 2147483647;
        double seed = 1;
        for (int i = 0; i < seeds.Length; i++)
        {
            double temp = A * seed;
            seed = temp - (M * Math.Floor(temp / M));
            seeds[i] = seed;
        }

        return seeds;
    }

    /// <summary>Returns the column type that holds an image's own values.</summary>
    private static char Element(int bitpix) => bitpix switch
    {
        8 => 'B',
        16 => 'I',
        32 => 'J',
        64 => 'K',
        -32 => 'E',
        _ => 'D',
    };

    private static FitsColumn? Column(FitsTable table, string name) => table.Columns.TryGetValue(name, out FitsColumn? c) ? c : null;

    /// <summary>Returns a <c>ZNAMEi</c> parameter's <c>ZVALi</c>, such as BLOCKSIZE or BYTEPIX.</summary>
    private static long? Parameter(FitsHeader header, string name)
    {
        for (int i = 1; i < 100; i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            string? key = header.GetString("ZNAME" + n)?.Trim();
            if (key is null)
            {
                return null;
            }

            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.GetInteger("ZVAL" + n);
            }
        }

        return null;
    }

    /// <summary>Reads a scalar column of a row: ZSCALE and ZZERO are doubles, ZBLANK an integer.</summary>
    private static double Scalar(ReadOnlySpan<byte> data, FitsTable table, FitsColumn column, int row)
    {
        long at = ((long)row * table.RowLength) + column.Offset;
        long width = FitsTable.Width(column.Type, column.Element);
        if (at < 0 || at + width > data.Length)
        {
            return double.NaN;
        }

        ReadOnlySpan<byte> b = data.Slice((int)at, (int)width);
        return column.Type switch
        {
            'D' => BinaryPrimitives.ReadDoubleBigEndian(b),
            'E' => BinaryPrimitives.ReadSingleBigEndian(b),
            'J' => BinaryPrimitives.ReadInt32BigEndian(b),
            'K' => BinaryPrimitives.ReadInt64BigEndian(b),
            'I' => BinaryPrimitives.ReadInt16BigEndian(b),
            'B' => b[0],
            _ => double.NaN,
        };
    }

    /// <summary>Returns a variable-length array column's bytes for a row from the heap; false when the descriptor points outside it.</summary>
    private static bool Heap(ReadOnlyMemory<byte> memory, FitsTable table, FitsColumn? column, int row, out ReadOnlyMemory<byte> bytes, out char element)
    {
        ReadOnlySpan<byte> data = memory.Span;
        bytes = default;
        element = ' ';
        if (column is null || column.Type is not ('P' or 'Q'))
        {
            return false;
        }

        element = column.Element;
        long at = ((long)row * table.RowLength) + column.Offset;
        int width = column.Type == 'P' ? 8 : 16;
        if (at + width > data.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> d = data.Slice((int)at, width);
        long count = column.Type == 'P' ? (uint)BinaryPrimitives.ReadInt32BigEndian(d) : BinaryPrimitives.ReadInt64BigEndian(d);
        long offset = column.Type == 'P' ? (uint)BinaryPrimitives.ReadInt32BigEndian(d[4..]) : BinaryPrimitives.ReadInt64BigEndian(d[8..]);
        long size = FitsTable.Width(element, ' ');

        // Compared without multiplying or adding, which a descriptor from the file could overflow.
        if (size <= 0 || count < 0 || offset < 0 || count > table.HeapLength / size
            || offset > table.HeapLength - (count * size) || offset + (count * size) > data.Length - table.Heap)
        {
            return false;
        }

        bytes = memory.Slice((int)(table.Heap + offset), (int)(count * size));
        return true;
    }

    /// <summary>Decompresses gzip (or zlib) data into at least <paramref name="length"/> bytes of <paramref name="buffer"/>.</summary>
    internal static bool Gunzip(ReadOnlyMemory<byte> bytes, long length, ref byte[] buffer)
    {
        if (length > Array.MaxLength)
        {
            return false;
        }

        if (buffer.Length < length)
        {
            buffer = new byte[length];
        }

        try
        {
            // Read where they are: many tiles may point at the same long array, of which a tile needs little.
            if (!MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> array))
            {
                array = bytes.ToArray();
            }

            using MemoryStream input = new(array.Array!, array.Offset, array.Count, writable: false);
            bool gzip = bytes.Length >= 2 && bytes.Span[0] == 0x1F && bytes.Span[1] == 0x8B;
            using Stream inflate = gzip ? new GZipStream(input, CompressionMode.Decompress) : new ZLibStream(input, CompressionMode.Decompress);
            int got = 0;
            while (got < length)
            {
                int read = inflate.Read(buffer, got, (int)length - got);
                if (read == 0)
                {
                    return false;
                }

                got += read;
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Reads big-endian integers of <paramref name="width"/> bytes, unshuffled first for GZIP_2.</summary>
    private static bool Integers(ReadOnlySpan<byte> bytes, int width, int n, Span<long> values, bool unsigned, bool shuffled)
    {
        Span<byte> b = stackalloc byte[8];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < width; j++)
            {
                b[j] = shuffled ? bytes[(j * n) + i] : bytes[(i * width) + j];
            }

            values[i] = width switch
            {
                1 => unsigned ? b[0] : (sbyte)b[0],
                2 => BinaryPrimitives.ReadInt16BigEndian(b),
                4 => BinaryPrimitives.ReadInt32BigEndian(b),
                _ => BinaryPrimitives.ReadInt64BigEndian(b),
            };
        }

        return true;
    }

    /// <summary>Reads a raw heap array of type <paramref name="element"/>: integers into <paramref name="values"/>, floats as their bits.</summary>
    private static bool Raw(ReadOnlySpan<byte> bytes, char element, int n, Span<long> values, out bool real)
    {
        real = element is 'E' or 'D';
        long width = FitsTable.Width(element, ' ');
        if (width <= 0 || bytes.Length < n * width)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            ReadOnlySpan<byte> b = bytes.Slice((int)(i * width), (int)width);
            values[i] = element switch
            {
                'B' => b[0],
                'I' => BinaryPrimitives.ReadInt16BigEndian(b),
                'J' => BinaryPrimitives.ReadInt32BigEndian(b),
                'K' => BinaryPrimitives.ReadInt64BigEndian(b),
                'E' => BitConverter.DoubleToInt64Bits(BinaryPrimitives.ReadSingleBigEndian(b)),
                'D' => BitConverter.DoubleToInt64Bits(BinaryPrimitives.ReadDoubleBigEndian(b)),
                _ => 0,
            };
        }

        return true;
    }

    /// <summary>
    /// Decodes Rice-coded differences: the first value raw in <paramref name="bytePix"/> bytes, then blocks of
    /// <paramref name="blockSize"/> differences, each block an fs code (3, 4 or 5 bits) that says whether its differences are all 0,
    /// stored raw, or split into a unary high part and fs low bits; differences are folded to non-negative (zigzag).
    /// </summary>
    internal static bool Rice(ReadOnlySpan<byte> src, Span<long> dst, int bytePix, int blockSize)
    {
        (int fsBits, int fsMax) = bytePix switch
        {
            1 => (3, 6),
            2 => (4, 14),
            4 => (5, 25),
            _ => (0, 0),
        };
        if (fsBits == 0 || src.Length < bytePix)
        {
            return false;
        }

        int bBits = bytePix * 8;
        uint mask = bBits == 32 ? uint.MaxValue : (1u << bBits) - 1;
        uint last = 0;
        for (int i = 0; i < bytePix; i++)
        {
            last = (last << 8) | src[i];
        }

        BitReader bits = new(src[bytePix..]);
        for (int i = 0; i < dst.Length; i += blockSize)
        {
            int end = Math.Min(i + blockSize, dst.Length);
            if (!bits.Get(fsBits, out uint code))
            {
                return false;
            }

            int fs = (int)code - 1;
            for (int j = i; j < end; j++)
            {
                uint diff;
                if (fs < 0)
                {
                    diff = 0;
                }
                else if (fs == fsMax)
                {
                    if (!bits.Get(bBits, out diff))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!bits.Zeros(out int high) || !bits.Get(fs, out uint low))
                    {
                        return false;
                    }

                    diff = ((uint)high << fs) | low;
                }

                diff = (diff & 1) != 0 ? ~(diff >> 1) : diff >> 1;
                last = (last + diff) & mask;
                dst[j] = bytePix switch
                {
                    1 => last,
                    2 => (short)last,
                    _ => (int)last,
                };
            }
        }

        return true;
    }

    /// <summary>
    /// Decodes an IRAF PLIO line list of 16-bit words: a header giving the list's length and first instruction, then
    /// instructions of a 4-bit opcode and 12 bits of data that write runs of zeros, runs or single pixels of the current value,
    /// or change that value.
    /// </summary>
    internal static bool Plio(ReadOnlySpan<byte> src, Span<long> dst)
    {
        int words = src.Length / 2;
        if (words < 3)
        {
            return false;
        }

        int length, first;
        if (Word(src, 2) > 0)
        {
            length = Word(src, 2);
            first = 3;
        }
        else
        {
            if (words < 5)
            {
                return false;
            }

            length = (Word(src, 4) << 15) + Word(src, 3);
            first = Word(src, 1);
            if (first < 3)
            {
                return false;
            }
        }

        length = Math.Min(length, words);
        long pv = 1;
        int x = 0;
        dst.Clear();
        for (int ip = first; ip < length; ip++)
        {
            int word = Word(src, ip) & 0xFFFF;
            int opcode = word >> 12;
            int data = word & 0xFFF;
            switch (opcode)
            {
                case 0:
                case 4:
                case 5:
                    int run = Math.Min(data, dst.Length - x);
                    if (opcode == 4)
                    {
                        dst.Slice(x, run).Fill(pv);
                    }
                    else if (opcode == 5 && run == data && data > 0)
                    {
                        dst[x + data - 1] = pv;
                    }

                    x += run;
                    break;
                case 1:
                    if (ip + 1 >= length)
                    {
                        return false;
                    }

                    pv = ((long)(Word(src, ip + 1) & 0xFFFF) << 12) + data;
                    ip++;
                    break;
                case 2:
                    pv += data;
                    break;
                case 3:
                    pv -= data;
                    break;
                case 6:
                case 7:
                    pv += opcode == 7 ? -data : data;
                    if (x < dst.Length)
                    {
                        dst[x++] = pv;
                    }

                    break;
                default:
                    return false;
            }

            if (x >= dst.Length)
            {
                break;
            }
        }

        return true;
    }

    private static int Word(ReadOnlySpan<byte> src, int i) => BinaryPrimitives.ReadInt16BigEndian(src[(i * 2)..]);

    /// <summary>Writes a tile's integers (or float bits) into the image as physical values.</summary>
    private static void Place<T>(Span<T> image, TileBox box, long skipped, ReadOnlySpan<long> v, bool real, double scale, double zero, long? blank)
        where T : unmanaged, IFloatingPointIeee754<T>
    {
        int i = 0, width = (int)box.Size[0];
        foreach (long start in box.Rows())
        {
            // A row of a plane that was not asked for has no place.
            long place = start - skipped;
            if ((ulong)place < (ulong)image.Length)
            {
                PlaceRow(image.Slice((int)place, width), v.Slice(i, width), real, scale, zero, blank);
            }

            i += width;
        }
    }

    private static void PlaceRow<T>(Span<T> row, ReadOnlySpan<long> v, bool real, double scale, double zero, long? blank)
        where T : unmanaged, IFloatingPointIeee754<T>
    {
        for (int x = 0; x < row.Length; x++)
        {
            long s = v[x];
            row[x] = real ? T.CreateTruncating(BitConverter.Int64BitsToDouble(s)) : s == blank ? T.NaN : T.CreateTruncating((s * scale) + zero);
        }
    }

    /// <summary>Undoes a float tile's quantization, with the convention's subtractive dither when asked.</summary>
    private static void Dequantize<T>(Span<T> image, TileBox box, long skipped, ReadOnlySpan<long> v, double scale, double zero, long blank, int dither, long seed)
        where T : unmanaged, IFloatingPointIeee754<T>
    {
        int iseed = (int)Math.Max(seed, 0);
        int next = (int)(Random[iseed] * 500);
        int i = 0, width = (int)box.Size[0];
        foreach (long start in box.Rows())
        {
            // The dither runs on through rows of planes that were not asked for.
            long place = start - skipped;
            Span<T> row = (ulong)place < (ulong)image.Length ? image.Slice((int)place, width) : default;
            for (int x = 0; x < width; x++, i++)
            {
                long s = v[i];
                if (row.IsEmpty)
                {
                }
                else if (s == blank)
                {
                    row[x] = T.NaN;
                }
                else if (dither == 0)
                {
                    row[x] = T.CreateTruncating((s * scale) + zero);
                }
                else if (dither == 2 && s == ZeroValue)
                {
                    row[x] = T.Zero;
                }
                else
                {
                    row[x] = T.CreateTruncating(((s - Random[next] + 0.5) * scale) + zero);
                }

                if (dither != 0 && ++next == 10000)
                {
                    iseed = (iseed + 1) % 10000;
                    next = (int)(Random[iseed] * 500);
                }
            }
        }
    }

    private static void Fill<T>(Span<T> image, TileBox box, long skipped, T value)
        where T : unmanaged
    {
        int width = (int)box.Size[0];
        foreach (long start in box.Rows())
        {
            long place = start - skipped;
            if ((ulong)place < (ulong)image.Length)
            {
                image.Slice((int)place, width).Fill(value);
            }
        }
    }

    /// <summary>Where a tile lies in the image: one object for a decode, moved from tile to tile.</summary>
    private sealed class TileBox
    {
        /// <summary>The distance in values from one step along each axis to the next.</summary>
        private readonly long[] _strides;

        /// <summary>The axes after the first along which the tile has more than one value, and how far the walk is along each.</summary>
        private readonly int[] _wide;
        private readonly long[] _done;

        public TileBox(long[] axes)
        {
            At = new long[axes.Length];
            Size = new long[axes.Length];
            _wide = new int[axes.Length];
            _done = new long[axes.Length];
            _strides = new long[axes.Length];
            long stride = 1;
            for (int i = 0; i < axes.Length; i++)
            {
                _strides[i] = stride;
                stride *= axes[i];
            }
        }

        /// <summary>Gets the tile's first value along each axis.</summary>
        public long[] At { get; }

        /// <summary>Gets the tile's length along each axis.</summary>
        public long[] Size { get; }

        /// <summary>
        /// Returns where each row of the tile starts in the image, in the tile's order. A row costs the same however many axes
        /// there are: a step moves the first wide axis, and one that has run out goes back to its start and moves the next.
        /// </summary>
        public IEnumerable<long> Rows()
        {
            long offset = At[0], rows = 1;
            int wide = 0;
            for (int i = 1; i < At.Length; i++)
            {
                offset += At[i] * _strides[i];
                if (Size[i] > 1)
                {
                    rows *= Size[i];
                    _wide[wide] = i;
                    _done[wide] = 0;
                    wide++;
                }
            }

            for (long r = 0; r < rows; r++)
            {
                yield return offset;
                for (int j = 0; j < wide; j++)
                {
                    int i = _wide[j];
                    offset += _strides[i];
                    if (++_done[j] < Size[i])
                    {
                        break;
                    }

                    offset -= Size[i] * _strides[i];
                    _done[j] = 0;
                }
            }
        }
    }

    /// <summary>Reads bits from the most significant end of each byte.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private ulong _acc;
        private int _count;
        private int _pos;

        public bool Get(int n, out uint value)
        {
            value = 0;
            if (n == 0)
            {
                return true;
            }

            Fill();
            if (_count < n)
            {
                return false;
            }

            value = (uint)(_acc >> (64 - n));
            _acc <<= n;
            _count -= n;
            return true;
        }

        /// <summary>Counts the zero bits before the next 1 bit and reads past that 1.</summary>
        public bool Zeros(out int zeros)
        {
            zeros = 0;
            while (true)
            {
                Fill();
                if (_count == 0)
                {
                    return false;
                }

                int lz = BitOperations.LeadingZeroCount(_acc);
                if (lz < _count)
                {
                    zeros += lz;
                    _acc = lz == 63 ? 0 : _acc << (lz + 1);
                    _count -= lz + 1;
                    return true;
                }

                zeros += _count;
                _acc = 0;
                _count = 0;
                if (zeros > 1 << 26)
                {
                    return false;
                }
            }
        }

        private void Fill()
        {
            while (_count <= 56 && _pos < _data.Length)
            {
                _acc |= (ulong)_data[_pos++] << (56 - _count);
                _count += 8;
            }
        }
    }
}
