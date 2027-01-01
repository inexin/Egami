using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>What is drawn outside the clip of a layer with a drop shadow casts its shadow into it, as on a raster.</summary>
public class SvgCanvasShadowTests
{
    [Theory]
    [InlineData("asked")]
    [InlineData("text")]
    [InlineData("bevel")]
    public void WhatAsksWhereTheClipIsCastsItsShadowFromOutsideIt(string drawn)
    {
        FontCollection fonts = new();
        fonts.Add(Typeface.FromFile(SvgCanvasTests.FontPath("NotoSans-Regular.ttf")));
        TextLayout layout = Paragraph.Create("\u2588\u2588", new ParagraphStyle { DefaultStyle = new() { FontFamilies = [fonts.Families[0]], Size = 30 } }).Layout(60);

        (_, SvgDocument document) = SvgCanvasTests.Write(
            canvas =>
            {
                canvas.ClipRect(new RectF(0, 0, 50, 100));
                canvas.SaveLayer(new LayerOptions { Filter = o => o.DropShadow(-80, 0, 0, new Rgba8(0, 0, 0, 255), new DropShadowOptions { Expand = false }) });
                RectF there = new(90, 20, 30, 30);
                if (drawn == "text")
                {
                    canvas.DrawTextLayout(layout, new Vector2(100, 20));
                }
                else if (drawn == "bevel")
                {
                    canvas.FillBevel(Egami.Drawing.Path.Rect(there), new SolidPaint(new Rgba8(0, 0, 0, 255)), new Bevel());
                }
                else if (!canvas.QuickReject(there))
                {
                    canvas.FillRect(there, new SolidPaint(new Rgba8(0, 0, 0, 255)));
                }

                canvas.Restore();
            },
            new SvgWriteOptions(), 160, 100, $"Shadow-{drawn}");
        using Raster<Rgba8> read = document.Rasterize<Rgba8>();

        int shaded = 0;
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 160; x++)
            {
                Rgba8 pixel = read.GetPixel(x, y);
                Assert.True(x < 50 || pixel.A == 0, $"{pixel} at {x},{y}, outside the clip");
                shaded += pixel.A > 200 ? 1 : 0;
            }
        }

        Assert.True(shaded > 50, $"{shaded} pixels in shadow");
    }
}
