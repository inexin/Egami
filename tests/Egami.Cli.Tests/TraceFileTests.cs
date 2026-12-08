using System.Text.Json;

using Egami.Cli.Host;
using Egami.Cli.Hosting;

namespace Egami.Cli.Tests;

/// <summary>
/// <c>--trace file.json</c> writes Chrome Trace Event JSON of the command's Egami activities. The listener hears the whole
/// process, so tests running at the same time may add activities of their own: the checks look for what the command did, on
/// the thread it ran on (the test's own, as <see cref="Tool.Run(string[])"/> runs the command in place).
/// </summary>
public sealed class TraceFileTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void ConvertWritesItsLoadAndSave()
    {
        string png = _tool.Copy("pngsuite/basn6a08.png");
        int thread = Environment.CurrentManagedThreadId;
        ToolRun run = _tool.Run("convert", png, "--trace", "out/trace.json", "-o", "out.qoi");
        Assert.True(run.Code == 0, run.Error);

        JsonElement root = JsonDocument.Parse(File.ReadAllBytes(_tool.PathOf("out/trace.json"))).RootElement;
        Assert.Equal("ms", root.GetProperty("displayTimeUnit").GetString());
        List<JsonElement> events = [.. root.GetProperty("traceEvents").EnumerateArray()];
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "M" && e.GetProperty("args").GetProperty("name").GetString() == "egami");
        JsonElement load = Assert.Single(events, e => Is(e, "Egami.Load", thread) && e.GetProperty("args").GetProperty("egami.format").GetString() == "PNG" && e.GetProperty("args").GetProperty("egami.width").GetInt32() == 32);
        Assert.Equal("Egami", load.GetProperty("cat").GetString());
        Assert.True(load.GetProperty("dur").GetDouble() > 0);
        Assert.True(load.GetProperty("ts").GetDouble() >= 0);
        Assert.Contains(events, e => Is(e, "Egami.Save", thread) && e.GetProperty("args").GetProperty("egami.format").GetString() == "QOI");
    }

    [Fact]
    public void AFailedCommandStillWritesItsTrace()
    {
        File.WriteAllBytes(_tool.PathOf("broken.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0]);
        int thread = Environment.CurrentManagedThreadId;
        ToolRun run = _tool.Run("--trace=t.json", "convert", "broken.png", "-o", "out.qoi");
        Assert.NotEqual(0, run.Code);

        List<JsonElement> events = [.. JsonDocument.Parse(File.ReadAllBytes(_tool.PathOf("t.json"))).RootElement.GetProperty("traceEvents").EnumerateArray()];
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "X" && On(e, thread) && e.GetProperty("args").TryGetProperty("status", out JsonElement status) && status.GetString() == "error");
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "i" && On(e, thread) && e.GetProperty("name").GetString() == "exception");
        Assert.DoesNotContain(events, e => e.GetProperty("args").TryGetProperty("exception.stacktrace", out _));
    }

    [Fact]
    public void TraceNeedsAFile()
    {
        ToolRun run = _tool.Run("info", "x.png", "--trace");
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("--trace needs a file", run.Error, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Usage, _tool.Run("--trace", "a.json", "info", "x.png", "--trace", "b.json").Code);
    }

    [Fact]
    public void TakeLeavesEverythingElseAndStopsAtDoubleDash()
    {
        Assert.Equal(["convert", "a.png", "-o", "b.png"], TraceFile.Take(["convert", "--trace", "t.json", "a.png", "-o", "b.png"], out string? path));
        Assert.Equal("t.json", path);
        string[] untouched = ["convert", "--", "--trace", "t.json"];
        Assert.Same(untouched, TraceFile.Take(untouched, out path));
        Assert.Null(path);
    }

    [Fact]
    public void AnMcpToolCallCannotAskForATrace()
    {
        string png = _tool.Copy("pngsuite/basn6a08.png");
        StringWriter error = new();
        CliConsole console = new(() => new MemoryStream(), () => new MemoryStream(), new StringWriter(), error);
        int code = Cli.Run(["info", png, "--trace", "t.json"], console, _tool.Folder, _ => null, session => session.Paths = new PathPolicy([_tool.Folder], _tool.Folder, "info"));

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("not by a tool call", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("t.json")));
    }

    [Fact]
    public void HelpListsTrace()
    {
        ToolRun run = _tool.Run("--help");
        Assert.Contains("--trace <file.json>", run.Text, StringComparison.Ordinal);
    }

    private static bool Is(JsonElement e, string name, int thread) => e.GetProperty("ph").GetString() == "X" && On(e, thread) && e.GetProperty("name").GetString() == name;

    private static bool On(JsonElement e, int thread) => e.GetProperty("tid").GetInt32() == thread;
}
