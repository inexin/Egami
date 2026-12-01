namespace Egami.Barcodes;

/// <summary>
/// The 32 sizes of a Rectangular Micro QR Code (rMQR, ISO/IEC 23941), named by height and width in modules; the value is the
/// version, as <see cref="BarcodeResult.Version"/> gives it.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-rmqr"/>
/// </example>
public enum RmqrSize
{
    /// <summary>7 modules high, 43 wide (version 1).</summary>
    R7x43 = 1,

    /// <summary>7 modules high, 59 wide (version 2).</summary>
    R7x59 = 2,

    /// <summary>7 modules high, 77 wide (version 3).</summary>
    R7x77 = 3,

    /// <summary>7 modules high, 99 wide (version 4).</summary>
    R7x99 = 4,

    /// <summary>7 modules high, 139 wide (version 5).</summary>
    R7x139 = 5,

    /// <summary>9 modules high, 43 wide (version 6).</summary>
    R9x43 = 6,

    /// <summary>9 modules high, 59 wide (version 7).</summary>
    R9x59 = 7,

    /// <summary>9 modules high, 77 wide (version 8).</summary>
    R9x77 = 8,

    /// <summary>9 modules high, 99 wide (version 9).</summary>
    R9x99 = 9,

    /// <summary>9 modules high, 139 wide (version 10).</summary>
    R9x139 = 10,

    /// <summary>11 modules high, 27 wide (version 11).</summary>
    R11x27 = 11,

    /// <summary>11 modules high, 43 wide (version 12).</summary>
    R11x43 = 12,

    /// <summary>11 modules high, 59 wide (version 13).</summary>
    R11x59 = 13,

    /// <summary>11 modules high, 77 wide (version 14).</summary>
    R11x77 = 14,

    /// <summary>11 modules high, 99 wide (version 15).</summary>
    R11x99 = 15,

    /// <summary>11 modules high, 139 wide (version 16).</summary>
    R11x139 = 16,

    /// <summary>13 modules high, 27 wide (version 17).</summary>
    R13x27 = 17,

    /// <summary>13 modules high, 43 wide (version 18).</summary>
    R13x43 = 18,

    /// <summary>13 modules high, 59 wide (version 19).</summary>
    R13x59 = 19,

    /// <summary>13 modules high, 77 wide (version 20).</summary>
    R13x77 = 20,

    /// <summary>13 modules high, 99 wide (version 21).</summary>
    R13x99 = 21,

    /// <summary>13 modules high, 139 wide (version 22).</summary>
    R13x139 = 22,

    /// <summary>15 modules high, 43 wide (version 23).</summary>
    R15x43 = 23,

    /// <summary>15 modules high, 59 wide (version 24).</summary>
    R15x59 = 24,

    /// <summary>15 modules high, 77 wide (version 25).</summary>
    R15x77 = 25,

    /// <summary>15 modules high, 99 wide (version 26).</summary>
    R15x99 = 26,

    /// <summary>15 modules high, 139 wide (version 27).</summary>
    R15x139 = 27,

    /// <summary>17 modules high, 43 wide (version 28).</summary>
    R17x43 = 28,

    /// <summary>17 modules high, 59 wide (version 29).</summary>
    R17x59 = 29,

    /// <summary>17 modules high, 77 wide (version 30).</summary>
    R17x77 = 30,

    /// <summary>17 modules high, 99 wide (version 31).</summary>
    R17x99 = 31,

    /// <summary>17 modules high, 139 wide (version 32).</summary>
    R17x139 = 32,
}

/// <summary>How <see cref="Barcode.Rmqr(string, RmqrOptions?)"/> makes a symbol.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-rmqr"/>
/// </example>
public sealed record class RmqrOptions
{
    /// <summary>Gets the defaults: level M and the smallest symbol by area that holds the data.</summary>
    public static RmqrOptions Default { get; } = new();

    /// <summary>
    /// Gets the error correction level: <see cref="QrErrorCorrection.M"/> (the default, about 15 % of the codewords can be
    /// restored) or <see cref="QrErrorCorrection.H"/> (about 30 %).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is <see cref="QrErrorCorrection.L"/> or <see cref="QrErrorCorrection.Q"/>, which rMQR does not have.</exception>
    public QrErrorCorrection ErrorCorrection
    {
        get;
        init => field = value is QrErrorCorrection.M or QrErrorCorrection.H
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "rMQR has levels M and H.");
    } = QrErrorCorrection.M;

    /// <summary>
    /// Gets the size to use, or <see langword="null"/>, the default, for the smallest by area that holds the data.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not an <see cref="RmqrSize"/>.</exception>
    public RmqrSize? Size
    {
        get;
        init => field = value is null or (>= RmqrSize.R7x43 and <= RmqrSize.R17x139)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown rMQR size.");
    }
}
