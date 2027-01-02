using System.Text.Json;

using Egami.Analysis;
using Egami.Cli.Host;
using Egami.Colors;
using Egami.Fonts;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>How commands read their words, files and settings.</summary>
public sealed class CommandBehaviorTests : IDisposable
{
    private const string Png = "pngsuite/basn2c08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void EveryWriterSettingHasHelp()
    {
        List<string> silent = [];
        ToolRun all = _tool.Run("formats", "--json");
        foreach (JsonElement format in JsonDocument.Parse(all.Text).RootElement.GetProperty("formats").EnumerateArray())
        {
            string name = format.GetProperty("name").GetString()!;
            ToolRun one = _tool.Run("formats", format.GetProperty("extensions")[0].GetString()!.TrimStart('.'), "--json");
            Assert.True(one.Code == 0, one.Error);
            foreach (JsonElement setting in JsonDocument.Parse(one.Text).RootElement.GetProperty("settings").EnumerateArray())
            {
                if (setting.GetProperty("help").GetString()!.Length == 0)
                {
                    silent.Add($"{name}: {setting.GetProperty("key").GetString()}");
                }
            }
        }

        Assert.Empty(silent);
    }

    [Fact]
    public void OneFormatSaysWhatTheListSays()
    {
        ToolRun run = _tool.Run("formats", "heic", "--json");
        JsonElement heic = JsonDocument.Parse(run.Text).RootElement;
        Assert.False(heic.GetProperty("read").GetBoolean());
        Assert.Equal("egami-heic", heic.GetProperty("needs").GetString());
    }

    [Fact]
    public void ACursorTakesItsHotspot()
    {
        Assert.Contains("cur.hotspot", _tool.Run("formats", "cur").Text, StringComparison.Ordinal);
        string name = _tool.Copy(Png);
        ToolRun run = _tool.Run("convert", name, "-o", "a.cur", "--set", "cur.sizes=16", "--set", "hotspot=3,4");
        Assert.True(run.Code == 0, run.Error);
        byte[] cursor = File.ReadAllBytes(_tool.PathOf("a.cur"));
        // The hotspot is given in the source's pixels: half of 3,4 at half the size.
        Assert.Equal((16, 1, 2), (cursor[6], cursor[10], cursor[12]));
    }

    [Theory]
    [InlineData("memory=0.5GB")]
    [InlineData("pixels=0.5M")]
    public void ALimitBelowOneUnitCounts(string limit)
    {
        string name = _tool.Copy(Png);
        ToolRun run = _tool.Run("info", name, "--limit", limit);
        Assert.True(run.Code == 0, run.Error);
    }

    [Theory]
    [InlineData("memory=nan")]
    [InlineData("pixels=nan")]
    [InlineData("pixels=4000000000x4000000000")]
    public void ALimitThatIsNoNumberIsAUsageError(string limit)
    {
        string name = _tool.Copy(Png);
        Assert.Equal(ExitCodes.Usage, _tool.Run("info", name, "--limit", limit).Code);
    }

    [Fact]
    public void AUsageHintNamesTheWholeCommand()
    {
        ToolRun run = _tool.Run("metadata", "show", "a.jpg", "--jobs", "many", "--jobs");
        Assert.Contains("Run 'egami metadata show --help'", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void HelpMayComeBeforeRun(string option)
    {
        ToolRun run = _tool.Run(option, "run");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("--workflow", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionMayComeBeforeRun()
    {
        ToolRun run = _tool.Run("--version", "run");
        Assert.DoesNotContain("Unknown option", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--limit", "pixels=100M", "run", "--list")]
    [InlineData("run", "--limit", "pixels=100M", "--list")]
    public void TheStepsListComesAfterAnOptionWithAValue(params string[] args)
    {
        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("resize", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void APatternEndingInTwoStarsTakesEveryFileBelow()
    {
        _tool.Copy(Png, "photos/a.png");
        _tool.Copy(Png, "photos/deeper/b.png");
        ToolRun run = _tool.Run("info", "photos/**");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("a.png", run.Text, StringComparison.Ordinal);
        Assert.Contains("b.png", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AFolderBelowThatMayNotBeReadIsLeftOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _tool.Copy(Png, "photos/a.png");
        string closed = _tool.PathOf("photos/closed");
        Directory.CreateDirectory(closed);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            ToolRun run = _tool.Run("info", "photos", "--recursive");
            Assert.True(run.Code == 0, run.Error);
            Assert.Contains("a.png", run.Text, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void ProgressOnlyGoesUp()
    {
        List<int> seen = [];
        using ManualResetEventSlim second = new();
        CliSession session = new(new CliConsole(() => Stream.Null, () => Stream.Null, TextWriter.Null, TextWriter.Null), _tool.Folder, _ => null)
        {
            Progress = (done, total) =>
            {
                // The first report is slow, which lets the second overtake it where nothing holds it back.
                if (done == 1)
                {
                    second.Wait(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
                }

                lock (seen)
                {
                    seen.Add(done);
                }

                if (done == 2)
                {
                    second.Set();
                }
            },
        };
        List<InputFile> inputs = [new(null, "a", string.Empty, 0), new(null, "b", string.Empty, 1)];
        using Barrier both = new(2);
        Batch.Run(session, inputs, new BatchOptions(2, false, false), _ =>
        {
            both.SignalAndWait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            return [];
        });
        Assert.Equal([1, 2], seen);
    }

    [Fact]
    public void TheHashesAreOfTheMeasuredFrame()
    {
        using (Raster<Rgba8> animation = Raster.Create<Rgba8>(32, 32, new Rgba8(0, 0, 0, 255)))
        {
            using Raster<Rgba8> other = Raster.Create<Rgba8>(32, 32, new Rgba8(255, 255, 255, 255));
            other.Frames[0].Row(3)[3] = new Rgba8(0, 0, 0, 255);
            other.Frames[0].Row(7)[20] = new Rgba8(0, 0, 0, 255);
            animation.Frames.Add(other.Frames[0]);
            animation.Save(_tool.PathOf("a.png"));
            other.Save(_tool.PathOf("second.png"));
        }

        static string Hash(ToolRun run) => JsonDocument.Parse(run.Text).RootElement.GetProperty("files")[0].GetProperty("phash").GetString()!;
        ToolRun frame = _tool.Run("stats", "a.png", "--frame", "1", "--all", "--json");
        Assert.True(frame.Code == 0, frame.Error);
        Assert.Equal(Hash(_tool.Run("stats", "second.png", "--all", "--json")), Hash(frame));
    }

    [Fact]
    public void AnEotFontListsItsTables()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Tool.Images, "..", "fonts", "NotoSans-Regular.ttf"));
        File.WriteAllBytes(_tool.PathOf("font.eot"), WebFontWriter.Write(font, new WebFontOptions { Format = WebFontFormat.Eot }));
        ToolRun run = _tool.Run("font", "info", "font.eot");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains(": EOT,", run.Text, StringComparison.Ordinal);
        Assert.Contains("glyf", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SplittingAnEightBitAnimationWritesEightBitFrames()
    {
        using (Raster<Rgb8> animation = Raster.Create<Rgb8>(4, 4, new Rgb8(9, 9, 9)))
        {
            using Raster<Rgb8> other = Raster.Create<Rgb8>(4, 4, new Rgb8(200, 1, 1));
            animation.Frames.Add(other.Frames[0]);
            animation.Save(_tool.PathOf("a.png"));
        }

        ToolRun run = _tool.Run("frames", "split", "a.png", "-o", "f{frame}.png");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(8, Raster.Probe(_tool.PathOf("f1.png")).Layout.BitsPerChannel);
    }

    [Fact]
    public void FramesOfTenBitPicturesKeepThem()
    {
        using (Raster<Rgb10A2> picture = Raster.Create<Rgb10A2>(8, 8))
        {
            using FileStream file = File.Create(_tool.PathOf("a.dds"));
            picture.Save(file, Egami.Formats.Extended.Dds.DdsFormat.Info);
        }

        File.Copy(_tool.PathOf("a.dds"), _tool.PathOf("b.dds"));

        ToolRun split = _tool.Run("frames", "split", "a.dds", "-o", "f{frame}.png");
        Assert.True(split.Code == 0, split.Error);
        Assert.Equal(16, Raster.Probe(_tool.PathOf("f0.png")).Layout.BitsPerChannel);

        ToolRun join = _tool.Run("frames", "join", "a.dds", "b.dds", "-o", "joined.png");
        Assert.True(join.Code == 0, join.Error);
        Assert.Equal(16, Raster.Probe(_tool.PathOf("joined.png")).Layout.BitsPerChannel);
    }

    [Fact]
    public void JoinReadsItsFirstFrameFromStandardInput()
    {
        string name = _tool.Copy(Png);
        ToolRun run = _tool.Run(["frames", "join", "-", name, "-o", "out.gif"], File.ReadAllBytes(_tool.PathOf(name)));
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(2, Raster.Probe(_tool.PathOf("out.gif")).FrameCount);
    }

    [Theory]
    [InlineData("700000")]
    [InlineData("33.3333")]
    public void DelaysComeBackAsTheyWereWritten(string delay)
    {
        string name = _tool.Copy(Png);
        File.Copy(_tool.PathOf(name), _tool.PathOf("second.png"));
        File.WriteAllLines(_tool.PathOf("delays.txt"), [delay, delay]);
        ToolRun join = _tool.Run("frames", "join", name, "second.png", "-o", "a.png", "--delays", "delays.txt");
        Assert.True(join.Code == 0, join.Error);
        ToolRun split = _tool.Run("frames", "split", "a.png", "-o", "f{frame}.png", "--delays", "back.txt");
        Assert.True(split.Code == 0, split.Error);
        Assert.Equal([delay, delay], File.ReadAllLines(_tool.PathOf("back.txt")));
    }

    [Fact]
    public void ADelayTheOutputCannotHoldIsRefused()
    {
        string name = _tool.Copy(Png);
        File.Copy(_tool.PathOf(name), _tool.PathOf("second.png"));
        ToolRun run = _tool.Run("frames", "join", name, "second.png", "-o", "a.gif", "--delay", "700000");
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.False(File.Exists(_tool.PathOf("a.gif")));
    }

    [Theory]
    [InlineData("hocr")]
    [InlineData("alto")]
    public void SeveralPicturesReadToStandardOutputMakeOneDocument(string kind)
    {
        string name = _tool.Copy(Png);
        File.Copy(_tool.PathOf(name), _tool.PathOf("second.png"));
        File.WriteAllText(_tool.PathOf("fixed.hocr"), """<html><body><div class="ocr_page" title="bbox 0 0 32 32"><span class="ocr_line" title="bbox 1 1 20 9"><span class="ocrx_word" title="bbox 1 1 20 9">Hi</span></span></div></body></html>""");
        string hocr = _tool.PathOf("fixed.hocr");
        string engine = OperatingSystem.IsWindows() ? $"cmd /c copy /y \"{hocr}\" {{output}}.hocr" : $"cp \"{hocr}\" {{output}}.hocr";

        ToolRun run = _tool.Run("ocr", name, "second.png", "--engine-command", engine, "--as", kind);
        Assert.True(run.Code == 0, run.Error);
        using MemoryStream written = new(System.Text.Encoding.UTF8.GetBytes(run.Text));
        Assert.Equal(2, (kind == "hocr" ? Ocr.Hocr.Read(written) : Ocr.Alto.Read(written)).Count);
    }

    [Fact]
    public void AWorkflowWithAByteOrderMarkLoads()
    {
        string name = _tool.Copy(Png);
        File.WriteAllText(_tool.PathOf("w.json"), """{ "egami": 1, "steps": [ { "op": "flip", "direction": "horizontal" } ] }""", new System.Text.UTF8Encoding(true));
        ToolRun run = _tool.Run("run", name, "--workflow", "w.json", "-o", "out.png");
        Assert.True(run.Code == 0, run.Error);
    }

    [Fact]
    public void ALargeSeedIsSavedDigitForDigit()
    {
        string name = _tool.Copy(Png);
        ToolRun save = _tool.Run("run", name, "add-noise", "gaussian", "--seed", "12345678901234567", "--save-workflow", "w.json", "+", "save", "one.png");
        Assert.True(save.Code == 0, save.Error);
        Assert.Contains("12345678901234567", File.ReadAllText(_tool.PathOf("w.json")), StringComparison.Ordinal);
        ToolRun load = _tool.Run("run", name, "--workflow", "w.json", "-o", "two.png");
        Assert.True(load.Code == 0, load.Error);
    }

    [Theory]
    [InlineData(1000, 100, 256, 100)]
    [InlineData(100, 1001, 100, 256)]
    [InlineData(1000, 500, 256, 256)]
    [InlineData(100, 50, 100, 50)]
    public void AThumbnailThatCoversNeverEnlarges(int width, int height, int expectedWidth, int expectedHeight)
    {
        using (Raster<Rgb8> picture = Raster.Create<Rgb8>(width, height, new Rgb8(10, 20, 30)))
        {
            picture.Save(_tool.PathOf("in.png"));
        }

        ToolRun run = _tool.Run("thumbnail", "in.png", "--size", "256x256", "--fit", "cover", "-o", "out.png");
        Assert.True(run.Code == 0, run.Error);
        RasterInfo info = Raster.Probe(_tool.PathOf("out.png"));
        Assert.Equal((expectedWidth, expectedHeight), (info.Width, info.Height));
    }

    [Fact]
    public void ACropThatOnlyShrinksCopiesThePixels()
    {
        using (Raster<Rgb8> picture = Raster.Create<Rgb8>(301, 20, new Rgb8(0, 0, 0)))
        {
            for (int x = 0; x < 301; x += 2)
            {
                picture.Row(5)[x] = new Rgb8(255, 255, 255);
            }

            picture.Save(_tool.PathOf("in.png"));
        }

        ToolRun run = _tool.Run("resize", "in.png", "--size", "100x100>", "--fit", "cover", "-o", "out.png");
        Assert.True(run.Code == 0, run.Error);
        using Raster<Rgb8> result = Raster.Load<Rgb8>(_tool.PathOf("out.png"));
        Assert.Equal((100, 20), (result.Width, result.Height));
        for (int x = 0; x < 100; x++)
        {
            Assert.True(result.Row(5)[x].R is 0 or 255, $"{x}: {result.Row(5)[x].R}");
        }
    }
}
