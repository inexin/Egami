// The run-length parser is ported from fdeflate (https://github.com/image-rs/fdeflate, commit a13ea98):
// src/compress/parse/rle.rs, src/compress/parse/mod.rs (ParserInner) and rle_match in src/compress/matchfinder/mod.rs.
// MIT license (taken from MIT OR Apache-2.0), the image-rs developers; see THIRD-PARTY-NOTICES.md. Its blocks are written by the libdeflate
// block writer, with the block limits of libdeflate's fastest level.

using System.Numerics;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    // fdeflate's skip_ahead_shift for its RLE parser: after n literals since the last match, skip n >> 5 bytes.
    private const int RunLengthSkipAheadShift = 5;

    /// <summary>
    /// The run-length parser: matches only runs of one byte value, at distance 1, found where 5 bytes are equal. Much faster
    /// than the hash parsers and still good on filtered image rows, which hold long runs of zeros.
    /// </summary>
    private static void CompressRunLength(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        byte* inEnd = @in + inNbytes;

        // A match is looked for at ip only while 8 bytes can be read there.
        byte* maxIp = inNbytes > 7 ? inEnd - 7 : @in;
        byte* ip = @in;
        byte* lastMatch = @in;

        do
        {
            // Starting a new DEFLATE block
            byte* inBlockBegin = lastMatch;
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inBlockBegin, inEnd, FastSoftMaxBlockLength);
            byte* scanEnd = maxIp < inMaxBlockEnd ? maxIp : inMaxBlockEnd;
            DeflateSequence* seq = c._sequences;

            c.BeginSequences(seq);

            while (true)
            {
                if (ip >= scanEnd)
                {
                    // No more matches in this block: the rest is literals, to the end of the input if no more matches
                    // can follow, else to where the scan stopped.
                    byte* litEnd = ip >= maxIp ? inEnd : ip;
                    while (lastMatch < litEnd)
                    {
                        c.ChooseLiteral(*lastMatch++, false, seq);
                    }

                    ip = lastMatch;
                    break;
                }

                if (*(uint*)ip != *(uint*)(ip + 1))
                {
                    // No run here; skip ahead faster the longer it has been since the last match.
                    ip++;
                    ip += (ip - lastMatch) >> RunLengthSkipAheadShift;
                    continue;
                }

                // rle_match: a run of at least 5 bytes starts at ip, so a match of length 4 at distance 1 starts at ip + 1.
                // Extend it backwards over the bytes of the run before ip, then forwards, to at most 258 bytes.
                byte value = *ip;
                byte* start = ip + 1;
                uint length = 4;
                byte* minStart = start + length - MaxMatchLen;
                if (minStart < lastMatch)
                {
                    minStart = lastMatch;
                }

                if (minStart < @in + 1)
                {
                    minStart = @in + 1;
                }

                while (start > minStart && start[-2] == value)
                {
                    start--;
                    length++;
                }

                byte* p = start + length;
                nint forward = (nint)Math.Min(inEnd - p, (long)(MaxMatchLen - length));
                ulong pattern = value * 0x0101010101010101UL;
                nint k = 0;
                for (; k + 8 <= forward; k += 8)
                {
                    ulong diff = *(ulong*)(p + k) ^ pattern;
                    if (diff != 0)
                    {
                        k += BitOperations.TrailingZeroCount(diff) >> 3;
                        goto Extended;
                    }
                }

                while (k < forward && p[k] == value)
                {
                    k++;
                }

            Extended:
                length += (uint)k;

                // The literals before the match, then the match.
                while (lastMatch < start)
                {
                    c.ChooseLiteral(*lastMatch++, false, seq);
                }

                c.ChooseMatch(length, 1, false, ref seq);
                lastMatch = start + length;
                ip = lastMatch;

                // Check if it's time to output another block.
                if (lastMatch >= inMaxBlockEnd || seq >= &c._sequences[FastSeqStoreLength])
                {
                    break;
                }
            }

            c.FinishBlock(os, inBlockBegin, (uint)(lastMatch - inBlockBegin), c._sequences, lastMatch == inEnd && c._finalChunk);
        }
        while (lastMatch != inEnd && !os->Overflow);
    }
}
