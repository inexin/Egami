using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>Lottie inputs: .json, .lottie and .tgs, with <c>--animation</c>, <c>--theme</c>, <c>--slot</c>, <c>--at</c> and <c>--animate</c>.</summary>
public sealed class LottieCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public LottieCommandTests()
    {
        File.WriteAllText(_tool.PathOf("red.json"), Square("[1,0,0]"));
        using (GZipStream gzip = new(File.Create(_tool.PathOf("red.tgs")), CompressionLevel.Optimal))
        {
            gzip.Write(Encoding.UTF8.GetBytes(Square("[1,0,0]")));
        }

        using ZipArchive zip = ZipFile.Open(_tool.PathOf("two.lottie"), ZipArchiveMode.Create);
        foreach ((string name, string content) in new[]
        {
            ("manifest.json", """{"version":"2","animations":[{"id":"red"},{"id":"blue"}],"themes":[{"id":"night"}]}"""),
            ("a/red.json", Square("[1,0,0]")),
            ("a/blue.json", Square("[0,0,1]")),
            ("t/night.json", """{"rules":[{"id":"main","type":"Color","value":[0,0,0]}]}"""),
        })
        {
            using StreamWriter writer = new(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    public void Dispose() => _tool.Dispose();

    // A square filled with the slot "main", which moves from the left half to the right one in the second second.
    private static string Square(string color) =>
        "{\"v\":\"5.7.0\",\"w\":100,\"h\":100,\"fr\":10,\"ip\":0,\"op\":20,\"markers\":[{\"cm\":\"second\",\"tm\":10,\"dr\":10}],"
        + "\"slots\":{\"main\":{\"p\":{\"a\":0,\"k\":" + color + "}}},\"layers\":[{\"ty\":4,\"ip\":0,\"op\":20,\"ks\":{},\"shapes\":["
        + "{\"ty\":\"rc\",\"p\":{\"a\":1,\"k\":[{\"t\":0,\"s\":[25,50],\"h\":1},{\"t\":10,\"s\":[75,50]}]},\"s\":{\"a\":0,\"k\":[50,100]}},"
        + "{\"ty\":\"fl\",\"c\":{\"a\":0,\"k\":" + color + ",\"sid\":\"main\"},\"o\":{\"a\":0,\"k\":100}}]}]}";

    private static void Expect(int code, ToolRun run) => Assert.True(run.Code == code, $"exit {run.Code}: {run.Error}");

    private Rgba8 Pixel(string file, int x = 25)
    {
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(_tool.PathOf(file));
        return raster.GetPixel(x, 50);
    }

    [Theory]
    [InlineData("red.json", 255, 0, 0)]
    [InlineData("red.tgs", 255, 0, 0)]
    [InlineData("two.lottie", 255, 0, 0)]
    public void ConvertReadsEveryKindOfFile(string input, int r, int g, int b)
    {
        Expect(0, _tool.Run("convert", input, "-o", "out.gif"));

        using Raster gif = Raster.Load(_tool.PathOf("out.gif"));
        Assert.Equal((100, 2), (gif.Width, gif.FrameCount));
        Assert.Equal(new Rgba8((byte)r, (byte)g, (byte)b, 255), Pixel("out.gif"));
    }

    [Theory]
    [InlineData(0, 0, 255, "convert", "two.lottie", "--animation", "blue", "-o", "out.png")]
    [InlineData(0, 0, 0, "convert", "two.lottie", "--theme", "night", "-o", "out.png")]
    [InlineData(0, 255, 0, "convert", "two.lottie", "--theme", "night", "--slot", "main=#00ff00", "-o", "out.png")]
    [InlineData(0, 255, 0, "convert", "red.json", "--slot", "main=#0f0", "-o", "out.png")]
    [InlineData(0, 0, 255, "run", "two.lottie", "--animation", "blue", "save", "out.png")]
    [InlineData(0, 255, 0, "run", "red.tgs", "--slot", "main=#00ff00", "--slot", "other=1", "save", "out.png")]
    public void TheOptionsChooseWhatIsDrawn(int r, int g, int b, params string[] args)
    {
        Expect(0, _tool.Run([.. args, "--at", "0"]));

        Assert.Equal(new Rgba8((byte)r, (byte)g, (byte)b, 255), Pixel("out.png"));
    }

    [Fact]
    public void AtDrawsOneMomentAndAnimateSetsTheRate()
    {
        Expect(0, _tool.Run("convert", "red.json", "--at", "1.5s", "-o", "late.gif"));
        Expect(0, _tool.Run("convert", "red.json", "--animate", "0.5", "-o", "slow.gif"));

        using Raster late = Raster.Load(_tool.PathOf("late.gif"));
        using Raster slow = Raster.Load(_tool.PathOf("slow.gif"));
        Assert.Equal(1, late.FrameCount);
        Assert.Equal(1, slow.FrameCount);
        Assert.Equal(255, Pixel("late.gif", 75).A);
        Assert.Equal(0, Pixel("late.gif", 25).A);
    }

    [Theory]
    [InlineData("red.tgs", "--at", "1.5")]
    [InlineData("two.lottie", "--theme", "night")]
    public void StandardInputTakesTheOptionsToo(string input, string option, string value)
    {
        ToolRun run = _tool.Run(["convert", "-", option, value, "-f", "png", "-o", "out.png"], File.ReadAllBytes(_tool.PathOf(input)));

        Expect(0, run);
        Assert.Equal(input == "red.tgs" ? default : new Rgba8(0, 0, 0, 255), Pixel("out.png"));
    }

    [Fact]
    public void AFolderTakesOnlyTheJsonThatIsLottie()
    {
        Directory.CreateDirectory(_tool.PathOf("in"));
        File.Copy(_tool.PathOf("red.json"), _tool.PathOf("in/red.json"));
        File.WriteAllText(_tool.PathOf("in/settings.json"), "{\"name\":\"not an animation\"}");

        ToolRun run = _tool.Run("convert", "in", "--recursive", "--at", "0", "-o", "out/{name}.png");

        Expect(0, run);
        Assert.Equal(["red.png"], Directory.GetFiles(_tool.PathOf("out")).Select(Path.GetFileName));
    }

    [Fact]
    public void InfoSaysWhatAPackageHolds()
    {
        ToolRun run = _tool.Run("info", "two.lottie", "--theme", "night");

        Expect(0, run);
        Assert.Contains("two.lottie: Lottie 100x100, 20 frames", run.Text);
        Assert.Contains("lottie         10 fps, 2 s", run.Text);
        Assert.Contains("animations     red, blue (loaded: red)", run.Text);
        Assert.Contains("themes         night (applied: night)", run.Text);
        Assert.Contains("slots          main", run.Text);
        Assert.Contains("marker         second at 1 s for 1 s", run.Text);
    }

    [Fact]
    public void InfoWritesLottieAsJson()
    {
        ToolRun run = _tool.Run("info", "red.json", "--json", "--slot", "nothing=1");

        Expect(0, run);
        using JsonDocument json = JsonDocument.Parse(run.Text);
        JsonElement lottie = json.RootElement.GetProperty("files")[0].GetProperty("lottie");
        Assert.Equal(10, lottie.GetProperty("frameRate").GetDouble());
        Assert.Equal(2, lottie.GetProperty("seconds").GetDouble());
        Assert.Equal(JsonValueKind.Null, lottie.GetProperty("animation").ValueKind);
        Assert.Equal("main", lottie.GetProperty("slots")[0].GetString());
        Assert.StartsWith("Lottie.Slot: ", lottie.GetProperty("warnings")[0].GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--slot", "main")]
    [InlineData("--slot", "=1")]
    [InlineData("--slot", "main=#zzz")]
    public void ASlotThatIsNotNameAndValueIsAUsageError(string option, string value)
    {
        Expect(2, _tool.Run("convert", "red.json", option, value, "-o", "out.png"));
    }

    [Fact]
    public void AnAnimationThePackageLacksFails()
    {
        ToolRun run = _tool.Run("convert", "two.lottie", "--animation", "green", "-o", "out.png");

        Expect(1, run);
        Assert.Contains("red, blue", run.Error);
    }
}
