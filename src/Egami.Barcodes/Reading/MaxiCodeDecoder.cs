using System.Globalization;
using System.Text;

using Egami.Barcodes.ErrorCorrection;
using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Decodes a MaxiCode's 33 by 30 modules (ISO/IEC 16023): the codewords from the module sequence, the primary message's and
/// then the two interleaved halves of the secondary message's Reed-Solomon check, and the Code Sets A to E of its data. In
/// the carrier modes 2 and 3 the postal code, country and class of service come first, each followed by GS, after the
/// <c>[)&gt;</c> RS <c>01</c> GS and two digits of an ANSI MH10.8.3 header when the message starts with one.
/// </summary>
internal static class MaxiCodeDecoder
{
    // What a codeword means in each Code Set: a byte (0 to 255) or one of these.
    private const int Pad = -1, Eci = -2, Ns = -3, LatchA = -4, LatchB = -5, ShiftA = -6, Shift2A = -7, Shift3A = -8,
        ShiftB = -9, ShiftC = -10, ShiftD = -11, ShiftE = -12, LockC = -13, LockD = -14, LockE = -15;

    // Code Set indexes, in the order of the masks below.
    private const int A = 0, B = 1, C = 2, D = 3, E = 4;

    private static readonly int[] s_masks = [MaxiCodeEncoder.SetA, MaxiCodeEncoder.SetB, MaxiCodeEncoder.SetC, MaxiCodeEncoder.SetD, MaxiCodeEncoder.SetE];

    /// <summary>The meaning of each codeword in each Code Set, by Code Set index and value.</summary>
    private static readonly int[][] s_meanings = Meanings();

    /// <summary>Returns whether the primary message's modules, row by row, pass its check (correcting errors), the others aside.</summary>
    public static bool PrimaryChecks(ReadOnlySpan<bool> modules)
    {
        Span<int> codewords = stackalloc int[20];
        codewords.Clear();
        ReadOnlySpan<short> sequence = MaxiCodeTables.Grid;
        for (int i = 0; i < sequence.Length; i++)
        {
            int bit = sequence[i] + 5, block = bit / 6;
            if (block is > 0 and <= 20 && modules[i])
            {
                codewords[block - 1] |= 1 << (5 - (bit % 6));
            }
        }

        return ReedSolomon.Decode(GaloisField.Aztec6, codewords, 10) >= 0 && (codewords[0] & 0x0F) is >= 2 and <= 6;
    }

    /// <summary>Decodes the modules, row by row, or returns <see langword="null"/> when the check fails.</summary>
    public static DecodedData? Decode(ReadOnlySpan<bool> modules)
    {
        Span<int> codewords = stackalloc int[144];
        codewords.Clear();
        ReadOnlySpan<short> sequence = MaxiCodeTables.Grid;
        for (int i = 0; i < sequence.Length; i++)
        {
            int bit = sequence[i] + 5, block = bit / 6;
            if (block != 0 && modules[i])
            {
                codewords[block - 1] |= 1 << (5 - (bit % 6));
            }
        }

        int corrected = ReedSolomon.Decode(GaloisField.Aztec6, codewords[..20], 10);
        if (corrected < 0)
        {
            return null;
        }

        int mode = codewords[0] & 0x0F;
        if (mode is < 2 or > 6)
        {
            return null;
        }

        int dataCount = mode == 5 ? 68 : 84, checkCount = mode == 5 ? 28 : 20;
        Span<int> half = stackalloc int[62];
        for (int parity = 0; parity < 2; parity++)
        {
            int n = (dataCount + (2 * checkCount)) >> 1;
            for (int j = 0; j < n; j++)
            {
                half[j] = codewords[20 + (2 * j) + parity];
            }

            int fixedHere = ReedSolomon.Decode(GaloisField.Aztec6, half[..n], checkCount);
            if (fixedHere < 0)
            {
                return null;
            }

            corrected += fixedHere;
            for (int j = 0; j < n; j++)
            {
                codewords[20 + (2 * j) + parity] = half[j];
            }
        }

        // Modes 2 and 3 hold the postal data in the primary message; modes 4 to 6 the first nine data codewords.
        Span<int> data = stackalloc int[93];
        int count = 0;
        if (mode > 3)
        {
            codewords.Slice(1, 9).CopyTo(data);
            count = 9;
        }

        codewords.Slice(20, dataCount).CopyTo(data[count..]);
        count += dataCount;
        var text = new TextBuilder();
        if (!Text(data[..count], text))
        {
            return null;
        }

        string result = text.Text();
        byte[] bytes = text.Bytes;
        if (mode <= 3)
        {
            string postal = Postal(codewords[..10], mode == 2);
            int at = result.StartsWith("[)>\u001E01\u001D", StringComparison.Ordinal) && result.Length >= 9 ? 9 : 0;
            result = result.Insert(at, postal);
            bytes = [.. bytes.AsSpan(0, at), .. Encoding.ASCII.GetBytes(postal), .. bytes.AsSpan(at)];
        }

        return new DecodedData(BarcodeFormat.MaxiCode, result, bytes)
        {
            Eci = text.Eci,
            ErrorsCorrected = corrected,
            Version = mode,
            SymbolSize = new Size(MaxiCodeEncoder.Columns, MaxiCodeEncoder.Rows),
        };
    }

    /// <summary>Decodes data codewords (each 0 to 63) into text, or returns <see langword="null"/> for data that breaks the rules.</summary>
    public static string? Parse(ReadOnlySpan<int> data)
    {
        var text = new TextBuilder();
        return Text(data, text) ? text.Text() : null;
    }

    /// <summary>The postal code, country and class of service of modes 2 and 3, each followed by GS.</summary>
    private static string Postal(ReadOnlySpan<int> cw, bool numeric)
    {
        int country = (cw[6] >> 4) | (cw[7] << 2) | ((cw[8] & 0x03) << 8);
        int service = (cw[8] >> 2) | (cw[9] << 4);
        string postal;
        if (numeric)
        {
            int number = (cw[0] >> 4) | (cw[1] << 2) | (cw[2] << 8) | (cw[3] << 14) | (cw[4] << 20) | ((cw[5] & 0x0F) << 26);
            int length = (cw[5] >> 4) | ((cw[6] & 0x0F) << 2);
            postal = number.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Min(length, 10), '0');
        }
        else
        {
            Span<char> chars = stackalloc char[6];
            for (int i = 0; i < 6; i++)
            {
                // Character i of six: its two low bits in codeword 5 - i, its four high bits in the next codeword's low bits.
                int value = (cw[5 - i] >> 4) | ((cw[6 - i] & 0x0F) << 2);
                int meaning = s_meanings[A][value];
                chars[i] = meaning >= 0 ? (char)meaning : ' ';
            }

            postal = new string(chars);
        }

        return string.Create(CultureInfo.InvariantCulture, $"{postal}\u001D{country:D3}\u001D{service:D3}\u001D");
    }

    /// <summary>Decodes the data codewords into text; returns <see langword="false"/> for data that breaks the rules.</summary>
    private static bool Text(ReadOnlySpan<int> data, TextBuilder text)
    {
        int latched = A, set = A, shifts = 0;
        int i = 0;

        // Structured append: PAD then a codeword with the symbol's position and the count, less one each, in three bits each.
        if (data.Length >= 2 && data[0] == 33 && (data[1] >> 3) <= (data[1] & 0x07) && (data[1] & 0x07) > 0)
        {
            i = 2;
        }

        for (; i < data.Length; i++)
        {
            int meaning = s_meanings[set][data[i]];
            if (shifts > 0 && --shifts == 0)
            {
                set = latched;
            }

            switch (meaning)
            {
                case >= 0:
                    text.Append((byte)meaning);
                    break;
                case Pad:
                    break;
                case Eci:
                    if (EciNumber(data, ref i) is not int eci)
                    {
                        return false;
                    }

                    text.SetEci(eci);
                    break;
                case Ns:
                    if (i + 5 >= data.Length)
                    {
                        return false;
                    }

                    int value = (data[i + 1] << 24) | (data[i + 2] << 18) | (data[i + 3] << 12) | (data[i + 4] << 6) | data[i + 5];
                    if (value > 999_999_999)
                    {
                        return false;
                    }

                    text.Append(Encoding.ASCII.GetBytes(value.ToString("D9", CultureInfo.InvariantCulture)));
                    i += 5;
                    break;
                case LatchA:
                    (latched, set, shifts) = (A, A, 0);
                    break;
                case LatchB:
                    (latched, set, shifts) = (B, B, 0);
                    break;
                case LockC or LockD or LockE:
                    latched = set = meaning == LockC ? C : meaning == LockD ? D : E;
                    shifts = 0;
                    break;
                default:
                    // A shift: the next one, two or three codewords from another Code Set.
                    (set, shifts) = meaning switch
                    {
                        ShiftA => (A, 1),
                        Shift2A => (A, 2),
                        Shift3A => (A, 3),
                        ShiftB => (B, 1),
                        ShiftC => (C, 1),
                        ShiftD => (D, 1),
                        _ => (E, 1),
                    };
                    break;
            }
        }

        return true;
    }

    /// <summary>Reads an ECI designator after the ECI codeword at <paramref name="i"/> (ISO/IEC 16023 Table 3).</summary>
    private static int? EciNumber(ReadOnlySpan<int> data, ref int i)
    {
        if (i + 1 >= data.Length)
        {
            return null;
        }

        int first = data[++i];
        int more = (first & 0x20) == 0 ? 0 : (first & 0x10) == 0 ? 1 : (first & 0x08) == 0 ? 2 : 3;
        if (i + more >= data.Length)
        {
            return null;
        }

        int value = first & (more switch { 0 => 0x1F, 1 => 0x0F, 2 => 0x07, _ => 0x03 });
        for (int k = 0; k < more; k++)
        {
            value = (value << 6) | data[++i];
        }

        return value;
    }

    /// <summary>
    /// Builds the meaning of each codeword in each Code Set: the bytes from the writer's tables, and the shifts and latches of
    /// ISO/IEC 16023 Table 2; the codewords left over are pads.
    /// </summary>
    private static int[][] Meanings()
    {
        int[][] meanings = new int[5][];
        for (int s = 0; s < 5; s++)
        {
            int[] m = meanings[s] = new int[64];
            m.AsSpan().Fill(Pad);
            for (int b = 0; b < 256; b++)
            {
                if ((MaxiCodeTables.CodeSets[b] & s_masks[s]) != 0)
                {
                    m[MaxiCodeEncoder.Value(s_masks[s], (byte)b)] = b;
                }
            }

            m[27] = Eci;
            m[31] = Ns;
        }

        (meanings[A][59], meanings[A][60], meanings[A][61], meanings[A][62], meanings[A][63]) = (ShiftB, ShiftC, ShiftD, ShiftE, LatchB);
        (meanings[B][56], meanings[B][57], meanings[B][59], meanings[B][60], meanings[B][61], meanings[B][62], meanings[B][63]) =
            (Shift2A, Shift3A, ShiftA, ShiftC, ShiftD, ShiftE, LatchA);
        foreach (int s in (ReadOnlySpan<int>)[C, D, E])
        {
            (meanings[s][58], meanings[s][60], meanings[s][61], meanings[s][62], meanings[s][63]) = (LatchA, ShiftC, ShiftD, ShiftE, LatchB);
        }

        (meanings[C][60], meanings[D][61], meanings[E][62]) = (LockC, LockD, LockE);
        return meanings;
    }
}
