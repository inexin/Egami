// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/deflate_constants.h and the tables and parameters at the top of lib/deflate_compress.c. MIT license, Copyright 2016
// Eric Biggers; see THIRD-PARTY-NOTICES.md.

namespace Egami.Compression;

/// <summary>The constants of RFC 1951 and the build-time parameters of libdeflate's compressor, unchanged.</summary>
internal static class DeflateConstants
{
    // lib/deflate_constants.h
    public const int BlockTypeUncompressed = 0;
    public const int BlockTypeStaticHuffman = 1;
    public const int BlockTypeDynamicHuffman = 2;
    public const int MinMatchLen = 3;
    public const int MaxMatchLen = 258;
    public const int MaxMatchOffset = 32768;
    public const int WindowOrder = 15;
    public const int NumPrecodeSyms = 19;
    public const int NumLitlenSyms = 288;
    public const int NumOffsetSyms = 32;
    public const int MaxNumSyms = 288;
    public const int NumLiterals = 256;
    public const int EndOfBlock = 256;
    public const int FirstLenSym = 257;
    public const int MaxPreCodewordLen = 7;
    public const int MaxLitlenCodewordLen = 15;
    public const int MaxOffsetCodewordLen = 15;
    public const int MaxCodewordLen = 15;
    public const int MaxExtraLengthBits = 5;
    public const int MaxExtraOffsetBits = 13;

    // The parameters at the top of lib/deflate_compress.c.
    public const int MinBlockLength = 5000;
    public const int SoftMaxBlockLength = 300000;
    public const int SeqStoreLength = 50000;
    public const int FastSoftMaxBlockLength = 65535;
    public const int FastSeqStoreLength = 8192;

    /// <summary>libdeflate limits litlen codewords to 14 bits so 4 literals fit in the 63-bit bit buffer at once.</summary>
    public const int MaxLitlenCodewordLenUsed = 14;

    public const uint BitCost = 16;
    public const uint LiteralNostatBits = 13;
    public const uint LengthNostatBits = 13;
    public const uint OffsetNostatBits = 10;
    public const int MatchCacheLength = SoftMaxBlockLength * 5;
    public const int OptimumLenShift = 23;
    public const uint OptimumOffsetMask = 0xffff;
    public const int PackedCostShift = 9;
    public const uint PackedCostLenMask = (1u << PackedCostShift) - 1;
    public const uint MaxLiteralCost = BitCost * 14; // MAX3(MAX_LITLEN_CODEWORD_LEN, LITERAL_NOSTAT_BITS, 10)
    public const uint MaxLengthCost = BitCost * (MaxExtraLengthBits + 14);
    public const uint MaxMatchSpanCost = MaxMatchLen * MaxLiteralCost;
    public const uint RebaseThreshold = 1u << (32 - PackedCostShift - 1);
    public const uint RebaseMargin = 1u << 17;
    public const int CostSimdPadding = 7;
    public const int MaxMatchesPerPos = MaxMatchLen - MinMatchLen + 1;

    /// <summary>MAX(SOFT_MAX_BLOCK_LENGTH + MIN_BLOCK_LENGTH - 1, SOFT_MAX_BLOCK_LENGTH + 1 + DEFLATE_MAX_MATCH_LEN).</summary>
    public const int MaxBlockLength = SoftMaxBlockLength + MinBlockLength - 1;

    public const int SeqLengthShift = 23;
    public const uint SeqLitrunlenMask = (1u << SeqLengthShift) - 1;

    public const int NumLiteralObservationTypes = 8;
    public const int NumMatchObservationTypes = 2;
    public const int NumObservationTypes = NumLiteralObservationTypes + NumMatchObservationTypes;
    public const int NumObservationsPerBlockCheck = 512;

    public const int NumSymbolBits = 10;
    public const uint SymbolMask = (1u << NumSymbolBits) - 1;
    public const uint FreqMask = ~SymbolMask;

    /// <summary>Length slot → length slot base value.</summary>
    public static ReadOnlySpan<uint> LengthSlotBase =>
    [
        3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258,
    ];

    /// <summary>Length slot → number of extra length bits.</summary>
    public static ReadOnlySpan<byte> ExtraLengthBits =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0,
    ];

    /// <summary>Offset slot → offset slot base value.</summary>
    public static ReadOnlySpan<uint> OffsetSlotBase =>
    [
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145,
        8193, 12289, 16385, 24577,
    ];

    /// <summary>Offset slot → number of extra offset bits.</summary>
    public static ReadOnlySpan<byte> ExtraOffsetBits =>
    [
        0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13,
    ];

    /// <summary>Length → length slot.</summary>
    public static ReadOnlySpan<byte> LengthSlot =>
    [
        0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 12, 12, 13, 13, 13, 13, 14, 14, 14, 14, 15, 15,
        15, 15, 16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 17, 17, 17, 17, 17, 17, 18, 18, 18, 18, 18, 18, 18, 18, 19, 19, 19,
        19, 19, 19, 19, 19, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 20, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 22, 23, 23, 23, 23, 23,
        23, 23, 23, 23, 23, 23, 23, 23, 23, 23, 23, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24,
        24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 24, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25,
        25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 25, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26,
        26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 26, 27, 27, 27, 27, 27, 27, 27, 27, 27,
        27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 27, 28,
    ];

    /// <summary>'offset - 1 → offset slot' for offset ≤ 256 (libdeflate's deflate_offset_slot).</summary>
    public static ReadOnlySpan<byte> OffsetSlot =>
    [
        0, 1, 2, 3, 4, 4, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8, 8, 9, 9, 9, 9, 9, 9, 9, 9,
        10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11,
        12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12,
        13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
    ];

    /// <summary>The order in which precode codeword lengths are stored (RFC 1951, section 3.2.7).</summary>
    public static ReadOnlySpan<byte> PrecodeLensPermutation => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>Precode symbol → number of extra bits.</summary>
    public static ReadOnlySpan<byte> ExtraPrecodeBits => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 7];

    /// <summary>Number of distinct used literals → minimum match length for the greedy and lazy parsers.</summary>
    public static ReadOnlySpan<byte> MinLens =>
    [
        9, 9, 9, 9, 9, 9, 8, 8, 7, 7, 6, 6, 6, 6, 6, 6,
        5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
    ];

    /// <summary>
    /// libdeflate's default_litlen_costs (generated by its scripts/gen_default_litlen_costs.py): for a match probability of
    /// 0.25, 0.5 and 0.75, the literal cost by number of distinct used literals (0-256) followed by the length symbol cost.
    /// </summary>
    public static ReadOnlySpan<byte> DefaultLitlenCosts =>
    [
        6, 6, 22, 32, 38, 43, 48, 51, 54, 57, 59, 61, 64, 65, 67, 69, 70, 72, 73, 74, 75, 76, 77, 79, 80, 80, 81, 82, 83,
        84, 85, 85, 86, 87, 88, 88, 89, 89, 90, 91, 91, 92, 92, 93, 93, 94, 95, 95, 96, 96, 96, 97, 97, 98, 98, 99, 99, 99,
        100, 100, 101, 101, 101, 102, 102, 102, 103, 103, 104, 104, 104, 105, 105, 105, 105, 106, 106, 106, 107, 107, 107,
        108, 108, 108, 108, 109, 109, 109, 109, 110, 110, 110, 111, 111, 111, 111, 112, 112, 112, 112, 112, 113, 113, 113,
        113, 114, 114, 114, 114, 114, 115, 115, 115, 115, 115, 116, 116, 116, 116, 116, 117, 117, 117, 117, 117, 118, 118,
        118, 118, 118, 118, 119, 119, 119, 119, 119, 120, 120, 120, 120, 120, 120, 121, 121, 121, 121, 121, 121, 121, 122,
        122, 122, 122, 122, 122, 123, 123, 123, 123, 123, 123, 123, 124, 124, 124, 124, 124, 124, 124, 125, 125, 125, 125,
        125, 125, 125, 125, 126, 126, 126, 126, 126, 126, 126, 127, 127, 127, 127, 127, 127, 127, 127, 128, 128, 128, 128,
        128, 128, 128, 128, 128, 129, 129, 129, 129, 129, 129, 129, 129, 129, 130, 130, 130, 130, 130, 130, 130, 130, 130,
        131, 131, 131, 131, 131, 131, 131, 131, 131, 131, 132, 132, 132, 132, 132, 132, 132, 132, 132, 132, 133, 133, 133,
        133, 133, 133, 133, 133, 133, 133, 134, 134, 134, 134, 134, 134, 134, 134, 109, 16, 16, 32, 41, 48, 53, 57, 60, 64,
        66, 69, 71, 73, 75, 76, 78, 80, 81, 82, 83, 85, 86, 87, 88, 89, 90, 91, 92, 92, 93, 94, 95, 96, 96, 97, 98, 98, 99,
        99, 100, 101, 101, 102, 102, 103, 103, 104, 104, 105, 105, 106, 106, 107, 107, 108, 108, 108, 109, 109, 110, 110,
        110, 111, 111, 112, 112, 112, 113, 113, 113, 114, 114, 114, 115, 115, 115, 115, 116, 116, 116, 117, 117, 117, 118,
        118, 118, 118, 119, 119, 119, 119, 120, 120, 120, 120, 121, 121, 121, 121, 122, 122, 122, 122, 122, 123, 123, 123,
        123, 124, 124, 124, 124, 124, 125, 125, 125, 125, 125, 126, 126, 126, 126, 126, 127, 127, 127, 127, 127, 128, 128,
        128, 128, 128, 128, 129, 129, 129, 129, 129, 129, 130, 130, 130, 130, 130, 130, 131, 131, 131, 131, 131, 131, 131,
        132, 132, 132, 132, 132, 132, 133, 133, 133, 133, 133, 133, 133, 134, 134, 134, 134, 134, 134, 134, 134, 135, 135,
        135, 135, 135, 135, 135, 135, 136, 136, 136, 136, 136, 136, 136, 136, 137, 137, 137, 137, 137, 137, 137, 137, 138,
        138, 138, 138, 138, 138, 138, 138, 138, 139, 139, 139, 139, 139, 139, 139, 139, 139, 140, 140, 140, 140, 140, 140,
        140, 140, 140, 141, 141, 141, 141, 141, 141, 141, 141, 141, 141, 142, 142, 142, 142, 142, 142, 142, 142, 142, 142,
        142, 143, 143, 143, 143, 143, 143, 143, 143, 143, 143, 144, 93, 32, 32, 48, 57, 64, 69, 73, 76, 80, 82, 85, 87, 89,
        91, 92, 94, 96, 97, 98, 99, 101, 102, 103, 104, 105, 106, 107, 108, 108, 109, 110, 111, 112, 112, 113, 114, 114,
        115, 115, 116, 117, 117, 118, 118, 119, 119, 120, 120, 121, 121, 122, 122, 123, 123, 124, 124, 124, 125, 125, 126,
        126, 126, 127, 127, 128, 128, 128, 129, 129, 129, 130, 130, 130, 131, 131, 131, 131, 132, 132, 132, 133, 133, 133,
        134, 134, 134, 134, 135, 135, 135, 135, 136, 136, 136, 136, 137, 137, 137, 137, 138, 138, 138, 138, 138, 139, 139,
        139, 139, 140, 140, 140, 140, 140, 141, 141, 141, 141, 141, 142, 142, 142, 142, 142, 143, 143, 143, 143, 143, 144,
        144, 144, 144, 144, 144, 145, 145, 145, 145, 145, 145, 146, 146, 146, 146, 146, 146, 147, 147, 147, 147, 147, 147,
        147, 148, 148, 148, 148, 148, 148, 149, 149, 149, 149, 149, 149, 149, 150, 150, 150, 150, 150, 150, 150, 150, 151,
        151, 151, 151, 151, 151, 151, 151, 152, 152, 152, 152, 152, 152, 152, 152, 153, 153, 153, 153, 153, 153, 153, 153,
        154, 154, 154, 154, 154, 154, 154, 154, 154, 155, 155, 155, 155, 155, 155, 155, 155, 155, 156, 156, 156, 156, 156,
        156, 156, 156, 156, 157, 157, 157, 157, 157, 157, 157, 157, 157, 157, 158, 158, 158, 158, 158, 158, 158, 158, 158,
        158, 158, 159, 159, 159, 159, 159, 159, 159, 159, 159, 159, 160, 84,
    ];
}

/// <summary>
/// A run of literals followed by a match or end-of-block (libdeflate's struct deflate_sequence): bits 0-22 hold the number of
/// literals, bits 23-31 the length of the following match, or 0 for the last run of the block.
/// </summary>
internal struct DeflateSequence
{
    public uint LitrunlenAndLength;
    public ushort Offset;
    public ushort OffsetSlot;
}

/// <summary>A match found by the binary tree matchfinder (libdeflate's struct lz_match).</summary>
internal struct LzMatch
{
    public ushort Length;
    public ushort Offset;
}
