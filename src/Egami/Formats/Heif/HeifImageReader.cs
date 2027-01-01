using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Formats.Avif;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.Heif;

/// <summary>
/// Reads a HEIF file's still image through its codec (2.9.4 design, question 7): the container gives the items, the codec their
/// planes, and this layer the pixels: grids assembled (their cells decoded in parallel when the codec allows), overlays composed,
/// converted to RGB as libavif converts them, the clean aperture cropped, and irot and imir left as the orientation. Rows are
/// converted as they are read; a Region decodes only the grid cells it touches. AVIF and HEIC each make one with their codec.
/// </summary>
/// <param name="format">Gets the registration the metadata and RasterInfo name.</param>
/// <param name="ids">The format's diagnostic ids.</param>
/// <param name="createCodec">Makes the codec for one read.</param>
internal sealed partial class HeifImageReader(Func<FormatInfo> format, HeifDiagnosticIds ids, Func<ReaderOptions, IHeifCodec> createCodec)
{
    /// <summary>Gets or sets what adds the format's own details to the metadata after decoding.</summary>
    internal Action<HeifImage, IHeifCodec?, RasterMetadata>? Describe { get; init; }

    /// <summary>
    /// Gets or sets what converts planes (color, alpha, whether premultiplied, code points) to RGB; libavif's conversion
    /// (<see cref="HeifRgbConverter"/>) unless set.
    /// </summary>
    internal Func<HeifConversion, IHeifRgbConverter> Converter { get; init; } =
        c => new HeifRgbConverter(c.Color, c.Alpha, c.Premultiplied, c.CodePoints);

    /// <summary>
    /// Gets or sets whether an overlay's 16-bit fill is cut to the output depth by dropping low bits (heif-dec) rather than rounded
    /// (libavif).
    /// </summary>
    internal bool TruncateFill { get; init; }

    /// <summary>Gets the RasterInfo of a still image.</summary>
    internal RasterInfo Info(HeifImage file, EgamiInput input, ReaderOptions options)
    {
        if (input.Reports(DiagnosticLevel.Warning))
        {
            // A probe has no raster to list warnings on, so skipped entries go to the handler directly.
            foreach (HeifProblem problem in file.Heif.Problems)
            {
                input.Diagnostics.Report(DiagnosticLevel.Warning, problem.Id, problem.Message, problem.Offset);
            }
        }

        (int width, int height) = OutputSize(file);
        input.Limits.CheckFrameSize(width, height);
        PixelLayoutInfo layout = options.Hdr is not null && (file.ToneMap is not null || file.AppleGainMap is not null) ? RgbaF16.Layout : NaturalLayout(file);
        return new RasterInfo
        {
            Format = format(),
            Width = width,
            Height = height,
            Layout = layout,
            FrameCount = 1,
            ImageCount = 1,
            HasMetadata = !file.Icc.IsEmpty || file.ExifItems.Count > 0 || file.XmpItems.Count > 0 || file.ContentLightLevel is not null
                || file.MasteringDisplay is not null,
            EstimatedBytes = (long)width * height * layout.BytesPerPixel,
            Orientation = file.Orientation,
            Access = RasterAccess.Streamed,
            WorkingBytes = WorkingBytes(file),
        };
    }

    /// <summary>Gets a still image's metadata without decoding it: what a load gives, the gain map aside.</summary>
    internal RasterMetadata ReadMetadata(EgamiInput input, HeifImage file)
    {
        RasterMetadata metadata = Metadata(file, null, input, file.CodePoints);
        metadata.CodePoints = RasterCodePoints(file.CodePoints, metadata.IccProfile);
        return metadata;
    }

    /// <summary>Reads the still image into its natural pixel type.</summary>
    internal Raster Read(EgamiInput input, HeifImage file, ReaderOptions options) => Natural(input, Prepare(input, file, options, null));

    /// <summary>Reads the still image into <typeparamref name="TPixel"/>.</summary>
    internal Raster<TPixel> Read<TPixel>(EgamiInput input, HeifImage file, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel> => Read<TPixel>(input, Prepare(input, file, options, null));

    /// <summary>Decodes the still image (only the grid cells <see cref="ReaderOptions.Region"/> needs) and gives how to read its rows.</summary>
    internal Prepared PrepareStill(EgamiInput input, HeifImage file, ReaderOptions options) => Prepare(input, file, options, options.Region);

    /// <summary>
    /// Gives how to read the rows of planes decoded on their own (an incremental preview), converted with the color as Load converts
    /// the image, and cropped to its clean aperture.
    /// </summary>
    internal PixelRows PlaneRows(HeifImage file, HeifPlanes color, ColorCodePoints points)
    {
        (int x, int y) = file.Crop is (int cx, int cy, _, _) ? (cx, cy) : (0, 0);
        IHeifRgbConverter converter = Converter(new HeifConversion(color, null, false, points, false));
        return new PixelRows(converter.Channels, converter.OutputDepth, (row, column, samples) =>
            converter.Row(y + row, x + column, samples.Length / converter.Channels, samples))
        {
            Write = (row, column, width, target) => converter.Write(y + row, x + column, width, target),
        };
    }

    /// <summary>Opens the still image as a row source, decoding only the grid cells <see cref="ReaderOptions.Region"/> needs.</summary>
    internal RowSource Open(EgamiInput input, HeifImage file, ReaderOptions options) => new Rows(input, Prepare(input, file, options, options.Region));

    /// <summary>Reads the still image's planes as they are coded.</summary>
    internal YuvRaster ReadYuv(EgamiInput input, HeifImage file, ReaderOptions options, string formatName)
    {
        if (file.Overlay is not null)
        {
            throw new NotSupportedException($"This {formatName} is an overlay of several images, which has no single set of YUV planes; load it with Raster.Load.");
        }

        IHeifCodec codec = createCodec(options);
        (HeifPlanes color, HeifPlanes? alpha) = Decode(file, codec, input, null, out ColorCodePoints points);
        RasterMetadata metadata = Metadata(file, codec, input, points);
        YuvColor yuvColor = PlaneColor(points, file.ChromaSiting, metadata);
        return color.BitDepth == 8
            ? Planes<byte>(color, alpha, yuvColor, metadata, input.Context)
            : Planes<ushort>(color, alpha, yuvColor, metadata, input.Context);
    }

    /// <summary>Probes the still image's planes: the info, the chroma format (none for an overlay), the depth and the encoding.</summary>
    internal (RasterInfo Info, ChromaFormat? Format, int BitDepth, YuvColor Color) ProbeYuv(HeifImage file)
    {
        RasterInfo info = new()
        {
            Format = format(),
            Width = file.Width,
            Height = file.Height,
            Layout = NaturalLayout(file),
            FrameCount = 1,
            ImageCount = 1,
            Orientation = file.Orientation,
        };
        return (info, file.Overlay is null ? file.Chroma : null, file.BitDepth, PlaneColor(file.CodePoints, file.ChromaSiting, null));
    }

    /// <summary>
    /// Reads the HDR rendition as Ultra HDR JPEGs are read: the SDR base <paramref name="read"/> gives, with its metadata, then
    /// its gain map applied for the display's headroom (2.9.2 design, question 12). Without a gain map the SDR base is returned.
    /// </summary>
    internal static Raster ReadHdr(HdrDecode hdr, Func<Raster> read)
    {
        Raster sdr = read();
        if (sdr.Metadata.GainMap is not GainMap map)
        {
            return sdr;
        }

        using (sdr)
        {
            Raster<RgbaF16> result = map.Apply(sdr, hdr.Headroom);
            RasterMetadata metadata = result.Metadata;
            metadata.FormatName = sdr.Metadata.FormatName;
            metadata.FormatDetails = sdr.Metadata.FormatDetails;
            metadata.Exif = sdr.Metadata.Exif;
            metadata.Xmp = sdr.Metadata.Xmp;
            metadata.WarningList.Prepend(sdr.Metadata.WarningList);
            return result;
        }
    }

    /// <summary>
    /// Gets the natural pixel layout (2.9.2 design, question 7): 8-bit types for 8-bit files and 16-bit ones for 10 and 12 bits;
    /// gray for monochrome; with alpha when there is an alpha item.
    /// </summary>
    internal static PixelLayoutInfo NaturalLayout(int bitDepth, bool monochrome, bool alpha)
    {
        return bitDepth <= 8
            ? (monochrome ? (alpha ? GrayAlpha8.Layout : Gray8.Layout) : alpha ? Rgba8.Layout : Rgb8.Layout)
            : (monochrome ? (alpha ? GrayAlpha16.Layout : Gray16.Layout) : alpha ? Rgba16.Layout : Rgb16.Layout);
    }

    /// <summary>Gets the natural layout of a file.</summary>
    internal static PixelLayoutInfo NaturalLayout(HeifImage file) => NaturalLayout(file.BitDepth, file.Monochrome, file.HasAlpha);

    /// <summary>
    /// Decodes the image and its alpha into planes; the alpha must match the image's size. With <paramref name="needed"/> (in image
    /// coordinates), only the grid cells it touches are decoded and the rest of the planes stay zero.
    /// </summary>
    internal static (HeifPlanes Color, HeifPlanes? Alpha) Decode(HeifImage file, IHeifCodec codec, EgamiInput input, Rect? needed) =>
        Decode(file, codec, input, needed, out _);

    /// <inheritdoc cref="Decode(HeifImage, IHeifCodec, EgamiInput, Rect?)"/>
    /// <param name="file">The image.</param>
    /// <param name="codec">The codec.</param>
    /// <param name="input">The input.</param>
    /// <param name="needed">The part of the image needed, or null for all of it.</param>
    /// <param name="points">The image's color: the nclx property's, else what the codec read from the color image's stream.</param>
    internal static (HeifPlanes Color, HeifPlanes? Alpha) Decode(HeifImage file, IHeifCodec codec, EgamiInput input, Rect? needed, out ColorCodePoints points)
    {
        input.CheckMemory(WorkingBytes(file) * (1 + (file.SampleTransform?.Inputs.Count ?? 0)));
        HeifPlanes color = file.SampleTransform is HeifSampleTransform transform ? Transform(file, codec, transform, input, needed, alpha: false)
            : file.Primary.Type == HeifImage.Grid
            ? Grid(file, codec, file.Cells, (file.GridSize.Rows, file.GridSize.Columns, file.Width, file.Height), input, needed, lumaOnly: false)
            : Cell(file, codec, file.Cells[0], input);
        if (color.BitDepth != file.BitDepth || color.Monochrome != file.Monochrome)
        {
            // The layout Load gives comes from the coding configuration, so the image must match it.
            throw input.Corrupt(-1, $"The image is {color.BitDepth}-bit{(color.Monochrome ? " monochrome" : "")}, but its configuration says {file.BitDepth}-bit{(file.Monochrome ? " monochrome" : "")}.");
        }

        points = file.Nclx is null ? codec.CodePoints : file.CodePoints;

        HeifPlanes? alpha = null;
        if (file.Alpha is not null)
        {
            (int rows, int columns, int alphaWidth, int alphaHeight) = file.AlphaLayout;
            if (rows * columns > 1 && (alphaWidth != color.Width || alphaHeight != color.Height))
            {
                throw input.Corrupt(-1, $"The alpha image is {alphaWidth} x {alphaHeight}, but the color image is {color.Width} x {color.Height}.");
            }

            alpha = file.SampleTransform is HeifSampleTransform alphaTransform ? Transform(file, codec, alphaTransform, input, needed, alpha: true)
                : file.AlphaCells.Count == 1 && rows * columns == 1
                ? Cell(file, codec, file.AlphaCells[0], input).LumaOnly()
                : Grid(file, codec, file.AlphaCells, file.AlphaLayout, input, needed, lumaOnly: true);
            if (alpha.Width != color.Width || alpha.Height != color.Height)
            {
                throw input.Corrupt(-1, $"The alpha image is {alpha.Width} x {alpha.Height}, but the color image is {color.Width} x {color.Height}.");
            }
        }

        return (color, alpha);
    }

    /// <summary>
    /// Decodes a grid's cells, those <paramref name="needed"/> touches (with a margin for chroma upsampling) or all, and tiles them.
    /// When the codec allows, the cells decode on the context's threads, each on one; the output is the same at any thread count.
    /// </summary>
    internal static HeifPlanes Grid(HeifImage file, IHeifCodec codec, IReadOnlyList<HeifItem> cells, (int Rows, int Columns, int Width, int Height) layout,
        EgamiInput input, Rect? needed, bool lumaOnly)
    {
        // The assembled image, checked before any cell decodes: its planes hold two bytes a sample, at least 4:2:0 of them.
        // Pixels only: a grid may be a column or row wider than the clean aperture it is shown through.
        input.Limits.CheckPixels((long)layout.Width * layout.Height);
        long pixels = (long)layout.Width * layout.Height;
        if (pixels > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Array.MaxLength, pixels);
        }

        input.CheckMemory(lumaOnly || file.Monochrome ? 2 * pixels : 3 * pixels);
        (int cellWidth, int cellHeight) = file.Extents(cells[0]);
        List<int> wanted = [];
        for (int t = 0; t < cells.Count; t++)
        {
            int x0 = cellWidth * (t % layout.Columns), y0 = cellHeight * (t / layout.Columns);
            bool touched = needed is not Rect r
                || (x0 < r.X + r.Width + 2 && x0 + cellWidth > r.X - 2 && y0 < r.Y + r.Height + 2 && y0 + cellHeight > r.Y - 2);
            if (touched || t == 0)
            {
                wanted.Add(t);
            }
        }

        HeifGrid grid = new(layout.Rows, layout.Columns, layout.Width, layout.Height);

        // What the cells decode to, coded pictures past what they show included, is held to four frames of MaxPixels.
        long decoded = 0, budget = Math.Min(input.Limits.MaxPixels, long.MaxValue / 4) * 4;
        void DecodeCell(int t, int parallelism, ref object? scratch)
        {
            HeifPlanes planes = codec.DecodeCell(file, cells[t], input, parallelism, ref scratch);
            long total = Interlocked.Add(ref decoded, Math.Max((long)planes.Width * planes.Height, planes.CodedPixels));
            if (total > budget)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), budget, total);
            }

            grid.Add(t, lumaOnly ? planes.LumaOnly() : planes);
            // A grid that cannot be assembled stops here, not after every other cell has decoded.
            grid.Check(input);
        }

        int threads = input.Context.MaxParallelism;
        if (codec.Concurrent && threads > 1 && wanted.Count > 1)
        {
            try
            {
                Parallel.For(0, wanted.Count, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = input.CancellationToken },
                    i =>
                    {
                        // Cells on their own threads share no buffers.
                        object? scratch = null;
                        DecodeCell(wanted[i], 1, ref scratch);
                    });
            }
            catch (AggregateException e) when (e.InnerExceptions.Count > 0)
            {
                // A damaged cell throws as it would on one thread.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
            }
        }
        else
        {
            // One after another, cells decode into the same buffers.
            object? scratch = null;
            foreach (int t in wanted)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                DecodeCell(t, threads, ref scratch);
            }
        }

        // The assembled planes carry what making them decoded, for a caller that holds its own work to a limit.
        return grid.Finish(input) with { CodedPixels = decoded };
    }

    /// <summary>
    /// Decodes a sample transform's input images (their alpha images when <paramref name="alpha"/>) and evaluates its expression for
    /// each sample of each plane (AVIF 1.2.0 section 4.2.3), giving planes of the transform's depth. The inputs must match in size
    /// and chroma format.
    /// </summary>
    internal static HeifPlanes Transform(HeifImage file, IHeifCodec codec, HeifSampleTransform transform, EgamiInput input, Rect? needed, bool alpha)
    {
        IReadOnlyList<HeifSampleInput> sources = transform.Inputs;
        HeifPlanes[] planes = new HeifPlanes[sources.Count];
        for (int i = 0; i < sources.Count; i++)
        {
            (IReadOnlyList<HeifItem> cells, (int Rows, int Columns, int Width, int Height) layout) = alpha
                ? (sources[i].AlphaCells, sources[i].AlphaLayout)
                : (sources[i].Cells, sources[i].Layout);
            HeifPlanes decoded = cells.Count == 1 && layout.Rows * layout.Columns == 1
                ? Cell(file, codec, cells[0], input)
                : Grid(file, codec, cells, layout, input, needed, lumaOnly: alpha);
            planes[i] = alpha ? decoded.LumaOnly() : decoded;
            HeifPlanes first = planes[0];
            if (planes[i].Width != first.Width || planes[i].Height != first.Height || planes[i].Monochrome != first.Monochrome
                || planes[i].SubsamplingX != first.SubsamplingX || planes[i].SubsamplingY != first.SubsamplingY)
            {
                throw input.Corrupt(-1, "The sample transform's input images differ in size or chroma format.");
            }
        }

        AvifSampleTransform expression = transform.Expression;
        HeifPlanes shape = planes[0];
        int count = shape.Samples.Length;
        ushort[][] samples = new ushort[count][];
        int[] strides = new int[count];
        ushort[][] inputs = new ushort[planes.Length][];
        int[] offsets = new int[planes.Length];
        long[][] stack = new long[Math.Max(1, expression.MaxStack)][];
        for (int s = 0; s < stack.Length; s++)
        {
            stack[s] = new long[shape.Width];
        }

        for (int p = 0; p < count; p++)
        {
            int width = p == 0 ? shape.Width : shape.ChromaWidth, height = p == 0 ? shape.Height : shape.ChromaHeight;
            strides[p] = width;
            samples[p] = new ushort[width * height];
            for (int i = 0; i < planes.Length; i++)
            {
                inputs[i] = planes[i].Samples[p];
            }

            for (int y = 0; y < height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                for (int i = 0; i < planes.Length; i++)
                {
                    offsets[i] = y * planes[i].Strides[p];
                }

                expression.Row(inputs, offsets, samples[p].AsSpan(y * width, width), stack);
            }
        }

        return shape with { BitDepth = expression.Depth, Samples = samples, Strides = strides };
    }

    /// <summary>
    /// Reads image item <paramref name="itemId"/>: a coded item (of <paramref name="codedType"/>) or a grid, with its own color and
    /// clean aperture, and no alpha; its own irot and imir are given as the orientation.
    /// </summary>
    internal Raster ReadItem(EgamiInput input, HeifImage file, uint itemId, ReaderOptions options, uint codedType, string codedName)
    {
        HeifFile heif = file.Heif;
        string name = format().Name;
        HeifItem item = heif.Item(itemId) ?? throw new ArgumentException($"The {name} file has no item {itemId}.", nameof(itemId));
        if (item.Type != codedType && item.Type != HeifImage.Grid)
        {
            throw new ArgumentException($"Item {itemId} is a \"{IsoTypes.ToString(item.Type)}\" item, not an image ({codedName} or grid).", nameof(itemId));
        }

        if (item.UnsupportedEssential != 0)
        {
            throw new UnsupportedFormatException($"Item {itemId} of the {name} file has an essential \"{IsoTypes.ToString(item.UnsupportedEssential)}\" property Egami does not understand.");
        }

        IHeifCodec codec = createCodec(options);
        HeifItem first = item;
        HeifPlanes planes;
        if (item.Type == HeifImage.Grid)
        {
            (List<HeifItem> cells, int rows, int columns, int width, int height) = file.ReadGrid(item);
            planes = Grid(file, codec, cells, (rows, columns, width, height), input, null, lumaOnly: false);
            first = cells[0];
        }
        else
        {
            planes = Cell(file, codec, item, input);
        }

        NclxColor? nclx = null;
        ReadOnlyMemory<byte> icc = default;
        (int X, int Y, int Width, int Height)? crop = null;
        foreach (HeifItem source in (HeifItem[])[item, first])
        {
            foreach ((HeifProperty property, _) in heif.PropertiesOf(source))
            {
                if (property.Type == AvifProperties.Colr)
                {
                    (NclxColor? n, ReadOnlyMemory<byte> profile) = AvifProperties.ReadColor(heif, property);
                    nclx ??= n;
                    icc = icc.IsEmpty ? profile : icc;
                }
                else if (property.Type == AvifProperties.Clap && source == item)
                {
                    crop = AvifProperties.ReadCleanAperture(heif, property).CropRectangle(planes.Width, planes.Height);
                }
            }
        }

        ColorCodePoints points = nclx is NclxColor c ? new ColorCodePoints((byte)c.Primaries, (byte)c.Transfer, (byte)c.Matrix, c.FullRange) : codec.CodePoints;
        IHeifRgbConverter converter = Converter(new HeifConversion(planes, null, false, points, false));
        (int x, int y, int w, int h) = crop ?? (0, 0, planes.Width, planes.Height);
        input.Limits.CheckFrameSize(w, h);
        PixelRows rows2 = new(converter.Channels, converter.OutputDepth, (row, column, samples) => converter.Row(y + row, x + column, samples.Length / converter.Channels, samples))
        {
            Write = (row, column, width, target) => converter.Write(y + row, x + column, width, target),
        };
        input.Limits.CheckMetadataBytes(icc.Length);
        RasterMetadata metadata = new() { FormatName = name, IccProfile = icc, CodePoints = RasterCodePoints(points, icc) };
        if (!converter.Supported)
        {
            metadata.WarningList.Add(ids.MatrixApproximated, $"Matrix coefficients {points.MatrixCoefficients} are not converted with this range and chroma; the nearest matrix was used.");
        }

        ImageOrientation orientation = file.OrientationOf(item);
        if (orientation != ImageOrientation.Normal)
        {
            metadata.Exif = new ExifData { Orientation = orientation };
        }

        PixelLayoutInfo natural = NaturalLayout(planes.BitDepth, planes.Monochrome, false);
        return Natural(input, new Prepared(w, h, natural, rows2, metadata, 0));
    }

    /// <summary>Decodes one coded item.</summary>
    internal static HeifPlanes Cell(HeifImage file, IHeifCodec codec, HeifItem item, EgamiInput input) =>
        codec.Decode(file, item, input, input.Context.MaxParallelism);

    /// <summary>Reads a prepared image into its natural pixel type.</summary>
    internal static Raster Natural(EgamiInput input, Prepared image)
    {
        return image.Natural switch
        {
            _ when image.Natural == Gray8.Layout => Read<Gray8>(input, image),
            _ when image.Natural == GrayAlpha8.Layout => Read<GrayAlpha8>(input, image),
            _ when image.Natural == Rgb8.Layout => Read<Rgb8>(input, image),
            _ when image.Natural == Rgba8.Layout => Read<Rgba8>(input, image),
            _ when image.Natural == Gray16.Layout => Read<Gray16>(input, image),
            _ when image.Natural == GrayAlpha16.Layout => Read<GrayAlpha16>(input, image),
            _ when image.Natural == Rgb16.Layout => Read<Rgb16>(input, image),
            _ => (Raster)Read<Rgba16>(input, image),
        };
    }

    /// <summary>Reads a prepared image into <typeparamref name="TPixel"/>.</summary>
    internal static Raster<TPixel> Read<TPixel>(EgamiInput input, Prepared image)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = input.CreateRaster<TPixel>(image.Width, image.Height);
        try
        {
            Fill(raster.Width, raster.Height, y => raster.Row(y), image.Rows, image.Natural, input);
            Adopt(raster.Metadata, image.Metadata);
            return raster;
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    /// <summary>Gets the size Load gives: the clean aperture's, or the image's.</summary>
    internal static (int Width, int Height) OutputSize(HeifImage file) => file.Crop is (_, _, int w, int h) ? (w, h) : (file.Width, file.Height);

    /// <summary>Gets the bytes a decode holds besides the raster: the planes of the image and of its alpha, at two bytes a sample.</summary>
    internal static long WorkingBytes(HeifImage file)
    {
        long luma = (long)file.Width * file.Height;
        long chroma = file.Monochrome ? 0
            : 2L * ((file.Width + file.SubsamplingX) >> file.SubsamplingX) * ((file.Height + file.SubsamplingY) >> file.SubsamplingY);
        return 2 * (luma + chroma + (file.Alpha is null ? 0 : luma));
    }

    /// <summary>
    /// Decodes what the output needs and returns how to read its rows: the planes and their converter, or an overlay's composed
    /// canvas; with the metadata. <paramref name="region"/> (in output coordinates) limits the grid cells decoded.
    /// </summary>
    private Prepared Prepare(EgamiInput input, HeifImage file, ReaderOptions options, Rect? region)
    {
        (int width, int height) = OutputSize(file);
        input.Limits.CheckFrameSize(width, height);
        (int x, int y) = file.Crop is (int cx, int cy, _, _) ? (cx, cy) : (0, 0);
        PixelLayoutInfo natural = NaturalLayout(file);
        IHeifCodec codec = createCodec(options);
        ColorCodePoints points = file.CodePoints;
        PixelRows rows;
        List<string> unsupported = [];
        if (file.Overlay is HeifOverlay overlay)
        {
            int[] canvas = Overlay(file, codec, overlay, input, unsupported, out int channels, out int depth, out points);
            rows = new PixelRows(channels, depth, (row, column, samples) =>
                canvas.AsSpan((((y + row) * overlay.Width) + x + column) * channels, samples.Length).CopyTo(samples));
        }
        else
        {
            Rect? needed = region is Rect r ? r with { X = r.X + x, Y = r.Y + y } : null;
            (HeifPlanes color, HeifPlanes? alpha) = Decode(file, codec, input, needed, out points);
            if (x + width > color.Width || y + height > color.Height)
            {
                throw input.Corrupt(-1, $"The image is {color.Width} x {color.Height}, smaller than its {width} x {height} clean aperture at ({x}, {y}).");
            }

            IHeifRgbConverter converter = Converter(new HeifConversion(color, alpha, file.AlphaPremultiplied, points, false));
            if (!converter.Supported)
            {
                unsupported.Add("color");
            }

            rows = new PixelRows(converter.Channels, converter.OutputDepth, (row, column, samples) =>
                converter.Row(y + row, x + column, samples.Length / converter.Channels, samples))
            {
                Write = (row, column, width, target) => converter.Write(y + row, x + column, width, target),
            };
        }

        RasterMetadata metadata = Metadata(file, codec, input, points);
        metadata.CodePoints = RasterCodePoints(metadata.CodePoints, metadata.IccProfile);
        if (file.ToneMap is not null && options.ReadMetadata)
        {
            ReadGainMap(file, codec, input, metadata);
        }
        else if (file.AppleGainMap is not null && options.ReadMetadata)
        {
            ReadAppleGainMap(file, codec, input, metadata);
        }

        if (unsupported.Count > 0)
        {
            metadata.WarningList.Add(ids.MatrixApproximated, $"Matrix coefficients {points.MatrixCoefficients} are not converted with this range and chroma; the nearest matrix was used.");
        }

        return new Prepared(width, height, natural, rows, metadata, WorkingBytes(file));
    }

    /// <summary>
    /// Reads the tmap item's ISO 21496-1 metadata and decodes its gain map image (converted with its own color, 8 bits a sample)
    /// into <see cref="RasterMetadata.GainMap"/>. A gain map that cannot be read never fails the load: it is dropped with a
    /// GainMapDropped warning.
    /// </summary>
    private void ReadGainMap(HeifImage file, IHeifCodec codec, EgamiInput input, RasterMetadata metadata)
    {
        string problem;
        try
        {
            byte[] data = file.Heif.ItemData(file.ToneMap!, input.Limits).ToArray();
            if (data.Length < 1 || data[0] != 0)
            {
                problem = data.Length < 1 ? "the tmap item is empty" : $"tmap version {data[0]} is unknown";
            }
            else if (Jpeg.JpegGainMap.ParseIso(data[1..], out string? why) is not GainMapInfo parsed)
            {
                problem = why ?? "its metadata is damaged";
            }
            else
            {
                // The tmap says which rendition the base is by its headrooms alone, as libavif reads it: an alternate headroom below
                // the base's makes the base the HDR one, and the map is applied toward SDR as the display's headroom drops.
                GainMapInfo info = parsed.HdrCapacityMax < parsed.HdrCapacityMin
                    ? parsed with { BaseRenditionIsHdr = true, HdrCapacityMin = parsed.HdrCapacityMax, HdrCapacityMax = parsed.HdrCapacityMin }
                    : parsed with { BaseRenditionIsHdr = false };
                if (!info.UseBaseColorSpace)
                {
                    info = info with { AlternateProfile = AlternateColor(file) };
                }

                (int rows, int columns, _, _) = file.GainMapLayout;
                HeifPlanes planes = file.GainMapCells.Count == 1 && rows * columns == 1
                    ? Cell(file, codec, file.GainMapCells[0], input)
                    : Grid(file, codec, file.GainMapCells, file.GainMapLayout, input, null, lumaOnly: false);
                ColorCodePoints points = GainMapColor(file) ?? codec.CodePoints;
                IHeifRgbConverter converter = Converter(new HeifConversion(planes, null, false, points, false));
                (byte[] pixels, int width, int height) = OverBase(file, file.Heif.Item(file.ToneMap!.ReferencesOf(HeifImage.Dimg)[1])!, converter, planes);
                metadata.GainMap = new GainMap(info, width, height, converter.Channels, pixels);
                return;
            }
        }
        catch (EgamiException e)
        {
            problem = e.Message;
        }

        metadata.WarningList.Add(ids.GainMapDropped, $"The gain map could not be read ({problem}); the image loads as SDR only.");
    }

    /// <summary>
    /// Reads Apple's HDRGainMap auxiliary image into <see cref="RasterMetadata.GainMap"/>: its luma, 8 bits a sample, with the
    /// headroom from the map's XMP or the base image's maker note, as for Apple's JPEG files. A map that cannot be read is dropped
    /// with a GainMapDropped warning.
    /// </summary>
    private void ReadAppleGainMap(HeifImage file, IHeifCodec codec, EgamiInput input, RasterMetadata metadata)
    {
        string problem;
        try
        {
            XmpData? xmp = null;
            if (file.AppleGainMapXmp is HeifItem x && Packet(file.Heif, x, input, out _) is byte[] packet)
            {
                xmp = XmpData.Parse(packet, input.Limits);
            }

            if (Jpeg.JpegGainMap.Apple(xmp, metadata.Exif) is not GainMapInfo info)
            {
                problem = "it has no headroom in its XMP or the maker note";
            }
            else
            {
                (int rows, int columns, _, _) = file.GainMapLayout;
                HeifPlanes planes = (file.GainMapCells.Count == 1 && rows * columns == 1
                    ? Cell(file, codec, file.GainMapCells[0], input)
                    : Grid(file, codec, file.GainMapCells, file.GainMapLayout, input, null, lumaOnly: true)).LumaOnly();
                ColorCodePoints points = GainMapColor(file, file.AppleGainMap!) ?? codec.CodePoints;
                IHeifRgbConverter converter = Converter(new HeifConversion(planes, null, false, points, false));
                (byte[] pixels, int width, int height) = OverBase(file, file.AppleGainMap!, converter, planes);
                metadata.GainMap = new GainMap(info, width, height, 1, pixels);
                return;
            }
        }
        catch (EgamiException e)
        {
            problem = e.Message;
        }

        metadata.WarningList.Add(ids.GainMapDropped, $"The gain map could not be read ({problem}); the image loads as SDR only.");
    }

    /// <summary>
    /// Gets a gain map's 8-bit pixels as they lie over the base image's stored pixels: the map item's output image (its clean
    /// aperture, then its irot and imir), turned back as the base is stored. A map may be stored turned differently from the base
    /// (iPhones store it landscape with its own irot).
    /// </summary>
    private static (byte[] Pixels, int Width, int Height) OverBase(HeifImage file, HeifItem map, IHeifRgbConverter converter, HeifPlanes planes)
    {
        (int x, int y, int width, int height) = file.CropOf(map, planes.Width, planes.Height);
        byte[] pixels = Pixels8(converter, x, y, width, height);
        ImageOrientation mapOrientation = file.OrientationOf(map);
        if (mapOrientation != file.Orientation)
        {
            (pixels, width, height) = Turn(pixels, width, height, converter.Channels, mapOrientation);
            (pixels, width, height) = Turn(pixels, width, height, converter.Channels, Inverse(file.Orientation));
        }

        return (pixels, width, height);
    }

    /// <summary>Gets whether an orientation shows rows as columns.</summary>
    private static bool SwapsSides(ImageOrientation orientation) =>
        orientation is ImageOrientation.Transpose or ImageOrientation.Rotate90 or ImageOrientation.Transverse or ImageOrientation.Rotate270;

    /// <summary>Gets the stored pixel an image of the stored size shows at (x, y) in the orientation.</summary>
    private static (int X, int Y) Stored(ImageOrientation orientation, int x, int y, int width, int height) => orientation switch
    {
        ImageOrientation.FlipHorizontal => (width - 1 - x, y),
        ImageOrientation.Rotate180 => (width - 1 - x, height - 1 - y),
        ImageOrientation.FlipVertical => (x, height - 1 - y),
        ImageOrientation.Transpose => (y, x),
        ImageOrientation.Rotate90 => (y, height - 1 - x),
        ImageOrientation.Transverse => (width - 1 - y, height - 1 - x),
        ImageOrientation.Rotate270 => (width - 1 - y, x),
        _ => (x, y),
    };

    /// <summary>Turns rows of 8-bit pixels as an EXIF orientation displays them (what AutoOrient does).</summary>
    private static (byte[] Pixels, int Width, int Height) Turn(byte[] pixels, int width, int height, int channels, ImageOrientation orientation)
    {
        if (orientation == ImageOrientation.Normal)
        {
            return (pixels, width, height);
        }

        (int w, int h) = SwapsSides(orientation) ? (height, width) : (width, height);
        byte[] turned = new byte[pixels.Length];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                (int sx, int sy) = Stored(orientation, x, y, width, height);
                pixels.AsSpan(((sy * width) + sx) * channels, channels).CopyTo(turned.AsSpan(((y * w) + x) * channels));
            }
        }

        return (turned, w, h);
    }

    /// <summary>Gets the orientation that undoes another.</summary>
    internal static ImageOrientation Inverse(ImageOrientation orientation) => orientation switch
    {
        ImageOrientation.Rotate90 => ImageOrientation.Rotate270,
        ImageOrientation.Rotate270 => ImageOrientation.Rotate90,
        _ => orientation,
    };

    /// <summary>Converts a rectangle of planes to 8-bit samples, as gain map pixels are kept.</summary>
    private static byte[] Pixels8(IHeifRgbConverter converter, int left, int top, int width, int height)
    {
        int channels = converter.Channels;
        byte[] pixels = new byte[width * height * channels];
        byte[] row = new byte[width * channels * 2];
        for (int y = 0; y < height; y++)
        {
            converter.Write(top + y, left, width, row);
            Span<byte> target = pixels.AsSpan(y * width * channels, width * channels);
            if (converter.OutputDepth > 8)
            {
                ReadOnlySpan<ushort> words = MemoryMarshal.Cast<byte, ushort>(row);
                for (int i = 0; i < target.Length; i++)
                {
                    target[i] = (byte)(((words[i] * 255) + 32767) / 65535);
                }
            }
            else
            {
                row.AsSpan(0, target.Length).CopyTo(target);
            }
        }

        return pixels;
    }

    /// <summary>
    /// Gets the alternate rendition's color from the tmap item's nclx property, or <see langword="null"/> when it names no
    /// primaries Egami knows.
    /// </summary>
    private static ColorProfile? AlternateColor(HeifImage file)
    {
        foreach ((HeifProperty property, _) in file.Heif.PropertiesOf(file.ToneMap!))
        {
            if (property.Type == Avif.AvifProperties.Colr && Avif.AvifProperties.ReadColor(file.Heif, property).Nclx is NclxColor n
                && new ColorCodePoints((byte)n.Primaries, (byte)n.Transfer, 0, true) is var points && points.GetPrimaries() is ColorPrimaries primaries)
            {
                return ColorProfile.FromCodePoints(points) ?? ColorProfile.Create(primaries, TransferFunction.Srgb);
            }
        }

        return null;
    }

    /// <summary>Gets the gain map image's nclx color, from its item or its first cell, or null to take its stream's.</summary>
    private static ColorCodePoints? GainMapColor(HeifImage file) => GainMapColor(file, file.Heif.Item(file.ToneMap!.ReferencesOf(HeifImage.Dimg)[1])!);

    /// <summary>Gets a gain map item's nclx color, from the item or its first cell, or null to take its stream's.</summary>
    private static ColorCodePoints? GainMapColor(HeifImage file, HeifItem map)
    {
        HeifFile heif = file.Heif;
        foreach (HeifItem item in (HeifItem[])[map, file.GainMapCells[0]])
        {
            foreach ((HeifProperty property, _) in heif.PropertiesOf(item))
            {
                if (property.Type == Avif.AvifProperties.Colr && Avif.AvifProperties.ReadColor(heif, property).Nclx is NclxColor n)
                {
                    return new ColorCodePoints((byte)n.Primaries, (byte)n.Transfer, (byte)n.Matrix, n.FullRange);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the code points of a raster's RGB pixels from the file's: matrix 0 and full range, unspecified primaries or transfer as
    /// BT.709's and sRGB's (as libavif takes them), and none when an ICC profile says what the pixels mean (2.9.2 design, question 8).
    /// </summary>
    internal static ColorCodePoints? RasterCodePoints(ColorCodePoints? points, ReadOnlyMemory<byte> icc) =>
        icc.IsEmpty && points is ColorCodePoints p
            ? p with
            {
                Primaries = p.Primaries == 2 ? (byte)1 : p.Primaries,
                TransferCharacteristics = p.TransferCharacteristics == 2 ? (byte)13 : p.TransferCharacteristics,
                MatrixCoefficients = 0,
                FullRange = true,
            }
            : null;

    /// <summary>Moves what <see cref="Metadata"/> gathered onto the raster's metadata.</summary>
    internal static void Adopt(RasterMetadata target, RasterMetadata source)
    {
        target.IccProfile = source.IccProfile;
        target.CodePoints = source.CodePoints;
        target.Hdr = source.Hdr;
        target.Exif = source.Exif;
        target.Xmp = source.Xmp;
        target.FormatDetails = source.FormatDetails;
        target.GainMap = source.GainMap;
        foreach (EgamiDiagnostic warning in source.Warnings)
        {
            target.WarningList.Add(warning);
        }
    }

    /// <summary>
    /// Composes an overlay (HEIF 6.6.2.3.3) in the natural type's samples: the canvas filled with its RGBA fill (scaled to the
    /// output depth), then each layer's output image (its clean aperture, irot and imir applied) converted to RGB and drawn over it in
    /// order at its offset, source over with its alpha image, clipped to the canvas.
    /// </summary>
    private int[] Overlay(HeifImage file, IHeifCodec codec, HeifOverlay overlay, EgamiInput input, List<string> unsupported, out int channels, out int depth, out ColorCodePoints points)
    {
        points = file.CodePoints;
        bool mono = file.Monochrome, alpha = file.HasAlpha;
        int color = mono ? 1 : 3;
        channels = color + (alpha ? 1 : 0);
        depth = file.BitDepth > 8 ? 16 : 8;
        int max = (1 << depth) - 1;
        // The canvas itself, not only what a clean aperture keeps of it.
        input.Limits.CheckFrameSize(overlay.Width, overlay.Height);
        long size = (long)overlay.Width * overlay.Height * channels;
        if (size > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Array.MaxLength / channels, (long)overlay.Width * overlay.Height);
        }

        input.CheckMemory((size * sizeof(int)) + WorkingBytes(file));
        int[] canvas = new int[size];
        Span<int> fill = stackalloc int[4];
        for (int c = 0; c < 4; c++)
        {
            fill[c] = TruncateFill ? overlay.Fill[c] >> (16 - depth) : (int)(((overlay.Fill[c] * (long)max) + 32767) / 65535);
        }

        for (long at = 0; at < size; at += channels)
        {
            for (int c = 0; c < color; c++)
            {
                canvas[at + c] = fill[c];
            }

            if (alpha)
            {
                canvas[at + color] = fill[3];
            }
        }

        // Only layers that reach the canvas decode, and a layer that names the last one's item again uses its planes. All the pixels
        // decoded, and all the pixels drawn over the canvas, are each held to four frames of MaxPixels.
        HeifItem? last = null;
        HeifPlanes? layer = null;
        IHeifRgbConverter? converter = null;
        (int X, int Y, int Width, int Height) crop = default;
        ImageOrientation turn = ImageOrientation.Normal;
        long decoded = 0, drawn = 0;
        long budget = Math.Min(input.Limits.MaxPixels, long.MaxValue / 4) * 4;
        for (int i = 0; i < file.Cells.Count; i++)
        {
            input.CancellationToken.ThrowIfCancellationRequested();
            HeifItem item = file.Cells[i];
            (int ox, int oy) = overlay.Offsets[i];
            (int itemWidth, int itemHeight) = file.Extents(item);
            ImageOrientation orientation = item == last ? turn : file.OrientationOf(item);
            (_, _, int width, int height) = file.CropOf(item, itemWidth, itemHeight);
            if (SwapsSides(orientation))
            {
                (width, height) = (height, width);
            }

            if (ox >= overlay.Width || oy >= overlay.Height || (long)ox + width <= 0 || (long)oy + height <= 0)
            {
                continue;
            }

            if (item != last || layer is null || converter is null)
            {
                decoded = Spend(decoded, (long)itemWidth * itemHeight);
                layer = Cell(file, codec, item, input);
                // Read before the alpha image decodes, which may state another color and range.
                points = file.Nclx is null ? codec.CodePoints : file.CodePoints;
                // A stream may hold a larger picture than its item states; what was decoded past that counts too.
                long pixels = Math.Max((long)layer.Width * layer.Height, layer.CodedPixels);
                long larger = Math.Max(0, pixels - ((long)itemWidth * itemHeight));
                decoded = Spend(decoded, larger);
                if (layer.BitDepth != file.BitDepth || layer.Monochrome != mono)
                {
                    throw input.Corrupt(-1, "The overlay's layers differ in depth or in being monochrome.");
                }

                HeifPlanes? cover = null;
                bool premultiplied = false;
                if (file.LayerAlphas.TryGetValue(item.Id, out (HeifItem Item, bool Premultiplied) found))
                {
                    long stated = (long)itemWidth * itemHeight;
                    decoded = Spend(decoded, stated);
                    cover = LayerAlpha(file, codec, found.Item, layer, input);
                    // The alpha image's own pictures, which may be larger than the color's.
                    decoded = Spend(decoded, Math.Max(0, Math.Max((long)cover.Width * cover.Height, cover.CodedPixels) - stated));
                    premultiplied = found.Premultiplied;
                }

                converter = Converter(new HeifConversion(layer, cover, premultiplied, points, true));
                if (!converter.Supported)
                {
                    unsupported.Add("layer");
                }

                (crop, turn, last) = (file.CropOf(item, layer.Width, layer.Height), orientation, item);
            }

            (width, height) = SwapsSides(turn) ? (crop.Height, crop.Width) : (crop.Width, crop.Height);
            int x0 = Math.Max(0, ox), x1 = (int)Math.Min(overlay.Width, (long)ox + width);
            int y0 = Math.Max(0, oy), y1 = (int)Math.Min(overlay.Height, (long)oy + height);
            if (x0 >= x1 || y0 >= y1)
            {
                continue;
            }

            drawn = Spend(drawn, (long)(x1 - x0) * (y1 - y0));

            // The part of the cropped layer that lands on the canvas, row by row, each pixel put where the orientation shows it.
            (int ax, int ay) = Stored(turn, x0 - ox, y0 - oy, crop.Width, crop.Height);
            (int bx, int by) = Stored(turn, x1 - 1 - ox, y1 - 1 - oy, crop.Width, crop.Height);
            (int left, int right) = (Math.Min(ax, bx), Math.Max(ax, bx) + 1);
            (int top, int bottom) = (Math.Min(ay, by), Math.Max(ay, by) + 1);
            ImageOrientation back = Inverse(turn);
            int stride = converter.Channels;
            int[] samples = new int[(right - left) * stride];
            for (int sy = top; sy < bottom; sy++)
            {
                converter.Row(crop.Y + sy, crop.X + left, right - left, samples);
                for (int sx = left, s = 0; sx < right; sx++, s += stride)
                {
                    (int dx, int dy) = turn == ImageOrientation.Normal ? (sx, sy) : Stored(back, sx, sy, width, height);
                    long at = ((((long)oy + dy) * overlay.Width) + ox + dx) * channels;
                    Span<int> pixel = canvas.AsSpan((int)at, channels);
                    if (stride > color)
                    {
                        DrawOver(samples.AsSpan(s, color), samples[s + color], pixel, max);
                        continue;
                    }

                    samples.AsSpan(s, color).CopyTo(pixel);
                    if (alpha)
                    {
                        pixel[color] = max;
                    }
                }
            }
        }

        return canvas;

        long Spend(long spent, long pixels) => pixels <= budget - spent
            ? spent + pixels
            : throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), budget, spent + Math.Min(pixels, long.MaxValue - spent));
    }

    /// <summary>Decodes a layer's alpha image, a coded item or a grid, which must be the layer's size.</summary>
    private static HeifPlanes LayerAlpha(HeifImage file, IHeifCodec codec, HeifItem item, HeifPlanes layer, EgamiInput input)
    {
        (IReadOnlyList<HeifItem> cells, (int Rows, int Columns, int Width, int Height) layout) = file.Tiles(item);
        CheckSize(layout.Width, layout.Height);
        HeifPlanes planes = cells.Count == 1 && layout.Rows * layout.Columns == 1
            ? Cell(file, codec, cells[0], input)
            : Grid(file, codec, cells, layout, input, null, lumaOnly: true);
        CheckSize(planes.Width, planes.Height);
        return planes.LumaOnly();

        void CheckSize(int width, int height)
        {
            if (width != layer.Width || height != layer.Height)
            {
                throw input.Corrupt(-1, $"A layer's alpha image is {width} x {height}, but the layer is {layer.Width} x {layer.Height}.");
            }
        }
    }

    /// <summary>
    /// Draws a color of straight alpha over a canvas pixel, source over; the pixel holds its own alpha after its color when the
    /// canvas has one, and is opaque otherwise.
    /// </summary>
    private static void DrawOver(ReadOnlySpan<int> color, int alpha, Span<int> pixel, int max)
    {
        if (alpha == 0)
        {
            return;
        }

        long above = (long)alpha * max;
        long under = (long)(pixel.Length > color.Length ? pixel[color.Length] : max) * (max - alpha);
        long total = above + under;
        for (int c = 0; c < color.Length; c++)
        {
            pixel[c] = (int)(((color[c] * above) + (pixel[c] * under) + (total / 2)) / total);
        }

        if (pixel.Length > color.Length)
        {
            pixel[color.Length] = (int)((total + (max / 2)) / max);
        }
    }

    /// <summary>Converts rows of samples into the rows <paramref name="target"/> gives, in bands on several threads for a large image.</summary>
    internal static void Fill<TPixel>(int width, int height, RowTarget<TPixel> target, PixelRows source, PixelLayoutInfo natural, EgamiInput input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        void Rows(int from, int to)
        {
            int[] samples = new int[width * source.Channels];
            byte[] packed = new byte[width * natural.BytesPerPixel];
            for (int row = from; row < to; row++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                ReadRow(source, natural, row, 0, samples, packed, target(row));
            }
        }

        int parts = (long)width * height < 1 << 16 ? 1 : Math.Min(input.Context.MaxParallelism, Math.Max(1, height / 16));
        if (parts <= 1)
        {
            Rows(0, height);
            return;
        }

        Parallel.For(0, parts, new ParallelOptions { MaxDegreeOfParallelism = parts, CancellationToken = input.CancellationToken },
            i => Rows(height * i / parts, height * (i + 1) / parts));
    }

    /// <summary>Converts a row of a natural type to <typeparamref name="TPixel"/>.</summary>
    private static void Convert<TPixel>(PixelLayoutInfo natural, ReadOnlySpan<byte> source, Span<TPixel> target)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (natural == Gray8.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray8>(source), target);
        }
        else if (natural == GrayAlpha8.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, GrayAlpha8>(source), target);
        }
        else if (natural == Rgb8.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb8>(source), target);
        }
        else if (natural == Rgba8.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba8>(source), target);
        }
        else if (natural == Gray16.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray16>(source), target);
        }
        else if (natural == GrayAlpha16.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, GrayAlpha16>(source), target);
        }
        else if (natural == Rgb16.Layout)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb16>(source), target);
        }
        else
        {
            PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba16>(source), target);
        }
    }

    /// <summary>Copies the planes into a <see cref="YuvRaster{TSample}"/>, the alpha item's luma as its alpha plane.</summary>
    internal static YuvRaster<TSample> Planes<TSample>(HeifPlanes color, HeifPlanes? alpha, YuvColor yuvColor, RasterMetadata metadata, EgamiContext context)
        where TSample : unmanaged
    {
        YuvRaster<TSample> planes = YuvRaster<TSample>.Allocate(color.Width, color.Height, color.Chroma, color.BitDepth, yuvColor, alpha is not null,
            metadata, context, ClearMode.None);
        try
        {
            Copy(color.Samples[0], color.Strides[0], color.Width, color.Height, planes.Y, color.BitDepth, color.BitDepth);
            if (!color.Monochrome)
            {
                Copy(color.Samples[1], color.Strides[1], color.ChromaWidth, color.ChromaHeight, planes.U!, color.BitDepth, color.BitDepth);
                Copy(color.Samples[2], color.Strides[2], color.ChromaWidth, color.ChromaHeight, planes.V!, color.BitDepth, color.BitDepth);
            }

            if (alpha is not null)
            {
                // The alpha plane holds samples at the color's depth; an alpha image of another depth is rescaled.
                Copy(alpha.Samples[0], alpha.Strides[0], alpha.Width, alpha.Height, planes.A!, alpha.BitDepth, color.BitDepth);
            }

            return planes;
        }
        catch
        {
            planes.Dispose();
            throw;
        }
    }

    private static void Copy<TSample>(ushort[] source, int stride, int width, int height, YuvPlane<TSample> target, int fromDepth, int toDepth)
        where TSample : unmanaged
    {
        int max = (1 << toDepth) - 1, fromMax = (1 << fromDepth) - 1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<ushort> row = source.AsSpan(y * stride, width);
            if (typeof(TSample) == typeof(byte))
            {
                Span<byte> to = MemoryMarshal.Cast<TSample, byte>(target.Row(y));
                for (int x = 0; x < width; x++)
                {
                    to[x] = (byte)(fromDepth == toDepth ? row[x] : ((row[x] * max) + (fromMax / 2)) / fromMax);
                }
            }
            else
            {
                Span<ushort> to = MemoryMarshal.Cast<TSample, ushort>(target.Row(y));
                for (int x = 0; x < width; x++)
                {
                    to[x] = (ushort)(fromDepth == toDepth ? row[x] : ((row[x] * max) + (fromMax / 2)) / fromMax);
                }
            }
        }
    }

    /// <summary>
    /// Gets the planes' encoding: the matrix and range of the color code points (2.9.2 design, question 8), with BT.601 for a matrix
    /// <see cref="YuvColor"/> has no member for, and the chroma siting.
    /// </summary>
    internal YuvColor PlaneColor(ColorCodePoints points, ChromaSiting siting, RasterMetadata? metadata)
    {
        if (YuvColor.TryFromH273(points.MatrixCoefficients, points.FullRange, siting, out YuvColor color))
        {
            return color;
        }

        metadata?.WarningList.Add(ids.MatrixUnknown, $"The planes' matrix coefficients code {points.MatrixCoefficients} has no YuvMatrix; the planes are marked BT.601.");
        return new YuvColor(YuvMatrix.Bt601, points.FullRange ? YuvRange.Full : YuvRange.Limited, siting);
    }

    /// <summary>Gathers the metadata: ICC, code points, HDR, Exif, XMP, the orientation, the details, and the container's warnings.</summary>
    private RasterMetadata Metadata(HeifImage file, IHeifCodec? codec, EgamiInput input, ColorCodePoints points)
    {
        RasterMetadata metadata = new() { FormatName = format().Name };
        input.Limits.CheckMetadataBytes(file.Icc.Length);
        metadata.IccProfile = file.Icc;
        metadata.CodePoints = points;
        HdrMetadata? hdr = null;
        if (file.MasteringDisplay is MasteringDisplay m)
        {
            // mdcv lists the primaries green, blue, red, in units of 0.00002, and the luminances in units of 0.0001 cd/m².
            ColorPrimaries display = new(Xy(m.PrimariesXY[4], m.PrimariesXY[5]), Xy(m.PrimariesXY[0], m.PrimariesXY[1]),
                Xy(m.PrimariesXY[2], m.PrimariesXY[3]), Xy(m.WhiteX, m.WhiteY));
            hdr = new HdrMetadata
            {
                MasteringPrimaries = display.IsValid ? display : null,
                MasteringMaxLuminance = m.MaxLuminance / 10_000.0,
                MasteringMinLuminance = m.MinLuminance / 10_000.0,
            };
        }

        if (file.ContentLightLevel is (int maxCll, int maxFall))
        {
            hdr = (hdr ?? new HdrMetadata()) with { MaxContentLightLevel = maxCll, MaxFrameAverageLightLevel = maxFall };
        }

        metadata.SetStaticHdr(hdr);
        ReadItems(file.Heif, file.ExifItems, file.XmpItems, metadata, input, ids.ExifDamaged, ids.XmpDamaged);

        // irot and imir are the orientation that counts (2.9.2 design, question 9); AutoOrient reads it from EXIF.
        if (file.Orientation != ImageOrientation.Normal || metadata.Exif is not null)
        {
            metadata.Exif ??= new ExifData();
            metadata.Exif.Orientation = file.Orientation;
        }

        Describe?.Invoke(file, codec, metadata);
        foreach (HeifProblem problem in file.Heif.Problems)
        {
            metadata.WarningList.Add(problem.Id, problem.Message, problem.Offset);
        }

        return metadata;

        static Chromaticity Xy(ushort x, ushort y) => new(x * 0.00002, y * 0.00002);
    }

    /// <summary>
    /// Reads the Exif and XMP items that describe a sequence's primary image item, as <see cref="HeifImage"/> finds a still's.
    /// </summary>
    internal static void ReadSequenceItems(HeifFile heif, RasterMetadata metadata, EgamiInput input, string exifDamaged, string xmpDamaged)
    {
        List<HeifItem> exif = [], xmp = [];
        foreach (HeifItem item in heif.Items)
        {
            if (Array.IndexOf(item.ReferencesOf(HeifImage.Cdsc), heif.PrimaryItemId) < 0)
            {
                continue;
            }

            if (item.Type == HeifImage.Exif)
            {
                exif.Add(item);
            }
            else if (item.Type == IsoTypes.Mime && item.ContentType == "application/rdf+xml")
            {
                xmp.Add(item);
            }
        }

        ReadItems(heif, exif, xmp, metadata, input, exifDamaged, xmpDamaged);
    }

    private static void ReadItems(HeifFile heif, List<HeifItem> exif, List<HeifItem> xmp, RasterMetadata metadata, EgamiInput input, string exifDamaged,
        string xmpDamaged)
    {
        foreach (HeifItem item in exif)
        {
            // Checked before the item's extents are joined; the block itself starts after the item's 4-byte offset.
            input.Limits.CheckMetadataBytes(heif.DataLength(item) - 4);
            ReadOnlySpan<byte> data = heif.ItemData(item, input.Limits).Span;
            // An Exif item starts with the offset of the TIFF header after its own 4 bytes.
            if (data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) <= (uint)(data.Length - 4))
            {
                int offset = 4 + (int)BinaryPrimitives.ReadUInt32BigEndian(data);
                metadata.Exif = Jpeg.JpegSegmentReader.ParseExif(data[offset..], input.Limits.MaxMetadataBytes, metadata.WarningList);
                break;
            }

            metadata.WarningList.Add(exifDamaged, "An Exif item's TIFF header offset points past its end; the item is skipped.");
        }

        foreach (HeifItem item in xmp)
        {
            if (Packet(heif, item, input, out string? problem) is byte[] packet)
            {
                metadata.Xmp = packet;
                break;
            }

            metadata.WarningList.Add(xmpDamaged, $"An XMP item cannot be read ({problem}); it is skipped.");
        }
    }

    /// <summary>
    /// Gets a mime item's data, inflated when its content_encoding (ISO/IEC 14496-12 section 8.11.6) says it is compressed with
    /// deflate, gzip or br; or null, with why, when it cannot be. The data as stored and as inflated are each held to
    /// <see cref="SafetyLimits.MaxMetadataBytes"/>.
    /// </summary>
    private static byte[]? Packet(HeifFile heif, HeifItem item, EgamiInput input, out string? problem)
    {
        input.Limits.CheckMetadataBytes(heif.DataLength(item));
        byte[] data = heif.ItemData(item, input.Limits).ToArray();
        problem = null;
        string encoding = item.ContentEncoding?.Trim().ToLowerInvariant() ?? "identity";
        if (encoding == "identity")
        {
            return data;
        }

        MemoryStream source = new(data, writable: false);
        using Stream? inflater = encoding switch
        {
            // HTTP's deflate is a zlib stream (RFC 9110); some writers leave its header out.
            "deflate" => data is [byte method, byte flags, ..] && (method & 15) == 8 && ((method << 8) | flags) % 31 == 0
                ? new ZLibStream(source, CompressionMode.Decompress)
                : new DeflateStream(source, CompressionMode.Decompress),
            "gzip" or "x-gzip" => new GZipStream(source, CompressionMode.Decompress),
            "br" => new BrotliStream(source, CompressionMode.Decompress),
            _ => null,
        };
        if (inflater is null)
        {
            problem = "its content encoding is not deflate, gzip or br";
            return null;
        }

        try
        {
            MemoryStream packet = new();
            byte[] buffer = new byte[4096];
            for (int read; (read = inflater.Read(buffer)) > 0;)
            {
                input.Limits.CheckMetadataBytes(packet.Length + read);
                packet.Write(buffer, 0, read);
            }

            return packet.ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            problem = "its compressed data is damaged";
            return null;
        }
    }

    /// <summary>Reads part of an output row into <paramref name="destination"/> through the natural type.</summary>
    internal static void ReadRow<TPixel>(PixelRows rows, PixelLayoutInfo natural, int row, int column, Span<int> samples, Span<byte> packed, Span<TPixel> destination)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        bool direct = TPixel.Layout == natural;
        Span<byte> target = direct ? MemoryMarshal.AsBytes(destination) : packed;
        if (rows.Write is RowWriter write)
        {
            write(row, column, destination.Length, target);
            if (!direct)
            {
                Convert(natural, packed, destination);
            }

            return;
        }

        rows.Read(row, column, samples);
        if (rows.Depth > 8)
        {
            Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(target);
            for (int i = 0; i < samples.Length; i++)
            {
                words[i] = (ushort)samples[i];
            }
        }
        else
        {
            for (int i = 0; i < samples.Length; i++)
            {
                target[i] = (byte)samples[i];
            }
        }

        if (!direct)
        {
            Convert(natural, packed, destination);
        }
    }

    /// <summary>The streaming source: the image decoded (only the grid cells a Region needs), rows converted as they are read.</summary>
    private sealed class Rows(EgamiInput input, Prepared image) : RowSource
    {
        private bool _started;
        private bool _disposed;

        public override int StoredWidth => image.Width;

        public override int StoredHeight => image.Height;

        public override int NativeScale => 1;

        public override int MaxNativeScale => 1;

        public override PixelLayoutInfo Layout => image.Natural;

        public override RasterMetadata Metadata => image.Metadata;

        public override int? FrameCount => 1;

        public override RasterAccess Access => RasterAccess.Streamed;

        public override long WorkingBytes => image.WorkingBytes;

        public override TResult WithNaturalType<TResult>(INaturalTypeVisitor<TResult> visitor) => image.Natural switch
        {
            _ when image.Natural == Gray8.Layout => visitor.Visit<Gray8>(),
            _ when image.Natural == GrayAlpha8.Layout => visitor.Visit<GrayAlpha8>(),
            _ when image.Natural == Rgb8.Layout => visitor.Visit<Rgb8>(),
            _ when image.Natural == Rgba8.Layout => visitor.Visit<Rgba8>(),
            _ when image.Natural == Gray16.Layout => visitor.Visit<Gray16>(),
            _ when image.Natural == GrayAlpha16.Layout => visitor.Visit<GrayAlpha16>(),
            _ when image.Natural == Rgb16.Layout => visitor.Visit<Rgb16>(),
            _ => visitor.Visit<Rgba16>(),
        };

        public override FrameMetadata? NextFrame()
        {
            if (_started)
            {
                return null;
            }

            _started = true;
            return new FrameMetadata();
        }

        public override void ReadRow<TPixel>(int y, int x, Span<TPixel> destination)
        {
            input.CancellationToken.ThrowIfCancellationRequested();
            int[] samples = new int[destination.Length * image.Rows.Channels];
            byte[] packed = new byte[destination.Length * image.Natural.BytesPerPixel];
            HeifImageReader.ReadRow(image.Rows, image.Natural, y, x, samples, packed, destination);
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                input.Dispose();
            }
        }
    }

    /// <summary>Where output rows come from: samples a pixel has, their depth (8 or 16), and how to read part of a row.</summary>
    internal sealed record PixelRows(int Channels, int Depth, RowReader Read)
    {
        /// <summary>Gets how to write part of a row straight into natural samples, when the source can.</summary>
        internal RowWriter? Write { get; init; }
    }

    /// <summary>What a read decodes: the output size, natural layout, rows, metadata and the bytes held.</summary>
    internal sealed record Prepared(int Width, int Height, PixelLayoutInfo Natural, PixelRows Rows, RasterMetadata Metadata, long WorkingBytes);

    /// <summary>Reads output row <paramref name="row"/> from column <paramref name="column"/> into <paramref name="samples"/> (as many pixels as fit).</summary>
    internal delegate void RowReader(int row, int column, Span<int> samples);

    /// <summary>Gets row <paramref name="y"/> of what Fill writes into.</summary>
    internal delegate Span<TPixel> RowTarget<TPixel>(int y)
        where TPixel : unmanaged, IPixelType<TPixel>;

    /// <summary>Writes <paramref name="width"/> pixels of output row <paramref name="row"/> from column <paramref name="column"/> into <paramref name="target"/> as natural samples.</summary>
    internal delegate void RowWriter(int row, int column, int width, Span<byte> target);
}

/// <summary>The diagnostic ids a format's HEIF image layer reports, written out so the catalog test finds them.</summary>
/// <param name="MatrixApproximated">The matrix is converted with the nearest one the reference decoder has.</param>
/// <param name="MatrixUnknown">The planes' matrix has no <see cref="YuvMatrix"/>.</param>
/// <param name="ExifDamaged">An Exif item's TIFF header offset points past its end.</param>
/// <param name="GainMapDropped">The gain map could not be read.</param>
/// <param name="XmpDamaged">An XMP item's data cannot be read: an unknown content encoding, or damaged compressed data.</param>
/// <param name="SequenceFirstFrame">A sequence's frames are not all key frames, so only the first loaded.</param>
/// <param name="FramesDropped">A damaged frame ended a sequence's lenient load.</param>
/// <param name="InterFrames">Why a sequence with inter frames gives its first frame only, as the end of a sentence.</param>
internal sealed record HeifDiagnosticIds(string MatrixApproximated, string MatrixUnknown, string ExifDamaged, string GainMapDropped,
    string XmpDamaged, string SequenceFirstFrame, string FramesDropped, string InterFrames);
