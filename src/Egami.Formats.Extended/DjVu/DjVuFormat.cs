using Egami.Metadata;
using Egami.Ocr;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// DjVu (DjVu v3), the format of scanned books and documents: pages whose text is a bilevel mask coded by JB2 or MMR, over
/// colour layers. Load reads a page (<see cref="DjVuReaderOptions.Page"/>, the first by default) and LoadAll every page; a
/// bilevel page loads as <see cref="Pixels.Gray8"/>, black 0 and white 255. Single-page files, bundled multi-page documents and
/// indirect ones (each page a file of its own beside the index, read when the index is loaded from a path) are read; shared
/// shape dictionaries are followed. The page's rotation is reported as <see cref="RasterInfo.Orientation"/> and kept in the
/// metadata, not applied: AutoOrient turns the page. <see cref="DjVuReaderOptions.Layer"/> reads the mask, foreground or
/// background alone; <see cref="ReadText(string, EgamiContext?, ReaderOptions?)"/> reads the pages' hidden text, and a page's
/// metadata annotations load into <see cref="RasterMetadata.Text"/> and <see cref="RasterMetadata.Xmp"/>. Registered with
/// <see cref="ExtendedContextExtensions.WithDjVu"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-load"/>
/// </example>
public static class DjVuFormat
{
    /// <summary>Gets the format's registration: name, MIME types, extensions, signature and reader. DjVu is read only.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "DjVu",
        MimeTypes = ["image/vnd.djvu", "image/x-djvu"],
        Extensions = ["djvu", "djv"],
        SignatureLength = 16,
        Matches = DjVuDocument.Matches,
        Reader = new DjVuReader(),
    };

    /// <summary>
    /// Reads the hidden text of every page of a DjVu document (its TXTa or TXTz chunk, 8.3.5) without decoding the pages'
    /// pixels: one result per page, in the document's order, with the lines and words and their boxes in the page's pixels
    /// (origin top left, the page as stored: the INFO rotation is in <see cref="OcrResult.Rotation"/>, not applied). A page
    /// without text gives an empty result of the page's size. An indirect document's pages are read from beside the index.
    /// </summary>
    /// <param name="path">The document's path.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for the default.</param>
    /// <param name="options">
    /// How to read: with <see cref="RecoveryMode.Lenient"/> (the default) a damaged text chunk gives what decoded, or an empty
    /// result; with <see cref="RecoveryMode.Strict"/> it throws.
    /// </param>
    /// <returns>Each page's text.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-text"/>
    /// </example>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The file is not a DjVu document, or a text chunk is damaged and the read is strict.</exception>
    public static IReadOnlyList<OcrResult> ReadText(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = File.OpenRead(path);
        return ReadText(stream, context, options);
    }

    /// <summary>Reads the hidden text of every page of a DjVu document from a stream; see <see cref="ReadText(string, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="stream">The stream. It is left open.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for the default.</param>
    /// <param name="options">How to read a damaged text chunk: leniently (the default) or strictly.</param>
    /// <returns>Each page's text.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-text"/>
    /// </example>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The stream is not a DjVu document, or a text chunk is damaged and the read is strict.</exception>
    public static IReadOnlyList<OcrResult> ReadText(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using EgamiInput input = new(stream, context ?? EgamiContext.Default, default);
        return DjVuReader.ReadText(input, options ?? ReaderOptions.Default);
    }

    /// <summary>Reads the hidden text of every page of a DjVu document held in memory; see <see cref="ReadText(string, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The document's bytes.</param>
    /// <param name="context">The context whose safety limits apply, or <see langword="null"/> for the default.</param>
    /// <param name="options">How to read a damaged text chunk: leniently (the default) or strictly.</param>
    /// <returns>Each page's text.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-text"/>
    /// </example>
    /// <exception cref="CorruptDataException">The data is not a DjVu document, or a text chunk is damaged and the read is strict.</exception>
    public static IReadOnlyList<OcrResult> ReadText(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return ReadText(Raster.AsStream(data), context, options);
    }
}

/// <summary>Which of a DjVu page's layers to read, with <see cref="DjVuReaderOptions.Layer"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-layers"/>
/// </example>
public enum DjVuLayer
{
    /// <summary>The page: the foreground's colours where the mask is black, the background elsewhere.</summary>
    Page,

    /// <summary>The mask alone, as a <see cref="Pixels.Gray8"/> page: black where the mask is set, white elsewhere.</summary>
    Mask,

    /// <summary>The foreground: the page's colours where the mask is black, white elsewhere.</summary>
    Foreground,

    /// <summary>The background alone, as if the page had no mask; white for a page without one.</summary>
    Background,
}

/// <summary>Options for reading DjVu.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-pages"/>
/// </example>
public sealed record DjVuReaderOptions : ReaderOptions
{
    private readonly int? _page;
    private readonly DjVuLayer _layer;

    /// <summary>Gets the default options.</summary>
    public static new DjVuReaderOptions Default { get; } = new();

    /// <summary>
    /// Gets which page to read, from 0, in the document's order. <see langword="null"/> (the default) reads the first.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? Page
    {
        get => _page;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The page index cannot be negative.");
            }

            _page = value;
        }
    }

    /// <summary>
    /// Gets which layer to read: <see cref="DjVuLayer.Page"/> (the default) for the page as it shows, or the mask, foreground or
    /// background alone. Each is painted at the page's size, so that it lines up with the page and its hidden text, as
    /// DjVuLibre's ddjvu -mode renders it; a layer the page does not have loads white.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a <see cref="DjVuLayer"/>.</exception>
    public DjVuLayer Layer
    {
        get => _layer;
        init => _layer = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a DjVu layer.");
    }
}

/// <summary>Details only DjVu has, kept in <see cref="RasterMetadata.FormatDetails"/>: which page this is and what its INFO chunk says.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-pages"/>
/// </example>
public sealed class DjVuDetails : FormatDetails
{
    /// <summary>Gets or sets the page, from 0.</summary>
    public int Page { get; set; }

    /// <summary>Gets or sets the page's id in a multi-page document's directory (often its file name), or empty for a single page.</summary>
    public string PageId { get; set; } = "";

    /// <summary>Gets or sets the encoder version the INFO chunk records (26 for files from 2005 on).</summary>
    public int Version { get; set; }

    /// <summary>Gets or sets the gamma of the display the page was made for (2.2 unless the file says otherwise).</summary>
    public double Gamma { get; set; } = 2.2;

    /// <summary>Gets or sets how the page's mask is coded: <c>"JB2"</c>, <c>"MMR"</c>, or <see langword="null"/> for a page without one.</summary>
    public string? Mask { get; set; }

    /// <summary>
    /// Gets or sets how the page's background is coded: <c>"IW44"</c>, <c>"JPEG"</c>, <c>"JPEG 2000"</c>, or
    /// <see langword="null"/> for a page without one (painted white).
    /// </summary>
    public string? Background { get; set; }

    /// <summary>
    /// Gets or sets how the colour of the mask's black pixels is coded: <c>"IW44"</c>, <c>"JPEG"</c> or <c>"JPEG 2000"</c> for
    /// a foreground image, <c>"Palette"</c> for an FGbz chunk's colour per shape, or <see langword="null"/> for black.
    /// </summary>
    public string? Foreground { get; set; }

    /// <summary>
    /// Gets or sets whether the image is the page's thumbnail from the document's thumbnail file, read instead of the page
    /// because it is at least <see cref="ReaderOptions.MinimumSize"/>.
    /// </summary>
    public bool Thumbnail { get; set; }

    /// <summary>Gets or sets which of the page's layers the image is: the page itself unless <see cref="DjVuReaderOptions.Layer"/> asked for another.</summary>
    public DjVuLayer Layer { get; set; }

    /// <inheritdoc/>
    public override FormatDetails Copy() => (DjVuDetails)MemberwiseClone();
}
