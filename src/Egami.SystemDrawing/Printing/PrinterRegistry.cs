using Egami.Drawing;

namespace Egami.SystemDrawing.Printing;

/// <summary>
/// The printers Egami.SystemDrawing prints to: page writers registered under a printer's name. Egami does not drive real printers;
/// a <see cref="PrintDocument"/> prints to the page writer its <see cref="PrinterSettings.PrinterName"/> names, and a printer name
/// that is not registered is not valid, as a printer that is not installed is not in System.Drawing. Reach it through
/// <see cref="SystemDrawingOptions.Printers"/>; register printers once at startup. Egami's own type.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-printers"/>
/// </example>
public sealed class PrinterRegistry
{
    /// <summary>The name of Windows' PDF printer, which <see cref="AddPdf"/> registers.</summary>
    public const string PdfPrinterName = "Microsoft Print to PDF";

    /// <summary>The name <see cref="AddImagePrinter"/> registers Egami's image printer under unless given another.</summary>
    public const string ImagePrinterName = "Egami Image Printer";

    private readonly Lock _lock = new();
    private readonly List<Entry> _entries = [];
    private string? _default;

    internal PrinterRegistry()
    {
    }

    /// <summary>Gets the names of the registered printers, in the order they were added.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries.Select(e => e.Name)];
            }
        }
    }

    /// <summary>
    /// Gets or sets the default printer, which new <see cref="PrinterSettings"/> print to; <see langword="null"/> (none) until set.
    /// With no default printer, <see cref="PrintDocument.Print"/> throws <see cref="InvalidPrinterException"/> unless the settings
    /// name a printer, so nothing is written where the app did not ask.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not a registered printer.</exception>
    public string? Default
    {
        get
        {
            lock (_lock)
            {
                return _default;
            }
        }

        set
        {
            lock (_lock)
            {
                _default = value is null ? null : Find(value)?.Name ?? throw new ArgumentException($"No printer named '{value}' is registered.", nameof(value));
            }
        }
    }

    /// <summary>
    /// Registers a page writer as a printer. Printing to it opens a writer for the job, writes each page as the document prints it,
    /// and closes the writer when the document ends; a cancelled print aborts it. A name already registered is replaced.
    /// </summary>
    /// <param name="name">The printer's name, matched without regard to case, as Windows matches printer names.</param>
    /// <param name="open">Opens the writer for a job; it is called once a job has a page to write.</param>
    /// <param name="capabilities">What the printer offers, or null for <see cref="PrinterCapabilities"/>' defaults.</param>
    /// <param name="extensions">
    /// File extensions, such as ".pdf", that pick this printer when the settings print to a file of that extension
    /// (<see cref="PrinterSettings.PrintToFile"/> with <see cref="PrinterSettings.PrintFileName"/>), whichever printer they name.
    /// </param>
    /// <exception cref="ArgumentNullException">The name or opener is null.</exception>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    public void Add(string name, Func<PrintJob, PageWriter> open, PrinterCapabilities? capabilities = null, params IEnumerable<string> extensions)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(extensions);
        string[] ext = [.. extensions.Select(e => e.StartsWith('.') ? e : "." + e)];
        lock (_lock)
        {
            _entries.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            _entries.Add(new Entry(name, open, capabilities ?? new PrinterCapabilities(), ext));
        }
    }

    /// <summary>
    /// Registers a PDF page writer as Microsoft Print to PDF, with that printer's capabilities, and for files ending in .pdf: code
    /// that names Windows' PDF printer prints through it unchanged.
    /// </summary>
    /// <param name="open">Opens the writer for a job.</param>
    /// <exception cref="ArgumentNullException">The opener is null.</exception>
    public void AddPdf(Func<PrintJob, PageWriter> open) => Add(PdfPrinterName, open, PrinterCapabilities.PdfPrinter, ".pdf");

    /// <summary>
    /// Registers Egami's image printer (<see cref="ImagePageWriter"/>) under a name, and for files ending in .png, .jpg, .jpeg,
    /// .bmp, .tif, .tiff and .emf, so printing to such a file writes that format. It has Microsoft Print to PDF's paper sizes and the
    /// options' resolution (300 DPI unless set), and draws pages antialiased, as System.Drawing draws a page on a bitmap of that
    /// resolution with antialiased shapes and text (black and white thresholds the antialiased page). A job printed to the printer rather than to a file goes
    /// to a file named after the document in the options' folder.
    /// </summary>
    /// <param name="name">The printer's name; <see cref="ImagePrinterName"/> by default.</param>
    /// <param name="options">How pages are written, or <see langword="null"/> for the defaults: PNG, 300 DPI, color.</param>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    /// <exception cref="ArgumentException">The name is empty.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="image-printer"/>
    /// </example>
    public void AddImagePrinter(string name = ImagePrinterName, ImagePrinterOptions? options = null)
    {
        ImagePrinterOptions o = options ?? new ImagePrinterOptions();
        PrinterCapabilities capabilities = new()
        {
            PaperSizes = PrinterCapabilities.PdfPrinter.PaperSizes,
            Resolution = o.Resolution ?? 300,
            SupportsColor = o.ColorMode == ImageColorMode.Color,
            Collate = true,
            Antialias = true,
        };
        Add(name, job => ImagePageWriter.ForJob(job, o), capabilities, ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".emf");
    }

    /// <summary>Removes a printer; when it was the default, there is no default printer.</summary>
    /// <param name="name">The printer's name.</param>
    /// <returns><see langword="true"/> when the printer was registered.</returns>
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            bool removed = _entries.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
            if (_default is not null && string.Equals(_default, name, StringComparison.OrdinalIgnoreCase))
            {
                _default = null;
            }

            return removed;
        }
    }

    /// <summary>Removes every printer.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _default = null;
        }
    }

    /// <summary>Finds a registered printer by name, without regard to case.</summary>
    internal Entry? Find(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        lock (_lock)
        {
            return _entries.Find(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Finds the printer registered for a file's extension.</summary>
    internal Entry? ForFile(string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName);
        if (ext.Length == 0)
        {
            return null;
        }

        lock (_lock)
        {
            return _entries.Find(e => e.Extensions.Any(x => string.Equals(x, ext, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>A registered printer.</summary>
    internal sealed record Entry(string Name, Func<PrintJob, PageWriter> Open, PrinterCapabilities Capabilities, string[] Extensions);
}

/// <summary>A print job a registered printer opens a page writer for. Egami's own type.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-printers"/>
/// </example>
public sealed class PrintJob
{
    internal PrintJob(string documentName, string printerName, string? fileName, PrinterSettings settings, PageSettings pageSettings)
    {
        PageSettings = pageSettings;
        DocumentName = documentName;
        PrinterName = printerName;
        FileName = fileName;
        Settings = settings;
    }

    /// <summary>Gets the document's name, from <see cref="PrintDocument.DocumentName"/>.</summary>
    public string DocumentName { get; }

    /// <summary>Gets the name of the printer printed to.</summary>
    public string PrinterName { get; }

    /// <summary>
    /// Gets the file to print to: <see cref="PrinterSettings.PrintFileName"/> when the settings print to a file, otherwise
    /// <see langword="null"/>, and the writer decides where the pages go.
    /// </summary>
    public string? FileName { get; }

    /// <summary>Gets the printer settings the document prints with.</summary>
    public PrinterSettings Settings { get; }

    /// <summary>Gets the document's default page settings, from <see cref="PrintDocument.DefaultPageSettings"/>.</summary>
    public PageSettings PageSettings { get; }
}
