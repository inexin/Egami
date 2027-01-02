using System.Text;

using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Trimming and widths at line edges, justification beside placeholders, ruby overhang, carets and styles.</summary>
public sealed class TextLayoutDetailTests
{
    private const float Size = 20;

    private static FontFamily Cjk => ParagraphTests.Family("derived/NotoSansCJK-layout-subset.otf");

    private static ParagraphStyle Style => new() { DefaultStyle = new TextStyle { FontFamilies = [Cjk, ParagraphTests.Family("DejaVuSans.ttf")], Size = Size } };

    private static TextLayout Layout(string text, ParagraphStyle style, float width = 1000) => Paragraph.Create(text, style).Layout(width);

    private static List<int> Breaks(string text, string noBreakBefore)
    {
        List<int> result = [];
        foreach (LineBreak b in LineBreaks.Enumerate(text, new LineBreakOptions { NoBreakBefore = noBreakBefore }))
        {
            result.Add(b.Index);
        }

        return result;
    }

    // Where the glyph of a cluster is drawn.
    private static float GlyphX(TextLine line, int cluster)
    {
        foreach (LayoutRun run in line.Runs)
        {
            int at = run.Glyphs is null ? -1 : run.Glyphs.Clusters.ToArray().AsSpan().IndexOf(cluster);
            if (at >= 0)
            {
                return run.Glyphs!.Positions[at].X;
            }
        }

        throw new InvalidOperationException($"No glyph for {cluster}.");
    }

    private static float GlyphY(TextLine line, int cluster)
    {
        foreach (LayoutRun run in line.Runs)
        {
            int at = run.Glyphs is null ? -1 : run.Glyphs.Clusters.ToArray().AsSpan().IndexOf(cluster);
            if (at >= 0)
            {
                return run.Glyphs!.Positions[at].Y;
            }
        }

        throw new InvalidOperationException($"No glyph for {cluster}.");
    }

    [Theory]
    [InlineData('#')]
    [InlineData('%')]
    [InlineData('&')]
    [InlineData('@')]
    [InlineData(0x00A7)]
    [InlineData(0x2030)]
    [InlineData(0xFF05)]
    [InlineData(0xFE6A)]
    public void SymbolsAmongThePunctuationTakeEmphasisMarks(int cp)
    {
        Assert.True(EmphasisTable.TakesMark(cp));
        Assert.False(EmphasisTable.TakesMark('!'));
    }

    [Theory]
    [InlineData("\uFF05")]
    [InlineData("\uFE6A")]
    public void AnEmptyKinsokuSetLetsAPostfixSignStartALine(string sign)
    {
        Assert.Contains(1, Breaks("\u4E94" + sign, ""));
        Assert.DoesNotContain(1, Breaks("\u4E94" + sign, sign));
        Assert.DoesNotContain(1, Breaks("\u4E94\u3000", ""));
    }

    [Fact]
    public void AMarkAfterACombinedUnitIsNotTakenAsTrimmedAgainstIt()
    {
        ParagraphStyle style = Style with { SpacingTrim = TextSpacingTrim.TrimAdjacent, WritingMode = WritingMode.VerticalRl };
        RichText text = new RichTextBuilder()
            .Push(new TextStyle { CombineUpright = TextCombine.All }).Append("1\uFF08").Pop()
            .Append("\u300C\u5927")
            .ToRichText();

        TextLine alone = Layout("\u300C\u5927", style).Lines[0];
        TextLine second = Paragraph.Create(text, style).Layout(1.5f * Size).Lines.Single(line => line.Start == 2);

        Assert.Equal(alone.Width, second.Width, 2);
    }

    [Fact]
    public void AStopBeforeACombinedUnitIsTrimmedAtALineEnd()
    {
        ParagraphStyle style = Style with { SpacingTrim = TextSpacingTrim.TrimAdjacent | TextSpacingTrim.TrimEnd, WritingMode = WritingMode.VerticalRl };
        RichText text = new RichTextBuilder()
            .Append("\u5927\u3002")
            .Push(new TextStyle { CombineUpright = TextCombine.All }).Append("\u201921").Pop()
            .ToRichText();

        TextLine first = Paragraph.Create(text, style).Layout(1.5f * Size).Lines[0];

        Assert.Equal(2, first.Length);
        Assert.Equal(1.5f * Size, first.Width, 2);
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimAdjacent, 40)]
    [InlineData(TextSpacingTrim.TrimAdjacent | TextSpacingTrim.TrimEnd, 30)]
    public void AClosingMarkTrimmedForALargerOneGetsItsHalfBackAtALineEnd(TextSpacingTrim trim, float width)
    {
        RichText text = new RichTextBuilder().Append("\u5927\u300D").Push(new TextStyle { Size = Size * 1.5f }).Append("\u300C\u5927").Pop().ToRichText();

        TextLine first = Paragraph.Create(text, Style with { SpacingTrim = trim }).Layout(width + 1).Lines[0];

        Assert.Equal(2, first.Length);
        Assert.Equal(width, first.Width, 2);
        Assert.Equal(width, first.Runs.Sum(run => run.Advance), 2);
    }

    private static ParagraphStyle RightToLeft => Style with { Direction = TextDirection.RightToLeft, Align = TextAlign.Left };

    [Fact]
    public void AClosingBracketEndingARightToLeftLineGivesUpItsBlankSide()
    {
        TextLine line = Layout("\u05D0\u05D1\u300D", RightToLeft with { SpacingTrim = TextSpacingTrim.TrimEnd }).Lines[0];

        // The bracket is the leftmost glyph, its blank half to its left: it moves left by what the line loses.
        Assert.Equal(Size, GlyphX(line, 1) - GlyphX(line, 2), 2);
    }

    [Theory]
    [InlineData("\u3002")]
    [InlineData("\u3001")]
    [InlineData("\uFF0C")]
    public void AMarkNotMirroredEndingARightToLeftLineStaysInPlace(string mark)
    {
        TextLine line = Layout("\u05D0\u05D1" + mark, RightToLeft with { SpacingTrim = TextSpacingTrim.TrimEnd }).Lines[0];

        // Its ink is in its left half: the next letter takes the blank right half.
        Assert.Equal(Size / 2, GlyphX(line, 1) - GlyphX(line, 2), 2);
        Assert.Equal(0, GlyphX(line, 2), 2);
    }

    [Fact]
    public void AnUprightBracketEndingAVerticalRightToLeftLineStaysInPlace()
    {
        RichText text = new RichTextBuilder().Append("\u05D0\u05D1\u300D \u05D2\u05D3").ToRichText();
        ParagraphStyle style = RightToLeft with { WritingMode = WritingMode.VerticalRl };

        TextLine whole = Paragraph.Create(text, style).Layout(3 * Size).Lines[0];
        TextLine trimmed = Paragraph.Create(text, style with { SpacingTrim = TextSpacingTrim.TrimEnd }).Layout(3 * Size).Lines[0];

        // An upright bracket is not mirrored: its blank half is on the side of the letters already.
        Assert.Equal(GlyphY(whole, 2), GlyphY(trimmed, 2), 2);
        Assert.Equal(GlyphY(whole, 1) - (Size / 2), GlyphY(trimmed, 1), 2);
    }

    [Fact]
    public void AutospaceDroppedAtARightToLeftLineEndLeavesTheLettersInPlace()
    {
        const string Text = "\u05D0\u05D1\u5927\u5927";
        TextLine spaced = Layout(Text, RightToLeft with { Autospace = TextAutospace.IdeographAlpha }, 2 * Size).Lines[0];
        TextLine plain = Layout(Text, RightToLeft, 2 * Size).Lines[0];

        Assert.Equal(GlyphX(plain, 1), GlyphX(spaced, 1), 2);
        Assert.Equal(GlyphX(plain, 0), GlyphX(spaced, 0), 2);
    }

    [Theory]
    [InlineData("\u3002")]
    [InlineData("\u300D")]
    public void AMarkTrimmedForALargerOneGetsItsHalfBackAtARightToLeftLineEnd(string mark)
    {
        RichText text = new RichTextBuilder()
            .Append("\u05D0\u05D1" + mark).Push(new TextStyle { Size = Size * 1.5f }).Append("\u300C\u5927").Pop().ToRichText();

        TextLine trimmed = Paragraph.Create(text, RightToLeft with { SpacingTrim = TextSpacingTrim.TrimAdjacent }).Layout(2 * Size).Lines[0];
        TextLine whole = Paragraph.Create(text, RightToLeft).Layout(2 * Size).Lines[0];

        Assert.Equal(whole.Width, trimmed.Width, 2);
        for (int cluster = 0; cluster < 3; cluster++)
        {
            Assert.Equal(GlyphX(whole, cluster), GlyphX(trimmed, cluster), 2);
        }
    }

    [Fact]
    public void ASoftHyphenEndingTheTextAddsNothingToTheNarrowestWidth()
    {
        Paragraph plain = Paragraph.Create("abc", Style);
        Paragraph soft = Paragraph.Create("abc\u00AD", Style);

        Assert.Equal(plain.IntrinsicWidths.Min, soft.IntrinsicWidths.Min, 2);
    }

    [Theory]
    [InlineData(TextSpacingTrim.TrimStart, "\u300C\u5927\u5927\u5927\u5927\u5927\u5927\u5927", 1)]
    [InlineData(TextSpacingTrim.TrimAdjacent, "\u5927\u300D\u300C\u5927\u5927\u5927\u5927\u5927\u5927\u5927", 2)]
    public void AnEllipsizedLineIsAsWideAsItsPieces(TextSpacingTrim trim, string text, int maxLines)
    {
        ParagraphStyle style = Style with { SpacingTrim = trim, MaxLines = maxLines, Align = TextAlign.Right };

        TextLayout layout = Layout(text, style, 4 * Size);

        foreach (TextLine line in layout.Lines)
        {
            Assert.Equal(line.Runs.Sum(run => run.Advance), line.Width, 2);
            Assert.True(line.Width <= (4 * Size) + 0.01f);
            Assert.Equal(4 * Size, line.Runs.Max(run => run.X + run.Advance), 2);
        }
    }

    [Fact]
    public void JustifyingARightToLeftLinePutsTheGapBetweenALetterAndTheBoxAfterIt()
    {
        RichText text = new RichTextBuilder()
            .Append("\u05D0\u05D1").AddPlaceholder(new Placeholder(10, 10)).Append("\u05D2\u05D3 \u05D4\u05D5\u05D6\u05D7\u05D8\u05D9")
            .ToRichText();
        ParagraphStyle style = Style with { Direction = TextDirection.RightToLeft, Align = TextAlign.Justify, Justify = TextJustify.InterCharacter };
        float natural = Paragraph.Create(text, style with { Align = TextAlign.Left }).Layout(1000).Lines[0].Width;

        TextLine line = Paragraph.Create(text, style).Layout(natural * 0.8f).Lines[0];

        // The second letter is as far from the box after it (to its left) as from the letter before it.
        LayoutRun box = line.Runs.Single(r => r.Kind == LayoutRunKind.Placeholder);
        float letter = Paragraph.Create("\u05D1", style).Layout(1000).Lines[0].Runs[0].Advance;
        float before = GlyphX(line, 0) - (GlyphX(line, 1) + letter);
        float after = GlyphX(line, 1) - (box.X + 10);
        Assert.True(before > 0);
        Assert.Equal(before, after, 2);
    }

    [Theory]
    [InlineData("\u6F22.\u5B57", 2)]
    [InlineData("\u6F22'\u5B57", 2)]
    public void RubyOnBothSidesOfANarrowMarkDoesNotOverlap(string text, int second)
    {
        RubyAnnotation[] ruby = [new(0, 1, "\u304B\u3093\u304B\u3093"), new(second, 1, "\u304B\u3093\u304B\u3093")];

        TextLayout layout = Paragraph.Create(new RichText(text, null, null, ruby), Style).Layout(float.PositiveInfinity);

        Assert.True(layout.GetRubyBounds(0).Right <= layout.GetRubyBounds(1).Left + 0.01f);
    }

    [Fact]
    public void ALineWithRubyBesideANarrowMarkIsAsWideAsItsPieces()
    {
        // The line breaks between the mark and the second base.
        RubyAnnotation[] ruby = [new(1, 1, "\u304B\u3093\u304B\u3093"), new(3, 1, "\u304B\u3093\u304B\u3093")];
        Paragraph paragraph = Paragraph.Create(new RichText("\u5927\u6F22.\u5B57", null, null, ruby), Style);
        float whole = paragraph.Layout(float.PositiveInfinity).Lines[0].Width;

        TextLine first = paragraph.Layout(whole - 1).Lines[0];

        Assert.Equal(first.Runs.Sum(run => run.Advance), first.Width, 2);
    }

    [Fact]
    public void CaretsAndTightSelectionsFollowAShiftedBaseline()
    {
        RichText text = new RichTextBuilder().Append("a").Push(new TextStyle { BaselineShift = -8 }).Append("b").Pop().ToRichText();
        TextLayout layout = Paragraph.Create(text, Style).Layout(1000);

        TextBounds plain = layout.GetSelectionRects(0, 1, SelectionHeight.Tight)[0];
        TextBounds raised = layout.GetSelectionRects(1, 2, SelectionHeight.Tight)[0];

        Assert.Equal(plain.Top - 8, raised.Top, 2);
        Assert.Equal(plain.Bottom - 8, raised.Bottom, 2);
    }

    [Fact]
    public void ASpansFeaturesJoinTheParagraphs()
    {
        TextStyle style = Style.DefaultStyle with { Features = [FontFeature.Parse("liga=0")] };
        RichText text = new RichTextBuilder().Push(new TextStyle { Features = [FontFeature.Parse("kern=0")] }).Append("fi").Pop().ToRichText();

        TextLayout layout = Paragraph.Create(text, Style with { DefaultStyle = style }).Layout(1000);

        Assert.Equal(2, layout.Lines[0].Runs.Sum(run => run.Glyphs!.Count));
    }

    [Fact]
    public void CaretsInALigatureOfLessThanNoWidthDoNotThrow()
    {
        // DejaVu with a GPOS that takes 5,000 units off the advance of its ffi ligature and a GDEF that gives it two carets.
        byte[] font = TestFonts.Bytes("DejaVuSans.ttf");
        ushort ligature = new Font(Typeface.FromMemory(font), Size).Shape("ffi").Glyphs[0];
        byte[] gpos = new Be().U32(0x00010000).U16(10).U16(30).U16(44)
            .U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0)
            .U16(1).Tag("kern").U16(8).U16(0).U16(1).U16(0)
            .U16(1).U16(4).U16(1).U16(0).U16(1).U16(8)
            .U16(1).U16(8).U16(4).U16(-5000).U16(1).U16(1).U16(ligature)
            .ToArray();
        byte[] gdef = new Be().U32(0x00010000).U16(0).U16(0).U16(12).U16(0)
            .U16(6).U16(1).U16(12).U16(1).U16(1).U16(ligature)
            .U16(2).U16(6).U16(10).U16(1).U16(300).U16(1).U16(600)
            .ToArray();
        byte[] changed = LoadableFontTests.WithTable(LoadableFontTests.WithTable(font, "GPOS", gpos), "GDEF", gdef);
        FontCollection fonts = new();
        fonts.Add(Typeface.FromMemory(changed));
        FontFamily family = fonts.Families[0];

        TextLayout layout = Paragraph.Create("ffi", new ParagraphStyle { DefaultStyle = new TextStyle { FontFamilies = [family], Size = Size } }).Layout(1000);

        Caret caret = layout.GetCaret(new TextPosition(1));
        Assert.True(float.IsFinite(caret.Primary.X));
    }

    [Fact]
    public void ADosCodePageNamesAHyphenationFilesEncoding()
    {
        byte[] file = [.. "CP866\n"u8, 0xA0, (byte)'1', 0xA1, (byte)'\n'];

        Hyphenator hyphenator = Hyphenator.Load(new MemoryStream(file), HyphenationFormat.LibHyphen);

        Span<int> points = stackalloc int[4];
        Assert.Equal(1, hyphenator.GetPoints("\u0430\u0431", points, 1, 1));
    }

    [Fact]
    public void PatternLettersOutsideTheBmpAreLowerCased()
    {
        string capitals = "\U0001E900\U0001E9011\U0001E902";
        Hyphenator hyphenator = Hyphenator.FromPatterns(capitals, null, 1, 1);

        Span<int> points = stackalloc int[8];

        Assert.Equal(1, hyphenator.GetPoints("\U0001E900\U0001E901\U0001E902", points, 1, 1));
    }

    [Theory]
    [InlineData("\u0E01", int.MaxValue)]
    [InlineData("\u0E02", int.MaxValue)]
    public void AWordDictionaryAlphabetGapCannotWrap(string first, int gap)
    {
        // Count, longest word and alphabet size, then the first code unit and a gap past every code unit.
        MemoryStream raw = new();
        foreach (int value in (int[])[1, 1, 2, first[0], gap, 0])
        {
            uint v = (uint)value;
            for (; v >= 0x80; v >>= 7)
            {
                raw.WriteByte((byte)(v | 0x80));
            }

            raw.WriteByte((byte)v);
        }

        MemoryStream saved = new();
        WordDictionary.FromWords(["a"]).Save(saved);
        MemoryStream file = new();
        file.Write(saved.ToArray(), 0, 5);
        using (System.IO.Compression.DeflateStream deflate = new(file, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(raw.ToArray());
        }

        file.Position = 0;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => WordDictionary.Load(file));
        Assert.Contains("alphabet", error.Message, StringComparison.Ordinal);
    }
}
