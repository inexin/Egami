namespace Egami.Formats.Jbig2;

/// <summary>
/// The arithmetic integer encoding procedures IAAI to IARI (T.88 A.2), the mirror of <see cref="Jbig2IntegerDecoder"/>: a value's
/// sign, its range prefix and its bits, each in the context named by the bits coded before it.
/// </summary>
internal sealed class Jbig2IntegerEncoder
{
    private readonly byte[] _contexts = new byte[512];

    /// <summary>Encodes OOB: the sign bit set on a value of 0.</summary>
    internal void EncodeOob(MqEncoder mq)
    {
        int prev = 1;
        Bit(mq, ref prev, 1);
        Bit(mq, ref prev, 0);
        Bit(mq, ref prev, 0);
        Bit(mq, ref prev, 0);
    }

    /// <summary>Encodes <paramref name="value"/>, which must lie within ±(2³² + 4435).</summary>
    internal void Encode(MqEncoder mq, long value)
    {
        int prev = 1;
        long v = Math.Abs(value);
        Bit(mq, ref prev, value < 0 ? 1 : 0);
        (int prefix, int prefixBits, int bits, long offset) = v switch
        {
            < 4 => (0b0, 1, 2, 0L),
            < 20 => (0b10, 2, 4, 4L),
            < 84 => (0b110, 3, 6, 20L),
            < 340 => (0b1110, 4, 8, 84L),
            < 4436 => (0b11110, 5, 12, 340L),
            _ => (0b11111, 5, 32, 4436L),
        };
        for (int i = prefixBits - 1; i >= 0; i--)
        {
            Bit(mq, ref prev, (prefix >> i) & 1);
        }

        long rest = v - offset;
        for (int i = bits - 1; i >= 0; i--)
        {
            Bit(mq, ref prev, (int)((rest >> i) & 1));
        }
    }

    private void Bit(MqEncoder mq, ref int prev, int d)
    {
        mq.Encode(d, ref _contexts[prev]);
        prev = prev < 256 ? (prev << 1) | d : (((prev << 1) | d) & 511) | 256;
    }
}

/// <summary>The IAID encoding procedure (T.88 A.3), the mirror of <see cref="Jbig2SymbolIdDecoder"/>.</summary>
internal sealed class Jbig2SymbolIdEncoder(int codeLength)
{
    private readonly byte[] _contexts = new byte[1 << (codeLength + 1)];

    internal void Encode(MqEncoder mq, int id)
    {
        int prev = 1;
        for (int i = codeLength - 1; i >= 0; i--)
        {
            int d = (id >> i) & 1;
            mq.Encode(d, ref _contexts[prev]);
            prev = (prev << 1) | d;
        }
    }
}

/// <summary>
/// The generic region encoding procedure for template 0 with its adaptive pixels at their nominal places (T.88 6.2.5.3, Figure 3),
/// with or without typical prediction: the mirror of <see cref="Jbig2Generic"/>'s decoding. The context gathers the template's
/// pixels in reading order, as the decoder does: row y - 2 from x - 2 to x + 2 in bits 15 to 11, row y - 1 from x - 3 to x + 3 in
/// bits 10 to 4 and row y from x - 4 to x - 1 in bits 3 to 0, so typical prediction's context is 0x9B25 (Figure 8).
/// </summary>
internal static class Jbig2GenericEncoder
{
    /// <summary>The nominal adaptive pixels of template 0 (Table 5), as the region header writes them.</summary>
    internal static ReadOnlySpan<sbyte> NominalAt => [3, -1, -3, -1, 2, -2, -2, -2];

    /// <summary>The contexts template 0 needs.</summary>
    internal const int ContextCount = 1 << 16;

    private const int Sltp = 0x9B25;

    /// <summary>
    /// Encodes a bitmap of packed rows (most significant bit first, 1 black, <paramref name="stride"/> bytes a row) into
    /// <paramref name="mq"/>, using and updating <paramref name="contexts"/>.
    /// </summary>
    internal static void Encode(MqEncoder mq, byte[] contexts, ReadOnlySpan<byte> rows, int stride, int width, int height, bool typicalPrediction)
    {
        if (width == 0 || height == 0)
        {
            return;
        }

        int ltp = 0;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row0 = rows.Slice(y * stride, stride);
            ReadOnlySpan<byte> row1 = y >= 1 ? rows.Slice((y - 1) * stride, stride) : default;
            ReadOnlySpan<byte> row2 = y >= 2 ? rows.Slice((y - 2) * stride, stride) : default;
            if (typicalPrediction)
            {
                int same = SameRow(row0, row1, width) ? 1 : 0;
                mq.Encode(same ^ ltp, ref contexts[Sltp]);
                ltp = same;
                if (same != 0)
                {
                    continue;
                }
            }

            // The windows at x = 0: row y - 2 from -2 to 2, row y - 1 from -3 to 3, row y from -4 to -1.
            uint w2 = (uint)((Pixel(row2, 0, width) << 2) | (Pixel(row2, 1, width) << 1) | Pixel(row2, 2, width));
            uint w1 = (uint)((Pixel(row1, 0, width) << 3) | (Pixel(row1, 1, width) << 2) | (Pixel(row1, 2, width) << 1) | Pixel(row1, 3, width));
            uint w0 = 0;
            for (int x = 0; x < width;)
            {
                uint context = ((w2 & 0x1F) << 11) | ((w1 & 0x7F) << 4) | (w0 & 0xF);
                if (context == 0 && (contexts[0] & 1) == 0)
                {
                    // A white run whose context stays 0: every pixel up to the next black one in this row, or the next black
                    // one the windows above would bring in, is the MPS of context 0.
                    int run = WhiteRun(row0, row1, row2, x, width);
                    if (run > 1)
                    {
                        mq.EncodeMpsRun(run, ref contexts[0]);
                        x += run;

                        // The windows hold only white after a run: the pixels it passed were white, and so were those above.
                        w2 = (uint)((Pixel(row2, x, width) << 2) | (Pixel(row2, x + 1, width) << 1) | Pixel(row2, x + 2, width));
                        w1 = (uint)((Pixel(row1, x, width) << 3) | (Pixel(row1, x + 1, width) << 2) | (Pixel(row1, x + 2, width) << 1) | Pixel(row1, x + 3, width));
                        w0 = 0;
                        continue;
                    }
                }

                int d = Pixel(row0, x, width);
                mq.Encode(d, ref contexts[context]);
                w0 = (w0 << 1) | (uint)d;
                w1 = (w1 << 1) | (uint)Pixel(row1, x + 4, width);
                w2 = (w2 << 1) | (uint)Pixel(row2, x + 3, width);
                x++;
            }
        }
    }

    /// <summary>
    /// Returns how many pixels from <paramref name="x"/> on are white with a context of 0 throughout: row y white up to them,
    /// and rows y - 1 and y - 2 white as far as the windows reach.
    /// </summary>
    private static int WhiteRun(ReadOnlySpan<byte> row0, ReadOnlySpan<byte> row1, ReadOnlySpan<byte> row2, int x, int width)
    {
        // Pixel x + k has context 0 when row y - 1 is white to x + k + 3 and row y - 2 to x + k + 2; it is white itself.
        int end = Math.Min(width, NextBlack(row0, x, width));
        end = Math.Min(end, NextBlack(row1, x + 4, width) - 3);
        end = Math.Min(end, NextBlack(row2, x + 3, width) - 2);
        return Math.Max(end - x, 0);
    }

    /// <summary>Returns the first black pixel at or after <paramref name="x"/>, or <paramref name="width"/> plus 8 when there is none.</summary>
    private static int NextBlack(ReadOnlySpan<byte> row, int x, int width)
    {
        if (row.IsEmpty || x >= width)
        {
            return width + 8;
        }

        int i = x >> 3;
        int first = row[i] & (0xFF >> (x & 7));
        if (first != 0)
        {
            int at = (i << 3) + System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 24;
            return at < width ? at : width + 8;
        }

        int next = row[(i + 1)..].IndexOfAnyExcept((byte)0);
        if (next < 0)
        {
            return width + 8;
        }

        int k = i + 1 + next;
        int pixel = (k << 3) + System.Numerics.BitOperations.LeadingZeroCount((uint)row[k]) - 24;
        return pixel < width ? pixel : width + 8;
    }

    private static bool SameRow(ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, int width)
    {
        int whole = width >> 3;
        int edge = width & 7;
        if (above.IsEmpty)
        {
            return !row[..whole].ContainsAnyExcept((byte)0) && (edge == 0 || (row[whole] & (0xFF00 >> edge)) == 0);
        }

        return row[..whole].SequenceEqual(above[..whole]) && (edge == 0 || ((row[whole] ^ above[whole]) & (0xFF00 >> edge)) == 0);
    }

    private static int Pixel(ReadOnlySpan<byte> row, int x, int width)
    {
        return (uint)x >= (uint)width || row.IsEmpty ? 0 : (row[x >> 3] >> (~x & 7)) & 1;
    }
}
