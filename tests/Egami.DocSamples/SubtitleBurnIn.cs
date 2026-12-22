using Egami.Fonts.Substitutes;
using Egami.Pixels;
using Egami.Video;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Editing;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

namespace Egami.DocSamples;

[Collection("Samples")]
public class SubtitleBurnInSamples
{
    private const string Srt = "1\r\n00:00:00,000 --> 00:00:02,000\r\n<i>Where were you?</i>\r\n\r\n2\r\n00:00:02,000 --> 00:00:04,000\r\nOut.\r\n";

    private static string Fonts => Path.Combine(AppContext.BaseDirectory, "fonts");

    [Fact]
    public void Options()
    {
        using SampleFiles files = new();
        File.WriteAllText("movie.srt", Srt);
        string fonts = Fonts;
        var warnings = new List<MediaWarning>();

        #region burnin-options
        // Fonts come from the folders first, then the system's. A font a style names that none has is replaced by the default one,
        // with a warning; ForceStyle changes every style, as FFmpeg's force_style does.
        SubtitleRenderOptions options = new()
        {
            FontFolders = [fonts],
            UseSystemFonts = false,
            ForceStyle = style => style with { FontName = "Noto Sans", FontSize = 20 },
        };
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using SubtitleRenderer renderer = new(SubtitleDocument.Load("movie.srt"), options, context);
        #endregion

        using Raster<Rgba8> frame = Raster.Create(320, 180, new Rgba8(0, 0, 0, 255));
        renderer.Draw(frame, MediaTime.FromSeconds(1));
        Assert.Empty(warnings);
        Assert.Contains(Enumerable.Range(0, frame.Height), y => frame.Row(y).ToArray().Any(p => p.R > 200));
    }

    [Fact]
    public void Fallback()
    {
        using SampleFiles files = new();
        File.WriteAllText("movie.srt", Srt);
        var warnings = new List<MediaWarning>();
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };

        #region burnin-fallback
        // SRT cues ask for Arial, as FFmpeg's default style does. On a server without it, Egami.Fonts.Substitutes draws them
        // in Liberation Sans, which has Arial's widths, so the lines break where they break on Windows; a warning says so.
        SubtitleRenderOptions options = new() { UseSystemFonts = false, Fallback = SubstituteFonts.Collection };
        using SubtitleRenderer renderer = new(SubtitleDocument.Load("movie.srt"), options, context);
        #endregion

        using Raster<Rgba8> frame = Raster.Create(320, 180, new Rgba8(0, 0, 0, 255));
        renderer.Draw(frame, MediaTime.FromSeconds(1));
        Assert.Contains(warnings, w => w.Message.Contains("\"Liberation Sans\" is used instead", StringComparison.Ordinal));
        Assert.Contains(Enumerable.Range(0, frame.Height), y => frame.Row(y).ToArray().Any(p => p.R > 200));
    }

    [Fact]
    public void Frames()
    {
        using SampleFiles files = new();
        File.WriteAllText("movie.srt", Srt);
        string fonts = Fonts;
        int written = 0;

        #region burnin-frames
        // Burn subtitles into a file's frames: each frame is drawn into in its own matrix, range and bit depth.
        using VideoReader reader = VideoReader.Open("movie.webm");
        using SubtitleRenderer renderer = new(SubtitleDocument.Load("movie.srt"), new SubtitleRenderOptions { FontFolders = [fonts] });
        VideoWriterOptions options = new() { Codec = VideoCodecs.Ffv1, FrameRate = reader.Track.FrameRate ?? new Rational(25, 1) };
        using (VideoWriter writer = VideoWriter.Create("subtitled.mkv", options))
        {
            foreach (YuvVideoFrame frame in reader.ReadFrames())
            {
                using (frame)
                {
                    renderer.Draw(frame);
                    writer.WriteFrame(frame);
                    written++;
                }
            }
        }
        #endregion

        Assert.True(written > 0);
    }

    [Fact]
    public void RgbaRaster()
    {
        using SampleFiles files = new();
        string fonts = Fonts;

        #region burnin-raster
        // Draw onto an RGBA raster at a time on the subtitles' clock: a preview, a thumbnail, a frame an app made itself.
        SubtitleDocument subtitles = SubtitleDocument.Parse("""
            [Script Info]
            PlayResX: 640
            PlayResY: 360

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Sign,Noto Sans,28,&H0000FFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,1,8,20,20,20,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:05.00,Sign,,0,0,0,,THE {\i1}NORTH{\i0} GATE\NOpen at dawn
            """);
        using SubtitleRenderer renderer = new(subtitles, new SubtitleRenderOptions { FontFolders = [fonts] });
        using Raster<Rgba8> still = Raster.Load<Rgba8>("duck.png");
        renderer.Draw(still, MediaTime.FromSeconds(1));
        still.Save("sign.png");
        #endregion

        Assert.True(File.Exists("sign.png"));
    }

    [Fact]
    public void Edit()
    {
        using SampleFiles files = new();
        File.WriteAllText("movie.srt", Srt);
        string fonts = Fonts;

        #region burnin-edit
        // Subtitles over a whole edit: the effect draws each frame at its time on the edit's clock.
        using SubtitleRenderer renderer = new(SubtitleDocument.Load("movie.srt"), new SubtitleRenderOptions { FontFolders = [fonts] });
        VideoEdit edit = new(new EditCanvas(320, 180, new Rational(25, 1)));
        edit.Track.Add(Clip.Open("movie.webm"));
        edit.Effects.Add(EditEffect.Of(renderer.AsEffect()));
        edit.Render("subtitled.mkv");
        #endregion

        Assert.True(File.Exists("subtitled.mkv"));
    }

    [Fact]
    public void Filter()
    {
        using SampleFiles files = new();
        File.WriteAllText("movie.srt", Srt);
        string fonts = Fonts;
        int written = 0;

        #region burnin-filter
        // As a video filter, the burn-in leaves the frames sent to it alone and hands out subtitled copies.
        using VideoReader reader = VideoReader.Open("movie.webm");
        using SubtitleBurnIn burnIn = new(SubtitleDocument.Load("movie.srt"), new SubtitleRenderOptions { FontFolders = [fonts] });
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                burnIn.Send(frame);
            }

            while (burnIn.TryReceive(out YuvVideoFrame? subtitled))
            {
                using (subtitled)
                {
                    written++; // encode, show or analyse the subtitled frame
                }
            }
        }
        #endregion

        Assert.True(written > 0);
    }

    [Fact]
    public void Track()
    {
        using SampleFiles files = new();
        string fonts = Fonts;
        SubtitleDocument ass = SubtitleDocument.Parse("""
            [Script Info]
            PlayResX: 640
            PlayResY: 360

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,DejaVu Sans,28,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,1,2,20,20,20,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,In the font the file carries
            """);
        var track = new SubtitleTrackWriter(ass, 1, SubtitleTrackWriter.CodecIdFor("mkv", ass.Format));
        byte[] font = File.ReadAllBytes(Path.Combine(fonts, "DejaVuSans.ttf"));
        var metadata = new MediaMetadata { Attachments = [new AttachmentInfo("DejaVuSans.ttf", "font/ttf", font)] };
        using (IMuxer muxer = MediaFile.CreateMuxer("movie.mkv", [track.Track], metadata: metadata))
        {
            foreach (EncodedPacket packet in track.Packets)
            {
                using (packet)
                {
                    muxer.WritePacket(packet);
                }
            }

            muxer.Finish();
        }

        var warnings = new List<MediaWarning>();
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };

        #region burnin-track
        // The first subtitle track of a Matroska file, with the fonts attached to the file: they come before the folders' and
        // the system's, as libass takes them.
        using SubtitleRenderer renderer = SubtitleRenderer.FromTrack("movie.mkv", track: 0, new SubtitleRenderOptions { UseSystemFonts = false }, context);
        using Raster<Rgba8> still = Raster.Create(640, 360, new Rgba8(0, 0, 0, 255));
        renderer.Draw(still, MediaTime.FromSeconds(1));
        #endregion

        Assert.DoesNotContain(warnings, w => w.Code == "subtitle-font-missing");
        Assert.Contains(Enumerable.Range(0, still.Height), y => still.Row(y).ToArray().Any(p => p.R > 200));
    }

    [Fact]
    public void Pictures()
    {
        using SampleFiles files = new();

        #region burnin-pictures
        // Blu-ray, DVD and DVB subtitles are pictures: read them (or FromTrack a file's track), then draw them as text is drawn.
        // Here the frame is shorter than the disc's: Inside, the default, moves the subtitle back into it.
        PictureSubtitles pictures = PictureSubtitles.Load("movie.idx");
        using SubtitleRenderer renderer = new(pictures, new SubtitleRenderOptions { PictureFit = PictureFit.Inside });
        using Raster<Rgba8> still = Raster.Create(720, 300, new Rgba8(0, 0, 0, 255));
        renderer.Draw(still, pictures.Cues[0].Start);
        #endregion

        Assert.Contains(Enumerable.Range(0, still.Height), y => still.Row(y).ToArray().Any(p => p.R > 200));
    }

    [Fact]
    public void Placement()
    {
        string fonts = Fonts;

        #region burnin-placement
        // WebVTT cue settings, a region that scrolls up and ::cue CSS; ASS \pos, \move and \fad work the same way.
        SubtitleDocument subtitles = SubtitleDocument.Parse("""
            WEBVTT

            REGION
            id:talk
            width:40%
            lines:3
            regionanchor:0%,100%
            viewportanchor:10%,90%
            scroll:up

            STYLE
            ::cue(.sign) { color: yellow; font-weight: bold }
            ::cue(v[voice="Ann"]) { color: cyan }

            00:00.000 --> 00:04.000 line:10% position:50% align:center
            <c.sign>THE NORTH GATE</c>

            00:00.000 --> 00:04.000 region:talk
            <v Ann>Where were you?

            00:01.000 --> 00:04.000 region:talk
            <v Bo>Out.
            """);
        using SubtitleRenderer renderer = new(subtitles, new SubtitleRenderOptions { FontFolders = [fonts], UseSystemFonts = false });
        using Raster<Rgba8> still = Raster.Create(640, 360, new Rgba8(0, 0, 0, 255));
        renderer.Draw(still, MediaTime.FromSeconds(2));
        #endregion

        Assert.Contains(Enumerable.Range(0, 60), y => still.Row(y).ToArray().Any(p => p.R > 200 && p.G > 200 && p.B < 80));
        Assert.Contains(Enumerable.Range(180, 180), y => still.Row(y).ToArray().Any(p => p.R < 80 && p.G > 200 && p.B > 200));
    }

    [Fact]
    public void FullAss()
    {
        string fonts = Fonts;

        #region burnin-full-ass
        // Full ASS: a sign turned in 3D and blurred, a karaoke line sweeping from its secondary color, a drawing cut by a clip.
        SubtitleDocument subtitles = SubtitleDocument.Parse("""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 1280
            PlayResY: 720

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,DejaVu Sans,48,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,1,2,30,30,30,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\an5\pos(640,150)\fry30\frz-8\blur1.5\t(0,1000,\fscx130)}NORTH GATE
            Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\kf60}Sing {\kf60}a{\kf80}long {\ko100}with {\k100}me
            Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\an7\pos(40,300)\clip(40,300,140,350)\c&H00FFFF&\p1}m 0 0 l 100 0 100 100 0 100
            """);
        using SubtitleRenderer renderer = new(subtitles, new SubtitleRenderOptions { FontFolders = [fonts], UseSystemFonts = false });
        using Raster<Rgba8> still = Raster.Create(1280, 720, new Rgba8(0, 0, 0, 255));
        renderer.Draw(still, MediaTime.FromSeconds(1.2));
        #endregion

        Assert.Contains(Enumerable.Range(100, 100), y => still.Row(y).ToArray().Any(p => p.R > 200 && p.G > 200));
        Assert.Contains(Enumerable.Range(600, 120), y => still.Row(y).ToArray().Any(p => p.R > 200 && p.G < 60 && p.B < 60));
        Assert.Equal(new Rgba8(255, 255, 0, 255), still.Row(320)[60]);
        Assert.Equal(new Rgba8(0, 0, 0, 255), still.Row(380)[60]);
    }
}
