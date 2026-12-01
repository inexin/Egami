namespace Egami.Barcodes.Matrix;

/// <summary>
/// Rectangular Micro QR Code (ISO/IEC 23941:2022), 32 sizes from R7x43 to R17x139: QR's segment modes with 3-bit mode
/// indicators and character counts per size, levels M and H, the smallest symbol by area that holds the data (or a fixed
/// size), QR's Reed-Solomon blocks, a finder at the top left and a sub-finder at the bottom right, timing along all four
/// edges and down the alignment columns, the one data mask and two copies of an 18-bit format word. Laid out as zint's
/// backend (qr.c, BSD-3; see THIRD-PARTY-NOTICES.md) lays it out, so that the symbols equal zint's.
/// </summary>
internal static class RmqrEncoder
{
    /// <summary>What <see cref="QrEncoder"/> takes as its Micro QR version for an rMQR version: this plus the version, 1 to 32.</summary>
    public const int Variant = 4;

    /// <summary>The symbol's version (1 to 32), level (1 M, 3 H) and modules.</summary>
    public readonly record struct Result(int Version, int Level, BarcodeModules Modules);

    /// <summary>The heights of the versions 1 to 32 (Table 1).</summary>
    private static ReadOnlySpan<byte> Heights =>
    [
        7, 7, 7, 7, 7,
        9, 9, 9, 9, 9,
        11, 11, 11, 11, 11, 11,
        13, 13, 13, 13, 13, 13,
        15, 15, 15, 15, 15,
        17, 17, 17, 17, 17,
    ];

    /// <summary>The widths of the versions 1 to 32 (Table 1).</summary>
    private static ReadOnlySpan<byte> Widths =>
    [
        43, 59, 77, 99, 139,
        43, 59, 77, 99, 139,
        27, 43, 59, 77, 99, 139,
        27, 43, 59, 77, 99, 139,
        43, 59, 77, 99, 139,
        43, 59, 77, 99, 139,
    ];

    /// <summary>The codewords of the versions (Table 1).</summary>
    private static ReadOnlySpan<byte> TotalCodewords =>
    [
        13, 21, 32, 44, 68,
        21, 33, 49, 66, 99,
        15, 31, 47, 67, 89, 132,
        21, 41, 60, 85, 113, 166,
        51, 74, 103, 136, 199,
        61, 88, 122, 160, 232,
    ];

    /// <summary>The data codewords at level M, then at level H (Table 6).</summary>
    private static ReadOnlySpan<byte> DataCodewordsTable =>
    [
        6, 12, 20, 28, 44,
        12, 21, 31, 42, 63,
        7, 19, 31, 43, 57, 84,
        12, 27, 38, 53, 73, 106,
        33, 48, 67, 88, 127,
        39, 56, 78, 100, 152,

        3, 7, 10, 14, 24,
        7, 11, 17, 22, 33,
        5, 11, 15, 23, 29, 42,
        7, 13, 20, 29, 35, 54,
        15, 26, 31, 48, 69,
        21, 28, 38, 56, 76,
    ];

    /// <summary>The error correction blocks at level M, then at level H (Table 8).</summary>
    private static ReadOnlySpan<byte> BlocksTable =>
    [
        1, 1, 1, 1, 1,
        1, 1, 1, 1, 2,
        1, 1, 1, 1, 2, 2,
        1, 1, 1, 2, 2, 3,
        1, 1, 2, 2, 3,
        1, 2, 2, 3, 4,

        1, 1, 1, 1, 2,
        1, 1, 2, 2, 3,
        1, 1, 2, 2, 2, 3,
        1, 1, 2, 2, 3, 4,
        2, 2, 3, 4, 5,
        2, 2, 3, 4, 6,
    ];

    /// <summary>The bits of the character count for numeric, alphanumeric, byte and Kanji segments, 32 versions each (Table 3).</summary>
    private static ReadOnlySpan<byte> CountBitsTable =>
    [
        4, 5, 6, 7, 7, 5, 6, 7, 7, 8, 4, 6, 7, 7, 8, 8, 5, 6, 7, 7, 8, 8, 7, 7, 8, 8, 9, 7, 8, 8, 8, 9,
        3, 5, 5, 6, 6, 5, 5, 6, 6, 7, 4, 5, 6, 6, 7, 7, 5, 6, 6, 7, 7, 8, 6, 7, 7, 7, 8, 6, 7, 7, 8, 8,
        3, 4, 5, 5, 6, 4, 5, 5, 6, 6, 3, 5, 5, 6, 6, 7, 4, 5, 6, 6, 7, 7, 6, 6, 7, 7, 7, 6, 6, 7, 7, 8,
        2, 3, 4, 5, 5, 3, 4, 5, 5, 6, 2, 4, 5, 5, 6, 6, 3, 5, 5, 6, 6, 7, 5, 5, 6, 6, 7, 5, 6, 6, 6, 7,
    ];

    /// <summary>The columns of the alignment patterns' centres for the widths 43, 59, 77, 99 and 139 (Annex D, Table D.1).</summary>
    private static ReadOnlySpan<byte> AlignmentTable =>
    [
        21, 0, 0, 0,
        19, 39, 0, 0,
        25, 51, 0, 0,
        23, 49, 75, 0,
        27, 55, 83, 111,
    ];

    /// <summary>Returns the height of a version (1 to 32) in modules.</summary>
    public static int Height(int version) => Heights[version - 1];

    /// <summary>Returns the width of a version (1 to 32) in modules.</summary>
    public static int Width(int version) => Widths[version - 1];

    /// <summary>Returns the codewords of a version.</summary>
    public static int Total(int version) => TotalCodewords[version - 1];

    /// <summary>Returns the data codewords of a version at a level (1 M, 3 H).</summary>
    public static int DataCodewords(int version, int level) => DataCodewordsTable[(level == 3 ? 32 : 0) + version - 1];

    /// <summary>Returns the error correction blocks of a version at a level (1 M, 3 H).</summary>
    public static int Blocks(int version, int level) => BlocksTable[(level == 3 ? 32 : 0) + version - 1];

    /// <summary>Returns the bits of a segment's character count in a mode (0 numeric to 3 Kanji) for a version.</summary>
    public static int CountBits(int mode, int version) => CountBitsTable[(mode * 32) + version - 1];

    /// <summary>Returns the columns of the alignment patterns' centres for a width; none for 27.</summary>
    public static ReadOnlySpan<byte> AlignmentColumns(int width)
    {
        int index = width switch { 43 => 0, 59 => 1, 77 => 2, 99 => 3, 139 => 4, _ => -1 };
        if (index < 0)
        {
            return [];
        }

        ReadOnlySpan<byte> columns = AlignmentTable.Slice(index * 4, 4);
        int count = columns.IndexOf((byte)0);
        return count < 0 ? columns : columns[..count];
    }

    /// <summary>Returns the version of a size, or 0 when no version has it.</summary>
    public static int VersionOf(int width, int height)
    {
        for (int v = 1; v <= 32; v++)
        {
            if (Width(v) == width && Height(v) == height)
            {
                return v;
            }
        }

        return 0;
    }

    /// <summary>Encodes the input.</summary>
    /// <param name="input">The data.</param>
    /// <param name="level">The level, 1 (M) or 3 (H).</param>
    /// <param name="fixedVersion">A version to use, 1 to 32, or 0 for the smallest by area that fits.</param>
    /// <returns>The symbol, or <see langword="null"/> when the data does not fit.</returns>
    public static Result? Encode(QrEncoder.Input input, int level, int fixedVersion)
    {
        BitBuffer? bits;
        int version;
        if (fixedVersion > 0)
        {
            version = fixedVersion;
            bits = Fits(input, version, level);
        }
        else
        {
            // The largest symbol must hold the data; then the smallest area that does, searched from the larger versions down
            // as zint searches.
            version = 32;
            bits = Fits(input, version, level);
            int best = Width(32) * Height(32);
            for (int v = 31; v >= 1 && bits is not null; v--)
            {
                int area = Width(v) * Height(v);
                if (area < best && Fits(input, v, level) is BitBuffer b)
                {
                    (bits, version, best) = (b, v, area);
                }
            }
        }

        if (bits is null)
        {
            return null;
        }

        byte[] codewords = QrEncoder.Codewords(bits, DataCodewords(version, level), Total(version), Blocks(version, level), 3);
        return new Result(version, level, BarcodeModules.Wrap(Width(version), Height(version), Build(version, level, codewords)));
    }

    /// <summary>Returns the data bits for a version when they fit at the level, else <see langword="null"/>.</summary>
    private static BitBuffer? Fits(QrEncoder.Input input, int version, int level) =>
        QrEncoder.Bits(input, 0, Variant + version) is BitBuffer bits && bits.Count <= DataCodewords(version, level) * 8 ? bits : null;

    /// <summary>Builds the symbol's modules row by row: the patterns, the data in placement order, the mask and the format words.</summary>
    internal static bool[] Build(int version, int level, byte[] codewords)
    {
        int width = Width(version), height = Height(version);
        bool[] dark = new bool[width * height];
        bool[] function = FunctionMask(version, dark);
        int i = 0, count = codewords.Length * 8;
        foreach (int index in Order(version, function))
        {
            if (i == count)
            {
                break;
            }

            dark[index] = ((codewords[i >> 3] >> (7 - (i & 7))) & 1) != 0;
            i++;
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (!function[(y * width) + x] && Masked(x, y))
                {
                    dark[(y * width) + x] = !dark[(y * width) + x];
                }
            }
        }

        int format = FormatData(version, level);
        int left = FormatBits(format, finderSide: true), right = FormatBits(format, finderSide: false);
        foreach ((int x, int y, int bit) in FormatPositions(version, finderSide: true))
        {
            dark[(y * width) + x] = ((left >> bit) & 1) != 0;
        }

        foreach ((int x, int y, int bit) in FormatPositions(version, finderSide: false))
        {
            dark[(y * width) + x] = ((right >> bit) & 1) != 0;
        }

        return dark;
    }

    /// <summary>Returns whether the data mask inverts a module: (⌊y / 2⌋ + ⌊x / 3⌋) mod 2 = 0.</summary>
    internal static bool Masked(int x, int y) => (((y / 2) + (x / 3)) & 1) == 0;

    /// <summary>The 6 bits of format data: the level (1 for H) and the version less one.</summary>
    internal static int FormatData(int version, int level) => (level == 3 ? 32 : 0) + version - 1;

    /// <summary>
    /// Returns the 18-bit format word: 6 data bits, a BCH(18, 6) remainder of the generator x¹² + x¹¹ + x¹⁰ + x⁹ + x⁸ + x⁵ + x²
    /// + 1, masked with 011111101010110010 beside the finder and 100000101001111011 beside the sub-finder.
    /// </summary>
    internal static int FormatBits(int data, bool finderSide)
    {
        int remainder = data << 12;
        for (int i = 17; i >= 12; i--)
        {
            if (((remainder >> i) & 1) != 0)
            {
                remainder ^= 0x1F25 << (i - 12);
            }
        }

        return ((data << 12) | remainder) ^ (finderSide ? 0x1FAB2 : 0x20A7B);
    }

    /// <summary>
    /// The modules of a format word and the bit each holds: beside the finder three columns of five from (8, 1) and three more
    /// at (11, 1 to 3); beside the sub-finder three columns of five from (width − 8, height − 6) and three more along row
    /// height − 6 from column width − 5.
    /// </summary>
    internal static IEnumerable<(int X, int Y, int Bit)> FormatPositions(int version, bool finderSide)
    {
        int width = Width(version), height = Height(version);
        for (int j = 0; j < 3; j++)
        {
            for (int i = 0; i < 5; i++)
            {
                yield return finderSide ? (8 + j, 1 + i, (j * 5) + i) : (width - 8 + j, height - 6 + i, (j * 5) + i);
            }
        }

        for (int k = 0; k < 3; k++)
        {
            yield return finderSide ? (11, 1 + k, 15 + k) : (width - 5 + k, height - 6, 15 + k);
        }
    }

    /// <summary>
    /// Returns which modules are function patterns or format modules, not data, and draws the patterns into
    /// <paramref name="dark"/> when it is given: timing along the four edges (dark on even positions), the finder at the top
    /// left with its separator, the sub-finder at the bottom right, the corner patterns at the bottom left and top right, and
    /// the alignment columns with a 3 x 3 square at each end.
    /// </summary>
    internal static bool[] FunctionMask(int version, bool[]? dark = null)
    {
        int width = Width(version), height = Height(version);
        bool[] function = new bool[width * height];
        void Set(int x, int y, bool value)
        {
            function[(y * width) + x] = true;
            if (dark is not null)
            {
                dark[(y * width) + x] = value;
            }
        }

        for (int x = 0; x < width; x++)
        {
            Set(x, 0, x % 2 == 0);
            Set(x, height - 1, x % 2 == 0);
        }

        for (int y = 0; y < height; y++)
        {
            Set(0, y, y % 2 == 0);
            Set(width - 1, y, y % 2 == 0);
        }

        // The finder: rings of 7, 5 and 3 modules, dark, light, dark.
        for (int y = 0; y < 7; y++)
        {
            for (int x = 0; x < 7; x++)
            {
                Set(x, y, Math.Max(Math.Abs(x - 3), Math.Abs(y - 3)) != 2);
            }
        }

        // The sub-finder: a dark ring of 5, a light ring and a dark centre.
        for (int y = height - 5; y < height; y++)
        {
            for (int x = width - 5; x < width; x++)
            {
                Set(x, y, Math.Max(Math.Abs(x - (width - 3)), Math.Abs(y - (height - 3))) != 1);
            }
        }

        // The corner patterns.
        Set(0, height - 2, true);
        Set(1, height - 2, false);
        Set(1, height - 1, true);
        Set(width - 2, 0, true);
        Set(width - 2, 1, false);
        Set(width - 1, 1, true);

        // The separator right of the finder and, from 9 rows, below it (over the bottom left corner pattern at 9 rows).
        for (int y = 0; y < 7; y++)
        {
            Set(7, y, false);
        }

        if (height > 7)
        {
            for (int x = 0; x < 8; x++)
            {
                Set(x, 7, false);
            }
        }

        // The alignment columns: timing down the column, a 3 x 3 square at the top and bottom.
        foreach (int c in AlignmentColumns(width))
        {
            for (int y = 0; y < height; y++)
            {
                Set(c, y, y % 2 == 0);
            }

            foreach (int y in (ReadOnlySpan<int>)[1, 2, height - 3, height - 2])
            {
                Set(c - 1, y, true);
                Set(c + 1, y, true);
            }
        }

        foreach ((int x, int y, _) in FormatPositions(version, finderSide: true))
        {
            Set(x, y, false);
        }

        foreach ((int x, int y, _) in FormatPositions(version, finderSide: false))
        {
            Set(x, y, false);
        }

        return function;
    }

    /// <summary>
    /// The data modules in the order the bits fill them: column pairs from the one left of the right timing column, up and down
    /// in turn from the bottom, the right module of each pair first.
    /// </summary>
    internal static IEnumerable<int> Order(int version, bool[] function)
    {
        int width = Width(version), height = Height(version);
        bool up = true;
        for (int right = width - 2; right >= 1; right -= 2)
        {
            for (int k = 0; k < height; k++)
            {
                int y = up ? height - 1 - k : k;
                for (int j = 0; j < 2; j++)
                {
                    int index = (y * width) + right - j;
                    if (!function[index])
                    {
                        yield return index;
                    }
                }
            }

            up = !up;
        }
    }
}
