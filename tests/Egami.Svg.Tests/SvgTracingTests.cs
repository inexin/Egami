using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Draws and rasterizes are one activity each on <see cref="SvgTracing.SourceName"/>. Each test runs under a parent activity of its own and keeps only the activities of that trace.</summary>
public sealed partial class SvgTracingTests : IDisposable
{
    private const string TestSourceName = "Egami.Svg.Tests.Tracing";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly Activity _parent;

    public SvgTracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is SvgTracing.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == SvgTracing.SourceName)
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

    private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'><rect width='20' height='10' fill='red'/></svg>";

    [Fact]
    public void RasterizeIsOneActivityWithTheSize()
    {
        SvgDocument document = SvgDocument.Parse(Svg);
        using Raster<Rgba8> raster = document.Rasterize<Rgba8>(new SvgRenderOptions { Scale = 2 });

        Activity render = Assert.Single(Ours());
        Assert.Equal("Egami.Svg.Render", render.OperationName);
        Assert.Equal(_parent.SpanId, render.ParentSpanId);
        Assert.Equal(40, render.GetTagItem("egami.width"));
        Assert.Equal(20, render.GetTagItem("egami.height"));
    }

    [Fact]
    public void DrawOfAMissingElementFails()
    {
        SvgDocument document = SvgDocument.Parse(Svg);
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(20, 10);
        using Drawing.RasterCanvas<Rgba8> canvas = new(raster);
        Assert.Throws<ArgumentException>(() => document.Draw(canvas, "nowhere"));
        document.Draw(canvas);

        List<Activity> renders = Ours();
        Assert.Equal(2, renders.Count);
        Assert.Equal(ActivityStatusCode.Error, renders[0].Status);
        Assert.Equal(typeof(ArgumentException).FullName, renders[0].GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Unset, renders[1].Status);
        Assert.Equal(20, renders[1].GetTagItem("egami.width"));
    }

    [Fact]
    public void TheDocsListEveryNameOnce()
    {
        string root = RepoRoot();
        string code = string.Concat(SourceFiles.Select(f => File.ReadAllText(Path.Combine(root, f))));
        SortedSet<string> inCode = new(NameInCode().Matches(code).Select(m => m.Groups[1].Value), StringComparer.Ordinal)
        {
            // Set by the shared PackageTracing.Fail, whose session names Egami.Svg does not use.
            "error.type",
        };

        string docs = File.ReadAllText(Path.Combine(root, "docs", "articles", "diagnostics.md"));
        docs = docs[docs.IndexOf("### Egami.Svg\n", StringComparison.Ordinal)..];
        docs = docs[..docs.IndexOf("\n#", 5, StringComparison.Ordinal)];
        List<string> inDocs = [.. NameInDocs().Matches(docs).Select(m => m.Groups[1].Value)];

        Assert.Equal(inDocs.Count, inDocs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(inCode, new SortedSet<string>(inDocs, StringComparer.Ordinal));
    }

    private static readonly string[] SourceFiles = ["src/Egami.Svg/SvgTracing.cs", "src/Egami.Svg/SvgDocument.cs"];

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

    [GeneratedRegex(@"""(Egami\.Svg\.[A-Z][A-Za-z]+|egami\.[a-z_.]+|error\.type)""")]
    private static partial Regex NameInCode();

    [GeneratedRegex(@"(?m)^\| (?:Activity|Tag|Event|Event tag|Value) \| `([^`]+)` \|")]
    private static partial Regex NameInDocs();
}
