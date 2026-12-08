namespace Egami.SystemDrawing.Printing;

/// <summary>
/// What a printer registered in <see cref="SystemDrawingOptions.Printers"/> offers: its paper sizes and sources, its resolution,
/// and the capabilities <see cref="PrinterSettings"/> reports. Egami's own type; System.Drawing reads these from the printer's
/// driver. Every property has a default, so a printer needs only what differs from it.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-printers"/>
/// </example>
public sealed class PrinterCapabilities
{
    private readonly int _resolution = 600;
    private readonly int _maximumCopies = 1;
    private readonly int _landscapeAngle = 90;
    private readonly float _hardMarginX;
    private readonly float _hardMarginY;

    /// <summary>
    /// Gets the capabilities of Windows' Microsoft Print to PDF as System.Drawing reports them: 84 paper sizes with Letter first
    /// and the default, no paper sources, 600 DPI, color, collation, no duplex, one copy, landscape turned 90°, no hard margins.
    /// </summary>
    public static PrinterCapabilities PdfPrinter { get; } = new()
    {
        PaperSizes = PdfPaperSizes(),
        Collate = true,
    };

    /// <summary>Gets the paper sizes; Letter alone by default.</summary>
    public IReadOnlyList<PaperSize> PaperSizes { get; init; } = [new PaperSize((int)PaperKind.Letter, "Letter", 850, 1100)];

    /// <summary>Gets the paper size pages get unless they set one, or null (the default) for the first of <see cref="PaperSizes"/>.</summary>
    public PaperSize? DefaultPaperSize { get; init; }

    /// <summary>Gets the paper sources; none by default.</summary>
    public IReadOnlyList<PaperSource> PaperSources { get; init; } = [];

    /// <summary>
    /// Gets the paper source pages get unless they set one, or null (the default) for the first of <see cref="PaperSources"/>, or
    /// with none, a form source named "unknown" as Microsoft Print to PDF reports.
    /// </summary>
    public PaperSource? DefaultPaperSource { get; init; }

    /// <summary>Gets the resolution in dots per inch, the same both ways; 600 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int Resolution
    {
        get => _resolution;
        init => _resolution = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be positive.");
    }

    /// <summary>Gets a value indicating whether copies are collated unless the settings say otherwise; false by default.</summary>
    public bool Collate { get; init; }

    /// <summary>Gets a value indicating whether the printer prints color; true by default.</summary>
    public bool SupportsColor { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the printer draws as GDI+ draws antialiased on a bitmap, as an image printer does: shapes
    /// antialiased whatever the smoothing mode, and text under the system default hint antialiased and placed by its design
    /// advances; false by default, as GDI+ draws on a printer aliased, with text placed by its hinted advances. Egami's image
    /// printer sets it.
    /// </summary>
    public bool Antialias { get; init; }

    /// <summary>Gets a value indicating whether the printer prints on both sides; false by default.</summary>
    public bool CanDuplex { get; init; }

    /// <summary>Gets a value indicating whether the printer is a plotter; false by default.</summary>
    public bool IsPlotter { get; init; }

    /// <summary>Gets the most copies the printer makes of a document; 1 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaximumCopies
    {
        get => _maximumCopies;
        init => _maximumCopies = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A printer makes at least one copy.");
    }

    /// <summary>Gets the angle, 90 (the default) or 270, a landscape page is turned through; 0 for a printer without landscape.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 0, 90 or 270.</exception>
    public int LandscapeAngle
    {
        get => _landscapeAngle;
        init => _landscapeAngle = value is 0 or 90 or 270 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The angle must be 0, 90 or 270.");
    }

    /// <summary>
    /// Gets the left edge the printer cannot print on, in hundredths of an inch; 0 by default. Page coordinates start there, as on a
    /// real printer.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public float HardMarginX
    {
        get => _hardMarginX;
        init => _hardMarginX = value >= 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A hard margin must be zero or more.");
    }

    /// <summary>Gets the top edge the printer cannot print on, in hundredths of an inch; 0 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public float HardMarginY
    {
        get => _hardMarginY;
        init => _hardMarginY = value >= 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A hard margin must be zero or more.");
    }

    /// <summary>The paper size pages get unless they set one: the default, the first size, or Letter.</summary>
    internal PaperSize DefaultSize => DefaultPaperSize ?? (PaperSizes.Count > 0 ? PaperSizes[0] : new PaperSize((int)PaperKind.Letter, "Letter", 850, 1100));

    /// <summary>The paper source pages get unless they set one.</summary>
    internal PaperSource DefaultSource => DefaultPaperSource ?? (PaperSources.Count > 0 ? PaperSources[0] : new PaperSource((int)PaperSourceKind.FormSource, "unknown"));

    // Microsoft Print to PDF's sizes, as System.Drawing lists them; the custom metric sizes carry their millimeters.
    private static PaperSize[] PdfPaperSizes() =>
    [
        new(1, "Letter", 850, 1100),
        new(3, "Tabloid", 1100, 1700),
        new(5, "Legal", 850, 1400),
        new(6, "Statement", 550, 850),
        new(7, "Executive", 725, 1050),
        new(8, "A3", 1169, 1654),
        new(9, "A4", 827, 1169),
        new(11, "A5", 583, 827),
        new(12, "B4 (JIS)", 1012, 1433),
        new(13, "B5 (JIS)", 717, 1012),
        new(19, "Envelope #9", 387, 887),
        new(20, "Envelope #10", 412, 950),
        new(24, "C size sheet", 1700, 2200),
        new(25, "D size sheet", 2200, 3400),
        new(26, "E size sheet", 3400, 4400),
        new(27, "Envelope DL", 433, 866),
        new(28, "Envelope C5", 638, 902),
        new(30, "Envelope C4", 902, 1276),
        new(34, "Envelope B5", 693, 984),
        new(37, "Envelope Monarch", 387, 750),
        new(43, "Japanese Postcard", 394, 583),
        new(66, "A2", 1654, 2339),
        new(70, "A6", 413, 583),
        new(71, "Japanese Envelope Kaku #2", 945, 1307),
        new(72, "Japanese Envelope Kaku #3", 850, 1091),
        new(73, "Japanese Envelope Chou #3", 472, 925),
        new(74, "Japanese Envelope Chou #4", 354, 807),
        new(91, "Japan Envelope You #4", 413, 925),
        new(119, "North America 3x 5", 300, 500),
        new(131, "ASMEFSheet", 2800, 4000),
        new(132, "Architecture ASheet", 900, 1200),
        new(133, "Architecture BSheet", 1200, 1800),
        new(134, "Architecture CSheet", 1800, 2400),
        new(135, "Architecture DSheet", 2400, 3600),
        new(136, "Architecture E1Sheet", 3000, 4200),
        new(137, "Architecture ESheet", 3600, 4800),
        new(138, "Business Card 2x 3 5", 200, 350),
        new(139, "Business Card 55x 85mm", 217, 335, 550, 850),
        new(140, "Business Card 55x 91mm", 217, 358, 550, 910),
        new(141, "English 14x 17", 1400, 1700),
        new(142, "English Photo L", 350, 500),
        new(143, "Japan Chou 40 Envelope", 354, 886),
        new(144, "Japan Kaku 4 Envelope", 776, 1051),
        new(145, "Japan Kaku 5 Envelope", 748, 945),
        new(146, "Japan Kaku 8 Envelope", 469, 776),
        new(147, "Metric Photo L", 350, 469),
        new(148, "North America 5x 8", 500, 800),
        new(149, "North America Super B", 1300, 1900),
        new(150, "Photo 10x 12", 1000, 1200),
        new(151, "Photo 4x 4", 400, 400),
        new(152, "Photo 5x 5", 500, 500),
        new(153, "Photo 89x 89mm", 350, 350, 890, 890),
        new(154, " 10x15in", 1000, 1500),
        new(155, " 114x162mm", 449, 638, 1140, 1620),
        new(156, " 120x176mm", 472, 693, 1200, 1760),
        new(157, " 12x16in", 1200, 1600),
        new(158, " 13x22in", 1300, 2200),
        new(159, " 142x205mm", 559, 807, 1420, 2050),
        new(160, " 16x20in", 1600, 2000),
        new(161, " 17x24in", 1700, 2400),
        new(162, " 18x22in", 1800, 2200),
        new(163, " 20x30in", 2000, 3000),
        new(164, " 215x345mm", 846, 1358, 2150, 3450),
        new(165, " 250x353mm", 984, 1390, 2500, 3530),
        new(166, " 257x364mm", 1012, 1433, 2570, 3640),
        new(167, " 300x900mm", 1181, 3543, 3000, 9000),
        new(168, " 30x40in", 3000, 4000),
        new(169, " 324x458mm", 1276, 1803, 3240, 4580),
        new(170, " 353x500mm", 1390, 1969, 3530, 5000),
        new(171, " 364x515mm", 1433, 2028, 3640, 5150),
        new(172, " 458x648mm", 1803, 2551, 4580, 6480),
        new(173, " 500x707mm", 1969, 2783, 5000, 7070),
        new(174, " 515x728mm", 2028, 2866, 5150, 7280),
        new(175, " 648x917mm", 2551, 3610, 6480, 9170),
        new(176, " 707x1000mm", 2783, 3937, 7070, 10000),
        new(177, " 917x1297mm", 3610, 5106, 9170, 12970),
        new(178, " 98x148mm", 386, 583, 980, 1480),
        new(179, "Credit Card", 213, 339),
        new(180, "ISOA0", 3311, 4681, 8410, 11890),
        new(181, "ISOA1", 2339, 3311, 5940, 8410),
        new(182, "Japan You 6 Envelope", 386, 748),
        new(183, "North America 4x 6", 400, 600),
        new(184, "North America 5x 7", 500, 700),
        new(185, "North America 8x 10", 800, 1000),
    ];
}
