using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Compression;
using Egami.Formats.Jpeg;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Raw;

/// <summary>What a DNG is written from: the raw data with the frame that describes it, and whatever came with it.</summary>
internal sealed class DngContent : IDisposable
{
    public required RawFrame Frame { get; init; }

    /// <summary>Gets the raw data, the whole sensor: 1 sample a pixel for a colour filter array, 3 for LinearRaw.</summary>
    public required RawPixels Pixels { get; init; }

    /// <summary>Gets a DNG source's IFD0, whose tags the output keeps, or <see langword="null"/>.</summary>
    public RawIfd? SourceIfd0 { get; init; }

    /// <summary>Gets a DNG source's raw IFD, whose tags the output keeps, or <see langword="null"/>.</summary>
    public RawIfd? SourceRaw { get; init; }

    public ExifData? Exif { get; init; }

    public byte[]? Xmp { get; init; }

    /// <summary>Gets the byte order the maker note was written in, for DNGPrivateData.</summary>
    public bool MakerNoteBigEndian { get; init; }

    /// <summary>Gets where the maker note was in its file, for DNGPrivateData.</summary>
    public long MakerNoteOffset { get; init; }

    /// <summary>Gets the image the previews show, when it is not a develop of the raw data (a raster saved as LinearRaw).</summary>
    public Raster? Rendered { get; init; }

    /// <summary>Gets the tile size the raw data must be cut into (lossy JPEG XL's tiles of one field each), or <see langword="null"/>.</summary>
    public (int Width, int Height)? Tiles { get; init; }

    /// <summary>Gets the JPEG XL distance the raw data is coded at: 0 for lossless.</summary>
    public float JxlDistance { get; init; }

    public void Dispose() => Pixels.Dispose();
}

/// <summary>
/// Writes DNG files, from the Adobe DNG Specification 1.7.1, laid out as Adobe DNG Converter does: IFD0 holds a 256-pixel
/// thumbnail and the camera tags; SubIFDs hold the raw data in tiles (CFA or LinearRaw) and a JPEG preview. A DNG source keeps
/// every tag it had; the rest come from the frame, which the parser filled from the file and the camera table.
/// </summary>
internal static class DngWriter
{
    private const int PhotometricCfa = 32803;
    private const int PhotometricLinearRaw = 34892;
    private const int CompressionJpeg = 7;
    private const int CompressionDeflate = 8;
    private const int CompressionJpegXl = 52546;
    private const int OpcodeList1 = 51008;
    private const int OpcodeList2 = 51009;
    private const int OpcodeList3 = 51022;
    private const int NoiseProfile = 51041;
    private const int PreviewColorSpace = 50970;
    private const int JxlDistanceTag = 52553;
    private const int JxlEffortTag = 52554;

    /// <summary>ExtraCameraProfiles: offsets to profile blocks elsewhere in the file.</summary>
    internal const int ExtraCameraProfiles = 50933;

    /// <summary>The first of DNG's own tags (DNGVersion).</summary>
    private const int FirstDngTag = 50706;

    /// <summary>
    /// The DNG tags that say who or what made a file, rather than how to develop it: CameraSerialNumber, LensInfo,
    /// DNGPrivateData, RawDataUniqueID, OriginalRawFileName and OriginalRawFileData, PreviewDateTime, TimeCodes, FrameRate,
    /// ReelName, CameraLabel and ImageSequenceInfo.
    /// </summary>
    private static readonly HashSet<int> Identifying = [50735, 50736, 50740, 50781, 50827, 50828, 50971, 51043, 51044, 51081, 51105, 52548];

    /// <summary>The JPEG quality of the previews: about the size Adobe DNG Converter's are at the same pixel size.</summary>
    private const int PreviewQuality = 80;

    /// <summary>The tags that describe an IFD's own image layout or point at other data, which a copied IFD never keeps.</summary>
    private static readonly HashSet<int> Structural =
    [
        RawTags.NewSubFileType, RawTags.ImageWidth, RawTags.ImageLength, RawTags.BitsPerSample, RawTags.Compression, RawTags.Photometric,
        RawTags.StripOffsets, RawTags.SamplesPerPixel, RawTags.RowsPerStrip, RawTags.StripByteCounts, RawTags.PlanarConfiguration,
        RawTags.Predictor, RawTags.TileWidth, RawTags.TileLength, RawTags.TileOffsets, RawTags.TileByteCounts, RawTags.SubIfds,
        RawTags.SampleFormat, RawTags.JpegTables, RawTags.JpegInterchangeFormat, RawTags.JpegInterchangeFormatLength,
        RawTags.YCbCrSubSampling, RawTags.Xmp, RawTags.ExifIfd, RawTags.GpsIfd, RawTags.DngVersion, RawTags.DngBackwardVersion,
        RawTags.Software, 50966, 50967, 50968, 50969, PreviewColorSpace, 50971, 0x0201, 0x0202, 0x0212, 0x0213, 0x0214,

        // Offsets into the source file, to data that is not copied.
        ExtraCameraProfiles,

        // A Content Credentials manifest store: it names who signed the source, and no longer matches the file written.
        0xCD41,

        // RawImageDigest and NewRawImageDigest: the raw data is coded anew, so a source's digests no longer match it.
        50972, 51111,

        // How a source stored its raw data, which is stored anew: its row and column fields and its JPEG XL settings
        // (JXLDistance, JXLEffort and JXLDecodeSpeed).
        RawTags.RowInterleaveFactor, RawTags.ColumnInterleaveFactor, 52553, 52554, 52555,
    ];

    /// <summary>The tags of a source's raw IFD that lossy JPEG XL data, scaled and padded anew, replaces.</summary>
    private static readonly int[] LossyRewrites =
    [
        RawTags.CfaPattern, RawTags.LinearizationTable, RawTags.BlackLevelRepeatDim, RawTags.BlackLevel, RawTags.BlackLevelDeltaH,
        RawTags.BlackLevelDeltaV, RawTags.WhiteLevel, RawTags.ActiveArea, RawTags.MaskedAreas, OpcodeList1, OpcodeList2,
    ];

    /// <summary>The tags only a raw IFD may hold, which a source whose raw data is in IFD0 must not carry into a thumbnail IFD0.</summary>
    private static readonly HashSet<int> RawOnly =
    [
        RawTags.CfaRepeatPatternDim, RawTags.CfaPattern, RawTags.CfaPlaneColor, RawTags.CfaLayout, RawTags.LinearizationTable,
        RawTags.BlackLevelRepeatDim, RawTags.BlackLevel, RawTags.BlackLevelDeltaH, RawTags.BlackLevelDeltaV, RawTags.WhiteLevel,
        RawTags.DefaultScale, RawTags.DefaultCropOrigin, RawTags.DefaultCropSize, 50733, 50738, 50780, RawTags.ActiveArea,
        RawTags.MaskedAreas, OpcodeList1, OpcodeList2, OpcodeList3, 51125,
    ];

    public static void Write(Stream output, DngContent content, DngWriterOptions options, EgamiContext context, RawWarnings warnings)
    {
        RawFrame frame = content.Frame;
        RawPixels pixels = content.Pixels;
        // Lossless JPEG holds integers only; floating-point data goes in Deflate, as Adobe writes it.
        DngCompression compression = options.Compression == DngCompression.LosslessJpeg && pixels.IsFloat ? DngCompression.Deflate : options.Compression;

        // Lossy JPEG XL codes a copy of the raw data, scaled through a curve that OpcodeList2 undoes.
        DngContent stored = compression == DngCompression.JpegXl && options.JxlDistance > 0 ? Lossy(content, options, context, warnings) ?? content : content;
        DngIfd raw;
        try
        {
            raw = RawIfd(stored, compression, options, context);
        }
        finally
        {
            if (!ReferenceEquals(stored, content))
            {
                stored.Dispose();
            }
        }

        bool interleaved = raw.Has(RawTags.RowInterleaveFactor) || raw.Has(RawTags.ColumnInterleaveFactor);

        // The previews come after the tiles: a develop may change the raw data in place.
        DngIfd ifd0;
        if (options.Preview == DngPreview.None)
        {
            ifd0 = raw;
        }
        else
        {
            ifd0 = new DngIfd();
            ifd0.Long(RawTags.NewSubFileType, 1);
            using Raster<Rgb8>? rendered = Render(content, half: options.Preview != DngPreview.Full, context, warnings);
            if (rendered is not null)
            {
                using Raster<Rgb8> thumbnail = rendered.Derive(ops => ops.Fit(256, 256, enlarge: false));
                Thumbnail(ifd0, thumbnail);
            }

            ifd0.SubIfds.Add(raw);
            if (rendered is not null && options.Preview is DngPreview.Medium or DngPreview.Full)
            {
                using Raster<Rgb8> preview = options.Preview == DngPreview.Full ? rendered.Copy() : rendered.Derive(ops => ops.Fit(1024, 1024, enlarge: false));
                ifd0.SubIfds.Add(Preview(preview));
            }
        }

        Camera(ifd0, content, compression, interleaved, options.StripMetadata);
        if (!options.StripMetadata)
        {
            Metadata(ifd0, content);
        }
        DngTiff.Write(output, ifd0);
    }

    /// <summary>Builds the raw IFD: the source's own tags when it is a DNG, then the frame's, then the tiles.</summary>
    private static DngIfd RawIfd(DngContent content, DngCompression compression, DngWriterOptions options, EgamiContext context)
    {
        RawFrame frame = content.Frame;
        RawPixels pixels = content.Pixels;
        DngIfd ifd = new();
        if (content.SourceRaw is RawIfd sourceRaw)
        {
            Copy(ifd, sourceRaw, strip: options.StripMetadata);

            // A raw IFD that was the source's IFD0 brings its Orientation, which belongs to IFD0 only.
            ifd.Remove(RawTags.Orientation);

            if (content.JxlDistance > 0)
            {
                // Lossy data has levels, an active area, a pattern origin and opcode lists of its own.
                foreach (int tag in LossyRewrites)
                {
                    ifd.Remove(tag);
                }
            }
        }

        int samples = pixels.Samples;
        bool jxl = compression == DngCompression.JpegXl;

        // JPEG XL stores a colour filter array in fields, one per pattern row and column, as Adobe DNG Converter does: each
        // field holds one colour per pattern position, which codes as a smooth gray image.
        (int rowFields, int columnFields) = jxl && frame.Cfa is RawCfa fielded && samples == 1 ? (fielded.Rows, fielded.Columns) : (1, 1);
        int tileWidth, tileHeight;
        if (content.Tiles is (int tw, int th))
        {
            (tileWidth, tileHeight) = (tw, th);
        }
        else if (options.TileSize is int size)
        {
            (tileWidth, tileHeight) = (size, size);
        }
        else if (jxl)
        {
            // Adobe's JPEG XL tiles are near 700 pixels for a colour filter array and 400 for LinearRaw.
            (int least, int most) = frame.Cfa is not null && samples == 1 ? (640, 768) : (384, 448);
            tileWidth = Math.Min(TileFor(pixels.Width, least, most), (pixels.Width + 15) / 16 * 16);
            tileHeight = Math.Min(TileFor(pixels.Height, least, most), (pixels.Height + 15) / 16 * 16);
        }
        else
        {
            (tileWidth, tileHeight) = (TileFor(pixels.Width), TileFor(pixels.Height));
        }

        int bits = pixels.IsFloat ? 32 : 16;
        int precision = 16;
        if (compression == DngCompression.LosslessJpeg)
        {
            // WhiteLevel may not pass the largest value BitsPerSample holds (DNG 1.7.1, WhiteLevel): Adobe gives some CR3 bodies
            // a white of 16384 over 14-bit data.
            int white = (int)Math.Clamp(frame.White.Length > 0 ? Math.Round(frame.White.Max()) : 0, 0, 65535);
            precision = Math.Clamp(Math.Max(Math.Max(frame.Sensor.Bits, BitsFor(Max(pixels))), BitsFor(white)), 2, 16);
            bits = precision;
        }

        ifd.Long(RawTags.NewSubFileType, 0);
        ifd.Long(RawTags.ImageWidth, pixels.Width);
        ifd.Long(RawTags.ImageLength, pixels.Height);
        ifd.Short(RawTags.BitsPerSample, [.. Enumerable.Repeat(bits, samples)]);
        ifd.Short(RawTags.Compression, compression switch
        {
            DngCompression.LosslessJpeg => CompressionJpeg,
            DngCompression.Deflate => CompressionDeflate,
            DngCompression.JpegXl => CompressionJpegXl,
            _ => 1,
        });
        ifd.Short(RawTags.Photometric, frame.Cfa is null ? PhotometricLinearRaw : PhotometricCfa);
        ifd.Short(RawTags.SamplesPerPixel, samples);
        ifd.Short(RawTags.PlanarConfiguration, 1);
        ifd.Long(RawTags.TileWidth, tileWidth);
        ifd.Long(RawTags.TileLength, tileHeight);
        if (compression == DngCompression.Deflate)
        {
            ifd.Short(RawTags.Predictor, pixels.IsFloat ? 3 : 2);
        }

        if (pixels.IsFloat)
        {
            ifd.Short(RawTags.SampleFormat, [.. Enumerable.Repeat(3, samples)]);
        }

        if (frame.Cfa is RawCfa imageCfa)
        {
            // DNG's CFAPattern starts at the active area's top-left corner; Egami's starts at the image's.
            RawCfa cfa = imageCfa.Shift(frame.Active.X, frame.Active.Y);
            ifd.Short(RawTags.CfaRepeatPatternDim, cfa.Rows, cfa.Columns);
            ifd.Bytes(RawTags.CfaPattern, cfa.Colors);
            ifd.Bytes(RawTags.CfaPlaneColor, [.. Enumerable.Range(0, frame.Planes).Select(i => (byte)i)]);
            ifd.Short(RawTags.CfaLayout, 1);
        }

        if (frame.Linearization is ushort[] table)
        {
            ifd.Short(RawTags.LinearizationTable, [.. table.Select(v => (int)v)]);
        }

        ifd.Short(RawTags.BlackLevelRepeatDim, frame.BlackRows, frame.BlackColumns);
        ifd.Rational(RawTags.BlackLevel, frame.Black);
        if (frame.BlackDeltaH is double[] dh)
        {
            ifd.SRational(RawTags.BlackLevelDeltaH, dh);
        }

        if (frame.BlackDeltaV is double[] dv)
        {
            ifd.SRational(RawTags.BlackLevelDeltaV, dv);
        }

        if (!pixels.IsFloat || frame.White.All(w => w >= 1 && w <= uint.MaxValue && w == Math.Round(w)) && frame.White.Any(w => w != 1))
        {
            ifd.Integer(RawTags.WhiteLevel, [.. frame.White.Select(w => (long)Math.Round(w))]);
        }
        else if (frame.White.Any(w => w != 1))
        {
            // Floating-point data whose white is no whole number of 1 or more.
            ifd.Rational(RawTags.WhiteLevel, frame.White);
        }
        else
        {
            // Floating-point data's default white.
            ifd.Remove(RawTags.WhiteLevel);
        }

        Rect active = frame.Active;
        (double cx, double cy, double cw, double ch) = frame.Crop;
        ifd.Rational(RawTags.DefaultScale, 1, 1);
        ifd.Rational(RawTags.DefaultCropOrigin, cx, cy);
        ifd.Rational(RawTags.DefaultCropSize, cw, ch);
        ifd.Long(RawTags.ActiveArea, active.Y, active.X, active.Bottom, active.Right);
        foreach ((int tag, byte[]? list) in (ReadOnlySpan<(int, byte[]?)>)[(OpcodeList1, frame.Opcodes1), (OpcodeList2, frame.Opcodes2), (OpcodeList3, frame.Opcodes3)])
        {
            if (list is not null)
            {
                ifd.Undefined(tag, list);
            }
        }

        if (frame.NoiseProfile is double[] noise)
        {
            ifd.Double(NoiseProfile, noise);
        }

        if (rowFields > 1)
        {
            ifd.Short(RawTags.RowInterleaveFactor, rowFields);
        }

        if (columnFields > 1)
        {
            ifd.Short(RawTags.ColumnInterleaveFactor, columnFields);
        }

        if (jxl)
        {
            byte[] distance = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(distance, content.JxlDistance);
            ifd.Raw(JxlDistanceTag, 11, 1, distance);
            ifd.Long(JxlEffortTag, options.JxlEffort);
        }

        ifd.OffsetsTag = RawTags.TileOffsets;
        ifd.CountsTag = RawTags.TileByteCounts;
        TileCoding coding = new(compression, tileWidth, tileHeight, precision, content.JxlDistance, options.JxlEffort)
        {
            Context = context with { MaxParallelism = 1 },
            Rows = rowFields > 1 ? RawDecoder.Fields(pixels.Height, rowFields) : null,
            Columns = columnFields > 1 ? RawDecoder.Fields(pixels.Width, columnFields) : null,
        };
        ifd.Units.AddRange(Tiles(content, coding, options.ParallelCompression ? context.MaxParallelism : 1));
        return ifd;
    }

    /// <summary>
    /// Returns the tile size along an axis when none is asked for: the multiple of 16 from <paramref name="least"/> to
    /// <paramref name="most"/> (128 to 256 unless asked otherwise) that leaves the least
    /// padding past the edge (the larger of equals), as Adobe DNG Converter sizes its tiles. Padding costs bits even when it
    /// repeats one value.
    /// </summary>
    internal static int TileFor(int size, int least = 128, int most = 256)
    {
        int best = most, waste = int.MaxValue;
        for (int t = most; t >= least; t -= 16)
        {
            int pad = ((size + t - 1) / t * t) - size;
            if (pad < waste)
            {
                (best, waste) = (t, pad);
            }
        }

        return best;
    }

    /// <summary>How the tiles are coded: their compression and size, and the fields the raw data is stored in.</summary>
    private sealed record TileCoding(DngCompression Compression, int Width, int Height, int Precision, float Distance, int Effort)
    {
        /// <summary>Gets the context a tile's encoder runs in: one thread, as tiles are coded side by side.</summary>
        public required EgamiContext Context { get; init; }

        /// <summary>Gets, for each stored row, the image row it holds, or <see langword="null"/> when rows are stored in order.</summary>
        public int[]? Rows { get; init; }

        /// <summary>Gets, for each stored column, the image column it holds, or <see langword="null"/> when columns are in order.</summary>
        public int[]? Columns { get; init; }
    }

    /// <summary>
    /// Codes the raw data in tiles, row by row of tiles. Columns past the right edge repeat the last whole pattern period and rows
    /// past the bottom one period of the row above, so the padding codes to almost nothing.
    /// </summary>
    private static byte[][] Tiles(DngContent content, TileCoding coding, int parallelism)
    {
        RawPixels pixels = content.Pixels;
        int tileWidth = coding.Width, tileHeight = coding.Height;
        int across = (pixels.Width + tileWidth - 1) / tileWidth;
        int down = (pixels.Height + tileHeight - 1) / tileHeight;

        // In fields, each stored column holds one colour, so the padding repeats the last column.
        int periodX = coding.Columns is null ? content.Frame.Cfa?.Columns ?? 1 : 1;
        // Bayer rows code as pairs, as Adobe writes them; other patterns (X-Trans's 6 × 6) as one component, as Adobe does, which
        // is what other readers expect.
        bool pairs = content.Frame.Cfa is { Rows: 2, Columns: 2 } && pixels.Samples == 1;
        byte[][] tiles = new byte[across * down][];
        Parallel.For(0, tiles.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism) }, i =>
        {
            int x0 = i % across * tileWidth, y0 = i / across * tileHeight;
            tiles[i] = pixels.IsFloat ? FloatTile(pixels, x0, y0, periodX, coding) : IntTile(pixels, x0, y0, periodX, coding, pairs);
        });
        return tiles;
    }

    /// <summary>Returns the column (or row) to read for <paramref name="x"/>, which past the edge repeats the last whole period.</summary>
    private static int Edge(int x, int size, int period)
    {
        if (x < size)
        {
            return x;
        }

        int last = size - period;
        return last < 0 ? size - 1 : last + ((x - size) % period);
    }

    /// <summary>
    /// Fills a tile row below the image with the first pattern period of the row above, repeated: its samples cost almost
    /// nothing to code, where repeating whole image rows would cost as much as the image (a reader never looks at them).
    /// </summary>
    private static void Pad<T>(T[] samples, int y, int stride, int period)
    {
        Span<T> to = samples.AsSpan(y * stride, stride);
        ReadOnlySpan<T> above = samples.AsSpan((y - 1) * stride, Math.Min(period, stride));
        for (int x = 0; x < stride; x += above.Length)
        {
            above[..Math.Min(above.Length, stride - x)].CopyTo(to[x..]);
        }
    }

    private static byte[] IntTile(RawPixels pixels, int x0, int y0, int periodX, TileCoding coding, bool pairs)
    {
        (int tileWidth, int tileHeight, int precision) = (coding.Width, coding.Height, coding.Precision);
        int s = pixels.Samples;
        int stride = tileWidth * s;
        ushort[] samples = new ushort[tileHeight * stride];
        int rows = Math.Clamp(pixels.Height - y0, 0, tileHeight);
        for (int y = 0; y < tileHeight; y++)
        {
            Span<ushort> to = samples.AsSpan(y * stride, stride);
            if (y >= rows)
            {
                Pad<ushort>(samples, y, stride, periodX * s);
                continue;
            }

            ReadOnlySpan<ushort> row = pixels.U16Row(coding.Rows is int[] rowPlace ? rowPlace[y0 + y] : y0 + y);
            if (coding.Columns is int[] place)
            {
                // Fields hold one sample a pixel.
                for (int x = 0; x < tileWidth; x++)
                {
                    to[x] = row[place[Edge(x0 + x, pixels.Width, 1)]];
                }

                continue;
            }

            int whole = Math.Clamp(pixels.Width - x0, 0, tileWidth);
            row.Slice(x0 * s, whole * s).CopyTo(to);
            for (int x = whole; x < tileWidth; x++)
            {
                row.Slice(Edge(x0 + x, pixels.Width, periodX) * s, s).CopyTo(to[(x * s)..]);
            }
        }

        switch (coding.Compression)
        {
            case DngCompression.LosslessJpeg:
                {
                    using MemoryStream stream = new();
                    if (pairs)
                    {
                        JpegLosslessWriter.WriteCfa(stream, samples, tileWidth, precision);
                    }
                    else
                    {
                        JpegLosslessWriter.Write(stream, samples, s, tileWidth, precision, 1);
                    }

                    return stream.ToArray();
                }

            case DngCompression.JpegXl:
                return s == 1 ? Jxl<Gray16>(MemoryMarshal.AsBytes(samples.AsSpan()), coding) : Jxl<Rgb16>(MemoryMarshal.AsBytes(samples.AsSpan()), coding);
            case DngCompression.Deflate:
                for (int y = 0; y < tileHeight; y++)
                {
                    // TIFF's horizontal predictor: each sample less the one a pixel before.
                    Span<ushort> row = samples.AsSpan(y * stride, stride);
                    for (int i = row.Length - 1; i >= s; i--)
                    {
                        row[i] -= row[i - s];
                    }
                }

                return Deflate(LittleEndian(samples));
            default:
                return LittleEndian(samples);
        }
    }

    private static byte[] FloatTile(RawPixels pixels, int x0, int y0, int periodX, TileCoding coding)
    {
        (int tileWidth, int tileHeight, DngCompression compression) = (coding.Width, coding.Height, coding.Compression);
        int s = pixels.Samples;
        int stride = tileWidth * s;
        float[] samples = new float[tileHeight * stride];
        int rows = Math.Clamp(pixels.Height - y0, 0, tileHeight);
        for (int y = 0; y < tileHeight; y++)
        {
            Span<float> to = samples.AsSpan(y * stride, stride);
            if (y >= rows)
            {
                Pad<float>(samples, y, stride, periodX * s);
                continue;
            }

            ReadOnlySpan<float> row = pixels.F32Row(coding.Rows is int[] rowPlace ? rowPlace[y0 + y] : y0 + y);
            for (int x = 0; x < tileWidth; x++)
            {
                int column = Edge(x0 + x, pixels.Width, periodX);
                row.Slice((coding.Columns is int[] place ? place[column] : column) * s, s).CopyTo(to[(x * s)..]);
            }
        }

        if (compression == DngCompression.JpegXl)
        {
            return s == 1 ? Jxl<GrayF32>(MemoryMarshal.AsBytes(samples.AsSpan()), coding) : Jxl<RgbF32>(MemoryMarshal.AsBytes(samples.AsSpan()), coding);
        }

        byte[] bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), samples[i]);
        }

        if (compression != DngCompression.Deflate)
        {
            return bytes;
        }

        // TIFF's floating-point predictor (Adobe's TIFF Technical Note 3): each row's bytes by significance, the most
        // significant of every sample first, then each byte less the one a pixel before.
        byte[] copy = new byte[stride * 4];
        for (int y = 0; y < tileHeight; y++)
        {
            Span<byte> row = bytes.AsSpan(y * stride * 4, stride * 4);
            row.CopyTo(copy);
            for (int c = 0; c < stride; c++)
            {
                for (int k = 0; k < 4; k++)
                {
                    row[((3 - k) * stride) + c] = copy[(c * 4) + k];
                }
            }

            for (int i = row.Length - 1; i >= s; i--)
            {
                row[i] -= row[i - s];
            }
        }

        return Deflate(bytes);
    }

    /// <summary>
    /// Codes a tile as a bare JPEG XL codestream, which DNG recommends for tiles. Lossless tiles are linear samples; lossy ones
    /// went through <see cref="Lossy"/>'s curve and are tagged sRGB, as Adobe tags them, so the encoder spends its bits as it
    /// does on a photograph.
    /// </summary>
    private static byte[] Jxl<TPixel>(ReadOnlySpan<byte> pixels, TileCoding coding)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using Raster<TPixel> raster = Raster.Create<TPixel>(coding.Width, coding.Height, coding.Context);
        raster.CopyPixelsFrom(pixels);
        bool lossy = coding.Distance > 0;
        raster.Metadata.ColorSpace = lossy ? ColorSpaceHint.Srgb : ColorSpaceHint.Linear;
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, new JxlWriterOptions
        {
            Lossless = !lossy,
            Distance = lossy ? coding.Distance : null,
            Effort = coding.Effort,
            StripMetadata = true,
        });
        return stream.ToArray();
    }

    /// <summary>
    /// Prepares lossy JPEG XL raw data as Adobe DNG Converter does: the active area, normalized to its black and white levels
    /// (and opcode list 1), goes through the curve <c>g(x) = x / 16 + 15x³ / 16</c> stretched over the range the samples use, so
    /// shadows get more codes, into 16-bit samples with a white level of 65535. A MapPolynomial at the head of OpcodeList2
    /// undoes the curve. A colour filter array is padded around the active area to whole tiles, each inside one field, so every
    /// tile holds one colour, and the padding repeats the nearest sample of the same colour. Returns <see langword="null"/>
    /// for a colour filter array other than 2 × 2, which stays lossless as Adobe keeps it.
    /// </summary>
    private static DngContent? Lossy(DngContent content, DngWriterOptions options, EgamiContext context, RawWarnings warnings)
    {
        RawFrame frame = content.Frame;
        RawPixels pixels = content.Pixels;
        RawCfa? cfa = frame.Cfa;
        if (cfa is not null && (cfa.Rows != 2 || cfa.Columns != 2 || pixels.Samples != 1))
        {
            return null;
        }

        Rect active = frame.Active;
        int s = pixels.Samples, aw = active.Width, ah = active.Height;
        int count = checked(aw * ah * s);
        using EgamiInput input = new(Stream.Null, context, CancellationToken.None);
        input.CheckMemory((long)count * 4);
        using IMemoryOwner<byte> owner = input.RentScratch(checked(count * 4));
        new RawDeveloper(frame, new RawReaderOptions(), false, ColorProfile.Srgb, warnings).Normalize(pixels, owner, count, input);
        ReadOnlySpan<float> linear = MemoryMarshal.Cast<byte, float>(owner.Memory.Span)[..count];

        // One curve over a colour filter array, one per plane of LinearRaw, as Adobe writes them.
        int planes = cfa is null ? s : 1;
        Curve[] curves = new Curve[planes];
        for (int p = 0; p < planes; p++)
        {
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            for (int i = p; i < linear.Length; i += planes)
            {
                float v = linear[i];
                if (float.IsFinite(v))
                {
                    lo = Math.Min(lo, v);
                    hi = Math.Max(hi, v);
                }
            }

            curves[p] = Curve.For(lo, hi);
        }

        (int width, int left, int tileWidth) = cfa is null ? (aw, 0, 0) : Pad(aw, options.TileSize);
        (int height, int top, int tileHeight) = cfa is null ? (ah, 0, 0) : Pad(ah, options.TileSize);
        RawPixels stored = new(input, width, height, s, false);
        try
        {
            Memory<byte> memory = owner.Memory;
            Parallel.For(0, height, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, context.MaxParallelism) }, y =>
            {
                // Outside the active area, the nearest sample of the same colour (the same row and column parity).
                int sy = Inside(y - top, ah);
                ReadOnlySpan<float> all = MemoryMarshal.Cast<byte, float>(memory.Span);
                Span<ushort> row = stored.U16Row(y);
                for (int x = 0; x < width; x++)
                {
                    int sx = Inside(x - left, aw);
                    for (int c = 0; c < s; c++)
                    {
                        row[(x * s) + c] = curves[cfa is null ? c : 0].Code(all[(((sy * aw) + sx) * s) + c]);
                    }
                }
            });
        }
        catch
        {
            stored.Dispose();
            throw;
        }

        RawFrame lossy = frame.Clone();
        lossy.Active = new Rect(left, top, aw, ah);

        // DNG's pattern starts at the active area; Egami's at the image's corner, which the padding moved.
        RawCfa? pattern = cfa?.Shift(active.X, active.Y);
        lossy.Cfa = pattern?.Shift(pattern.Columns - (left % pattern.Columns), pattern.Rows - (top % pattern.Rows));
        lossy.Linearization = null;
        lossy.BlackRows = 1;
        lossy.BlackColumns = 1;
        lossy.Black = [.. curves.Select(c => c.Black)];
        if (lossy.Black.Length < s)
        {
            lossy.Black = [.. Enumerable.Repeat(lossy.Black[0], s)];
        }

        lossy.BlackDeltaH = null;
        lossy.BlackDeltaV = null;
        lossy.White = [.. Enumerable.Repeat(65535.0, s)];
        lossy.Opcodes1 = null;
        lossy.Opcodes2 = MapPolynomials(curves, aw, ah, frame.Opcodes2);
        return new DngContent
        {
            Frame = lossy,
            Pixels = stored,
            SourceRaw = content.SourceRaw,
            Tiles = cfa is null ? null : (tileWidth, tileHeight),
            JxlDistance = options.JxlDistance,
        };
    }

    /// <summary>Returns a position inside 0 to <paramref name="length"/> − 1 with the same parity as <paramref name="v"/>.</summary>
    private static int Inside(int v, int length)
    {
        if (v >= 0 && v < length)
        {
            return v;
        }

        if (length < 2)
        {
            return 0;
        }

        return v < 0 ? v & 1 : length - 2 + ((v - length) & 1);
    }

    /// <summary>
    /// Returns the padded size of an axis of a 2 × 2 colour filter array, where the active area starts and the tile size: two
    /// fields of whole tiles, the multiple of 16 from 512 to 896 that leaves the least padding (the larger of equals), as
    /// Adobe sizes them, or the asked tile size. A field of 897 to 992 pixels fits no such tile (one is too large, two too
    /// small), so it takes two tiles under 512.
    /// </summary>
    internal static (int Size, int Offset, int Tile) Pad(int length, int? asked)
    {
        int half = (length + 1) / 2;
        int bestTile = 16, bestSize = int.MaxValue;
        if (asked is int t0)
        {
            (bestTile, bestSize) = (t0, 2 * ((half + t0 - 1) / t0) * t0);
        }
        else
        {
            for (int n = 1; n <= half; n++)
            {
                int tile = (((half + n - 1) / n) + 15) / 16 * 16;
                if (tile < 512 && n > 1 && bestSize != int.MaxValue)
                {
                    break;
                }

                if (tile <= 896 && 2 * n * tile < bestSize)
                {
                    (bestTile, bestSize) = (tile, 2 * n * tile);
                }
            }
        }

        return (bestSize, (bestSize - length) / 2, bestTile);
    }

    /// <summary>OpcodeList2 with one MapPolynomial per curve ahead of the source's own opcodes, which work on linear values.</summary>
    private static byte[] MapPolynomials(Curve[] curves, int width, int height, byte[]? existing)
    {
        const int Size = 36 + (4 * 8);
        int more = existing is { Length: >= 4 } ? (int)BinaryPrimitives.ReadUInt32BigEndian(existing) : 0;
        byte[] list = new byte[4 + (curves.Length * (16 + Size)) + (more > 0 ? existing!.Length - 4 : 0)];
        BinaryPrimitives.WriteUInt32BigEndian(list, (uint)(curves.Length + more));
        Span<byte> at = list.AsSpan(4);
        for (int p = 0; p < curves.Length; p++)
        {
            Curve c = curves[p];
            ReadOnlySpan<uint> header = [DngOpcodes.MapPolynomial, 0x01030000, 0, Size, 0, 0, (uint)height, (uint)width, (uint)p, 1, 1, 1, 3];
            foreach (uint value in header)
            {
                BinaryPrimitives.WriteUInt32BigEndian(at, value);
                at = at[4..];
            }

            foreach (double coefficient in (ReadOnlySpan<double>)[c.Offset, c.Scale / 16, 0, c.Scale * 15 / 16])
            {
                BinaryPrimitives.WriteDoubleBigEndian(at, coefficient);
                at = at[8..];
            }
        }

        if (more > 0)
        {
            existing.AsSpan(4).CopyTo(at);
        }

        return list;
    }

    /// <summary>
    /// The curve lossy samples are coded through: a normalized value v is <c>Offset + Scale × g(x)</c>, x being the stored
    /// sample less <see cref="Black"/> over 65535 less it. Values below black (negative v) need a black above 0 to stay.
    /// </summary>
    private readonly record struct Curve(double Offset, double Scale, double Black, double Least)
    {
        public static Curve For(float lo, float hi)
        {
            if (!float.IsFinite(lo) || !float.IsFinite(hi))
            {
                (lo, hi) = (0, 1);
            }

            hi = Math.Min(hi, 1);
            if (!(hi > 0))
            {
                hi = 1;
            }

            if (!(lo < hi))
            {
                lo = 0;
            }

            if (lo >= 0)
            {
                return new Curve(lo, hi - lo, 0, 0);
            }

            double least = Inverse(lo / hi);
            return new Curve(0, hi, Math.Round(-least * 65535 / (1 - least)), least);
        }

        /// <summary>Codes a normalized value.</summary>
        public ushort Code(float value)
        {
            double x = Math.Clamp(Inverse((value - Offset) / Scale), Least, 1);
            return (ushort)Math.Clamp(Math.Round(Black + (x * (65535 - Black))), 0, 65535);
        }

        /// <summary>Solves x / 16 + 15x³ / 16 = t (Cardano's formula; one real root, as the curve only rises).</summary>
        private static double Inverse(double t)
        {
            if (!double.IsFinite(t))
            {
                return 0;
            }

            double q = -16 * t / 15, root = Math.Sqrt((q * q / 4) + (1.0 / (15 * 15 * 15 * 27)));
            return Math.Cbrt((-q / 2) + root) + Math.Cbrt((-q / 2) - root);
        }
    }

    private static byte[] LittleEndian(ushort[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
        }

        return bytes;
    }

    private static byte[] Deflate(byte[] bytes)
    {
        return DeflateEncoder.CompressToArray(bytes, DeflateCompressor.DefaultLevel);
    }

    private static int Max(RawPixels pixels)
    {
        int max = 0;
        foreach (ushort v in pixels.U16)
        {
            max = Math.Max(max, v);
        }

        return max;
    }

    private static int BitsFor(int max) => 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Max(max, 1));

    /// <summary>Renders the image the previews show: a develop of the raw data, half size unless a full preview is asked for.</summary>
    private static Raster<Rgb8>? Render(DngContent content, bool half, EgamiContext context, RawWarnings warnings)
    {
        if (content.Rendered is Raster rendered)
        {
            return rendered.ConvertColor<Rgb8>(ColorProfile.Srgb);
        }

        RawFrame frame = content.Frame;
        if (frame.Planes != 3 || (frame.Cfa is null && content.Pixels.Samples != 3))
        {
            warnings.Add("DngNoPreview", $"Egami develops raw data with three colours; this has {frame.Planes}, so the DNG has no previews.");
            return null;
        }

        using EgamiInput input = new(Stream.Null, context, CancellationToken.None);
        RawPixels pixels = content.Pixels;
        RawPixels? halved = null;
        (Rect active, (double, double, double, double) crop) = (frame.Active, frame.Crop);
        if (half && frame.Cfa is null && frame.Opcodes1 is null && frame.Opcodes2 is null && frame.Opcodes3 is null)
        {
            // LinearRaw has no half-size develop of its own: develop a copy averaged 2 × 2, with the areas halved to match.
            halved = Halve(pixels, input);
            pixels = halved;
            (double cx, double cy, double cw, double ch) = crop;
            frame.Active = new Rect(active.X / 2, active.Y / 2, Math.Max(1, active.Width / 2), Math.Max(1, active.Height / 2));
            frame.Crop = (cx / 2, cy / 2, Math.Max(1, cw / 2), Math.Max(1, ch / 2));
        }

        try
        {
            // A half-size develop feeds previews of 1024 pixels at most, where colour noise reduction shows nothing but costs most
            // of the time; a full preview gets the default develop.
            RawDeveloper developer = new(frame, half ? new RawReaderOptions { ColorNoiseReduction = 0 } : new RawReaderOptions(), half && frame.Cfa is not null, ColorProfile.Srgb, warnings);
            Raster<Rgb8> raster = Raster.Create<Rgb8>(developer.Output.Width, developer.Output.Height, context);
            try
            {
                developer.Run(pixels, input, (y, row) => PixelConvert.Convert(row, raster.Row(y)));
                return raster;
            }
            catch
            {
                raster.Dispose();
                throw;
            }
        }
        finally
        {
            (frame.Active, frame.Crop) = (active, crop);
            halved?.Dispose();
        }
    }

    /// <summary>Returns LinearRaw data at half the width and height, each sample the mean of a 2 × 2 block.</summary>
    private static RawPixels Halve(RawPixels pixels, EgamiInput input)
    {
        int width = Math.Max(1, pixels.Width / 2), height = Math.Max(1, pixels.Height / 2), s = pixels.Samples;
        RawPixels half = new(input, width, height, s, pixels.IsFloat);
        for (int y = 0; y < height; y++)
        {
            int y0 = Math.Min(2 * y, pixels.Height - 1), y1 = Math.Min((2 * y) + 1, pixels.Height - 1);
            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Min(2 * x, pixels.Width - 1) * s, x1 = Math.Min((2 * x) + 1, pixels.Width - 1) * s;
                for (int c = 0; c < s; c++)
                {
                    if (pixels.IsFloat)
                    {
                        Span<float> a = pixels.F32Row(y0), b = pixels.F32Row(y1);
                        half.F32Row(y)[(x * s) + c] = (a[x0 + c] + a[x1 + c] + b[x0 + c] + b[x1 + c]) / 4;
                    }
                    else
                    {
                        Span<ushort> a = pixels.U16Row(y0), b = pixels.U16Row(y1);
                        half.U16Row(y)[(x * s) + c] = (ushort)((a[x0 + c] + a[x1 + c] + b[x0 + c] + b[x1 + c] + 2) / 4);
                    }
                }
            }
        }

        return half;
    }

    /// <summary>Makes IFD0 the thumbnail: uncompressed 8-bit RGB in one strip.</summary>
    private static void Thumbnail(DngIfd ifd, Raster<Rgb8> thumbnail)
    {
        ifd.Long(RawTags.ImageWidth, thumbnail.Width);
        ifd.Long(RawTags.ImageLength, thumbnail.Height);
        ifd.Short(RawTags.BitsPerSample, 8, 8, 8);
        ifd.Short(RawTags.Compression, 1);
        ifd.Short(RawTags.Photometric, 2);
        ifd.Short(RawTags.SamplesPerPixel, 3);
        ifd.Long(RawTags.RowsPerStrip, thumbnail.Height);
        ifd.Short(RawTags.PlanarConfiguration, 1);
        ifd.Long(PreviewColorSpace, 2);
        byte[] strip = new byte[thumbnail.Width * thumbnail.Height * 3];
        thumbnail.CopyPixelsTo(strip);
        ifd.Units.Add(strip);
    }

    /// <summary>A preview IFD: a baseline JPEG in one strip, in sRGB.</summary>
    private static DngIfd Preview(Raster<Rgb8> preview)
    {
        using MemoryStream jpeg = new();
        preview.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = PreviewQuality, StripMetadata = true });
        DngIfd ifd = new();
        ifd.Long(RawTags.NewSubFileType, 1);
        ifd.Long(RawTags.ImageWidth, preview.Width);
        ifd.Long(RawTags.ImageLength, preview.Height);
        ifd.Short(RawTags.BitsPerSample, 8, 8, 8);
        ifd.Short(RawTags.Compression, CompressionJpeg);
        ifd.Short(RawTags.Photometric, 6);
        ifd.Short(RawTags.SamplesPerPixel, 3);
        ifd.Long(RawTags.RowsPerStrip, preview.Height);
        ifd.Short(RawTags.PlanarConfiguration, 1);
        ifd.Short(RawTags.YCbCrSubSampling, 2, 2);
        ifd.Long(PreviewColorSpace, 2);
        ifd.Units.Add(jpeg.ToArray());
        return ifd;
    }

    /// <summary>The camera tags DNG keeps in IFD0: the source DNG's own, then the frame's version, names and colour profile.</summary>
    private static void Camera(DngIfd ifd0, DngContent content, DngCompression compression, bool interleaved, bool strip)
    {
        RawFrame frame = content.Frame;
        if (content.SourceIfd0 is RawIfd source)
        {
            // The raw IFD's own tags are never taken from IFD0: where the raw data is IFD0, it has them already.
            Copy(ifd0, source, raw: false, strip);
        }

        bool jxl = compression == DngCompression.JpegXl;
        // ColumnInterleaveFactor came with DNG 1.7.1, which readers must know of to read the fields.
        byte[] version = interleaved ? [1, 7, 1, 0] : jxl ? [1, 7, 0, 0] : [1, 4, 0, 0];
        // Deflate and floating-point raw data came with DNG 1.4.
        byte[] backward = interleaved ? [1, 7, 1, 0] : jxl ? [1, 7, 0, 0]
            : compression == DngCompression.Deflate || content.Pixels.IsFloat ? [1, 4, 0, 0] : [1, 1, 0, 0];
        if (frame.DngVersion is { Length: 4 } own && Newer(own, version))
        {
            version = own;
        }

        if (content.SourceIfd0 is RawIfd sourceIfd0 && sourceIfd0.Bytes(RawTags.DngBackwardVersion).ToArray() is { Length: 4 } ownBack && Newer(ownBack, backward))
        {
            backward = ownBack;
        }

        ifd0.Bytes(RawTags.DngVersion, version);
        ifd0.Bytes(RawTags.DngBackwardVersion, backward);
        ifd0.Ascii(RawTags.Software, "Egami");
        if (!strip && frame.Make.Length > 0)
        {
            ifd0.Ascii(RawTags.Make, frame.Make);
        }

        if (!strip && frame.Model.Length > 0)
        {
            ifd0.Ascii(RawTags.Model, frame.Model);
        }

        if (frame.Orientation is >= 1 and <= 8)
        {
            ifd0.Short(RawTags.Orientation, frame.Orientation);
        }

        string unique = frame.UniqueCameraModel ?? frame.Profile.Name ?? $"{frame.Make} {frame.Model}".Trim();
        ifd0.Ascii(RawTags.UniqueCameraModel, unique.Length > 0 ? unique : "Egami");
        RawProfile p = frame.Profile;
        Matrix(ifd0, RawTags.ColorMatrix1, p.ColorMatrix1);
        Matrix(ifd0, RawTags.ColorMatrix2, p.ColorMatrix2);
        Matrix(ifd0, RawTags.CameraCalibration1, p.CameraCalibration1);
        Matrix(ifd0, RawTags.CameraCalibration2, p.CameraCalibration2);
        Matrix(ifd0, RawTags.ForwardMatrix1, p.ForwardMatrix1);
        Matrix(ifd0, RawTags.ForwardMatrix2, p.ForwardMatrix2);
        if (p.Illuminant1 > 0)
        {
            ifd0.Short(RawTags.CalibrationIlluminant1, p.Illuminant1);
        }

        if (p.Illuminant2 > 0 && p.ColorMatrix2 is not null)
        {
            ifd0.Short(RawTags.CalibrationIlluminant2, p.Illuminant2);
        }

        if (frame.AnalogBalance is double[] analog)
        {
            ifd0.Rational(RawTags.AnalogBalance, analog);
        }

        if (frame.AsShotNeutral is double[] neutral)
        {
            ifd0.Rational(RawTags.AsShotNeutral, neutral);
        }
        else if (frame.AsShotWhite is (double wx, double wy))
        {
            ifd0.Rational(RawTags.AsShotWhiteXY, wx, wy);
        }

        double baseline = frame.BaselineExposure != 0 ? frame.BaselineExposure : p.BaselineExposure;
        ifd0.SRational(RawTags.BaselineExposure, baseline);
        if (!strip && !ifd0.Has(RawTags.DngPrivateData) && frame.MakerNote is { Length: > 0 } note)
        {
            ifd0.Bytes(RawTags.DngPrivateData, MakN(note, content.MakerNoteBigEndian, content.MakerNoteOffset));
        }
    }

    private static bool Newer(byte[] a, byte[] b)
    {
        for (int i = 0; i < 4; i++)
        {
            if (a[i] != b[i])
            {
                return a[i] > b[i];
            }
        }

        return false;
    }

    private static void Matrix(DngIfd ifd, int tag, double[]? values)
    {
        if (values is { Length: > 0 })
        {
            ifd.SRational(tag, values);
        }
    }

    /// <summary>
    /// Adobe's DNGPrivateData form of a maker note: "Adobe", a zero byte, "MakN", a big-endian count of what follows, the byte
    /// order mark and offset the note had in its file, then the note.
    /// </summary>
    internal static byte[] MakN(ReadOnlySpan<byte> note, bool bigEndian, long offset)
    {
        byte[] b = new byte[20 + note.Length];
        "Adobe\0MakN"u8.CopyTo(b);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(10), (uint)(6 + note.Length));
        (bigEndian ? "MM"u8 : "II"u8).CopyTo(b.AsSpan(14));
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), (uint)Math.Clamp(offset, 0, uint.MaxValue));
        note.CopyTo(b.AsSpan(20));
        return b;
    }

    /// <summary>EXIF (primary tags in IFD0, the EXIF and GPS IFDs) and XMP. The maker note lives in DNGPrivateData instead.</summary>
    private static void Metadata(DngIfd ifd0, DngContent content)
    {
        if (content.Exif is ExifData exif)
        {
            DngIfd exifIfd = new();
            DngIfd gps = new();
            double? Value(int tag) => exif.Entries.FirstOrDefault(e => e.Key.Ifd == ExifIfd.Exif && e.Key.Tag == tag) is { Count: 1, Type: ExifType.Rational } e
                && e.AsFraction(0) is { Denominator: > 0, Numerator: > 0 } f ? (double)f.Numerator / f.Denominator : null;
            double? exposure = Value(RawTags.ExposureTime), fNumber = Value(RawTags.FNumber);
            foreach (ExifEntry entry in exif.Entries)
            {
                int tag = entry.Key.Tag;
                if (!Valid(entry))
                {
                    continue;
                }

                switch (entry.Key.Ifd)
                {
                    case ExifIfd.Primary when !Structural.Contains(tag) && tag is not (RawTags.Make or RawTags.Model or RawTags.Orientation) && !ifd0.Has(tag):
                        ifd0.Raw(tag, (int)entry.Type, entry.Count, LittleEndian(entry));
                        break;
                    case ExifIfd.Exif when tag == 0x9201 && exposure is double t && Apex(entry) is double tv && Math.Abs(tv + Math.Log2(t)) > 0.05:
                        // Samsung writes the exposure time itself as ShutterSpeedValue, and the f-number as ApertureValue; both are
                        // APEX values, which Adobe DNG Converter writes from ExposureTime and FNumber (and dng_validate checks).
                        exifIfd.Raw(tag, 10, 1, Fraction(-Math.Log2(t)));
                        break;
                    case ExifIfd.Exif when tag == 0x9202 && fNumber is double n && Apex(entry) is double av && Math.Abs(av - (2 * Math.Log2(n))) > 0.05:
                        // The type is unsigned, and a lens faster than f/1 has a negative APEX value.
                        exifIfd.Raw(tag, 5, 1, Fraction(Math.Max(0, 2 * Math.Log2(n))));
                        break;
                    case ExifIfd.Exif when entry.Type == ExifType.Ascii && entry.RawValue.Length > 0 && entry.RawValue.Span[^1] != 0:
                        // An ASCII value must end in NUL (the NX500's LensModel does not).
                        exifIfd.Raw(tag, 2, entry.Count + 1, [.. entry.RawValue.Span, 0]);
                        break;
                    case ExifIfd.Exif when tag is not (RawTags.MakerNote or 0xA005):
                        exifIfd.Raw(tag, (int)entry.Type, entry.Count, LittleEndian(entry));
                        break;
                    case ExifIfd.Gps:
                        gps.Raw(tag, (int)entry.Type, entry.Count, LittleEndian(entry));
                        break;
                }
            }

            ifd0.Exif = exifIfd.Count > 0 ? exifIfd : null;
            ifd0.Gps = gps.Count > 0 ? gps : null;
        }

        if (content.Xmp is { Length: > 0 } xmp)
        {
            ifd0.Bytes(RawTags.Xmp, xmp);
        }
    }

    /// <summary>
    /// Gets whether an EXIF entry is one DNG readers take as it is: some cameras write resolutions of the wrong type, a
    /// UserComment without its encoding prefix, or zeros in LensSpecification where EXIF wants 0/0 for unknown. Adobe DNG
    /// Converter leaves those out too.
    /// </summary>
    private static bool Valid(ExifEntry entry)
    {
        ReadOnlySpan<byte> value = entry.RawValue.Span;
        return (entry.Key.Ifd, entry.Key.Tag) switch
        {
            (ExifIfd.Primary, 282 or 283) => entry.Type == ExifType.Rational && entry.Count == 1,
            (ExifIfd.Primary, 296) => entry.Type == ExifType.Short && entry.Count == 1,
            (ExifIfd.Exif, 0x9286) => value.Length >= 8 && (value[..8].SequenceEqual("ASCII\0\0\0"u8) || value[..8].SequenceEqual("UNICODE\0"u8)
                || value[..8].SequenceEqual("JIS\0\0\0\0\0"u8)),
            (ExifIfd.Exif, 0xA432) => entry.Type == ExifType.Rational && entry.Count == 4 && !Enumerable.Range(0, 4).Any(i => entry.AsFraction(i).Numerator == 0 && entry.AsFraction(i).Denominator != 0),
            _ => true,
        };
    }

    /// <summary>Gets an APEX rational's value, or <see langword="null"/>.</summary>
    private static double? Apex(ExifEntry entry) => entry is { Count: 1, Type: ExifType.Rational or ExifType.SRational } && entry.AsFraction(0) is { Denominator: not 0 } f
        ? (double)f.Numerator / f.Denominator : null;

    /// <summary>A value as a little-endian rational over 1 000 000 (its sign in the numerator, for SRATIONAL).</summary>
    private static byte[] Fraction(double value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)Math.Round(value * 1_000_000));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 1_000_000);
        return bytes;
    }

    private static byte[] LittleEndian(ExifEntry entry)
    {
        byte[] bytes = entry.RawValue.ToArray();
        if (entry.IsBigEndian)
        {
            Reverse(bytes, (int)entry.Type);
        }

        return bytes;
    }

    /// <summary>Puts each value of a TIFF type in the other byte order; rationals' two halves each.</summary>
    private static void Reverse(byte[] bytes, int type)
    {
        int size = type switch
        {
            3 or 8 => 2,
            4 or 9 or 11 or 13 or 5 or 10 => 4,
            12 or 16 or 17 or 18 => 8,
            _ => 1,
        };
        for (int i = 0; size > 1 && i + size <= bytes.Length; i += size)
        {
            Array.Reverse(bytes, i, size);
        }
    }

    /// <summary>
    /// Gets whether a tag is one a develop needs, which stripping metadata keeps: DNG's own, but for those that only identify
    /// the camera, lens or file, and TIFF/EP's colour filter array pattern.
    /// </summary>
    private static bool Develops(int tag) => (tag >= FirstDngTag && !Identifying.Contains(tag)) || tag is RawTags.CfaRepeatPatternDim or RawTags.CfaPattern;

    /// <summary>
    /// Copies a source IFD's tags that carry values, not layout or pointers, into <paramref name="to"/>, little-endian, kept as
    /// they are: the frame's values of the same tags, read from them, would only round them.
    /// </summary>
    private static void Copy(DngIfd to, RawIfd from, bool raw = true, bool strip = false)
    {
        foreach (RawEntry entry in from.Entries.Values)
        {
            if (entry.ValueAt < 0 || entry.Type is < 1 or > 12 || Structural.Contains(entry.Tag) || entry.ByteCount > int.MaxValue || (!raw && RawOnly.Contains(entry.Tag))
                || (strip && !Develops(entry.Tag)))
            {
                continue;
            }

            byte[] bytes = from.Bytes(entry).ToArray();
            if (from.File.BigEndian)
            {
                Reverse(bytes, entry.Type);
            }

            to.Keep(entry.Tag, entry.Type, (int)entry.Count, bytes);
        }
    }
}
