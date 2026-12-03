using System.Collections.Concurrent;
using System.Diagnostics;

using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Pixels;

namespace Egami.Tests;

/// <summary>
/// Loads, probes, saves and transcodes start one activity each on <see cref="EgamiTracing.SourceName"/>, tagged with the format,
/// size and bytes, and a failing call marks its activity as an error. Each test runs under a parent activity of its own and keeps
/// only the activities of that trace, so tests running at the same time do not mix.
/// </summary>
public sealed partial class TracingTests : IDisposable
{
    private const string TestSourceName = "Egami.Tests.Tracing";

    // Matched by name: the listener's first check can run while this field is still being set (creating the source asks every
    // listener), when it would read null.
    private static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly Activity _parent;

    public TracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is EgamiTracing.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = Stopped,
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
    public void LoadOfAPathIsOneActivityWithFormatSizeAndBytes()
    {
        byte[] png = Png(40, 30);
        string path = Path.Combine(Path.GetTempPath(), $"egami-tracing-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, png);
        try
        {
            using Raster raster = Raster.Load(path);
        }
        finally
        {
            File.Delete(path);
        }

        Activity load = Assert.Single(Ours());
        Assert.Equal("Egami.Load", load.OperationName);
        Assert.Equal(_parent.SpanId, load.ParentSpanId);
        Assert.Equal("PNG", load.GetTagItem("egami.format"));
        Assert.Equal(40, load.GetTagItem("egami.width"));
        Assert.Equal(30, load.GetTagItem("egami.height"));
        Assert.Equal(1, load.GetTagItem("egami.frames"));
        Assert.Equal((long)png.Length, load.GetTagItem("egami.bytes"));
        Assert.Equal(ActivityStatusCode.Unset, load.Status);
    }

    [Fact]
    public async Task LoadAsyncAndColorConversionStayOneActivity()
    {
        byte[] png = Png(8, 8);
        using Raster a = await Raster.LoadAsync(new MemoryStream(png), cancellationToken: Ct);
        using Raster<Rgba8> b = await Raster.LoadAsync<Rgba8>(new MemoryStream(png), cancellationToken: Ct);
        using Raster c = Raster.Load(png, options: new ReaderOptions { ConvertColorTo = global::Egami.Colors.ColorProfile.Srgb });

        List<Activity> loads = Ours();
        Assert.Equal(3, loads.Count);
        Assert.All(loads, x => Assert.Equal("Egami.Load", x.OperationName));
    }

    [Fact]
    public async Task ProbeTagsTheHeader()
    {
        byte[] png = Png(12, 7);
        _ = Raster.Probe(png);
        await Raster.ProbeAsync(new MemoryStream(png), cancellationToken: Ct);

        Assert.Equal(2, Ours().Count);
        Assert.All(Ours(), probe =>
        {
            Assert.Equal("Egami.Probe", probe.OperationName);
            Assert.Equal("PNG", probe.GetTagItem("egami.format"));
            Assert.Equal(12, probe.GetTagItem("egami.width"));
            Assert.Equal(7, probe.GetTagItem("egami.height"));
        });
    }

    [Fact]
    public async Task SavesTagFormatSizeAndBytesWritten()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(20, 10);
        using MemoryStream sync = new();
        raster.Save(sync, PngFormat.Info);
        using MemoryStream async = new();
        await raster.SaveAsync(async, PngFormat.Info, cancellationToken: Ct);

        List<Activity> saves = Ours();
        Assert.Equal(2, saves.Count);
        Assert.All(saves, save =>
        {
            Assert.Equal("Egami.Save", save.OperationName);
            Assert.Equal("PNG", save.GetTagItem("egami.format"));
            Assert.Equal(20, save.GetTagItem("egami.width"));
            Assert.Equal(10, save.GetTagItem("egami.height"));
        });
        Assert.Equal(sync.Length, saves[0].GetTagItem("egami.bytes"));
        Assert.Equal(async.Length, saves[1].GetTagItem("egami.bytes"));
    }

    [Fact]
    public void SaveAllAndLoadAllCountTheImages()
    {
        using Raster<Rgba8> a = Raster.Create<Rgba8>(4, 4);
        using Raster<Rgba8> b = Raster.Create<Rgba8>(4, 4);
        using MemoryStream stream = new();
        Raster.SaveAll([a, b], stream, TiffFormat.Info);
        stream.Position = 0;
        using RasterList pages = Raster.LoadAll(stream);

        List<Activity> activities = Ours();
        Activity save = Assert.Single(activities, x => x.OperationName == "Egami.Save");
        Assert.Equal("TIFF", save.GetTagItem("egami.format"));
        Assert.Equal(2, save.GetTagItem("egami.images"));
        Activity loadAll = Assert.Single(activities, x => x.OperationName == "Egami.Load");
        Assert.Equal("TIFF", loadAll.GetTagItem("egami.format"));
        Assert.Equal(2, loadAll.GetTagItem("egami.images"));
    }

    [Fact]
    public void TranscodeIsOneActivity()
    {
        using MemoryStream output = new();
        Raster.Transcode(new MemoryStream(Png(16, 9)), output, PngFormat.Info, ops => ops.Resize(8, 4));

        Activity transcode = Assert.Single(Ours());
        Assert.Equal("Egami.Transcode", transcode.OperationName);
        Assert.Equal("PNG", transcode.GetTagItem("egami.format"));
        Assert.Equal(16, transcode.GetTagItem("egami.width"));
    }

    [Fact]
    public void FailureMarksTheActivity()
    {
        byte[] truncated = Png(8, 8)[..40];
        Exception e = Assert.ThrowsAny<Exception>(() => Raster.Load(truncated));

        Activity load = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, load.Status);
        Assert.Equal(e.GetType().FullName, load.GetTagItem("error.type"));
        Assert.Contains(load.Events, e => e.Name == "exception");
    }

    [Fact]
    public void ApplyIsOneActivityWithTheChainAndAStepEventEach()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(40, 30);
        raster.Apply(ops => ops.Resize(20, 15).FlipHorizontal(), Ct);

        Activity apply = Assert.Single(Ours());
        Assert.Equal("Egami.Apply", apply.OperationName);
        Assert.Equal(_parent.SpanId, apply.ParentSpanId);
        Assert.Equal(2, apply.GetTagItem("egami.steps"));
        Assert.Equal("Resize Flip", apply.GetTagItem("egami.chain"));
        Assert.Equal(40, apply.GetTagItem("egami.width"));
        Assert.Equal(30, apply.GetTagItem("egami.height"));
        Assert.Equal(20, apply.GetTagItem("egami.output.width"));
        Assert.Equal(15, apply.GetTagItem("egami.output.height"));
        Assert.Equal(1, apply.GetTagItem("egami.frames"));
        Assert.Equal("Rgba8", apply.GetTagItem("egami.pixel_type"));
        List<ActivityEvent> steps = [.. apply.Events.Where(e => e.Name == "egami.step")];
        Assert.Equal(["Resize", "Flip"], steps.Select(e => (string)Tag(e, "egami.step.name")!));
        Assert.Equal([0, 1], steps.Select(e => (int)Tag(e, "egami.step.index")!));
        Assert.All(steps, e => Assert.True((double)Tag(e, "egami.step.seconds")! >= 0));
    }

    [Fact]
    public void DeriveTagsTheRasterItMade()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16);
        using Raster<Rgb8> derived = raster.Derive(ops => ops.Crop(new Rect(0, 0, 8, 4)), Ct);
        using Raster copy = raster.Derive(_ => { }, Ct);

        List<Activity> activities = Ours();
        Assert.Equal(2, activities.Count);
        Activity derive = activities[0];
        Assert.Equal("Egami.Derive", derive.OperationName);
        Assert.Equal("Crop", derive.GetTagItem("egami.chain"));
        Assert.Equal(8, derive.GetTagItem("egami.output.width"));
        Assert.Equal(4, derive.GetTagItem("egami.output.height"));
        Assert.Equal("Rgb8", derive.GetTagItem("egami.pixel_type"));
        Assert.Equal(0, activities[1].GetTagItem("egami.steps"));
        Assert.Equal(string.Empty, activities[1].GetTagItem("egami.chain"));
    }

    [Fact]
    public void AnimationStepsAndEveryFrameAreTimed()
    {
        using Raster<Rgba8> animation = Gif(3);
        animation.Apply(ops => ops.Reverse().Invert(), Ct);

        Activity apply = Assert.Single(Ours());
        Assert.Equal(3, apply.GetTagItem("egami.frames"));
        Assert.Equal(2, apply.Events.Count(e => e.Name == "egami.step"));
    }

    [Fact]
    public void AStepThatThrowsMarksTheChain()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        Assert.Throws<InvalidOperationException>(() => raster.Apply(ops => ops.Add(new Throwing()), Ct));

        Activity apply = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, apply.Status);
        Assert.Equal(typeof(InvalidOperationException).FullName, apply.GetTagItem("error.type"));
    }

    [Fact]
    public void TranscodeTagsItsChain()
    {
        using MemoryStream output = new();
        Raster.Transcode(new MemoryStream(Png(16, 9)), output, PngFormat.Info, ops => ops.Resize(8, 4).Invert());

        Activity transcode = Assert.Single(Ours());
        Assert.Equal("Resize ColorMatrix", transcode.GetTagItem("egami.chain"));
        Assert.Equal(2, transcode.GetTagItem("egami.steps"));
    }

    [Fact]
    public void NobodyListeningLeavesTheChainUntimed()
    {
        _listener.Dispose();
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        raster.Apply(ops => ops.FlipHorizontal(), Ct);
        Assert.Empty(Ours());
        Assert.Null(Tracer.StartChain(Tracer.Apply).StepTimes(1));
    }

    [Fact]
    public void DecoderIsOneActivityFromOpenToDisposeAndNeverCurrent()
    {
        byte[] png = Png(10, 6);
        Activity? inside;
        using (RasterDecoder decoder = RasterDecoder.Open(png))
        {
            Assert.Same(_parent, Activity.Current);
            using (Activity? app = TestSource.StartActivity("App"))
            {
                Assert.Equal(3, decoder.SkipRows(3));
                using Raster<Rgba8> band = Raster.Create<Rgba8>(10, 2);
                Assert.Equal(2, decoder.ReadRows(band));
                inside = Activity.Current;
            }

            Assert.Equal("App", inside?.OperationName);
            Assert.Empty(Ours());
        }

        Assert.Same(_parent, Activity.Current);
        Activity decode = Assert.Single(Ours());
        Assert.Equal("Egami.Decode", decode.OperationName);
        Assert.Equal(_parent.SpanId, decode.ParentSpanId);
        Assert.Equal("PNG", decode.GetTagItem("egami.format"));
        Assert.Equal(10, decode.GetTagItem("egami.width"));
        Assert.Equal(6, decode.GetTagItem("egami.height"));
        Assert.Equal(1, decode.GetTagItem("egami.frames"));
        Assert.Equal(5L, decode.GetTagItem("egami.rows"));
        Assert.Equal(false, decode.GetTagItem("egami.incremental"));
        Assert.Equal((long)png.Length, decode.GetTagItem("egami.bytes"));
        Assert.Equal(ActivityStatusCode.Unset, decode.Status);
    }

    [Fact]
    public void DecoderOfAPathCountsTheFileBytes()
    {
        byte[] png = Png(5, 5);
        string path = Path.Combine(Path.GetTempPath(), $"egami-tracing-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, png);
        try
        {
            using RasterDecoder decoder = RasterDecoder.Open(path);
            using Raster<Rgba8>? frame = decoder.ReadFrame<Rgba8>();
        }
        finally
        {
            File.Delete(path);
        }

        Activity decode = Assert.Single(Ours());
        Assert.Equal((long)png.Length, decode.GetTagItem("egami.bytes"));
        Assert.Equal(5L, decode.GetTagItem("egami.rows"));
        Assert.Single(decode.Events, e => e.Name == "egami.frame");
    }

    [Fact]
    public void EachFrameIsAnEventUpToTheCap()
    {
        const int frames = TraceSession.MaxFrameEvents + 5;
        byte[] gif = Gif(frames);
        using (RasterDecoder decoder = RasterDecoder.Open(gif))
        {
            using Raster<Rgba8> target = Raster.Create<Rgba8>(2, 2);
            while (decoder.ReadFrame(target) is not null)
            {
            }
        }

        Activity decode = Assert.Single(Ours());
        Assert.Equal(frames, decode.GetTagItem("egami.frames"));
        Assert.Equal(frames * 2L, decode.GetTagItem("egami.rows"));
        List<ActivityEvent> events = [.. decode.Events.Where(e => e.Name == "egami.frame")];
        Assert.Equal(TraceSession.MaxFrameEvents, events.Count);
        for (int i = 0; i < events.Count; i++)
        {
            Assert.Equal(i, Tag(events[i], "egami.frame.index"));
            Assert.IsType<double>(Tag(events[i], "egami.frame.seconds"));
        }
    }

    [Fact]
    public async Task IncrementalAndAsyncDecodersAreSessionsToo()
    {
        byte[] png = Png(7, 3);
        using (RasterDecoder incremental = RasterDecoder.OpenIncremental())
        {
            incremental.Append(png);
            incremental.EndOfInput();
            using Raster<Rgba8>? frame = incremental.ReadFrame<Rgba8>();
        }

        using (RasterDecoder decoder = await RasterDecoder.OpenAsync(new MemoryStream(png), cancellationToken: Ct))
        {
            using Raster<Rgba8> target = Raster.Create<Rgba8>(7, 3);
            await decoder.ReadFrameAsync(target, Ct);
        }

        List<Activity> decodes = Ours();
        Assert.Equal(2, decodes.Count);
        Assert.All(decodes, decode =>
        {
            Assert.Equal("Egami.Decode", decode.OperationName);
            Assert.Equal(_parent.SpanId, decode.ParentSpanId);
            Assert.Equal("PNG", decode.GetTagItem("egami.format"));
            Assert.Equal(1, decode.GetTagItem("egami.frames"));
            Assert.Equal(3L, decode.GetTagItem("egami.rows"));
        });
        Assert.Equal(true, decodes[0].GetTagItem("egami.incremental"));
        Assert.Equal((long)png.Length, decodes[0].GetTagItem("egami.bytes"));
        Assert.Equal(false, decodes[1].GetTagItem("egami.incremental"));
        Assert.Equal((long)png.Length, decodes[1].GetTagItem("egami.bytes"));
    }

    [Fact]
    public void AReadThatThrowsMarksTheDecoder()
    {
        using (RasterDecoder decoder = RasterDecoder.Open(Png(8, 8)))
        {
            using Raster<Rgba8> target = Raster.Create<Rgba8>(9, 8);
            Assert.Throws<ArgumentException>(() => decoder.ReadFrame(target));
        }

        Activity decode = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, decode.Status);
        Assert.Equal(typeof(ArgumentException).FullName, decode.GetTagItem("error.type"));
        Assert.Single(decode.Events, e => e.Name == "exception");
    }

    [Fact]
    public void AnOpenThatFailsIsAFailedDecodeActivity()
    {
        Assert.ThrowsAny<Exception>(() => RasterDecoder.Open(new byte[] { 1, 2, 3, 4 }));

        Activity decode = Assert.Single(Ours());
        Assert.Equal("Egami.Decode", decode.OperationName);
        Assert.Equal(ActivityStatusCode.Error, decode.Status);
    }

    [Fact]
    public void ADecoderNeverDisposedEndsAsNotDisposed()
    {
        OpenAndDrop(Png(4, 4));
        for (int i = 0; i < 10 && Ours().Count == 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Activity decode = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, decode.Status);
        Assert.Equal(TraceSession.NotDisposed, decode.GetTagItem("error.type"));
    }

    [Fact]
    public void EncoderIsOneActivityWithRowsAndBytes()
    {
        using MemoryStream stream = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, PngFormat.Info, 12, 8))
        {
            Assert.Same(_parent, Activity.Current);
            using Raster<Rgba8> band = Raster.Create<Rgba8>(12, 4);
            encoder.WriteRows(band);
            encoder.WriteRows(band);
            encoder.Complete();
        }

        Assert.Same(_parent, Activity.Current);
        Activity encode = Assert.Single(Ours());
        Assert.Equal("Egami.Encode", encode.OperationName);
        Assert.Equal(_parent.SpanId, encode.ParentSpanId);
        Assert.Equal("PNG", encode.GetTagItem("egami.format"));
        Assert.Equal(12, encode.GetTagItem("egami.width"));
        Assert.Equal(8, encode.GetTagItem("egami.height"));
        Assert.Equal(1, encode.GetTagItem("egami.frames"));
        Assert.Equal(8L, encode.GetTagItem("egami.rows"));
        Assert.Equal(stream.Length, encode.GetTagItem("egami.bytes"));
        Assert.Single(encode.Events, e => e.Name == "egami.frame");
    }

    [Fact]
    public async Task EncoderFramesAreEvents()
    {
        using MemoryStream stream = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, GifFormat.Info, 3, 3))
        {
            using Raster<Rgba8> frame = Raster.Create<Rgba8>(3, 3);
            encoder.WriteFrame(frame);
            await encoder.WriteFrameAsync(frame, cancellationToken: Ct);
            encoder.WriteFrame(frame);
            await encoder.CompleteAsync(Ct);
        }

        Activity encode = Assert.Single(Ours());
        Assert.Equal(3, encode.GetTagItem("egami.frames"));
        Assert.Equal(0L, encode.GetTagItem("egami.rows"));
        Assert.Equal([0, 1, 2], encode.Events.Where(e => e.Name == "egami.frame").Select(e => (int)Tag(e, "egami.frame.index")!));
    }

    [Fact]
    public void AWriteThatThrowsMarksTheEncoder()
    {
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(new MemoryStream(), PngFormat.Info, 4, 4))
        {
            using Raster<Rgba8> wrong = Raster.Create<Rgba8>(5, 1);
            Assert.Throws<ArgumentException>(() => encoder.WriteRows(wrong));
        }

        Activity encode = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, encode.Status);
        Assert.Equal(typeof(ArgumentException).FullName, encode.GetTagItem("error.type"));
    }

    [Fact]
    public async Task LoadsSavesAndTranscodesStartNoSessionsOfTheirOwn()
    {
        byte[] png = Png(9, 9);
        using (Raster<Rgba8> target = Raster.Create<Rgba8>(9, 9))
        {
            Raster.LoadInto(new MemoryStream(png), target);
        }

        using (MemoryStream output = new())
        {
            Raster.Transcode(new MemoryStream(png), output, PngFormat.Info, ops => ops.Resize(4, 4));
        }

        using (MemoryStream output = new())
        {
            await Raster.TranscodeAsync(new MemoryStream(png), output, PngFormat.Info, ops => ops.Resize(4, 4), cancellationToken: Ct);
        }

        Assert.Equal(["Egami.Load", "Egami.Transcode", "Egami.Transcode"], Ours().Select(x => x.OperationName));
    }

    [Fact]
    public void NobodyListeningStartsNothing()
    {
        // With no listener for "Egami", a session holds no activity and allocates nothing for tracing.
        _listener.Dispose();
        byte[] png = Png(4, 4);
        using RasterDecoder decoder = RasterDecoder.Open(png);
        Assert.Null(typeof(RasterDecoder).GetField("_trace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(decoder));
        using RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(new MemoryStream(), PngFormat.Info, 4, 4);
        Assert.Null(typeof(RasterEncoder<Rgba8>).GetField("_trace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(encoder));
    }

    [Fact]
    public void TheDocsListEveryNameOnce()
    {
        string root = RepoRoot();
        string code = File.ReadAllText(Path.Combine(root, "src", "Egami", "Formats", "Tracer.cs"));
        SortedSet<string> inCode = new(NameInCode().Matches(code).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

        string docs = File.ReadAllText(Path.Combine(root, "docs", "articles", "diagnostics.md"));
        docs = docs[docs.IndexOf("## Tracing", StringComparison.Ordinal)..docs.IndexOf("## Catalog", StringComparison.Ordinal)];
        List<string> inDocs = [.. NameInDocs().Matches(docs).Select(m => m.Groups[1].Value)];

        Assert.Equal(inDocs.Count, inDocs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(inCode, new SortedSet<string>(inDocs, StringComparer.Ordinal));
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

    [System.Text.RegularExpressions.GeneratedRegex(@"""(Egami\.[A-Z][A-Za-z]+|egami\.[a-z_.]+|error\.type)""")]
    private static partial System.Text.RegularExpressions.Regex NameInCode();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?m)^\| (?:Activity|Tag|Event|Event tag|Value) \| `([^`]+)` \|")]
    private static partial System.Text.RegularExpressions.Regex NameInDocs();

    private static object? Tag(ActivityEvent e, string name) => e.Tags.FirstOrDefault(t => t.Key == name).Value;

    /// <summary>Makes a 2×2 animation of <paramref name="frames"/> frames outside the test's trace.</summary>
    private static Raster<Rgba8> Gif(int frames)
    {
        Activity? current = Activity.Current;
        Activity.Current = null;
        try
        {
            using MemoryStream stream = new();
            using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, GifFormat.Info, 2, 2))
            {
                using Raster<Rgba8> frame = Raster.Create<Rgba8>(2, 2);
                for (int i = 0; i < frames; i++)
                {
                    frame.Row(0)[0] = new Rgba8((byte)i, 0, 0, 255);
                    encoder.WriteFrame(frame);
                }

                encoder.Complete();
            }

            return Raster.Load<Rgba8>(stream.ToArray());
        }
        finally
        {
            Activity.Current = current;
        }
    }

    private sealed class Throwing : global::Egami.Operations.IRasterOperation
    {
        public Size OutputSize(Size input) => input;

        public void Run<TPixel>(global::Egami.Operations.OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel> => throw new InvalidOperationException("Step failed.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void OpenAndDrop(byte[] png)
    {
        RasterDecoder decoder = RasterDecoder.Open(png);
        GC.KeepAlive(decoder.Info);
    }

    /// <summary>Encodes a test input outside the test's trace, so its save is not one of the activities checked.</summary>
    private static byte[] Png(int width, int height)
    {
        Activity? current = Activity.Current;
        Activity.Current = null;
        try
        {
            using Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
            using MemoryStream stream = new();
            raster.Save(stream, PngFormat.Info);
            return stream.ToArray();
        }
        finally
        {
            Activity.Current = current;
        }
    }

    /// <summary>Encodes a 2×2 GIF of <paramref name="frames"/> frames outside the test's trace.</summary>
    private static byte[] Gif(int frames)
    {
        Activity? current = Activity.Current;
        Activity.Current = null;
        try
        {
            using MemoryStream stream = new();
            using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, GifFormat.Info, 2, 2))
            {
                using Raster<Rgba8> frame = Raster.Create<Rgba8>(2, 2);
                for (int i = 0; i < frames; i++)
                {
                    frame.Row(0)[0] = new Rgba8((byte)i, 0, 0, 255);
                    encoder.WriteFrame(frame);
                }

                encoder.Complete();
            }

            return stream.ToArray();
        }
        finally
        {
            Activity.Current = current;
        }
    }

    private void Stopped(Activity activity)
    {
        if (activity.Source.Name is EgamiTracing.SourceName)
        {
            _stopped.Enqueue(activity);
        }
    }

    /// <summary>The Egami activities of this test's trace, in the order they stopped.</summary>
    private List<Activity> Ours()
    {
        return [.. _stopped.Where(x => x.TraceId == _parent.TraceId)];
    }
}
