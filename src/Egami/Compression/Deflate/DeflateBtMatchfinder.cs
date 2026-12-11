// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/bt_matchfinder.h. MIT license, Copyright 2016 Eric Biggers; see THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;

namespace Egami.Compression;

/// <summary>
/// The binary trees matchfinder of levels 10-12: a 2-way hash table for length-3 matches and, per hash of 4 bytes, a binary
/// tree of positions sorted by the bytes that follow, re-rooted at the current position by each search.
/// </summary>
/// <remarks>The matchfinder is one array of 16-bit entries: hash3_tab[65536][2], hash4_tab[65536], child_tab[2 × 32768].</remarks>
internal static unsafe class DeflateBtMatchfinder
{
    public const int Hash3Order = 16;
    public const int Hash3Ways = 2;
    public const int Hash4Order = 16;
    public const int Hash3Offset = 0;
    public const int Hash4Offset = (1 << Hash3Order) * Hash3Ways;
    public const int ChildTabOffset = Hash4Offset + (1 << Hash4Order);

    /// <summary>The number of 16-bit entries of the matchfinder.</summary>
    public const int Size = ChildTabOffset + (2 * DeflateMatchfinder.WindowSize);

    /// <summary>The smallest max_len the functions accept: 4 bytes must be readable from the next position.</summary>
    public const int RequiredNBytes = 5;

    /// <summary>bt_matchfinder_init: only the hash tables need initializing.</summary>
    public static void Init(short* mf)
    {
        DeflateMatchfinder.Init(mf, ChildTabOffset);
    }

    public static void SlideWindow(short* mf)
    {
        DeflateMatchfinder.Rebase(mf, Size);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short* LeftChild(short* mf, int node)
    {
        return &mf[ChildTabOffset + (2 * (node & (DeflateMatchfinder.WindowSize - 1))) + 0];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short* RightChild(short* mf, int node)
    {
        return &mf[ChildTabOffset + (2 * (node & (DeflateMatchfinder.WindowSize - 1))) + 1];
    }

    /// <summary>bt_matchfinder_advance_one_byte: advances by one byte, recording the matches if asked.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static LzMatch* AdvanceOneByte(short* mf, byte* inBase, nint curPos, uint maxLen, uint niceLen,
        uint maxSearchDepth, uint* nextHashes, LzMatch* lzMatchptr, bool recordMatches)
    {
        byte* inNext = inBase + curPos;
        uint depthRemaining = maxSearchDepth;
        int cutoff = (int)curPos - DeflateMatchfinder.WindowSize;
        uint nextHashseq;
        uint hash3;
        uint hash4;
        int curNode;
        int curNode2;
        byte* matchptr;
        short* pendingLtPtr, pendingGtPtr;
        uint bestLtLen, bestGtLen;
        uint len;
        uint bestLen = 3;

        nextHashseq = DeflateMatchfinder.LoadU32(inNext + 1);
        hash3 = nextHashes[0];
        hash4 = nextHashes[1];
        nextHashes[0] = DeflateMatchfinder.LzHash(nextHashseq & 0xFFFFFF, Hash3Order);
        nextHashes[1] = DeflateMatchfinder.LzHash(nextHashseq, Hash4Order);
        DeflateMatchfinder.Prefetch(&mf[Hash3Offset + (nextHashes[0] * Hash3Ways)]);
        DeflateMatchfinder.Prefetch(&mf[Hash4Offset + nextHashes[1]]);

        short* bucket3 = &mf[Hash3Offset + (hash3 * Hash3Ways)];
        curNode = bucket3[0];
        bucket3[0] = (short)curPos;
        curNode2 = bucket3[1];
        bucket3[1] = (short)curNode;
        if (recordMatches && curNode > cutoff)
        {
            uint seq3 = DeflateMatchfinder.LoadU24(inNext);
            if (seq3 == DeflateMatchfinder.LoadU24(&inBase[curNode]))
            {
                lzMatchptr->Length = 3;
                lzMatchptr->Offset = (ushort)(inNext - &inBase[curNode]);
                lzMatchptr++;
            }
            else if (curNode2 > cutoff && seq3 == DeflateMatchfinder.LoadU24(&inBase[curNode2]))
            {
                lzMatchptr->Length = 3;
                lzMatchptr->Offset = (ushort)(inNext - &inBase[curNode2]);
                lzMatchptr++;
            }
        }

        curNode = mf[Hash4Offset + hash4];
        mf[Hash4Offset + hash4] = (short)curPos;

        pendingLtPtr = LeftChild(mf, (int)curPos);
        pendingGtPtr = RightChild(mf, (int)curPos);

        if (curNode <= cutoff)
        {
            *pendingLtPtr = DeflateMatchfinder.InitVal;
            *pendingGtPtr = DeflateMatchfinder.InitVal;
            return lzMatchptr;
        }

        bestLtLen = 0;
        bestGtLen = 0;
        len = 0;

        while (true)
        {
            matchptr = &inBase[curNode];

            if (matchptr[len] == inNext[len])
            {
                len = DeflateMatchfinder.LzExtend(inNext, matchptr, len + 1, maxLen);
                if (!recordMatches || len > bestLen)
                {
                    if (recordMatches)
                    {
                        bestLen = len;
                        lzMatchptr->Length = (ushort)len;
                        lzMatchptr->Offset = (ushort)(inNext - matchptr);
                        lzMatchptr++;
                    }

                    if (len >= niceLen)
                    {
                        *pendingLtPtr = *LeftChild(mf, curNode);
                        *pendingGtPtr = *RightChild(mf, curNode);
                        return lzMatchptr;
                    }
                }
            }

            if (matchptr[len] < inNext[len])
            {
                *pendingLtPtr = (short)curNode;
                pendingLtPtr = RightChild(mf, curNode);
                curNode = *pendingLtPtr;
                bestLtLen = len;
                if (bestGtLen < len)
                {
                    len = bestGtLen;
                }
            }
            else
            {
                *pendingGtPtr = (short)curNode;
                pendingGtPtr = LeftChild(mf, curNode);
                curNode = *pendingGtPtr;
                bestGtLen = len;
                if (bestLtLen < len)
                {
                    len = bestLtLen;
                }
            }

            if (curNode <= cutoff || --depthRemaining == 0)
            {
                *pendingLtPtr = DeflateMatchfinder.InitVal;
                *pendingGtPtr = DeflateMatchfinder.InitVal;
                return lzMatchptr;
            }
        }
    }

    /// <summary>
    /// bt_matchfinder_get_matches: records the matches at the current position, by strictly increasing length, and returns
    /// the next free slot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LzMatch* GetMatches(short* mf, byte* inBase, nint curPos, uint maxLen, uint niceLen, uint maxSearchDepth,
        uint* nextHashes, LzMatch* lzMatchptr)
    {
        return AdvanceOneByte(mf, inBase, curPos, maxLen, niceLen, maxSearchDepth, nextHashes, lzMatchptr, true);
    }

    /// <summary>bt_matchfinder_skip_byte: advances the matchfinder without recording matches.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SkipByte(short* mf, byte* inBase, nint curPos, uint niceLen, uint maxSearchDepth, uint* nextHashes)
    {
        AdvanceOneByte(mf, inBase, curPos, niceLen, niceLen, maxSearchDepth, nextHashes, null, false);
    }
}
