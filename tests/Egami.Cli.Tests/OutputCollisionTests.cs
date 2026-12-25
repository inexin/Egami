namespace Egami.Cli.Tests;

/// <summary>A run writes over none of the files it reads, and gives no two inputs one output.</summary>
public sealed class OutputCollisionTests : IDisposable
{
    private const string Jpeg = "jpeg/duck-420.jpg";

    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("convert", "a.jpg", "a.png", "-o", "{name}.png")]
    [InlineData("convert", "a.jpg", "a.png", "-o", "sub/../{name}.png")]
    [InlineData("run", "a.jpg", "a.png", "resize", "50%", "+", "save", "{name}.png")]
    [InlineData("trace", "a.jpg", "a.png", "-o", "{name}.png")]
    public void AnotherInputIsNotReplaced(params string[] args)
    {
        _tool.Copy(Jpeg, "a.jpg");
        _tool.Copy(Png, "a.png");
        byte[] before = File.ReadAllBytes(_tool.PathOf("a.png"));

        Refused(args);

        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("a.png")));
    }

    [Fact]
    public void ADifferentSpellingOfAnInputIsNotReplaced()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Names differ by case elsewhere.");
        _tool.Copy(Jpeg, "a.jpg");
        _tool.Copy(Png, "a.png");
        byte[] before = File.ReadAllBytes(_tool.PathOf("a.png"));

        Refused("convert", "a.jpg", "a.png", "-o", "{name}.PNG");

        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("a.png")));
    }

    [Theory]
    [InlineData("convert", "-o", "out/")]
    [InlineData("metadata", "set", "--title", "x", "-o", "out/")]
    public void TwoInputsDoNotShareAnOutput(params string[] command)
    {
        _tool.Copy(Jpeg, "a/x.jpg");
        _tool.Copy(Jpeg, "b/x.jpg");

        Refused([.. command, "a/x.jpg", "b/x.jpg"]);

        Assert.False(File.Exists(_tool.PathOf("out/x.jpg")));
    }

    [Fact]
    public void TwoFontsDoNotShareAnOutput()
    {
        _tool.Copy("../fonts/NotoSans-Regular.ttf", "a/x.ttf");
        _tool.Copy("../fonts/NotoSans-Regular.ttf", "b/x.ttf");

        Refused("font", "convert", "a/x.ttf", "b/x.ttf", "-o", "out/");

        Assert.False(File.Exists(_tool.PathOf("out/x.woff2")));
    }

    [Theory]
    [InlineData("montage", "a.png", "b.png", "-o", "b.png")]
    [InlineData("overlay", "a.png", "b.png", "-o", "b.png")]
    [InlineData("frames", "join", "a.png", "b.png", "-o", "b.png")]
    public void ACommandWithOneOutputDoesNotReplaceAnyFileItReads(params string[] args)
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Png, "b.png");
        byte[] before = File.ReadAllBytes(_tool.PathOf("b.png"));

        Refused(args);

        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("b.png")));
    }

    [Fact]
    public void AnInputReachedThroughALinkedFolderIsNotReplaced()
    {
        _tool.Copy(Png, "real/x.png");
        if (OperatingSystem.IsWindows())
        {
            PathPolicyTests.Junction(_tool.PathOf("link"), _tool.PathOf("real"));
        }
        else
        {
            Directory.CreateSymbolicLink(_tool.PathOf("link"), _tool.PathOf("real"));
        }

        byte[] before = File.ReadAllBytes(_tool.PathOf("real/x.png"));

        Refused("convert", "real/x.png", "-o", "link/x.png");

        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("real/x.png")));

        // Removed as a link, so that clearing the scratch folder does not go through it.
        Directory.Delete(_tool.PathOf("link"));
    }

    [Fact]
    public void InPlaceStillReplacesInputs()
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Png, "b.png");

        ToolRun run = _tool.Run("flip", "a.png", "b.png", "--direction", "both", "--in-place");

        Assert.True(run.Code == 0, run.Error);
    }

    private void Refused(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == ExitCodes.Usage, $"exit {run.Code}: {run.Error}");
    }
}
