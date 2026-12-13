using Egami.Metadata;

namespace Egami.Formats.JpegXr;

/// <summary>
/// The JPEG XR format (ITU-T T.832, HD Photo), read only, registered in <see cref="EgamiContext.Default"/>: JXR, WDP and HDP
/// files, HD Photo 1.0 streams among them, and JPX files holding JPEG XR (ITU-T T.834).
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-load"/>
/// </example>
public static class JpegXrFormat
{
    /// <summary>Gets the format's registration: name, MIME types, extensions, signature and reader. It has no writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "JPEG XR",
        MimeTypes = ["image/jxr", "image/vnd.ms-photo"],
        Extensions = ["jxr", "wdp", "hdp"],
        SignatureLength = 64,
        Matches = header => JpegXrContainer.Matches(header) || JpegXrContainer.MatchesBoxed(header),
        Reader = JpegXrReader.Instance,
    };
}

/// <summary>Options for reading JPEG XR.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-options"/>
/// </example>
public sealed record JpegXrReaderOptions : ReaderOptions
{
    /// <summary>Gets whether to decode on several threads an image too small to gain from it, for tests.</summary>
    internal bool ForcePipeline { get; init; }

    /// <summary>
    /// Gets what the pixels are: <see cref="JpegXrComponents.Color"/> (the default) makes gray, RGB or CMYK pixels;
    /// <see cref="JpegXrComponents.Raw"/> returns the image's channels as stored.
    /// </summary>
    public JpegXrComponents Components { get; init; }

    /// <summary>
    /// Gets the bands used. <see cref="JpegXrBands.All"/> (the default) uses every band the image holds; the others leave out
    /// the finer ones for a quicker, coarser picture of the same size. A band the image does not hold changes nothing. The
    /// bands left out of a frequency-ordered image are not read at all. For a smaller picture, set
    /// <see cref="ReaderOptions.MinimumSize"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a member of <see cref="JpegXrBands"/>.</exception>
    public JpegXrBands Bands
    {
        get => _bands;
        init => _bands = value is >= JpegXrBands.All and <= JpegXrBands.DcOnly ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a set of bands.");
    }

    private readonly JpegXrBands _bands;
}

/// <summary>What a JPEG XR image's pixels are made from.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-options"/>
/// </example>
public enum JpegXrComponents
{
    /// <summary>
    /// Color: gray, RGB or CMYK, with alpha where the pixel type has room for it. YCC images are converted to RGB, images of
    /// four to eight channels give their first four as CMYK, and premultiplied alpha is divided out.
    /// </summary>
    Color,

    /// <summary>
    /// The image's channels as stored: 1 as gray, 3 as RGB (Y, Cb and Cr for a YCC image), 3 and alpha as RGBA and 4 as CMYK.
    /// Premultiplied color stays premultiplied. An image of more channels than a pixel type holds, such as CMYK with alpha,
    /// loads only with <see cref="SampleImage.Load(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    Raw,
}

/// <summary>How a JPEG XR image plane's samples are coded (T.832's INTERNAL_CLR_FMT).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-details"/>
/// </example>
public enum JpegXrInternalColor
{
    /// <summary>Luma only.</summary>
    YOnly = 0,

    /// <summary>Luma with chroma at half the width and height.</summary>
    Yuv420 = 1,

    /// <summary>Luma with chroma at half the width.</summary>
    Yuv422 = 2,

    /// <summary>Luma with full-resolution chroma.</summary>
    Yuv444 = 3,

    /// <summary>Luma, chroma and black.</summary>
    YuvK = 4,

    /// <summary>Components with no color transform.</summary>
    NComponent = 6,
}

/// <summary>Which frequency bands a JPEG XR image holds (T.832's BANDS_PRESENT).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-details"/>
/// </example>
public enum JpegXrBands
{
    /// <summary>Every band, with flexbits.</summary>
    All = 0,

    /// <summary>Every band without flexbits.</summary>
    NoFlexbits = 1,

    /// <summary>No highpass band.</summary>
    NoHighpass = 2,

    /// <summary>The DC band only.</summary>
    DcOnly = 3,
}

/// <summary>Where a JPEG XR file keeps its alpha channel.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-details"/>
/// </example>
public enum JpegXrAlphaStorage
{
    /// <summary>There is no alpha.</summary>
    None,

    /// <summary>In the image's codestream, macroblock by macroblock.</summary>
    Interleaved,

    /// <summary>In a codestream of its own.</summary>
    Separate,
}

/// <summary>Details only JPEG XR has, kept in <see cref="RasterMetadata.FormatDetails"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/JpegXr.cs" region="jpegxr-details"/>
/// </example>
public sealed class JpegXrDetails : FormatDetails
{
    /// <summary>Gets or sets the pixel format's name as T.832 gives it, such as 24bppBGR.</summary>
    public string PixelFormat { get; set; } = string.Empty;

    /// <summary>Gets or sets the pixel format's identifier.</summary>
    public Guid PixelFormatId { get; set; }

    /// <summary>Gets or sets the bits of the widest sample.</summary>
    public int BitDepth { get; set; }

    /// <summary>Gets or sets whether samples are fixed point, floating point or shared-exponent, which can exceed white.</summary>
    public bool IsHdr { get; set; }

    /// <summary>Gets or sets how the image's samples are coded.</summary>
    public JpegXrInternalColor ColorCoding { get; set; }

    /// <summary>Gets or sets the overlap filtering (OVERLAP_MODE): 0 none, 1 one level, 2 two levels.</summary>
    public int Overlap { get; set; }

    /// <summary>Gets or sets which frequency bands the image holds.</summary>
    public JpegXrBands Bands { get; set; }

    /// <summary>Gets or sets the number of tile columns.</summary>
    public int TileColumns { get; set; }

    /// <summary>Gets or sets the number of tile rows.</summary>
    public int TileRows { get; set; }

    /// <summary>Gets or sets whether the codestream is in frequency order rather than spatial order.</summary>
    public bool IsFrequencyOrder { get; set; }

    /// <summary>Gets or sets where the alpha channel is kept.</summary>
    public JpegXrAlphaStorage AlphaStorage { get; set; }

    /// <summary>Gets or sets whether the stored color is premultiplied by alpha; Egami loads it with straight alpha.</summary>
    public bool IsPremultiplied { get; set; }

    /// <inheritdoc/>
    public override FormatDetails Copy() => (JpegXrDetails)MemberwiseClone();
}
