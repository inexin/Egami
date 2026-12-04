using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Editing;
using Egami.Video.Tests.Audio;
using Egami.Video.Tests.Editing;

namespace Egami.Video.Tests;

/// <summary>
/// Readers, writers, remuxes, transcodes and edit renders start activities on <see cref="VideoTracing.SourceName"/>. Each test
/// runs under a parent activity of its own and keeps only the activities of that trace, so tests running at the same time do
/// not mix.
/// </summary>
public sealed partial class VideoTracingTests : IDisposable
{
    private const string TestSourceName = "Egami.Video.Tests.Tracing";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly Activity _parent;

    public VideoTracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is VideoTracing.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == VideoTracing.SourceName)
                {
                    _stopped.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
        _parent = TestSource.StartActivity("Test")!;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _parent.Dispose();
        _listener.Dispose();
    }

    [Fact]
    public void WriterAndReaderAreSessionsThatNeverBecomeCurrent()
    {
        using MemoryStream file = new();
        using (VideoWriter writer = VideoWriter.Create(file, "mkv", leaveOpen: true))
        {
            Assert.Same(_parent, Activity.Current);
            using Raster<Rgb8> picture = Raster.Create<Rgb8>(16, 8);
            for (int i = 0; i < 3; i++)
            {
                writer.WriteFrame(picture);
            }
        }

        file.Position = 0;
        using (VideoReader reader = VideoReader.Open(file, leaveOpen: true))
        {
            Assert.Same(_parent, Activity.Current);
            Assert.Equal(3, reader.ReadFrames().Select(f => { f.Dispose(); return 1; }).Sum());
        }

        Assert.Same(_parent, Activity.Current);
        List<Activity> ours = Ours();
        Assert.Equal(["Egami.Video.Write", "Egami.Video.Read"], ours.Select(a => a.OperationName));
        Activity write = ours[0], read = ours[1];
        Assert.All(ours, a => Assert.Equal(_parent.SpanId, a.ParentSpanId));
        Assert.Equal("Matroska", write.GetTagItem("egami.format"));
        Assert.Equal(CodecIds.MotionJpeg, write.GetTagItem("egami.codec"));
        Assert.Equal(16, write.GetTagItem("egami.width"));
        Assert.Equal(3L, write.GetTagItem("egami.frames"));
        Assert.Equal(3, write.Events.Count(e => e.Name == "egami.packet"));
        Assert.Equal("Matroska", read.GetTagItem("egami.format"));
        Assert.Equal(8, read.GetTagItem("egami.height"));
        Assert.Equal(3L, read.GetTagItem("egami.frames"));
        Assert.Equal([0L, 1L, 2L], read.Events.Where(e => e.Name == "egami.frame").Select(e => (long)e.Tags.First(t => t.Key == "egami.frame.index").Value!));
    }

    [Fact]
    public void AudioWriterAndReaderAreSessions()
    {
        using AudioFrame input = AudioRoundTripTests.Signal(2, 16, rate: 48000, samples: 4800);
        using MemoryStream file = new();
        using (AudioWriter writer = AudioWriter.Create(file, "wav", new AudioWriterOptions { Codec = PcmCodec.Instance }, leaveOpen: true))
        {
            writer.Write(input);
        }

        file.Position = 0;
        using (AudioReader reader = AudioReader.Open(file, leaveOpen: true))
        {
            while (reader.ReadFrame() is { } frame)
            {
                frame.Dispose();
            }
        }

        List<Activity> ours = Ours();
        Assert.Equal(["Egami.Video.AudioWrite", "Egami.Video.AudioRead"], ours.Select(a => a.OperationName));
        Assert.All(ours, a =>
        {
            Assert.Equal(48000, a.GetTagItem("egami.sample_rate"));
            Assert.Equal(2, a.GetTagItem("egami.channels"));
            Assert.True((long)a.GetTagItem("egami.frames")! > 0);
        });
        Assert.Equal(1L, ours[0].GetTagItem("egami.frames"));
    }

    [Fact]
    public void ARemuxIsOneActivityWithAnEventPerTrack()
    {
        byte[] source = Unobserved(() =>
        {
            using MemoryStream file = new();
            using (VideoWriter writer = VideoWriter.Create(file, "mkv", new VideoWriterOptions { AudioCodec = FlacCodec.Instance, AudioSampleRate = 48000, AudioLayout = ChannelLayout.Stereo }, leaveOpen: true))
            {
                using AudioFrame sound = AudioRoundTripTests.Signal(2, 16, rate: 48000, samples: 4800);
                writer.WriteAudio(sound);
                using Raster<Rgb8> picture = Raster.Create<Rgb8>(16, 16);
                writer.WriteFrame(picture);
                writer.WriteFrame(picture);
            }

            return file.ToArray();
        });

        using MemoryStream output = new();
        long packets = MediaFile.Remux(new MemoryStream(source), output, "mkv", leaveOpen: true, cancellationToken: Ct);

        Activity remux = Assert.Single(Ours());
        Assert.Equal("Egami.Video.Remux", remux.OperationName);
        Assert.Equal("Matroska", remux.GetTagItem("egami.format"));
        Assert.Equal(packets, remux.GetTagItem("egami.packets"));
        List<ActivityEvent> tracks = [.. remux.Events.Where(e => e.Name == "egami.track")];
        Assert.Equal(["video", "audio"], tracks.Select(e => (string)Tag(e, "egami.track.kind")!));
        Assert.Equal(2L, Tag(tracks[0], "egami.packets"));
        Assert.Equal(packets, tracks.Sum(e => (long)Tag(e, "egami.packets")!));
    }

    [Fact]
    public void ATranscodeThatFailsIsMarked()
    {
        Assert.ThrowsAny<Exception>(() => MediaFile.Transcode(new MemoryStream([1, 2, 3, 4]), new MemoryStream(), "mkv", AudioCodecs.Opus, cancellationToken: Ct));

        Activity transcode = Assert.Single(Ours());
        Assert.Equal("Egami.Video.Transcode", transcode.OperationName);
        Assert.Equal(ActivityStatusCode.Error, transcode.Status);
        Assert.NotNull(transcode.GetTagItem("error.type"));
        Assert.Contains(transcode.Events, e => e.Name == "exception");
    }

    [Fact]
    public void AnEditRenderIsOneActivityAndItsWriterStartsNone()
    {
        string clip = Unobserved(() => EditClips.Make("white", 32, 32, new Rational(10, 1), 10, 200, tone: null));
        VideoEdit edit = new(new EditCanvas(32, 32, new Rational(10, 1)));
        edit.Track.Add(Clip.Open(clip));
        using MemoryStream output = new();
        edit.Render(output, "mkv", cancellationToken: Ct);

        List<Activity> ours = Ours();
        Activity render = Assert.Single(ours, a => a.OperationName == "Egami.Video.Render");
        Assert.DoesNotContain(ours, a => a.OperationName == "Egami.Video.Write");
        Assert.Equal(32, render.GetTagItem("egami.width"));
        Assert.Equal(10L, render.GetTagItem("egami.frames"));
        ActivityEvent video = Assert.Single(render.Events, e => e.Name == "egami.track");
        Assert.Equal(10L, Tag(video, "egami.packets"));
    }

    [Fact]
    public void ANeverDisposedReaderEndsAsNotDisposed()
    {
        byte[] file = Unobserved(() =>
        {
            using MemoryStream stream = new();
            using (VideoWriter writer = VideoWriter.Create(stream, "mkv", leaveOpen: true))
            {
                using Raster<Rgb8> picture = Raster.Create<Rgb8>(8, 8);
                writer.WriteFrame(picture);
            }

            return stream.ToArray();
        });

        OpenAndDrop(file);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        Activity read = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, read.Status);
        Assert.Equal("egami.not_disposed", read.GetTagItem("error.type"));
    }

    [Fact]
    public void NobodyListeningStartsNothing()
    {
        _listener.Dispose();
        using MemoryStream file = new();
        using VideoWriter writer = VideoWriter.Create(file, "mkv", leaveOpen: true);
        Assert.Null(typeof(VideoWriter).GetField("_trace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(writer));
    }

    [Fact]
    public void TheDocsListEveryNameOnce()
    {
        string root = RepoRoot();
        string code = string.Concat(
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "VideoTracing.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "VideoReader.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "VideoWriter.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "AudioReader.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "AudioWriter.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "MediaFile.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Egami.Video", "Editing", "VideoEdit.cs")),
            File.ReadAllText(Path.Combine(root, "src", "Shared", "Tracing", "PackageTracing.cs")));
        SortedSet<string> inCode = new(NameInCode().Matches(code).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

        string docs = File.ReadAllText(Path.Combine(root, "docs", "articles", "diagnostics.md"));
        docs = docs[docs.IndexOf("### Egami.Video", StringComparison.Ordinal)..];
        docs = docs[..docs.IndexOf("\n### ", 5, StringComparison.Ordinal)];
        List<string> inDocs = [.. NameInDocs().Matches(docs).Select(m => m.Groups[1].Value)];

        Assert.Equal(inDocs.Count, inDocs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(inCode, new SortedSet<string>(inDocs, StringComparer.Ordinal));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void OpenAndDrop(byte[] file)
    {
        VideoReader reader = VideoReader.Open(new MemoryStream(file));
        GC.KeepAlive(reader.Track);
    }

    private static object? Tag(ActivityEvent e, string name) => e.Tags.FirstOrDefault(t => t.Key == name).Value;

    /// <summary>Runs test setup outside the test's trace, so its activities are not among those checked.</summary>
    private static T Unobserved<T>(Func<T> make)
    {
        Activity? current = Activity.Current;
        Activity.Current = null;
        try
        {
            return make();
        }
        finally
        {
            Activity.Current = current;
        }
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Egami.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private List<Activity> Ours() => [.. _stopped.Where(x => x.TraceId == _parent.TraceId)];

    [GeneratedRegex(@"""(Egami\.Video\.[A-Z][A-Za-z]+|egami\.[a-z_.]+|error\.type)""")]
    private static partial Regex NameInCode();

    [GeneratedRegex(@"(?m)^\| (?:Activity|Tag|Event|Event tag|Value) \| `([^`]+)` \|")]
    private static partial Regex NameInDocs();
}
