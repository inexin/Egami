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

    /// <summary>How many default tab stops a paragraph with a tab interval gets.</summary>
    private const int TabStopCount = 64;

    /// <summary>The features of text set without pair kerning.</summary>
    private static readonly FontFeature[] s_noKerning = [new(new FontTag("kern"), 0)];

    private static void DrawText(Canvas canvas, OdgText text, OdgRenderContext render)
    {
        if (text.Places is { } places)
        {
            DrawPlaced(canvas, text, places, render);
            return;
        }

        RectF area = text.Area;
        bool wrap = text.Wrap && area.Width >= 1;
        Dictionary<OdgRunStyle, TextStyle> styles = [];
        List<(OdgParagraph Paragraph, Paragraph Content, TextLayout Layout, TextLayout? Label)> laid = [];
        Dictionary<OdgParagraph, float> scales = [];
        float blockWidth = 0;
        foreach (OdgParagraph paragraph in text.Paragraphs)
        {
            float scale = scales[paragraph] = Scale(paragraph, render);
            if (Content(paragraph, scale, styles, render) is not { } content)
            {
                continue;
            }

            float width = wrap ? Math.Max(1, area.Width - paragraph.MarginLeft - paragraph.MarginRight) * Units / scale : NoWrapWidth;
            TextLayout layout = content.Layout(width);
            TextLayout? label = null;
            if (paragraph.Label is { } labelText && Clean(labelText) is { Length: > 0 } shown
                && Style(paragraph.LabelStyle ?? paragraph.Style, paragraph, styles, render) is { FontFamilies.Count: > 0 } labelStyle)
            {
                label = Paragraph.Create(new RichText(shown), new ParagraphStyle
                {
                    DefaultStyle = labelStyle,
                    Fallback = render.Fonts.Fallback,
                }).Layout(NoWrapWidth);
            }

            laid.Add((paragraph, content, layout, label));
            // An indented line is as wide as its indent and text together, which the max-content width counts.
            float longest = content.Style.TextIndent == TextIndent.None ? layout.LongestLine : layout.MaxIntrinsicWidth;
            blockWidth = Math.Max(blockWidth, (longest * scale / Units) + paragraph.MarginLeft + paragraph.MarginRight);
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
            "baseline" when laid.Count > 0 => area.Y - laid[0].Paragraph.SpaceBefore - (laid[0].Layout.FirstBaseline / Units) - LineShift(laid[0].Paragraph, render),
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
                float top = y + LineShift(paragraph, render);
                Draw(canvas, layout, new Vector2(x + paragraph.MarginLeft, top), scales[paragraph]);
                StrokeText(canvas, layout, paragraph, new Vector2(x + paragraph.MarginLeft, top), scales[paragraph]);
                if (label is not null && layout.Lines.Count > 0)
                {
                    Draw(canvas, label, new Vector2(x + paragraph.LabelIndent, top + ((layout.FirstBaseline - label.FirstBaseline) / Units)), scales[paragraph]);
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
    /// Fitted text (CorelDRAW): each character on its own, along one line from the area's top left (the first baseline), moved by
    /// its shift and turned about its own origin.
    /// </summary>
    private static void DrawPlaced(Canvas canvas, OdgText text, List<OdgCharacterPlace> places, OdgRenderContext render)
    {
        Dictionary<OdgRunStyle, TextStyle> styles = [];
        float pen = 0;
        int index = 0;
        foreach (OdgParagraph paragraph in text.Paragraphs)
        {
            foreach (OdgRun run in paragraph.Runs)
            {
                TextStyle style = Style(run.Style, paragraph, styles, render);
                if (style.FontFamilies is not { Count: > 0 })
                {
                    index += run.Text.Length;
                    continue;
                }

                for (int i = 0; i < run.Text.Length; i++)
                {
                    int length = char.IsHighSurrogate(run.Text[i]) && i + 1 < run.Text.Length ? 2 : 1;
                    string character = run.Text.Substring(i, length);
                    i += length - 1;
                    OdgCharacterPlace place = index < places.Count ? places[index] : default;
                    index += length;
                    if (character == ObjectReplacement)
                    {
                        continue;
                    }

                    TextLayout layout = Paragraph.Create(new RichText(character), new ParagraphStyle { DefaultStyle = style, Fallback = render.Fonts.Fallback }).Layout(NoWrapWidth);
                    int count = canvas.Save();
                    try
                    {
                        canvas.Translate(text.Area.X + pen + place.X, text.Area.Y - place.Y);
                        if (place.Rotation != 0 && float.IsFinite(place.Rotation))
                        {
                            canvas.Rotate(-place.Rotation * 180 / MathF.PI, Vector2.Zero);
                        }

                        Draw(canvas, layout, new Vector2(0, -layout.FirstBaseline / Units), 1);
                        if (run.Style.Outline is { } outline)
                        {
                            Stroke(canvas, layout, new Vector2(0, -layout.FirstBaseline / Units), 1, outline);
                        }
                    }
                    finally
                    {
                        canvas.RestoreToCount(count);
                    }

                    // The runs' advances, not the line's width, which leaves a trailing space out.
                    pen += layout.Lines.Sum(l => l.Runs.Sum(r => r.Advance)) / Units;
                }
            }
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

    /// <summary>
    /// Strokes the outlines of a paragraph's characters (CorelDRAW's character outline): the first outline its runs have, for the
    /// whole paragraph.
    /// </summary>
    private static void StrokeText(Canvas canvas, TextLayout layout, OdgParagraph paragraph, Vector2 at, float scale)
    {
        if (paragraph.Runs.Select(r => r.Style.Outline).FirstOrDefault(o => o is not null) is { } outline)
        {
            Stroke(canvas, layout, at, scale, outline);
        }
    }

    private static void Stroke(Canvas canvas, TextLayout layout, Vector2 at, float scale, OdgStroke outline)
    {
        if (outline.Width <= 0 || !float.IsFinite(outline.Width))
        {
            return;
        }

        int count = canvas.Save();
        try
        {
            canvas.Translate(at.X, at.Y);
            canvas.Scale(scale / Units, 1 / Units);
            canvas.StrokePath(layout.ToPath(Vector2.Zero), ToStroke(outline with { Width = outline.Width * Units, Dash = outline.Dash?.Scaled(Units) }), new SolidPaint(outline.Color));
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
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

    /// <summary>U+FFFC stands for an inline object, which a text of a drawing has none of; it is left out.</summary>
    private const string ObjectReplacement = "\uFFFC";

    private static string Clean(string text) =>
        text.Contains(ObjectReplacement, StringComparison.Ordinal) ? text.Replace(ObjectReplacement, "", StringComparison.Ordinal) : text;

    /// <summary>
    /// A paragraph's runs as rich text in its style; an empty paragraph keeps its line. Null when there is no font to set it in.
    /// </summary>
    private static Paragraph? Content(OdgParagraph paragraph, float scale, Dictionary<OdgRunStyle, TextStyle> styles, OdgRenderContext render)
    {
        RichTextBuilder builder = new();
        foreach (OdgRun run in paragraph.Runs)
        {
            TextStyle style = Style(run.Style, paragraph, styles, render);
            if (style.FontFamilies is { Count: > 0 })
            {
                builder.Push(style).Append(Clean(run.Text)).Pop();
            }
        }

        if (builder.Length == 0)
        {
            TextStyle style = Style(paragraph.Style, paragraph, styles, render);
            if (style.FontFamilies is not { Count: > 0 })
            {
                return null;
            }

            builder.Push(style).Append(" ").Pop();
        }

        // The paragraph's own style sizes only an empty paragraph's line: as in LibreOffice, a line is as tall as its runs, so
        // the runs' first style stands in for it (the default style is also the line's strut in Egami.Fonts).
        OdgRunStyle root = Root(paragraph);
        TextStyle rootStyle = Style(root, paragraph, styles, render);
        if (rootStyle.FontFamilies is not { Count: > 0 })
        {
            return null;
        }

        return Paragraph.Create(builder.ToRichText(), new ParagraphStyle
        {
            Align = paragraph.Align,
            DefaultStyle = rootStyle,
            Fallback = render.Fonts.Fallback,

            // A list paragraph's indent places its label, which is drawn on its own, so its text keeps the margin.
            TextIndent = paragraph.Label is null && float.IsFinite(paragraph.Indent) ? new TextIndent(paragraph.Indent * Units / scale) : TextIndent.None,
            TabStops = paragraph.TabInterval is > 0 and float interval ? [.. Enumerable.Range(1, TabStopCount).Select(i => new TabStop(i * interval * Units))] : null,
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

    /// <summary>The style that stands for a paragraph's lines.</summary>
    private static OdgRunStyle Root(OdgParagraph paragraph) =>
        paragraph.Runs.Count > 0 && !paragraph.StyleSetsLines ? paragraph.Runs[0].Style : paragraph.Style;

    /// <summary>
    /// The height of a run's line as a factor of its size: its font's ascent and descent, with no line gap, as LibreOffice sets
    /// lines. When the weight came from the name of a face that is not installed, the stand-in for its regular weight gives the
    /// line height: a black stand-in (Arial Black) is far taller than the family the face belongs to.
    /// </summary>
    private static float? LineRatio(OdgRunStyle run, OdgRenderContext render, IReadOnlyList<FontFamily>? found = null)
    {
        IReadOnlyList<FontFamily> metrics = found ?? render.Fonts.Families(run.Family, run.Weight, run.Italic);
        FontStyle style = new(run.Weight, 5, run.Italic ? FontSlant.Italic : FontSlant.Upright);
        if (metrics.Count == 0 || metrics[0].Match(style).Typeface is not { UnitsPerEm: > 0 } face)
        {
            return null;
        }

        FontExtents extents = face.Extents;
        return Math.Max(0, extents.Ascent - extents.Descent) / face.UnitsPerEm;
    }

    /// <summary>Whether a paragraph adds space to its lines' own height.</summary>
    private static bool AddsLineSpace(OdgParagraph paragraph) =>
        paragraph.LineFixed is null && paragraph.LineProportional is null && (paragraph.LineAtLeast is not null || paragraph.LineSpacing != 0);

    /// <summary>A line's height in points from its natural one: at least so high, or with the space between lines added.</summary>
    private static float SpacedLine(float natural, OdgParagraph paragraph) =>
        paragraph.LineAtLeast is { } atLeast ? Math.Max(natural, atLeast) : Math.Max(0, natural + paragraph.LineSpacing);

    /// <summary>
    /// How far down a paragraph's lines are drawn from where Egami.Fonts puts them, in points. It puts half of the added space
    /// above a line's text; LibreOffice puts a minimum height's above and the space between lines below.
    /// </summary>
    private static float LineShift(OdgParagraph paragraph, OdgRenderContext render)
    {
        OdgRunStyle root = Root(paragraph);
        if (!AddsLineSpace(paragraph) || LineRatio(root, render) is not { } ratio)
        {
            return 0;
        }

        float natural = ratio * FormattingSize(root.Size);
        float half = (SpacedLine(natural, paragraph) - natural) / 2;
        return paragraph.LineAtLeast is not null ? half : -half;
    }

    /// <summary>A run's style for Egami.Fonts in <see cref="Units"/>, with the paragraph's line height.</summary>
    private static TextStyle Style(OdgRunStyle run, OdgParagraph paragraph, Dictionary<OdgRunStyle, TextStyle> styles, OdgRenderContext render)
    {
        LineHeight? lineHeight = paragraph.LineFixed is { } fixedHeight ? LineHeight.Absolute(fixedHeight * Units) : null;
        // Only a style whose line height is its own can be shared between paragraphs.
        bool shared = paragraph.LineFixed is null && paragraph.LineProportional is null && !AddsLineSpace(paragraph);
        if (shared && styles.TryGetValue(run, out TextStyle? cached))
        {
            return cached;
        }

        int weight = render.Fonts.Weight(run.Family, run.Weight);
        IReadOnlyList<FontFamily> families = render.Fonts.Families(run.Family, weight, run.Italic);
        FontStyle fontStyle = new(weight, 5, run.Italic ? FontSlant.Italic : FontSlant.Upright);

        if (lineHeight is null && LineRatio(run, render, weight == run.Weight ? families : null) is { } ratio)
        {
            lineHeight = AddsLineSpace(paragraph)
                ? LineHeight.Absolute(SpacedLine(ratio * FormattingSize(run.Size), paragraph) * Units)
                : LineHeight.Multiple(ratio * (paragraph.LineProportional ?? 1));
        }

        TextStyle style = new()
        {
            FontFamilies = families,
            Size = FormattingSize(run.Size) * Units,
            FontStyle = fontStyle,
            Color = run.Color.ToRgba8(),
            Decoration = run.Lines != TextDecorationLines.None ? new TextDecoration { Lines = run.Lines, Style = run.LineStyle } : null,
            BaselineShift = run.Rise != 0 ? -run.Rise * Units : null,
            LetterSpacing = run.LetterSpacing != 0 ? run.LetterSpacing * Units : null,
            Background = run.Highlight?.ToRgba8(),
            Shadows = run.Shadow ? [new TextShadow(new Vector2(run.Size * Units / 18), 0, new Rgba8(0x80, 0x80, 0x80, 255))] : null,
            LineHeight = lineHeight,
            Features = run.Kerning ? null : s_noKerning,
        };

        if (shared)
        {
            styles[run] = style;
        }

        return style;
    }
}
