using Egami.Formats;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>Reading and drawing CMX files: 16-bit and 32-bit, both byte orders, packed clip art, fills, outlines, lenses, warnings and broken files.</summary>
public class CmxTests
{
    /// <summary>A drawing of 10 by 5 inches holding a red 2-inch square at the page's centre, drawn as a polycurve or a rectangle.</summary>
    private static byte[] RedSquare(CmxFiles w, bool rectangle = false) => w.Document(
        [w.Rgb(255, 0, 0)],
        [[w.BeginPage(0, 0, 10, 5), rectangle ? w.Rectangle(w.Attributes(w.Solid(1)), 5, 2.5, 2, 2) : w.Square(w.Attributes(w.Solid(1)), 4, 1.5, 2), w.EndPage()]]);

    private static Raster<Rgba8> Draw(byte[] file) => CdrDrawTests.Draw(file);

    /// <summary>A drawing with one of each thing the reader draws, for the fuzz seeds: two pages, a group, every fill, an outline and a lens.</summary>
    internal static byte[] Sampler(CmxFiles w) => w.Document(
        [w.Rgb(255, 0, 0), w.Rgb(0, 0, 255), w.Rgb(0, 160, 0)],
        [
            [
                w.BeginPage(0, 0, 10, 5),
                w.BeginGroup(),
                w.Rectangle(w.Attributes(w.Solid(1), outline: 1), 1.5, 1.5, 2, 1),
                w.Ellipse(w.Attributes(w.Fountain(1, 30, (1, 0), (2, 100)), lens: 600), 4, 1.5, 2, 1),
                w.EndGroup(),
                w.Square(w.Attributes(w.TwoColor(1, 0.25, 1, 3)), 6, 0.5, 1.5),
                w.Polycurve(w.Attributes(w.Fountain(0, 0, (2, 0), (3, 50), (1, 100))), (1, 3, 0), (3, 4.5, 0x40), (5, 3, 0x48)),
                w.Command(88, []),
                w.EndPage(),
            ],
            [w.BeginPage(0, 0, 4, 3), w.Ellipse(w.Attributes(w.Solid(3)), 2, 1.5, 1, 1), w.EndPage()],
        ],
        pens: [w.Pen(0.05)],
        lineStyles: [w.LineStyle(capJoin: 0x11)],
        outlines: [w.Outline(1, 2, 1)],
        patterns: [CmxFiles.Bmp(8, set: true)]);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void EachKindOfFileDrawsTheSquareInPlace(bool wide, bool big)
    {
        byte[] file = RedSquare(new CmxFiles(wide, big));
        VectorDrawing drawing = VectorDrawing.Load(file);

        Assert.Equal(VectorDrawingKind.Cmx, drawing.Kind);
        Assert.Single(drawing.Pages);
        Assert.Equal((720f, 360f), (drawing.Pages[0].Size.X, drawing.Pages[0].Size.Y));
        Assert.Empty(drawing.Warnings);
        using Raster<Rgba8> raster = Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARectangleDrawsLikeTheSquare(bool wide)
    {
        using Raster<Rgba8> raster = Draw(RedSquare(new CmxFiles(wide), rectangle: true));
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void PackedClipArtUnpacks()
    {
        byte[] file = CmxFiles.ClipArt(RedSquare(new CmxFiles(wide: false)));
        Assert.True(VectorFormat.Cmx.Matches(file.AsSpan(0, 16)));
        VectorDrawing drawing = VectorDrawing.Load(file);

        Assert.Equal(VectorDrawingKind.Cmx, drawing.Kind);
        using Raster<Rgba8> raster = Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEllipseFillsItsBoxAndAnOutlineIsStroked(bool wide)
    {
        CmxFiles w = new(wide);
        byte[] file = w.Document(
            [w.Rgb(0, 0, 255), w.Rgb(0, 160, 0)],
            [[w.BeginPage(0, 0, 10, 5), w.Ellipse(w.Attributes(w.Solid(1)), 2.5, 2.5, 3, 3), w.Square(w.Attributes(outline: 1), 6, 1, 3), w.EndPage()]],
            pens: [w.Pen(0.2)],
            lineStyles: [w.LineStyle()],
            outlines: [w.Outline(1, 2, 1)]);
        using Raster<Rgba8> raster = Draw(file);

        Assert.True(CdrDrawTests.Near(raster.GetPixel(25, 25), 0, 0, 255), raster.GetPixel(25, 25).ToString());
        Assert.True(CdrDrawTests.Near(raster.GetPixel(11, 11), 255, 255, 255), raster.GetPixel(11, 11).ToString());
        Assert.True(CdrDrawTests.Near(raster.GetPixel(60, 25), 0, 160, 0, 40), raster.GetPixel(60, 25).ToString());
        Assert.True(CdrDrawTests.Near(raster.GetPixel(75, 25), 255, 255, 255), raster.GetPixel(75, 25).ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALinearFountainRunsAcrossTheObject(bool wide)
    {
        CmxFiles w = new(wide);
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0), w.Rgb(0, 0, 255)],
            [[w.BeginPage(0, 0, 10, 5), w.Rectangle(w.Attributes(w.Fountain(0, 0, (1, 0), (2, 100))), 5, 2.5, 4, 2), w.EndPage()]]);
        using Raster<Rgba8> raster = Draw(file);

        Rgba8 left = raster.GetPixel(31, 25), right = raster.GetPixel(69, 25);
        Assert.True(left.R > 200 && left.B < 60, left.ToString());
        Assert.True(right.B > 200 && right.R < 60, right.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARadialFountainRunsFromTheMiddle(bool wide)
    {
        CmxFiles w = new(wide);
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0), w.Rgb(0, 0, 255)],
            [[w.BeginPage(0, 0, 10, 5), w.Rectangle(w.Attributes(w.Fountain(1, 0, (1, 0), (2, 100))), 5, 2.5, 4, 4), w.EndPage()]]);
        using Raster<Rgba8> raster = Draw(file);

        Rgba8 middle = raster.GetPixel(50, 25), edge = raster.GetPixel(31, 25);
        Assert.NotEqual(middle, edge);
        Assert.True(middle.B > 200 || middle.R > 200, middle.ToString());
        Assert.True(Math.Abs(raster.GetPixel(31, 25).R - raster.GetPixel(68, 25).R) < 30, "a radial fountain is symmetric");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUniformLensMakesTheObjectTranslucent(bool wide)
    {
        CmxFiles w = new(wide);
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0)],
            [[w.BeginPage(0, 0, 10, 5), w.Square(w.Attributes(w.Solid(1), lens: 500), 4, 1.5, 2), w.EndPage()]]);
        VectorDrawing drawing = VectorDrawing.Load(file);
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);

        Assert.Empty(drawing.Warnings);
        Assert.True(CdrDrawTests.Near(raster.GetPixel(50, 25), 255, 128, 128, 16), raster.GetPixel(50, 25).ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APatternFillTakesItsTwoColours(bool wide)
    {
        CmxFiles w = new(wide);
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0), w.Rgb(0, 0, 255)],
            [[
                w.BeginPage(0, 0, 10, 5),
                w.Square(w.Attributes(w.TwoColor(1, 0.5, 1, 2)), 1, 1.5, 2),
                w.Square(w.Attributes(w.TwoColor(2, 0.5, 1, 2)), 6, 1.5, 2),
                w.EndPage(),
            ]],
            patterns: [CmxFiles.Bmp(8, set: true), CmxFiles.Bmp(8, set: false)]);
        using Raster<Rgba8> raster = Draw(file);

        Rgba8 set = raster.GetPixel(20, 25), clear = raster.GetPixel(70, 25);
        Assert.True(CdrDrawTests.Near(set, 0, 0, 255) || CdrDrawTests.Near(set, 255, 0, 0), set.ToString());
        Assert.True(CdrDrawTests.Near(clear, 0, 0, 255) || CdrDrawTests.Near(clear, 255, 0, 0), clear.ToString());
        Assert.NotEqual(set, clear);
    }

    [Fact]
    public void GroupsKeepTheirObjects()
    {
        CmxFiles w = new();
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0)],
            [[w.BeginPage(0, 0, 10, 5), w.BeginGroup(), w.Square(w.Attributes(w.Solid(1)), 4, 1.5, 2), w.EndGroup(), w.EndPage()]]);
        using Raster<Rgba8> raster = Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void TextAndClippingAreWarnedAbout()
    {
        CmxFiles w = new();
        byte[] file = w.Document(
            [w.Rgb(255, 0, 0)],
            [[w.BeginPage(0, 0, 10, 5), w.Command(88, []), w.Command(65, []), w.Square(w.Attributes(w.Solid(1)), 4, 1.5, 2), w.EndPage()]]);
        VectorDrawing drawing = VectorDrawing.Load(file);

        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.ClipSkipped");
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.TextSkipped");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void SeveralPagesAreRead()
    {
        CmxFiles w = new();
        byte[][] page = [w.BeginPage(0, 0, 4, 3), w.EndPage()];
        VectorDrawing drawing = VectorDrawing.Load(w.Document([w.Rgb(0, 0, 0)], [page, page]));

        Assert.Equal(2, drawing.Pages.Count);
        Assert.Equal((288f, 216f), (drawing.Pages[1].Size.X, drawing.Pages[1].Size.Y));
    }

    [Fact]
    public void BrokenFilesFailCleanly()
    {
        CmxFiles w = new();
        byte[] good = RedSquare(w);
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(good.AsMemory(0, 0x60)));

        byte[] noIndex = (byte[])good.Clone();
        noIndex.AsSpan(0x68, 4).Fill(0xFF);
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(noIndex));

        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(w.Document([w.Rgb(0, 0, 0)], [])));

        byte[] clipArt = CmxFiles.ClipArt(RedSquare(new CmxFiles(wide: false)));
        clipArt[^4] ^= 0xFF;
        clipArt[^10] ^= 0xFF;
        Assert.ThrowsAny<EgamiException>(() => VectorDrawing.Load(clipArt));

        // Every cut of a good file loads or fails with Egami's own exceptions.
        for (int length = 16; length < good.Length; length += 7)
        {
            try
            {
                VectorDrawing.Load(good.AsMemory(0, length));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void TheFormatDetectsCmxFilesOnly()
    {
        FormatInfo format = VectorFormat.Cmx;
        Assert.True(format.Matches(RedSquare(new CmxFiles()).AsSpan(0, 16)));
        Assert.True(format.Matches(RedSquare(new CmxFiles(big: true)).AsSpan(0, 16)));
        Assert.False(format.Matches(CdrReadTests.RedSquare(new CdrFiles()).AsSpan(0, 16)));
        Assert.False(format.Matches("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Contains("cmx", format.Extensions);
        Assert.False(VectorFormat.Cdr.Matches(RedSquare(new CmxFiles()).AsSpan(0, 16)));
    }

    [Fact]
    public void RasterLoadDrawsAPageThroughTheFormat()
    {
        byte[] data = RedSquare(new CmxFiles());
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Cmx);

        RasterInfo info = Raster.Probe(data, context);
        Assert.Equal(VectorFormat.Cmx, info.Format);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context, new VectorDecodeOptions { Dpi = 10 });
        CdrDrawTests.AssertRedSquare(raster);
    }
}
