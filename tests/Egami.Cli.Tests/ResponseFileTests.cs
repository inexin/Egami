namespace Egami.Cli.Tests;

/// <summary>A typed <c>@name</c> is a response file, unless it names a file as written or the output of a command.</summary>
public sealed class ResponseFileTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void AFileWhoseNameStartsWithAtIsTheInput()
    {
        _tool.Copy(Png, "@2x.png");
        File.WriteAllText(_tool.PathOf("2x.png"), "--help");

        Ok("convert", "@2x.png", "-o", "out.bmp");

        Assert.True(File.Exists(_tool.PathOf("out.bmp")));
    }

    [Theory]
    [InlineData("-o")]
    [InlineData("--output")]
    public void ANewOutputMayStartWithAt(string option)
    {
        _tool.Copy(Png, "a.png");

        Ok("convert", "a.png", option, "@2x.bmp");

        Assert.True(File.Exists(_tool.PathOf("@2x.bmp")));
    }

    [Fact]
    public void AResponseFileStillGivesArguments()
    {
        _tool.Copy(Png, "a.png");
        File.WriteAllLines(_tool.PathOf("args.rsp"), ["a.png", "-o", "from-file.bmp"]);

        Ok("convert", "@args.rsp");

        Assert.True(File.Exists(_tool.PathOf("from-file.bmp")));
    }

    private void Ok(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);
    }
}
