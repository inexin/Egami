using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using Path = System.IO.Path;

namespace Egami.Svg.Tests;

/// <summary>Filters, clips, markers, images, references and text decorations in the cases at the edges.</summary>
public class SvgDrawingDetailTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'";

    private static readonly Lazy<SvgFontOptions> s_fonts = new(() =>
    {
        FontCollection fonts = new();
        foreach (string file in new[] { "NotoSans-Regular.ttf", "NotoMono-Regular.ttf", "NotoSerif-Regular.ttf" })
        {
            fonts.AddFile(Path.Combine(TestSvg.Root, "tests", "svg", "resvg", "fonts", file));
        }

        return new SvgFontOptions { Collection = fonts, UseSystemFonts = false, DefaultFamily = "Noto Sans" };
    });

    private static string Svg(string body, int width = 100, int height = 100) => $"<svg {Ns} width='{width}' height='{height}' font-family='Noto Sans' font-size='20'>{body}</svg>";

    private static SvgDocument Load(string body, int width = 100, int height = 100) =>
        SvgDocument.Parse(Svg(body, width, height), new SvgLoadOptions { Fonts = s_fonts.Value });

    private static byte Alpha(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x].A;

    private static List<T> Nodes<T>(SvgDocument document)
        where T : SvgNode
    {
        List<T> found = [];
        void Walk(SvgNode n)
        {
            if (n is T t)
            {
                found.Add(t);
            }

            if (n is SvgGroup group)
            {
                foreach (SvgNode child in group.Children)
                {
                    Walk(child);
                }
            }
        }

        Walk(document.RenderTree);
        return found;
    }

    private static List<(ushort Glyph, float X, float Y)> Glyphs(SvgDocument document)
    {
        List<(ushort, float, float)> glyphs = [];
        foreach (SvgTextRun run in Nodes<SvgTextRun>(document))
        {
            for (int i = 0; i < run.Run.Count; i++)
            {
                Vector2 p = run.Run.Transforms.Length > 0 ? new Vector2(run.Run.Transforms[i].Tx, run.Run.Transforms[i].Ty) : run.Run.Positions[i];
                glyphs.Add((run.Run.Glyphs[i], p.X, p.Y));
            }
        }

        return [.. glyphs.OrderBy(g => g.Item2)];
    }

    [Theory]
    [InlineData(1e-30f)]
    [InlineData(1e-24f)]
    public void ADeviationTooSmallToBlurLeavesThePixels(float sigma)
    {
        RgbaF32[] pixels = [.. Enumerable.Repeat(new RgbaF32(1, 0, 0, 1), 9)];
        Egami.Svg.Rendering.SvgGaussianBlur.Blur(pixels, 3, 3, sigma, sigma);
        Assert.All(pixels, p => Assert.Equal(1, p.A));
    }

    [Fact]
    public void ThePathPropertyNoneDrawsNothing()
    {
        using Raster<Rgba8> r = Load("<path d='M0 0h10v10z' style='d: none'/>").Rasterize<Rgba8>();
        Assert.Equal(0, Alpha(r, 8, 3));
    }

    [Fact]
    public void AShadowAfterAReferencedFilterReachesWhatThatFilterDrew()
    {
        using Raster<Rgba8> r = Load(
            "<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='200' height='60'><feOffset dx='100'/></filter><rect x='10' y='10' width='20' height='20' style='filter: url(#f) drop-shadow(2px 2px 0 red)'/>",
            200,
            60).Rasterize<Rgba8>();
        Assert.Equal(255, Alpha(r, 120, 20));
    }

    [Theory]
    [InlineData("fill='none'", "")]
    [InlineData("fill='black'", "text-decoration:underline")]
    public void WrappedTextInAClipPathClipsByItsGlyphsAlone(string fill, string decoration)
    {
        static byte[] Draw(string fill, string decoration)
        {
            using Raster<Rgba8> r = Load(
                $"<clipPath id='c'><text x='10' y='30' style='inline-size:120px;{decoration}' {fill}>abc</text></clipPath><rect width='100' height='100' clip-path='url(#c)'/>").Rasterize<Rgba8>();
            byte[] alpha = new byte[100 * 100];
            for (int y = 0; y < 100; y++)
            {
                for (int x = 0; x < 100; x++)
                {
                    alpha[(y * 100) + x] = Alpha(r, x, y);
                }
            }

            return alpha;
        }

        byte[] expected = Draw("", "");
        Assert.Contains((byte)255, expected);
        Assert.Equal(expected, Draw(fill, decoration));
    }

    [Theory]
    [InlineData("xMidYMid meet", 17, 25, 255)]
    [InlineData("xMidYMid meet", 33, 25, 255)]
    [InlineData("xMidYMid slice", 25, 22, 0)]
    public void AMarkerWithAViewBoxClipsToItsViewport(string aspect, int x, int y, byte alpha)
    {
        using Raster<Rgba8> r = Load(
            $"<marker id='m' markerWidth='20' markerHeight='10' markerUnits='userSpaceOnUse' viewBox='0 0 10 10' preserveAspectRatio='{aspect}'><rect x='-5' width='20' height='10'/></marker><path d='M20 20h40' marker-start='url(#m)'/>").Rasterize<Rgba8>();
        Assert.Equal(alpha, Alpha(r, x, y));
    }

    [Fact]
    public void AShapeUsedInAClipPathKeepsItsOwnClip()
    {
        using Raster<Rgba8> r = Load(
            "<clipPath id='half'><rect width='50' height='100'/></clipPath><defs><rect id='s' width='100' height='100' clip-path='url(#half)'/></defs><clipPath id='c'><use href='#s'/></clipPath><rect width='100' height='100' clip-path='url(#c)'/>").Rasterize<Rgba8>();
        Assert.Equal(255, Alpha(r, 25, 50));
        Assert.Equal(0, Alpha(r, 75, 50));
    }

    [Fact]
    public void EverySpanInATextPathStaysOnThePath()
    {
        SvgDocument document = Load("<path id='p' d='M100 0V100' fill='none'/><text><textPath href='#p'><tspan>one</tspan><tspan x='60'>two</tspan></textPath></text>", 200, 100);
        List<(ushort Glyph, float X, float Y)> glyphs = Glyphs(document);
        Assert.Equal(6, glyphs.Count);
        Assert.All(glyphs, g => Assert.Equal(100, g.X, 1));
    }

    [Theory]
    [InlineData("<svg viewBox='0 0 100 100'><svg width='50' height='50' viewBox='0 0 10 10'><rect id='r' width='100%' height='100%'/></svg></svg>")]
    public void DrawingByIdMeasuresAgainstTheElementsSurroundings(string body)
    {
        SvgDocument document = SvgDocument.Parse($"<svg {Ns} width='100' height='100' font-size='10'>{body}</svg>");
        using Raster<Rgba8> r = Raster.Create<Rgba8>(100, 100);
        using (RasterCanvas<Rgba8> canvas = r.CreateCanvas())
        {
            document.Draw(canvas, "r");
        }

        Assert.Equal(255, Alpha(r, 5, 5));
        Assert.Equal(0, Alpha(r, 13, 13));
    }

    [Theory]
    [InlineData("<symbol id='s'><rect width='100%' height='100%'/></symbol>")]
    [InlineData("<defs><svg id='s'><rect width='100%' height='100%'/></svg></defs>")]
    public void FreezingWritesTheSizeOfAUseInPixels(string target)
    {
        SvgDocument document = SvgDocument.Parse(Svg($"{target}<use href='#s' width='50%' height='10'><animate attributeName='width' from='50%' to='40px' dur='1s'/></use>"));
        SvgDocument frozen = document.Freeze(TimeSpan.FromSeconds(0.5));
        Assert.Equal("45", frozen.Root.Descendants().Single(e => e.Name == "use").Attributes["width"]);
    }

    [Fact]
    public void ABrokenImageUsedWithAGradientIsReported()
    {
        string text = Svg("<defs><linearGradient id='g'><stop stop-color='red'/><stop offset='1'/></linearGradient><image id='i' href='data:image/png;base64,AAAA' width='9' height='9'/></defs><use href='#i' fill='url(#g)'/>");
        Assert.Contains(SvgDocument.Parse(text).Warnings, w => w.Id == "Svg.ImageNotLoaded");
        Assert.Throws<SvgException>(() => SvgDocument.Parse(text, new SvgLoadOptions { Strict = true }));
    }

    private static string PngBase64()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        raster.Row(0).Fill(new Rgba8(255, 0, 0, 255));
        using MemoryStream stream = new();
        raster.Save(stream, "png");
        return Convert.ToBase64String(stream.ToArray());
    }

    [Theory]
    [InlineData("%0A")]
    [InlineData("%20")]
    [InlineData("\n")]
    public void PercentEncodedBreaksInBase64DataAreWhiteSpace(string brk)
    {
        string data = PngBase64();
        string wrapped = string.Join(brk, data.Chunk(10).Select(c => new string(c))).Replace("=", "%3D", StringComparison.Ordinal);
        SvgDocument document = SvgDocument.Parse(Svg($"<image href='data:image/png;base64,{wrapped}' width='9' height='9'/>"));
        Assert.Empty(document.Warnings);
        Assert.Single(Nodes<SvgImage>(document));
    }

    [Fact]
    public void AWhiteSpaceInsideAnEscapeInBase64DataIsPassedOver()
    {
        // The first character written as an escape, with a line fold between its two digits.
        string data = PngBase64();
        string hex = ((int)data[0]).ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
        string escaped = $"%{hex[0]}\n{hex[1]}{data[1..]}";
        SvgDocument document = SvgDocument.Parse(Svg($"<image href='data:image/png;base64,{escaped}' width='9' height='9'/>"));
        Assert.Empty(document.Warnings);
        Assert.Single(Nodes<SvgImage>(document));
    }

    [Fact]
    public void AnImageThatFailsInAMeasuringPassIsNotLoadedAgain()
    {
        int calls = 0;
        SvgDocument document = LoadWith(
            "<linearGradient id='g'><stop stop-color='red'/></linearGradient><defs><g id='a'><image href='x.png' width='4' height='4'/></g>"
            + "<g id='b'><use href='#a'/><use href='#a'/><use href='#a'/></g></defs><use href='#b' fill='url(#g)'/>",
            _ =>
            {
                calls++;
                return null;
            });
        Assert.Equal(1, calls);
        Assert.Contains(document.Warnings, w => w.Id == "Svg.ImageNotLoaded");
    }

    private static List<ushort> LastGlyphs(string body, int count) =>
        [.. Nodes<SvgTextRun>(Load(body, 300)).SelectMany(r => Enumerable.Range(0, r.Run.Count).Select(i => r.Run.Glyphs[i])).TakeLast(count)];

    [Theory]
    [InlineData("font-variant:small-caps", "font-kerning:none")]
    [InlineData("font-kerning:none", "font-variant:small-caps")]
    public void EachSpanOfWrappedTextKeepsItsOwnFeatures(string first, string second)
    {
        string body = $"<text y='30' style='inline-size:280px'><tspan style='{first}'>ab </tspan><tspan style='{second}'>cd</tspan></text>";
        Assert.Equal(LastGlyphs($"<text y='30' style='inline-size:280px'><tspan style='{second}'>cd</tspan></text>", 2), LastGlyphs(body, 2));
    }

    [Theory]
    [InlineData("", 4)]
    [InlineData("font-variant-ligatures: none;", 6)]
    public void WrappedTextReadsFontVariantLigatures(string style, int glyphs) =>
        Assert.Equal(glyphs, Nodes<SvgTextRun>(Load($"<text y='30' font-family='Noto Serif' style='{style}inline-size:90px'>office</text>")).Sum(r => r.Run.Count));

    [Fact]
    public void AnOuterUnderlineRunsOnAfterAnInnerFittedSpan()
    {
        SvgDocument document = Load(
            "<text x='0' y='50' textLength='400' text-decoration='underline'><tspan textLength='50' lengthAdjust='spacingAndGlyphs'>ab</tspan>cd</text>",
            500);
        List<RectF> lines = [.. Nodes<SvgPath>(document).Select(p => p.Bounds).Where(b => b.Height < 2).OrderBy(b => b.X)];
        Assert.Equal(2, lines.Count);
        Assert.Equal(lines[1].X, lines[0].Right, 1);
    }

    private static SvgDocument LoadWith(string body, Func<string, byte[]?> files, int width = 100, int height = 100) =>
        SvgDocument.Parse(
            Svg(body, width, height),
            new SvgLoadOptions
            {
                BaseUri = new Uri("file:///t/a.svg"),
                Resolver = uri => files(Path.GetFileName(uri.LocalPath)) is byte[] data ? new MemoryStream(data) : null,
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AUtf16SvgImageIsRead(bool bigEndian)
    {
        Encoding encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        byte[] image = [.. encoding.GetPreamble(), .. encoding.GetBytes($"<svg {Ns} width='10' height='10'><rect width='10' height='10'/></svg>")];
        SvgDocument document = LoadWith("<image href='i.svg' width='10' height='10'/>", _ => image);
        Assert.Empty(document.Warnings);
        using Raster<Rgba8> r = document.Rasterize<Rgba8>();
        Assert.Equal(255, Alpha(r, 5, 5));
    }

    [Theory]
    [InlineData("a.png")]
    [InlineData("a.svg2")]
    public void AnImageThatFailedIsNotDecodedAgain(string name)
    {
        byte[] bad = name == "a.png" ? [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3] : Encoding.UTF8.GetBytes("<svg");
        byte[] good = name == "a.png" ? Convert.FromBase64String(PngBase64()) : Encoding.UTF8.GetBytes($"<svg {Ns} width='4' height='4'/>");
        int calls = 0;
        SvgDocument document = LoadWith($"<image href='{name}'/><image href='./{name}'/>", _ => calls++ == 0 ? bad : good);
        Assert.Empty(Nodes<SvgImage>(document));
    }

    [Fact]
    public void AnImageCutByACycleIsNotReusedWhereThereIsNone()
    {
        static byte[] File(string body) => Encoding.UTF8.GetBytes($"<svg {Ns} width='100' height='100'>{body}</svg>");
        SvgDocument document = LoadWith(
            "<image href='b.svg' width='100' height='100'/><image href='c.svg' x='100' width='100' height='100'/>",
            name => name == "b.svg"
                ? File("<rect width='10' height='10' fill='blue'/><image href='c.svg' width='100' height='100'/>")
                : File("<rect y='90' width='10' height='10' fill='red'/><image href='b.svg' width='100' height='100'/>"),
            200);
        using Raster<Rgba8> r = document.Rasterize<Rgba8>();
        Assert.Equal(255, Alpha(r, 105, 5));
    }

    [Theory]
    [InlineData("condensed", "Noto Mono", "normal", "Noto Sans", "normal", "Noto Sans")]
    [InlineData("normal", "Noto Sans", "condensed", "Noto Mono", "condensed", "Noto Mono")]
    public void AFontFaceIsChosenByItsStretch(string first, string firstFont, string second, string secondFont, string stretch, string expected)
    {
        SvgDocument document = Load(
            $"<style>@font-face {{ font-family: Foo; font-stretch: {first}; src: local('{firstFont}') }} @font-face {{ font-family: Foo; font-stretch: {second}; src: local('{secondFont}') }}</style><text x='0' y='20' font-family='Foo' font-stretch='{stretch}'>i</text>");
        Assert.Equal(expected, Assert.Single(Nodes<SvgTextRun>(document)).Run.Font.Typeface.FamilyName);
    }

    [Theory]
    [InlineData("letter-spacing='2'", 6)]
    [InlineData("style='font-variant-ligatures: none'", 6)]
    [InlineData("style='font-variant-ligatures: no-common-ligatures'", 6)]
    [InlineData("style='font-variant-ligatures: no-common-ligatures no-contextual'", 6)]
    [InlineData("", 4)]
    public void LigaturesGiveWayToLetterSpacing(string attributes, int glyphs) =>
        Assert.Equal(glyphs, Glyphs(Load($"<text x='0' y='20' font-family='Noto Serif' {attributes}>office</text>")).Count);

    [Fact]
    public void EveryCharacterInsideALigatureMovesWhatFollows()
    {
        List<(ushort Glyph, float X, float Y)> plain = Glyphs(Load("<text x='0' y='20' font-family='Noto Serif' style='font-variant-ligatures: none'>fish</text>"));
        List<(ushort Glyph, float X, float Y)> moved = Glyphs(Load("<text x='0' y='20' font-family='Noto Serif' dx='0 5 5 5'>fish</text>"));
        Assert.Equal(4, moved.Count);
        Assert.Equal(15, moved[3].X - plain[3].X, 1);
    }

    [Fact]
    public void AnUnderlineTurnsOnlyWithItsCharacters()
    {
        SvgDocument document = Load("<text x='10' y='30' rotate='45 0' text-decoration='underline'>ABC</text>");
        SvgPath underline = Assert.Single(Nodes<SvgPath>(document));
        Assert.Equal(2, underline.Path.Contours.Count);
    }

    [Fact]
    public void AFittedSpanIsUnderlinedToItsOwnLength()
    {
        SvgDocument document = Load("<text x='0' y='50' textLength='400'><tspan textLength='50' text-decoration='underline'>ab</tspan>cd</text>", 500);
        Assert.Equal(50, Assert.Single(Nodes<SvgPath>(document)).Bounds.Width, 0);
    }

    [Fact]
    public void ATrailingSpaceGoesWhenTheTextAlsoStartsWithOne()
    {
        static float Right(string text) => Glyphs(Load($"<text x='100' y='20' text-anchor='end'>{text}</text>", 200))[^1].X;
        Assert.Equal(Right("Total <tspan>10</tspan>"), Right("\n  Total <tspan>10\n  </tspan>"), 2);
    }
}
