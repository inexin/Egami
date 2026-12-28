using System.Buffers.Binary;
using System.Security.Cryptography;

using Egami.Formats;

namespace Egami.Compression.Lzma;

/// <summary>
/// A decoder of the xz format (The .xz File Format 1.2.1, public domain) for TIFF's LZMA compression: streams and stream
/// padding, blocks with the delta and LZMA2 filters, the index, and the None, CRC32, CRC64 and SHA-256 checks, each verified.
/// Other filters (the branch converters, ARM64, RISC-V) are refused.
/// </summary>
/// <remarks>
/// The whole output goes into one span the caller sizes, which is the dictionary too: nothing as large as a dictionary is ever
/// allocated, whatever size a block's LZMA2 filter asks for, and a block that would write past the span is corrupt. Each
/// thread keeps one LZMA2 decoder for its probabilities, so a warm call allocates nothing.
/// </remarks>
internal static class XzDecoder
{
    private const int HeaderSize = 12;

    private static ReadOnlySpan<byte> HeaderMagic => [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0];

    [ThreadStatic]
    private static Lzma2Decoder? cached;

    /// <summary>
    /// Decodes the xz streams of <paramref name="input"/> one after another into <paramref name="output"/>; returns the bytes
    /// written. Throws a <see cref="CorruptDataException"/> when the data breaks the format or needs more room than the output
    /// has, and an <see cref="UnsupportedFormatException"/> for a filter other than delta and LZMA2.
    /// </summary>
    public static int Decode(ReadOnlySpan<byte> input, Span<byte> output) => Run(input, output, partial: false, out _);

    /// <summary>
    /// Decodes as <see cref="Decode"/> does, but on corrupt data returns the bytes decoded before it instead of throwing, and
    /// stops with the output full when the data holds more than it, for readers that keep what a damaged or padded strip holds.
    /// </summary>
    public static int DecodePartial(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int done = 0;
        try
        {
            return Run(input, output, partial: true, out done);
        }
        catch (CorruptDataException)
        {
            return done;
        }
    }

    /// <summary>
    /// Decodes the first bytes of the first xz block into <paramref name="output"/>, for recognizing what an xz file holds:
    /// <paramref name="input"/> may be cut short. What cannot be decoded is left as it was.
    /// </summary>
    public static void Peek(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (input.Length <= HeaderSize || !input[..6].SequenceEqual(HeaderMagic) || input[HeaderSize] == 0)
        {
            return;
        }

        int data = HeaderSize + ((input[HeaderSize] + 1) * 4);
        if (data < input.Length)
        {
            new Lzma2Decoder().Peek(input[data..], output);
        }
    }

    /// <summary>Returns the bytes <see cref="Decode"/> writes for <paramref name="input"/>, as the streams' indexes say.</summary>
    /// <exception cref="CorruptDataException">An index or footer breaks the format.</exception>
    public static long DecodedLength(ReadOnlySpan<byte> input)
    {
        long total = 0;
        int end = input.Length;
        while (end > 0)
        {
            // Streams may be padded with groups of four zero bytes.
            while (end >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(input[(end - 4)..]) == 0)
            {
                end -= 4;
            }

            if (end < 2 * HeaderSize || input[end - 2] != (byte)'Y' || input[end - 1] != (byte)'Z')
            {
                throw Corrupt("The stream footer is missing.");
            }

            long indexSize = ((long)BinaryPrimitives.ReadUInt32LittleEndian(input[(end - 8)..]) + 1) * 4;
            if (indexSize > end - (2 * HeaderSize))
            {
                throw Corrupt("The stream footer gives an index larger than the stream.");
            }

            int at = end - HeaderSize - (int)indexSize;
            if (input[at] != 0)
            {
                throw Corrupt("The index does not start where the footer says.");
            }

            at++;
            ulong count = ReadNumber(input, ref at);
            long blocks = 0;
            for (ulong i = 0; i < count; i++)
            {
                long unpadded = (long)ReadNumber(input, ref at);
                long uncompressed = (long)ReadNumber(input, ref at);
                if (unpadded <= 0 || unpadded > end || uncompressed < 0 || uncompressed > long.MaxValue - total)
                {
                    throw Corrupt("The index has a size out of range.");
                }

                blocks += (unpadded + 3) & ~3L;
                total += uncompressed;
                if (blocks > end)
                {
                    throw Corrupt("The index lists more than the stream holds.");
                }
            }

            long start = end - HeaderSize - indexSize - blocks - HeaderSize;
            if (start < 0)
            {
                throw Corrupt("The index lists more than the stream holds.");
            }

            end = (int)start;
        }

        return total;
    }

    /// <summary>Gets the exception for corrupt data.</summary>
    internal static CorruptDataException Corrupt(string problem) => new("xz", -1, problem);

    private static int Run(ReadOnlySpan<byte> input, Span<byte> output, bool partial, out int done)
    {
        Lzma2Decoder decoder = cached ?? new Lzma2Decoder();
        cached = null;
        try
        {
            int at = 0;
            done = 0;
            bool any = false;
            while (at < input.Length)
            {
                // Stream padding: zeros in groups of four between and after streams.
                if (any && input[at] == 0)
                {
                    int zeros = 0;
                    while (at < input.Length && input[at] == 0)
                    {
                        at++;
                        zeros++;
                    }

                    if (zeros % 4 != 0)
                    {
                        throw Corrupt("Stream padding is not a multiple of four bytes.");
                    }

                    continue;
                }

                at = Stream(input, at, output, ref done, decoder, partial);
                any = true;
                if (at < 0)
                {
                    break;
                }
            }

            if (!any)
            {
                throw Corrupt("The data holds no xz stream.");
            }

            return done;
        }
        finally
        {
            cached = decoder;
        }
    }

    // Returns where the stream ends, or -1 when a partial decode has filled the output.
    private static int Stream(ReadOnlySpan<byte> input, int at, Span<byte> output, ref int done, Lzma2Decoder decoder, bool partial)
    {
        if (input.Length - at < HeaderSize || !input.Slice(at, 6).SequenceEqual(HeaderMagic))
        {
            throw Corrupt("No xz stream starts here.");
        }

        ReadOnlySpan<byte> flags = input.Slice(at + 6, 2);
        if (Crc32.Compute(flags) != BinaryPrimitives.ReadUInt32LittleEndian(input[(at + 8)..]))
        {
            throw Corrupt("The stream header's CRC32 does not match.");
        }

        if (flags[0] != 0 || (flags[1] & 0xF0) != 0)
        {
            throw new UnsupportedFormatException("xz: the stream flags use reserved bits.");
        }

        int check = flags[1];
        int checkSize = check == 0 ? 0 : 4 << ((check - 1) / 3);
        at += HeaderSize;

        // Blocks until the index indicator, each noted for the index to match.
        int recordCount = 0;
        long blocksUnpadded = 0;
        long blocksUncompressed = 0;
        ulong recordHash = 0;
        while (true)
        {
            if (at >= input.Length)
            {
                throw Corrupt("The stream ends before its index.");
            }

            if (input[at] == 0)
            {
                break;
            }

            int start = done;
            (int next, long unpadded) = Block(input, at, output, ref done, decoder, check, checkSize, partial);
            if (next < 0)
            {
                return -1;
            }

            at = next;
            long uncompressed = done - start;
            blocksUnpadded += unpadded;
            blocksUncompressed += uncompressed;
            recordHash = Mix(recordHash, unpadded, uncompressed);
            recordCount++;
        }

        // The index: its records must name the blocks just read.
        int indexStart = at;
        at++;
        ulong count = ReadNumber(input, ref at);
        if (count != (ulong)recordCount)
        {
            throw Corrupt("The index lists a different number of blocks than the stream holds.");
        }

        ulong indexHash = 0;
        long indexUnpadded = 0;
        long indexUncompressed = 0;
        for (ulong i = 0; i < count; i++)
        {
            long unpadded = (long)ReadNumber(input, ref at);
            long uncompressed = (long)ReadNumber(input, ref at);
            indexUnpadded += unpadded;
            indexUncompressed += uncompressed;
            indexHash = Mix(indexHash, unpadded, uncompressed);
        }

        if (indexHash != recordHash || indexUnpadded != blocksUnpadded || indexUncompressed != blocksUncompressed)
        {
            throw Corrupt("The index does not match the blocks.");
        }

        at = Pad(input, at, at - indexStart);
        if (input.Length - at < 4 || Crc32.Compute(input[indexStart..at]) != BinaryPrimitives.ReadUInt32LittleEndian(input[at..]))
        {
            throw Corrupt("The index's CRC32 does not match.");
        }

        int indexSize = at - indexStart + 4;
        at += 4;

        // The footer repeats the flags and gives the index's size.
        if (input.Length - at < HeaderSize || input[at + 10] != (byte)'Y' || input[at + 11] != (byte)'Z')
        {
            throw Corrupt("The stream footer is missing.");
        }

        if (Crc32.Compute(input.Slice(at + 4, 6)) != BinaryPrimitives.ReadUInt32LittleEndian(input[at..])
            || !input.Slice(at + 8, 2).SequenceEqual(flags)
            || ((long)BinaryPrimitives.ReadUInt32LittleEndian(input[(at + 4)..]) + 1) * 4 != indexSize)
        {
            throw Corrupt("The stream footer does not match the header or the index.");
        }

        return at + HeaderSize;
    }

    private static (int Next, long Unpadded) Block(ReadOnlySpan<byte> input, int at, Span<byte> output, ref int done,
        Lzma2Decoder decoder, int check, int checkSize, bool partial)
    {
        int headerSize = (input[at] + 1) * 4;
        if (input.Length - at < headerSize)
        {
            throw Corrupt("A block header is cut short.");
        }

        ReadOnlySpan<byte> header = input.Slice(at, headerSize);
        if (Crc32.Compute(header[..^4]) != BinaryPrimitives.ReadUInt32LittleEndian(header[^4..]))
        {
            throw Corrupt("A block header's CRC32 does not match.");
        }

        int flags = header[1];
        if ((flags & 0x3C) != 0)
        {
            throw new UnsupportedFormatException("xz: a block header uses reserved bits.");
        }

        int h = 2;
        long compressedSize = (flags & 0x40) != 0 ? (long)ReadNumber(header, ref h) : -1;
        long uncompressedSize = (flags & 0x80) != 0 ? (long)ReadNumber(header, ref h) : -1;
        int filters = (flags & 3) + 1;
        int delta = 0;
        bool lzma2 = false;
        for (int f = 0; f < filters; f++)
        {
            ulong id = ReadNumber(header, ref h);
            int size = (int)Math.Min(ReadNumber(header, ref h), int.MaxValue);
            if (header.Length - 4 - h < size)
            {
                throw Corrupt("A block header's filter list is cut short.");
            }

            ReadOnlySpan<byte> properties = header.Slice(h, size);
            h += size;
            bool last = f == filters - 1;
            if (id == 0x03 && !last && delta == 0 && size == 1)
            {
                delta = properties[0] + 1;
            }
            else if (id == 0x21 && last && size == 1)
            {
                if (properties[0] > 40)
                {
                    throw Corrupt("An LZMA2 filter's dictionary size is out of range.");
                }

                lzma2 = true;
            }
            else
            {
                throw new UnsupportedFormatException(id is 0x03 or 0x21
                    ? "xz: a block's filter chain is not delta then LZMA2."
                    : $"xz: filter 0x{id:X} is not read (only delta and LZMA2 are).");
            }
        }

        if (!lzma2)
        {
            throw new UnsupportedFormatException("xz: a block's filter chain does not end in LZMA2.");
        }

        if (header[h..^4].ContainsAnyExcept((byte)0))
        {
            throw Corrupt("A block header's padding is not zero.");
        }

        at += headerSize;
        int start = done;
        // The header may state any size: compared with the room left, never added to where the block starts.
        int limit = uncompressedSize >= 0 && uncompressedSize < output.Length - start ? start + (int)uncompressedSize : output.Length;
        if (uncompressedSize > output.Length - start && !partial)
        {
            throw Corrupt($"A block holds {uncompressedSize} bytes, more than the {output.Length - start} the output has room for.");
        }

        ReadOnlySpan<byte> data = compressedSize >= 0 && compressedSize <= input.Length - at ? input.Slice(at, (int)compressedSize)
            : compressedSize < 0 || partial ? input[at..]
            : throw Corrupt("A block runs past the end of the data.");
        int used;
        int end;
        try
        {
            used = decoder.Decode(data, output[..limit], start, out end, partial);
        }
        catch (CorruptDataException) when (partial)
        {
            done = decoder.Reached;
            UndoDelta(output[start..done], delta);
            throw;
        }

        // A partial decode that filled the output keeps what it has: the rest of the block and its check are not wanted.
        if (used < 0 && limit == output.Length)
        {
            UndoDelta(output[start..end], delta);
            done = end;
            return (-1, 0);
        }

        if (used < 0 || (compressedSize >= 0 && used != compressedSize) || (uncompressedSize >= 0 && end - start != uncompressedSize))
        {
            throw Corrupt("A block's sizes do not match its header.");
        }

        UndoDelta(output[start..end], delta);
        done = end;
        long unpadded = headerSize + used + checkSize;
        at = Pad(input, at + used, used);
        if (input.Length - at < checkSize)
        {
            throw Corrupt("A block's check is cut short.");
        }

        Verify(check, output[start..end], input.Slice(at, checkSize));
        return (at + checkSize, unpadded);
    }

    // The delta filter came first when encoding, so it is undone last: each byte adds the one a distance before.
    private static void UndoDelta(Span<byte> block, int delta)
    {
        if (delta > 0)
        {
            for (int i = delta; i < block.Length; i++)
            {
                block[i] += block[i - delta];
            }
        }
    }

    private static void Verify(int check, ReadOnlySpan<byte> data, ReadOnlySpan<byte> expected)
    {
        bool good = check switch
        {
            0 => true,
            1 => Crc32.Compute(data) == BinaryPrimitives.ReadUInt32LittleEndian(expected),
            4 => Crc64.Compute(data) == BinaryPrimitives.ReadUInt64LittleEndian(expected),
            10 => SHA256.HashData(data).AsSpan().SequenceEqual(expected),

            // A check type xz reserves: its size is known, so the data reads, unchecked.
            _ => true,
        };
        if (!good)
        {
            throw Corrupt("A block's check does not match.");
        }
    }

    /// <summary>Skips the zero padding after <paramref name="length"/> bytes to the next multiple of four.</summary>
    private static int Pad(ReadOnlySpan<byte> input, int at, long length)
    {
        int padding = (int)((4 - (length & 3)) & 3);
        if (input.Length - at < padding || input.Slice(at, padding).ContainsAnyExcept((byte)0))
        {
            throw Corrupt("Padding is missing or not zero.");
        }

        return at + padding;
    }

    /// <summary>Reads a variable-length integer: seven bits a byte, least significant first, at most nine bytes.</summary>
    private static ulong ReadNumber(ReadOnlySpan<byte> data, ref int at)
    {
        ulong value = 0;
        for (int i = 0; i < 9; i++)
        {
            if (at >= data.Length)
            {
                throw Corrupt("A number is cut short.");
            }

            byte b = data[at++];
            value |= (ulong)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0)
            {
                if (b == 0 && i > 0)
                {
                    throw Corrupt("A number has a needless zero byte.");
                }

                return value;
            }
        }

        throw Corrupt("A number is longer than nine bytes.");
    }

    private static ulong Mix(ulong hash, long unpadded, long uncompressed) =>
        ((hash ^ (ulong)unpadded) * 0x100000001B3) ^ ((ulong)uncompressed * 0x9E3779B97F4A7C15);
}
