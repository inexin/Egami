namespace Egami.Cli.Tests;

/// <summary>What the inputs on a command line stand for: names taken as they are, sets, and folders reached through links.</summary>
public sealed class InputExpansionTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();
    private readonly List<string> _links = [];

    public void Dispose()
    {
        // Removed as links first, so that clearing the scratch folder does not go through them.
        foreach (string link in _links)
        {
            Directory.Delete(link);
        }

        _tool.Dispose();
    }

    [Theory]
    [InlineData("photo[1].png")]
    [InlineData("a[].png")]
    [InlineData("Album [2020]/x.png")]
    [InlineData("Album [2020]/*.png")]
    public void AnExistingNameWithBracketsIsTakenAsItIs(string input)
    {
        _tool.Copy(Png, input.Replace("*", "x", StringComparison.Ordinal));
        _tool.Copy(Png, "photo1.png");
        _tool.Copy(Png, "Album 2/y.png");

        ToolRun run = _tool.Run("convert", input, "-o", "out/{name}.bmp");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        string name = Path.GetFileNameWithoutExtension(input.Replace("*", "x", StringComparison.Ordinal));
        Assert.Equal([name + ".bmp"], Directory.GetFiles(_tool.PathOf("out")).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("b[].png")]
    [InlineData("b[!].png")]
    [InlineData("b[z-a].png")]
    public void ASetThatCannotBeReadIsAUsageError(string input)
    {
        _tool.Copy(Png, "b.png");

        ToolRun run = _tool.Run("info", input);

        Assert.True(run.Code == ExitCodes.Usage, $"exit {run.Code}: {run.Error}");
    }

    [Theory]
    [InlineData("t/**/*.png")]
    [InlineData("t", "--recursive")]
    public void ALinkBackUpListsAFileOnce(params string[] inputs)
    {
        _tool.Copy(Png, "t/x.png");
        Link("t/loop", "t");

        ToolRun run = _tool.Run(["convert", .. inputs, "-o", "out/{index}.bmp"]);

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Single(Directory.GetFiles(_tool.PathOf("out")));
    }

    [Fact]
    public void ALinkedFolderIsStillFollowedAndAFileKeepsItsOwnPath()
    {
        _tool.Copy(Png, "t/real/in.png");
        _tool.Copy(Png, "elsewhere/out.png");
        Link("t/again", "t/real");
        Link("t/more", "elsewhere");

        ToolRun run = _tool.Run("convert", "t/**/*.png", "-o", "o/{dir}/{name}.bmp");

        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.True(File.Exists(_tool.PathOf("o/real/in.bmp")));
        Assert.True(File.Exists(_tool.PathOf("o/more/out.bmp")));
        Assert.False(Directory.Exists(_tool.PathOf("o/again")));
    }

    private void Link(string name, string target)
    {
        string link = _tool.PathOf(name);
        if (OperatingSystem.IsWindows())
        {
            PathPolicyTests.Junction(link, _tool.PathOf(target));
        }
        else
        {
            Directory.CreateSymbolicLink(link, _tool.PathOf(target));
        }

        _links.Add(link);
    }
}
