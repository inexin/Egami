using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Unicode;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class ParagraphLayout
{
    [Fact]
    public void LineBreakOpportunities()
    {
        #region line-breaks
        // Where lines may end: after spaces and hyphens, and always at the end; a line must end after a newline.
        List<int> breaks = [];
        foreach (LineBreak b in LineBreaks.Enumerate("A well-known fact.\nNext"))
        {
            breaks.Add(b.Index);                       // 2, 7, 13, 19 (mandatory), 23
        }

        // CSS switches: break-all lets letters break like ideographs.
        LineBreakOptions breakAll = new(WordBreak: WordBreak.BreakAll);
        int count = 0;
        foreach (LineBreak b in LineBreaks.Enumerate("word", breakAll))
        {
            count++;                                   // 4: after every letter
        }
        #endregion

        Assert.Equal([2, 7, 13, 19, 23], breaks);
        Assert.Equal(4, count);
    }
    [Fact]
    public void RichTextParagraph()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        #region rich-text
        // Font families come from a collection; later families cover what the first lacks.
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSansArabic-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily latin);
        fonts.TryGetFamily("Noto Sans Arabic", out FontFamily arabic);

        // Styles nest: the inner span keeps the outer one's size and adds a color and an underline.
        RichText text = new RichTextBuilder()
            .Append("Peace is ")
            .Push(new TextStyle { Size = 20 })
            .Append("\u0633\u0644\u0627\u0645 ")
            .Push(new TextStyle { Color = new Rgba8(200, 30, 30, 255), Decoration = new TextDecoration() })
            .Append("in Arabic")
            .Pop()
            .Pop()
            .AddPlaceholder(new Placeholder(16, 16, PlaceholderAlignment.Middle))
            .ToRichText();

        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [latin, arabic], Size = 16, LineHeight = LineHeight.Multiple(1.4f) },
            Align = TextAlign.Justify,
            LineBreaking = new LineBreakOptions(WordBreak: WordBreak.Normal),
        };

        // Shaped once: lay it out at any width later.
        Paragraph paragraph = Paragraph.Create(text, style);
        #endregion

        Assert.Equal(text.Text, paragraph.Text);
        Assert.Equal(2, text.Spans.Count);
    }

    [Fact]
    public void LayoutAtAWidth()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        #region layout
        ParagraphStyle style = new() { DefaultStyle = new TextStyle { FontFamilies = [family], Size = 16 } };
        Paragraph paragraph = Paragraph.Create("A paragraph is shaped once and laid out at any width.", style);

        // Each width gives an immutable layout: lines of glyph runs, positioned from the box's top-left corner.
        TextLayout narrow = paragraph.Layout(120);
        TextLayout wide = paragraph.Layout(400);
        foreach (TextLine line in narrow.Lines)
        {
            string text = paragraph.Text[line.Start..line.End];   // the line's text, its trailing space included
            float baseline = line.Baseline;                        // y of the baseline
            foreach (LayoutRun run in line.Runs)
            {
                GlyphRun? glyphs = run.Glyphs;                     // glyphs at their layout positions
            }
        }

        // No wrapping: the box is as wide as the longest line.
        TextLayout unbounded = paragraph.Layout(float.PositiveInfinity);
        #endregion

        Assert.True(narrow.Lines.Count > wide.Lines.Count);
        Assert.Single(unbounded.Lines);
    }

    [Fact]
    public void FlowAcrossColumns()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        ParagraphStyle style = new() { DefaultStyle = new TextStyle { FontFamilies = [family], Size = 12 } };
        Paragraph paragraph = Paragraph.Create(string.Join(' ', Enumerable.Repeat("Text flows from one column into the next.", 8)), style);
        #region flow
        // One line at a time, each at its own width: two columns of four lines, the second wrapping around an image.
        LineFlow flow = paragraph.CreateFlow();
        List<TextLine> first = [], second = [];
        while (first.Count < 4 && flow.NextLine(150) is TextLine line)
        {
            first.Add(line);
        }

        while (flow.NextLine(second.Count < 2 ? 90 : 150) is TextLine line)
        {
            second.Add(line);                                     // narrower beside the image
        }
        #endregion

        Assert.Equal(4, first.Count);
        Assert.True(flow.IsComplete);
    }

    [Fact]
    public void CaretsAndSelection()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        ParagraphStyle style = new() { DefaultStyle = new TextStyle { FontFamilies = [family] } };
        TextLayout layout = Paragraph.Create("Click anywhere in this text to place a caret.", style).Layout(160);
        #region carets
        // A click: the nearest caret position, then where to draw the caret.
        TextPosition position = layout.HitTest(new System.Numerics.Vector2(40, 30));
        Caret caret = layout.GetCaret(position);
        CaretLine bar = caret.Primary;                     // x, top and bottom; Secondary at a bidi boundary

        // Arrow keys: logical moves, and line moves that keep the column.
        TextPosition right = layout.MoveCaret(position, CaretMove.NextGrapheme);
        TextPosition down = layout.MoveCaret(position, CaretMove.LineDown, preferredX: bar.X);

        // A selection: rectangles to fill, one per visually contiguous piece on each line.
        IReadOnlyList<TextBounds> highlight = layout.GetSelectionRects(position.Index, down.Index);
        Egami.Fonts.Unicode.TextSegment word = layout.GetWordBoundary(position.Index); // double-click
        #endregion

        Assert.True(highlight.Count >= 1);
        Assert.True(right.Index > position.Index);
        Assert.True(word.Length > 0);
    }

    [Fact]
    public void SentenceCarets()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        #region sentence-carets
        // With English abbreviations, "Mr. Smith" does not end a sentence; Ctrl+Down and Ctrl+Up move by sentence.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family] },
            SentenceAbbreviations = Egami.Fonts.Unicode.SentenceAbbreviations.ForLanguage("en"),
        };
        TextLayout layout = Paragraph.Create("Mr. Smith is here. He waits.", style).Layout(300);
        Egami.Fonts.Unicode.TextSegment sentence = layout.GetSentenceBoundary(5);  // "Mr. Smith is here. " (triple-click)
        TextPosition next = layout.MoveCaret(new TextPosition(0), CaretMove.NextSentence); // 19, before "He"
        TextPosition back = layout.MoveCaret(next, CaretMove.PreviousSentence);            // 0
        #endregion

        Assert.Equal(new Egami.Fonts.Unicode.TextSegment(0, 19), sentence);
        Assert.Equal(19, next.Index);
        Assert.Equal(0, back.Index);
    }

    [Fact]
    public void Decorations()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        #region decorations
        TextStyle underlined = new()
        {
            FontFamilies = [family],
            Decoration = new TextDecoration { Lines = TextDecorationLines.Underline, Style = TextDecorationStyle.Wavy },
        };
        TextLayout layout = Paragraph.Create("Typography, quickly", new ParagraphStyle { DefaultStyle = underlined }).Layout(400);

        foreach (DecorationShape line in layout.Decorations)
        {
            // Top and Thickness place the line; Segments skip the descenders of y, p, g and q.
            System.Console.WriteLine($"{line.Line} at {line.Top}: {line.Segments.Count} pieces");
        }

        // Or everything as outlines, to fill with any path renderer.
        PathRecorder path = new();
        layout.ToPath(path);
        #endregion

        Assert.True(layout.Decorations[0].Segments.Count > 1);
        Assert.True(path.Count > 0);
    }

    [Fact]
    public void DrawParagraphs()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSans-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans", out FontFamily family);
        using Raster<Rgba8> image = Raster.Create<Rgba8>(320, 200);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.Clear(Rgba8.White);
        #region draw
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle
            {
                FontFamilies = [family],
                Size = 18,
                Color = new Rgba8(30, 30, 60, 255),
                Shadows = [new TextShadow(new System.Numerics.Vector2(1, 1), 2, new Rgba8(0, 0, 0, 80))],
            },
            Align = TextAlign.Justify,
        };

        // One call: wrap into a box, centred across the lines.
        TextLayout boxed = canvas.DrawText("Paragraphs wrap, justify and drop shadows.", new RectF(10, 10, 300, 80), style, VerticalAlign.Center);

        // Or lay out once and draw where needed, skipping lines outside the visible part.
        TextLayout layout = Paragraph.Create("Laid out once, drawn many times.", style).Layout(300);
        canvas.DrawTextLayout(layout, new System.Numerics.Vector2(10, 110), visibleRect: new RectF(0, 0, 320, 200));

        // Inline placeholders (an icon, a badge) are drawn by a painter called with each one's box.
        canvas.DrawTextLayout(layout, new System.Numerics.Vector2(10, 130), placeholderPainter: (c, index, box) => c.FillRoundRect(new RoundRect(box, 3), new Rgba8(200, 60, 40, 255)));

        // The same text as one path: glyphs and decorations.
        Egami.Drawing.Path outline = layout.ToPath(new System.Numerics.Vector2(10, 150));
        #endregion

        Assert.True(boxed.Lines.Count >= 1);
        Assert.False(outline.IsEmpty);
    }

    private static FontFamily Noto()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf"));
        return fonts.Families[0];
    }

    [Fact]
    public void CaptionInABox()
    {
        FontFamily family = Noto();
        using Raster<Rgba8> image = Raster.Create<Rgba8>(400, 300);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        #region caption-box
        // A caption wrapped into the bottom of a photo, centred, on a translucent band as tall as the lines.
        RectF box = new(20, 200, 360, 80);
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 15, Color = Rgba8.White },
            Align = TextAlign.Center,
            MaxLines = 3,
        };
        TextLayout layout = Paragraph.Create("Harbour at dawn, seen from the old lighthouse; the fishing boats leave before the ferries.", style).Layout(box.Width);
        float top = box.Y + box.Height - layout.Height;
        canvas.FillRect(new RectF(box.X - 8, top - 6, box.Width + 16, layout.Height + 12), new SolidPaint(new Rgba8(0, 0, 0, 140)));
        canvas.DrawTextLayout(layout, new System.Numerics.Vector2(box.X, top));
        #endregion

        Assert.True(layout.Lines.Count >= 2);
    }

    [Fact]
    public void JustifiedArticleColumn()
    {
        FontFamily family = Noto();
        using Raster<Rgba8> image = Raster.Create<Rgba8>(300, 600);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.Clear(Rgba8.White);
        string[] paragraphs =
        [
            "Typesetting a column means choosing where lines end. Greedy filling takes as many words as fit; balanced filling evens the lines out.",
            "Justified text stretches the spaces of every line but the last, and hyphenates at soft hyphens (ex\u00ADam\u00ADple) when a word would leave a gap.",
        ];
        #region article-column
        // A justified column: each paragraph balanced, indented by its first line, with space between paragraphs.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 13, LineHeight = LineHeight.Multiple(1.4f) },
            Align = TextAlign.Justify,
            LineFill = LineFill.Balanced,
        };
        float y = 10;
        foreach (string text in paragraphs)
        {
            TextLayout layout = Paragraph.Create(text, style).Layout(260);
            canvas.DrawTextLayout(layout, new System.Numerics.Vector2(20, y));
            y += layout.Height + 8;
        }
        #endregion

        Assert.True(y > 100);
    }

    [Fact]
    public void WordLikeJustifiedLines()
    {
        FontFamily family = Noto();
        string text = "In olden times when wishing still helped one, there lived a king whose daughters were all beautiful, "
            + "but the youngest was so beautiful that the sun itself, which has seen so much, was astonished whenever it shone "
            + "in her face.";
        #region space-shrink
        // Justified lines filled as Word fills them: a line takes the next word when its spaces can shrink by up to a quarter.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 16 },
            Align = TextAlign.Justify,
            SpaceShrink = 0.25f,
        };
        TextLayout layout = Paragraph.Create(text, style).Layout(200);
        #endregion

        TextLayout stretched = Paragraph.Create(text, style with { SpaceShrink = 0 }).Layout(200);
        Assert.True(layout.Lines.Count <= stretched.Lines.Count);
        Assert.All(layout.Lines, l => Assert.True(l.Width <= 200.001f));
    }

    [Fact]
    public void EllipsisPositions()
    {
        FontFamily family = Noto();
        #region ellipsis-position
        // A path too long for its box keeps its file name: C:\Users\someone…\quarterly-report.pdf.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 16 },
            MaxLines = 1,
            EllipsisPosition = EllipsisPosition.Path,
        };
        TextLayout layout = Paragraph.Create(@"C:\Users\someone\Documents\Projects\Reports\quarterly-report.pdf", style).Layout(260);

        // HiddenRange is the text the ellipsis stands for, here in the middle of the line.
        TextSegment hidden = layout.HiddenRange!.Value;
        string shown = layout.Paragraph.Text[..hidden.Start] + "\u2026" + layout.Paragraph.Text[hidden.End..];

        // Middle keeps both ends in equal shares; Start shows the end of the text after the ellipsis.
        TextLayout middle = Paragraph.Create("Annual report for the board, final version", style with { EllipsisPosition = EllipsisPosition.Middle }).Layout(200);
        #endregion

        Assert.EndsWith("\\quarterly-report.pdf", shown, StringComparison.Ordinal);
        Assert.StartsWith("C:\\Users", shown, StringComparison.Ordinal);
        Assert.True(layout.Lines[0].Width <= 260.001f);
        Assert.True(middle.HiddenRange!.Value.Start > 0 && middle.HiddenRange.Value.End < middle.Paragraph.Text.Length);
    }

    [Fact]
    public void LineGrid()
    {
        FontFamily family = Noto();
        #region line-grid
        // Lines on an 18-point grid, as a word processor's document grid places them: each line box is rounded up to whole
        // rows, its text centred in them; the underline leaves out the spaces at the line's end.
        TextStyle body = new()
        {
            FontFamilies = [family],
            Size = 12,
            Decoration = new TextDecoration { SkipTrailingSpaces = true },
        };
        ParagraphStyle style = new() { DefaultStyle = body, LineHeightStep = 18 };
        RichText text = new("A heading line   \nand body text on the grid", [new StyleSpan(0, 14, body with { Size = 24 })]);
        TextLayout layout = Paragraph.Create(text, style).Layout(400);
        #endregion

        Assert.Equal(36, layout.Lines[0].Height, 3);
        Assert.Equal(18, layout.Lines[1].Height, 3);
    }

    [Fact]
    public void Indents()
    {
        FontFamily family = Noto();
        #region text-indent
        // A first-line indent of one em and a hanging indent for a list item, as CSS text-indent sets them: each line's room is
        // the width less its indent, and tab stops stay where they are, so the text after the bullet's tab and the lines
        // under it line up on the stop.
        TextStyle body = new() { FontFamilies = [family], Size = 14 };
        ParagraphStyle prose = new() { DefaultStyle = body, TextIndent = new TextIndent(body.Size!.Value) };
        TextLayout story = Paragraph.Create("Once upon a time, in a land of many long lines, a paragraph began a little further in.", prose).Layout(220);

        ParagraphStyle item = new()
        {
            DefaultStyle = body,
            TextIndent = new TextIndent(20, Hanging: true),
            TabStops = [new TabStop(20)],
        };
        TextLayout bullet = Paragraph.Create("\u2022\tA list item long enough to wrap onto a second line, under its first word.", item).Layout(220);
        #endregion

        Assert.Equal(14, story.Lines[0].Left);
        Assert.Equal(0, story.Lines[1].Left);
        Assert.Equal(20, bullet.Lines[1].Left);
        Assert.Equal(bullet.Lines[1].Left, bullet.Lines[0].Runs[^1].X, 3);
    }

    [Fact]
    public void JustifiedLineBreaks()
    {
        FontFamily family = Noto();
        #region justify-line-breaks
        // Justified as Word lays out Shift+Enter: the line before a line break stretches like a wrapped line, and no-break
        // spaces keep their width.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 16 },
            Align = TextAlign.Justify,
            JustifyLineBreaks = true,       // lines before LF, CRLF, U+2028 ... stretch; U+2029 and the last line do not
            StretchNoBreakSpaces = false,   // U+00A0 keeps its width
        };
        string text = "Deliver 10\u00A0kg of flour\nto the mill by Friday.";
        TextLayout layout = Paragraph.Create(text, style).Layout(300);
        #endregion

        Assert.True(layout.Lines[0].HardBreak);
        Assert.Equal(300, layout.Lines[0].Width, 3);
        Assert.True(layout.Lines[^1].Width < 299);
    }

    [Fact]
    public void KashidaJustifiedArabic()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansArabic-Regular.ttf"));
        FontFamily arabic = fonts.Families[0];
        using Raster<Rgba8> image = Raster.Create<Rgba8>(300, 200);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.Clear(Rgba8.White);
        string text = "\u0644\u0645\u0651\u0627 \u0643\u0627\u0646 \u0627\u0644\u0627\u0639\u062A\u0631\u0627\u0641 \u0628\u0627\u0644\u0643\u0631\u0627\u0645\u0629 \u0627\u0644\u0645\u062A\u0623\u0635\u0644\u0629 "
            + "\u0641\u064A \u062C\u0645\u064A\u0639 \u0623\u0639\u0636\u0627\u0621 \u0627\u0644\u0623\u0633\u0631\u0629 \u0627\u0644\u0628\u0634\u0631\u064A\u0629 \u0648\u0628\u062D\u0642\u0648\u0642\u0647\u0645 \u0627\u0644\u0645\u062A\u0633\u0627\u0648\u064A\u0629";
        #region kashida
        // Justified Arabic lengthens words with tatweels (kashida) before it widens spaces, as Word does.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [arabic], Size = 16 },
            Align = TextAlign.Justify,
            Justify = TextJustify.Kashida,
            Kashida = KashidaLevel.Medium,             // up to two tatweels a word; Low one, High four
        };
        TextLayout layout = Paragraph.Create(text, style).Layout(260);
        canvas.DrawTextLayout(layout, new System.Numerics.Vector2(20, 10));
        #endregion

        Assert.True(layout.Lines.Count >= 2);
        Assert.Equal(260, layout.Lines[0].Width, 2);
    }

    [Fact]
    public void ChatBubble()
    {
        FontFamily text = Noto();
        FontCollection emojiFonts = new();
        emojiFonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoColorEmoji-COLRv1-subset.ttf"));
        FontFamily emoji = emojiFonts.Families[0];
        using Raster<Rgba8> image = Raster.Create<Rgba8>(320, 140);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.Clear(Rgba8.White);
        #region chat-bubble
        // A chat bubble: at most two lines, cut with an ellipsis; the bubble shrinks to the longest line, so short messages get
        // short bubbles. Emoji come from the second family, character by character.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [text, emoji], Size = 15, Color = Rgba8.White },
            MaxLines = 2,
        };
        TextLayout message = Paragraph.Create("See you at the caf\u00E9 at eight? I will bring the maps, the snacks and the long list of places we still have not seen \U0001F389", style).Layout(240);
        RoundRect bubble = new(new RectF(12, 12, message.LongestLine + 24, message.Height + 16), 14);
        canvas.FillRoundRect(bubble, new SolidPaint(new Rgba8(0, 120, 255, 255)));
        canvas.DrawTextLayout(message, new System.Numerics.Vector2(24, 20));
        bool cut = message.DidExceed;                       // true: offer "show more"
        #endregion

        Assert.True(cut);
        Assert.True(message.Lines[^1].Ellipsized);
    }

    [Fact]
    public void EastAsianSpacing()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf"));
        FontFamily family = fonts.Families[0];
        #region east-asian-spacing
        // Japanese set as a word processor sets it: custom kinsoku lists, stops that hang past a justified line's end,
        // brackets trimmed where they meet, a quarter em between kanji and Latin, and every character on a 10.5-point grid.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 10.5f, Language = "ja" },
            Align = TextAlign.Justify,
            LineBreaking = new LineBreakOptions
            {
                NoBreakBefore = "!%),.:;?]}\u00A2\u00B0\u2019\u201D\u2030\u2032\u2033\u2103\u3001\u3002\u3005\u3009\u300B\u300D\u300F\u3011\u3015\u309B\u309C\u309D\u309E\u30FB\u30FD\u30FE\uFF01\uFF05\uFF09\uFF0C\uFF0E\uFF1A\uFF1B\uFF1F\uFF3D\uFF5D",
                NoBreakAfter = "$([\\{\u00A3\u00A5\u2018\u201C\u3008\u300A\u300C\u300E\u3010\u3014\uFF04\uFF08\uFF3B\uFF5B\uFFE1\uFFE5",
            },
            HangingPunctuation = HangingPunctuation.AllowEnd,
            HangingCharacters = "\u3001\u3002\uFF0C\uFF0E\u300D",
            SpacingTrim = TextSpacingTrim.TrimAdjacent,
            Autospace = TextAutospace.Normal,
            AutospaceSize = 0.25f,
            CharacterStep = 10.5f,
        };
        TextLayout layout = Paragraph.Create("\u300C\u56FD\u9593\u300D\u300C\u53CB\u597D\u300D\u306E\u767A\u5C55\u3092 Egami 2026 \u3067\u4FC3\u9032\u3059\u308B\u3002", style).Layout(105);
        #endregion

        Assert.True(layout.Lines.Count >= 2);
    }

    [Fact]
    public void JapaneseVerticalText()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf"));
        FontFamily family = fonts.Families[0];
        using Raster<Rgba8> image = Raster.Create<Rgba8>(240, 320);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        canvas.Clear(Rgba8.White);
        #region vertical-japanese
        // Japanese set vertically, columns right to left: the width given to Layout is the column height, and DrawText into a
        // rectangle puts the first column at its right edge.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [family], Size = 18, Language = "ja" },
            WritingMode = WritingMode.VerticalRl,
            LineBreaking = new LineBreakOptions(Strictness: LineBreakStrictness.Strict),
        };
        TextLayout layout = canvas.DrawText("\u8AF8\u56FD\u9593\u306E\u53CB\u597D\u95A2\u4FC2\u306E\u767A\u5C55\u3092\u4FC3\u9032\u3059\u308B\u3053\u3068\u304C\u809D\u8981\u3067\u3042\u308B\u306E\u3067\u3001\u56FD\u969B\u9023\u5408\u306E\u8AF8\u56FD\u6C11\u306F\u3001\u56FD\u9023\u61B2\u7AE0\u306B\u304A\u3044\u3066\u3001\u57FA\u672C\u7684\u4EBA\u6A29\u3001\u4EBA\u9593\u306E\u5C0A\u53B3\u53CA\u3073\u4FA1\u5024\u4E26\u3073\u306B\u7537\u5973\u306E\u540C\u6A29\u306B\u3064\u3044\u3066\u306E\u4FE1\u5FF5\u3092\u518D\u78BA\u8A8D\u3057", new RectF(10, 10, 220, 300), style);
        #endregion

        Assert.True(layout.Lines.Count >= 3);
        Assert.Equal(300, layout.Height);
    }

    [Fact]
    public void TwoColumnPage()
    {
        FontFamily family = Noto();
        string article = string.Join(" ", Enumerable.Repeat("Flowing text continues from the foot of one column to the head of the next, line by line, at whatever width each place allows.", 6));
        using PictureRecorder page = new(new RectF(0, 0, 595, 842));
        #region two-columns
        // One article flowed down two columns of a page: LineFlow hands out one line at a time at the width asked for, so the
        // first column can be narrowed beside a picture and the rest carries on in the second. On Egap's PDF canvas the same
        // calls write searchable text.
        ParagraphStyle style = new() { DefaultStyle = new TextStyle { FontFamilies = [family], Size = 10 }, Align = TextAlign.Justify };
        LineFlow flow = Paragraph.Create(article, style).CreateFlow();
        (float X, float Top, float Bottom)[] columns = [(40, 60, 300), (310, 60, 300)];
        foreach ((float x, float top, float bottom) in columns)
        {
            float y = top;
            while (!flow.IsComplete)
            {
                float width = x == 40 && y < 160 ? 150 : 245;      // beside a picture at the top of column one
                TextLine line = flow.NextLine(width)!;
                if (y + line.Height > bottom)
                {
                    flow.Rewind(line.Start);                        // that line goes to the next column
                    break;
                }

                foreach (LayoutRun run in line.Runs)
                {
                    if (run.Glyphs is { Count: > 0 } glyphs)
                    {
                        page.DrawGlyphRun(glyphs, new System.Numerics.Vector2(x, y), new SolidPaint(Rgba8.Black));
                    }
                }

                y += line.Height;
            }
        }
        #endregion

        Assert.True(flow.IsComplete);
    }

    [Fact]
    public void HyphenationPoints()
    {
        #region hyphenation
        // Liang's patterns, as hyph-utf8's .pat.txt lists them; a .tex, .dic or .ehyp file loads with Hyphenator.Load.
        Hyphenator hyphenator = Hyphenator.FromPatterns(
            ".hy3ph he2n hena4 hen5at 1na n2at 1tio 2io o2n",
            exceptions: "ta-ble",                      // exceptions break exactly where their hyphens are
            minBefore: 2, minAfter: 3);

        Span<int> points = stackalloc int[16];
        int count = hyphenator.GetPoints("Hyphenation", points);   // 2: offsets 2 and 6, "Hy-phen-ation"

        // Compile once, load fast: the .ehyp form skips parsing the pattern text.
        using MemoryStream compiled = new();
        hyphenator.Save(compiled);
        compiled.Position = 0;
        Hyphenator loaded = Hyphenator.Load(compiled);
        int tablePoints = loaded.GetPoints("table", points);       // 1: offset 2, "ta-ble"
        #endregion

        Assert.Equal(2, count);
        Assert.Equal(2, points[0]);
        Assert.Equal(1, tablePoints);
    }

    [Fact]
    public void AutomaticHyphens()
    {
        string folder = AppContext.BaseDirectory;
        FontCollection fonts = new();
        fonts.Add(Typeface.FromFile(System.IO.Path.Combine(folder, "fonts", "NotoSans-Regular.ttf")));
        #region auto-hyphens
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 16, Language = "en-US" },
            Align = TextAlign.Justify,
            Hyphens = Hyphens.Auto,                    // CSS hyphens: auto
            Hyphenation = new HyphenationOptions
            {
                Dictionaries = HyphenationDictionaries.BuiltIn,  // 35 languages, each loaded on first use
                MinWordLength = 6,                     // shorter words stay whole
                MaxConsecutiveLines = 2,               // Word's consecutiveHyphenLimit
                Zone = 18,                             // Word's hyphenationZone: 0.25 inch in points
            },
        };

        TextLayout layout = Paragraph.Create(
            "Typographers traditionally hyphenate justified paragraphs, because otherwise extraordinarily long words "
            + "leave conspicuous rivers of whitespace.", style).Layout(150);
        #endregion

        Assert.Contains(layout.Lines, l => char.IsLetter(layout.Paragraph.Text[l.Start + l.Length - 1])
            && l.Start + l.Length < layout.Paragraph.Text.Length && char.IsLetter(layout.Paragraph.Text[l.Start + l.Length]));
    }

    [Fact]
    public void BuiltInAndOwnHyphenation()
    {
        string folder = AppContext.BaseDirectory;
        #region built-in-hyphenation
        // BuiltIn is shared and read-only: copy it to add languages Egami does not ship, such as Swedish, whose hyph-sv.tex
        // is LPPL. Load hyph-utf8 .tex files, LibreOffice hyph_xx_YY.dic files or compiled .ehyp files the same way.
        HyphenationDictionaries dictionaries = new(HyphenationDictionaries.BuiltIn);
        using (FileStream patterns = File.OpenRead(System.IO.Path.Combine(folder, "hyphenation", "hyph-en-us.tex")))
        {
            dictionaries.Add("en-x-mine", Hyphenator.Load(patterns));   // your own copy; a tag of its own, or one to replace
        }

        dictionaries.TryGet("nb-NO", out Hyphenator? norwegian);       // built-in nb, loaded now
        dictionaries.TryGet("de-AT", out Hyphenator? german);          // "de" finds de-1996
        bool swedish = dictionaries.TryGet("sv", out _);               // false: not built in, not added
        #endregion

        Assert.NotNull(norwegian);
        Assert.NotNull(german);
        Assert.False(swedish);
        Assert.True(dictionaries.TryGet("en-x-mine", out _));
    }

    [Fact]
    public void BuiltInAndOwnWordLists()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts");
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(folder, "NotoSansThai-Regular.ttf"));
        fonts.TryGetFamily("Noto Sans Thai", out FontFamily thaiFamily);
        #region word-dictionaries
        // The built-in lists load on first use; copy the set to add your own words or a script Egami ships no list for.
        WordDictionaries.BuiltIn.TryGet(Script.Thai, out WordDictionary? thai);
        bool known = thai!.Contains("ภาษา");                            // true: "language" is in ICU's Thai list
        WordDictionary withNames = thai.WithWords(["อีกามิ"]);           // a copy with a product name added

        WordDictionaries dictionaries = new(WordDictionaries.BuiltIn);
        dictionaries.Add(Script.Thai, withNames);

        using MemoryStream compiled = new();
        withNames.Save(compiled);                                       // the compiled .edict form, far faster to load than a list
        compiled.Position = 0;
        WordDictionary back = WordDictionary.Load(compiled);

        // Line breaking uses the built-in set unless the options name another; WordDictionaries.None breaks only at spaces.
        LineBreakOptions options = new() { Dictionaries = dictionaries };   // or ParagraphStyle.LineBreaking
        List<int> breaks = [];
        foreach (LineBreak b in LineBreaks.Enumerate("ภาษาไทยง่าย", options))
        {
            breaks.Add(b.Index);                                        // 4, 7 and 11: ภาษา|ไทย|ง่าย
        }

        // Double-click and Ctrl+arrow select and step by the same words, with the paragraph's dictionaries.
        TextLayout layout = Paragraph.Create("ภาษาไทยง่าย", new ParagraphStyle
        {
            DefaultStyle = new TextStyle { FontFamilies = [thaiFamily] },
            LineBreaking = options,
        }).Layout(400);
        Egami.Fonts.Unicode.TextSegment word = layout.GetWordBoundary(5);                 // 4 and 3: ไทย
        TextPosition next = layout.MoveCaret(new TextPosition(4), CaretMove.NextWord); // 7
        #endregion

        Assert.True(known);
        Assert.Equal(thai.Count + 1, back.Count);
        Assert.True(dictionaries.TryGet(Script.Thai, out WordDictionary? found) && found.Contains("อีกามิ"));
        Assert.Equal([4, 7, 11], breaks);
        Assert.Equal(new Egami.Fonts.Unicode.TextSegment(4, 3), word);
        Assert.Equal(7, next.Index);
    }

    [Fact]
    public void OptimalLines()
    {
        string folder = AppContext.BaseDirectory;
        FontCollection fonts = new();
        fonts.Add(Typeface.FromFile(System.IO.Path.Combine(folder, "fonts", "NotoSans-Regular.ttf")));
        string text = "In olden times when wishing still helped one, there lived a king whose daughters were all beautiful, "
            + "but the youngest was so beautiful that the sun itself, which has seen so much, was astonished whenever it shone "
            + "in her face.";
        #region optimal-lines
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 16, Language = "en" },
            Align = TextAlign.Justify,
            LineFill = LineFill.Optimal,                    // Knuth-Plass, as TeX breaks paragraphs
            OptimalLines = new OptimalLineOptions
            {
                HyphenPenalty = 100,                        // hyphenate a little less readily than TeX
                ShrinkSpaces = true,                        // let spaces shrink to a third, as TeX does
            },
        };

        TextLayout layout = Paragraph.Create(text, style).Layout(160);
        #endregion

        Assert.All(layout.Lines, l => Assert.True(l.Width <= 160.001f));
    }

    [Fact]
    public void OptimalFlow()
    {
        string folder = AppContext.BaseDirectory;
        FontCollection fonts = new();
        fonts.Add(Typeface.FromFile(System.IO.Path.Combine(folder, "fonts", "NotoSans-Regular.ttf")));
        string text = "In olden times when wishing still helped one, there lived a king whose daughters were all beautiful, "
            + "but the youngest was so beautiful that the sun itself, which has seen so much, was astonished whenever it shone "
            + "in her face.";
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 16 },
            Align = TextAlign.Justify,
            LineFill = LineFill.Optimal,
        };
        #region optimal-flow
        // A 20-unit first-line indent: the first line is 140 wide, the rest 160. Optimal filling plans the whole paragraph at
        // once, so it is told the width of the lines to come.
        LineFlow flow = Paragraph.Create(text, style).CreateFlow();
        flow.FollowingWidth = 160;
        List<TextLine> lines = [];
        for (float width = 140; flow.NextLine(width) is TextLine line; width = 160)
        {
            lines.Add(line);
        }

        // A width the plan did not expect (a float, a narrower column) plans the rest again from there.
        #endregion

        Assert.True(lines[0].Width <= 140.001f);
        Assert.All(lines.Skip(1), l => Assert.True(l.Width <= 160.001f));
    }

    [Fact]
    public void Ruby()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf"));
        #region ruby
        // 国際 (kokusai) with its reading as group ruby, and 価値 (kachi) as jukugo ruby: one annotation per character.
        RichText text = new RichTextBuilder()
            .Append("国際の価値")
            .AddRuby(0, 2, "こくさい")
            .AddRuby(3, 1, "か")
            .AddRuby(4, 1, "ち")
            .ToRichText();

        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [fonts.Families[0]], Size = 20, Language = "ja" },
            Ruby = new RubyOptions { Merge = RubyMerge.Auto },  // jukugo: per character, joined when a reading is too wide
        };
        TextLayout layout = Paragraph.Create(text, style).Layout(300);

        // The ruby text: runs beside the line's text, at half the base's size, and the box each annotation took.
        foreach (LayoutRun run in layout.Lines[0].AnnotationRuns)
        {
            TextBounds box = layout.GetRubyBounds(run.Annotation);
        }

        // An annotation of its own: under the base, in red, a little away from it.
        RubyAnnotation under = new(0, 2, "kokusai")
        {
            Position = RubyPosition.Under,
            Offset = 2,
            Style = new TextStyle { Color = new Rgba8(200, 0, 0, 255) },
        };
        #endregion

        Assert.Equal(3, layout.Lines[0].AnnotationRuns.Count);
        Assert.True(layout.Lines[0].Ascent > 20);
        Assert.Equal(2, under.End);
    }

    [Fact]
    public void Emphasis()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf"));
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "DejaVuSans.ttf"));
        #region emphasis
        // Dots over 国際, in red: one mark a character, none on the punctuation after it.
        RichText text = new("国際、価値", [new StyleSpan(0, 3, new TextStyle
        {
            Emphasis = new TextEmphasis { Mark = EmphasisMark.Dot, Color = new Rgba8(200, 0, 0, 255) },
        })]);
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle { FontFamilies = [.. fonts.Families], Size = 20, Language = "ja" },
        };
        TextLayout layout = Paragraph.Create(text, style).Layout(300);

        // The marks: emphasis runs beside the line's text, at half the text's size.
        int marks = layout.Lines[0].AnnotationRuns.Where(r => r.Kind == LayoutRunKind.Emphasis).Sum(r => r.Glyphs!.Count);

        // Open circles under the text, or Word's comma mark.
        TextEmphasis under = new() { Mark = EmphasisMark.Circle, Filled = false, Position = EmphasisPosition.Under };
        TextEmphasis comma = new() { Mark = EmphasisMark.Custom, Custom = "、" };
        #endregion

        Assert.Equal(2, marks);
        Assert.True(layout.Lines[0].Ascent > 20);
        Assert.False(under.Filled);
        Assert.Equal("、", comma.Custom);
    }

    [Fact]
    public void TateChuYoko()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf"));
        #region tate-chu-yoko
        // 12年3月 in a vertical line: each run of digits stands upright, its digits side by side, in one em.
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle
            {
                FontFamilies = [fonts.Families[0]],
                Size = 20,
                Language = "ja",
                CombineUpright = TextCombine.Digits(2),  // runs of up to two ASCII digits; TextCombine.All for a span's text
            },
            WritingMode = WritingMode.VerticalRl,
        };
        TextLayout layout = Paragraph.Create("12年3月", style).Layout(300);
        #endregion

        Assert.Equal(80, layout.Lines[0].Width, 3);
    }

    private sealed class PathRecorder : IGlyphOutlineSink
    {
        public int Count { get; private set; }

        public void MoveTo(float x, float y) => Count++;

        public void LineTo(float x, float y) => Count++;

        public void QuadTo(float cx, float cy, float x, float y) => Count++;

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Count++;

        public void Close() => Count++;
    }
}
