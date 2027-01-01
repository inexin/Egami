using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>A layer whose filter casts a drop shadow that keeps the size holds what casts it.</summary>
public class ShadowLayerTests
{
    private static readonly Rgba8 White = new(255, 255, 255, 255), Black = new(0, 0, 0, 255);

    [Theory]
    [InlineData(-50, 30, 60, 0)]
    [InlineData(30, -50, 0, 60)]
    [InlineData(110, 40, -60, 0)]
    [InlineData(-45.5f, 130, 60.25f, -70)]
    public void WhatLiesOutsideThePictureCastsItsShadowIntoIt(float x, float y, float dx, float dy)
    {
        using Raster<Rgba8> small = Draw(100, 0, null);
        using Raster<Rgba8> clipped = Draw(100, 0, new RectF(0, 0, 90, 90));

        // The same drawing in the middle of a picture that holds all of it.
        using Raster<Rgba8> whole = Draw(500, 200, null);

        Assert.True(small.GetPixel(Inside(x + dx + 20), Inside(y + dy + 20)).R < 100, "no shadow");
        for (int py = 0; py < 100; py++)
        {
            for (int px = 0; px < 100; px++)
            {
                Rgba8 expected = whole.GetPixel(px + 200, py + 200);
                Assert.Equal(expected, small.GetPixel(px, py));
                if (px < 90 && py < 90)
                {
                    Assert.Equal(expected, clipped.GetPixel(px, py));
                }
            }
        }

        static int Inside(float at) => Math.Clamp((int)at, 5, 85);

        Raster<Rgba8> Draw(int size, float margin, RectF? clip)
        {
            Raster<Rgba8> image = Raster.Create(size, size, White);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            if (clip is RectF c)
            {
                canvas.ClipRect(c);
            }

            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(dx, dy, 2, Black, new DropShadowOptions { Expand = false }) });
            canvas.FillRect(new RectF(x + margin, y + margin, 40, 40), new SolidPaint(new Rgba8(255, 0, 0, 255)));
            canvas.Restore();
            return image;
        }
    }

    [Theory]
    [InlineData("text", false)]
    [InlineData("text", true)]
    [InlineData("bevel", false)]
    [InlineData("bevel", true)]
    [InlineData("atlas", false)]
    [InlineData("atlas", true)]
    [InlineData("asked", false)]
    [InlineData("asked", true)]
    public void WhatAsksWhereTheClipIsCastsItsShadowFromOutsideIt(string drawn, bool recorded)
    {
        FontCollection fonts = new();
        fonts.Add(Typeface.FromFile(TextTests.FontPath("derived/Twemoji-COLRv0-subset.ttf")));
        TextLayout layout = Paragraph.Create("\U0001F600", new ParagraphStyle { DefaultStyle = new() { FontFamilies = [fonts.Families[0]], Size = 30 } }).Layout(60);

        // A picture keeps the sprite by reference.
        using Raster<Rgba8> sprite = Raster.Create(30, 30, Black);
        using Raster<Rgba8> clipped = Draw(new RectF(0, 0, 50, 100));
        using Raster<Rgba8> whole = Draw(new RectF(0, 0, 160, 100));

        bool shadow = false;
        for (int py = 0; py < 100; py++)
        {
            for (int px = 0; px < 50; px++)
            {
                Assert.Equal(whole.GetPixel(px, py), clipped.GetPixel(px, py));
                shadow |= clipped.GetPixel(px, py) != White;
            }
        }

        Assert.True(shadow, "no shadow");

        Raster<Rgba8> Draw(RectF clip)
        {
            Raster<Rgba8> image = Raster.Create(160, 100, White);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            if (!recorded)
            {
                Layer(canvas, clip);
                return image;
            }

            PictureRecorder recorder = new(new RectF(0, 0, 160, 100));
            Layer(recorder, clip);
            recorder.Finish().Playback(canvas);
            return image;
        }

        // Everything is drawn right of the narrow clip, and its shadow falls 80 to the left.
        void Layer(Egami.Drawing.Canvas canvas, RectF clip)
        {
            canvas.ClipRect(clip);
            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(-80, 0, 0, Black, new DropShadowOptions { Expand = false }) });
            switch (drawn)
            {
                case "text":
                    canvas.DrawTextLayout(layout, new Vector2(90, 20));
                    break;
                case "bevel":
                    canvas.DrawBevel(Path.Rect(new RectF(90, 20, 30, 30)), new Bevel());
                    break;
                case "atlas":
                    canvas.DrawAtlas(sprite, [new SpriteTransform(1, 0, 90, 20)], [new RectF(0, 0, 30, 30)], cull: new RectF(90, 20, 30, 30));

                    break;
                default:
                    RectF there = new(90, 20, 30, 30);
                    if (!canvas.QuickReject(there))
                    {
                        canvas.FillRect(there, new SolidPaint(Black));
                    }

                    break;
            }

            canvas.Restore();
        }
    }

    [Theory]
    [InlineData(10_000, 0, true)]
    [InlineData(10_000, 150, false)]
    public void AShadowFromTooFarOffToHoldIsLeftOut(float dx, float dy, bool shown)
    {
        using Raster<Rgba8> image = Raster.Create(100, 100, White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(dx, dy, 0, Black, new DropShadowOptions { Expand = false }) });
            canvas.FillRect(new RectF(30 - dx, 30 - dy, 40, 40), new SolidPaint(Black));
            canvas.Restore();
        }

        Assert.Equal(shown ? Black : White, image.GetPixel(50, 50));
    }

    [Fact]
    public void AShadowTooFarForTheMemoryLimitLeavesTheLayerAsLargeAsThePicture()
    {
        // The limit holds the filter on a layer the size of the picture, not on one grown by the shadow's offset.
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 2_500_000 } };
        using Raster<Rgba8> image = Raster.Create(200, 200, White, context);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(200, 200, 0, Black, new DropShadowOptions { Expand = false }) });
            canvas.FillRect(new RectF(80, 80, 40, 40), new SolidPaint(Black));
            canvas.Restore();
        }

        Assert.Equal(Black, image.GetPixel(100, 100));
    }

    [Fact]
    public void AShadowTooFarUnderBoundsLargerThanThePictureLeavesTheLayerAsLargeAsThePicture()
    {
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 10_000_000 } };
        using Raster<Rgba8> image = Raster.Create(200, 200, White, context);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.SaveLayer(new LayerOptions { Bounds = new RectF(-3000, 0, 3200, 200), Filter = o => o.DropShadow(3000, 0, 0, Black, new DropShadowOptions { Expand = false }) });
            Assert.Equal(new RectF(0, 0, 200, 200), canvas.DeviceClipBounds);
            canvas.FillRect(new RectF(80, 80, 40, 40), new SolidPaint(Black));
            canvas.Restore();
        }

        Assert.Equal(Black, image.GetPixel(100, 100));
    }

    [Fact]
    public void ShadowLayersInsideOneAnotherAreMeasuredAgainstThePicture()
    {
        using Raster<Rgba8> image = Raster.Create(100, 100, White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            // The outer layer holds what lies far to the left; growing it as far down again would be too much.
            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(10_000, 0, 0, Black, new DropShadowOptions { Expand = false }) });
            canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(0, -500, 0, Black, new DropShadowOptions { Expand = false }) });
            canvas.FillRect(new RectF(30, 530, 40, 40), new SolidPaint(Black));
            canvas.Restore();
            canvas.Restore();
        }

        Assert.Equal(White, image.GetPixel(50, 50));
    }

    [Fact]
    public void AShadowThatKeepsTheSizeReachesItsOffsetAndBlur()
    {
        DropShadowOptions keep = new() { Expand = false, Method = BlurMethod.Exact };
        OperationReach blur = RasterOps.Reach(ops => ops.Blur(4))!.Value;

        Assert.Equal(new OperationReach(11, 3), RasterOps.Reach(ops => ops.DropShadow(-10.5f, 3, 0, Black, keep)));
        OperationReach? soft = RasterOps.Reach(ops => ops.DropShadow(10, 0, 4, Black, keep));
        Assert.InRange(soft!.Value.X, 10 + 9, 10 + blur.X + 4);
        Assert.Null(RasterOps.Reach(ops => ops.DropShadow(10, 0, 4, Black)));
    }
}
