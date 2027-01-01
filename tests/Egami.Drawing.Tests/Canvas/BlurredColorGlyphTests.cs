using System.Numerics;

using Egami.Drawing.Recording;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Blurred and shadowed color glyphs: the size of their layers, their blur's scale, and how a picture saves them.</summary>
public class BlurredColorGlyphTests
{
    private static readonly Lazy<Typeface> ColrV1 = new(() => Typeface.FromFile(TextTests.FontPath("derived/NotoColorEmoji-COLRv1-subset.ttf")));
    private static readonly Lazy<Typeface> ColrV0 = new(() => Typeface.FromFile(TextTests.FontPath("derived/Twemoji-COLRv0-subset.ttf")));
    private static readonly Lazy<Typeface> Sbix = new(() => Typeface.FromFile(TextTests.FontPath("derived/Twemoji-sbix.ttf")));
    private static readonly Lazy<Typeface> Cbdt = new(() => Typeface.FromFile(TextTests.FontPath("derived/NotoColorEmoji-CBDT-subset.ttf")));

    public static TheoryData<string> Faces() => ["colr1", "colr0", "sbix", "cbdt"];

    [Theory]
    [MemberData(nameof(Faces))]
    public void ALayerTheSizeOfTheGlyphClipsNothing(string kind)
    {
        Typeface face = Face(kind);
        var font = new Font(face, 40) { Synthesis = FontSynthesis.Italic };
        Matrix3x2 view = Matrix3x2.CreateRotation(0.4f) * Matrix3x2.CreateScale(2, 0.75f) * Matrix3x2.CreateTranslation(60, 20);
        Assert.True(face.TryGetColorGlyph(face.GetGlyph(0x1F600), null, out ColorGlyph? glyph, 40));
        foreach (Paint paint in (Paint[])[new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(6) }, new SolidPaint(new Rgba8(0, 0, 255, 255)) { Silhouette = true }, new SolidPaint(new Rgba8(0, 0, 0, 128))])
        {
            // Copying the source over a clear canvas looks the same as drawing over it, and takes a layer of the whole canvas.
            using Raster<Rgba8> bounded = Draw(paint);
            using Raster<Rgba8> whole = Draw(paint with { BlendMode = BlendMode.Source });
            Assert.Contains(Pixels(whole), p => p.A > 0);
            AssertSamePixels(whole, bounded);
        }

        Raster<Rgba8> Draw(Paint paint)
        {
            Raster<Rgba8> image = Raster.Create(220, 220, Rgba8.Transparent);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            canvas.SetMatrix(view);
            ColorGlyphDrawing.Draw(canvas, font, face, glyph!, new Vector2(10, 50), paint);
            return image;
        }
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void ABlurredGlyphsLayerIsBoundedByItsInk(string kind)
    {
        Typeface face = Face(kind);
        Assert.True(face.TryGetColorGlyph(face.GetGlyph(0x1F600), null, out ColorGlyph? glyph, 40));
        var recorder = new PictureRecorder(new RectF(0, 0, 4000, 3000));
        recorder.Scale(2, 2);

        ColorGlyphDrawing.Draw(recorder, new Font(face, 40), face, glyph!, new Vector2(100, 100), new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(8) });

        SaveLayerCall layer = recorder.Finish().Calls.ToArray().OfType<SaveLayerCall>().First();
        RectF bounds = Assert.NotNull(layer.Options.Bounds);
        // The glyph is about 40 units wide, and three sigmas of 8 device pixels are 12 units under a scale of 2.
        Assert.InRange(bounds.Width, 56, 90);
        Assert.InRange(bounds.Height, 56, 90);
        Assert.InRange(bounds.Left, 80, 96);
    }

    [Fact]
    public void AShadowLayersBlurIsInDevicePixelsOfTheCanvasItStandsInFor()
    {
        using Raster<Rgba8> standIn = Draw(blurScale: 4, sigma: 4);
        using Raster<Rgba8> expected = Draw(blurScale: 1, sigma: 16);
        Assert.Equal(Pixels(expected), Pixels(standIn));

        static Raster<Rgba8> Draw(float blurScale, float sigma)
        {
            Raster<Rgba8> image = Raster.Create(200, 200, Rgba8.Transparent);
            using RasterCanvas<Rgba8> canvas = new(image) { BlurScale = blurScale };
            canvas.SaveLayer(new LayerOptions { Filter = new Egami.Drawing.Canvas.ShadowBlur(sigma).Apply });
            canvas.FillRect(new RectF(80, 80, 40, 40), new SolidPaint(Rgba8.Black));
            canvas.Restore();
            return image;
        }
    }

    [Theory]
    [InlineData("soft mask")]
    [InlineData("bevel")]
    public void ABlurDrawnOnTheWayIsInDevicePixelsOfTheCanvasItStandsInFor(string kind)
    {
        using Raster<Rgba8> standIn = Draw(blurScale: 4, sigma: 4);
        using Raster<Rgba8> expected = Draw(blurScale: 1, sigma: 16);
        Assert.Equal(Pixels(expected), Pixels(standIn));

        Raster<Rgba8> Draw(float blurScale, float sigma)
        {
            Raster<Rgba8> image = Raster.Create(200, 200, Rgba8.Transparent);
            using RasterCanvas<Rgba8> canvas = new(image) { BlurScale = blurScale };
            SolidPaint blurred = new(Rgba8.Black) { Blur = new MaskBlur(sigma) };
            var square = new RectF(80, 80, 40, 40);
            if (kind == "bevel")
            {
                canvas.FillBevel(new PathBuilder().AddRect(square).ToPath(), blurred, new Bevel { Width = 6 });
            }
            else
            {
                canvas.SaveLayer(new LayerOptions { Mask = new SoftMask(mask => mask.FillRect(square, blurred), SoftMaskKind.Alpha) });
                canvas.FillRect(new RectF(0, 0, 200, 200), new SolidPaint(Rgba8.Black));
                canvas.Restore();
            }

            return image;
        }
    }

    [Theory]
    [InlineData("picture")]
    [InlineData("blend")]
    [InlineData("matrix")]
    public void APatternOfABlurredGlyphIsSavedForTheScaleItIsDrawnAt(string paintKind)
    {
        var tile = new PictureRecorder(new RectF(0, 0, 100, 100));
        tile.DrawTextOnPath("\U0001F600", new PathBuilder().MoveTo(30, 65).LineTo(95, 65).ToPath(), new Font(ColrV0.Value, 40), new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(4) });
        Paint pattern = new PicturePaint(tile.Finish(), TileMode.Decal, TileMode.Decal);
        pattern = paintKind switch
        {
            "blend" => new BlendPaint(new SolidPaint(Rgba8.Transparent), pattern, BlendMode.SourceOver),
            "matrix" => new ColorMatrixPaint(pattern, ColorMatrix.Identity),
            _ => pattern,
        };
        var recorder = new PictureRecorder(new RectF(0, 0, 400, 400));
        recorder.Scale(4, 4);
        recorder.FillRect(new RectF(0, 0, 100, 100), pattern);

        AssertSameExtent(recorder.Finish());
    }

    [Theory]
    [InlineData(4f)]
    [InlineData(0.5f)]
    public void ASavedShadowIsBlurredAsMuchAsADrawnOne(float scale)
    {
        FontCollection fonts = new();
        fonts.Add(ColrV0.Value);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 160 / scale, Shadows = [new TextShadow(new Vector2(200 / scale, 0), 16 / scale, new Rgba8(0, 0, 255, 255))] };
        TextLayout layout = Paragraph.Create("\U0001F600", new ParagraphStyle { DefaultStyle = style }).Layout(400 / scale);
        var recorder = new PictureRecorder(new RectF(0, 0, 450, 300));
        recorder.Scale(scale, scale);
        recorder.DrawTextLayout(layout, new Vector2(20 / scale, 20 / scale));

        AssertSameExtent(recorder.Finish());
    }

    [Fact]
    public void ASavedBlurredGlyphOnAPathKeepsItsPlace()
    {
        var recorder = new PictureRecorder(new RectF(0, 0, 450, 400));
        Egami.Drawing.Path path = new PathBuilder().MoveTo(200, 300).LineTo(440, 300).ToPath();
        recorder.DrawTextOnPath("\U0001F600", path, new Font(ColrV0.Value, 60), new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(3) });

        AssertSameExtent(recorder.Finish());
    }

    [Fact]
    public void APictureDrawnAtManyScalesIsWrittenForAFewOfThem()
    {
        var recorder = new PictureRecorder(new RectF(0, 0, 100, 100));
        recorder.DrawTextOnPath("\U0001F600", new PathBuilder().MoveTo(20, 60).LineTo(90, 60).ToPath(), new Font(ColrV0.Value, 40), new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(4) });
        Picture glyph = recorder.Finish();

        long one = SavedLength(1), many = SavedLength(200);

        Assert.InRange(many, one, 40 * one);

        long SavedLength(int scales)
        {
            var parent = new PictureRecorder(new RectF(0, 0, 100, 100));
            for (int i = 0; i < scales; i++)
            {
                parent.DrawPicture(glyph, Matrix3x2.CreateScale(1 + (i * 0.001f)));
            }

            using var stream = new MemoryStream();
            parent.Finish().Save(stream);
            stream.Position = 0;
            using Raster<Rgba8> loaded = Picture.Load(stream).ToRaster<Rgba8>();
            Assert.Contains(Pixels(loaded), p => p.A > 0);
            return stream.Length;
        }
    }

    // The same but for the rounding of colors under little alpha, which the two blend modes do not share.
    private static void AssertSamePixels(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        foreach ((Rgba8 e, Rgba8 a) in Pixels(expected).Zip(Pixels(actual)))
        {
            Assert.True(
                e.A == a.A && Math.Abs((e.R * e.A) - (a.R * a.A)) <= 255 && Math.Abs((e.G * e.A) - (a.G * a.A)) <= 255 && Math.Abs((e.B * e.A) - (a.B * a.A)) <= 255,
                $"{e} vs {a}");
        }
    }

    private static void AssertSameExtent(Picture picture)
    {
        using var stream = new MemoryStream();
        picture.Save(stream);
        stream.Position = 0;
        using Raster<Rgba8> drawn = picture.ToRaster<Rgba8>();
        using Raster<Rgba8> loaded = Picture.Load(stream).ToRaster<Rgba8>();
        Rect a = Extent(drawn), b = Extent(loaded);
        Assert.True(Math.Abs(a.X - b.X) <= 3 && Math.Abs(a.Y - b.Y) <= 3 && Math.Abs(a.Width - b.Width) <= 6 && Math.Abs(a.Height - b.Height) <= 6, $"drawn {a}, loaded {b}");
    }

    private static Rect Extent(Raster<Rgba8> image)
    {
        int left = image.Width, top = image.Height, right = 0, bottom = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.GetPixel(x, y).A > 20)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + 1), Math.Max(bottom, y + 1));
                }
            }
        }

        Assert.True(right > left, "Nothing was drawn.");
        return new Rect(left, top, right - left, bottom - top);
    }

    private static Typeface Face(string kind) => kind switch
    {
        "colr1" => ColrV1.Value,
        "colr0" => ColrV0.Value,
        "sbix" => Sbix.Value,
        _ => Cbdt.Value,
    };

    private static Rgba8[] Pixels(Raster<Rgba8> image)
    {
        var all = new Rgba8[image.Width * image.Height];
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                all[(y * image.Width) + x] = image.GetPixel(x, y);
            }
        }

        return all;
    }
}
