namespace Egami.Barcodes;

/// <summary>
/// How <see cref="Barcode.MaxiCode(string, MaxiCodeOptions?)"/> makes a symbol: the mode, and for the carrier modes 2 and 3
/// the postal code, country and class of service its primary message holds.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-maxicode"/>
/// </example>
public sealed record class MaxiCodeOptions
{
    /// <summary>Gets the defaults: mode 4, no postal code.</summary>
    public static MaxiCodeOptions Default { get; } = new();

    /// <summary>
    /// Gets the mode (ISO/IEC 16023 4.9): 2 for a numeric postal code of up to 9 digits, 3 for an alphanumeric one of up to 6
    /// characters (both structured carrier messages, as UPS uses them), 4 for standard error correction, 5 for enhanced error
    /// correction, 6 for programming a reader; or <see langword="null"/>, the default, for 2 or 3 when
    /// <see cref="PostalCode"/> is set (2 when it is all digits) and 4 otherwise.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 2 to 6.</exception>
    public int? Mode
    {
        get;
        init => field = value is null or (>= 2 and <= 6) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The mode must be 2 to 6.");
    }

    /// <summary>
    /// Gets the postal code of modes 2 and 3: 1 to 9 digits in mode 2, 1 to 6 characters of Code Set A (capital letters, digits,
    /// space and the punctuation of ISO/IEC 16023 Annex A) in mode 3, where small letters are written as capitals and a shorter
    /// code is padded with spaces. In mode 2 a 5-digit code with country 840 (the United States) gets the four zeros of an
    /// unknown ZIP+4. <see langword="null"/>, the default, for none.
    /// </summary>
    public string? PostalCode { get; init; }

    /// <summary>Gets the ISO 3166 numeric country code of modes 2 and 3, 0 to 999; 0 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 0 to 999.</exception>
    public int CountryCode
    {
        get;
        init => field = value is >= 0 and <= 999 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The country code must be 0 to 999.");
    }

    /// <summary>Gets the carrier's class of service of modes 2 and 3, 0 to 999; 0 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 0 to 999.</exception>
    public int ServiceClass
    {
        get;
        init => field = value is >= 0 and <= 999 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The service class must be 0 to 999.");
    }
}
