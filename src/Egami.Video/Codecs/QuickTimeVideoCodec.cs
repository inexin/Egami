using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.QuickTime;

namespace Egami.Video.Codecs;

/// <summary>
/// The classic QuickTime codecs of <see cref="CodecIds.QuickTimeVideo"/> tracks, told apart by the FourCC of the stored
/// sample description: Animation ("rle "), Apple Video ("rpza"), Graphics ("smc "), Cinepak ("cvid"), Planar RGB ("8BPS"),
/// PNG ("png "), raw RGB ("raw "), Component Video ("yuv2") and Intel Raw ("YVU9"). Frames are G, B and R planes (the
/// identity matrix), with alpha at 32 bits where the codec has it; the last two keep their own Y, U and V planes. A delta
/// frame changes the picture before it.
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
            bool supported = type switch
            {
                "rle " or "raw " or "cvid" => knownDepth,
                "8BPS" => PlanarDecoder.Planes(depth) != 0,
                "rpza" or "smc " or "png " or "yuv2" or "YVU9" => true,
                _ => false,
            };
            if (!supported)
            {
                return null;
            }

            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(entry), (uint)entry.Length);
            int clutId = BinaryPrimitives.ReadInt16BigEndian(entry[84..]);
            RgbaColor[] palette = StandardColorTables.ForDescription(entry, 0, size, clutId, depth) ?? StandardColorTables.ForId(8)!;
            return new Description(type, depth, palette);
        }
    }

    private static readonly ReaderOptions FirstFrame = new() { Frames = ..1 };

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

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

        public void Fill(int x, int y, int count, RgbaColor color)
        {
            int left = Math.Max(x, 0), length = Math.Min(x + count, width) - left;
            if (x >= width || (uint)y >= (uint)height || length <= 0)
            {
                return;
            }

            int i = (y * width) + left;
            g.AsSpan(i, length).Fill(color.G);
            b.AsSpan(i, length).Fill(color.B);
            r.AsSpan(i, length).Fill(color.R);
            a?.AsSpan(i, length).Fill(color.A);
        }

        public void Row(int x, int y, ReadOnlySpan<byte> data, int depth, bool keepAlpha)
        {
            int bytes = depth / 8, left = Math.Max(x, 0), length = Math.Min(x + (data.Length / bytes), width) - left;
            if (x >= width || (uint)y >= (uint)height || length <= 0)
            {
                return;
            }

            int i = (y * width) + left;
            ReadOnlySpan<byte> pixels = data.Slice((left - x) * bytes, length * bytes);
            Span<byte> green = g.AsSpan(i, length), blue = b.AsSpan(i, length), red = r.AsSpan(i, length);
            if (bytes == 2)
            {
                for (int k = 0; k < green.Length; k++)
                {
                    int v = (pixels[2 * k] << 8) | pixels[(2 * k) + 1];
                    int high = (v >> 10) & 31, middle = (v >> 5) & 31, low = v & 31;
                    red[k] = (byte)((high << 3) | (high >> 2));
                    green[k] = (byte)((middle << 3) | (middle >> 2));
                    blue[k] = (byte)((low << 3) | (low >> 2));
                }
            }
            else
            {
                int alpha = bytes - 3;                              // 1 past the alpha byte of ARGB
                for (int k = 0; k < green.Length; k++)
                {
                    int at = (k * bytes) + alpha;
                    red[k] = pixels[at];
                    green[k] = pixels[at + 1];
                    blue[k] = pixels[at + 2];
                }
            }

            if (a is null)
            {
                return;
            }

            Span<byte> opacity = a.AsSpan(i, length);
            if (bytes != 4 || !keepAlpha)
            {
                opacity.Fill(255);
                return;
            }

            for (int k = 0; k < opacity.Length; k++)
            {
                opacity[k] = pixels[4 * k];
            }
        }

        public void Block(int x, int y, ReadOnlySpan<byte> indices, ReadOnlySpan<RgbaColor> palette)
        {
            int columns = Math.Min(4, width - x), rows = Math.Min(4, height - y);
            for (int row = 0; row < rows; row++)
            {
                int i = ((y + row) * width) + x;
                for (int column = 0; column < columns; column++)
                {
                    int index = indices[(4 * row) + column];
                    RgbaColor color = palette[index < palette.Length ? index : index % palette.Length];
                    g[i + column] = color.G;
                    b[i + column] = color.B;
                    r[i + column] = color.R;
                }
            }
        }

        // A row of RGBA pixels, such as a decoded image's.
        public void Rgba(int y, ReadOnlySpan<Rgba8> row)
        {
            int i = y * width;
            Span<byte> green = g.AsSpan(i, row.Length), blue = b.AsSpan(i, row.Length), red = r.AsSpan(i, row.Length);
            for (int x = 0; x < row.Length; x++)
            {
                Rgba8 pixel = row[x];
                green[x] = pixel.G;
                blue[x] = pixel.B;
                red[x] = pixel.R;
            }

            if (a is not null)
            {
                Span<byte> opacity = a.AsSpan(i, row.Length);
                for (int x = 0; x < row.Length; x++)
                {
                    opacity[x] = row[x].A;
                }
            }
        }
    }

    private sealed class Decoder(VideoTrackInfo track, Description description, VideoDecoderOptions options, MediaContext context) : IVideoDecoder, ISyncChecking
    {
        private readonly Queue<YuvVideoFrame> _ready = new();
        private readonly bool _alpha = description.Depth == 32 && options.DecodeAlpha && description.Type is "rle " or "raw " or "8BPS" or "png ";

        // The planes are G, B and R, or Y, U and V for the codecs that store those.
        private readonly ChromaFormat _chroma = description.Type switch { "yuv2" => ChromaFormat.Yuv422, "YVU9" => ChromaFormat.Yuv410, _ => ChromaFormat.Yuv444 };
        private readonly ColorCodePoints? _color = description.Type is "yuv2" or "YVU9" ? track.Color
            : track.Color is { } c ? c with { MatrixCoefficients = 0, FullRange = true } : null;
        private byte[]? _g, _b, _r, _a;
        private byte[]? _indices, _pairs, _quads, _octets, _planar;
        private CinepakDecoder? _cinepak;
        private bool[]? _changed;                                   // the Graphics blocks to paint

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
                    Decode(packet.Data);
                }
                catch (Exception e) when (e is EndOfStreamException or IndexOutOfRangeException or UnsupportedFormatException
                    || e is CorruptDataException { FormatName: not "QuickTime video" })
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
            _b?.AsSpan().Fill(BlankChroma);
            _r?.AsSpan().Fill(BlankChroma);
            _a?.AsSpan().Clear();
            _cinepak?.Reset();
            _indices?.AsSpan().Clear();
            _pairs?.AsSpan().Clear();
            _quads?.AsSpan().Clear();
            _octets?.AsSpan().Clear();
            _changed?.AsSpan().Fill(true);
        }

        public void Dispose() => Reset();

        private byte BlankChroma => _chroma == ChromaFormat.Yuv444 ? (byte)0 : (byte)128;

        // The size of the second and third planes.
        private (int Width, int Height) ChromaSize => _chroma switch
        {
            ChromaFormat.Yuv422 => ((track.Width + 1) / 2, track.Height),
            ChromaFormat.Yuv410 => ((track.Width + 3) / 4, (track.Height + 3) / 4),
            _ => (track.Width, track.Height),
        };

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
                _changed = new bool[_indices.Length / 16];
                _changed.AsSpan().Fill(true);
            }

            if (description.Type == "8BPS")
            {
                _planar = new byte[checked(size * PlanarDecoder.Planes(description.Depth))];
            }

            _cinepak = description.Type == "cvid" ? new CinepakDecoder(CinepakDecoder.MaxBooks) : null;
            (int cw, int ch) = ChromaSize;
            _b = new byte[checked(cw * ch)];
            _r = new byte[_b.Length];
            _a = _alpha ? new byte[size] : null;
            _g = new byte[size];
            _b.AsSpan().Fill(BlankChroma);
            _r.AsSpan().Fill(BlankChroma);
        }

        private void Decode(ReadOnlyMemory<byte> sample)
        {
            ReadOnlySpan<byte> data = sample.Span;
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

                    try
                    {
                        GraphicsDecoder.Decode(data, _indices!, _pairs!, _quads!, _octets!, _changed);
                    }
                    catch
                    {
                        _changed.AsSpan().Fill(true);               // a part of a block run may be written
                        throw;
                    }

                    GraphicsDecoder.Paint(_indices, description.Palette, canvas, _changed);
                    break;
                case "cvid":
                    if (data.Length < 10)
                    {
                        throw Corrupt("The sample is too short for a Cinepak frame.");
                    }

                    _cinepak!.Decode(data, description.Depth <= 8 ? description.Palette : null, gray: description.Depth > 32, canvas);
                    break;
                case "8BPS":
                    if (!PlanarDecoder.Unpack(data, track.Width, track.Height, _planar))
                    {
                        throw Corrupt("The Planar RGB rows are longer than the sample.");
                    }

                    PlanarDecoder.Paint(_planar, PlanarDecoder.Planes(description.Depth), description.Palette, keepAlpha: true, canvas);
                    break;
                case "png ":
                    Png(sample, canvas);
                    break;
                case "yuv2":
                    Component(data);
                    break;
                case "YVU9":
                    Intel(data);
                    break;
                default:
                    Need(data, RawPictureDecoder.MinRowBytes(track.Width, description.Depth) * track.Height);

                    RawPictureDecoder.Decode(data, description.Depth, description.Palette, keepAlpha: true, canvas);
                    break;
            }
        }

        private void Need(ReadOnlySpan<byte> data, long bytes)
        {
            if (data.Length < bytes)
            {
                throw Corrupt($"The sample holds {data.Length} bytes; a {track.Width}x{track.Height} frame needs {bytes}.");
            }
        }

        // One PNG file a frame, of the track's size.
        private void Png(ReadOnlyMemory<byte> sample, PlaneCanvas canvas)
        {
            if (!sample.Span.StartsWith(PngSignature))
            {
                throw Corrupt("The sample is not a PNG image.");
            }

            // The header chunk comes first: width, height, bit depth, color type. Reading it here saves a probe a frame.
            ReadOnlySpan<byte> png = sample.Span;
            if (png.Length < 26 || !png.Slice(12, 4).SequenceEqual("IHDR"u8))
            {
                throw Corrupt("The PNG image does not start with its header.");
            }

            uint width = BinaryPrimitives.ReadUInt32BigEndian(png[16..]), height = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
            if (width != (uint)track.Width || height != (uint)track.Height)
            {
                throw Corrupt($"The PNG image is {width}x{height}; the track is {track.Width}x{track.Height}.");
            }

            // Color type 2 is RGB, whose decoded pixels are 24-bit data as they stand.
            if (png[25] == 2 && !_alpha)
            {
                using Raster<Rgb8> rgb = Raster.Load<Rgb8>(sample, PngFormat.Info, context.Egami, FirstFrame);
                for (int y = 0; y < track.Height; y++)
                {
                    canvas.Row(0, y, MemoryMarshal.AsBytes(rgb.Row(y)), 24, keepAlpha: false);
                }

                return;
            }

            using Raster<Rgba8> image = Raster.Load<Rgba8>(sample, PngFormat.Info, context.Egami, FirstFrame);
            for (int y = 0; y < track.Height; y++)
            {
                canvas.Rgba(y, image.Row(y));
            }
        }

        // Y0 U Y1 V for each pair of pixels, the chroma bytes signed.
        private void Component(ReadOnlySpan<byte> data)
        {
            int width = track.Width, pairs = (width + 1) / 2;
            Need(data, 4L * pairs * track.Height);
            for (int y = 0; y < track.Height; y++)
            {
                ReadOnlySpan<uint> row = MemoryMarshal.Cast<byte, uint>(data.Slice(y * pairs * 4, pairs * 4));
                Span<byte> luma = _g.AsSpan(y * width, width), u = _b.AsSpan(y * pairs, pairs), v = _r.AsSpan(y * pairs, pairs);
                for (int k = 0; k < row.Length; k++)
                {
                    // Y0 U Y1 V, the first byte lowest.
                    uint four = BitConverter.IsLittleEndian ? row[k] : BinaryPrimitives.ReverseEndianness(row[k]);
                    luma[2 * k] = (byte)four;
                    if ((2 * k) + 1 < luma.Length)
                    {
                        luma[(2 * k) + 1] = (byte)(four >> 16);
                    }

                    u[k] = (byte)((four >> 8) ^ 0x80);
                    v[k] = (byte)((four >> 24) ^ 0x80);
                }
            }
        }

        // The Y plane, then V and U planes of a value for every 4x4 block.
        private void Intel(ReadOnlySpan<byte> data)
        {
            Need(data, _g!.Length + (2L * _b!.Length));
            data[.._g.Length].CopyTo(_g);
            data.Slice(_g.Length, _r!.Length).CopyTo(_r);
            data.Slice(_g.Length + _r.Length, _b.Length).CopyTo(_b);
        }

        private static void CopyPlane(byte[] from, YuvPlane<byte> to)
        {
            for (int y = 0; y < to.Height; y++)
            {
                from.AsSpan(y * to.Width, to.Width).CopyTo(to.Row(y));
            }
        }

        private YuvVideoFrame Frame(EncodedPacket packet)
        {
            int width = track.Width, height = track.Height;
            YuvColor color = _chroma == ChromaFormat.Yuv444 ? new YuvColor(YuvMatrix.Identity, YuvRange.Full, ChromaSiting.Center) : YuvColor.Jpeg;
            YuvRaster raster = YuvRaster.Create(width, height, _chroma, color, _alpha, context.Egami);
            var planes = (YuvRaster<byte>)raster;
            CopyPlane(_g!, planes.Y);
            CopyPlane(_b!, planes.U!);
            CopyPlane(_r!, planes.V!);
            if (_a is not null)
            {
                CopyPlane(_a, planes.A!);
            }

            return new YuvVideoFrame(raster, packet.Timestamp, packet.Duration, _color) { Hdr = track.Hdr };
        }

        private static CorruptDataException Corrupt(string message) => new("QuickTime video", 0, message);
    }
}
