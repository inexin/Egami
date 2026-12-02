namespace Egami.Formats.Extended.Raw;

/// <summary>How a DNG stores its raw data.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="raw-dng"/>
/// </example>
public enum DngCompression
{
    /// <summary>
    /// Lossless JPEG (compression 7) in tiles, a colour filter array row coded as pairs as Adobe DNG Converter writes it. Integer
    /// data only: floating-point data is written with Deflate instead. The default.
    /// </summary>
    LosslessJpeg,

    /// <summary>Uncompressed: the largest files, the fastest to read.</summary>
    None,

    /// <summary>Deflate (compression 8) with TIFF's horizontal predictor for integers and its floating-point predictor for floats.</summary>
    Deflate,

    /// <summary>
    /// JPEG XL (compression 52546), from DNG 1.7: small files that readers older than DNG 1.7 cannot open. Lossless unless
    /// <see cref="DngWriterOptions.JxlDistance"/> asks for lossy. A colour filter array is stored as Adobe DNG Converter stores
    /// it: its rows and columns in fields (one per pattern row and column, DNG 1.7.1's interleave), so each tile holds samples
    /// of one colour per field and codes as smooth gray images.
    /// </summary>
    JpegXl,
}

/// <summary>Which rendered images a DNG carries besides its raw data.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="raw-dng"/>
/// </example>
public enum DngPreview
{
    /// <summary>None: the raw data is the file's first image. The smallest files.</summary>
    None,

    /// <summary>An 8-bit RGB thumbnail of 256 pixels on the long side, as the file's first image.</summary>
    Thumbnail,

    /// <summary>The thumbnail and a JPEG preview of 1024 pixels on the long side, as Adobe DNG Converter writes by default.</summary>
    Medium,

    /// <summary>The thumbnail and a full-size JPEG preview.</summary>
    Full,
}

/// <summary>Options for writing DNG files: how the raw data is stored and which previews come with it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="raw-dng"/>
/// </example>
public sealed class DngWriterOptions : WriterOptions
{
    private readonly int? _tileSize;
    private readonly float _jxlDistance;
    private readonly int _jxlEffort = 7;

    /// <summary>Gets the default options.</summary>
    public static new DngWriterOptions Default { get; } = new();

    /// <summary>
    /// Gets how the raw data is stored. Defaults to <see cref="DngCompression.LosslessJpeg"/>, as Adobe writes; floating-point
    /// data, which lossless JPEG cannot hold, is then written with <see cref="DngCompression.Deflate"/>.
    /// </summary>
    public DngCompression Compression { get; init; } = DngCompression.LosslessJpeg;

    /// <summary>
    /// Gets the width and height of the raw data's tiles, a multiple of 16 from 16 to 4096, or <see langword="null"/> (the
    /// default) for tiles near 256 pixels (JPEG XL: near 700 for a colour filter array, 400 for LinearRaw) sized along each axis
    /// to leave the least padding past the edges, as Adobe DNG Converter sizes them. Lossy JPEG XL pads a colour filter array to
    /// whole tiles, each in one field.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a multiple of 16 from 16 to 4096.</exception>
    public int? TileSize
    {
        get => _tileSize;
        init
        {
            if (value is int size && (size is < 16 or > 4096 || size % 16 != 0))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A DNG tile size is a multiple of 16 from 16 to 4096.");
            }

            _tileSize = value;
        }
    }

    /// <summary>
    /// Gets the JPEG XL distance <see cref="DngCompression.JpegXl"/> codes the raw data at: 0 (the default) for lossless, or 0.1
    /// to 25 for lossy, on the scale of <see cref="Egami.Formats.Jxl.JxlWriterOptions.Distance"/>. Lossy data is written as
    /// Adobe DNG Converter writes it: the samples of the active area are scaled to the full 16-bit range through a curve that
    /// spends more codes on the shadows, which an OpcodeList2 MapPolynomial undoes, and a colour filter array is padded to
    /// whole tiles of one colour each. Adobe uses 0.2 for colour filter arrays and 0.5 for LinearRaw. A colour filter array
    /// other than a 2 × 2 one (X-Trans's 6 × 6) stays lossless, as Adobe keeps it. Other compressions ignore it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is neither 0 nor from 0.1 to 25.</exception>
    public float JxlDistance
    {
        get => _jxlDistance;
        init
        {
            if (!(value == 0 || (value >= 0.1f && value <= 25f)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The JPEG XL distance is 0 (lossless) or from 0.1 to 25.");
            }

            _jxlDistance = value;
        }
    }

    /// <summary>
    /// Gets how hard <see cref="DngCompression.JpegXl"/>'s encoder works, from 1 (fastest) to 9 (smallest files), the range of
    /// DNG's JXLEffort tag, on the scale of <see cref="Egami.Formats.Jxl.JxlWriterOptions.Effort"/>. Defaults to 7, as Adobe DNG
    /// Converter writes. Other compressions ignore it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 9.</exception>
    public int JxlEffort
    {
        get => _jxlEffort;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            _jxlEffort = value;
        }
    }

    /// <summary>Gets which rendered images come with the raw data. Defaults to <see cref="DngPreview.Medium"/>.</summary>
    public DngPreview Preview { get; init; } = DngPreview.Medium;

    /// <summary>Gets whether tiles are compressed on several threads, up to the context's <see cref="EgamiContext.MaxParallelism"/>. On by default; the file is the same either way.</summary>
    public bool ParallelCompression { get; init; } = true;
}
