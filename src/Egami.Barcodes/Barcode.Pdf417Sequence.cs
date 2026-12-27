using System.Text;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Splits text over a Macro PDF417 sequence (ISO/IEC 15438 Annex H) of 2 to 99999 PDF417 symbols, each with a control block
    /// that gives its segment index, the file ID and the optional fields <paramref name="macro"/> asks for, so that a reader can
    /// put the message back together. The text is written as <see cref="Pdf417(string, Pdf417Options?)"/> writes it and cut
    /// between characters where the segments take about the same number of codewords; every segment gets the options.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="count">The number of symbols, 2 to 99999.</param>
    /// <param name="options">The columns, error level and compact form of every symbol, or <see langword="null"/> for <see cref="Pdf417Options.Default"/>.</param>
    /// <param name="macro">The file ID, file name and segment count, or <see langword="null"/> for <see cref="MacroPdf417Options.Default"/>.</param>
    /// <returns>The symbols, in order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not 2 to 99999.</exception>
    /// <exception cref="ArgumentException">The text has fewer characters than symbols, or a segment does not fit in a symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-pdf417-sequence"/>
    /// </example>
    public static IReadOnlyList<Barcode> Pdf417Sequence(string text, int count, Pdf417Options? options = null, MacroPdf417Options? macro = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckPdf417Count(count);
        CheckPdf417Length(text.Length, count, nameof(text));
        bool latin1 = !text.AsSpan().ContainsAnyExceptInRange('\0', '\xFF');
        Encoding encoding = latin1 ? Encoding.Latin1 : Encoding.UTF8;
        var bytes = new List<byte>();
        var cuts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            bytes.AddRange(encoding.GetBytes(text.Substring(i, char.IsSurrogatePair(text, i) ? 2 : 1)));
            cuts.Add(bytes.Count);
        }

        return Pdf417Parts([.. bytes], cuts, count, latin1 ? 0 : 26, options, macro, nameof(text));
    }

    /// <summary>
    /// Splits bytes over a Macro PDF417 sequence of 2 to 99999 PDF417 symbols, as
    /// <see cref="Pdf417Sequence(string, int, Pdf417Options?, MacroPdf417Options?)"/> splits text, without an ECI.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <param name="count">The number of symbols, 2 to 99999.</param>
    /// <param name="options">The columns, error level and compact form of every symbol, or <see langword="null"/> for <see cref="Pdf417Options.Default"/>.</param>
    /// <param name="macro">The file ID, file name and segment count, or <see langword="null"/> for <see cref="MacroPdf417Options.Default"/>.</param>
    /// <returns>The symbols, in order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not 2 to 99999.</exception>
    /// <exception cref="ArgumentException">There are fewer bytes than symbols, or a segment does not fit in a symbol.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-pdf417-sequence"/>
    /// </example>
    public static IReadOnlyList<Barcode> Pdf417Sequence(ReadOnlySpan<byte> data, int count, Pdf417Options? options = null, MacroPdf417Options? macro = null)
    {
        CheckPdf417Count(count);
        CheckPdf417Length(data.Length, count, nameof(data));
        return Pdf417Parts(data.ToArray(), [.. Enumerable.Range(0, data.Length + 1)], count, 0, options, macro, nameof(data));
    }

    private static void CheckPdf417Count(int count)
    {
        if (count is < 2 or > 99999)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "A Macro PDF417 sequence has 2 to 99999 symbols.");
        }
    }

    /// <summary>The most data codewords of a PDF417 symbol; none holds more than three bytes of data.</summary>
    private const int Pdf417Codewords = 929;

    private static void CheckPdf417Length(int length, int count, string parameter)
    {
        if (length > (long)count * Pdf417Codewords * 3)
        {
            throw new ArgumentException($"The data does not fit in {count} PDF417 symbols.", parameter);
        }
    }

    private static List<Barcode> Pdf417Parts(byte[] data, List<int> cuts, int count, int eci, Pdf417Options? options, MacroPdf417Options? macro, string parameter)
    {
        options ??= Pdf417Options.Default;
        macro ??= MacroPdf417Options.Default;
        string fileId = macro.FileId ?? HashId(data);
        byte[]? fileName = macro.FileName is string name ? Encoding.ASCII.GetBytes(name) : null;
        int blockLength = Pdf417Encoder.Macro(0, count, fileId, fileName, macro.SegmentCount).Count;
        List<(int Start, int End)> parts = Split(cuts, count, (start, end) => Pdf417Encoder.HighLevel(data[start..end], eci).Count + blockLength, Pdf417Codewords, limit => 3 * limit, parameter);
        var symbols = new List<Barcode>(count);
        for (int i = 0; i < parts.Count; i++)
        {
            (int start, int end) = parts[i];
            List<int> block = Pdf417Encoder.Macro(i, count, fileId, fileName, macro.SegmentCount);
            Pdf417Encoder.Result result = Pdf417Encoder.Encode(data[start..end], eci, options.Columns, options.ErrorLevel, options.Compact, block)
                ?? throw new ArgumentException($"Segment {i + 1} of {count} does not fit in a PDF417 symbol with these options.", parameter);
            symbols.Add(new Barcode(BarcodeFormat.Pdf417, result.Modules, 2, null));
        }

        return symbols;
    }

    /// <summary>Six digits from an FNV-1a hash of the message: two codewords of 000 to 899.</summary>
    private static string HashId(byte[] data)
    {
        uint hash = 2166136261;
        foreach (byte b in data)
        {
            hash = (hash ^ b) * 16777619;
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{hash % 900:D3}{hash / 900 % 900:D3}");
    }
}
