namespace Egami.Barcodes;

/// <summary>
/// The Macro PDF417 control block fields <see cref="Barcode.Pdf417Sequence(string, int, Pdf417Options?, MacroPdf417Options?)"/>
/// writes in every segment besides its index; every unset property is chosen automatically.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-pdf417-sequence"/>
/// </example>
public sealed record class MacroPdf417Options
{
    /// <summary>Gets the defaults.</summary>
    public static MacroPdf417Options Default { get; } = new();

    /// <summary>
    /// Gets the file ID the segments share: 3 to 30 digits, a multiple of three, each three of them 000 to 899; or
    /// <see langword="null"/>, the default, for six digits made from a hash of the message, so that different messages get
    /// different IDs.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not such digits.</exception>
    public string? FileId
    {
        get;
        init
        {
            if (value is not null && (value.Length is < 3 or > 30 || value.Length % 3 != 0 || !value.All(char.IsAsciiDigit)
                || Enumerable.Range(0, value.Length / 3).Any(i => string.CompareOrdinal(value, i * 3, "899", 0, 3) > 0)))
            {
                throw new ArgumentException("The file ID must be 3 to 30 digits, a multiple of three, each three 000 to 899.", nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the file name every segment names, printable ASCII (tab, line feed and carriage return too), or
    /// <see langword="null"/>, the default, for none.
    /// </summary>
    /// <exception cref="ArgumentException">The value has other characters.</exception>
    public string? FileName
    {
        get;
        init => field = value is null || value.All(c => c is '\t' or '\n' or '\r' or (>= ' ' and <= '~'))
            ? value
            : throw new ArgumentException("The file name must be printable ASCII.", nameof(value));
    }

    /// <summary>Gets a value indicating whether every segment names the number of segments, as zint writes it; on by default.</summary>
    public bool SegmentCount { get; init; } = true;
}
