using System.ComponentModel;

namespace Egami.SystemDrawing.Printing;

/// <summary>Handles <see cref="PrintDocument.BeginPrint"/> and <see cref="PrintDocument.EndPrint"/>.</summary>
/// <param name="sender">The document.</param>
/// <param name="e">The event's data.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public delegate void PrintEventHandler(object sender, PrintEventArgs e);

/// <summary>Handles <see cref="PrintDocument.PrintPage"/>.</summary>
/// <param name="sender">The document.</param>
/// <param name="e">The event's data.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public delegate void PrintPageEventHandler(object sender, PrintPageEventArgs e);

/// <summary>Handles <see cref="PrintDocument.QueryPageSettings"/>.</summary>
/// <param name="sender">The document.</param>
/// <param name="e">The event's data.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public delegate void QueryPageSettingsEventHandler(object sender, QueryPageSettingsEventArgs e);

/// <summary>The data of <see cref="PrintDocument.BeginPrint"/> and <see cref="PrintDocument.EndPrint"/>; setting Cancel stops the print.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public class PrintEventArgs : CancelEventArgs
{
    /// <summary>Initializes a new instance of the <see cref="PrintEventArgs"/> class.</summary>
    public PrintEventArgs()
    {
    }

    internal PrintEventArgs(PrintAction action)
    {
        PrintAction = action;
    }

    /// <summary>Gets where the document prints: to a file, a preview or a printer.</summary>
    public PrintAction PrintAction { get; }
}

/// <summary>The data of <see cref="PrintDocument.QueryPageSettings"/>: the settings the next page prints with.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public class QueryPageSettingsEventArgs : PrintEventArgs
{
    private PageSettings _pageSettings;

    /// <summary>Initializes a new instance of the <see cref="QueryPageSettingsEventArgs"/> class.</summary>
    /// <param name="pageSettings">The page settings.</param>
    public QueryPageSettingsEventArgs(PageSettings pageSettings)
    {
        _pageSettings = pageSettings;
    }

    /// <summary>Gets or sets the page settings of the next page; null is ignored.</summary>
    public PageSettings PageSettings
    {
        get => _pageSettings;
        set => _pageSettings = value ?? _pageSettings;
    }
}

/// <summary>The data of <see cref="PrintDocument.PrintPage"/>: the Graphics to draw the page with, and its bounds.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public class PrintPageEventArgs : EventArgs
{
    /// <summary>Initializes a new instance of the <see cref="PrintPageEventArgs"/> class.</summary>
    /// <param name="graphics">The page's Graphics.</param>
    /// <param name="marginBounds">The area inside the margins, in hundredths of an inch.</param>
    /// <param name="pageBounds">The page, in hundredths of an inch.</param>
    /// <param name="pageSettings">The page's settings.</param>
    public PrintPageEventArgs(Graphics? graphics, Rectangle marginBounds, Rectangle pageBounds, PageSettings pageSettings)
    {
        Graphics = graphics;
        MarginBounds = marginBounds;
        PageBounds = pageBounds;
        PageSettings = pageSettings;
    }

    /// <summary>Gets or sets a value indicating whether the print stops after this page.</summary>
    public bool Cancel { get; set; }

    /// <summary>Gets the Graphics the page is drawn with; it is disposed when the page ends.</summary>
    public Graphics? Graphics { get; internal set; }

    /// <summary>Gets or sets a value indicating whether another page follows; false at the start of each page.</summary>
    public bool HasMorePages { get; set; }

    /// <summary>Gets the area inside the margins, in hundredths of an inch.</summary>
    public Rectangle MarginBounds { get; }

    /// <summary>Gets the page, in hundredths of an inch, turned for landscape.</summary>
    public Rectangle PageBounds { get; }

    /// <summary>Gets the page's settings.</summary>
    public PageSettings PageSettings { get; }
}
