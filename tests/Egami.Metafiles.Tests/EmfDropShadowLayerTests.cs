using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>A layer with a drop shadow that keeps the size shows the shadow of what lies off the EMF's surface.</summary>
public class EmfDropShadowLayerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatLiesOffTheSurfaceCastsItsShadow(bool inAnotherLayer)
    {
        byte[] file = EmfCanvasTests.Write(c =>
        {
            if (inAnotherLayer)
            {
                c.SaveLayer(new LayerOptions { Opacity = 0.9f });
            }

            c.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(80, 0, 1, Rgba8.Black, new DropShadowOptions { Expand = false }) });
            c.FillRect(new RectF(-60, 40, 40, 40), new SolidPaint(Rgba8.Red));
            c.Restore();
            if (inAnotherLayer)
            {
                c.Restore();
            }
        });

        using Raster<Rgba8> played = EmfCanvasTests.Play(file);
        Rgba8 pixel = played.GetPixel(40, 60);
        Assert.InRange(pixel.A, 220, 255);
        Assert.InRange(pixel.R, 0, 40);
    }
}
