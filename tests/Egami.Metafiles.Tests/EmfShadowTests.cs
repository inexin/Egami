using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>What is drawn outside the clip of a layer with a drop shadow casts its shadow into it, as on a raster.</summary>
public class EmfShadowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatAsksWhereTheClipIsCastsItsShadowFromOutsideIt(bool bevel)
    {
        byte[] file = EmfCanvasTests.Write(
            canvas =>
            {
                canvas.ClipRect(new RectF(0, 0, 50, 100));
                canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(-80, 0, 0, new Rgba8(0, 0, 0, 255), new DropShadowOptions { Expand = false }) });
                RectF there = new(90, 20, 30, 30);
                if (bevel)
                {
                    canvas.FillBevel(Egami.Drawing.Path.Rect(there), new SolidPaint(new Rgba8(0, 0, 0, 255)), new Bevel());
                }
                else if (!canvas.QuickReject(there))
                {
                    canvas.FillRect(there, new SolidPaint(new Rgba8(0, 0, 0, 255)));
                }

                canvas.Restore();
            },
            w: 160, h: 100);
        using Raster<Rgba8> played = EmfCanvasTests.Play(file, w: 160, h: 100);

        Rgba8 shadow = played.GetPixel(25, 35);
        Assert.True(shadow is { A: 255, R: < 20 }, $"{shadow} where the shadow falls");
        Assert.True(played.GetPixel(105, 35) is { A: 0 } or { R: > 235 }, "drawn outside the clip");
    }
}
