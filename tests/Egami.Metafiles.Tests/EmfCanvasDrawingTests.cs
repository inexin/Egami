using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Metafiles.Tests;

/// <summary>What <see cref="EmfCanvas"/> writes plays as the same calls on a raster canvas draw.</summary>
public class EmfCanvasDrawingTests
{
    private const int W = EmfCanvasTests.W, H = EmfCanvasTests.H;

    private static readonly EmfWriteOptions GdiOnly = new() { Kind = MetafileKind.Emf };

    private static void AssertPlaysAs(Action<Canvas> draw, EmfWriteOptions? options = null)
    {
        byte[] file = EmfCanvasTests.Write(draw, options);
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(draw), played = EmfCanvasTests.Play(file);
        (double mean, int max, int over) = EmfCanvasTests.Difference(direct, played);
        Assert.True(mean < 1.5, $"mean {mean:F3}, max {max}, over {over}");
    }

    // Pixels far into a blur's falloff show its width, which a mean difference would hide.
    private static void AssertBlursAs(Action<Canvas> draw)
    {
        byte[] file = EmfCanvasTests.Write(draw);
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(draw), played = EmfCanvasTests.Play(file);
        (double mean, int max, int over) = EmfCanvasTests.Difference(direct, played);
        Assert.True(max < 16, $"mean {mean:F3}, max {max}, over {over}");
    }

    private static void BlurredSquare(Canvas c)
    {
        c.SaveLayer(new LayerOptions { Filter = o => o.Blur(8) });
        c.FillRect(new RectF(50, 30, 60, 40), new Rgba8(0, 0, 0, 255));
        c.Restore();
    }

    [Fact]
    public void ALayersFilterBlursAsWideAsOnARasterCanvas() => AssertBlursAs(BlurredSquare);

    [Fact]
    public void ALayersBackdropFilterBlursAsWideAsOnARasterCanvas() => AssertBlursAs(c =>
    {
        c.FillRect(new RectF(0, 0, 80, H), new Rgba8(0, 0, 0, 255));
        c.SaveLayer(new LayerOptions { Backdrop = o => o.Blur(8) });
        c.Restore();
    });

    [Fact]
    public void AFilteredLayerInsideAnotherLayerImageKeepsItsBlurWidth() => AssertBlursAs(c =>
    {
        c.SaveLayer(new LayerOptions { Opacity = 0.5f });
        BlurredSquare(c);
        c.Restore();
    });

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void ABlendingCallOverAFilteredLayerKeepsItsBlurWidth(long? replaysBeforeBackdrop) => AssertBlursAs(c =>
    {
        if (c is EmfCanvas emf)
        {
            emf.ReplaysBeforeBackdrop = replaysBeforeBackdrop;
        }

        c.Clear(new Rgba8(255, 255, 255, 255));
        BlurredSquare(c);
        c.FillRect(new RectF(30, 20, 100, 60), new SolidPaint(new Rgba8(200, 200, 200, 255)) { BlendMode = BlendMode.Multiply });
    });

    [Fact]
    public void ALayerThatIsNotIsolatedBlendsWithWhatIsBeneathIt()
    {
        AssertPlaysAs(c =>
        {
            c.Clear(new Rgba8(0, 0, 255, 255));
            c.SaveLayer(new LayerOptions { Isolated = false, Opacity = 0.5f });
            c.FillRect(new RectF(20, 20, 80, 60), new SolidPaint(new Rgba8(255, 255, 0, 255)) { BlendMode = BlendMode.Multiply });
            c.Restore();
        });
    }

    [Theory]
    [InlineData(BlendMode.Multiply)]
    [InlineData(BlendMode.DestinationOut)]
    public void TheGdiRecordsOfABlendingCallReplaceWhatIsBeneathThem(BlendMode mode)
    {
        using Raster<Rgba8> half = Raster.Create<Rgba8>(40, 40);
        for (int y = 0; y < 40; y++)
        {
            half.Row(y).Fill(new Rgba8(255, 0, 0, 128));
        }

        byte[] file = EmfCanvasTests.Write(c =>
        {
            c.DrawImage(half, new RectF(20, 20, 40, 40));
            c.FillRect(new RectF(30, 30, 20, 20), new SolidPaint(new Rgba8(128, 128, 128, 255)) { BlendMode = mode });
        });
        using Raster<Rgba8> played = EmfCanvasTests.Play(file, MetafilePlayback.Gdi);

        // Over the white page GDI draws on: the pixels outside the second call keep the image's half red.
        Rgba8 beneath = played.Row(25)[25], inside = played.Row(40)[40];
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(c =>
        {
            c.DrawImage(half, new RectF(20, 20, 40, 40));
            c.FillRect(new RectF(30, 30, 20, 20), new SolidPaint(new Rgba8(128, 128, 128, 255)) { BlendMode = mode });
        });
        Rgba8 want = direct.Row(40)[40];
        static int Over(int channel, int alpha) => ((channel * alpha) + (255 * (255 - alpha))) / 255;
        Assert.InRange(Over(beneath.G, beneath.A), 120, 135);
        Assert.InRange(inside.R - Over(want.R, want.A), -3, 3);
        Assert.InRange(inside.G - Over(want.G, want.A), -3, 3);
    }

    [Fact]
    public void APictureBrushIsEncodedOnce()
    {
        PictureRecorder tile = new(new RectF(0, 0, 16, 16));
        tile.FillOval(new RectF(0, 0, 16, 16), new Rgba8(200, 40, 40, 255));
        PicturePaint paint = new(tile.Finish(), TileMode.Repeat, TileMode.Repeat, new RectF(0, 0, 16, 16));
        using MemoryStream stream = new();
        using EmfCanvas canvas = new(stream, W, H);
        for (int i = 0; i < 50; i++)
        {
            canvas.FillRect(new RectF(i, i, 30, 30), paint);
        }

        Assert.Equal(1, canvas.EncodedTextures);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void AStrokeUnderUnevenScalingIsNotCutOff(float miter)
    {
        AssertPlaysAs(c =>
        {
            c.Scale(100, 1);
            c.StrokeRect(
                new RectF(0.7f, 20, 0.3f, 60),
                new Stroke(0.5f) { MiterLimit = miter },
                new SolidPaint(new Rgba8(20, 40, 200, 255)) { BlendMode = BlendMode.Multiply });
        });
    }

    [Fact]
    public void ADashedHairlineKeepsItsDashesInTheGdiRecords()
    {
        byte[] file = EmfCanvasTests.Write(
            c => c.DrawLine(new Vector2(10, 40.5f), new Vector2(150, 40.5f), new Stroke(0) { Dash = new DashPattern([20, 20], 0) }, new SolidPaint(new Rgba8(0, 0, 0, 255))),
            GdiOnly);
        using Raster<Rgba8> played = EmfCanvasTests.Play(file);
        bool Dark(int x) => Enumerable.Range(38, 5).Any(y => played.Row(y)[x] is { A: > 64, G: < 160 });
        Assert.True(Dark(20));
        Assert.False(Dark(40));
        Assert.True(Dark(60));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImagesAndTextFarFromTheOriginKeepTheirPlaceInTheGdiRecords(bool text)
    {
        // Scaled up 100 times, far from the local origin: the finest GDI units would not fit 32 bits there.
        const float X = 500000, Y = 5000000;
        byte[] file = EmfCanvasTests.Write(
            c =>
            {
                c.SetMatrix(Matrix3x2.CreateTranslation(-X, -Y) * Matrix3x2.CreateScale(100));
                if (text)
                {
                    c.DrawText("H", new Vector2(X + 0.2f, Y + 0.6f), new Font(EmfImageTextTests.Noto, 0.5f), new SolidPaint(new Rgba8(0, 0, 0, 255)));
                }
                else
                {
                    using Raster<Rgba8> image = Raster.Create(4, 4, new Rgba8(0, 0, 0, 255));
                    c.DrawImage(image, new RectF(X, Y, 0.5f, 0.5f));
                }
            },
            GdiOnly with { Text = EmfText.Glyphs });
        // The test's own font, so the text plays on a machine where it is not installed.
        using Raster<Rgba8> played = EmfImageTextTests.Play(file, MetafilePlayback.Auto, EmfCanvasTests.W, EmfCanvasTests.H);
        int dark = 0;
        for (int y = 0; y < 70; y++)
        {
            foreach (Rgba8 p in played.Row(y)[..70])
            {
                dark += p is { A: > 128, G: < 128 } ? 1 : 0;
            }
        }

        Assert.InRange(dark, 100, 70 * 70);
    }

    [Fact]
    public void APathWithVeryLargeCoordinatesIsFilled()
    {
        PathBuilder builder = new();
        for (int i = 0; i < 2; i++)
        {
            builder.MoveTo(new Vector2(-4e19f, -4e19f)).LineTo(new Vector2(4e19f, 4e19f)).LineTo(new Vector2(-4e19f, 4e19f)).Close();
        }

        Path path = builder.ToPath(FillRule.NonZero);
        byte[] file = EmfCanvasTests.Write(c => c.FillPath(path, new SolidPaint(new Rgba8(0, 0, 0, 255))));
        Assert.NotEmpty(file);
    }
}
