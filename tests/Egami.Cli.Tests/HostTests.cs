using System.Text.Json;

using Egami.Cli.Mcp;

namespace Egami.Cli.Tests;

/// <summary>Programs run as <c>egami-name</c>, shared options before <c>run</c>, and the words an MCP call stands for.</summary>
public sealed class HostTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("my file.png")]
    [InlineData("a&echo INJECTED")]
    [InlineData("x^y|z<w>")]
    [InlineData("a,b;c=d")]
    [InlineData("100%")]
    public void AScriptGetsAnArgumentAsItIs(string argument)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "cmd.exe runs .cmd programs on Windows only.");
        Script("echoes", "@echo off\r\nset \"EGAMIARG=%~1\"\r\nset EGAMIARG\r\necho END \"%~2\"\r\n");

        ToolRun run = _tool.Run("echoes", argument, "second word");

        Assert.True(run.Code == 0, run.Error);
        Assert.Equal([$"EGAMIARG={argument}", "END \"second word\""], run.Text.Lines().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void AScriptDoesNotExpandAVariableInAnArgument()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "cmd.exe runs .cmd programs on Windows only.");
        Script("echoes", "@echo off\r\nset \"EGAMIARG=%~1\"\r\nset EGAMIARG\r\n");
        string path = System.Environment.GetEnvironmentVariable("PATH")!;

        ToolRun run = _tool.Run("echoes", "%PATH%");

        Assert.True(run.Code == 0, run.Error);
        Assert.DoesNotContain(path, run.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PATH", run.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("end \\", "\"end \\\\\"")]
    [InlineData("a(1).png", "a(1).png")]
    public void ScriptArgumentsAreQuotedOnlyWhereTheyMustBe(string argument, string quoted)
    {
        Assert.Equal($"/d /v:off /s /c \"\"C:\\x.cmd\" {quoted}\"", External.ScriptArguments("C:\\x.cmd", [argument]));
    }

    [Fact]
    public void ALineBreakCannotReachAScript()
    {
        Assert.Throws<UsageException>(() => External.ScriptArguments("C:\\x.cmd", ["a\nb"]));
    }

    [Fact]
    public void AProgramThatCannotStartIsAnError()
    {
        string name = OperatingSystem.IsWindows() ? "egami-broken.exe" : "egami-broken";
        File.WriteAllBytes(_tool.PathOf(name), [1, 2, 3, 4]);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_tool.PathOf(name), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        _tool.Environment["PATH"] = _tool.Folder;

        ToolRun run = _tool.Run("broken");

        Assert.True(run.Code == ExitCodes.Failed, $"exit {run.Code}: {run.Error}");
        Assert.Contains("Could not start", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWithoutAnExecuteBitIsNoProgram()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no execute bit.");
        File.WriteAllText(_tool.PathOf("egami-note"), "text");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_tool.PathOf("egami-note"), UnixFileMode.UserRead);
        }
        _tool.Environment["PATH"] = _tool.Folder;

        ToolRun run = _tool.Run("note");

        Assert.True(run.Code == ExitCodes.Usage, $"exit {run.Code}: {run.Error}");
    }

    [Theory]
    [InlineData("-v")]
    [InlineData("-q")]
    [InlineData("--debug")]
    [InlineData("--limit", "pixels=1G")]
    public void SharedOptionsMayComeBeforeRun(params string[] options)
    {
        _tool.Copy(Png, "a.png");

        ToolRun run = _tool.Run([.. options, "run", "a.png", "resize", "50%", "+", "save", "out.png"]);

        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public void TheStepListTakesSharedOptionsBeforeRun()
    {
        ToolRun run = _tool.Run("-q", "run", "--list");

        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("resize", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnMcpCallPutsPositionalValuesInTheCommandsOrder()
    {
        ToolInfo layers = ToolCatalog.Tools.Single(t => t.Name == "layers");
        Dictionary<string, JsonElement> arguments = new()
        {
            ["folder"] = JsonSerializer.SerializeToElement("out"),
            ["input"] = JsonSerializer.SerializeToElement("a.psd"),
        };

        (string[] words, _, _) = ToolCall.Words(layers, arguments, null);

        Assert.Equal(["layers", "--", "a.psd", "out"], words);
    }

    private void Script(string name, string text)
    {
        // A folder with a space, as under Program Files.
        string folder = Directory.CreateDirectory(_tool.PathOf("my tools")).FullName;
        File.WriteAllText(Path.Combine(folder, $"egami-{name}.cmd"), text);
        _tool.Environment["PATH"] = folder;
    }
}
