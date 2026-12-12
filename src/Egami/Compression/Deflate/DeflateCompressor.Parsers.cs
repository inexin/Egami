// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_compress.c, the fastest, greedy, lazy and lazy2 parsers. MIT license, Copyright 2016 Eric Biggers; see
// THIRD-PARTY-NOTICES.md.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    // Whether the greedy and lazy parsers use multi-hop links in the hash chains matchfinder: they make searching faster but
    // inserting slower, so they pay off only for the lazy parsers' deeper searches. They don't change the output.
    private const bool GreedyMultiHop = false;
    private const bool LazyMultiHop = true;

    /// <summary>
    /// deflate_compress_fastest, level 1: greedy parsing with the hash table matchfinder, and fixed-length blocks instead of
    /// the block splitting algorithm.
    /// </summary>
    private static void CompressFastest(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        byte* inNext = @in;
        byte* inEnd = inNext + inNbytes;
        byte* inCurBase = inNext;
        uint maxLen = MaxMatchLen;
        uint niceLen = Math.Min(c._niceMatchLength, maxLen);
        uint nextHash = 0;
        short* mf = c._matchfinder;

        // libdeflate's deflate_choose_literal and deflate_choose_match, inlined with the frequencies, the sequence and its
        // literal run in locals: the JIT reloads a field after every store through a pointer, and this loop runs per byte.
        uint* freqs = c._freqs;
        DeflateSequence* seqEnd = &c._sequences[FastSeqStoreLength];
        ref byte lengthSlots = ref MemoryMarshal.GetReference(LengthSlot);

        DeflateHtMatchfinder.Init(mf);
        if (c._historyLength != 0)
        {
            inNext = LoadHistoryHt(mf, ref inCurBase, inNext, inEnd, c._historyLength, ref nextHash);
        }

        bool isFinalChunk = c._finalChunk;

        do
        {
            // Starting a new DEFLATE block
            byte* inBlockBegin = inNext;
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inNext, inEnd, FastSoftMaxBlockLength);
            DeflateSequence* seq = c._sequences;
            uint litrunlen = 0;

            c.ResetSymbolFrequencies();

            // While at least MaxMatchLen bytes remain, max_len stays MaxMatchLen and nice_len as set: the hot loop.
            if (inEnd - inNext >= MaxMatchLen)
            {
                byte* fastLimit = inEnd - (MaxMatchLen - 1);
                if (fastLimit > inMaxBlockEnd)
                {
                    fastLimit = inMaxBlockEnd;
                }

                inNext = FastestRun(mf, ref inCurBase, inNext, inEnd, fastLimit, ref nextHash, freqs, ref seq, seqEnd,
                    ref litrunlen);
            }

            while (inNext < inMaxBlockEnd && seq < seqEnd)
            {
                uint length;
                uint offset;
                nint remaining = (nint)(inEnd - inNext);

                if (remaining < MaxMatchLen)
                {
                    maxLen = (uint)remaining;
                    if (maxLen < DeflateHtMatchfinder.RequiredNBytes)
                    {
                        do
                        {
                            freqs[*inNext++]++;
                            litrunlen++;
                        }
                        while (--maxLen != 0);

                        break;
                    }

                    niceLen = Math.Min(niceLen, maxLen);
                }

                length = DeflateHtMatchfinder.LongestMatch(mf, ref inCurBase, inNext, maxLen, niceLen, ref nextHash, out offset);
                if (length != 0)
                {
                    // Match found
                    uint offsetSlot = GetOffsetSlot(offset);

                    freqs[FirstLenSym + Unsafe.Add(ref lengthSlots, (nint)length)]++;
                    freqs[NumLitlenSyms + offsetSlot]++;
                    seq->LitrunlenAndLength = litrunlen | (length << SeqLengthShift);
                    seq->Offset = (ushort)offset;
                    seq->OffsetSlot = (ushort)offsetSlot;
                    seq++;
                    litrunlen = 0;

                    DeflateHtMatchfinder.SkipBytes(mf, ref inCurBase, inNext + 1, inEnd, length - 1, ref nextHash);
                    inNext += length;
                }
                else
                {
                    // No match found
                    freqs[*inNext++]++;
                    litrunlen++;
                }

                // Check if it's time to output another block.
            }

            seq->LitrunlenAndLength = litrunlen;
            c.FinishBlock(os, inBlockBegin, (uint)(inNext - inBlockBegin), c._sequences, inNext == inEnd && isFinalChunk);
        }
        while (inNext != inEnd && !os->Overflow);
    }

    /// <summary>
    /// The loop of <see cref="CompressFastest"/> while at least MaxMatchLen bytes remain, up to <paramref name="fastLimit"/> or a
    /// full sequence store: ht_matchfinder_longest_match and ht_matchfinder_skip_bytes inlined, with max_len MaxMatchLen and
    /// the matchfinder's state in locals, as the JIT keeps them in registers that way and not through the refs. It makes the
    /// same choices as the general loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte* FastestRun(short* mf, ref byte* inCurBase, byte* inNext, byte* inEnd, byte* fastLimit,
        ref uint nextHashRef, uint* freqs, ref DeflateSequence* seqRef, DeflateSequence* seqEnd, ref uint litrunlenRef)
    {
        const int BucketSize = DeflateHtMatchfinder.BucketSize;
        const int WindowSize = DeflateMatchfinder.WindowSize;

        // Level 1's nice_match_length.
        const uint NiceLen = 32;
        byte* @base = inCurBase;
        uint nextHash = nextHashRef;
        DeflateSequence* seq = seqRef;
        uint litrunlen = litrunlenRef;

        do
        {
            uint curPos = (uint)(inNext - @base);
            if (curPos == WindowSize)
            {
                DeflateHtMatchfinder.SlideWindow(mf);
                @base += WindowSize;
                curPos = 0;
            }

            int cutoff = (short)(curPos - WindowSize);
            uint hash = nextHash;
            nextHash = DeflateMatchfinder.LzHash(DeflateMatchfinder.LoadU32(inNext + 1), DeflateHtMatchfinder.HashOrder);
            uint seq32 = DeflateMatchfinder.LoadU32(inNext);
            DeflateMatchfinder.Prefetch(&mf[nextHash * BucketSize]);

            // Hand-unrolled for BUCKET_SIZE == 2, as in libdeflate.
            short* bucket = &mf[hash * BucketSize];
            int curNode = bucket[0];
            bucket[0] = (short)curPos;
            uint bestLen = 0;
            byte* bestMatchptr = inNext;
            if (curNode > cutoff)
            {
                byte* matchptr = @base + curNode;
                int toInsert = curNode;
                curNode = bucket[1];
                bucket[1] = (short)toInsert;

                if (DeflateMatchfinder.LoadU32(matchptr) == seq32)
                {
                    bestLen = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, MaxMatchLen);
                    bestMatchptr = matchptr;
                    if (curNode > cutoff && bestLen < NiceLen)
                    {
                        matchptr = @base + curNode;
                        if (DeflateMatchfinder.LoadU32(matchptr) == seq32 &&
                            DeflateMatchfinder.LoadU32(matchptr + bestLen - 3) == DeflateMatchfinder.LoadU32(inNext + bestLen - 3))
                        {
                            uint len = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, MaxMatchLen);
                            if (len > bestLen)
                            {
                                bestLen = len;
                                bestMatchptr = matchptr;
                            }
                        }
                    }
                }
                else if (curNode > cutoff)
                {
                    matchptr = @base + curNode;
                    if (DeflateMatchfinder.LoadU32(matchptr) == seq32)
                    {
                        bestLen = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, MaxMatchLen);
                        bestMatchptr = matchptr;
                    }
                }
            }

            if (bestLen == 0)
            {
                // No match found
                freqs[*inNext++]++;
                litrunlen++;
                continue;
            }

            // Match found
            uint offset = (uint)(inNext - bestMatchptr);
            uint offsetSlot = GetOffsetSlot(offset);
            freqs[FirstLenSym + Unsafe.Add(ref MemoryMarshal.GetReference(LengthSlot), (nint)bestLen)]++;
            freqs[NumLitlenSyms + offsetSlot]++;
            seq->LitrunlenAndLength = litrunlen | (bestLen << SeqLengthShift);
            seq->Offset = (ushort)offset;
            seq->OffsetSlot = (ushort)offsetSlot;
            seq++;
            litrunlen = 0;

            // ht_matchfinder_skip_bytes for the rest of the match.
            byte* p = inNext + 1;
            uint count = bestLen - 1;
            inNext += bestLen;
            if (count + DeflateHtMatchfinder.RequiredNBytes <= inEnd - p)
            {
                int skipPos = (int)(p - @base);
                if (skipPos + count - 1 >= WindowSize)
                {
                    DeflateHtMatchfinder.SlideWindow(mf);
                    @base += WindowSize;
                    skipPos -= WindowSize;
                }

                hash = nextHash;
                do
                {
                    short* b = &mf[hash * BucketSize];
                    b[1] = b[0];
                    b[0] = (short)skipPos;
                    hash = DeflateMatchfinder.LzHash(DeflateMatchfinder.LoadU32(++p), DeflateHtMatchfinder.HashOrder);
                    skipPos++;
                }
                while (--count != 0);

                DeflateMatchfinder.Prefetch(&mf[hash * BucketSize]);
                nextHash = hash;
            }

            if (seq >= seqEnd)
            {
                break;
            }
        }
        while (inNext < fastLimit);

        inCurBase = @base;
        nextHashRef = nextHash;
        seqRef = seq;
        litrunlenRef = litrunlen;
        return inNext;
    }

    /// <summary>deflate_compress_greedy, levels 2-4: always takes the longest match.</summary>
    private static void CompressGreedy(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        byte* inNext = @in;
        byte* inEnd = inNext + inNbytes;
        byte* inCurBase = inNext;
        uint maxLen = MaxMatchLen;
        uint niceLen = Math.Min(c._niceMatchLength, maxLen);
        ulong nextHashesStorage = 0;
        uint* nextHashes = (uint*)&nextHashesStorage;
        short* mf = c._matchfinder;

        DeflateHcMatchfinder.Init(mf, GreedyMultiHop);
        if (c._historyLength != 0)
        {
            inNext = LoadHistoryHc<SingleHopLinks>(mf, ref inCurBase, inNext, inEnd, c._historyLength, nextHashes);
        }

        bool isFinalChunk = c._finalChunk;

        do
        {
            // Starting a new DEFLATE block
            byte* inBlockBegin = inNext;
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inNext, inEnd, SoftMaxBlockLength);
            DeflateSequence* seq = c._sequences;
            uint minLen;

            c.InitBlockSplitStats();
            c.BeginSequences(seq);
            minLen = CalculateMinMatchLen(inNext, (nint)(inMaxBlockEnd - inNext), c._maxSearchDepth);
            do
            {
                uint length;
                uint offset;

                AdjustMaxAndNiceLen(ref maxLen, ref niceLen, (nint)(inEnd - inNext));
                length = DeflateHcMatchfinder.LongestMatch<SingleHopLinks>(mf, ref inCurBase, inNext, minLen - 1, maxLen, niceLen,
                    c._maxSearchDepth, nextHashes, out offset);

                if (length >= minLen && (length > MinMatchLen || offset <= 4096))
                {
                    // Match found
                    c.ChooseMatch(length, offset, true, ref seq);
                    DeflateHcMatchfinder.SkipBytes<SingleHopLinks>(mf, ref inCurBase, inNext + 1, inEnd, length - 1, nextHashes);
                    inNext += length;
                }
                else
                {
                    // No match found
                    c.ChooseLiteral(*inNext++, true, seq);
                }

                // Check if it's time to output another block.
            }
            while (inNext < inMaxBlockEnd && seq < &c._sequences[SeqStoreLength] &&
                   !c.ShouldEndBlock(inBlockBegin, inNext, inEnd));

            c.FinishBlock(os, inBlockBegin, (uint)(inNext - inBlockBegin), c._sequences, inNext == inEnd && isFinalChunk);
        }
        while (inNext != inEnd && !os->Overflow);
    }

    /// <summary>deflate_compress_lazy, levels 5-7.</summary>
    private static void CompressLazy(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        CompressLazyGeneric(c, @in, inNbytes, os, false);
    }

    /// <summary>deflate_compress_lazy2, levels 8-9.</summary>
    private static void CompressLazy2(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        CompressLazyGeneric(c, @in, inNbytes, os, true);
    }

    /// <summary>
    /// deflate_compress_lazy_generic: before taking a match, checks whether the next position (with lazy2, also the one
    /// after) has a better one; if so, sends a literal and moves on.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void CompressLazyGeneric(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os, bool lazy2)
    {
        byte* inNext = @in;
        byte* inEnd = inNext + inNbytes;
        byte* inCurBase = inNext;
        uint maxLen = MaxMatchLen;
        uint niceLen = Math.Min(c._niceMatchLength, maxLen);
        ulong nextHashesStorage = 0;
        uint* nextHashes = (uint*)&nextHashesStorage;
        short* mf = c._matchfinder;
        uint maxSearchDepth = c._maxSearchDepth;

        DeflateHcMatchfinder.Init(mf, LazyMultiHop);
        if (c._historyLength != 0)
        {
            inNext = LoadHistoryHc<MultiHopLinks>(mf, ref inCurBase, inNext, inEnd, c._historyLength, nextHashes);
        }

        bool isFinalChunk = c._finalChunk;

        do
        {
            // Starting a new DEFLATE block
            byte* inBlockBegin = inNext;
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inNext, inEnd, SoftMaxBlockLength);
            byte* nextRecalcMinLen = inNext + Math.Min(inEnd - inNext, 10000);
            DeflateSequence* seq = c._sequences;
            uint minLen;

            c.InitBlockSplitStats();
            c.BeginSequences(seq);
            minLen = CalculateMinMatchLen(inNext, (nint)(inMaxBlockEnd - inNext), maxSearchDepth);
            do
            {
                uint curLen;
                uint curOffset;
                uint nextLen;
                uint nextOffset;

                // Recalculate the minimum match length if it hasn't been done recently.
                if (inNext >= nextRecalcMinLen)
                {
                    minLen = c.RecalculateMinMatchLen();
                    nextRecalcMinLen += Math.Min(inEnd - nextRecalcMinLen, inNext - inBlockBegin);
                }

                // Find the longest match at the current position.
                AdjustMaxAndNiceLen(ref maxLen, ref niceLen, (nint)(inEnd - inNext));
                curLen = DeflateHcMatchfinder.LongestMatch<MultiHopLinks>(mf, ref inCurBase, inNext, minLen - 1, maxLen, niceLen,
                    maxSearchDepth, nextHashes, out curOffset);
                if (curLen < minLen || (curLen == MinMatchLen && curOffset > 8192))
                {
                    // No match found. Choose a literal.
                    c.ChooseLiteral(*inNext++, true, seq);
                    continue;
                }

                inNext++;

            HaveCurMatch:
                // We have a match at the current position. If it's very long, choose it immediately.
                if (curLen >= niceLen)
                {
                    c.ChooseMatch(curLen, curOffset, true, ref seq);
                    DeflateHcMatchfinder.SkipBytes<MultiHopLinks>(mf, ref inCurBase, inNext, inEnd, curLen - 1, nextHashes);
                    inNext += curLen - 1;
                    continue;
                }

                // Try to find a better match at the next position, with only half the search depth: since there is a match
                // at the current position already, a deeper search pays more on the initial match.
                AdjustMaxAndNiceLen(ref maxLen, ref niceLen, (nint)(inEnd - inNext));
                nextLen = DeflateHcMatchfinder.LongestMatch<MultiHopLinks>(mf, ref inCurBase, inNext++, curLen - 1, maxLen, niceLen,
                    maxSearchDepth >> 1, nextHashes, out nextOffset);
                if (nextLen >= curLen &&
                    (4 * (int)(nextLen - curLen)) + (Bsr32(curOffset) - Bsr32(nextOffset)) > 2)
                {
                    // Found a better match at the next position. Output a literal; the next match becomes the current one.
                    c.ChooseLiteral(*(inNext - 2), true, seq);
                    curLen = nextLen;
                    curOffset = nextOffset;
                    goto HaveCurMatch;
                }

                if (lazy2)
                {
                    // In lazy2 mode, look ahead another position.
                    AdjustMaxAndNiceLen(ref maxLen, ref niceLen, (nint)(inEnd - inNext));
                    nextLen = DeflateHcMatchfinder.LongestMatch<MultiHopLinks>(mf, ref inCurBase, inNext++, curLen - 1, maxLen, niceLen,
                        maxSearchDepth >> 2, nextHashes, out nextOffset);
                    if (nextLen >= curLen &&
                        (4 * (int)(nextLen - curLen)) + (Bsr32(curOffset) - Bsr32(nextOffset)) > 6)
                    {
                        // There's a much better match two positions ahead, so use two literals.
                        c.ChooseLiteral(*(inNext - 3), true, seq);
                        c.ChooseLiteral(*(inNext - 2), true, seq);
                        curLen = nextLen;
                        curOffset = nextOffset;
                        goto HaveCurMatch;
                    }

                    // No better match at either of the next 2 positions. Output the current match.
                    c.ChooseMatch(curLen, curOffset, true, ref seq);
                    if (curLen > 3)
                    {
                        DeflateHcMatchfinder.SkipBytes<MultiHopLinks>(mf, ref inCurBase, inNext, inEnd, curLen - 3, nextHashes);
                        inNext += curLen - 3;
                    }
                }
                else
                {
                    // No better match at the next position. Output the current match.
                    c.ChooseMatch(curLen, curOffset, true, ref seq);
                    DeflateHcMatchfinder.SkipBytes<MultiHopLinks>(mf, ref inCurBase, inNext, inEnd, curLen - 2, nextHashes);
                    inNext += curLen - 2;
                }

                // Check if it's time to output another block.
            }
            while (inNext < inMaxBlockEnd && seq < &c._sequences[SeqStoreLength] &&
                   !c.ShouldEndBlock(inBlockBegin, inNext, inEnd));

            c.FinishBlock(os, inBlockBegin, (uint)(inNext - inBlockBegin), c._sequences, inNext == inEnd && isFinalChunk);
        }
        while (inNext != inEnd && !os->Overflow);
    }

    /// <summary>bsr32: the index of the highest set bit.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int Bsr32(uint v)
    {
        return 31 - BitOperations.LeadingZeroCount(v);
    }
}
