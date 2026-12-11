using Egami.Video.Audio;
using Egami.Video.Audio.Filters;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Transcoding;

namespace Egami.Video.Tests.Async;

/// <summary>
/// <see cref="MediaFile.RemuxAsync(Stream, Stream, string, Func{TrackInfo, bool}?, MediaContext?, bool, IProgress{MediaProgress}?, CancellationToken)"/>,
/// <see cref="MediaFile.TranscodeAsync"/>, <see cref="HlsLadder.WriteAsync(string, string, HlsLadderOptions?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>
/// and the audio filter jobs: what the synchronous jobs write, awaiting the streams with no synchronous read or write.
/// </summary>
public class AsyncJobTests
{
    // Each container the remux tests read, into each container Egami writes.
    private static readonly string[] Sources =
    [
        "mkv-mjpeg-pcm.mkv",
        "mkv-metadata.mkv",
        "webm-vp8-opus.webm",
        "mp4/mp4-vp9-opus.mp4",
        "mp4/mp4-h264-aac.mp4",
        "mp4/mov-mjpeg-sowt.mov",
        "mp4/mp4box-chapqt.mp4",
        "mp4/mp4-frag.mp4",
        "avi-mjpeg-420-pcm.avi",
        "avi-tags.avi",
        "mpegts/h264-aac.ts",
        "vp8/v0-keyframes.ivf",
        "y4m-420jpeg.y4m",
        "av1/forward-keyframes.obu",
        "audio/flac-tags-picture.flac",
        "audio/wav-tags.wav",
        "audio/mp3/mp3-vbr-joint.mp3",
        "audio/opus/opus-fec.opus",
        "audio/aac/ff-lc-stereo-44k.aac",
        "audio/caf/caf-alac-stereo.caf",
    ];

    private static readonly string[] Outputs =
        [.. MediaContext.Default.Containers.Where(f => f.CanMux && f is not HlsFormat).Select(f => f.Name).Distinct()];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> RemuxCases()
    {
        TheoryData<string, string> data = [];
        foreach (string source in Sources)
        {
            foreach (string output in Outputs)
            {
                data.Add(source, output);
            }
        }

        return data;
    }

    /// <summary>The bytes Remux writes, on seekable, forward-only and slow streams; where Remux refuses, RemuxAsync refuses the same way.</summary>
    [Theory]
    [MemberData(nameof(RemuxCases))]
    public async Task RemuxAsyncMatchesRemux(string source, string format)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(source));
        foreach ((bool seekable, bool slow) in new[] { (true, false), (false, false), (true, true) })
        {
            WatchedStream sync = new(seekable);
            Exception? refused = null;
            long packets = 0;
            try
            {
                packets = Remux(file, seekable, sync, format);
            }
            catch (UnsupportedFormatException) when (!seekable)
            {
                // The async open reads a forward-only input's headers ahead, so it opens files (an MP4 with its moov box
                // after the media) that a forward-only sync open refuses: they match the sync job on a seekable input.
                sync = new(seekable);
                try
                {
                    packets = Remux(file, inputSeekable: true, sync, format);
                }
                catch (Exception e) when (e is NotSupportedException or UnsupportedFormatException or ArgumentException or InvalidDataException)
                {
                    refused = e;
                }
            }
            catch (Exception e) when (e is NotSupportedException or UnsupportedFormatException or ArgumentException or InvalidDataException)
            {
                refused = e;
            }

            WatchedStream input = new(file, seekable, slow) { Watch = true }, output = new(seekable, slow) { Watch = true };
            if (refused is not null)
            {
                Exception e = await Assert.ThrowsAnyAsync<Exception>(() => MediaFile.RemuxAsync(input, output, format, cancellationToken: Cancel));
                Assert.Equal(refused.GetType(), e.GetType());
                continue;
            }

            Assert.Equal(packets, await MediaFile.RemuxAsync(input, output, format, cancellationToken: Cancel));
            Assert.Empty(input.SyncCalls);
            Assert.Empty(output.SyncCalls);
            Assert.True(input.Disposed && output.Disposed);
            Assert.True(sync.ToArray().AsSpan().SequenceEqual(output.ToArray()), $"{source} to {format}, seekable {seekable}, slow {slow}");
        }
    }

    [Theory]
    [InlineData("mkv-mjpeg-pcm.mkv", ".mp4")]
    [InlineData("mp4/mp4-vp9-opus.mp4", ".webm")]
    [InlineData("avi-tags.avi", ".mkv")]
    [InlineData("mkv-mjpeg-pcm.mkv", ".mov")]
    public async Task RemuxAsyncOfFilesMatchesRemux(string source, string extension)
    {
        using TempFolder folder = new();
        string sync = Path.Combine(folder.Path, "sync" + extension), async = Path.Combine(folder.Path, "async" + extension);
        long packets = MediaFile.Remux(Corpus.PathOf(source), sync, t => t.Kind != TrackKind.Subtitle, cancellationToken: Cancel);
        List<MediaProgress> reports = [];
        Assert.Equal(packets, await MediaFile.RemuxAsync(Corpus.PathOf(source), async, t => t.Kind != TrackKind.Subtitle, progress: new Reports(reports.Add), cancellationToken: Cancel));
        Assert.Equal(File.ReadAllBytes(sync), File.ReadAllBytes(async));
        Assert.True(reports[^1].IsFinal);
        Assert.Equal(packets, reports[^1].Packets);
    }

    [Fact]
    public async Task ACancelledRemuxDeletesTheFileItMade()
    {
        using TempFolder folder = new();
        string output = Path.Combine(folder.Path, "out.mkv");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.RemuxAsync(Corpus.PathOf("mkv-mjpeg-pcm.mkv"), output, cancellationToken: new CancellationToken(canceled: true)));
        Assert.False(File.Exists(output));

        using CancellationTokenSource cancel = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.RemuxAsync(Corpus.PathOf("mkv-mjpeg-pcm.mkv"), output, progress: new Reports(_ => cancel.Cancel()), cancellationToken: cancel.Token));
        Assert.False(File.Exists(output));
    }

    /// <summary>A cancel during a write stops the job there: what was written to the caller's stream stays, and it is closed or left open as asked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelDuringAWriteStopsTheJob(bool leaveOpen)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf("mkv-mjpeg-pcm.mkv"));
        WatchedStream input = new(file, seekable: true), output = new(seekable: false, slow: true);
        using CancellationTokenSource cancel = new();
        output.CancelOnAsyncCall(cancel, 5);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.RemuxAsync(input, output, "mkv", leaveOpen: leaveOpen, cancellationToken: cancel.Token));
        Assert.Equal(!leaveOpen, input.Disposed);
        Assert.Equal(!leaveOpen, output.Disposed);
        Assert.InRange(output.ToArray().Length, 1, file.Length);
    }

    [Fact]
    public async Task TranscodeAsyncMatchesTranscode()
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf("mp4/mp4-vp9-opus.mp4"));
        VideoWriterOptions vp9 = new() { Codec = VideoCodecs.Vp9, Quality = 60, Effort = 0 };
        WatchedStream large = new(seekable: false), small = new(seekable: true), still = new(seekable: false);
        TranscodeResult expected = MediaFile.Transcode(
            new MemoryStream(file),
            [TranscodeOutput.Video(large, "webm", vp9, maxWidth: 128, leaveOpen: true), TranscodeOutput.Video(small, "mp4", vp9, maxWidth: 64, leaveOpen: true), TranscodeOutput.Still(still, "png", MediaTime.FromSeconds(0.5), leaveOpen: true)],
            cancellationToken: Cancel);

        foreach (bool slow in new[] { false, true })
        {
            WatchedStream input = new(file, seekable: false, slow) { Watch = true };
            WatchedStream asyncLarge = new(seekable: false, slow) { Watch = true }, asyncSmall = new(seekable: true, slow) { Watch = true }, asyncStill = new(seekable: false, slow) { Watch = true };
            TranscodeResult result = await MediaFile.TranscodeAsync(
                input,
                [TranscodeOutput.Video(asyncLarge, "webm", vp9, maxWidth: 128), TranscodeOutput.Video(asyncSmall, "mp4", vp9, maxWidth: 64), TranscodeOutput.Still(asyncStill, "png", MediaTime.FromSeconds(0.5))],
                cancellationToken: Cancel);

            foreach (WatchedStream stream in new[] { input, asyncLarge, asyncSmall, asyncStill })
            {
                Assert.Empty(stream.SyncCalls);
                Assert.True(stream.Disposed);
            }

            Assert.Equal(large.ToArray(), asyncLarge.ToArray());
            Assert.Equal(small.ToArray(), asyncSmall.ToArray());
            Assert.Equal(still.ToArray(), asyncStill.ToArray());
            Assert.Equal(expected.FramesDecoded, result.FramesDecoded);
            Assert.Equal(expected.Outputs.Select(o => (o.Packets, o.BytesWritten)), result.Outputs.Select(o => (o.Packets, o.BytesWritten)));
        }
    }

    [Fact]
    public async Task ACancelledTranscodeAsyncClosesTheStreams()
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf("mkv-mjpeg-pcm.mkv"));
        WatchedStream input = new(file, seekable: true), output = new(seekable: true, slow: true);
        using CancellationTokenSource cancel = new();
        output.CancelOnAsyncCall(cancel, 3);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.TranscodeAsync(input, [TranscodeOutput.Video(output, "mkv")], cancellationToken: cancel.Token));
        Assert.True(input.Disposed);
        Assert.True(output.Disposed);
    }

    [Fact]
    public async Task HlsLadderWriteAsyncMatchesWrite()
    {
        HlsLadder ladder = new([new HlsRung(120, 200_000), new HlsRung(60, 80_000)]);
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9, Effort = 0 };
        string input = Corpus.PathOf("mp4/mp4-vp9-opus.mp4");
        using TempFolder sync = new(), async = new();
        long packets = ladder.Write(input, sync.Path, options, cancellationToken: Cancel);
        Assert.Equal(packets, await ladder.WriteAsync(input, async.Path, options, cancellationToken: Cancel));
        string[] files = [.. Directory.GetFiles(sync.Path, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(sync.Path, f)).Order(StringComparer.Ordinal)];
        Assert.Equal(files, Directory.GetFiles(async.Path, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(async.Path, f)).Order(StringComparer.Ordinal));
        foreach (string name in files)
        {
            Assert.True(File.ReadAllBytes(Path.Combine(sync.Path, name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(async.Path, name))), name);
        }

        // Through a stream function, as to blob storage: only the streams' asynchronous members are used.
        Dictionary<string, WatchedStream> blobs = [];
        Assert.Equal(packets, await ladder.WriteAsync(input, name => blobs[name] = new WatchedStream(seekable: false, slow: true) { Watch = true }, options, cancellationToken: Cancel));
        foreach ((string name, WatchedStream blob) in blobs)
        {
            Assert.Empty(blob.SyncCalls);
            Assert.True(blob.Disposed, name);
            Assert.True(File.ReadAllBytes(Path.Combine(sync.Path, name)).AsSpan().SequenceEqual(blob.ToArray()), name);
        }
    }

    [Fact]
    public async Task ACancelledLadderWriteAsyncStopsWithoutFinishingThePlaylists()
    {
        using TempFolder folder = new();
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9, Effort = 0 };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HlsLadder([new HlsRung(60, 80_000)]).WriteAsync(Corpus.PathOf("mp4/mp4-vp9-opus.mp4"), folder.Path, options, cancellationToken: new CancellationToken(canceled: true)));
        Assert.False(File.Exists(Path.Combine(folder.Path, "master.m3u8")));
    }

    [Fact]
    public async Task AudioFilterJobsMatchTheSyncJob()
    {
        using TempFolder folder = new();
        string input = Corpus.PathOf("mkv-vorbis-xiph-laced.mkv");
        string sync = Path.Combine(folder.Path, "sync.mka"), async = Path.Combine(folder.Path, "async.mka");
        MediaFile.Filter(input, sync, _ => new Gain(-6), null, null, null, MediaContext.Default, null, Cancel);
        await AudioFilters.ApplyAsync(input, async, _ => new Gain(-6), cancellationToken: Cancel);
        Assert.Equal(File.ReadAllBytes(sync), File.ReadAllBytes(async));

        IReadOnlyList<LoudnessNormalization> done = await AudioFilters.NormalizeLoudnessAsync(input, async, LoudnessTarget.Podcast, cancellationToken: Cancel);
        LoudnessNormalization track = Assert.Single(done);
        using (AudioReader reader = AudioReader.Open(input))
        {
            LoudnessMeter meter = new();
            foreach (AudioFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    meter.Add(frame);
                }
            }

            meter.Complete(meter.Duration);
            LoudnessReport report = meter.Report();
            Assert.Equal(report with { ChannelTruePeaks = [] }, track.Measured with { ChannelTruePeaks = [] });
            Assert.Equal(report.ChannelTruePeaks, track.Measured.ChannelTruePeaks);
        }

        MediaFile.Filter(input, sync, t => new LoudnessNormalizer(LoudnessTarget.Podcast, track.Measured), null, null, null, MediaContext.Default, null, Cancel);
        Assert.Equal(File.ReadAllBytes(sync), File.ReadAllBytes(async));
    }

    private static long Remux(byte[] file, bool inputSeekable, Stream output, string format) =>
        MediaFile.Remux(new WatchedStream(file, inputSeekable), output, format, leaveOpen: true, cancellationToken: Cancel);

    [Theory]
    [InlineData("text")]
    [InlineData("corrupt")]
    public async Task AJobOnAFileItCannotReadClosesEveryFile(string kind)
    {
        using TempFolder folder = new();
        string input = Path.Combine(folder.Path, "input.mkv");
        if (kind == "text")
        {
            await File.WriteAllTextAsync(input, "This is not a video.\n", Cancel);
        }
        else
        {
            // Matroska's header, then garbage where the segment should be.
            byte[] bytes = File.ReadAllBytes(Corpus.PathOf("mkv-mjpeg-pcm.mkv"))[..4096];
            Array.Fill(bytes, (byte)0xFF, 40, bytes.Length - 40);
            await File.WriteAllBytesAsync(input, bytes, Cancel);
        }

        HlsLadder ladder = new([new HlsRung(64, 100_000)]);
        HlsLadderOptions hls = new() { Codec = VideoCodecs.Vp9, Effort = 0 };
        List<string> outputs = [];
        string Output(string name)
        {
            string path = Path.Combine(folder.Path, name);
            outputs.Add(path);
            return path;
        }

        List<FileStream> opened = [];
        FileStream Open(string name)
        {
            FileStream stream = File.Create(Output(name));
            opened.Add(stream);
            return stream;
        }

        Func<Task>[] jobs =
        [
            () => MediaFile.RemuxAsync(input, Output("remux.mkv"), cancellationToken: Cancel),
            () => MediaFile.TranscodeAsync(File.OpenRead(input), [TranscodeOutput.Video(Open("transcode.webm"), "webm", new VideoWriterOptions { Codec = VideoCodecs.Vp9 })], cancellationToken: Cancel),
            () => ladder.WriteAsync(input, Output("ladder"), hls, cancellationToken: Cancel),
            () => ladder.WriteAsync(input, name => Open(name.Replace('/', '-')), hls, cancellationToken: Cancel),
            () => AudioFilters.ApplyAsync(input, Output("filtered.wav"), _ => new Gain(-6), cancellationToken: Cancel),
            () => AudioFilters.NormalizeLoudnessAsync(input, Output("normalized.wav"), cancellationToken: Cancel),
            async () => (await VideoReader.OpenAsync(input, cancellationToken: Cancel)).Dispose(),
            async () => (await VideoReader.OpenAsync(File.OpenRead(input), cancellationToken: Cancel)).Dispose(),
            async () => (await VideoReader.OpenAsync(new BufferedStream(File.OpenRead(input)), cancellationToken: Cancel)).Dispose(),
            () => MediaFile.TranscodeAsync(new BufferedStream(File.OpenRead(input)), [TranscodeOutput.Video(Open("transcode2.webm"), "webm", new VideoWriterOptions { Codec = VideoCodecs.Vp9 })], cancellationToken: Cancel),
            () => MediaFile.RemuxAsync(new BufferedStream(File.OpenRead(input)), Open("remux2.mkv"), "mkv", cancellationToken: Cancel),
        ];
        for (int i = 0; i < jobs.Length; i++)
        {
            await Assert.ThrowsAnyAsync<Exception>(jobs[i]);

            // Nothing holds the input or an output open: each opens for exclusive use at once.
            foreach (string file in outputs.Where(File.Exists).Prepend(input))
            {
                try
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }
                }
                catch (IOException e)
                {
                    Assert.Fail($"job {i} left {Path.GetFileName(file)} open: {e.Message}");
                }
            }

            Assert.All(opened, s => Assert.False(s.CanWrite, $"job {i} left an output stream open"));
        }

        Assert.False(File.Exists(Path.Combine(folder.Path, "remux.mkv")), "a failed remux leaves no file");
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egami-async-job-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
                // A file a failed test left open: the failure is the test's own, not this one.
            }
        }
    }

    private sealed class Reports(Action<MediaProgress> report) : IProgress<MediaProgress>
    {
        public void Report(MediaProgress value) => report(value);
    }
}
