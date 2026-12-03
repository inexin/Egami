using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Rendering;

/// <summary>Text in shapes, laid out with Egami.Fonts: paragraphs stacked in the text area and anchored as the shape says.</summary>
internal static partial class OdgPainter
{
    /// <summary>The width text that does not wrap is laid out in before its block is measured.</summary>
    private const float NoWrapWidth = 1_000_000;

    /// <summary>
    /// How many layout units a point is: Egami.Fonts rounds a font's ascent and descent to whole units, as browsers round
    /// pixels, so text is laid out at 16 units a point and drawn scaled back, which keeps its lines where LibreOffice puts them.
    /// </summary>
    private const float Units = 16;

    /// <summary>The features of text set without pair kerning.</summary>
    private static readonly FontFeature[] s_noKerning = [new(new FontTag("kern"), 0)];

    private static void DrawText(Canvas canvas, OdgText text, OdgRenderContext render)
    {
        RectF area = text.Area;
        bool wrap = text.Wrap && area.Width >= 1;
        Dictionary<OdgRunStyle, TextStyle> styles = [];
        List<(OdgParagraph Paragraph, Paragraph Content, TextLayout Layout, TextLayout? Label)> laid = [];
        Dictionary<OdgParagraph, float> scales = [];
        float blockWidth = 0;
        foreach (OdgParagraph paragraph in text.Paragraphs)
        {
            Paragraph content = Content(paragraph, styles, render);
            float scale = scales[paragraph] = Scale(paragraph, render);
            float width = wrap ? Math.Max(1, area.Width - paragraph.MarginLeft - paragraph.MarginRight) * Units / scale : NoWrapWidth;
            TextLayout layout = content.Layout(width);
            TextLayout? label = null;
            if (paragraph.Label is { } labelText)
            {
                OdgRunStyle labelStyle = paragraph.LabelStyle ?? paragraph.Style;
                label = Paragraph.Create(new RichText(labelText), new ParagraphStyle
                {
                    DefaultStyle = Style(labelStyle, paragraph, styles, render),
                    Fallback = render.Fonts.Fallback,
                }).Layout(NoWrapWidth);
            }

            laid.Add((paragraph, content, layout, label));
            blockWidth = Math.Max(blockWidth, (layout.LongestLine * scale / Units) + paragraph.MarginLeft + paragraph.MarginRight);
        }

        if (!wrap)
        {
            // Text that does not wrap is a block as wide as its longest line; its paragraphs align within that.
            for (int i = 0; i < laid.Count; i++)
            {
                (OdgParagraph paragraph, Paragraph content, TextLayout _, TextLayout? label) = laid[i];
                laid[i] = (paragraph, content, content.Layout(Math.Max(1, blockWidth - paragraph.MarginLeft - paragraph.MarginRight) * Units / scales[paragraph]), label);
            }
        }
        else
        {
            blockWidth = area.Width;
        }

        float height = 0;
        foreach ((OdgParagraph paragraph, _, TextLayout layout, _) in laid)
        {
            height += paragraph.SpaceBefore + (layout.Height / Units) + paragraph.SpaceAfter;
        }

        float y = text.VerticalAlign switch
        {
            "middle" => area.Y + ((area.Height - height) / 2),
            "bottom" => area.Bottom - height,
            _ => area.Y,
        };

        float x = wrap ? area.X : text.HorizontalAlign switch
        {
            "left" => area.X,
            "right" => area.Right - blockWidth,
            _ => area.X + ((area.Width - blockWidth) / 2),
        };

        int count = canvas.Save();
        try
        {
            if (text.Rotation != 0 && float.IsFinite(text.Rotation))
            {
                canvas.Rotate(text.Rotation, area.Center);
            }

            foreach ((OdgParagraph paragraph, _, TextLayout layout, TextLayout? label) in laid)
            {
                y += paragraph.SpaceBefore;
                Draw(canvas, layout, new Vector2(x + paragraph.MarginLeft, y), scales[paragraph]);
                if (label is not null && layout.Lines.Count > 0)
                {
                    Draw(canvas, label, new Vector2(x + paragraph.LabelIndent, y + ((layout.FirstBaseline - label.FirstBaseline) / Units)), scales[paragraph]);
                }

                y += (layout.Height / Units) + paragraph.SpaceAfter;
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>
    /// A paragraph's horizontal glyph scale (style:text-scale): its runs', drawn by narrowing the whole paragraph, so runs that
    /// differ take the first one's, with a warning.
    /// </summary>
    private static float Scale(OdgParagraph paragraph, OdgRenderContext render)
    {
        float scale = paragraph.Runs.Count > 0 ? paragraph.Runs[0].Style.TextScale : paragraph.Style.TextScale;
        if (paragraph.Runs.Any(r => r.Style.TextScale != scale))
        {
            render.Report.Warn("Odg.TextScale", "Runs of one paragraph with different character widths (style:text-scale) are drawn at the first run's width.");
        }

        return scale;
    }

    /// <summary>Draws a layout made in <see cref="Units"/> at a point on the page, narrowed or widened by a horizontal scale.</summary>
    private static void Draw(Canvas canvas, TextLayout layout, Vector2 at, float scale)
    {
        int count = canvas.Save();
        try
        {
            canvas.Translate(at.X, at.Y);
            canvas.Scale(scale / Units, 1 / Units);
            canvas.DrawTextLayout(layout, Vector2.Zero);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>A paragraph's runs as rich text in its style; an empty paragraph keeps its line.</summary>
    private static Paragraph Content(OdgParagraph paragraph, Dictionary<OdgRunStyle, TextStyle> styles, OdgRenderContext render)
    {
        RichTextBuilder builder = new();
        foreach (OdgRun run in paragraph.Runs)
        {
            builder.Push(Style(run.Style, paragraph, styles, render)).Append(run.Text).Pop();
        }

        if (builder.Length == 0)
        {
            builder.Push(Style(paragraph.Style, paragraph, styles, render)).Append(" ").Pop();
        }

        // The paragraph's own style sizes only an empty paragraph's line: as in LibreOffice, a line is as tall as its runs, so
        // the runs' first style stands in for it (the default style is also the line's strut in Egami.Fonts).
        OdgRunStyle root = paragraph.Runs.Count > 0 ? paragraph.Runs[0].Style : paragraph.Style;
        return Paragraph.Create(builder.ToRichText(), new ParagraphStyle
        {
            Align = paragraph.Align,
            DefaultStyle = Style(root, paragraph, styles, render),
            Fallback = render.Fonts.Fallback,
        });
    }

    /// <summary>
    /// The size text is set at, as LibreOffice was seen to measure it: the height in whole hundredths of a millimetre, then in
    /// whole pixels at 600 DPI, so lines are as long as there (an 11 pt line about 0.4 % longer, a 10.5 pt one 0.6 % shorter).
    /// </summary>
    private static float FormattingSize(float points)
    {
        float hundredths = MathF.Round(points * 2540 / 72);
        float pixels = MathF.Round(hundredths * 600 / 2540);
        return pixels > 0 ? pixels * 72 / 600 : points;
    }

    /// <summary>A run's style for Egami.Fonts in <see cref="Units"/>, with the paragraph's line height.</summary>
    private static TextStyle Style(OdgRunStyle run, OdgParagraph paragraph, Dictionary<OdgRunStyle, TextStyle> styles, OdgRenderContext render)
    {
        LineHeight? lineHeight = paragraph.LineFixed is { } fixedHeight ? LineHeight.Absolute(fixedHeight * Units)
            : paragraph.LineMultiple is { } multiple ? LineHeight.Multiple(multiple)
            : null;
        if (lineHeight is null && paragraph.LineAtLeast is null && paragraph.LineSpacing == 0 && styles.TryGetValue(run, out TextStyle? cached))
        {
            return cached;
        }

        IReadOnlyList<FontFamily> families = render.Fonts.Families(run.Family, run.Weight, run.Italic);
        FontStyle fontStyle = new(run.Weight, 5, run.Italic ? FontSlant.Italic : FontSlant.Upright);

        // LibreOffice sets a line as tall as its font's ascent and descent, with no line gap.
        if (lineHeight is null && families.Count > 0 && families[0].Match(fontStyle).Typeface is { UnitsPerEm: > 0 } face)
        {
            FontExtents extents = face.Extents;
            lineHeight = LineHeight.Multiple(Math.Max(0, extents.Ascent - extents.Descent) / face.UnitsPerEm);
        }

        TextStyle style = new()
        {
            FontFamilies = families,
            Size = FormattingSize(run.Size) * Units,
            FontStyle = fontStyle,
            Color = run.Color.ToRgba8(),
            Decoration = run.Lines != TextDecorationLines.None ? new TextDecoration { Lines = run.Lines, Style = run.LineStyle } : null,
            BaselineShift = run.Rise != 0 ? run.Rise * Units : null,
            LetterSpacing = run.LetterSpacing != 0 ? run.LetterSpacing * Units : null,
            Background = run.Highlight?.ToRgba8(),
            Shadows = run.Shadow ? [new TextShadow(new Vector2(run.Size * Units / 18), 0, new Rgba8(0x80, 0x80, 0x80, 255))] : null,
            LineHeight = lineHeight,
            Features = run.Kerning ? null : s_noKerning,
        };

        if (paragraph.LineFixed is null && paragraph.LineMultiple is null)
        {
            styles[run] = style;
        }

        return style;
    }
}
