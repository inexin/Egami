using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Formats.Jpeg2000;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.JpegXr;

/// <summary>
/// Reads JPEG XR, written from ITU-T T.832 and Microsoft's jxrlib (BSD-2-Clause), and checked against jxrlib's decodes.
/// </summary>
internal sealed class JpegXrReader : IFormatReader, IMetadataReader, IRowSourceReader, INativeScaling, ISampleFormatReader
{
    internal static readonly JpegXrReader Instance = new();

    // A quarter size image comes from the DC and lowpass bands, a sixteenth from the DC band alone.
    public int MaxNativeScale => 16;

    public int NativeScaleStep => 4;

    public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
    {
        using JpegXrFile file = JpegXrFile.Open(input, headersOnly: true);
        RasterMetadata metadata = new();
        file.Describe(metadata, options);
        return metadata;
    }

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        using JpegXrFile file = JpegXrFile.Open(input, headersOnly: true);
        JpegXrImageHeader header = file.Header;
        PixelLayoutInfo layout = Layout(file.Container.PixelFormat, Mode(options));
        return new RasterInfo
        {
            Format = JpegXrFormat.Info,
            Width = header.Width,
            Height = header.Height,
            Layout = layout,
            FrameCount = 1,
            ImageCount = 1,
            HasMetadata = file.HasMetadata,
            EstimatedBytes = (long)header.Width * header.Height * layout.BytesPerPixel,
            Orientation = options.ReadMetadata ? file.ShownOrientation : file.Orientation,
            Access = RasterAccess.Streamed,
            WorkingBytes = file.WorkingBytes,
        };
    }

    public SampleImage ReadSamples(EgamiInput input, ReaderOptions options)
    {
        using JpegXrFile file = JpegXrFile.Open(input, headersOnly: false);
        JpegXrPixelFormat format = file.Container.PixelFormat;
        Validate(file);
        if (format.Numeric is not (JpegXrNumeric.Unsigned or JpegXrNumeric.Fixed) || format is { Numeric: JpegXrNumeric.Fixed, Bits: 32 })
        {
            throw new NotSupportedException($"JPEG XR images in the {format.Name} pixel format have floating-point or 32-bit samples; load them with Raster.Load.");
        }

        JpegXrImageHeader header = file.Header;
        int width = header.Width;
        int height = header.Height;
        bool hasAlpha = format.HasAlpha && (header.Alpha is not null || file.Alpha is not null);
        int colors = JpegXrDecoder.ColorChannels(header);
        int count = colors + (hasAlpha ? 1 : 0);

        // The decoder is held beside the samples, so the two count together.
        input.CheckFrameSize(width, height);
        input.CheckMemory(file.WorkingBytes + ((long)width * height * count * sizeof(int)));
        int[] samples = SampleImage.Allocate(input, width, height, count);
        SampleComponent[] components = new SampleComponent[count];
        for (int c = 0; c < count; c++)
        {
            int bits = format.Depth == JpegXrOutputDepth.Bd565 ? (c == 1 ? 6 : 5) : format.Bits;
            components[c] = new SampleComponent(bits, format.Numeric == JpegXrNumeric.Fixed);
        }

        int[] row = ArrayPool<int>.Shared.Rent((colors + 1) * width);
        try
        {
            // The pixels asked of the decoder do not matter: only its samples are read.
            using JpegXrDecoder decoder = file.CreateDecoder(JpegXrNatural.Gray8, raw: true, JpegXrView.Full(header) with { Bands = Bands(options) }, options);
            for (int y = 0; y < height; y++)
            {
                decoder.ReadValues(y, row.AsSpan(0, (colors + 1) * width), input.CancellationToken);
                for (int c = 0; c < count; c++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        samples[(((y * width) + x) * count) + c] = row[(c * width) + x];
                    }
                }
            }

            RasterMetadata metadata = new();
            file.Describe(metadata, options);
            metadata.FormatName = JpegXrFormat.Info.Name;
            if (decoder.Truncated)
            {
                Truncated(input, options);
                input.Warn(metadata, "JpegXr.Truncated", TruncatedMessage);
            }

            SampleColor color = format.Family switch
            {
                JpegXrFamily.Gray => SampleColor.Gray,
                JpegXrFamily.Rgb => SampleColor.Rgb,
                JpegXrFamily.Ycc => SampleColor.YCbCr,
                _ => SampleColor.Unknown,
            };
            return new SampleImage(width, height, components, color, samples, metadata);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            throw file.Corrupt(e.Message);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(row);
        }
    }

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using JpegXrFile file = JpegXrFile.Open(input, headersOnly: false);
        return Decode<TPixel>(input, file, options);
    }

    public Raster Read(EgamiInput input, ReaderOptions options)
    {
        using JpegXrFile file = JpegXrFile.Open(input, headersOnly: false);
        return Natural(file, Mode(options)) switch
        {
            JpegXrNatural.Gray8 => Decode<Gray8>(input, file, options),
            JpegXrNatural.Gray16 => Decode<Gray16>(input, file, options),
            JpegXrNatural.GrayF32 => Decode<GrayF32>(input, file, options),
            JpegXrNatural.Bgr555 => Decode<Bgr555>(input, file, options),
            JpegXrNatural.Bgr565 => Decode<Bgr565>(input, file, options),
            JpegXrNatural.Rgb10A2 => Decode<Rgb10A2>(input, file, options),
            JpegXrNatural.Rgb8 => Decode<Rgb8>(input, file, options),
            JpegXrNatural.Rgba8 => Decode<Rgba8>(input, file, options),
            JpegXrNatural.Rgb16 => Decode<Rgb16>(input, file, options),
            JpegXrNatural.Rgba16 => Decode<Rgba16>(input, file, options),
            JpegXrNatural.RgbaF16 => Decode<RgbaF16>(input, file, options),
            JpegXrNatural.RgbF32 => Decode<RgbF32>(input, file, options),
            JpegXrNatural.RgbaF32 => Decode<RgbaF32>(input, file, options),
            JpegXrNatural.Cmyk8 => Decode<Cmyk8>(input, file, options),
            _ => (Raster)Decode<Cmyk16>(input, file, options),
        };
    }

    public RowSource Open(EgamiInput input, ReaderOptions options)
    {
        JpegXrFile? file = null;
        try
        {
            file = JpegXrFile.Open(input, headersOnly: false);
            return Natural(file, Mode(options)) switch
            {
                JpegXrNatural.Gray8 => new Rows<Gray8>(input, file, options),
                JpegXrNatural.Gray16 => new Rows<Gray16>(input, file, options),
                JpegXrNatural.GrayF32 => new Rows<GrayF32>(input, file, options),
                JpegXrNatural.Bgr555 => new Rows<Bgr555>(input, file, options),
                JpegXrNatural.Bgr565 => new Rows<Bgr565>(input, file, options),
                JpegXrNatural.Rgb10A2 => new Rows<Rgb10A2>(input, file, options),
                JpegXrNatural.Rgb8 => new Rows<Rgb8>(input, file, options),
                JpegXrNatural.Rgba8 => new Rows<Rgba8>(input, file, options),
                JpegXrNatural.Rgb16 => new Rows<Rgb16>(input, file, options),
                JpegXrNatural.Rgba16 => new Rows<Rgba16>(input, file, options),
                JpegXrNatural.RgbaF16 => new Rows<RgbaF16>(input, file, options),
                JpegXrNatural.RgbF32 => new Rows<RgbF32>(input, file, options),
                JpegXrNatural.RgbaF32 => new Rows<RgbaF32>(input, file, options),
                JpegXrNatural.Cmyk8 => new Rows<Cmyk8>(input, file, options),
                _ => new Rows<Cmyk16>(input, file, options),
            };
        }
        catch
        {
            file?.Dispose();
            input.Dispose();
            throw;
        }
    }

    private static JpegXrComponents Mode(ReaderOptions options) => options is JpegXrReaderOptions xr ? xr.Components : JpegXrComponents.Color;

    private static JpegXrBands Bands(ReaderOptions options) => options is JpegXrReaderOptions xr ? xr.Bands : JpegXrBands.All;

    // What the image decodes to, or an exception that says why it does not.
    private static JpegXrNatural Natural(JpegXrFile file, JpegXrComponents mode)
    {
        Validate(file);
        JpegXrPixelFormat format = file.Container.PixelFormat;
        return Natural(format, mode)
            ?? throw new NotSupportedException($"A {format.Name} image has more channels than a pixel holds; load its stored samples with SampleImage.Load.");
    }

    // The pixels of a format, or null when its channels as stored fit no pixel type.
    private static JpegXrNatural? Natural(JpegXrPixelFormat format, JpegXrComponents mode)
    {
        bool alpha = format.HasAlpha;
        bool wide = format.Bits > 8;
        if (format.Family is JpegXrFamily.Cmyk or JpegXrFamily.Channels)
        {
            if (format.Family == JpegXrFamily.Channels && format.Channels == 3)
            {
                return alpha ? (wide ? JpegXrNatural.Rgba16 : JpegXrNatural.Rgba8) : wide ? JpegXrNatural.Rgb16 : JpegXrNatural.Rgb8;
            }

            if (mode == JpegXrComponents.Raw && (alpha || format.Channels > 4))
            {
                return null;
            }

            return wide ? JpegXrNatural.Cmyk16 : JpegXrNatural.Cmyk8;
        }

        if (format.Family == JpegXrFamily.Gray)
        {
            return format.Numeric != JpegXrNumeric.Unsigned ? JpegXrNatural.GrayF32 : wide ? JpegXrNatural.Gray16 : JpegXrNatural.Gray8;
        }

        return format.Numeric switch
        {
            JpegXrNumeric.Half => JpegXrNatural.RgbaF16,
            JpegXrNumeric.Fixed or JpegXrNumeric.Float or JpegXrNumeric.Rgbe => alpha ? JpegXrNatural.RgbaF32 : JpegXrNatural.RgbF32,
            _ => format.Depth switch
            {
                JpegXrOutputDepth.Bd5 => JpegXrNatural.Bgr555,
                JpegXrOutputDepth.Bd565 => JpegXrNatural.Bgr565,
                JpegXrOutputDepth.Bd10 when format.Family == JpegXrFamily.Rgb => JpegXrNatural.Rgb10A2,
                _ => alpha ? (wide ? JpegXrNatural.Rgba16 : JpegXrNatural.Rgba8) : wide ? JpegXrNatural.Rgb16 : JpegXrNatural.Rgb8,
            },
        };
    }

    // Checks that the codestreams hold what the file's pixel format says.
    private static void Validate(JpegXrFile file)
    {
        JpegXrPixelFormat format = file.Container.PixelFormat;
        JpegXrImageHeader header = file.Header;
        Check(file, header, format.OutputColor, format);
        bool fits = header.OutputColor switch
        {
            JpegXrOutputColor.YOnly => header.Primary.Color == JpegXrInternalColor.YOnly,
            JpegXrOutputColor.Cmyk or JpegXrOutputColor.CmykDirect => header.Primary.Color == JpegXrInternalColor.YuvK,
            JpegXrOutputColor.NComponent => header.Primary.Color == JpegXrInternalColor.NComponent && header.Primary.Channels == format.Channels,
            _ => header.Primary.Color is JpegXrInternalColor.YOnly or JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422 or JpegXrInternalColor.Yuv444,
        };
        if (!fits)
        {
            throw file.Corrupt($"The codestream does not hold the {format.Name} pixels the file says it does.");
        }

        if (file.Alpha is { } alpha)
        {
            Check(file, alpha, JpegXrOutputColor.YOnly, format);
            if (alpha.Primary.Color != JpegXrInternalColor.YOnly || alpha.Width != header.Width || alpha.Height != header.Height)
            {
                throw file.Corrupt("The alpha image is not a gray image of the image's size.");
            }
        }
    }

    private static void Check(JpegXrFile file, JpegXrImageHeader header, JpegXrOutputColor color, JpegXrPixelFormat format)
    {
        bool depth = header.Depth == format.Depth
            || (format.Depth == JpegXrOutputDepth.Bd1White1 && header.Depth == JpegXrOutputDepth.Bd1Black1);
        if (header.OutputColor != color || !depth)
        {
            throw file.Corrupt($"The codestream does not hold the {format.Name} pixels the file says it does.");
        }
    }

    private static PixelLayoutInfo Layout(JpegXrPixelFormat format, JpegXrComponents mode) => Natural(format, mode) switch
    {
        JpegXrNatural.Gray8 => Gray8.Layout,
        JpegXrNatural.Gray16 => Gray16.Layout,
        JpegXrNatural.GrayF32 => GrayF32.Layout,
        JpegXrNatural.Bgr555 => Bgr555.Layout,
        JpegXrNatural.Bgr565 => Bgr565.Layout,
        JpegXrNatural.Rgb10A2 => Rgb10A2.Layout,
        JpegXrNatural.Rgb8 => Rgb8.Layout,
        JpegXrNatural.Rgba8 => Rgba8.Layout,
        JpegXrNatural.Rgb16 => Rgb16.Layout,
        JpegXrNatural.Rgba16 => Rgba16.Layout,
        JpegXrNatural.RgbaF16 => RgbaF16.Layout,
        JpegXrNatural.RgbF32 => RgbF32.Layout,
        JpegXrNatural.RgbaF32 => RgbaF32.Layout,
        JpegXrNatural.Cmyk8 => Cmyk8.Layout,
        JpegXrNatural.Cmyk16 => Cmyk16.Layout,

        // Channels no pixel holds: the nearest type, for Identify.
        _ => format.Bits > 8 ? Cmyk16.Layout : Cmyk8.Layout,
    };

    private static Raster<TPixel> Decode<TPixel>(EgamiInput input, JpegXrFile file, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        JpegXrComponents mode = Mode(options);
        JpegXrNatural natural = Natural(file, mode);
        JpegXrImageHeader header = file.Header;
        PixelLayoutInfo layout = Layout(file.Container.PixelFormat, mode);
        input.CheckFrameSize(header.Width, header.Height);
        input.CheckMemory(file.WorkingBytes + ((long)header.Width * header.Height * layout.BytesPerPixel));
        Raster<TPixel> raster = input.CreateRaster<TPixel>(header.Width, header.Height);
        byte[]? buffer = null;
        try
        {
            using JpegXrDecoder decoder = file.CreateDecoder(natural, mode == JpegXrComponents.Raw, JpegXrView.Full(header) with { Bands = Bands(options) }, options);
            bool direct = TPixel.Layout == layout;
            int bytes = header.Width * layout.BytesPerPixel;
            buffer = direct ? null : ArrayPool<byte>.Shared.Rent(bytes);
            for (int y = 0; y < header.Height; y++)
            {
                if (direct)
                {
                    decoder.ReadRow(y, MemoryMarshal.AsBytes(raster.Row(y)), input.CancellationToken);
                    continue;
                }

                decoder.ReadRow(y, buffer.AsSpan(0, bytes), input.CancellationToken);
                Convert(natural, buffer.AsSpan(0, bytes), raster.Row(y));
            }

            file.Describe(raster.Metadata, options);
            if (decoder.Truncated)
            {
                Truncated(input, options);
                input.Warn(raster, "JpegXr.Truncated", TruncatedMessage);
            }

            return raster;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            raster.Dispose();
            throw file.Corrupt(e.Message);
        }
        catch
        {
            raster.Dispose();
            throw;
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private const string TruncatedMessage = "The JPEG XR codestream ends before its last macroblock.";

    // A truncated codestream fails a strict read; a lenient one keeps what was decoded.
    private static void Truncated(EgamiInput input, ReaderOptions options)
    {
        if (options.Recovery == RecoveryMode.Strict)
        {
            throw new CorruptDataException(input.FormatName, -1, TruncatedMessage) { IsTruncation = true };
        }
    }

    private static void Convert<TPixel>(JpegXrNatural natural, ReadOnlySpan<byte> source, Span<TPixel> target)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        switch (natural)
        {
            case JpegXrNatural.Gray8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray8>(source), target); break;
            case JpegXrNatural.Gray16: PixelConvert.Convert(MemoryMarshal.Cast<byte, Gray16>(source), target); break;
            case JpegXrNatural.GrayF32: PixelConvert.Convert(MemoryMarshal.Cast<byte, GrayF32>(source), target); break;
            case JpegXrNatural.Bgr555: PixelConvert.Convert(MemoryMarshal.Cast<byte, Bgr555>(source), target); break;
            case JpegXrNatural.Bgr565: PixelConvert.Convert(MemoryMarshal.Cast<byte, Bgr565>(source), target); break;
            case JpegXrNatural.Rgb10A2: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb10A2>(source), target); break;
            case JpegXrNatural.Rgb8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb8>(source), target); break;
            case JpegXrNatural.Rgba8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba8>(source), target); break;
            case JpegXrNatural.Rgb16: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb16>(source), target); break;
            case JpegXrNatural.Rgba16: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba16>(source), target); break;
            case JpegXrNatural.RgbaF16: PixelConvert.Convert(MemoryMarshal.Cast<byte, RgbaF16>(source), target); break;
            case JpegXrNatural.RgbF32: PixelConvert.Convert(MemoryMarshal.Cast<byte, RgbF32>(source), target); break;
            case JpegXrNatural.RgbaF32: PixelConvert.Convert(MemoryMarshal.Cast<byte, RgbaF32>(source), target); break;
            case JpegXrNatural.Cmyk8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Cmyk8>(source), target); break;
            default: PixelConvert.Convert(MemoryMarshal.Cast<byte, Cmyk16>(source), target); break;
        }
    }

    /// <summary>
    /// The rows of the plan's part of the image: only the tile columns it touches are decoded, from the tile row that holds its
    /// first macroblock, and at a quarter or a sixteenth size only the bands that size needs.
    /// </summary>
    private sealed class Rows<TNatural> : RowSource
        where TNatural : unmanaged, IPixelType<TNatural>
    {
        private readonly EgamiInput _input;
        private readonly ReaderOptions _options;
        private readonly JpegXrFile _file;
        private readonly JpegXrDecoder _decoder;
        private readonly JpegXrView _view;
        private readonly TNatural[] _row;
        private readonly RasterMetadata _metadata = new();
        private int _held = -1;
        private bool _started;
        private bool _warned;

        public Rows(EgamiInput input, JpegXrFile file, ReaderOptions options)
        {
            _input = input;
            _options = options;
            _file = file;
            JpegXrImageHeader header = file.Header;
            input.Limits.CheckDimensions(header.Width, header.Height);
            input.CheckMemory(file.WorkingBytes);
            file.Describe(_metadata, options);
            ReadPlan plan = ReadPlan.Create(header.Width, header.Height, options.Region, options.MinimumSize, 16, 4);
            _view = new JpegXrView(plan.NativeScale, Bands(options), plan.Region);
            _row = new TNatural[plan.Region.Width];
            _decoder = file.CreateDecoder(Natural(file, Mode(options)), Mode(options) == JpegXrComponents.Raw, _view, options);
        }

        public override int StoredWidth => _file.Header.Width;

        public override int StoredHeight => _file.Header.Height;

        public override int NativeScale => _view.Scale;

        public override int MaxNativeScale => 16;

        public override int NativeScaleStep => 4;

        public override PixelLayoutInfo Layout => TNatural.Layout;

        public override RasterMetadata Metadata => _metadata;

        public override int? FrameCount => 1;

        public override RasterAccess Access => RasterAccess.Streamed;

        public override long WorkingBytes => _file.WorkingBytes;

        public override long DecodedPixels(Rect region) => Math.Min((long)StoredWidth * StoredHeight, _decoder.ParsedPixels);

        public override TResult WithNaturalType<TResult>(INaturalTypeVisitor<TResult> visitor) => visitor.Visit<TNatural>();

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
            if (y != _held)
            {
                try
                {
                    _decoder.ReadRow(y - _view.Window.Y, MemoryMarshal.AsBytes(_row.AsSpan()), _input.CancellationToken);
                }
                catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
                {
                    throw _file.Corrupt(e.Message);
                }

                _held = y;
                if (_decoder.Truncated && !_warned)
                {
                    Truncated(_input, _options);
                    _input.Warn(_metadata, "JpegXr.Truncated", TruncatedMessage);
                    _warned = true;
                }
            }

            ReadOnlySpan<TNatural> source = _row.AsSpan(x - _view.Window.X, destination.Length);
            PixelConvert.Convert(source, destination);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _decoder.Dispose();
                _file.Dispose();
                _input.Dispose();
            }
        }
    }

    /// <summary>A file read into memory, with its container and codestream headers.</summary>
    private sealed class JpegXrFile : IDisposable
    {
        private readonly EgamiInput _input;
        private byte[]? _data;
        private readonly int _length;
        private readonly bool _pooled;

        private JpegXrFile(EgamiInput input, byte[] data, int length, bool pooled)
        {
            _input = input;
            _data = data;
            _length = length;
            _pooled = pooled;
        }

        public JpegXrContainer Container { get; private set; } = null!;

        public JpegXrImageHeader Header { get; private set; } = null!;

        /// <summary>Gets the headers of the separate alpha codestream, or null without one.</summary>
        public JpegXrImageHeader? Alpha { get; private set; }

        public ImageOrientation Orientation => JpegXrContainer.Orientation(Container.Transform ?? Header.Orientation);

        /// <summary>Gets the orientation a load that reads metadata reports: an orientation tag of the IFD stands when nothing else turns the image.</summary>
        public ImageOrientation ShownOrientation
        {
            get
            {
                if (Container.Transform is not null || Orientation != ImageOrientation.Normal || Container.Ifd is not { } ifd
                    || !ifd.TryGet(ExifKey.Orientation.Tag, out TiffEntry entry) || entry.ValueAt < 0 || entry.Type > 12)
                {
                    return Orientation;
                }

                ExifData exif = new();
                exif.Set(ExifKey.Orientation, (ExifType)entry.Type, Container.File!.LittleEndianBytes(entry));
                return exif.Orientation;
            }
        }

        public bool HasMetadata => Container.Boxes is { } boxes
            ? !boxes.Xmp.IsEmpty || !boxes.Icc.IsEmpty || boxes.Capture is not null || boxes.Display is not null
            : Container.Ifd!.Entries.Keys.Any(tag => !JpegXrContainer.IsLayout(tag));

        public long WorkingBytes => _length + JpegXrDecoder.WorkingBytes(Header, _input.Context.MaxParallelism)
            + (Alpha is null ? 0 : JpegXrDecoder.WorkingBytes(Alpha, _input.Context.MaxParallelism));

        public static JpegXrFile Open(EgamiInput input, bool headersOnly)
        {
            (byte[] data, int length, bool pooled) = InputBytes.ReadAll(input);
            JpegXrFile file = new(input, data, length, pooled);
            try
            {
                file.Container = JpegXrContainer.Parse(data, length, input);
                file.Header = JpegXrImageHeader.Read(data, file.Container.ImageOffset, length, headersOnly);
                if (file.Container.AlphaOffset != 0 && file.Header.Alpha is null)
                {
                    file.Alpha = JpegXrImageHeader.Read(data, file.Container.AlphaOffset, length, headersOnly);
                }

                if (file.Container.Boxes is { } boxes)
                {
                    bool alpha = file.Alpha is not null || file.Header.Alpha is not null;
                    bool premultiplied = file.Header.Premultiplied || (boxes.Channels?.Any(channel => channel.Type == 2) ?? false);
                    file.Container.PixelFormat = JpegXrPixelFormat.For(file.Header, alpha, premultiplied)
                        ?? throw new UnsupportedFormatException("No JPEG XR pixel format describes the image in this JPX file.");
                }

                return file;
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                file.Dispose();
                throw file.Corrupt(e.Message, e is EndOfStreamException);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        public CorruptDataException Corrupt(string problem, bool truncated = false) =>
            truncated ? new CorruptDataException(_input.FormatName, -1, problem) { IsTruncation = true } : _input.Corrupt(-1, problem);

        public JpegXrDecoder CreateDecoder(JpegXrNatural natural, bool raw, JpegXrView view, ReaderOptions options)
        {
            int parallelism = _input.Context.MaxParallelism;
            bool force = options is JpegXrReaderOptions { ForcePipeline: true };
            byte[] data = _data!;
            JpegXrPixelFormat format = Container.PixelFormat;
            bool premultiplied = !raw && (format.Premultiplied || Header.Premultiplied);
            JpegXrDecoder? alpha = Alpha is not null && format.HasAlpha
                ? new JpegXrDecoder(data, _length, Alpha, JpegXrNatural.Gray8, false, false, raw, null, view, parallelism, force)
                : null;
            return new JpegXrDecoder(data, _length, Header, natural, format.HasAlpha, premultiplied, raw, alpha, view, parallelism, force);
        }

        public void Describe(RasterMetadata metadata, ReaderOptions options)
        {
            JpegXrPixelFormat format = Container.PixelFormat;
            metadata.FormatDetails = new JpegXrDetails
            {
                PixelFormat = format.Name,
                PixelFormatId = format.Id,
                BitDepth = format.Bits,
                IsHdr = format.Numeric != JpegXrNumeric.Unsigned,
                ColorCoding = Header.Primary.Color,
                Overlap = Header.Overlap,
                Bands = (JpegXrBands)Header.Primary.Bands,
                TileColumns = Header.TileColumns.Length,
                TileRows = Header.TileRows.Length,
                IsFrequencyOrder = Header.Frequency,
                AlphaStorage = Header.Alpha is not null ? JpegXrAlphaStorage.Interleaved : Alpha is not null ? JpegXrAlphaStorage.Separate : JpegXrAlphaStorage.None,
                IsPremultiplied = format.Premultiplied || Header.Premultiplied,
            };
            if (format.Numeric != JpegXrNumeric.Unsigned)
            {
                metadata.ColorSpace = ColorSpaceHint.Linear;
            }

            if (options.ReadMetadata)
            {
                ReadTags(metadata);
                ReadColorInfo(metadata, Mode(options) == JpegXrComponents.Raw);
            }

            // Set after the tags, whose EXIF is a block of its own. The container's rotation wins over an orientation tag
            // among them; when the container gives none, such a tag stands.
            if (Container.Transform is not null || Orientation != ImageOrientation.Normal || metadata.Exif?.TryGet(ExifKey.Orientation, out _) != true)
            {
                metadata.SetOrientation(Orientation);
            }
        }

        private void ReadBoxes(RasterMetadata metadata, Jp2File boxes)
        {
            _input.CheckMetadataBytes((long)boxes.Icc.Length + boxes.Xmp.Length);
            if (boxes.ColorMethod is 2 or 3)
            {
                metadata.IccProfile = boxes.Icc.ToArray();
            }

            if (!boxes.Xmp.IsEmpty)
            {
                metadata.Xmp = boxes.Xmp.ToArray();
            }

            if ((boxes.Display ?? boxes.Capture) is (double down, double across))
            {
                metadata.Resolution = new Resolution(across, down, ResolutionUnit.PerMeter);
            }
        }

        /// <summary>
        /// Reads PTM_COLOR_INFO (T.832 A.7.21): the H.273 code points of the color, which leave the samples as they are. An ICC
        /// profile says more and takes their place, and A.7.21 rules the tag out for the other color formats and depths.
        /// </summary>
        private void ReadColorInfo(RasterMetadata metadata, bool raw)
        {
            if (!metadata.IccProfile.IsEmpty || Container.Ifd is not { } ifd || !ifd.TryGet(JpegXrContainer.TagColorInfo, out TiffEntry entry)
                || entry.ValueAt < 0 || entry.ByteCount != 4
                || Header.OutputColor is JpegXrOutputColor.Cmyk or JpegXrOutputColor.CmykDirect or JpegXrOutputColor.NComponent or JpegXrOutputColor.Rgbe
                || Header.Depth is not (JpegXrOutputDepth.Bd8 or JpegXrOutputDepth.Bd10 or JpegXrOutputDepth.Bd16 or JpegXrOutputDepth.Bd16S))
            {
                return;
            }

            ReadOnlySpan<byte> codes = Container.File!.LittleEndianBytes(entry);
            bool fullRange = (codes[3] & 1) != 0;
            bool ycc = Header.OutputColor is JpegXrOutputColor.Yuv420 or JpegXrOutputColor.Yuv422 or JpegXrOutputColor.Yuv444;

            // The raster of a YCC file is RGB unless its stored components were asked for.
            metadata.CodePoints = ycc && raw
                ? new Colors.ColorCodePoints(codes[0], codes[1], codes[2], fullRange)
                : new Colors.ColorCodePoints(codes[0], codes[1], 0, ycc || fullRange);
        }

        private void ReadTags(RasterMetadata metadata)
        {
            if (Container.Boxes is { } boxes)
            {
                ReadBoxes(metadata, boxes);
                return;
            }

            TiffFile file = Container.File!;
            double horizontal = Container.HorizontalResolution;
            double vertical = Container.VerticalResolution;
            if (horizontal > 0 && vertical > 0)
            {
                metadata.Resolution = new Resolution(horizontal, vertical, ResolutionUnit.PerInch);
            }

            long kept = 0;
            ExifData exif = new();
            bool any = false;
            ReadOnlyMemory<byte> photoshop = default;
            foreach (TiffEntry entry in Container.Ifd!.Entries.Values.OrderBy(e => e.Tag))
            {
                if (entry.ValueAt < 0 || entry.Type > 12 || JpegXrContainer.IsLayout(entry.Tag) || entry.Tag is TiffTags.ExifIfd or TiffTags.GpsIfd)
                {
                    continue;
                }

                kept += entry.ByteCount;
                _input.CheckMetadataBytes(kept);
                switch (entry.Tag)
                {
                    case TiffTags.IccProfile:
                        metadata.IccProfile = file.LittleEndianBytes(entry);
                        break;
                    case TiffTags.Xmp:
                        metadata.Xmp = file.LittleEndianBytes(entry);
                        break;
                    case TiffTags.Iptc:
                        metadata.SetIptcSource(file.LittleEndianBytes(entry), _input.Limits.MaxMetadataBytes);
                        break;
                    case TiffTags.Photoshop:
                        photoshop = file.LittleEndianBytes(entry);
                        break;
                    default:
                        if (TiffExif.IsPrimary(entry.Tag))
                        {
                            exif.Set(new ExifKey((ushort)entry.Tag, ExifIfd.Primary), (ExifType)entry.Type, file.LittleEndianBytes(entry));
                            any = true;
                        }

                        break;
                }
            }

            any |= TiffExif.SubIfd(file, Container.Ifd, TiffTags.ExifIfd, ExifIfd.Exif, exif, ref kept, metadata);
            any |= TiffExif.SubIfd(file, Container.Ifd, TiffTags.GpsIfd, ExifIfd.Gps, exif, ref kept, metadata);
            if (any)
            {
                metadata.Exif = exif;
            }

            if (!metadata.HasIptc && !photoshop.IsEmpty)
            {
                ReadOnlyMemory<byte> iim = PhotoshopResources.FindIptc(photoshop, metadata.WarningList);
                if (!iim.IsEmpty)
                {
                    metadata.SetIptcSource(iim, _input.Limits.MaxMetadataBytes);
                }
            }
        }

        public void Dispose()
        {
            if (_data is { } data)
            {
                _data = null;
                if (_pooled)
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
        }
    }
}
