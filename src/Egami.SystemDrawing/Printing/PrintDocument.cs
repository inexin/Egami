using System.ComponentModel;
using System.Globalization;

namespace Egami.SystemDrawing.Printing;

/// <summary>
/// A document to print: <see cref="Print"/> raises <see cref="BeginPrint"/>, then for each page <see cref="QueryPageSettings"/> and
/// <see cref="PrintPage"/>, then <see cref="EndPrint"/>, as System.Drawing does. It prints to the page writer its printer settings
/// name (see <see cref="SystemDrawingOptions.Printers"/>), or previews with a <see cref="PreviewPrintController"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
[DefaultProperty("DocumentName")]
[DefaultEvent("PrintPage")]
public class PrintDocument : Component
{
    private string _documentName = "document";
    private PrintController? _printController;
    private PrinterSettings _printerSettings = new();
    private PageSettings? _defaultPageSettings;
    private bool _pageSettingsAssigned;

    /// <summary>Initializes a new instance of the <see cref="PrintDocument"/> class.</summary>
    public PrintDocument()
    {
    }

    /// <summary>Occurs when the print starts, before the first page.</summary>
    public event PrintEventHandler? BeginPrint;

    /// <summary>Occurs when the print ends, after the last page, also when it was cancelled or a page threw.</summary>
    public event PrintEventHandler? EndPrint;

    /// <summary>Occurs before each page: the handler can change the settings the page prints with.</summary>
    public event QueryPageSettingsEventHandler? QueryPageSettings;

    /// <summary>Occurs for each page: the handler draws it.</summary>
    public event PrintPageEventHandler? PrintPage;

    /// <summary>Gets or sets the page settings pages start from; null is new settings for the printer.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PageSettings DefaultPageSettings
    {
        get => _defaultPageSettings ??= new PageSettings(_printerSettings);
        set
        {
            _defaultPageSettings = value ?? new PageSettings(_printerSettings);
            _pageSettingsAssigned = true;
        }
    }

    /// <summary>Gets or sets the document's name, which the printer's job gets; "document" by default, null is empty.</summary>
    [DefaultValue("document")]
    public string DocumentName
    {
        get => _documentName;
        set => _documentName = value ?? string.Empty;
    }

    /// <summary>Gets or sets whether page coordinates start at the margins rather than the printable area's corner.</summary>
    [DefaultValue(false)]
    public bool OriginAtMargins { get; set; }

    /// <summary>Gets or sets the controller that runs the print; a <see cref="StandardPrintController"/> by default, and for null.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PrintController PrintController
    {
        get => _printController ??= new StandardPrintController();
        set => _printController = value;
    }

    /// <summary>Gets or sets the printer settings; null is new settings for the default printer.</summary>
    /// <remarks>Pages are laid out for this printer, page settings assigned before it too.</remarks>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PrinterSettings PrinterSettings
    {
        get => _printerSettings;
        set
        {
            value ??= new PrinterSettings();
            _printerSettings = value;

            // As GDI+: page settings the application assigned stay; otherwise the printer's own take over.
            if (!_pageSettingsAssigned)
            {
                _defaultPageSettings = value.DefaultPageSettings;
            }
        }
    }

    /// <summary>Prints the document.</summary>
    /// <exception cref="InvalidPrinterException">The printer is not valid: no page writer is registered under its name.</exception>
    public void Print() => PrintController.Print(this);

    /// <summary>Returns the document as System.Drawing writes it.</summary>
    /// <returns>The text, such as <c>[PrintDocument document]</c>.</returns>
    public override string ToString() => string.Create(CultureInfo.CurrentCulture, $"[PrintDocument {DocumentName}]");

    internal void RaiseBeginPrint(PrintEventArgs e) => OnBeginPrint(e);

    internal void RaiseEndPrint(PrintEventArgs e) => OnEndPrint(e);

    internal void RaiseQueryPageSettings(QueryPageSettingsEventArgs e) => OnQueryPageSettings(e);

    internal void RaisePrintPage(PrintPageEventArgs e) => OnPrintPage(e);

    /// <summary>Raises <see cref="BeginPrint"/>.</summary>
    /// <param name="e">The event's data.</param>
    protected internal virtual void OnBeginPrint(PrintEventArgs e) => BeginPrint?.Invoke(this, e);

    /// <summary>Raises <see cref="EndPrint"/>.</summary>
    /// <param name="e">The event's data.</param>
    protected internal virtual void OnEndPrint(PrintEventArgs e) => EndPrint?.Invoke(this, e);

    /// <summary>Raises <see cref="PrintPage"/>.</summary>
    /// <param name="e">The event's data.</param>
    protected internal virtual void OnPrintPage(PrintPageEventArgs e) => PrintPage?.Invoke(this, e);

    /// <summary>Raises <see cref="QueryPageSettings"/>.</summary>
    /// <param name="e">The event's data.</param>
    protected internal virtual void OnQueryPageSettings(QueryPageSettingsEventArgs e) => QueryPageSettings?.Invoke(this, e);
}
