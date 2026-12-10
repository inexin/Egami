using Egami.Metadata;
using Egami.Ocr;
using Egami.Pixels;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// A DjVu document read as its parts rather than as pictures: each page's JB2 shapes and where they are drawn, its colour
/// layers at the resolution they are stored at (with a JPEG or JPEG 2000 layer's own bytes), its hidden text, hyperlinks and
/// metadata, and the document's bookmarks and page titles. A converter that keeps DjVu's layers (to PDF, say) reads it here;
/// to show a page, load it with <see cref="Raster.Load(string, EgamiContext?, ReaderOptions?)"/> instead.
/// </summary>
/// <remarks>
/// Opening reads the directory and the bookmarks; <see cref="ReadPage"/> decodes one page at a time, so a long book need not
/// be held at once. Pages that share a JB2 shape dictionary get the same <see cref="DjVuSharedShapes"/> while it is the
/// one last read. A book is not safe to use from several threads at once; dispose of it to close the file or stream.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuBook : IDisposable
{
    private readonly EgamiInput _input;
    private readonly DjVuBookDocument _document;
    private readonly ReaderOptions _options;
    private readonly DjVuReader.DictionaryCache _dictionaries = new();
    private readonly Stream? _owned;
    private bool _disposed;

    private DjVuBook(EgamiInput input, ReaderOptions options, Stream? owned = null)
    {
        _input = input;
        _owned = owned;
        _options = options;
        try
        {
            _document = DjVuReader.OpenDocument(input);
            if (options.Recovery == RecoveryMode.Strict && _document.Problems.Count > 0)
            {
                throw input.Corrupt(0, _document.Problems[0]);
            }

            Bookmarks = DjVuReader.ReadBookmarks(input, _document, options.Recovery == RecoveryMode.Strict, out string? problem);
            Warnings = problem is null ? [.. _document.Problems] : [.. _document.Problems, problem];
        }
        catch
        {
            input.Dispose();
            owned?.Dispose();
            throw;
        }
    }

    /// <summary>Gets the number of pages.</summary>
    public int PageCount => _document.Pages.Count;

    /// <summary>Gets the document's bookmarks (its NAVM outline), top level first, each with its children; empty when it has none.</summary>
    public IReadOnlyList<DjVuBookmark> Bookmarks { get; }

    /// <summary>Gets what a lenient read found damaged in the directory or the bookmarks and left out.</summary>
    public IReadOnlyList<string> Warnings { get; } = [];

    /// <summary>Opens a DjVu document from a file; an indirect document's pages are read from the files beside it.</summary>
    /// <param name="path">The document's path.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">
    /// How to read damage: with <see cref="RecoveryMode.Lenient"/> (the default) a damaged part is left out and noted in the
    /// warnings; with <see cref="RecoveryMode.Strict"/> it throws.
    /// </param>
    /// <returns>The book, which must be disposed of.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The file is not a DjVu document, or its directory is damaged and the read is strict.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
    /// </example>
    public static DjVuBook Open(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        FileStream stream = File.OpenRead(path);
        return new DjVuBook(new EgamiInput(stream, context ?? EgamiContext.Default, default), options ?? ReaderOptions.Default, stream);
    }

    /// <summary>Opens a DjVu document from a stream, which stays open; an indirect document cannot be read this way.</summary>
    /// <param name="stream">The stream, read from its current position. The book reads it while open and leaves it open.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read damage: leniently (the default) or strictly.</param>
    /// <returns>The book, which must be disposed of.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The stream is not a DjVu document, or its directory is damaged and the read is strict.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
    /// </example>
    public static DjVuBook Open(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new DjVuBook(new EgamiInput(stream, context ?? EgamiContext.Default, default), options ?? ReaderOptions.Default);
    }

    /// <summary>Opens a DjVu document held in memory.</summary>
    /// <param name="data">The document's bytes, which must not change while the book is open.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read damage: leniently (the default) or strictly.</param>
    /// <returns>The book, which must be disposed of.</returns>
    /// <exception cref="CorruptDataException">The data is not a DjVu document, or its directory is damaged and the read is strict.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
    /// </example>
    public static DjVuBook Open(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return new DjVuBook(new EgamiInput(Raster.AsStream(data), context ?? EgamiContext.Default, default), options ?? ReaderOptions.Default);
    }

    /// <summary>Decodes a page into its parts.</summary>
    /// <param name="index">The page, from 0.</param>
    /// <param name="cancellationToken">Cancels the read between the page's parts.</param>
    /// <returns>The page, which holds its layers' images and must be disposed of.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a page of the book.</exception>
    /// <exception cref="CorruptDataException">The page is damaged and the read is strict, or it is not a page at all.</exception>
    /// <exception cref="LimitExceededException">The page passes the context's safety limits.</exception>
    /// <exception cref="ObjectDisposedException">The book has been disposed of.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
    /// </example>
    public DjVuPage ReadPage(int index, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PageCount);
        return DjVuReader.ReadStructure(_input, _document, index, _options, _dictionaries, cancellationToken);
    }

    /// <summary>Closes the file or stream the book reads; a stream given to <see cref="Open(Stream, EgamiContext?, ReaderOptions?)"/> stays open.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _input.Dispose();
            _owned?.Dispose();
        }
    }
}

/// <summary>
/// One page of a <see cref="DjVuBook"/> in its parts. The page is the background (white without one), with every blit's shape
/// drawn over it in its colour: the colour of the blit's palette entry, or the foreground image's colour under it, or black.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuPage : IDisposable
{
    internal DjVuPage()
    {
    }

    /// <summary>Gets the page's index in the book, from 0.</summary>
    public int Index { get; internal init; }

    /// <summary>Gets the page's id in a multi-page document's directory (often its file name), or empty for a single page.</summary>
    public string Id { get; internal init; } = "";

    /// <summary>Gets the title the directory gives the page, or <see langword="null"/>.</summary>
    public string? Title { get; internal init; }

    /// <summary>Gets the page's width in pixels.</summary>
    public int Width { get; internal init; }

    /// <summary>Gets the page's height in pixels.</summary>
    public int Height { get; internal init; }

    /// <summary>Gets the page's resolution in pixels per inch (300 when the page does not say).</summary>
    public int Resolution { get; internal init; }

    /// <summary>Gets the gamma of the display the page was made for (2.2 unless the file says otherwise).</summary>
    public double Gamma { get; internal init; }

    /// <summary>Gets the encoder version the page's INFO chunk records.</summary>
    public int Version { get; internal init; }

    /// <summary>Gets how the page is to be turned to show it; the parts are as stored, not turned.</summary>
    public ImageOrientation Orientation { get; internal init; }

    /// <summary>
    /// Gets how the page's mask was coded: <c>"JB2"</c> for shapes, <c>"MMR"</c> for a Group 4 bitmap (one shape the size of the
    /// page), or <see langword="null"/> for a page without one.
    /// </summary>
    public string? MaskCoding { get; internal init; }

    /// <summary>
    /// Gets the shared shape dictionary the page draws from, or <see langword="null"/>. Blits below its count of shapes draw its
    /// shapes; the rest draw <see cref="Shapes"/>.
    /// </summary>
    public DjVuSharedShapes? SharedShapes { get; internal init; }

    /// <summary>Gets the page's own shapes, each cropped to its black pixels.</summary>
    public IReadOnlyList<DjVuShape> Shapes { get; internal init; } = [];

    /// <summary>Gets every shape the page draws, in the order drawn: where blits with colours meet, the later one's colour wins.</summary>
    public IReadOnlyList<DjVuBlit> Blits { get; internal init; } = [];

    /// <summary>Gets the colours of the page's FGbz palette, which <see cref="DjVuBlit.Color"/> indexes, or <see langword="null"/>.</summary>
    public IReadOnlyList<Rgb8>? Palette { get; internal init; }

    /// <summary>Gets the background at its stored size, or <see langword="null"/> for white; for a photo page, the whole page.</summary>
    public DjVuLayerImage? Background { get; internal init; }

    /// <summary>Gets the foreground's colours at their stored size, which colour the blits without a palette, or <see langword="null"/>.</summary>
    public DjVuLayerImage? Foreground { get; internal init; }

    /// <summary>Gets the page's hidden text, in page pixels from the top left of the page as stored (not turned); empty when it has none.</summary>
    public OcrResult Text { get; internal init; } = OcrResult.Empty;

    /// <summary>Gets the page's hyperlinks and highlighted areas (its annotations' mapareas, the shared ones first).</summary>
    public IReadOnlyList<DjVuLink> Links { get; internal init; } = [];

    /// <summary>Gets the page's metadata annotations as key and value pairs, the shared ones first so the page's own win.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Metadata { get; internal init; } = [];

    /// <summary>Gets the page's XMP packet, or <see langword="null"/>.</summary>
    public string? Xmp { get; internal init; }

    /// <summary>Gets what a lenient read found damaged on the page and left out or kept in part.</summary>
    public IReadOnlyList<string> Warnings { get; internal init; } = [];

    /// <summary>Returns the shape a blit draws: from <see cref="SharedShapes"/> or <see cref="Shapes"/>.</summary>
    /// <param name="blit">A blit of this page.</param>
    /// <returns>The shape.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The blit names no shape of the page.</exception>
    public DjVuShape ShapeOf(DjVuBlit blit)
    {
        int shared = SharedShapes?.Shapes.Count ?? 0;
        if (blit.Shape < 0 || blit.Shape >= shared + Shapes.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(blit), $"Shape {blit.Shape} is not a shape of the page.");
        }

        return blit.Shape < shared ? SharedShapes!.Shapes[blit.Shape] : Shapes[blit.Shape - shared];
    }

    /// <summary>Releases the layers' images.</summary>
    public void Dispose()
    {
        Background?.Image.Dispose();
        Foreground?.Image.Dispose();
    }
}

/// <summary>
/// A JB2 shape: a bilevel bitmap of packed rows, most significant bit first, 1 for black, each padded to whole bytes. A library
/// shape with no black pixel at all is 0 by 0, and no blit draws it.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuShape
{
    internal DjVuShape(int width, int height, byte[] rows)
    {
        Width = width;
        Height = height;
        Rows = rows;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the rows, <c>(Width + 7) / 8</c> bytes each, 1 bits black.</summary>
    public ReadOnlyMemory<byte> Rows { get; }
}

/// <summary>
/// A shared JB2 shape dictionary (a Djbz chunk), which several pages draw from: the shapes of any dictionary it builds on
/// first, then its own.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuSharedShapes
{
    internal DjVuSharedShapes(string id, IReadOnlyList<DjVuShape> shapes)
    {
        Id = id;
        Shapes = shapes;
    }

    /// <summary>Gets the id of the file holding the dictionary: a shared file's, or the page's own when the page holds it.</summary>
    public string Id { get; }

    /// <summary>Gets the shapes, each cropped to its black pixels.</summary>
    public IReadOnlyList<DjVuShape> Shapes { get; }
}

/// <summary>Where a page draws a shape.</summary>
/// <param name="Shape">The shape: below the shared dictionary's count one of its shapes, otherwise one of the page's own after them.</param>
/// <param name="X">The column of the shape's left edge on the page; it may lie off the page.</param>
/// <param name="Y">The row of the shape's top edge, from the page's top; it may lie off the page.</param>
/// <param name="Color">
/// The blit's entry in the page's palette, or -1 when it has none: then the palette's first colour when the page has a palette,
/// otherwise the foreground's colour under it, or black. A blit without a colour leaves the colour of one drawn before it.
/// </param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public readonly record struct DjVuBlit(int Shape, int X, int Y, int Color);

/// <summary>A page's background or foreground at the resolution it is stored at.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuLayerImage
{
    internal DjVuLayerImage(Raster image, int subsampling, string coding, ReadOnlyMemory<byte> encoded)
    {
        Image = image;
        Subsampling = subsampling;
        Coding = coding;
        Encoded = encoded;
    }

    /// <summary>Gets the layer as stored, top row first: <see cref="Gray8"/> or <see cref="Rgb8"/>, without the page's gamma correction.</summary>
    public Raster Image { get; }

    /// <summary>Gets how many page pixels each layer pixel covers across and down: the page's size over it, rounded up, is the layer's.</summary>
    public int Subsampling { get; }

    /// <summary>Gets how the layer was coded: <c>"IW44"</c>, <c>"JPEG"</c> or <c>"JPEG 2000"</c>.</summary>
    public string Coding { get; }

    /// <summary>Gets a JPEG or JPEG 2000 layer's own bytes, which a PDF can hold as they are; empty for IW44.</summary>
    public ReadOnlyMemory<byte> Encoded { get; }
}

/// <summary>The shape of a <see cref="DjVuLink"/>'s area.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public enum DjVuLinkShape
{
    /// <summary>A rectangle.</summary>
    Rectangle,

    /// <summary>An ellipse inside <see cref="DjVuLink.Bounds"/>.</summary>
    Oval,

    /// <summary>A polygon through <see cref="DjVuLink.Points"/>.</summary>
    Polygon,

    /// <summary>A line between the two <see cref="DjVuLink.Points"/>.</summary>
    Line,

    /// <summary>A text box.</summary>
    Text,
}

/// <summary>A hyperlink or highlighted area of a page (a maparea annotation, DjVu v3 specification 8.3.4.2).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed class DjVuLink
{
    internal DjVuLink()
    {
    }

    /// <summary>Gets where the link goes: a URL, <c>#</c> and a page (its id, title or number from 1, or <c>+n</c> or <c>-n</c>), or empty for an area that links nowhere.</summary>
    public string Url { get; internal init; } = "";

    /// <summary>Gets the window the link opens in, as HTML's target names it, or <see langword="null"/>.</summary>
    public string? Target { get; internal init; }

    /// <summary>Gets the area's comment, a viewer's tooltip; empty for none.</summary>
    public string Comment { get; internal init; } = "";

    /// <summary>Gets the area's shape.</summary>
    public DjVuLinkShape Shape { get; internal init; }

    /// <summary>Gets the area's bounds in page pixels from the top left.</summary>
    public Rect Bounds { get; internal init; }

    /// <summary>Gets a polygon's corners or a line's ends in page pixels from the top left; empty for the other shapes.</summary>
    public IReadOnlyList<Point> Points { get; internal init; } = [];

    /// <summary>Gets the page a <c>#</c> link goes to, from 0, or <see langword="null"/> for another kind of link or a page the book lacks.</summary>
    public int? Page { get; internal init; }
}

/// <summary>A bookmark of a DjVu document's outline.</summary>
/// <param name="Title">The bookmark's text.</param>
/// <param name="Url">Where it goes: <c>#</c> and a page, as <see cref="DjVuLink.Url"/>, or a URL.</param>
/// <param name="Page">The page it goes to, from 0, or <see langword="null"/>.</param>
/// <param name="Children">The bookmarks under it.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-book"/>
/// </example>
public sealed record DjVuBookmark(string Title, string Url, int? Page, IReadOnlyList<DjVuBookmark> Children);
