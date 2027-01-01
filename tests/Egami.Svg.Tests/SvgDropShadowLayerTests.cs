using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>A layer with a drop shadow that keeps the size shows the shadow of what lies off the SVG's surface.</summary>
public class SvgDropShadowLayerTests
{
    [Fact]
    public void WhatLiesOffTheSurfaceCastsItsShadow()
    {
        (_, SvgDocument doc) = SvgCanvasTests.Write(c =>
        {
            c.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(60, 0, 1, Rgba8.Black, new DropShadowOptions { Expand = false }) });
            c.FillRect(new RectF(-50, 20, 40, 40), new SolidPaint(Rgba8.Red));
            c.Restore();
        });

        SvgElement image = Assert.Single(SvgCanvasTests.Elements(doc, "image"));
        using Raster raster = SvgCanvasTests.DecodeHref(image);
        using Raster<Rgba8> pixels = raster.As<Rgba8>();
        Assert.Equal(100, pixels.Width);
        Assert.InRange(pixels.GetPixel(30, 40).A, 240, 255);
        Assert.Equal(0, pixels.GetPixel(80, 40).A);
    }

    // The offset is in the image's pixels, so at half scale it reaches twice as far in the drawing.
    [Fact]
    public void AnImageMadeSmallerKeepsWhatCastsAShadow()
    {
        using Raster<Rgba8> sprite = Raster.Create(40, 20, Rgba8.Red);
        (_, SvgDocument doc) = SvgCanvasTests.Write(
            c =>
            {
                c.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(0, 60, 0, Rgba8.Black, new DropShadowOptions { Expand = false }) });
                c.DrawAtlas(sprite, [new SpriteTransform(1, 0, 20, -100)], [new RectF(0, 0, 40, 20)], cull: new RectF(20, -100, 40, 20));
                c.Restore();
            },
            new SvgWriteOptions { FallbackScale = 0.5f });

        SvgElement image = Assert.Single(SvgCanvasTests.Elements(doc, "image"));
        using Raster raster = SvgCanvasTests.DecodeHref(image);
        using Raster<Rgba8> pixels = raster.As<Rgba8>();
        Assert.Equal(50, pixels.Width);
        Assert.InRange(pixels.GetPixel(20, 15).A, 240, 255);
    }
}
