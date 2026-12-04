using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

using Egami.Fonts.Layout;
using Egami.Fonts.Tests.Layout;

namespace Egami.Fonts.Tests;

/// <summary>Each paragraph layout is one activity on <see cref="FontsTracing.SourceName"/>. Each test runs under a parent activity of its own and keeps only the activities of that trace.</summary>
public sealed partial class FontsTracingTests : IDisposable
{
    private const string TestSourceName = "Egami.Fonts.Tests.Tracing";
    private static readonly ActivitySource TestSource = new(TestSourceName);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;
    private readonly Activity _parent;

    public FontsTracingTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is FontsTracing.SourceName or TestSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == FontsTracing.SourceName)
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
    public void ALayoutIsOneActivityWithCharactersAndLines()
    {
        const string text = "Egami lays this paragraph out over a few lines of text.";
        TextLayout layout = Paragraph.Create(text, ParagraphTests.Style("NotoSans-Regular.ttf")).Layout(80);

        Activity activity = Assert.Single(Ours());
        Assert.Equal("Egami.Fonts.Layout", activity.OperationName);
        Assert.Equal(_parent.SpanId, activity.ParentSpanId);
        Assert.Equal(text.Length, activity.GetTagItem("egami.characters"));
        Assert.Equal(layout.Lines.Count, activity.GetTagItem("egami.lines"));
        Assert.True(layout.Lines.Count > 1);
    }

    [Fact]
    public void ABadWidthStartsNothing()
    {
        Paragraph paragraph = Paragraph.Create("x", ParagraphTests.Style("NotoSans-Regular.ttf"));
        Assert.Throws<ArgumentOutOfRangeException>(() => paragraph.Layout(-1));
        Assert.Empty(Ours());
    }

    [Fact]
    public void TheDocsListEveryNameOnce()
    {
        string root = RepoRoot();
        string code = string.Concat(SourceFiles.Select(f => File.ReadAllText(Path.Combine(root, f))));
        SortedSet<string> inCode = new(NameInCode().Matches(code).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

        string docs = File.ReadAllText(Path.Combine(root, "docs", "articles", "diagnostics.md"));
        docs = docs[docs.IndexOf("### Egami.Fonts\n", StringComparison.Ordinal)..];
        docs = docs[..docs.IndexOf("\n#", 5, StringComparison.Ordinal)];
        List<string> inDocs = [.. NameInDocs().Matches(docs).Select(m => m.Groups[1].Value)];

        Assert.Equal(inDocs.Count, inDocs.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(inCode, new SortedSet<string>(inDocs, StringComparer.Ordinal));
    }

    private static readonly string[] SourceFiles = ["src/Egami.Fonts/FontsTracing.cs", "src/Egami.Fonts/Layout/Paragraph.cs"];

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

    [GeneratedRegex(@"""(Egami\.Fonts\.[A-Z][A-Za-z]+|egami\.[a-z_.]+|error\.type)""")]
    private static partial Regex NameInCode();

    [GeneratedRegex(@"(?m)^\| (?:Activity|Tag|Event|Event tag|Value) \| `([^`]+)` \|")]
    private static partial Regex NameInDocs();
}
