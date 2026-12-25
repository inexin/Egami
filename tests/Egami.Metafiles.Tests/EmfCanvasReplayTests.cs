using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Metafiles.Tests;

/// <summary>What <see cref="EmfCanvas"/> writes for blurs, layers, images that change after the call and large scales.</summary>
public class EmfCanvasReplayTests(ITestOutputHelper output)
{
    private const int W = EmfCanvasTests.W, H = EmfCanvasTests.H;

    private static readonly Rgba8 Red = new(220, 30, 30, 255), Green = new(30, 200, 60, 255), Blue = new(40, 60, 220, 255);

    [Theory]
    [InlineData("shape")]
    [InlineData("image")]
    [InlineData("mask")]
    public void ABlurIsNotCutOffAtTheShapesBounds(string what)
    {
        using Raster<Rgba8> solid = Solid(Red);
        Matches(options: new EmfWriteOptions { FallbackScale = 1 }, draw: c =>
        {
            Paint paint = new SolidPaint(Blue) { Blur = new MaskBlur(8) };
            RectF at = new(60, 40, 40, 30);
            if (what == "shape")
            {
                c.FillRect(at, paint);
            }
            else if (what == "image")
            {
                c.DrawImage(solid, at, paint: paint);
            }
            else
            {
                c.DrawImageMask(solid, at, paint);
            }
        });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void ABlendInAPlainLayerDoesNotSeeWhatIsBeneathTheLayer(float opacity) => Matches(c =>
    {
        c.FillRect(new RectF(10, 10, 100, 80), Red);
        c.SaveLayer(new LayerOptions { Opacity = opacity });
        c.FillRect(new RectF(40, 30, 100, 80), new SolidPaint(Green) { BlendMode = BlendMode.Multiply });
        c.Restore();
    });

    [Theory]
    [InlineData(1f, 0)]
    [InlineData(0.5f, 0)]
    [InlineData(0.5f, 255)]
    public void AClearInALayerClearsTheLayerAlone(float opacity, int alpha) => Matches(c =>
    {
        c.FillRect(new RectF(10, 10, 100, 80), Red);
        c.SaveLayer(new LayerOptions { Opacity = opacity, Bounds = new RectF(30, 20, 100, 80) });
        c.FillRect(new RectF(40, 30, 60, 40), Green);
        c.Clear(new Rgba8(40, 60, 220, (byte)alpha));
        c.FillRect(new RectF(50, 40, 30, 20), Green);
        c.Restore();
    });

    [Theory]
    [InlineData("layer")]
    [InlineData("replay")]
    [InlineData("disposed")]
    [InlineData("paint")]
    public void AnImageIsKeptAsItWasAtTheCall(string how)
    {
        static void Draw(Canvas c, string how, bool change)
        {
            Raster<Rgba8> image = Solid(Red);
            if (how == "layer")
            {
                c.SaveLayer(0.5f);
            }

            if (how == "paint")
            {
                c.FillRect(new RectF(20, 20, 60, 40), new ImagePaint(image, TileMode.Repeat, TileMode.Repeat));
            }
            else
            {
                c.DrawImage(image, new RectF(20, 20, 60, 40));
            }

            if (change)
            {
                image.Row(0).Fill(Green);
                for (int y = 1; y < image.Height; y++)
                {
                    image.Row(y).Fill(Green);
                }

                if (how == "disposed")
                {
                    image.Dispose();
                }
            }

            if (how == "layer")
            {
                c.Restore();
            }
            else
            {
                // A blend with what is beneath replays the calls before it.
                c.FillRect(new RectF(40, 30, 60, 40), new SolidPaint(Blue) { BlendMode = BlendMode.Multiply });
            }
        }

        Assert.Equal(EmfCanvasTests.Write(c => Draw(c, how, change: false)), EmfCanvasTests.Write(c => Draw(c, how, change: true)));
    }

    [Theory]
    [InlineData(MetafilePlayback.Gdi)]
    [InlineData(MetafilePlayback.Auto)]
    public void CoordinatesStayExactUnderALargeScale(MetafilePlayback playback) => Matches(
        c =>
        {
            c.Scale(1000);
            Path triangle = new PathBuilder().MoveTo(0.0213f, 0.0177f).LineTo(0.1388f, 0.0329f).LineTo(0.0711f, 0.1043f).Close().ToPath();
            c.FillPath(triangle, Blue);
        },
        playback);

    [Fact]
    public void OverlappingFiguresAreSimplifiedToTheDevicesPrecision() => Matches(c =>
    {
        c.Scale(1000);
        Path circles = new PathBuilder().AddCircle(new Vector2(0.06f, 0.06f), 0.045f).AddCircle(new Vector2(0.095f, 0.06f), 0.045f).ToPath();
        c.FillPath(circles, Blue);
    });

    private static Raster<Rgba8> Solid(Rgba8 color)
    {
        Raster<Rgba8> r = Raster.Create<Rgba8>(8, 8);
        for (int y = 0; y < r.Height; y++)
        {
            r.Row(y).Fill(color);
        }

        return r;
    }

    private void Matches(Action<Canvas> draw, MetafilePlayback playback = MetafilePlayback.Auto, EmfWriteOptions? options = null)
    {
        using Raster<Rgba8> expected = EmfCanvasTests.Direct(draw);
        using Raster<Rgba8> played = EmfCanvasTests.Play(EmfCanvasTests.Write(draw, options), playback);
        Near(expected, played, playback == MetafilePlayback.Gdi ? 400 : 40);
    }

    private void Near(Raster<Rgba8> expected, Raster<Rgba8> played, int edges = 40)
    {
        // Over white: the color of a nearly clear pixel says nothing.
        OverWhite(expected);
        OverWhite(played);
        (double mean, int max, int over) = EmfCanvasTests.Difference(expected, played);
        output.WriteLine($"mean {mean:F3}, max {max}, {over} of {W * H} pixels off by more than 32");
        Assert.True(mean < 1 && over < edges, $"mean {mean:F3}, max {max}, {over} pixels off by more than 32");
    }

    private static void OverWhite(Raster<Rgba8> r)
    {
        for (int y = 0; y < r.Height; y++)
        {
            foreach (ref Rgba8 p in r.Row(y))
            {
                p = new Rgba8(Over(p.R, p.A), Over(p.G, p.A), Over(p.B, p.A), 255);
            }
        }

        static byte Over(int c, int a) => (byte)(((c * a) + (255 * (255 - a)) + 127) / 255);
    }
}
