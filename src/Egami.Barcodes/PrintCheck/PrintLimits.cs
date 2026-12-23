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

    /// <summary>The score of a value in percent for one of the four graded measurements: 0.0 to 4.0 in steps of 0.1.</summary>
    public static double Score(BarcodePrintParameter parameter, double value)
    {
        int percent = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        double score = parameter switch
        {
            // From the value that scores 0.0 up to the values that score 1.0, 2.0, 3.0 and 4.0.
            BarcodePrintParameter.SymbolContrast => Line(percent, 15, 20, 40, 55, 70),
            BarcodePrintParameter.Modulation => Line(percent, 30, 40, 50, 60, 70),
            BarcodePrintParameter.Decodability => Line(percent, 20, 25, 37, 50, 62),

            // Defects run the other way, and there is no step between 1.0 and 0.0.
            BarcodePrintParameter.Defects => percent > 30 ? 0 : percent <= 15 ? 4 : 1 + ((30 - percent) / 5.0),
            _ => throw new ArgumentOutOfRangeException(nameof(parameter), parameter, "Not a graded measurement."),
        };
        return Round(score);
    }

    public static double Round(double score) => Math.Round(score, 1, MidpointRounding.AwayFromZero);

    private static double Line(int value, int zero, int one, int two, int three, int four)
    {
        if (value >= four)
        {
            return 4;
        }

        if (value >= three)
        {
            return 3 + ((value - three) / (double)(four - three));
        }

        if (value >= two)
        {
            return 2 + ((value - two) / (double)(three - two));
        }

        if (value >= one)
        {
            return 1 + ((value - one) / (double)(two - one));
        }

        return value <= zero ? 0 : (value - zero) / (double)(one - zero);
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
