using Egami.Colors;
using Egami.Pixels;
using Egami.Video;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Video
{
    [Fact]
    public void Probe()
    {
        using SampleFiles files = new();

        #region video-probe
        // What a file holds, without decoding: its container, duration, tracks, tags, chapters and attachments.
        MediaInfo info = MediaFile.Probe("metadata.mkv");
        Console.WriteLine($"{info.FormatName}, {info.Duration?.ToTimeSpan()}");
        foreach (TrackInfo track in info.Tracks)
        {
            string details = track switch
            {
                VideoTrackInfo v => $"{v.Width}x{v.Height} {v.BitDepth}-bit {v.ChromaFormat}, {v.FieldOrder}",
                AudioTrackInfo a => $"{a.SampleRate} Hz, {a.Channels} channels",
                _ => "",
            };
            Console.WriteLine($"#{track.Number} {track.Kind} {track.CodecId} {details}");
        }

        MediaMetadata metadata = info.Metadata;
        foreach (ChapterInfo chapter in metadata.Chapters)
        {
            Console.WriteLine($"{chapter.Start.ToTimeSpan()} {chapter.Title}");
        }

        foreach (AttachmentInfo attachment in metadata.Attachments)
        {
            File.WriteAllBytes(attachment.Name, attachment.Data.ToArray());
        }
        #endregion

        Assert.Equal(TrackKind.Video, info.Tracks[0].Kind);
        Assert.Equal(FieldOrder.Progressive, info.VideoTrack!.FieldOrder);
    }

    [Fact]
    public void ReadFrames()
    {
        using SampleFiles files = new();

        #region video-read
        // Every frame as RGB pixels: VP9, VP8, Motion JPEG or raw, from WebM, Matroska, AVI, IVF or YUV4MPEG2.
        using VideoReader reader = VideoReader.Open("movie.webm");
        Console.WriteLine($"{reader.Track.Width}x{reader.Track.Height} at {reader.Track.FrameRate?.ToDouble()} fps");
        foreach (VideoFrame<Rgba8> frame in reader.ReadFrames<Rgba8>())
        {
            using (frame)
            {
                frame.Raster.Save($"frame-{frame.Timestamp.ToTimeSpan().TotalMilliseconds:0000}.png");
            }
        }
        #endregion

        Assert.NotEmpty(Directory.GetFiles(".", "frame-*.png"));
    }

    [Fact]
    public void ReadPlanes()
    {
        using SampleFiles files = new();

        #region video-planes
        // The codec's own planes, with no conversion: luma and chroma at the stream's subsampling and bit depth.
        using VideoReader reader = VideoReader.Open("movie.webm");
        using YuvVideoFrame first = reader.ReadFrame()!;
        YuvRaster planes = first.Raster;
        Console.WriteLine($"{planes.ChromaFormat} {planes.BitDepth}-bit, color {first.Color}");
        VideoFrame frame = first;                     // the base type encoders and writers take
        using Raster<Rgb8> rgb = first.ToRaster<Rgb8>();
        #endregion

        Assert.Equal(ChromaFormat.Yuv420, planes.ChromaFormat);
        Assert.Equal(frame.Width, rgb.Width);
    }

    [Fact]
    public void Options()
    {
        using SampleFiles files = new();

        #region video-options
        // How a reader decodes: which track, what a broken frame does (Skip, the default, drops it up to the next keyframe;
        // Conceal repeats the last good frame; Throw throws) and the codec's own options.
        VideoReaderOptions options = new()
        {
            TrackNumber = 1,
            Errors = DecodeErrorMode.Conceal,
            Decoder = new VideoDecoderOptions { DecodeAlpha = false },
        };
        using VideoReader reader = VideoReader.Open("alpha.webm", options);
        using YuvVideoFrame frame = reader.ReadFrame()!;
        #endregion

        Assert.Null(Assert.IsType<YuvRaster<byte>>(frame.Raster).A);
    }

    [Fact]
    public async Task OpenAsync()
    {
        using SampleFiles files = new();

        #region video-open-async
        // Opening reads the headers; the async forms do that off the calling thread.
        using VideoReader reader = await VideoReader.OpenAsync("movie.webm", VideoReaderOptions.Default);
        using YuvVideoFrame? frame = reader.ReadFrame();
        #endregion

        Assert.NotNull(frame);
    }

    [Fact]
    public async Task OpenAsyncStream()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Stream upload = new NetworkResponse(File.OpenRead("movie.webm"));

        #region video-open-async-stream
        // An upload or a network response: only the headers are read before the reader is returned, asynchronously, so a large
        // file is not held in memory. The frames are then read from the stream as they are decoded.
        using VideoReader reader = await VideoReader.OpenAsync(upload, cancellationToken: cancellationToken);
        int frames = 0;
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                frames++;
            }
        }
        #endregion

        Assert.True(frames > 0);
    }

    [Fact]
    public void Seek()
    {
        using SampleFiles files = new();

        #region video-seek
        // An exact seek lands on the frame shown at the time; SeekMode.Keyframe stops at the keyframe before it, which is faster.
        using VideoReader reader = VideoReader.Open("movie.webm");
        reader.Seek(MediaTime.FromSeconds(0.5));
        using YuvVideoFrame atHalf = reader.ReadFrame()!;
        reader.Seek(MediaTime.FromSeconds(0.5), SeekMode.Keyframe);
        using YuvVideoFrame keyframe = reader.ReadFrame()!;
        #endregion

        Assert.True(keyframe.Timestamp <= atHalf.Timestamp);
    }

    [Fact]
    public async Task ReadPacketsAsync()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        long bytes = 0;

        #region video-read-packets-async
        // Each call awaits the bytes its packet needs, so a server can demux many files without a thread blocked on each.
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync("movie.webm", cancellationToken: cancellationToken);
        await demuxer.SeekAsync(MediaTime.FromSeconds(0.5), cancellationToken: cancellationToken);
        while (await demuxer.ReadPacketAsync(cancellationToken) is { } packet)
        {
            using (packet)
            {
                bytes += packet.Data.Length;
            }
        }
        #endregion

        Assert.True(bytes > 0);
    }

    [Fact]
    public async Task WritePacketsAsync()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        #region video-write-packets-async
        // Each packet is written into memory and then awaited on the file; the sizes and the index go in at FinishAsync.
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync("movie.webm", cancellationToken: cancellationToken);
        await using IMuxer muxer = MediaFile.CreateMuxer("copy.mkv", demuxer.Tracks);
        while (await demuxer.ReadPacketAsync(cancellationToken) is { } packet)
        {
            using (packet)
            {
                await muxer.WritePacketAsync(packet, cancellationToken);
            }
        }

        await muxer.FinishAsync(cancellationToken);
        #endregion

        Assert.True(new FileInfo("copy.mkv").Length > 0);
    }

    [Fact]
    public async Task ReadAhead()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int packets = 0;

        #region video-read-ahead
        // Fetch 4 MiB ahead of the parser for a source with high latency, so each read covers more packets.
        MediaContext context = MediaContext.Default with { ReadAheadBytes = 4 << 20 };
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync("movie.webm", context, cancellationToken);
        while (await demuxer.ReadPacketAsync(cancellationToken) is { } packet)
        {
            packet.Dispose();
            packets++;
        }
        #endregion

        Assert.True(packets > 0);
    }

    [Fact]
    public void Write()
    {
        using SampleFiles files = new();
        using Raster<Rgb8> duck = Raster.Load<Rgb8>("duck.png");

        #region video-write
        // Images into a Motion JPEG clip; the container comes from the extension.
        VideoWriterOptions options = new() { Codec = VideoCodecs.MotionJpeg, FrameRate = new Rational(25, 1), Quality = 85 };
        using (VideoWriter writer = VideoWriter.Create("duck.mkv", options))
        {
            for (int i = 0; i < 10; i++)
            {
                writer.WriteFrame(duck);
            }
        }

        // Or into a stream, in a format by name: here MP4, as an upload stream or an HTTP response would take it.
        using MemoryStream mp4 = new();
        using (VideoWriter writer = VideoWriter.Create(mp4, "mp4", options, leaveOpen: true))
        {
            writer.WriteFrame(duck);
        }
        #endregion

        Assert.Equal(TrackKind.Video, MediaFile.Probe("duck.mkv").Tracks[0].Kind);
        mp4.Position = 0;
        Assert.Equal(CodecIds.MotionJpeg, MediaFile.Probe(mp4).VideoTrack!.CodecId);
    }

    [Fact]
    public void WriteOrientation()
    {
        using SampleFiles files = new();

        #region video-write-orientation
        // Re-encode a phone video stored sideways, keeping it sideways: the MP4 display matrix tells players to turn it.
        using VideoReader reader = VideoReader.Open("phone.mov");
        VideoWriterOptions options = new()
        {
            Codec = VideoCodecs.MotionJpeg,
            FrameRate = reader.Track.FrameRate ?? new Rational(30, 1),
            Orientation = reader.Track.Orientation,
        };
        using (VideoWriter writer = VideoWriter.Create("phone.mp4", options))
        {
            foreach (YuvVideoFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    writer.WriteFrame(frame);
                }
            }
        }
        #endregion

        Assert.Equal(reader.Track.Orientation, MediaFile.Probe("phone.mp4").VideoTrack!.Orientation);
        Assert.NotEqual(Egami.Metadata.ImageOrientation.Normal, reader.Track.Orientation);
    }

    [Fact]
    public void Remux()
    {
        using SampleFiles files = new();

        #region video-remux
        // Copy the packets into another container without decoding; the sound and the tags come along.
        long packets = MediaFile.Remux("camera.avi", "camera.mkv");

        // Or packet by packet, choosing what goes through.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        using (IMuxer muxer = MediaFile.CreateMuxer("movie.ivf", [demuxer.Info.VideoTrack!]))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    // Data, the time and whether it starts a keyframe; WebM alpha travels in Additions.
                    IReadOnlyList<PacketAddition> additions = packet.Additions;
                    muxer.WritePacket(packet);
                }
            }

            muxer.Finish();
        }
        #endregion

        Assert.True(packets > 0);
        Assert.True(File.Exists("movie.ivf"));
    }

    [Fact]
    public void Progress()
    {
        using SampleFiles files = new();

        #region video-progress
        // Reports arrive once the output is open, then at most every 250 ms, then once more with IsFinal set.
        // Progress<T> runs the handler on the caller's synchronization context: the UI thread in WinForms, WPF or MAUI.
        IProgress<MediaProgress> progress = new Progress<MediaProgress>(p =>
            Console.Write($"\r{p.Position.ToTimeSpan():c} {p.Fraction ?? 0:P0} {p.Frames} frames {p.Speed:0.0}x"));
        long packets = MediaFile.Remux("camera.avi", "camera.mkv", progress: progress);
        #endregion

        Assert.True(packets > 0);
    }

    [Fact]
    public void Cancel()
    {
        using SampleFiles files = new();

        #region video-cancel
        // Ctrl+C stops the job between two packets; the half-written camera.mkv is deleted.
        using CancellationTokenSource cts = new();
        ConsoleCancelEventHandler onCtrlC = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCtrlC;
        try
        {
            MediaFile.Remux("camera.avi", "camera.mkv", cancellationToken: cts.Token);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled.");
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
        }
        #endregion

        Assert.True(File.Exists("camera.mkv"));
    }

    [Fact]
    public void TempDirectory()
    {
        using SampleFiles files = new();
        Directory.CreateDirectory("scratch");
        string scratchVolume = Path.GetFullPath("scratch");

        #region video-temp-directory
        // Flat MP4 to an upload stream stages its media in a temporary file the size of the media; put it on a disk with room.
        MediaContext context = MediaContext.Default
            .WithTempDirectory(scratchVolume)
            .WithContainer(new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile });
        using Stream source = File.OpenRead("movie.webm");
        using Stream upload = new ForwardOnly(File.Create("movie.mp4"));
        MediaFile.Remux(source, upload, "mp4", context: context);
        #endregion

        Assert.Empty(Directory.GetFiles(scratchVolume));
        Assert.Equal("MP4", MediaFile.Probe("movie.mp4").FormatName);
    }

    /// <summary>A forward-only upload stream.</summary>
    private sealed class ForwardOnly(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void Flush() => inner.Flush();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void Streams()
    {
        using SampleFiles files = new();
        using CancellationTokenSource cts = new();

        #region video-streams
        // Any Stream works, seekable or not: a cloud blob's read and upload streams, an HTTP response body, a pipe.
        // Files stand in for them here.
        using Stream source = File.OpenRead("movie.webm");
        using Stream upload = File.Create("movie.mkv");
        long packets = MediaFile.Remux(source, upload, "mkv", leaveOpen: true, cancellationToken: cts.Token);
        #endregion

        Assert.True(packets > 0);
    }

    [Fact]
    public void Decode()
    {
        using SampleFiles files = new();

        #region video-decode
        // A codec by hand: packets in, frames out. VideoCodecs finds the codec for a track's CodecId (CodecIds.Vp9 here).
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        VideoTrackInfo track = demuxer.Info.VideoTrack!;
        bool isVp9 = track.CodecId == CodecIds.Vp9;
        using IVideoDecoder decoder = VideoCodecs.CreateDecoder(track, new VideoDecoderOptions { Errors = DecodeErrorMode.Throw });
        int frames = 0;
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                decoder.Send(packet);
            }

            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    frames++;
                }
            }
        }

        decoder.Flush();
        #endregion

        Assert.True(isVp9);
        Assert.True(frames > 0);
    }

    [Fact]
    public void Codecs()
    {
        using SampleFiles files = new();
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        VideoTrackInfo track = demuxer.Info.VideoTrack!;

        #region video-codecs
        // The built-in codecs, for a MediaContext of your own or to create decoders directly.
        VideoCodec vp9 = Vp9Codec.Instance, vp8 = Vp8Codec.Instance, mjpeg = MotionJpegCodec.Instance, raw = RawVideoCodec.Instance;
        using IVideoDecoder decoder = vp9.CreateDecoder(track, VideoDecoderOptions.Default, MediaContext.Default);

        // Decoders that hand out RGB frames instead of planes.
        using IVideoDecoder<Rgba8> rgb = VideoCodecs.CreateDecoder<Rgba8>(track);
        #endregion

        Assert.Equal(CodecIds.Vp8, vp8.CodecId);
        Assert.Equal(CodecIds.MotionJpeg, mjpeg.CodecId);
        Assert.Equal(CodecIds.Uncompressed, raw.CodecId);
    }

    [Fact]
    public void Encode()
    {
        using SampleFiles files = new();
        using Raster<Rgb8> duck = Raster.Load<Rgb8>("duck.png");

        #region video-encode
        // An encoder by hand: frames in, packets out, for a muxer of your own.
        VideoEncoderOptions options = new() { Width = duck.Width, Height = duck.Height, FrameRate = new Rational(30, 1), Quality = 90 };
        using IVideoEncoder encoder = MotionJpegCodec.Instance.CreateEncoder(options, MediaContext.Default);
        using (VideoFrame<Rgb8> frame = new(Raster.Load<Rgb8>("duck.png"), MediaTime.Zero))
        {
            encoder.Send(frame);
        }

        encoder.Flush();
        List<EncodedPacket> packets = [];
        while (encoder.TryReceive(out EncodedPacket? packet))
        {
            packets.Add(packet);
        }

        // Uncompressed frames go the same way, losslessly.
        using IVideoEncoder rawEncoder = RawVideoCodec.Instance.CreateEncoder(options with { ChromaFormat = ChromaFormat.Yuv444 }, MediaContext.Default);
        #endregion

        Assert.Single(packets);
        packets[0].Dispose();
    }

    [Fact]
    public void Headers()
    {
        using SampleFiles files = new();

        #region video-headers
        // A packet's header fields under the codec's own names, as a hex dump with meaning.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        TrackInfo track = demuxer.Tracks[0];
        using EncodedPacket packet = demuxer.ReadPacket()!;
        if (CodecHeaders.CanDescribe(track))
        {
            foreach (CodecHeaderField field in CodecHeaders.Describe(track, packet))
            {
                Console.WriteLine($"{field.Name} = {field.Value}");
            }
        }
        #endregion

        Assert.Contains(CodecHeaders.Describe(track, packet), f => f.Name == "frame_type");
    }

    [Fact]
    public void Hdr()
    {
        using SampleFiles files = new();

        #region video-hdr
        // An HDR10 frame tone mapped to SDR through Egami's color pipeline, from its mastering display and light levels.
        using (VideoReader reader = VideoReader.Open("hdr10.mkv"))
        using (YuvVideoFrame frame = reader.ReadFrame()!)
        using (Raster<Rgba8> sdr = frame.ToRaster<Rgba8>(ColorProfile.Srgb))
        {
            sdr.Save("sdr.png");
        }

        // HDR10+ dynamic metadata, frame by frame.
        using VideoReader plus = VideoReader.Open("hdr10plus.webm");
        foreach (YuvVideoFrame frame in plus.ReadFrames())
        {
            using (frame)
            {
                if (frame.Hdr10Plus is { } meta)
                {
                    double maxScl = meta.MaxScl.Max();                      // cd/m²
                    Hdr10PlusPercentile median = meta.DistributionMaxRgb.First(p => p.Percentage == 50);
                    Hdr10PlusToneCurve? curve = meta.ToneCurve;
                    Console.WriteLine($"MaxSCL {maxScl}, median {median.Value} cd/m², knee {curve?.KneeX}");
                }
            }
        }
        #endregion

        Assert.True(File.Exists("sdr.png"));
    }

    [Fact]
    public void Quality()
    {
        using SampleFiles files = new();

        #region video-quality
        // PSNR and SSIM of a decode against a reference, plane by plane, and the MD5 of a frame as libvpx's tests take it.
        VideoQuality quality = new();
        using (VideoReader reference = VideoReader.Open("movie.webm"))
        using (VideoReader distorted = VideoReader.Open("movie.webm"))
        {
            foreach ((YuvVideoFrame a, YuvVideoFrame b) in reference.ReadFrames().Zip(distorted.ReadFrames()))
            {
                using (a)
                using (b)
                {
                    quality.Add(a.Raster, b.Raster);
                    string md5 = VideoQuality.Md5(a.Raster);
                }
            }
        }

        PlaneScores psnr = quality.Psnr, ssim = quality.Ssim;
        Console.WriteLine($"{quality.Frames} frames: PSNR Y {psnr.Y:0.00} dB, SSIM {ssim.Average:0.0000}");
        #endregion

        Assert.Equal(1.0, quality.Ssim.Average, 6);
    }

    [Fact]
    public void Limits()
    {
        using SampleFiles files = new();

        #region video-limits
        // Limits for files from outside, and a handler for what a reader recovers from (a broken index, a cut-off cluster).
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with
        {
            Limits = MediaLimits.Default with { MaxPacketBytes = 8 << 20, MaxTracks = 8 },
            Warnings = warnings.Add,
            Egami = EgamiContext.Default with { MaxParallelism = 2 },
        };
        using VideoReader reader = VideoReader.Open("movie.webm", null, context);
        foreach (MediaWarning warning in warnings)
        {
            Console.WriteLine($"{warning.Code}: {warning.Message}");
        }
        #endregion

        Assert.Empty(warnings);
    }

    [Fact]
    public void Threads()
    {
        using SampleFiles files = new();

        #region video-threads
        // Frame threads are on where MaxParallelism is above 1 (the processor count unless you set it): several frames decode
        // at once. MaxFramesInFlight caps how many, and with them the memory; LowDelay = true decodes one frame at a time.
        MediaContext context = MediaContext.Default with { Egami = EgamiContext.Default with { MaxParallelism = 8 } };
        VideoReaderOptions options = new() { Decoder = new VideoDecoderOptions { MaxFramesInFlight = 4 } };
        using VideoReader reader = VideoReader.Open("movie.webm", options, context);
        int frames = 0;
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                frames++;
            }
        }
        #endregion

        Assert.True(frames > 0);
    }

    [Fact]
    public void Containers()
    {
        using SampleFiles files = new();

        #region video-containers
        // The containers, by name or extension, and headerless raw frames in a layout you give.
        ContainerFormat? webm = MediaContext.Default.FindContainer("webm");
        bool known = webm is MatroskaFormat && MediaContext.Default.FindContainer("avi") is AviFormat
            && MediaContext.Default.FindContainer("ivf") is IvfFormat && MediaContext.Default.FindContainer("y4m") is Y4mFormat;

        VideoTrackInfo track = new()
        {
            Number = 1,
            Kind = TrackKind.Video,
            CodecId = CodecIds.Uncompressed,
            FourCC = "I420",
            TimeBase = new Rational(1, 25),
            FrameRate = new Rational(25, 1),
            Width = 64,
            Height = 48,
        };
        using MemoryStream frames = new(new byte[64 * 48 * 3 / 2 * 2]);
        using IDemuxer raw = RawVideo.OpenDemuxer(frames, track);
        #endregion

        Assert.True(known);
        Assert.NotNull(raw.ReadPacket());
    }

    [Fact]
    public void Mp4()
    {
        using SampleFiles files = new();

        #region video-mp4
        // MP4 and QuickTime files read like any other: rotation from the display matrix, the start timecode, edit lists applied.
        MediaInfo phone = MediaFile.Probe("phone.mov");
        Console.WriteLine($"{phone.FormatName}: turn {phone.VideoTrack!.Orientation} to show upright");
        Console.WriteLine($"starts at timecode {MediaFile.Probe("camera.mov").Timecode}");

        // Frames come out as coded; AutoOrient turns each one upright.
        using (VideoReader reader = VideoReader.Open("phone.mov", new VideoReaderOptions { AutoOrient = true }))
        {
            using VideoFrame<Rgb8> upright = reader.ReadFrames<Rgb8>().First();
            Console.WriteLine($"{reader.Track.Width}x{reader.Track.Height} coded, {upright.Raster.Width}x{upright.Raster.Height} shown");
        }

        // Writing MP4: moov before the media (the file plays while it downloads), tags, chapters and cover art kept.
        MediaFile.Remux("movie.webm", "movie.mp4");
        MediaFile.Remux("metadata.mkv", "metadata.mp4");

        // mov_text subtitles: each packet's text and style runs.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("subtitled.mp4");
        TrackInfo subtitles = demuxer.Tracks.First(t => t.CodecId == CodecIds.MovText);
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber == subtitles.Number)
                {
                    MovTextSample text = MovTextSample.Parse(packet.Data.Span);
                    Console.WriteLine($"{packet.Timestamp.ToTimeSpan()}: {text.Text} ({text.Styles.Count} styles)");
                }
            }
        }
        #endregion

        Assert.Equal(Egami.Metadata.ImageOrientation.Rotate270, phone.VideoTrack.Orientation);
        Assert.Equal("MP4", MediaFile.Probe("movie.mp4").FormatName);
        Assert.Equal(2, MediaFile.Probe("metadata.mp4").Chapters.Count);
    }

    [Fact]
    public void QuickTime()
    {
        using SampleFiles files = new();
        using Raster<Rgb8> duck = Raster.Load<Rgb8>("duck.png");

        #region video-mov
        // A .mov output is a QuickTime movie: H.264, HEVC, Motion JPEG, AAC, ALAC, PCM and uncompressed video, with QuickTime's
        // own sound and video descriptions. Tracks read from a .mov in any other codec, such as a timecode, go back unchanged.
        MediaFile.Remux("camera.avi", "camera.mov");
        MediaFile.Remux("phone.mov", "phone-copy.mov");

        // moov after the media, straight to the file; ISO MP4 when named so.
        MediaContext moovLast = MediaContext.Default.WithContainer(new MovFormat { MoovAtEnd = true });
        MediaFile.Remux("camera.avi", "camera-end.mov", context: moovLast);
        using (Stream source = File.OpenRead("camera.avi"))
        using (Stream mp4 = File.Create("camera.mp4"))
        {
            MediaFile.Remux(source, mp4, "MP4", leaveOpen: true);
        }

        // Uncompressed 8-bit 4:2:2 for editing applications, stored as 2vuy (10-bit 4:2:2 frames as v210).
        VideoWriterOptions options = new() { Codec = RawVideoCodec.Instance, ChromaFormat = ChromaFormat.Yuv422, FrameRate = new Rational(25, 1) };
        using (VideoWriter writer = VideoWriter.Create("duck.mov", options))
        {
            writer.WriteFrame(duck);
        }

        // Lossless, for editing applications: QuickTime Animation (run lengths of what changed; alpha is kept), or PNG.
        using (VideoWriter writer = VideoWriter.Create("duck-animation.mov", new VideoWriterOptions { Codec = VideoCodecs.QuickTimeAnimation }))
        {
            writer.WriteFrame(duck);
        }

        // A codec QuickTime cannot hold is refused, and the message names the format to use instead.
        try
        {
            MediaFile.Remux("movie.webm", "movie.mov");
        }
        catch (NotSupportedException e)
        {
            Console.WriteLine(e.Message);
        }
        #endregion

        Assert.Equal("QuickTime", MediaFile.Probe("camera.mov").FormatName);
        Assert.Equal("QuickTime", MediaFile.Probe("camera-end.mov").FormatName);
        Assert.Equal("MP4", MediaFile.Probe("camera.mp4").FormatName);
        Assert.Equal(Egami.Metadata.ImageOrientation.Rotate270, MediaFile.Probe("phone-copy.mov").VideoTrack!.Orientation);
        Assert.False(File.Exists("movie.mov"));
    }

    [Fact]
    public void ReferenceMovies()
    {
        using SampleFiles files = new();

        #region video-reference-movie
        // A reference movie holds no media: it points to other movies. Nothing is opened unless you say how.
        foreach (ReferenceMovie reference in MediaFile.Probe("reference.mov").ReferenceMovies)
        {
            Console.WriteLine($"{reference.Url}: quality {reference.Quality}, {reference.DataRate} bits a second");
        }

        // The URL comes from the file, so check it: here only a plain file name in the reference movie's own folder is opened.
        string folder = Path.GetFullPath(".");
        MovFormat following = new()
        {
            OpenReference = (reference, cancellationToken) =>
            {
                string? name = reference.Url;
                string? path = name is not null && name == Path.GetFileName(name) ? Path.Combine(folder, name) : null;
                return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
            },
        };
        MediaContext context = MediaContext.Default.WithContainer(following);

        // The best alternative that opened: its tracks and packets, as if you had opened it.
        MediaFile.Remux("reference.mov", "best.mov", context: context);
        #endregion

        Assert.Equal(3, MediaFile.Probe("reference.mov").ReferenceMovies.Count);
        Assert.Single(MediaFile.Probe("best.mov").Tracks);
    }

    [Fact]
    public void MpegTransportStreams()
    {
        using SampleFiles files = new();

        #region video-mpegts
        // A recording with two programs: the first with video is read, its streams as tracks with their languages.
        MediaInfo info = MediaFile.Probe("recording.ts");
        foreach (TrackInfo track in info.Tracks)
        {
            Console.WriteLine($"{track.Number}: {track.CodecId} {track.Language}");
        }

        // Times start at zero; the file's own start, in seconds, is in a tag.
        Console.WriteLine(info.Tags["start_time"]); // 1.400000

        // Another program by its program_number, copied to Matroska without decoding.
        MediaContext second = MediaContext.Default.WithContainer(new MpegTsFormat { ProgramNumber = 2 });
        MediaFile.Remux("recording.ts", "second.mkv", context: second);
        #endregion

        Assert.Equal("MPEG-TS", info.FormatName);
        Assert.Equal([CodecIds.Avc, CodecIds.Aac], info.Tracks.Select(t => t.CodecId));
        Assert.Equal([CodecIds.Hevc, CodecIds.Mp2], MediaFile.Probe("second.mkv").Tracks.Select(t => t.CodecId));
    }

    [Fact]
    public void TransportStreamToMp4()
    {
        using SampleFiles files = new();

        #region video-mpegts-to-mp4
        // The packets are copied, not decoded: H.264 and HEVC get the avcC or hvcC record MP4 needs from their parameter sets.
        MediaFile.Remux("recording.ts", "recording.mp4");

        // MP4 cannot hold every broadcast stream (MPEG audio layer II, DTS, TrueHD, DVB subtitles); Matroska holds them all.
        MediaFile.Remux("recording.ts", "recording.mkv");
        #endregion

        using IDemuxer copy = MediaFile.OpenDemuxer("recording.mp4");
        Assert.Equal([CodecIds.Avc, CodecIds.Aac], copy.Tracks.Select(t => t.CodecId));
        Assert.Equal(1, copy.Info.VideoTrack!.CodecPrivate.Span[0]);
        Assert.Equal(2, MediaFile.Probe("recording.mkv").Tracks.Count);
    }

    [Fact]
    public void HttpLiveStreaming()
    {
        using SampleFiles files = new();

        #region video-hls
        // A multivariant playlist: the highest-bandwidth variant is read, with its audio and subtitle renditions as tracks.
        MediaInfo info = MediaFile.Probe("stream/master.m3u8");
        foreach (TrackInfo track in info.Tracks)
        {
            Console.WriteLine($"{track.Number}: {track.CodecId} {track.Language}");
        }

        // The variants on offer, and the one read, are in tags.
        Console.WriteLine(info.Tags["hls_variant_1"]); // bandwidth=135359 resolution=160x120 ...

        // Segments are copied into one Matroska file without decoding.
        MediaFile.Remux("stream/master.m3u8", "stream.mkv");
        #endregion

        Assert.Equal("HLS", info.FormatName);
        Assert.Equal([CodecIds.Avc, CodecIds.Aac, CodecIds.WebVtt], info.Tracks.Select(t => t.CodecId));
        Assert.Equal("0", info.Tags["hls_variant"]);
        Assert.Equal(3, MediaFile.Probe("stream.mkv").Tracks.Count);
    }

    [Fact]
    public void HlsVariants()
    {
        using SampleFiles files = new();

        #region video-hls-variant
        // Read the best variant no taller than 120 lines instead of the highest bandwidth.
        MediaContext small = MediaContext.Default.WithContainer(new HlsFormat { Variant = HlsVariantSelector.MaxHeight(120) });
        MediaInfo info = MediaFile.Probe("stream/master.m3u8", small);
        Console.WriteLine(info.Tags["hls_variant"]); // 1
        #endregion

        Assert.Equal(120, info.Tracks.OfType<VideoTrackInfo>().Single().Height);
    }

    [Fact]
    public void HlsPlaylists()
    {
        using SampleFiles files = new();

        #region video-hls-playlist
        // The playlist itself, without reading any media: variants, renditions and segments.
        string path = Path.GetFullPath("stream/master.m3u8");
        HlsPlaylist master = HlsPlaylist.Parse(File.ReadAllText(path), new Uri(path));
        foreach (HlsVariant variant in master.Variants)
        {
            Console.WriteLine($"{variant.Width}x{variant.Height} {variant.Bandwidth} b/s {variant.Uri}");
        }

        foreach (HlsRendition rendition in master.Renditions.Where(r => r.Type == HlsRenditionType.Audio))
        {
            Console.WriteLine($"audio {rendition.Name} ({rendition.Language}) in group {rendition.GroupId}");
        }

        HlsPlaylist media = HlsPlaylist.Parse(File.ReadAllText(master.Variants[0].Uri.LocalPath), master.Variants[0].Uri);
        Console.WriteLine($"{media.PlaylistType}: {media.Segments.Count} segments, {media.Duration.Seconds:0.0} s");
        foreach (HlsSegment segment in media.Segments)
        {
            // Byte ranges, the initialization section (fragmented MP4) and keys, where the playlist gives them.
            bool encrypted = segment.Keys.Any(key => key.Method != "NONE");
            Console.WriteLine($"{segment.Uri} {segment.Duration.Seconds:0.000} s {segment.Range} {segment.Map?.Uri} {encrypted}");
        }
        #endregion

        Assert.True(master.IsMultivariant);
        Assert.Equal(2, master.Variants.Count);
        Assert.Equal(2, master.Renditions.Count);
        Assert.Equal(3, media.Segments.Count);
        Assert.Equal(HlsPlaylistType.Vod, media.PlaylistType);
    }

    [Fact]
    public async Task HlsOverHttp()
    {
        using SampleFiles files = new();
        HttpMessageHandler handler = new FolderServer(Path.GetFullPath("stream"));

        #region video-hls-http
        // A client of your own, for headers, a proxy or timeouts; here its handler answers from a folder instead of a server.
        HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Add("Authorization", "Bearer sample-token");
        MediaContext context = MediaContext.Default.WithContainer(new HlsFormat { HttpClient = client, MaxRetries = 5 });

        // The token cancels the open, every segment request and the reloads of a live playlist. The asynchronous calls await
        // each request, retry and reload, so no thread waits on the network.
        using CancellationTokenSource stop = new(TimeSpan.FromMinutes(10));
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(new Uri("https://media.example/show/master.m3u8"), context, stop.Token);
        Console.WriteLine(demuxer.Info.Tags["hls_playlist_type"]); // VOD, EVENT or LIVE
        while (await demuxer.ReadPacketAsync(stop.Token) is { } packet)
        {
            packet.Dispose();
        }
        #endregion

        Assert.Equal(3, demuxer.Tracks.Count);
        Assert.Equal("VOD", demuxer.Info.Tags["hls_playlist_type"]);
    }

    /// <summary>Answers GET requests for https://media.example/show/... from a folder.</summary>
    private sealed class FolderServer(string folder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer sample-token", request.Headers.Authorization?.ToString());
            string path = Path.Combine(folder, request.RequestUri!.AbsolutePath["/show/".Length..]);
            return Task.FromResult(File.Exists(path)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(path)), RequestMessage = request }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }

    [Fact]
    public void HlsResolver()
    {
        using SampleFiles files = new();

        #region video-hls-open
        // A playlist that names its files on a server, kept here in a local folder: Open gives each playlist, segment, key and
        // initialization section as a stream, starting at its byte range when it has one.
        string folder = Path.GetFullPath("stream");
        HlsFormat hls = new()
        {
            BaseUri = new Uri("https://media.example/show/master.m3u8"),
            Open = (HlsRequest request, CancellationToken cancel) =>
            {
                Console.WriteLine($"{request.Kind}: {request.Uri}");
                Stream file = File.OpenRead(Path.Combine(folder, request.Uri.AbsolutePath["/show/".Length..]));
                if (request.Range is HlsByteRange range)
                {
                    file.Position = range.Offset;
                }

                return Task.FromResult(file);
            },
        };

        using Stream playlist = File.OpenRead("stream/master.m3u8");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(playlist, MediaContext.Default.WithContainer(hls));
        while (demuxer.ReadPacket() is { } packet)
        {
            packet.Dispose();
        }
        #endregion

        Assert.Equal(3, demuxer.Tracks.Count);
    }

    [Fact]
    public void QuickTimeTimecodeAndKeys()
    {
        using SampleFiles files = new();

        #region video-mov-timecode
        // A timecode track from 01:00:00:00, counted at the video's frame rate ("01:00:00;00" for drop frame at 29.97).
        MediaContext timecode = MediaContext.Default.WithContainer(new MovFormat { StartTimecode = "01:00:00:00" });
        MediaFile.Remux("camera.avi", "camera-tc.mov", context: timecode);
        Console.WriteLine(MediaFile.Probe("camera-tc.mov").Timecode); // 01:00:00:00

        // Tags with one of Apple's keys (TITLE, DATE, LOCATION, MAKE, MODEL, ENCODER, ...) are QuickTime meta keys too, such as
        // com.apple.quicktime.make; a tag named with an Apple key is written as that key.
        using (IDemuxer demuxer = MediaFile.OpenDemuxer("camera.avi"))
        {
            MediaMetadata metadata = demuxer.Info.Metadata with
            {
                Tags = new Dictionary<string, string>
                {
                    ["TITLE"] = "Harbour",
                    ["MAKE"] = "Egami",
                    ["LOCATION"] = "+59.9070+010.7530/",
                    ["com.apple.quicktime.rating.user"] = "5",
                },
            };
            using IMuxer muxer = MediaFile.CreateMuxer("harbour.mov", demuxer.Tracks, timecode, metadata);
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    muxer.WritePacket(packet);
                }
            }

            muxer.Finish();
        }

        Console.WriteLine(MediaFile.Probe("harbour.mov").Tags["MAKE"]); // Egami
        #endregion

        Assert.Equal("01:00:00:00", MediaFile.Probe("camera-tc.mov").Timecode);
        MediaInfo harbour = MediaFile.Probe("harbour.mov");
        Assert.Equal("01:00:00:00", harbour.Timecode);
        Assert.Equal("Harbour", harbour.Tags["TITLE"]);
        Assert.Equal("5", harbour.Tags["com.apple.quicktime.rating.user"]);
    }

    [Fact]
    public void Mp4Fragments()
    {
        using SampleFiles files = new();
        using CancellationTokenSource cts = new();

        #region video-fragments
        // Fragmented MP4: moov first with only the setup, then the media in two-second moof and mdat pairs as it comes. A
        // stream that cannot seek, such as a blob upload, gets it by default, with an mp4-fragmented warning.
        using (Stream source = File.OpenRead("movie.webm"))
        using (Stream upload = File.Create("movie.mp4"))
        {
            MediaFile.Remux(source, upload, "mp4", leaveOpen: true, cancellationToken: cts.Token);
        }

        // Ask for fragments on any output, with other cuts: here a fragment a second, at most 8 MB.
        Mp4Format fragmented = new() { Fragments = new Mp4FragmentOptions { Duration = TimeSpan.FromSeconds(1), MaxBytes = 8 << 20 } };
        MediaContext context = MediaContext.Default.WithContainer(fragmented);
        MediaFile.Remux("movie.webm", "fragmented.mp4", context: context, cancellationToken: cts.Token);

        // Or keep flat MP4 on forward-only streams, the media waiting in a temporary file until moov is written.
        MediaContext flat = MediaContext.Default.WithContainer(new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile });
        #endregion

        Assert.NotNull(flat);

        Assert.True(File.ReadAllBytes("fragmented.mp4").AsSpan().IndexOf("moof"u8) > 0);
    }

    [Fact]
    public void Mp4Segments()
    {
        using SampleFiles files = new();

        #region video-segments
        // HLS and DASH: an init segment and six-second media segments a track, master.m3u8 and manifest.mpd, in a folder.
        // Another constructor takes a Func<string, Stream> that opens each file, for blob storage.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        using (Mp4SegmentWriter writer = new("stream", demuxer.Tracks, options: new Mp4SegmentOptions { SegmentDuration = TimeSpan.FromSeconds(6) }))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    writer.WritePacket(packet);
                }
            }
        }
        #endregion

        Assert.True(File.Exists(Path.Combine("stream", "master.m3u8")));
        Assert.True(File.Exists(Path.Combine("stream", "manifest.mpd")));
        Assert.True(File.Exists(Path.Combine("stream", "video1-init.mp4")));
    }

    [Fact]
    public void HlsLive()
    {
        using SampleFiles files = new();

        #region video-hls-live
        // Live HLS: each playlist is rewritten after every segment and lists the last six; segments that left the window are
        // deleted a window later. The segments are encrypted with AES-128 under a random key, written as key1.key.
        HlsWriteOptions hls = new()
        {
            PlaylistType = HlsPlaylistType.None,
            WindowSegments = 6,
            DeleteOldSegments = true,
            ProgramDateTime = DateTimeOffset.UtcNow,
            Encryption = new HlsEncryption(),
        };
        Mp4SegmentOptions options = new() { SegmentDuration = TimeSpan.FromSeconds(2), Playlists = SegmentPlaylists.Hls, Hls = hls };
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        using (Mp4SegmentWriter writer = new("live", demuxer.Tracks, options: options))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    writer.WritePacket(packet);
                }
            }
        }
        #endregion

        Assert.True(File.Exists(Path.Combine("live", "key1.key")));
        Assert.Contains("#EXT-X-KEY:METHOD=AES-128", File.ReadAllText(Path.Combine("live", "video1.m3u8")), StringComparison.Ordinal);
        Assert.EndsWith("#EXT-X-ENDLIST\n", File.ReadAllText(Path.Combine("live", "video1.m3u8")), StringComparison.Ordinal);
    }

    [Fact]
    public void HlsPackage()
    {
        using SampleFiles files = new();

        #region video-hls-packager
        // Each video track a variant, each audio track an alternative audio rendition: every rendition gets a folder of its own
        // (120p/, audio/), and master.m3u8 lists them with their measured bandwidths. Packets of other encodes of the same video,
        // given as more video tracks, become more variants.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("movie.webm");
        HlsPackagerOptions options = new() { SegmentDuration = TimeSpan.FromSeconds(2) };
        using (HlsPackager packager = new("packaged", demuxer.Tracks, options: options))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    packager.WritePacket(packet);
                }
            }
        }
        #endregion

        Assert.Contains("#EXT-X-STREAM-INF:", File.ReadAllText(Path.Combine("packaged", "master.m3u8")), StringComparison.Ordinal);
    }

    [Fact]
    public void HlsLadderSample()
    {
        using SampleFiles files = new();

        #region video-hls-ladder
        // Encode a ladder in one pass: decoded once, scaled to each rung, encoded with keyframes at the same frames so players can
        // switch at any segment. With Egami.Video.H264 the rungs are H.264; the audio is encoded once in AAC.
        MediaContext context = MediaContext.Default.WithH264();
        VideoTrackInfo source = MediaFile.Probe("movie.webm").VideoTrack!;
        HlsLadder ladder = HlsLadder.FromSource(source.Height); // 1080p, 720p, 480p and 360p as far as the source goes
        ladder = new HlsLadder([new HlsRung(120, 400_000), new HlsRung(60, 150_000)]); // or your own rungs
        HlsLadderOptions options = new() { Packager = new HlsPackagerOptions { SegmentDuration = TimeSpan.FromSeconds(1) } };
        ladder.Write("movie.webm", "ladder", options, context);
        #endregion

        Assert.Equal(2, HlsPlaylist.Parse(File.ReadAllText(Path.Combine("ladder", "master.m3u8"))).Variants.Count);
    }

    [Fact]
    public void ReadAv1()
    {
        using SampleFiles files = new();

        #region video-av1
        // AV1 from WebM, Matroska, MP4 or IVF reads like any other video: 10 and 12-bit streams give 16-bit planes.
        using (VideoReader reader = VideoReader.Open("av1.webm"))
        {
            foreach (YuvVideoFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    Console.WriteLine($"{frame.Timestamp}: {frame.Width}x{frame.Height}, {frame.Raster.BitDepth} bit {frame.Raster.ChromaFormat}, {frame.Color}");
                }
            }
        }

        // The frames as coded, without the film grain the stream asks for; broken units are skipped to the next key frame and
        // reported as Av1.CorruptFrame or Av1.MissingReference, or repeat the last good frame with Conceal.
        VideoReaderOptions options = new()
        {
            Decoder = new VideoDecoderOptions { ApplyFilmGrain = false },
            Errors = DecodeErrorMode.Conceal,
        };
        using VideoReader plain = VideoReader.Open("av1.webm", options);
        using YuvVideoFrame first = plain.ReadFrame()!;
        #endregion

        Assert.Equal(10, first.Raster.BitDepth);
        Assert.Same(Av1Codec.Instance, VideoCodecs.Av1);
    }

    [Fact]
    public void ReadFfv1()
    {
        using SampleFiles files = new();
        List<EgamiDiagnostic> reported = [];
        MediaContext context = MediaContext.Default with { Egami = EgamiContext.Default with { Diagnostics = reported.Add } };

        #region video-ffv1
        // FFV1 archives from Matroska or AVI read like any other video. A 10-bit master gives 16-bit planes holding 10 bits;
        // the track says the depth and subsampling before any frame is decoded.
        using VideoReader reader = VideoReader.Open("master.mkv", new VideoReaderOptions { Errors = DecodeErrorMode.Conceal }, context);
        Console.WriteLine($"{reader.Track.CodecId}: {reader.Track.BitDepth} bit {reader.Track.ChromaFormat}");
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                Console.WriteLine($"{frame.Timestamp}: {frame.Raster.BitDepth} bit {frame.Raster.ChromaFormat}");
            }
        }

        // Every slice's CRC is checked: a damaged one is reported as Ffv1.SliceCrc and, with Conceal, shows the last good frame.
        Console.WriteLine($"{reported.Count(d => d.Id == "Ffv1.SliceCrc")} damaged slices");
        #endregion

        Assert.Equal(CodecIds.Ffv1, reader.Track.CodecId);
        Assert.Equal(10, reader.Track.BitDepth);
        Assert.Empty(reported);
    }

    [Fact]
    public void VerifyFfv1()
    {
        using SampleFiles files = new();

        #region video-ffv1-verify
        // Check an archive's fixity without decoding pictures: the configuration record's CRC and every slice's.
        Ffv1VerifyResult result = Ffv1Codec.Verify("master.mkv");
        Console.WriteLine($"{result.Frames} frames, {result.Slices} slices checked: {(result.IsIntact ? "intact" : "damaged")}");
        foreach (Ffv1VerifyError error in result.Errors)
        {
            Console.WriteLine($"frame {error.Frame} at {error.Timestamp}, slice {error.Slice}: {error.Problem}");
        }
        #endregion

        Assert.True(result.IsIntact);
        Assert.True(result.HasSliceCrcs);
    }

    [Fact]
    public void SplitAv1Packets()
    {
        using SampleFiles files = new();

        #region video-av1-packets
        // An AV1 packet is a temporal unit: split it into its frames and join them back; build the av1C an MP4 or Matroska
        // track needs from its sequence header.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("clip-av1.ivf");
        using EncodedPacket packet = demuxer.ReadPacket()!;
        IReadOnlyList<ReadOnlyMemory<byte>> frames = Av1Packets.SplitFrames(packet.Data);
        byte[] unit = Av1Packets.MergeFrames(frames);
        byte[]? av1C = Av1Packets.ExtractConfig(packet.Data.Span);
        Console.WriteLine($"{frames.Count} frames, av1C of {av1C?.Length} bytes");
        #endregion

        Assert.Equal(packet.Data.ToArray(), unit);
        Assert.Equal(demuxer.Tracks[0].CodecPrivate.ToArray(), av1C);
    }

    [Fact]
    public void RawAv1()
    {
        using SampleFiles files = new();

        #region video-av1-raw
        // Raw AV1 streams have no timestamps: frames are timed at the format's frame rate, 30 a second unless you register another.
        MediaContext context = MediaContext.Default.WithContainer(new Av1ObuFormat { FrameRate = new Rational(24, 1) });

        // An IVF clip to a low-overhead .obu file (what aomdec and dav1d read) and to Annex B, then read back.
        MediaFile.Remux("clip-av1.ivf", "clip.obu");
        using (IDemuxer demuxer = MediaFile.OpenDemuxer("clip-av1.ivf"))
        using (IMuxer annexB = Av1AnnexBFormat.Instance.CreateMuxer(File.Create("clip-annexb.obu"), demuxer.Tracks, MediaContext.Default, leaveOpen: false))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    annexB.WritePacket(packet);
                }
            }
        }

        using VideoReader reader = VideoReader.Open("clip.obu", context: context);
        Console.WriteLine($"{MediaFile.Probe("clip-annexb.obu").FormatName}; {reader.Track.FrameRate} fps");
        #endregion

        Assert.Equal("AV1 Annex B", MediaFile.Probe("clip-annexb.obu").FormatName);
        Assert.Equal(new Rational(24, 1), reader.Track.FrameRate);
        Assert.Equal(12, reader.ReadFrames().Select(f => { f.Dispose(); return 0; }).Count());
    }

    [Fact]
    public void Av1Headers()
    {
        using SampleFiles files = new();

        #region video-av1-headers
        // An AV1 frame header depends on the frames before it: a CodecHeaderReader reads the packets in order and lists each whole.
        using IDemuxer demuxer = MediaFile.OpenDemuxer("av1.webm");
        using CodecHeaderReader headers = new(demuxer.Tracks[0]);
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                IReadOnlyList<CodecHeaderField> fields = headers.Describe(packet);
                Console.WriteLine(string.Join(", ", fields.Where(f => f.Name is "frame_type" or "order_hint" or "base_q_idx").Select(f => $"{f.Name} = {f.Value}")));
            }
        }
        #endregion

        demuxer.Seek(MediaTime.Zero);
        headers.Reset();
        using EncodedPacket first = demuxer.ReadPacket()!;
        Assert.Contains(headers.Describe(first), f => f.Name == "base_q_idx");
    }

    /// <summary>A stream that reads forward only, like a network response.</summary>
    private sealed class NetworkResponse(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
