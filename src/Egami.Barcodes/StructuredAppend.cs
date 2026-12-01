namespace Egami.Barcodes;

/// <summary>
/// Where a symbol stands in a structured append sequence: a QR Code part (ISO/IEC 18004 8.2) or a Macro PDF417 segment (ISO/IEC
/// 15438 Annex H). Each part is read as its own <see cref="BarcodeResult"/>; <see cref="BarcodeResult.Join"/> puts a complete
/// set back together.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-read-sequence"/>
/// </example>
public sealed record class StructuredAppend
{
    /// <summary>Gets the part's position in the sequence, from 0.</summary>
    public required int Position { get; init; }

    /// <summary>
    /// Gets the number of parts: always given for QR Code, and for Macro PDF417 when the segment names it (else
    /// <see langword="null"/>).
    /// </summary>
    public int? Count { get; init; }

    /// <summary>
    /// Gets what the parts of one sequence share: for QR Code the parity of the whole message (0 to 255) as decimal digits, for
    /// Macro PDF417 the file ID, its codewords as three digits each.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>Gets a value indicating whether the part says it is the last (Macro PDF417's terminator; for QR Code, the last position).</summary>
    public bool IsLast { get; init; }

    /// <summary>Gets the file name a Macro PDF417 segment names, or <see langword="null"/>.</summary>
    public string? FileName { get; init; }
}
