// Chunked compression with the previous bytes as history, and the literals-only parser. This file is Egami's own, an addition
// to the libdeflate port: libdeflate compresses a whole buffer in one call and has no streaming mode. The only code here that
// touches the ported parsers is the history loading below, which feeds the matchfinder the bytes before a chunk exactly as
// the ported skip functions do while a parser steps over a match; the parsers themselves are libdeflate's.

using System.Diagnostics;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    /// <summary>The most history a chunk can use: the Deflate window.</summary>
    internal const int HistorySize = DeflateMatchfinder.WindowSize;

    /// <summary>
    /// The shortest chunk that loads history. The matchfinders' skip functions stop short of the last bytes of their input,
    /// which are only ever literals, so a chunk shorter than this is compressed without history.
    /// </summary>
    private const int MinChunkForHistory = 8;

    /// <summary>The room <see cref="CompressChunk"/> needs for a chunk of <paramref name="chunkLength"/> bytes.</summary>
    internal static int GetMaxChunkLength(int chunkLength)
    {
        // The bound for one whole buffer, the carried bits and the end of the final block.
        return checked((int)DeflateCompressBound(chunkLength) + 64);
    }

    /// <summary>
    /// Compresses one chunk of a longer stream. <paramref name="window"/> holds <paramref name="historyLength"/> bytes of
    /// history (up to <see cref="HistorySize"/>, the bytes just before the chunk) and then the chunk. Matches may point into the
    /// history; the history itself is not written again. The blocks continue the bits left over from the chunk before, so
    /// chunks join with no padding and the stream decodes as one Deflate stream.
    /// </summary>
    /// <param name="window">The history, then the chunk.</param>
    /// <param name="historyLength">The number of history bytes at the start of <paramref name="window"/>.</param>
    /// <param name="isFinal">Whether this chunk ends the stream: its last block is marked final and the last bits are written.</param>
    /// <param name="bitbuf">The bits left over from the chunk before (below <paramref name="bitcount"/>); on return, those this chunk leaves.</param>
    /// <param name="bitcount">How many bits are in <paramref name="bitbuf"/>, 0 to 7.</param>
    /// <param name="destination">At least <see cref="GetMaxChunkLength"/> bytes.</param>
    /// <param name="independent">
    /// Whether the output must depend on <paramref name="window"/> and the settings alone, whatever this compressor did before:
    /// set for a chunk whose compressor did not compress the chunk before it.
    /// </param>
    /// <returns>The number of whole bytes written to <paramref name="destination"/>.</returns>
    internal int CompressChunk(ReadOnlySpan<byte> window, int historyLength, bool isFinal, ref ulong bitbuf, ref uint bitcount,
        Span<byte> destination, bool independent = false)
    {
        Debug.Assert(historyLength >= 0 && historyLength <= HistorySize && historyLength <= window.Length);
        Debug.Assert(bitcount < 8);
        int chunkLength = window.Length - historyLength;

        if (chunkLength == 0)
        {
            if (!isFinal)
            {
                return 0;
            }

            // An empty final block with the static codes: BFINAL 1, BTYPE 01, then the 7-bit end-of-block code 0.
            ulong bits = bitbuf | (3ul << (int)bitcount);
            uint count = bitcount + 10;
            int n = 0;
            while (count > 0)
            {
                destination[n++] = (byte)bits;
                bits >>= 8;
                count = count > 8 ? count - 8 : 0;
            }

            bitbuf = 0;
            bitcount = 0;
            return n;
        }

        if (destination.Length < GetMaxChunkLength(chunkLength))
        {
            throw new ArgumentException("The destination is too small for the compressed chunk.", nameof(destination));
        }

        fixed (byte* start = window)
        fixed (byte* @out = destination)
        {
            byte* @in = start;
            nint hist = historyLength;
            nint length = window.Length;

            // Only the matchfinders use history; a chunk too short to load it, or a parser that has no matchfinder, starts
            // at the chunk.
            if (hist != 0 && (_kind != DeflateStrategy.Standard || _compressionLevel == 0 || chunkLength < MinChunkForHistory))
            {
                @in += hist;
                length -= hist;
                hist = 0;
            }

            if (_compressionLevel == 0 && _kind == DeflateStrategy.Standard)
            {
                return (int)CompressNone(@in + hist, length - hist, @out, destination.Length, isFinal);
            }

            if (isFinal && hist == 0 && bitcount == 0 && length <= _maxPassthroughSize)
            {
                return (int)CompressNone(@in, length, @out, destination.Length);
            }

            OutputBitstream os;
            os.Bitbuf = bitbuf;
            os.Bitcount = bitcount;
            os.Next = @out;
            os.End = @out + destination.Length;
            os.Overflow = false;

            _historyLength = hist;
            _finalChunk = isFinal;
            _independent = independent;
            try
            {
                _impl(this, @in, length, &os);
            }
            finally
            {
                _historyLength = 0;
                _finalChunk = true;
                _independent = false;
            }

            if (os.Overflow)
            {
                throw new InvalidOperationException("The compressed chunk did not fit its buffer.");
            }

            if (isFinal)
            {
                if (os.Bitcount != 0)
                {
                    *os.Next++ = (byte)os.Bitbuf;
                }

                bitbuf = 0;
                bitcount = 0;
            }
            else
            {
                bitbuf = os.Bitbuf;
                bitcount = os.Bitcount;
            }

            return (int)(os.Next - @out);
        }
    }

    /// <summary>
    /// Writes the header <see cref="Compress"/> puts before the Deflate data in <paramref name="format"/>: 2 bytes for zlib, 10
    /// for gzip, none for raw.
    /// </summary>
    internal static int WriteFrameHeader(DeflateFormat format, int level, Span<byte> destination)
    {
        switch (format)
        {
            case DeflateFormat.ZLib:
                uint hint = level < 2 ? 0u : level < 6 ? 1u : level < 8 ? 2u : 3u;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(destination, ZlibHeader(hint));
                return 2;
            case DeflateFormat.Gzip:
                destination[..10].Clear();
                destination[0] = 0x1F;
                destination[1] = 0x8B;
                destination[2] = 8;
                destination[8] = level < 2 ? (byte)0x04 : level >= 8 ? (byte)0x02 : (byte)0;
                destination[9] = 255;
                return 10;
            default:
                return 0;
        }
    }

    // History loading. Each takes in the bytes before the chunk as a parser does the bytes of a match it steps over, so the
    // matchfinder holds them when the chunk starts and the parser, positions and sliding window carry on as if they had been
    // parsed. They return the position of the chunk's first byte.

    /// <summary>History for the hash table matchfinder of level 1.</summary>
    private static byte* LoadHistoryHt(short* mf, ref byte* inBase, byte* inNext, byte* inEnd, nint count, ref uint nextHash)
    {
        Debug.Assert(count + DeflateHtMatchfinder.RequiredNBytes <= inEnd - inNext);
        DeflateHtMatchfinder.SkipBytes(mf, ref inBase, inNext, inEnd, (uint)count, ref nextHash);
        return inNext + count;
    }

    /// <summary>History for the hash chains matchfinder of levels 2-9.</summary>
    private static byte* LoadHistoryHc<THop>(short* mf, ref byte* inBase, byte* inNext, byte* inEnd, nint count, uint* nextHashes)
        where THop : struct, IHopMode
    {
        Debug.Assert(count + 5 <= inEnd - inNext);
        DeflateHcMatchfinder.SkipBytes<THop>(mf, ref inBase, inNext, inEnd, (uint)count, nextHashes);
        return inNext + count;
    }

    /// <summary>History for the binary trees matchfinder of levels 10-12: each byte is inserted, with no matches recorded.</summary>
    private static void LoadHistoryBt(DeflateCompressor c, short* mf, ref byte* inCurBase, ref byte* inNextSlide, ref byte* inNext,
        byte* inEnd, nint count, ref uint maxLen, ref uint niceLen, uint* nextHashes)
    {
        byte* historyEnd = inNext + count;
        uint maxSearchDepth = c._maxSearchDepth;

        do
        {
            nint remaining = (nint)(inEnd - inNext);
            if (inNext == inNextSlide)
            {
                DeflateBtMatchfinder.SlideWindow(mf);
                inCurBase = inNext;
                inNextSlide = inNext + Math.Min(remaining, DeflateMatchfinder.WindowSize);
            }

            AdjustMaxAndNiceLen(ref maxLen, ref niceLen, remaining);
            if (maxLen >= DeflateBtMatchfinder.RequiredNBytes)
            {
                DeflateBtMatchfinder.SkipByte(mf, inCurBase, (nint)(inNext - inCurBase), niceLen, maxSearchDepth, nextHashes);
            }

            inNext++;
        }
        while (inNext != historyEnd);
    }

    /// <summary>
    /// The literals-only parser: no matches, only Huffman coding of the bytes, in blocks of the fastest level's length. The
    /// block writer picks stored, static or dynamic codes for each, so incompressible data costs a few bytes at most.
    /// </summary>
    private static void CompressHuffmanOnly(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        byte* inEnd = @in + inNbytes;
        byte* inNext = @in;

        do
        {
            // Starting a new DEFLATE block
            byte* inBlockBegin = inNext;
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inNext, inEnd, FastSoftMaxBlockLength);
            DeflateSequence* seq = c._sequences;

            c.BeginSequences(seq);
            do
            {
                c.ChooseLiteral(*inNext++, false, seq);
            }
            while (inNext < inMaxBlockEnd);

            c.FinishBlock(os, inBlockBegin, (uint)(inNext - inBlockBegin), c._sequences, inNext == inEnd && c._finalChunk);
        }
        while (inNext != inEnd && !os->Overflow);
    }
}
