using System.Numerics;

using Egami.Fonts.Layout;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Layout;

/// <summary>What a layout draws and answers: decorations, outlines, carets and boxes.</summary>
public sealed class DrawnLayoutRuleTests
{
    private const float Size = 16;

    private static ParagraphStyle Style(string font) => new()
    {
        DefaultStyle = new TextStyle { FontFamilies = [ParagraphTests.Family(font)], Size = Size },
    };

    private static ParagraphStyle Latin => Style("DejaVuSans.ttf");

    private static ParagraphStyle Cjk => Style("derived/NotoSansCJK-layout-subset.otf");

    [Theory]
    [InlineData(TextDecorationStyle.Dotted)]
    [InlineData(TextDecorationStyle.Dashed)]
    [InlineData(TextDecorationStyle.Wavy)]
    public void PatternedDecorationsEndAtAnyDistance(TextDecorationStyle pattern)
    {
        ParagraphStyle style = Latin with
        {
            Align = TextAlign.Right,
            DefaultStyle = Latin.DefaultStyle with { Decoration = new TextDecoration { Style = pattern, SkipInk = TextDecorationSkipInk.None } },
        };
        TextLayout layout = Paragraph.Create(new string('m', 400), style).Layout(1e9f);

        foreach (DecorationShape shape in layout.Decorations)
        {
            shape.AddTo(new CountingSink());
        }
    }

    [Fact]
    public void PathsHoldRubyText()
    {
        var plain = new CountingSink();
        var annotated = new CountingSink();
        Paragraph.Create("国", Cjk).Layout(1000).ToPath(plain);

        Paragraph.Create(new RichText("国", null, null, [new RubyAnnotation(0, 1, "くに")]), Cjk).Layout(1000).ToPath(annotated);

        Assert.True(annotated.Contours > plain.Contours, $"{annotated.Contours} and {plain.Contours}");
    }

    [Fact]
    public void PathsSlantASynthesizedItalic()
    {
        var upright = new CountingSink();
        var italic = new CountingSink();
        Paragraph.Create("l", Latin).Layout(1000).ToPath(upright);

        ParagraphStyle style = Latin with { DefaultStyle = Latin.DefaultStyle with { FontStyle = FontStyle.Italic } };
        Paragraph.Create("l", style).Layout(1000).ToPath(italic);

        Assert.True(italic.Right > upright.Right + 1, $"{italic.Right} and {upright.Right}");
    }

    [Theory]
    [InlineData(TextDecorationLines.LineThrough)]
    [InlineData(TextDecorationLines.Underline)]
    public void ADecorationFollowsAShiftedBaseline(TextDecorationLines lines)
    {
        TextStyle flat = new() { Size = 10, Decoration = new TextDecoration { Lines = lines } };
        float Top(float shift)
        {
            var rich = new RichText("x2", [new StyleSpan(1, 1, flat with { BaselineShift = shift })]);
            TextLayout layout = Paragraph.Create(rich, Latin).Layout(1000);
            return layout.Decorations[0].Top - layout.Lines[0].Baseline;
        }

        Assert.Equal(Top(0) - 8, Top(-8), 2);
    }

    [Fact]
    public void TheCaretInTextPastALineLimitStandsOnTheLastLine()
    {
        TextLayout layout = Paragraph.Create("hello world foo", Latin with { MaxLines = 1, Ellipsis = null }).Layout(50);

        CaretLine caret = layout.GetCaret(new TextPosition(12)).Primary;

        Assert.True(caret.Bottom > caret.Top);
        Assert.InRange(caret.X, 30, 50);
    }

    [Fact]
    public void LineUpFromHiddenTextStartsFromTheLastLine()
    {
        string text = string.Join('\n', Enumerable.Repeat("abc", 10));
        TextLayout layout = Paragraph.Create(text, Latin with { MaxLines = 3 }).Layout(1000);

        TextPosition up = layout.MoveCaret(new TextPosition(text.Length), CaretMove.LineUp);

        Assert.Equal(1, layout.GetLineAt(up.Index));
    }

    [Fact]
    public void AGlyphHoldingManyCharactersIsMeasuredOnASmallStack()
    {
        // A font with no space glyph: word joiners add to the glyph cluster of the letter before them.
        Typeface face = Typeface.FromMemory(MadeFonts.TrueType([MadeFonts.Triangle(), MadeFonts.Triangle()]));
        var fonts = new FontCollection();
        fonts.Add(face);
        var style = new ParagraphStyle { DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = Size } };
        TextLayout layout = Paragraph.Create("A" + new string('\u2060', 200_000), style).Layout(1000);

        CaretLine caret = default;
        var thread = new Thread(() => caret = layout.GetCaret(new TextPosition(1)).Primary, 256 * 1024);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.True(caret.Bottom > caret.Top);
    }

    [Fact]
    public void ACaretInARightToLeftLigatureStandsAtTheFontsCaret()
    {
        // Alef and bet make one ligature, whose caret the font puts 125 units from its left edge.
        byte[] gsub = new Be().U32(0x00010000).U16(10).U16(30).U16(44)
            .U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0)
            .U16(1).Tag("rlig").U16(8).U16(0).U16(1).U16(0)
            .U16(1).U16(4)
            .U16(4).U16(0).U16(1).U16(8)
            .U16(1).U16(8).U16(1).U16(14).U16(1).U16(1).U16(1).U16(1).U16(4).U16(3).U16(2).U16(2)
            .ToArray();
        byte[] gdef = new Be().U32(0x00010000).U16(0).U16(0).U16(12).U16(0)
            .U16(6).U16(1).U16(12).U16(1).U16(1).U16(3).U16(1).U16(4).U16(1).U16(125)
            .ToArray();
        byte[][] glyphs = [.. Enumerable.Repeat(MadeFonts.Triangle(), 4)];
        (string, byte[])[] tables =
        [
            .. MadeFonts.TrueTypeTables(glyphs).Where(t => t.Tag != "cmap"),
            ("cmap", MadeFonts.Cmap(0x5D0, 2)), ("GSUB", gsub), ("GDEF", gdef),
        ];
        var fonts = new FontCollection();
        fonts.Add(Typeface.FromMemory(MadeFonts.Sfnt(tables)));
        var style = new ParagraphStyle
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 1000 },
            Direction = TextDirection.RightToLeft,
        };
        TextLayout layout = Paragraph.Create("\u05D0\u05D1", style).Layout(500);
        Assert.Equal(1, layout.Lines[0].Runs[0].Glyphs!.Count);

        Assert.Equal(125, layout.GetCaret(new TextPosition(1)).Primary.X, 2);
    }

    [Fact]
    public void PlaceholderBoxesAreTurnedInVerticalText()
    {
        var builder = new RichTextBuilder();
        builder.Append("日本").AddPlaceholder(new Placeholder(Size, Size)).Append("語");
        TextLayout layout = Paragraph.Create(builder.ToRichText(), Cjk with { WritingMode = WritingMode.VerticalRl }).Layout(200);

        TextBounds box = layout.PlaceholderRects[0];

        Assert.Equal(2 * Size, box.Top, 2);
        Assert.Equal(3 * Size, box.Bottom, 2);
        Assert.Equal(Size, box.Right - box.Left, 2);
        Assert.InRange((box.Left + box.Right) / 2, layout.InkBounds.Left, layout.InkBounds.Right);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void OptimalLinesOfOverlongWordsTakeLinearTime()
    {
        ParagraphStyle style = Latin with
        {
            LineFill = LineFill.Optimal,
            LineBreaking = new LineBreakOptions { OverflowWrap = OverflowWrap.BreakWord },
        };
        Paragraph paragraph = Paragraph.Create(string.Concat(Enumerable.Repeat("abcdefghijkl ", 6000)), style);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        paragraph.Layout(45);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"{clock.Elapsed}");
    }

    // Counts contours and keeps the rightmost point; it gives up on a path far longer than any line needs.
    private sealed class CountingSink : IGlyphOutlineSink
    {
        private int _calls;

        public int Contours { get; private set; }

        public float Right { get; private set; } = float.MinValue;

        public void MoveTo(float x, float y)
        {
            Contours++;
            Add(x);
        }

        public void LineTo(float x, float y) => Add(x);

        public void QuadTo(float cx, float cy, float x, float y) => Add(x);

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Add(x);

        public void Close()
        {
        }

        private void Add(float x)
        {
            if (++_calls > 5_000_000)
            {
                throw new InvalidOperationException("The path does not end.");
            }

            Right = Math.Max(Right, x);
        }
    }
}
