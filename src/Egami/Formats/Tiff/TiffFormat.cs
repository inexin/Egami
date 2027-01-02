using Egami.Compression;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Tiff;

/// <summary>The TIFF format, registered in <see cref="EgamiContext.Default"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-load"/>
/// </example>
public static class TiffFormat
{
    /// <summary>Gets the format's registration: name, MIME type, extensions, signature, reader and writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "TIFF",
        MimeTypes = ["image/tiff"],
        Extensions = ["tif", "tiff"],
        SignatureLength = TiffReader.SignatureLength,
        Matches = TiffReader.Matches,
        Reader = TiffReader.Instance,
        Writer = TiffWriter.Instance,
    };
}

/// <summary>Options for reading TIFF.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-page"/>
/// </example>
public sealed record TiffReaderOptions : ReaderOptions
{
    /// <summary>
    /// Gets the page Load returns, by its index among the full-resolution pages, or <see langword="null"/> (the default) for the
    /// first. Reduced-resolution pages and SubIFDs are never counted.
    /// </summary>
    public int? Page { get; init; }

    /// <summary>
    /// Gets whether LoadAll also returns the reduced-resolution pages and SubIFD previews, each after the page it belongs to.
    /// Defaults to <see langword="false"/>: only full-resolution pages.
    /// </summary>
    public bool IncludeReducedPages { get; init; }

    /// <summary>Gets the directory LoadAll asks for: a main-chain index and a SubIFD index (-1 for none). Overrides <see cref="Page"/>.</summary>
    internal (int Chain, int Sub)? Directory { get; init; }

    /// <summary>Gets what the pages of one LoadAll keep of their metadata between them.</summary>
    internal TiffMetadataShare? Share { get; init; }
}

/// <summary>Options for writing TIFF.</summary>
/// <remarks>
/// Re-saving a raster loaded from TIFF keeps the source's compression, predictor, tiling and byte order for every option left at
/// <see langword="null"/>, so a round trip writes the same kind of file. A JPEG, WebP or JPEG XL source compression is kept only
/// while the raster is unchanged since loading; otherwise it falls back to Deflate, to avoid a second lossy pass.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-save"/>
/// </example>
public sealed class TiffWriterOptions : WriterOptions
{
    // What GDAL's (libtiff's) default level 6 is in libdeflate; 1-bit pages at 6 come out about 9% larger than GDAL's.
    private const int BilevelCompressionLevel = 7;

    private readonly int? _compressionLevel;
    private readonly int _zstdLevel = 9;
    private readonly int _lzmaPreset = 6;
    private readonly int _quality = 75;
    private readonly int? _tileSize;
    private readonly float? _jxlDistance;
    private readonly int _jxlEffort = 5;
    private readonly int? _overviewCount;

    /// <summary>Gets the default options.</summary>
    public static new TiffWriterOptions Default { get; } = new();

    /// <summary>
    /// Gets the compression, or <see langword="null"/> (the default) for the TIFF source's, else <see cref="TiffCompression.Deflate"/>.
    /// The writer takes <see cref="TiffCompression.None"/>, <see cref="TiffCompression.Lzw"/>, <see cref="TiffCompression.Deflate"/>,
    /// <see cref="TiffCompression.Zstd"/>, <see cref="TiffCompression.Lzma"/>, <see cref="TiffCompression.PackBits"/>, <see cref="TiffCompression.CcittGroup3"/> and <see cref="TiffCompression.CcittGroup4"/>
    /// (1-bit images only), <see cref="TiffCompression.Jpeg"/>, <see cref="TiffCompression.Webp"/> and <see cref="TiffCompression.JpegXl"/>.
    /// </summary>
    public TiffCompression? Compression { get; init; }

    /// <summary>
    /// Gets the Deflate level, 0 (stored) to 12 (smallest, slowest), written by Egami's own encoder, a port of libdeflate.
    /// Defaults to 6, as PNG's. Left unset, 1-bit pages are written at 7, which is what GDAL's default level 6 is in libdeflate:
    /// at 6 they are noticeably larger than GDAL's. A level that is set applies to every page.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 12.</exception>
    public int CompressionLevel
    {
        get => _compressionLevel ?? DeflateCompressor.DefaultLevel;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, DeflateCompressor.MaxLevel);
            _compressionLevel = value;
        }
    }

    /// <summary>The Deflate level for a page of <paramref name="bits"/> bits a sample: the set one, else the default for that depth.</summary>
    internal int DeflateLevelFor(int bits) => _compressionLevel ?? (bits == 1 ? BilevelCompressionLevel : DeflateCompressor.DefaultLevel);

    /// <summary>
    /// Gets the Zstandard level, 1 (fastest) to 22 (smallest), for <see cref="TiffCompression.Zstd"/>. Defaults to 9, as libtiff's
    /// ZSTD_LEVEL does. <see cref="CompressionLevel"/> is Deflate's alone.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 22.</exception>
    public int ZstdLevel
    {
        get => _zstdLevel;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 22);
            _zstdLevel = value;
        }
    }

    /// <summary>
    /// Gets the LZMA preset, 0 (fastest) to 9 (smallest), for <see cref="TiffCompression.Lzma"/>, with xz's meanings. Defaults to
    /// 6, as libtiff's LZMA_PRESET does. LZMA writes slowly at the higher presets; <see cref="CompressionLevel"/> is Deflate's alone.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 9.</exception>
    public int LzmaPreset
    {
        get => _lzmaPreset;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            _lzmaPreset = value;
        }
    }

    /// <summary>
    /// Gets the predictor for LZW, Deflate, Zstandard and LZMA, or <see langword="null"/> (the default) for the source's, else
    /// <see cref="TiffPredictor.Horizontal"/> for 8, 16 and 32-bit integer samples and <see cref="TiffPredictor.FloatingPoint"/>
    /// for float samples. <see cref="TiffPredictor.None"/> turns it off.
    /// </summary>
    public TiffPredictor? Predictor { get; init; }

    /// <summary>Gets the quality of JPEG and lossy WebP compression, 1 to 100, with the JPEG and WebP writers' meanings. Defaults to 75.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 100.</exception>
    public int Quality
    {
        get => _quality;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            _quality = value;
        }
    }

    /// <summary>
    /// Gets the distance <see cref="TiffCompression.JpegXl"/> strips and tiles are written at, on the JPEG XL writer's
    /// <see cref="Jxl.JxlWriterOptions.Distance"/> scale (1.0 is visually lossless, larger values give smaller files with more
    /// loss, 0.1 to 25), or <see langword="null"/> (the default) for lossless units, every sample exact.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0.1 to 25.</exception>
    public float? JxlDistance
    {
        get => _jxlDistance;
        init
        {
            if (value is float d && !(d >= 0.1f && d <= 25f))
            {
                throw new ArgumentOutOfRangeException(nameof(value), d, "The distance must be from 0.1 to 25.");
            }

            _jxlDistance = value;
        }
    }

    /// <summary>
    /// Gets how hard the JPEG XL encoder works on <see cref="TiffCompression.JpegXl"/> strips and tiles, 1 (fastest) to 10
    /// (smallest), with <see cref="Jxl.JxlWriterOptions.Effort"/>'s meanings. Defaults to 5.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 10.</exception>
    public int JxlEffort
    {
        get => _jxlEffort;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10);
            _jxlEffort = value;
        }
    }

    /// <summary>
    /// Gets the side of square tiles, a multiple of 16, or 0 for strips of about 64 KB of uncompressed rows, or
    /// <see langword="null"/> (the default) for the source's layout, else strips. With <see cref="CloudOptimized"/>,
    /// <see langword="null"/> means 512 and 0 throws.
    /// </summary>
    /// <remarks>Saving buffers one row of tiles, uncompressed, which must fit in one array, about 2 GB.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative, above 65,536 or not a multiple of 16.</exception>
    /// <exception cref="ArgumentException">Thrown when saving, if the tiles are too large to buffer for the image.</exception>
    public int? TileSize
    {
        get => _tileSize;
        init => _tileSize = value is null or 0 || (value > 0 && value <= TiffPage.MaxTileSide && value % 16 == 0)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Tiles are a multiple of 16 pixels square, 65,536 at most; 0 means strips.");
    }

    /// <summary>
    /// Gets whether classic TIFF or BigTIFF is written. Defaults to <see cref="TiffLayout.Classic"/>, which throws before writing
    /// anything when the uncompressed pixels pass 4 GB. With <see cref="CloudOptimized"/>, <see cref="TiffLayout.Classic"/> acts
    /// as <see cref="TiffLayout.Auto"/>: the file is BigTIFF only when it would pass 4 GB, decided from its finished size.
    /// </summary>
    public TiffLayout Layout { get; init; }

    /// <summary>
    /// Gets whether to write the smallest exact form the pixels allow: 1 bit when every pixel is black or white, gray when red,
    /// green and blue are equal, a palette of up to 256 colors for opaque images, 8 bits when every 16-bit sample is a multiple of
    /// 257. Defaults to <see langword="false"/>: each pixel type is written at its own depth.
    /// </summary>
    public bool Reduce { get; init; }

    /// <summary>
    /// Gets whether straight alpha is written premultiplied, with ExtraSamples 1 (associated). Premultiplied pixel types are always
    /// written that way. Defaults to <see langword="false"/>.
    /// </summary>
    public bool AssociatedAlpha { get; init; }

    /// <summary>
    /// Gets whether strips and tiles are compressed on up to <see cref="EgamiContext.MaxParallelism"/> threads, and a
    /// <see cref="CloudOptimized"/> file's overviews filtered on them. The file is the same either way. Defaults to
    /// <see langword="false"/>.
    /// </summary>
    public bool ParallelCompression { get; init; }

    /// <summary>
    /// Gets whether to write a Cloud Optimized GeoTIFF (COG), laid out as GDAL's COG driver writes one: tiled (512 pixels square
    /// unless <see cref="TileSize"/> says otherwise), reduced-resolution overviews in the main chain of IFDs after the full image,
    /// every IFD before the pixel data, and the tiles ordered smallest overview first and full resolution last, each with GDAL's
    /// 4-byte size before it and its last 4 bytes repeated after it. A reader that fetches byte ranges over HTTP can then read
    /// any area at any zoom level with a few requests. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A COG holds one image: saving more than one throws <see cref="ArgumentException"/>. The compression, predictor and quality
    /// options apply to the overviews too, which have the full image's pixel type and samples. The
    /// <see cref="Metadata.GeoReference"/> and the other metadata go in the full image's IFD only. Overviews are made as rows
    /// arrive, each from the level above it, so Save, SaveAsync and streamed encodes all work; the compressed tiles are held until
    /// the image ends, since every offset in the file is known only then: in memory up to 256 MB, then in a temporary file in
    /// <see cref="Path.GetTempPath"/>, deleted when the save ends, fails or is cancelled. The file written is the same either way.
    /// With a <see cref="Metadata.GeoReference.NoData"/> value, samples equal to it (and NaN) weigh nothing in the overviews:
    /// the valid samples' weights are renormalised, and an overview sample with no valid source sample, or none among the source
    /// pixels it covers (its 2 × 2), is the no-data value, as GDAL's COG driver makes it.
    /// </para>
    /// <para>
    /// <see cref="TiffImage.CheckCloudOptimized(string)"/> checks a file's layout, and <see cref="TiffDetails.IsCloudOptimized"/>
    /// says whether a loaded file declared itself one.
    /// </para>
    /// </remarks>
    public bool CloudOptimized { get; init; }

    /// <summary>
    /// Gets the filter that makes each overview of a <see cref="CloudOptimized"/> file from the level above it, or
    /// <see langword="null"/> (the default) for <see cref="ResampleFilter.Bicubic"/>. Alpha weighs the colors as a resize does.
    /// Palette and 1-bit pages always take <see cref="ResampleFilter.Nearest"/>, which keeps their values.
    /// </summary>
    public ResampleFilter? OverviewFilter { get; init; }

    /// <summary>
    /// Gets how many overviews a <see cref="CloudOptimized"/> file has, each half the size of the one before it (rounded down, as GDAL's COG driver does, never below 1), or
    /// <see langword="null"/> (the default) to halve until the smallest fits in one tile. 0 writes none. Halving stops at 1 × 1.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? OverviewCount
    {
        get => _overviewCount;
        init
        {
            if (value is int n)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(n, nameof(value));
            }

            _overviewCount = value;
        }
    }

    /// <summary>Gets how many bytes of compressed tiles a <see cref="CloudOptimized"/> save holds in memory before it spills to a temporary file.</summary>
    internal long SpillBytes { get; init; } = 256L << 20;

    /// <summary>Gets the folder of that temporary file, or <see langword="null"/> for <see cref="Path.GetTempPath"/>.</summary>
    internal string? SpillDirectory { get; init; }
}

/// <summary>A TIFF compression scheme, by its code in the Compression tag.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-save"/>
/// </example>
public enum TiffCompression
{
    /// <summary>No compression (1).</summary>
    None = 1,

    /// <summary>CCITT modified Huffman run lengths (2); read only.</summary>
    CcittRle = 2,

    /// <summary>CCITT Group 3 fax, T.4 (3); 1-bit images only.</summary>
    CcittGroup3 = 3,

    /// <summary>CCITT Group 4 fax, T.6 (4); 1-bit images only.</summary>
    CcittGroup4 = 4,

    /// <summary>LZW (5).</summary>
    Lzw = 5,

    /// <summary>Old-style JPEG from TIFF 6.0 (6); read only, best effort.</summary>
    OldJpeg = 6,

    /// <summary>JPEG as Adobe's TIFF Technical Note 2 describes it (7).</summary>
    Jpeg = 7,

    /// <summary>Deflate (8), the zlib format.</summary>
    Deflate = 8,

    /// <summary>CCITT run lengths on 16-bit words (32771); read only.</summary>
    CcittRleWord = 32771,

    /// <summary>PackBits (32773).</summary>
    PackBits = 32773,

    /// <summary>ThunderScan 4-bit gray (32809); read only.</summary>
    ThunderScan = 32809,

    /// <summary>Deflate under its older private code (32946); read only, written as <see cref="Deflate"/>.</summary>
    AdobeDeflate = 32946,

    /// <summary>SGILog, LogL and LogLuv high dynamic range (34676); read only.</summary>
    SgiLog = 34676,

    /// <summary>SGILog24, LogLuv in 24 bits (34677); read only.</summary>
    SgiLog24 = 34677,

    /// <summary>LZMA (34925), each strip or tile an xz stream of LZMA2, as libtiff writes; written at <see cref="TiffWriterOptions.LzmaPreset"/>.</summary>
    Lzma = 34925,

    /// <summary>Zstandard (50000), libtiff's code; written at <see cref="TiffWriterOptions.ZstdLevel"/>.</summary>
    Zstd = 50000,

    /// <summary>WebP (50001).</summary>
    Webp = 50001,

    /// <summary>
    /// JPEG XL (50002), each strip or tile a JPEG XL codestream or file; written as bare codestreams of gray, RGB and RGBA at 8 or
    /// 16 bits or float, lossless unless <see cref="TiffWriterOptions.JxlDistance"/> is set.
    /// </summary>
    JpegXl = 50002,

    /// <summary>JPEG XL under DNG 1.7's code (52546), for previews and other pages that are not camera RAW; read only.</summary>
    DngJpegXl = 52546,
}

/// <summary>The horizontal differencing applied before LZW, Deflate, Zstandard or LZMA, from the Predictor tag.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-save"/>
/// </example>
public enum TiffPredictor
{
    /// <summary>No prediction (1).</summary>
    None = 1,

    /// <summary>Each sample stored as the difference from the one a pixel to its left (2), for integer samples.</summary>
    Horizontal = 2,

    /// <summary>Adobe's floating-point predictor (3): byte planes, then horizontal differences, for float samples.</summary>
    FloatingPoint = 3,
}

/// <summary>Classic TIFF, with 32-bit offsets and a 4 GB limit, or BigTIFF, with 64-bit offsets.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-save"/>
/// </example>
public enum TiffLayout
{
    /// <summary>Classic TIFF (version 42). Saving throws before writing anything when the file could pass 4 GB.</summary>
    Classic,

    /// <summary>BigTIFF (version 43), which some older readers cannot open.</summary>
    Big,

    /// <summary>Classic TIFF unless the uncompressed pixel bytes pass 4 GB, then BigTIFF.</summary>
    Auto,
}

/// <summary>The byte order of a TIFF file.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
public enum TiffByteOrder
{
    /// <summary>Intel order, "II".</summary>
    LittleEndian,

    /// <summary>Motorola order, "MM".</summary>
    BigEndian,
}

/// <summary>What a page's samples mean, from the PhotometricInterpretation tag.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
public enum TiffPhotometric
{
    /// <summary>Gray, 0 white (0).</summary>
    WhiteIsZero = 0,

    /// <summary>Gray, 0 black (1).</summary>
    BlackIsZero = 1,

    /// <summary>Red, green, blue (2).</summary>
    Rgb = 2,

    /// <summary>Indexes into a ColorMap (3).</summary>
    Palette = 3,

    /// <summary>A 1-bit mask for another page (4).</summary>
    TransparencyMask = 4,

    /// <summary>Inks, usually CMYK (5).</summary>
    Separated = 5,

    /// <summary>Luma and chroma (6).</summary>
    YCbCr = 6,

    /// <summary>CIE L*a*b* with signed a* and b* (8).</summary>
    CieLab = 8,

    /// <summary>CIE L*a*b* with a* and b* offset to unsigned, as ICC stores them (9).</summary>
    IccLab = 9,

    /// <summary>CIE L*a*b* scaled as ITU-T T.42 does (10).</summary>
    ItuLab = 10,

    /// <summary>SGILog luminance (32844).</summary>
    LogL = 32844,

    /// <summary>SGILog luminance and chromaticity (32845).</summary>
    LogLuv = 32845,
}

/// <summary>What an extra sample is, from the ExtraSamples tag.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
public enum TiffExtraSample
{
    /// <summary>
    /// Unspecified data (0), such as the further bands of a GeoTIFF, which Load drops with a warning;
    /// <see cref="TiffImage.ReadBand(string, int, ReaderOptions?, EgamiContext?)"/> reads them.
    /// </summary>
    Unspecified = 0,

    /// <summary>Associated (premultiplied) alpha (1).</summary>
    Associated = 1,

    /// <summary>Unassociated (straight) alpha (2).</summary>
    Unassociated = 2,
}

/// <summary>How a page's samples are numbers, from the SampleFormat tag.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "These are the TIFF specification's names.")]
public enum TiffSampleFormat
{
    /// <summary>Unsigned integers (1).</summary>
    UnsignedInteger = 1,

    /// <summary>
    /// Two's complement integers (2). Load offsets them to unsigned so 0 becomes the middle value, and saving a raster loaded from
    /// signed 8 or 16-bit samples, at that depth and with a lossless compression, offsets them back and writes them signed.
    /// <see cref="TiffImage.ReadBand(string, int, ReaderOptions?, EgamiContext?)"/> reads their values as they are.
    /// </summary>
    SignedInteger = 2,

    /// <summary>IEEE floating point (3).</summary>
    Float = 3,
}

/// <summary>
/// A TIFF tag Egami does not map, kept as it was read so the TIFF writer can write it back: GeoTIFF, DNG and private tags.
/// </summary>
/// <param name="Id">The tag number.</param>
/// <param name="Type">The field type.</param>
/// <param name="Count">The number of values.</param>
/// <param name="Value">The values, little-endian whatever the file's byte order.</param>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
public sealed record TiffTag(int Id, ExifType Type, int Count, ReadOnlyMemory<byte> Value);

/// <summary>Details only TIFF has, kept per page in <see cref="RasterMetadata.FormatDetails"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-details"/>
/// </example>
public sealed class TiffDetails : FormatDetails
{
    /// <summary>Gets or sets the page's index in the file's chain of directories, counting every directory.</summary>
    public int PageIndex { get; set; }

    /// <summary>Gets or sets whether the page is a reduced-resolution copy (NewSubfileType bit 0, or a SubIFD).</summary>
    public bool IsReducedResolution { get; set; }

    /// <summary>Gets or sets the file's byte order. Defaults to little-endian.</summary>
    public TiffByteOrder ByteOrder { get; set; }

    /// <summary>Gets or sets whether the file is classic TIFF or BigTIFF. Defaults to classic.</summary>
    public TiffLayout Layout { get; set; }

    /// <summary>Gets or sets the compression. Defaults to <see cref="TiffCompression.None"/>.</summary>
    public TiffCompression Compression { get; set; } = TiffCompression.None;

    /// <summary>Gets or sets the predictor. Defaults to <see cref="TiffPredictor.None"/>.</summary>
    public TiffPredictor Predictor { get; set; } = TiffPredictor.None;

    /// <summary>Gets or sets what the samples mean. Defaults to <see cref="TiffPhotometric.Rgb"/>.</summary>
    public TiffPhotometric Photometric { get; set; } = TiffPhotometric.Rgb;

    /// <summary>Gets or sets the bits of each sample as stored. Defaults to 8.</summary>
    public int BitsPerSample { get; set; } = 8;

    /// <summary>
    /// Gets or sets how the samples are numbers. Defaults to unsigned integers. A page loaded with
    /// <see cref="TiffSampleFormat.SignedInteger"/> 8 or 16-bit samples is saved signed again; set this to
    /// <see cref="TiffSampleFormat.UnsignedInteger"/> to save the offset values as unsigned.
    /// </summary>
    public TiffSampleFormat SampleFormat { get; set; } = TiffSampleFormat.UnsignedInteger;

    /// <summary>
    /// Gets or sets the samples each pixel has (SamplesPerPixel), extra samples included: the bands
    /// <see cref="TiffImage.ReadBand(string, int, ReaderOptions?, EgamiContext?)"/> can read. Defaults to 1.
    /// </summary>
    public int BandCount { get; set; } = 1;

    /// <summary>Gets or sets whether each sample has its own plane (PlanarConfiguration 2).</summary>
    public bool Planar { get; set; }

    /// <summary>Gets or sets the tile width, or <see langword="null"/> for a page in strips.</summary>
    public int? TileWidth { get; set; }

    /// <summary>Gets or sets the tile height, or <see langword="null"/> for a page in strips.</summary>
    public int? TileHeight { get; set; }

    /// <summary>Gets or sets the rows in each strip, or <see langword="null"/> for a tiled page.</summary>
    public int? RowsPerStrip { get; set; }

    /// <summary>Gets or sets what each extra sample is, in order.</summary>
    public IList<TiffExtraSample> ExtraSamples { get; set; } = [];

    /// <summary>Gets or sets the ink names of a separated page.</summary>
    public IList<string> InkNames { get; set; } = [];

    /// <summary>
    /// Gets or sets whether the file is a Cloud Optimized GeoTIFF as GDAL lays one out: its header is followed by GDAL's
    /// structural metadata saying LAYOUT=IFDS_BEFORE_DATA, its pages are tiled, its IFDs come in ascending order, and the last
    /// one ends before the first tile of the smallest level. <see cref="TiffImage.CheckCloudOptimized(string)"/> checks every
    /// tile as well.
    /// </summary>
    public bool IsCloudOptimized { get; set; }

    /// <summary>Gets the tags Egami does not map, kept raw so the TIFF writer writes them back.</summary>
    public IList<TiffTag> OtherTags { get; } = [];

    /// <summary>
    /// Gets or sets whether the pixels are as loaded: no operation has run on the raster since, which decides whether a JPEG, WebP
    /// or CCITT source keeps its compression on save.
    /// </summary>
    internal bool Unchanged { get; set; }

    /// <summary>Gets or sets whether a WebP page's first unit was lossless, which a re-save keeps.</summary>
    internal bool WebpLossless { get; set; }

    /// <summary>Gets or sets whether a JPEG page is lossless JPEG (SOF3), which a re-save keeps whether or not the pixels changed.</summary>
    internal bool JpegLossless { get; set; }

    /// <inheritdoc/>
    protected internal override void PixelsChanged() => Unchanged = false;

    /// <summary>
    /// Gets or sets the color map of a palette page of 8 bits or fewer, or empty for other pages. The file's 16-bit values are
    /// rounded to 8 bits.
    /// </summary>
    public ReadOnlyMemory<Rgb8> Palette { get; set; }

    /// <inheritdoc/>
    public override FormatDetails Copy()
    {
        TiffDetails copy = new()
        {
            PageIndex = PageIndex,
            IsReducedResolution = IsReducedResolution,
            ByteOrder = ByteOrder,
            Layout = Layout,
            Compression = Compression,
            Predictor = Predictor,
            Photometric = Photometric,
            BitsPerSample = BitsPerSample,
            SampleFormat = SampleFormat,
            BandCount = BandCount,
            Planar = Planar,
            TileWidth = TileWidth,
            TileHeight = TileHeight,
            RowsPerStrip = RowsPerStrip,
            IsCloudOptimized = IsCloudOptimized,
            ExtraSamples = [.. ExtraSamples],
            InkNames = [.. InkNames],
            Unchanged = Unchanged,
            Palette = Palette.ToArray(),
            WebpLossless = WebpLossless,
            JpegLossless = JpegLossless,
        };
        foreach (TiffTag tag in OtherTags)
        {
            copy.OtherTags.Add(tag);
        }

        return copy;
    }
}
