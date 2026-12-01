using Egami.Barcodes.ErrorCorrection;

namespace Egami.Barcodes.Matrix;

/// <summary>
/// Encodes MaxiCode (ISO/IEC 16023): the primary message (mode, and for modes 2 and 3 the structured carrier message), the
/// secondary message in Code Sets A to E chosen for the fewest codewords, the Reed-Solomon check words and the module grid. The
/// Code Set choice is translated from zint's minimal encoding in <c>backend/maxicode.c</c> (BSD-3, itself from BWIPP), so that
/// Egami's symbols equal zint's.
/// </summary>
internal static class MaxiCodeEncoder
{
    public const int Rows = 33, Columns = 30;

    private const int A = 0, B = 1, E = 2, C = 3, D = 4, States = 5;

    // Ops: digits (nine digits in six codewords), latch into a Code Set, or shift to one for one character (or two or three
    // into A).
    internal const int SetA = 0x01, SetB = 0x02, SetE = 0x04, SetC = 0x08, SetD = 0x10;
    private const int OpDigits = 0;
    private const int ShiftA = 0x20 | SetA, Shift2A = 0x40 | SetA, Shift3A = 0x80 | SetA;
    private const int ShiftB = 0x20 | SetB, ShiftE = 0x20 | SetE, ShiftC = 0x20 | SetC, ShiftD = 0x20 | SetD;
    private const int FirstShift = 6;

    private static readonly (int Op, int Intake)[] s_ops =
    [
        (OpDigits, 9), (SetA, 1), (SetB, 1), (SetE, 1), (SetC, 1), (SetD, 1),
        (ShiftA, 1), (Shift2A, 2), (Shift3A, 3), (ShiftB, 1), (ShiftE, 1), (ShiftC, 1), (ShiftD, 1),
    ];

    /// <summary>The ops each Code Set may use, by index in <see cref="s_ops"/>; digits are taken apart.</summary>
    private static readonly int[][] s_stateOps =
    [
        [1, 9, 10, 11, 12], // A
        [2, 6, 7, 8, 10, 11, 12], // B
        [3, 11, 12], // E
        [4, 10, 12], // C
        [5, 10, 11], // D
    ];

    /// <summary>The codewords that latch into a Code Set (first index) from another (second).</summary>
    private static readonly int[][][] s_latches =
    [
        [[], [63], [58], [58], [58]],
        [[63], [], [63], [63], [63]],
        [[62, 62], [62, 62], [], [62, 62], [62, 62]],
        [[60, 60], [60, 60], [60, 60], [], [60, 60]],
        [[61, 61], [61, 61], [61, 61], [61, 61], []],
    ];

    /// <summary>
    /// Returns the 144 codewords, or <see langword="null"/> when the data does not fit. <paramref name="primary"/> holds the
    /// ten primary data codewords of modes 2 and 3; for modes 4 to 6 it is <see langword="null"/>.
    /// </summary>
    public static int[]? Codewords(int mode, int[]? primary, byte[] data, int eci)
    {
        int[] codewords = new int[144];
        if (!Secondary(codewords, mode, data, eci))
        {
            return null;
        }

        if (primary is not null)
        {
            primary.CopyTo(codewords, 0);
        }
        else
        {
            codewords[0] = mode;
        }

        // The primary message: 10 data and 10 check codewords; the secondary: two interleaved halves, 84 data and 40 check
        // codewords (Standard Error Correction), or 68 and 56 in mode 5 (Enhanced).
        ReedSolomon.Encode(GaloisField.Aztec6, codewords.AsSpan(0, 10), codewords.AsSpan(10, 10));
        int dataCount = mode == 5 ? 68 : 84, checkCount = mode == 5 ? 28 : 20;
        Span<int> half = stackalloc int[42];
        Span<int> check = stackalloc int[28];
        for (int parity = 0; parity < 2; parity++)
        {
            for (int j = 0; j < dataCount; j += 2)
            {
                half[j >> 1] = codewords[20 + j + parity];
            }

            ReedSolomon.Encode(GaloisField.Aztec6, half[..(dataCount >> 1)], check[..checkCount]);
            for (int j = 0; j < checkCount; j++)
            {
                codewords[20 + dataCount + (j << 1) + parity] = check[j];
            }
        }

        return codewords;
    }

    /// <summary>Places the codewords and the orientation modules on the 33 by 30 grid.</summary>
    public static bool[] Grid(int[] codewords)
    {
        bool[] grid = new bool[Rows * Columns];
        ReadOnlySpan<short> sequence = MaxiCodeTables.Grid;
        for (int i = 0; i < grid.Length; i++)
        {
            int bit = sequence[i] + 5, block = bit / 6;
            grid[i] = block != 0 && ((codewords[block - 1] >> (5 - (bit % 6))) & 1) != 0;
        }

        foreach ((int row, int column) in Orientation)
        {
            grid[(row * Columns) + column] = true;
        }

        return grid;
    }

    /// <summary>The dark modules that are not data: the top-right filler and the three pairs of orientation modules beside the bullseye.</summary>
    public static readonly (int Row, int Column)[] Orientation =
    [
        (0, 28), (0, 29), (9, 10), (9, 11), (10, 11), (15, 7), (16, 8), (16, 20), (17, 20), (22, 10), (23, 10), (22, 17), (23, 17),
    ];

    /// <summary>The ten primary codewords of mode 2: a numeric postal code of up to 9 digits, its length, country and service class.</summary>
    public static int[] Primary2(int postcode, int length, int country, int service) =>
    [
        ((postcode & 0x03) << 4) | 2,
        (postcode & 0xFC) >> 2,
        (postcode & 0x3F00) >> 8,
        (postcode & 0xFC000) >> 14,
        (postcode & 0x3F00000) >> 20,
        ((postcode & 0x3C000000) >> 26) | ((length & 0x03) << 4),
        ((length & 0x3C) >> 2) | ((country & 0x03) << 4),
        (country & 0xFC) >> 2,
        ((country & 0x300) >> 8) | ((service & 0x0F) << 2),
        (service & 0x3F0) >> 4,
    ];

    /// <summary>The ten primary codewords of mode 3: a postal code of six Code Set A characters, country and service class.</summary>
    public static int[] Primary3(ReadOnlySpan<byte> postcode, int country, int service)
    {
        Span<int> p = stackalloc int[6];
        for (int i = 0; i < 6; i++)
        {
            p[i] = MaxiCodeTables.Values[postcode[i]];
        }

        return
        [
            ((p[5] & 0x03) << 4) | 3,
            ((p[4] & 0x03) << 4) | ((p[5] & 0x3C) >> 2),
            ((p[3] & 0x03) << 4) | ((p[4] & 0x3C) >> 2),
            ((p[2] & 0x03) << 4) | ((p[3] & 0x3C) >> 2),
            ((p[1] & 0x03) << 4) | ((p[2] & 0x3C) >> 2),
            ((p[0] & 0x03) << 4) | ((p[1] & 0x3C) >> 2),
            ((p[0] & 0x3C) >> 2) | ((country & 0x03) << 4),
            (country & 0xFC) >> 2,
            ((country & 0x300) >> 8) | ((service & 0x0F) << 2),
            (service & 0x3F0) >> 4,
        ];
    }

    /// <summary>Returns whether a byte is in Code Set A.</summary>
    public static bool InSetA(byte b) => (MaxiCodeTables.CodeSets[b] & SetA) != 0;

    /// <summary>
    /// Writes the secondary message from the codeword after the primary one, padded to its end; returns
    /// <see langword="false"/> when it does not fit. In modes 4 to 6 the first nine data codewords sit in the primary message.
    /// </summary>
    private static bool Secondary(int[] codewords, int mode, byte[] source, int eci)
    {
        // Written from codeword 11 in modes 4 to 6, so that the nine that go in the primary message come first, then moved.
        int start = mode > 3 ? 11 : 20;
        int max = (mode == 5 ? 77 : 93) + 11;
        int length = source.Length;

        // With an ECI, an SCM header ("[)>" RS "01" GS and two digits) is kept out of digit compaction, and the ECI goes after it.
        bool eciAfterHeader = eci != 0 && length >= 9 && source.AsSpan(0, 7).SequenceEqual("[)>\u001E01\u001D"u8)
            && char.IsAsciiDigit((char)source[7]) && char.IsAsciiDigit((char)source[8]);

        // Shortest encodings, for each character and each Code Set it may end in, with the op and prior Code Set that give them.
        // The best lengths and origins are kept for the last 16 characters only.
        int[,] bestLengths = new int[16, States];
        int[,] bestOrigins = new int[16, States];
        byte[,] pathOps = new byte[length, States];
        byte[,] priors = new byte[length, States];
        int ci = start;
        if (eci != 0)
        {
            ci += EciLength(eci);
            if (ci > max)
            {
                return false;
            }
        }

        int digits = 0, inA = 0;
        for (int i = 0; i < length; i++)
        {
            byte ch = source[i];
            digits = char.IsAsciiDigit((char)ch) && (!eciAfterHeader || i >= 9) ? digits + 1 : 0;
            inA = InSetA(ch) ? inA + 1 : 0;
            int row = i & 0x0F;
            for (int state = 0; state < States; state++)
            {
                bestLengths[row, state] = BestLength(state, i, ch, digits, inA, bestLengths, bestOrigins, pathOps, priors);
            }

            for (int state = 0; state < States; state++)
            {
                bestOrigins[row, state] = BestOrigin(state, bestLengths, row);
            }
        }

        int minLength = int.MaxValue, minState = 0;
        if (length > 0)
        {
            int last = (length - 1) & 0x0F;
            for (int state = 0; state < States; state++)
            {
                if (bestLengths[last, state] < minLength)
                {
                    minState = state;
                    minLength = bestLengths[last, state];
                }
            }
        }
        else
        {
            minLength = 0;
        }

        if (ci + minLength > max)
        {
            return false;
        }

        // Follow the best path back to the start.
        ci += minLength;
        int top = ci;
        int current = minState;
        bool eciPlaced = false;
        for (int i = length; i > 0;)
        {
            int prior = priors[i - 1, current];
            (int op, int intake) = s_ops[pathOps[i - 1, current]];
            if (eciAfterHeader && i == 9)
            {
                ci = Eci(eci, codewords, ci);
                eciPlaced = true;
            }

            i -= intake;
            ci = Encode(codewords, ci, source, i, op);
            if (current != prior)
            {
                int[] latch = s_latches[current][prior];
                for (int j = 0; j < latch.Length; j++)
                {
                    codewords[--ci] = latch[j];
                }

                current = prior;
            }
        }

        if (eci != 0 && !eciPlaced)
        {
            ci = Eci(eci, codewords, ci);
        }

        System.Diagnostics.Debug.Assert(ci == start);
        int cp = top;

        // Code Sets C and D have no pad: latch to A first.
        if (cp < max && minState is C or D)
        {
            codewords[cp++] = 58;
        }

        codewords.AsSpan(cp, max - cp).Fill(minState == E ? 28 : 33);
        if (mode > 3)
        {
            codewords.AsSpan(11, 9).CopyTo(codewords.AsSpan(1));
        }

        return true;
    }

    private static int BestLength(int state, int i, byte ch, int digits, int inA, int[,] bestLengths, int[,] bestOrigins, byte[,] pathOps, byte[,] priors)
    {
        int min = 999999; // unreachable; small enough that adding to it cannot overflow
        if (digits >= 9)
        {
            // Nothing beats nine digits in six codewords.
            int m = (i - 9) & 0x0F, origin = bestOrigins[m, state];
            min = bestLengths[m, origin] + s_latches[state][origin].Length + 6;
            pathOps[i, state] = 0;
            priors[i, state] = (byte)origin;
            return min;
        }

        foreach (int index in s_stateOps[state])
        {
            (int op, int intake) = s_ops[index];
            if (!Can(op, ch, inA))
            {
                continue;
            }

            int m = (i - intake) & 0x0F, origin = bestOrigins[m, state];
            int length = bestLengths[m, origin] + s_latches[state][origin].Length + intake + (index >= FirstShift ? 1 : 0);
            if (length < min)
            {
                pathOps[i, state] = (byte)index;
                priors[i, state] = (byte)origin;
                min = length;
            }
        }

        return min;
    }

    private static int BestOrigin(int state, int[,] bestLengths, int row)
    {
        int best = 0, bestLength = bestLengths[row, 0] + s_latches[state][0].Length;
        for (int origin = 1; origin < States; origin++)
        {
            int length = bestLengths[row, origin] + s_latches[state][origin].Length;
            if (length < bestLength)
            {
                best = origin;
                bestLength = length;
            }
        }

        return best;
    }

    private static bool Can(int op, byte ch, int inA) => op is Shift2A or Shift3A
        ? inA >= 2 + (op == Shift3A ? 1 : 0)
        : (MaxiCodeTables.CodeSets[ch] & op) != 0;

    /// <summary>A byte's value in the Code Set an op uses, for the bytes that are in several.</summary>
    internal static int Value(int op, byte ch)
    {
        if (MaxiCodeTables.CodeSets[ch] == (op & 0x1F) || (op & SetA) != 0)
        {
            return MaxiCodeTables.Values[ch];
        }

        if ((op & SetB) != 0)
        {
            int p = " ,./:".IndexOf((char)ch, StringComparison.Ordinal);
            if (p >= 0)
            {
                return 47 + p;
            }
        }

        if ((op & SetE) != 0 && ch is >= 28 and <= 30)
        {
            return ch + 4;
        }

        return ch == ' ' ? 59 : ch;
    }

    /// <summary>Writes an op's codewords backwards, ending before <paramref name="ci"/>; returns where they start.</summary>
    private static int Encode(int[] codewords, int ci, byte[] source, int i, int op)
    {
        switch (op)
        {
            case OpDigits:
                int value = 0;
                for (int k = 0; k < 9; k++)
                {
                    value = (value * 10) + (source[i + k] - '0');
                }

                codewords[--ci] = value & 0x3F;
                codewords[--ci] = (value >> 6) & 0x3F;
                codewords[--ci] = (value >> 12) & 0x3F;
                codewords[--ci] = (value >> 18) & 0x3F;
                codewords[--ci] = (value >> 24) & 0x3F;
                codewords[--ci] = 31; // NS
                break;
            case Shift2A:
                codewords[--ci] = Value(op, source[i + 1]);
                codewords[--ci] = Value(op, source[i]);
                codewords[--ci] = 56;
                break;
            case Shift3A:
                codewords[--ci] = Value(op, source[i + 2]);
                codewords[--ci] = Value(op, source[i + 1]);
                codewords[--ci] = Value(op, source[i]);
                codewords[--ci] = 57;
                break;
            default:
                codewords[--ci] = Value(op, source[i]);
                if ((op & 0x20) != 0)
                {
                    codewords[--ci] = op switch { ShiftC => 60, ShiftD => 61, ShiftE => 62, _ => 59 };
                }

                break;
        }

        return ci;
    }

    private static int EciLength(int eci) => 2 + (eci > 31 ? 1 : 0) + (eci > 1023 ? 1 : 0) + (eci > 32767 ? 1 : 0);

    /// <summary>Writes an ECI designator backwards (ISO/IEC 16023 Table 3).</summary>
    private static int Eci(int eci, int[] codewords, int ci)
    {
        codewords[--ci] = eci & 0x3F;
        if (eci > 1023)
        {
            codewords[--ci] = (eci & 0xFC0) >> 6;
            if (eci > 32767)
            {
                codewords[--ci] = (eci & 0x3F000) >> 12;
                codewords[--ci] = 0x38 | ((eci & 0xC0000) >> 18);
            }
            else
            {
                codewords[--ci] = 0x30 | ((eci & 0x7000) >> 12);
            }
        }
        else if (eci > 31)
        {
            codewords[--ci] = 0x20 | ((eci & 0x3C0) >> 6);
        }

        codewords[--ci] = 27; // ECI
        return ci;
    }
}
