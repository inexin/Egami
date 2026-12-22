using Egami.Pixels;
using Egami.Video.Cli.Host;
using Egami.Video.Subtitles;

namespace Egami.Video.Cli.Tests;

/// <summary>
/// <c>egami-video subs burn</c>, ffmpeg mode's <c>-vf subtitles</c> and <c>-vf ass</c>, and the <c>subtitles</c> edit effect
/// (Subtitle Burn-in Plan, PR B4).
/// </summary>
public sealed class SubsBurnTests : IDisposable
{
    private const string Script = """
        1
        00:00:00,000 --> 00:00:02,000
        Burned in

        """;

    private readonly Tool _tool = new();

    public SubsBurnTests()
    {
        _tool.Copy("avi-mjpeg-420-pcm.avi", "a.avi");
        File.WriteAllText(_tool.PathOf("subs.srt"), Script);
        Directory.CreateDirectory(_tool.PathOf("fonts"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fonts", "DejaVuSans.ttf"), _tool.PathOf("fonts/DejaVuSans.ttf"));
    }

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void BurnDrawsTheCuesAndCopiesTheSound()
    {
        // VP8 is limited range, which FFV1 in Matroska keeps, so the picture away from the text comes out the same.
        _tool.Copy("webm-vp8-opus.webm", "v.webm");
        ToolRun run = _tool.Run("subs", "burn", "v.webm", "subs.srt", "out.mkv", "--fonts-dir", "fonts", "--no-system-fonts", "--codec", "ffv1", "--force-style", "FontSize=40");
        Assert.True(run.Code == ExitCodes.Success, run.Error);
        MediaInfo info = MediaFile.Probe(_tool.PathOf("out.mkv"));
        Assert.Single(info.Tracks.OfType<AudioTrackInfo>());
        Assert.Equal(160, info.VideoTrack!.Width);
        (int top, int bottom) = Changed("v.webm", "out.mkv");
        Assert.Equal(0, top);
        Assert.True(bottom > 100, $"{bottom} pixels changed");
    }

    [Fact]
    public void ForceStyleChangesTheColour()
    {
        ToolRun run = _tool.Run("subs", "burn", "a.avi", "subs.srt", "-o", "out.mkv", "--fonts-dir", "fonts", "--no-system-fonts", "--codec", "ffv1",
            "--force-style", "FontName=DejaVu Sans,PrimaryColour=&H0000FFFF,FontSize=30,Outline=0,Shadow=0");
        Assert.True(run.Code == ExitCodes.Success, run.Error);
        using Raster<Rgba8> frame = Frame("out.mkv", 10);
        int yellow = 0;
        for (int y = frame.Height / 2; y < frame.Height; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                Rgba8 p = frame.Row(y)[x];
                yellow += p.R > 200 && p.G > 200 && p.B < 90 ? 1 : 0;
            }
        }

        Assert.True(yellow > 50, $"{yellow} yellow pixels");
    }

    [Fact]
    public void BurnDrawsTheVideosOwnTrackWhenNoFileIsNamed()
    {
        Assert.Equal(ExitCodes.Success, _tool.Run("subs", "embed", "a.avi", "--add", "subs.srt", "-o", "with.mkv").Code);
        ToolRun run = _tool.Run("subs", "burn", "with.mkv", "-o", "out.mkv", "--fonts-dir", "fonts", "--no-system-fonts", "--codec", "ffv1", "--no-subtitles", "--force-style", "FontSize=40");
        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.DoesNotContain(MediaFile.Probe(_tool.PathOf("out.mkv")).Tracks, t => t.Kind == TrackKind.Subtitle);
        Assert.True(Changed("a.avi", "out.mkv").Bottom > 100);

        ToolRun missing = _tool.Run("subs", "burn", "with.mkv", "-o", "out2.mkv", "--subtitle-track", "1");
        Assert.Equal(ExitCodes.Usage, missing.Code);
        Assert.Contains("no subtitle track 1", missing.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--force-style", "Wobble=1", "not a style field")]
    [InlineData("--force-style", "PrimaryColour=yellow", "an ASS color")]
    [InlineData("--force-style", "Alignment=12", "1 to 9")]
    [InlineData("--original-size", "720p", "WxH")]
    [InlineData("--fonts-dir", "nowhere", "not a folder")]
    public void BadOptionsStopWithUsage(string option, string value, string message)
    {
        ToolRun run = _tool.Run("subs", "burn", "a.avi", "subs.srt", "-o", "out.mkv", option, value);
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains(message, run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.mkv")));
    }

    [Fact]
    public void FfmpegLineGivesWhatSubsBurnGives()
    {
        ToolRun ffmpeg = _tool.Run("ffmpeg", "-i", "a.avi", "-vf", "subtitles=subs.srt:fontsdir=fonts:force_style='FontName=DejaVu Sans'", "-c:v", "ffv1", "a.mkv");
        Assert.True(ffmpeg.Code == ExitCodes.Success, ffmpeg.Error);
        ToolRun native = _tool.Run("subs", "burn", "a.avi", "subs.srt", "-o", "b.mkv", "--fonts-dir", "fonts", "--force-style", "FontName=DejaVu Sans", "--codec", "ffv1");
        Assert.True(native.Code == ExitCodes.Success, native.Error);
        Assert.Equal(File.ReadAllBytes(_tool.PathOf("b.mkv")), File.ReadAllBytes(_tool.PathOf("a.mkv")));
    }

    [Fact]
    public void FfmpegLineWithScaleIsAnEditWithTheEffect()
    {
        ToolRun run = _tool.Run("ffmpeg", "-i", "a.avi", "-vf", "scale=320:-2,subtitles=subs.srt:fontsdir=fonts", "out.mkv");
        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.Equal(320, MediaFile.Probe(_tool.PathOf("out.mkv")).VideoTrack!.Width);
        ToolRun explain = _tool.Run("ffmpeg", "-i", "a.avi", "-vf", "scale=320:-2,ass=subs.srt:fontsdir=fonts", "out.mkv", "--explain");
        Assert.True(explain.Code == ExitCodes.Success, explain.Error);
        Assert.Contains("\"name\": \"subtitles subs.srt --fonts-dir fonts\"", explain.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void EditFilesTakeTheSubtitlesEffect()
    {
        Directory.CreateDirectory(_tool.PathOf("clips"));
        File.Move(_tool.PathOf("a.avi"), _tool.PathOf("clips/a.avi"));
        File.Move(_tool.PathOf("subs.srt"), _tool.PathOf("clips/my subs.srt"));
        Directory.Move(_tool.PathOf("fonts"), _tool.PathOf("clips/fonts"));

        // Paths in the effect are read from the edit file's folder, as clip paths are; one with spaces goes in quotes.
        File.WriteAllText(_tool.PathOf("clips/burn.json"), """{"track":[{"clip":{"open":"a.avi"}}],"effects":[{"name":"subtitles \"my subs.srt\" --fonts-dir fonts --no-system-fonts --force-style FontSize=40"}]}""");
        ToolRun run = _tool.Run("edit", "clips/burn.json", "--codec", "raw", "-o", "out.mkv");
        Assert.True(run.Code == ExitCodes.Success, run.Error);
        Assert.True(Changed("clips/a.avi", "out.mkv").Bottom > 100);

        File.WriteAllText(_tool.PathOf("clips/bad.json"), """{"track":[{"clip":{"open":"a.avi"}}],"effects":[{"name":"subtitles missing.srt"}]}""");
        ToolRun bad = _tool.Run("edit", "clips/bad.json", "-o", "bad.mkv");
        Assert.Equal(ExitCodes.Usage, bad.Code);
        Assert.Contains("does not exist", bad.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void BurnDrawsPictureSubtitles()
    {
        // The .sup file's canvas is 720x576 with one subtitle near the bottom from 1 to 3 seconds; dvd-pal's first starts at 0.4.
        _tool.Copy("subtitles/pictures/pgs-sd.sup");
        _tool.Copy("subtitles/pictures/dvd-pal.idx");
        _tool.Copy("subtitles/pictures/dvd-pal.sub");
        foreach (string subtitles in (string[])["pgs-sd.sup", "dvd-pal.idx", "dvd-pal.sub"])
        {
            File.Delete(_tool.PathOf("out.mkv"));
            ToolRun run = _tool.Run("subs", "burn", "a.avi", subtitles, "-o", "out.mkv", "--codec", "ffv1");
            Assert.True(run.Code == ExitCodes.Success, run.Error);
            int frame = subtitles.EndsWith(".sup", StringComparison.Ordinal) ? 30 : 10;
            using Raster<Rgba8> before = Frame("a.avi", frame), after = Frame("out.mkv", frame);
            int changed = 0;
            for (int y = after.Height / 2; y < after.Height; y++)
            {
                for (int x = 0; x < after.Width; x++)
                {
                    changed += Math.Abs(before.Row(y)[x].G - after.Row(y)[x].G) > 40 ? 1 : 0;
                }
            }

            Assert.True(changed > 50, $"{subtitles}: {changed} pixels changed");
        }
    }

    [Fact]
    public void PictureOptionsAreReadByTheCommandAndTheEffect()
    {
        _tool.Copy("subtitles/pictures/pgs-sd.sup");
        ToolRun run = _tool.Run("subs", "burn", "a.avi", "pgs-sd.sup", "-o", "out.mkv", "--codec", "ffv1", "--forced-only", "--picture-fit", "squeeze");
        Assert.True(run.Code == ExitCodes.Success, run.Error);

        File.WriteAllText(_tool.PathOf("burn.json"), """{"track":[{"clip":{"open":"a.avi"}}],"effects":[{"name":"subtitles pgs-sd.sup --picture-fit keep --forced-only"}]}""");
        ToolRun edit = _tool.Run("edit", "burn.json", "--codec", "raw", "-o", "edit.mkv");
        Assert.True(edit.Code == ExitCodes.Success, edit.Error);

        ToolRun bad = _tool.Run("subs", "burn", "a.avi", "pgs-sd.sup", "-o", "bad.mkv", "--picture-fit", "stretch");
        Assert.Equal(ExitCodes.Usage, bad.Code);
        Assert.Contains("inside, keep or squeeze", bad.Error, StringComparison.Ordinal);

        ToolRun text = _tool.Run("subs", "burn", "a.avi", "subs.srt", "-o", "bad.mkv", "--forced-only");
        Assert.Equal(ExitCodes.Usage, text.Code);
        Assert.Contains("text", text.Error, StringComparison.Ordinal);

        ToolRun track = _tool.Run("subs", "burn", "a.avi", "pgs-sd.sup", "-o", "bad.mkv", "--subtitle-track", "1");
        Assert.Equal(ExitCodes.Usage, track.Code);
    }

    [Fact]
    public void ForceStyleReadsAssFields()
    {
        Func<SubtitleStyle, SubtitleStyle> force = ForceStyle.Parse("fontname=Noto Sans, FontSize=30,PrimaryColour=&H800000FF,Bold=-1,Alignment=8,MarginV=40,Top.Italic=1");
        SubtitleStyle style = force(new SubtitleStyle("Default"));
        Assert.Equal("Noto Sans", style.FontName);
        Assert.Equal(30, style.FontSize);
        Assert.Equal(new Rgba8(255, 0, 0, 127), style.PrimaryColor);
        Assert.True(style.Bold);
        Assert.Equal(SubtitleAlignment.TopCenter, style.Alignment);
        Assert.Equal(40, style.MarginVertical);
        Assert.False(style.Italic);
        Assert.True(force(new SubtitleStyle("top")).Italic);
    }

    /// <summary>How many luma samples differ between two videos' frame 10, in the top and the bottom half.</summary>
    private (int Top, int Bottom) Changed(string before, string after)
    {
        using YuvVideoFrame a = YuvFrame(before, 10), b = YuvFrame(after, 10);
        YuvPlane<byte> p = ((YuvRaster<byte>)a.Raster).Y, q = ((YuvRaster<byte>)b.Raster).Y;
        int top = 0, bottom = 0;
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                if (Math.Abs(p.Row(y)[x] - q.Row(y)[x]) > 8)
                {
                    _ = y < a.Height / 2 ? top++ : bottom++;
                }
            }
        }

        return (top, bottom);
    }

    private Raster<Rgba8> Frame(string name, int index)
    {
        using YuvVideoFrame frame = YuvFrame(name, index);
        return frame.ToRaster<Rgba8>();
    }

    private YuvVideoFrame YuvFrame(string name, int index)
    {
        using VideoReader reader = VideoReader.Open(_tool.PathOf(name));
        int i = 0;
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            if (i++ == index)
            {
                return frame;
            }

            frame.Dispose();
        }

        throw new InvalidOperationException($"{name} has {i} frames.");
    }
}
