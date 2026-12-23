using System.Text.Json;

using Egami.Pixels;
using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.Video.Cli.Tests;

/// <summary>
/// <c>egami-video subs</c> (V1.2 Build Plan task 13): convert, shift, sync, extract and embed, and subtitle files read as
/// inputs by <c>info</c> and <c>embed</c>.
/// </summary>
public sealed class SubsTests
{
    private const string Script = """
        1
        00:00:01,000 --> 00:00:02,000
        First

        2
        00:00:03,000 --> 00:00:04,500
        <i>Second</i>

        3
        00:01:00,000 --> 00:01:02,000
        Third

        """;

    [Theory]
    [InlineData("pgs-1080p.mkv")]
    [InlineData("dvd-pal.mkv")]
    [InlineData("dvb-sd.ts")]
    public void ExtractWritesPicturesAndTheirTimes(string file)
    {
        using Tool tool = new();
        tool.Copy($"subtitles/pictures/{file}");
        string name = Path.GetFileNameWithoutExtension(file);
        ToolRun run = tool.Run("subs", "extract", file, "--track", "s:0", "-o", "out/");
        Assert.True(run.Code == 0, run.Error);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf(file));
        TrackInfo track = demuxer.Tracks.First(t => t.Kind == TrackKind.Subtitle);
        AssertPictures(tool, $"out/{name}", PictureSubtitles.ReadTrack(demuxer, track));
    }

    [Theory]
    [InlineData("pgs-sd.sup")]
    [InlineData("dvd-pal.idx")]
    public void ExtractReadsAPictureSubtitleFile(string file)
    {
        using Tool tool = new();
        tool.Copy($"subtitles/pictures/{file}");
        if (file.EndsWith(".idx", StringComparison.Ordinal))
        {
            tool.Copy("subtitles/pictures/dvd-pal.sub");
        }

        ToolRun run = tool.Run("subs", "extract", file, "-o", "pictures.png");
        Assert.True(run.Code == 0, run.Error);
        AssertPictures(tool, file.EndsWith(".idx", StringComparison.Ordinal) ? "pictures-1" : "pictures", PictureSubtitles.Load(tool.PathOf(file)));
    }

    [Fact]
    public void ExtractWritesBluRaySubtitlesAsSup()
    {
        using Tool tool = new();
        tool.Copy("subtitles/pictures/pgs-1080p.mkv");
        ToolRun run = tool.Run("subs", "extract", "pgs-1080p.mkv", "-o", "copy.sup");
        Assert.True(run.Code == 0, run.Error);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("pgs-1080p.mkv"));
        PictureSubtitles original = PictureSubtitles.ReadTrack(demuxer, demuxer.Tracks.First(t => t.Kind == TrackKind.Subtitle));
        PictureSubtitles copy = PictureSubtitles.Load(tool.PathOf("copy.sup"));
        Assert.Equal(original.Canvas, copy.Canvas);
        Assert.Equal(original.Cues.Select(c => (c.Start.Seconds, c.Forced)), copy.Cues.Select(c => (c.Start.Seconds, c.Forced)));
    }

    [Theory]
    [InlineData("pgs-1080p.mkv", "out.srt", "cannot be written as text")]
    [InlineData("dvd-pal.mkv", "out.sup", "only Blu-ray")]
    [InlineData("pgs-1080p.mkv", "-", "give -o with a folder")]
    public void ExtractRefusesWhatPicturesCannotBe(string file, string output, string why)
    {
        using Tool tool = new();
        tool.Copy($"subtitles/pictures/{file}");
        ToolRun run = tool.Run("subs", "extract", file, "--track", "s:0", "-o", output);
        Assert.Equal(2, run.Code);
        Assert.Contains(why, run.Error, StringComparison.Ordinal);
    }

    private static void AssertPictures(Tool tool, string basePath, PictureSubtitles expected)
    {
        using JsonDocument list = JsonDocument.Parse(File.ReadAllBytes(tool.PathOf(basePath + ".json")));
        JsonElement root = list.RootElement;
        Assert.Equal(expected.Canvas.Width, root.GetProperty("width").GetInt32());
        JsonElement[] subtitles = [.. root.GetProperty("subtitles").EnumerateArray()];
        Assert.Equal(expected.Cues.Count, subtitles.Length);
        for (int i = 0; i < subtitles.Length; i++)
        {
            Assert.Equal(expected.Cues[i].Start.Seconds, subtitles[i].GetProperty("start").GetDouble(), 5);
            Assert.Equal(expected.Cues[i].End.Seconds, subtitles[i].GetProperty("end").GetDouble(), 5);
            Assert.Equal(expected.Cues[i].Forced, subtitles[i].GetProperty("forced").GetBoolean());
            IReadOnlyList<SubtitlePicture> pictures = expected.Decode(i);
            JsonElement[] listed = [.. subtitles[i].GetProperty("pictures").EnumerateArray()];
            Assert.Equal(pictures.Count, listed.Length);
            for (int p = 0; p < pictures.Count; p++)
            {
                using SubtitlePicture picture = pictures[p];
                Assert.Equal(picture.Position.X, listed[p].GetProperty("x").GetInt32());
                Assert.Equal(picture.Position.Y, listed[p].GetProperty("y").GetInt32());
                string folder = Path.GetDirectoryName(tool.PathOf(basePath + ".json"))!;
                using Raster<Rgba8> png = Raster.Load<Rgba8>(Path.Combine(folder, listed[p].GetProperty("file").GetString()!));
                Assert.Equal((picture.Pixels.Width, picture.Pixels.Height), (png.Width, png.Height));
                for (int y = 0; y < png.Height; y++)
                {
                    for (int x = 0; x < png.Width; x++)
                    {
                        Assert.Equal(picture.Pixels.GetPixel(x, y), png.GetPixel(x, y));
                    }
                }
            }
        }
    }

    [Fact]
    public void ConvertWritesTheFormatTheExtensionNames()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "convert", "movie.srt", "-o", "movie.vtt");
        Assert.True(run.Code == 0, run.Error);
        string vtt = File.ReadAllText(tool.PathOf("movie.vtt"));
        Assert.StartsWith("WEBVTT", vtt, StringComparison.Ordinal);
        Assert.Contains("00:00:03.000 --> 00:00:04.500", vtt, StringComparison.Ordinal);
        Assert.Contains("<i>Second</i>", vtt, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertUnchangedGivesBackTheSameBytes()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "convert", "movie.srt", "-o", "-");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(File.ReadAllBytes(tool.PathOf("movie.srt")), run.Bytes);
    }

    [Fact]
    public void ConvertToStandardOutputTakesFormat()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "convert", "movie.srt", "-o", "-", "--format", "ass");
        Assert.True(run.Code == 0, run.Error);
        string ass = System.Text.Encoding.UTF8.GetString(run.Bytes);
        Assert.Contains("[Events]", ass, StringComparison.Ordinal);
        Assert.Contains("Dialogue: 0,0:00:01.00,0:00:02.00", ass, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertCutsToARangeAndRebases()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "convert", "movie.srt", "--from", "1.5", "--to", "4", "--rebase", "-o", "cut.srt");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal([("First", 0, 0.5), ("Second", 1.5, 2.5)], Cues(tool.PathOf("cut.srt")));
    }

    [Fact]
    public void ShiftTakesANegativeOffset()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "shift", "movie.srt", "--by", "-0.5", "-o", "out.srt");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal([("First", 0.5, 1.5), ("Second", 2.5, 4), ("Third", 59.5, 61.5)], Cues(tool.PathOf("out.srt")));
    }

    [Fact]
    public void ShiftRetimesForAFrameRateChange()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "shift", "movie.srt", "--fps", "23.976:25", "-o", "out.srt");
        Assert.True(run.Code == 0, run.Error);

        // 60 s at 23.976 fps is 60 * 24000 / 1001 / 25 = 57.542 s at 25.
        Assert.Equal(57.542, Cues(tool.PathOf("out.srt"))[2].Start, 3);
    }

    [Fact]
    public void ShiftInPlaceReplacesTheInput()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "shift", "movie.srt", "--by", "1", "--in-place");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(2, Cues(tool.PathOf("movie.srt"))[0].Start);
    }

    [Fact]
    public void ShiftNeedsSomethingToDo()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "shift", "movie.srt", "-o", "out.srt");
        Assert.Equal(2, run.Code);
        Assert.Contains("--by, --scale or --fps", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SyncByTwoPointsFixesOffsetAndSpeed()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "sync", "movie.srt", "--map", "1=2", "--map", "1:00=1:03", "-o", "out.srt");
        Assert.True(run.Code == 0, run.Error);
        List<(string Text, double Start, double End)> cues = Cues(tool.PathOf("out.srt"));
        Assert.Equal(2, cues[0].Start);
        Assert.Equal(63, cues[2].Start);
        // 3 s lies 2 / 59 of the way from 1 s to 60 s, so it moves to 2 + 2 * 61 / 59.
        Assert.Equal(4.068, cues[1].Start, 3);
    }

    [Fact]
    public void ExtractWritesATrackInItsOwnFormat()
    {
        using Tool tool = new();
        string clip = Subtitled(tool);
        ToolRun run = tool.Run("subs", "extract", clip, "-o", "out/{name}.{format}");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(Cues(Script), Cues(tool.PathOf("out/subtitled.srt")));
    }

    [Fact]
    public void ExtractConvertsWithFormat()
    {
        using Tool tool = new();
        string clip = Subtitled(tool);
        ToolRun run = tool.Run("subs", "extract", clip, "-o", "-", "--format", "vtt");
        Assert.True(run.Code == 0, run.Error);
        Assert.StartsWith("WEBVTT", System.Text.Encoding.UTF8.GetString(run.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractWithoutSubtitlesFails()
    {
        using Tool tool = new();
        string clip = tool.Copy(Path.Combine("vp8", "v0-keyframes.webm"));
        ToolRun run = tool.Run("subs", "extract", clip, "-o", "out.srt");
        Assert.Equal(2, run.Code);
        Assert.Contains("no subtitle track", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbedAddsTracksWithLanguageNameAndDefault()
    {
        using Tool tool = new();
        string clip = tool.Copy(Path.Combine("vp8", "v0-keyframes.webm"));
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        File.WriteAllText(tool.PathOf("movie.nor.srt"), Script.Replace("First", "Første", StringComparison.Ordinal));
        ToolRun run = tool.Run("subs", "embed", clip, "--add", "movie.srt=eng", "--add", "movie.nor.srt=nor", "--name", "2=Norsk", "--default", "2", "-o", "out.mkv");
        Assert.True(run.Code == 0, run.Error);

        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out.mkv"));
        TrackInfo[] subtitles = [.. demuxer.Tracks.Where(t => t.Kind == TrackKind.Subtitle)];
        Assert.Equal(2, subtitles.Length);
        Assert.Equal(CodecIds.SubRip, subtitles[0].CodecId);
        Assert.Equal("eng", subtitles[0].Language);
        Assert.False(subtitles[0].IsDefault);
        Assert.Equal("Norsk", subtitles[1].Name);
        Assert.True(subtitles[1].IsDefault);
        Assert.Equal("Første", SubtitleDocument.ReadTrack(demuxer, subtitles[1]).Cues[0].PlainText);
    }

    [Fact]
    public void EmbedConvertsToWebVttForWebM()
    {
        using Tool tool = new();
        string clip = tool.Copy(Path.Combine("vp8", "v0-keyframes.webm"));
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("subs", "embed", clip, "--add", "movie.srt", "-o", "out.webm");
        Assert.True(run.Code == 0, run.Error);

        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out.webm"));
        TrackInfo track = demuxer.Tracks.Single(t => t.Kind == TrackKind.Subtitle);
        Assert.Equal(CodecIds.WebMWebVtt, track.CodecId);
        Assert.Equal(Cues(Script), Cues(SubtitleDocument.ReadTrack(demuxer, track)));
    }

    [Fact]
    public void EmbedReplaceLeavesOutTheOwnTracks()
    {
        using Tool tool = new();
        string clip = Subtitled(tool);
        File.WriteAllText(tool.PathOf("other.srt"), Script.Replace("First", "Other", StringComparison.Ordinal));
        ToolRun run = tool.Run("subs", "embed", clip, "--add", "other.srt", "--replace", "-o", "out.mkv");
        Assert.True(run.Code == 0, run.Error);

        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out.mkv"));
        TrackInfo track = demuxer.Tracks.Single(t => t.Kind == TrackKind.Subtitle);
        Assert.Equal("Other", SubtitleDocument.ReadTrack(demuxer, track).Cues[0].PlainText);
    }

    [Fact]
    public void InfoReadsASubtitleFile()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("info", "movie.srt", "--all");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("SRT", run.Text, StringComparison.Ordinal);
        Assert.Contains("#1 subtitle (s:0): SubRip", run.Text, StringComparison.Ordinal);
        Assert.Contains("3 packets", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericEmbedAddsASubtitleFile()
    {
        using Tool tool = new();
        string clip = tool.Copy(Path.Combine("vp8", "v0-keyframes.webm"));
        File.WriteAllText(tool.PathOf("movie.srt"), Script);
        ToolRun run = tool.Run("embed", clip, "--add", "movie.srt", "--language", "s:0=eng", "-o", "out.mkv");
        Assert.True(run.Code == 0, run.Error);

        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out.mkv"));
        TrackInfo track = demuxer.Tracks.Single(t => t.Kind == TrackKind.Subtitle);
        Assert.Equal("eng", track.Language);
        Assert.Equal(Cues(Script), Cues(SubtitleDocument.ReadTrack(demuxer, track)));
    }

    /// <summary>The VP8 test clip with the script as an SRT track, as Matroska.</summary>
    private static string Subtitled(Tool tool)
    {
        string clip = tool.Copy(Path.Combine("vp8", "v0-keyframes.webm"));
        File.WriteAllText(tool.PathOf("subtitled.srt"), Script);
        ToolRun run = tool.Run("subs", "embed", clip, "--add", "subtitled.srt", "-o", "subtitled.mkv");
        Assert.True(run.Code == 0, run.Error);
        return tool.PathOf("subtitled.mkv");
    }

    private static List<(string Text, double Start, double End)> Cues(string pathOrScript) =>
        Cues(File.Exists(pathOrScript) ? SubtitleDocument.Load(pathOrScript) : SubtitleDocument.Parse(pathOrScript));

    private static List<(string Text, double Start, double End)> Cues(SubtitleDocument document) =>
        [.. document.Cues.Select(c => (c.PlainText, Math.Round(c.Start.Seconds, 3), Math.Round(c.End.Seconds, 3)))];
}
