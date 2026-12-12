// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_compress.c, block output (deflate_flush_block), the block splitting algorithm and what the parsers share. MIT
// license, Copyright 2016 Eric Biggers; see THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    /// <summary>
    /// The bit buffer of deflate_flush_block, kept in locals as libdeflate does with its ADD_BITS and FLUSH_BITS macros. It
    /// holds up to 63 bits (BITBUF_NBITS); every caller adds few enough bits between flushes.
    /// </summary>
    private struct BitBuffer
    {
        public ulong Bitbuf;
        public uint Bitcount;
        public byte* OutNext;
        public byte* OutFastEnd;

        /// <summary>ADD_BITS.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(ulong bits, uint n)
        {
            Bitbuf |= bits << (int)Bitcount;
            Bitcount += n;
        }

        /// <summary>
        /// FLUSH_BITS: writes the whole bytes of the buffer, a word at once where the output has room for a word, so at most
        /// 7 bits stay. The block's room was checked before it was written.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Flush()
        {
            if (OutNext < OutFastEnd)
            {
                // Flush a whole word (branchlessly).
                Unsafe.WriteUnaligned(OutNext, Bitbuf);
                Bitbuf >>= (int)(Bitcount & ~7u);
                OutNext += Bitcount >> 3;
                Bitcount &= 7;
            }
            else
            {
                // Flush a byte at a time.
                while (Bitcount >= 8)
                {
                    *OutNext++ = (byte)Bitbuf;
                    Bitcount -= 8;
                    Bitbuf >>= 8;
                }
            }
        }
    }

    /// <summary>WRITE_MATCH: the length's full codeword, the offset symbol and the extra offset bits, then a flush.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteMatch(ref BitBuffer bits, uint* codewords, byte* lens, uint length, uint offset, uint offsetSlot)
    {
        // Litlen symbol and extra length bits
        bits.Add(_lengthCodewords[length], _lengthLens[length]);

        // 14 + 5 + 15 + 13 bits fit with the up to 7 left over, so no flush here.

        // Offset symbol
        bits.Add(codewords[NumLitlenSyms + offsetSlot], lens[NumLitlenSyms + offsetSlot]);

        // Extra offset bits
        bits.Add(offset - Unsafe.Add(ref MemoryMarshal.GetReference(OffsetSlotBase), (nint)offsetSlot),
            Unsafe.Add(ref MemoryMarshal.GetReference(ExtraOffsetBits), (nint)offsetSlot));

        bits.Flush();
    }

    /// <summary>
    /// deflate_flush_block: chooses the cheapest block type (dynamic Huffman, static Huffman or stored; on a tie stored, then
    /// static, then dynamic) and writes the block. The items come from <paramref name="sequences"/>, or, when it is null,
    /// from the near-optimal parser's optimum_items. The frequencies and codes must already match them.
    /// </summary>
    private void FlushBlock(OutputBitstream* os, byte* blockBegin, uint blockLength, DeflateSequence* sequences,
        bool isFinalBlock)
    {
        byte* inNext = blockBegin;
        byte* inEnd = blockBegin + blockLength;
        BitBuffer bits;
        bits.Bitbuf = os->Bitbuf;
        bits.Bitcount = os->Bitcount;
        bits.OutNext = os->Next;
        bits.OutFastEnd = os->End - Math.Min(sizeof(ulong) - 1, os->End - bits.OutNext);

        // The cost of each block type in bits, starting with the 3-bit block header.
        uint dynamicCost = 3;
        uint staticCost = 3;
        uint uncompressedCost = 3;
        uint bestCost;
        uint* codewords;
        byte* lens;
        uint sym;

        // Precompute the precode items and build the precode.
        PrecomputeHuffmanHeader();

        // The cost of the dynamic Huffman codes.
        dynamicCost += 5 + 5 + 4 + (3 * _precodeNumExplicitLens);
        for (sym = 0; sym < NumPrecodeSyms; sym++)
        {
            uint extra = ExtraPrecodeBits[(int)sym];

            dynamicCost += _precodeFreqs[sym] * (extra + _precodeLens[sym]);
        }

        // The cost of the literals.
        for (sym = 0; sym < 144; sym++)
        {
            dynamicCost += _freqs[sym] * _lens[sym];
            staticCost += _freqs[sym] * 8;
        }

        for (; sym < 256; sym++)
        {
            dynamicCost += _freqs[sym] * _lens[sym];
            staticCost += _freqs[sym] * 9;
        }

        // The cost of the end-of-block symbol.
        dynamicCost += _lens[EndOfBlock];
        staticCost += 7;

        // The cost of the lengths.
        for (sym = FirstLenSym; sym < FirstLenSym + (uint)ExtraLengthBits.Length; sym++)
        {
            uint extra = ExtraLengthBits[(int)(sym - FirstLenSym)];

            dynamicCost += _freqs[sym] * (extra + _lens[sym]);
            staticCost += _freqs[sym] * (extra + _staticLens[sym]);
        }

        // The cost of the offsets.
        for (sym = 0; sym < (uint)ExtraOffsetBits.Length; sym++)
        {
            uint extra = ExtraOffsetBits[(int)sym];

            dynamicCost += _freqs[NumLitlenSyms + sym] * (extra + _lens[NumLitlenSyms + sym]);
            staticCost += _freqs[NumLitlenSyms + sym] * (extra + 5);
        }

        // The cost of stored blocks.
        uncompressedCost += ((0u - (bits.Bitcount + 3)) & 7) + 32 + (40 * (((blockLength + ushort.MaxValue - 1) / ushort.MaxValue) - 1)) +
            (8 * blockLength);

        // Choose and output the cheapest type of block. On a tie, prefer stored, then static, then dynamic.
        bestCost = Math.Min(dynamicCost, Math.Min(staticCost, uncompressedCost));

        // If the block isn't going to fit, then stop early.
        if ((bits.Bitcount + (ulong)bestCost + 7) / 8 > (ulong)(os->End - bits.OutNext))
        {
            os->Overflow = true;
            return;
        }

        // The block fits, so no further bounds checks on the output are needed until the next block.
        if (bestCost == uncompressedCost)
        {
            // Stored block(s). DEFLATE limits a stored block to 65535 bytes, so a longer "block" is several.
            do
            {
                byte bfinal = 0;
                nint len = ushort.MaxValue;

                if (inEnd - inNext <= ushort.MaxValue)
                {
                    bfinal = isFinalBlock ? (byte)1 : (byte)0;
                    len = (nint)(inEnd - inNext);
                }

                // Output BFINAL (1 bit) and BTYPE (2 bits), then align to a byte boundary.
                *bits.OutNext++ = (byte)((bfinal << (int)bits.Bitcount) | (int)bits.Bitbuf);
                if (bits.Bitcount > 5)
                {
                    *bits.OutNext++ = 0;
                }

                bits.Bitbuf = 0;
                bits.Bitcount = 0;

                // Output LEN and NLEN, then the data itself.
                Unsafe.WriteUnaligned(bits.OutNext, (ushort)len);
                bits.OutNext += 2;
                Unsafe.WriteUnaligned(bits.OutNext, (ushort)~len);
                bits.OutNext += 2;
                Buffer.MemoryCopy(inNext, bits.OutNext, len, len);
                bits.OutNext += len;
                inNext += len;
            }
            while (inNext != inEnd);

            goto Out;
        }

        if (bestCost == staticCost)
        {
            // Static Huffman block
            codewords = _staticCodewords;
            lens = _staticLens;
            bits.Add(isFinalBlock ? 1u : 0u, 1);
            bits.Add(BlockTypeStaticHuffman, 2);
            bits.Flush();
        }
        else
        {
            uint numExplicitLens = _precodeNumExplicitLens;
            uint numPrecodeItems = _precodeNumItems;
            uint precodeSym, precodeItem;
            uint i;

            // Dynamic Huffman block
            codewords = _codewords;
            lens = _lens;
            bits.Add(isFinalBlock ? 1u : 0u, 1);
            bits.Add(BlockTypeDynamicHuffman, 2);
            bits.Add(_precodeNumLitlenSyms - 257, 5);
            bits.Add(_precodeNumOffsetSyms - 1, 5);
            bits.Add(numExplicitLens - 4, 4);

            // The lengths of the precode's codewords. A 64-bit buffer is one bit too small for all of them, so the first is
            // merged with the fields above.
            precodeSym = PrecodeLensPermutation[0];
            bits.Add(_precodeLens[precodeSym], 3);
            bits.Flush();
            i = 1; // numExplicitLens >= 4
            do
            {
                precodeSym = PrecodeLensPermutation[(int)i];
                bits.Add(_precodeLens[precodeSym], 3);
            }
            while (++i < numExplicitLens);

            bits.Flush();

            // The lengths of the litlen and offset codewords, encoded with the precode.
            i = 0;
            do
            {
                precodeItem = _precodeItems[i];
                precodeSym = precodeItem & 0x1F;
                bits.Add(_precodeCodewords[precodeSym], _precodeLens[precodeSym]);
                bits.Add(precodeItem >> 5, ExtraPrecodeBits[(int)precodeSym]);
                bits.Flush();
            }
            while (++i < numPrecodeItems);
        }

        // Output the literals and matches of a dynamic or static block.
        ComputeFullLenCodewords(codewords, lens);
        if (sequences == null)
        {
            // Output the literals and matches from the minimum-cost path.
            nint i = 0;
            uint* optimumItems = _optimumItems;
            byte* offsetSlotFull = _offsetSlotFull;

            while (i + 4 <= blockLength)
            {
                uint item = optimumItems[i];
                uint length;
                uint offset;

                if (item < NumLiterals)
                {
                    // First literal
                    bits.Add(codewords[item], lens[item]);
                    item = optimumItems[i + 1];
                    if (item < NumLiterals)
                    {
                        // Second literal
                        bits.Add(codewords[item], lens[item]);
                        item = optimumItems[i + 2];
                        if (item < NumLiterals)
                        {
                            // Third literal
                            bits.Add(codewords[item], lens[item]);
                            item = optimumItems[i + 3];
                            if (item < NumLiterals)
                            {
                                // Fourth literal
                                bits.Add(codewords[item], lens[item]);
                                i += 4;
                                bits.Flush();
                                continue;
                            }

                            i += 3;
                        }
                        else
                        {
                            i += 2;
                        }
                    }
                    else
                    {
                        i++;
                    }

                    bits.Flush();
                }

                // Match
                length = item >> OptimumLenShift;
                offset = item & OptimumOffsetMask;
                WriteMatch(ref bits, codewords, lens, length, offset, offsetSlotFull[offset]);
                i += (nint)length;
            }

            while (i < blockLength)
            {
                uint item = optimumItems[i];

                if (item < NumLiterals)
                {
                    // Literal
                    bits.Add(codewords[item], lens[item]);
                    bits.Flush();
                    i++;
                }
                else
                {
                    // Match
                    uint length = item >> OptimumLenShift;
                    uint offset = item & OptimumOffsetMask;

                    WriteMatch(ref bits, codewords, lens, length, offset, offsetSlotFull[offset]);
                    i += (nint)length;
                }
            }
        }
        else
        {
            // Output the literals and matches from the sequences list.
            for (DeflateSequence* seq = sequences; ; seq++)
            {
                uint litrunlen = seq->LitrunlenAndLength & SeqLitrunlenMask;
                uint length = seq->LitrunlenAndLength >> SeqLengthShift;
                uint lit;

                // Output a run of literals.
                for (; litrunlen >= 4; litrunlen -= 4)
                {
                    lit = *inNext++;
                    bits.Add(codewords[lit], lens[lit]);
                    lit = *inNext++;
                    bits.Add(codewords[lit], lens[lit]);
                    lit = *inNext++;
                    bits.Add(codewords[lit], lens[lit]);
                    lit = *inNext++;
                    bits.Add(codewords[lit], lens[lit]);
                    bits.Flush();
                }

                if (litrunlen-- != 0)
                {
                    lit = *inNext++;
                    bits.Add(codewords[lit], lens[lit]);
                    if (litrunlen-- != 0)
                    {
                        lit = *inNext++;
                        bits.Add(codewords[lit], lens[lit]);
                        if (litrunlen-- != 0)
                        {
                            lit = *inNext++;
                            bits.Add(codewords[lit], lens[lit]);
                        }
                    }

                    bits.Flush();
                }

                if (length == 0)
                {
                    // Last sequence
                    break;
                }

                // Output a match.
                WriteMatch(ref bits, codewords, lens, length, seq->Offset, seq->OffsetSlot);
                inNext += length;
            }
        }

        // Output the end-of-block symbol.
        bits.Add(codewords[EndOfBlock], lens[EndOfBlock]);
        bits.Flush();

    Out:
        os->Bitbuf = bits.Bitbuf;
        os->Bitcount = bits.Bitcount;
        os->Next = bits.OutNext;
    }

    /// <summary>deflate_finish_block: tallies end-of-block, builds the codes and flushes the block.</summary>
    private void FinishBlock(OutputBitstream* os, byte* blockBegin, uint blockLength, DeflateSequence* sequences,
        bool isFinalBlock)
    {
        _freqs[EndOfBlock]++;
        MakeHuffmanCodes(_freqs, _codewords, _lens);
        FlushBlock(os, blockBegin, blockLength, sequences, isFinalBlock);
    }

    // Block splitting: every NUM_OBSERVATIONS_PER_BLOCK_CHECK symbols, compare the distribution of a few aggregate
    // "observation types" (literals by their top 2 bits and low bit; matches short or long) in the new symbols with that of
    // the block so far, and end the block when they differ by enough, more readily as the block grows. Near-optimal parsing
    // uses its preliminary greedy choices.

    /// <summary>init_block_split_stats.</summary>
    private void InitBlockSplitStats()
    {
        for (int i = 0; i < NumObservationTypes; i++)
        {
            _newObservations[i] = 0;
            _observations[i] = 0;
        }

        _numNewObservations = 0;
        _numObservations = 0;
    }

    /// <summary>observe_literal: the top 2 bits and the low bit of the literal.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ObserveLiteral(byte lit)
    {
        _newObservations[((lit >> 5) & 0x6) | (lit & 1)]++;
        _numNewObservations++;
    }

    /// <summary>observe_match: one type for short matches, one for long.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ObserveMatch(uint length)
    {
        _newObservations[NumLiteralObservationTypes + (length >= 9 ? 1 : 0)]++;
        _numNewObservations++;
    }

    private void MergeNewObservations()
    {
        for (int i = 0; i < NumObservationTypes; i++)
        {
            _observations[i] += _newObservations[i];
            _newObservations[i] = 0;
        }

        _numObservations += _numNewObservations;
        _numNewObservations = 0;
    }

    /// <summary>
    /// do_end_block_check: whether the sum of absolute differences of the probabilities (scaled by both observation counts
    /// to stay in integers) reaches 200/512, plus a term growing with the block length; otherwise merges the new
    /// observations.
    /// </summary>
    private bool DoEndBlockCheck(uint blockLength)
    {
        if (_numObservations > 0)
        {
            uint totalDelta = 0;
            uint numItems;
            uint cutoff;

            for (int i = 0; i < NumObservationTypes; i++)
            {
                uint expected = _observations[i] * _numNewObservations;
                uint actual = _newObservations[i] * _numObservations;
                uint delta = (actual > expected) ? actual - expected : expected - actual;

                totalDelta += delta;
            }

            numItems = _numObservations + _numNewObservations;

            // The cutoff is a sum of absolute differences of at least 200/512, scaled as above. Avoid overflow.
            cutoff = _numNewObservations * 200 / 512 * _numObservations;

            // Very short blocks cost a lot in Huffman codes, so use them only if clearly worthwhile.
            if (blockLength < 10000 && numItems < 8192)
            {
                cutoff += (uint)((ulong)cutoff * (8192 - numItems) / 8192);
            }

            // Ready to end the block?
            if (totalDelta + ((blockLength / 4096) * _numObservations) >= cutoff)
            {
                return true;
            }
        }

        MergeNewObservations();
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ReadyToCheckBlock(byte* inBlockBegin, byte* inNext, byte* inEnd)
    {
        return _numNewObservations >= NumObservationsPerBlockCheck
            && inNext - inBlockBegin >= MinBlockLength
            && inEnd - inNext >= MinBlockLength;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ShouldEndBlock(byte* inBlockBegin, byte* inNext, byte* inEnd)
    {
        // Ready to try to end the block (again)?
        if (!ReadyToCheckBlock(inBlockBegin, inNext, inEnd))
        {
            return false;
        }

        return DoEndBlockCheck((uint)(inNext - inBlockBegin));
    }

    /// <summary>deflate_begin_sequences.</summary>
    private void BeginSequences(DeflateSequence* firstSeq)
    {
        ResetSymbolFrequencies();
        firstSeq->LitrunlenAndLength = 0;
    }

    /// <summary>deflate_choose_literal.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ChooseLiteral(uint literal, bool gatherSplitStats, DeflateSequence* seq)
    {
        _freqs[literal]++;

        if (gatherSplitStats)
        {
            ObserveLiteral((byte)literal);
        }

        seq->LitrunlenAndLength++;
    }

    /// <summary>deflate_choose_match: ends the current sequence with the match and starts the next.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ChooseMatch(uint length, uint offset, bool gatherSplitStats, ref DeflateSequence* seq)
    {
        uint lengthSlot = Unsafe.Add(ref MemoryMarshal.GetReference(LengthSlot), (nint)length);
        uint offsetSlot = GetOffsetSlot(offset);

        _freqs[FirstLenSym + lengthSlot]++;
        _freqs[NumLitlenSyms + offsetSlot]++;
        if (gatherSplitStats)
        {
            ObserveMatch(length);
        }

        seq->LitrunlenAndLength |= length << SeqLengthShift;
        seq->Offset = (ushort)offset;
        seq->OffsetSlot = (ushort)offsetSlot;

        seq++;
        seq->LitrunlenAndLength = 0;
    }

    /// <summary>adjust_max_and_nice_len: shortens the maximum and nice lengths near the end of the input.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AdjustMaxAndNiceLen(ref uint maxLen, ref uint niceLen, nint remaining)
    {
        if (remaining < MaxMatchLen)
        {
            maxLen = (uint)remaining;
            niceLen = Math.Min(niceLen, maxLen);
        }
    }

    /// <summary>
    /// choose_min_match_len: for the greedy and lazy parsers, the fewer distinct literals the data has (the cheaper literals
    /// are), the longer the shortest match worth taking.
    /// </summary>
    private static uint ChooseMinMatchLen(uint numUsedLiterals, uint maxSearchDepth)
    {
        uint minLen;

        if (numUsedLiterals >= (uint)MinLens.Length)
        {
            return 3;
        }

        minLen = MinLens[(int)numUsedLiterals];

        // With a low max_search_depth, long matches may be too hard to find.
        if (maxSearchDepth < 16)
        {
            if (maxSearchDepth < 5)
            {
                minLen = Math.Min(minLen, 4);
            }
            else if (maxSearchDepth < 10)
            {
                minLen = Math.Min(minLen, 5);
            }
            else
            {
                minLen = Math.Min(minLen, 7);
            }
        }

        return minLen;
    }

    /// <summary>calculate_min_match_len: from the distinct literals in the first 4 KiB of the block.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint CalculateMinMatchLen(byte* data, nint dataLen, uint maxSearchDepth)
    {
        byte* used = stackalloc byte[256];
        uint numUsedLiterals = 0;

        // For very short inputs the static code has a good chance of being best, so there is no reason to avoid short
        // matches.
        if (dataLen < 512)
        {
            return MinMatchLen;
        }

        new Span<byte>(used, 256).Clear();
        dataLen = Math.Min(dataLen, 4096);
        for (nint i = 0; i < dataLen; i++)
        {
            used[data[i]] = 1;
        }

        for (int i = 0; i < 256; i++)
        {
            numUsedLiterals += used[i];
        }

        return ChooseMinMatchLen(numUsedLiterals, maxSearchDepth);
    }

    /// <summary>recalculate_min_match_len: from the literals the block actually uses, ignoring the very rare ones.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private uint RecalculateMinMatchLen()
    {
        uint literalFreq = 0;
        uint cutoff;
        uint numUsedLiterals = 0;

        for (int i = 0; i < NumLiterals; i++)
        {
            literalFreq += _freqs[i];
        }

        cutoff = literalFreq >> 10; // Ignore literals used very rarely.

        for (int i = 0; i < NumLiterals; i++)
        {
            if (_freqs[i] > cutoff)
            {
                numUsedLiterals++;
            }
        }

        return ChooseMinMatchLen(numUsedLiterals, _maxSearchDepth);
    }

    /// <summary>choose_max_block_end: the soft maximum, or the input's end when the last block would be too short.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte* ChooseMaxBlockEnd(byte* inBlockBegin, byte* inEnd, nint softMaxLen)
    {
        if (inEnd - inBlockBegin < softMaxLen + MinBlockLength)
        {
            return inEnd;
        }

        return inBlockBegin + softMaxLen;
    }
}
