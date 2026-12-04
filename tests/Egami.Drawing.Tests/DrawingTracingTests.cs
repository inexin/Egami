using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

using Egami.Drawing.Tracing;
using Egami.Pixels;

using TraceOptions = Egami.Drawing.Tracing.TraceOptions;

namespace Egami.Drawing.Tests;

/// <summary>Canvases are sessions and bitmap traces one activity each on <see cref="DrawingTracing.SourceName"/>. Each test runs under a parent activity of its own and keeps only the activities of that trace.</summary>
public sealed partial class DrawingTracingTests : IDisposable
{
    private const string TestSourceName = "Egami.Drawing.Tests.Tracing";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly Activity _parent;

    public DrawingTracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is DrawingTracing.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == DrawingTracing.SourceName)
                {
                    _stopped.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
        _parent = TestSource.StartActivity("Test")!;
    }

    public void Dispose()
    {
        _parent.Dispose();
        _listener.Dispose();
    }

    [Fact]
    public void ACanvasIsASessionThatNeverBecomesCurrent()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(30, 20);
        using (RasterCanvas<Rgba8> canvas = new(raster))
        {
            Assert.Same(_parent, Activity.Current);
            canvas.Clear(new Rgba8(255, 0, 0, 255));
            Assert.Empty(Ours());
        }

        Activity session = Assert.Single(Ours());
        Assert.Equal("Egami.Drawing.Canvas", session.OperationName);
        Assert.Equal(_parent.SpanId, session.ParentSpanId);
        Assert.Equal(30, session.GetTagItem("egami.width"));
        Assert.Equal(20, session.GetTagItem("egami.height"));
    }

    [Fact]
    public void ACanvasNeverDisposedEndsAsNotDisposed()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        CreateAndDrop(raster);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        Activity session = Assert.Single(Ours());
        Assert.Equal(ActivityStatusCode.Error, session.Status);
        Assert.Equal("egami.not_disposed", session.GetTagItem("error.type"));
    }

    [Fact]
    public void ATraceIsOneActivityWithItsShapes()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(16, 16);
        raster.Row(8).Fill(new Rgba8(0, 0, 0, 255));
        TraceResult result = raster.Trace(TraceOptions.BlackAndWhite);

        Activity trace = Assert.Single(Ours());
        Assert.Equal("Egami.Drawing.Trace", trace.OperationName);
        Assert.Equal(16, trace.GetTagItem("egami.width"));
        Assert.Equal(TraceOptions.BlackAndWhite.Mode.ToString(), trace.GetTagItem("egami.trace.mode"));
        Assert.Equal(result.Shapes.Count, trace.GetTagItem("egami.shapes"));
    }

    [Fact]
    public void NobodyListeningStartsNothing()
    {
        _listener.Dispose();
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        using RasterCanvas<Rgba8> canvas = new(raster);
        Assert.Null(typeof(RasterCanvas<Rgba8>).GetField("_trace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(canvas));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void CreateAndDrop(Raster<Rgba8> raster)
    {
        RasterCanvas<Rgba8> canvas = new(raster);
        GC.KeepAlive(canvas.Options);
    }

    [Fact]
    public void TheDocsListEveryNameOnce()
    {
        string root = RepoRoot();
        string code = string.Concat(SourceFiles.Select(f => File.ReadAllText(System.IO.Path.Combine(root, f))));
        SortedSet<string> inCode = new(NameInCode().Matches(code).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

        string docs = File.ReadAllText(System.IO.Path.Combine(root, "docs", "articles", "diagnostics.md"));
        docs = docs[docs.IndexOf("### Egami.Drawing\n", StringComparison.Ordinal)..];
        docs = docs[..docs.IndexOf("\n#", 5, StringComparison.Ordinal)];
        List<string> inDocs = [.. NameInDocs().Matches(docs).Select(m => m.Groups[1].Value)];

        Assert.Equal(inDocs.Count, inDocs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(inCode, new SortedSet<string>(inDocs, StringComparer.Ordinal));
    }

    private static readonly string[] SourceFiles = ["src/Egami.Drawing/DrawingTracing.cs", "src/Egami.Drawing/RasterCanvas.cs", "src/Egami.Drawing/Tracing/Tracer.cs", "src/Shared/Tracing/PackageTracing.cs"];

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "Egami.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private List<Activity> Ours() => [.. _stopped.Where(x => x.TraceId == _parent.TraceId)];

    [GeneratedRegex(@"""(Egami\.Drawing\.[A-Z][A-Za-z]+|egami\.[a-z_.]+|error\.type)""")]
    private static partial Regex NameInCode();

    [GeneratedRegex(@"(?m)^\| (?:Activity|Tag|Event|Event tag|Value) \| `([^`]+)` \|")]
    private static partial Regex NameInDocs();
}
