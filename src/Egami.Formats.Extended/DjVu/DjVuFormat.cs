using Egami.Metadata;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// DjVu (DjVu v3), the format of scanned books and documents: pages whose text is a bilevel mask coded by JB2 or MMR, over
/// colour layers. Load reads a page (<see cref="DjVuReaderOptions.Page"/>, the first by default) and LoadAll every page; a
/// bilevel page loads as <see cref="Pixels.Gray8"/>, black 0 and white 255. Single-page files, bundled multi-page documents and
/// indirect ones (each page a file of its own beside the index, read when the index is loaded from a path) are read; shared
/// shape dictionaries are followed. The page's rotation is reported as <see cref="RasterInfo.Orientation"/> and kept in the
/// metadata, not applied: AutoOrient turns the page. Registered with <see cref="ExtendedContextExtensions.WithDjVu"/>.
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
}

/// <summary>Options for reading DjVu.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="djvu-pages"/>
/// </example>
public sealed record DjVuReaderOptions : ReaderOptions
{
    private readonly int? _page;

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

    /// <inheritdoc/>
    public override FormatDetails Copy() => (DjVuDetails)MemberwiseClone();
}
