namespace Egami.Barcodes.PrintCheck;

/// <summary>
/// The limits a measurement is scored against. Every number names its source in docs/research/barcode-print-check/checklist.md.
/// </summary>
internal static class PrintLimits
{
    /// <summary>The smallest contrast an edge may have, in percent of reflectance.</summary>
    public const double MinimumEdgeContrast = 15;

    /// <summary>The darkest reflectance may be at most this percent of the lightest.</summary>
    public const double MaximumBarShare = 50;

    /// <summary>The narrowest bar width in pixels at which scores stay within 0.2 (Egami's own, measured).</summary>
    public const double MinimumBarWidth = 2;

    /// <summary>The measuring spot as a share of the narrowest bar when no real size is known.</summary>
    public const double EstimatedSpot = 0.8;

    /// <summary>The narrowest module in pixels of a 2D symbol at which scores stay within 0.2 (Egami's own, measured).</summary>
    public const double MinimumModuleWidth = 2;

    /// <summary>Wrong modules in a QR finder pattern or a copy of its format or version information.</summary>
    public static double ModuleErrors(int wrong) => Math.Max(0, 4 - wrong);

    /// <summary>The share of a QR timing pattern's modules that are wrong, in percent.</summary>
    public static double Timing(double percent) => percent <= 0 ? 4 : percent <= 7 ? 3 : percent <= 11 ? 2 : percent <= 14 ? 1 : 0;

    /// <summary>The share of a QR symbol's alignment patterns that are damaged, in percent.</summary>
    public static double Alignment(double percent) => percent <= 0 ? 4 : percent <= 10 ? 3 : percent <= 20 ? 2 : percent <= 30 ? 1 : 0;

    /// <summary>The share of wrong modules along a Data Matrix solid side or quiet zone, in percent.</summary>
    public static double Side(double percent) => percent <= 0 ? 4 : percent <= 9 ? 3 : percent <= 13 ? 2 : percent <= 17 ? 1 : 0;

    /// <summary>A Data Matrix transition ratio in percent.</summary>
    public static double Transitions(double percent) => percent <= 6 ? 4 : percent <= 8 ? 3 : percent <= 10 ? 2 : percent <= 12 ? 1 : 0;

    /// <summary>The average of the five Data Matrix part grades: 4, 3.5, 3 and 2.5 score 4, 3, 2 and 1.</summary>
    public static double Average(double grades) => grades >= 4 ? 4 : grades < 2.5 ? 0 : 1 + ((grades - 2.5) * 2);

    /// <summary>The share of a scan line's samples the 2025 edition averages for its highest and lowest reflectance.</summary>
    public const double ExtremeShare = 0.03;

    /// <summary>
    /// The score of a value in percent for one of the four graded measurements: 0.0 to 4.0 in steps of 0.1. Both editions
    /// draw the same straight lines between the same limits; 2016 rounds the value to whole percent first, 2025 takes it as it is.
    /// </summary>
    public static double Score(BarcodePrintParameter parameter, double value, BarcodePrintEdition edition = BarcodePrintEdition.Edition2016)
    {
        // The 2D values that run the other way, scored to a tenth.
        double tenths = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        switch (parameter)
        {
            case BarcodePrintParameter.AxialNonuniformity:
                return Round(tenths >= 14 ? 0 : 4 - Line(tenths, 6, 8, 10, 12, 14));
            case BarcodePrintParameter.GridNonuniformity:
                return Round(tenths > 75 ? 0 : tenths <= 38 ? 4 : tenths <= 50 ? 4 - ((tenths - 38) / 12) : tenths <= 63 ? 3 - ((tenths - 50) / 13) : 2 - ((tenths - 63) / 12));
            case BarcodePrintParameter.PrintGrowth:
                return Round(tenths >= 60 ? 0 : tenths <= 10 ? 4 : tenths <= 28 ? 4 - ((tenths - 10) / 18) : tenths <= 34 ? 3 - ((tenths - 28) / 6) : tenths <= 40 ? 2 - ((tenths - 34) / 6) : 1 - ((tenths - 40) / 20));
        }

        double percent = edition == BarcodePrintEdition.Edition2016 ? Math.Round(value, MidpointRounding.AwayFromZero) : value;
        double score = parameter switch
        {
            // From the value that scores 0.0 up to the values that score 1.0, 2.0, 3.0 and 4.0.
            BarcodePrintParameter.SymbolContrast => Line(percent, 15, 20, 40, 55, 70),
            BarcodePrintParameter.Modulation => Line(percent, 30, 40, 50, 60, 70),
            BarcodePrintParameter.UnusedErrorCorrection => Line(percent, 20, 25, 37, 50, 62),
            BarcodePrintParameter.Decodability => Line(percent, 20, 25, 37, 50, 62),

            // Defects run the other way, and there is no step between 1.0 and 0.0.
            BarcodePrintParameter.Defects => percent > 30 ? 0 : percent <= 15 ? 4 : 1 + ((30 - percent) / 5.0),
            _ => throw new ArgumentOutOfRangeException(nameof(parameter), parameter, "Not a graded measurement."),
        };
        return Round(score, edition);
    }

    /// <summary>
    /// A score to one decimal: to the nearest in the 2016 edition, down in the 2025 edition, which makes its guide's grade
    /// boundaries (the points halfway between the limits) come out exactly.
    /// </summary>
    public static double Round(double score, BarcodePrintEdition edition = BarcodePrintEdition.Edition2016) =>
        edition == BarcodePrintEdition.Edition2016
            ? Math.Round(score, 1, MidpointRounding.AwayFromZero)
            : Math.Floor((score * 10) + 1e-4) / 10;

    /// <summary>The score of a 2D symbol's modulation in percent.</summary>
    public static double MatrixModulation(double value) =>
        Round(Line(Math.Round(value, 1, MidpointRounding.AwayFromZero), 17.5, 20, 30, 40, 50));

    private static double Line(double value, double zero, double one, double two, double three, double four)
    {
        if (value >= four)
        {
            return 4;
        }

        if (value >= three)
        {
            return 3 + ((value - three) / (four - three));
        }

        if (value >= two)
        {
            return 2 + ((value - two) / (three - two));
        }

        if (value >= one)
        {
            return 1 + ((value - one) / (two - one));
        }

        return value <= zero ? 0 : (value - zero) / (one - zero);
    }

    /// <summary>The quiet zone a format needs before and after its bars, in narrow bar widths, along the reading direction.</summary>
    public static (double Before, double After) QuietZone(BarcodeFormat format, bool addOn) => format switch
    {
        BarcodeFormat.Ean13 => (10, addOn ? 4.2 : 6.2),
        BarcodeFormat.Ean8 => (6.2, addOn ? 4.2 : 6.2),
        BarcodeFormat.UpcA => (8, addOn ? 4.2 : 8),
        BarcodeFormat.UpcE => (8, addOn ? 4.2 : 6.2),
        BarcodeFormat.DataBar or BarcodeFormat.DataBarLimited or BarcodeFormat.DataBarExpanded => (0, 0),
        _ => (10, 10),
    };

    /// <summary>The measuring spot's diameter in millimeters for a bar width in millimeters, or 0 when the table has none.</summary>
    public static double Spot(double barWidth) => barWidth switch
    {
        < 0.1 => 0,
        < 0.18 => 0.075,
        < 0.33 => 0.125,
        < 0.635 => 0.25,
        _ => 0.5,
    };
}
