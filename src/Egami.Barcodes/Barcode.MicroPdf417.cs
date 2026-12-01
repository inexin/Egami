using System.Text;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Makes a MicroPDF417 symbol (ISO/IEC 24728), the small form of PDF417 for small items: 1 to 4 data columns and 4 to 44
    /// rows, 38 to 99 modules wide, without start and stop patterns. Text, numeric and byte compaction are chosen run by run as
    /// for <see cref="Pdf417(string, Pdf417Options?)"/>. Text in ISO 8859-1 is written as it is; other text as UTF-8 with
    /// ECI 26 before it. Each row is 2 modules tall. At most 126 data codewords fit: about 366 digits, 250 text characters or
    /// 150 bytes.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="options">The columns, or <see langword="null"/> for <see cref="MicroPdf417Options.Default"/>: the size chosen from the data.</param>
    /// <returns>The barcode.</returns>
    /// <exception cref="ArgumentException">The text is empty or does not fit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-micro-pdf417"/>
    /// </example>
    public static Barcode MicroPdf417(string text, MicroPdf417Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            throw new ArgumentException("The text is empty.", nameof(text));
        }

        bool latin1 = !text.AsSpan().ContainsAnyExceptInRange('\0', '\xFF');
        return FromMicroPdf417(latin1 ? Encoding.Latin1.GetBytes(text) : Encoding.UTF8.GetBytes(text), latin1 ? 0 : 26, options, nameof(text));
    }

    /// <summary>Makes a MicroPDF417 symbol from bytes, without an ECI.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="options">The columns, or <see langword="null"/> for <see cref="MicroPdf417Options.Default"/>.</param>
    /// <returns>The barcode, with no human-readable text.</returns>
    /// <exception cref="ArgumentException">There are no bytes, or they do not fit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-micro-pdf417"/>
    /// </example>
    public static Barcode MicroPdf417(ReadOnlySpan<byte> data, MicroPdf417Options? options = null)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentException("There is no data.", nameof(data));
        }

        return FromMicroPdf417(data.ToArray(), 0, options, nameof(data));
    }

    private static Barcode FromMicroPdf417(byte[] data, int eci, MicroPdf417Options? options, string parameter)
    {
        options ??= MicroPdf417Options.Default;
        MicroPdf417Encoder.Result result = (data.Length <= 400 ? MicroPdf417Encoder.Encode(data, eci, options.Columns) : null)
            ?? throw new ArgumentException(options.Columns is int columns
                ? $"The data does not fit in a MicroPDF417 symbol of {columns} columns."
                : "The data does not fit in a MicroPDF417 symbol, which holds at most 126 codewords.", parameter);
        return new Barcode(BarcodeFormat.MicroPdf417, result.Modules, 1, null);
    }
}
