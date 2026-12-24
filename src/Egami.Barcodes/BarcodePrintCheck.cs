using System.Numerics;

namespace Egami.Barcodes;

/// <summary>What a print check measures. All must be good: the lowest score decides a scan line's score.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public enum BarcodePrintParameter
{
    /// <summary>
    /// The scan line, or the 2D symbol, reads with one fixed threshold, halfway between its lightest and darkest reflectance (for
    /// a linear barcode in the 2025 edition, the one that best separates light from dark). Pass or fail.
    /// </summary>
    Decode,

    /// <summary>The darkest bar reflects at most half as much light as the lightest space. Pass or fail.</summary>
    MinimumReflectance,

    /// <summary>Every edge between a bar and a space changes the reflectance by at least 15 points. Pass or fail.</summary>
    MinimumEdgeContrast,

    /// <summary>The empty space before and after the bars is wide enough. Pass or fail; the value is the narrower side in bar widths.</summary>
    QuietZone,

    /// <summary>The lightest reflectance minus the darkest, in percent.</summary>
    SymbolContrast,

    /// <summary>
    /// In a linear barcode the weakest edge's contrast as a share of the symbol contrast, in percent; in a 2D symbol how far
    /// its weakest codeword that counts is from the threshold, as a share of half the contrast, allowing for error correction.
    /// </summary>
    Modulation,

    /// <summary>The largest spot in a space or void in a bar as a share of the symbol contrast, in percent. Less is better.</summary>
    Defects,

    /// <summary>How much of the width tolerance is left before a bar or space reads as another width, in percent.</summary>
    Decodability,

    /// <summary>The error correction a 2D symbol has left in its worst block, in percent.</summary>
    UnusedErrorCorrection,

    /// <summary>
    /// Damage to the parts of a 2D symbol that are the same in every symbol (finder, timing, alignment and format patterns,
    /// solid sides, clock tracks and quiet zones): the share of their modules that read wrong, in percent.
    /// </summary>
    FixedPatternDamage,

    /// <summary>How much wider than tall, or taller than wide, a 2D symbol's modules are, in percent. Less is better.</summary>
    AxialNonuniformity,

    /// <summary>The largest distance of a part of a 2D symbol's grid from even spacing, in percent of a module. Less is better.</summary>
    GridNonuniformity,

    /// <summary>
    /// By how much a 2D symbol's dark modules are too large (positive) or too small (negative), in percent of a module. Near
    /// zero is better.
    /// </summary>
    PrintGrowth,
}

/// <summary>Why a barcode got no print check score.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public enum BarcodePrintIssue
{
    /// <summary>The barcode was checked and has a score.</summary>
    None,

    /// <summary>The barcode has light bars on a dark background, which this check does not score.</summary>
    LightOnDark,

    /// <summary>The narrowest bars are too few pixels wide to measure.</summary>
    TooFewPixels,

    /// <summary>
    /// The paper is pure white and the ink pure black in the picture, so their real reflectance is lost. Set
    /// <see cref="BarcodePrintCheckOptions.AcceptClipped"/> to score a drawn or rendered barcode as it is.
    /// </summary>
    Clipped,

    /// <summary>The bars could not be measured, for example because the barcode leaves the picture.</summary>
    NotMeasurable,
}

/// <summary>One measurement: its value and its score from 0.0 (worst) to 4.0 (best). Pass or fail measurements score 4.0 or 0.0.</summary>
/// <param name="Parameter">What was measured.</param>
/// <param name="Value">
/// The measured value: percent for contrast, modulation, defects, decodability, the 2D measurements, minimum reflectance (the
/// darkest as a share of the lightest) and minimum edge contrast; bar widths for the quiet zone; 1 or 0 for decode. A value of a whole linear
/// barcode is the average over its scan lines.
/// </param>
/// <param name="Score">The score; a score of a whole linear barcode is the average over its scan lines.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public readonly record struct BarcodePrintMeasurement(BarcodePrintParameter Parameter, double Value, double Score);

/// <summary>One scan line across the bars.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public sealed class BarcodePrintScanLine
{
    internal BarcodePrintScanLine(Vector2 start, Vector2 end, double score, BarcodePrintMeasurement[] measurements)
    {
        Start = start;
        End = end;
        Score = score;
        Measurements = measurements;
    }

    /// <summary>Gets where the line starts, in the picture's pixels, in the quiet zone before the first bar.</summary>
    public Vector2 Start { get; }

    /// <summary>Gets where the line ends, in the quiet zone after the last bar.</summary>
    public Vector2 End { get; }

    /// <summary>Gets the line's score: the lowest score of its measurements.</summary>
    public double Score { get; }

    /// <summary>Gets the line's measurements, one per <see cref="BarcodePrintParameter"/> in its order.</summary>
    public IReadOnlyList<BarcodePrintMeasurement> Measurements { get; }
}

/// <summary>
/// How well one barcode is printed, from <see cref="BarcodePrintChecker.CheckBarcodePrint{TPixel}"/>. This is Egami's own print
/// check, built from published descriptions of how verifiers work. It is not an ISO/IEC 15416 grade and proves no compliance.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public sealed class BarcodePrintCheck
{
    internal BarcodePrintCheck(BarcodeResult barcode, BarcodePrintIssue issue)
    {
        Barcode = barcode;
        Issue = issue;
        Measurements = [];
        ScanLines = [];
    }

    internal BarcodePrintCheck(BarcodeResult barcode, BarcodePrintScanLine[] lines, BarcodePrintMeasurement[] measurements, double score)
    {
        Barcode = barcode;
        ScanLines = lines;
        Measurements = measurements;
        Score = score;
        BarcodePrintMeasurement lowest = measurements[0];
        foreach (BarcodePrintMeasurement measurement in measurements)
        {
            if (measurement.Score < lowest.Score)
            {
                lowest = measurement;
            }
        }

        Lowest = lowest.Score < 4 ? lowest.Parameter : null;
    }

    /// <summary>Gets the barcode that was read.</summary>
    public BarcodeResult Barcode { get; }

    /// <summary>
    /// Gets the score from 0.0 to 4.0: for a linear barcode the average of the scan lines' scores, for a 2D symbol its lowest
    /// measurement's. <see langword="null"/> when there is none (see <see cref="Issue"/>).
    /// </summary>
    public double? Score { get; }

    /// <summary>
    /// Gets the edition of ISO/IEC 15416 whose rules were used for a linear barcode (<see cref="BarcodePrintCheckOptions.Edition"/>).
    /// A 2D symbol's check does not depend on it, and there it is always <see cref="BarcodePrintEdition.Edition2016"/>.
    /// </summary>
    public BarcodePrintEdition Edition { get; internal set; }

    /// <summary>Gets why there is no score, or <see cref="BarcodePrintIssue.None"/>.</summary>
    public BarcodePrintIssue Issue { get; }

    /// <summary>Gets the measurement with the lowest average score, or <see langword="null"/> when all are 4.0 or there is no score.</summary>
    public BarcodePrintParameter? Lowest { get; }

    /// <summary>
    /// Gets the measurements in <see cref="BarcodePrintParameter"/> order: for a linear barcode those from decode to
    /// decodability, each averaged over the scan lines; for a 2D symbol decode, symbol contrast, modulation and those after
    /// decodability (only the first two when the symbol's content could not be read back). Empty without a score.
    /// </summary>
    public IReadOnlyList<BarcodePrintMeasurement> Measurements { get; }

    /// <summary>Gets a linear barcode's ten scan lines, from one end of the bars to the other; empty for a 2D symbol and without a score.</summary>
    public IReadOnlyList<BarcodePrintScanLine> ScanLines { get; }

    /// <summary>Gets the measured width of a narrow bar or a module (the X dimension) in pixels.</summary>
    public double BarWidth { get; internal init; }

    /// <summary>Gets the diameter in pixels of the round measuring spot the picture was read through.</summary>
    public double SpotDiameter { get; internal init; }

    /// <summary>
    /// Gets a value indicating whether the spot size is an estimate, 80% of the narrowest bar or of a module, because neither the picture's
    /// resolution nor <see cref="BarcodePrintCheckOptions.BarWidthMillimeters"/> gave a real size.
    /// </summary>
    public bool SpotEstimated { get; internal init; }

    /// <summary>Gets a value indicating whether white and black reference values were given; without them contrast values are uncalibrated.</summary>
    public bool Calibrated { get; internal init; }
}
