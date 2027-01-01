using Egami.Pixels;

namespace Egami.Formats;

/// <summary>How a reader handles damaged data.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/MemoryAndSecurity.cs" region="untrusted"/>
/// </example>
public enum RecoveryMode
{
    /// <summary>
    /// Return what was decoded when the data ends early or a checksum fails after valid pixels, and note the problem in
    /// <see cref="Metadata.RasterMetadata.Warnings"/>. Data that would need guessing, such as an invalid header, still throws.
    /// </summary>
    Lenient,

    /// <summary>Throw <see cref="CorruptDataException"/> on any problem.</summary>
    Strict,
}

/// <summary>Options for reading. The defaults read everything leniently. Formats with options of their own derive from it, such as JpegReaderOptions.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/AnimationAndMetadata.cs" region="scaled-decode"/>
/// </example>
public record ReaderOptions
{
    /// <summary>Gets the default options.</summary>
    public static ReaderOptions Default { get; } = new();

    /// <summary>Gets how damaged data is handled. Defaults to <see cref="RecoveryMode.Lenient"/>.</summary>
    public RecoveryMode Recovery { get; init; }

    /// <summary>Gets whether metadata such as EXIF, ICC, XMP and text is read. Defaults to <see langword="true"/>.</summary>
    public bool ReadMetadata { get; init; } = true;

    /// <summary>
    /// Gets whether loading from a path looks for a world file beside the image (see <see cref="Metadata.WorldFile.SidecarPaths"/>)
    /// and, when the image has no geo-reference of its own, sets <see cref="Metadata.RasterMetadata.GeoReference"/> from it
    /// (with no CRS, since a world file has none). Defaults to <see langword="false"/>. Applies to <c>Load</c>, <c>LoadAll</c>
    /// and <c>Probe</c> with a path, sync or async; a damaged world file is a WorldFile.Damaged warning, or an error with
    /// <see cref="RecoveryMode.Strict"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
    /// </example>
    public bool ReadWorldFile { get; init; }

    /// <summary>
    /// Gets the encoding to convert the pixels to while loading, or <see langword="null"/> (the default) to load them as stored.
    /// Loading with it gives the same pixels and metadata as loading without it and then calling
    /// <see cref="Raster.ConvertColor{TTo}"/> with the type asked for; loading in the natural type keeps the type when the model
    /// stays the same, and otherwise picks the target model's type of the same depth (a CMYK JPEG converted to sRGB loads as
    /// <see cref="Pixels.Rgb8"/>). Conversion uses <see cref="Colors.ColorTransformOptions.Default"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="convert-on-load"/>
    /// </example>
    public Colors.ColorProfile? ConvertColorTo { get; init; }

    /// <summary>
    /// Gets how to read the HDR rendition of a file that carries a gain map (Ultra HDR, ISO 21496-1 and Apple JPEGs), or
    /// <see langword="null"/> (the default) to read the SDR base image as stored, with the map kept in
    /// <see cref="Metadata.RasterMetadata.GainMap"/>. Set, the load gives linear <see cref="Pixels.RgbaF16"/> with 1.0 as SDR
    /// white; a file without a gain map loads as it would without it. A <see cref="RasterDecoder"/> gives the same rows,
    /// after decoding a file that can carry a gain map whole. <see cref="Region"/> and <see cref="MinimumSize"/> cannot
    /// be combined with it.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Hdr.cs" region="gain-map"/>
    /// </example>
    public HdrDecode? Hdr { get; init; }

    /// <summary>Gets the frames to read. Defaults to all of them. Use <c>..1</c> for only the first frame.</summary>
    public Range Frames { get; init; } = Range.All;

    /// <summary>
    /// Gets the smallest size the caller needs, or <see langword="null"/> for full size. The image is decoded reduced by the largest
    /// whole factor N that keeps it at least this big: ceil(width / N) by ceil(height / N), each pixel the alpha-weighted average
    /// of an N × N block of encoded values (partial blocks at the right and bottom edges average the pixels they have). JPEG keeps
    /// its IDCT scaling by 1/2, 1/4 or 1/8 and averages blocks only beyond 1/8. With <see cref="Region"/> the factor is chosen
    /// for the region.
    /// </summary>
    /// <remarks>Before 1.x 2.2, formats other than JPEG ignored this.</remarks>
    public Size? MinimumSize { get; init; }

    /// <summary>
    /// Gets the rectangle to decode, in stored pixels (before EXIF orientation), or <see langword="null"/> for the whole image.
    /// It is clipped to the image and applied before <see cref="MinimumSize"/>; the result is exactly the clipped rectangle, never
    /// widened to a block boundary. For JPEG with a reduced scale the result is the scaled image cropped to the scaled rectangle.
    /// </summary>
    /// <remarks>A rectangle that misses the image entirely, or has no area, throws <see cref="ArgumentOutOfRangeException"/>.</remarks>
    public Rect? Region { get; init; }

    /// <summary>
    /// Gets the reduction a reader that scales while decoding (JPEG) should use, chosen from the stored size, or
    /// <see langword="null"/> to choose from <see cref="MinimumSize"/> alone as in 1.3. Set by the streaming path, never by callers.
    /// </summary>
    internal Func<int, int, int>? NativeScale { get; init; }

    /// <summary>
    /// Gets the format to read with, skipping detection, or <see langword="null"/> to detect it from the data. Set by the overloads
    /// that take a <see cref="FormatInfo"/>, such as <see cref="Raster.Load(Stream, FormatInfo, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    internal FormatInfo? Format { get; init; }
}

/// <summary>How to read the HDR rendition of an image with a gain map, for <see cref="ReaderOptions.Hdr"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Hdr.cs" region="gain-map"/>
/// </example>
public sealed record HdrDecode
{
    /// <summary>
    /// Gets the display headroom to render for: the display's peak over SDR white, linear (4 for a display four times as bright
    /// as SDR white), or <see langword="null"/> (the default) for the gain map's full HDR capacity.
    /// </summary>
    public double? Headroom { get; init; }
}

/// <summary>How a decode produces rows, as <see cref="RasterInfo.Access"/> reports it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Streaming.cs" region="region"/>
/// </example>
public enum RasterAccess
{
    /// <summary>The image is decoded into an internal buffer first, and rows are served from it.</summary>
    Buffered,

    /// <summary>Rows are decoded as they are asked for, holding only the format's own working set.</summary>
    Streamed,
}

/// <summary>
/// Options for writing. Each format has a subclass with its own settings; writers given this base class use their defaults.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Extending.cs" region="custom-format"/>
/// </example>
public class WriterOptions
{
    /// <summary>Gets the default options.</summary>
    public static WriterOptions Default { get; } = new();

    /// <summary>
    /// Gets how to sign the saved file with Content Credentials (C2PA), or <see langword="null"/> to write it unsigned. The raster
    /// is encoded once, as usual, and the signed file is what reaches the stream or the path. Several images saved to one file
    /// (<see cref="Raster.SaveAll(IEnumerable{Raster}, Stream, FormatInfo, WriterOptions?)"/>) are signed together as one file with
    /// one hard binding, and the claim thumbnail is of the first. A format that cannot hold the store throws
    /// <see cref="UnsupportedFormatException"/> rather than writing an unsigned file. A signed save to a path is written beside it
    /// and replaces the file only when it is whole, so the path may be the file the new one is signed from
    /// (<see cref="Egami.ContentCredentials.C2paSaveSigning.ParentPath"/>) and a failure leaves that file as it was.
    /// Defaults to <see langword="null"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-on-save"/>
    /// </example>
    public Egami.ContentCredentials.C2paSaveSigning? ContentCredentials { get; init; }

    /// <summary>Gets whether to leave out all metadata. Defaults to <see langword="false"/>: writers keep whatever their format supports.</summary>
    public bool StripMetadata { get; init; }

    /// <summary>
    /// Gets whether saving to a path also writes a world file beside the image (<see cref="Metadata.WorldFile.SidecarPath"/>,
    /// photo.jgw for photo.jpg) from the raster's <see cref="Metadata.RasterMetadata.GeoReference"/>, when it has a transform (or
    /// enough ground control points to fit one). Defaults to <see langword="false"/>. The world file holds no CRS; ignored with
    /// <see cref="StripMetadata"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
    /// </example>
    public bool WriteWorldFile { get; init; }

    /// <summary>
    /// Gets whether to leave out an embedded ICC profile that means sRGB (<see cref="Colors.ColorProfile.IsEquivalentTo"/>), which
    /// saves about 3 KB on a web image; PNG writes its small sRGB chunk instead. Defaults to <see langword="false"/>, so output
    /// is as in 1.0.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="omit-srgb"/>
    /// </example>
    public bool OmitSrgbProfile { get; init; }

    /// <summary>
    /// Returns the ICC profile to embed: the raster's, with its adaptive tone mapping curve, or none when
    /// <see cref="OmitSrgbProfile"/> drops it (never one that holds a curve). <paramref name="gray"/> says the pixels saved are
    /// gray or CMYK, for which no profile is made to hold a curve.
    /// </summary>
    internal ReadOnlyMemory<byte> ProfileToWrite(Metadata.RasterMetadata metadata, bool gray = false)
    {
        ReadOnlyMemory<byte> icc = metadata.IccForSave(!gray);
        if (!gray)
        {
            // A gray raster written as RGB takes the RGB profile its gray one stands for.
            icc = metadata.ProfileForm(icc, gray: false);
        }

        if (!OmitSrgbProfile || icc.IsEmpty || metadata.Hdr?.AdaptiveToneMap is not null)
        {
            return icc;
        }

        try
        {
            return Colors.ColorProfile.FromIcc(icc.Span).IsEquivalentTo(Colors.ColorProfile.Srgb) ? default : icc;
        }
        catch (EgamiException)
        {
            return icc;
        }
    }
}

/// <summary>What a file's header says, read without decoding pixels.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Extending.cs" region="custom-format"/>
/// </example>
public sealed record RasterInfo
{
    /// <summary>Gets the format.</summary>
    public required FormatInfo Format { get; init; }

    /// <summary>Gets the width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Gets the height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>Gets the layout of the pixel type <see cref="Raster.Load(Stream, EgamiContext?, ReaderOptions?)"/> would return.</summary>
    public required PixelLayoutInfo Layout { get; init; }

    /// <summary>Gets the number of frames, or <see langword="null"/> if finding out would need more than the header.</summary>
    public int? FrameCount { get; init; }

    /// <summary>
    /// Gets how many images <see cref="Raster.LoadAll(Stream, EgamiContext?, ReaderOptions?)"/> would return: 1 for formats that hold
    /// one image (an animation is one image), the page count of a TIFF, or <see langword="null"/> when finding out would need more
    /// than the header.
    /// </summary>
    public int? ImageCount { get; init; }

    /// <summary>
    /// Gets the bits each palette index takes as stored, 1, 2, 4 or 8, or <see langword="null"/> when the image is not stored as
    /// palette indices or the format's reader does not say. See <see cref="Quantization.IndexedImage.Load(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    public int? BitsPerIndex { get; init; }

    /// <summary>
    /// Gets the number of layers and groups of a layered file (XCF, OpenRaster, Krita and Paint.NET from Egami.Formats.Extended), or
    /// <see langword="null"/> when the format's reader does not say, as for PSD. A load gives them as one picture;
    /// Egami.Formats.Extended's <c>LayeredImage</c> gives the layers.
    /// </summary>
    public int? LayerCount { get; init; }

    /// <summary>Gets whether the header shows any metadata, such as EXIF, ICC, XMP or text.</summary>
    public bool HasMetadata { get; init; }

    /// <summary>Gets an estimate of the bytes a full load in the natural pixel type would allocate, so large images can be rejected before decoding.</summary>
    public long EstimatedBytes { get; init; }

    /// <summary>
    /// Gets the EXIF orientation: how the stored pixels must be turned to show the image upright. Load returns the pixels as
    /// stored; apply this with <c>AutoOrient</c>. <see cref="Metadata.ImageOrientation.Normal"/> when the file says nothing.
    /// </summary>
    public Metadata.ImageOrientation Orientation { get; init; } = Metadata.ImageOrientation.Normal;

    /// <summary>
    /// Gets how many times an animation plays (0 for forever), as <see cref="Metadata.RasterMetadata.LoopCount"/> would say, or
    /// <see langword="null"/> for formats without animation.
    /// </summary>
    public int? LoopCount { get; init; }

    /// <summary>
    /// Gets where the image lies on the Earth, as <see cref="Metadata.RasterMetadata.GeoReference"/> would say (a GeoTIFF's
    /// tags), read from the header alone, or <see langword="null"/>.
    /// </summary>
    public Metadata.GeoReference? GeoReference { get; init; }

    /// <summary>
    /// Gets whether a <see cref="RasterDecoder"/> streams this image's rows or decodes it into a buffer first. Set by
    /// <see cref="Raster.Probe(Stream, EgamiContext?, ReaderOptions?)"/> and the decoder; formats need not set it.
    /// </summary>
    public RasterAccess Access { get; init; }

    /// <summary>
    /// Gets the most bytes a <see cref="RasterDecoder"/> holds while decoding with the same options, besides the caller's band or
    /// target. Set by <see cref="Raster.Probe(Stream, EgamiContext?, ReaderOptions?)"/> and the decoder; formats need not set it.
    /// </summary>
    public long WorkingBytes { get; init; }
}
