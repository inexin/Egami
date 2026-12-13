using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Codecs;
using Egami.Video.Tests.Codecs;

namespace Egami.Video.Tests.Async;

/// <summary>
/// <see cref="VideoReader.ReadFrameAsync"/>, <see cref="AudioReader.ReadFrameAsync"/> and their seeks: the same frames as the
/// synchronous calls on seekable, forward-only and slow streams, with no synchronous read once the reader is open.
/// </summary>
public class AsyncReaderTests
{
    public enum Source
    {
        Seekable,
        ForwardOnly,
        Slow,
    }

    // Threaded decoders (VP9, AV1, FFV1), hidden frames, and the simple ones; H.264 and HEVC are in their own packages.
    private static readonly string[] VideoClips =
    [
        "mkv-mjpeg-pcm.mkv",
        "webm-vp8-opus.webm",
        "mp4/mp4-vp9-opus.mp4",
        "mp4/mp4-av1.mp4",
        "mp4/mp4box-vp8.mp4",
        "mp4/mov-mjpeg-sowt.mov",
        "vp9/p0-altref.ivf",
        "avi-mjpeg-420-pcm.avi",
        "vp9/hdr10.mkv",
        "av1/forward-keyframes.ivf",
        "y4m-420jpeg.y4m",
    ];

    private static readonly string[] AudioClips =
    [
        "audio/wav-s16-stereo.wav",
        "audio/flac-l5-stereo.flac",
        "audio/mka-flac-stereo.mka",
        "mp4/mp4-h264-faststart.mp4",
        "webm-vp8-opus.webm",
        "mkv-ac3.mkv",
        "mkv-vorbis-xiph-laced.mkv",
        "audio/mp3/mp3-vbr-joint.mp3",
    ];

    /// <summary>A context that fetches little ahead, so the corpus's small files take many reads after the open.</summary>
    private static readonly MediaContext SmallReads = MediaContext.Default with { ReadAheadBytes = 4096 };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<string, Source> VideoCases() => Cases(VideoClips);

    public static TheoryData<string, Source> AudioCases() => Cases(AudioClips);

    [Theory]
    [MemberData(nameof(VideoCases))]
    public async Task VideoFramesMatchSyncFrames(string clip, Source source)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<string> expected = ReadSync(file);

        WatchedStream stream = Stream(file, source);
        List<string> frames = [];
        await using (VideoReader reader = await VideoReader.OpenAsync(stream, cancellationToken: Cancel))
        {
            stream.Watch = true;
            await foreach (YuvVideoFrame frame in reader.ReadFramesAsync(Cancel))
            {
                using (frame)
                {
                    frames.Add(Describe(frame));
                }
            }
        }

        Assert.Empty(stream.SyncCalls);
        Assert.True(stream.Disposed);
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("mp4/mp4-vp9-opus.mp4")]
    [InlineData("webm-vp8-opus.webm")]
    public async Task ConvertedFramesMatchSyncFrames(string clip)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<byte[]> expected = [];
        using (VideoReader reader = VideoReader.Open(new MemoryStream(file)))
        {
            foreach (VideoFrame<Rgb8> picture in reader.ReadFrames<Rgb8>())
            {
                using (picture)
                {
                    expected.Add(Bytes(picture.Raster));
                }
            }
        }

        List<byte[]> frames = [];
        await using (VideoReader reader = await VideoReader.OpenAsync(Stream(file, Source.Slow), cancellationToken: Cancel))
        {
            await foreach (VideoFrame<Rgb8> picture in reader.ReadFramesAsync<Rgb8>(Cancel))
            {
                using (picture)
                {
                    frames.Add(Bytes(picture.Raster));
                }
            }
        }

        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("mp4/mp4-vp9-opus.mp4", SeekMode.Exact)]
    [InlineData("mp4/mp4-vp9-opus.mp4", SeekMode.Keyframe)]
    [InlineData("webm-vp8-opus.webm", SeekMode.Exact)]
    [InlineData("mkv-mjpeg-pcm.mkv", SeekMode.Exact)]
    [InlineData("mp4/mp4-av1.mp4", SeekMode.Exact)]
    public async Task SeeksMatchSyncSeeks(string clip, SeekMode mode)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        double duration = (MediaFile.Probe(new MemoryStream(file)).Duration ?? MediaTime.FromSeconds(1)).Seconds;
        MediaTime[] times = [MediaTime.FromSeconds(duration * 0.6), MediaTime.FromSeconds(duration * 0.2), MediaTime.Zero, MediaTime.FromSeconds(duration * 0.9)];
        List<string> expected = [];
        using (VideoReader reader = VideoReader.Open(new MemoryStream(file)))
        {
            foreach (MediaTime time in times)
            {
                reader.Seek(time, mode);
                expected.AddRange(Take(reader, 3));
            }
        }

        WatchedStream stream = Stream(file, Source.Slow);
        List<string> frames = [];
        await using (VideoReader reader = await VideoReader.OpenAsync(stream, cancellationToken: Cancel))
        {
            stream.Watch = true;
            foreach (MediaTime time in times)
            {
                if (mode == SeekMode.Exact)
                {
                    await reader.SeekAsync(time, Cancel);
                }
                else
                {
                    await reader.SeekAsync(time, mode, Cancel);
                }

                frames.AddRange(await TakeAsync(reader, 3));
            }
        }

        Assert.Empty(stream.SyncCalls);
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("mp4/mp4-vp9-opus.mp4")]
    [InlineData("mkv-mjpeg-pcm.mkv")]
    public async Task MixedSyncAndAsyncReadsMatchSyncReads(string clip)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<string> expected = ReadSync(file);
        List<string> frames = [];
        await using (VideoReader reader = VideoReader.Open(new MemoryStream(file)))
        {
            for (int i = 0; ; i++)
            {
                if (i == 4)
                {
                    reader.Seek(MediaTime.Zero);
                    frames.Clear();
                }

                using YuvVideoFrame? frame = i % 2 == 0 ? reader.ReadFrame() : await reader.ReadFrameAsync(Cancel);
                if (frame is null)
                {
                    break;
                }

                frames.Add(Describe(frame));
            }
        }

        Assert.Equal(expected, frames);
    }

    /// <summary>
    /// A read cancelled in the middle of a packet leaves the reader where it was: reading on gives the frames a sync read gives.
    /// The files are the corpus's larger ones: a small one is read whole while the reader opens.
    /// Every read is armed to cancel on the <c>every</c>th call except the one after a cancel, which must get through. Arming
    /// every other read instead would let a decoder's frame threads decide: they make a read fetch or not by timing, often
    /// every second read, so reads that fetch could all fall on the unarmed ones and nothing be cancelled.
    /// </summary>
    [Theory]
    [InlineData("mkv-mjpeg-pcm.mkv", 2)]
    [InlineData("mkv-mjpeg-pcm.mkv", 7)]
    [InlineData("mkv-mjpeg-live.mkv", 5)]
    [InlineData("mkv-mjpeg-vfw.mkv", 3)]
    public async Task ACancelledReadGoesOnWhereItStopped(string clip, int every)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<string> expected = ReadSync(file);
        WatchedStream stream = new(file, seekable: true, slow: true);
        List<string> frames = [];
        int cancels = 0;
        bool cancelled = false;
        await using (VideoReader reader = VideoReader.Open(stream, context: SmallReads))
        {
            while (true)
            {
                stream.Disarm();
                using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
                if (!cancelled)
                {
                    stream.CancelOnAsyncCall(cancel, every);
                }

                cancelled = false;
                YuvVideoFrame? frame;
                try
                {
                    frame = await reader.ReadFrameAsync(cancel.Token);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    cancels++;
                    cancelled = true;
                    continue;
                }

                if (frame is null)
                {
                    break;
                }

                using (frame)
                {
                    frames.Add(Describe(frame));
                }
            }
        }

        Assert.True(cancels > 0);
        Assert.Equal(expected, frames);
    }

    /// <summary>
    /// The first read after an exact seek decodes up to the time asked for; cancelled on the way, it goes on from there when
    /// read again, and the reader gives what a sync seek gives.
    /// </summary>
    [Fact]
    public async Task AReadAfterASeekCancelledOnTheWayGoesOn()
    {
        // One keyframe and 39 frames after it: the first read after a seek to the middle decodes from the keyframe, fetching
        // packets through the 4 KiB window as it goes, so a cancel on its second fetch always lands on the way. (A clip of
        // keyframes would not do: the frame the seek needs may already be in what the seek fetched, so the read awaits nothing
        // and completes, as documented; with Motion JPEG that depends on the decoder's frame threads, and so on the cores.)
        byte[] file = File.ReadAllBytes(Corpus.PathOf("vp9/p0-altref.ivf"));
        MediaContext context = SmallReads with { Egami = EgamiContext.Default with { MaxParallelism = 1 } };
        MediaTime time = MediaTime.FromSeconds((MediaFile.Probe(new MemoryStream(file)).Duration ?? MediaTime.FromSeconds(1)).Seconds * 0.5);
        List<string> expected;
        using (VideoReader reader = VideoReader.Open(new MemoryStream(file), context: context))
        {
            reader.Seek(time);
            expected = Take(reader, 4);
        }

        WatchedStream stream = Stream(file, Source.Slow);
        await using VideoReader async = VideoReader.Open(stream, context: context);
        await async.SeekAsync(time, Cancel);
        using (CancellationTokenSource cancel = new())
        {
            int calls = stream.AsyncCalls;
            stream.CancelOnAsyncCall(cancel, 2);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await async.ReadFrameAsync(cancel.Token));
            Assert.Equal(2, stream.AsyncCalls - calls);
        }

        Assert.Equal(expected, await TakeAsync(async, 4));
    }

    [Fact]
    public async Task ACancelledTokenStopsBeforeAnyRead()
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf("mkv-mjpeg-pcm.mkv"));
        WatchedStream stream = Stream(file, Source.Seekable);
        await using VideoReader reader = await VideoReader.OpenAsync(stream, cancellationToken: Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadFrameAsync(new CancellationToken(canceled: true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (YuvVideoFrame frame in reader.ReadFramesAsync(new CancellationToken(canceled: true)))
            {
                frame.Dispose();
            }
        });
        Assert.Equal(ReadSync(file), await TakeAsync(reader, int.MaxValue));
    }

    [Theory]
    [MemberData(nameof(AudioCases))]
    public async Task AudioFramesMatchSyncFrames(string clip, Source source)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<string> expected = [];
        using (AudioReader reader = AudioReader.Open(new MemoryStream(file)))
        {
            foreach (AudioFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    expected.Add(Describe(frame));
                }
            }
        }

        WatchedStream stream = Stream(file, source);
        List<string> frames = [];
        await using (AudioReader reader = AudioReader.Open(stream))
        {
            stream.Watch = true;
            await foreach (AudioFrame frame in reader.ReadFramesAsync(Cancel))
            {
                using (frame)
                {
                    frames.Add(Describe(frame));
                }
            }
        }

        Assert.Empty(stream.SyncCalls);
        Assert.True(stream.Disposed);
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("audio/flac-l5-stereo.flac")]
    [InlineData("mp4/mp4-h264-aac.mp4")]
    [InlineData("webm-vp8-opus.webm")]
    [InlineData("audio/mp3/mp3-vbr-joint.mp3")]
    public async Task AudioSeeksAndMixedReadsMatchSync(string clip)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        double duration = (MediaFile.Probe(new MemoryStream(file)).Duration ?? MediaTime.FromSeconds(1)).Seconds;
        MediaTime[] times = [MediaTime.FromSeconds(duration * 0.5), MediaTime.FromSeconds(duration * 0.1), MediaTime.FromSeconds(duration * 0.8)];
        List<string> expected = [];
        using (AudioReader reader = AudioReader.Open(new MemoryStream(file)))
        {
            foreach (MediaTime time in times)
            {
                reader.Seek(time);
                for (int i = 0; i < 4 && reader.ReadFrame() is { } frame; i++)
                {
                    using (frame)
                    {
                        expected.Add(Describe(frame));
                    }
                }
            }
        }

        WatchedStream stream = Stream(file, Source.Slow);
        List<string> frames = [];
        await using (AudioReader reader = AudioReader.Open(stream))
        {
            stream.Watch = true;
            foreach (MediaTime time in times)
            {
                await reader.SeekAsync(time, Cancel);
                for (int i = 0; i < 4; i++)
                {
                    // Alternate the calls: the sync read is the one synchronous call watched here.
                    using AudioFrame? frame = i == 2 ? reader.ReadFrame() : await reader.ReadFrameAsync(Cancel);
                    if (frame is null)
                    {
                        break;
                    }

                    frames.Add(Describe(frame));
                }
            }
        }

        Assert.All(stream.SyncCalls, call => Assert.StartsWith("Read", call, StringComparison.Ordinal));
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("mkv-vorbis-xiph-laced.mkv", 2)]
    [InlineData("mkv-mjpeg-pcm.mkv", 3)]
    [InlineData("mkv-ac3.mkv", 2)]
    [InlineData("mkv-mp3-nocues.mkv", 3)]
    public async Task ACancelledAudioReadGoesOnWhereItStopped(string clip, int every)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        List<string> expected = [];
        using (AudioReader reader = AudioReader.Open(new MemoryStream(file)))
        {
            foreach (AudioFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    expected.Add(Describe(frame));
                }
            }
        }

        WatchedStream stream = new(file, seekable: true, slow: true);
        List<string> frames = [];
        int cancels = 0;
        bool cancelled = false;
        await using (AudioReader reader = AudioReader.Open(stream, context: SmallReads))
        {
            while (true)
            {
                stream.Disarm();
                using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
                if (!cancelled)
                {
                    stream.CancelOnAsyncCall(cancel, every);
                }

                cancelled = false;
                AudioFrame? frame;
                try
                {
                    frame = await reader.ReadFrameAsync(cancel.Token);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    cancels++;
                    cancelled = true;
                    continue;
                }

                if (frame is null)
                {
                    break;
                }

                using (frame)
                {
                    frames.Add(Describe(frame));
                }
            }
        }

        Assert.True(cancels > 0);
        Assert.Equal(expected, frames);
    }

    internal static WatchedStream Stream(byte[] file, Source source) => new(file, seekable: source != Source.ForwardOnly, slow: source == Source.Slow);

    internal static string Describe(YuvVideoFrame frame) => $"{frame.Timestamp.Ticks}/{frame.Timestamp.TimeBase} {frame.Duration} {frame.FieldOrder} {Av1Corpus.Md5(frame.Raster)}";

    internal static string Describe(AudioFrame frame)
    {
        using AudioFrame planar = frame.Convert(SampleFormat.S64Planar);
        HashCode hash = new();
        for (int c = 0; c < planar.ChannelCount; c++)
        {
            hash.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(planar.AsSpan<long>(c)));
        }

        return $"{frame.Timestamp.Ticks}/{frame.Timestamp.TimeBase} {frame.SampleCount} {frame.Format} {hash.ToHashCode()}";
    }

    private static TheoryData<string, Source> Cases(string[] clips)
    {
        TheoryData<string, Source> data = [];
        foreach (string clip in clips)
        {
            foreach (Source source in Enum.GetValues<Source>())
            {
                data.Add(clip, source);
            }
        }

        return data;
    }

    private static List<string> ReadSync(byte[] file)
    {
        using VideoReader reader = VideoReader.Open(new MemoryStream(file));
        return Take(reader, int.MaxValue);
    }

    private static List<string> Take(VideoReader reader, int count)
    {
        List<string> frames = [];
        for (int i = 0; i < count && reader.ReadFrame() is { } frame; i++)
        {
            using (frame)
            {
                frames.Add(Describe(frame));
            }
        }

        return frames;
    }

    private static async Task<List<string>> TakeAsync(VideoReader reader, int count)
    {
        List<string> frames = [];
        for (int i = 0; i < count && await reader.ReadFrameAsync(Cancel) is { } frame; i++)
        {
            using (frame)
            {
                frames.Add(Describe(frame));
            }
        }

        return frames;
    }

    private static byte[] Bytes(Raster<Rgb8> picture)
    {
        List<byte> bytes = new(picture.Width * picture.Height * 3);
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                Rgb8 p = picture.GetPixel(x, y);
                bytes.AddRange([p.R, p.G, p.B]);
            }
        }

        return [.. bytes];
    }
}
