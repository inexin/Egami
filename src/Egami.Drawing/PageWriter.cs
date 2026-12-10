namespace Egami.Drawing;

/// <summary>
/// Writes a document a page at a time, as Skia's SkDocument: <see cref="BeginPage"/> hands out a <see cref="Canvas"/> for one
/// page of a given size and resolution, <see cref="EndPage"/> finishes that page, and <see cref="Close"/> finishes the document.
/// A PDF, an image per page, a multi-page TIFF or a printer's job are all page writers; code that prints draws on whatever
/// canvas the writer gives and needs to know nothing of the format.
/// <para>
/// A backend derives from this class and overrides <see cref="OnBeginPage"/>, <see cref="OnEndPage"/> and
/// <see cref="OnClose"/>; this class checks the arguments and the order of the calls, so the hooks only ever see a page begun,
/// that page ended, and one close. The canvas a page gets is in device units of 1/<c>resolution</c> inch, y down, with its
/// origin at the page's top-left corner and an identity transform: a page 612 by 792 points (US Letter) at resolution 600 is a
/// canvas 5100 by 6600 units. A vector backend maps those units onto its own (a PDF's points) inside its canvas; a raster backend
/// makes them pixels.
/// </para>
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="page-writer"/>
/// </example>
public abstract class PageWriter : IDisposable
{
    private Canvas? _page;
    private bool _closed;

    /// <summary>Gets the number of pages begun so far, the open one included.</summary>
    public int PageCount { get; private set; }

    /// <summary>Gets a value indicating whether a page is open: begun and not yet ended.</summary>
    public bool IsPageOpen => _page is not null;

    /// <summary>Gets a value indicating whether the document is closed; no page can be begun after that.</summary>
    public bool IsClosed => _closed;

    /// <summary>Begins a page and returns the canvas to draw it on, valid until <see cref="EndPage"/>.</summary>
    /// <param name="width">The page's width in points (1/72 inch).</param>
    /// <param name="height">The page's height in points (1/72 inch).</param>
    /// <param name="resolution">The canvas's device units per inch; 72 makes them points.</param>
    /// <returns>The page's canvas, <paramref name="width"/> × <paramref name="resolution"/> / 72 units wide.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size or the resolution is not positive and finite.</exception>
    /// <exception cref="InvalidOperationException">A page is open, or the document is closed.</exception>
    public Canvas BeginPage(float width, float height, float resolution = 72)
    {
        CheckPositive(width, nameof(width));
        CheckPositive(height, nameof(height));
        CheckPositive(resolution, nameof(resolution));
        if (_closed)
        {
            throw new InvalidOperationException("The document is closed.");
        }

        if (_page is not null)
        {
            throw new InvalidOperationException("A page is open; end it before beginning the next.");
        }

        Canvas canvas = OnBeginPage(width, height, resolution) ?? throw new InvalidOperationException("The page writer gave no canvas.");
        _page = canvas;
        PageCount++;
        return canvas;
    }

    /// <summary>Ends the open page: what its canvas drew becomes the page.</summary>
    /// <exception cref="InvalidOperationException">No page is open.</exception>
    public void EndPage()
    {
        Canvas page = _page ?? throw new InvalidOperationException("No page is open.");
        _page = null;
        OnEndPage(page);
    }

    /// <summary>Finishes the document, ending the open page first. Closing again does nothing.</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        if (_page is not null)
        {
            EndPage();
        }

        _closed = true;
        OnClose();
    }

    /// <summary>
    /// Abandons the document, as a cancelled print job does: the open page is dropped without ending it, and
    /// <see cref="OnAbort"/> lets the writer discard what it wrote. Aborting a closed document does nothing.
    /// </summary>
    public void Abort()
    {
        if (_closed)
        {
            return;
        }

        _page = null;
        _closed = true;
        OnAbort();
    }

    /// <summary>Closes the document, as <see cref="Close"/>, and releases the writer.</summary>
    public void Dispose()
    {
        try
        {
            Close();
        }
        finally
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>Makes the canvas for a page.</summary>
    /// <param name="width">The page's width in points, positive and finite.</param>
    /// <param name="height">The page's height in points, positive and finite.</param>
    /// <param name="resolution">The canvas's device units per inch, positive and finite.</param>
    /// <returns>The canvas, in device units of 1/<paramref name="resolution"/> inch with an identity transform.</returns>
    protected abstract Canvas OnBeginPage(float width, float height, float resolution);

    /// <summary>Finishes a page: writes or keeps what its canvas drew.</summary>
    /// <param name="page">The canvas <see cref="OnBeginPage"/> made for the page.</param>
    protected abstract void OnEndPage(Canvas page);

    /// <summary>Finishes the document, after its last page has ended; called once.</summary>
    protected abstract void OnClose();

    /// <summary>
    /// Abandons the document, after <see cref="Abort"/>; called once, instead of <see cref="OnClose"/>. By default it finishes the
    /// document with the pages ended so far, as <see cref="OnClose"/>; a writer that can discard its output overrides it.
    /// </summary>
    protected virtual void OnAbort() => OnClose();

    /// <summary>Releases what the writer holds, after the document is closed.</summary>
    /// <param name="disposing">Whether this is <see cref="Dispose()"/> rather than a finalizer.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    private static void CheckPositive(float value, string name)
    {
        if (!(value > 0 && float.IsFinite(value)))
        {
            throw new ArgumentOutOfRangeException(name, value, "The value must be positive and finite.");
        }
    }
}
