using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>
/// Drawing color glyphs (2.7.2 tasks 12 to 14): COLR, sbix and CBDT glyphs draw in color through canvas calls on every backend,
/// cached as RGBA on a raster with the same pixels as uncached, as one group under the paint's alpha.
/// </summary>
public class ColorTextTests
{
    private static readonly Lazy<Typeface> ColrV1 = new(() => Typeface.FromFile(TextTests.FontPath("derived/NotoColorEmoji-COLRv1-subset.ttf")));
    private static readonly Lazy<Typeface> ColrV0 = new(() => Typeface.FromFile(TextTests.FontPath("derived/Twemoji-COLRv0-subset.ttf")));
    private static readonly Lazy<Typeface> Sbix = new(() => Typeface.FromFile(TextTests.FontPath("derived/Twemoji-sbix.ttf")));
    private static readonly Lazy<Typeface> Cbdt = new(() => Typeface.FromFile(TextTests.FontPath("derived/NotoColorEmoji-CBDT-subset.ttf")));

    public static TheoryData<string> Faces() => ["colr1", "colr0", "sbix", "cbdt"];

    [Theory]
    [MemberData(nameof(Faces))]
    public void EmojiDrawInColor(string kind)
    {
        Typeface face = Face(kind);
        using Raster<Rgba8> image = Draw(new Font(face, 40), Rgba8.Black);
        Assert.Contains(Pixels(image), p => Chroma(p) > 60);

        // Off, the outlines draw in the paint: gray at most, nothing for a bitmap-only face.
        using Raster<Rgba8> plain = Draw(new Font(face, 40) { ColorGlyphs = false }, Rgba8.Black);
        Assert.All(Pixels(plain), p => Assert.True(Chroma(p) <= 1));
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void CachedAndUncachedColorPixelsAreIdentical(string kind)
    {
        Typeface face = Face(kind);
        long limit = GlyphCache.ByteLimit;
        try
        {
            GlyphCache.Clear();
            using Raster<Rgba8> cold = Draw(new Font(face, 33), Rgba8.Black);
            using Raster<Rgba8> warm = Draw(new Font(face, 33), Rgba8.Black);
            GlyphCache.ByteLimit = 0;
            using Raster<Rgba8> uncached = Draw(new Font(face, 33), Rgba8.Black);
            Assert.Equal(Pixels(cold), Pixels(warm));
            Assert.Equal(Pixels(cold), Pixels(uncached));
        }
        finally
        {
            GlyphCache.ByteLimit = limit;
        }
    }

    [Fact]
    public void CachedColorGlyphsMatchCanvasCalls()
    {
        // The same glyph through the cache (at a whole-pixel origin) and straight through canvas calls.
        Typeface face = ColrV1.Value;
        var font = new Font(face, 48);
        ushort glyph = face.GetGlyph(0x1F600);
        Assert.True(face.TryGetColorGlyph(glyph, null, out ColorGlyph? color));
        using Raster<Rgba8> cached = Raster.Create(80, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = cached.CreateCanvas())
        {
            canvas.DrawGlyphRun(GlyphRun.Create(font, [glyph], [new Vector2(10, 60)]), Vector2.Zero, Rgba8.Black);
        }

        using Raster<Rgba8> direct = Raster.Create(80, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = direct.CreateCanvas())
        {
            ColorGlyphDrawing.Draw(canvas, font, face, color, new Vector2(10, 60), new SolidPaint(Rgba8.Black));
        }

        int worst = Pixels(cached).Zip(Pixels(direct)).Max(p => Math.Max(Math.Abs(p.First.R - p.Second.R), Math.Max(Math.Abs(p.First.G - p.Second.G), Math.Abs(p.First.B - p.Second.B))));
        Assert.True(worst <= 2, $"The largest difference is {worst} levels.");
    }

    [Fact]
    public void ColrGlyphsReachOtherBackendsAsCanvasCalls()
    {
        var counter = new CallCounter();
        counter.DrawText("\U0001F600\U0001F680", new Vector2(10, 60), new Font(ColrV1.Value, 48), Rgba8.Black);
        Assert.True(counter.Clips > 0);
        Assert.True(counter.Gradients > 0);
        Assert.Equal(0, counter.Paths);
    }

    [Fact]
    public void SavedPicturesKeepColorGlyphs()
    {
        var recorder = new PictureRecorder(new RectF(0, 0, 260, 70));
        recorder.DrawText("😀🚀 ok", new Vector2(6, 52), new Font(ColrV1.Value, 40), Rgba8.Black);
        Picture picture = recorder.Finish();
        using var stream = new MemoryStream();
        picture.Save(stream);
        stream.Position = 0;
        Picture loaded = Picture.Load(stream);
        using Raster<Rgba8> a = picture.ToRaster<Rgba8>();
        using Raster<Rgba8> b = loaded.ToRaster<Rgba8>();
        Assert.Contains(Pixels(b), p => Chroma(p) > 60);
        // Premultiplied, so transparent pixels compare equal whatever their color. The saved glyphs draw at their exact positions,
        // the cached ones at quarter pixels, so edges differ by up to an eighth of a pixel.
        int[] diffs = [.. Pixels(a).Zip(Pixels(b)).Select(p => Math.Max(Math.Abs(p.First.A - p.Second.A), Math.Abs((p.First.R * p.First.A / 255) - (p.Second.R * p.Second.A / 255))))];
        Assert.True(diffs.Average() < 1, $"The mean difference is {diffs.Average()} levels.");
        Assert.True(diffs.Max() <= 64, $"The largest difference is {diffs.Max()} levels.");
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void ASavedSharpShadowPlaysAsItIsDrawn(string kind)
    {
        TextLayout layout = ShadowedEmoji(Face(kind), 40);
        using Raster<Rgba8> direct = Raster.Create(130, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = direct.CreateCanvas())
        {
            canvas.DrawTextLayout(layout, Vector2.Zero);
        }

        byte[] file = Saved(layout);
        using var stream = new MemoryStream(file);
        using Raster<Rgba8> played = Raster.Create(130, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = played.CreateCanvas())
        {
            canvas.DrawPicture(Picture.Load(stream));
        }

        Assert.Contains(Pixels(played), p => p.B > 240 && p.R < 10);
        Assert.True(Pixels(direct).Zip(Pixels(played)).Average(p => Math.Abs(p.First.R - p.Second.R) + Math.Abs(p.First.B - p.Second.B)) < 2);

        // A glyph of outlines stays outlines: no image is kept for its shadow.
        if (kind.StartsWith("colr", StringComparison.Ordinal))
        {
            Assert.Equal(-1, file.AsSpan().IndexOf("IMAG"u8));
        }
    }

    [Theory]
    [InlineData(0x2000)]
    [InlineData(0x4000)]
    public void ASavedSharpShadowOfPartsThatAreAddedIsItsShapeInItsColor(int alpha)
    {
        // PaintComposite of two fills in mode Plus: half-clear ones together cover the glyph fully, and opaque ones add up
        // past full color.
        byte[] fill = [2, 0, 0, (byte)(alpha >> 8), 0];
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(100, 0, 900, 800)], transforms: 0, fill: [32, 0, 0, 8, 12, 0, 0, 13, .. fill, .. fill]);
        FontCollection fonts = new();
        fonts.Add(face);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 40, Shadows = [new TextShadow(new Vector2(60, 0), 0, new Rgba8(128, 0, 0, 255))] };
        byte[] file = Saved(Paragraph.Create("C", new ParagraphStyle { DefaultStyle = style }).Layout(100));

        using var stream = new MemoryStream(file);
        using Raster<Rgba8> played = Raster.Create(130, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = played.CreateCanvas())
        {
            canvas.DrawPicture(Picture.Load(stream));
        }

        Assert.Contains(Pixels(played), p => p == new Rgba8(128, 0, 0, 255));
        Assert.All(Enumerable.Range(0, 80).SelectMany(y => played.Row(y)[60..].ToArray()), p => Assert.True(p.R >= 127 && (p.R == 128 || p.G > 0), $"{p}"));
    }

    // A shadow kept as an image: one reaching past the em, one of a letter lying on its side, one of a tiny font that a scale
    // draws large, ones of glyphs whose clip box has no area or is far larger than the glyph, and one whose glyf box is wrong.
    [Theory]
    [InlineData(2900, 20, 1, false, 60)]
    [InlineData(900, 40, 1, true, 45)]
    [InlineData(900, 1, 40, false, 1.5f)]
    [InlineData(2900, 20, 1, false, 60, 0)]
    [InlineData(900, 1, 40, false, 1.5f, 32000)]
    [InlineData(900, 40, 1, false, 45, null, 200)]
    public void ASavedSharpShadowOfAddedPartsLiesAndStaysSharpAsItIsDrawn(int right, float size, float zoom, bool vertical, float offset, int? clip = null, int? header = null)
    {
        byte[] fill = [2, 0, 0, 0x40, 0];
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(100, 0, right, 800)], transforms: 0, fill: [32, 0, 0, 8, 12, 0, 0, 13, .. fill, .. fill], clip: clip, header: header);
        FontCollection fonts = new();
        fonts.Add(face);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = size, Shadows = [new TextShadow(new Vector2(offset, 0), 0, new Rgba8(0, 0, 255, 255))] };
        ParagraphStyle paragraph = new() { DefaultStyle = style, WritingMode = vertical ? WritingMode.VerticalRl : WritingMode.HorizontalTb };
        TextLayout layout = Paragraph.Create("C", paragraph).Layout(vertical ? 70 : 100);
        void Text(Egami.Drawing.Canvas canvas)
        {
            canvas.Scale(zoom, zoom);
            canvas.DrawTextLayout(layout, Vector2.Zero);
        }

        var recorder = new PictureRecorder(new RectF(0, 0, 130, 80));
        Text(recorder);
        using var stream = new MemoryStream();
        recorder.Finish().Save(stream);
        stream.Position = 0;
        using Raster<Rgba8> direct = Raster.Create(130, 80, Rgba8.White), played = Raster.Create(130, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = direct.CreateCanvas())
        {
            Text(canvas);
        }

        using (RasterCanvas<Rgba8> canvas = played.CreateCanvas())
        {
            canvas.DrawPicture(Picture.Load(stream));
        }

        // The shadow is what is blue. Its edge pixels may differ, its place and its size not.
        static bool Blue(Rgba8 p) => p.B > 128 && p.R < 128;
        int blue = Pixels(direct).Count(Blue), wrong = Pixels(direct).Zip(Pixels(played)).Count(p => Blue(p.First) != Blue(p.Second));
        Assert.True(blue > 100 && wrong * 20 < blue, $"{wrong} of {blue} shadow pixels differ.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void AShadowOfAGlyphWithAnEmptyClipBoxIsSaved(float blur)
    {
        byte[] fill = [2, 0, 0, 0x40, 0];
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(100, 0, 900, 800)], transforms: 0, fill: [32, 0, 0, 8, 12, 0, 0, 13, .. fill, .. fill], clip: 0);
        FontCollection fonts = new();
        fonts.Add(face);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 40, Shadows = [new TextShadow(new Vector2(60, 0), blur, new Rgba8(0, 0, 255, 255))] };
        using var stream = new MemoryStream(Saved(Paragraph.Create("C", new ParagraphStyle { DefaultStyle = style }).Layout(100)));
        using Raster<Rgba8> played = Raster.Create(130, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = played.CreateCanvas())
        {
            canvas.DrawPicture(Picture.Load(stream));
        }

        Assert.Contains(Pixels(played), p => p.B > 200 && p.R < 100);
    }

    [Fact]
    public void ASavedSharpShadowOfATaggedBitmapGlyphNamesNoColorSpaceOfItsOwn()
    {
        using Raster<Rgba8> red = Raster.Create(4, 4, new Rgba8(255, 0, 0, 255));
        red.Metadata.IccProfile = Egami.Colors.ColorProfile.DisplayP3.ToIcc();
        using var png = new MemoryStream();
        red.Save(png, "png");
        BitmapColorGlyph glyph = new(1, ColorGlyphFormats.Sbix, png.ToArray(), BitmapGlyphEncoding.Png, 4, 4, 4, new GlyphExtents(0, 0, 800, 800));
        var recorder = new PictureRecorder(new RectF(0, 0, 40, 40)) { ExpandText = true };

        ColorGlyphDrawing.Draw(recorder, new Font(ColrV1.Value, 40), ColrV1.Value, glyph, new Vector2(0, 40), new SolidPaint(new Rgba8(0, 0, 255, 255)) { Silhouette = true });

        Raster image = Assert.Single(recorder.Finish().Calls.ToArray().OfType<Egami.Drawing.Recording.DrawImageCall>()).Image;
        Assert.True(image.Metadata.IccProfile.IsEmpty);
        Assert.Null(image.Metadata.CodePoints);
        Assert.Equal(new Rgba8(0, 0, 255, 255), ((Raster<Rgba8>)image).Row(0)[0]);
    }

    [Fact]
    public void ASharpShadowOfAGlyphOfAlmostNoSizeIsSaved()
    {
        byte[] fill = [2, 0, 0, 0x40, 0];
        // Eight transforms, each to a 65536th, on a glyph at the picture's corner: what is left of it is under 1e-36 units.
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(100, 0, 900, 800)], transforms: 8, scale: 1.0 / 65536, fill: [32, 0, 0, 8, 12, 0, 0, 13, .. fill, .. fill]);
        FontCollection fonts = new();
        fonts.Add(face);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 40, Shadows = [new TextShadow(default, 0, new Rgba8(0, 0, 255, 255))] };
        TextLayout layout = Paragraph.Create("C", new ParagraphStyle { DefaultStyle = style }).Layout(100);
        var recorder = new PictureRecorder(new RectF(0, 0, 130, 80));

        recorder.DrawTextLayout(layout, new Vector2(0, -layout.FirstBaseline));

        using var stream = new MemoryStream();
        recorder.Finish().Save(stream);
        Assert.NotEmpty(stream.ToArray());
    }

    [Theory]
    [MemberData(nameof(Faces))]
    public void AShadowedEmojiOfNoSizeIsSaved(string kind) => Assert.NotEmpty(Saved(ShadowedEmoji(Face(kind), 0)));

    private static TextLayout ShadowedEmoji(Typeface face, float size)
    {
        FontCollection fonts = new();
        fonts.Add(face);
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = size, Shadows = [new TextShadow(new Vector2(60, 0), 0, new Rgba8(0, 0, 255, 255))] };
        return Paragraph.Create("\U0001F600", new ParagraphStyle { DefaultStyle = style }).Layout(100);
    }

    private static byte[] Saved(TextLayout layout)
    {
        var recorder = new PictureRecorder(new RectF(0, 0, 130, 80));
        recorder.DrawTextLayout(layout, Vector2.Zero);
        using var stream = new MemoryStream();
        recorder.Finish().Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void TheGlyphIsOneGroupUnderThePaintsAlpha()
    {
        var font = new Font(ColrV1.Value, 40);
        using Raster<Rgba8> opaque = Draw(font, Rgba8.Black);
        using Raster<Rgba8> half = Draw(font, new Rgba8(0, 0, 0, 128));
        Rgba8[] a = Pixels(opaque), b = Pixels(half);
        float alpha = 128 / 255f;
        for (int i = 0; i < a.Length; i++)
        {
            int expected = (int)MathF.Round(255 + ((a[i].R - 255) * alpha));
            Assert.InRange(b[i].R, expected - 3, expected + 3);
        }
    }

    [Fact]
    public void FuzzFindingsDraw()
    {
        // COLR fonts AFL++ found crashes with, among them a transform so large that flattening a curve recursed without end.
        string folder = System.IO.Path.Combine(TextTests.FontPath(string.Empty), "..", "images", "fuzz", "font-regressions");
        foreach (string file in Directory.GetFiles(folder, "colr-*"))
        {
            Typeface face;
            try
            {
                face = Typeface.FromFile(file);
            }
            catch (EgamiException)
            {
                continue;
            }

            using Raster<Rgba8> image = Raster.Create(120, 60, Rgba8.White);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            for (int g = 0; g < Math.Min(face.GlyphCount, 40); g++)
            {
                try
                {
                    canvas.DrawGlyphRun(GlyphRun.Create(new Font(face, 30), [(ushort)g], [new Vector2(10, 45)]), Vector2.Zero, Rgba8.Black);
                }
                catch (EgamiException)
                {
                }
            }
        }
    }

    [Fact]
    public void PalettesChangeTheColors()
    {
        Typeface face = Typeface.FromFile(TextTests.FontPath("test_glyphs-glyf_colr_1.ttf"));
        Assert.True(face.Palettes.Count >= 2);
        ushort glyph = Enumerable.Range(0, face.GlyphCount).Select(g => (ushort)g).First(g => face.HasColorGlyph(g));
        var font = new Font(face, 40);
        using Raster<Rgba8> first = DrawGlyph(font, glyph);
        using Raster<Rgba8> second = DrawGlyph(font with { Palette = new FontPalette(1) }, glyph);
        Assert.NotEqual(Pixels(first), Pixels(second));
    }

    private static Typeface Face(string kind) => kind switch
    {
        "colr1" => ColrV1.Value,
        "colr0" => ColrV0.Value,
        "sbix" => Sbix.Value,
        _ => Cbdt.Value,
    };

    private static Raster<Rgba8> Draw(Font font, Rgba8 color)
    {
        Raster<Rgba8> image = Raster.Create(260, 70, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.DrawText("\U0001F600\U0001F680⭐\U0001F44D", new Vector2(6.3f, 52), font, color);
        return image;
    }

    private static Raster<Rgba8> DrawGlyph(Font font, ushort glyph)
    {
        Raster<Rgba8> image = Raster.Create(60, 60, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.DrawGlyphRun(GlyphRun.Create(font, [glyph], [new Vector2(5, 48)]), Vector2.Zero, Rgba8.Black);
        return image;
    }

    private static int Chroma(Rgba8 p) => Math.Max(p.R, Math.Max(p.G, p.B)) - Math.Min(p.R, Math.Min(p.G, p.B));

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

    private sealed class CallCounter() : Egami.Drawing.Canvas(300, 100)
    {
        public int Clips { get; private set; }

        public int Gradients { get; private set; }

        public int Paths { get; private set; }

        protected override void OnClipPath(Path path, ClipOp op, bool antialias) => Clips++;

        protected override void OnDrawPaint(Paint paint)
        {
            if (paint is Gradient)
            {
                Gradients++;
            }
        }

        protected override void OnDrawPath(Path path, Stroke? stroke, Paint paint) => Paths++;

        protected override void OnDrawImage(Raster image, RectF source, RectF destination, Operations.SamplingOptions sampling, Paint? paint)
        {
        }
    }
}
