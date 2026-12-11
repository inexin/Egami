// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_compress.c, the Huffman code construction and the precode. MIT license, Copyright 2016 Eric Biggers; see
// THIRD-PARTY-NOTICES.md.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    /// <summary>
    /// heapify_subtree: given the node A[subtreeIdx] whose children satisfy the maxheap property, swaps it with its greater
    /// child until the subtree satisfies it too. A uses 1-based indices.
    /// </summary>
    private static void HeapifySubtree(uint* a, uint length, uint subtreeIdx)
    {
        uint parentIdx;
        uint childIdx;
        uint v;

        v = a[subtreeIdx];
        parentIdx = subtreeIdx;
        while ((childIdx = parentIdx * 2) <= length)
        {
            if (childIdx < length && a[childIdx + 1] > a[childIdx])
            {
                childIdx++;
            }

            if (v >= a[childIdx])
            {
                break;
            }

            a[parentIdx] = a[childIdx];
            parentIdx = childIdx;
        }

        a[parentIdx] = v;
    }

    /// <summary>heapify_array: rearranges A (1-based) into a maxheap.</summary>
    private static void HeapifyArray(uint* a, uint length)
    {
        for (uint subtreeIdx = length / 2; subtreeIdx >= 1; subtreeIdx--)
        {
            HeapifySubtree(a, length, subtreeIdx);
        }
    }

    /// <summary>heap_sort: sorts <paramref name="length"/> unsigned 32-bit integers.</summary>
    private static void HeapSort(uint* a, uint length)
    {
        a--; // Use 1-based indices.

        HeapifyArray(a, length);

        while (length >= 2)
        {
            uint tmp = a[length];

            a[length] = a[1];
            a[1] = tmp;
            length--;
            HeapifySubtree(a, length, 1);
        }
    }

    /// <summary>
    /// sort_symbols: sorts the symbols primarily by frequency and secondarily by symbol value, discarding those of zero
    /// frequency (whose lengths are set to 0). Each entry of <paramref name="symout"/> holds the symbol in its low
    /// NUM_SYMBOL_BITS bits and the frequency above. Returns the number of symbols with nonzero frequency.
    /// </summary>
    private static uint SortSymbols(uint numSyms, uint* freqs, byte* lens, uint* symout)
    {
        uint sym;
        uint i;
        uint numUsedSyms;
        uint numCounters;
        uint* counters = stackalloc uint[MaxNumSyms];

        // Heapsort, but first a count sort with a limited number of counters; only the high frequencies, counted in the last
        // counter, go through heapsort.
        numCounters = numSyms;

        new Span<uint>(counters, (int)numCounters).Clear();

        // Count the frequencies.
        for (sym = 0; sym < numSyms; sym++)
        {
            counters[Math.Min(freqs[sym], numCounters - 1)]++;
        }

        // Make the counters cumulative, ignoring the zero-th, which counted symbols with zero frequency. As a side effect,
        // this counts the symbols with nonzero frequency.
        numUsedSyms = 0;
        for (i = 1; i < numCounters; i++)
        {
            uint count = counters[i];

            counters[i] = numUsedSyms;
            numUsedSyms += count;
        }

        // Sort the nonzero-frequency symbols using the counters, and set the lengths of zero-frequency symbols to 0.
        for (sym = 0; sym < numSyms; sym++)
        {
            uint freq = freqs[sym];

            if (freq != 0)
            {
                symout[counters[Math.Min(freq, numCounters - 1)]++] = sym | (freq << NumSymbolBits);
            }
            else
            {
                lens[sym] = 0;
            }
        }

        // Sort the symbols counted in the last counter.
        HeapSort(symout + counters[numCounters - 2], counters[numCounters - 1] - counters[numCounters - 2]);

        return numUsedSyms;
    }

    /// <summary>
    /// build_tree: builds the non-leaf nodes of a Huffman tree in place in A, whose <paramref name="symCount"/> (at least 2)
    /// entries hold the frequencies sorted in increasing order above NUM_SYMBOL_BITS. Each node gets the index of its parent;
    /// A[symCount - 2] is the root. The low NUM_SYMBOL_BITS bits are kept as they are.
    /// </summary>
    private static void BuildTree(uint* a, uint symCount)
    {
        uint lastIdx = symCount - 1;

        // Index of the next lowest frequency leaf that still needs a parent.
        uint i = 0;

        // Index of the next lowest frequency non-leaf that still needs a parent, or e if there is none.
        uint b = 0;

        // Index of the next spot for a non-leaf (will overwrite a leaf).
        uint e = 0;

        do
        {
            uint newFreq;

            // Select the next two lowest frequency nodes among the leaves A[i] and non-leaves A[b], and create a new node A[e]
            // to be their parent. Usually both are of the same type, so check those cases first.
            if (i + 1 <= lastIdx && (b == e || (a[i + 1] & FreqMask) <= (a[b] & FreqMask)))
            {
                // Two leaves
                newFreq = (a[i] & FreqMask) + (a[i + 1] & FreqMask);
                i += 2;
            }
            else if (b + 2 <= e && (i > lastIdx || (a[b + 1] & FreqMask) < (a[i] & FreqMask)))
            {
                // Two non-leaves
                newFreq = (a[b] & FreqMask) + (a[b + 1] & FreqMask);
                a[b] = (e << NumSymbolBits) | (a[b] & SymbolMask);
                a[b + 1] = (e << NumSymbolBits) | (a[b + 1] & SymbolMask);
                b += 2;
            }
            else
            {
                // One leaf and one non-leaf
                newFreq = (a[i] & FreqMask) + (a[b] & FreqMask);
                a[b] = (e << NumSymbolBits) | (a[b] & SymbolMask);
                i++;
                b++;
            }

            a[e] = newFreq | (a[e] & SymbolMask);

            // A binary tree with n leaves has n - 1 non-leaves.
        }
        while (++e < lastIdx);
    }

    /// <summary>
    /// compute_length_counts: from the tree of <see cref="BuildTree"/>, the number of codewords of each length, limited to
    /// <paramref name="maxCodewordLen"/>. Overwrites the parent indices with depths.
    /// </summary>
    private static void ComputeLengthCounts(uint* a, uint rootIdx, uint* lenCounts, uint maxCodewordLen)
    {
        uint len;
        int node;

        // Traverse the non-leaf nodes parents first (the array in reverse), computing each node's depth. Start by assuming
        // both children of the root are leaves (two codewords of length 1); each non-leaf visited turns one codeword of its
        // depth into two of depth + 1. A depth past the limit takes the largest length available.
        for (len = 0; len <= maxCodewordLen; len++)
        {
            lenCounts[len] = 0;
        }

        lenCounts[1] = 2;

        // Set the root node's depth to 0.
        a[rootIdx] &= SymbolMask;

        for (node = (int)rootIdx - 1; node >= 0; node--)
        {
            // Calculate the depth of this node.
            uint parent = a[node] >> NumSymbolBits;
            uint parentDepth = a[parent] >> NumSymbolBits;
            uint depth = parentDepth + 1;

            // Set it for its children (if any).
            a[node] = (a[node] & SymbolMask) | (depth << NumSymbolBits);

            // If needed, decrease the length to meet the length limit. Not the optimal method for length-limited codes, but
            // good enough.
            if (depth >= maxCodewordLen)
            {
                depth = maxCodewordLen;
                do
                {
                    depth--;
                }
                while (lenCounts[depth] == 0);
            }

            // Account for a non-leaf node at the current depth.
            lenCounts[depth]--;
            lenCounts[depth + 1] += 2;
        }
    }

    /// <summary>reverse_codeword: DEFLATE stores codewords bit-reversed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReverseCodeword(uint codeword, byte len)
    {
        // As libdeflate's table version on x86: reverse the low 16 bits, then keep the top len of them.
        return (ReverseBits32(codeword) >> 16) >> (16 - len);
    }

    /// <summary>Reverses the 32 bits of <paramref name="v"/> (rbit32).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ReverseBits32(uint v)
    {
        v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
        v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
        v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
        return BinaryPrimitives.ReverseEndianness(v);
    }

    /// <summary>
    /// gen_codewords: assigns the lengths to the symbols (sorted by increasing frequency, then symbol, in A's low bits) in
    /// decreasing order, then the canonical, bit-reversed codewords in symbol order.
    /// </summary>
    private static void GenCodewords(uint* a, byte* lens, uint* lenCounts, uint maxCodewordLen, uint numSyms)
    {
        uint* nextCodewords = stackalloc uint[MaxCodewordLen + 1];
        uint i;
        uint len;
        uint sym;

        for (i = 0, len = maxCodewordLen; len >= 1; len--)
        {
            uint count = lenCounts[len];

            while (count-- != 0)
            {
                lens[a[i++] & SymbolMask] = (byte)len;
            }
        }

        // The lexicographically first codeword of each length, then codewords in symbol order: a canonical code.
        nextCodewords[0] = 0;
        nextCodewords[1] = 0;
        for (len = 2; len <= maxCodewordLen; len++)
        {
            nextCodewords[len] = (nextCodewords[len - 1] + lenCounts[len - 1]) << 1;
        }

        for (sym = 0; sym < numSyms; sym++)
        {
            a[sym] = ReverseCodeword(nextCodewords[lens[sym]]++, lens[sym]);
        }
    }

    /// <summary>
    /// deflate_make_huffman_code: a length-limited canonical Huffman code for the given frequencies, built with libdeflate's
    /// in-place method after 7-Zip's HuffEnc.c. Codes with fewer than 2 used symbols get 2 codewords of length 1, as zlib
    /// and other compressors send.
    /// </summary>
    private static void MakeHuffmanCode(uint numSyms, uint maxCodewordLen, uint* freqs, byte* lens, uint* codewords)
    {
        uint* a = codewords;
        uint numUsedSyms;

        // Sort the symbols by frequency, then symbol value, in the space the codewords will take.
        numUsedSyms = SortSymbols(numSyms, freqs, lens, a);

        // A complete code needs at least 2 codewords. With fewer used symbols, send codeword 0 for symbol 0 and codeword 1
        // for the used symbol if it is not symbol 0, otherwise for symbol 1.
        if (numUsedSyms < 2)
        {
            uint sym = numUsedSyms != 0 ? (a[0] & SymbolMask) : 0;
            uint nonzeroIdx = sym != 0 ? sym : 1;

            codewords[0] = 0;
            lens[0] = 1;
            codewords[nonzeroIdx] = 1;
            lens[nonzeroIdx] = 1;
            return;
        }

        // Build the stripped-down tree in A, then extract the length counts and generate the codewords.
        BuildTree(a, numUsedSyms);

        uint* lenCounts = stackalloc uint[MaxCodewordLen + 1];

        ComputeLengthCounts(a, numUsedSyms - 2, lenCounts, maxCodewordLen);

        GenCodewords(a, lens, lenCounts, maxCodewordLen, numSyms);
    }

    /// <summary>deflate_reset_symbol_frequencies: clears the counters when a block starts.</summary>
    private void ResetSymbolFrequencies()
    {
        new Span<uint>(_freqs, NumLitlenSyms + NumOffsetSyms).Clear();
    }

    /// <summary>deflate_make_huffman_codes: the litlen and offset codes of a block.</summary>
    private static void MakeHuffmanCodes(uint* freqs, uint* codewords, byte* lens)
    {
        MakeHuffmanCode(NumLitlenSyms, MaxLitlenCodewordLenUsed, freqs, lens, codewords);

        MakeHuffmanCode(NumOffsetSyms, MaxOffsetCodewordLen, freqs + NumLitlenSyms, lens + NumLitlenSyms,
            codewords + NumLitlenSyms);
    }

    /// <summary>deflate_init_static_codes: the fixed Huffman codes of RFC 1951, section 3.2.6, from their frequencies.</summary>
    private void InitStaticCodes()
    {
        uint i;

        for (i = 0; i < 144; i++)
        {
            _freqs[i] = 1 << (9 - 8);
        }

        for (; i < 256; i++)
        {
            _freqs[i] = 1 << (9 - 9);
        }

        for (; i < 280; i++)
        {
            _freqs[i] = 1 << (9 - 7);
        }

        for (; i < 288; i++)
        {
            _freqs[i] = 1 << (9 - 8);
        }

        for (i = 0; i < 32; i++)
        {
            _freqs[NumLitlenSyms + i] = 1 << (5 - 5);
        }

        MakeHuffmanCodes(_freqs, _staticCodewords, _staticLens);
    }

    /// <summary>
    /// deflate_get_offset_slot: the offset slot of a match offset (1-32768), from the small map: for offsets above 256 the
    /// slot is 'deflate_offset_slot[(offset - 1) >> 7] + 14'.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetOffsetSlot(uint offset)
    {
        uint n = (256 - offset) >> 29;

        return Unsafe.Add(ref MemoryMarshal.GetReference(OffsetSlot), (nint)((offset - 1) >> (int)n)) + (n << 1);
    }

    /// <summary>
    /// deflate_compute_precode_items: the run-length items (RFC 1951 symbols 0-18 with their extra bits above bit 5) that
    /// encode the given codeword lengths, and the precode symbol frequencies.
    /// </summary>
    private static uint ComputePrecodeItems(byte* lens, uint numLens, uint* precodeFreqs, uint* precodeItems)
    {
        uint* itemptr;
        uint runStart;
        uint runEnd;
        uint extraBits;
        byte len;

        new Span<uint>(precodeFreqs, NumPrecodeSyms).Clear();

        itemptr = precodeItems;
        runStart = 0;
        do
        {
            // Find the next run of codeword lengths: len is the length being repeated.
            len = lens[runStart];

            // Most lengths don't start a run long enough for RLE (3 zero lengths or 4 nonzero ones). Check for the minimum
            // first, loading 4 lengths as a u32.
            if (numLens - runStart >= 4)
            {
                ulong rep, diff;
                uint diff32;

                rep = 0x0101010101010101ul * len;

                // Nonzero in the bytes that differ from len.
                diff32 = Unsafe.ReadUnaligned<uint>(&lens[runStart]) ^ (uint)rep;

                // Ignore the 4th length if len == 0, since RLE of 3 zeroes is allowed.
                diff32 &= 0x00FFFFFFu | (uint)-(int)len;

                if (diff32 != 0)
                {
                    // Run is too short to use RLE.
                    precodeFreqs[len]++;
                    *itemptr++ = len;
                    runStart++;
                    continue;
                }

                // RLE will be possible. Extend the run a word at a time, starting from the 4th length.
                runEnd = runStart + 3;
                while (numLens - runEnd >= sizeof(ulong))
                {
                    diff = Unsafe.ReadUnaligned<ulong>(&lens[runEnd]) ^ rep;
                    if (diff != 0)
                    {
                        runEnd += (uint)BitOperations.TrailingZeroCount(diff) >> 3;
                        goto RunExtended;
                    }

                    runEnd += sizeof(ulong);
                }
            }
            else
            {
                runEnd = runStart + 1;
            }

            // Extend the run a byte at a time.
            while (runEnd != numLens && len == lens[runEnd])
            {
                runEnd++;
            }

        RunExtended:

            if (len == 0)
            {
                // Run of zeroes.

                // Symbol 18: RLE 11 to 138 zeroes at a time.
                while (runEnd - runStart >= 11)
                {
                    extraBits = Math.Min(runEnd - runStart - 11, 0x7F);
                    precodeFreqs[18]++;
                    *itemptr++ = 18 | (extraBits << 5);
                    runStart += 11 + extraBits;
                }

                // Symbol 17: RLE 3 to 10 zeroes at a time.
                if (runEnd - runStart >= 3)
                {
                    extraBits = Math.Min(runEnd - runStart - 3, 0x7);
                    precodeFreqs[17]++;
                    *itemptr++ = 17 | (extraBits << 5);
                    runStart += 3 + extraBits;
                }
            }
            else
            {
                // A run of nonzero lengths.

                // Symbol 16: RLE 3 to 6 of the previous length.
                if (runEnd - runStart >= 4)
                {
                    precodeFreqs[len]++;
                    *itemptr++ = len;
                    runStart++;
                    do
                    {
                        extraBits = Math.Min(runEnd - runStart - 3, 0x3);
                        precodeFreqs[16]++;
                        *itemptr++ = 16 | (extraBits << 5);
                        runStart += 3 + extraBits;
                    }
                    while (runEnd - runStart >= 3);
                }
            }

            // Output any remaining lengths (at most 3) without RLE.
            while (runStart != runEnd)
            {
                precodeFreqs[len]++;
                *itemptr++ = len;
                runStart++;
            }
        }
        while (runStart != numLens);

        return (uint)(itemptr - precodeItems);
    }

    /// <summary>
    /// deflate_precompute_huffman_header: how many litlen and offset symbols the block needs, the precode items and the
    /// precode, and how many precode lengths must be sent.
    /// </summary>
    private void PrecomputeHuffmanHeader()
    {
        // Compute how many litlen and offset symbols are needed.
        for (_precodeNumLitlenSyms = NumLitlenSyms; _precodeNumLitlenSyms > 257; _precodeNumLitlenSyms--)
        {
            if (_lens[_precodeNumLitlenSyms - 1] != 0)
            {
                break;
            }
        }

        for (_precodeNumOffsetSyms = NumOffsetSyms; _precodeNumOffsetSyms > 1; _precodeNumOffsetSyms--)
        {
            if (_lens[NumLitlenSyms + _precodeNumOffsetSyms - 1] != 0)
            {
                break;
            }
        }

        // If not all litlen lengths are used, move the offset lengths over so the two lists are contiguous. Move all of
        // them, including the zeroes past numOffsetSyms.
        if (_precodeNumLitlenSyms != NumLitlenSyms)
        {
            Buffer.MemoryCopy(_lens + NumLitlenSyms, _lens + _precodeNumLitlenSyms, NumOffsetSyms, NumOffsetSyms);
        }

        // The items (RLE or literal tokens and extra bits) with which the litlen and offset lengths will be sent.
        _precodeNumItems = ComputePrecodeItems(_lens, _precodeNumLitlenSyms + _precodeNumOffsetSyms, _precodeFreqs,
            _precodeItems);

        // Build the precode.
        MakeHuffmanCode(NumPrecodeSyms, MaxPreCodewordLen, _precodeFreqs, _precodeLens, _precodeCodewords);

        // Count how many precode lengths must be sent.
        for (_precodeNumExplicitLens = NumPrecodeSyms; _precodeNumExplicitLens > 4; _precodeNumExplicitLens--)
        {
            if (_precodeLens[PrecodeLensPermutation[(int)_precodeNumExplicitLens - 1]] != 0)
            {
                break;
            }
        }

        // Restore the offset lengths if needed.
        if (_precodeNumLitlenSyms != NumLitlenSyms)
        {
            Buffer.MemoryCopy(_lens + _precodeNumLitlenSyms, _lens + NumLitlenSyms, NumOffsetSyms, NumOffsetSyms);
        }
    }

    /// <summary>
    /// deflate_compute_full_len_codewords: for each match length, its litlen codeword joined with its extra bits, so a match
    /// length is sent at once.
    /// </summary>
    private void ComputeFullLenCodewords(uint* codewords, byte* lens)
    {
        for (uint len = MinMatchLen; len <= MaxMatchLen; len++)
        {
            uint slot = LengthSlot[(int)len];
            uint litlenSym = FirstLenSym + slot;
            uint extraBits = len - LengthSlotBase[(int)slot];

            _lengthCodewords[len] = codewords[litlenSym] | (extraBits << lens[litlenSym]);
            _lengthLens[len] = (byte)(lens[litlenSym] + ExtraLengthBits[(int)slot]);
        }
    }
}
