using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Video.Codecs;

// QuickTime's two lossless codecs that Egami writes, Animation ('rle ') and PNG, as V_QUICKTIME tracks with their own
// sample description. Frames of either decode through VideoCodecs.QuickTime.
internal sealed class QuickTimeEncoderCodec : VideoCodec
{
    private readonly string _type;
    private readonly string _name;

    private QuickTimeEncoderCodec(string type, string name)
    {
        _type = type;
        _name = name;
    }

    public static QuickTimeEncoderCodec Animation { get; } = new("rle ", "Animation");

    public static QuickTimeEncoderCodec Png { get; } = new("png ", "PNG");

    public override string Name => "QuickTime " + _name;

    public override string CodecId => CodecIds.QuickTimeVideo;

    public override bool CanEncode => true;

    public override bool CanDecode(TrackInfo track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return QuickTimeVideoCodec.Instance.CanDecode(track)
            && System.Text.Encoding.Latin1.GetString(track.CodecPrivate.Span.Slice(4, 4)) == _type;
    }

    public override IVideoDecoder CreateDecoder(VideoTrackInfo track, VideoDecoderOptions? options, MediaContext context) =>
        QuickTimeVideoCodec.Instance.CreateDecoder(track, options, context);

    public override IVideoEncoder CreateEncoder(VideoEncoderOptions options, MediaContext context)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(context);
        return new Encoder(_type, _name, options, context);
    }

    // The first frame settles the depth: 40 (8-bit gray), 32 (with alpha) or 24. Animation writes what changed since the
    // frame before, with a whole picture at every keyframe interval; a PNG frame is always whole.
    private sealed class Encoder : IVideoEncoder
    {
        private const int Gray = 40;

        private readonly string _type;
        private readonly string _name;
        private readonly VideoEncoderOptions _options;
        private readonly MediaContext _context;
        private readonly int _keyframeInterval;
        private readonly Queue<EncodedPacket> _ready = new();
        private readonly ArrayBufferWriter<byte> _chunk = new();
        private readonly MemoryStream _png = new();
        private byte[]? _current;
        private byte[]? _previous;
        private int _depth;
        private long _frames;
        private bool _disposed;

        public Encoder(string type, string name, VideoEncoderOptions options, MediaContext context)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(options.Width, 1, nameof(options));
            ArgumentOutOfRangeException.ThrowIfLessThan(options.Height, 1, nameof(options));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Width, ushort.MaxValue, nameof(options));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Height, ushort.MaxValue, nameof(options));
            if (options.FrameRate.Numerator <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), options.FrameRate, "The frame rate must be positive.");
            }

            _type = type;
            _name = name;
            _options = options;
            _context = context;
            double fps = (double)options.FrameRate.Numerator / options.FrameRate.Denominator;
            _keyframeInterval = options.KeyframeInterval ?? Math.Max(1, (int)Math.Ceiling(fps * 10));
            ArgumentOutOfRangeException.ThrowIfLessThan(_keyframeInterval, 1, nameof(options));
            _depth = options.ChromaFormat == ChromaFormat.Yuv400 ? Gray : 24;
            Track = Describe();
        }

        public VideoTrackInfo Track { get; private set; }

        public void Send(VideoFrame frame) => Send(frame, EncodeFrameOptions.Default);

        public void Send(VideoFrame frame, EncodeFrameOptions options)
        {
            ArgumentNullException.ThrowIfNull(frame);
            ArgumentNullException.ThrowIfNull(options);
            ObjectDisposedException.ThrowIf(_disposed, this);
            _options.CancellationToken.ThrowIfCancellationRequested();
            if (frame.Width != _options.Width || frame.Height != _options.Height)
            {
                throw new ArgumentException($"The frame is {frame.Width}x{frame.Height}; the encoder makes {_options.Width}x{_options.Height}.", nameof(frame));
            }

            if (frame.Planes is null && frame.Pixels is null)
            {
                throw new ArgumentException("The frame has neither planes nor pixels.", nameof(frame));
            }

            if (_frames == 0)
            {
                _depth = DepthOf(frame);
                Track = Describe();
                ReportIgnoredQuality();
            }

            bool keyframe = _type == "png " || _frames % _keyframeInterval == 0 || options.ForceKeyframe;
            ReadOnlySpan<byte> data;
            using (Raster? converted = frame.Pixels is null ? frame.Planes!.ToRaster<Rgba8>() : null)
            {
                Raster pixels = frame.Pixels ?? converted!;
                data = _type == "png " ? Png(pixels) : Animation(pixels, keyframe);
            }

            EncodedPacket packet = EncodedPacket.Rent(Track.Number, data.Length, frame.Timestamp.Rescale(Track.TimeBase));
            data.CopyTo(packet.GetWritableData().Span);
            if (_type == "rle ")
            {
                BinaryPrimitives.WriteUInt32BigEndian(packet.GetWritableData().Span, (uint)data.Length);
            }

            packet.IsKeyframe = keyframe;
            packet.Duration = new MediaTime(1, Track.TimeBase);
            _ready.Enqueue(packet);
            _frames++;
        }

        public void Flush()
        {
        }

        public bool TryReceive([NotNullWhen(true)] out EncodedPacket? packet) => _ready.TryDequeue(out packet);

        public void Dispose()
        {
            _disposed = true;
            while (_ready.TryDequeue(out EncodedPacket? packet))
            {
                packet.Dispose();
            }

            _png.Dispose();
        }

        private int DepthOf(VideoFrame frame)
        {
            if (_options.ChromaFormat == ChromaFormat.Yuv400)
            {
                return Gray;
            }

            if (frame.Pixels is { } pixels)
            {
                return pixels.Layout.ChannelOrder == PixelChannelOrder.Gray ? Gray : pixels.Layout.HasAlpha ? 32 : 24;
            }

            YuvRaster planes = frame.Planes!;
            return planes.HasAlpha ? 32 : planes.ChromaFormat == ChromaFormat.Yuv400 ? Gray : 24;
        }

        private void ReportIgnoredQuality()
        {
            if (_options.Quality is not null && _context.Egami.Diagnostics is not null)
            {
                using DiagnosticReporter reporter = _context.Egami.StartDiagnostics();
                reporter.Report(DiagnosticLevel.Warning, "QuickTime.QualityIgnored", $"QuickTime {_name} is lossless, so VideoEncoderOptions.Quality is ignored.");
            }
        }

        // The 86-byte image description QuickTime keeps in stsd.
        private VideoTrackInfo Describe()
        {
            byte[] entry = new byte[86];
            Span<byte> e = entry;
            BinaryPrimitives.WriteUInt32BigEndian(e, 86);
            System.Text.Encoding.Latin1.GetBytes(_type, e[4..]);
            BinaryPrimitives.WriteUInt16BigEndian(e[14..], 1);                  // data reference
            BinaryPrimitives.WriteUInt32BigEndian(e[28..], 1024);               // spatial quality: lossless
            BinaryPrimitives.WriteUInt16BigEndian(e[32..], (ushort)_options.Width);
            BinaryPrimitives.WriteUInt16BigEndian(e[34..], (ushort)_options.Height);
            BinaryPrimitives.WriteUInt32BigEndian(e[36..], 72 << 16);
            BinaryPrimitives.WriteUInt32BigEndian(e[40..], 72 << 16);
            BinaryPrimitives.WriteUInt16BigEndian(e[48..], 1);                  // frames per sample
            e[50] = (byte)_name.Length;
            System.Text.Encoding.Latin1.GetBytes(_name, e[51..]);
            BinaryPrimitives.WriteUInt16BigEndian(e[82..], (ushort)_depth);
            BinaryPrimitives.WriteInt16BigEndian(e[84..], -1);                  // no color table
            return new VideoTrackInfo
            {
                Number = 1,
                Kind = TrackKind.Video,
                CodecId = CodecIds.QuickTimeVideo,
                TimeBase = _options.FrameRate.Reciprocal(),
                Width = _options.Width,
                Height = _options.Height,
                FrameRate = _options.FrameRate,
                CodecPrivate = entry,
            };
        }

        private ReadOnlySpan<byte> Png(Raster pixels)
        {
            _png.SetLength(0);
            using Raster converted = _depth switch
            {
                Gray => pixels.As<Gray8>(),
                32 => pixels.As<Rgba8>(),
                _ => pixels.As<Rgb8>(),
            };
            converted.Save(_png, PngFormat.Info, new PngWriterOptions { StripMetadata = true, FirstFrameOnly = true });
            return _png.GetBuffer().AsSpan(0, (int)_png.Length);
        }

        // A chunk of the lines that changed, each a row of units (a pixel, or four gray pixels) coded as skips, repeats and
        // literals. The gray table runs from white to black, so a gray index is the level inverted.
        private ReadOnlySpan<byte> Animation(Raster pixels, bool keyframe)
        {
            int width = _options.Width, height = _options.Height;
            int unit = _depth == 24 ? 3 : 4;
            int units = _depth == Gray ? (width + 3) / 4 : width;
            int stride = units * unit;
            _current ??= new byte[checked(stride * height)];
            Pack(pixels, _current, stride);

            int first = 0, lines = height;
            ReadOnlySpan<byte> previous = keyframe ? default : _previous;
            if (!previous.IsEmpty)
            {
                while (first < height && Unchanged(first, previous))
                {
                    first++;
                }

                lines = height - first;
                while (lines > 0 && Unchanged(first + lines - 1, previous))
                {
                    lines--;
                }
            }

            _chunk.ResetWrittenCount();
            Word(0);                                                            // the size, filled into the packet
            Word(0);
            bool partial = lines > 0 && lines < height;
            Word(partial ? 0x0008 : 0);
            if (partial)
            {
                Word(first);
                Word(0);
                Word(lines);
                Word(0);
            }

            for (int y = first; y < first + lines; y++)
            {
                Line(_current.AsSpan(y * stride, stride), previous.IsEmpty ? default : previous.Slice(y * stride, stride), unit);
            }

            if (lines > 0)
            {
                Code(0);                                                        // no more lines
            }

            (_current, _previous) = (_previous, _current);
            return _chunk.WrittenSpan;

            bool Unchanged(int y, ReadOnlySpan<byte> before) => _current.AsSpan(y * stride, stride).SequenceEqual(before.Slice(y * stride, stride));
        }

        private void Pack(Raster pixels, byte[] picture, int stride)
        {
            int width = _options.Width, height = _options.Height;
            if (_depth == Gray)
            {
                using Raster<Gray8>? gray = pixels is Raster<Gray8> ? null : pixels.As<Gray8>();
                Raster<Gray8> levels = gray ?? (Raster<Gray8>)pixels;
                for (int y = 0; y < height; y++)
                {
                    Span<Gray8> row = levels.Row(y);
                    Span<byte> output = picture.AsSpan(y * stride, stride);
                    for (int x = 0; x < output.Length; x++)
                    {
                        // The last unit repeats the last pixel to fill it.
                        output[x] = (byte)~row[Math.Min(x, width - 1)].L;
                    }
                }

                return;
            }

            using Raster<Rgba8>? rgba = pixels is Raster<Rgba8> ? null : pixels.As<Rgba8>();
            Raster<Rgba8> source = rgba ?? (Raster<Rgba8>)pixels;
            for (int y = 0; y < height; y++)
            {
                Span<Rgba8> row = source.Row(y);
                Span<byte> output = picture.AsSpan(y * stride, stride);
                for (int x = 0, o = 0; x < width; x++)
                {
                    Rgba8 p = row[x];
                    if (_depth == 32)
                    {
                        output[o++] = p.A;
                    }

                    output[o++] = p.R;
                    output[o++] = p.G;
                    output[o++] = p.B;
                }
            }
        }

        // before is empty for a whole line.
        private void Line(ReadOnlySpan<byte> line, ReadOnlySpan<byte> before, int unit)
        {
            int units = line.Length / unit;
            int x = 0;
            if (!before.IsEmpty)
            {
                x = Same(line, before, 0, unit);
                if (x == units)
                {
                    x = 0;
                    Code(1);
                    Code(0xFF);
                    return;
                }
            }

            int skip = Math.Min(x, 254);
            Code(skip + 1);
            if (_depth == Gray && x > skip)
            {
                Literal(line, skip++, unit);
            }

            Skip(line, skip, x - skip, unit);
            while (x < units)
            {
                if (!before.IsEmpty)
                {
                    int same = Same(line, before, x, unit);
                    if (same > 0)
                    {
                        x += same;
                        if (x < units)
                        {
                            Skip(line, x - same, same, unit);
                        }

                        continue;
                    }
                }

                int repeat = Repeat(line, x, unit);
                if (repeat >= 2)
                {
                    Code(-repeat);
                    _chunk.Write(line.Slice(x * unit, unit));
                    x += repeat;
                    continue;
                }

                int start = x++;
                while (x < units && x - start < 127 && Repeat(line, x, unit) < 2 && (before.IsEmpty || Same(line, before, x, unit) == 0))
                {
                    x++;
                }

                Code(x - start);
                _chunk.Write(line[(start * unit)..(x * unit)]);
            }

            Code(0xFF);                                                         // end of line
        }

        // How many units from x are as the frame before had them.
        private static int Same(ReadOnlySpan<byte> line, ReadOnlySpan<byte> before, int x, int unit) =>
            line[(x * unit)..].CommonPrefixLength(before[(x * unit)..]) / unit;

        // How many units from x are the same as the one at x, at most 128.
        private static int Repeat(ReadOnlySpan<byte> line, int x, int unit)
        {
            ReadOnlySpan<byte> rest = line[(x * unit)..];
            rest = rest[..Math.Min(rest.Length, 128 * unit)];
            return 1 + (rest[unit..].CommonPrefixLength(rest) / unit);
        }

        // Passes over units from the one at x. At 8 bits Apple's decompressor is only sure to read a code 0 right when a
        // literal or repeat comes before it, so a gray line writes a unit it could have skipped before each further one.
        private void Skip(ReadOnlySpan<byte> line, int x, int units, int unit)
        {
            while (units > 0)
            {
                int step = Math.Min(units, 254);
                Code(0);
                Code(step + 1);
                x += step;
                units -= step;
                if (_depth == Gray && units > 0)
                {
                    Literal(line, x++, unit);
                    units--;
                }
            }
        }

        private void Literal(ReadOnlySpan<byte> line, int x, int unit)
        {
            Code(1);
            _chunk.Write(line.Slice(x * unit, unit));
        }

        private void Code(int value)
        {
            _chunk.GetSpan(1)[0] = (byte)value;
            _chunk.Advance(1);
        }

        private void Word(int value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(_chunk.GetSpan(2), (ushort)value);
            _chunk.Advance(2);
        }
    }
}
