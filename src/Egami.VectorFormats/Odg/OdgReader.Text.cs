using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Fonts.Layout;
using Egami.Pixels;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>Text in shapes (ODF 1.3 Part 3, 5 and 6): paragraphs, headings, lists, spans, links, spaces, tabs, breaks and fields.</summary>
internal sealed partial class OdgReader
{
    /// <summary>The font size when no style gives one, as LibreOffice Draw's default.</summary>
    private const float DefaultFontSize = 18;

    /// <summary>The deepest lists and spans may nest.</summary>
    private const int MaxTextDepth = 32;

    /// <summary>The relative luminance below which a fill is dark for automatic text, as LibreOffice was seen to draw it.</summary>
    private const double DarkFill = 0.325;

    /// <summary>The colour of text in the automatic colour, in the shape being read.</summary>
    private Rgba8 _windowColor = new(0, 0, 0, 255);

    private const int MaxKeptStylePairs = 256;
    private readonly Dictionary<(IReadOnlyDictionary<XName, string>, IReadOnlyDictionary<XName, string>), Dictionary<XName, string>> _over = [];

    // The number each list level last took, for labels that show the levels above; and what each list style's level ended
    // with, for a list that goes on from the one before.
    private readonly int[] _listNumbers = new int[MaxTextDepth + 2];
    private readonly Dictionary<(XElement Style, int Level), int> _continued = [];

    // Whether any text read holds a field that shows something of its page.
    private bool _hasFields;

    // The run being read: its text grows in a builder, so that many short pieces cost their length and no more.
    private readonly StringBuilder _runText = new();
    private string? _runFirst;
    private OdgRunStyle? _runStyle;

    /// <summary>
    /// The text of a shape, laid out in <paramref name="area"/> of its box less the style's padding; null when it holds no text.
    /// The style is <paramref name="owner"/>'s (a frame holding a text box) or <paramref name="element"/>'s own.
    /// </summary>
    private OdgText? Text(XElement element, int scope, RectF area, XElement? owner = null)
    {
        if (!element.Elements().Any(e => e.Name.Namespace == TextNs))
        {
            return null;
        }

        (string family, string? styleName) = StyleOf(owner ?? element);
        IReadOnlyDictionary<XName, string> graphic = _styles.Properties(scope, family, styleName, StyleNs + "graphic-properties");
        _windowColor = WindowColor(graphic);
        IReadOnlyDictionary<XName, string> shapeText = _styles.Properties(scope, family, styleName, StyleNs + "text-properties");
        IReadOnlyDictionary<XName, string> shapeParagraph = _styles.Properties(scope, family, styleName, StyleNs + "paragraph-properties");
        // Most shapes hold one empty paragraph, which draws nothing: their paragraph style is not looked up.
        if ((owner ?? element).Attr(DrawNs, "text-style-name") is { } textStyle && element.Elements().Any(e => e.Name.Namespace == TextNs && !e.IsEmpty))
        {
            // The shape's own paragraph style stands over its graphic style, and under each paragraph's.
            shapeText = Over(shapeText, _styles.Own(scope, "paragraph", textStyle, StyleNs + "text-properties"));
            shapeParagraph = Over(shapeParagraph, _styles.Own(scope, "paragraph", textStyle, StyleNs + "paragraph-properties"));
        }

        TextScope text = new(scope, shapeText, shapeParagraph, _styles.StyleElement(scope, family, styleName, TextNs + "list-style"));
        Array.Clear(_listNumbers);
        _continued.Clear();

        OdgText result = new();
        Walk(element, text, result.Paragraphs, level: -1, listStyle: null, depth: 0);
        if (!result.Paragraphs.Exists(p => p.Runs.Exists(r => !string.IsNullOrWhiteSpace(r.Text)) || p.Label is not null))
        {
            return null;
        }

        float Padding(string side) => (float)Math.Max(0, graphic.Length(FoNs, "padding-" + side) ?? graphic.Length(FoNs, "padding") ?? 0);
        float left = Padding("left"), top = Padding("top"), right = Padding("right"), bottom = Padding("bottom");
        result.Area = new RectF(area.X + left, area.Y + top, Math.Max(0, area.Width - left - right), Math.Max(0, area.Height - top - bottom));
        result.VerticalAlign = graphic.Get(DrawNs, "textarea-vertical-align") ?? "top";
        result.HorizontalAlign = graphic.Get(DrawNs, "textarea-horizontal-align") ?? "justify";
        // A text box wraps whatever fo:wrap-option says; only a shape's own text may be set not to.
        result.Wrap = graphic.Get(DrawNs, "auto-grow-width") != "true" && (owner is not null || graphic.Get(FoNs, "wrap-option") != "no-wrap");
        if (graphic.Get(StyleNs, "writing-mode") is "tb-rl" or "tb-lr" or "tb")
        {
            _report.Warn("Odg.VerticalText", "Vertical text (style:writing-mode tb-rl) is laid out horizontally.");
        }

        return result;
    }

    /// <summary>
    /// <paramref name="under"/> with <paramref name="over"/>'s properties over it. Shapes mostly share their styles, so the
    /// results of the first pairs are kept.
    /// </summary>
    private IReadOnlyDictionary<XName, string> Over(IReadOnlyDictionary<XName, string> under, IReadOnlyDictionary<XName, string> over)
    {
        if (over.Count == 0)
        {
            return under;
        }

        if (!_over.TryGetValue((under, over), out Dictionary<XName, string>? result))
        {
            result = new(under);
            OdgStyles.Overlay(result, over);
            if (_over.Count < MaxKeptStylePairs)
            {
                _over[(under, over)] = result;
            }
        }

        return result;
    }

    /// <summary>The automatic text colour in a shape: black, or white on a dark solid fill.</summary>
    private static Rgba8 WindowColor(IReadOnlyDictionary<XName, string> graphic)
    {
        string? fill = graphic.Get(DrawNs, "fill");
        string? color = graphic.Get(DrawNs, "fill-color");
        bool solid = fill == "solid" || (fill is null && color is not null);
        Rgba8 paper = (solid ? OdfUnits.Color(color) : null) ?? new Rgba8(255, 255, 255, 255);
        double luminance = (0.2126 * Linear(paper.R)) + (0.7152 * Linear(paper.G)) + (0.0722 * Linear(paper.B));
        return luminance < DarkFill ? new Rgba8(255, 255, 255, 255) : new Rgba8(0, 0, 0, 255);

        static double Linear(byte value) => value <= 10 ? value / (255 * 12.92) : Math.Pow(((value / 255.0) + 0.055) / 1.055, 2.4);
    }

    /// <summary>The text defaults of a shape: its style's text and paragraph properties and its list style.</summary>
    private sealed record TextScope(int Scope, IReadOnlyDictionary<XName, string> Text, IReadOnlyDictionary<XName, string> Paragraph, XElement? ListStyle);

    private void Walk(XElement container, TextScope shape, List<OdgParagraph> paragraphs, int level, XElement? listStyle, int depth)
    {
        if (depth > MaxTextDepth)
        {
            return;
        }

        foreach (XElement child in container.Elements())
        {
            Count();
            if (child.Name == TextNs + "p" || child.Name == TextNs + "h")
            {
                paragraphs.Add(Paragraph(child, shape, level, listStyle, number: null));
            }
            else if (child.Name == TextNs + "list")
            {
                List(child, shape, paragraphs, level, listStyle, depth + 1);
            }
            else if (child.Name == TextNs + "section" || child.Name == TextNs + "soft-page-break")
            {
                Walk(child, shape, paragraphs, level, listStyle, depth + 1);
            }
        }
    }

    /// <summary>A list's items, one level deeper, in its own list style or the one around it.</summary>
    private void List(XElement list, TextScope shape, List<OdgParagraph> paragraphs, int level, XElement? listStyle, int depth)
    {
        if (depth > MaxTextDepth)
        {
            return;
        }

        XElement? style = _styles.ListStyle(shape.Scope, list.Attr(TextNs, "style-name")) ?? listStyle ?? shape.ListStyle;
        int itemLevel = level + 1;
        int number = StartValue(style, itemLevel) - 1;
        if (list.Attr(TextNs, "continue-numbering") == "true" && style is not null && _continued.TryGetValue((style, itemLevel), out int last))
        {
            number = last;
        }
        foreach (XElement item in list.Elements())
        {
            bool header = item.Name == TextNs + "list-header";
            if (!header && item.Name != TextNs + "list-item")
            {
                continue;
            }

            if (!header)
            {
                number = OdfUnits.Int(item.Attr(TextNs, "start-value")) is { } start ? start : (int)Math.Min(number + 1L, int.MaxValue);
                _listNumbers[itemLevel] = number;
                if (style is not null)
                {
                    _continued[(style, itemLevel)] = number;
                }
            }

            bool first = true;
            foreach (XElement inner in item.Elements())
            {
                Count();
                if (inner.Name == TextNs + "p" || inner.Name == TextNs + "h")
                {
                    paragraphs.Add(Paragraph(inner, shape, itemLevel, style, first && !header ? number : null));
                    first = false;
                }
                else if (inner.Name == TextNs + "list")
                {
                    List(inner, shape, paragraphs, itemLevel, style, depth + 1);
                    first = false;
                }
            }
        }
    }

    /// <summary>The number a list level starts at (text:start-value of its level style), 1 by default.</summary>
    private int StartValue(XElement? listStyle, int level) =>
        OdfUnits.Int(_styles.Level(listStyle, level + 1)?.Attr(TextNs, "start-value")) ?? 1;

    /// <summary>A list item's number, after the numbers of the levels above that its level shows (text:display-levels).</summary>
    private string NumberText(XElement listStyle, XElement levelStyle, int level, int number, string format)
    {
        int shown = Math.Clamp(OdfUnits.Int(levelStyle.Attr(TextNs, "display-levels")) ?? 1, 1, level + 1);
        if (shown == 1)
        {
            return Numeral(number, format);
        }

        List<string> parts = [];
        for (int above = level - shown + 1; above < level; above++)
        {
            XElement? style = _styles.Level(listStyle, above + 1);
            if (style?.Attr(StyleNs, "num-format") is not "" && style?.Name.LocalName == "list-level-style-number")
            {
                int value = _listNumbers[above] != 0 ? _listNumbers[above] : StartValue(listStyle, above);
                parts.Add(Numeral(value, style.Attr(StyleNs, "num-format") ?? "1"));
            }
        }

        parts.Add(Numeral(number, format));
        return string.Join('.', parts);
    }

    private OdgParagraph Paragraph(XElement p, TextScope shape, int level, XElement? listStyle, int? number)
    {
        string? styleName = p.Attr(TextNs, "style-name");
        Dictionary<XName, string> paragraphProps = new(shape.Paragraph);
        IReadOnlyDictionary<XName, string> ownParagraph = _styles.Own(shape.Scope, "paragraph", styleName, StyleNs + "paragraph-properties");
        OdgStyles.Overlay(paragraphProps, ownParagraph);

        Dictionary<XName, string> textProps = new(shape.Text);
        OdgStyles.Overlay(textProps, _styles.Own(shape.Scope, "paragraph", styleName, StyleNs + "text-properties"));

        // The size is settled in points here, so that a percentage below, or a raised or lowered position, takes it once.
        float size = DefaultFontSize;
        if (textProps.Get(FoNs, "font-size") is { } sizeText)
        {
            size = sizeText.EndsWith('%') ? (float)(size * (OdfUnits.Percent(sizeText) ?? 100) / 100) : (float)(OdfUnits.Length(sizeText) ?? size);
        }

        size = size > 0 && float.IsFinite(size) ? size : DefaultFontSize;
        textProps[FoNs + "font-size"] = size.ToString("R", CultureInfo.InvariantCulture) + "pt";

        OdgRunStyle style = RunStyle(textProps, DefaultFontSize);
        OdgParagraph paragraph = new()
        {
            Style = style,
            Align = paragraphProps.Get(FoNs, "text-align") switch
            {
                "center" => TextAlign.Center,
                "end" => TextAlign.End,
                "right" => TextAlign.Right,
                "left" => TextAlign.Left,
                "justify" => TextAlign.Justify,
                _ => TextAlign.Start,
            },
            MarginLeft = (float)(paragraphProps.Length(FoNs, "margin-left") ?? 0),
            MarginRight = (float)(paragraphProps.Length(FoNs, "margin-right") ?? 0),
            Indent = (float)(paragraphProps.Length(FoNs, "text-indent") ?? 0),
            SpaceBefore = (float)Math.Max(0, paragraphProps.Length(FoNs, "margin-top") ?? 0),
            SpaceAfter = (float)Math.Max(0, paragraphProps.Length(FoNs, "margin-bottom") ?? 0),
            LineSpacing = (float)(paragraphProps.Length(StyleNs, "line-spacing") ?? 0),
            LineAtLeast = (float?)paragraphProps.Length(StyleNs, "line-height-at-least"),
        };

        if (paragraphProps.Get(FoNs, "line-height") is { } lineHeight)
        {
            if (lineHeight.EndsWith('%'))
            {
                // A share of the font's own line height, its ascent and descent, as LibreOffice takes it.
                paragraph.LineProportional = OdfUnits.Percent(lineHeight) is { } percent && percent > 0 ? (float)(percent / 100) : null;
            }
            else if (OdfUnits.Length(lineHeight) is { } fixedHeight && fixedHeight > 0)
            {
                paragraph.LineFixed = (float)fixedHeight;
            }
        }

        if (level >= 0)
        {
            ListLabel(paragraph, listStyle, level, number, textProps, size, ownParagraph.ContainsKey(FoNs + "margin-left"));
        }

        Runs(p, shape.Scope, textProps, size, paragraph.Runs, 0);
        EndRun(paragraph.Runs);
        return paragraph;
    }

    /// <summary>A list item's bullet or number, its style and where it goes, from the list style's level.</summary>
    private void ListLabel(OdgParagraph paragraph, XElement? listStyle, int level, int? number, Dictionary<XName, string> textProps, float size, bool ownMargin)
    {
        XElement? levelStyle = _styles.Level(listStyle, level + 1);
        if (levelStyle is null)
        {
            return;
        }

        // Where the label and the text start: the level's label alignment (ODF 1.2 and later) or its space-before.
        XElement? properties = _styles.Child(levelStyle, StyleNs + "list-level-properties");
        XElement? alignment = _styles.Child(properties, StyleNs + "list-level-label-alignment");
        if (alignment is not null)
        {
            float margin = (float)(OdfUnits.Length(alignment.Attr(FoNs, "margin-left")) ?? 0);
            float indent = (float)(OdfUnits.Length(alignment.Attr(FoNs, "text-indent")) ?? 0);
            if (!ownMargin)
            {
                paragraph.MarginLeft = margin;
                paragraph.Indent = 0;
                paragraph.LabelIndent = margin + indent;
            }
            else
            {
                paragraph.LabelIndent = paragraph.MarginLeft + paragraph.Indent;
                paragraph.Indent = 0;
            }
        }
        else if (properties is not null)
        {
            float before = (float)(OdfUnits.Length(properties.Attr(TextNs, "space-before")) ?? 0);
            float width = (float)(OdfUnits.Length(properties.Attr(TextNs, "min-label-width")) ?? 0);
            // Both add to the paragraph's margin (ODF 1.3 Part 3, 19.891 text:space-before).
            paragraph.LabelIndent = paragraph.MarginLeft + before;
            paragraph.MarginLeft += before + width;
        }
        else
        {
            paragraph.LabelIndent = paragraph.MarginLeft + paragraph.Indent;
        }

        if (number is null)
        {
            return;
        }

        Dictionary<XName, string> labelProps = new(textProps);
        OdgStyles.Merge(labelProps, _styles.Child(levelStyle, StyleNs + "text-properties"));
        if (levelStyle.Name.LocalName == "list-level-style-bullet")
        {
            string bullet = levelStyle.Attr(TextNs, "bullet-char") ?? "\u2022";
            if (bullet.Length == 0)
            {
                return;
            }

            // A bullet's size is a share of the text's (text:bullet-relative-size).
            if (OdfUnits.Percent(levelStyle.Attr(TextNs, "bullet-relative-size")) is { } relative && relative > 0)
            {
                labelProps[FoNs + "font-size"] = (size * relative / 100).ToString("0.###", CultureInfo.InvariantCulture) + "pt";
            }

            TakeText(bullet.Length);
            paragraph.Label = bullet;
        }
        else if (levelStyle.Name.LocalName == "list-level-style-number")
        {
            string format = levelStyle.Attr(StyleNs, "num-format") ?? "1";
            if (format.Length == 0)
            {
                return;
            }

            string? prefix = levelStyle.Attr(StyleNs, "num-prefix"), suffix = levelStyle.Attr(StyleNs, "num-suffix");
            TakeText((long)(prefix?.Length ?? 0) + (suffix?.Length ?? 0));
            string digits = NumberText(listStyle!, levelStyle, level, number.Value, format);
            TakeText(digits.Length);
            paragraph.Label = prefix + digits + suffix;
        }
        else
        {
            if (levelStyle.Name.LocalName == "list-level-style-image")
            {
                _report.Warn("Odg.ImageBullet", "Picture bullets are drawn as round bullets.");
                paragraph.Label = "\u2022";
            }
            else
            {
                return;
            }
        }

        paragraph.LabelStyle = RunStyle(labelProps, size);
    }

    /// <summary>A list number in a style:num-format: 1, a, A, i or I.</summary>
    internal static string Numeral(int value, string format)
    {
        switch (format)
        {
            case "a" or "A":
                {
                    if (value <= 0)
                    {
                        return value.ToString(CultureInfo.InvariantCulture);
                    }

                    StringBuilder letters = new();
                    int n = value;
                    while (n > 0 && letters.Length < 16)
                    {
                        n--;
                        letters.Insert(0, (char)((format == "a" ? 'a' : 'A') + (n % 26)));
                        n /= 26;
                    }

                    return letters.ToString();
                }

            case "i" or "I":
                {
                    if (value is <= 0 or >= 4000)
                    {
                        return value.ToString(CultureInfo.InvariantCulture);
                    }

                    ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
                    string[] numerals = ["m", "cm", "d", "cd", "c", "xc", "l", "xl", "x", "ix", "v", "iv", "i"];
                    StringBuilder roman = new();
                    int n = value;
                    for (int i = 0; i < values.Length; i++)
                    {
                        while (n >= values[i])
                        {
                            roman.Append(numerals[i]);
                            n -= values[i];
                        }
                    }

                    return format == "I" ? roman.ToString().ToUpperInvariant() : roman.ToString();
                }

            default:
                return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The runs of a paragraph or span: text, spaces, tabs, breaks, spans, links and fields, each in its resolved style.</summary>
    private void Runs(XElement container, int scope, Dictionary<XName, string> props, float parentSize, List<OdgRun> runs, int depth)
    {
        if (depth > MaxTextDepth)
        {
            return;
        }

        OdgRunStyle style = RunStyle(props, parentSize);
        foreach (XNode node in container.Nodes())
        {
            if (node is XText text)
            {
                // Runs of white space in ODF text collapse to one space (ODF 1.3 Part 3, 6.1.2).
                Add(Collapse(text.Value), style);
                continue;
            }

            if (node is not XElement child)
            {
                continue;
            }

            Count();
            if (child.Name.Namespace != TextNs)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "s":
                    Add(new string(' ', Math.Clamp(OdfUnits.Int(child.Attr(TextNs, "c")) ?? 1, 1, 1000)), style);
                    break;
                case "tab":
                    Add("\t", style);
                    break;
                case "line-break":
                    Add("\u2028", style);
                    break;
                case "span":
                case "a":
                    {
                        Dictionary<XName, string> spanProps = props;
                        if (child.Attr(TextNs, "style-name") is { } spanStyle)
                        {
                            spanProps = new Dictionary<XName, string>(props);
                            OdgStyles.Overlay(spanProps, _styles.Own(scope, "text", spanStyle, StyleNs + "text-properties"));
                        }

                        Runs(child, scope, spanProps, parentSize, runs, depth + 1);
                        break;
                    }

                case "note":
                case "annotation":
                case "annotation-end":
                case "bookmark":
                case "bookmark-start":
                case "bookmark-end":
                case "reference-mark":
                case "reference-mark-start":
                case "reference-mark-end":
                case "soft-page-break":
                case "change":
                case "change-start":
                case "change-end":
                    break;
                case "page-number":
                case "page-count":
                case "page-name":
                    {
                        OdgField field = child.Name.LocalName switch { "page-number" => OdgField.PageNumber, "page-count" => OdgField.PageCount, _ => OdgField.PageName };
                        EndRun(runs);
                        string saved = Collapse(child.Value);
                        TakeText(saved.Length);
                        runs.Add(new OdgRun(saved, style, field, child.Attr(StyleNs, "num-format")));
                        _hasFields = true;
                        break;
                    }

                default:
                    // A field (date, author and the like) shows the text it was saved with.
                    Add(Collapse(child.Value), style);
                    break;
            }
        }

        void Add(string value, OdgRunStyle runStyle) => AddText(runs, value, runStyle);
    }

    private void AddText(List<OdgRun> runs, string value, OdgRunStyle style)
    {
        if (value.Length == 0)
        {
            return;
        }

        TakeText(value.Length);
        if (ReferenceEquals(_runStyle, style))
        {
            if (_runFirst is not null)
            {
                _runText.Append(_runFirst);
                _runFirst = null;
            }

            _runText.Append(value);
            return;
        }

        EndRun(runs);
        _runStyle = style;
        _runFirst = value;
    }

    /// <summary>Adds the run being read, if there is one, to <paramref name="runs"/>.</summary>
    private void EndRun(List<OdgRun> runs)
    {
        if (_runStyle is null)
        {
            return;
        }

        runs.Add(new OdgRun(_runFirst ?? _runText.ToString(), _runStyle));
        _runText.Clear();
        _runFirst = null;
        _runStyle = null;
    }

    private static string Collapse(string text)
    {
        if (!text.AsSpan().ContainsAny(" \t\r\n"))
        {
            return text;
        }

        StringBuilder builder = new(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (!space)
                {
                    builder.Append(' ');
                }

                space = true;
            }
            else
            {
                builder.Append(c);
                space = false;
            }
        }

        return builder.ToString();
    }

    /// <summary>A run's formatting from text properties (style:text-properties), a percentage font size taken of <paramref name="parentSize"/>.</summary>
    private OdgRunStyle RunStyle(IReadOnlyDictionary<XName, string> props, float parentSize)
    {
        string family = props.Get(StyleNs, "font-name") is { } fontName ? _styles.FontFamily(fontName)
            : props.Get(FoNs, "font-family") is { } fontFamily ? OdgStyles.Unquote(fontFamily) : "Liberation Sans";

        float size = parentSize;
        if (props.Get(FoNs, "font-size") is { } sizeText)
        {
            size = sizeText.EndsWith('%') ? (float)(parentSize * (OdfUnits.Percent(sizeText) ?? 100) / 100) : (float)(OdfUnits.Length(sizeText) ?? parentSize);
        }

        if (!(size > 0) || !float.IsFinite(size))
        {
            size = DefaultFontSize;
        }

        size = Math.Min(size, 4000);

        int weight = props.Get(FoNs, "font-weight") switch
        {
            "bold" => 700,
            "normal" or null => 400,
            { } w => Math.Clamp(OdfUnits.Int(w) ?? 400, 1, 1000),
        };

        bool italic = props.Get(FoNs, "font-style") is "italic" or "oblique";
        // Text in the automatic colour is opaque: LibreOffice writes it with an opacity of 0 % that does not apply.
        bool automatic = props.Get(StyleNs, "use-window-font-color") == "true";
        RgbaF32 color = automatic ? RgbaF32.FromRgba8(_windowColor) : Color(props.Get(FoNs, "color"), new Rgba8(0, 0, 0, 255));
        if (!automatic && OdfUnits.Percent(props.Get(LoExtNs, "opacity")) is { } opacity)
        {
            color.A *= (float)Math.Clamp(opacity / 100, 0, 1);
        }

        TextDecorationLines lines = TextDecorationLines.None;
        TextDecorationStyle lineStyle = TextDecorationStyle.Solid;
        if (Decoration(props, "underline") is { } underline)
        {
            lines |= TextDecorationLines.Underline;
            lineStyle = underline;
        }

        if (Decoration(props, "overline") is { } overline)
        {
            lines |= TextDecorationLines.Overline;
            lineStyle = lines == TextDecorationLines.Overline ? overline : lineStyle;
        }

        if (Decoration(props, "line-through") is { } through)
        {
            lines |= TextDecorationLines.LineThrough;
            lineStyle = lines == TextDecorationLines.LineThrough ? through : lineStyle;
        }

        // style:text-position: "super", "sub" or a percentage raise, then the relative font size.
        float rise = 0;
        if (props.Get(StyleNs, "text-position") is { } position)
        {
            string[] parts = position.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
            {
                double raise = parts[0] switch
                {
                    "super" => 33,
                    "sub" => -33,
                    _ => OdfUnits.Percent(parts[0]) ?? 0,
                };

                double scale = parts.Length > 1 ? OdfUnits.Percent(parts[1]) ?? 100 : 58;
                rise = (float)(size * raise / 100);
                if (raise != 0)
                {
                    size = (float)Math.Clamp(size * scale / 100, 1, 4000);
                }
            }
        }

        // Within the font's size backwards and ten times it forwards, far past any spacing text is set with.
        float letterSpacing = props.Get(FoNs, "letter-spacing") is { } spacing && spacing != "normal"
            ? Math.Clamp((float)(OdfUnits.Length(spacing) ?? 0), -size, 10 * size) : 0;
        RgbaF32? highlight = props.Get(FoNs, "background-color") is { } background && OdfUnits.Color(background) is { } bg ? RgbaF32.FromRgba8(bg) : null;
        bool shadow = props.Get(FoNs, "text-shadow") is { } textShadow && textShadow != "none";
        if (props.Get(StyleNs, "text-outline") == "true")
        {
            _report.Warn("Odg.TextOutline", "Outlined text (style:text-outline) is drawn filled.");
        }

        // Pair kerning only where the style asks for it: LibreOffice writes style:letter-kerning="true" when it is on.
        bool kerning = props.Get(StyleNs, "letter-kerning") == "true";
        float widthScale = props.Get(StyleNs, "text-scale") is { } textScale && OdfUnits.Percent(textScale) is { } percent && percent is >= 1 and <= 1000
            ? (float)(percent / 100) : 1;
        return new OdgRunStyle(family, size, weight, italic, color, lines, lineStyle, rise, letterSpacing, highlight, shadow, kerning, widthScale);
    }

    private static TextDecorationStyle? Decoration(IReadOnlyDictionary<XName, string> props, string kind)
    {
        string? style = props.Get(StyleNs, "text-" + kind + "-style");
        if (style is null or "none")
        {
            return null;
        }

        if (props.Get(StyleNs, "text-" + kind + "-type") == "double")
        {
            return TextDecorationStyle.Double;
        }

        return style switch
        {
            "dotted" => TextDecorationStyle.Dotted,
            "dash" or "long-dash" or "dot-dash" or "dot-dot-dash" => TextDecorationStyle.Dashed,
            "wave" => TextDecorationStyle.Wavy,
            _ => TextDecorationStyle.Solid,
        };
    }
}
