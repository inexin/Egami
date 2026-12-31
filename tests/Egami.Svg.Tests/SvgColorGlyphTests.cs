using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Color glyphs written by <see cref="SvgCanvas"/>.</summary>
public class SvgColorGlyphTests
{
    public static TheoryData<string> Faces() => ["colr1", "colr0", "sbix", "cbdt"];

    [Theory]
    [MemberData(nameof(Faces))]
    public void AColorGlyphInAFilteredLayerIsDrawn(string kind)
    {
        var font = new Font(Face(kind), 40);
        (_, SvgDocument doc) = SvgCanvasTests.Write(c => c.DrawText("\U0001F600", new Vector2(25, 55), font, new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(2) }));

        using Raster<Rgba8> image = Render(doc, 100, 80);
        Assert.Contains(Pixels(image, 0), p => p.R < 250 || p.G < 250 || p.B < 250);
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void AColorGlyphsShadowIsItsShapeInTheShadowsColor(string kind)
    {
        FontCollection fonts = new();
        fonts.Add(Face(kind));
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 40, Shadows = [new TextShadow(new Vector2(60, 0), 0, new Rgba8(0, 0, 255, 255))] };
        TextLayout layout = Paragraph.Create("\U0001F600", new ParagraphStyle { DefaultStyle = style }).Layout(100);
        (_, SvgDocument doc) = SvgCanvasTests.Write(c => c.DrawTextLayout(layout, Vector2.Zero), width: 130, height: 80);

        using Raster<Rgba8> image = Render(doc, 130, 80);
        Rgba8[] shadow = [.. Pixels(image, 60)];
        Assert.Contains(shadow, p => p.R < 10 && p.B > 240);
        Assert.All(shadow, p => Assert.True(Math.Abs(p.R - p.G) <= 2 && p.B >= 253, $"{p}"));

        // Only the glyph's shape: the page around it, and the glyph itself, stay as they were.
        Assert.Equal(Rgba8.White, image.Row(0)[129]);
        Assert.Contains(Pixels(image, 0), p => p.R > 150 && p.B < 100);
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void ASavedPicturesColorGlyphShadowKeepsItsShapeOnAnSvg(string kind)
    {
        FontCollection fonts = new();
        fonts.Add(Face(kind));
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 40, Shadows = [new TextShadow(new Vector2(60, 0), 0, new Rgba8(0, 0, 255, 255))] };
        var recorder = new PictureRecorder(new RectF(0, 0, 130, 80));
        recorder.DrawTextLayout(Paragraph.Create("\U0001F600", new ParagraphStyle { DefaultStyle = style }).Layout(100), Vector2.Zero);
        using var stream = new MemoryStream();
        recorder.Finish().Save(stream);
        stream.Position = 0;
        Picture loaded = Picture.Load(stream);
        (_, SvgDocument doc) = SvgCanvasTests.Write(c => c.DrawPicture(loaded), width: 130, height: 80);

        using Raster<Rgba8> image = Render(doc, 130, 80);
        Assert.Contains(Pixels(image, 60), p => p.R < 10 && p.B > 240);
        Assert.Equal(Rgba8.White, image.Row(0)[129]);
    }

    private static Raster<Rgba8> Render(SvgDocument doc, int width, int height)
    {
        Raster<Rgba8> image = Raster.Create(width, height, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        doc.Draw(canvas);
        return image;
    }

    private static IEnumerable<Rgba8> Pixels(Raster<Rgba8> image, int left) => Enumerable.Range(0, image.Height).SelectMany(y => image.Row(y)[left..].ToArray());

    private static Typeface Face(string kind) => Typeface.FromFile(SvgCanvasTests.FontPath(kind switch
    {
        "colr1" => "derived/NotoColorEmoji-COLRv1-subset.ttf",
        "colr0" => "derived/Twemoji-COLRv0-subset.ttf",
        "sbix" => "derived/Twemoji-sbix.ttf",
        _ => "derived/NotoColorEmoji-CBDT-subset.ttf",
    }));
}
