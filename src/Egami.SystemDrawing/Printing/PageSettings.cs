using System.Globalization;

using Egami.SystemDrawing.Internal;

namespace Egami.SystemDrawing.Printing;

/// <summary>
/// How a page prints: its paper, orientation, margins, color and resolution. What is not set comes from the printer; reading it
/// throws <see cref="InvalidPrinterException"/> when the printer is not valid, as in System.Drawing.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public class PageSettings : ICloneable
{
    private PrinterSettings _printerSettings;
    private bool? _color;
    private bool _landscape;
    private Margins _margins = new();
    private PaperSize? _paperSize;
    private PaperSource? _paperSource;
    private PrinterResolution? _printerResolution;

    /// <summary>Initializes a new instance of the <see cref="PageSettings"/> class for the default printer.</summary>
    public PageSettings()
        : this(new PrinterSettings())
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PageSettings"/> class for a printer.</summary>
    /// <param name="printerSettings">The printer's settings.</param>
    public PageSettings(PrinterSettings printerSettings)
    {
        _printerSettings = printerSettings ?? new PrinterSettings();
    }

    /// <summary>Gets the page's size in hundredths of an inch, turned for landscape.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public Rectangle Bounds
    {
        get
        {
            PaperSize size = PaperSize;
            return Landscape ? new Rectangle(0, 0, size.Height, size.Width) : new Rectangle(0, 0, size.Width, size.Height);
        }
    }

    /// <summary>Gets or sets whether the page prints in color; the printer's own choice until set.</summary>
    public bool Color
    {
        get => _color ?? _printerSettings.Printer?.Capabilities.SupportsColor ?? false;
        set => _color = value;
    }

    /// <summary>Gets the left edge the printer cannot print on, in hundredths of an inch.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public float HardMarginX => _printerSettings.Valid().Capabilities.HardMarginX;

    /// <summary>Gets the top edge the printer cannot print on, in hundredths of an inch.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public float HardMarginY => _printerSettings.Valid().Capabilities.HardMarginY;

    /// <summary>Gets or sets whether the page is landscape; false by default.</summary>
    public bool Landscape
    {
        get => _landscape;
        set => _landscape = value;
    }

    /// <summary>Gets or sets the margins, in hundredths of an inch; 1 inch each by default. Null is kept, as in System.Drawing.</summary>
    public Margins Margins
    {
        get => _margins;
        set => _margins = value;
    }

    /// <summary>Gets or sets the paper; null is the printer's default.</summary>
    /// <exception cref="InvalidPrinterException">Getting, when none is set and the printer is not valid.</exception>
    public PaperSize PaperSize
    {
        get => _paperSize ?? _printerSettings.Valid().Capabilities.DefaultSize.Copy();
        set => _paperSize = value;
    }

    /// <summary>Gets or sets the paper source; null is the printer's default.</summary>
    /// <exception cref="InvalidPrinterException">Getting, when none is set and the printer is not valid.</exception>
    public PaperSource PaperSource
    {
        get => _paperSource ?? _printerSettings.Valid().Capabilities.DefaultSource.Copy();
        set => _paperSource = value;
    }

    /// <summary>Gets the area the printer prints on, in hundredths of an inch, always as the paper stands in portrait.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public RectangleF PrintableArea
    {
        get
        {
            PageGeometry page = PageGeometry.For(this);
            return new RectangleF(page.HardX, page.HardY, page.PortraitWidth * 100f / page.DpiX, page.PortraitHeight * 100f / page.DpiY);
        }
    }

    /// <summary>Gets or sets the resolution; null is the printer's own.</summary>
    /// <exception cref="InvalidPrinterException">Getting, when none is set and the printer is not valid.</exception>
    public PrinterResolution PrinterResolution
    {
        get
        {
            if (_printerResolution is not null)
            {
                return _printerResolution;
            }

            int dpi = _printerSettings.Valid().Capabilities.Resolution;
            return new PrinterResolution(PrinterResolutionKind.Custom, dpi, dpi);
        }

        set => _printerResolution = value;
    }

    /// <summary>Gets or sets the printer's settings; null is new settings for the default printer.</summary>
    public PrinterSettings PrinterSettings
    {
        get => _printerSettings;
        set => _printerSettings = value ?? new PrinterSettings();
    }

    /// <summary>Returns a copy with its own margins, sharing the printer settings.</summary>
    /// <returns>The copy.</returns>
    public object Clone()
    {
        PageSettings copy = (PageSettings)MemberwiseClone();
        copy._margins = (Margins)_margins.Clone();
        return copy;
    }

    /// <summary>Not supported: Windows device modes. Always throws.</summary>
    /// <param name="hdevmode">The device mode.</param>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public void CopyToHdevmode(IntPtr hdevmode) => throw GdiErrors.WindowsOnly("PageSettings.CopyToHdevmode", "Set the page settings' properties instead.");

    /// <summary>Not supported: Windows device modes. Always throws.</summary>
    /// <param name="hdevmode">The device mode.</param>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public void SetHdevmode(IntPtr hdevmode) => throw GdiErrors.WindowsOnly("PageSettings.SetHdevmode", "Set the page settings' properties instead.");

    /// <summary>Returns the settings as System.Drawing writes them.</summary>
    /// <returns>The text.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public override string ToString() => string.Create(
        CultureInfo.CurrentCulture,
        $"[PageSettings: Color={Color}, Landscape={Landscape}, Margins={Margins}, PaperSize={PaperSize}, PaperSource={PaperSource}, PrinterResolution={PrinterResolution}]");
}
