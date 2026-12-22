using Egami.Pixels;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

namespace Egami.Video.Drawing.Tests;

/// <summary>
/// Burn-in allocates nothing per frame while the same cues stay on screen (gate B4 of the subtitle burn-in plan). Run alone, in
/// Release, with EGAMI_ALLOCATION_TESTS=1.
/// </summary>
public class SubtitleAllocationTests
{
    [Theory]
    [Trait("Category", "Allocation")]
    [InlineData(ChromaFormat.Yuv420, 8)]
    [InlineData(ChromaFormat.Yuv422, 10)]
    [InlineData(ChromaFormat.Yuv444, 12)]
    public void FramesWithUnchangedCuesAllocateNothing(ChromaFormat chroma, int bitDepth)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        SubtitleDocument document = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,The first cue, {\i1}with a span{\i0}\Nand two lines
            Dialogue: 1,0:00:02.00,0:00:08.00,Default,,0,0,0,,{\an8}A second cue at the top
            """);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        using YuvRaster raster = bitDepth == 8
            ? YuvRaster.Create(1920, 1080, chroma, YuvColor.Bt709Limited)
            : YuvRaster.Create(1920, 1080, chroma, bitDepth, YuvColor.Bt709Limited);
        var frames = new YuvVideoFrame[100];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = new YuvVideoFrame(raster, MediaTime.FromSeconds(3 + (i * 0.04)));
        }

        renderer.Draw(frames[0]);
        renderer.Draw(frames[1]);
        Assert.Equal(0, Fewest(() =>
        {
            for (int i = 2; i < frames.Length; i++)
            {
                renderer.Draw(frames[i]);
            }
        }));

        using Raster<Rgba8> rgba = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(rgba, MediaTime.FromSeconds(3));
        renderer.Draw(rgba, MediaTime.FromSeconds(3.04));
        Assert.Equal(0, Fewest(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                renderer.Draw(rgba, MediaTime.FromSeconds(3.08 + (i * 0.04)));
            }
        }));
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void PlacedFadingAndStackedCuesAllocateNothing()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");

        // Cues that collide, one at a \pos, one fading in all the while: a fade changes only the blend, not the drawing.
        SubtitleDocument ass = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,The first cue
            Dialogue: 0,0:00:01.50,0:00:09.00,Default,,0,0,0,,A second one stacked above
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,{\pos(960,300)\fad(8000,0)}Placed and fading
            """);

        // WebVTT cues moved out of each other's way, styled by a sheet, and a region whose scrolling has ended.
        SubtitleDocument vtt = SubtitleDocument.Parse("""
            WEBVTT

            REGION
            id:r width:40% lines:2 scroll:up

            STYLE
            ::cue(.a) { color: yellow }

            00:01.000 --> 00:09.000
            <c.a>Bottom</c>

            00:01.500 --> 00:09.000
            Above it

            00:01.000 --> 00:09.000 region:r
            One

            00:01.200 --> 00:09.000 region:r
            Two
            """);
        foreach (SubtitleDocument document in (SubtitleDocument[])[ass, vtt])
        {
            using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
            using YuvRaster raster = YuvRaster.Create(1920, 1080, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
            var frames = new YuvVideoFrame[100];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = new YuvVideoFrame(raster, MediaTime.FromSeconds(3 + (i * 0.04)));
            }

            renderer.Draw(frames[0]);
            renderer.Draw(frames[1]);
            long bytes = Fewest(() =>
            {
                for (int i = 2; i < frames.Length; i++)
                {
                    renderer.Draw(frames[i]);
                }
            });
            Assert.True(bytes == 0, document.Format + ": " + bytes + " bytes");
        }
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void UnchangedFullAssCuesAllocateNothing()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");

        // Full ASS that does not change: turned, blurred, clipped, a drawing, karaoke sung and a transform that has ended.
        // Their tags are evaluated every frame, but the drawing is kept while the evaluated look stays the same.
        SubtitleDocument document = SubtitleRendererTests.Ass("""
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,{\frz20\fry30\blur2\clip(0,0,1500,1080)}Turned {\3c&HFF&\be1}and blurred
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,{\an7\pos(100,100)\p1}m 0 0 l 100 0 100 100 0 100{\p0} {\iclip(m 0 0 l 300 0 0 300)}icon
            Dialogue: 0,0:00:01.00,0:00:09.00,Default,,0,0,0,,{\an8\k50}Sung {\kf50}and {\t(0,1000,\fscx150\1c&HFF00&)}grown{\rDefault} and reset
            """);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        using YuvRaster raster = YuvRaster.Create(1920, 1080, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        var frames = new YuvVideoFrame[50];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = new YuvVideoFrame(raster, MediaTime.FromSeconds(3 + (i * 0.04)));
        }

        renderer.Draw(frames[0]);
        renderer.Draw(frames[1]);
        Assert.Equal(0, Fewest(() =>
        {
            for (int i = 2; i < frames.Length; i++)
            {
                renderer.Draw(frames[i]);
            }
        }));
    }

    /// <summary>
    /// The fewest bytes the test thread allocates in three runs of <paramref name="action"/>: the runtime itself can allocate
    /// on the thread now and then (tiering up a method the runs call), which the renderer does not.
    /// </summary>
    internal static long Fewest(Action action)
    {
        long fewest = long.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return fewest;
    }
}
