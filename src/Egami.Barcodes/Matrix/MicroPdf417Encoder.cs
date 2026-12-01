using Egami.Barcodes.ErrorCorrection;

namespace Egami.Barcodes.Matrix;

/// <summary>
/// MicroPDF417 (ISO/IEC 24728): PDF417's compaction, starting in byte compaction and without a length descriptor; one of 34
/// sizes of 1 to 4 data columns, padded with 900; PDF417's Reed-Solomon error correction with the size's fixed number of
/// check codewords; and rows of left row address pattern, data (a centre row address pattern among them for 3 and 4 columns),
/// right row address pattern and a one-module stop bar, without start and stop patterns.
/// </summary>
internal static class MicroPdf417Encoder
{
    /// <summary>How tall each row is, in modules: the standard's least, twice the module width.</summary>
    public const int RowHeight = 2;

    /// <summary>The most data codewords a symbol holds (the largest 4-column size).</summary>
    public const int MaxDataCodewords = 126;

    /// <summary>The symbol: its size (1 to 34), and the modules.</summary>
    public readonly record struct Result(int Size, BarcodeModules Modules);

    /// <summary>Returns the data columns of a size (1 to 34).</summary>
    public static int Columns(int size) => MicroPdf417Tables.Sizes[(size - 1) * 3];

    /// <summary>Returns the rows of a size.</summary>
    public static int Rows(int size) => MicroPdf417Tables.Sizes[((size - 1) * 3) + 1];

    /// <summary>Returns the error correction codewords of a size.</summary>
    public static int CheckCodewords(int size) => MicroPdf417Tables.Sizes[((size - 1) * 3) + 2];

    /// <summary>Returns the data codewords a size holds.</summary>
    public static int DataCodewords(int size) => (Columns(size) * Rows(size)) - CheckCodewords(size);

    /// <summary>Returns the width of a symbol with this many data columns, in modules: 38, 55, 82 or 99.</summary>
    public static int Width(int columns) => columns switch { 1 => 38, 2 => 55, 3 => 82, _ => 99 };

    /// <summary>Encodes the bytes in the size zint picks for them, or the smallest of the given columns that holds them; null when they do not fit.</summary>
    public static Result? Encode(byte[] data, int eci, int? columns)
    {
        List<int> codewords = Pdf417Encoder.HighLevel(data, eci, micro: true);
        return Pick(codewords.Count, columns) is int size ? new Result(size, Build(size, codewords)) : null;
    }

    /// <summary>The size for a number of data codewords: zint's automatic choice, or the fewest rows of the given columns.</summary>
    public static int? Pick(int count, int? columns)
    {
        if (columns is int c)
        {
            for (int size = 1; size <= 34; size++)
            {
                if (Columns(size) == c && DataCodewords(size) >= count)
                {
                    return size;
                }
            }

            return null;
        }

        ReadOnlySpan<byte> limits = MicroPdf417Tables.AutoLimits;
        for (int i = 0; i < limits.Length; i++)
        {
            if (limits[i] >= count)
            {
                return MicroPdf417Tables.AutoSizes[i];
            }
        }

        return null;
    }

    /// <summary>Pads the data codewords, adds the check codewords and draws the rows.</summary>
    public static BarcodeModules Build(int size, IReadOnlyList<int> data)
    {
        int columns = Columns(size), rows = Rows(size), check = CheckCodewords(size), dataCount = (columns * rows) - check;
        int[] all = new int[columns * rows];
        for (int i = 0; i < data.Count; i++)
        {
            all[i] = data[i];
        }

        all.AsSpan(data.Count, dataCount - data.Count).Fill(900);
        ReedSolomon.Encode(GaloisField.Pdf417, all.AsSpan(0, dataCount), all.AsSpan(dataCount));

        int width = Width(columns);
        bool[] dark = new bool[width * rows * RowHeight];
        ReadOnlySpan<byte> starts = MicroPdf417Tables.RowStarts.Slice((size - 1) * 4, 4);
        for (int row = 0; row < rows; row++)
        {
            int left = Next(starts[0], row), centre = Next(starts[1], row), right = Next(starts[2], row), cluster = (starts[3] + row) % 3;
            int start = row * RowHeight * width, x = start;
            x = Put(dark, x, MicroPdf417Tables.SidePatterns[left - 1], 10);
            for (int c = 0; c < columns; c++)
            {
                // The centre pattern goes after the first column of 3, after the second of 4.
                if ((columns == 3 && c == 1) || (columns == 4 && c == 2))
                {
                    x = Put(dark, x, MicroPdf417Tables.CentrePatterns[centre - 1], 10);
                }

                x = Put(dark, x, Pdf417Tables.Patterns[(cluster * 929) + all[(row * columns) + c]] << 1, 17);
            }

            x = Put(dark, x, MicroPdf417Tables.SidePatterns[right - 1], 10);
            Put(dark, x, 1, 1);
            for (int copy = 1; copy < RowHeight; copy++)
            {
                Array.Copy(dark, start, dark, start + (copy * width), width);
            }
        }

        return BarcodeModules.Wrap(width, rows * RowHeight, dark);
    }

    /// <summary>A row address pattern number (1 to 52) some rows on from the first row's.</summary>
    public static int Next(int first, int rows) => ((first - 1 + rows) % 52) + 1;

    private static int Put(bool[] dark, int x, int value, int bits)
    {
        for (int i = bits - 1; i >= 0; i--)
        {
            dark[x++] = ((value >> i) & 1) != 0;
        }

        return x;
    }
}
