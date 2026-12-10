namespace Egami.SystemDrawing;

/// <summary>How a Graphics draws on a 32-bit ARGB bitmap, the format <c>new Bitmap(width, height)</c> makes.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="graphics"/>
/// </example>
public enum ArgbDrawing
{
    /// <summary>
    /// Draws on the bitmap's own pixels, blending straight alpha with Egami's rounding: many times faster, and within a level of
    /// GDI+ where colors blend. <see cref="Drawing2D.CompositingMode.SourceCopy"/> still rounds as GDI+ does.
    /// </summary>
    InPlace,

    /// <summary>Draws on a premultiplied copy of the area each call touches and writes it back, rounding exactly as GDI+ does.</summary>
    Exact,
}

/// <summary>Egami's own settings for the drop-in, beyond System.Drawing's API.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="graphics"/>
/// </example>
public static class SystemDrawingOptions
{
    private static ArgbDrawing s_argbDrawing = ArgbDrawing.InPlace;
    private static int? s_previewResolution;

    /// <summary>
    /// Gets or sets how Graphics objects created from now on draw on 32-bit ARGB bitmaps; <see cref="ArgbDrawing.InPlace"/> by
    /// default. Each Graphics can change its own with <see cref="Graphics.ArgbDrawing"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not an <see cref="ArgbDrawing"/>.</exception>
    public static ArgbDrawing ArgbDrawing
    {
        get => s_argbDrawing;
        set => s_argbDrawing = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, null);
    }

    /// <summary>
    /// Gets or sets where fonts that are not installed come from: a finder that gives a face for a family name and style, or
    /// <see langword="null"/> (the default) for none, so a missing family falls back as in System.Drawing. Set it to Egami.Fonts.Substitutes'
    /// <c>SubstituteFonts.Find</c> for metric-compatible stand-ins (Liberation Sans for Arial, Liberation Serif for Times New Roman,
    /// Liberation Mono for Courier New, Carlito for Calibri, Caladea for Cambria), which keep text's line breaks and report the
    /// requested name.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="fonts"/>
    /// </example>
    public static Func<string, Egami.Fonts.FontStyle, Egami.Fonts.Typeface?>? FontSubstitutes { get; set; }

    /// <summary>
    /// Gets the printers <see cref="Printing.PrintDocument"/> prints to: page writers registered under a printer's name. None are
    /// registered at first, so printing throws <see cref="Printing.InvalidPrinterException"/> until the app registers one.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-printers"/>
    /// </example>
    public static Printing.PrinterRegistry Printers { get; } = new();

    /// <summary>
    /// Gets or sets the resolution, in dots per inch, of the bitmap a <see cref="Printing.PreviewPrintController"/> makes per page;
    /// null (the default) makes each page a metafile at the printer's resolution, as System.Drawing does.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-preview"/>
    /// </example>
    public static int? PreviewResolution
    {
        get => s_previewResolution;
        set => s_previewResolution = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be positive.");
    }
}
