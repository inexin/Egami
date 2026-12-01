namespace Egami.Barcodes.Matrix;

/// <summary>
/// MicroPDF417's tables (ISO/IEC 24728), transcribed through zint's backend (zint 2.16.0, BSD-3, <c>backend/pdf417_tabs.h</c> and
/// <c>backend/pdf417.c</c>): the 34 sizes, the row address patterns each size starts with, the patterns themselves, and the size
/// zint picks for a number of codewords.
/// </summary>
internal static class MicroPdf417Tables
{
    /// <summary>The 34 sizes (ISO/IEC 24728 Table 1): data columns, rows and error correction codewords.</summary>
    public static ReadOnlySpan<byte> Sizes =>
    [
        1, 11, 7, 1, 14, 7, 1, 17, 7, 1, 20, 8,
        1, 24, 8, 1, 28, 8, 2, 8, 8, 2, 11, 9,
        2, 14, 9, 2, 17, 10, 2, 20, 11, 2, 23, 13,
        2, 26, 15, 3, 6, 12, 3, 8, 14, 3, 10, 16,
        3, 12, 18, 3, 15, 21, 3, 20, 26, 3, 26, 32,
        3, 32, 38, 3, 38, 44, 3, 44, 50, 4, 4, 8,
        4, 6, 12, 4, 8, 14, 4, 10, 16, 4, 12, 18,
        4, 15, 21, 4, 20, 26, 4, 26, 32, 4, 32, 38,
        4, 38, 44, 4, 44, 50,
    ];

    /// <summary>
    /// For each size, the first row's left, centre and right row address pattern (1 to 52) and cluster index (0, 1 or 2 for
    /// clusters 0, 3 and 6) (ISO/IEC 24728 Tables 10, 11 and 12); each goes up by one a row, wrapping at 52 and 3.
    /// </summary>
    public static ReadOnlySpan<byte> RowStarts =>
    [
        1, 0, 9, 0, 8, 0, 8, 1, 36, 0, 36, 2,
        19, 0, 19, 0, 9, 0, 17, 2, 25, 0, 33, 0,
        1, 0, 1, 0, 1, 0, 9, 0, 8, 0, 8, 1,
        36, 0, 36, 2, 19, 0, 19, 0, 9, 0, 17, 2,
        27, 0, 35, 2, 1, 1, 1, 0, 7, 7, 7, 0,
        15, 15, 15, 2, 25, 25, 25, 0, 37, 37, 37, 0,
        1, 17, 33, 0, 1, 9, 17, 0, 21, 29, 37, 2,
        15, 31, 47, 2, 1, 25, 49, 0, 47, 19, 43, 1,
        1, 1, 1, 0, 7, 7, 7, 0, 15, 15, 15, 2,
        25, 25, 25, 0, 37, 37, 37, 0, 1, 17, 33, 0,
        1, 9, 17, 0, 21, 29, 37, 2, 15, 31, 47, 2,
        1, 25, 49, 0,
    ];

    /// <summary>The left and right row address patterns 1 to 52, 10 modules each, dark first (ISO/IEC 24728 Table 2).</summary>
    public static ReadOnlySpan<ushort> SidePatterns =>
    [
        0x322, 0x3A2, 0x3B2, 0x332, 0x372, 0x37A, 0x33A, 0x3BA, 0x39A, 0x3DA,
        0x3CA, 0x38A, 0x30A, 0x31A, 0x312, 0x392, 0x3D2, 0x3D6, 0x3D4, 0x394,
        0x3B4, 0x3A4, 0x3A6, 0x3AE, 0x3AC, 0x3A8, 0x328, 0x32C, 0x32E, 0x326,
        0x336, 0x3B6, 0x396, 0x316, 0x314, 0x334, 0x374, 0x364, 0x366, 0x36E,
        0x36C, 0x368, 0x348, 0x358, 0x35C, 0x35E, 0x34E, 0x34C, 0x344, 0x346,
        0x342, 0x362,
    ];

    /// <summary>The centre row address patterns 1 to 52, 10 modules each, dark first (ISO/IEC 24728 Table 2).</summary>
    public static ReadOnlySpan<ushort> CentrePatterns =>
    [
        0x2CE, 0x24E, 0x26E, 0x22E, 0x226, 0x236, 0x216, 0x212, 0x21A, 0x23A,
        0x232, 0x222, 0x262, 0x272, 0x27A, 0x2FA, 0x2F2, 0x2F6, 0x276, 0x274,
        0x264, 0x266, 0x246, 0x242, 0x2C2, 0x2E2, 0x2E6, 0x2E4, 0x2EC, 0x26C,
        0x22C, 0x228, 0x268, 0x2E8, 0x2C8, 0x2CC, 0x2C4, 0x2C6, 0x286, 0x28E,
        0x28C, 0x29C, 0x298, 0x2B8, 0x2B0, 0x290, 0x2D0, 0x250, 0x258, 0x25C,
        0x2DC, 0x2DE,
    ];

    /// <summary>The most codewords each automatic choice holds, smallest first (zint's <c>pdf_MicroAutosize</c>).</summary>
    public static ReadOnlySpan<byte> AutoLimits =>
    [
        4, 6, 7, 8, 10, 12, 13, 14, 16, 18, 19, 20, 24, 29,
        30, 33, 34, 37, 39, 46, 54, 58, 70, 72, 82, 90, 108, 126,
    ];

    /// <summary>The size (1 to 34) chosen for up to the matching <see cref="AutoLimits"/> codewords.</summary>
    public static ReadOnlySpan<byte> AutoSizes =>
    [
        1, 14, 2, 7, 3, 25, 8, 16, 5, 17, 9, 6, 10, 11,
        28, 12, 19, 13, 29, 20, 30, 21, 22, 31, 23, 32, 33, 34,
    ];
}
