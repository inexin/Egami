using System.Numerics;

using Egami.Drawing;
using Egami.Metafiles;
using Egami.SystemDrawing.Imaging;
using Egami.SystemDrawing.Internal;

namespace Egami.SystemDrawing.Printing;

using Size = System.Drawing.Size;

/// <summary>
/// Runs a print: <see cref="PrintDocument.Print"/> raises the document's events and calls the controller around them, and the
/// controller makes each page's Graphics and does something with what it drew.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public abstract class PrintController
{
    /// <summary>Initializes a new instance of the <see cref="PrintController"/> class.</summary>
    protected PrintController()
    {
    }

    /// <summary>Gets a value indicating whether the controller previews rather than prints.</summary>
    public virtual bool IsPreview => false;

    /// <summary>Called after <see cref="PrintDocument.BeginPrint"/>, before the first page.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data; setting Cancel stops the print.</param>
    public virtual void OnStartPrint(PrintDocument document, PrintEventArgs e)
    {
    }

    /// <summary>Called before each page's <see cref="PrintDocument.PrintPage"/>: makes the page's Graphics.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    /// <returns>The Graphics, or null.</returns>
    public virtual Graphics? OnStartPage(PrintDocument document, PrintPageEventArgs e) => null;

    /// <summary>Called after each page's <see cref="PrintDocument.PrintPage"/>.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    public virtual void OnEndPage(PrintDocument document, PrintPageEventArgs e)
    {
    }

    /// <summary>Called after <see cref="PrintDocument.EndPrint"/>; Cancel is set when the print stopped early.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data.</param>
    public virtual void OnEndPrint(PrintDocument document, PrintEventArgs e)
    {
    }

    /// <summary>Prints a document: its events and this controller's calls, in System.Drawing's order.</summary>
    internal void Print(PrintDocument document)
    {
        PrintAction action = IsPreview ? PrintAction.PrintToPreview : document.PrinterSettings.PrintToFile ? PrintAction.PrintToFile : PrintAction.PrintToPrinter;
        PrintEventArgs e = new(action);
        document.RaiseBeginPrint(e);
        if (e.Cancel)
        {
            document.RaiseEndPrint(e);
            return;
        }

        OnStartPrint(document, e);
        if (e.Cancel)
        {
            document.RaiseEndPrint(e);
            OnEndPrint(document, e);
            return;
        }

        bool cancelled = true;
        try
        {
            cancelled = PrintPages(document);
        }
        finally
        {
            try
            {
                document.RaiseEndPrint(e);
                e.Cancel = cancelled | e.Cancel;
            }
            finally
            {
                OnEndPrint(document, e);
            }
        }
    }

    // A page is laid out for the printer it goes to: settings bound to another one, such as assigned ones from before
    // PrinterSettings was replaced, are copied and bound to the document's. Their own choices stay.
    private protected static PageSettings ForPrinter(PageSettings settings, PrintDocument document)
    {
        if (ReferenceEquals(settings.PrinterSettings, document.PrinterSettings))
        {
            return settings;
        }

        PageSettings bound = (PageSettings)settings.Clone();
        bound.PrinterSettings = document.PrinterSettings;
        return bound;
    }

    /// <summary>The page loop; returns whether the print was cancelled.</summary>
    private bool PrintPages(PrintDocument document)
    {
        QueryPageSettingsEventArgs query = new(ForPrinter((PageSettings)document.DefaultPageSettings.Clone(), document));
        while (true)
        {
            document.RaiseQueryPageSettings(query);
            if (query.Cancel)
            {
                return true;
            }

            PageSettings settings = ForPrinter(query.PageSettings, document);
            Rectangle page = settings.Bounds;
            Margins? m = settings.Margins;
            Rectangle margins = m is null ? page : new Rectangle(m.Left, m.Top, page.Width - (m.Left + m.Right), page.Height - (m.Top + m.Bottom));
            PrintPageEventArgs pe = new(null, margins, page, settings);
            try
            {
                pe.Graphics = OnStartPage(document, pe);
                document.RaisePrintPage(pe);
                OnEndPage(document, pe);
            }
            finally
            {
                pe.Graphics?.Dispose();
            }

            if (pe.Cancel)
            {
                return true;
            }

            if (!pe.HasMorePages)
            {
                return false;
            }
        }
    }
}

/// <summary>
/// Prints to the printer the settings name: a page writer registered in <see cref="SystemDrawingOptions.Printers"/>. Each page is
/// drawn as vectors at the printer's resolution and written when the next page starts or the print ends; a cancelled print aborts
/// the writer.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "As System.Drawing's controllers: what a print holds is released when it ends.")]
public class StandardPrintController : PrintController
{
    private PrintJob? _job;
    private PrinterRegistry.Entry? _printer;
    private PageWriter? _writer;
    private PictureRecorder? _recorder;
    private PageGeometry? _geometry;
    private (Picture Picture, PageGeometry Page)? _pending;

    /// <summary>Initializes a new instance of the <see cref="StandardPrintController"/> class.</summary>
    public StandardPrintController()
    {
    }

    /// <summary>
    /// Starts the job on the printer the settings name; printing to a file with an extension that printer does not write, on the
    /// printer registered for it.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data.</param>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public override void OnStartPrint(PrintDocument document, PrintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(document);
        PrinterSettings settings = document.PrinterSettings;
        PrinterRegistry.Entry printer = settings.Valid();
        string? file = settings.PrintToFile && settings.PrintFileName.Length > 0 ? settings.PrintFileName : null;
        // The printer named keeps a file of a type it writes; else the file's extension picks one.
        if (file is not null && !printer.Extensions.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
            && SystemDrawingOptions.Printers.ForFile(file) is { } byExtension)
        {
            printer = byExtension;
        }

        _printer = printer;
        _job = new PrintJob(document.DocumentName, settings.PrinterName, file, settings, ForPrinter(document.DefaultPageSettings, document));
        _writer = null;
        _pending = null;
    }

    /// <summary>Makes the page's Graphics: vectors at the printer's resolution, in display units of 1/100 inch.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    /// <returns>The Graphics.</returns>
    public override Graphics OnStartPage(PrintDocument document, PrintPageEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(e);

        // The page before is written once this one starts, as Windows' spooler sends a page to the printer.
        Flush();
        PageGeometry page = PageGeometry.For(e.PageSettings);
        _geometry = page;
        _recorder = new PictureRecorder(new RectF(0, 0, page.DeviceWidth, page.DeviceHeight));
        Graphics g = Graphics.ForPage(new PageTarget(_recorder, page));
        if (document.OriginAtMargins)
        {
            g.OriginAtMargins(e.PageSettings.Margins, page);
        }

        return g;
    }

    /// <summary>Ends the page; a page that cancelled the print is dropped.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    public override void OnEndPage(PrintDocument document, PrintPageEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics?.Dispose();
        if (_recorder is not null && !e.Cancel)
        {
            _pending = (_recorder.Finish(), _geometry!);
        }

        _recorder = null;
    }

    /// <summary>Ends the job: writes the last page and closes the writer, or aborts it when the print was cancelled.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data.</param>
    public override void OnEndPrint(PrintDocument document, PrintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        try
        {
            if (e.Cancel)
            {
                _writer?.Abort();
            }
            else
            {
                Flush();
                _writer?.Close();
            }
        }
        finally
        {
            _writer?.Dispose();
            _writer = null;
            _pending = null;
            _recorder = null;
            _job = null;
            _printer = null;
        }
    }

    /// <summary>Writes the page waiting to be written, opening the writer for the first.</summary>
    private void Flush()
    {
        if (_pending is not (Picture picture, PageGeometry page) || _printer is null)
        {
            return;
        }

        _pending = null;
        _writer ??= _printer.Open(_job!) ?? throw new InvalidOperationException($"The printer '{_printer.Name}' opened no page writer.");
        Canvas canvas = _writer.BeginPage(page.PaperWidthInches * 72, page.PaperHeightInches * 72, page.DpiX);

        // The page's device pixels start at the hard margins; a resolution taller than wide maps onto the canvas's square units.
        canvas.Concat(Matrix3x2.CreateScale(1, page.DpiX / page.DpiY) * Matrix3x2.CreateTranslation(page.OffsetX * page.DpiX / 100, page.OffsetY * page.DpiX / 100));
        picture.Playback(canvas);
        _writer.EndPage();
    }
}

/// <summary>
/// Previews a document: each page becomes a <see cref="Imaging.Metafile"/> at the printer's resolution, or with
/// <see cref="PreviewResolution"/> a <see cref="Bitmap"/>, which <see cref="GetPreviewPageInfo"/> returns.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-preview"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "As System.Drawing's controllers: what a print holds is released when it ends.")]
public class PreviewPrintController : PrintController
{
    private readonly List<PreviewPageInfo> _pages = [];
    private int? _previewResolution;
    private MemoryStream? _stream;
    private EmfCanvas? _canvas;
    private Bitmap? _bitmap;
    private SizeF _device;

    /// <summary>Initializes a new instance of the <see cref="PreviewPrintController"/> class.</summary>
    public PreviewPrintController()
    {
    }

    /// <summary>Gets a value indicating whether the controller previews: true.</summary>
    public override bool IsPreview => true;

    /// <summary>Gets or sets whether pages draw antialiased shapes and text.</summary>
    public virtual bool UseAntiAlias { get; set; }

    /// <summary>
    /// Gets or sets the resolution, in dots per inch, of a bitmap per page; null (the default) takes
    /// <see cref="SystemDrawingOptions.PreviewResolution"/>, and when that is null too each page is a metafile, as in System.Drawing.
    /// Egami's own setting.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int? PreviewResolution
    {
        get => _previewResolution;
        set => _previewResolution = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be positive.");
    }

    /// <summary>Returns the pages previewed by the last print, a new array each time.</summary>
    /// <returns>The pages.</returns>
    public PreviewPageInfo[] GetPreviewPageInfo() => [.. _pages];

    /// <summary>Starts the preview.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data.</param>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public override void OnStartPrint(PrintDocument document, PrintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.PrinterSettings.Valid();
        _pages.Clear();

        // The page's visible area is the printer's default paper, as in System.Drawing's preview, whatever the page's own size.
        PageGeometry paper = PageGeometry.For(new PageSettings(document.PrinterSettings));
        _device = new SizeF(paper.DeviceWidth, paper.DeviceHeight);
    }

    /// <summary>Makes the page's Graphics, on a metafile or a bitmap.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    /// <returns>The Graphics.</returns>
    public override Graphics OnStartPage(PrintDocument document, PrintPageEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(e);
        PageGeometry page = PageGeometry.For(e.PageSettings);
        Graphics g;
        if ((PreviewResolution ?? SystemDrawingOptions.PreviewResolution) is int dpi)
        {
            int width = Math.Max(1, (int)MathF.Round(page.PaperWidthInches * dpi)), height = Math.Max(1, (int)MathF.Round(page.PaperHeightInches * dpi));
            _bitmap = new Bitmap(width, height);
            _bitmap.SetResolution(dpi, dpi);
            g = Graphics.ForPage(_bitmap);
            g.Clear(Color.White);
        }
        else
        {
            _stream = new MemoryStream();
            float w = MathF.Round(page.PaperWidthInches * page.DpiX), h = MathF.Round(page.PaperHeightInches * page.DpiY);
            _canvas = new EmfCanvas(_stream, w, h, new EmfWriteOptions { Kind = MetafileKind.EmfPlusOnly, Dpi = page.DpiX, Text = EmfText.Glyphs });

            // GDI+ plays a printer's page as the printer's pixels over its size in whole millimetres (HORZSIZE and VERTSIZE), so
            // a page plays a little larger or smaller than the paper: 5100 by 6600 pixels at 600 dpi are 216 by 279 mm.
            _canvas.Scale(Millimetres(_device.Width, page.DpiX), Millimetres(_device.Height, page.DpiY));
            g = Graphics.ForPage(new PageTarget(_canvas, _device, page.DpiX, page.DpiY));
        }

        if (document.OriginAtMargins)
        {
            g.OriginAtMargins(e.PageSettings.Margins, page);
        }

        if (UseAntiAlias)
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Text.TextRenderingHint.AntiAlias;
        }

        return g;
    }

    /// <summary>The scale of a device's pixels at its resolution to its pixels over its size rounded to whole millimetres.</summary>
    private static float Millimetres(float pixels, float dpi)
    {
        float mm = pixels * 25.4f / dpi;
        return mm > 0 ? MathF.Max(1, MathF.Round(mm)) / mm : 1;
    }

    /// <summary>Ends the page: it joins the preview.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The page's data.</param>
    public override void OnEndPage(PrintDocument document, PrintPageEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Graphics?.Dispose();
        Image? image = null;
        if (_bitmap is not null)
        {
            image = _bitmap;
            _bitmap = null;
        }
        else if (_canvas is not null)
        {
            _canvas.Dispose();
            image = new Imaging.Metafile(_stream!.ToArray());
            _stream.Dispose();
            _canvas = null;
            _stream = null;
        }

        if (image is not null)
        {
            _pages.Add(new PreviewPageInfo(image, e.PageBounds.Size));
        }
    }

    /// <summary>Ends the preview.</summary>
    /// <param name="document">The document.</param>
    /// <param name="e">The event's data.</param>
    public override void OnEndPrint(PrintDocument document, PrintEventArgs e)
    {
        _canvas?.Dispose();
        _stream?.Dispose();
        _bitmap?.Dispose();
        _canvas = null;
        _stream = null;
        _bitmap = null;
    }
}

/// <summary>One previewed page: its image and its size on paper.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-preview"/>
/// </example>
public sealed class PreviewPageInfo
{
    /// <summary>Initializes a new instance of the <see cref="PreviewPageInfo"/> class.</summary>
    /// <param name="image">The page's image.</param>
    /// <param name="physicalSize">The page's size, in hundredths of an inch.</param>
    public PreviewPageInfo(Image image, Size physicalSize)
    {
        Image = image;
        PhysicalSize = physicalSize;
    }

    /// <summary>Gets the page's image.</summary>
    public Image Image { get; }

    /// <summary>Gets the page's size, in hundredths of an inch.</summary>
    public Size PhysicalSize { get; }
}
