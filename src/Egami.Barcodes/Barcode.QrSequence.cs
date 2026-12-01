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
        return QrParts(data.ToArray(), [.. Enumerable.Range(0, data.Length + 1)], count, kanji: false, eci: 0, options, nameof(data));
    }

    private static void CheckQrCount(int count)
    {
        if (count is < 2 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "A QR Code sequence has 2 to 16 symbols.");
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

        List<(int Start, int End)> parts = Split(cuts, count, Bits, parameter);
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
    /// then the largest parts halved until there are that many.
    /// </summary>
    internal static List<(int Start, int End)> Split(List<int> cuts, int count, Func<int, int, int> cost, string parameter)
    {
        if (cuts.Count - 1 < count)
        {
            throw new ArgumentException($"The data is too short for {count} symbols.", parameter);
        }

        List<(int, int)>? Greedy(int limit)
        {
            var parts = new List<(int, int)>();
            int from = 0;
            while (from < cuts.Count - 1)
            {
                // The furthest cut whose part stays within the limit; at least one step.
                int lo = from + 1, hi = cuts.Count - 1;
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

        // A part may cost more than the whole (segments are chosen per part), so the search starts from a limit every part
        // meets, where the greedy split always succeeds; the limit it ends at is one the split met.
        int low = 1, high = int.MaxValue;
        while (low < high)
        {
            int mid = low + ((high - low) / 2);
            if (Greedy(mid) is null)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        List<(int From, int To)> steps = Greedy(low)!;
        while (steps.Count < count)
        {
            int widest = 0;
            for (int i = 1; i < steps.Count; i++)
            {
                if (steps[i].To - steps[i].From > steps[widest].To - steps[widest].From)
                {
                    widest = i;
                }
            }

            (int a, int b) = steps[widest];
            int middle = (a + b) / 2;
            steps[widest] = (a, middle);
            steps.Insert(widest + 1, (middle, b));
        }

        return [.. steps.Select(s => (cuts[s.From], cuts[s.To]))];
    }
}
