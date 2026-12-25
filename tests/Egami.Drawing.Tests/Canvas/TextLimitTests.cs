using System.Numerics;

using Egami.Drawing.Rasterization;
using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Text from fonts and settings at their extremes draws, within bounded memory.</summary>
public class TextLimitTests
{
    private static Typeface Noto => TextTests.Noto.Value;

    [Theory]
    [InlineData(0, 1)]
    [InlineData(8, 32767)]
    [InlineData(10, 32767)]
    public void ColorGlyphsUnderHugeTransformsDraw(int transforms, int scale)
    {
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(100, 0, 900, 800)], "A", transforms, scale);
        using Raster<Rgba8> image = Raster.Create(32, 32, new Rgba8(255, 255, 255, 255));
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText("C", new Vector2(4, 24), new Font(face, 20), new SolidPaint(Rgba8.Black));
        }

        if (transforms == 0)
        {
            Assert.Equal(new Rgba8(255, 0, 0, 255), image.GetPixel(12, 16));
        }
    }

    [Theory]
    [InlineData(FontEdging.Antialias)]
    [InlineData(FontEdging.Alias)]
    [InlineData(FontEdging.Lcd)]
    public void AGlyphTooBigForAMaskFillsAsAPath(FontEdging edging)
    {
        // Sixteen units per em: at 32 pixels the glyph is 64000 pixels on a side.
        Typeface face = SyntheticFont.Build(16, [SyntheticFont.Box(-16000, -16000, 16000, 16000)]);
        using Raster<Rgba8> image = Raster.Create(32, 32, new Rgba8(255, 255, 255, 255));
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas(new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal }))
        {
            var font = new Font(face, 32) { Edging = edging, Hinting = FontHinting.None };
            canvas.DrawText("AA", new Vector2(16, 16), font, new SolidPaint(Rgba8.Black));
            canvas.DrawText("AA", new Vector2(16, 16), font, new SolidPaint(Rgba8.Black));
        }

        Assert.Equal(Rgba8.Black, image.GetPixel(5, 5));
        Assert.Equal(Rgba8.Black, image.GetPixel(28, 28));
    }

    [Theory]
    [InlineData(FontEdging.Lcd, 1f)]
    [InlineData(FontEdging.Lcd, 1.8f)]
    [InlineData(FontEdging.Antialias, 1.8f)]
    public void TextOnATransparentCanvasKeepsItsColor(FontEdging edging, float gamma)
    {
        var ink = new Rgba8(200, 60, 20, 255);
        var options = new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal, TextGamma = gamma };
        using Raster<Rgba8> image = Raster.Create(80, 24, default(Rgba8));
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas(options))
        {
            canvas.DrawText("Wavy", new Vector2(4, 18), new Font(Noto, 16) { Edging = edging }, new SolidPaint(ink));
        }

        int partial = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Rgba8 p = image.GetPixel(x, y);
                if (p.A == 0)
                {
                    continue;
                }

                partial += p.A < 255 ? 1 : 0;
                Assert.InRange(p.R, ink.R - 1, ink.R + 1);
                Assert.InRange(p.G, ink.G - 1, ink.G + 1);
                Assert.InRange(p.B, ink.B - 1, ink.B + 1);
            }
        }

        Assert.True(partial > 10);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.25f)]
    [InlineData(0.5f)]
    public void GdiLcdCoverageStaysFullAtEveryLevel(float level)
    {
        var builder = new PathBuilder();
        builder.AddRect(new RectF(0, 0, 8, 4));
        var style = new GlyphStyle(FontEdging.Lcd, false, FontSynthesis.None, PixelGeometry.RgbHorizontal)
        {
            Look = new LcdLook(LcdFilter.Gdi, LcdSampling.Gdi, level),
        };

        GlyphMask mask = Lcd.Render(builder.ToPath(), 0.01f, style, new CoverageRasterizer(EgamiContext.Default.Memory, 1));

        int middle = ((2 - mask.Bounds.Y) * mask.Bounds.Width) + (4 - mask.Bounds.X);
        Assert.Equal(255, mask.Coverage[middle * 3]);
        Assert.Equal(255, mask.Coverage[(middle * 3) + 1]);
        Assert.Equal(255, mask.Coverage[(middle * 3) + 2]);
    }

    [Fact]
    public void AnOutlineOfVeryManyBarsHintsByTheZonesAlone()
    {
        // Far more horizontal edges than a letterform has: they are not paired into stems.
        (short X, short Y)[][] contours = [SyntheticFont.Box(0, 0, 50, 700), .. Enumerable.Range(0, 600).Select(i => SyntheticFont.Box(100, 200 + i % 300, 600, 250 + i % 300))];
        Typeface face = SyntheticFont.Build(1000, contours, "xHo");
        float sy = 13 / 1000f;
        HintMap plain = HintMap.For(face, sy)!, glyph = HintMap.ForGlyph(face, sy, 1)!;

        for (int y = 0; y <= 700; y += 10)
        {
            Assert.Equal(plain.Map(y), glyph.Map(y));
        }
    }

    [Fact]
    public void TextOnAPathKeepsMarkOffsets()
    {
        var font = new Font(Noto, 40);
        const string text = "q\u0302\u0301\nH\u0301";
        GlyphRun shaped = font.Shape(text);
        var builder = new PathBuilder();
        builder.MoveTo(0, 100);
        builder.LineTo(1000, 100);

        GlyphRun onPath = font.ShapeOnPath(text, builder.ToPath());

        Assert.Equal(shaped.Count, onPath.Count);
        int second = text.IndexOf('\n', StringComparison.Ordinal);
        for (int i = 0; i < shaped.Count; i++)
        {
            float line = shaped.Clusters[i] > second ? font.LineHeight : 0;
            Assert.Equal(100 + shaped.Positions[i].Y - line, onPath.Transforms[i].Ty, 3);
        }

        Assert.Contains(Enumerable.Range(0, onPath.Count), i => MathF.Abs(onPath.Transforms[i].Ty - 100) > 1);
    }
}
