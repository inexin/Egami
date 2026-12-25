using System.Numerics;

using Egami.Barcodes.Linear;
using Egami.Barcodes.Reading;

namespace Egami.Barcodes.PrintCheck;

/// <summary>
/// Reads the bars and spaces that one threshold found on a scan line: whether they spell the symbol, and how close the nearest
/// one is to reading as another width (decodability, 1 for a perfect symbol, below 0 when it reads wrong). The rules and their
/// sources are in docs/research/barcode-print-check/checklist.md.
/// </summary>
internal static class SymbolElements
{
    /// <summary>What a line's elements read as: the decodability, and the module widths they should have had.</summary>
    /// <param name="Decodability">The lowest decodability of the line's characters.</param>
    /// <param name="Modules">The nominal widths, bar first, or null when the elements cannot be split into characters.</param>
    internal readonly record struct Reading(double Decodability, int[]? Modules)
    {
        public static readonly Reading Fail = new(0, null);
    }

    /// <summary>Decodes a line: <paramref name="widths"/> are the elements from the first bar to the last, bar first.</summary>
    public static bool TryRead(ReadOnlySpan<float> widths, BarcodeResult barcode, bool code39FullAscii, out double decodability, out double narrow)
    {
        decodability = 0;
        narrow = 0;
        if (widths.Length < 3 || widths.Length % 2 == 0)
        {
            return false;
        }

        if ((barcode.Format & (BarcodeFormat.DataBar | BarcodeFormat.DataBarLimited | BarcodeFormat.DataBarExpanded)) != 0)
        {
            return DataBar(widths, barcode, out decodability, out narrow);
        }

        // The reader's character helpers sum widths in whole units, as its pixel runs are; give them fine ones.
        float[] fine = new float[widths.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            fine[i] = MathF.Round(widths[i] * 1024);
        }

        ReadOnlySpan<float> measured = widths;
        widths = fine;
        Reading reading = barcode.Format switch
        {
            BarcodeFormat.Ean13 or BarcodeFormat.UpcA => EanUpc(widths, 6, barcode.AddOn),
            BarcodeFormat.Ean8 => EanUpc(widths, 4, barcode.AddOn),
            BarcodeFormat.UpcE => EanUpc(widths, 0, barcode.AddOn),
            BarcodeFormat.Code128 => Code128(widths),
            BarcodeFormat.Code93 => Code93(widths),
            BarcodeFormat.Code39 => TwoWidth(widths, 9),
            BarcodeFormat.Codabar => TwoWidth(widths, 7),
            BarcodeFormat.Itf => Itf(widths, barcode.Text.Length),
            _ => Reading.Fail,
        };
        if (reading.Modules is not int[] modules)
        {
            return false;
        }

        narrow = NarrowWidth(measured, modules, barcode.Format);
        decodability = reading.Decodability;
        return decodability >= 0 && SameData(modules, barcode, code39FullAscii);
    }

    /// <summary>The measured width of one module, or of a narrow element of a two-width symbology.</summary>
    private static double NarrowWidth(ReadOnlySpan<float> widths, int[] modules, BarcodeFormat format)
    {
        bool twoWidth = format is BarcodeFormat.Code39 or BarcodeFormat.Codabar or BarcodeFormat.Itf;
        double total = 0, count = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            if (!twoWidth || modules[i] == 1)
            {
                total += widths[i];
                count += modules[i];
            }
        }

        return total / count;
    }

    /// <summary>Whether a perfect symbol of these widths reads as the same data: check characters and all.</summary>
    private static bool SameData(int[] modules, BarcodeResult barcode, bool code39FullAscii)
    {
        const int Module = 4, Quiet = 20 * Module;
        float[] runs = new float[modules.Length + 2], offsets = new float[modules.Length + 3];
        runs[0] = runs[^1] = Quiet;
        for (int i = 0; i < modules.Length; i++)
        {
            // Nominal widths of a two-width symbology are 1 and 3.
            runs[i + 1] = modules[i] * Module;
        }

        for (int i = 0; i < runs.Length; i++)
        {
            offsets[i + 1] = offsets[i] + runs[i];
        }

        return LinearDecoder.Read(runs, offsets.AsSpan(0, runs.Length + 1), barcode.Format, code39FullAscii) is LinearRead read
            && read.Data.Text == barcode.Text && read.Data.AddOn == barcode.AddOn;
    }

    // ---- Edge-to-similar-edge symbologies ----

    /// <summary>
    /// How much of the half module each way an edge-to-similar-edge distance has left: the GS1 General Specifications' VC = K /
    /// (S / 2n), K being the distance to the nearest reference threshold.
    /// </summary>
    private static double Edge(float first, float second, float character, int modules, int nominal) =>
        1 - (2 * Math.Abs(((first + second) * modules / character) - nominal));

    private static float Sum(ReadOnlySpan<float> widths)
    {
        float total = 0;
        foreach (float w in widths)
        {
            total += w;
        }

        return total;
    }

    // ---- EAN and UPC ----

    // Set A widths, space first; set C has the same widths bar first; set B is set A reversed.
    private static readonly int[][] s_setA = [[3, 2, 1, 1], [2, 2, 2, 1], [2, 1, 2, 2], [1, 4, 1, 1], [1, 1, 3, 2], [1, 2, 3, 1], [1, 1, 1, 4], [1, 3, 1, 2], [1, 2, 1, 3], [3, 1, 1, 2]];

    private enum Set
    {
        A,
        B,
        C,
    }

    /// <summary>
    /// One EAN or UPC digit by the reference decode algorithm (GS1 General Specifications 5.2.4): the two edge distances, then
    /// for 1, 2, 7 and 8 the two bars' total.
    /// </summary>
    private static double EanDigit(ReadOnlySpan<float> widths, Set only, bool allowB, Span<int> modules)
    {
        float total = Sum(widths);

        // Set A and B measure from the right edge of each bar, set C from the left.
        bool fromRight = only != Set.C;
        float e1 = fromRight ? widths[2] + widths[3] : widths[0] + widths[1];
        float e2 = widths[1] + widths[2];
        float bars = only == Set.C ? widths[0] + widths[2] : widths[1] + widths[3];
        float measured = bars * 7 / total;
        int n1 = (int)MathF.Round(e1 * 7 / total), n2 = (int)MathF.Round(e2 * 7 / total);

        double best = double.MinValue, other = double.MinValue;
        int bestBars = 0, otherBars = 0;
        Span<int> pattern = stackalloc int[4], chosen = stackalloc int[4];
        for (int digit = 0; digit < 10; digit++)
        {
            for (int set = 0; set < (allowB ? 2 : 1); set++)
            {
                for (int k = 0; k < 4; k++)
                {
                    pattern[k] = s_setA[digit][set == 1 ? 3 - k : k];
                }

                if ((fromRight ? pattern[2] + pattern[3] : pattern[0] + pattern[1]) != n1 || pattern[1] + pattern[2] != n2)
                {
                    continue;
                }

                int nominal = only == Set.C ? pattern[0] + pattern[2] : pattern[1] + pattern[3];
                double closeness = -Math.Abs(measured - nominal);
                if (closeness > best)
                {
                    (other, otherBars) = (best, bestBars);
                    (best, bestBars) = (closeness, nominal);
                    pattern.CopyTo(chosen);
                }
                else if (closeness > other)
                {
                    (other, otherBars) = (closeness, nominal);
                }
            }
        }

        if (best == double.MinValue)
        {
            return -1;
        }

        chosen.CopyTo(modules);
        double value = Math.Min(Edge(fromRight ? widths[2] : widths[0], fromRight ? widths[3] : widths[1], total, 7, n1), Edge(widths[1], widths[2], total, 7, n2));

        // Two digits share the edge distances: the bars' total tells them apart, against the point halfway between them.
        if (other != double.MinValue)
        {
            double threshold = (bestBars + otherBars) / 2.0;
            double margin = (measured - threshold) * Math.Sign(bestBars - threshold);
            value = Math.Min(value, margin / Math.Abs(bestBars - threshold));
        }

        return Math.Min(value, 1);
    }

    /// <summary>The guard patterns: their edge distances, against the character beside them.</summary>
    private static double Guard(ReadOnlySpan<float> widths, int at, ReadOnlySpan<int> pattern, float character, Span<int> modules)
    {
        double value = 1;
        for (int i = 0; i < pattern.Length; i++)
        {
            modules[at + i] = pattern[i];
            if (i > 0)
            {
                value = Math.Min(value, Edge(widths[at + i - 1], widths[at + i], character, 7, pattern[i - 1] + pattern[i]));
            }
        }

        return value;
    }

    /// <summary>An EAN-13, UPC-A (6 digits a half), EAN-8 (4) or UPC-E (0) symbol, with its add-on.</summary>
    private static Reading EanUpc(ReadOnlySpan<float> widths, int half, string? addOn)
    {
        int main = half == 0 ? 3 + 24 + 6 : 3 + (half * 8) + 5 + 3;
        int extra = addOn?.Length switch { 2 => 1 + 3 + 4 + 2 + 4, 5 => 1 + 3 + 4 + (4 * 6), _ => 0 };
        if (widths.Length != main + extra)
        {
            return Reading.Fail;
        }

        int[] modules = new int[widths.Length];
        double value = 1;
        int digits = half == 0 ? 6 : half;
        int at = 3;
        for (int i = 0; i < digits; i++, at += 4)
        {
            // Every EAN-8 left digit is set A, as is every UPC-A one; EAN-13 and UPC-E mix in set B.
            value = Math.Min(value, EanDigit(widths.Slice(at, 4), Set.A, allowB: half != 4, modules.AsSpan(at, 4)));
        }

        float first = Sum(widths.Slice(3, 4)), before = Sum(widths.Slice(at - 4, 4));
        value = Math.Min(value, Guard(widths, 0, [1, 1, 1], first, modules));
        if (half == 0)
        {
            value = Math.Min(value, Guard(widths, at, [1, 1, 1, 1, 1, 1], before, modules));
            at += 6;
        }
        else
        {
            float after = Sum(widths.Slice(at + 5, 4));
            value = Math.Min(value, Guard(widths, at, [1, 1, 1, 1, 1], (before + after) / 2, modules));
            at += 5;
            for (int i = 0; i < half; i++, at += 4)
            {
                value = Math.Min(value, EanDigit(widths.Slice(at, 4), Set.C, allowB: false, modules.AsSpan(at, 4)));
            }

            value = Math.Min(value, Guard(widths, at, [1, 1, 1], Sum(widths.Slice(at - 4, 4)), modules));
            at += 3;
        }

        if (addOn is not null)
        {
            // The space between the two symbols has no width of its own to meet.
            modules[at] = Math.Max(1, (int)MathF.Round(widths[at] * 7 / Sum(widths.Slice(at + 4, 4))));
            at++;
            value = Math.Min(value, Guard(widths, at, [1, 1, 2], Sum(widths.Slice(at + 3, 4)), modules));
            at += 3;
            for (int i = 0; i < addOn.Length; i++)
            {
                if (i > 0)
                {
                    value = Math.Min(value, Guard(widths, at, [1, 1], Sum(widths.Slice(at + 2, 4)), modules));
                    at += 2;
                }

                value = Math.Min(value, EanDigit(widths.Slice(at, 4), Set.A, allowB: true, modules.AsSpan(at, 4)));
                at += 4;
            }
        }

        return new Reading(value, modules);
    }

    // ---- Code 128 and Code 93 ----

    /// <summary>
    /// Code 128's decodability (GS1 General Specifications 5.4.6.2): the four edge distances (V1), and the bars' total against
    /// its 1.75 modules of room (V2).
    /// </summary>
    private static double Code128Character(ReadOnlySpan<float> widths, ReadOnlySpan<int> pattern)
    {
        float total = Sum(widths);
        double value = 1;
        for (int i = 0; i < 4; i++)
        {
            value = Math.Min(value, Edge(widths[i], widths[i + 1], total, 11, pattern[i] + pattern[i + 1]));
        }

        double bars = (widths[0] + widths[2] + widths[4]) * 11 / total;
        return Math.Min(value, (1.75 - Math.Abs(bars - (pattern[0] + pattern[2] + pattern[4]))) / 1.75);
    }

    private static Reading Code128(ReadOnlySpan<float> widths)
    {
        int characters = (widths.Length - 7) / 6;
        if (characters < 3 || widths.Length != (characters * 6) + 7)
        {
            return Reading.Fail;
        }

        int[] modules = new int[widths.Length];
        double value = 1;
        for (int i = 0; i < characters; i++)
        {
            ReadOnlySpan<float> character = widths.Slice(i * 6, 6);
            int v = LinearDecoder.EdgeDecode(character);
            if (v is < 0 or 106)
            {
                return Reading.Fail;
            }

            LinearDecoder.s_code128[v].CopyTo(modules.AsSpan(i * 6, 6));
            value = Math.Min(value, Code128Character(character, LinearDecoder.s_code128[v]));
        }

        // The stop character is checked twice: its first six elements, and its last six from the right.
        ReadOnlySpan<float> stop = widths[(characters * 6)..];
        int[] nominal = LinearDecoder.s_code128[106];
        nominal.CopyTo(modules.AsSpan(characters * 6));
        Span<float> reversed = [stop[6], stop[5], stop[4], stop[3], stop[2], stop[1]];
        value = Math.Min(value, Code128Character(stop[..6], nominal));
        value = Math.Min(value, Code128Character(reversed, [2, 1, 1, 1, 3, 3]));
        return new Reading(value, modules);
    }

    private static Reading Code93(ReadOnlySpan<float> widths)
    {
        int characters = (widths.Length - 1) / 6;
        if (characters < 4 || widths.Length != (characters * 6) + 1)
        {
            return Reading.Fail;
        }

        int[] modules = new int[widths.Length];
        modules[^1] = 1;
        double value = 1;
        for (int i = 0; i < characters; i++)
        {
            ReadOnlySpan<float> character = widths.Slice(i * 6, 6);
            int v = LinearDecoder.Code93Value(character);
            if (v < 0)
            {
                return Reading.Fail;
            }

            int pattern = Code93Encoder.Patterns[v];
            for (int k = 5; k >= 0; k--, pattern /= 10)
            {
                modules[(i * 6) + k] = pattern % 10;
            }

            // Egami's own: the edge distances of nine modules, as Code 128's of eleven.
            float total = Sum(character);
            for (int k = 0; k < 4; k++)
            {
                value = Math.Min(value, Edge(character[k], character[k + 1], total, 9, modules[(i * 6) + k] + modules[(i * 6) + k + 1]));
            }
        }

        return new Reading(value, modules);
    }

    // ---- Two-width symbologies ----

    /// <summary>
    /// Code 39 or Codabar: characters of <paramref name="length"/> elements with a space between them. An element is wide when
    /// it is over the point halfway between the symbol's narrow and wide elements, the point decodability is measured from.
    /// </summary>
    private static Reading TwoWidth(ReadOnlySpan<float> widths, int length)
    {
        if ((widths.Length + 1) % (length + 1) != 0)
        {
            return Reading.Fail;
        }

        Span<bool> used = new bool[widths.Length];
        float low = float.MaxValue, high = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            used[i] = i % (length + 1) != length;
            if (used[i])
            {
                low = MathF.Min(low, widths[i]);
                high = MathF.Max(high, widths[i]);
            }
        }

        float threshold = (low + high) / 2;
        for (int pass = 0; pass < 4; pass++)
        {
            double narrow = 0, wide = 0;
            int narrows = 0, wides = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                if (!used[i])
                {
                    continue;
                }

                if (widths[i] > threshold)
                {
                    wide += widths[i];
                    wides++;
                }
                else
                {
                    narrow += widths[i];
                    narrows++;
                }
            }

            threshold = (float)(((narrow / Math.Max(1, narrows)) + (wide / Math.Max(1, wides))) / 2);
        }

        // The space between characters has no width to meet.
        int[] modules = new int[widths.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            modules[i] = used[i] && widths[i] > threshold ? 3 : 1;
        }

        return new Reading(Threshold(widths, modules, used), modules);
    }

    /// <summary>
    /// Egami's own measure for two widths: how far each element is from the point halfway between the average narrow and wide
    /// widths, where it would read as the other, as a share of half their difference; half a narrow width at the least, so wide
    /// elements less than twice the narrow ones score lower.
    /// </summary>
    private static double Threshold(ReadOnlySpan<float> widths, ReadOnlySpan<int> modules, ReadOnlySpan<bool> used)
    {
        double narrow = 0, wide = 0;
        int narrows = 0, wides = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            if (!used[i])
            {
                continue;
            }

            if (modules[i] == 1)
            {
                narrow += widths[i];
                narrows++;
            }
            else
            {
                wide += widths[i];
                wides++;
            }
        }

        narrow /= Math.Max(1, narrows);
        wide /= Math.Max(1, wides);
        double threshold = (narrow + wide) / 2, room = Math.Max(wide - narrow, narrow) / 2;
        double value = 1;
        for (int i = 0; i < widths.Length; i++)
        {
            if (used[i])
            {
                value = Math.Min(value, (modules[i] == 1 ? threshold - widths[i] : widths[i] - threshold) / room);
            }
        }

        return value;
    }

    /// <summary>ITF: a start of four narrow elements, digit pairs of five bars and five spaces, and a stop of wide, narrow, narrow.</summary>
    private static Reading Itf(ReadOnlySpan<float> widths, int digits)
    {
        int pairs = (widths.Length - 7) / 10;
        if (pairs < 1 || widths.Length != (pairs * 10) + 7)
        {
            return Reading.Fail;
        }

        int[] modules = new int[widths.Length];
        modules.AsSpan().Fill(1);
        modules[^3] = 3;
        Span<float> bars = stackalloc float[5], spaces = stackalloc float[5];
        double value = 1;
        for (int i = 0; i < pairs; i++)
        {
            int at = 4 + (i * 10);
            for (int k = 0; k < 5; k++)
            {
                bars[k] = widths[at + (2 * k)];
                spaces[k] = widths[at + (2 * k) + 1];
            }

            int a = LinearDecoder.TwoOfFive(bars), b = LinearDecoder.TwoOfFive(spaces);
            if (a < 0 || b < 0)
            {
                return Reading.Fail;
            }

            // The two widest of each five are wide.
            bars.Sort();
            spaces.Sort();
            for (int k = 0; k < 10; k++)
            {
                modules[at + k] = widths[at + k] >= (k % 2 == 0 ? bars[3] : spaces[3]) ? 3 : 1;
            }

            // ITF-14 has its own formula (GS1 General Specifications 5.3.2.3).
            if (digits == 14)
            {
                value = Math.Min(value, Itf14Pair(bars, spaces));
            }
        }

        // ITF-14's start and stop, and every element of another ITF, are measured against the halfway point.
        Span<bool> used = new bool[widths.Length];
        used.Fill(true);
        if (digits == 14)
        {
            used[4..^3].Clear();
        }

        return new Reading(Math.Min(value, Threshold(widths, modules, used)), modules);
    }

    /// <summary>V1 (separation), V2 (uniformity) and V3 (narrowest element) of a digit pair's widths, sorted.</summary>
    private static double Itf14Pair(ReadOnlySpan<float> b, ReadOnlySpan<float> s)
    {
        double z = (b[0] + b[1] + b[2] + s[0] + s[1] + s[2]) / 6.0;
        double separation = (Math.Min(b[3] - b[2], s[3] - s[2]) / z) - 0.5;
        double uniformity = 1 - (Math.Max(Math.Max(b[4] - b[3], b[2] - b[0]), Math.Max(s[4] - s[3], s[2] - s[0])) / z);
        double narrowest = ((Math.Min(b[0], s[0]) / z) - 0.25) / 0.75;
        return Math.Min(1, Math.Min(separation, Math.Min(uniformity, narrowest)));
    }

    // ---- GS1 DataBar ----

    /// <summary>
    /// DataBar: read by the reader's own decoder from the line's elements, and, Egami's own, the edge distances against whole
    /// modules of the width that fits them best.
    /// </summary>
    private static bool DataBar(ReadOnlySpan<float> widths, BarcodeResult barcode, out double decodability, out double narrow)
    {
        decodability = 0;
        float smallest = float.MaxValue;
        for (int i = 0; i + 1 < widths.Length; i++)
        {
            smallest = MathF.Min(smallest, widths[i] + widths[i + 1]);
        }

        // The closest pair of edges is two modules apart.
        double module = smallest / 2.0;
        for (int pass = 0; pass < 4; pass++)
        {
            double total = 0, count = 0;
            for (int i = 0; i + 1 < widths.Length; i++)
            {
                double edge = widths[i] + widths[i + 1];
                total += edge;
                count += Math.Max(1, Math.Round(edge / module));
            }

            module = total / count;
        }

        narrow = module;
        double value = 1;
        for (int i = 0; i + 1 < widths.Length; i++)
        {
            double edge = (widths[i] + widths[i + 1]) / module;
            value = Math.Min(value, 1 - (2 * Math.Abs(edge - Math.Round(edge))));
        }

        decodability = value;
        return ReadsDataBar(widths, barcode, (float)module);
    }

    private static bool ReadsDataBar(ReadOnlySpan<float> widths, BarcodeResult barcode, float module)
    {
        // As the reader sees a line: light first, then the elements, both ways.
        float[] runs = new float[widths.Length + 2], offsets = new float[widths.Length + 3];
        var collector = new DataBarCollector();
        var found = new List<(DecodedData Data, Vector2 From, Vector2 To)>();
        for (int direction = 0; direction < 2; direction++)
        {
            int count = runs.Length;
            runs[0] = runs[^1] = 10 * module;
            for (int i = 0; i < widths.Length; i++)
            {
                runs[i + 1] = widths[direction == 0 ? i : widths.Length - 1 - i];
            }

            for (int i = 0; i < count; i++)
            {
                offsets[i + 1] = offsets[i] + runs[i];
            }

            if (barcode.Format == BarcodeFormat.DataBarLimited)
            {
                if (LinearDecoder.Read(runs.AsSpan(0, count), offsets.AsSpan(0, count + 1), barcode.Format)?.Data.Text == barcode.Text)
                {
                    return true;
                }
            }
            else
            {
                // The second way runs from the far end, so that both place a pair where it is on the line.
                Vector2 origin = direction == 0 ? Vector2.Zero : new Vector2(offsets[count], 0);
                collector.Add(runs.AsSpan(0, count), offsets.AsSpan(0, count + 1), origin, direction == 0 ? Vector2.UnitX : -Vector2.UnitX, barcode.Format, found);
            }
        }

        foreach ((DecodedData data, _, _) in found)
        {
            if (data.Text == barcode.Text)
            {
                return true;
            }
        }

        return false;
    }
}
