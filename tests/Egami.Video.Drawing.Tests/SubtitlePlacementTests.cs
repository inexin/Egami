using Egami.Fonts;
using Egami.Pixels;
using Egami.Video.Containers;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

namespace Egami.Video.Drawing.Tests;

/// <summary>
/// Placement (Subtitle Burn-in Plan, PR B2): ASS \pos, \move, \fad and collision stacking as libass does them, WebVTT cue
/// settings, overlap, regions and ::cue CSS as W3C WebVTT gives them, attached fonts and <see cref="SubtitleRenderer.FromTrack"/>.
/// </summary>
public class SubtitlePlacementTests
{
    private const string NoOutline = "Default,DejaVu Sans,48,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,20,20,40,1";

    private static Raster<Rgba8> Render(SubtitleDocument document, double seconds, int width = 1920, int height = 1080, SubtitleRenderOptions? options = null)
    {
        using var renderer = new SubtitleRenderer(document, options ?? SubtitleRendererTests.Options);
        Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(0, 0, 0, 255));
        renderer.Draw(raster, MediaTime.FromSeconds(seconds));
        return raster;
    }

    /// <summary>The box of the pixels a test picks, or (-1, -1, -1, -1) when there are none.</summary>
    internal static (int Left, int Top, int Right, int Bottom) Ink(Raster<Rgba8> raster, Func<Rgba8, bool> pick)
    {
        int left = int.MaxValue, top = -1, right = -1, bottom = -1;
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                if (pick(row[x]))
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = top < 0 ? y : top;
                    bottom = y;
                }
            }
        }

        return top < 0 ? (-1, -1, -1, -1) : (left, top, right, bottom);
    }

    private static bool Lit(Rgba8 p) => p.R + p.G + p.B > 300;

    private static bool Red(Rgba8 p) => p.R > 180 && p.G < 80 && p.B < 80;

    private static bool Green(Rgba8 p) => p.G > 180 && p.R < 80 && p.B < 80;

    [Fact]
    public void PosPutsTheAlignmentsPointAtThePosition()
    {
        using Raster<Rgba8> middle = Render(SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\an5\pos(960,300)}Placed here", NoOutline), 1);
        (int l, int t, int r, int b) = Ink(middle, Lit);
        Assert.InRange((l + r) / 2, 950, 970);
        Assert.InRange((t + b) / 2, 285, 315);

        // \an1: the text's box has its bottom left corner at the position; the ink sits just inside it.
        using Raster<Rgba8> corner = Render(SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\an1\pos(200,700)}Corner", NoOutline), 1);
        (l, t, r, b) = Ink(corner, Lit);
        Assert.InRange(l, 200, 215);
        Assert.InRange(b, 670, 700);
    }

    [Fact]
    public void MoveGoesFromOnePositionToTheOther()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:02.00,Default,,0,0,0,,{\an5\move(400,500,1400,500)}Moving", NoOutline);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        int[] centers = new int[3];
        double[] times = [0, 1, 1.999];
        for (int i = 0; i < times.Length; i++)
        {
            using Raster<Rgba8> raster = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
            renderer.Draw(raster, MediaTime.FromSeconds(times[i]));
            (int l, _, int r, _) = Ink(raster, Lit);
            centers[i] = (l + r) / 2;
        }

        Assert.InRange(centers[0], 390, 410);
        Assert.InRange(centers[1], 890, 910);
        Assert.InRange(centers[2], 1390, 1410);
    }

    [Fact]
    public void MoveHoldsBeforeAndAfterItsTimes()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\an5\move(400,500,1400,500,1000,2000)}Moving", NoOutline);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        int Center(double seconds)
        {
            using Raster<Rgba8> raster = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
            renderer.Draw(raster, MediaTime.FromSeconds(seconds));
            (int l, _, int r, _) = Ink(raster, Lit);
            return (l + r) / 2;
        }

        Assert.InRange(Center(0.5), 390, 410);
        Assert.InRange(Center(1.5), 890, 910);
        Assert.InRange(Center(3), 1390, 1410);
    }

    [Fact]
    public void FadeChangesHowOpaqueTheCueIs()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\fad(1000,1000)}Fading", NoOutline);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        int Brightest(double seconds)
        {
            using Raster<Rgba8> raster = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
            renderer.Draw(raster, MediaTime.FromSeconds(seconds));
            int max = 0;
            for (int y = 0; y < raster.Height; y++)
            {
                foreach (Rgba8 p in raster.Row(y))
                {
                    max = Math.Max(max, p.R);
                }
            }

            return max;
        }

        Assert.InRange(Brightest(0.5), 120, 135);
        Assert.Equal(255, Brightest(2));
        Assert.InRange(Brightest(3.75), 58, 70);
    }

    [Fact]
    public void FadeWithSevenArgumentsGoesThroughThreeAlphas()
    {
        // Clear, then opaque from 0.5 s to 1 s, then half clear after 1.5 s.
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:04.00,Default,,0,0,0,,{\fade(255,0,128,0,500,1000,1500)}Fading", NoOutline);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        using Raster<Rgba8> raster = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(raster, MediaTime.FromSeconds(0.75));
        Assert.Equal(255, Ink(raster, p => p.R == 255).Left >= 0 ? 255 : 0);
        using Raster<Rgba8> late = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(late, MediaTime.FromSeconds(3));
        Assert.Equal(-1, Ink(late, p => p.R > 140).Left);
        Assert.True(Ink(late, p => p.R > 110).Left >= 0);
    }

    [Fact]
    public void CuesShownTogetherStackAsLibassStacksThem()
    {
        // Bottom-aligned cues move up past the earlier one; top-aligned ones move down.
        SubtitleDocument document = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\c&H0000FF&}First
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\c&H00FF00&}Second
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\an8\c&H0000FF&}Top one
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\an8\c&H00FF00&}Top two
            """, NoOutline);
        using Raster<Rgba8> raster = Render(document, 1);
        (int, int, int, int) bottomRed = InkIn(raster, Red, 540, 1080);
        (int, int, int, int) bottomGreen = InkIn(raster, Green, 540, 1080);
        (int, int, int, int) topRed = InkIn(raster, Red, 0, 540);
        (int, int, int, int) topGreen = InkIn(raster, Green, 0, 540);
        Assert.True(bottomGreen.Item4 < bottomRed.Item2, $"second {bottomGreen} above first {bottomRed}");
        Assert.True(topGreen.Item2 > topRed.Item4, $"second {topGreen} below first {topRed}");
    }

    private static (int Left, int Top, int Right, int Bottom) InkIn(Raster<Rgba8> raster, Func<Rgba8, bool> pick, int from, int to)
    {
        using Raster<Rgba8> part = Raster.Create(raster.Width, to - from, new Rgba8(0, 0, 0, 255));
        for (int y = from; y < to; y++)
        {
            raster.Row(y).CopyTo(part.Row(y - from));
        }

        (int l, int t, int r, int b) = Ink(part, pick);
        return t < 0 ? (l, t, r, b) : (l, t + from, r, b + from);
    }

    [Fact]
    public void AStackedCueKeepsItsPlaceWhenTheOneBelowEnds()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:00.00,0:00:02.00,Default,,0,0,0,,{\c&H0000FF&}First
            Dialogue: 0,0:00:01.00,0:00:04.00,Default,,0,0,0,,{\c&H00FF00&}Second
            """, NoOutline);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        using Raster<Rgba8> both = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(both, MediaTime.FromSeconds(1.5));
        using Raster<Rgba8> alone = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(alone, MediaTime.FromSeconds(3));
        Assert.Equal(Ink(both, Green), Ink(alone, Green));
        Assert.True(Ink(both, Green).Bottom < Ink(both, Red).Top);
    }

    [Fact]
    public void PositionedCuesAndOtherLayersDoNotStack()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\c&H0000FF&}Same place
            Dialogue: 1,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\c&H00FF00&}Same place
            """, NoOutline);
        using Raster<Rgba8> raster = Render(document, 1);
        Assert.Equal(-1, Ink(raster, Red).Top);
        Assert.True(Ink(raster, Green).Top > 900);

        SubtitleDocument placed = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\pos(960,1040)\c&H0000FF&}Same place
            Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{\pos(960,1040)\c&H00FF00&}Same place
            """, NoOutline);
        using Raster<Rgba8> both = Render(placed, 1);
        Assert.Equal(-1, Ink(both, Red).Top);
    }

    private static SubtitleRenderOptions Vtt => SubtitleRendererTests.Options with { ForceStyle = s => s with { FontName = "DejaVu Sans" } };

    [Fact]
    public void WebVttLineSettingsPlaceTheCue()
    {
        using Raster<Rgba8> top = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 line:0\nAt the top\n"), 1, 640, 360, Vtt);
        Assert.InRange(Ink(top, Lit).Top, 0, 8);

        using Raster<Rgba8> bottom = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000\nAt the bottom\n"), 1, 640, 360, Vtt);
        Assert.InRange(Ink(bottom, Lit).Bottom, 345, 359);

        // Line 1 is a line below the top; line -2 a line above the bottom one.
        using Raster<Rgba8> second = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 line:1\nSecond line\n"), 1, 640, 360, Vtt);
        Assert.InRange(Ink(second, Lit).Top, 18, 30);

        using Raster<Rgba8> middle = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 line:50% line-align:center\nMiddle\n"), 1, 640, 360, Vtt);
        (_, int t, _, int b) = Ink(middle, Lit);
        Assert.InRange((t + b) / 2, 170, 190);
    }

    [Fact]
    public void WebVttPositionSizeAndAlignPlaceTheBox()
    {
        using Raster<Rgba8> left = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 align:left\nLeft\n"), 1, 640, 360, Vtt);
        Assert.InRange(Ink(left, Lit).Left, 0, 6);

        using Raster<Rgba8> right = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 align:right\nRight\n"), 1, 640, 360, Vtt);
        Assert.InRange(Ink(right, Lit).Right, 630, 639);

        // A box from 20% to 50% of the width, the text at its right edge.
        using Raster<Rgba8> boxed = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000 position:20%,line-left size:30% align:right\nIn a box\n"), 1, 640, 360, Vtt);
        (int l, _, int r, _) = Ink(boxed, Lit);
        Assert.InRange(r, 310, 320);
        Assert.True(l > 128, $"{l}");
    }

    [Fact]
    public void OverlappingWebVttCuesMoveUp()
    {
        using Raster<Rgba8> raster = Render(SubtitleDocument.Parse("""
            WEBVTT

            00:00.000 --> 00:05.000
            <c.red>Red, first</c>

            00:00.500 --> 00:05.000
            <c.lime>Green, second</c>
            """), 1, 640, 360, Vtt);
        (_, int redTop, _, int redBottom) = Ink(raster, Red);
        (_, int greenTop, _, int greenBottom) = Ink(raster, Green);
        Assert.InRange(redBottom, 340, 359);
        Assert.True(greenBottom < redTop, $"green {greenTop}-{greenBottom}, red {redTop}-{redBottom}");
    }

    [Fact]
    public void WebVttRegionsStackCutAndScrollUp()
    {
        // A one-line region at the bottom left, half the width: the second cue scrolls the first out over 0.433 s.
        SubtitleDocument document = SubtitleDocument.Parse("""
            WEBVTT

            REGION
            id:r width:50% lines:1 regionanchor:0%,100% viewportanchor:0%,100% scroll:up

            00:00.000 --> 00:05.000 region:r
            <c.red>One</c>

            00:01.000 --> 00:05.000 region:r
            <c.lime>Two</c>
            """);
        using var renderer = new SubtitleRenderer(document, Vtt);
        Raster<Rgba8> At(double seconds)
        {
            Raster<Rgba8> raster = Raster.Create(640, 360, new Rgba8(0, 0, 0, 255));
            renderer.Draw(raster, MediaTime.FromSeconds(seconds));
            return raster;
        }

        // The region is 6% of 360 = 21.6 pixels tall, at the bottom left.
        using Raster<Rgba8> first = At(0.5);
        (int l, int t, int r, int b) = Ink(first, Red);
        Assert.True(t >= 338 && b <= 359 && l >= 0 && r < 320, $"{(l, t, r, b)}");

        using Raster<Rgba8> scrolling = At(1.15);
        Assert.True(Ink(scrolling, Red).Top >= 0 && Ink(scrolling, Green).Top >= 0, "both partly showing while scrolling");
        Assert.True(Ink(scrolling, Red).Top < t);

        using Raster<Rgba8> done = At(2);
        Assert.Equal(-1, Ink(done, Red).Top);
        Assert.True(Ink(done, Green).Top >= 338);
    }

    [Fact]
    public void CueStyleSheetsAndColorClassesStyleTheText()
    {
        SubtitleDocument document = SubtitleDocument.Parse("""
            WEBVTT

            STYLE
            ::cue { color: rgb(255, 0, 0); background-color: transparent }
            ::cue(.go) { color: #00ff00 }
            ::cue(v[voice="Ann"]) { color: blue }

            00:00.000 --> 00:05.000
            Red <c.go>green</c> <v Ann>blue</v>
            """);
        using Raster<Rgba8> raster = Render(document, 1, 640, 360, Vtt);
        Assert.True(Ink(raster, Red).Top >= 0);
        Assert.True(Ink(raster, Green).Top >= 0);
        Assert.True(Ink(raster, p => p.B > 180 && p.R < 80 && p.G < 80).Top >= 0);
        Assert.True(Ink(raster, Red).Right < Ink(raster, Green).Left);

        // No sheet: the default classes still color the text, and the default box shows.
        using Raster<Rgba8> classes = Render(SubtitleDocument.Parse("WEBVTT\n\n00:00.000 --> 00:05.000\n<c.yellow>Yellow</c>\n"), 1, 640, 360, Vtt);
        Assert.True(Ink(classes, p => p.R > 200 && p.G > 200 && p.B < 60).Top >= 0);
    }

    [Fact]
    public void CueStyleSheetsSetSizesWeightsAndOpacity()
    {
        static (int Left, int Top, int Right, int Bottom) Drawn(string style)
        {
            SubtitleDocument document = SubtitleDocument.Parse($"WEBVTT\n\nSTYLE\n{style}\n\nlast\n00:00.000 --> 00:05.000\nSized\n");
            using Raster<Rgba8> raster = Render(document, 1, 640, 360, Vtt);
            return Ink(raster, Lit);
        }

        (int l, int t, int r, int b) plain = Drawn("::cue { color: white }");
        (int l, int t, int r, int b) big = Drawn("::cue { font-size: 200% }");
        Assert.InRange((double)(big.r - big.l) / (plain.r - plain.l), 1.8, 2.2);

        // ::cue(#id) is the cue whose identifier it names.
        Assert.Equal(-1, Drawn("::cue(#last) { opacity: 0 }").Top);
    }

    [Fact]
    public void AttachedFontsAreFound()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,Attached", "Default,Roboto,48,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,20,20,40,1");
        document.Attachments.Add(new SubtitleAttachment("Roboto-Regular.ttf", File.ReadAllBytes(Path.Combine(SubtitleRendererTests.Fonts, "Roboto-Regular.ttf"))));
        var warnings = new List<MediaWarning>();
        using var renderer = new SubtitleRenderer(document, new SubtitleRenderOptions { UseSystemFonts = false }, MediaContext.Default with { Warnings = warnings.Add });
        using Raster<Rgba8> raster = Raster.Create(640, 360, new Rgba8(0, 0, 0, 255));
        renderer.Draw(raster, MediaTime.FromSeconds(1));
        Assert.DoesNotContain(warnings, w => w.Code == "subtitle-font-missing");
        Assert.True(Ink(raster, Lit).Top >= 0);
    }

    [Fact]
    public void BrokenAttachedFontsAreReported()
    {
        SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,Text");
        document.Attachments.Add(new SubtitleAttachment("broken.ttf", new byte[] { 0, 1, 0, 0, 9, 9, 9 }));
        var warnings = new List<MediaWarning>();
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options, MediaContext.Default with { Warnings = warnings.Add });
        Assert.Contains(warnings, w => w.Code == "subtitle-font-attachment");
    }

    [Fact]
    public void FromTrackReadsATrackAndTheFontsAttachedToTheFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-burnin-{Guid.NewGuid():N}.mkv");
        try
        {
            SubtitleDocument document = SubtitleRendererTests.Ass(@"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,From the file", "Default,Roboto,48,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,2,20,20,40,1");
            var writer = new SubtitleTrackWriter(document, 1, SubtitleTrackWriter.CodecIdFor("mkv", document.Format));
            byte[] font = File.ReadAllBytes(Path.Combine(SubtitleRendererTests.Fonts, "Roboto-Regular.ttf"));
            var metadata = new MediaMetadata { Attachments = [new AttachmentInfo("Roboto-Regular.ttf", "font/ttf", font)] };
            using (IMuxer muxer = MediaFile.CreateMuxer(path, [writer.Track], metadata: metadata))
            {
                foreach (EncodedPacket packet in writer.Packets)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                    }
                }

                muxer.Finish();
            }

            var warnings = new List<MediaWarning>();
            using SubtitleRenderer renderer = SubtitleRenderer.FromTrack(path, 0, new SubtitleRenderOptions { UseSystemFonts = false }, MediaContext.Default with { Warnings = warnings.Add });
            Assert.Single(renderer.Document.Attachments);
            using Raster<Rgba8> raster = Raster.Create(640, 360, new Rgba8(0, 0, 0, 255));
            renderer.Draw(raster, MediaTime.FromSeconds(1));
            Assert.True(Ink(raster, Lit).Top >= 0);
            Assert.DoesNotContain(warnings, w => w.Code == "subtitle-font-missing");
            Assert.Throws<ArgumentOutOfRangeException>(() => SubtitleRenderer.FromTrack(path, 1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void StyleSheetSelectorsAreUnwrapped()
    {
        Assert.Equal(":root { color: red }", WebVttStyles.Unwrap("::cue { color: red }"));
        Assert.Equal(" .a ,  v[voice=\"x)\"]  { color: red }", WebVttStyles.Unwrap("::cue(.a), ::cue(v[voice=\"x)\"]) { color: red }"));
        Assert.Equal("::cue-region { color: red } p { content: \"::cue\" }", WebVttStyles.Unwrap("::cue-region { color: red } p { content: \"::cue\" }"));
    }

    [Fact]
    public void FadeOpacityFollowsLibass()
    {
        var fade = new AssFade(255, 0, 255, -1, 1000, 500, -1);
        Assert.Equal(0, fade.OpacityAt(0, 4000));
        Assert.Equal(255 - 127, fade.OpacityAt(500, 4000));
        Assert.Equal(255, fade.OpacityAt(2000, 4000));
        Assert.Equal(0, fade.OpacityAt(4000, 4000));
        Assert.Equal(0.8024, WebVttPlacement.Ease(0.5), 0.001);
        Assert.Equal(1, WebVttPlacement.Ease(1));
    }

    [Theory]
    [InlineData("MQowMDowMDowMCwwMDAgLS0+IDAwOjAwOjAzLDAwMApTaG93biBmaXJzdAoKMgowMDowMDowMCw1MDAgLS0+IDAwOjE3Nzc3Nzc3Nzc3NwowMDowMDowMCxBMDAgLS0+CjIKMDA6MDA6MDAsMAo6c3RhcjAwOjIwOjAzMgowMDowMDowMCw1MDAgLS0+IDAwOjAwOjAyLDAwMAo8Zm9udCBjb2xvcj0iIzAwZmYwMCI+U2hv")]
    [InlineData("MQowMDowMDowMCwwMDAwMDAwMDAgLS0+IDAwOjAwOjAzLDAwMApTaG93biBmaXJzdAoKMgowMDowMDowMCw1MDAgLS0+IDAwOiAwOjAwCjxmb250IGNvbD4KCjMKMDA6MDA6MDExMTExMTExMTExMSwwMDAgLS0+IDAwOjAwOjAyLDUwMAp7XGF9QXQgdGhlIHRvcA==")]
    public void TimesTooLargeForNanosecondsDoNotThrow(string base64)
    {
        // AFL++ (burnin target): SRT times of billions of minutes overflowed the renderer's nanosecond clock.
        SubtitleDocument document = SubtitleDocument.Load(new MemoryStream(Convert.FromBase64String(base64)));
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        using Raster<Rgba8> raster = Raster.Create(320, 180, new Rgba8(0, 0, 0, 255));
        renderer.Draw(raster, MediaTime.FromSeconds(1));
    }
}
