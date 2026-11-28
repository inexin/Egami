using System.Text;

namespace Egami.Video.Cli.Tests;

/// <summary>QuickTime output (V4.4): .mov and <c>--format mov</c> write a QuickTime movie, and <c>--timecode</c> a timecode track.</summary>
public sealed class MovTests
{
    private static string Brand(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path), 4, 8);

    [Fact]
    public void MovOutputIsQuickTime()
    {
        using Tool tool = new();
        string clip = Path.Combine(Tool.Corpus, "mp4", "mp4-h264-aac.mp4");
        Assert.Equal(0, tool.Run("remux", clip, "-o", "out.mov").Code);
        Assert.Equal("ftypqt  ", Brand(tool.PathOf("out.mov")));
        Assert.Equal("QuickTime", MediaFile.Probe(tool.PathOf("out.mov")).FormatName);

        // --format mov names it too, and --format mp4 still writes ISO MP4 whatever the extension.
        Assert.Equal(0, tool.Run("remux", clip, "-o", "named.bin", "--format", "mov").Code);
        Assert.Equal("ftypqt  ", Brand(tool.PathOf("named.bin")));
        Assert.Equal(0, tool.Run("remux", clip, "-o", "mp4.mov", "--format", "mp4").Code);
        Assert.Equal("ftypisom", Brand(tool.PathOf("mp4.mov")));

        // Standard output too: the media waits in a temporary file, as moov goes first.
        ToolRun piped = tool.Run("remux", clip, "-o", "-", "--format", "mov");
        Assert.True(piped.Code == 0, piped.Error);
        Assert.Equal("ftypqt  ", Encoding.Latin1.GetString(piped.Bytes, 4, 8));

        // The ffmpeg line writes the same file.
        Assert.Equal(0, tool.Run("ffmpeg", "-i", clip, "-c", "copy", "-f", "mov", "ff.mov").Code);
        Assert.Equal(File.ReadAllBytes(tool.PathOf("out.mov")), File.ReadAllBytes(tool.PathOf("ff.mov")));
    }

    [Theory]
    [InlineData("remux")]
    [InlineData("metadata")]
    public void TimecodeWritesATimecodeTrack(string command)
    {
        using Tool tool = new();
        string clip = Path.Combine(Tool.Corpus, "mp4", "mp4-h264-aac.mp4");
        ToolRun run = tool.Run(command, clip, "-o", "tc.mov", "--timecode", "01:02:03:04");
        Assert.True(run.Code == 0, run.Error);
        MediaInfo info = MediaFile.Probe(tool.PathOf("tc.mov"));
        Assert.Equal("01:02:03:04", info.Timecode);
        Assert.Equal(MediaFile.Probe(clip).Tracks.Count + 1, info.Tracks.Count);

        // A .mov input's timecode is kept without --timecode, and replaced with it.
        string timed = Path.Combine(Tool.Corpus, "mp4", "mov-tmcd.mov");
        Assert.Equal(0, tool.Run(command == "remux" ? ["remux", timed, "-o", "kept.mov"] : ["metadata", timed, "-o", "kept.mov", "--set", "TITLE=x"]).Code);
        Assert.Equal("01:00:00:00", MediaFile.Probe(tool.PathOf("kept.mov")).Timecode);
        Assert.Equal(0, tool.Run(command, timed, "-o", "new.mov", "--timecode", "23:59:59:24").Code);
        Assert.Equal("23:59:59:24", MediaFile.Probe(tool.PathOf("new.mov")).Timecode);
        Assert.Equal(2, MediaFile.Probe(tool.PathOf("new.mov")).Tracks.Count);
    }

    [Fact]
    public void FfmpegTimecodeAndMetadata()
    {
        using Tool tool = new();
        string clip = Path.Combine(Tool.Corpus, "mp4", "mp4-h264-aac.mp4");
        ToolRun run = tool.Run("ffmpeg", "-i", clip, "-c", "copy", "-f", "mov", "-metadata", "title=Harbour", "-metadata", "com.apple.quicktime.make=Egami", "-timecode", "00:00:10:00", "out.mov");
        Assert.True(run.Code == 0, run.Error);
        MediaInfo info = MediaFile.Probe(tool.PathOf("out.mov"));
        Assert.Equal("00:00:10:00", info.Timecode);
        Assert.Equal("Harbour", info.Tags["TITLE"]);
        Assert.Equal("Egami", info.Tags["MAKE"]);
    }

    [Theory]
    [InlineData("out.mkv", "01:00:00:00", "Write .mov")]
    [InlineData("out.mp4", "01:00:00:00", "Write .mov")]
    [InlineData("out.mov", "1:00:00:00", "HH:MM:SS:FF")]
    [InlineData("out.mov", "01:00:00:99", "frames a second")]
    [InlineData("out.mov", "01:00:00;00", "drop-frame")]
    public void TimecodeIsRefusedWhereItCannotGo(string output, string timecode, string message)
    {
        using Tool tool = new();
        ToolRun run = tool.Run("remux", Path.Combine(Tool.Corpus, "mp4", "mp4-h264-aac.mp4"), "-o", output, "--timecode", timecode);
        Assert.NotEqual(0, run.Code);
        Assert.Contains(message, run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(tool.PathOf(output)));
    }

    [Fact]
    public void EncodeWritesATimecode()
    {
        using Tool tool = new();
        EncodeTests.MakeImages(tool, "in", 3, 32, 24);
        ToolRun run = tool.Run("encode", "in/*.png", "-o", "duck.mov", "--rate", "30000/1001", "--timecode", "01:00:00;00");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal("01:00:00;00", MediaFile.Probe(tool.PathOf("duck.mov")).Timecode);
    }
}
