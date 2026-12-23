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

/// <summary>
/// Which edition of ISO/IEC 15416 the rules of <see cref="BarcodePrintChecker.CheckBarcodePrint{TPixel}"/> follow. Either way
/// the score is Egami's own check, not an ISO grade. It changes linear barcodes only, not 2D symbols (ISO/IEC 15415).
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check-options"/>
/// </example>
public enum BarcodePrintEdition
{
    /// <summary>
    /// The 2016 rules: a threshold halfway between the lightest and darkest reflectance, those two as they are, and values
    /// rounded to whole percent before scoring.
    /// </summary>
    Edition2016,

    /// <summary>
    /// The 2025 rules as far as one published source (a verifier maker's guide) gives them: a threshold that best separates the
    /// light and dark values, the lightest and darkest reflectance as the averages of the highest and lowest 3%, and continuous
    /// grades. The 2025 numbers rest on that one source alone.
    /// </summary>
    Edition2025,
}

/// <summary>Options of <see cref="BarcodePrintChecker.CheckBarcodePrint{TPixel}"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check-options"/>
/// </example>
public sealed record class BarcodePrintCheckOptions
{
    /// <summary>Gets the options used when none are given.</summary>
    public static BarcodePrintCheckOptions Default { get; } = new();

    /// <summary>
    /// Gets which edition of ISO/IEC 15416 the rules follow, <see cref="BarcodePrintEdition.Edition2016"/> unless set. The 2025
    /// rules rest on one published source.
    /// </summary>
    public BarcodePrintEdition Edition
    {
        get;
        init => field = value is BarcodePrintEdition.Edition2016 or BarcodePrintEdition.Edition2025 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown edition.");
    }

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
