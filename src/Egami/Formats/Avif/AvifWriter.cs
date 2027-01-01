using Egami.Colors;
using Egami.Formats.Av1;
using Egami.Formats.Heif;
using Egami.Metadata;
using Egami.Pixels;

using FileMetadata = Egami.Formats.Heif.HeifImageMetadata;

namespace Egami.Formats.Avif;

/// <summary>
/// Writes AVIF (Phase 2.9.6): the image coded by the managed AV1 intra encoder (<see cref="Av1Encoder"/>), in a HEIF file laid
/// out as libavif lays it out: ftyp with the avif, mif1 and miaf brands (and MA1B or MA1A when the image fits them), one meta
/// box, then the coded data in one mdat. The color item carries ispe, pixi, av1C and an nclx colr; an alpha item, when the image
/// has transparency, is a monochrome AV1 image linked by an auxl reference. The encoder needs every pixel first, so rows are
/// gathered and encoded at <see cref="RowEncoder{TPixel}.Complete"/>.
/// </summary>
internal sealed partial class AvifWriter : IFormatWriter, IRowFormatWriter
{
    internal static readonly AvifWriter Instance = new();

    /// <summary>
    /// libavif's quality to quantizer table for libaom's tune IQ (codec_aom.c), indexed by quality 0 to 100: the quantizer, 0 to
    /// 63, that libaom maps to base_q_idx through <see cref="QuantizerToQIndex"/>.
    /// </summary>
    private static ReadOnlySpan<byte> QualityToQuantizer =>
    [
        63, 63, 63, 62, 62, 62, 61, 61, 60, 60, 59, 59, 58, 58, 57, 57, 56, 56, 55, 55, 54, 54, 53, 53, 52, 52, 51, 51, 50, 50,
        49, 49, 48, 48, 47, 46, 46, 45, 45, 44, 43, 43, 42, 42, 41, 40, 40, 39, 39, 38, 37, 37, 36, 36, 35, 34, 33, 33, 32, 31,
        30, 30, 29, 28, 27, 27, 26, 25, 24, 24, 23, 22, 21, 21, 20, 19, 18, 18, 17, 16, 15, 15, 14, 13, 12, 12, 11, 10, 9, 9,
        8, 7, 6, 6, 5, 4, 3, 3, 2, 1, 0,
    ];

    /// <summary>libaom's quantizer_to_qindex (av1_quantize.c): base_q_idx for each quantizer 0 to 63.</summary>
    private static ReadOnlySpan<byte> QuantizerToQIndex =>
    [
        0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 60, 64, 68, 72, 76, 80, 84, 88, 92, 96, 100, 104, 108, 112, 116,
        120, 124, 128, 132, 136, 140, 144, 148, 152, 156, 160, 164, 168, 172, 176, 180, 184, 188, 192, 196, 200, 204, 208, 212,
        216, 220, 224, 228, 232, 236, 240, 244, 249, 255,
    ];

    public void Write<TPixel>(Raster<TPixel> raster, Stream output, WriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Streaming.RowEncoding.Save(this, raster, output, options);
    }

    public RowEncoder<TPixel> Start<TPixel>(Stream output, EncodeStart<TPixel> start)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        AvifWriterOptions avif = start.Options as AvifWriterOptions ?? AvifWriterOptions.Default;
        start.Refuse("AVIF", "AV1 encoding", "Save from a whole raster.");
        bool animated = (start.Whole?.FrameCount ?? 1) > 1;
        SaveLosses.Report(start, "AVIF", SaveKeeps.Alpha | SaveKeeps.Wide | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Icc
            | (animated ? SaveKeeps.Frames : SaveKeeps.GainMap));
        return new Encoder<TPixel>(output, start, avif);
    }

    /// <summary>Gets the base_q_idx libaom codes a quality with, through libavif's tune IQ mapping.</summary>
    internal static int QIndexFor(int quality) => QuantizerToQIndex[QualityToQuantizer[Math.Clamp(quality, 0, 100)]];

    /// <summary>
    /// Writes YUV planes as they are, with no color conversion or chroma resampling: their matrix, range and chroma siting go into
    /// the file, and alpha into an alpha item. Lossless keeps every sample in its YUV plane.
    /// </summary>
    internal static void WritePlanes<TSample>(YuvRaster<TSample> yuv, Stream output, AvifWriterOptions options, EgamiContext context)
        where TSample : unmanaged
    {
        int width = yuv.Width, height = yuv.Height;
        FileMetadata extras = FileMetadata.From(yuv.Metadata, options, yuv.ChromaFormat == ChromaFormat.Yuv400);
        (int primaries, int transfer) = yuv.Metadata.CodePoints is ColorCodePoints points ? (points.Primaries, points.TransferCharacteristics)
            : !extras.Icc.IsEmpty ? (2, 2) : (1, 13);
        int matrix = yuv.ChromaFormat == ChromaFormat.Yuv400 ? 2 : yuv.Color.ToH273();
        List<ushort[]> planes = [Samples(yuv.Y)];
        if (yuv.U is YuvPlane<TSample> u && yuv.V is YuvPlane<TSample> v)
        {
            planes.Add(Samples(u));
            planes.Add(Samples(v));
        }

        Av1EncoderInput color = new()
        {
            Width = width,
            Height = height,
            BitDepth = yuv.BitDepth,
            Chroma = yuv.ChromaFormat,
            Planes = [.. planes],
            ColorPrimaries = primaries,
            // AV1 reads the sRGB primaries and transfer with the identity matrix as full range, and codes no range bit. Limited
            // range planes leave the transfer unspecified in the stream; the colr box, which readers go by, still names it.
            TransferCharacteristics = matrix == 0 && primaries == 1 && transfer == 13 && yuv.Color.Range == YuvRange.Limited ? 2 : transfer,
            MatrixCoefficients = matrix,
            FullRange = yuv.Color.Range == YuvRange.Full,
            ChromaSamplePosition = yuv.Color.Siting switch { ChromaSiting.TopLeft => 2, ChromaSiting.Left => 1, _ => 0 },
        };
        bool lossless = options.Lossless ?? false;
        // An AV1 frame codes at most 65536 samples a side: larger planes are written as a grid.
        (int cellWidth, int cellHeight) = options.GridTileSize is null && width <= 65536 && height <= 65536 ? (width, height)
            : GridCells(width, height, yuv.ChromaFormat, options.GridTileSize);
        CodedImage colorStream = CodedImage.Encode(color, cellWidth, cellHeight, new Av1EncoderSettings
        {
            Lossless = lossless,
            QIndex = QIndexFor(options.Quality),
            Effort = options.Effort,
            Parallelism = context.MaxParallelism,
        });
        CodedImage? alphaStream = null;
        if (yuv.A is YuvPlane<TSample> a)
        {
            Av1EncoderInput alpha = new()
            {
                Width = width,
                Height = height,
                BitDepth = yuv.BitDepth,
                Chroma = ChromaFormat.Yuv400,
                Planes = [Samples(a)],
                FullRange = true,
            };
            alphaStream = CodedImage.Encode(alpha, cellWidth, cellHeight, new Av1EncoderSettings
            {
                Lossless = options.AlphaQuality == 100,
                QIndex = QIndexFor(options.AlphaQuality),
                Effort = options.Effort,
                Parallelism = context.MaxParallelism,
            });
        }

        // A map the planes have since been cropped or turned away from is left out.
        GainMapItem? gainMap = !options.StripMetadata && yuv.Metadata.GainMap is GainMap map && Jpeg.JpegGainMapWriter.Fits(map, width, height)
            ? EncodeGainMap(map, options, context, primaries, options.GainMapQuality ?? options.Quality)
            : null;
        WriteFile(output, width, height, colorStream, alphaStream, primaries, transfer, matrix, extras, gainMap, evenGrid: true);

        static ushort[] Samples(YuvPlane<TSample> plane)
        {
            ushort[] samples = new ushort[plane.Width * plane.Height];
            for (int y = 0; y < plane.Height; y++)
            {
                Span<TSample> row = plane.Row(y);
                Span<ushort> to = samples.AsSpan(y * plane.Width, plane.Width);
                if (typeof(TSample) == typeof(byte))
                {
                    Span<byte> bytes = System.Runtime.InteropServices.MemoryMarshal.Cast<TSample, byte>(row);
                    for (int x = 0; x < to.Length; x++)
                    {
                        to[x] = bytes[x];
                    }
                }
                else
                {
                    System.Runtime.InteropServices.MemoryMarshal.Cast<TSample, ushort>(row).CopyTo(to);
                }
            }

            return samples;
        }
    }

    /// <summary>
    /// Gets the size of a grid's cells: <paramref name="chosen"/>, or for an image larger than one frame of 8192 x 4352 the
    /// fewest equal cells that fit that, each side even so subsampled chroma divides it; the whole image when it fits one frame.
    /// </summary>
    internal static (int Width, int Height) GridCells(int width, int height, ChromaFormat chroma, Size? chosen)
    {
        int alignX = chroma is ChromaFormat.Yuv420 or ChromaFormat.Yuv422 ? 2 : 1, alignY = chroma == ChromaFormat.Yuv420 ? 2 : 1;
        if (chosen is Size size)
        {
            return size.Width >= width && size.Height >= height ? (width, height) : Cells(size.Width, size.Height);
        }

        if (width <= 8192 && height <= 4352)
        {
            return (width, height);
        }

        int columns = (width + 8191) / 8192, rows = (height + 4351) / 4352;
        return Cells((width + columns - 1) / columns, (height + rows - 1) / rows);

        // Cells grow only as far as needed for the grid to hold them.
        (int, int) Cells(int cellWidth, int cellHeight) => HeifImageLayout.GridCells(width, height, cellWidth, cellHeight, alignX, alignY);
    }

    /// <summary>
    /// An image coded as one AV1 frame, or as a grid of equal frames (cells) in raster order, those past the right and bottom
    /// edges padded by repeating the image's last column and row (the grid's output size crops them).
    /// </summary>
    internal sealed record CodedImage(Av1Encoder[] Cells, int Columns, int Rows, int CellWidth, int CellHeight)
    {
        internal Av1Encoder First => Cells[0];

        /// <summary>Gets the size of each layer's frames in the one cell's stream of a layered image, or null.</summary>
        internal int[]? LayerSizes { get; init; }

        internal bool IsGrid => Cells.Length > 1;

        /// <summary>Gets the cells as the HEIF layout takes them: data, av1C, and a1lx for a layered image.</summary>
        internal HeifCodedImage Layout() =>
            new([.. Cells.Select(c => new HeifCodedItem(c.Stream, ConfigurationBox(c), LayerSizes is int[] sizes ? LayerIndex(sizes) : null))], Columns, Rows,
                CellWidth, CellHeight, First.Sequence.BitDepth);

        /// <summary>Codes the planes whole, or in cells of the size given when the image is larger, each cell on its own.</summary>
        internal static CodedImage Encode(Av1EncoderInput input, int cellWidth, int cellHeight, Av1EncoderSettings settings)
        {
            if (cellWidth >= input.Width && cellHeight >= input.Height)
            {
                return new CodedImage([Av1Encoder.Encode(input, settings)], 1, 1, input.Width, input.Height);
            }

            int columns = (input.Width + cellWidth - 1) / cellWidth, rows = (input.Height + cellHeight - 1) / cellHeight;
            Av1Encoder[] cells = new Av1Encoder[columns * rows];
            ParallelOptions parallel = new() { MaxDegreeOfParallelism = Math.Max(1, settings.Parallelism), CancellationToken = settings.CancellationToken };
            Parallel.For(0, cells.Length, parallel, i =>
                cells[i] = Av1Encoder.Encode(Cell(input, (i % columns) * cellWidth, (i / columns) * cellHeight, cellWidth, cellHeight), settings));

            return new CodedImage(cells, columns, rows, cellWidth, cellHeight);
        }

        private static Av1EncoderInput Cell(Av1EncoderInput input, int x0, int y0, int width, int height)
        {
            int ssx = input.Chroma is ChromaFormat.Yuv420 or ChromaFormat.Yuv422 ? 1 : 0, ssy = input.Chroma == ChromaFormat.Yuv420 ? 1 : 0;
            ushort[][] planes = new ushort[input.Planes.Length][];
            for (int plane = 0; plane < planes.Length; plane++)
            {
                int sx = plane > 0 ? ssx : 0, sy = plane > 0 ? ssy : 0;
                int fullW = (input.Width + sx) >> sx, fullH = (input.Height + sy) >> sy;
                int w = (width + sx) >> sx, h = (height + sy) >> sy, cx = x0 >> sx, cy = y0 >> sy;
                ushort[] source = input.Planes[plane], cell = new ushort[w * h];
                for (int y = 0; y < h; y++)
                {
                    int row = Math.Min(cy + y, fullH - 1) * fullW;
                    for (int x = 0; x < w; x++)
                    {
                        cell[(y * w) + x] = source[row + Math.Min(cx + x, fullW - 1)];
                    }
                }

                planes[plane] = cell;
            }

            return new Av1EncoderInput
            {
                Width = width,
                Height = height,
                BitDepth = input.BitDepth,
                Chroma = input.Chroma,
                Planes = planes,
                ColorPrimaries = input.ColorPrimaries,
                TransferCharacteristics = input.TransferCharacteristics,
                MatrixCoefficients = input.MatrixCoefficients,
                FullRange = input.FullRange,
                ChromaSamplePosition = input.ChromaSamplePosition,
            };
        }
    }

    /// <summary>A gain map coded as an AV1 image, with its metadata and the alternate rendition's color.</summary>
    internal sealed record GainMapItem(Av1Encoder Stream, int Width, int Height, GainMapInfo Info, int AlternatePrimaries, int AlternateTransfer);

    /// <summary>
    /// Returns the H.273 primaries to name for a gain map's alternate rendition: the base's, or the alternate profile's when the
    /// map works in that color space. An alternate without H.273 primaries gets the base's and a warning. The HEIC writer
    /// (Egami.Heic) shares this.
    /// </summary>
    internal static int AlternatePrimaries(GainMapInfo info, int basePrimaries, EgamiContext context, bool heic)
    {
        if (info.UseBaseColorSpace || info.AlternateProfile is not ColorProfile alternate)
        {
            return basePrimaries;
        }

        // An ICC profile's s15.16 numbers give primaries back only to within some millionths.
        if (alternate.Primaries is ColorPrimaries theirs && ColorProfile.NamedPrimaries(theirs, 1e-4) is byte named)
        {
            return named;
        }

        SaveLosses.Report(context, heic ? "Heic.AlternateColorNotWritten" : "Avif.AlternateColorNotWritten", "The gain map's alternate color space has no H.273 primaries; the file names the base's, so its HDR colors can differ.");
        return basePrimaries;
    }

    /// <summary>
    /// Codes a gain map: one channel as a 4:0:0 image, three as 4:4:4 with the identity matrix, at <paramref name="quality"/> (the
    /// image's unless <see cref="AvifWriterOptions.GainMapQuality"/> sets it; 100 there is lossless, as avifenc --qgain-map 100). The
    /// alternate rendition is described as libavif's encoder describes it: the base's primaries, or the alternate profile's when
    /// the map works in that color space, with PQ when it is the HDR one.
    /// </summary>
    private static GainMapItem EncodeGainMap(GainMap map, AvifWriterOptions options, EgamiContext context, int primaries, int quality)
    {
        primaries = AlternatePrimaries(map.Info, primaries, context, heic: false);
        int n = map.Width * map.Height;
        byte[] pixels = map.Pixels;
        int channels = map.Channels;
        ushort[][] planes = channels == 1 ? [new ushort[n]] : [new ushort[n], new ushort[n], new ushort[n]];
        for (int i = 0; i < n; i++)
        {
            if (channels == 1)
            {
                planes[0][i] = pixels[i];
            }
            else
            {
                // G, B, R: the identity matrix's planes.
                (planes[0][i], planes[1][i], planes[2][i]) = (pixels[(i * channels) + 1], pixels[(i * channels) + 2], pixels[i * channels]);
            }
        }

        Av1EncoderInput input = new()
        {
            Width = map.Width,
            Height = map.Height,
            BitDepth = 8,
            Chroma = channels == 1 ? ChromaFormat.Yuv400 : ChromaFormat.Yuv444,
            Planes = planes,
            ColorPrimaries = 2,
            TransferCharacteristics = 2,
            MatrixCoefficients = channels == 1 ? 2 : 0,
            FullRange = true,
        };
        Av1Encoder stream = Av1Encoder.Encode(input, new Av1EncoderSettings
        {
            Lossless = options.GainMapQuality is int chosen ? chosen == 100 : options.Lossless == true,
            QIndex = QIndexFor(quality),
            Effort = options.Effort,
            Parallelism = context.MaxParallelism,
        });
        return new GainMapItem(stream, map.Width, map.Height, map.Info, primaries, map.Info.BaseRenditionIsHdr ? 13 : 16);
    }

    /// <summary>
    /// Writes the HEIF file: ftyp, meta, mdat, with the color item first and the alpha item after it, each with its properties in
    /// libavif's order (ispe, pixi, av1C, then colr or auxC).
    /// </summary>
    internal static void WriteFile(Stream output, int width, int height, Av1Encoder color, Av1Encoder? alpha, int primaries, int transfer, int matrix,
        FileMetadata? metadata = null, GainMapItem? gainMap = null) =>
        WriteFile(output, width, height, new CodedImage([color], 1, 1, width, height), alpha is null ? null : new CodedImage([alpha], 1, 1, width, height),
            primaries, transfer, matrix, metadata, gainMap);

    /// <summary>The AV1 codec's part of the HEIF item layout.</summary>
    internal static readonly HeifImageCodec Codec = new("av01", AvifProperties.AlphaUrn);

    /// <summary>
    /// Writes the HEIF file of an image coded whole or as a grid. With <paramref name="evenGrid"/>, a subsampled grid of an odd
    /// size is described with even sides and cropped back; without it, the size given is written as it is.
    /// </summary>
    internal static void WriteFile(Stream output, int width, int height, CodedImage color, CodedImage? alpha, int primaries, int transfer, int matrix,
        FileMetadata? metadata = null, GainMapItem? gainMap = null, bool evenGrid = false)
    {
        Av1SequenceHeader sequence = color.First.Sequence;
        List<string> brands = ["avif", "mif1", "miaf"];
        if (sequence.BitDepth <= 10 && sequence.Chroma == ChromaFormat.Yuv420)
        {
            brands.Add("MA1B");
        }
        else if (sequence.BitDepth <= 10 && sequence.Chroma == ChromaFormat.Yuv444)
        {
            brands.Add("MA1A");
        }

        if (gainMap is not null)
        {
            brands.Add("tmap");
        }

        HeifGainMapImage? map = gainMap is null ? null
            : new HeifGainMapImage(new HeifCodedItem(gainMap.Stream.Stream, ConfigurationBox(gainMap.Stream)), gainMap.Width, gainMap.Height,
                gainMap.Stream.Sequence.Monochrome, gainMap.Info, gainMap.AlternatePrimaries, gainMap.AlternateTransfer);
        // A grid of subsampled chroma has even sides (MIAF 7.3.11.4.2): an odd image gets one more column or row, cropped off by clap.
        byte[]? clap = null;
        if (evenGrid && color.IsGrid)
        {
            int gridWidth = width + (width & (sequence.Chroma is ChromaFormat.Yuv420 or ChromaFormat.Yuv422 ? 1 : 0));
            int gridHeight = height + (height & (sequence.Chroma == ChromaFormat.Yuv420 ? 1 : 0));
            if (gridWidth != width || gridHeight != height)
            {
                clap = HeifImageLayout.CleanAperture(gridWidth, gridHeight, width, height);
                (width, height) = (gridWidth, gridHeight);
            }
        }

        HeifImageLayout.WriteFile(output, Codec, "avif", brands, width, height, sequence.Monochrome, sequence.FullRange, color.Layout(), alpha?.Layout(), primaries,
            transfer, matrix, metadata, map, clap: clap);
    }

    /// <summary>Adds an image's items (<see cref="HeifImageLayout.AddImage"/>) for AV1 cells.</summary>
    private static uint AddImage(HeifWriter heif, CodedImage image, int width, int height, string name, bool hidden, int ispe, int channels, byte[] cellProperty) =>
        HeifImageLayout.AddImage(heif, Codec, image.Layout(), width, height, name, hidden, ispe, channels, cellProperty);

    private static void AddHdrProperties(HeifWriter heif, uint item, HdrMetadata? hdr) => HeifImageLayout.AddHdrProperties(heif, item, hdr);

    private static void AddOrientation(HeifWriter heif, uint item, ImageOrientation orientation) => HeifImageLayout.AddOrientation(heif, item, orientation);

    /// <summary>The av1C property (AV1 Codec ISO Media File Format Binding, section 2.3): the configuration, then the sequence header OBU.</summary>
    internal static byte[] ConfigurationBox(Av1Encoder encoded) => ConfigurationBox(encoded.Sequence, encoded.SequenceHeaderObu);

    /// <summary>The av1C box of a sequence header and its OBU.</summary>
    internal static byte[] ConfigurationBox(Av1SequenceHeader s, ReadOnlySpan<byte> obu)
    {
        byte[] content = new byte[4 + obu.Length];
        content[0] = 0x81;
        content[1] = (byte)((s.Profile << 5) | s.OperatingPoints[0].Level);
        content[2] = (byte)((s.OperatingPoints[0].Tier << 7) | ((s.BitDepth > 8 ? 1 : 0) << 6) | ((s.BitDepth == 12 ? 1 : 0) << 5)
            | ((s.Monochrome ? 1 : 0) << 4) | (s.SubsamplingX << 3) | (s.SubsamplingY << 2) | s.ChromaSamplePosition);
        obu.CopyTo(content.AsSpan(4));
        return HeifWriter.Box("av1C", content);
    }

    /// <summary>The samples as they are: G, B and R (or gray) at the bit depth, for lossless files and gray images.</summary>
    private static Av1EncoderInput DirectPlanes(Raster<Rgba16> rgba, bool gray, int bitDepth, int primaries, int transfer, int matrix)
    {
        int width = rgba.Width, height = rgba.Height;
        int planes = gray ? 1 : 3;
        ushort[][] data = [.. Enumerable.Range(0, planes).Select(_ => new ushort[width * height])];
        int max = (1 << bitDepth) - 1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<Rgba16> row = rgba.Row(y);
            int at = y * width;
            for (int x = 0; x < width; x++)
            {
                Rgba16 p = row[x];
                if (gray)
                {
                    data[0][at + x] = Narrow(p.R, max);
                }
                else
                {
                    data[0][at + x] = Narrow(p.G, max);
                    data[1][at + x] = Narrow(p.B, max);
                    data[2][at + x] = Narrow(p.R, max);
                }
            }
        }

        return new Av1EncoderInput
        {
            Width = width,
            Height = height,
            BitDepth = bitDepth,
            Chroma = gray ? ChromaFormat.Yuv400 : ChromaFormat.Yuv444,
            Planes = data,
            ColorPrimaries = primaries,
            TransferCharacteristics = transfer,
            MatrixCoefficients = matrix,
            FullRange = true,
        };
    }

    /// <summary>The image converted to YUV with Egami's matrices (2.1.4), full range, chroma sited left of its luma pair.</summary>
    private static Av1EncoderInput ConvertedPlanes(Raster raster, ChromaFormat chroma, int bitDepth, int primaries, int transfer, int matrix)
    {
        YuvColor yuvColor = new(YuvMatrix.Bt601, YuvRange.Full, ChromaSiting.Left);
        int width = raster.Width, height = raster.Height;
        ushort[][] data;
        if (bitDepth == 8)
        {
            using YuvRaster<byte> yuv = YuvRaster.FromRaster(raster, chroma, yuvColor);
            data = [.. Planes(yuv).Select(p => Widen(p))];
        }
        else
        {
            using YuvRaster<ushort> yuv = YuvRaster.FromRaster(raster, chroma, bitDepth, yuvColor);
            data = [.. Planes(yuv).Select(p => Copy(p))];
        }

        return new Av1EncoderInput
        {
            Width = width,
            Height = height,
            BitDepth = bitDepth,
            Chroma = chroma,
            Planes = data,
            ColorPrimaries = primaries,
            TransferCharacteristics = transfer,
            MatrixCoefficients = matrix,
            FullRange = true,
        };

        static IEnumerable<YuvPlane<T>> Planes<T>(YuvRaster<T> yuv)
            where T : unmanaged
        {
            yield return yuv.Y;
            if (yuv.U is YuvPlane<T> u && yuv.V is YuvPlane<T> v)
            {
                yield return u;
                yield return v;
            }
        }

        static ushort[] Widen(YuvPlane<byte> plane)
        {
            ushort[] samples = new ushort[plane.Width * plane.Height];
            for (int y = 0; y < plane.Height; y++)
            {
                Span<byte> row = plane.Row(y);
                for (int x = 0; x < row.Length; x++)
                {
                    samples[(y * plane.Width) + x] = row[x];
                }
            }

            return samples;
        }

        static ushort[] Copy(YuvPlane<ushort> plane)
        {
            ushort[] samples = new ushort[plane.Width * plane.Height];
            for (int y = 0; y < plane.Height; y++)
            {
                plane.Row(y).CopyTo(samples.AsSpan(y * plane.Width));
            }

            return samples;
        }
    }

    /// <summary>
    /// The image converted to 8-bit 4:2:0 with sharp RGB to YUV (libwebp's sharpyuv, as libavif uses it from effort 5): luma and
    /// chroma refined together so the upsampled image comes back closest to the source, and sharp colored edges keep their color.
    /// </summary>
    private static Av1EncoderInput SharpPlanes(Raster raster, int primaries, int transfer, int matrix)
    {
        int width = raster.Width, height = raster.Height;
        using Raster<Bgra8> bgra = raster.As<Bgra8>();
        uint[] argb = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            System.Runtime.InteropServices.MemoryMarshal.Cast<Bgra8, uint>(bgra.Row(y)).CopyTo(argb.AsSpan(y * width, width));
        }

        Webp.Vp8Planes planes = new(width, height);
        YuvKernels8.FromRgbCoefficients k = YuvKernels8.FromRgbCoefficients.For(new YuvColor(YuvMatrix.Bt601, YuvRange.Full, ChromaSiting.Left));
        Webp.WebpSharpYuv.Convert(argb, width, height, planes, in k);
        int cw = (width + 1) >> 1, ch = (height + 1) >> 1;
        return new Av1EncoderInput
        {
            Width = width,
            Height = height,
            BitDepth = 8,
            Chroma = ChromaFormat.Yuv420,
            Planes = [Plane(planes.Y, planes.Stride, width, height), Plane(planes.U, planes.ChromaStride, cw, ch), Plane(planes.V, planes.ChromaStride, cw, ch)],
            ColorPrimaries = primaries,
            TransferCharacteristics = transfer,
            MatrixCoefficients = matrix,
            FullRange = true,
        };

        static ushort[] Plane(byte[] source, int stride, int w, int h)
        {
            ushort[] samples = new ushort[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    samples[(y * w) + x] = source[(y * stride) + x];
                }
            }

            return samples;
        }
    }

    /// <summary>The alpha channel as a monochrome image at the bit depth, full range.</summary>
    private static Av1EncoderInput AlphaPlane(Raster<Rgba16> rgba, int bitDepth)
    {
        int width = rgba.Width, height = rgba.Height;
        ushort[] alpha = new ushort[width * height];
        int max = (1 << bitDepth) - 1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<Rgba16> row = rgba.Row(y);
            for (int x = 0; x < width; x++)
            {
                alpha[(y * width) + x] = Narrow(row[x].A, max);
            }
        }

        return new Av1EncoderInput { Width = width, Height = height, BitDepth = bitDepth, Chroma = ChromaFormat.Yuv400, Planes = [alpha], FullRange = true };
    }

    private static bool Opaque(Raster<Rgba16> rgba)
    {
        for (int y = 0; y < rgba.Height; y++)
        {
            foreach (Rgba16 p in rgba.Row(y))
            {
                if (p.A != ushort.MaxValue)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>A 16-bit sample at a lower bit depth, rounded, so a sample widened from that depth comes back exactly.</summary>
    private static ushort Narrow(ushort value, int max) => (ushort)(((value * max) + 32767) / 65535);

    /// <summary>Gathers rows and encodes them at the end.</summary>
    private sealed class Encoder<TPixel>(Stream output, EncodeStart<TPixel> start, AvifWriterOptions options) : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private Raster<TPixel>? _whole;

        public override void WriteRow(ReadOnlySpan<TPixel> row) =>
            throw new NotSupportedException("AVIF needs every pixel before the first byte, so it cannot be streamed. Save from a whole raster.");

        public override IEnumerable<int> WriteWhole(Raster<TPixel> raster)
        {
            ArgumentNullException.ThrowIfNull(raster);
            _whole = raster;
            return [];
        }

        public override void Complete()
        {
            Raster<TPixel> raster = _whole ?? start.Whole ?? throw new InvalidOperationException("No raster was written.");
            if (raster.FrameCount > 1)
            {
                WriteSequence(raster, start.Metadata, options, start.Context, output);
            }
            else
            {
                WriteImage(raster, start.Metadata, options, start.Context, output);
            }
        }
    }
}
