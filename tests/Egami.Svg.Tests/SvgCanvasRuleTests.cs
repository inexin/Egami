using System.Globalization;
using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

using static Egami.Svg.Tests.SvgCanvasTests;

using Path = Egami.Drawing.Path;

namespace Egami.Svg.Tests;

/// <summary>What SvgCanvas writes where the plain form of a call would draw differently from a raster canvas.</summary>
public class SvgCanvasRuleTests
{
    private static readonly Rgba8 s_black = new(0, 0, 0, 255);

    private static Typeface Noto { get; } = Typeface.FromFile(FontPath("NotoSans-Regular.ttf"));

    [Fact]
    public void EmboldenedOutlinesAreNotShared()
    {
        (_, SvgDocument doc) = Write(c =>
        {
            c.DrawText("A", new Vector2(10, 50), new Font(Noto, 40) { Embolden = 0.5f }, s_black);
            c.DrawText("A", new Vector2(50, 50), new Font(Noto, 40) { Embolden = 3 }, s_black);
        });

        Assert.Equal(2, Elements(doc, "path").Select(p => p.Attributes["d"]).Distinct().Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void StopOffsetsKeepTheirPlace(int precision)
    {
        GradientStop[] stops = [new(0, new RgbaF32(1, 0, 0, 1)), new(0.4f, new RgbaF32(1, 1, 1, 1)), new(1, new RgbaF32(0, 0, 1, 1))];
        (_, SvgDocument doc) = Write(
            c => c.FillRect(new RectF(0, 0, 100, 80), new LinearGradient(Vector2.Zero, new Vector2(100, 0), stops)),
            new SvgWriteOptions { Precision = precision });

        Assert.Equal(["0", "0.4", "1"], Elements(doc, "stop").Select(s => s.Attributes["offset"]!));
    }

    [Fact]
    public void APictureTileScaledUpKeepsItsSize()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 1, 1));
        recorder.FillRect(new RectF(0, 0, 0.2f, 0.2f), s_black);
        Picture picture = recorder.Finish();
        PicturePaint paint = new(picture)
        {
            Tile = new RectF(0, 0, 1f / 3, 1f / 3),
            TileX = TileMode.Repeat,
            TileY = TileMode.Repeat,
            LocalMatrix = Matrix3x2.CreateScale(300),
        };
        (_, SvgDocument doc) = Write(c => c.FillRect(new RectF(0, 0, 1000, 50), paint));

        double width = double.Parse(Assert.Single(Elements(doc, "pattern")).Attributes["width"]!, CultureInfo.InvariantCulture);
        Assert.Equal(100, width * 300, 0.01);
    }

    [Fact]
    public void PlacementsInsideAPictureDrawnLargerKeepTheirDecimals()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 1, 1));
        recorder.Translate(0.0004f, 0);
        recorder.FillRect(new RectF(0, 0, 0.1f, 0.1f), s_black);
        Picture picture = recorder.Finish();
        (string text, _) = Write(c =>
        {
            c.Scale(1000);
            c.DrawPicture(picture);
        });

        Assert.Contains("translate(0.0004 0)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0.005859375f)]
    [InlineData(3, 1e-7f)]
    public void SmallScalesKeepSignificantDigits(int precision, float scale)
    {
        (_, SvgDocument doc) = Write(
            c =>
            {
                c.Scale(scale);
                c.FillRect(new RectF(0, 0, 10 / scale, 10 / scale), s_black);
            },
            new SvgWriteOptions { Precision = precision });

        string transform = Assert.Single(Elements(doc, "path")).Attributes["transform"]!;
        float written = float.Parse(transform["matrix(".Length..].Split(' ')[0], CultureInfo.InvariantCulture);
        Assert.Equal(1, written / scale, 1e-6f);
    }

    [Fact]
    public void SmallUnitsOnALargeScaleAreNotRoundedAway()
    {
        (_, SvgDocument doc) = Write(c =>
        {
            c.Scale(1000);
            c.StrokePath(Path.Line(new Vector2(0.0125f, 0.0125f), new Vector2(0.0875f, 0.0125f)), new Stroke(0.0004f) { Dash = new DashPattern([0.0051f, 0.0022f]) }, s_black);
            c.FillRect(new RectF(0, 0, 0.1f, 0.08f), new LinearGradient(new Vector2(0.0123f, 0), new Vector2(0.0456f, 0), new RgbaF32(1, 0, 0, 1), new RgbaF32(0, 0, 1, 1)));
        });

        SvgElement line = Elements(doc, "path").First(p => p.Attributes["stroke"] is not null);
        Assert.Equal("M0.0125 0.0125 L0.0875 0.0125", line.Attributes["d"]);
        Assert.Equal("0.0004", line.Attributes["stroke-width"]);
        Assert.Equal("0.0051 0.0022", line.Attributes["stroke-dasharray"]);
        SvgElement gradient = Assert.Single(Elements(doc, "linearGradient"));
        Assert.Equal("0.0123", gradient.Attributes["x1"]);
        Assert.Equal("0.0456", gradient.Attributes["x2"]);
    }

    [Fact]
    public void HairlineDashesAreScaledWithTheCanvas()
    {
        (_, SvgDocument doc) = Write(c =>
        {
            c.Scale(10);
            c.StrokePath(Path.Line(Vector2.Zero, new Vector2(10, 0)), Stroke.Hairline with { Dash = new DashPattern([4, 2], 1) }, s_black);
        });

        SvgElement line = Assert.Single(Elements(doc, "path"));
        Assert.Equal("40 20", line.Attributes["stroke-dasharray"]);
        Assert.Equal("10", line.Attributes["stroke-dashoffset"]);
    }

    [Fact]
    public void ADifferenceClipIsCutInDeviceUnits()
    {
        (_, SvgDocument doc) = Write(c =>
        {
            c.Scale(1000);
            c.ClipRect(new RectF(0.05f, 0.05f, 0.004f, 0.004f), ClipOp.Difference);
            c.FillRect(new RectF(0, 0, 0.1f, 0.08f), s_black);
        });

        string clip = Assert.Single(Assert.Single(Elements(doc, "clipPath")).Elements("path")).Attributes["d"]!;
        Assert.Contains("54", clip, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("glyphs")]
    [InlineData("text")]
    [InlineData("picture")]
    [InlineData("image")]
    [InlineData("part")]
    public void ABlendModeIsOnTheOutermostElementOfAClip(string what)
    {
        SolidPaint paint = new(new RgbaF32(0, 1, 1, 1)) { BlendMode = BlendMode.Multiply };
        using Raster<Rgba8> image = Raster.Create(4, 4, new Rgba8(0, 255, 255, 255));
        PictureRecorder recorder = new(new RectF(0, 0, 10, 10));
        recorder.FillRect(new RectF(0, 0, 10, 10), s_black);
        Picture picture = recorder.Finish();
        (_, SvgDocument doc) = Write(
            c =>
            {
                c.ClipRect(new RectF(5, 5, 40, 40));
                c.Scale(2);
                switch (what)
                {
                    case "path":
                        c.FillRect(new RectF(0, 0, 10, 10), paint);
                        break;
                    case "glyphs" or "text":
                        c.DrawText("A", new Vector2(5, 15), new Font(Noto, 12), paint);
                        break;
                    case "picture":
                        c.DrawPicture(picture, Matrix3x2.Identity, paint);
                        break;
                    case "image":
                        c.DrawImage(image, new RectF(0, 0, 10, 10), paint: paint);
                        break;
                    default:
                        c.DrawImage(image, new RectF(1, 1, 2, 2), new RectF(0, 0, 10, 10), paint: paint);
                        break;
                }
            },
            new SvgWriteOptions { Text = what == "text" ? SvgTextMode.Text : SvgTextMode.Outlines });

        SvgElement blended = Assert.Single(doc.Root.Descendants(), e => e.Attributes["style"]?.Contains("mix-blend-mode", StringComparison.Ordinal) == true);
        Assert.NotNull(blended.Attributes["clip-path"]);
        Assert.Equal("svg", blended.Parent!.Name);
    }

    [Fact]
    public void AMaskBlurOfAGradientIsAnImage()
    {
        (_, SvgDocument doc) = Write(c => c.FillRect(
            new RectF(10, 10, 60, 40),
            new LinearGradient(new Vector2(10, 0), new Vector2(70, 0), new RgbaF32(1, 0, 0, 1), new RgbaF32(0, 0, 1, 1)) { Blur = new MaskBlur(5) }));

        Assert.Empty(Elements(doc, "feGaussianBlur"));
        Assert.Single(Elements(doc, "image"));
    }

    [Theory]
    [InlineData(BlendMode.Multiply, "mix-blend-mode:multiply", 1)]
    [InlineData(BlendMode.SourceOver, null, 1)]
    [InlineData(BlendMode.Destination, null, 0)]
    public void AFilteredLayerKeepsItsBlendMode(BlendMode mode, string? style, int images)
    {
        (_, SvgDocument doc) = Write(c =>
        {
            c.FillRect(new RectF(0, 0, 100, 80), new Rgba8(255, 255, 0, 255));
            int count = c.SaveLayer(new LayerOptions { BlendMode = mode, Filter = f => f.Blur(2) });
            c.FillRect(new RectF(20, 20, 40, 30), new Rgba8(0, 255, 255, 255));
            c.RestoreToCount(count);
        });

        List<SvgElement> found = Elements(doc, "image");
        Assert.Equal(images, found.Count);
        Assert.All(found, i => Assert.Equal(style, i.Attributes["style"]));
    }

    [Fact]
    public void ABevelInAFilteredLayerIsWritten()
    {
        (_, SvgDocument doc) = Write(c =>
        {
            int count = c.SaveLayer(new LayerOptions { Filter = f => f.Blur(1) });
            c.FillBevel(Path.Rect(new RectF(20, 20, 40, 30)), new SolidPaint(s_black), new Bevel());
            c.RestoreToCount(count);
        });

        using Raster<Rgba8> read = doc.Rasterize<Rgba8>();
        Assert.InRange(read.GetPixel(40, 35).A, (byte)250, byte.MaxValue);
    }

    [Theory]
    [InlineData(SvgImageFormat.Png)]
    [InlineData(SvgImageFormat.Jpeg)]
    public void EmbeddedImagesLeaveTheSourcesMetadataBehind(SvgImageFormat format)
    {
        using Raster<Rgba8> image = Raster.Create(6, 4, new Rgba8(200, 100, 0, 255));
        ExifData exif = new();
        exif.Set(ExifKey.Orientation, (ushort)6);
        image.Metadata.Exif = exif;
        image.Metadata.Text.Add(new TextEntry("Comment", "private note"));
        (_, SvgDocument doc) = Write(c => c.DrawImage(image, new RectF(0, 0, 60, 40)), new SvgWriteOptions { ImageFormat = format });

        using Raster embedded = DecodeHref(Assert.Single(Elements(doc, "image")));
        Assert.Null(embedded.Metadata.Exif);
        Assert.Empty(embedded.Metadata.Text);
        Assert.Equal(6, embedded.Width);
        Assert.NotNull(image.Metadata.Exif);
    }

    [Fact]
    public void RightToLeftTextOfSeveralLinesIsWrittenAsOutlines()
    {
        Typeface hebrew = Typeface.FromFile(FontPath("shaping/NotoSansHebrew-Regular.ttf"));
        (_, SvgDocument doc) = Write(c => c.DrawText("שלום\nעולם", new Vector2(10, 30), new Font(hebrew, 20), s_black), new SvgWriteOptions { Text = SvgTextMode.Text });

        Assert.Empty(Elements(doc, "text"));
        Assert.Equal(8, Elements(doc, "use").Count);
    }

    [Theory]
    [InlineData("alpha beta gamma delta", 200f, 1)] // An ellipsis.
    [InlineData("abc\u00ADdefghij", 60f, 0)] // The hyphen of a soft hyphen.
    public void GlyphsALayoutPutInAreNotWrittenAsSourceText(string text, float width, int maxLines)
    {
        FontCollection fonts = new();
        fonts.Add(Noto);
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 20 },
            MaxLines = maxLines == 0 ? null : maxLines,
        };
        (_, SvgDocument doc) = Write(
            c => c.DrawTextLayout(Paragraph.Create(text, style).Layout(maxLines == 0 ? width : 100), new Vector2(0, 0)),
            new SvgWriteOptions { Text = SvgTextMode.Text });

        string written = string.Concat(Elements(doc, "tspan").Select(s => s.Text));
        Assert.NotEmpty(Elements(doc, "use"));
        Assert.DoesNotContain("delta", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\u00AD", written, StringComparison.Ordinal);
    }

    [Fact]
    public void JustifyingTatweelsAreNotWrittenAsSourceText()
    {
        FontCollection fonts = new();
        fonts.AddFile(FontPath("shaping/NotoSansArabic-Regular.ttf"));
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 20 },
            Align = TextAlign.Justify,
            Justify = TextJustify.Kashida,
        };
        Paragraph paragraph = Paragraph.Create("بسم الله الرحمن الرحيم بسم الله الرحمن الرحيم", style);
        (_, SvgDocument doc) = Write(c => c.DrawTextLayout(paragraph.Layout(150), Vector2.Zero), new SvgWriteOptions { Text = SvgTextMode.Text, EmbedSubset = true });

        // The tatweels are outlines; no text element holds a letter at their place a second time.
        Assert.NotEmpty(Elements(doc, "use"));
        Assert.Equal(paragraph.Layout(150).Lines.Count, Elements(doc, "text").Count);
    }
}
