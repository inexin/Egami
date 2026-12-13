using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.JpegXr;

/// <summary>
/// Reads JPEG XR, written from ITU-T T.832 and Microsoft's jxrlib (BSD-2-Clause), and checked against jxrlib's decodes.
/// </summary>
internal sealed class JpegXrReader : IFormatReader, IMetadataReader, IRowFormatReader
{
    internal static readonly JpegXrReader Instance = new();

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
        PixelLayoutInfo layout = Layout(file.Container.PixelFormat);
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
            Orientation = file.Orientation,
            Access = RasterAccess.Streamed,
            WorkingBytes = file.WorkingBytes,
        };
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
        return Natural(file) switch
        {
            JpegXrNatural.Gray8 => Decode<Gray8>(input, file, options),
            JpegXrNatural.Gray16 => Decode<Gray16>(input, file, options),
            JpegXrNatural.Rgb8 => Decode<Rgb8>(input, file, options),
            JpegXrNatural.Rgba8 => Decode<Rgba8>(input, file, options),
            JpegXrNatural.Rgb16 => Decode<Rgb16>(input, file, options),
            _ => (Raster)Decode<Rgba16>(input, file, options),
        };
    }

    public RowReader Open(EgamiInput input, ReaderOptions options)
    {
        JpegXrFile file = JpegXrFile.Open(input, headersOnly: false);
        try
        {
            return Natural(file) switch
            {
                JpegXrNatural.Gray8 => new Rows<Gray8>(input, file, options),
                JpegXrNatural.Gray16 => new Rows<Gray16>(input, file, options),
                JpegXrNatural.Rgb8 => new Rows<Rgb8>(input, file, options),
                JpegXrNatural.Rgba8 => new Rows<Rgba8>(input, file, options),
                JpegXrNatural.Rgb16 => new Rows<Rgb16>(input, file, options),
                _ => new Rows<Rgba16>(input, file, options),
            };
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // What the image decodes to, or an exception that says why it does not.
    private static JpegXrNatural Natural(JpegXrFile file)
    {
        JpegXrPixelFormat format = file.Container.PixelFormat;
        if (format.Natural is not { } natural)
        {
            throw new UnsupportedFormatException($"JPEG XR images in the {format.Name} pixel format cannot be decoded yet.");
        }

        bool gray = natural is JpegXrNatural.Gray8 or JpegXrNatural.Gray16;
        JpegXrOutputDepth depth = natural is JpegXrNatural.Gray8 or JpegXrNatural.Rgb8 or JpegXrNatural.Rgba8 ? JpegXrOutputDepth.Bd8 : JpegXrOutputDepth.Bd16;
        Check(file, file.Header, gray ? JpegXrOutputColor.YOnly : JpegXrOutputColor.Rgb, depth, format);
        if (file.Alpha is { } alpha)
        {
            Check(file, alpha, JpegXrOutputColor.YOnly, depth, format);
            if (alpha.Width != file.Header.Width || alpha.Height != file.Header.Height)
            {
                throw file.Corrupt("The alpha image is not the size of the image.");
            }
        }

        return natural;
    }

    private static void Check(JpegXrFile file, JpegXrImageHeader header, JpegXrOutputColor color, JpegXrOutputDepth depth, JpegXrPixelFormat format)
    {
        if (header.SubVersion == 0)
        {
            throw new UnsupportedFormatException($"This {format.Name} image is in HD Photo's form from before T.832, which cannot be decoded yet.");
        }

        if (header.Frequency)
        {
            throw new UnsupportedFormatException($"This {format.Name} image is in frequency order, which cannot be decoded yet.");
        }

        if (header.OutputColor != color || header.Depth != depth
            || header.Primary.Color is not (JpegXrInternalColor.YOnly or JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422 or JpegXrInternalColor.Yuv444))
        {
            throw file.Corrupt($"The codestream does not hold the {format.Name} pixels the file says it does.");
        }
    }

    private static PixelLayoutInfo Layout(JpegXrPixelFormat format)
    {
        bool alpha = format.HasAlpha;
        bool wide = format.Bits > 8;
        if (format.Natural is { } natural)
        {
            return natural switch
            {
                JpegXrNatural.Gray8 => Gray8.Layout,
                JpegXrNatural.Gray16 => Gray16.Layout,
                JpegXrNatural.Rgb8 => Rgb8.Layout,
                JpegXrNatural.Rgba8 => Rgba8.Layout,
                JpegXrNatural.Rgb16 => Rgb16.Layout,
                _ => Rgba16.Layout,
            };
        }

        // The nearest type to a format that is not decoded yet.
        if (format.Numeric != JpegXrNumeric.Unsigned)
        {
            return format.Family == JpegXrFamily.Gray ? GrayF32.Layout : alpha ? RgbaF32.Layout : RgbF32.Layout;
        }

        return format.Family switch
        {
            JpegXrFamily.Gray => wide ? Gray16.Layout : Gray8.Layout,
            JpegXrFamily.Cmyk => wide ? Cmyk16.Layout : Cmyk8.Layout,
            _ when alpha => wide ? Rgba16.Layout : Rgba8.Layout,
            _ => wide ? Rgb16.Layout : Rgb8.Layout,
        };
    }

    private static Raster<TPixel> Decode<TPixel>(EgamiInput input, JpegXrFile file, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        JpegXrNatural natural = Natural(file);
        JpegXrImageHeader header = file.Header;
        PixelLayoutInfo layout = Layout(file.Container.PixelFormat);
        input.CheckFrameSize(header.Width, header.Height);
        input.CheckMemory(file.WorkingBytes + ((long)header.Width * header.Height * layout.BytesPerPixel));
        Raster<TPixel> raster = input.CreateRaster<TPixel>(header.Width, header.Height);
        byte[]? buffer = null;
        try
        {
            using JpegXrDecoder decoder = file.CreateDecoder(natural);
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
            case JpegXrNatural.Rgb8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb8>(source), target); break;
            case JpegXrNatural.Rgba8: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba8>(source), target); break;
            case JpegXrNatural.Rgb16: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgb16>(source), target); break;
            default: PixelConvert.Convert(MemoryMarshal.Cast<byte, Rgba16>(source), target); break;
        }
    }

    private sealed class Rows<TNatural> : RowReader<TNatural>
        where TNatural : unmanaged, IPixelType<TNatural>
    {
        private readonly EgamiInput _input;
        private readonly ReaderOptions _options;
        private readonly JpegXrFile _file;
        private readonly JpegXrDecoder _decoder;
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
            input.CheckFrameSize(header.Width, header.Height);
            input.CheckMemory(file.WorkingBytes);
            file.Describe(_metadata, options);
            _row = new TNatural[header.Width];
            _decoder = file.CreateDecoder(Natural(file));
        }

        public override int Width => _file.Header.Width;

        public override int Height => _file.Header.Height;

        public override RasterMetadata Metadata => _metadata;

        public override long WorkingBytes => _file.WorkingBytes;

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
                    _decoder.ReadRow(y, MemoryMarshal.AsBytes(_row.AsSpan()), _input.CancellationToken);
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

            ReadOnlySpan<TNatural> source = _row.AsSpan(x, destination.Length);
            PixelConvert.Convert(source, destination);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _decoder.Dispose();
                _file.Dispose();
            }

            base.Dispose(disposing);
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

        public bool HasMetadata => Container.Ifd.Entries.Keys.Any(tag => !JpegXrContainer.IsLayout(tag));

        public long WorkingBytes => _length + JpegXrDecoder.WorkingBytes(Header) + (Alpha is null ? 0 : JpegXrDecoder.WorkingBytes(Alpha));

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

        public JpegXrDecoder CreateDecoder(JpegXrNatural natural)
        {
            byte[] data = _data!;
            bool premultiplied = Container.PixelFormat.Premultiplied || Header.Premultiplied;
            JpegXrDecoder? alpha = Alpha is not null && natural is JpegXrNatural.Rgba8 or JpegXrNatural.Rgba16
                ? new JpegXrDecoder(data, _length, Alpha, natural == JpegXrNatural.Rgba8 ? JpegXrNatural.Gray8 : JpegXrNatural.Gray16, false, null)
                : null;
            return new JpegXrDecoder(data, _length, Header, natural, premultiplied, alpha);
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
            metadata.SetOrientation(Orientation);
            if (options.ReadMetadata)
            {
                ReadTags(metadata);
            }
        }

        private void ReadTags(RasterMetadata metadata)
        {
            TiffFile file = Container.File;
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
            foreach (TiffEntry entry in Container.Ifd.Entries.Values.OrderBy(e => e.Tag))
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
