using System.Collections;
using System.ComponentModel;
using System.Globalization;

using Egami.SystemDrawing.Imaging;
using Egami.SystemDrawing.Internal;

namespace Egami.SystemDrawing.Printing;

/// <summary>
/// How a document prints: the printer, the copies and pages, printing to a file, and what the printer offers. The printers are the
/// page writers registered in <see cref="SystemDrawingOptions.Printers"/>; a name that is not registered is not valid, and reads
/// as System.Drawing reads a printer that is not installed.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public class PrinterSettings : ICloneable
{
    private string? _printerName;
    private string _printFileName = string.Empty;
    private short _copies = 1;
    private bool? _collate;
    private Duplex _duplex = Duplex.Default;
    private int _fromPage;
    private int _toPage;
    private int _minimumPage;
    private int _maximumPage = 9999;
    private PrintRange _printRange = PrintRange.AllPages;
    private readonly PageSettings _defaultPageSettings;

    /// <summary>Initializes a new instance of the <see cref="PrinterSettings"/> class for the default printer.</summary>
    public PrinterSettings()
    {
        _defaultPageSettings = new PageSettings(this);
    }

    /// <summary>Gets the names of the printers: those registered in <see cref="SystemDrawingOptions.Printers"/>.</summary>
    public static StringCollection InstalledPrinters => new([.. SystemDrawingOptions.Printers.Names]);

    /// <summary>Gets or sets the printer's name; null is the default printer, and empty when there is none.</summary>
    public string PrinterName
    {
        get => _printerName ?? SystemDrawingOptions.Printers.Default ?? string.Empty;
        set => _printerName = value;
    }

    /// <summary>Gets a value indicating whether the printer is registered.</summary>
    public bool IsValid => Printer is not null;

    /// <summary>Gets a value indicating whether the settings name the default printer.</summary>
    public bool IsDefaultPrinter => _printerName is null || string.Equals(_printerName, SystemDrawingOptions.Printers.Default, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets a value indicating whether the printer prints on both sides.</summary>
    public bool CanDuplex => Printer?.Capabilities.CanDuplex ?? false;

    /// <summary>Gets or sets whether copies are collated; the printer's own choice until set.</summary>
    public bool Collate
    {
        get => _collate ?? Printer?.Capabilities.Collate ?? false;
        set => _collate = value;
    }

    /// <summary>Gets or sets the number of copies; 1 by default.</summary>
    /// <exception cref="ArgumentException">The value is negative.</exception>
    public short Copies
    {
        get => _copies;
        set => _copies = value >= 0 ? value : throw Negative(value, nameof(value));
    }

    /// <summary>Gets or sets how the printer prints on both sides; Simplex until set.</summary>
    /// <exception cref="InvalidEnumArgumentException">The value is not a <see cref="Printing.Duplex"/>.</exception>
    public Duplex Duplex
    {
        get => _duplex == Duplex.Default ? Duplex.Simplex : _duplex;
        set => _duplex = Enum.IsDefined(value) ? value : throw new InvalidEnumArgumentException(nameof(value), (int)value, typeof(Duplex));
    }

    /// <summary>Gets or sets the first page to print; 0 by default.</summary>
    /// <exception cref="ArgumentException">The value is negative.</exception>
    public int FromPage
    {
        get => _fromPage;
        set => _fromPage = value >= 0 ? value : throw Negative(value, nameof(value));
    }

    /// <summary>Gets or sets the last page to print; 0 by default.</summary>
    /// <exception cref="ArgumentException">The value is negative.</exception>
    public int ToPage
    {
        get => _toPage;
        set => _toPage = value >= 0 ? value : throw Negative(value, nameof(value));
    }

    /// <summary>Gets or sets the lowest page a user may choose; 0 by default.</summary>
    /// <exception cref="ArgumentException">The value is negative.</exception>
    public int MinimumPage
    {
        get => _minimumPage;
        set => _minimumPage = value >= 0 ? value : throw Negative(value, nameof(value));
    }

    /// <summary>Gets or sets the highest page a user may choose; 9999 by default.</summary>
    /// <exception cref="ArgumentException">The value is negative.</exception>
    public int MaximumPage
    {
        get => _maximumPage;
        set => _maximumPage = value >= 0 ? value : throw Negative(value, nameof(value));
    }

    /// <summary>Gets a value indicating whether the printer is a plotter.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public bool IsPlotter => Valid().Capabilities.IsPlotter;

    /// <summary>Gets the angle a landscape page is turned through: 90 or 270, or 0 when the printer is not valid.</summary>
    public int LandscapeAngle => Printer?.Capabilities.LandscapeAngle ?? 0;

    /// <summary>Gets the most copies the printer makes.</summary>
    public int MaximumCopies => Printer?.Capabilities.MaximumCopies ?? 1;

    /// <summary>Gets a value indicating whether the printer prints color.</summary>
    public bool SupportsColor => Printer?.Capabilities.SupportsColor ?? false;

    /// <summary>Gets the printer's paper sizes, copies; none when the printer is not valid.</summary>
    public PaperSizeCollection PaperSizes => new(Printer is { } p ? [.. p.Capabilities.PaperSizes.Select(s => s.Copy())] : []);

    /// <summary>Gets the printer's paper sources, copies; none when the printer is not valid.</summary>
    public PaperSourceCollection PaperSources => new(Printer is { } p ? [.. p.Capabilities.PaperSources.Select(s => s.Copy())] : []);

    /// <summary>Gets the printer's resolutions: the four qualities, then its resolution in dots per inch when it is valid.</summary>
    public PrinterResolutionCollection PrinterResolutions
    {
        get
        {
            List<PrinterResolution> list =
            [
                new(PrinterResolutionKind.High, -4, -1),
                new(PrinterResolutionKind.Medium, -3, -1),
                new(PrinterResolutionKind.Low, -2, -1),
                new(PrinterResolutionKind.Draft, -1, -1),
            ];
            if (Printer is { } p)
            {
                list.Add(new(PrinterResolutionKind.Custom, p.Capabilities.Resolution, p.Capabilities.Resolution));
            }

            return new([.. list]);
        }
    }

    /// <summary>Gets or sets the file to print to when <see cref="PrintToFile"/> is set; its extension can pick the printer (see <see cref="PrinterRegistry.Add"/>).</summary>
    /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
    public string PrintFileName
    {
        get => _printFileName;
        set => _printFileName = string.IsNullOrEmpty(value) ? throw new ArgumentNullException(nameof(value)) : value;
    }

    /// <summary>Gets or sets which pages the user chose; <see cref="PrintRange.AllPages"/> by default.</summary>
    /// <exception cref="InvalidEnumArgumentException">The value is not a <see cref="Printing.PrintRange"/>.</exception>
    public PrintRange PrintRange
    {
        get => _printRange;
        set => _printRange = Enum.IsDefined(value) ? value : throw new InvalidEnumArgumentException(nameof(value), (int)value, typeof(PrintRange));
    }

    /// <summary>Gets or sets whether the document prints to <see cref="PrintFileName"/>.</summary>
    public bool PrintToFile { get; set; }

    /// <summary>Gets the page settings pages start from; the same object every time.</summary>
    public PageSettings DefaultPageSettings => _defaultPageSettings;

    /// <summary>Gets the registered printer the settings name, or null.</summary>
    internal PrinterRegistry.Entry? Printer => SystemDrawingOptions.Printers.Find(PrinterName);

    /// <summary>Returns a copy, which shares the default page settings, as in System.Drawing.</summary>
    /// <returns>The copy.</returns>
    public object Clone() => MemberwiseClone();

    /// <summary>A Graphics with the default page's geometry, for measuring; what it draws goes nowhere.</summary>
    /// <returns>The graphics.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public Graphics CreateMeasurementGraphics() => CreateMeasurementGraphics(DefaultPageSettings, false);

    /// <summary>A Graphics with the default page's geometry, for measuring; what it draws goes nowhere.</summary>
    /// <param name="honorOriginAtMargins">Whether the origin is at the margins, as for <see cref="PrintDocument.OriginAtMargins"/>.</param>
    /// <returns>The graphics.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public Graphics CreateMeasurementGraphics(bool honorOriginAtMargins) => CreateMeasurementGraphics(DefaultPageSettings, honorOriginAtMargins);

    /// <summary>A Graphics with a page's geometry, for measuring; what it draws goes nowhere.</summary>
    /// <param name="pageSettings">The page.</param>
    /// <returns>The graphics.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public Graphics CreateMeasurementGraphics(PageSettings pageSettings) => CreateMeasurementGraphics(pageSettings, false);

    /// <summary>A Graphics with a page's geometry, for measuring; what it draws goes nowhere.</summary>
    /// <param name="pageSettings">The page.</param>
    /// <param name="honorOriginAtMargins">Whether the origin is at the margins, as for <see cref="PrintDocument.OriginAtMargins"/>.</param>
    /// <returns>The graphics.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public Graphics CreateMeasurementGraphics(PageSettings pageSettings, bool honorOriginAtMargins)
    {
        ArgumentNullException.ThrowIfNull(pageSettings);
        Valid();
        // Measured: honoring the origin, System.Drawing takes the printer's default page, not this one's orientation, as the
        // device; the margins are this page's.
        PageGeometry page = PageGeometry.For(honorOriginAtMargins ? new PageSettings(this) : pageSettings);
        Graphics g = Graphics.ForPage(new PageTarget(new Egami.Drawing.PictureRecorder(new Egami.Drawing.RectF(0, 0, page.DeviceWidth, page.DeviceHeight)), page));
        if (honorOriginAtMargins)
        {
            g.OriginAtMargins(pageSettings.Margins, page);
        }

        return g;
    }

    /// <summary>Not supported: Windows device modes. Always throws.</summary>
    /// <returns>Never returns.</returns>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public IntPtr GetHdevmode() => throw GdiErrors.WindowsOnly("PrinterSettings.GetHdevmode", "Set the printer settings' properties instead.");

    /// <summary>Not supported: Windows device modes. Always throws.</summary>
    /// <param name="pageSettings">The page.</param>
    /// <returns>Never returns.</returns>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public IntPtr GetHdevmode(PageSettings pageSettings) => throw GdiErrors.WindowsOnly("PrinterSettings.GetHdevmode", "Set the page settings' properties instead.");

    /// <summary>Not supported: Windows device names. Always throws.</summary>
    /// <returns>Never returns.</returns>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public IntPtr GetHdevnames() => throw GdiErrors.WindowsOnly("PrinterSettings.GetHdevnames", "Set PrinterName instead.");

    /// <summary>Not supported: Windows device modes. Always throws.</summary>
    /// <param name="hdevmode">The device mode.</param>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public void SetHdevmode(IntPtr hdevmode) => throw GdiErrors.WindowsOnly("PrinterSettings.SetHdevmode", "Set the printer settings' properties instead.");

    /// <summary>Not supported: Windows device names. Always throws.</summary>
    /// <param name="hdevnames">The device names.</param>
    [Obsolete(Internal.Diagnostics.HandlesMessage, DiagnosticId = Internal.Diagnostics.Handles, UrlFormat = Internal.Diagnostics.Url)]
    public void SetHdevnames(IntPtr hdevnames) => throw GdiErrors.WindowsOnly("PrinterSettings.SetHdevnames", "Set PrinterName instead.");

    /// <summary>Whether the printer prints images of a format directly; Egami's printers never do.</summary>
    /// <param name="imageFormat">The format.</param>
    /// <returns>False.</returns>
    /// <exception cref="InvalidPrinterException">The format is PNG or JPEG and the printer is not valid.</exception>
    public bool IsDirectPrintingSupported(ImageFormat imageFormat)
    {
        ArgumentNullException.ThrowIfNull(imageFormat);
        if (imageFormat.Equals(ImageFormat.Png) || imageFormat.Equals(ImageFormat.Jpeg))
        {
            Valid();
        }

        return false;
    }

    /// <summary>Whether the printer prints an image directly; Egami's printers never do.</summary>
    /// <param name="image">The image.</param>
    /// <returns>False.</returns>
    /// <exception cref="InvalidPrinterException">The image is PNG or JPEG and the printer is not valid.</exception>
    public bool IsDirectPrintingSupported(Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return IsDirectPrintingSupported(image.RawFormat);
    }

    /// <summary>Returns the settings as System.Drawing writes them.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => string.Create(
        CultureInfo.CurrentCulture,
        $"[PrinterSettings {PrinterName} Copies={Copies} Collate={Collate} Duplex={Duplex} FromPage={FromPage} LandscapeAngle={LandscapeAngle} MaximumCopies={MaximumCopies} OutputPort= ToPage={ToPage}]");

    /// <summary>The registered printer, or <see cref="InvalidPrinterException"/>.</summary>
    internal PrinterRegistry.Entry Valid() => Printer ?? throw new InvalidPrinterException(this);

    private static ArgumentException Negative(int value, string name) => new($"Value of '{value}' is not valid for '{name}'. It must be greater than or equal to 0.", name);

    /// <summary>A printer's paper sizes.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
    /// </example>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010:Generic interface should also be implemented", Justification = "System.Drawing's own API.")]
    public class PaperSizeCollection : ICollection
    {
        private PaperSize[] _array;

        /// <summary>Initializes a new instance of the <see cref="PaperSizeCollection"/> class.</summary>
        /// <param name="array">The sizes.</param>
        public PaperSizeCollection(PaperSize[] array)
        {
            _array = array;
        }

        /// <summary>Gets the number of sizes.</summary>
        public int Count => _array.Length;

        /// <inheritdoc/>
        int ICollection.Count => Count;

        /// <inheritdoc/>
        bool ICollection.IsSynchronized => false;

        /// <inheritdoc/>
        object ICollection.SyncRoot => this;

        /// <summary>Gets a size.</summary>
        /// <param name="index">The index.</param>
        /// <returns>The size.</returns>
        public virtual PaperSize this[int index] => _array[index];

        /// <summary>Adds a size.</summary>
        /// <param name="paperSize">The size.</param>
        /// <returns>The index it was added at.</returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public int Add(PaperSize paperSize)
        {
            _array = [.. _array, paperSize];
            return _array.Length - 1;
        }

        /// <summary>Copies the sizes to an array.</summary>
        /// <param name="paperSizes">The array.</param>
        /// <param name="index">Where to start.</param>
        public void CopyTo(PaperSize[] paperSizes, int index) => Array.Copy(_array, 0, paperSizes, index, _array.Length);

        /// <inheritdoc/>
        void ICollection.CopyTo(Array array, int index) => Array.Copy(_array, 0, array, index, _array.Length);

        /// <summary>Returns an enumerator.</summary>
        /// <returns>The enumerator.</returns>
        public IEnumerator GetEnumerator() => _array.GetEnumerator();
    }

    /// <summary>A printer's paper sources.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
    /// </example>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010:Generic interface should also be implemented", Justification = "System.Drawing's own API.")]
    public class PaperSourceCollection : ICollection
    {
        private PaperSource[] _array;

        /// <summary>Initializes a new instance of the <see cref="PaperSourceCollection"/> class.</summary>
        /// <param name="array">The sources.</param>
        public PaperSourceCollection(PaperSource[] array)
        {
            _array = array;
        }

        /// <summary>Gets the number of sources.</summary>
        public int Count => _array.Length;

        /// <inheritdoc/>
        int ICollection.Count => Count;

        /// <inheritdoc/>
        bool ICollection.IsSynchronized => false;

        /// <inheritdoc/>
        object ICollection.SyncRoot => this;

        /// <summary>Gets a source.</summary>
        /// <param name="index">The index.</param>
        /// <returns>The source.</returns>
        public virtual PaperSource this[int index] => _array[index];

        /// <summary>Adds a source.</summary>
        /// <param name="paperSource">The source.</param>
        /// <returns>The index it was added at.</returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public int Add(PaperSource paperSource)
        {
            _array = [.. _array, paperSource];
            return _array.Length - 1;
        }

        /// <summary>Copies the sources to an array.</summary>
        /// <param name="paperSources">The array.</param>
        /// <param name="index">Where to start.</param>
        public void CopyTo(PaperSource[] paperSources, int index) => Array.Copy(_array, 0, paperSources, index, _array.Length);

        /// <inheritdoc/>
        void ICollection.CopyTo(Array array, int index) => Array.Copy(_array, 0, array, index, _array.Length);

        /// <summary>Returns an enumerator.</summary>
        /// <returns>The enumerator.</returns>
        public IEnumerator GetEnumerator() => _array.GetEnumerator();
    }

    /// <summary>A printer's resolutions.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
    /// </example>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010:Generic interface should also be implemented", Justification = "System.Drawing's own API.")]
    public class PrinterResolutionCollection : ICollection
    {
        private PrinterResolution[] _array;

        /// <summary>Initializes a new instance of the <see cref="PrinterResolutionCollection"/> class.</summary>
        /// <param name="array">The resolutions.</param>
        public PrinterResolutionCollection(PrinterResolution[] array)
        {
            _array = array;
        }

        /// <summary>Gets the number of resolutions.</summary>
        public int Count => _array.Length;

        /// <inheritdoc/>
        int ICollection.Count => Count;

        /// <inheritdoc/>
        bool ICollection.IsSynchronized => false;

        /// <inheritdoc/>
        object ICollection.SyncRoot => this;

        /// <summary>Gets a resolution.</summary>
        /// <param name="index">The index.</param>
        /// <returns>The resolution.</returns>
        public virtual PrinterResolution this[int index] => _array[index];

        /// <summary>Adds a resolution.</summary>
        /// <param name="printerResolution">The resolution.</param>
        /// <returns>The index it was added at.</returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public int Add(PrinterResolution printerResolution)
        {
            _array = [.. _array, printerResolution];
            return _array.Length - 1;
        }

        /// <summary>Copies the resolutions to an array.</summary>
        /// <param name="printerResolutions">The array.</param>
        /// <param name="index">Where to start.</param>
        public void CopyTo(PrinterResolution[] printerResolutions, int index) => Array.Copy(_array, 0, printerResolutions, index, _array.Length);

        /// <inheritdoc/>
        void ICollection.CopyTo(Array array, int index) => Array.Copy(_array, 0, array, index, _array.Length);

        /// <summary>Returns an enumerator.</summary>
        /// <returns>The enumerator.</returns>
        public IEnumerator GetEnumerator() => _array.GetEnumerator();
    }

    /// <summary>Printer names.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
    /// </example>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010:Generic interface should also be implemented", Justification = "System.Drawing's own API.")]
    public class StringCollection : ICollection, IEnumerable<string>
    {
        private string[] _array;

        /// <summary>Initializes a new instance of the <see cref="StringCollection"/> class.</summary>
        /// <param name="array">The names.</param>
        public StringCollection(string[] array)
        {
            _array = array;
        }

        /// <summary>Gets the number of names.</summary>
        public int Count => _array.Length;

        /// <inheritdoc/>
        int ICollection.Count => Count;

        /// <inheritdoc/>
        bool ICollection.IsSynchronized => false;

        /// <inheritdoc/>
        object ICollection.SyncRoot => this;

        /// <summary>Gets a name.</summary>
        /// <param name="index">The index.</param>
        /// <returns>The name.</returns>
        public virtual string this[int index] => _array[index];

        /// <summary>Adds a name.</summary>
        /// <param name="value">The name.</param>
        /// <returns>The index it was added at.</returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public int Add(string value)
        {
            _array = [.. _array, value];
            return _array.Length - 1;
        }

        /// <summary>Copies the names to an array.</summary>
        /// <param name="strings">The array.</param>
        /// <param name="index">Where to start.</param>
        public void CopyTo(string[] strings, int index) => Array.Copy(_array, 0, strings, index, _array.Length);

        /// <inheritdoc/>
        void ICollection.CopyTo(Array array, int index) => Array.Copy(_array, 0, array, index, _array.Length);

        /// <summary>Returns an enumerator.</summary>
        /// <returns>The enumerator.</returns>
        public IEnumerator GetEnumerator() => _array.GetEnumerator();

        /// <inheritdoc/>
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => ((IEnumerable<string>)_array).GetEnumerator();
    }
}
