using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;
using Egami.Quantization;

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
    public void ARasterShadowLayerKeepsItsClipBoundsAndRejectsLess()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(Size, Size);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        canvas.ClipRect(new RectF(0, 0, 50, 50));
        RectF outer = canvas.DeviceClipBounds;
        canvas.SaveLayer(Shadow(60, 0, 0));
        Assert.Equal(outer, canvas.DeviceClipBounds);
        Assert.Equal(outer, canvas.LocalClipBounds);
        Assert.False(canvas.QuickReject(new RectF(-50, 10, 10, 10)));
        Assert.True(canvas.QuickReject(new RectF(60, 10, 10, 10)));
        canvas.Restore();
        Assert.True(canvas.QuickReject(new RectF(-50, 10, 10, 10)));
    }

    // A recording does not know the scale it will be played at, so nothing is rejected inside the layer.
    [Fact]
    public void ARecordingShadowLayerKeepsItsClipBoundsAndRejectsNothing()
    {
        using PictureRecorder recorder = new(new RectF(0, 0, Size, Size));
        recorder.ClipRect(new RectF(0, 0, 50, 50));
        RectF outer = recorder.DeviceClipBounds;
        recorder.SaveLayer(Shadow(60, 0));
        Assert.Equal(outer, recorder.DeviceClipBounds);
        Assert.False(recorder.QuickReject(new RectF(-5000, 10, 10, 10)));
        recorder.Restore();
        Assert.True(recorder.QuickReject(new RectF(-5000, 10, 10, 10)));
    }

    [Fact]
    public void ARecordingPlayedSmallerKeepsWhatCastsAShadow()
    {
        PictureRecorder recorder = new(new RectF(0, 0, Size, Size));
        recorder.SaveLayer(Shadow(0, 60));
        recorder.DrawText("MMMM", new RectF(0, -110, 200, 40), RedText());
        recorder.Restore();
        Picture picture = recorder.Finish();

        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.Scale(0.5f);
            canvas.DrawPicture(picture);
        });
        Assert.Contains(Enumerable.Range(0, Size), x => Enumerable.Range(0, 30).Any(y => drawn.GetPixel(x, y).R < 160));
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

    public static TheoryData<string, int> PositionedChains() => new()
    {
        { "point light", 16 },
        { "spot light", 16 },
        { "dissolve", 16 },
        { "light after the shadow", 16 },
        { "ordered dither", 0 },
        { "pixelate", 0 },
        { "dissolve within a rectangle", 0 },
    };

    private static Action<RasterOps> Chain(string name)
    {
        static void Cast(RasterOps o) => o.DropShadow(10, 10, 1, Rgba8.Black, new DropShadowOptions { Expand = false });

        static void CastThenLight(RasterOps o)
        {
            Cast(o);
            o.Lighting(new PointLight(new Vector3(40, 30, 25)), LightingModel.Diffuse());
        }

        return name switch
        {
            "point light" => o => Cast(o.Lighting(new PointLight(new Vector3(40, 30, 25)), LightingModel.Diffuse())),
            "spot light" => o => Cast(o.Lighting(new SpotLight(new Vector3(20, 20, 60), new Vector3(60, 60, 0), 4, 40), LightingModel.Diffuse())),
            "dissolve" => o => Cast(o.BlendColor(Rgba8.Blue, BlendMode.Dissolve, 0.5f)),
            "light after the shadow" => CastThenLight,
            "ordered dither" => o => Cast(o.Posterize(3, DitherMode.Ordered)),
            "pixelate" => o => Cast(o.Pixelate(7)),
            _ => o => Cast(o.Within(new Rect(5, 5, 60, 60), s => s.BlendColor(Rgba8.Blue, BlendMode.Dissolve, 0.5f))),
        };
    }

    private static void Shapes(Egami.Drawing.Canvas canvas)
    {
        canvas.FillRect(new RectF(20, 25, 31, 40), new SolidPaint(new Rgba8(200, 120, 40, 255)));
        canvas.FillOval(new RectF(50, 45, 40, 45), new SolidPaint(new Rgba8(0, 0, 255, 128)));
    }

    // Content on a layer the picture's size, with the chain run on it.
    private static Raster<PremulRgba8> Filtered(Action<RasterOps> chain)
    {
        Raster<PremulRgba8> layer = Raster.Create<PremulRgba8>(Size, Size);
        using (RasterCanvas<PremulRgba8> canvas = layer.CreateCanvas())
        {
            Shapes(canvas);
        }

        layer.Apply(chain, TestContext.Current.CancellationToken);
        return layer;
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> drawn, int inset)
    {
        for (int y = inset; y < Size - inset; y++)
        {
            Assert.True(expected.Row(y)[inset..(Size - inset)].SequenceEqual(drawn.Row(y)[inset..(Size - inset)]), $"row {y}");
        }
    }

    [Theory]
    [MemberData(nameof(PositionedChains))]
    public void StepsThatGoByPositionStayWhereTheyWere(string name, int inset)
    {
        using Raster<PremulRgba8> layer = Filtered(Chain(name));
        using Raster<Rgba8> expected = Draw(canvas => canvas.DrawImage(layer, Vector2.Zero));
        using Raster<Rgba8> drawn = Draw(canvas =>
        {
            canvas.SaveLayer(new LayerOptions { Filter = Chain(name) });
            Shapes(canvas);
            canvas.Restore();
        });

        AssertSame(expected, drawn, inset);
    }

    // A layer inside a shadow layer holds more than it would alone; its filter or backdrop draws as before.
    [Theory]
    [InlineData("point light", false, 16)]
    [InlineData("dissolve", false, 16)]
    [InlineData("pixelate", false, 0)]
    [InlineData("point light", true, 16)]
    [InlineData("dissolve", true, 16)]
    [InlineData("pixelate", true, 0)]
    public void ALayerInsideAShadowLayerKeepsItsStepsInPlace(string name, bool backdrop, int inset)
    {
        static void Cast(RasterOps o) => o.DropShadow(10, 10, 1, Rgba8.Black, new DropShadowOptions { Expand = false });
        Action<RasterOps> chain = name switch
        {
            "point light" => o => o.Lighting(new PointLight(new Vector3(40, 30, 25)), LightingModel.Diffuse()),
            "dissolve" => o => o.BlendColor(Rgba8.Blue, BlendMode.Dissolve, 0.5f),
            _ => o => o.Pixelate(7),
        };

        // The same layers without the shadow, on a layer the picture's size, then the shadow run on that.
        Raster<PremulRgba8> layer = Raster.Create<PremulRgba8>(Size, Size);
        using (layer)
        {
            using (RasterCanvas<PremulRgba8> canvas = layer.CreateCanvas())
            {
                Inner(canvas);
            }

            layer.Apply(Cast, TestContext.Current.CancellationToken);
            using Raster<Rgba8> expected = Draw(canvas => canvas.DrawImage(layer, Vector2.Zero));
            using Raster<Rgba8> drawn = Draw(canvas =>
            {
                canvas.SaveLayer(new LayerOptions { Filter = Cast });
                Inner(canvas);
                canvas.Restore();
            });

            AssertSame(expected, drawn, inset);
        }

        void Inner(Egami.Drawing.Canvas canvas)
        {
            if (backdrop)
            {
                Shapes(canvas);
                canvas.SaveLayer(new LayerOptions { Backdrop = chain });
            }
            else
            {
                canvas.SaveLayer(new LayerOptions { Filter = chain });
                Shapes(canvas);
            }

            canvas.Restore();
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
                Assert.False(canvas.QuickReject(new RectF(-250, 40, 10, 10)));
                canvas.DrawBevel(Path.Rect(new RectF(-1000, 20, 2000, 2000)), new Bevel { Width = 20, Height = 20 });
                canvas.Restore();
            },
            context);

        Assert.NotEqual(Rgba8.White, drawn.GetPixel(50, 23));
    }

    // Nothing is culled in a recording's shadow layer, so a shape far larger than the clip is measured over the clip.
    [Theory]
    [InlineData(1e9f)]
    [InlineData(1e30f)]
    public void ARecordedBevelOfAHugeShapeIsMeasuredOverTheClip(float far)
    {
        PictureRecorder recorder = new(new RectF(0, 0, Size, Size));
        recorder.SaveLayer(Shadow(10, 10));
        recorder.DrawBevel(Path.Rect(new RectF(-far, 20, 2 * far, 40)), new Bevel { Width = 10, Height = 10 });
        recorder.Restore();
        Picture picture = recorder.Finish();

        using Raster<Rgba8> drawn = Draw(canvas => canvas.DrawPicture(picture));
        Assert.NotEqual(Rgba8.White, drawn.GetPixel(50, 22));
    }
}
