using System.Numerics;
using System.Text;

using Egami.Fonts.Layout;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Hub 2.8.7: the ellipsis at the start, in the middle or before a path's file name of the last kept line.</summary>
public sealed class EllipsisPositionTests
{
    private const string Sentence = "The quick brown fox jumps over the lazy dog and then keeps running far away into the hills";
    private const string WindowsPath = @"C:\Users\someone\Documents\Projects\Reports\quarterly-report.pdf";
    private const float Eps = 0.01f;

    private static readonly char Ellipsis = (char)0x2026;

    private static ParagraphStyle Latin(EllipsisPosition position, int? maxLines = 1) =>
        ParagraphTests.Style("NotoSans-Regular.ttf") with { MaxLines = maxLines, EllipsisPosition = position };

    private static FontFamily Cjk => ParagraphTests.Family("derived/NotoSansCJK-layout-subset.otf");

    /// <summary>The ellipsis run of a line: the glyph run of no text.</summary>
    private static LayoutRun EllipsisRun(TextLine line) => Assert.Single(line.Runs, r => r.Length == 0 && r.Glyphs is not null);

    /// <summary>The text runs before the hidden range (the head) and from its end (the tail).</summary>
    private static (List<LayoutRun> Head, List<LayoutRun> Tail) Sides(TextLine line, TextSegment hidden)
    {
        List<LayoutRun> text = [.. line.Runs.Where(r => r.Length > 0)];
        return ([.. text.Where(r => r.Start < hidden.Start)], [.. text.Where(r => r.Start >= hidden.End)]);
    }

    /// <summary>The line's text in logical order, with the ellipsis where it stands for the hidden range.</summary>
    private static string Shown(TextLayout layout, TextLine line)
    {
        StringBuilder shown = new();
        foreach (LayoutRun run in line.Runs.Where(r => r.Kind != LayoutRunKind.Ruby).OrderBy(r => r.Start).ThenBy(r => r.Length))
        {
            shown.Append(run.Length == 0 && run.Glyphs is not null ? Ellipsis.ToString() : layout.Paragraph.Text.Substring(run.Start, run.Length));
        }

        return shown.ToString();
    }

    [Fact]
    public void EndIsTheDefaultAndUnchanged()
    {
        Assert.Equal(EllipsisPosition.End, ParagraphStyle.Default.EllipsisPosition);
        TextLayout implicitEnd = Paragraph.Create(Sentence, ParagraphTests.Style("NotoSans-Regular.ttf") with { MaxLines = 1 }).Layout(200);
        TextLayout explicitEnd = Paragraph.Create(Sentence, Latin(EllipsisPosition.End)).Layout(200);
        Assert.Equal(implicitEnd.HiddenRange, explicitEnd.HiddenRange);
        Assert.Equal(implicitEnd.Lines[0].End, explicitEnd.Lines[0].End);
        Assert.Equal(implicitEnd.Lines[0].Runs.Select(r => (r.Start, r.X)), explicitEnd.Lines[0].Runs.Select(r => (r.Start, r.X)));
    }

    [Theory]
    [InlineData(EllipsisPosition.Start)]
    [InlineData(EllipsisPosition.Middle)]
    [InlineData(EllipsisPosition.Path)]
    public void ALineWithLessThanNoRoomStillGetsItsEllipsis(EllipsisPosition position)
    {
        ParagraphStyle style = Latin(position) with { TextIndent = new(100) };

        TextLayout layout = Paragraph.Create("hello world again", style).Layout(40);

        Assert.True(Assert.Single(layout.Lines).Ellipsized);
        Assert.NotNull(layout.HiddenRange);
    }

    [Fact]
    public void MiddleKeepsBothEndsInEqualShares()
    {
        TextLayout layout = Paragraph.Create(Sentence, Latin(EllipsisPosition.Middle)).Layout(200);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.True(line.Ellipsized);
        Assert.True(hidden.Start > 0 && hidden.End < Sentence.Length);
        Assert.Equal(Sentence.Length, line.End);
        Assert.True(line.Width <= 200 + Eps);

        // Left to right: head, ellipsis, tail; the tail takes at most half the room, the head the rest.
        LayoutRun ellipsis = EllipsisRun(line);
        (List<LayoutRun> head, List<LayoutRun> tail) = Sides(line, hidden);
        Assert.All(head, r => Assert.True(r.X + r.Advance <= ellipsis.X + Eps));
        Assert.All(tail, r => Assert.True(r.X >= ellipsis.X + ellipsis.Advance - Eps));
        float headWidth = head.Sum(r => r.Advance), tailWidth = tail.Sum(r => r.Advance);
        Assert.True(tailWidth <= ((200 - ellipsis.Advance) / 2) + Eps);
        Assert.True(Math.Abs(headWidth - tailWidth) < 16, $"head {headWidth}, tail {tailWidth}");
        Assert.Equal(Sentence[..hidden.Start] + Ellipsis + Sentence[hidden.End..], Shown(layout, line));
    }

    [Fact]
    public void StartShowsTheEndOfTheText()
    {
        TextLayout layout = Paragraph.Create(Sentence, Latin(EllipsisPosition.Start)).Layout(200);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.Equal(0, hidden.Start);
        Assert.True(hidden.End > 0);
        Assert.Equal(Sentence.Length, line.End);
        Assert.True(line.Width <= 200 + Eps);

        // The ellipsis starts the line, the mirror of End, and the tail fills the rest: one more cluster would not fit.
        LayoutRun ellipsis = EllipsisRun(line);
        Assert.Equal(line.Runs.Min(r => r.X), ellipsis.X);
        Assert.Equal(Ellipsis + Sentence[hidden.End..], Shown(layout, line));
        TextLayout wider = Paragraph.Create(Sentence, Latin(EllipsisPosition.Start)).Layout(line.Width + 12);
        Assert.True(wider.HiddenRange!.Value.End < hidden.End);
    }

    [Fact]
    public void LongTextsWalkOnlyTheTailTheyNeed()
    {
        // The tail's boundaries are found near the end only; the cut equals the one on the last sentence alone.
        string text = string.Join(' ', Enumerable.Repeat(Sentence, 200));
        foreach (EllipsisPosition position in new[] { EllipsisPosition.Start, EllipsisPosition.Middle })
        {
            TextLayout layout = Paragraph.Create(text, Latin(position)).Layout(200);
            TextLayout alone = Paragraph.Create(Sentence + " " + Sentence, Latin(position)).Layout(200);
            Assert.Equal(alone.Paragraph.Text.Length - alone.HiddenRange!.Value.End, text.Length - layout.HiddenRange!.Value.End);
            Assert.True(layout.Lines[0].Width <= 200 + Eps);
        }
    }

    [Fact]
    public void PathKeepsTheFileNameWhole()
    {
        TextLayout layout = Paragraph.Create(WindowsPath, Latin(EllipsisPosition.Path)).Layout(250);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.Equal(WindowsPath.LastIndexOf('\\'), hidden.End);
        Assert.True(hidden.Start > 3);
        Assert.True(line.Width <= 250 + Eps);
        Assert.Equal(WindowsPath[..hidden.Start] + Ellipsis + @"\quarterly-report.pdf", Shown(layout, line));

        // Forward slashes separate too.
        string unix = WindowsPath.Replace('\\', '/');
        TextLayout slashes = Paragraph.Create(unix, Latin(EllipsisPosition.Path)).Layout(250);
        Assert.Equal(unix.LastIndexOf('/'), slashes.HiddenRange!.Value.End);
    }

    [Fact]
    public void PathWhoseFileNameDoesNotFitCutsAsMiddle()
    {
        TextLayout path = Paragraph.Create(WindowsPath, Latin(EllipsisPosition.Path)).Layout(120);
        TextLayout middle = Paragraph.Create(WindowsPath, Latin(EllipsisPosition.Middle)).Layout(120);
        Assert.Equal(middle.HiddenRange, path.HiddenRange);
        Assert.True(path.HiddenRange!.Value.End > WindowsPath.LastIndexOf('\\'));

        // Text without a separator cuts as Middle too.
        TextLayout plain = Paragraph.Create(Sentence, Latin(EllipsisPosition.Path)).Layout(200);
        Assert.Equal(Paragraph.Create(Sentence, Latin(EllipsisPosition.Middle)).Layout(200).HiddenRange, plain.HiddenRange);
    }

    [Theory]
    [InlineData(EllipsisPosition.Start)]
    [InlineData(EllipsisPosition.Middle)]
    [InlineData(EllipsisPosition.Path)]
    public void OnlyTheLastKeptLineIsCut(EllipsisPosition position)
    {
        TextLayout full = Paragraph.Create(Sentence + " " + Sentence, Latin(EllipsisPosition.End, null)).Layout(200);
        TextLayout cut = Paragraph.Create(Sentence + " " + Sentence, Latin(position, 2)).Layout(200);
        Assert.Equal(2, cut.Lines.Count);
        Assert.Equal(full.Lines[0].Start, cut.Lines[0].Start);
        Assert.Equal(full.Lines[0].End, cut.Lines[0].End);
        Assert.Equal(full.Lines[0].Width, cut.Lines[0].Width);
        Assert.False(cut.Lines[0].Ellipsized);
        Assert.True(cut.Lines[1].Ellipsized);
        Assert.Equal(full.Lines[1].Start, cut.Lines[1].Start);
        Assert.True(cut.HiddenRange!.Value.Start >= cut.Lines[1].Start);
        Assert.Equal(cut.Paragraph.Text.Length, cut.Lines[1].End);
    }

    [Fact]
    public void MaxHeightCutsTheLastLineThatFits()
    {
        TextLayout layout = Paragraph.Create(Sentence + " " + Sentence, ParagraphTests.Style("NotoSans-Regular.ttf") with
        {
            MaxHeight = 50,
            EllipsisPosition = EllipsisPosition.Middle,
        }).Layout(200);
        Assert.Equal(2, layout.Lines.Count);
        Assert.True(layout.Height <= 50);
        Assert.True(layout.Lines[1].Ellipsized);
        Assert.True(layout.HiddenRange!.Value.End < layout.Paragraph.Text.Length);
    }

    [Theory]
    [InlineData(EllipsisPosition.Start)]
    [InlineData(EllipsisPosition.Middle)]
    [InlineData(EllipsisPosition.Path)]
    public void TheTailNeverCrossesAHardBreak(EllipsisPosition position)
    {
        string text = "first line of the text\nhidden middle paragraph\nthe very last words\n";
        TextLayout layout = Paragraph.Create(text, Latin(position)).Layout(200);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        int lastParagraph = text.LastIndexOf('\n', text.Length - 2) + 1;
        Assert.True(hidden.End >= lastParagraph);
        Assert.True(hidden.Start <= text.IndexOf('\n'));
        Assert.Contains('\n', text[hidden.Start..hidden.End]);
        Assert.Equal(text.Length, line.End);
        Assert.DoesNotContain('\n', Shown(layout, line));
        Assert.EndsWith("words", Shown(layout, line), StringComparison.Ordinal);
    }

    [Fact]
    public void ArabicMiddleRunsRightToLeft()
    {
        string text = string.Concat(Enumerable.Repeat("سلام عليكم يا أصدقاء ", 6)).TrimEnd();
        ParagraphStyle style = ParagraphTests.Style("shaping/NotoSansArabic-Regular.ttf") with { MaxLines = 1, EllipsisPosition = EllipsisPosition.Middle };
        TextLayout layout = Paragraph.Create(text, style).Layout(200);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        LayoutRun ellipsis = EllipsisRun(line);
        Assert.Equal(1, ellipsis.BidiLevel);
        (List<LayoutRun> head, List<LayoutRun> tail) = Sides(line, hidden);
        Assert.NotEmpty(head);
        Assert.NotEmpty(tail);
        Assert.All(head, r => Assert.True(r.X >= ellipsis.X + ellipsis.Advance - Eps));
        Assert.All(tail, r => Assert.True(r.X + r.Advance <= ellipsis.X + Eps));
        Assert.True(line.Width <= 200 + Eps);
    }

    [Fact]
    public void ArabicStartPutsTheEllipsisOnTheRight()
    {
        string text = string.Concat(Enumerable.Repeat("سلام عليكم يا أصدقاء ", 6)).TrimEnd();
        ParagraphStyle style = ParagraphTests.Style("shaping/NotoSansArabic-Regular.ttf") with { MaxLines = 1, EllipsisPosition = EllipsisPosition.Start };
        TextLine line = Paragraph.Create(text, style).Layout(200).Lines[0];
        LayoutRun ellipsis = EllipsisRun(line);
        Assert.Equal(line.Runs.Max(r => r.X), ellipsis.X);
    }

    [Fact]
    public void LatinPathInAHebrewParagraphReadsInOrder()
    {
        // The ellipsis resolves as a neutral between Latin text, so the path keeps its order: C:\Users…\quarterly-report.pdf.
        ParagraphStyle style = ParagraphTests.Style("NotoSans-Regular.ttf", "shaping/NotoSansHebrew-Regular.ttf") with
        {
            MaxLines = 1,
            EllipsisPosition = EllipsisPosition.Path,
            Direction = TextDirection.RightToLeft,
        };
        TextLayout layout = Paragraph.Create(WindowsPath, style).Layout(250);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.Equal(WindowsPath.LastIndexOf('\\'), hidden.End);
        LayoutRun ellipsis = EllipsisRun(line);
        (List<LayoutRun> head, List<LayoutRun> tail) = Sides(line, hidden);
        Assert.NotEmpty(head);
        Assert.All(head, r => Assert.True(r.X + r.Advance <= ellipsis.X + Eps));
        Assert.All(tail, r => Assert.True(r.X >= ellipsis.X + ellipsis.Advance - Eps));
        Assert.Equal(2, ellipsis.BidiLevel);

        // Hebrew text before the path: the paragraph reads right to left and the path still reads in order.
        string mixed = "\u05E7\u05D5\u05D1\u05E5 " + WindowsPath;
        TextLayout hebrew = Paragraph.Create(mixed, style).Layout(250);
        TextSegment cut = hebrew.HiddenRange!.Value;
        LayoutRun e = EllipsisRun(hebrew.Lines[0]);
        (List<LayoutRun> h, List<LayoutRun> t) = Sides(hebrew.Lines[0], cut);
        Assert.All(t, r => Assert.True(r.X >= e.X + e.Advance - Eps));
        Assert.Contains(h, r => r.BidiLevel == 1 && r.X > e.X);
    }

    [Theory]
    [InlineData(EllipsisPosition.Start)]
    [InlineData(EllipsisPosition.Middle)]
    public void ClustersStayWhole(EllipsisPosition position)
    {
        string family = char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F467);
        string accented = "e" + (char)0x301 + "a" + (char)0x308 + (char)0x323;
        string text = string.Concat(Enumerable.Repeat(family + accented + " ", 12));
        foreach (float width in new[] { 60f, 97f, 150f, 211f })
        {
            TextLayout layout = Paragraph.Create(text, Latin(position)).Layout(width);
            TextSegment hidden = layout.HiddenRange!.Value;
            Assert.True(TextSegmenter.IsGraphemeBoundary(text, hidden.Start), $"start {hidden.Start} at {width}");
            Assert.True(TextSegmenter.IsGraphemeBoundary(text, hidden.End), $"end {hidden.End} at {width}");
        }
    }

    [Fact]
    public void PlaceholdersAreKeptOrHiddenWhole()
    {
        RichTextBuilder builder = new();
        for (int i = 0; i < 10; i++)
        {
            builder.Append("word ").AddPlaceholder(new Placeholder(24, 12)).Append(" ");
        }

        RichText rich = builder.ToRichText();
        TextLayout layout = Paragraph.Create(rich, Latin(EllipsisPosition.Middle)).Layout(200);
        TextSegment hidden = layout.HiddenRange!.Value;
        int p = 0;
        for (int i = 0; i < rich.Text.Length; i++)
        {
            if (rich.Text[i] == (char)0xFFFC)
            {
                bool shown = i < hidden.Start || i >= hidden.End;
                Assert.Equal(shown, !layout.PlaceholderRects[p].IsEmpty);
                p++;
            }
        }

        Assert.Equal(10, p);
        Assert.Contains(layout.PlaceholderRects, r => !r.IsEmpty);
        Assert.Contains(layout.PlaceholderRects, r => r.IsEmpty);
    }

    [Fact]
    public void RubyBasesAreKeptOrHiddenWithTheirAnnotations()
    {
        string text = string.Concat(Enumerable.Repeat("の国", 20));
        RubyAnnotation[] ruby = [.. Enumerable.Range(0, 20).Select(i => new RubyAnnotation((2 * i) + 1, 1, "くに"))];
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [Cjk], Size = 20, Language = "ja" },
            MaxLines = 1,
            EllipsisPosition = EllipsisPosition.Middle,
        };
        TextLayout layout = Paragraph.Create(new RichText(text, null, null, ruby), style).Layout(205);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.True(hidden.Start > 0 && hidden.End < text.Length);
        int visible = ruby.Count(a => a.Start + a.Length <= hidden.Start || a.Start >= hidden.End);
        Assert.Equal(visible, line.AnnotationRuns.Count(r => r.Kind == LayoutRunKind.Ruby));
        Assert.All(ruby, a => Assert.False(a.Start < hidden.Start && hidden.Start < a.Start + a.Length));
        Assert.All(ruby, a => Assert.False(a.Start < hidden.End && hidden.End < a.Start + a.Length));
        Assert.True(line.Width <= 205 + Eps);
    }

    [Fact]
    public void VerticalLinesCutAlongTheLine()
    {
        string text = string.Concat(Enumerable.Repeat("の国", 20));
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [Cjk], Size = 20, Language = "ja" },
            WritingMode = WritingMode.VerticalRl,
            MaxLines = 1,
            EllipsisPosition = EllipsisPosition.Middle,
        };
        TextLayout layout = Paragraph.Create(text, style).Layout(200);
        TextLine line = Assert.Single(layout.Lines);
        TextSegment hidden = layout.HiddenRange!.Value;
        Assert.True(line.Ellipsized);
        Assert.True(line.Width <= 200 + Eps);
        int head = hidden.Start, tail = text.Length - hidden.End;
        Assert.True(head > 0 && tail > 0);
        Assert.True(Math.Abs(head - tail) <= 1, $"head {head}, tail {tail}");
        LayoutRun ellipsis = EllipsisRun(line);
        Assert.All(line.Runs.Where(r => r.Length > 0 && r.Start < hidden.Start), r => Assert.True(r.X + r.Advance <= ellipsis.X + Eps));
    }

    [Fact]
    public void JustifiedParagraphsDoNotStretchTheCutLine()
    {
        ParagraphStyle style = Latin(EllipsisPosition.Middle, 2) with { Align = TextAlign.Justify, AlignLast = TextAlignLast.Justify };
        TextLayout justified = Paragraph.Create(Sentence + " " + Sentence, style).Layout(200);
        TextLayout plain = Paragraph.Create(Sentence + " " + Sentence, style with { Align = TextAlign.Start, AlignLast = TextAlignLast.Auto }).Layout(200);
        Assert.Equal(200, justified.Lines[0].Width, 0.01f);
        Assert.Equal(plain.Lines[1].Width, justified.Lines[1].Width);
        Assert.Equal(plain.Lines[1].Runs.Select(r => r.Advance), justified.Lines[1].Runs.Select(r => r.Advance));
    }

    [Fact]
    public void CaretsAndHitsAtTheEllipsisUseTheHiddenRange()
    {
        TextLayout layout = Paragraph.Create(Sentence, Latin(EllipsisPosition.Middle)).Layout(200);
        TextLine line = layout.Lines[0];
        TextSegment hidden = layout.HiddenRange!.Value;
        LayoutRun ellipsis = EllipsisRun(line);
        float middle = (line.Top + line.Bottom) / 2;

        // Positions inside the hidden text sit at the ellipsis; the tail's are its own.
        Assert.Equal(ellipsis.X, layout.GetCaret(new TextPosition(hidden.Start + 1)).Primary.X, 0.01f);
        Assert.Equal(ellipsis.X, layout.GetCaret(new TextPosition(hidden.Start)).Primary.X, 0.01f);
        Assert.Equal(ellipsis.X + ellipsis.Advance, layout.GetCaret(new TextPosition(hidden.End)).Primary.X, 0.01f);
        Assert.Equal(0, layout.GetLineAt(hidden.End + 1));

        // The ellipsis's leading half hits the hidden range's start, its trailing half its end.
        Assert.Equal(hidden.Start, layout.HitTest(new Vector2(ellipsis.X + (ellipsis.Advance * 0.2f), middle)).Index);
        Assert.Equal(hidden.End, layout.HitTest(new Vector2(ellipsis.X + (ellipsis.Advance * 0.8f), middle)).Index);

        // Selection covers the shown text only.
        IReadOnlyList<TextBounds> rects = layout.GetSelectionRects(0, Sentence.Length);
        Assert.Equal(2, rects.Count);
        Assert.Equal(line.Width - ellipsis.Advance, rects.Sum(r => r.Right - r.Left), 0.05f);
        Assert.True(rects[0].Right <= ellipsis.X + Eps && rects[1].Left >= ellipsis.X + ellipsis.Advance - Eps);
    }

    [Fact]
    public void StartHitsAndCarets()
    {
        TextLayout layout = Paragraph.Create(Sentence, Latin(EllipsisPosition.Start)).Layout(200);
        TextSegment hidden = layout.HiddenRange!.Value;
        LayoutRun ellipsis = EllipsisRun(layout.Lines[0]);
        float middle = (layout.Lines[0].Top + layout.Lines[0].Bottom) / 2;
        Assert.Equal(ellipsis.X, layout.GetCaret(new TextPosition(0)).Primary.X, 0.01f);
        Assert.Equal(0, layout.HitTest(new Vector2(ellipsis.X + 0.5f, middle)).Index);
        Assert.Equal(hidden.End, layout.HitTest(new Vector2(ellipsis.X + ellipsis.Advance - 0.5f, middle)).Index);
    }

    [Fact]
    public void RandomTextKeepsTheRules()
    {
        string[] pieces =
        [
            "word ", "longerword ", "\u05E9\u05DC\u05D5\u05DD ", "\u0633\u0644\u0627\u0645 ", "\\", "/", "\n", "e" + (char)0x301,
            char.ConvertFromUtf32(0x1F469) + (char)0x200D + char.ConvertFromUtf32(0x1F467), "\t", "12.5 ", "(x) ",
        ];
        ParagraphStyle baseStyle = ParagraphTests.Style("NotoSans-Regular.ttf", "shaping/NotoSansHebrew-Regular.ttf", "shaping/NotoSansArabic-Regular.ttf");
        Random random = new(2807);
        EllipsisPosition[] positions = [EllipsisPosition.Start, EllipsisPosition.Middle, EllipsisPosition.Path];
        for (int n = 0; n < 600; n++)
        {
            StringBuilder builder = new();
            int count = random.Next(1, 40);
            for (int i = 0; i < count; i++)
            {
                builder.Append(pieces[random.Next(pieces.Length)]);
            }

            string text = builder.ToString();
            float width = random.Next(0, 4) == 0 ? float.PositiveInfinity : random.Next(0, 300);
            ParagraphStyle style = baseStyle with
            {
                MaxLines = random.Next(1, 4),
                EllipsisPosition = positions[random.Next(positions.Length)],
                Direction = random.Next(3) switch { 0 => TextDirection.LeftToRight, 1 => TextDirection.RightToLeft, _ => TextDirection.Auto },
            };
            string label = $"#{n} {style.EllipsisPosition} lines {style.MaxLines} width {width}";
            TextLayout layout = Paragraph.Create(text, style).Layout(width);
            if (layout.HiddenRange is not TextSegment hidden || layout.Lines.Count == 0)
            {
                continue;
            }

            TextLine last = layout.Lines[^1];
            Assert.True(last.Ellipsized, label);
            LayoutRun ellipsis = EllipsisRun(last);
            Assert.True(hidden.Length > 0, label);
            Assert.True(hidden.Start >= last.Start, label);
            Assert.Equal(hidden.Start, ellipsis.Start);
            Assert.True(TextSegmenter.IsGraphemeBoundary(text, hidden.Start), label);
            Assert.True(TextSegmenter.IsGraphemeBoundary(text, hidden.End), label);
            Assert.All(last.Runs.Where(r => r.Length > 0), r => Assert.True(r.Start + r.Length <= hidden.Start || r.Start >= hidden.End, label));
            if (float.IsFinite(width) && width >= 40)
            {
                Assert.True(last.Width <= width + Eps, $"{label}: {last.Width}");
            }

            for (int i = 0; i <= text.Length; i++)
            {
                _ = layout.GetCaret(new TextPosition(i));
            }

            _ = layout.HitTest(new Vector2(ellipsis.X + 1, last.Top + 1));
            _ = layout.GetSelectionRects(0, text.Length);
        }
    }
}
