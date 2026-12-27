// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_compress.c (libdeflate_alloc_compressor_ex, libdeflate_deflate_compress, libdeflate_deflate_compress_bound),
// lib/zlib_compress.c and lib/gzip_compress.c. MIT license, Copyright 2016 Eric Biggers; see THIRD-PARTY-NOTICES.md.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

using Egami.Formats;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

/// <summary>
/// Compresses data with Deflate (RFC 1951), raw or framed as zlib (RFC 1950) or gzip (RFC 1952), in managed code. The output
/// is byte for byte what libdeflate 1.27 writes at the same level.
/// </summary>
/// <remarks>
/// <para>
/// Levels run from 0 (stored blocks only) to 12. Level 1 is the fastest that compresses; levels 2-4 use a greedy parser,
/// 5-9 a lazy one and 10-12 a near-optimal parser that is several times slower again for a few percent smaller output. The
/// default, 6, is a good balance.
/// </para>
/// <para>
/// A compressor keeps its tables (about 0.2 MB at level 1, 0.7 to 0.9 MB at levels 2-9, 9 MB at 10-12) and can be reused
/// for any number of inputs, so a warm call allocates nothing. It is not thread-safe: give each thread its own.
/// </para>
/// <para>The whole input is compressed in one call; the destination must have room for the whole output.</para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/CompressionSamples.cs" region="deflate-compress"/>
/// </example>
public sealed unsafe partial class DeflateCompressor
{
    /// <summary>The lowest level: stored (uncompressed) blocks only.</summary>
    public const int MinLevel = 0;

    /// <summary>The highest level: the near-optimal parser at its most thorough.</summary>
    public const int MaxLevel = 12;

    /// <summary>The default level, as libdeflate's and zlib's.</summary>
    public const int DefaultLevel = 6;

    private const int ZlibMinOverhead = 6;
    private const int GzipMinOverhead = 18;

    private delegate*<DeflateCompressor, byte*, nint, OutputBitstream*, void> _impl;
    private readonly int _compressionLevel;
    private readonly DeflateStrategy _kind;

    // The bytes of the window before the chunk being compressed, which the matchfinder takes in first without parsing them,
    // and whether the chunk ends the stream (so its last block is final); see DeflateCompressor.History.cs. A whole-buffer
    // call has no history and is final.
    private nint _historyLength;
    private bool _finalChunk = true;

    // Whether the chunk being compressed must not depend on what was compressed before it.
    private bool _independent;
    private readonly long _maxPassthroughSize;
    private readonly uint _maxSearchDepth;
    private readonly uint _niceMatchLength;

    // Everything below points into _memory, one pinned array allocated by the constructor.
    private readonly byte[] _memory;

    // Frequency counters of the current block: litlen at 0, offset at NumLitlenSyms.
    private readonly uint* _freqs;

    // Block split statistics of the current block.
    private readonly uint* _newObservations;
    private readonly uint* _observations;
    private uint _numNewObservations;
    private uint _numObservations;

    // Dynamic Huffman codes of the current block: litlen at 0, offset at NumLitlenSyms, so the lengths are contiguous as
    // deflate_precompute_huffman_header needs.
    private readonly uint* _codewords;
    private readonly byte* _lens;

    // The static Huffman codes.
    private readonly uint* _staticCodewords;
    private readonly byte* _staticLens;

    // The precode of the current block.
    private readonly uint* _precodeFreqs;
    private readonly uint* _precodeCodewords;
    private readonly byte* _precodeLens;
    private readonly uint* _precodeItems;
    private uint _precodeNumLitlenSyms;
    private uint _precodeNumOffsetSyms;
    private uint _precodeNumExplicitLens;
    private uint _precodeNumItems;

    // The full length codewords of the current block.
    private readonly uint* _lengthCodewords;
    private readonly byte* _lengthLens;

    // Greedy, lazy and fastest parsing: the sequences of the current block, and the matchfinder (ht for level 1, hc above).
    private readonly DeflateSequence* _sequences;
    private readonly short* _matchfinder;

    /// <summary>Creates a compressor at a level from 0 to 12.</summary>
    /// <param name="level">The compression level: 0 stores, 1 is fastest, 12 is smallest. 6 is the default.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is below 0 or above 12.</exception>
    public DeflateCompressor(int level = DefaultLevel)
        : this(level, DeflateStrategy.Standard)
    {
    }

    private DeflateCompressor(int level, DeflateStrategy kind)
    {
        bool runLength = kind != DeflateStrategy.Standard;
        _kind = kind;
        ArgumentOutOfRangeException.ThrowIfLessThan(level, MinLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, MaxLevel);

        _compressionLevel = level;

        // The higher the level, the more it is worth trying to compress very small inputs.
        _maxPassthroughSize = 55 - (level * 4);

        // Lay out the memory the level needs, as libdeflate_alloc_compressor_ex sizes its struct.
        nint size = 0;
        nint freqs = Reserve(ref size, (NumLitlenSyms + NumOffsetSyms) * sizeof(uint));
        nint newObservations = Reserve(ref size, NumObservationTypes * sizeof(uint));
        nint observations = Reserve(ref size, NumObservationTypes * sizeof(uint));
        nint codewords = Reserve(ref size, (NumLitlenSyms + NumOffsetSyms) * sizeof(uint));
        nint lens = Reserve(ref size, NumLitlenSyms + NumOffsetSyms + sizeof(ulong));
        nint staticCodewords = Reserve(ref size, (NumLitlenSyms + NumOffsetSyms) * sizeof(uint));
        nint staticLens = Reserve(ref size, NumLitlenSyms + NumOffsetSyms);
        nint precodeFreqs = Reserve(ref size, NumPrecodeSyms * sizeof(uint));
        nint precodeCodewords = Reserve(ref size, NumPrecodeSyms * sizeof(uint));
        nint precodeLens = Reserve(ref size, NumPrecodeSyms);
        nint precodeItems = Reserve(ref size, (NumLitlenSyms + NumOffsetSyms) * sizeof(uint));
        nint lengthCodewords = Reserve(ref size, (MaxMatchLen + 1) * sizeof(uint));
        nint lengthLens = Reserve(ref size, MaxMatchLen + 1);
        nint sequences = -1, matchfinder = -1;
        NearOptimalLayout near = default;

        if (runLength)
        {
            sequences = Reserve(ref size, (FastSeqStoreLength + 1) * sizeof(DeflateSequence));
        }
        else if (level >= 10)
        {
            near = NearOptimalLayout.Reserve(ref size);
        }
        else if (level >= 2)
        {
            sequences = Reserve(ref size, (SeqStoreLength + 1) * sizeof(DeflateSequence));
            matchfinder = Reserve(ref size, DeflateHcMatchfinder.Size(level >= 5) * sizeof(short));
        }
        else if (level == 1)
        {
            sequences = Reserve(ref size, (FastSeqStoreLength + 1) * sizeof(DeflateSequence));
            matchfinder = Reserve(ref size, DeflateHtMatchfinder.Size * sizeof(short));
        }

        // Pinned, so the pointers below stay valid for the compressor's lifetime; 64 bytes of slack for the alignment.
        _memory = GC.AllocateArray<byte>((int)size + 64, pinned: true);
        byte* @base = (byte*)(((nint)Unsafe.AsPointer(ref _memory[0]) + 63) & ~(nint)63);
        _freqs = (uint*)(@base + freqs);
        _newObservations = (uint*)(@base + newObservations);
        _observations = (uint*)(@base + observations);
        _codewords = (uint*)(@base + codewords);
        _lens = @base + lens;
        _staticCodewords = (uint*)(@base + staticCodewords);
        _staticLens = @base + staticLens;
        _precodeFreqs = (uint*)(@base + precodeFreqs);
        _precodeCodewords = (uint*)(@base + precodeCodewords);
        _precodeLens = @base + precodeLens;
        _precodeItems = (uint*)(@base + precodeItems);
        _lengthCodewords = (uint*)(@base + lengthCodewords);
        _lengthLens = @base + lengthLens;
        _sequences = sequences >= 0 ? (DeflateSequence*)(@base + sequences) : null;
        _matchfinder = matchfinder >= 0 ? (short*)(@base + matchfinder) : null;

        if (kind == DeflateStrategy.RunLength)
        {
            _impl = &CompressRunLength;
            _niceMatchLength = MaxMatchLen;
        }
        else if (kind == DeflateStrategy.HuffmanOnly)
        {
            _impl = &CompressHuffmanOnly;
            _niceMatchLength = MaxMatchLen;
        }
        else
        {
            switch (level)
            {
                case 0:
                    _maxPassthroughSize = long.MaxValue;
                    _impl = null; // not used
                    break;
                case 1:
                    _impl = &CompressFastest;

                    // max_search_depth is unused; FastestRun has nice_match_length as a constant.
                    _niceMatchLength = 32;
                    break;
                case 2:
                    _impl = &CompressGreedy;
                    _maxSearchDepth = 6;
                    _niceMatchLength = 10;
                    break;
                case 3:
                    _impl = &CompressGreedy;
                    _maxSearchDepth = 12;
                    _niceMatchLength = 14;
                    break;
                case 4:
                    _impl = &CompressGreedy;
                    _maxSearchDepth = 16;
                    _niceMatchLength = 30;
                    break;
                case 5:
                    _impl = &CompressLazy;
                    _maxSearchDepth = 16;
                    _niceMatchLength = 30;
                    break;
                case 6:
                    _impl = &CompressLazy;
                    _maxSearchDepth = 35;
                    _niceMatchLength = 65;
                    break;
                case 7:
                    _impl = &CompressLazy;
                    _maxSearchDepth = 100;
                    _niceMatchLength = 130;
                    break;
                case 8:
                    _impl = &CompressLazy2;
                    _maxSearchDepth = 300;
                    _niceMatchLength = MaxMatchLen;
                    break;
                case 9:
                    _impl = &CompressLazy2;
                    _maxSearchDepth = 600;
                    _niceMatchLength = MaxMatchLen;
                    break;
                case 10:
                    _maxSearchDepth = 35;
                    _niceMatchLength = 75;
                    _maxOptimPasses = 2;
                    _minImprovementToContinue = 32;
                    _minBitsToUseNonfinalPath = 32;
                    _maxLenToOptimizeStaticBlock = 0;
                    break;
                case 11:
                    _maxSearchDepth = 100;
                    _niceMatchLength = 150;
                    _maxOptimPasses = 4;
                    _minImprovementToContinue = 16;
                    _minBitsToUseNonfinalPath = 16;
                    _maxLenToOptimizeStaticBlock = 1000;
                    break;
                default:
                    _maxSearchDepth = 300;
                    _niceMatchLength = MaxMatchLen;
                    _maxOptimPasses = 10;
                    _minImprovementToContinue = 1;
                    _minBitsToUseNonfinalPath = 1;
                    _maxLenToOptimizeStaticBlock = 10000;
                    break;
            }

            if (level >= 10)
            {
                near.Assign(this, @base);
                InitNearOptimalCompressor();
            }
        }

        InitStaticCodes();
    }

    /// <summary>The compression level this compressor was created with.</summary>
    public int Level => _compressionLevel;

    /// <summary>
    /// Creates a compressor that only finds runs of one repeated byte (matches at distance 1), after fdeflate's RLE mode: much
    /// faster than level 1 and, on PNG's filtered rows, close to it in size.
    /// </summary>
    internal static DeflateCompressor CreateRunLength()
    {
        return new DeflateCompressor(1, DeflateStrategy.RunLength);
    }

    /// <summary>
    /// Creates a compressor that finds no matches at all and writes only literals, in blocks of the fastest level's size: zlib's
    /// Huffman-only strategy, with libdeflate's block writer choosing each block's codes.
    /// </summary>
    internal static DeflateCompressor CreateHuffmanOnly()
    {
        return new DeflateCompressor(1, DeflateStrategy.HuffmanOnly);
    }

    /// <summary>
    /// Gets the most bytes <see cref="Compress"/> can write for <paramref name="length"/> bytes of input in
    /// <paramref name="format"/>, at any level.
    /// </summary>
    /// <param name="length">The number of bytes to compress.</param>
    /// <param name="format">The framing.</param>
    /// <returns>The room the output needs.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is negative, the result does not fit an <see cref="int"/>, or <paramref name="format"/> is
    /// not a <see cref="DeflateFormat"/>.
    /// </exception>
    public static int GetMaxCompressedLength(int length, DeflateFormat format = DeflateFormat.ZLib)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        long bound = DeflateCompressBound(length) + format switch
        {
            DeflateFormat.Raw => 0,
            DeflateFormat.ZLib => ZlibMinOverhead,
            DeflateFormat.Gzip => GzipMinOverhead,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bound, int.MaxValue, nameof(length));
        return (int)bound;
    }

    /// <summary>
    /// libdeflate_deflate_compress_bound: no worse than stored blocks, as a compressed block is only used when cheaper; at
    /// most one stored block of 5 bytes overhead per MIN_BLOCK_LENGTH bytes, and one for empty input.
    /// </summary>
    private static long DeflateCompressBound(long inNbytes)
    {
        long maxBlocks = Math.Max((inNbytes + MinBlockLength - 1) / MinBlockLength, 1);
        return (5 * maxBlocks) + inNbytes;
    }

    /// <summary>Compresses <paramref name="source"/> into <paramref name="destination"/>.</summary>
    /// <param name="source">The data to compress.</param>
    /// <param name="destination">
    /// Where the output goes; <see cref="GetMaxCompressedLength"/> gives the room that is always enough.
    /// </param>
    /// <param name="format">The framing: raw Deflate, zlib (the default, as PNG and TIFF use) or gzip.</param>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too small for the output.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not a <see cref="DeflateFormat"/>.</exception>
    public int Compress(ReadOnlySpan<byte> source, Span<byte> destination, DeflateFormat format = DeflateFormat.ZLib)
    {
        if (!TryCompress(source, destination, out int written, format))
        {
            throw new ArgumentException("The destination is too small for the compressed data.", nameof(destination));
        }

        return written;
    }

    /// <summary>Compresses <paramref name="source"/> into <paramref name="destination"/> if the output fits.</summary>
    /// <param name="source">The data to compress.</param>
    /// <param name="destination">Where the output goes.</param>
    /// <param name="bytesWritten">The number of bytes written, or 0 when the output does not fit.</param>
    /// <param name="format">The framing: raw Deflate, zlib (the default) or gzip.</param>
    /// <returns><see langword="true"/> when the output fit in <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not a <see cref="DeflateFormat"/>.</exception>
    public bool TryCompress(ReadOnlySpan<byte> source, Span<byte> destination, out int bytesWritten,
        DeflateFormat format = DeflateFormat.ZLib)
    {
        fixed (byte* @in = source)
        fixed (byte* @out = destination)
        {
            nint written = format switch
            {
                DeflateFormat.Raw => DeflateCompress(@in, source.Length, @out, destination.Length),
                DeflateFormat.ZLib => ZlibCompress(@in, source.Length, @out, destination.Length, source),
                DeflateFormat.Gzip => GzipCompress(@in, source.Length, @out, destination.Length, source),
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            };
            bytesWritten = (int)written;
            return written != 0;
        }
    }

    /// <summary>libdeflate_zlib_compress: a 2-byte header with the level hint, the Deflate data, then the Adler-32.</summary>
    private nint ZlibCompress(byte* @in, nint inNbytes, byte* @out, nint outNbytesAvail, ReadOnlySpan<byte> source)
    {
        byte* outNext = @out;
        ushort hdr;
        nint deflateSize;

        if (outNbytesAvail <= ZlibMinOverhead)
        {
            return 0;
        }

        // 2 byte header: CMF and FLG
        if (_compressionLevel < 2)
        {
            hdr = ZlibHeader(0); // ZLIB_FASTEST_COMPRESSION
        }
        else if (_compressionLevel < 6)
        {
            hdr = ZlibHeader(1); // ZLIB_FAST_COMPRESSION
        }
        else if (_compressionLevel < 8)
        {
            hdr = ZlibHeader(2); // ZLIB_DEFAULT_COMPRESSION
        }
        else
        {
            hdr = ZlibHeader(3); // ZLIB_SLOWEST_COMPRESSION
        }

        BinaryPrimitives.WriteUInt16BigEndian(new Span<byte>(outNext, 2), hdr);
        outNext += 2;

        // Compressed data
        deflateSize = DeflateCompress(@in, inNbytes, outNext, outNbytesAvail - ZlibMinOverhead);
        if (deflateSize == 0)
        {
            return 0;
        }

        outNext += deflateSize;

        // ADLER32
        BinaryPrimitives.WriteUInt32BigEndian(new Span<byte>(outNext, 4), Adler32.Update(1, source));
        outNext += 4;

        return (nint)(outNext - @out);
    }

    /// <summary>zlib_header: CM 8 (Deflate), CINFO 7 (32 KiB window), the level hint and FCHECK.</summary>
    private static ushort ZlibHeader(uint levelHint)
    {
        uint hdr = (8u << 8) | (7u << 12) | (levelHint << 6);

        return (ushort)(hdr | (31 - (hdr % 31)));
    }

    /// <summary>libdeflate_gzip_compress: a 10-byte header (no name, no time), the Deflate data, the CRC-32 and ISIZE.</summary>
    private nint GzipCompress(byte* @in, nint inNbytes, byte* @out, nint outNbytesAvail, ReadOnlySpan<byte> source)
    {
        byte* outNext = @out;
        byte xfl;
        nint deflateSize;

        if (outNbytesAvail <= GzipMinOverhead)
        {
            return 0;
        }

        *outNext++ = 0x1F; // ID1
        *outNext++ = 0x8B; // ID2
        *outNext++ = 8; // CM: Deflate
        *outNext++ = 0; // FLG

        // MTIME: unavailable
        BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(outNext, 4), 0);
        outNext += 4;

        // XFL
        xfl = 0;
        if (_compressionLevel < 2)
        {
            xfl |= 0x04; // GZIP_XFL_FASTEST_COMPRESSION
        }
        else if (_compressionLevel >= 8)
        {
            xfl |= 0x02; // GZIP_XFL_SLOWEST_COMPRESSION
        }

        *outNext++ = xfl;

        // OS: unknown
        *outNext++ = 255;

        // Compressed data
        deflateSize = DeflateCompress(@in, inNbytes, outNext, outNbytesAvail - GzipMinOverhead);
        if (deflateSize == 0)
        {
            return 0;
        }

        outNext += deflateSize;

        // CRC32
        BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(outNext, 4), Crc32.Compute(source));
        outNext += 4;

        // ISIZE
        BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(outNext, 4), (uint)inNbytes);
        outNext += 4;

        return (nint)(outNext - @out);
    }

    /// <summary>libdeflate_deflate_compress: the raw Deflate stream, or 0 when it does not fit.</summary>
    private nint DeflateCompress(byte* @in, nint inNbytes, byte* @out, nint outNbytesAvail)
    {
        OutputBitstream os;

        // With no room for output, no compression is possible.
        if (outNbytesAvail == 0)
        {
            return 0;
        }

        // For extremely short inputs, or level 0, just output stored blocks.
        if (inNbytes <= _maxPassthroughSize)
        {
            return CompressNone(@in, inNbytes, @out, outNbytesAvail);
        }

        // Initialize the output bitstream.
        os.Bitbuf = 0;
        os.Bitcount = 0;
        os.Next = @out;
        os.End = os.Next + outNbytesAvail;
        os.Overflow = false;

        // Call the actual compression function.
        _impl(this, @in, inNbytes, &os);

        // Return 0 if the output buffer is too small.
        if (os.Overflow)
        {
            return 0;
        }

        // Write the final byte if needed. It fits, because deflate_flush_block would have set the overflow flag if there
        // wasn't room for the full final block.
        if (os.Bitcount != 0)
        {
            *os.Next++ = (byte)os.Bitbuf;
        }

        // Return the compressed size in bytes.
        return (nint)(os.Next - @out);
    }

    /// <summary>
    /// deflate_compress_none, level 0: stored blocks only. An empty input still needs one block for a valid stream.
    /// </summary>
    private static nint CompressNone(byte* @in, nint inNbytes, byte* @out, nint outNbytesAvail, bool isFinal = true)
    {
        byte* inNext = @in;
        byte* inEnd;
        byte* outNext = @out;
        byte* outEnd;

        if (inNbytes == 0)
        {
            if (outNbytesAvail < 5)
            {
                return 0;
            }

            // BFINAL and BTYPE
            *outNext++ = (byte)((isFinal ? 1 : 0) | (BlockTypeUncompressed << 1));

            // LEN and NLEN
            BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(outNext, 4), 0xFFFF0000);
            return 5;
        }

        inEnd = @in + inNbytes;
        outEnd = @out + outNbytesAvail;
        do
        {
            byte bfinal = 0;
            nint len = ushort.MaxValue;

            if (inEnd - inNext <= ushort.MaxValue)
            {
                bfinal = isFinal ? (byte)1 : (byte)0;
                len = (nint)(inEnd - inNext);
            }

            if (outEnd - outNext < 5 + len)
            {
                return 0;
            }

            // BFINAL and BTYPE. The stream is byte-aligned here, so this is exactly 1 byte.
            *outNext++ = (byte)(bfinal | (BlockTypeUncompressed << 1));

            // LEN and NLEN, then the data itself.
            BinaryPrimitives.WriteUInt16LittleEndian(new Span<byte>(outNext, 2), (ushort)len);
            outNext += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(new Span<byte>(outNext, 2), (ushort)~len);
            outNext += 2;
            Buffer.MemoryCopy(inNext, outNext, len, len);
            outNext += len;
            inNext += len;
        }
        while (inNext != inEnd);

        return (nint)(outNext - @out);
    }

    private static nint Reserve(ref nint size, nint bytes)
    {
        nint at = size;
        size = (size + bytes + 63) & ~(nint)63;
        return at;
    }

    /// <summary>The state of the bits being written (libdeflate's struct deflate_output_bitstream).</summary>
    private struct OutputBitstream
    {
        /// <summary>Bits not yet written to the output.</summary>
        public ulong Bitbuf;

        /// <summary>The number of bits in <see cref="Bitbuf"/>: 0-63, or 0-7 after a flush.</summary>
        public uint Bitcount;

        /// <summary>Where the next byte goes.</summary>
        public byte* Next;

        /// <summary>The end of the output.</summary>
        public byte* End;

        /// <summary>Whether the output ran out of room.</summary>
        public bool Overflow;
    }
}
