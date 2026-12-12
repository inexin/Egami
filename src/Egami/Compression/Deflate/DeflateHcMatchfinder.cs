// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/hc_matchfinder.h. MIT license, Copyright 2016 Eric Biggers; see THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;

namespace Egami.Compression;

/// <summary>
/// The hash chains matchfinder of levels 2-9: a hash table of the latest position with each hash of 3 bytes (for one close
/// length-3 match) and a hash table of linked lists of the positions with each hash of 4 bytes. With multi-hop links each
/// list node also holds the next three nodes after its next, so walking a list waits for one load in four.
/// </summary>
/// <remarks>
/// The matchfinder is one array of 16-bit entries: hash3_tab, then hash4_tab, then next_tab, which holds one 16-bit link per
/// window position, or with multi-hop links one 64-bit link (four 16-bit hops) per position.
/// </remarks>
internal static unsafe class DeflateHcMatchfinder
{
    public const int Hash3Order = 15;
    public const int Hash4Order = 16;
    public const int Hash3Offset = 0;
    public const int Hash4Offset = 1 << Hash3Order;
    public const int NextTabOffset = (1 << Hash3Order) + (1 << Hash4Order);

    /// <summary>HC_MATCHFINDER_HOPS_PER_WORD.</summary>
    public const int HopsPerWord = sizeof(ulong) / sizeof(short);

    /// <summary>hc_matchfinder_size, in 16-bit entries.</summary>
    public static int Size(bool multiHop)
    {
        return NextTabOffset + (DeflateMatchfinder.WindowSize * (multiHop ? HopsPerWord : 1));
    }

    /// <summary>hc_matchfinder_get_link: the multi-hop link of the node with position <paramref name="node"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetLink(short* mf, short node)
    {
        return ((ulong*)(mf + NextTabOffset))[node & (DeflateMatchfinder.WindowSize - 1)];
    }

    /// <summary>hc_last_hop.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short LastHop(ulong link)
    {
        return (short)(link >> (16 * (HopsPerWord - 1)));
    }

    /// <summary>hc_matchfinder_prepend: links the node of <paramref name="curPos"/> in front of <paramref name="oldFirst"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Prepend<THop>(short* mf, uint curPos, short oldFirst)
        where THop : struct, IHopMode
    {
        if (!THop.MultiHop)
        {
            mf[NextTabOffset + curPos] = oldFirst;
            return 0;
        }

        ulong oldFirstLink = GetLink(mf, oldFirst);
        ((ulong*)(mf + NextTabOffset))[curPos] = (oldFirstLink << 16) | (ushort)oldFirst;
        return oldFirstLink;
    }

    /// <summary>hc_matchfinder_init.</summary>
    public static void Init(short* mf, bool multiHop)
    {
        DeflateMatchfinder.Init(mf, NextTabOffset);

        // With multi-hop links, the first node inserted copies the link of MATCHFINDER_INITVAL, that is of position 0, into
        // its own; those hops are never visited, but they are initialized anyway.
        if (multiHop)
        {
            ((ulong*)(mf + NextTabOffset))[0] = 0x0001000100010001ul * unchecked((ushort)DeflateMatchfinder.InitVal);
        }
    }

    /// <summary>hc_matchfinder_slide_window: rebases the hash tables and the part of next_tab that is used.</summary>
    public static void SlideWindow(short* mf, bool multiHop)
    {
        DeflateMatchfinder.Rebase(mf, Size(multiHop));
    }

    /// <summary>
    /// hc_matchfinder_longest_match: the longest match longer than <paramref name="bestLen"/> bytes, or
    /// <paramref name="bestLen"/> when there is none.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LongestMatch<THop>(short* mf, ref byte* inBase, byte* inNext, uint bestLen, uint maxLen, uint niceLen,
        uint maxSearchDepth, uint* nextHashes, out uint offset)
        where THop : struct, IHopMode
    {
        uint depthRemaining = maxSearchDepth;
        byte* bestMatchptr = inNext;
        short curNode3, curNode4;
        ulong curLink; // nodes after curNode4 (if multiHop)
        ulong nextLink = 0; // link of the last node in curLink
        uint linkRemaining = 0; // number of nodes left in curLink
        uint hash3, hash4;
        uint nextHashseq;
        uint seq4;
        byte* matchptr;
        uint len;
        uint curPos = (uint)(inNext - inBase);
        short cutoff;

        if (curPos == DeflateMatchfinder.WindowSize)
        {
            SlideWindow(mf, THop.MultiHop);
            inBase += DeflateMatchfinder.WindowSize;
            curPos = 0;
        }

        byte* @base = inBase;
        cutoff = (short)(curPos - DeflateMatchfinder.WindowSize);

        if (maxLen < 5)
        {
            // Can 4 bytes be read from inNext + 1? No.
            goto Out;
        }

        // The precomputed hash codes.
        hash3 = nextHashes[0];
        hash4 = nextHashes[1];

        // The first node of each linked list.
        curNode3 = mf[Hash3Offset + hash3];
        curNode4 = mf[Hash4Offset + hash4];

        // Length 3 matches: replace the singleton node of the hash3 bucket with the current sequence's.
        mf[Hash3Offset + hash3] = (short)curPos;

        // Length 4 matches: prepend the current sequence's node to the hash4 bucket's list.
        mf[Hash4Offset + hash4] = (short)curPos;
        curLink = Prepend<THop>(mf, curPos, curNode4);

        // The next hash codes.
        nextHashseq = DeflateMatchfinder.LoadU32(inNext + 1);
        nextHashes[0] = DeflateMatchfinder.LzHash(nextHashseq & 0xFFFFFF, Hash3Order);
        nextHashes[1] = DeflateMatchfinder.LzHash(nextHashseq, Hash4Order);
        DeflateMatchfinder.Prefetch(&mf[Hash3Offset + nextHashes[0]]);
        DeflateMatchfinder.Prefetch(&mf[Hash4Offset + nextHashes[1]]);

        if (bestLen < 4)
        {
            // No match of length >= 4 found yet: check for a length 3 match if needed.
            if (curNode3 <= cutoff)
            {
                goto Out;
            }

            seq4 = DeflateMatchfinder.LoadU32(inNext);

            if (bestLen < 3)
            {
                matchptr = &@base[curNode3];
                if (DeflateMatchfinder.LoadU24(matchptr) == (seq4 & 0xFFFFFF))
                {
                    bestLen = 3;
                    bestMatchptr = matchptr;
                }
            }

            // Check for a length 4 match.
            if (curNode4 <= cutoff)
            {
                goto Out;
            }

            if (THop.MultiHop)
            {
                // HC_BEGIN_WALK
                linkRemaining = HopsPerWord;
                nextLink = GetLink(mf, LastHop(curLink));
            }

            while (true)
            {
                // No length 4 match found yet. Check the first 4 bytes.
                matchptr = &@base[curNode4];

                if (DeflateMatchfinder.LoadU32(matchptr) == seq4)
                {
                    break;
                }

                // The first 4 bytes did not match. Keep trying.
                Advance<THop>(mf, ref curNode4, ref curLink, ref nextLink, ref linkRemaining);
                if (curNode4 <= cutoff || --depthRemaining == 0)
                {
                    goto Out;
                }
            }

            // Found a match of length >= 4. Extend it to its full length.
            bestMatchptr = matchptr;
            bestLen = DeflateMatchfinder.LzExtend(inNext, bestMatchptr, 4, maxLen);
            if (bestLen >= niceLen)
            {
                goto Out;
            }

            Advance<THop>(mf, ref curNode4, ref curLink, ref nextLink, ref linkRemaining);
            if (curNode4 <= cutoff || --depthRemaining == 0)
            {
                goto Out;
            }
        }
        else
        {
            if (curNode4 <= cutoff || bestLen >= niceLen)
            {
                goto Out;
            }

            if (THop.MultiHop)
            {
                // HC_BEGIN_WALK
                linkRemaining = HopsPerWord;
                nextLink = GetLink(mf, LastHop(curLink));
            }
        }

        // Check for matches of length >= 5.
        while (true)
        {
            while (true)
            {
                matchptr = &@base[curNode4];

                // Already found a length 4 match. Try for a longer match; start by checking the last 4 bytes and the first 4
                // bytes.
                if (DeflateMatchfinder.LoadU32(matchptr + bestLen - 3) == DeflateMatchfinder.LoadU32(inNext + bestLen - 3) &&
                    DeflateMatchfinder.LoadU32(matchptr) == DeflateMatchfinder.LoadU32(inNext))
                {
                    break;
                }

                // Continue to the next node in the list.
                Advance<THop>(mf, ref curNode4, ref curLink, ref nextLink, ref linkRemaining);
                if (curNode4 <= cutoff || --depthRemaining == 0)
                {
                    goto Out;
                }
            }

            len = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, maxLen);
            if (len > bestLen)
            {
                // This is the new longest match.
                bestLen = len;
                bestMatchptr = matchptr;
                if (bestLen >= niceLen)
                {
                    goto Out;
                }
            }

            // Continue to the next node in the list.
            Advance<THop>(mf, ref curNode4, ref curLink, ref nextLink, ref linkRemaining);
            if (curNode4 <= cutoff || --depthRemaining == 0)
            {
                goto Out;
            }
        }

    Out:
        offset = (uint)(inNext - bestMatchptr);
        return bestLen;
    }

    /// <summary>HC_ADVANCE: moves to the next node in the linked list.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Advance<THop>(short* mf, ref short curNode4, ref ulong curLink, ref ulong nextLink, ref uint linkRemaining)
        where THop : struct, IHopMode
    {
        if (!THop.MultiHop)
        {
            curNode4 = mf[NextTabOffset + (curNode4 & (DeflateMatchfinder.WindowSize - 1))];
        }
        else
        {
            curNode4 = (short)curLink;
            if (--linkRemaining != 0)
            {
                curLink >>= 16;
            }
            else
            {
                // curNode4 is the last node of the old curLink, so nextLink is its link. Use it, and start loading the link
                // of its last node.
                curLink = nextLink;
                linkRemaining = HopsPerWord;
                nextLink = GetLink(mf, LastHop(curLink));
            }
        }
    }

    /// <summary>hc_matchfinder_skip_bytes: advances the matchfinder by <paramref name="count"/> bytes without searching.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SkipBytes<THop>(short* mf, ref byte* inBase, byte* inNext, byte* inEnd, uint count, uint* nextHashes)
        where THop : struct, IHopMode
    {
        uint curPos;
        uint hash3, hash4;
        uint nextHashseq;
        uint remaining = count;

        if (count + 5 > inEnd - inNext)
        {
            return;
        }

        curPos = (uint)(inNext - inBase);
        hash3 = nextHashes[0];
        hash4 = nextHashes[1];
        do
        {
            if (curPos == DeflateMatchfinder.WindowSize)
            {
                SlideWindow(mf, THop.MultiHop);
                inBase += DeflateMatchfinder.WindowSize;
                curPos = 0;
            }

            mf[Hash3Offset + hash3] = (short)curPos;
            Prepend<THop>(mf, curPos, mf[Hash4Offset + hash4]);
            mf[Hash4Offset + hash4] = (short)curPos;

            nextHashseq = DeflateMatchfinder.LoadU32(++inNext);
            hash3 = DeflateMatchfinder.LzHash(nextHashseq & 0xFFFFFF, Hash3Order);
            hash4 = DeflateMatchfinder.LzHash(nextHashseq, Hash4Order);
            curPos++;
        }
        while (--remaining != 0);

        DeflateMatchfinder.Prefetch(&mf[Hash3Offset + hash3]);
        DeflateMatchfinder.Prefetch(&mf[Hash4Offset + hash4]);
        nextHashes[0] = hash3;
        nextHashes[1] = hash4;
    }
}

/// <summary>Whether a hash chains matchfinder links nodes one hop at a time or four, as a type so each is compiled apart.</summary>
internal interface IHopMode
{
    static abstract bool MultiHop { get; }
}

/// <summary>Single-hop links: the greedy parser's.</summary>
internal readonly struct SingleHopLinks : IHopMode
{
    public static bool MultiHop => false;
}

/// <summary>Multi-hop links, four nodes to a word: the lazy parsers'.</summary>
internal readonly struct MultiHopLinks : IHopMode
{
    public static bool MultiHop => true;
}
