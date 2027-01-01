using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>
/// A layer whose filter casts a drop shadow that keeps the size holds what casts the shadow, off the picture and outside the clip
/// too, on every canvas.
/// </summary>
public class DropShadowLayerTests
{
    private const int Size = 100;

    private static readonly SolidPaint Red = new(Rgba8.Red);

    private static LayerOptions Shadow(float dx, float dy, float sigma = 1, BlurMethod method = BlurMethod.Fast)
        => new() { Filter = o => o.DropShadow(dx, dy, sigma, Rgba8.Black, new DropShadowOptions { Expand = false, Method = method }) };

    private static Raster<Rgba8> Draw(Action<Egami.Drawing.Canvas> draw, EgamiContext? context = null)
    {
        Raster<Rgba8> raster = Raster.Create(Size, Size, Rgba8.White, context);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        draw(canvas);
        return raster;
    }

    // A 40 by 40 square in a shadow layer: where it is, how far its shadow falls, and a pixel the shadow covers.
    public static TheoryData<float, float, float, float, int, int> Sides() => new()
    {
        { -50, 30, 60, 0, 30, 50 },
        { 110, 30, -60, 0, 70, 50 },
        { 30, -50, 0, 60, 50, 30 },
        { 30, 110, 0, -60, 50, 70 },
        { -50, -50, 60.5f, 60.25f, 30, 30 },
        { 110, 110, -60.5f, -60.25f, 70, 70 },
    };

    [Theory]
    [MemberData(nameof(Sides))]
    public void WhatLiesOffThePictureCastsItsShadow(float x, float y, float dx, float dy, int atX, int atY)
    {
        foreach (BlurMethod method in new[] { BlurMethod.Fast, BlurMethod.Exact })
        {
            using Raster<Rgba8> drawn = Draw(canvas =>
            {
                canvas.SaveLayer(Shadow(dx, dy, 2, method));
                canvas.FillRect(new RectF(x, y, 40, 40), Red);
                canvas.Restore();
            });

            Assert.InRange(drawn.GetPixel(atX, atY).R, 0, 10);
        }
    }

    private static ParagraphStyle RedText()
    {
        FontCollection fonts = new();
        fonts.Add(TextTests.Noto.Value);
        return new ParagraphStyle { DefaultStyle = new TextStyle { FontFamilies = [.. fonts.Families], Size = 30, Color = Rgba8.Red } };
    }

    [Fact]
    public void ClipBoundsCoverWhatTheLayerReads()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(Size, Size);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        canvas.ClipRect(new RectF(0, 0, 50, 50));
        RectF outer = canvas.DeviceClipBounds;
        canvas.SaveLayer(Shadow(60, 0, 0));
        Assert.Equal(new RectF(-60, 0, 110, 50), canvas.DeviceClipBounds);
        Assert.False(canvas.QuickReject(new RectF(-50, 10, 10, 10)));
        Assert.True(canvas.QuickReject(new RectF(60, 10, 10, 10)));
        canvas.Restore();
        Assert.Equal(outer, canvas.DeviceClipBounds);
    }

    [Fact]
    public void ALayerWithoutSuchAShadowKeepsItsClipBounds()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(Size, Size);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        canvas.ClipRect(new RectF(0, 0, 50, 50));
        foreach (Action<RasterOps>? filter in new Action<RasterOps>?[] { null, o => o.Blur(4), o => o.Offset(60, 0, EdgeMode.Transparent) })
        {
            canvas.SaveLayer(new LayerOptions { Filter = filter });
            Assert.Equal(new RectF(0, 0, 50, 50), canvas.DeviceClipBounds);
            canvas.Restore();
        }
    }

    [Fact]
    public void WhatLiesOutsideTheClipCastsItsShadow()
    {
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.ClipRect(new RectF(0, 0, 50, 100));
            canvas.SaveLayer(Shadow(-60, 0));
            canvas.FillRect(new RectF(60, 30, 40, 40), Red);
            canvas.Restore();
        });

        Assert.InRange(drawn.GetPixel(20, 50).R, 0, 10);
        Assert.Equal(Rgba8.White, drawn.GetPixel(70, 50));
    }

    [Fact]
    public void TextLinesOffThePictureCastTheirShadow()
    {
        ParagraphStyle style = RedText();
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(0, 60));
            canvas.DrawText("MMMM", new RectF(0, -55, 100, 40), style);
            canvas.Restore();
        });

        Assert.Contains(Enumerable.Range(0, Size), x => Enumerable.Range(0, 45).Any(y => drawn.GetPixel(x, y).R < 60));
    }

    [Fact]
    public void SpritesOffThePictureCastTheirShadow()
    {
        using Raster<Rgba8> sprite = Raster.Create(40, 40, Rgba8.Red);
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(60, 0));
            canvas.DrawAtlas(sprite, [new SpriteTransform(1, 0, -50, 30)], [new RectF(0, 0, 40, 40)], cull: new RectF(-50, 30, 40, 40));
            canvas.Restore();
        });

        Assert.InRange(drawn.GetPixel(30, 50).R, 0, 10);
    }

    [Fact]
    public void ABevelOffThePictureCastsItsShadow()
    {
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(60, 0));
            canvas.DrawBevel(Path.Rect(new RectF(-50, 30, 40, 40)), new Bevel { Width = 10, Height = 10 });
            canvas.Restore();
        });

        Assert.NotEqual(Rgba8.White, drawn.GetPixel(13, 50));
    }

    [Fact]
    public void AColorGlyphOffThePictureCastsItsShadow()
    {
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(0, 0, 1000, 800)], chars: "A", transforms: 1);
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(60, 0));
            canvas.DrawText("C", new Vector2(-50, 70), new Font(face, 40), Red);
            canvas.Restore();
        });

        Assert.InRange(drawn.GetPixel(30, 50).R, 0, 10);
    }

    [Fact]
    public void NestedLayersCastTheShadowOfWhatLiesOffThePicture()
    {
        LayerOptions[] wrappers =
        [
            new() { Opacity = 0.999f },
            new() { Knockout = true },
            new() { Isolated = false },
            new() { Isolated = false, BlendMode = BlendMode.Multiply },
            new() { Filter = o => o.Blur(1) },
        ];
        foreach (LayerOptions wrapper in wrappers)
        {
            // A knockout group keeps of a layer inside it only what that layer's shapes cover, a shadow's included.
            foreach (bool shadowOutside in wrapper.Knockout ? new[] { true } : [true, false])
            {
                using Raster<Rgba8> drawn = Draw(canvas =>
                {
                    canvas.SaveLayer(shadowOutside ? Shadow(60, 0) : wrapper);
                    canvas.SaveLayer(shadowOutside ? wrapper : Shadow(60, 0));
                    canvas.FillRect(new RectF(-50, 30, 40, 40), Red);
                    canvas.Restore();
                    canvas.Restore();
                });

                Assert.True(drawn.GetPixel(30, 50).R <= 10, $"{wrapper}, shadow outside {shadowOutside}: {drawn.GetPixel(30, 50)}");
            }
        }
    }

    [Fact]
    public void LayerBoundsThatReachPastThePictureKeepWhatTheyHold()
    {
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(60, 0) with { Bounds = new RectF(-100, 0, 200, 100) });
            canvas.FillRect(new RectF(-50, 30, 40, 40), Red);
            canvas.Restore();
        });

        Assert.InRange(drawn.GetPixel(30, 50).R, 0, 10);

        using Raster<Rgba8> cut = Draw(canvas =>
        {
            canvas.SaveLayer(Shadow(60, 0) with { Bounds = new RectF(0, 0, 100, 100) });
            canvas.FillRect(new RectF(-50, 30, 40, 40), Red);
            canvas.Restore();
        });

        Assert.Equal(Rgba8.White, cut.GetPixel(30, 50));
    }

    [Fact]
    public void ARecordingKeepsWhatCastsAShadowOffItsSurface()
    {
        ParagraphStyle style = RedText();
        PictureRecorder recorder = new(new RectF(0, 0, Size, Size));
        recorder.SaveLayer(Shadow(0, 60));
        recorder.DrawText("MMMM", new RectF(0, -55, 100, 40), style);
        recorder.Restore();
        Picture picture = recorder.Finish();

        using Raster<Rgba8> drawn = Draw(canvas => canvas.DrawPicture(picture));
        Assert.Contains(Enumerable.Range(0, Size), x => Enumerable.Range(0, 45).Any(y => drawn.GetPixel(x, y).R < 60));
    }

    [Fact]
    public void AnInkCanvasStillTakesNoDropShadow()
    {
        using InkRaster plates = new(Egami.Colors.InkSet.FromProfile(Egami.Colors.ColorProfile.Fogra39), Size, Size);
        using InkCanvas canvas = new(plates);
        canvas.SaveLayer(Shadow(60, 0));
        canvas.FillRect(new RectF(-50, 30, 40, 40), Red);
        Assert.Throws<NotSupportedException>(canvas.Restore);
    }

    // What lies inside the picture gives the pixels of the filter run on a layer the picture's size.
    [Theory]
    [InlineData(20, 10, 2, BlurMethod.Fast)]
    [InlineData(-20.5f, -10.25f, 3, BlurMethod.Exact)]
    [InlineData(70, -70, 12, BlurMethod.Fast)]
    [InlineData(0, 0, 0, BlurMethod.Fast)]
    public void WhatLiesInsideThePictureDrawsAsAFilteredLayerOfItsSize(float dx, float dy, float sigma, BlurMethod method)
    {
        LayerOptions options = Shadow(dx, dy, sigma, method);
        static void Content(Egami.Drawing.Canvas canvas)
        {
            canvas.FillRect(new RectF(0, 0, 30.5f, 40), Red);
            canvas.FillOval(new RectF(60, 55, 40, 45), new SolidPaint(new Rgba8(0, 0, 255, 128)));
        }

        using Raster<PremulRgba8> layer = Raster.Create<PremulRgba8>(Size, Size);
        using (RasterCanvas<PremulRgba8> canvas = layer.CreateCanvas())
        {
            Content(canvas);
        }

        layer.Apply(options.Filter!, TestContext.Current.CancellationToken);
        using Raster<Rgba8> expected = Draw(canvas => canvas.DrawImage(layer, Vector2.Zero));
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(options);
            Content(canvas);
            canvas.Restore();
        });

        for (int y = 0; y < Size; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(drawn.Row(y)), $"row {y}");
        }
    }

    // Past four canvases' pixels, or 4M on a small canvas, a layer is not grown; layers nested in it do not add up.
    [Theory]
    [InlineData(2500, 2500, false)]
    [InlineData(-2500, -2500, false)]
    [InlineData(10000, 0, true)]
    public void ALargeOffsetHoldsABoundedLayer(float dx, float dy, bool grows)
    {
        using Raster<Rgba8> raster = Raster.Create(Size, Size, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        for (int i = 0; i < 2; i++)
        {
            canvas.SaveLayer(Shadow(dx, dy, 3));
            Assert.InRange((long)canvas.TargetArea.Width * canvas.TargetArea.Height, Size * Size, 4L << 20);
            Assert.Equal(grows, canvas.TargetArea.Width > Size);
        }

        canvas.SaveLayer(Shadow(dx, dy, 3));
        Assert.InRange((long)canvas.TargetArea.Width * canvas.TargetArea.Height, Size * Size, 4L << 20);
        canvas.FillRect(new RectF(10, 10, 40, 40), Red);
    }

    [Fact]
    public void AShadowTooLargeForTheLimitsDrawsWithoutWhatLiesOffThePicture()
    {
        foreach ((long limit, Rgba8 expected) in new[] { (100_000_000L, Rgba8.Black), (3_000_000L, Rgba8.White) })
        {
            EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = limit } };
            using Raster<Rgba8> drawn = Draw(
                canvas =>
                {
                    canvas.SaveLayer(Shadow(200, 200));
                    canvas.SaveLayer(new LayerOptions { Filter = o => o.Blur(1) });
                    canvas.FillRect(new RectF(-150, -150, 40, 40), Red);
                    canvas.FillRect(new RectF(10, 10, 40, 40), Red);
                    canvas.Restore();
                    canvas.Restore();
                },
                context);

            Assert.Equal(Rgba8.Red, drawn.GetPixel(30, 30));
            Assert.Equal(expected, drawn.GetPixel(70, 70));
        }
    }

    [Fact]
    public void ABevelTooLargeForTheGrownClipIsMeasuredOverTheClip()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxPixels = 55_000 } };
        using Raster<Rgba8> drawn = Draw(
            canvas =>
            {
                canvas.SaveLayer(Shadow(300, 0, 3));
                Assert.True(canvas.DeviceClipBounds.Width > 400);
                canvas.DrawBevel(Path.Rect(new RectF(-1000, 20, 2000, 2000)), new Bevel { Width = 20, Height = 20 });
                canvas.Restore();
            },
            context);

        Assert.NotEqual(Rgba8.White, drawn.GetPixel(50, 23));
    }
}
