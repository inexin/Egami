// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/ht_matchfinder.h. MIT license, Copyright 2016 Eric Biggers; see THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;

namespace Egami.Compression;

/// <summary>
/// The hash table matchfinder of level 1: a hash table of 2-entry buckets holding the most recent positions with each hash of
/// 4 bytes, the chains stored inline. It finds no length-3 matches and its depth is fixed at the bucket size.
/// </summary>
internal static unsafe class DeflateHtMatchfinder
{
    public const int HashOrder = 15;
    public const int BucketSize = 2;
    public const int MinMatchLen = 4;

    /// <summary>The smallest max_len <see cref="LongestMatch"/> accepts.</summary>
    public const int RequiredNBytes = 5;

    /// <summary>The number of 16-bit entries of the table.</summary>
    public const int Size = (1 << HashOrder) * BucketSize;

    public static void Init(short* mf)
    {
        DeflateMatchfinder.Init(mf, Size);
    }

    public static void SlideWindow(short* mf)
    {
        DeflateMatchfinder.Rebase(mf, Size);
    }

    /// <summary>ht_matchfinder_longest_match. <paramref name="maxLen"/> is at least <see cref="RequiredNBytes"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LongestMatch(short* mf, ref byte* inBase, byte* inNext, uint maxLen, uint niceLen, ref uint nextHash,
        out uint offset)
    {
        uint bestLen = 0;
        byte* bestMatchptr = inNext;
        uint curPos = (uint)(inNext - inBase);
        short cutoff;
        uint hash;
        uint seq;
        short curNode;
        byte* matchptr;
        short toInsert;
        uint len;

        if (curPos == DeflateMatchfinder.WindowSize)
        {
            SlideWindow(mf);
            inBase += DeflateMatchfinder.WindowSize;
            curPos = 0;
        }

        byte* @base = inBase;
        cutoff = (short)(curPos - DeflateMatchfinder.WindowSize);

        hash = nextHash;
        nextHash = DeflateMatchfinder.LzHash(DeflateMatchfinder.LoadU32(inNext + 1), HashOrder);
        seq = DeflateMatchfinder.LoadU32(inNext);
        DeflateMatchfinder.Prefetch(&mf[nextHash * BucketSize]);

        // Hand-unrolled version for BUCKET_SIZE == 2. It copies the first entry to the second even if nice_len is reached
        // on the first, as that can be slightly faster.
        short* bucket = &mf[hash * BucketSize];
        curNode = bucket[0];
        bucket[0] = (short)curPos;
        if (curNode <= cutoff)
        {
            goto Out;
        }

        matchptr = &@base[curNode];

        toInsert = curNode;
        curNode = bucket[1];
        bucket[1] = toInsert;

        if (DeflateMatchfinder.LoadU32(matchptr) == seq)
        {
            bestLen = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, maxLen);
            bestMatchptr = matchptr;
            if (curNode <= cutoff || bestLen >= niceLen)
            {
                goto Out;
            }

            matchptr = &@base[curNode];
            if (DeflateMatchfinder.LoadU32(matchptr) == seq &&
                DeflateMatchfinder.LoadU32(matchptr + bestLen - 3) == DeflateMatchfinder.LoadU32(inNext + bestLen - 3))
            {
                len = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, maxLen);
                if (len > bestLen)
                {
                    bestLen = len;
                    bestMatchptr = matchptr;
                }
            }
        }
        else
        {
            if (curNode <= cutoff)
            {
                goto Out;
            }

            matchptr = &@base[curNode];
            if (DeflateMatchfinder.LoadU32(matchptr) == seq)
            {
                bestLen = DeflateMatchfinder.LzExtend(inNext, matchptr, 4, maxLen);
                bestMatchptr = matchptr;
            }
        }

    Out:
        offset = (uint)(inNext - bestMatchptr);
        return bestLen;
    }

    /// <summary>ht_matchfinder_skip_bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SkipBytes(short* mf, ref byte* inBase, byte* inNext, byte* inEnd, uint count, ref uint nextHash)
    {
        int curPos = (int)(inNext - inBase);
        uint hash;
        uint remaining = count;

        if (count + RequiredNBytes > inEnd - inNext)
        {
            return;
        }

        if (curPos + count - 1 >= DeflateMatchfinder.WindowSize)
        {
            SlideWindow(mf);
            inBase += DeflateMatchfinder.WindowSize;
            curPos -= DeflateMatchfinder.WindowSize;
        }

        hash = nextHash;
        do
        {
            short* bucket = &mf[hash * BucketSize];
            bucket[1] = bucket[0];
            bucket[0] = (short)curPos;

            hash = DeflateMatchfinder.LzHash(DeflateMatchfinder.LoadU32(++inNext), HashOrder);
            curPos++;
        }
        while (--remaining != 0);

        DeflateMatchfinder.Prefetch(&mf[hash * BucketSize]);
        nextHash = hash;
    }
}
