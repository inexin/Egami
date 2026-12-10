using System.Text.Json;

namespace Egami.Video.Cli.Tests;

/// <summary><c>egami-video --trace file.json</c> writes Chrome Trace Event JSON of the command's Egami activities.</summary>
public sealed class TraceFileTests
{
    [Fact]
    public void ThumbnailWritesATrace()
    {
        using Tool tool = new();
        AnalyzeTests.WriteClip(tool.PathOf("clip.mkv"));
        ToolRun run = tool.Run("thumbnail", "clip.mkv", "-o", "thumb.png", "--trace", "trace.json");
        Assert.True(run.Code == 0, run.Error);

        JsonElement root = JsonDocument.Parse(File.ReadAllBytes(tool.PathOf("trace.json"))).RootElement;
        List<JsonElement> events = [.. root.GetProperty("traceEvents").EnumerateArray()];
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "M" && e.GetProperty("args").GetProperty("name").GetString() == "egami-video");
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "X" && e.GetProperty("name").GetString() == "Egami.Save" && e.GetProperty("args").GetProperty("egami.format").GetString() == "PNG");
    }

    [Fact]
    public void HelpListsTrace()
    {
        using Tool tool = new();
        Assert.Contains("--trace", tool.Run("--help").Text, StringComparison.Ordinal);
    }
}
