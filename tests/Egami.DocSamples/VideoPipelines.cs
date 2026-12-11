using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Video;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.DocSamples;

[Collection("Samples")]
public class VideoPipelines
{
    [Fact]
    public void Pipeline()
    {
        using SampleFiles files = new();
        List<double> reports = [];
        List<MediaWarning> warnings = [];

        // A cloud blob's read stream (seekable) and upload streams (forward only) stand in as a MemoryStream and UploadStreams.
        using MemoryStream input = new(File.ReadAllBytes("upload.mp4"));
        using MemoryStream large = new();
        using MemoryStream small = new();
        using MemoryStream poster = new();
        using (UploadStream largeUpload = new(large))
        using (UploadStream smallUpload = new(small))
        {
            Transcode(input, largeUpload, smallUpload, poster, new Inline(reports.Add), warnings.Add, CancellationToken.None);
        }

        Assert.Empty(warnings);
        foreach ((MemoryStream output, int width) in new[] { (large, 128), (small, 64) })
        {
            VideoTrackInfo track = Check(output, width, width * 3 / 4, 25);
            Assert.Equal(new Rational(25, 1), track.FrameRate);
            output.Position = 0;
            AudioTrackInfo audio = Assert.Single(MediaFile.Probe(output).Tracks.OfType<AudioTrackInfo>());
            Assert.Equal(CodecIds.Aac, audio.CodecId);
        }

        poster.Position = 0;
        using Raster<Rgb8> picture = Raster.Load<Rgb8>(poster);
        Assert.Equal((160, 120), (picture.Width, picture.Height));
        Assert.NotEmpty(reports);
        Assert.Equal(reports.Order(), reports);
        Assert.Equal(1.0, reports[^1]);
    }

    [Fact]
    public void PipelineTurnsSidewaysVideo()
    {
        using SampleFiles files = new();

        // Motion JPEG, 160x120 coded, shown turned a quarter: 120x160.
        using FileStream input = File.OpenRead("phone.mov");
        Assert.Equal(ImageOrientation.Rotate270, MediaFile.Probe(input).VideoTrack!.Orientation);
        input.Position = 0;
        using MemoryStream large = new();
        using MemoryStream small = new();
        using MemoryStream poster = new();
        Transcode(input, large, small, poster, null, null, CancellationToken.None);

        Check(large, 128, 170, 25);
        Check(small, 64, 86, 25);
        poster.Position = 0;
        Egami.Formats.RasterInfo shown = Raster.Probe(poster);
        Assert.Equal((120, 160), (shown.Width, shown.Height));
    }

    [Fact]
    public void PipelineToneMapsHdr()
    {
        using SampleFiles files = new();

        // HEVC Main 10 with PQ: the RGB step tone maps it to SDR.
        using FileStream input = File.OpenRead("hdr10.mp4");
        using MemoryStream large = new();
        using MemoryStream small = new();
        using MemoryStream poster = new();
        Transcode(input, large, small, poster, null, null, CancellationToken.None);

        Assert.True(Check(large, 128, 104, null).Color is not { TransferCharacteristics: 16 });
        poster.Position = 0;
        Assert.Equal("PNG", Raster.Probe(poster).Format.Name);
    }

    [Fact]
    public void Cancel()
    {
        using SampleFiles files = new();
        using MemoryStream input = new(File.ReadAllBytes("upload.mp4"));
        using CancellationTokenSource cts = new();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => Transcode(input, new MemoryStream(), new MemoryStream(), new MemoryStream(), null, null, cts.Token));
    }

    [Fact]
    public void TranscodeOutputs()
    {
        using SampleFiles files = new();
        using MemoryStream large = new();
        using MemoryStream small = new();
        using MemoryStream poster = new();
        using (Stream upload = File.OpenRead("upload.mp4"))
        {
            TranscodeOutputsSample(upload, large, small, poster, CancellationToken.None);
        }

        // The same bytes as the hand-written loop above.
        using MemoryStream handLarge = new();
        using MemoryStream handSmall = new();
        using MemoryStream handPoster = new();
        using (MemoryStream input = new(File.ReadAllBytes("upload.mp4")))
        {
            Transcode(input, handLarge, handSmall, handPoster, null, null, CancellationToken.None);
        }

        Assert.Equal(handLarge.ToArray(), large.ToArray());
        Assert.Equal(handSmall.ToArray(), small.ToArray());
        Check(large, 128, 96, 25);
        poster.Position = 0;
        Egami.Formats.RasterInfo still = Raster.Probe(poster);
        Assert.Equal((160, 120), (still.Width, still.Height));
    }

    [Fact]
    public void TranscodeOutputsFlagsSidewaysVideoAndToneMapsHdr()
    {
        using SampleFiles files = new();
        MediaContext context = MediaContext.Default.WithH264().WithHevc();
        VideoWriterOptions h264 = new() { Codec = H264Codec.Instance, Quality = 54 };
        foreach ((string name, int width, int height, ImageOrientation orientation) in new[]
        {
            ("phone.mov", 128, 96, ImageOrientation.Rotate270),
            ("hdr10.mp4", 128, 106, ImageOrientation.Normal),
        })
        {
            using MemoryStream output = new();
            using FileStream input = File.OpenRead(name);
            TranscodeResult result = MediaFile.Transcode(input, [TranscodeOutput.Video(output, "mp4", h264, maxWidth: 128, maxHeight: 128, leaveOpen: true)], context: context);
            TranscodeOutputResult written = result.Outputs[0];
            Assert.Equal((width, height, orientation), (written.Width, written.Height, written.Orientation));
            output.Position = 0;
            using VideoReader reader = VideoReader.Open(output, context: context, leaveOpen: true);
            Assert.Equal(orientation, reader.Track.Orientation);
            using YuvVideoFrame frame = reader.ReadFrame()!;
            Assert.Equal(8, frame.Raster.BitDepth);
        }
    }

    [Fact]
    public async Task TranscodeOutputsAsync()
    {
        using SampleFiles files = new();
        using MemoryStream large = new();
        using MemoryStream poster = new();

        #region video-transcode-outputs-async
        // A cloud blob's read stream: only the headers are fetched before the job starts, asynchronously; then each packet read
        // and each output's writes are awaited.
        await using Stream blob = File.OpenRead("upload.mp4");
        TranscodeResult result = await MediaFile.TranscodeAsync(
            blob,
            [
                TranscodeOutput.Video(large, "mp4", new VideoWriterOptions { Codec = H264Codec.Instance }, maxWidth: 128, leaveOpen: true),
                TranscodeOutput.Still(poster, "jpg", MediaTime.FromSeconds(0.5), leaveOpen: true),
            ],
            context: MediaContext.Default.WithH264());
        #endregion

        Assert.Equal(2, result.Outputs.Count);
        Assert.True(large.Length > 0);
        Assert.True(poster.Length > 0);
    }

    [Fact]
    public async Task RemuxAsync()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        #region video-remux-async
        // From one blob to another in a request handler: every packet read and write is awaited, so no thread waits on the
        // network. The streams here stand for a blob's read and write streams.
        await using Stream source = File.OpenRead("upload.mp4");
        await using Stream target = File.Create("upload.mkv");
        long packets = await MediaFile.RemuxAsync(source, target, "mkv", leaveOpen: true, cancellationToken: cancellationToken);
        #endregion

        Assert.True(packets > 0);
        Assert.True(target.Length > 0);
    }

    [Fact]
    public async Task ReadAndWriteAsync()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using MemoryStream output = new();

        #region video-read-write-async
        // Frames from one stream into another: decoding and encoding run on the thread that resumes, and only the packet
        // reads and writes are awaited.
        await using Stream source = File.OpenRead("movie.webm");
        await using VideoReader reader = await VideoReader.OpenAsync(source, cancellationToken: cancellationToken);
        await using VideoWriter writer = VideoWriter.Create(output, "webm", new VideoWriterOptions { Codec = VideoCodecs.Vp9, Effort = 0 }, leaveOpen: true);
        await foreach (YuvVideoFrame frame in reader.ReadFramesAsync(cancellationToken))
        {
            using (frame)
            {
                await writer.WriteFrameAsync(frame, cancellationToken);
            }
        }

        await writer.FinishAsync(cancellationToken);
        #endregion

        Assert.True(output.Length > 0);
    }

    [Fact]
    public async Task HlsLadderAsync()
    {
        using SampleFiles files = new();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        #region video-hls-ladder-async
        // A ladder written through a stream function, as to blob storage: the packager's writes are awaited, each file through
        // its stream's asynchronous members.
        HlsLadder ladder = new([new HlsRung(120, 400_000), new HlsRung(60, 150_000)]);
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9, Effort = 0 };
        await ladder.WriteAsync(
            "movie.webm",
            name =>
            {
                string path = Path.Combine("blobs", name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return File.Create(path); // a blob's write stream
            },
            options,
            cancellationToken: cancellationToken);
        #endregion

        Assert.Equal(2, HlsPlaylist.Parse(File.ReadAllText(Path.Combine("blobs", "master.m3u8"))).Variants.Count);
    }

    #region video-transcode-outputs
    // The pipeline above in one call: one demux and one decode, the planes scaled once per size, the audio copied (AAC plays in
    // every browser), a PNG poster, and forward-only outputs written as flat MP4 with moov first.
    internal static TranscodeResult TranscodeOutputsSample(Stream input, Stream largeOutput, Stream smallOutput, Stream posterOutput, CancellationToken cancellationToken)
    {
        MediaContext context = MediaContext.Default
            .WithH264()
            .WithHevc()
            .WithContainer(new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile });
        VideoWriterOptions h264 = new() { Codec = H264Codec.Instance, Quality = 54 }; // About x264's CRF 21.

        // Sizes are fitted inside the box as shown, never enlarged, both sides even. A sideways phone video keeps its frames as
        // stored, with a display matrix that turns them (TranscodeOrientation.Flag); PQ and HLG are tone mapped to SDR.
        return MediaFile.Transcode(
            input,
            [
                TranscodeOutput.Video(largeOutput, "mp4", h264, maxWidth: 128, leaveOpen: true),
                TranscodeOutput.Video(smallOutput, "mp4", h264, maxWidth: 64, leaveOpen: true),
                TranscodeOutput.Still(posterOutput, "png", MediaTime.Zero, leaveOpen: true),
            ],
            new TranscodeOptions { Audio = TranscodeAudio.BrowserSafe },
            context,
            leaveOpen: true,
            cancellationToken);
    }
    #endregion

    /// <summary>Checks an output is flat H.264 MP4 with moov first, of a size, and returns its video track.</summary>
    private static VideoTrackInfo Check(MemoryStream output, int width, int height, int? frames)
    {
        ReadOnlySpan<byte> bytes = output.GetBuffer().AsSpan(0, (int)output.Length);
        Assert.True(bytes.IndexOf("moov"u8) < bytes.IndexOf("mdat"u8));
        Assert.Equal(-1, bytes.IndexOf("moof"u8));
        MediaContext h264 = MediaContext.Default.WithH264();
        output.Position = 0;
        using VideoReader reader = VideoReader.Open(output, context: h264, leaveOpen: true);
        Assert.Equal(CodecIds.Avc, reader.Track.CodecId);
        Assert.Equal((width, height), (reader.Track.Width, reader.Track.Height));
        int count = reader.ReadFrames().Select(f => { f.Dispose(); return 0; }).Count();
        Assert.True(count > 0);
        if (frames is int expected)
        {
            Assert.Equal(expected, count);
        }

        return reader.Track;
    }

    #region video-pipeline
    // One pass over one input stream: a video in, the same video at two sizes out as H.264 MP4 with the audio copied, and a
    // PNG poster. The input is read forwards once; the outputs may be upload streams that cannot seek.
    internal static void Transcode(
        Stream input, Stream largeOutput, Stream smallOutput, Stream posterOutput,
        IProgress<double>? progress, Action<MediaWarning>? warnings, CancellationToken cancellationToken)
    {
        // WithH264() and WithHevc() add those decoders. TempFile keeps a forward-only output flat MP4 with moov first (fast
        // start), the media staged in a temporary file; without it MP4 is written fragmented there.
        MediaContext context = (MediaContext.Default with { Warnings = warnings })
            .WithH264()
            .WithHevc()
            .WithContainer(new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile });

        using IDemuxer demuxer = MediaFile.OpenDemuxer(input, context, leaveOpen: true);
        VideoTrackInfo video = demuxer.Info.VideoTrack ?? throw new InvalidDataException("The file has no video.");
        AudioTrackInfo? audio = demuxer.Info.Tracks.OfType<AudioTrackInfo>().FirstOrDefault();
        double duration = demuxer.Info.Duration?.Seconds ?? 0;

        // The audio track is copied as it is, numbered 1 in the outputs; the video is numbered after it. MP4 holds AAC, MP3,
        // Opus, FLAC, ALAC, AC-3, E-AC-3, Vorbis and PCM; any other audio throws at the first WriteFrame.
        VideoWriterOptions options = new()
        {
            Codec = H264Codec.Instance,
            FrameRate = video.FrameRate ?? new Rational(30, 1), // Frames keep their own timestamps, on a 1/FrameRate clock.
            Quality = 54, // About x264's CRF 21.
            OtherTracks = audio is null ? [] : [audio with { Number = 1 }],
            CancellationToken = cancellationToken,
        };
        using VideoWriter large = VideoWriter.Create(largeOutput, "mp4", options, context, leaveOpen: true);
        using VideoWriter small = VideoWriter.Create(smallOutput, "mp4", options, context, leaveOpen: true);

        // Width and Height are the coded size; a phone video stored sideways is shown turned by its Orientation. The writer
        // has no rotation flag, so frames are turned upright here. Sizes keep the aspect ratio and are even, as H.264 needs.
        bool turned = video.Orientation is not (ImageOrientation.Normal or ImageOrientation.Unknown);
        bool transposed = video.Orientation >= ImageOrientation.Transpose;
        (int shownWidth, int shownHeight) = transposed ? (video.Height, video.Width) : (video.Width, video.Height);
        (int Width, int Height) Fit(int width) => (width, (int)Math.Round(width * (double)shownHeight / shownWidth / 2) * 2);
        (int largeWidth, int largeHeight) = Fit(128);
        (int smallWidth, int smallHeight) = Fit(64);
        YuvRaster? largePlanes = null;
        YuvRaster? smallPlanes = null;
        bool posterDone = false;

        // A writer starts its file with its first frame, so audio waits until then.
        Queue<EncodedPacket> waitingAudio = new();
        using IVideoDecoder decoder = VideoCodecs.CreateDecoder(video, context: context);
        try
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (packet.TrackNumber == video.Number)
                {
                    using (packet)
                    {
                        decoder.Send(packet);
                    }

                    ReceiveFrames();
                }
                else if (packet.TrackNumber == audio?.Number)
                {
                    packet.TrackNumber = 1;
                    waitingAudio.Enqueue(packet);
                    WriteAudio();
                }
                else
                {
                    packet.Dispose();
                }
            }

            decoder.Flush();
            ReceiveFrames();
            WriteAudio();
            large.Finish();
            small.Finish();
            progress?.Report(1);
        }
        finally
        {
            largePlanes?.Dispose();
            smallPlanes?.Dispose();
            while (waitingAudio.TryDequeue(out EncodedPacket? packet))
            {
                packet.Dispose();
            }
        }

        void ReceiveFrames()
        {
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    // PQ (16) and HLG (18) are HDR; above 8 bits the encoder would convert without tone mapping.
                    bool hdr = frame.Color?.TransferCharacteristics is 16 or 18;
                    if (turned || hdr || frame.Raster.BitDepth > 8)
                    {
                        // One RGB step: tone mapped to SDR (BT.2390) by the conversion to sRGB, turned upright, then scaled.
                        using Raster<Rgb8> rgb = frame.ToRaster<Rgb8>(ColorProfile.Srgb);
                        rgb.Metadata.Exif ??= new ExifData();
                        rgb.Metadata.Exif.Orientation = video.Orientation;
                        rgb.Apply(x => x.AutoOrient(), cancellationToken);
                        SavePoster(rgb);
                        using Raster<Rgb8> largeRgb = rgb.Derive(x => x.Resize(largeWidth, largeHeight), cancellationToken);
                        using Raster<Rgb8> smallRgb = rgb.Derive(x => x.Resize(smallWidth, smallHeight), cancellationToken);
                        large.WriteFrame(largeRgb, frame.Timestamp);
                        small.WriteFrame(smallRgb, frame.Timestamp);
                    }
                    else
                    {
                        if (!posterDone)
                        {
                            using Raster<Rgb8> rgb = frame.ToRaster<Rgb8>();
                            SavePoster(rgb);
                        }

                        // 8-bit SDR planes are scaled as they are, with no RGB step, into one raster per size, made at the
                        // first frame and reused.
                        if (largePlanes is null)
                        {
                            largePlanes = frame.Raster.Resize(largeWidth, largeHeight);
                            smallPlanes = frame.Raster.Resize(smallWidth, smallHeight);
                        }
                        else
                        {
                            frame.Raster.ResizeTo(largePlanes);
                            frame.Raster.ResizeTo(smallPlanes!);
                        }

                        // WriteFrame copies the planes into the encoder before it returns, so they can be reused at once.
                        large.WriteFrame(largePlanes, frame.Timestamp);
                        small.WriteFrame(smallPlanes!, frame.Timestamp);
                    }

                    if (duration > 0)
                    {
                        progress?.Report(Math.Clamp(frame.Timestamp.Seconds / duration, 0, 0.99));
                    }
                }
            }

            WriteAudio();
        }

        void SavePoster(Raster<Rgb8> picture)
        {
            if (!posterDone)
            {
                picture.Save(posterOutput, "png");
                posterDone = true;
            }
        }

        void WriteAudio()
        {
            if (large.FrameCount == 0)
            {
                return;
            }

            while (waitingAudio.TryDequeue(out EncodedPacket? packet))
            {
                using (packet)
                {
                    large.WritePacket(packet);
                    small.WritePacket(packet);
                }
            }
        }
    }
    #endregion

    private sealed class Inline(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>An upload stream: forwards only, write only.</summary>
    private sealed class UploadStream(Stream inner) : Stream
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
    }
}
