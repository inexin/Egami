namespace Egami.Video.Cli.Tests;

/// <summary>Classic QuickTime in egami-video: the codec names info prints, and the two lossless encoders.</summary>
public sealed class QuickTimeTests
{
    [Theory]
    [InlineData("rle-24", "QuickTime Animation", "qtrle")]
    [InlineData("rpza", "Apple Video", "rpza")]
    [InlineData("smc", "QuickTime Graphics", "smc")]
    [InlineData("cvid", "Cinepak", "cinepak")]
    [InlineData("png-24", "QuickTime PNG", "png")]
    [InlineData("yuv2", "Component Video", "rawvideo")]
    [InlineData("ima4-mono", "IMA 4:1", "adpcm_ima_qt")]
    [InlineData("mace3-mono-v0", "MACE 3:1", "mace3")]
    [InlineData("mace6-mono-v0", "MACE 6:1", "mace6")]
    public void InfoNamesTheCodec(string clip, string name, string ffprobe)
    {
        using Tool tool = new();
        string file = tool.Copy(Path.Combine("quicktime", clip + ".mov"));
        ToolRun run = tool.Run("info", file);
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains(name + " ", run.Text, StringComparison.Ordinal);
        Assert.Contains($"\"codec_name\": \"{ffprobe}\"", tool.Run("info", file, "--format", "ffprobe").Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("qtrle", "QuickTime Animation")]
    [InlineData("animation", "QuickTime Animation")]
    [InlineData("png", "QuickTime PNG")]
    public void EncodeWritesTheLosslessCodecs(string codec, string name)
    {
        using Tool tool = new();
        EncodeTests.MakeImages(tool, "in", 3, 64, 48);
        ToolRun run = tool.Run("encode", "in/*.png", "--codec", codec, "-o", "clip.mov");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains(name + " 64x48", tool.Run("info", "clip.mov").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RunAndFfmpegModeTakeThem()
    {
        using Tool tool = new();
        string file = tool.Copy(Path.Combine("quicktime", "cvid.mov"));
        ToolRun run = tool.Run("run", file, "flip", "vertical", "+", "save", "flipped.mov", "--codec", "qtrle");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("QuickTime Animation 64x48", tool.Run("info", "flipped.mov").Text, StringComparison.Ordinal);

        ToolRun ffmpeg = tool.Run("ffmpeg", "-i", file, "-vf", "scale=32:24", "-c:v", "png", "small.mov");
        Assert.True(ffmpeg.Code == 0, ffmpeg.Error);
        Assert.Contains("QuickTime PNG 32x24", tool.Run("info", "small.mov").Text, StringComparison.Ordinal);
    }
}
