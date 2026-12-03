using Egami.Cli.Commands;
using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Formats.Webp;
using Egami.Operations;

namespace Egami.Cli.Tests;

/// <summary>Stage B: run, workflow files, batches and external commands.</summary>
public sealed class PipelineTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void RunIsTheSameChainAsInCSharp()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("run", png, "resize", "24x", "+", "sharpen", "1.5", "--sigma", "0.8", "+", "sepia", "+", "save", "out.png");
        Assert.Equal(0, run.Code);
        Assert.Equal(Chain(png, ops => ops.Resize(24, 0).Sharpen(1.5f, 0.8f).Sepia()), File.ReadAllBytes(_tool.PathOf("out.png")));
    }

    [Fact]
    public void RunEqualsTheSingleCommand()
    {
        string png = _tool.Copy(Png);
        Assert.Equal(0, _tool.Run("resize", png, "--size", "20x20", "--fit", "cover", "-o", "single.png").Code);
        Assert.Equal(0, _tool.Run("run", png, "resize", "20x20", "--fit", "cover", "-o", "run.png").Code);
        Assert.Equal(File.ReadAllBytes(_tool.PathOf("single.png")), File.ReadAllBytes(_tool.PathOf("run.png")));
    }

    [Fact]
    public void InpaintTakesItsMaskAsAnImageFile()
    {
        string png = _tool.Copy(Png);
        using (Raster<Egami.Pixels.Gray8> mask = Raster.Create<Egami.Pixels.Gray8>(32, 32))
        {
            for (int y = 10; y < 13; y++)
            {
                mask.Row(y)[4..28].Fill(new Egami.Pixels.Gray8(255));
            }

            mask.Save(_tool.PathOf("mask.png"));
        }

        ToolRun run = _tool.Run("run", png, "inpaint", "mask.png", "--radius", "3", "--grow", "1", "+", "save", "out.png");
        Assert.Equal(0, run.Code);
        using Raster<Egami.Pixels.Gray8> expectedMask = Raster.Load<Egami.Pixels.Gray8>(_tool.PathOf("mask.png"));
        Assert.Equal(Chain(png, ops => ops.Inpaint(new Mask(expectedMask), new InpaintOptions { Radius = 3, Grow = 1 })), File.ReadAllBytes(_tool.PathOf("out.png")));
        Assert.NotEqual(File.ReadAllBytes(_tool.PathOf(png)), File.ReadAllBytes(_tool.PathOf("out.png")));

        Assert.Equal(ExitCodes.Usage, _tool.Run("run", png, "inpaint", "-o", "x.png").Code);

        run = _tool.Run("run", png, "inpaint", "mask.png", "--method", "patch", "--patch-size", "7", "--search-radius", "40", "+", "save", "patch.png");
        Assert.Equal(0, run.Code);
        Assert.Equal(Chain(png, ops => ops.Inpaint(new Mask(expectedMask), new InpaintOptions { Method = InpaintMethod.Patch, PatchSize = 7, SearchRadius = 40 })), File.ReadAllBytes(_tool.PathOf("patch.png")));
    }

    [Fact]
    public void DeblurBuildsItsPointSpreadFromOptions()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("run", png, "deblur", "--motion", "9,30", "--noise", "2", "+", "save", "motion.png");
        Assert.Equal(0, run.Code);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.Motion(9, 30), new DeblurOptions { Noise = 2f / 255 })), File.ReadAllBytes(_tool.PathOf("motion.png")));

        Assert.Equal(0, _tool.Run("run", png, "deblur", "--gaussian", "1.5", "--color-space", "encoded", "+", "save", "gaussian.png").Code);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.Gaussian(1.5f), new DeblurOptions { ColorSpace = ColorSpace.Encoded })), File.ReadAllBytes(_tool.PathOf("gaussian.png")));

        Assert.Equal(0, _tool.Run("run", png, "deblur", "--disc", "3", "--method", "wiener", "+", "save", "disc.png").Code);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.Disc(3))), File.ReadAllBytes(_tool.PathOf("disc.png")));

        Assert.Equal(0, _tool.Run("run", png, "deblur", "--gaussian", "1.5", "--method", "richardson-lucy", "--iterations", "12", "+", "save", "lucy.png").Code);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.Gaussian(1.5f), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Iterations = 12 })), File.ReadAllBytes(_tool.PathOf("lucy.png")));

        // A text file is a kernel as Convolve lays it out; a picture is the spread itself, so the same weights turned half around.
        File.WriteAllText(_tool.PathOf("kernel.txt"), "# a kernel\n0 0 0\n0 2 1\n0 0 1\n");
        ConvolutionKernel kernel = new(3, 3, [0, 0, 0, 0, 2, 1, 0, 0, 1]);
        Assert.Equal(0, _tool.Run("run", png, "deblur", "--kernel", "kernel.txt", "+", "save", "kernel.png").Code);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.FromKernel(kernel))), File.ReadAllBytes(_tool.PathOf("kernel.png")));
        using (Raster<Egami.Pixels.Gray8> picture = Raster.Create<Egami.Pixels.Gray8>(3, 3))
        {
            picture.Row(0)[0] = new Egami.Pixels.Gray8(255);
            picture.Row(0)[1] = new Egami.Pixels.Gray8(255);
            picture.Row(1)[1] = new Egami.Pixels.Gray8(255);
            picture.Save(_tool.PathOf("spread.png"));
        }

        Assert.Equal(0, _tool.Run("run", png, "deblur", "--kernel", "spread.png", "+", "save", "picture.png").Code);
        ConvolutionKernel turned = new(3, 3, [0, 0, 0, 0, 1, 0, 0, 1, 1]);
        Assert.Equal(Chain(png, ops => ops.Deblur(PointSpread.FromKernel(turned))), File.ReadAllBytes(_tool.PathOf("picture.png")));

        Assert.Equal(ExitCodes.Usage, _tool.Run("run", png, "deblur", "-o", "x.png").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("run", png, "deblur", "--motion", "9", "-o", "x.png").Code);
        File.WriteAllText(_tool.PathOf("even.txt"), "1 1\n1 1\n");
        Assert.Equal(ExitCodes.Usage, _tool.Run("run", png, "deblur", "--kernel", "even.txt", "-o", "x.png").Code);
    }

    [Fact]
    public void SaveCanComeMoreThanOnce()
    {
        string png = _tool.Copy(Png);
        ToolRun run = _tool.Run("run", png, "save", "big.png", "+", "resize", "8x8!", "+", "save", "small.webp", "--lossless");
        Assert.Equal(0, run.Code);
        Assert.Equal(32, Raster.Probe(_tool.PathOf("big.png")).Width);
        RasterInfo small = Raster.Probe(_tool.PathOf("small.webp"));
        Assert.Equal((8, 8), (small.Width, small.Height));
        Assert.Equal(WebpFormat.Info, small.Format);
    }

    [Fact]
    public void WriterOptionsOutsideSaveApplyToTheSaves()
    {
        string png = _tool.Copy(Png);
        Assert.Equal(0, _tool.Run("run", png, "invert", "-o", "a.png", "--set", "png.compression-level=0").Code);
        Assert.Equal(Chain(png, ops => ops.Invert(), new PngWriterOptions { CompressionLevel = 0 }), File.ReadAllBytes(_tool.PathOf("a.png")));
    }

    [Fact]
    public void WorkflowsRoundTrip()
    {
        string png = _tool.Copy(Png);
        ToolRun saved = _tool.Run("run", png, "blur", "1.2", "--color-space", "linear", "+", "flip", "vertical", "+", "save", "--format", "png", "--set", "png.filter=paeth", "--save-workflow", "w.json", "-o", "direct.png");
        Assert.Equal(0, saved.Code);
        string json = File.ReadAllText(_tool.PathOf("w.json"));
        Assert.Contains("\"op\": \"blur\"", json, StringComparison.Ordinal);
        Assert.Contains("\"sigma\": 1.2", json, StringComparison.Ordinal);
        Assert.Contains("\"png.filter\": \"paeth\"", json, StringComparison.Ordinal);

        Assert.Equal(0, _tool.Run("run", png, "--workflow", "w.json", "-o", "again.png").Code);
        Assert.Equal(File.ReadAllBytes(_tool.PathOf("direct.png")), File.ReadAllBytes(_tool.PathOf("again.png")));
    }

    [Fact]
    public void WorkflowFilesFromTheDesignLoad()
    {
        List<PipelineItem> items = Workflow.Parse(
            """
            {
              "egami": 1,
              "steps": [
                { "op": "autoorient" },
                { "op": "resize", "size": "1200x", "filter": "lanczos3" },
                { "op": "sharpen", "sigma": 0.6 },
                { "op": "save", "format": "webp", "quality": 82 }
              ]
            }
            """u8.ToArray(),
            "web.json");
        Assert.Equal(4, items.Count);
        SaveItem save = Assert.IsType<SaveItem>(items[3]);
        Assert.Equal("webp", save.Save.Format);
        Assert.Equal("82", save.Save.Common["quality"]);
    }

    [Theory]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("{ \"egami\": 2, \"steps\": [] }", "version 2")]
    [InlineData("{ \"egami\": 1, \"steps\": [ { \"op\": \"melt\" } ] }", "step 1: 'melt' is not a step")]
    [InlineData("{ \"egami\": 1, \"steps\": [ { \"op\": \"blur\", \"radius\": 3 } ] }", "step 1: blur")]
    [InlineData("{ \"egami\": 1, \"steps\": [ { \"op\": \"blur\", \"sigma\": {} } ] }", "must be a string, number")]
    [InlineData("{ \"egami\": 1, \"stepz\": [] }", "unknown property \"stepz\"")]
    [InlineData("{ \"egami\": 1, \"steps\": [ ] }", "\"steps\" is empty")]
    [InlineData("{ nope", "not valid JSON")]
    public void BadWorkflowsSayWhatIsWrong(string json, string message)
    {
        UsageException error = Assert.Throws<UsageException>(() => Workflow.Parse(System.Text.Encoding.UTF8.GetBytes(json), "w.json"));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DryRunPrintsStepsAndOutputs()
    {
        _tool.Copy(Png, "a/one.png");
        _tool.Copy(Png, "b/c/two.png");
        ToolRun run = _tool.Run("run", "**/*.png", "resize", "50%", "+", "grayscale", "-o", "out/{dir}/{name}.webp", "--dry-run");
        Assert.Equal(0, run.Code);
        Assert.Equal(
            "resize --size 50%\ngrayscale\nsave\na/one.png -> out/a/one.webp\nb/c/two.png -> out/b/c/two.webp\n",
            run.Text.Lines());
        Assert.False(Directory.Exists(_tool.PathOf("out")));
    }

    [Fact]
    public void BatchesGiveTheSameBytesAtAnyJobCount()
    {
        for (int i = 0; i < 6; i++)
        {
            _tool.Copy(Png, $"in/{i}.png");
        }

        Assert.Equal(0, _tool.Run("run", "in/*.png", "blur", "1", "+", "resize", "50%", "-o", "one/{name}.png", "--jobs", "1").Code);
        Assert.Equal(0, _tool.Run("run", "in/*.png", "blur", "1", "+", "resize", "50%", "-o", "four/", "--jobs", "4").Code);
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(File.ReadAllBytes(_tool.PathOf($"one/{i}.png")), File.ReadAllBytes(_tool.PathOf($"four/{i}.png")));
        }
    }

    [Fact]
    public void BatchesCarryOnAfterAFailureUnlessFailFast()
    {
        _tool.Copy(Png, "in/a.png");
        File.WriteAllText(_tool.PathOf("in/b.png"), "broken");
        _tool.Copy(Png, "in/c.png");
        ToolRun run = _tool.Run("convert", "in/*.png", "-o", "out/{name}.qoi", "--jobs", "1");
        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.True(File.Exists(_tool.PathOf("out/c.qoi")));
        Assert.Contains("in/b.png", run.Error, StringComparison.Ordinal);
        Assert.Contains("3 files: 2 done, 1 failed", run.Error, StringComparison.Ordinal);

        ToolRun fast = _tool.Run("convert", "in/*.png", "-o", "fast/{name}.qoi", "--jobs", "1", "--fail-fast");
        Assert.Equal(ExitCodes.Failed, fast.Code);
        Assert.False(File.Exists(_tool.PathOf("fast/c.qoi")));
    }

    [Fact]
    public void ManyInputsNeedAPerInputOutput()
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Png, "b.png");
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "*.png", "-o", "one.qoi").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "a.png", "b.png", "-o", "-").Code);
        Assert.Equal(0, _tool.Run("convert", "*.png", "-o", "{name}-{index:00}.qoi").Code);
        Assert.True(File.Exists(_tool.PathOf("a-00.qoi")));
        Assert.True(File.Exists(_tool.PathOf("b-01.qoi")));
    }

    [Fact]
    public void FoldersNeedRecursive()
    {
        _tool.Copy(Png, "pics/x/a.png");
        File.WriteAllText(_tool.PathOf("pics/notes.txt"), "not an image");
        Assert.Equal(ExitCodes.Usage, _tool.Run("info", "pics").Code);
        ToolRun run = _tool.Run("info", "pics", "--recursive");
        Assert.Equal(0, run.Code);
        Assert.Contains("pics/x/a.png", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("notes", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownCommandsRunEgamiPrograms()
    {
        string bin = _tool.PathOf("bin");
        Directory.CreateDirectory(bin);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(bin, "egami-test.cmd"), "@echo external %1 %2\r\n@exit /b 7\r\n");
        }
        else
        {
            string script = Path.Combine(bin, "egami-test");
            File.WriteAllText(script, "#!/bin/sh\necho external \"$1\" \"$2\"\nexit 7\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _tool.Environment["PATH"] = bin;
        ToolRun run = _tool.Run("test", "one", "two");
        Assert.Equal(7, run.Code);
        Assert.Contains("external one two", run.Text, StringComparison.Ordinal);

        ToolRun missing = _tool.Run("nothing", "here");
        Assert.Equal(ExitCodes.Usage, missing.Code);
        Assert.Contains("no egami-nothing program", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void RunArgumentMistakesAreUsageErrors()
    {
        string png = _tool.Copy(Png);
        Assert.Contains("is not a step", _tool.Run("run", png, "blur", "1", "+", "melt", "-o", "x.png").Error, StringComparison.Ordinal);
        Assert.Contains("A + must come between", _tool.Run("run", png, "+").Error, StringComparison.Ordinal);
        Assert.Contains("end with a +", _tool.Run("run", png, "blur", "1", "+").Error, StringComparison.Ordinal);
        Assert.Contains("blur has no option --radius", _tool.Run("run", png, "blur", "1", "--radius", "2").Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Usage, _tool.Run("run", png).Code);
    }

    private byte[] Chain(string input, Action<RasterOps> ops, WriterOptions? options = null)
    {
        using Raster image = Raster.Load(_tool.PathOf(input));
        image.Apply(ops);
        using MemoryStream output = new();
        image.Save(output, PngFormat.Info, options);
        return output.ToArray();
    }
}
