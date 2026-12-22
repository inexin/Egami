using Egami.Colors;
using Egami.Pixels;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

namespace Egami.Video.Drawing.Tests;

/// <summary>Picture subtitles (Blu-ray and DVD) drawn into frames. The fixtures' panels have an opaque border, so what is drawn has the object's rectangle.</summary>
public class PictureSubtitleDrawTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "pictures");

    private static PictureSubtitles Load(string name) => PictureSubtitles.Load(Path.Combine(Folder, name));

    private static MediaTime At(double seconds) => MediaTime.FromSeconds(seconds);

    /// <summary>The rectangle of what was drawn onto a see-through raster.</summary>
    private static Rect Drawn(Raster<Rgba8> raster, int fromRow = 0, int toRow = int.MaxValue)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = fromRow; y < Math.Min(toRow, raster.Height); y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                if (row[x].A != 0)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = y;
                }
            }
        }

        return right < 0 ? default : new Rect(left, top, right - left + 1, bottom - top + 1);
    }

    private static Rect DrawOn(SubtitleRenderer renderer, int width, int height, double seconds)
    {
        using Raster<Rgba8> raster = Raster.Create(width, height, default(Rgba8));
        renderer.Draw(raster, At(seconds));
        return Drawn(raster);
    }

    [Theory]
    [InlineData("pgs-1080p.sup")]
    [InlineData("pgs-sd.sup")]
    [InlineData("dvd-pal.idx")]
    [InlineData("dvd-colcon.idx")]
    public void AFrameOfTheCanvasGetsTheDecodedPictures(string name)
    {
        PictureSubtitles subtitles = Load(name);
        using var renderer = new SubtitleRenderer(subtitles);
        Assert.Same(subtitles, renderer.Pictures);
        Assert.Empty(renderer.Document.Cues);
        for (int i = 0; i < subtitles.Cues.Count; i++)
        {
            using Raster<Rgba8> expected = Raster.Create(subtitles.Canvas.Width, subtitles.Canvas.Height, default(Rgba8));
            foreach (SubtitlePicture picture in subtitles.Decode(i))
            {
                using (picture)
                {
                    for (int y = 0; y < picture.Pixels.Height; y++)
                    {
                        Span<Rgba8> source = picture.Pixels.Row(y);
                        for (int x = 0; x < source.Length; x++)
                        {
                            if (source[x].A != 0)
                            {
                                expected.Row(picture.Position.Y + y)[picture.Position.X + x] = source[x];
                            }
                        }
                    }
                }
            }

            PictureSubtitleCue cue = subtitles.Cues[i];
            using Raster<Rgba8> actual = Raster.Create(subtitles.Canvas.Width, subtitles.Canvas.Height, default(Rgba8));
            renderer.Draw(actual, cue.Start);
            for (int y = 0; y < actual.Height; y++)
            {
                Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"cue {i}, row {y}");
            }
        }
    }

    [Fact]
    public void NothingShowsOutsideACue()
    {
        using var renderer = new SubtitleRenderer(Load("pgs-1080p.sup"));
        Assert.Equal(default, DrawOn(renderer, 1920, 1080, 0.5));
        Assert.Equal(new Rect(760, 900, 400, 60), DrawOn(renderer, 1920, 1080, 1));
        Assert.Equal(new Rect(760, 900, 400, 60), DrawOn(renderer, 1920, 1080, 2.99));
        Assert.Equal(default, DrawOn(renderer, 1920, 1080, 3));
    }

    // The colours FFmpeg's overlay filter gives the same pixel: the video's own matrix, whichever the disc's colours were read with.
    [Theory]
    [InlineData((byte)16, 573, 512, 512, 400, 380, 700)] // The stream's own PQ colours.
    [InlineData((byte)18, 720, 512, 512, 400, 400, 800)] // Its HLG colours, sent in 8 bits.
    public void HdrFramesGetTheColoursTheStreamSendsForThem(byte transfer, int y1, int cb1, int cr1, int y2, int cb2, int cr2)
    {
        using SubtitleRenderer renderer = SubtitleRenderer.FromTrack(Path.Combine(Folder, "dvb-uhd.mkv"));
        using YuvRaster<ushort> raster = YuvRaster.Create(3840, 2160, ChromaFormat.Yuv420, 10, YuvColor.Bt2020Limited);
        raster.Y.Row(216)[156] = 77; // Under the see-through stripe.
        using var frame = new YuvVideoFrame(raster, At(2), color: new ColorCodePoints(9, transfer, 9, false));

        renderer.Draw(frame);

        // The stripes are 16 wide from (100, 200): entries 1, 2, the half see-through 3 and the see-through 0.
        (int, int, int) At420(int x) => (raster.Y.Row(216)[x], raster.U!.Row(108)[x / 2], raster.V!.Row(108)[x / 2]);
        Near((y1, cb1, cr1), At420(108));
        Near((y2, cb2, cr2), At420(124));
        Assert.InRange((int)raster.Y.Row(216)[140], 1, y1);
        Assert.Equal(77, raster.Y.Row(216)[156]);

        static void Near((int Y, int Cb, int Cr) expected, (int Y, int Cb, int Cr) actual)
        {
            Assert.InRange(actual.Y, expected.Y - 1, expected.Y + 1);
            Assert.InRange(actual.Cb, expected.Cb - 1, expected.Cb + 1);
            Assert.InRange(actual.Cr, expected.Cr - 1, expected.Cr + 1);
        }
    }

    [Fact]
    public void SdrFramesKeepTheStandardColoursOfAStreamWithHdrOnes()
    {
        using SubtitleRenderer renderer = SubtitleRenderer.FromTrack(Path.Combine(Folder, "dvb-uhd.mkv"));
        using YuvRaster<byte> raster = YuvRaster.Create(3840, 2160, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        using var frame = new YuvVideoFrame(raster, At(2));

        renderer.Draw(frame);

        Assert.InRange((int)raster.Y.Row(216)[108], 234, 236);
    }

    [Theory]
    [InlineData("pgs-1080p.sup", 1920, 1080, 796, 910, YuvMatrix.Bt709, 77, 94, 230)]
    [InlineData("pgs-1080p.sup", 1920, 1080, 796, 910, YuvMatrix.Bt601, 94, 83, 231)]
    [InlineData("pgs-sd.sup", 720, 576, 196, 490, YuvMatrix.Bt601, 81, 90, 239)]
    [InlineData("pgs-sd.sup", 720, 576, 196, 490, YuvMatrix.Bt709, 62, 102, 239)]
    public void TheColoursGoInTheFramesMatrix(string name, int width, int height, int x, int y, YuvMatrix matrix, int luma, int cb, int cr)
    {
        using var renderer = new SubtitleRenderer(Load(name));
        using YuvRaster<byte> raster = YuvRaster.Create(width, height, ChromaFormat.Yuv420, matrix == YuvMatrix.Bt709 ? YuvColor.Bt709Limited : YuvColor.Bt601Limited);
        using var frame = new YuvVideoFrame(raster, At(1.5));
        renderer.Draw(frame);

        Assert.InRange(raster.Y.Row(y)[x], luma - 1, luma + 1);
        Assert.InRange(raster.U!.Row(y / 2)[x / 2], cb - 1, cb + 1);
        Assert.InRange(raster.V!.Row(y / 2)[x / 2], cr - 1, cr + 1);
    }

    [Theory]
    [InlineData(PictureFit.Inside, 740)]
    [InlineData(PictureFit.Keep, 760)]
    public void ACroppedVideoMovesTheSubtitleBackInside(PictureFit fit, int top)
    {
        // 1920x800 cut from 1920x1080: the canvas is centred, so the subtitle at 900 lands at 760 and reaches 820.
        using var renderer = new SubtitleRenderer(Load("pgs-1080p.sup"), new SubtitleRenderOptions { PictureFit = fit });
        Rect drawn = DrawOn(renderer, 1920, 800, 1.5);
        Assert.Equal((760, top, 400), (drawn.X, drawn.Y, drawn.Width));
        Assert.Equal(Math.Min(60, 800 - top), drawn.Height);
    }

    [Fact]
    public void SqueezeScalesToTheHeightAndInsideKeepsTheShape()
    {
        using var squeeze = new SubtitleRenderer(Load("pgs-1080p.sup"), new SubtitleRenderOptions { PictureFit = PictureFit.Squeeze });
        Rect drawn = DrawOn(squeeze, 1920, 800, 1.5);
        Assert.Equal((760, 667, 400, 44), (drawn.X, drawn.Y, drawn.Width, drawn.Height));

        // Half the size, same shape: everything halves, wherever the fit.
        using var half = new SubtitleRenderer(Load("pgs-1080p.sup"));
        Assert.Equal(new Rect(380, 450, 200, 30), DrawOn(half, 960, 540, 1.5));
        Assert.Equal(new Rect(760, 900, 400, 60), DrawOn(half, 1920, 1080, 1.5)); // The same cue again, at another size.
    }

    [Fact]
    public void ForcedOnlyDrawsTheForcedPictures()
    {
        using var renderer = new SubtitleRenderer(Load("pgs-1080p.sup"), new SubtitleRenderOptions { ForcedOnly = true });
        Assert.Equal(default, DrawOn(renderer, 1920, 1080, 1.5));
        Assert.Equal(new Rect(123, 77, 200, 33), DrawOn(renderer, 1920, 1080, 5));
    }

    [Theory]
    [InlineData("pgs-1080p.mkv", 1.5)]
    [InlineData("dvd-pal.mkv", 1.0)]
    [InlineData("dvb-sd.mkv", 2.0)]
    [InlineData("dvb-hd.ts", 1.0)]
    [InlineData("dvb-uhd.mkv", 2.0)]
    public void FromTrackDrawsPictureTracks(string name, double seconds)
    {
        using SubtitleRenderer renderer = SubtitleRenderer.FromTrack(Path.Combine(Folder, name));
        Assert.NotNull(renderer.Pictures);
        using Raster<Rgba8> raster = Raster.Create(renderer.Pictures.Canvas.Width, renderer.Pictures.Canvas.Height, default(Rgba8));
        renderer.Draw(raster, At(seconds));
        Assert.NotEqual(default, Drawn(raster));
    }

    [Theory]
    [Trait("Category", "Allocation")]
    [InlineData(ChromaFormat.Yuv420)]
    [InlineData(ChromaFormat.Yuv444)]
    public void FramesWithAnUnchangedPictureAllocateNothing(ChromaFormat chroma)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        using var renderer = new SubtitleRenderer(Load("pgs-1080p.sup"));
        using YuvRaster<byte> raster = YuvRaster.Create(1920, 1080, chroma, YuvColor.Bt709Limited);
        var frames = new YuvVideoFrame[40];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = new YuvVideoFrame(raster, At(4 + (i * 0.04)));
        }

        renderer.Draw(frames[0]);
        renderer.Draw(frames[1]);
        Assert.Equal(0, SubtitleAllocationTests.Fewest(() =>
        {
            for (int i = 2; i < frames.Length; i++)
            {
                renderer.Draw(frames[i]);
            }
        }));
    }
}
