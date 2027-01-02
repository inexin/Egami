using Egami.Compression;

namespace Egami.Formats.Png;

/// <summary>How the PNG writer filters scanlines before compression (PNG specification, section 12.7).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/ApiExamples.cs" region="png-writer"/>
/// </example>
public enum PngFilterMode
{
    /// <summary>
    /// For each row, try all five filters and keep the one with the smallest sum of absolute values, as the specification recommends.
    /// Palette images and bit depths below 8 use no filter.
    /// </summary>
    Adaptive,

    /// <summary>No filter.</summary>
    None,

    /// <summary>Difference from the pixel to the left.</summary>
    Sub,

    /// <summary>Difference from the pixel above.</summary>
    Up,

    /// <summary>Difference from the average of left and above.</summary>
    Average,

    /// <summary>Difference from the Paeth predictor of left, above and upper-left.</summary>
    Paeth,
}

/// <summary>The Deflate strategy for the image data.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/ApiExamples.cs" region="png-writer"/>
/// </example>
public enum PngCompressionStrategy
{
    /// <summary>The strategy Egami picks. Currently <see cref="Standard"/>.</summary>
    Auto,

    /// <summary>The level's own parser, which finds matches of any distance.</summary>
    Standard,

    /// <summary>
    /// The same as <see cref="Standard"/>: libdeflate's parsers are already tuned for filtered data, and zlib's separate strategy
    /// was never smaller in Egami's benchmarks.
    /// </summary>
    Filtered,

    /// <summary>Huffman coding only, no string matching, in one pass over the data. Fast, and the level does not apply.</summary>
    HuffmanOnly,

    /// <summary>Only runs of one byte, found at 5 equal bytes, as fdeflate's run-length mode does: much faster than level 1, and close to it on filtered rows. The level does not apply.</summary>
    RunLengthEncoding,
}

/// <summary>Options for writing PNG. The defaults keep every pixel exactly, in the color type that matches the raster's pixel type.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/ApiExamples.cs" region="png-writer"/>
/// </example>
public sealed class PngWriterOptions : WriterOptions
{
    private readonly int? _bitDepth;
    private readonly PngFilterMode _filter;
    private readonly int? _frameCount;

    private readonly int _compressionLevel = DeflateCompressor.DefaultLevel;
    private readonly int _compressionChunkSize = DeflateWriteStream.DefaultChunkSize;
    private readonly int _maxIdatSize = 64 * 1024;

    /// <summary>Gets the default options.</summary>
    public static new PngWriterOptions Default { get; } = new();

    /// <summary>
    /// Gets the color type to write, or <see langword="null"/> to follow the pixel type (or <see cref="Reduce"/>). A palette for an
    /// image with more colors than the bit depth holds is built as <see cref="Palette"/> says.
    /// </summary>
    public PngColorType? ColorType { get; init; }

    /// <summary>
    /// Gets how a palette is built when <see cref="ColorType"/> is <see cref="PngColorType.Palette"/> and the image has more colors
    /// than fit; partial alpha is kept in the palette. Defaults to <see cref="Quantization.PaletteOptions.Default"/>. Images whose
    /// colors fit keep them exactly, and <see cref="Reduce"/> never quantizes.
    /// </summary>
    public Quantization.PaletteOptions Palette { get; init; } = Quantization.PaletteOptions.Default;

    /// <summary>
    /// Gets whether only the first frame is written. Defaults to <see langword="false"/>: a raster with more than one frame is
    /// written as an APNG, which viewers without APNG support show as its first frame.
    /// </summary>
    public bool FirstFrameOnly { get; init; }

    /// <summary>
    /// Gets how many frames an APNG written with <see cref="RasterEncoder{TPixel}.WriteFrame"/> will have, or
    /// <see langword="null"/> to count them. APNG stores the count before the first frame: a seekable stream has it filled in at
    /// <see cref="RasterEncoder{TPixel}.Complete"/>, but a stream that cannot seek needs it here. Save counts the raster's frames
    /// and ignores this.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? FrameCount
    {
        get => _frameCount;
        init => _frameCount = value is null or >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "An APNG has at least one frame.");
    }

    /// <summary>
    /// Gets the bit depth to write, or <see langword="null"/> for the color type's natural depth.
    /// Lower depths than the image holds round each value to the nearest one the depth can store.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 1, 2, 4, 8 or 16.</exception>
    public int? BitDepth
    {
        get => _bitDepth;
        init => _bitDepth = value is null or 1 or 2 or 4 or 8 or 16 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "PNG bit depths are 1, 2, 4, 8 and 16.");
    }

    /// <summary>
    /// Gets a value indicating whether to scan the image first and write the smallest exact form: no alpha when every pixel is opaque,
    /// gray when every pixel is gray, a palette when there are at most 256 colors, and the lowest bit depth that keeps every value.
    /// The file decodes to exactly the same pixels. Ignored when <see cref="ColorType"/> is set. Defaults to <see langword="false"/>.
    /// </summary>
    public bool Reduce { get; init; }

    /// <summary>Gets how rows are filtered. Defaults to <see cref="PngFilterMode.Adaptive"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not one of <see cref="PngFilterMode"/>'s.</exception>
    public PngFilterMode Filter
    {
        get => _filter;
        init => _filter = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown PNG filter mode.");
    }

    /// <summary>
    /// Gets the Deflate compression level, 0 (stored, fastest) to 12 (smallest, slowest), written by Egami's own encoder, a port
    /// of libdeflate. Defaults to 6, which is 2.5% smaller and faster than the runtime's zlib at level 5, the default before 1.6.
    /// Levels 10 to 12 search for the smallest output and write several times slower. Ignored for
    /// <see cref="PngCompressionStrategy.HuffmanOnly"/> and <see cref="PngCompressionStrategy.RunLengthEncoding"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 12.</exception>
    public int CompressionLevel
    {
        get => _compressionLevel;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, DeflateCompressor.MaxLevel);
            _compressionLevel = value;
        }
    }

    /// <summary>
    /// Gets how many bytes of image data are compressed at once, from <see cref="DeflateWriteStream.MinChunkSize"/> (64 KiB) up to
    /// <see cref="DeflateWriteStream.WholeStream"/>. Each chunk sees the 32 KiB before it as history, so a larger chunk only
    /// finds a few more matches, at the cost of more memory; <see cref="DeflateWriteStream.WholeStream"/> holds all the image data
    /// until the end and compresses it in one go, to exactly what libdeflate would write. Defaults to 1 MiB. With
    /// <see cref="ParallelCompression"/> the bands are 1 MiB whatever this is.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 64 KiB.</exception>
    public int CompressionChunkSize
    {
        get => _compressionChunkSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, DeflateWriteStream.MinChunkSize);
            _compressionChunkSize = value;
        }
    }

    /// <summary>Gets the Deflate strategy. Defaults to <see cref="PngCompressionStrategy.Auto"/>.</summary>
    public PngCompressionStrategy CompressionStrategy { get; init; }

    /// <summary>
    /// Gets whether to write the image Adam7 interlaced, so a viewer can show a coarse version before the whole file has arrived.
    /// Defaults to <see langword="false"/>, and an interlaced source is written non-interlaced unless this is set: interlaced files
    /// are usually larger and slower to write and read. Every color type, bit depth, palette and APNG frame can be interlaced; a
    /// streamed encode holds the whole image until the last row, since the first pass needs rows from the whole height.
    /// </summary>
    public bool Interlace { get; init; }

    /// <summary>
    /// Gets whether to compress large images on several threads, up to <see cref="EgamiContext.MaxParallelism"/>. The image data is
    /// cut into fixed bands of about 1 MiB, each compressed on its own, so the file is the same whatever the number of threads, and
    /// usually under 1% larger than with this off. Only images with more than 4 MiB of image data are split; smaller ones are
    /// written as when this is off. Defaults to <see langword="false"/>.
    /// </summary>
    public bool ParallelCompression { get; init; }

    /// <summary>Gets the image data size above which <see cref="ParallelCompression"/> splits the data, in bytes. For tests.</summary>
    internal long ParallelThreshold { get; init; } = 4 * 1024 * 1024;

    /// <summary>Gets the uncompressed size of a band for <see cref="ParallelCompression"/>, in bytes. For tests.</summary>
    internal int ParallelBandSize { get; init; } = ParallelDeflateWriter.BandSize;

    /// <summary>Gets the largest IDAT chunk, in bytes. Defaults to 65,536.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    internal int MaxIdatSize
    {
        get => _maxIdatSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxIdatSize = value;
        }
    }
}
