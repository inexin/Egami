using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

using Egami.Colors;
using Egami.Pixels;
using Egami.QuickTime;

namespace Egami.Video.Codecs;

/// <summary>
/// The classic QuickTime codecs of <see cref="CodecIds.QuickTimeVideo"/> tracks, told apart by the FourCC of the stored
/// sample description: Animation ("rle "), Apple Video ("rpza"), Graphics ("smc ") and raw RGB ("raw "). Frames are G, B
/// and R planes (the identity matrix), with alpha at 32 bits. A delta frame changes the picture before it.
/// </summary>
internal sealed class QuickTimeVideoCodec : VideoCodec
{
    private QuickTimeVideoCodec()
    {
    }

    public static QuickTimeVideoCodec Instance { get; } = new();

    public override string Name => "QuickTime";

    public override string CodecId => CodecIds.QuickTimeVideo;

    public override bool CanDecode(TrackInfo track) => track is VideoTrackInfo video && Description.Read(video) is not null;

    public override IVideoDecoder CreateDecoder(VideoTrackInfo track, VideoDecoderOptions? options, MediaContext context)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(context);
        Description description = Description.Read(track)
            ?? throw new UnsupportedFormatException($"Track {track.Number} is not QuickTime video this codec knows.");
        return new Decoder(track, description, options ?? VideoDecoderOptions.Default, context);
    }

    // What the decoder needs of the sample description, which is the track's codec private data: the whole stsd entry.
    private sealed record Description(string Type, int Depth, RgbaColor[] Palette)
    {
        public static Description? Read(VideoTrackInfo track)
        {
            ReadOnlySpan<byte> entry = track.CodecPrivate.Span;
            if (track.CodecId != CodecIds.QuickTimeVideo || entry.Length < 86 || track.Width <= 0 || track.Height <= 0)
            {
                return null;
            }

            string type = System.Text.Encoding.Latin1.GetString(entry.Slice(4, 4));
            int depth = BinaryPrimitives.ReadInt16BigEndian(entry[82..]);
            bool knownDepth = depth is 1 or 2 or 4 or 8 or 16 or 24 or 32 or 33 or 34 or 36 or 40;
            if (type switch { "rle " or "raw " => !knownDepth, "rpza" or "smc " => false, _ => true })
            {
                return null;
            }

            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(entry), (uint)entry.Length);
            int clutId = BinaryPrimitives.ReadInt16BigEndian(entry[84..]);
            RgbaColor[] palette = StandardColorTables.ForDescription(entry, 0, size, clutId, depth) ?? StandardColorTables.ForId(8)!;
            return new Description(type, depth, palette);
        }
    }

    // The picture the frames change: one byte array a plane.
    private readonly struct PlaneCanvas(byte[] g, byte[] b, byte[] r, byte[]? a, int width, int height) : IQuickTimeCanvas
    {
        public int Width => width;

        public int Height => height;

        public void Set(int x, int y, RgbaColor color)
        {
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
            {
                return;
            }

            int i = (y * width) + x;
            g[i] = color.G;
            b[i] = color.B;
            r[i] = color.R;
            if (a is not null)
            {
                a[i] = color.A;
            }
        }
    }

    private sealed class Decoder(VideoTrackInfo track, Description description, VideoDecoderOptions options, MediaContext context) : IVideoDecoder, ISyncChecking
    {
        private readonly Queue<YuvVideoFrame> _ready = new();
        private readonly bool _alpha = description.Depth == 32 && options.DecodeAlpha;
        private readonly ColorCodePoints? _color = track.Color is { } c ? c with { MatrixCoefficients = 0, FullRange = true } : null;
        private byte[]? _g, _b, _r, _a;
        private byte[]? _indices, _pairs, _quads, _octets;

        // FFmpeg lists Apple Video and Graphics frames that skip blocks as sync samples.
        public bool ChecksSyncSamples => description.Type is "rpza" or "smc ";

        // A Graphics frame may use color sets of any earlier frame, so none after the first is safe to start at.
        public bool HasFullFrames => description.Type != "smc ";

        public bool IsFullFrame(ReadOnlySpan<byte> data) => AppleVideoDecoder.PaintsEveryBlock(data, track.Width, track.Height);

        public void Send(EncodedPacket packet)
        {
            ArgumentNullException.ThrowIfNull(packet);
            Allocate();
            ReadOnlySpan<byte> data = packet.Data.Span;

            // An empty sample repeats the picture.
            if (!data.IsEmpty)
            {
                try
                {
                    Decode(data);
                }
                catch (Exception e) when (e is EndOfStreamException or IndexOutOfRangeException)
                {
                    throw Corrupt(e.Message);
                }
            }

            _ready.Enqueue(Frame(packet));
        }

        public void Flush()
        {
        }

        public bool TryReceive([NotNullWhen(true)] out YuvVideoFrame? frame) => _ready.TryDequeue(out frame);

        public void Reset()
        {
            while (_ready.TryDequeue(out YuvVideoFrame? frame))
            {
                frame.Dispose();
            }

            _g?.AsSpan().Clear();
            _b?.AsSpan().Clear();
            _r?.AsSpan().Clear();
            _a?.AsSpan().Clear();
            _indices?.AsSpan().Clear();
            _pairs?.AsSpan().Clear();
            _quads?.AsSpan().Clear();
            _octets?.AsSpan().Clear();
        }

        public void Dispose() => Reset();

        private void Allocate()
        {
            if (_g is not null)
            {
                return;
            }

            SafetyLimits limits = context.Egami.Limits;
            long pixels = (long)track.Width * track.Height;
            if (track.Width > limits.MaxWidth || track.Height > limits.MaxHeight || pixels > limits.MaxPixels)
            {
                throw new LimitExceededException("MaxPixels", limits.MaxPixels, pixels);
            }

            // The picture kept from frame to frame and the frame handed out.
            long bytes = 2 * pixels * (_alpha ? 4 : 3);
            if (bytes > limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, bytes);
            }

            int size = checked((int)pixels);
            if (description.Type == "smc ")
            {
                _indices = new byte[checked(GraphicsDecoder.Blocks(track.Width, track.Height) * 16)];
                _pairs = new byte[GraphicsDecoder.PairBytes];
                _quads = new byte[GraphicsDecoder.QuadBytes];
                _octets = new byte[GraphicsDecoder.OctetBytes];
            }

            _b = new byte[size];
            _r = new byte[size];
            _a = _alpha ? new byte[size] : null;
            _g = new byte[size];
        }

        private void Decode(ReadOnlySpan<byte> data)
        {
            PlaneCanvas canvas = new(_g!, _b!, _r!, _a, track.Width, track.Height);
            switch (description.Type)
            {
                case "rle ":
                    AnimationDecoder.Decode(data, description.Depth, description.Palette, keepAlpha: true, canvas);
                    break;
                case "rpza":
                    if (!AppleVideoDecoder.IsFrame(data))
                    {
                        throw Corrupt("The sample is not an Apple Video frame.");
                    }

                    AppleVideoDecoder.Decode(data, canvas);
                    break;
                case "smc ":
                    if (data.Length < 4)
                    {
                        throw Corrupt("The sample is too short for a Graphics frame.");
                    }

                    GraphicsDecoder.Decode(data, _indices!, _pairs!, _quads!, _octets!);
                    GraphicsDecoder.Paint(_indices, description.Palette, canvas);
                    break;
                default:
                    long needed = RawPictureDecoder.MinRowBytes(track.Width, description.Depth) * track.Height;
                    if (data.Length < needed)
                    {
                        throw Corrupt($"The sample holds {data.Length} bytes; a {track.Width}x{track.Height} frame needs {needed}.");
                    }

                    RawPictureDecoder.Decode(data, description.Depth, description.Palette, keepAlpha: true, canvas);
                    break;
            }
        }

        private YuvVideoFrame Frame(EncodedPacket packet)
        {
            int width = track.Width, height = track.Height;
            YuvRaster raster = YuvRaster.Create(width, height, ChromaFormat.Yuv444,
                new YuvColor(YuvMatrix.Identity, YuvRange.Full, ChromaSiting.Center), _alpha, context.Egami);
            var planes = (YuvRaster<byte>)raster;
            for (int y = 0; y < height; y++)
            {
                _g.AsSpan(y * width, width).CopyTo(planes.Y.Row(y));
                _b.AsSpan(y * width, width).CopyTo(planes.U!.Row(y));
                _r.AsSpan(y * width, width).CopyTo(planes.V!.Row(y));
                _a?.AsSpan(y * width, width).CopyTo(planes.A!.Row(y));
            }

            return new YuvVideoFrame(raster, packet.Timestamp, packet.Duration, _color) { Hdr = track.Hdr };
        }

        private static CorruptDataException Corrupt(string message) => new("QuickTime video", 0, message);
    }
}
