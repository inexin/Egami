using System.Numerics;

namespace Egami.Barcodes;

/// <summary>A barcode found in an image: what it is, what it holds and where it is.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read"/>
/// </example>
public sealed class BarcodeResult
{
    internal BarcodeResult(BarcodeFormat format, string text, byte[] bytes, Vector2[] corners)
    {
        Format = format;
        Text = text;
        Bytes = bytes;
        Corners = corners;
    }

    /// <summary>Gets the symbology.</summary>
    public BarcodeFormat Format { get; }

    /// <summary>
    /// Gets the text: the data decoded with the symbol's ECI or, without one, as ISO 8859-1 (or UTF-8 or Shift JIS when the bytes
    /// are clearly that). GS1 data is in its human-readable form, such as <c>(01)09501101530003(10)AB12</c>. For EAN and UPC,
    /// the main digits only; an add-on is in <see cref="AddOn"/>.
    /// </summary>
    public string Text { get; }

    /// <summary>Gets the bytes the symbol holds, before any character set is applied; GS1 separators are byte 29.</summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <summary>
    /// Gets the symbol's corners in image coordinates (pixels), clockwise from the top left of the symbol as it reads; for a
    /// linear symbol, the ends of the scan line(s) it was read on.
    /// </summary>
    public IReadOnlyList<Vector2> Corners { get; }

    /// <summary>Gets the Extended Channel Interpretation the symbol named, or <see langword="null"/>.</summary>
    public int? Eci { get; init; }

    /// <summary>Gets the GS1 element strings when the symbol is GS1 data (GS1-128, GS1 QR, GS1 Data Matrix), or <see langword="null"/>.</summary>
    public IReadOnlyList<Gs1ElementString>? Gs1 { get; init; }

    /// <summary>Gets the number of codewords error correction restored (0 for linear symbols).</summary>
    public int ErrorsCorrected { get; init; }

    /// <summary>Gets a value indicating whether the symbol was light on dark.</summary>
    public bool Inverted { get; init; }

    /// <summary>Gets a value indicating whether the symbol was mirrored.</summary>
    public bool Mirrored { get; init; }

    /// <summary>Gets the digits of an EAN-2 or EAN-5 add-on read after an EAN or UPC symbol, or <see langword="null"/> when there is none.</summary>
    public string? AddOn { get; init; }

    /// <summary>
    /// Gets the symbol's version: 1 to 40 for QR Code, 1 to 4 for Micro QR M1 to M4, 1 to 34 for MicroPDF417's sizes, the
    /// layers for Aztec (1 to 4 compact, 1 to 32 full-range; <see cref="SymbolSize"/> tells them apart), the mode for MaxiCode
    /// (2 to 6, where 5 has enhanced error correction); <see langword="null"/> for symbologies without one, and for an Aztec
    /// rune.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-details"/>
    /// </example>
    public int? Version { get; init; }

    /// <summary>
    /// Gets the error correction level as the symbology names it: <c>L</c>, <c>M</c>, <c>Q</c> or <c>H</c> for QR Code and
    /// Micro QR (<see langword="null"/> for M1, which only detects errors), <c>0</c> to <c>8</c> for PDF417, and for
    /// MicroPDF417 and Aztec the share of the codewords that are check codewords, such as <c>23%</c>; <see langword="null"/>
    /// for symbologies without levels.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-details"/>
    /// </example>
    public string? ErrorLevel { get; init; }

    /// <summary>
    /// Gets the size of a 2D symbol in modules, without its quiet zone (width x height, so columns x rows for Data Matrix's
    /// rectangles); for PDF417 and MicroPDF417 its data columns and rows, in codewords. <see langword="null"/> for linear
    /// symbols.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-details"/>
    /// </example>
    public Size? SymbolSize { get; init; }

    /// <summary>
    /// Gets where the symbol stands in a structured append sequence (a QR Code part or a Macro PDF417 segment), or
    /// <see langword="null"/> when it is not part of one. Each part is its own result; <see cref="Join"/> puts a complete set
    /// back together.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-sequence"/>
    /// </example>
    public StructuredAppend? StructuredAppend { get; init; }

    /// <summary>
    /// Puts the parts of a structured append sequence back into one result: the parts' bytes in order, as text with their ECI
    /// (or, without one, as UTF-8 when the bytes are clearly that, else the parts' texts joined). The parts may come in any order
    /// and from different images; one part read twice counts once. The result has the format, ECI, corners and orientation of
    /// the first part, the errors corrected in all of them and no <see cref="StructuredAppend"/>.
    /// </summary>
    /// <param name="parts">The parts, such as every result of one or more reads.</param>
    /// <returns>
    /// The whole message, or <see langword="null"/> when the parts are not one complete sequence: a part missing or without
    /// <see cref="StructuredAppend"/>, parts of different formats or IDs, two different parts at one position, a Macro PDF417
    /// sequence whose length no segment gives, or a QR Code message whose parity is not the one its parts name.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="parts"/> or one of them is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-sequence"/>
    /// </example>
    public static BarcodeResult? Join(IEnumerable<BarcodeResult> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        List<BarcodeResult> list = [.. parts];
        if (list.Count == 0)
        {
            return null;
        }

        BarcodeResult first = list[0] ?? throw new ArgumentNullException(nameof(parts), "A part is null.");
        if (first.StructuredAppend is not StructuredAppend head)
        {
            return null;
        }

        // The count any part names, else the position after the part that says it is last.
        int? count = null;
        string? fileName = null;
        foreach (BarcodeResult part in list)
        {
            ArgumentNullException.ThrowIfNull(part, nameof(parts));
            if (part.StructuredAppend is not StructuredAppend info || part.Format != first.Format || info.Id != head.Id)
            {
                return null;
            }

            int? named = info.Count ?? (info.IsLast ? info.Position + 1 : null);
            if (named is int n)
            {
                if (count is int c && c != n)
                {
                    return null;
                }

                count = n;
            }

            fileName ??= info.FileName;
        }

        if (count is not int total || total < 1)
        {
            return null;
        }

        var ordered = new BarcodeResult?[total];
        foreach (BarcodeResult part in list)
        {
            int position = part.StructuredAppend!.Position;
            if (position >= total)
            {
                return null;
            }

            if (ordered[position] is BarcodeResult seen)
            {
                if (!seen.Bytes.Span.SequenceEqual(part.Bytes.Span))
                {
                    return null;
                }

                continue;
            }

            ordered[position] = part;
        }

        if (ordered.Any(p => p is null))
        {
            return null;
        }

        var bytes = new List<byte>();
        int errors = 0;
        foreach (BarcodeResult part in ordered!)
        {
            bytes.AddRange(part.Bytes.Span);
            errors += part.ErrorsCorrected;
        }

        byte[] all = [.. bytes];
        if (first.Format == BarcodeFormat.Qr)
        {
            int parity = 0;
            foreach (byte b in all)
            {
                parity ^= b;
            }

            if (parity.ToString(System.Globalization.CultureInfo.InvariantCulture) != head.Id)
            {
                return null;
            }
        }

        string text = first.Eci is int eci && ordered.All(p => p!.Eci == eci)
            ? Reading.TextBuilder.EncodingFor(eci).GetString(all)
            : ordered.All(p => p!.Eci is null) && Reading.TextBuilder.LooksLikeUtf8(all)
            ? System.Text.Encoding.UTF8.GetString(all)
            : string.Concat(ordered.Select(p => p!.Text));
        return new BarcodeResult(first.Format, text, all, [.. first.Corners])
        {
            Eci = first.Eci,
            ErrorsCorrected = errors,
            Inverted = first.Inverted,
            Mirrored = first.Mirrored,
        };
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Format}: {Text}";
}
