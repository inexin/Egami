using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The maker sensor-data codecs, each written from its clean-room specification (a study-only session read LibRaw and rawspeed
/// for structure and described the formats in its own words; these decoders were written from those descriptions alone):
/// Pentax Huffman, Nikon Huffman with its curve, Sony ARW2 blocks, ARW1 and tiled lossless JPEG, Olympus, Panasonic RawFormat 4
/// to 8, Canon CR2's sliced lossless JPEG, Canon CR3's CRX (<see cref="CrxDecoder"/>), and the plain packings several makers use.
/// </summary>
internal static class MakerDecoders
{
    public static void Decode(RawSensor sensor, RawTiff tiff, RawPixels pixels, EgamiInput input, ParallelOptions parallel, Action<int, string> damaged)
    {
        long offset = tiff.Origin + (sensor.Offsets.Length > 0 ? sensor.Offsets[0] : 0);
        // A count of 0 means the data runs to the end of the file (Panasonic).
        long count = sensor.Counts.Length > 0 && sensor.Counts.Sum() > 0 ? sensor.Counts.Sum() : tiff.Length - offset;
        if (offset <= 0 || offset >= tiff.Length)
        {
            throw new InvalidDataException("The raw data lies outside the file.");
        }

        if (count > tiff.Length - offset)
        {
            count = tiff.Length - offset;
            // Panasonic's data has no count, and some Fujifilm bodies (the X-H2S) record one past the end of the file; their
            // decoders report what is really missing themselves.
            if (sensor.Codec is not (RawCodec.PanasonicV4 or RawCodec.PanasonicV5 or RawCodec.PanasonicV6 or RawCodec.PanasonicV7 or RawCodec.PanasonicV8 or RawCodec.FujiCompressed or RawCodec.CanonCrx))
            {
                damaged(0, "The raw data runs past the end of the file; what is missing reads as black.");
            }
        }

        try
        {
            Dispatch(sensor, tiff, pixels, input, parallel, damaged, offset, count);
        }
        catch (Exception e) when (Malformed(e))
        {
            // Every codec checks what the file gives it; this is the backstop that keeps a check a decoder missed from
            // surfacing as anything but malformed data.
            throw new InvalidDataException($"The {sensor.Codec} raw data is malformed.", e);
        }

        if (sensor.Codec is RawCodec.PanasonicV4 or RawCodec.PanasonicV5 or RawCodec.PanasonicV6 or RawCodec.PanasonicV7 or RawCodec.PanasonicV8)
        {
            FillZeros(pixels, parallel);
        }
    }

    /// <summary>Gets whether an exception is malformed input reaching an index, slice or arithmetic check.</summary>
    internal static bool Malformed(Exception e) => e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException
        or OverflowException or DivideByZeroException
        || (e is AggregateException a && a.InnerExceptions.All(Malformed));

    private static void Dispatch(RawSensor sensor, RawTiff tiff, RawPixels pixels, EgamiInput input, ParallelOptions parallel, Action<int, string> damaged, long offset, long count)
    {
        ReadOnlySpan<byte> data = tiff.Data.AsSpan((int)offset, (int)count);
        switch (sensor.Codec)
        {
            case RawCodec.Unpacked16:
                Unpacked16(data, pixels, sensor.BigEndian);
                break;
            case RawCodec.Packed12Lsb:
                Packed12Lsb(data, pixels);
                break;
            case RawCodec.Packed14:
                Packed14(data, pixels);
                break;
            case RawCodec.PentaxHuffman:
                Pentax(data, pixels, (PentaxTable?)sensor.CodecData, sensor.Bits);
                break;
            case RawCodec.Nikon:
                Nikon(data, pixels, (NikonMeta)sensor.CodecData!, sensor.Bits);
                break;
            case RawCodec.SonyArw2:
                SonyArw2(tiff.Data, (int)offset, (int)count, pixels, (ushort[])sensor.CodecData!, parallel);
                break;
            case RawCodec.SonyArw1:
                SonyArw1(data, pixels);
                break;
            case RawCodec.SonyLossless:
                SonyLossless(sensor, tiff, pixels, input, parallel, damaged);
                break;
            case RawCodec.SonyArw6:
                if (sensor.Offsets.Length != 1)
                {
                    throw new NotSupportedException("Egami reads an ARW6 image stored in one strip only.");
                }

                SonyArw6.Decode(tiff.Data.AsMemory((int)offset, (int)count), ((SonyArw6Tags)sensor.CodecData!).Bits, pixels, input, parallel, damaged);
                break;
            case RawCodec.Olympus:
                Olympus(data, pixels, (OlympusParams)sensor.CodecData!);
                break;
            case RawCodec.OlympusPacked:
                OlympusPacked(data, pixels, (OlympusPacking)sensor.CodecData!, sensor.BigEndian);
                break;
            case RawCodec.PanasonicV4 when !((PanasonicTags)sensor.CodecData!).Modern && data.Length >= 2L * pixels.Width * pixels.Height:
                // An old file without tag 0x0118 is told apart by its data's size (RW2 spec, section 1): 16-bit words holding
                // left-aligned 12-bit values, 12-bit packing with a control byte after every ten values, or RawFormat 4.
                OlympusPacked(data, pixels, OlympusPacking.LeftAligned, false);
                break;
            case RawCodec.PanasonicV4 when !((PanasonicTags)sensor.CodecData!).Modern && data.Length >= 3L * pixels.Width * pixels.Height / 2:
                OlympusPacked(data, pixels, OlympusPacking.WithControl, false);
                break;
            case RawCodec.PanasonicV4:
            case RawCodec.PanasonicV5:
                PanasonicBlocks(data, pixels, sensor, parallel, damaged);
                break;
            case RawCodec.PanasonicV6:
                PanasonicV6(data, pixels, sensor.Bits, parallel, damaged);
                break;
            case RawCodec.PanasonicV7:
                PanasonicV7(data, pixels, sensor.Bits, parallel, damaged);
                break;
            case RawCodec.PanasonicV8:
                PanasonicV8(tiff, pixels, (PanasonicTags)sensor.CodecData!, parallel, damaged);
                break;
            case RawCodec.Canon:
                Canon(tiff.Data, (int)offset, (int)count, pixels, (CanonSlices)sensor.CodecData!, damaged);
                break;
            case RawCodec.CanonSraw:
                CanonSraw(tiff.Data, (int)offset, (int)count, pixels, (CanonSraw)sensor.CodecData!, parallel, damaged);
                break;
            case RawCodec.NikonPacked:
                NikonPacked(sensor, tiff, pixels, (NikonPacking)sensor.CodecData!, parallel);
                break;
            case RawCodec.NikonSmall:
                NikonSmall(tiff.Data, (int)offset, (int)count, pixels, parallel);
                break;
            case RawCodec.FujiCompressed:
                FujiDecoder.Decode(tiff.Data, (int)offset, (int)count, pixels, parallel, damaged);
                break;
            case RawCodec.CanonCrx:
                CrxDecoder.Decode(tiff.Data, offset, count, pixels, (CrxHeader)sensor.CodecData!, input, parallel, damaged);
                break;
            case RawCodec.SamsungUncompressed:
                SamsungDecoder.Uncompressed(tiff.Data, (int)offset, (int)count, pixels, (SamsungLayout)sensor.CodecData!, parallel);
                break;
            case RawCodec.SamsungV0:
                // The row table may lie past the strip, further than the file has been read.
                SamsungRows rows = (SamsungRows)sensor.CodecData!;
                tiff.Source.Ensure(rows.Table + (4L * pixels.Height));
                SamsungDecoder.V0(tiff.Data, offset, count, pixels, rows, tiff.Length, parallel);
                break;
            case RawCodec.SamsungV1:
                SamsungDecoder.V1(data, pixels, sensor.Bits);
                break;
            case RawCodec.SamsungV2:
                SamsungDecoder.V2(data, pixels, sensor.Bits);
                break;
            case RawCodec.EpsonBlocks:
                EpsonBlocks(tiff.Data, (int)offset, (int)count, pixels, parallel, damaged);
                break;
            case RawCodec.CanonCrw:
                CanonCrwDecoder.Decode(data, pixels, (CrwLayout)sensor.CodecData!, damaged);
                break;
            case RawCodec.MrwWords:
                MrwWords(data, pixels);
                break;
            default:
                throw new NotSupportedException($"Egami does not read the {sensor.Codec} raw codec yet.");
        }
    }

    /// <summary>
    /// Panasonic cameras write their mapped defective pixels as 0 (measured: Adobe DNG Converter fills exactly those); each
    /// becomes the mean of the non-zero samples of its colour two pixels away.
    /// </summary>
    private static void FillZeros(RawPixels pixels, ParallelOptions parallel)
    {
        // Each fill comes from the stored values alone, all found before any is written: filling in place on several threads
        // let a fill read a neighbour another thread had just filled, so the result changed from run to run.
        int width = pixels.Width, height = pixels.Height;
        List<(int Y, int X, ushort Value)> fills = [];
        RawParallel.For(0, height, parallel, y =>
        {
            ReadOnlySpan<ushort> row = pixels.U16Row(y);
            List<(int, int, ushort)>? found = null;
            for (int x = 0; x < width; x++)
            {
                if (row[x] != 0)
                {
                    continue;
                }

                int sum = 0, n = 0;
                for (int k = 0; k < 4; k++)
                {
                    int xx = x + (k == 0 ? -2 : k == 1 ? 2 : 0), yy = y + (k == 2 ? -2 : k == 3 ? 2 : 0);
                    if (xx >= 0 && xx < width && yy >= 0 && yy < height && pixels.U16Row(yy)[xx] is ushort v and > 0)
                    {
                        sum += v;
                        n++;
                    }
                }

                if (n > 0)
                {
                    (found ??= []).Add((y, x, (ushort)(sum / n)));
                }
            }

            if (found is not null)
            {
                lock (fills)
                {
                    fills.AddRange(found);
                }
            }
        });

        foreach ((int y, int x, ushort value) in fills)
        {
            pixels.U16Row(y)[x] = value;
        }
    }

    private static void Unpacked16(ReadOnlySpan<byte> data, RawPixels pixels, bool bigEndian)
    {
        Span<ushort> out16 = pixels.U16;
        int n = Math.Min(out16.Length, data.Length / 2);
        for (int i = 0; i < n; i++)
        {
            out16[i] = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
        }
    }

    /// <summary>12-bit samples packed two in three bytes, least significant bits first (Sony spec, section 6; Fujifilm's 12-bit RAF, measured).</summary>
    /// <summary>Minolta's 16-bit storage: a big-endian word each, though only 12 bits are sensor data (what lies above reads as full).</summary>
    private static void MrwWords(ReadOnlySpan<byte> data, RawPixels pixels)
    {
        Span<ushort> output = pixels.U16;
        for (int i = 0; i < output.Length && (i * 2) + 1 < data.Length; i++)
        {
            output[i] = (ushort)Math.Min(System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]), (ushort)4095);
        }
    }

    private static void Packed12Lsb(ReadOnlySpan<byte> data, RawPixels pixels)
    {
        Span<ushort> out16 = pixels.U16;
        for (int i = 0, p = 0; i + 1 < out16.Length && p + 2 < data.Length; i += 2, p += 3)
        {
            out16[i] = (ushort)(data[p] | ((data[p + 1] & 0xF) << 8));
            out16[i + 1] = (ushort)((data[p + 1] >> 4) | (data[p + 2] << 4));
        }
    }

    /// <summary>
    /// Epson's ERF (measured on the R-D1, R-D1s and R-D1x): each row is 16-byte blocks, 15 bytes holding ten 12-bit samples most
    /// significant bit first, then a zero pad byte. A row's end is padded to a whole block.
    /// </summary>
    private static void EpsonBlocks(byte[] file, int offset, int count, RawPixels pixels, ParallelOptions parallel, Action<int, string> damaged)
    {
        int width = pixels.Width, height = pixels.Height;
        long rowBytes = ((width + 9L) / 10) * 16;
        if (count < (rowBytes * (height - 1)) + (((width - 1) / 10) * 16L) + 15)
        {
            damaged(0, "The ERF raw data ends early; what is missing reads as black.");
        }

        RawParallel.For(0, height, parallel, y =>
        {
            Span<ushort> row = pixels.U16Row(y);
            long at = y * rowBytes;
            for (int x = 0; x < width; x += 10)
            {
                long block = at + ((x / 10) * 16L);
                if (block + 15 > count)
                {
                    // Data that ends inside a row leaves the rest of it black.
                    return;
                }

                ReadOnlySpan<byte> b = file.AsSpan(offset + (int)block, 15);
                for (int k = 0; k < 10 && x + k < width; k++)
                {
                    int i = (k * 3) >> 1;
                    row[x + k] = (k & 1) == 0
                        ? (ushort)((b[i] << 4) | (b[i + 1] >> 4))
                        : (ushort)(((b[i] & 15) << 8) | b[i + 1]);
                }
            }
        });
    }

    /// <summary>
    /// 14-bit samples packed without gaps into little-endian 32-bit words, each read from its most significant bit
    /// (Fujifilm's 14-bit uncompressed RAF of a Bayer body, measured).
    /// </summary>
    private static void Packed14(ReadOnlySpan<byte> data, RawPixels pixels)
    {
        Span<ushort> out16 = pixels.U16;
        ulong buffer = 0;
        int held = 0;
        for (int i = 0, p = 0; i < out16.Length; i++)
        {
            if (held < 14)
            {
                if (p + 4 > data.Length)
                {
                    break;
                }

                buffer = (buffer << 32) | BinaryPrimitives.ReadUInt32LittleEndian(data[p..]);
                p += 4;
                held += 32;
            }

            held -= 14;
            out16[i] = (ushort)((buffer >> held) & 0x3FFF);
        }
    }

    /// <summary>A most-significant-bit-first reader of plain bytes, no stuffing; past the end it reads zeros.</summary>
    internal ref struct MsbBits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;
        private ulong _buffer;
        private int _count;

        public readonly bool Overrun => _pos > _data.Length + 8;

        public uint Peek(int n)
        {
            Fill();
            return n == 0 ? 0 : (uint)(_buffer >> (64 - n));
        }

        public void Skip(int n)
        {
            _buffer <<= n;
            _count -= n;
        }

        public uint Read(int n)
        {
            if (n == 0)
            {
                return 0;
            }

            uint v = Peek(n);
            Skip(n);
            return v;
        }

        /// <summary>Counts zero bits up to and including the terminating one bit, at most <paramref name="max"/> zeros (the one is then not read).</summary>
        public int Zeros(int max)
        {
            int zeros = 0;
            while (zeros < max)
            {
                Fill();
                int lead = BitOperations.LeadingZeroCount(_buffer);
                if (lead >= 56)
                {
                    lead = Math.Min(56, max - zeros);
                    Skip(lead);
                    zeros += lead;
                    if (_pos > _data.Length + 16)
                    {
                        return zeros;
                    }

                    continue;
                }

                int take = Math.Min(lead, max - zeros);
                Skip(take);
                zeros += take;
                if (zeros < max)
                {
                    Skip(1);
                    return zeros;
                }
            }

            return zeros;
        }

        private void Fill()
        {
            while (_count <= 56)
            {
                ulong b = _pos < _data.Length ? _data[_pos] : 0UL;
                _pos++;
                _buffer |= b << (56 - _count);
                _count += 8;
            }
        }
    }

    /// <summary>A Huffman decoder from a 16-bit peek: (length, symbol) per peek value.</summary>
    internal sealed class PeekTable
    {
        private readonly ushort[] _entries;

        public PeekTable(int bits)
        {
            Bits = bits;
            _entries = new ushort[1 << bits];
        }

        public int Bits { get; }

        /// <summary>Builds the canonical table of JPEG-style counts per length and symbols (T.81 Annex C).</summary>
        public static PeekTable Canonical(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> symbols)
        {
            PeekTable t = new(16);
            int code = 0, k = 0;
            for (int length = 1; length <= 16; length++)
            {
                for (int i = 0; i < counts[length - 1] && k < symbols.Length; i++, k++, code++)
                {
                    t.Set(code, length, symbols[k]);
                }

                code <<= 1;
            }

            return t;
        }

        public void Set(int code, int length, int symbol)
        {
            int shift = Bits - length;
            for (int j = 0; j < 1 << shift; j++)
            {
                int at = (code << shift) | j;
                if (_entries[at] == 0)
                {
                    _entries[at] = (ushort)((length << 8) | symbol);
                }
            }
        }

        /// <summary>Decodes one symbol; returns −1 for a code the table does not have.</summary>
        public int Decode(ref MsbBits bits)
        {
            int e = _entries[bits.Peek(Bits)];
            if (e == 0)
            {
                return -1;
            }

            bits.Skip(e >> 8);
            return e & 0xFF;
        }
    }

    /// <summary>The JPEG sign extension of r read in <paramref name="length"/> bits (T.81 F.2.2.1).</summary>
    internal static int Extend(uint r, int length) => length == 0 ? 0 : (r & (1u << (length - 1))) == 0 ? (int)r - ((1 << length) - 1) : (int)r;

    /// <summary>Pentax PEF Huffman (PEF spec, sections 2 to 4).</summary>
    /// <summary>Builds the Huffman decoder from maker-note tag 0x0220, or the default table (PEF spec, section 2).</summary>
    internal static PeekTable PentaxCodes(PentaxTable? table)
    {
        PeekTable codes;
        if (table is not null)
        {
            byte[] b = table.Bytes;
            int U(int at) => table.BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at));
            int depth = U(0) + 12;
            if (depth is < 1 or > 15 || 14 + (3 * depth) > b.Length)
            {
                throw new InvalidDataException("The Pentax Huffman table is not valid.");
            }

            codes = new PeekTable(12);
            for (int c = 0; c < depth; c++)
            {
                int length = b[14 + (2 * depth) + c];
                if (length is < 1 or > 12)
                {
                    throw new InvalidDataException("The Pentax Huffman table has a code length outside 1 to 12.");
                }

                codes.Set((U(14 + (2 * c)) >> (12 - length)) & ((1 << length) - 1), length, c);
            }
        }
        else
        {
            codes = PeekTable.Canonical([0, 2, 3, 1, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0], [3, 4, 2, 5, 1, 6, 0, 7, 8, 9, 10, 11, 12]);
        }

        return codes;
    }

    private static void Pentax(ReadOnlySpan<byte> data, RawPixels pixels, PentaxTable? table, int bits)
    {
        PeekTable codes = PentaxCodes(table);
        MsbBits reader = new(data);
        int width = pixels.Width, height = pixels.Height, max = (1 << bits) - 1;
        for (int y = 0; y < height; y++)
        {
            Span<ushort> row = pixels.U16Row(y);
            Span<int> pred = [y >= 2 ? pixels.U16Row(y - 2)[0] : 0, y >= 2 && width > 1 ? pixels.U16Row(y - 2)[1] : 0];
            for (int x = 0; x < width; x++)
            {
                int s = codes.Decode(ref reader);
                if (s < 0 || reader.Overrun)
                {
                    throw new InvalidDataException($"The Pentax data is damaged at row {y}.");
                }

                pred[x & 1] += Extend(reader.Read(s), s);
                if ((uint)pred[x & 1] > (uint)max)
                {
                    throw new InvalidDataException($"The Pentax data decodes outside the sample range at row {y}.");
                }

                row[x] = (ushort)pred[x & 1];
            }
        }
    }

    private static readonly (byte[] Counts, byte[] Symbols)[] NikonTables =
    [
        ([0, 1, 5, 1, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0], [5, 4, 3, 6, 2, 7, 1, 0, 8, 9, 11, 10, 12]),
        ([0, 1, 5, 1, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0], [0x39, 0x5A, 0x38, 0x27, 0x16, 5, 4, 3, 2, 1, 0, 11, 12, 12]),
        ([0, 1, 4, 2, 3, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0], [5, 4, 6, 3, 7, 2, 8, 1, 9, 0, 10, 11, 12]),
        ([0, 1, 4, 3, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0], [5, 6, 4, 7, 8, 3, 9, 2, 1, 0, 10, 11, 12, 13, 14]),
        ([0, 1, 5, 1, 1, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0], [8, 0x5C, 0x4B, 0x3A, 0x29, 7, 6, 5, 4, 3, 2, 1, 0, 13, 14]),
        ([0, 1, 4, 2, 2, 3, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0], [7, 6, 8, 5, 9, 4, 10, 3, 11, 12, 2, 0, 1, 13, 14]),
    ];

    /// <summary>
    /// Returns a Nikon file's curve from its metadata block, indexed by the decoded code (NEF spec, section 4): the stored
    /// points (linearly interpolated between for the stepped kind of lossy data), the identity past them and for lossless data.
    /// </summary>
    internal static ushort[] NikonCurve(NikonMeta meta, int bits)
    {
        byte[] m = meta.Bytes;
        int U(int at) => at + 2 <= m.Length ? (meta.BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(at))) : 0;
        int ver0 = m.Length > 0 ? m[0] : 0, ver1 = m.Length > 1 ? m[1] : 0;
        int at = 2 + (ver0 == 0x49 || ver1 == 0x58 ? 2110 : 0);

        int csize = U(at + 8);
        int max = (1 << bits) & 0x7FFF;
        ushort[] curve = new ushort[0x10000];
        for (int i = 0; i < curve.Length; i++)
        {
            curve[i] = (ushort)Math.Min(i, 65535);
        }

        bool stepped = false;
        if (ver0 == 0x44 && (ver1 is 0x20 or 0x40) && csize > 1)
        {
            int step = max / (csize - 1);
            if (step > 0 && (ver1 == 0x20 || step > 3))
            {
                stepped = true;
                if (ver1 == 0x40)
                {
                    step /= 4;
                    max /= 4;
                }

                for (int i = 0; i < csize && i * step < curve.Length; i++)
                {
                    curve[i * step] = (ushort)U(at + 10 + (2 * i));
                }

                for (int i = 0; i < max; i++)
                {
                    int a = i - (i % step);
                    if (a + step < curve.Length)
                    {
                        curve[i] = (ushort)(((curve[a] * (step - (i % step))) + (curve[a + step] * (i % step))) / step);
                    }
                }
            }
        }

        if (!stepped && ver0 != 0x46 && csize is > 0 and <= 0x4001)
        {
            for (int i = 0; i < csize; i++)
            {
                curve[i] = (ushort)U(at + 10 + (2 * i));
            }
        }

        return curve;
    }

    /// <summary>Nikon NEF Huffman with its curve and split row (NEF spec, sections 3 to 6).</summary>
    private static void Nikon(ReadOnlySpan<byte> data, RawPixels pixels, NikonMeta meta, int bits)
    {
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0x10 && data[2] == 0xFF && data[3] == 0x50)
        {
            throw new NotSupportedException("Egami does not read Nikon's High Efficiency (JPEG XS) raw data.");
        }

        byte[] m = meta.Bytes;
        int U(int at) => at + 2 <= m.Length ? (meta.BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(at))) : 0;
        int ver0 = m.Length > 0 ? m[0] : 0, ver1 = m.Length > 1 ? m[1] : 0;
        int at = 2 + (ver0 == 0x49 || ver1 == 0x58 ? 2110 : 0);

        // The initial vertical predictors in LibRaw's order (open point of the spec): (even, even), (even, odd), (odd, even), (odd, odd).
        int[,] vpred = { { U(at), U(at + 2) }, { U(at + 4), U(at + 6) } };
        ushort[] curve = NikonCurve(meta, bits);
        int split = ver0 == 0x44 && (ver1 is 0x20 or 0x40) ? U(562) : 0;
        int tree = (ver0 == 0x46 ? 2 : 0) + (bits == 14 ? 3 : 0);
        PeekTable codes = PeekTable.Canonical(NikonTables[tree].Counts, NikonTables[tree].Symbols);
        MsbBits reader = new(data);
        int width = pixels.Width, height = pixels.Height;
        Span<int> hpred = stackalloc int[2];
        for (int y = 0; y < height; y++)
        {
            if (split > 0 && y == split && split < height)
            {
                codes = PeekTable.Canonical(NikonTables[tree + 1].Counts, NikonTables[tree + 1].Symbols);
            }

            Span<ushort> row = pixels.U16Row(y);
            for (int x = 0; x < width; x++)
            {
                int s = codes.Decode(ref reader);
                if (s < 0 || reader.Overrun)
                {
                    throw new InvalidDataException($"The Nikon data is damaged at row {y}.");
                }

                int length = s & 15, shl = s >> 4;
                int r = (int)reader.Read(length - shl);
                int d = (((2 * r) + 1) << shl) >> 1;
                if (length > 0 && (d & (1 << (length - 1))) == 0)
                {
                    d -= (1 << length) - (shl == 0 ? 1 : 0);
                }

                if (length == 0)
                {
                    d = 0;
                }

                if (x < 2)
                {
                    vpred[y & 1, x] += d;
                    hpred[x] = vpred[y & 1, x];
                }
                else
                {
                    hpred[x & 1] += d;
                }

                row[x] = curve[Math.Clamp(hpred[x & 1], 0, 0x3FFF)];
            }
        }
    }

    /// <summary>Sony ARW2: per row, 16-byte blocks of 16 same-parity pixels (Sony spec, sections 2 and 3).</summary>
    private static void SonyArw2(byte[] file, int offset, int count, RawPixels pixels, ushort[] curve, ParallelOptions parallel)
    {
        int width = pixels.Width;
        RawParallel.For(0, pixels.Height, parallel, y =>
        {
            Span<ushort> row = pixels.U16Row(y);
            Span<int> p = stackalloc int[16];
            int rowStart = offset + (y * width);
            if (rowStart + width > offset + count)
            {
                return;
            }

            for (int c = 0; c + 32 <= width; c += 32)
            {
                for (int half = 0; half < 2; half++)
                {
                    ReadOnlySpan<byte> block = file.AsSpan(rowStart + c + (half * 16), 16);
                    UInt128 bits = BinaryPrimitives.ReadUInt128LittleEndian(block);
                    int max = (int)(bits & 0x7FF), min = (int)((bits >> 11) & 0x7FF);
                    int imax = (int)((bits >> 22) & 0xF), imin = (int)((bits >> 26) & 0xF);
                    int sh = 0;
                    while (sh < 4 && (0x80 << sh) <= max - min)
                    {
                        sh++;
                    }

                    int field = 30;
                    for (int i = 0; i < 16; i++)
                    {
                        if (i == imax)
                        {
                            p[i] = max;
                        }
                        else if (i == imin)
                        {
                            p[i] = min;
                        }
                        else
                        {
                            p[i] = Math.Min(0x7FF, min + ((int)((bits >> field) & 0x7F) << sh));
                            field += 7;
                        }

                        row[c + half + (2 * i)] = curve[2 * p[i]];
                    }
                }
            }
        });
    }

    /// <summary>Sony ARW1: one bit stream, columns right to left, even rows then odd, one running predictor (Sony spec, section 4).</summary>
    private static void SonyArw1(ReadOnlySpan<byte> data, RawPixels pixels)
    {
        MsbBits reader = new(data);
        int width = pixels.Width, height = pixels.Height, encoded = height + 8;
        int pred = 0;
        for (int x = width - 1; x >= 0; x--)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                for (int y = pass; y < encoded; y += 2)
                {
                    int length;
                    uint b = reader.Read(2);
                    if (b == 3)
                    {
                        length = 1;
                    }
                    else if (b == 2)
                    {
                        length = 2;
                    }
                    else if (b == 1)
                    {
                        length = reader.Read(1) == 1 ? 0 : 3;
                    }
                    else
                    {
                        length = 4;
                        while (length < 17 && reader.Read(1) == 0)
                        {
                            length++;
                        }
                    }

                    pred += Extend(reader.Read(length), length);
                    if (reader.Overrun || (uint)pred >= 4096)
                    {
                        throw new InvalidDataException("The ARW1 data is damaged.");
                    }

                    if (y < height)
                    {
                        pixels.U16Row(y)[x] = (ushort)pred;
                    }
                }
            }
        }
    }

    /// <summary>Sony's lossless compressed tiles: a 4-component lossless JPEG per tile, each sample one 2 × 2 quad (Sony spec, section 5).</summary>
    private static void SonyLossless(RawSensor sensor, RawTiff tiff, RawPixels pixels, EgamiInput input, ParallelOptions parallel, Action<int, string> damaged)
    {
        // A tile's JPEG holds the tile's samples, with some padding at most; no tile is larger than the image needs.
        long tileSamples = Math.Min((long)sensor.UnitWidth * sensor.UnitHeight, (long)pixels.Width * pixels.Height);
        long mostSamples = (tileSamples * 2) + 65536;
        int across = sensor.UnitsAcross, units = Math.Min(across * sensor.UnitsDown, Math.Min(sensor.Offsets.Length, sensor.Counts.Length));
        List<(int, string)> reports = [];
        RawParallel.For(0, units, parallel, u =>
        {
            int x0 = u % across * sensor.UnitWidth, y0 = u / across * sensor.UnitHeight;
            long at = tiff.Origin + sensor.Offsets[u];
            long n = Math.Min(sensor.Counts[u], tiff.Length - at);
            try
            {
                LosslessJpeg jpeg = LosslessJpeg.OpenReused(tiff.Data, (int)at, (int)n);
                if (jpeg.SampleCount > mostSamples)
                {
                    throw new InvalidDataException("The lossless JPEG is larger than its tile.");
                }

                input.CheckMemory(jpeg.SampleCount * sizeof(ushort));
                ushort[] buffer = ArrayPool<ushort>.Shared.Rent((int)jpeg.SampleCount);
                try
                {
                    Span<ushort> s = buffer.AsSpan(0, (int)jpeg.SampleCount);
                    s.Clear();
                    if (!jpeg.Decode(s))
                    {
                        lock (reports)
                        {
                            reports.Add((u, $"Tile {u} ends early; what is missing reads as black."));
                        }
                    }

                    int fw = jpeg.Width, comps = jpeg.Components;
                    for (int jr = 0; jr < jpeg.Height; jr++)
                    {
                        for (int jc = 0; jc < fw; jc++)
                        {
                            for (int c = 0; c < Math.Min(comps, 4); c++)
                            {
                                int y = y0 + (2 * jr) + (c >> 1), x = x0 + (2 * jc) + (c & 1);
                                if (y < pixels.Height && x < pixels.Width)
                                {
                                    pixels.U16Row(y)[x] = s[(((jr * fw) + jc) * comps) + c];
                                }
                            }
                        }
                    }
                }
                finally
                {
                    ArrayPool<ushort>.Shared.Return(buffer);
                }
            }
            catch (InvalidDataException e)
            {
                lock (reports)
                {
                    reports.Add((u, $"Tile {u} is damaged ({e.Message})."));
                }
            }
        });
        foreach ((int u, string message) in reports.OrderBy(r => r.Item1))
        {
            damaged(u, message);
        }
    }

    /// <summary>Olympus ORF, the general algorithm driven by the 14 parameters (ORF spec, sections 2 to 5).</summary>
    /// <summary>Checks the stream header tag 0x0653 describes (its last byte is 1) and returns where the coded data starts.</summary>
    internal static int OlympusStart(ReadOnlySpan<byte> data, int t653)
    {
        int header = t653 + 2;
        if (t653 < 1 || data.Length < header || data[t653 - 1] != 1)
        {
            throw new InvalidDataException("The ORF compressed stream header is not what its parameters say.");
        }

        return header;
    }

    private static void Olympus(ReadOnlySpan<byte> data, RawPixels pixels, OlympusParams p)
    {
        ushort[] t = p.T;
        int t640 = t[0], t641 = t[1], t642 = t[2], t643 = t[3], t644 = t[4], t645 = t[5], t646 = t[6];
        int t647 = t[7], t648 = t[8], t649 = t[9], t650 = t[10], t651 = t[11], t652 = t[12], t653 = t[13];
        MsbBits reader = new(data[OlympusStart(data, t653)..]);
        int width = pixels.Width, height = pixels.Height;
        Span<int> mag = stackalloc int[2], run = stackalloc int[2], k = stackalloc int[2];
        for (int y = 0; y < height; y++)
        {
            mag.Clear();
            run.Clear();
            k.Clear();
            Span<ushort> row = pixels.U16Row(y);
            ReadOnlySpan<ushort> up = y >= 2 ? pixels.U16Row(y - 2) : default;
            for (int x = 0; x < width; x++)
            {
                int c = x & 1;
                run[c] = x >= 2 && mag[c] <= 1 << t645 ? run[c] + 1 : 0;
                int wbits;
                if (x < 2)
                {
                    wbits = t649;
                }
                else
                {
                    int hb = 32 - BitOperations.LeadingZeroCount((uint)(mag[c] & 0xFFFF));
                    (int a, int b) = run[c] >= t646 ? (t647, t648) : (t649, t650);
                    wbits = a + Math.Max(hb - b, -1) + 1;
                }

                wbits = Math.Min(wbits, t651);
                if (wbits >= 16)
                {
                    throw new InvalidDataException($"The ORF data is damaged at row {y}.");
                }

                int sign = (int)reader.Read(1);
                int x643 = (int)reader.Read(t643);
                int x640 = (int)reader.Read(t640);
                int high = reader.Zeros(t652);
                if (high >= t652)
                {
                    high = (int)reader.Read(15 - wbits);
                    reader.Skip(1);
                }

                int low = (int)reader.Read(wbits);
                int m = (high << wbits) | low;
                int r = sign == 0 ? m : ~m;
                int v = x >= 2 ? k[c] : 0;
                int g, kv;
                if (t643 == 0)
                {
                    g = r;
                    kv = 0;
                }
                else if (t643 == 1)
                {
                    g = x643 + (2 * (v + r));
                    kv = v + (g >> 1);
                }
                else
                {
                    g = x643 + (4 * (v + r));
                    kv = ((g >> 1) & ~1) + v + (g >> 2);
                }

                k[c] = t644 == 15 ? 0 : kv >> t644;
                mag[c] = m;
                int wv = x >= 2 ? row[x - 2] >> t640 : t642;
                int nv = y >= 2 ? up[x] >> t640 : t642;
                int nw = x >= 2 && y >= 2 ? up[x - 2] >> t640 : t642;
                int dw = wv - nw, dn = nv - nw;
                int pred;
                if (dw != 0 && dn != 0 && (dw < 0) != (dn < 0))
                {
                    pred = Math.Abs(dw) > 1 << t641 || Math.Abs(dn) > 1 << t641 ? wv + nv - nw : (wv + nv) >> 1;
                }
                else
                {
                    pred = Math.Abs(dw) > Math.Abs(dn) ? wv : nv;
                }

                row[x] = (ushort)(x640 + ((g + pred) << t640));
                if (reader.Overrun)
                {
                    throw new InvalidDataException($"The ORF data ends at row {y}.");
                }
            }
        }
    }

    private static void OlympusPacked(ReadOnlySpan<byte> data, RawPixels pixels, OlympusPacking packing, bool bigEndian)
    {
        int width = pixels.Width, height = pixels.Height;
        switch (packing)
        {
            case OlympusPacking.LeftAligned:
                for (int y = 0; y < height; y++)
                {
                    Span<ushort> row = pixels.U16Row(y);
                    for (int x = 0; x < width && ((y * width) + x + 1) * 2 <= data.Length; x++)
                    {
                        int at = ((y * width) + x) * 2;
                        row[x] = (ushort)((bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..])) >> 4);
                    }
                }

                break;
            case OlympusPacking.WithControl:
                {
                    int rowBytes = (width * 3 / 2) + ((width + 2) / 10);
                    for (int y = 0; y < height; y++)
                    {
                        Span<ushort> row = pixels.U16Row(y);
                        int p = y * rowBytes;
                        for (int x = 0; x + 1 < width && p + 2 < data.Length; x += 2)
                        {
                            row[x] = (ushort)(data[p] | ((data[p + 1] & 0xF) << 8));
                            row[x + 1] = (ushort)((data[p + 1] >> 4) | (data[p + 2] << 4));
                            p += 3;
                            if ((x + 2) % 10 == 0)
                            {
                                p++;
                            }
                        }
                    }

                    break;
                }

            default:
                {
                    // Msb32 and interlaced: 12-bit MSB-first packing; interlaced files hold the even rows first and the odd
                    // rows from the next 2048-byte boundary.
                    int rowBytes = width * 3 / 2;
                    int oddStart = packing == OlympusPacking.Interlaced ? (((height + 1) / 2 * rowBytes) + 2047) & ~2047 : 0;
                    for (int y = 0; y < height; y++)
                    {
                        int start = packing == OlympusPacking.Interlaced ? (y % 2 == 0 ? y / 2 * rowBytes : oddStart + (y / 2 * rowBytes)) : y * rowBytes;
                        if (start + rowBytes > data.Length)
                        {
                            // Interlaced, an odd row that is cut off comes before even rows that are all there.
                            continue;
                        }

                        RawDecoder.Ints(data[start..], 12, true, pixels.U16Row(y));
                    }

                    break;
                }
        }
    }

    /// <summary>Panasonic RawFormat 4 and 5: 0x4000-byte blocks with their halves swapped, 16-byte packets (RW2 spec, sections 2 to 4).</summary>
    private static void PanasonicBlocks(ReadOnlySpan<byte> data, RawPixels pixels, RawSensor sensor, ParallelOptions parallel, Action<int, string> damaged)
    {
        PanasonicTags tags = (PanasonicTags)sensor.CodecData!;
        bool v5 = sensor.Codec == RawCodec.PanasonicV5;
        int perPacket = v5 ? (sensor.Bits == 14 ? 9 : 10) : 14;
        int split = tags.Modern ? 0x1FF8 : 0;
        long total = (long)pixels.Width * pixels.Height;
        int packetsPerBlock = 0x4000 / 16;
        long packets = (total + perPacket - 1) / perPacket;
        int blocks = (int)((packets + packetsPerBlock - 1) / packetsPerBlock);

        // The last block needs its packets' bytes: those after the split, and the whole block when they wrap past its end.
        long last = (packets - (((long)blocks - 1) * packetsPerBlock)) * 16;
        long needed = (((long)blocks - 1) * 0x4000) + (last <= 0x4000 - split ? split + last : 0x4000);
        ReportShort(data.Length, needed, damaged);
        byte[] file = data.ToArray();
        RawParallel.For(0, blocks, parallel, b =>
        {
            byte[] block = ArrayPool<byte>.Shared.Rent(0x4000 + 1);
            try
            {
                Array.Clear(block, 0, 0x4001);
                int start = b * 0x4000;
                int length = Math.Min(0x4000, file.Length - start);
                if (length <= 0)
                {
                    return;
                }

                // Logical order: the bytes from the split on, then the bytes before it.
                int tail = Math.Max(0, Math.Min(length, 0x4000) - split);
                file.AsSpan(Math.Min(start + split, file.Length), Math.Max(0, Math.Min(tail, length - split))).CopyTo(block);
                file.AsSpan(start, Math.Min(split, length)).CopyTo(block.AsSpan(0x4000 - split));
                Span<ushort> all = pixels.U16;
                for (int k = 0; k < packetsPerBlock; k++)
                {
                    long pixel = ((long)b * packetsPerBlock + k) * perPacket;
                    if (pixel >= total)
                    {
                        break;
                    }

                    UInt128 bits = BinaryPrimitives.ReadUInt128LittleEndian(block.AsSpan(k * 16, 16));
                    if (v5)
                    {
                        int w = sensor.Bits == 14 ? 14 : 12;
                        for (int i = 0; i < perPacket && pixel + i < total; i++)
                        {
                            all[(int)(pixel + i)] = (ushort)((bits >> (i * w)) & (UInt128)((1 << w) - 1));
                        }
                    }
                    else
                    {
                        PanasonicV4Packet(bits, all, pixel, total);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(block);
            }
        });
    }

    /// <summary>One RawFormat 4 packet: 14 pixels from a 128-bit value read from its top bit down (RW2 spec, section 3).</summary>
    private static void PanasonicV4Packet(UInt128 bits, Span<ushort> output, long pixel, long total)
    {
        int left = 128;
        int Read(int n)
        {
            left -= n;
            return (int)((bits >> left) & (UInt128)((1 << n) - 1));
        }

        Span<int> pred = stackalloc int[2], nz = stackalloc int[2];
        int sh = 0;
        for (int p = 0; p < 14; p++)
        {
            int c = p & 1;
            if (p % 3 == 2)
            {
                sh = 4 >> (3 - Read(2));
            }

            if (nz[c] != 0)
            {
                int j = Read(8);
                if (j != 0)
                {
                    pred[c] -= 0x80 << sh;
                    if (pred[c] < 0 || sh == 4)
                    {
                        pred[c] &= (1 << sh) - 1;
                    }

                    pred[c] += j << sh;
                }
            }
            else
            {
                nz[c] = Read(8);
                if (nz[c] != 0 || p > 11)
                {
                    pred[c] = (nz[c] << 4) | Read(4);
                }
            }

            if (pixel + p < total)
            {
                output[(int)(pixel + p)] = (ushort)Math.Clamp(pred[c], 0, 65535);
            }
        }
    }

    /// <summary>Reports coded data that holds fewer bytes than the image's packets take.</summary>
    private static void ReportShort(long length, long needed, Action<int, string> damaged)
    {
        if (length < needed)
        {
            damaged(0, "The raw data runs past the end of the file; what is missing reads as black.");
        }
    }

    private static readonly int[] V6Bits12 = [12, 12, 2, 8, 8, 8, 2, 8, 8, 8, 2, 8, 8, 8, 2, 8, 8, 8];
    private static readonly int[] V6Bits14 = [14, 14, 2, 10, 10, 10, 2, 10, 10, 10, 2, 10, 10, 10];

    /// <summary>Panasonic RawFormat 6: per row, 16-byte packets of fields taken from the top bit down (RW2 spec, section 5).</summary>
    private static void PanasonicV6(ReadOnlySpan<byte> data, RawPixels pixels, int bits, ParallelOptions parallel, Action<int, string> damaged)
    {
        bool b14 = bits == 14;
        int per = b14 ? 11 : 14;
        int[] sizes = b14 ? V6Bits14 : V6Bits12;
        int width = pixels.Width, packets = width / per;
        ReportShort(data.Length, (long)pixels.Height * packets * 16, damaged);
        byte[] file = data.ToArray();
        int b0 = b14 ? 0x200 : 0x80, bcmp = b14 ? 0x2000 : 0x800, smax = b14 ? 0xFFFF : 0x3FFF, mask = b14 ? 0x3FFF : 0xFFF;
        RawParallel.For(0, pixels.Height, parallel, y =>
        {
            Span<ushort> row = pixels.U16Row(y);
            Span<int> first = stackalloc int[2], last = stackalloc int[2];
            for (int k = 0; k < packets; k++)
            {
                int at = ((y * packets) + k) * 16;
                if (at + 16 > file.Length)
                {
                    return;
                }

                UInt128 v = BinaryPrimitives.ReadUInt128LittleEndian(file.AsSpan(at, 16));
                int left = 128, field = 0;
                int Next()
                {
                    int n = sizes[field++];
                    left -= n;
                    return (int)((v >> left) & (UInt128)((1 << n) - 1));
                }

                first.Clear();
                last.Clear();
                int mul = 0, baseValue = 0;
                for (int pix = 0; pix < per; pix++)
                {
                    int c = pix & 1;
                    if (pix % 3 == 2)
                    {
                        int b = Next();
                        if (b == 3)
                        {
                            b = 4;
                        }

                        baseValue = b0 << b;
                        mul = 1 << b;
                    }

                    int e = Next();
                    if (first[c] != 0)
                    {
                        e *= mul;
                        if (baseValue < bcmp && last[c] > baseValue)
                        {
                            e += last[c] - baseValue;
                        }

                        last[c] = e;
                    }
                    else
                    {
                        first[c] = e;
                        if (e != 0)
                        {
                            last[c] = e;
                        }
                        else
                        {
                            e = last[c];
                        }
                    }

                    int outValue = e < 15 ? 0 : e - 15 <= smax ? e - 15 : mask;
                    row[(k * per) + pix] = (ushort)outValue;
                }
            }
        });
    }

    /// <summary>Panasonic RawFormat 7: per row, 16-byte packets read from bit 0 up, 9 (14-bit) or 10 (12-bit) pixels (RW2 spec, section 6).</summary>
    private static void PanasonicV7(ReadOnlySpan<byte> data, RawPixels pixels, int bits, ParallelOptions parallel, Action<int, string> damaged)
    {
        int w = bits == 12 ? 12 : 14, per = bits == 12 ? 10 : 9;
        int width = pixels.Width, packets = (width + per - 1) / per;
        ReportShort(data.Length, (long)pixels.Height * packets * 16, damaged);
        byte[] file = data.ToArray();
        RawParallel.For(0, pixels.Height, parallel, y =>
        {
            Span<ushort> row = pixels.U16Row(y);
            for (int k = 0; k < packets; k++)
            {
                int at = ((y * packets) + k) * 16;
                if (at + 16 > file.Length)
                {
                    return;
                }

                UInt128 v = BinaryPrimitives.ReadUInt128LittleEndian(file.AsSpan(at, 16));
                for (int i = 0; i < per && (k * per) + i < width; i++)
                {
                    row[(k * per) + i] = (ushort)((v >> (i * w)) & (UInt128)((1 << w) - 1));
                }
            }
        });
    }

    /// <summary>Panasonic RawFormat 8: Huffman strips, 2 × 2 quads in row pairs (RW2 spec, section 7).</summary>
    private static void PanasonicV8(RawTiff tiff, RawPixels pixels, PanasonicTags tags, ParallelOptions parallel, Action<int, string> damaged)
    {
        RawIfd ifd = tags.Ifd;
        // The vectors are byte blobs: a little-endian u16 count, then that many u16 or u32 values.
        long[]? Vector(int tag, int size)
        {
            ReadOnlySpan<byte> raw = ifd.Bytes(tag);
            if (raw.Length < 2)
            {
                return null;
            }

            int count = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(raw), (raw.Length - 2) / size);
            long[] values = new long[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = size == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(raw[(2 + (4 * i))..]) : BinaryPrimitives.ReadUInt16LittleEndian(raw[(2 + (2 * i))..]);
            }

            return values;
        }

        ReadOnlySpan<byte> table = ifd.Bytes(0x0040);
        if (table.Length < 2)
        {
            throw new InvalidDataException("The RW2 has no Huffman table.");
        }

        int n = BinaryPrimitives.ReadUInt16LittleEndian(table);
        if (n is < 1 or > 17 || table.Length < 2 + (4 * n))
        {
            throw new InvalidDataException("The RW2 Huffman table is not valid.");
        }

        if (Vector(0x0041, 2) is long[] shifts && shifts.Any(s => s != 0))
        {
            throw new NotSupportedException("Egami reads RW2 RawFormat 8 only without per-symbol shifts.");
        }

        // First match in index order, from a 16-bit peek (the codes need not be a prefix code).
        ushort[] lookup = new ushort[1 << 16];
        for (int peek = 0; peek < lookup.Length; peek++)
        {
            for (int i = 0; i < n; i++)
            {
                int length = BinaryPrimitives.ReadUInt16LittleEndian(table[(2 + (4 * i))..]);
                int code = BinaryPrimitives.ReadUInt16LittleEndian(table[(4 + (4 * i))..]) & ((1 << length) - 1);
                if (length is >= 1 and <= 16 && peek >> (16 - length) == code)
                {
                    lookup[peek] = (ushort)((length << 8) | i | 0x8000);
                    break;
                }
            }
        }

        long[] offsets = Vector(0x0044, 4) ?? [], positions = Vector(0x0045, 4) ?? [], sizes = Vector(0x0046, 4) ?? [];
        long[] widths = Vector(0x0047, 2) ?? [], heights = Vector(0x0048, 2) ?? [];
        int strips = (int)Math.Min(new[] { offsets.Length, positions.Length, sizes.Length, widths.Length, heights.Length }.Min(), Math.Max(1, ifd.Int(0x0042, 1) * ifd.Int(0x0043, 1)));
        int[] seed = [(int)ifd.Int(0x003C), (int)ifd.Int(0x003D), (int)ifd.Int(0x003E), (int)ifd.Int(0x003F)];

        // The strips lie in the image, with a little padding at most, and share it between them: what is decoded is bounded by
        // the image's size, whatever the table lists.
        const int Padding = 64;
        List<(int Strip, string Message)> reports = [];
        bool[] skipped = new bool[strips];
        long area = 0, mostArea = 2L * (pixels.Width + Padding) * (pixels.Height + Padding);
        for (int s = 0; s < strips; s++)
        {
            long x = positions[s] & 0xFFFF, y = positions[s] >> 16;
            area += widths[s] * heights[s];
            if (x >= pixels.Width || y >= pixels.Height || x + widths[s] > pixels.Width + Padding || y + heights[s] > pixels.Height + Padding || area > mostArea)
            {
                skipped[s] = true;
                reports.Add((s, $"RW2 strip {s} does not fit the image; it reads as black."));
            }
        }

        RawParallel.For(0, strips, parallel, s =>
        {
            if (skipped[s])
            {
                return;
            }

            long at = offsets[s];
            long wanted = (sizes[s] + 7) / 8;
            long there = at > 0 ? Math.Max(0, tiff.Length - at) : 0;
            if (at <= 0 || there < wanted)
            {
                lock (reports)
                {
                    reports.Add((s, $"RW2 strip {s} runs past the end of the file; what is missing reads as black."));
                }
            }

            // A pixel takes at most 32 bits, a code of 16 and a difference of 16, so no more than this is read of a strip.
            int bytes = (int)Math.Min(Math.Min(wanted, there), (widths[s] * heights[s] * 4) + 16);
            if (bytes <= 0)
            {
                return;
            }

            byte[] reversed = ArrayPool<byte>.Shared.Rent(bytes);
            try
            {
                for (int i = 0; i < bytes; i++)
                {
                    reversed[i] = ReverseBits(tiff.Data[at + i]);
                }

                MsbBits reader = new(reversed.AsSpan(0, bytes));
                int x0 = (int)(positions[s] & 0xFFFF), y0 = (int)(positions[s] >> 16), sw = (int)widths[s], shh = (int)heights[s];

                // Quad positions: top-left (red), bottom-left, top-right, bottom-right (blue); greens as LibRaw maps them.
                Span<int> pred = [seed[0], seed[2], seed[1], seed[3]];
                Span<int> rowStart = stackalloc int[4];
                for (int pair = 0; pair + 1 < shh; pair += 2)
                {
                    for (int qx = 0; qx + 1 < sw; qx += 2)
                    {
                        if (reader.Overrun)
                        {
                            lock (reports)
                            {
                                reports.Add((s, $"RW2 strip {s} ends early; what is missing reads as black."));
                            }

                            return;
                        }

                        for (int q = 0; q < 4; q++)
                        {
                            int e = lookup[reader.Peek(16)];
                            if (e == 0)
                            {
                                throw new InvalidDataException("The RW2 Huffman data has a code the table does not have.");
                            }

                            reader.Skip((e >> 8) & 0x1F);
                            int k = e & 0xFF;
                            int d = Extend(reader.Read(k), k);
                            pred[q] = Math.Clamp(pred[q] + d, 0, 65535);
                            int y = y0 + pair + (q & 1), x = x0 + qx + (q >> 1);
                            if (y < pixels.Height && x < pixels.Width)
                            {
                                pixels.U16Row(y)[x] = (ushort)pred[q];
                            }

                            if (qx == 0)
                            {
                                rowStart[q] = pred[q];
                            }
                        }
                    }

                    rowStart.CopyTo(pred);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(reversed);
            }
        });
        foreach ((int strip, string message) in reports.OrderBy(r => r.Strip))
        {
            damaged(strip, message);
        }
    }

    private static void NikonPacked(RawSensor sensor, RawTiff tiff, RawPixels pixels, NikonPacking packing, ParallelOptions parallel)
    {
        // One strip is read on through, whatever RowsPerStrip says; several hold their own rows each.
        int strips = Math.Min(sensor.Offsets.Length, sensor.Counts.Length), stride = packing.Stride;
        int perStrip = strips > 1 ? sensor.UnitHeight : pixels.Height;
        byte[] file = tiff.Data;
        RawParallel.For(0, pixels.Height, parallel, y =>
        {
            int strip = y / perStrip;
            if (strip >= strips)
            {
                return;
            }

            long at = tiff.Origin + sensor.Offsets[strip];
            long start = at + ((long)(y % perStrip) * stride), end = Math.Min(at + sensor.Counts[strip], tiff.Length);
            if (at <= 0 || start >= end)
            {
                return;
            }

            ReadOnlySpan<byte> row = file.AsSpan((int)start, (int)Math.Min(stride, end - start));
            if (packing.Tens)
            {
                UnpackTens(row, pixels.U16Row(y));
            }
            else
            {
                UnpackLsb(row, packing.Bits, pixels.U16Row(y));
            }
        });
    }

    /// <summary>Unpacks groups of ten 12-bit samples stored MSB-first in 15 bytes, each followed by one byte of padding.</summary>
    private static void UnpackTens(ReadOnlySpan<byte> row, Span<ushort> output)
    {
        for (int x = 0, p = 0; x + 1 < output.Length && p + 3 <= row.Length; x += 2, p += 3)
        {
            output[x] = (ushort)((row[p] << 4) | (row[p + 1] >> 4));
            output[x + 1] = (ushort)(((row[p + 1] & 0xF) << 8) | row[p + 2]);
            if (p % 16 == 12)
            {
                p++;
            }
        }
    }

    /// <summary>
    /// Unpacks 12- or 14-bit samples stored LSB-first (the first sample in the low bits of the first byte) into
    /// <paramref name="output"/>; samples the row has no bytes for stay as they are.
    /// </summary>
    internal static void UnpackLsb(ReadOnlySpan<byte> row, int bits, Span<ushort> output)
    {
        int x = 0, p = 0;
        if (bits == 12)
        {
            for (; x + 1 < output.Length && p + 3 <= row.Length; x += 2, p += 3)
            {
                output[x] = (ushort)(row[p] | ((row[p + 1] & 0xF) << 8));
                output[x + 1] = (ushort)((row[p + 1] >> 4) | (row[p + 2] << 4));
            }
        }
        else if (bits == 14)
        {
            for (; x + 3 < output.Length && p + 7 <= row.Length; x += 4, p += 7)
            {
                ulong v = row[p] | ((ulong)row[p + 1] << 8) | ((ulong)row[p + 2] << 16) | ((ulong)row[p + 3] << 24)
                    | ((ulong)row[p + 4] << 32) | ((ulong)row[p + 5] << 40) | ((ulong)row[p + 6] << 48);
                output[x] = (ushort)(v & 0x3FFF);
                output[x + 1] = (ushort)((v >> 14) & 0x3FFF);
                output[x + 2] = (ushort)((v >> 28) & 0x3FFF);
                output[x + 3] = (ushort)(v >> 42);
            }
        }

        // The last samples of a row that does not end on a whole group.
        uint mask = (1u << bits) - 1;
        for (long bit = (long)x * bits; x < output.Length; x++, bit += bits)
        {
            int at = (int)(bit >> 3);
            if (at >= row.Length)
            {
                break;
            }

            uint v = row[at] | (at + 1 < row.Length ? (uint)row[at + 1] << 8 : 0) | (at + 2 < row.Length ? (uint)row[at + 2] << 16 : 0);
            output[x] = (ushort)((v >> (int)(bit & 7)) & mask);
        }
    }

    /// <summary>
    /// Nikon small raw (sNEF): rows of three bytes per pixel, each pair of pixels as four 12-bit samples packed LSB-first: the two
    /// lumas, then the pair's blue and red differences (4:2:2, both pixels of the pair take the pair's). Adobe DNG Converter's
    /// LinearRaw DNG of D810 and D4S files is, to within 2 levels over the whole image, 32 × luma plus a fixed linear map of the
    /// differences centred on 2048, with the white balance left in the data (measured). The values are tone-mapped: the frame
    /// carries the table that linearizes them (<see cref="NikonSmallCurve"/>).
    /// </summary>
    private static void NikonSmall(byte[] file, int offset, int count, RawPixels pixels, ParallelOptions parallel)
    {
        int width = pixels.Width, rowBytes = checked(width * 3);
        RawParallel.For(0, pixels.Height, parallel, y =>
        {
            long start = (long)y * rowBytes;
            if (start >= count)
            {
                return;
            }

            ReadOnlySpan<byte> src = file.AsSpan(offset + (int)start, (int)Math.Min(rowBytes, count - start));
            Span<ushort> row = pixels.U16Row(y);
            for (int x = 0, p = 0; x + 1 < width && p + 6 <= src.Length; x += 2, p += 6)
            {
                int y0 = src[p] | ((src[p + 1] & 0xF) << 8), y1 = (src[p + 1] >> 4) | (src[p + 2] << 4);
                int cb = (src[p + 3] | ((src[p + 4] & 0xF) << 8)) - 2048, cr = ((src[p + 4] >> 4) | (src[p + 5] << 4)) - 2048;
                int dr = ((1625 * cb) + (183412 * cr) + 2048) >> 12, dg = ((-43708 * cb) - (93990 * cr) + 2048) >> 12, db = ((232347 * cb) - (826 * cr) + 2048) >> 12;
                int at = x * 3;
                row[at] = (ushort)Math.Clamp((32 * y0) + dr, 0, ushort.MaxValue);
                row[at + 1] = (ushort)Math.Clamp((32 * y0) + dg, 0, ushort.MaxValue);
                row[at + 2] = (ushort)Math.Clamp((32 * y0) + db, 0, ushort.MaxValue);
                row[at + 3] = (ushort)Math.Clamp((32 * y1) + dr, 0, ushort.MaxValue);
                row[at + 4] = (ushort)Math.Clamp((32 * y1) + dg, 0, ushort.MaxValue);
                row[at + 5] = (ushort)Math.Clamp((32 * y1) + db, 0, ushort.MaxValue);
            }
        });
    }

    private static byte ReverseBits(byte b) => (byte)((((b * 0x0802u) & 0x22110u) | ((b * 0x8020u) & 0x88440u)) * 0x10101u >> 16);

    /// <summary>Canon CR2: one lossless JPEG frame whose values fill vertical slices of the image in turn (CR2 spec, sections 3 and 4).</summary>
    /// <summary>
    /// Canon sRAW and mRAW (CR2 spec, sections 3, 5 and 6): the frame's groups scatter into the slices as Y, Cb and Cr per
    /// pixel; missing chroma is interpolated, vertically for 4:2:0 and then horizontally; then YCbCr goes to RGB by the body's
    /// formula set. The spec's sRAW multipliers are left to the white balance (see the parser).
    /// </summary>
    private static void CanonSraw(byte[] file, int offset, int count, RawPixels pixels, CanonSraw p, ParallelOptions parallel, Action<int, string> damaged)
    {
        const int Bias = 16384;
        LosslessJpeg jpeg = LosslessJpeg.Open(file, offset, count);
        int width = pixels.Width, height = pixels.Height, stride = width * 3;
        int luma = p.H * p.V, perGroup = luma + 2;
        if (jpeg.H0 != p.H || jpeg.V0 != p.V || jpeg.SampleCount < (long)width * height / luma * perGroup)
        {
            throw new InvalidDataException("The CR2 sRAW frame is smaller than the image.");
        }

        ushort[] flat = ArrayPool<ushort>.Shared.Rent((int)jpeg.SampleCount);
        try
        {
            Span<ushort> values = flat.AsSpan(0, (int)jpeg.SampleCount);
            // What the stream does not reach stays 0 luma and neutral chroma, which reads as black.
            values.Clear();
            for (int at = luma; at + 1 < values.Length; at += perGroup)
            {
                values[at] = values[at + 1] = Bias;
            }

            if (!jpeg.DecodeSraw(values))
            {
                damaged(0, "The CR2 sRAW lossless JPEG ends early; what is missing reads as black.");
            }

            // Slice widths count decoded values of one row of groups; a group spans H pixels across and V rows down.
            Span<ushort> out16 = pixels.U16;
            long[] s = p.Slices;
            bool sliced = s.Length == 3 && s[1] > 0;
            int sliceCount = sliced ? (int)s[0] : 0;
            int sliceGroups = sliced ? (int)(s[1] / perGroup) : width / p.H;
            int lastGroups = sliced ? (int)(s[2] / perGroup) : 0;
            if (sliced && ((sliceCount * sliceGroups) + lastGroups) * p.H != width)
            {
                throw new InvalidDataException("The CR2 sRAW slices do not add up to the image width.");
            }

            int j = 0;
            int groupRows = height / p.V;
            for (int i = 0; i <= sliceCount; i++)
            {
                int gw = i < sliceCount || !sliced ? sliceGroups : lastGroups;
                int x0 = i * sliceGroups * p.H;
                for (int gy = 0; gy < groupRows; gy++)
                {
                    for (int gx = 0; gx < gw; gx++, j += perGroup)
                    {
                        int x = x0 + (gx * p.H), y = gy * p.V;
                        for (int k = 0; k < luma; k++)
                        {
                            out16[((y + (k / p.H)) * stride) + ((x + (k % p.H)) * 3)] = values[j + k];
                        }

                        int at = (y * stride) + (x * 3);
                        out16[at + 1] = values[j + luma];
                        out16[at + 2] = values[j + luma + 1];
                    }
                }
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(flat);
        }

        // Chroma is centred by 16384; 4:2:0 fills the odd rows from above and below, then every row fills its odd columns.
        if (p.V == 2)
        {
            RawParallel.For(0, height / 2, parallel, half =>
            {
                Span<ushort> all = pixels.U16;
                int y = (2 * half) + 1;
                for (int x = 0; x < width; x += 2)
                {
                    for (int c = 1; c <= 2; c++)
                    {
                        int above = all[((y - 1) * stride) + (x * 3) + c] - Bias;
                        int below = y + 1 < height ? all[((y + 1) * stride) + (x * 3) + c] - Bias : above;
                        all[(y * stride) + (x * 3) + c] = (ushort)(((above + below + 1) >> 1) + Bias);
                    }
                }
            });
        }

        RawParallel.For(0, height, parallel, y =>
        {
            Span<ushort> row = pixels.U16Row(y);
            for (int x = 1; x < width; x += 2)
            {
                for (int c = 1; c <= 2; c++)
                {
                    int left = row[((x - 1) * 3) + c] - Bias;
                    int right = x + 1 < width ? row[((x + 1) * 3) + c] - Bias : left;
                    row[(x * 3) + c] = (ushort)(((left + right + 1) >> 1) + Bias);
                }
            }

            for (int x = 0; x < width; x++)
            {
                int at = x * 3;
                int lum = row[at], cb = row[at + 1] - Bias, cr = row[at + 2] - Bias;
                int r, g, b;
                if (p.SetA)
                {
                    int cb4 = (cb * 4) + p.Hue, cr4 = (cr * 4) + p.Hue;
                    r = lum + (((50 * cb4) + (22929 * cr4)) >> 14);
                    g = lum + (((-5640 * cb4) - (11751 * cr4)) >> 14);
                    b = lum + (((29040 * cb4) - (101 * cr4)) >> 14);
                }
                else
                {
                    if (p.Older)
                    {
                        lum -= 512;
                    }

                    r = lum + cr;
                    b = lum + cb;
                    g = lum + (((-778 * cb) - (2048 * cr)) >> 12);
                }

                row[at] = (ushort)Math.Clamp(r, 0, ushort.MaxValue);
                row[at + 1] = (ushort)Math.Clamp(g, 0, ushort.MaxValue);
                row[at + 2] = (ushort)Math.Clamp(b, 0, ushort.MaxValue);
            }
        });
    }

    private static void Canon(byte[] file, int offset, int count, RawPixels pixels, CanonSlices slices, Action<int, string> damaged)
    {
        LosslessJpeg jpeg = LosslessJpeg.Open(file, offset, count);
        if (jpeg.H0 != 1 || jpeg.V0 != 1)
        {
            throw new NotSupportedException("Egami does not read Canon sRAW or mRAW files yet.");
        }

        int width = pixels.Width, height = pixels.Height;
        if (jpeg.SampleCount < (long)width * height)
        {
            throw new InvalidDataException("The CR2 lossless JPEG frame is smaller than the image.");
        }

        ushort[] flat = ArrayPool<ushort>.Shared.Rent((int)jpeg.SampleCount);
        try
        {
            Span<ushort> values = flat.AsSpan(0, (int)jpeg.SampleCount);
            values.Clear();
            if (!jpeg.Decode(values))
            {
                damaged(0, "The CR2 lossless JPEG ends early; what is missing reads as black.");
            }

            long[] s = slices.Values;
            int sliceCount = s.Length == 3 ? (int)s[0] : 0, sliceWidth = s.Length == 3 ? (int)s[1] : 0, lastWidth = s.Length == 3 ? (int)s[2] : 0;
            if (sliceWidth <= 0)
            {
                for (int y = 0; y < height; y++)
                {
                    values.Slice(y * width, width).CopyTo(pixels.U16Row(y));
                }

                return;
            }

            if ((sliceCount * sliceWidth) + lastWidth != width)
            {
                throw new InvalidDataException("The CR2 slices do not add up to the image width.");
            }

            int j = 0;
            for (int i = 0; i <= sliceCount; i++)
            {
                int w = i < sliceCount ? sliceWidth : lastWidth;
                int x0 = i * sliceWidth;
                for (int y = 0; y < height; y++)
                {
                    values.Slice(j, w).CopyTo(pixels.U16Row(y).Slice(x0, w));
                    j += w;
                }
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(flat);
        }
    }
}
