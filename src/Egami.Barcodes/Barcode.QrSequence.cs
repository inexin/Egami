using System.Text;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Splits text over a structured append sequence of 2 to 16 QR Codes (ISO/IEC 18004 8.2), each with its position, the number
    /// of symbols and the parity of the whole message, so that a reader can put the message back together. The text is written as
    /// <see cref="Qr(string, QrOptions?)"/> writes it (ISO 8859-1, Shift JIS or UTF-8 with ECI 26) and cut between characters
    /// where the parts take about the same number of bits, each part split into its own segments; every part gets the options.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="count">The number of symbols, 2 to 16.</param>
    /// <param name="options">The level, version and mask of every symbol, or <see langword="null"/> for <see cref="QrOptions.Default"/>.</param>
    /// <returns>The symbols, in order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not 2 to 16.</exception>
    /// <exception cref="ArgumentException">The text has fewer characters than symbols, or a part does not fit in a symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-qr-sequence"/>
    /// </example>
    public static IReadOnlyList<Barcode> QrSequence(string text, int count, QrOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckQrCount(count);
        CheckQrLength(text.Length, count, nameof(text));
        Encoding encoding;
        bool kanji = false;
        int eci = 0;
        if (!text.AsSpan().ContainsAnyExceptInRange('\0', '\xFF'))
        {
            encoding = Encoding.Latin1;
        }
        else if (ShiftJis(text) is not null)
        {
            encoding = s_shiftJis.Value!;
            kanji = true;
        }
        else
        {
            (encoding, eci) = (Encoding.UTF8, 26);
        }

        // Where a part may end: between characters, a surrogate pair kept whole.
        var bytes = new List<byte>();
        var cuts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            bytes.AddRange(encoding.GetBytes(text.Substring(i, char.IsSurrogatePair(text, i) ? 2 : 1)));
            cuts.Add(bytes.Count);
        }

        return QrParts([.. bytes], cuts, count, kanji, eci, options, nameof(text));
    }

    /// <summary>
    /// Splits bytes over a structured append sequence of 2 to 16 QR Codes, as <see cref="QrSequence(string, int, QrOptions?)"/>
    /// splits text, written as <see cref="Qr(ReadOnlySpan{byte}, QrOptions?)"/> writes them, without an ECI.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <param name="count">The number of symbols, 2 to 16.</param>
    /// <param name="options">The level, version and mask of every symbol, or <see langword="null"/> for <see cref="QrOptions.Default"/>.</param>
    /// <returns>The symbols, in order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not 2 to 16.</exception>
    /// <exception cref="ArgumentException">There are fewer bytes than symbols, or a part does not fit in a symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-qr-sequence"/>
    /// </example>
    public static IReadOnlyList<Barcode> QrSequence(ReadOnlySpan<byte> data, int count, QrOptions? options = null)
    {
        CheckQrCount(count);
        CheckQrLength(data.Length, count, nameof(data));
        return QrParts(data.ToArray(), [.. Enumerable.Range(0, data.Length + 1)], count, kanji: false, eci: 0, options, nameof(data));
    }

    private static void CheckQrCount(int count)
    {
        if (count is < 2 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "A QR Code sequence has 2 to 16 symbols.");
        }
    }

    /// <summary>The most data bits of a symbol, version 40 at level L; a byte of data takes more than three of them.</summary>
    private const int MostQrBits = 2956 * 8;

    private static void CheckQrLength(int length, int count, string parameter)
    {
        if (length > (long)count * MostQrBits / 3)
        {
            throw new ArgumentException($"The data does not fit in {count} QR Codes.", parameter);
        }
    }

    private static List<Barcode> QrParts(byte[] data, List<int> cuts, int count, bool kanji, int eci, QrOptions? options, string parameter)
    {
        options ??= QrOptions.Default;
        int parity = 0;
        foreach (byte b in data)
        {
            parity ^= b;
        }

        // Each part's bits with the header, for the version range the options give (or the middle one).
        int range = options.Version is int v ? (v <= 9 ? 0 : v <= 26 ? 1 : 2) : 1;
        int Bits(int start, int end) =>
            QrEncoder.Bits(new QrEncoder.Input(data[start..end], kanji, eci, Gs1: false, (0, count, parity)), range).Count;

        List<(int Start, int End)> parts;
        try
        {
            parts = Split(cuts, count, Bits, MostQrBits, limit => limit / 3, parameter);
        }
        catch (ArgumentException) when (options.Version is null && range == 1)
        {
            // Data this large goes into the largest versions, whose longer counts need fewer segments.
            range = 2;
            parts = Split(cuts, count, Bits, MostQrBits, limit => limit / 3, parameter);
        }

        var symbols = new List<Barcode>(count);
        for (int i = 0; i < parts.Count; i++)
        {
            (int start, int end) = parts[i];
            var input = new QrEncoder.Input(data[start..end], kanji, eci, Gs1: false, (i, count, parity));
            Barcode symbol;
            try
            {
                symbol = FromQr(input, options, parameter);
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException($"Part {i + 1} of {count}: {e.Message}", parameter, e);
            }

            symbols.Add(symbol);
        }

        return symbols;
    }

    /// <summary>
    /// Splits data at the given cuts into <paramref name="count"/> non-empty parts whose largest cost is as small as the greedy
    /// split finds: the least cost limit at which parts filled up to it, in order, need no more than <paramref name="count"/>,
    /// then the largest parts halved until there are that many. No limit is above <paramref name="mostCost"/>, what one symbol
    /// holds, and <paramref name="mostLength"/> gives the longest part that can stay within a limit.
    /// </summary>
    internal static List<(int Start, int End)> Split(List<int> cuts, int count, Func<int, int, int> cost, int mostCost, Func<int, int> mostLength, string parameter)
    {
        if (cuts.Count - 1 < count)
        {
            throw new ArgumentException($"The data is too short for {count} symbols.", parameter);
        }

        List<(int, int)>? Greedy(int limit)
        {
            var parts = new List<(int, int)>();
            int from = 0, longest = mostLength(limit);
            while (from < cuts.Count - 1)
            {
                // The furthest cut whose part stays within the limit; at least one step. No part is measured that is much longer
                // than any that could fit.
                int lo = from + 1, hi = cuts.Count - 1;
                if (cuts[hi] - cuts[from] > longest)
                {
                    int at = cuts.BinarySearch(cuts[from] + longest);
                    hi = Math.Max(lo, at >= 0 ? at : ~at);
                    hi = Math.Min(hi, cuts.Count - 1);
                }

                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (cost(cuts[from], cuts[mid]) <= limit)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                if (cost(cuts[from], cuts[lo]) > limit)
                {
                    return null;
                }

                parts.Add((from, lo));
                from = lo;
                if (parts.Count > count)
                {
                    return null;
                }
            }

            return parts;
        }

        // A part may cost more than the whole (segments are chosen per part), so the search starts from the largest limit a
        // symbol allows; the limit it ends at is one the split met.
        int low = 1, high = mostCost;
        List<(int From, int To)>? steps = Greedy(high) ?? throw new ArgumentException($"The data does not fit in {count} symbols.", parameter);
        while (low < high)
        {
            int mid = low + ((high - low) / 2);
            if (Greedy(mid) is { } met)
            {
                (high, steps) = (mid, met);
            }
            else
            {
                low = mid + 1;
            }
        }

        // Halve the longest part, the first of equals, until there are enough.
        var widest = new PriorityQueue<(int From, int To), (int, int)>(steps.Select(s => (s, (s.From - s.To, s.From))));
        while (widest.Count < count)
        {
            (int a, int b) = widest.Dequeue();
            int middle = (a + b) / 2;
            widest.Enqueue((a, middle), (a - middle, a));
            widest.Enqueue((middle, b), (middle - b, middle));
        }

        return [.. widest.UnorderedItems.Select(item => item.Element).Order().Select(s => (cuts[s.From], cuts[s.To]))];
    }
}
