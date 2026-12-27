// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_compress.c (the near-optimal parser), lib/find_min_cost_path_template.h and lib/x86/find_min_cost_path.h.
// MIT license, Copyright 2016 Eric Biggers, Copyright 2024 Google LLC; see THIRD-PARTY-NOTICES.md.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using static Egami.Compression.DeflateConstants;

namespace Egami.Compression;

public sealed unsafe partial class DeflateCompressor
{
    // The cost model (libdeflate's struct deflate_costs), in units of 1/BIT_COST bits, as one array so it can be copied and
    // compared whole: the literals, then the match lengths 0-258, then the offset slots.
    private const int CostLiteral = 0;
    private const int CostLength = NumLiterals;
    private const int CostOffsetSlot = CostLength + MaxMatchLen + 1;
    private const int CostsSize = CostOffsetSlot + NumOffsetSyms;

    private const int MatchCacheSize = MatchCacheLength + MaxMatchesPerPos + MaxMatchLen - 1;
    private const int CostToEndSize = MaxBlockLength + MaxMatchLen + CostSimdPadding;

    // The binary trees matchfinder and the matches cached for the current block: for each position, its matches by strictly
    // increasing length, then an entry whose length is their number and whose offset is the literal at that position.
    private short* _btMatchfinder;
    private LzMatch* _matchCache;

    // The minimum-cost path search: cost_to_end[i] is the cost from position i to end-of-block, shifted left by
    // PACKED_COST_SHIFT (and so truncated), and optimum_items[i] the first literal or match on that path (a match has its
    // length above OPTIMUM_LEN_SHIFT and its offset in the low 16 bits).
    private uint* _costToEnd;
    private uint* _optimumItems;

    // The current and the saved cost model.
    private uint* _costs;
    private uint* _costsSaved;

    // Match offset → offset slot, in full.
    private byte* _offsetSlotFull;

    // Literal/match statistics of the previous block.
    private uint* _prevObservations;
    private uint _prevNumObservations;

    // Approximate match length frequencies from a greedy parse during matchfinding, for the initial costs.
    private uint* _newMatchLenFreqs;
    private uint* _matchLenFreqs;

    private readonly uint _maxOptimPasses;
    private readonly uint _minImprovementToContinue;
    private readonly uint _minBitsToUseNonfinalPath;
    private readonly uint _maxLenToOptimizeStaticBlock;

    /// <summary>Where the near-optimal parser's arrays lie in the compressor's memory.</summary>
    private struct NearOptimalLayout
    {
        private nint _btMatchfinder, _matchCache, _costToEnd, _optimumItems, _costs, _costsSaved, _offsetSlotFull;
        private nint _prevObservations, _newMatchLenFreqs, _matchLenFreqs;

        public static NearOptimalLayout Reserve(ref nint size)
        {
            NearOptimalLayout l;
            l._btMatchfinder = DeflateCompressor.Reserve(ref size, DeflateBtMatchfinder.Size * sizeof(short));
            l._matchCache = DeflateCompressor.Reserve(ref size, MatchCacheSize * sizeof(LzMatch));
            l._costToEnd = DeflateCompressor.Reserve(ref size, CostToEndSize * sizeof(uint));
            l._optimumItems = DeflateCompressor.Reserve(ref size, MaxBlockLength * sizeof(uint));
            l._costs = DeflateCompressor.Reserve(ref size, CostsSize * sizeof(uint));
            l._costsSaved = DeflateCompressor.Reserve(ref size, CostsSize * sizeof(uint));
            l._offsetSlotFull = DeflateCompressor.Reserve(ref size, MaxMatchOffset + 1);
            l._prevObservations = DeflateCompressor.Reserve(ref size, NumObservationTypes * sizeof(uint));
            l._newMatchLenFreqs = DeflateCompressor.Reserve(ref size, (MaxMatchLen + 1) * sizeof(uint));
            l._matchLenFreqs = DeflateCompressor.Reserve(ref size, (MaxMatchLen + 1) * sizeof(uint));
            return l;
        }

        public readonly void Assign(DeflateCompressor c, byte* @base)
        {
            c._btMatchfinder = (short*)(@base + _btMatchfinder);
            c._matchCache = (LzMatch*)(@base + _matchCache);
            c._costToEnd = (uint*)(@base + _costToEnd);
            c._optimumItems = (uint*)(@base + _optimumItems);
            c._costs = (uint*)(@base + _costs);
            c._costsSaved = (uint*)(@base + _costsSaved);
            c._offsetSlotFull = @base + _offsetSlotFull;
            c._prevObservations = (uint*)(@base + _prevObservations);
            c._newMatchLenFreqs = (uint*)(@base + _newMatchLenFreqs);
            c._matchLenFreqs = (uint*)(@base + _matchLenFreqs);
        }
    }

    /// <summary>
    /// deflate_tally_item_list: follows the minimum-cost path and counts the Huffman symbols it needs, end-of-block included.
    /// </summary>
    private void TallyItemList(uint blockLength)
    {
        nint i = 0;

        do
        {
            uint item = _optimumItems[i];

            if (item < NumLiterals)
            {
                // Literal
                _freqs[item]++;
                i++;
            }
            else
            {
                // Match
                uint length = item >> OptimumLenShift;
                uint offset = item & OptimumOffsetMask;

                _freqs[FirstLenSym + LengthSlot[(int)length]]++;
                _freqs[NumLitlenSyms + _offsetSlotFull[offset]]++;
                i += (nint)length;
            }
        }
        while (i < blockLength);

        // Tally the end-of-block symbol.
        _freqs[EndOfBlock]++;
    }

    /// <summary>deflate_choose_all_literals: the frequencies and codes of the block sent as literals only.</summary>
    private void ChooseAllLiterals(byte* block, uint blockLength)
    {
        ResetSymbolFrequencies();
        for (uint i = 0; i < blockLength; i++)
        {
            _freqs[block[i]]++;
        }

        _freqs[EndOfBlock]++;

        MakeHuffmanCodes(_freqs, _codewords, _lens);
    }

    /// <summary>
    /// deflate_compute_true_cost: the exact cost in bits of sending the symbols counted in the frequencies as a dynamic
    /// Huffman block with the codes already built.
    /// </summary>
    private uint ComputeTrueCost()
    {
        uint cost = 0;
        uint sym;

        PrecomputeHuffmanHeader();

        new Span<byte>(_lens + _precodeNumLitlenSyms, (int)(NumLitlenSyms - _precodeNumLitlenSyms)).Clear();

        cost += 5 + 5 + 4 + (3 * _precodeNumExplicitLens);
        for (sym = 0; sym < NumPrecodeSyms; sym++)
        {
            cost += _precodeFreqs[sym] * (_precodeLens[sym] + (uint)ExtraPrecodeBits[(int)sym]);
        }

        for (sym = 0; sym < FirstLenSym; sym++)
        {
            cost += _freqs[sym] * _lens[sym];
        }

        for (; sym < FirstLenSym + (uint)ExtraLengthBits.Length; sym++)
        {
            cost += _freqs[sym] * (_lens[sym] + (uint)ExtraLengthBits[(int)(sym - FirstLenSym)]);
        }

        for (sym = 0; sym < (uint)ExtraOffsetBits.Length; sym++)
        {
            cost += _freqs[NumLitlenSyms + sym] * (_lens[NumLitlenSyms + sym] + (uint)ExtraOffsetBits[(int)sym]);
        }

        return cost;
    }

    /// <summary>deflate_set_costs_from_codes: the cost model from codeword lengths; unused symbols get the NOSTAT costs.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void SetCostsFromCodes(byte* lens)
    {
        uint i;

        // Literals
        for (i = 0; i < NumLiterals; i++)
        {
            uint bits = lens[i] != 0 ? lens[i] : LiteralNostatBits;

            _costs[CostLiteral + i] = bits * BitCost;
        }

        // Lengths
        for (i = MinMatchLen; i <= MaxMatchLen; i++)
        {
            uint lengthSlot = LengthSlot[(int)i];
            uint litlenSym = FirstLenSym + lengthSlot;
            uint bits = lens[litlenSym] != 0 ? lens[litlenSym] : LengthNostatBits;

            bits += ExtraLengthBits[(int)lengthSlot];
            _costs[CostLength + i] = bits * BitCost;
        }

        // Offset slots
        for (i = 0; i < (uint)OffsetSlotBase.Length; i++)
        {
            uint bits = lens[NumLitlenSyms + i] != 0 ? lens[NumLitlenSyms + i] : OffsetNostatBits;

            bits += ExtraOffsetBits[(int)i];
            _costs[CostOffsetSlot + i] = bits * BitCost;
        }
    }

    /// <summary>
    /// deflate_choose_default_litlen_costs: the default literal and length symbol costs from the number of distinct literals
    /// and a rough match probability from the greedy match statistics.
    /// </summary>
    private void ChooseDefaultLitlenCosts(uint blockLength, out uint litCost, out uint lenSymCost)
    {
        uint numUsedLiterals = 0;
        uint literalFreq = blockLength;
        uint matchFreq = 0;
        uint cutoff;
        uint i;

        // The number of distinct literals in the data, ignoring the very rare ones.
        cutoff = literalFreq >> 11;
        for (i = 0; i < NumLiterals; i++)
        {
            if (_freqs[i] > cutoff)
            {
                numUsedLiterals++;
            }
        }

        if (numUsedLiterals == 0)
        {
            numUsedLiterals = 1;
        }

        // Estimate the relative frequency of literals and matches from the greedy parse's match frequencies, applying the
        // min_len heuristic of the greedy and lazy parsers.
        i = ChooseMinMatchLen(numUsedLiterals, _maxSearchDepth);
        for (; i < MaxMatchLen + 1; i++)
        {
            matchFreq += _matchLenFreqs[i];
            literalFreq -= i * _matchLenFreqs[i];
        }

        if ((int)literalFreq < 0)
        {
            // Shouldn't happen.
            literalFreq = 0;
        }

        if (matchFreq > literalFreq)
        {
            i = 2; // many matches
        }
        else if (matchFreq * 4 > literalFreq)
        {
            i = 1; // neutral
        }
        else
        {
            i = 0; // few matches
        }

        litCost = DefaultLitlenCosts[(int)((i * 258) + numUsedLiterals)];
        lenSymCost = DefaultLitlenCosts[(int)((i * 258) + 257)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DefaultLengthCost(uint len, uint lenSymCost)
    {
        uint slot = LengthSlot[(int)len];
        uint numExtraBits = ExtraLengthBits[(int)slot];

        return lenSymCost + (numExtraBits * BitCost);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DefaultOffsetSlotCost(uint slot)
    {
        uint numExtraBits = ExtraOffsetBits[(int)slot];

        // All offset symbols equally probable: int(-log2(1/30) * BIT_COST).
        uint offsetSymCost = (4 * BitCost) + (907 * BitCost / 1000);

        return offsetSymCost + (numExtraBits * BitCost);
    }

    /// <summary>deflate_set_default_costs: the costs for the first block's first optimization pass.</summary>
    private void SetDefaultCosts(uint litCost, uint lenSymCost)
    {
        uint i;

        // Literals
        for (i = 0; i < NumLiterals; i++)
        {
            _costs[CostLiteral + i] = litCost;
        }

        // Lengths
        for (i = MinMatchLen; i <= MaxMatchLen; i++)
        {
            _costs[CostLength + i] = DefaultLengthCost(i, lenSymCost);
        }

        // Offset slots
        for (i = 0; i < (uint)OffsetSlotBase.Length; i++)
        {
            _costs[CostOffsetSlot + i] = DefaultOffsetSlotCost(i);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AdjustCost(uint* costP, uint defaultCost, int changeAmount)
    {
        if (changeAmount == 0)
        {
            // Block is very similar to previous; prefer previous costs.
            *costP = (defaultCost + (3 * *costP)) / 4;
        }
        else if (changeAmount == 1)
        {
            *costP = (defaultCost + *costP) / 2;
        }
        else if (changeAmount == 2)
        {
            *costP = ((5 * defaultCost) + (3 * *costP)) / 8;
        }
        else
        {
            // Block differs greatly from previous; prefer default costs.
            *costP = ((3 * defaultCost) + *costP) / 4;
        }
    }

    private void AdjustCostsImpl(uint litCost, uint lenSymCost, int changeAmount)
    {
        uint i;

        // Literals
        for (i = 0; i < NumLiterals; i++)
        {
            AdjustCost(&_costs[CostLiteral + i], litCost, changeAmount);
        }

        // Lengths
        for (i = MinMatchLen; i <= MaxMatchLen; i++)
        {
            AdjustCost(&_costs[CostLength + i], DefaultLengthCost(i, lenSymCost), changeAmount);
        }

        // Offset slots
        for (i = 0; i < (uint)OffsetSlotBase.Length; i++)
        {
            AdjustCost(&_costs[CostOffsetSlot + i], DefaultOffsetSlotCost(i), changeAmount);
        }
    }

    /// <summary>
    /// deflate_adjust_costs: mixes the previous block's costs with the defaults, the more of the defaults the more the block
    /// statistics of the two blocks differ.
    /// </summary>
    private void AdjustCosts(uint litCost, uint lenSymCost)
    {
        ulong totalDelta = 0;
        ulong cutoff;

        for (int i = 0; i < NumObservationTypes; i++)
        {
            ulong prev = (ulong)_prevObservations[i] * _numObservations;
            ulong cur = (ulong)_observations[i] * _prevNumObservations;

            totalDelta += prev > cur ? prev - cur : cur - prev;
        }

        cutoff = (ulong)_prevNumObservations * _numObservations * 200 / 512;

        if (totalDelta > 3 * cutoff)
        {
            // Big change in the data; just use the default costs.
            SetDefaultCosts(litCost, lenSymCost);
        }
        else if (4 * totalDelta > 9 * cutoff)
        {
            AdjustCostsImpl(litCost, lenSymCost, 3);
        }
        else if (2 * totalDelta > 3 * cutoff)
        {
            AdjustCostsImpl(litCost, lenSymCost, 2);
        }
        else if (2 * totalDelta > cutoff)
        {
            AdjustCostsImpl(litCost, lenSymCost, 1);
        }
        else
        {
            AdjustCostsImpl(litCost, lenSymCost, 0);
        }
    }

    /// <summary>deflate_set_initial_costs: the cost model to start optimizing a new block with.</summary>
    private void SetInitialCosts(uint blockLength, bool isFirstBlock)
    {
        ChooseDefaultLitlenCosts(blockLength, out uint litCost, out uint lenSymCost);
        if (isFirstBlock)
        {
            SetDefaultCosts(litCost, lenSymCost);
        }
        else
        {
            AdjustCosts(litCost, lenSymCost);
        }
    }

    /// <summary>
    /// deflate_min_packed_cost: the minimum of (lengthCosts[len] + costToEnd[len]) mod 2^32 over startLen ≤ len ≤ maxLen.
    /// The vector versions read up to 7 entries past maxLen and mask them out.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MinPackedCost(uint* lengthCosts, uint* costToEnd, nint startLen, nint maxLen)
    {
        nint len = startLen;

        if (Vector256.IsHardwareAccelerated)
        {
            // 8 lengths at a time, as libdeflate's AVX2 version.
            Vector256<uint> vBest = Vector256.Load(lengthCosts + len) + Vector256.Load(costToEnd + len);
            if (len + 7 >= maxLen)
            {
                // At most 8 lengths: set the lanes past maxLen to all 1s so they are never the minimum.
                vBest |= Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(TailMasks), (nuint)(len + 7 - maxLen));
            }
            else
            {
                // More than 8: full vectors of 8, then an overlapping one ending at maxLen for the last 1-8.
                len += 8;
                while (len + 7 < maxLen)
                {
                    vBest = Vector256.Min(Vector256.Load(lengthCosts + len) + Vector256.Load(costToEnd + len), vBest);
                    len += 8;
                }

                len = maxLen - 7;
                vBest = Vector256.Min(Vector256.Load(lengthCosts + len) + Vector256.Load(costToEnd + len), vBest);
            }

            // The minimum of the 8 lanes.
            Vector128<uint> best128 = Vector128.Min(vBest.GetLower(), vBest.GetUpper());
            best128 = Vector128.Min(best128, Vector128.Shuffle(best128, Vector128.Create(1u, 0, 3, 2)));
            best128 = Vector128.Min(best128, Vector128.Shuffle(best128, Vector128.Create(2u, 3, 0, 1)));
            return best128.ToScalar();
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // The same 4 lengths at a time.
            Vector128<uint> vBest = Vector128.Load(lengthCosts + len) + Vector128.Load(costToEnd + len);
            if (len + 3 >= maxLen)
            {
                vBest |= Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(TailMasks), (nuint)(len + 7 - maxLen));
            }
            else
            {
                len += 4;
                while (len + 3 < maxLen)
                {
                    vBest = Vector128.Min(Vector128.Load(lengthCosts + len) + Vector128.Load(costToEnd + len), vBest);
                    len += 4;
                }

                len = maxLen - 3;
                vBest = Vector128.Min(Vector128.Load(lengthCosts + len) + Vector128.Load(costToEnd + len), vBest);
            }

            vBest = Vector128.Min(vBest, Vector128.Shuffle(vBest, Vector128.Create(1u, 0, 3, 2)));
            vBest = Vector128.Min(vBest, Vector128.Shuffle(vBest, Vector128.Create(2u, 3, 0, 1)));
            return vBest.ToScalar();
        }

        uint best = lengthCosts[len] + costToEnd[len];

        while (++len <= maxLen)
        {
            uint cost = lengthCosts[len] + costToEnd[len];

            best = Math.Min(best, cost);
        }

        return best;
    }

    /// <summary>The lane masks of <see cref="MinPackedCost"/>: 8 zeroes, then 7 all-ones.</summary>
    private static ReadOnlySpan<uint> TailMasks =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue,
        uint.MaxValue,
    ];

    /// <summary>
    /// The core of deflate_find_min_cost_path (find_min_cost_path_template.h): for each position from the block's end back to
    /// its start, the cheapest literal or match to reach end-of-block, into optimum_items and cost_to_end.
    /// </summary>
    /// <remarks>
    /// Costs and lengths are packed: length_costs[len] holds (cost of len) &lt;&lt; 9 | len and cost_to_end[i] holds the
    /// cost from i &lt;&lt; 9, so their sum's minimum over the lengths of a match gives the best cost and its length at
    /// once. The 23 bits left for the cost are kept enough by working relative to a base cost that is raised (rebased)
    /// whenever the relative cost reaches REBASE_THRESHOLD; the base is folded into length_costs, so cost_to_end needn't
    /// change. See libdeflate's find_min_cost_path_template.h for the proof that nothing wraps.
    /// </remarks>
    private uint FindMinCostPathCore(uint blockLength, LzMatch* cachePtr)
    {
        uint bestCostToEnd = 0; // relative to baseCost
        uint baseCost = 0;
        uint* lengthCosts = stackalloc uint[MaxMatchLen + 1 + CostSimdPadding];
        nint i;
        uint* costs = _costs;
        uint* costToEnd = _costToEnd;
        uint* optimumItems = _optimumItems;
        byte* offsetSlotFull = _offsetSlotFull;

        // length_costs from the length costs.
        for (i = MinMatchLen; i <= MaxMatchLen; i++)
        {
            lengthCosts[i] = (costs[CostLength + i] << PackedCostShift) | (uint)i;
        }

        // Padding entries for the vector loads; their lanes are masked out.
        for (; i < MaxMatchLen + 1 + CostSimdPadding; i++)
        {
            lengthCosts[i] = 0;
        }

        lengthCosts[0] = lengthCosts[1] = lengthCosts[2] = 0;

        // For each position from the end back to 0, the cheapest way to end-of-block.
        i = (nint)blockLength;
        do
        {
            uint numMatches;
            uint literal;
            uint bestItem;

            cachePtr--;

            numMatches = cachePtr->Length;
            literal = cachePtr->Offset;

            // A literal is always possible.
            bestCostToEnd += costs[CostLiteral + literal];
            bestItem = literal;

            i--;

            // Also consider the matches, by strictly increasing length, at cachePtr - numMatches: every length available,
            // truncated ones included, but each only at the smallest offset that has it.
            if (numMatches != 0)
            {
                LzMatch* match = cachePtr - numMatches;
                nint len = MinMatchLen;

                do
                {
                    nint matchLen = match->Length;
                    uint offset = match->Offset;
                    byte offsetSlot;
                    uint packedBest;
                    uint matchCost; // relative to baseCost

                    // The matches at offset with lengths len through matchLen.
                    offsetSlot = offsetSlotFull[offset];
                    packedBest = MinPackedCost(lengthCosts, &costToEnd[i], len, matchLen);
                    matchCost = costs[CostOffsetSlot + offsetSlot] + (packedBest >> PackedCostShift);
                    if (matchCost < bestCostToEnd)
                    {
                        bestCostToEnd = matchCost;

                        // Shifting left by OPTIMUM_LEN_SHIFT drops the cost bits.
                        bestItem = (packedBest << OptimumLenShift) | offset;
                    }

                    len = matchLen + 1;
                }
                while (++match != cachePtr);

                cachePtr -= numMatches;
            }

            // The absolute cost shifted left by PACKED_COST_SHIFT, truncated to its low 23 bits.
            costToEnd[i] = (bestCostToEnd + baseCost) << PackedCostShift;
            optimumItems[i] = bestItem;

            // Raise the base cost when the relative cost reaches REBASE_THRESHOLD.
            if (bestCostToEnd >= RebaseThreshold)
            {
                uint delta = bestCostToEnd - RebaseMargin;

                bestCostToEnd = RebaseMargin;
                baseCost += delta;
                delta <<= PackedCostShift;
                for (nint len = MinMatchLen; len <= MaxMatchLen; len++)
                {
                    lengthCosts[len] -= delta;
                }
            }
        }
        while (i != 0);

        // The absolute cost of the entire block.
        return bestCostToEnd + baseCost;
    }

    /// <summary>
    /// deflate_find_min_cost_path: the minimum-cost path through the block's literal and match choices for the current cost
    /// model, then the frequencies and Huffman codes for it. Returns the path's cost in 1/BIT_COST bits by the cost model,
    /// end-of-block not counted.
    /// </summary>
    private uint FindMinCostPath(uint blockLength, LzMatch* cachePtr)
    {
        uint cost = FindMinCostPathCore(blockLength, cachePtr);
        ResetSymbolFrequencies();
        TallyItemList(blockLength);
        MakeHuffmanCodes(_freqs, _codewords, _lens);
        return cost;
    }

    /// <summary>
    /// deflate_optimize_and_flush_block: chooses the block's literals and matches by minimum-cost path searches, the first
    /// with the initial costs and each later one with the previous pass's codeword lengths as costs, also considers literals
    /// only and (for short blocks) the best static block, then writes the block. Returns whether only literals were best.
    /// </summary>
    private void OptimizeAndFlushBlock(OutputBitstream* os, byte* blockBegin, uint blockLength, LzMatch* cachePtr,
        bool isFirstBlock, bool isFinalBlock, out bool usedOnlyLiterals)
    {
        uint numPassesRemaining = _maxOptimPasses;
        uint bestTrueCost = uint.MaxValue;
        uint trueCost;
        uint onlyLitsCost;
        uint staticCost = uint.MaxValue;
        DeflateSequence seq_;
        DeflateSequence* seq = null;
        uint i;

        // On some data, literals only end up better than the iterative optimization, so consider them.
        ChooseAllLiterals(blockBegin, blockLength);
        onlyLitsCost = ComputeTrueCost();

        // The initial costs for this block, before the static block check below overwrites the frequencies, so the byte
        // frequencies of ChooseAllLiterals are reused.
        SetInitialCosts(blockLength, isFirstBlock);

        // cost_to_end is 0 at end-of-block.
        _costToEnd[blockLength] = 0;

        // Sentinels past blockLength, so matches running past it are never chosen, and the COST_SIMD_PADDING entries.
        for (i = blockLength + 1; i < blockLength + MaxMatchLen + CostSimdPadding; i++)
        {
            _costToEnd[i] = (RebaseThreshold / 2) << PackedCostShift;
        }

        // A static block is sometimes cheapest, mostly for small blocks; for those, find the best static block's cost.
        if (blockLength <= _maxLenToOptimizeStaticBlock)
        {
            // Save the costs temporarily.
            Buffer.MemoryCopy(_costs, _costsSaved, CostsSize * sizeof(uint), CostsSize * sizeof(uint));

            SetCostsFromCodes(_staticLens);
            staticCost = FindMinCostPath(blockLength, cachePtr) / BitCost;
            staticCost += 7; // for the end-of-block symbol

            // Restore the costs.
            Buffer.MemoryCopy(_costsSaved, _costs, CostsSize * sizeof(uint), CostsSize * sizeof(uint));
        }

        do
        {
            // Find this pass's minimum-cost path, with its frequencies and codes.
            FindMinCostPath(blockLength, cachePtr);

            // The exact cost in bits with the new codes, more accurate than the cost model's.
            trueCost = ComputeTrueCost();

            // If the cost didn't improve much, more passes probably won't help.
            if (trueCost + _minImprovementToContinue > bestTrueCost)
            {
                break;
            }

            bestTrueCost = trueCost;

            // Save the cost model that gave bestTrueCost.
            Buffer.MemoryCopy(_costs, _costsSaved, CostsSize * sizeof(uint), CostsSize * sizeof(uint));

            // Update the cost model from the codes; worthwhile even on the last pass, as the next block may start from it.
            SetCostsFromCodes(_lens);
        }
        while (--numPassesRemaining != 0 &&
               !new ReadOnlySpan<uint>(_costs, CostsSize).SequenceEqual(new ReadOnlySpan<uint>(_costsSaved, CostsSize)));

        usedOnlyLiterals = false;
        if (Math.Min(onlyLitsCost, staticCost) < bestTrueCost)
        {
            if (onlyLitsCost < staticCost)
            {
                // Literals only ended up best.
                ChooseAllLiterals(blockBegin, blockLength);
                SetCostsFromCodes(_lens);
                seq_.LitrunlenAndLength = blockLength;
                seq_.Offset = 0;
                seq_.OffsetSlot = 0;
                seq = &seq_;
                usedOnlyLiterals = true;
            }
            else
            {
                // A static block ended up best.
                SetCostsFromCodes(_staticLens);
                FindMinCostPath(blockLength, cachePtr);
            }
        }
        else if (trueCost >= bestTrueCost + _minBitsToUseNonfinalPath)
        {
            // The best path came from a non-final pass: recover it.
            Buffer.MemoryCopy(_costsSaved, _costs, CostsSize * sizeof(uint), CostsSize * sizeof(uint));
            FindMinCostPath(blockLength, cachePtr);
            SetCostsFromCodes(_lens);
        }

        FlushBlock(os, blockBegin, blockLength, seq, isFinalBlock);
    }

    private void NearOptimalInitStats()
    {
        InitBlockSplitStats();
        new Span<uint>(_newMatchLenFreqs, MaxMatchLen + 1).Clear();
        new Span<uint>(_matchLenFreqs, MaxMatchLen + 1).Clear();
    }

    private void NearOptimalMergeStats()
    {
        MergeNewObservations();
        for (int i = 0; i < MaxMatchLen + 1; i++)
        {
            _matchLenFreqs[i] += _newMatchLenFreqs[i];
            _newMatchLenFreqs[i] = 0;
        }
    }

    /// <summary>deflate_near_optimal_save_stats: the previous block's statistics, for <see cref="AdjustCosts"/>.</summary>
    private void NearOptimalSaveStats()
    {
        for (int i = 0; i < NumObservationTypes; i++)
        {
            _prevObservations[i] = _observations[i];
        }

        _prevNumObservations = _numObservations;
    }

    private void NearOptimalClearOldStats()
    {
        for (int i = 0; i < NumObservationTypes; i++)
        {
            _observations[i] = 0;
        }

        _numObservations = 0;
        new Span<uint>(_matchLenFreqs, MaxMatchLen + 1).Clear();
    }

    /// <summary>
    /// deflate_compress_near_optimal, levels 10-12: caches the matches at every position of a block with the binary trees
    /// matchfinder, then finds each block's minimum-cost representation for a cost model refined over several passes.
    /// </summary>
    private static void CompressNearOptimal(DeflateCompressor c, byte* @in, nint inNbytes, OutputBitstream* os)
    {
        byte* inNext = @in;
        byte* inBlockBegin = inNext;
        byte* inEnd = inNext + inNbytes;
        byte* inCurBase = inNext;
        byte* inNextSlide = inNext + Math.Min(inEnd - inNext, DeflateMatchfinder.WindowSize);
        uint maxLen = MaxMatchLen;
        uint niceLen = Math.Min(c._niceMatchLength, maxLen);
        LzMatch* cachePtr = c._matchCache;
        ulong nextHashesStorage = 0;
        uint* nextHashes = (uint*)&nextHashesStorage;
        bool prevBlockUsedOnlyLiterals = false;
        short* mf = c._btMatchfinder;
        uint maxSearchDepth = c._maxSearchDepth;

        DeflateBtMatchfinder.Init(mf);
        c.NearOptimalInitStats();

        byte* chunkStart = @in;
        bool isFinalChunk = c._finalChunk;
        if (c._historyLength != 0)
        {
            LoadHistoryBt(c, mf, ref inCurBase, ref inNextSlide, ref inNext, inEnd, c._historyLength, ref maxLen, ref niceLen,
                nextHashes);
            inBlockBegin = inNext;

            // The first block takes the default costs, not ones adjusted from what the compressor saw before.
            if (c._independent)
            {
                chunkStart = inNext;
            }
        }

        do
        {
            // Starting a new DEFLATE block
            byte* inMaxBlockEnd = ChooseMaxBlockEnd(inBlockBegin, inEnd, SoftMaxBlockLength);
            byte* prevEndBlockCheck = null;
            bool changeDetected = false;
            byte* nextObservation = inNext;
            uint minLen;

            // The minimum match length heuristic improves the statistics gathered during matchfinding (the parse itself
            // doesn't use it). If literals only were best on the previous block, gather literal statistics only.
            if (prevBlockUsedOnlyLiterals)
            {
                minLen = MaxMatchLen + 1;
            }
            else
            {
                minLen = CalculateMinMatchLen(inBlockBegin, (nint)(inMaxBlockEnd - inBlockBegin), maxSearchDepth);
            }

            // Find matches until the block ends: at the maximum block length, when the match cache may overflow, or when the
            // block split heuristic says so.
            while (true)
            {
                LzMatch* matches;
                uint bestLen;
                nint remaining = (nint)(inEnd - inNext);

                // Slide the window forward if needed.
                if (inNext == inNextSlide)
                {
                    DeflateBtMatchfinder.SlideWindow(mf);
                    inCurBase = inNext;
                    inNextSlide = inNext + Math.Min(remaining, DeflateMatchfinder.WindowSize);
                }

                // Find and cache the matches at the current position.
                matches = cachePtr;
                bestLen = 0;
                AdjustMaxAndNiceLen(ref maxLen, ref niceLen, remaining);
                if (maxLen >= DeflateBtMatchfinder.RequiredNBytes)
                {
                    cachePtr = DeflateBtMatchfinder.GetMatches(mf, inCurBase, (nint)(inNext - inCurBase), maxLen, niceLen,
                        maxSearchDepth, nextHashes, matches);
                    if (cachePtr > matches)
                    {
                        bestLen = cachePtr[-1].Length;
                    }
                }

                if (inNext >= nextObservation)
                {
                    if (bestLen >= minLen)
                    {
                        c.ObserveMatch(bestLen);
                        nextObservation = inNext + bestLen;
                        c._newMatchLenFreqs[bestLen]++;
                    }
                    else
                    {
                        c.ObserveLiteral(*inNext);
                        nextObservation = inNext + 1;
                    }
                }

                cachePtr->Length = (ushort)(cachePtr - matches);
                cachePtr->Offset = *inNext;
                inNext++;
                cachePtr++;

                // After a very long match, cache no matches for the bytes it covers: this avoids degenerate behavior on
                // highly redundant data and hardly costs compression.
                if (bestLen >= MinMatchLen && bestLen >= niceLen)
                {
                    --bestLen;
                    do
                    {
                        remaining = (nint)(inEnd - inNext);
                        if (inNext == inNextSlide)
                        {
                            DeflateBtMatchfinder.SlideWindow(mf);
                            inCurBase = inNext;
                            inNextSlide = inNext + Math.Min(remaining, DeflateMatchfinder.WindowSize);
                        }

                        AdjustMaxAndNiceLen(ref maxLen, ref niceLen, remaining);
                        if (maxLen >= DeflateBtMatchfinder.RequiredNBytes)
                        {
                            DeflateBtMatchfinder.SkipByte(mf, inCurBase, (nint)(inNext - inCurBase), niceLen, maxSearchDepth,
                                nextHashes);
                        }

                        cachePtr->Length = 0;
                        cachePtr->Offset = *inNext;
                        inNext++;
                        cachePtr++;
                    }
                    while (--bestLen != 0);
                }

                // Maximum block length or end of input reached?
                if (inNext >= inMaxBlockEnd)
                {
                    break;
                }

                // Match cache overflowed?
                if (cachePtr >= &c._matchCache[MatchCacheLength])
                {
                    break;
                }

                // Not ready to try to end the block (again)?
                if (!c.ReadyToCheckBlock(inBlockBegin, inNext, inEnd))
                {
                    continue;
                }

                // Check if it would be worthwhile to end the block.
                if (c.DoEndBlockCheck((uint)(inNext - inBlockBegin)))
                {
                    changeDetected = true;
                    break;
                }

                // Ending the block doesn't seem worthwhile here.
                c.NearOptimalMergeStats();
                prevEndBlockCheck = inNext;
            }

            // All the matches of the block are cached. Choose the block's precise end and its items, then flush it.
            if (changeDetected && prevEndBlockCheck != null)
            {
                // The block ends because a recent chunk differs from the rest. Rather than include that chunk, rewind to
                // just before it and end the block there; the matches and statistics already gathered start the next block.
                LzMatch* origCachePtr = cachePtr;
                byte* inBlockEnd = prevEndBlockCheck;
                uint blockLength = (uint)(inBlockEnd - inBlockBegin);
                bool isFirst = inBlockBegin == chunkStart;
                bool isFinal = false;
                uint numBytesToRewind = (uint)(inNext - inBlockEnd);
                nint cacheLenRewound;

                // Rewind the match cache.
                do
                {
                    cachePtr--;
                    cachePtr -= cachePtr->Length;
                }
                while (--numBytesToRewind != 0);

                cacheLenRewound = (nint)(origCachePtr - cachePtr);

                c.OptimizeAndFlushBlock(os, inBlockBegin, blockLength, cachePtr, isFirst, isFinal,
                    out prevBlockUsedOnlyLiterals);
                Buffer.MemoryCopy(cachePtr, c._matchCache, cacheLenRewound * sizeof(LzMatch), cacheLenRewound * sizeof(LzMatch));
                cachePtr = &c._matchCache[cacheLenRewound];
                c.NearOptimalSaveStats();

                // Clear the just-flushed block's statistics, keeping those of the start of the next block.
                c.NearOptimalClearOldStats();
                inBlockBegin = inBlockEnd;
            }
            else
            {
                // The block ends for another reason: end it at the current position, without rewinding.
                uint blockLength = (uint)(inNext - inBlockBegin);
                bool isFirst = inBlockBegin == chunkStart;
                bool isFinal = inNext == inEnd && isFinalChunk;

                c.NearOptimalMergeStats();
                c.OptimizeAndFlushBlock(os, inBlockBegin, blockLength, cachePtr, isFirst, isFinal,
                    out prevBlockUsedOnlyLiterals);
                cachePtr = &c._matchCache[0];
                c.NearOptimalSaveStats();
                c.NearOptimalInitStats();
                inBlockBegin = inNext;
            }
        }
        while (inNext != inEnd && !os->Overflow);
    }

    /// <summary>deflate_init_offset_slot_full.</summary>
    private void InitOffsetSlotFull()
    {
        for (uint offsetSlot = 0; offsetSlot < (uint)OffsetSlotBase.Length; offsetSlot++)
        {
            uint offset = OffsetSlotBase[(int)offsetSlot];
            uint offsetEnd = offset + (1u << ExtraOffsetBits[(int)offsetSlot]);
            do
            {
                _offsetSlotFull[offset] = (byte)offsetSlot;
            }
            while (++offset != offsetEnd);
        }
    }

    /// <summary>deflate_init_near_optimal_compressor. The costs start zeroed, unused entries included, so they compare whole.</summary>
    private void InitNearOptimalCompressor()
    {
        _impl = &CompressNearOptimal;
        InitOffsetSlotFull();
        new Span<uint>(_costs, CostsSize).Clear();
    }
}
