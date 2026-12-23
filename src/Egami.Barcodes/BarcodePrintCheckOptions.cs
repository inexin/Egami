namespace Egami.Barcodes;

/// <summary>The picture values of a white and a black reference patch and the reflectance each really has.</summary>
/// <param name="WhiteValue">The white patch's value in the picture, 0 to 255 (the red channel of a color picture).</param>
/// <param name="WhiteReflectance">The share of light the white patch reflects, 0 to 1.</param>
/// <param name="BlackValue">The black patch's value in the picture, below <paramref name="WhiteValue"/>.</param>
/// <param name="BlackReflectance">The share of light the black patch reflects, below <paramref name="WhiteReflectance"/>.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check-options"/>
/// </example>
public readonly record struct BarcodePrintCalibration(byte WhiteValue, double WhiteReflectance, byte BlackValue, double BlackReflectance);

/// <summary>Options of <see cref="BarcodePrintChecker.CheckBarcodePrint{TPixel}"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check-options"/>
/// </example>
public sealed record class BarcodePrintCheckOptions
{
    /// <summary>Gets the options used when none are given.</summary>
    public static BarcodePrintCheckOptions Default { get; } = new();

    /// <summary>
    /// Gets how the barcodes are found: formats, region and effort. The linear formats, QR Code, Micro QR Code and Data Matrix
    /// are checked. <see langword="null"/> means <see cref="BarcodeReaderOptions.Default"/>.
    /// </summary>
    public BarcodeReaderOptions? Reader { get; init; }

    /// <summary>
    /// Gets the real width of a narrow bar or module (the X dimension) in millimeters. It sizes the measuring spot; without it
    /// the picture's resolution does. For a 2D symbol give it with the resolution to size the spot from the smallest module an
    /// application allows; the spot is 80% of it.
    /// </summary>
    public double? BarWidthMillimeters
    {
        get;
        init => field = value is null || (value > 0 && double.IsFinite(value.Value)) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The bar width must be positive.");
    }

    /// <summary>Gets the picture's resolution in pixels per inch, in place of the one the picture's metadata states.</summary>
    public double? DotsPerInch
    {
        get;
        init => field = value is null || (value > 0 && double.IsFinite(value.Value)) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be positive.");
    }

    /// <summary>Gets the white and black references that turn picture values into reflectance; without them the result is uncalibrated.</summary>
    public BarcodePrintCalibration? Calibration
    {
        get;
        init => field = value is not BarcodePrintCalibration c
            || (c.WhiteValue > c.BlackValue && c.BlackReflectance >= 0 && c.WhiteReflectance > c.BlackReflectance && c.WhiteReflectance <= 1)
            ? value
            : throw new ArgumentException("The white reference must be above the black one, with reflectances from 0 to 1.", nameof(value));
    }

    /// <summary>
    /// Gets a value indicating whether a picture with pure white paper and pure black ink is scored as it is. Use it for barcodes
    /// drawn or rendered by software; a photo or scan with those values has lost the real ones.
    /// </summary>
    public bool AcceptClipped { get; init; }
}
