using System.Numerics;

using Egami.Barcodes.ErrorCorrection;
using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Reading;

/// <summary>
/// Reads MicroPDF417 (ISO/IEC 24728) from scan lines across its rows: the left row address pattern, the codewords (with the
/// centre row address pattern among them for 3 and 4 columns), the right row address pattern and the stop bar. The three row
/// address patterns and the codewords' cluster give each line's size and row; a vote per cell over all lines, Reed-Solomon with
/// the unread cells as erasures, and PDF417's compaction starting in byte compaction.
/// </summary>
internal static class MicroPdf417Decoder
{
    private static readonly Lazy<(Dictionary<int, int> Side, Dictionary<int, int> Centre)> s_patterns = new(() =>
    {
        var side = new Dictionary<int, int>(52);
        var centre = new Dictionary<int, int>(52);
        for (int i = 0; i < 52; i++)
        {
            side[MicroPdf417Tables.SidePatterns[i]] = i + 1;
            centre[MicroPdf417Tables.CentrePatterns[i]] = i + 1;
        }

        return (side, centre);
    });

    /// <summary>
    /// One scan line across a row: its data columns, the left, centre (0 without one) and right row address patterns (1 to 52),
    /// the codewords' cluster index (0 to 2), the codewords (-1 where one did not read) and where the row starts and ends.
    /// </summary>
    internal readonly record struct Line(int Columns, int Left, int Centre, int Right, int Cluster, int[] Codewords, float Y, float Start, float End);

    /// <summary>Reads one row from a line of dark and light runs (dark first at <paramref name="firstDark"/>), left to right.</summary>
    internal static Line? ReadLine(ReadOnlySpan<int> runs, int firstDark, float y, ReadOnlySpan<int> positions)
    {
        for (int s = firstDark; s + 21 <= runs.Length; s += 2)
        {
            if (Rap(runs.Slice(s, 6), centre: false) is not int left)
            {
                continue;
            }

            float unit = Sum(runs.Slice(s, 6)) / 10f;
            for (int columns = 4; columns >= 1; columns--)
            {
                if (Row(runs, s, left, columns, unit) is (int centre, int right, int cluster, int[] codewords, int end)
                    && Rows(columns, left, centre, right, cluster).Count > 0)
                {
                    return new Line(columns, left, centre, right, cluster, codewords, y, positions[s], positions[Math.Min(end, positions.Length - 1)]);
                }
            }
        }

        return null;
    }

    /// <summary>The left or right row address pattern (1 to 52) six runs make, or null.</summary>
    internal static int? SideRap(ReadOnlySpan<int> runs) => Rap(runs, centre: false);

    /// <summary>Whether eight runs make a codeword about 17 modules of the given width long.</summary>
    internal static bool IsCodeword(ReadOnlySpan<int> runs, float unit) => Near(runs, 17, unit) && Pdf417Decoder.Codeword(runs) is not null;

    /// <summary>The total width of runs.</summary>
    internal static int Width(ReadOnlySpan<int> runs) => Sum(runs);

    /// <summary>The rest of a row after its left row address pattern, for a number of data columns; null when it does not fit.</summary>
    private static (int Centre, int Right, int Cluster, int[] Codewords, int End)? Row(ReadOnlySpan<int> runs, int s, int left, int columns, float unit)
    {
        int at = s + 6, centre = 0;
        int[] codewords = new int[columns];
        Span<int> clusters = stackalloc int[3];
        for (int c = 0; c < columns; c++)
        {
            if ((columns == 3 && c == 1) || (columns == 4 && c == 2))
            {
                if (at + 6 > runs.Length || !Near(runs.Slice(at, 6), 10, unit) || Rap(runs.Slice(at, 6), centre: true) is not int found)
                {
                    return null;
                }

                centre = found;
                at += 6;
            }

            if (at + 8 > runs.Length || !Near(runs.Slice(at, 8), 17, unit))
            {
                return null;
            }

            if (Pdf417Decoder.Codeword(runs.Slice(at, 8)) is int value)
            {
                codewords[c] = value;
                clusters[value >> 10]++;
            }
            else
            {
                codewords[c] = -1;
            }

            at += 8;
        }

        // The right row address pattern and the one-module stop bar.
        if (at + 7 > runs.Length || !Near(runs.Slice(at, 6), 10, unit) || Rap(runs.Slice(at, 6), centre: false) is not int right
            || runs[at + 6] < unit * 0.3f || runs[at + 6] > unit * 2.2f)
        {
            return null;
        }

        int cluster = clusters[0] >= clusters[1] && clusters[0] >= clusters[2] ? 0 : clusters[1] >= clusters[2] ? 1 : 2;
        if (clusters[cluster] == 0)
        {
            return null;
        }

        for (int c = 0; c < columns; c++)
        {
            codewords[c] = codewords[c] >= 0 && codewords[c] >> 10 == cluster ? codewords[c] & 0x3FF : -1;
        }

        return (centre, right, cluster, codewords, at + 7);
    }

    /// <summary>Whether runs span about the modules expected at the row's module width.</summary>
    private static bool Near(ReadOnlySpan<int> runs, int modules, float unit)
    {
        float total = Sum(runs);
        return total > modules * unit * 0.7f && total < modules * unit * 1.35f;
    }

    private static int Sum(ReadOnlySpan<int> runs)
    {
        int total = 0;
        foreach (int r in runs)
        {
            total += r;
        }

        return total;
    }

    /// <summary>The row address pattern (1 to 52) six runs make, side or centre; null when they make none.</summary>
    private static int? Rap(ReadOnlySpan<int> runs, bool centre)
    {
        if (Pdf417Decoder.Pattern(runs, 10, 6) is not int pattern)
        {
            return null;
        }

        return (centre ? s_patterns.Value.Centre : s_patterns.Value.Side).TryGetValue(pattern, out int found) ? found : null;
    }

    /// <summary>The sizes (1 to 34) and rows a line's row address patterns and cluster fit.</summary>
    private static List<(int Size, int Row)> Rows(int columns, int left, int centre, int right, int cluster)
    {
        var fits = new List<(int, int)>();
        ReadOnlySpan<byte> starts = MicroPdf417Tables.RowStarts;
        for (int size = 1; size <= 34; size++)
        {
            if (MicroPdf417Encoder.Columns(size) != columns)
            {
                continue;
            }

            int rows = MicroPdf417Encoder.Rows(size), first = starts[(size - 1) * 4];
            int row = (left - first + 52) % 52;
            if (row < rows && MicroPdf417Encoder.Next(starts[((size - 1) * 4) + 2], row) == right
                && (centre == 0 || MicroPdf417Encoder.Next(starts[((size - 1) * 4) + 1], row) == centre)
                && (starts[((size - 1) * 4) + 3] + row) % 3 == cluster)
            {
                fits.Add((size, row));
            }
        }

        return fits;
    }

    /// <summary>Puts lines together into a symbol and decodes it.</summary>
    internal static DecodedData? Decode(IReadOnlyList<Line> lines, out Vector2[] corners)
    {
        corners = [];
        var fits = new List<(int Size, int Row)>[lines.Count];
        var votes = new Dictionary<int, int>();
        var lastRow = new Dictionary<int, int>();
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            fits[i] = Rows(line.Columns, line.Left, line.Centre, line.Right, line.Cluster);
            foreach ((int size, int row) in fits[i])
            {
                votes[size] = votes.GetValueOrDefault(size) + 1;
                lastRow[size] = Math.Max(lastRow.GetValueOrDefault(size), row);
            }
        }

        // Sizes that share their first rows' patterns get the same votes from those rows; one whose last row was seen, the
        // fewest rows first among them, is tried first, and Reed-Solomon tells.
        foreach (int size in votes.Keys.OrderByDescending(k => votes[k]).ThenByDescending(k => lastRow[k] == MicroPdf417Encoder.Rows(k) - 1).ThenBy(MicroPdf417Encoder.Rows).Take(3))
        {
            if (Decode(lines, fits, size, out corners) is DecodedData data)
            {
                return data;
            }
        }

        corners = [];
        return null;
    }

    private static DecodedData? Decode(IReadOnlyList<Line> lines, List<(int Size, int Row)>[] fits, int size, out Vector2[] corners)
    {
        corners = [];
        int columns = MicroPdf417Encoder.Columns(size), rows = MicroPdf417Encoder.Rows(size), check = MicroPdf417Encoder.CheckCodewords(size);
        var cells = new Dictionary<int, int>[rows * columns];
        float top = float.MaxValue, bottom = float.MinValue, left = float.MaxValue, right = float.MinValue;
        for (int i = 0; i < lines.Count; i++)
        {
            int row = -1;
            foreach ((int s, int r) in fits[i])
            {
                if (s == size)
                {
                    row = r;
                }
            }

            if (row < 0)
            {
                continue;
            }

            Line line = lines[i];
            for (int c = 0; c < columns; c++)
            {
                int value = line.Codewords[c];
                if (value >= 0)
                {
                    Dictionary<int, int> cell = cells[(row * columns) + c] ??= [];
                    cell[value] = cell.GetValueOrDefault(value) + 1;
                }
            }

            top = MathF.Min(top, line.Y);
            bottom = MathF.Max(bottom, line.Y);
            left = MathF.Min(left, line.Start);
            right = MathF.Max(right, line.End);
        }

        int[] codewords = new int[rows * columns];
        var erasures = new List<int>();
        for (int i = 0; i < codewords.Length; i++)
        {
            if (cells[i] is null)
            {
                erasures.Add(i);
            }
            else
            {
                codewords[i] = cells[i].MaxBy(kv => kv.Value).Key;
            }
        }

        if (erasures.Count > check)
        {
            return null;
        }

        int corrected = ReedSolomon.Decode(GaloisField.Pdf417, codewords, check, [.. erasures]);
        if (corrected < 0)
        {
            return null;
        }

        corners = [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
        int total = rows * columns;
        return Pdf417Decoder.Parse(codewords.AsSpan(0, total - check), micro: true) is DecodedData parsed
            ? parsed with
            {
                ErrorsCorrected = corrected,
                Version = size,
                ErrorLevel = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{check * 100 / total}%"),
                SymbolSize = new Size(columns, rows),
            }
            : null;
    }
}
