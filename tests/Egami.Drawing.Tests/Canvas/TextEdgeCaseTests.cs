using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Text, dots and bevels at the edges of their input ranges.</summary>
public class TextEdgeCaseTests
{
    private static readonly Lazy<Typeface> Latin = new(() => Typeface.FromFile(TextTests.FontPath("SourceSans3-Regular.otf")));
    private static readonly Lazy<Typeface> Arabic = new(() => Typeface.FromFile(TextTests.FontPath("shaping/NotoSansArabic-Regular.ttf")));

    [Fact]
    public void AnEmptyLineOfVerticalTextStepsAcrossTheColumns()
    {
        ShapedText text = TextShaper.Shape("ab\n\ncd", new Font(Latin.Value, 20), new ShapingOptions { Direction = TextDirection.TopToBottom });
        var canvas = new TraceCanvas(200, 200);
        canvas.DrawShapedText(text, new Vector2(100, 10), new SolidPaint(Rgba8.Black));
        Assert.Equal(2, canvas.Runs.Count);
        Assert.Equal(canvas.Runs[0].Origin.Y, canvas.Runs[1].Origin.Y);
        Assert.Equal(canvas.Runs[0].Origin.X - (2 * text.Lines[0].LineHeight), canvas.Runs[1].Origin.X, 0.01f);
    }

    [Fact]
    public void ATextShadowsBlurFollowsTheCanvasScale()
    {
        var style = Style(Latin.Value, 20) with { Shadows = [new TextShadow(Vector2.Zero, 4, new Rgba8(0, 0, 0, 255))] };
        var canvas = new TraceCanvas(200, 200);
        canvas.Scale(4);
        canvas.DrawTextLayout(Paragraph.Create("a", Paragraphs(style)).Layout(100), Vector2.Zero);
        Assert.Equal(8, canvas.Runs[0].Paint.Blur!.Value.Sigma, 0.01f);
    }

    [Fact]
    public void ARightToLeftRunKeepsItsDirectionWhenItIsSplit()
    {
        // Kashida justification puts tatweels into a line, which the canvas draws apart from the rest of its run.
        ParagraphStyle style = Paragraphs(Style(Arabic.Value, 16)) with { Align = TextAlign.Justify, Justify = TextJustify.Kashida };
        const string Text = "\u0644\u0645\u0651\u0627 \u0643\u0627\u0646 \u0627\u0644\u0627\u0639\u062A\u0631\u0627\u0641 \u0628\u0627\u0644\u0643\u0631\u0627\u0645\u0629 "
            + "\u0627\u0644\u0645\u062A\u0623\u0635\u0644\u0629 \u0641\u064A \u062C\u0645\u064A\u0639 \u0623\u0639\u0636\u0627\u0621 \u0627\u0644\u0623\u0633\u0631\u0629 \u0627\u0644\u0628\u0634\u0631\u064A\u0629";
        var canvas = new TraceCanvas(200, 200);
        TextLayout layout = Paragraph.Create(Text, style).Layout(200);
        canvas.DrawTextLayout(layout, Vector2.Zero);
        Assert.True(canvas.Runs.Count > layout.Lines.Sum(l => l.Runs.Count), "no run was split");
        Assert.All(canvas.Runs, r => Assert.Equal(1, r.Run.BidiLevel % 2));
    }

    [Theory]
    [InlineData("colr1")]
    [InlineData("colr0")]
    [InlineData("sbix")]
    [InlineData("cbdt")]
    public void AColorGlyphsShadowIsItsShapeInTheShadowsColor(string kind)
    {
        var style = Style(ColorFace(kind), 40) with { Shadows = [new TextShadow(new Vector2(60, 0), 0, new Rgba8(0, 0, 255, 255))] };
        using Raster<Rgba8> image = Raster.Create(130, 70, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawTextLayout(Paragraph.Create("\U0001F600", Paragraphs(style)).Layout(100), Vector2.Zero);
        }

        Rgba8[] shadow = [.. Enumerable.Range(0, 70).SelectMany(y => image.Row(y)[60..].ToArray())];
        Assert.Contains(shadow, p => p.R < 10 && p.B > 240);
        Assert.All(shadow, p => Assert.True(Math.Abs(p.R - p.G) <= 1 && p.B >= 254, $"{p}"));
    }

    [Theory]
    [InlineData("colr1")]
    [InlineData("colr0")]
    [InlineData("sbix")]
    [InlineData("cbdt")]
    public void ABlurredPaintBlursAColorGlyph(string kind)
    {
        var font = new Font(ColorFace(kind), 40);
        using Raster<Rgba8> sharp = Draw(font, new SolidPaint(Rgba8.Black));
        using Raster<Rgba8> blurred = Draw(font, new SolidPaint(Rgba8.Black) { Blur = new MaskBlur(5) });
        Assert.True(Inked(blurred) > Inked(sharp) * 5 / 4);

        static int Inked(Raster<Rgba8> image) => Enumerable.Range(0, image.Height).Sum(y => image.Row(y).ToArray().Count(p => p.R < 250 || p.G < 250 || p.B < 250));

        static Raster<Rgba8> Draw(Font font, Paint paint)
        {
            Raster<Rgba8> image = Raster.Create(100, 100, Rgba8.White);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            canvas.DrawText("\U0001F600", new Vector2(25, 65), font, paint);
            return image;
        }
    }

    [Fact]
    public void ADashedPenStillDrawsDots()
    {
        var pen = new Stroke(8) { Cap = LineCap.Round, Dash = new DashPattern([4, 4]) };
        using Raster<Rgba8> image = Raster.Create(100, 40, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawPoints(PointMode.Points, [new(20, 20)], pen, new SolidPaint(Rgba8.Black));
            canvas.StrokePath(new PathBuilder().MoveTo(50, 20).LineTo(50, 20).ToPath(), pen, new SolidPaint(Rgba8.Black));
            canvas.StrokePath(new PathBuilder().MoveTo(80, 20).ToPath(), pen, new SolidPaint(Rgba8.Black));

            // A pattern that starts in a gap leaves the dot out.
            canvas.StrokePath(new PathBuilder().MoveTo(20, 35).LineTo(20, 35).ToPath(), pen with { Dash = new DashPattern([4, 4], 5) }, new SolidPaint(Rgba8.Black));
        }

        Assert.Equal(Rgba8.Black, image.Row(20)[20]);
        Assert.Equal(Rgba8.Black, image.Row(20)[50]);
        Assert.Equal(Rgba8.White, image.Row(20)[80]);
        Assert.Equal(Rgba8.White, image.Row(35)[20]);
    }

    [Fact]
    public void ALineThroughCffLettersLeavesNoHoles()
    {
        var style = Style(Latin.Value, 100) with { Decoration = new TextDecoration { Lines = TextDecorationLines.LineThrough } };
        TextLayout layout = Paragraph.Create("HHH", Paragraphs(style)).Layout(400);
        using Raster<Rgba8> whole = Fill(layout.ToPath(Vector2.Zero));
        using Raster<Rgba8> line = Fill(layout.Decorations[0].ToPath(Vector2.Zero));
        int covered = 0;
        for (int y = 0; y < line.Height; y++)
        {
            for (int x = 0; x < line.Width; x++)
            {
                if (line.Row(y)[x] == Rgba8.Black)
                {
                    covered++;
                    Assert.Equal(Rgba8.Black, whole.Row(y)[x]);
                }
            }
        }

        Assert.True(covered > 100);

        static Raster<Rgba8> Fill(Path path)
        {
            Raster<Rgba8> image = Raster.Create(220, 140, Rgba8.White);
            using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
            canvas.FillPath(path, new SolidPaint(Rgba8.Black));
            return image;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABevelKeepsToTheCanvasLimits(bool filled)
    {
        var context = EgamiContext.Default with { Limits = new SafetyLimits { MaxPixels = 100_000, MaxTotalBytes = 1_000_000 } };
        using Raster<Rgba8> image = Raster.Create<Rgba8>(300, 300, context);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();

        // A wide bevel on a shape past the canvas is over the pixels; one inside it is under them and over the bytes.
        foreach ((RectF rect, float width) in new[] { (new RectF(-200, -200, 700, 700), 50f), (new RectF(2, 2, 196, 196), 4f) })
        {
            Path shape = Path.Rect(rect);
            var bevel = new Bevel { Width = width };
            Assert.Throws<LimitExceededException>(() =>
            {
                if (filled)
                {
                    canvas.FillBevel(shape, new SolidPaint(Rgba8.Black), bevel);
                }
                else
                {
                    canvas.DrawBevel(shape, bevel);
                }
            });
        }
    }

    [Theory]
    [InlineData("colr1", 4)]
    [InlineData("cbdt", 4)]
    [InlineData("cbdt", 0)]
    public void AColorGlyphAndItsShadowAreSavedInAPicture(string kind, float blur)
    {
        var style = Style(ColorFace(kind), 40) with { Shadows = [new TextShadow(new Vector2(60, 0), blur, new Rgba8(0, 0, 255, 255))] };
        PictureRecorder recorder = new(new RectF(0, 0, 200, 80));
        recorder.DrawTextLayout(Paragraph.Create("\U0001F600", Paragraphs(style)).Layout(100), Vector2.Zero);
        Picture picture = recorder.Finish();
        using MemoryStream file = new();
        picture.Save(file);
        file.Position = 0;
        using Raster<Rgba8> expected = picture.ToRaster<Rgba8>(), actual = Picture.Load(file).ToRaster<Rgba8>();

        // The file holds the shadow as an image, so it matches closely rather than exactly.
        long difference = 0, shadow = 0;
        for (int y = 0; y < 80; y++)
        {
            for (int x = 60; x < 200; x++)
            {
                difference += Math.Abs(expected.Row(y)[x].A - actual.Row(y)[x].A);
                shadow += expected.Row(y)[x].A;
            }
        }

        Assert.True(shadow > 0);
        Assert.True(difference < shadow / 10, $"{difference} of {shadow}");
    }

    private static TextStyle Style(Typeface face, float size)
    {
        FontCollection fonts = new();
        fonts.Add(face);
        return new TextStyle { FontFamilies = [fonts.Families[0]], Size = size };
    }

    private static ParagraphStyle Paragraphs(TextStyle style) => new() { DefaultStyle = style };

    private static Typeface ColorFace(string kind) => Typeface.FromFile(TextTests.FontPath(kind switch
    {
        "colr1" => "derived/NotoColorEmoji-COLRv1-subset.ttf",
        "colr0" => "derived/Twemoji-COLRv0-subset.ttf",
        "sbix" => "derived/Twemoji-sbix.ttf",
        _ => "derived/NotoColorEmoji-CBDT-subset.ttf",
    }));
}
