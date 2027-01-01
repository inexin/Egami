using System.Numerics;

using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Wrapped, right-to-left and stretched text, white space, font changes and fonts by name.</summary>
public class TextRuleTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'";

    private static readonly Lazy<SvgFontOptions> s_fonts = new(() => Options("NotoSans-Regular.ttf", "NotoMono-Regular.ttf"));

    private static string FontFile(string name) => Path.Combine(TestSvg.Root, "tests", "svg", "resvg", "fonts", name);

    private static SvgFontOptions Options(params string[] files)
    {
        FontCollection fonts = new();
        foreach (string file in files)
        {
            fonts.AddFile(FontFile(file));
        }

        return new SvgFontOptions { Collection = fonts, UseSystemFonts = false, DefaultFamily = "Noto Sans" };
    }

    private static SvgDocument Load(string body, SvgFontOptions? fonts = null) =>
        SvgDocument.Parse($"<svg {Ns} width='300' height='200' font-family='Noto Sans' font-size='20'>{body}</svg>", new SvgLoadOptions { Fonts = fonts ?? s_fonts.Value });

    private static List<SvgTextRun> Runs(SvgDocument document)
    {
        List<SvgTextRun> runs = [];
        void Walk(SvgNode n)
        {
            if (n is SvgTextRun run)
            {
                runs.Add(run);
            }
            else if (n is SvgGroup group)
            {
                foreach (SvgNode child in group.Children)
                {
                    Walk(child);
                }
            }
        }

        Walk(document.RenderTree);
        return runs;
    }

    private static List<SvgPath> Paths(SvgDocument document)
    {
        List<SvgPath> paths = [];
        void Walk(SvgNode n)
        {
            if (n is SvgPath path)
            {
                paths.Add(path);
            }
            else if (n is SvgGroup group)
            {
                foreach (SvgNode child in group.Children)
                {
                    Walk(child);
                }
            }
        }

        Walk(document.RenderTree);
        return paths;
    }

    /// <summary>Every glyph's id and where it starts, left to right.</summary>
    private static List<(ushort Glyph, float X, float Y, float Size)> Glyphs(SvgDocument document)
    {
        List<(ushort, float, float, float)> glyphs = [];
        foreach (SvgTextRun run in Runs(document))
        {
            for (int i = 0; i < run.Run.Count; i++)
            {
                Vector2 p = run.Run.Transforms.Length > 0 ? new Vector2(run.Run.Transforms[i].Tx, run.Run.Transforms[i].Ty) : run.Run.Positions[i];
                glyphs.Add((run.Run.Glyphs[i], p.X, p.Y, run.Run.Font.Size));
            }
        }

        return [.. glyphs.OrderBy(g => g.Item2)];
    }

    private static float Width(string text, float size = 20)
    {
        Font font = new(s_fonts.Value.Collection!.Match("Noto Sans", default)!.Value.Typeface, size);
        GlyphBuffer buffer = TextShaper.Shape(text, font).Lines[0].Runs[0].Glyphs;
        float width = 0;
        for (int i = 0; i < buffer.Count; i++)
        {
            width += buffer.Positions[i].XAdvance;
        }

        return width;
    }

    private static (float Left, float Right) Ink(SvgDocument document, int y0 = 0, int y1 = 200)
    {
        using Raster<Rgba8> r = document.Rasterize<Rgba8>();
        int left = int.MaxValue, right = int.MinValue;
        for (int y = y0; y < y1; y++)
        {
            for (int x = 0; x < r.Width; x++)
            {
                if (r.Row(y)[x].A > 128)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
        }

        return (left, right);
    }

    [Theory]
    [InlineData("start", 50, 250)]
    [InlineData("end", 250, 450)]
    public void InlineSizeTextRunsFromXInItsDirection(string anchor, float left, float right)
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load($"<text x='250' y='30' style='inline-size:200px;direction:rtl;text-anchor:{anchor}'>abc</text>"));
        float width = Width("abc");

        // Right to left, start is the right edge of the box and end its left.
        float expected = anchor == "start" ? right - width : left;
        Assert.Equal(expected, glyphs[0].X, 1);
    }

    private const string Box = "<defs><rect id='r' width='200' height='100'/></defs>";

    [Theory]
    [InlineData("underline")]
    [InlineData("overline")]
    [InlineData("line-through")]
    public void TextInAShapeIsDecorated(string line)
    {
        SvgPath path = Assert.Single(Paths(Load($"{Box}<text style='shape-inside:url(#r);text-decoration:{line}'>Hello</text>")));
        Assert.Equal(0, path.Bounds.Left, 1);
        Assert.Equal(Width("Hello"), path.Bounds.Width, 1);
    }

    [Theory]
    [InlineData("rtl", "", true)]
    [InlineData("rtl", "text-align:end", false)]
    [InlineData("rtl", "text-align:left", false)]
    [InlineData("rtl", "text-align:right", true)]
    [InlineData("ltr", "text-align:left", false)]
    [InlineData("ltr", "text-align:end", true)]
    public void TextInAShapeAlignsByItsDirection(string direction, string align, bool atTheRight)
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load($"{Box}<text style='shape-inside:url(#r);direction:{direction};{align}'>abc</text>"));
        Assert.Equal(atTheRight ? 200 - Width("abc") : 0, glyphs[0].X, 1);
    }

    [Fact]
    public void ASmallShapeKeepsItsCorners()
    {
        // In units of a hundredth of the picture, the first line spans the whole rectangle.
        SvgDocument document = SvgDocument.Parse(
            $"<svg {Ns} width='200' height='100' viewBox='0 0 1 0.5' font-family='Noto Sans' font-size='0.05'><defs><rect id='r' x='0.1' y='0.05' width='0.8' height='0.4'/></defs><text style='shape-inside:url(#r)'>x</text></svg>",
            new SvgLoadOptions { Fonts = s_fonts.Value });
        (ushort, float X, float, float) glyph = Assert.Single(Glyphs(document));
        Assert.Equal(0.1f, glyph.X, 3);
    }

    [Fact]
    public void ALargeShapeKeepsItsCorners()
    {
        // The first line is just under the top edge and starts at the left edge.
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load("<defs><rect id='r' x='7' width='10000' height='5000'/></defs><text style='shape-inside:url(#r)'>x</text>"));
        Assert.Equal(7, glyphs[0].X, 2);
    }

    [Theory]
    [InlineData("nonzero", 1)]
    [InlineData("evenodd", 2)]
    public void TextInAShapeFollowsItsFillRule(string rule, int pieces)
    {
        // Two squares overlapping in the middle: with nonzero one area 150 wide, with even-odd the overlap is a hole.
        List<(ushort, float X, float Y, float)> glyphs = Glyphs(Load(
            $"<defs><path id='r' fill-rule='{rule}' d='M0 0H100V40H0Z M50 0H150V40H50Z'/></defs><text style='shape-inside:url(#r)'>mm mm mm mm</text>"));
        float first = glyphs.Min(g => g.Y);
        Assert.Equal(pieces == 1, glyphs.Where(g => g.Y == first).Any(g => g.X > 60 && g.X < 100));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ACombShapedAreaIsCutInTimeWithItsSize()
    {
        System.Text.StringBuilder d = new("M0 0");
        for (int i = 0; i < 30000; i++)
        {
            d.Append("h1v30h-1zm2 0");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = Load($"<defs><path id='r' d='{d}'/></defs><text style='shape-inside:url(#r);font-size:10px;line-height:2'>word</text>").RenderTree;
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
    }

    [Fact]
    public void RightToLeftTextEndsAtItsStart()
    {
        SvgDocument document = Load("<text x='200' y='30' direction='rtl'>abc!</text>");
        List<(ushort Glyph, float X, float Y, float Size)> glyphs = Glyphs(document);
        Assert.Equal(200 - Width("abc!"), glyphs[0].X, 1);

        // The exclamation mark ends the text, on the left.
        Assert.Equal(Glyphs(Load("<text>!</text>"))[0].Glyph, glyphs[0].Glyph);
    }

    [Theory]
    [InlineData("end", 200)]
    [InlineData("middle", -1)]
    public void RightToLeftTextAnchorsByItsDirection(string anchor, float left)
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load($"<text x='200' y='30' direction='rtl' text-anchor='{anchor}'>abc</text>"));
        Assert.Equal(left < 0 ? 200 - (Width("abc") / 2) : left, glyphs[0].X, 1);
    }

    [Theory]
    [InlineData("<text y='20' textLength='200'>ab<tspan fill='red'>cd</tspan>ef</text>")]
    [InlineData("<text y='20' textLength='200'>ab<tspan textLength='60'>cd</tspan>ef</text>")]
    [InlineData("<text y='20' textLength='200' lengthAdjust='spacingAndGlyphs'>ab<tspan>cd</tspan>ef</text>")]
    public void TextLengthCoversTheWholeElement(string text)
    {
        SvgDocument document = Load(text);

        // Stretched glyphs are outlines: the last one, F or f, starts in the last quarter.
        float last = Paths(document).Count > 0 ? Paths(document).Max(p => p.Bounds.Right) : Glyphs(document).Max(g => g.X);
        Assert.InRange(last, 150, 205);

        Assert.InRange(document.RenderTree.Bounds.Width, 199, 205);
    }

    [Fact]
    public void AnInnerTextLengthKeepsItsOwnLength()
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load("<text y='20' textLength='200'>ab<tspan textLength='60'>cd</tspan>ef</text>"));

        // From c to e: the inner element's two characters, spaced to its own length, and the outer space after them.
        float gap = glyphs[1].X - glyphs[0].X - Width("a");
        float inner = 60 + (60 - Width("cd"));
        Assert.Equal(inner + gap, glyphs[4].X - glyphs[2].X, 1);
    }

    [Theory]
    [InlineData("<text y='20' textLength='200' text-decoration='underline'>AB</text>")]
    [InlineData("<text y='20'><tspan textLength='200' text-decoration='underline'>AB</tspan></text>")]
    public void TextLengthEndsItsBoxAndLinesAtTheLastCharacter(string text)
    {
        SvgDocument document = Load(text);
        Assert.Equal(200, document.RenderTree.Bounds.Width, 1);
        Assert.Equal(200, Assert.Single(Paths(document)).Bounds.Right, 1);
    }

    [Fact]
    public void TextAfterATextLengthKeepsItsPlace()
    {
        SvgDocument document = Load("<text y='20'><tspan textLength='100' text-decoration='underline'>AB</tspan>C</text>");
        Assert.Equal(100, Assert.Single(Paths(document)).Bounds.Right, 1);

        // As resvg and Chromium place it: one more space, as between A and B, then C.
        Assert.Equal(100 + (100 - Width("AB")), Glyphs(document)[2].X, 1);
    }

    [Fact]
    public void StretchedGlyphsStayWhereTheyAre()
    {
        SvgDocument document = Load("<text y='50'>AB<tspan textLength='60' lengthAdjust='spacingAndGlyphs' fill='red'>CD</tspan>EF</text>");
        float before = Width("AB");
        List<SvgPath> stretched = Paths(document);
        Assert.InRange(stretched.Min(p => p.Bounds.Left), before - 1, before + 4);
        Assert.InRange(stretched.Max(p => p.Bounds.Right), before + 50, before + 61);
        Assert.Equal(before + 60, Glyphs(document).Single(g => g.Glyph == Glyphs(Load("<text>E</text>"))[0].Glyph).X, 1);
    }

    [Theory]
    [InlineData("<text y='30' style='inline-size:200px;white-space:pre-line'>Hello<tspan> world</tspan></text>")]
    [InlineData("<text y='30' style='inline-size:200px;white-space:pre-line'>Hello <tspan> world</tspan></text>")]
    public void PreLineKeepsOneSpaceBetweenElements(string text)
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load(text));
        List<(ushort, float X, float, float)> plain = Glyphs(Load("<text y='30'>Hello world</text>"));
        Assert.Equal(plain[^1].X, glyphs[^1].X, 1);
    }

    [Theory]
    [InlineData("<text y='20' style='white-space:pre'>a     b</text>")]
    [InlineData("<g style='white-space:pre'><text y='20'>a     b</text></g>")]
    [InlineData("<text y='20'><tspan white-space='pre'>a     b</tspan></text>")]
    public void WhiteSpacePreKeepsSpaces(string body)
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load(body));
        Assert.Equal(Width("a     "), glyphs[^1].X, 1);
    }

    [Fact]
    public void WhiteSpaceNormalOverridesXmlSpace()
    {
        List<(ushort, float X, float, float)> glyphs = Glyphs(Load("<g xml:space='preserve'><text y='20' style='white-space:normal'>a     b</text></g>"));
        Assert.Equal(Width("a "), glyphs[^1].X, 1);
    }

    [Theory]
    [InlineData("<text y='50' font-family='Noto Mono'>f<tspan font-family='Amiri'>i</tspan></text>", "<text y='50' font-family='Noto Mono'>f</text>", "<text y='50' font-family='Amiri'>i</text>")]
    [InlineData("<text y='50' font-family='Amiri'>of<tspan font-size='40'>fice</tspan></text>", "<text y='50' font-family='Amiri'>of</text>", "<text y='50' font-family='Amiri' font-size='40'>fice</text>")]
    public void AFontChangeBreaksALigature(string text, string first, string second)
    {
        SvgFontOptions fonts = Options("NotoSans-Regular.ttf", "NotoMono-Regular.ttf", "Amiri-Regular.ttf");
        List<(ushort Glyph, float X, float Y, float Size)> glyphs = Glyphs(Load(text, fonts));
        List<(ushort Glyph, float X, float Y, float Size)> expected = [.. Glyphs(Load(first, fonts)), .. Glyphs(Load(second, fonts))];
        Assert.Equal(expected.Select(g => (g.Glyph, g.Size)).Order(), glyphs.Select(g => (g.Glyph, g.Size)).Order());
    }

    [Fact]
    public void ARightToLeftLigatureCutByAFontChangeKeepsEachPieceInOrder()
    {
        FontCollection collection = new();
        collection.AddFile(Path.Combine(TestSvg.Root, "tests", "fonts", "shaping", "NotoSansArabic-Regular.ttf"));
        SvgFontOptions fonts = new() { Collection = collection, UseSystemFonts = false, DefaultFamily = "Noto Sans Arabic" };
        const string Rest = "&#x644;&#x644;&#x651;&#x670;&#x647;";

        List<(ushort Glyph, float X, float Y, float Size)> split = Glyphs(Load($"<text x='200' y='50' font-family='Noto Sans Arabic'>&#x627;<tspan font-size='30'>{Rest}</tspan></text>", fonts));
        List<(ushort Glyph, float X, float Y, float Size)> alone = Glyphs(Load($"<text x='200' y='50' font-family='Noto Sans Arabic' font-size='30'>{Rest}</text>", fonts));

        Assert.Equal(alone.Select(g => g.Glyph), split.Where(g => g.Size == 30).Select(g => g.Glyph));
    }

    [Fact]
    public void AnUnquotedLocalNameMayHaveSeveralWords()
    {
        // The name of a face in the collection, under a family of the document's own.
        SvgDocument document = Load("<style>@font-face { font-family: Own; src: local(Noto Mono) }</style><text y='30' font-family='Own'>i</text>");
        Assert.Equal("Noto Mono", Assert.Single(Runs(document)).Run.Font.Typeface.FamilyName);
    }

    [Theory]
    [InlineData("NotoColorEmojiCBDT.subset.ttf", "&#x1F600;", "opacity='0.5'")]
    [InlineData("NotoColorEmojiCBDT.subset.ttf", "&#x1F600;", "style='mix-blend-mode:multiply'")]
    [InlineData("NotoColorEmojiCOLR.subset.ttf", "&#x1F436;", "opacity='0.5'")]
    public void ColorGlyphsShowThroughALayer(string font, string emoji, string attribute)
    {
        SvgFontOptions fonts = Options(font);
        string family = fonts.Collection!.Families[0].Name;
        SvgDocument Emoji(string extra) => Load($"<text x='10' y='100' font-size='80' font-family='{family}' {extra}>{emoji}</text>", fonts);
        (float Left, float Right) plain = Ink(Emoji(""));
        Assert.True(plain.Right - plain.Left > 50, "the glyph draws on its own");

        using Raster<Rgba8> layered = Emoji(attribute).Rasterize<Rgba8>();
        using Raster<Rgba8> alone = Emoji("").Rasterize<Rgba8>();
        int solid = attribute.StartsWith("opacity", StringComparison.Ordinal) ? 100 : 200;
        for (int y = 0; y < layered.Height; y++)
        {
            for (int x = 0; x < layered.Width; x++)
            {
                Assert.Equal(alone.Row(y)[x].A > 200, layered.Row(y)[x].A > solid);
            }
        }
    }
}
