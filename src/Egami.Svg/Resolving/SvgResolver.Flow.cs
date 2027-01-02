using System.Numerics;
using System.Text;

using Egami.Css;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Svg.Reading;
using Egami.Svg.Styling;
using Egami.Svg.Text;
using Egami.Svg.Values;

namespace Egami.Svg.Resolving;

internal sealed partial class SvgResolver
{
    /// <summary>
    /// Wrapped text (SVG 2 section 11.4, question 12): with inline-size the text fills lines of that length from its x and y,
    /// aligned by text-anchor, as 2.8.2's paragraph layout lays them; with shape-inside each line band across the shapes (less
    /// shape-subtract with its shape-margin, and shape-padding inside) takes text in every free interval in turn, as Inkscape
    /// flows text in a shape. Position lists, textPath and dx and dy do not apply to wrapped text.
    /// </summary>
    private SvgGroup? FlowText(SvgElement element, SvgStyle style, in SvgContext context, float? inlineSize, List<string> shapes)
    {
        string whiteSpace = Keyword(style.Css, "white-space") ?? "normal";
        SvgTextTree tree = SvgTextTree.Build(element, _document, _referencedText ??= ReferencedText, whiteSpace);
        Dictionary<SvgTextTree, (SvgStyle Style, CssComputedStyle Css)> styles = new(ReferenceEqualityComparer.Instance) { [tree] = (style, context.Css!) };
        StyleTree(tree, styles);
        int count = tree.CharCount();
        if (count == 0)
        {
            return null;
        }

        // One chunk: positions do not apply.
        List<SvgTextChunk> chunks = Chunks(tree, styles, new SvgCharPosition[count], context);
        StringBuilder text = new();
        List<SvgTextSpan> spans = [];
        foreach (SvgTextChunk chunk in chunks)
        {
            int offset = text.Length;
            text.Append(chunk.Text);
            foreach (SvgTextSpan span in chunk.Spans)
            {
                spans.Add(span.Copy(span.Start + offset, span.End + offset));
            }
        }

        if (spans.Count == 0)
        {
            return null;
        }

        // A run's style index is 0 for the default style (the first span's), else 1 plus its span's index.
        List<StyleSpan> styleSpans = [.. spans.Select(span => new StyleSpan(span.Start, span.End - span.Start, LayoutStyle(span, shapes.Count > 0)))];
        SvgTextSpan Owner(int index) => spans[Math.Clamp(index - 1, 0, spans.Count - 1)];

        string anchor = Keyword(style.Css, "text-anchor") ?? "start";
        string? align = Keyword(style.Css, "text-align");
        bool rtl = Keyword(style.Css, "direction") == "rtl";
        TextAlign textAlign = (shapes.Count > 0 && align is not null and not "start" ? align : anchor) switch
        {
            "middle" or "center" => TextAlign.Center,
            "end" => TextAlign.End,
            "left" => TextAlign.Left,
            "right" => TextAlign.Right,
            "justify" => TextAlign.Justify,
            _ => TextAlign.Start,
        };
        Paragraph paragraph = Paragraph.Create(new RichText(text.ToString(), styleSpans), new ParagraphStyle
        {
            Align = textAlign,
            // Each span carries its own features; the default's would be added to every span's.
            DefaultStyle = styleSpans[0].Style with { Features = null },
            Fallback = Fonts.Fallback,
            Direction = rtl ? Egami.Fonts.Unicode.TextDirection.RightToLeft : Egami.Fonts.Unicode.TextDirection.LeftToRight,
        });

        List<(GlyphRun Run, Vector2 Offset, SvgTextSpan Span)> runs = [];
        List<(Path Path, SvgTextSpan Span, TextDecorationLines Line)> decorations = [];
        if (shapes.Count == 0)
        {
            float x = Attr(element, "x") is string xs && SvgLength.TryParse(FirstValue(xs), out SvgLength lx) ? lx.ToPixels(context.Lengths, SvgAxis.X) : 0;
            float y = Attr(element, "y") is string ys && SvgLength.TryParse(FirstValue(ys), out SvgLength ly) ? ly.ToPixels(context.Lengths, SvgAxis.Y) : 0;
            (x, y) = (SvgLimits.Clamp(x), SvgLimits.Clamp(y));
            float size = SvgLimits.Clamp(inlineSize!.Value);
            TextLayout layout = paragraph.Layout(size);
            // The anchor point is the line's start, middle or end; a right-to-left line starts at its right edge.
            float left = x - (anchor switch { "middle" => size / 2, "end" => rtl ? 0 : size, _ => rtl ? size : 0 });
            Vector2 origin = new(left, y - layout.FirstBaseline);
            foreach (TextLine line in layout.Lines)
            {
                foreach (LayoutRun run in line.Runs)
                {
                    if (run.Glyphs is GlyphRun g)
                    {
                        runs.Add((g, origin, Owner(run.StyleIndex)));
                    }
                }
            }

            foreach (DecorationShape shape in layout.Decorations)
            {
                decorations.Add((shape.ToPath(origin), Owner(shape.StyleIndex), shape.Line));
            }
        }
        else
        {
            FlowInShapes(paragraph, Owner, shapes, style, element, context, runs, decorations);
        }

        if (runs.Count == 0)
        {
            return null;
        }

        RectF bounds = RectF.Empty;
        bool any = false;
        foreach ((GlyphRun run, Vector2 offset, _) in runs)
        {
            TextBounds b = run.Bounds;
            RectF r = new(b.Left + offset.X, b.Top + offset.Y, b.Right - b.Left, b.Bottom - b.Top);
            bounds = any ? bounds.Union(r) : r;
            any = true;
        }

        Matrix3x2 transform = ElementTransform(element, style, bounds, context.Lengths);
        SvgContext own = Into(context, transform);
        bool inClip = context.InClip;
        bool antialias = Keyword(style.Css, "text-rendering") != "optimizespeed";
        List<SvgNode> children = [];
        foreach ((Path path, SvgTextSpan span, TextDecorationLines line) in decorations.Where(d => !inClip && d.Line != TextDecorationLines.LineThrough))
        {
            AddDecoration(children, path, line == TextDecorationLines.Underline ? span.Underline : span.Overline, bounds, context.Lengths with { FontSize = span.Style.FontSize }, own, antialias);
        }

        foreach ((GlyphRun run, Vector2 offset, SvgTextSpan span) in runs)
        {
            if (!span.Visible)
            {
                continue;
            }

            GlyphRun moved = Moved(run, offset);
            if (context.InClip)
            {
                // A clip takes the glyphs' shapes, whatever paints them.
                Path outline = moved.ToPath(Vector2.Zero);
                children.Add(new SvgPath(outline.WithFillRule(span.Style.ClipRule)) { Fill = new SolidPaint(new Pixels.RgbaF32(0, 0, 0, 1)), Bounds = outline.TightBounds });
                continue;
            }

            (Paint? fill, Paint? strokePaint, Stroke? stroke) = TextPaints(span.Style, span.Element, bounds, context.Lengths with { FontSize = span.Style.FontSize }, own);
            if (fill is null && strokePaint is null)
            {
                continue;
            }

            TextBounds mb = moved.Bounds;
            children.Add(new SvgTextRun(moved)
            {
                Fill = fill,
                StrokePaint = strokePaint,
                Stroke = stroke,
                PaintOrder = span.Style.PaintOrder,
                Antialias = antialias,
                Bounds = new RectF(mb.Left, mb.Top, mb.Right - mb.Left, mb.Bottom - mb.Top),
            });
        }

        foreach ((Path path, SvgTextSpan span, TextDecorationLines line) in decorations.Where(d => !inClip && d.Line == TextDecorationLines.LineThrough))
        {
            AddDecoration(children, path, span.LineThrough, bounds, context.Lengths with { FontSize = span.Style.FontSize }, own, antialias);
        }

        return children.Count == 0 ? null : Decorate(new SvgGroup { Children = children, Bounds = bounds, Transform = transform }, element, style, context);
    }

    private static string FirstValue(string list)
    {
        string[] parts = list.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : "";
    }

    private static GlyphRun Moved(GlyphRun run, Vector2 offset)
    {
        if (offset == Vector2.Zero)
        {
            return run;
        }

        if (run.Transforms.Length > 0)
        {
            GlyphTransform[] transforms = [.. run.Transforms.ToArray().Select(t => t with { Tx = t.Tx + offset.X, Ty = t.Ty + offset.Y })];
            GlyphRun turned = GlyphRun.CreateTransformed(run.Font, run.Glyphs, transforms, run.Text, run.Clusters);
            turned.TextEnd = run.TextEnd;
            return turned;
        }

        Vector2[] positions = [.. run.Positions.ToArray().Select(p => p + offset)];
        GlyphRun shifted = GlyphRun.Create(run.Font, run.Glyphs, positions, run.Text, run.Clusters);
        shifted.TextEnd = run.TextEnd;
        return shifted;
    }

    /// <summary>A span's style for paragraph layout: its face's family, style, size, spacing, features and decorations.</summary>
    private TextStyle LayoutStyle(SvgTextSpan span, bool inShape)
    {
        Font font = span.Font.Font;
        List<FontFeature> features = [];
        if (span.SmallCaps)
        {
            features.Add(new FontFeature(new FontTag("smcp")));
        }

        if (!span.Kerning)
        {
            features.Add(new FontFeature(new FontTag("kern"), 0));
        }

        // Letter spacing turns them off in the layout itself.
        if (!span.Ligatures)
        {
            features.Add(new FontFeature(new FontTag("liga"), 0));
            features.Add(new FontFeature(new FontTag("clig"), 0));
        }

        TextDecorationLines lines = (span.Underline is null ? 0 : TextDecorationLines.Underline) |
            (span.Overline is null ? 0 : TextDecorationLines.Overline) | (span.LineThrough is null ? 0 : TextDecorationLines.LineThrough);
        FontFamily? family = Fonts.FamilyOf(font.Typeface);
        // In a shape, line-height: normal is 1.25 em, as Inkscape (which writes such text) lays it out.
        LineHeight? lineHeight = inShape ? LineHeight.Multiple(1.25f) : null;
        if (span.Style.Css is CssComputedStyle css && css.TryGetValue("line-height", out IReadOnlyList<CssComponentValue>? lh) && !SvgStyleValues.IsKeyword(lh, "normal"))
        {
            // A negative line height, or one past the float range, is invalid: the declaration is ignored.
            if (SvgStyleValues.TryNumber(lh, out float factor))
            {
                if (factor >= 0 && SvgLimits.IsSane(factor))
                {
                    lineHeight = LineHeight.Multiple(factor);
                }
            }
            else if (SvgStyleValues.TryLength(lh, out SvgLength length))
            {
                float value = length.IsPercent ? length.Value / 100 : length.ToPixels(new SvgLengthContext(_options.Dpi, span.Style.FontSize, RootFontSize, 0, 0, 0, 0), SvgAxis.Other);
                if (value >= 0 && SvgLimits.IsSane(value))
                {
                    lineHeight = length.IsPercent ? LineHeight.Multiple(value) : LineHeight.Absolute(value);
                }
            }
        }

        return new TextStyle
        {
            FontFamilies = family is null ? null : [family],
            FontStyle = font.Typeface.Style,
            Size = font.Size,
            Variations = font.Typeface.Variations.Count > 0 ? font.Typeface.Variations : null,
            Features = features.Count > 0 ? features : null,
            LetterSpacing = span.LetterSpacing,
            WordSpacing = span.WordSpacing,
            LineHeight = lineHeight,
            Decoration = lines == 0 ? null : new TextDecoration { Lines = lines },
        };
    }

    /// <summary>
    /// Flows a paragraph into shapes (shape-inside), Inkscape's way: line boxes one line height apart from the top of the area,
    /// each cut to the intervals where its em box lies wholly inside the area, each interval taking the next line at its width
    /// when the line's first word fits.
    /// </summary>
    private void FlowInShapes(
        Paragraph paragraph, Func<int, SvgTextSpan> owners, List<string> shapes, SvgStyle style, SvgElement element, in SvgContext context,
        List<(GlyphRun Run, Vector2 Offset, SvgTextSpan Span)> runs, List<(Path Path, SvgTextSpan Span, TextDecorationLines Line)> decorations)
    {
        // Each shape is filled in turn (SVG 2: the text continues in the next shape); shape-subtract and the padding apply to all.
        List<Path> areas = [];
        foreach (string url in shapes)
        {
            if (ShapeGeometry(url, context) is Path p && !p.IsEmpty)
            {
                areas.Add(p);
            }
        }

        if (areas.Count == 0)
        {
            _report.Warn("Svg.BadReference", "The text's shape-inside names no shape; the text is not drawn.", element);
            return;
        }

        SvgLengthContext lengths = context.Lengths with { FontSize = style.FontSize };
        float margin = Length(style.Css, "shape-margin", lengths);
        // A margin past any real size leaves no room for text.
        if (!SvgLimits.IsSane(margin))
        {
            return;
        }

        Path? cut = null;
        if (style.Css is CssComputedStyle css && css.TryGetValue("shape-subtract", out IReadOnlyList<CssComponentValue>? subtract))
        {
            foreach (CssComponentValue item in subtract)
            {
                if (CssUrl.TryParse(item, out CssUrl url) && ShapeGeometry(url.Url, context) is Path c)
                {
                    Path grown = margin > 0 ? c.Op(new Stroke(margin * 2) { Join = LineJoin.Round }.ToPath(c), PathOp.Union) : c;
                    cut = cut is null ? grown : cut.Op(grown, PathOp.Union);
                }
            }
        }

        float padding = Length(style.Css, "shape-padding", lengths);
        LineFlow flow = paragraph.CreateFlow();
        TextStyle first = paragraph.GetStyle(0);
        SvgTextFont font = owners(0).Font;
        float lineHeight = font.Font.Size * 1.25f;
        if (first.LineHeight is LineHeight lh)
        {
            lineHeight = lh.Kind == LineHeightKind.Absolute ? lh.Value : lh.Value * (first.Size ?? 16);
        }

        // Inkscape centres an em box scaled from the font's ascent and descent in the line height.
        float em = font.Font.Size;
        float baseline = ((lineHeight - em) / 2) + (em * font.Ascent / font.Height);
        TextAlign align = paragraph.Style.Align;
        bool rtl = paragraph.Style.Direction == Egami.Fonts.Unicode.TextDirection.RightToLeft;
        // Slack for rounding, and the flatness of the outline: fractions of the em, so small text in small shapes fits alike.
        float slack = em * 0.0005f, flatness = em * 0.002f;
        float tolerance = Math.Clamp(flatness, 1e-4f, 0.05f);
        foreach (Path shape in areas)
        {
            Path area = cut is null ? shape : shape.Op(cut, PathOp.Difference, tolerance);
            if (padding > 0)
            {
                // Padding of half the shape's longer side or more leaves nothing inside it.
                RectF outline = area.TightBounds;
                if (!(padding * 2 < Math.Max(outline.Width, outline.Height)))
                {
                    continue;
                }

                area = area.Op(new Stroke(padding * 2) { Join = LineJoin.Round }.ToPath(area), PathOp.Difference, tolerance);
            }

            if (area.IsEmpty)
            {
                continue;
            }

            List<Vector2[]> polygons = Polygons(area, flatness);
            RectF box = area.TightBounds;
            long bandWork = polygons.Sum(p => (long)p.Length) + BandCost;
            for (float y = box.Top; !flow.IsComplete && y + lineHeight <= box.Bottom + slack;)
            {
                // Each band samples every corner; a line height of nothing or next to it would make bands without end.
                if ((_bandWork += bandWork) > MaxBandWork || !(y + lineHeight > y))
                {
                    _report.Warn("Svg.BadStyle", "The line height is too small for the shape the text flows in; the rest of the text is not drawn.", element);
                    break;
                }

                bool placed = false;
                float advance = lineHeight;
                // A width the next word did not fit is not tried again until the text moves on.
                int failed = -1;
                float tooNarrow = 0;
                foreach ((float left, float right) in Free(polygons, area.FillRule, y + ((lineHeight - em) / 2), y + ((lineHeight + em) / 2), slack))
                {
                    float width = right - left;
                    int position = flow.Position;
                    if (flow.IsComplete || !(width > 0) || (position == failed && width <= tooNarrow) || flow.NextLine(width) is not TextLine line)
                    {
                        continue;
                    }

                    // A line whose first word does not fit the interval waits for a wider one.
                    if (line.Width > width + slack)
                    {
                        (failed, tooNarrow) = (position, width);
                        flow.Rewind(position);
                        continue;
                    }

                    float shift = align switch
                    {
                        TextAlign.Center => (width - line.Width) / 2,
                        TextAlign.Left => 0,
                        TextAlign.Right => width - line.Width,
                        TextAlign.End => rtl ? 0 : width - line.Width,
                        _ => rtl ? width - line.Width : 0,
                    };
                    // A line holding larger text is as high as its largest line height, its baseline as low as the lowest.
                    float lineBaseline = baseline, height = lineHeight;
                    foreach (LayoutRun run in line.Runs)
                    {
                        TextStyle rs = paragraph.GetStyle(run.StyleIndex);
                        SvgTextFont rf = owners(run.StyleIndex).Font;
                        float rh = rs.LineHeight is LineHeight r ? (r.Kind == LineHeightKind.Absolute ? r.Value : r.Value * rf.Font.Size) : rf.Font.Size * 1.25f;
                        height = Math.Max(height, rh);
                        lineBaseline = Math.Max(lineBaseline, ((rh - rf.Font.Size) / 2) + (rf.Font.Size * rf.Ascent / rf.Height));
                    }

                    Vector2 offset = new(left + shift - line.Left, y + lineBaseline - line.Baseline);
                    advance = Math.Max(advance, height);
                    placed = true;
                    foreach (LayoutRun run in line.Runs)
                    {
                        if (run.Glyphs is GlyphRun g)
                        {
                            runs.Add((g, offset, owners(run.StyleIndex)));
                        }
                    }

                    Decorate(decorations, line, offset, owners);
                }

                // Lines sit on a grid of whole line heights from the shape's top, as Inkscape steps them.
                y += placed ? advance : lineHeight;
            }
        }
    }

    /// <summary>The underline, overline and line-through of a line flowed into a shape, one rectangle across each span's runs.</summary>
    private static void Decorate(
        List<(Path Path, SvgTextSpan Span, TextDecorationLines Line)> decorations, TextLine line, Vector2 offset, Func<int, SvgTextSpan> owners)
    {
        foreach (TextDecorationLines kind in (ReadOnlySpan<TextDecorationLines>)[TextDecorationLines.Underline, TextDecorationLines.Overline, TextDecorationLines.LineThrough])
        {
            SvgTextSpan? open = null;
            float from = 0, to = 0;
            void Close()
            {
                if (open is not null && to > from)
                {
                    SvgTextFont f = open.Font;
                    float centre = line.Baseline - (kind switch
                    {
                        TextDecorationLines.Underline => f.UnderlinePosition,
                        TextDecorationLines.Overline => f.Ascent,
                        _ => f.LineThroughPosition,
                    });
                    RectF rect = new(from + offset.X, centre - (f.UnderlineThickness / 2) + offset.Y, to - from, f.UnderlineThickness);
                    decorations.Add((Path.Rect(rect), open, kind));
                }

                open = null;
            }

            // Runs are in visual order.
            foreach (LayoutRun run in line.Runs)
            {
                SvgTextSpan span = owners(run.StyleIndex);
                bool has = (kind switch
                {
                    TextDecorationLines.Underline => span.Underline,
                    TextDecorationLines.Overline => span.Overline,
                    _ => span.LineThrough,
                }) is not null;
                float left = Math.Max(run.X, line.Left), right = Math.Min(run.X + run.Advance, line.Left + line.Width);
                if (!has || !(right > left))
                {
                    Close();
                }
                else if (ReferenceEquals(open, span) && left <= to + 0.01f)
                {
                    to = Math.Max(to, right);
                }
                else
                {
                    Close();
                    (open, from, to) = (span, left, right);
                }
            }

            Close();
        }
    }

    private static float Length(CssComputedStyle? css, string name, in SvgLengthContext lengths) =>
        css is not null && css.TryGetValue(name, out IReadOnlyList<CssComponentValue>? v) && SvgStyleValues.TryLength(v, out SvgLength l) ? Math.Max(0, l.ToPixels(lengths, SvgAxis.Other)) : 0;

    /// <summary>
    /// The most work flowing text in shapes does in one load: each band counts its shape's corners and <see cref="BandCost"/>.
    /// </summary>
    private const long MaxBandWork = 1 << 26;

    /// <summary>A band's own work (its interval lists), counted in corners, so that bands of a shape with few corners are limited too.</summary>
    private const int BandCost = 256;

    private long _bandWork;

    /// <summary>A shape element's outline in the text's coordinates, its own transform applied.</summary>
    private Path? ShapeGeometry(string url, in SvgContext context)
    {
        if (SvgStyleValues.LocalId(url) is not string id || FindById(id) is not SvgElement target || !target.IsSvgOrBare(_document))
        {
            return null;
        }

        (SvgStyle targetStyle, _) = OriginalStyle(target);
        _geometryStyle = (target, targetStyle.Css);
        Path? path;
        try
        {
            path = SvgShapes.Build(target, _geometry, context.Lengths, _limits.MaxPathCommands, _report);
        }
        finally
        {
            _geometryStyle = default;
        }

        if (path is null)
        {
            return null;
        }

        Matrix3x2 m = ElementTransform(target, targetStyle, path.TightBounds, context.Lengths);
        return Placed(path.WithFillRule(targetStyle.FillRule), m);
    }

    /// <summary>The most points flattening a shape's curves makes.</summary>
    private const int MaxOutlinePoints = 1 << 20;

    /// <summary>
    /// The area's outline as closed polygons: straight edges kept as they are, curves cut into lines within the tolerance
    /// (by Wang's bound on the segments a Bezier curve needs).
    /// </summary>
    private static List<Vector2[]> Polygons(Path area, float tolerance)
    {
        ReadOnlySpan<PathVerb> verbs = area.Verbs;
        ReadOnlySpan<Vector2> points = area.Points;

        int Steps(ReadOnlySpan<Vector2> p)
        {
            float bend = (p[0] - (2 * p[1]) + p[2]).Length();
            float weight = 0.25f;
            if (p.Length == 4)
            {
                bend = Math.Max(bend, (p[1] - (2 * p[2]) + p[3]).Length());
                weight = 0.75f;
            }

            float n = MathF.Ceiling(MathF.Sqrt(weight * bend / tolerance));
            return n >= 1 ? (int)Math.Min(n, 1024) : 1;
        }

        // Curves are cut coarser where the whole outline would take too many points.
        long total = 0;
        for (int v = 0, i = 0; v < verbs.Length; v++)
        {
            int taken = verbs[v] switch { PathVerb.Quad => 2, PathVerb.Cubic => 3, PathVerb.Close => 0, _ => 1 };
            if (taken > 1)
            {
                total += Steps(points.Slice(i - 1, taken + 1));
            }

            i += taken;
        }

        double share = total > MaxOutlinePoints ? (double)MaxOutlinePoints / total : 1;
        List<Vector2[]> polygons = [];
        List<Vector2> polygon = [];
        for (int v = 0, i = 0; v < verbs.Length; v++)
        {
            PathVerb verb = verbs[v];
            int taken = verb switch { PathVerb.Quad => 2, PathVerb.Cubic => 3, PathVerb.Close => 0, _ => 1 };
            if (verb == PathVerb.Move && polygon.Count > 0)
            {
                polygons.Add([.. polygon]);
                polygon.Clear();
            }

            if (taken > 1)
            {
                ReadOnlySpan<Vector2> p = points.Slice(i - 1, taken + 1);
                int steps = Math.Max(1, (int)(Steps(p) * share));
                for (int s = 1; s <= steps; s++)
                {
                    float t = (float)s / steps;
                    Vector2 a = Vector2.Lerp(p[0], p[1], t), b = Vector2.Lerp(p[1], p[2], t);
                    Vector2 q = Vector2.Lerp(a, b, t);
                    if (taken == 3)
                    {
                        q = Vector2.Lerp(q, Vector2.Lerp(b, Vector2.Lerp(p[2], p[3], t), t), t);
                    }

                    polygon.Add(q);
                }
            }
            else if (taken == 1)
            {
                polygon.Add(points[i]);
            }

            i += taken;
        }

        if (polygon.Count > 0)
        {
            polygons.Add([.. polygon]);
        }

        return polygons;
    }

    /// <summary>The x intervals, left to right, where a band from y0 to y1 lies wholly inside the polygons (sampled at its top, middle and bottom).</summary>
    private static List<(float Left, float Right)> Free(List<Vector2[]> polygons, FillRule rule, float y0, float y1, float slack)
    {
        List<(float, float)>? result = null;
        foreach (float y in (ReadOnlySpan<float>)[y0 + slack, (y0 + y1) / 2, y1 - slack])
        {
            List<(float X, int Turn)> xs = [];
            foreach (Vector2[] polygon in polygons)
            {
                for (int i = 0; i < polygon.Length; i++)
                {
                    Vector2 a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                    if ((a.Y <= y && b.Y > y) || (b.Y <= y && a.Y > y))
                    {
                        xs.Add((a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X)), b.Y > a.Y ? 1 : -1));
                    }
                }
            }

            xs.Sort();
            List<(float, float)> line = [];
            int winding = 0;
            float from = 0;
            foreach ((float x, int turn) in xs)
            {
                bool was = rule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
                winding += turn;
                bool inside = rule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
                if (inside && !was)
                {
                    from = x;
                }
                else if (was && !inside)
                {
                    line.Add((from, x));
                }
            }

            result = result is null ? line : Intersect(result, line);
        }

        return result ?? [];
    }

    /// <summary>The overlaps of two lists of intervals, each left to right without overlaps of its own.</summary>
    private static List<(float, float)> Intersect(List<(float L, float R)> a, List<(float L, float R)> b)
    {
        List<(float, float)> result = [];
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            float l = Math.Max(a[i].L, b[j].L), r = Math.Min(a[i].R, b[j].R);
            if (r > l)
            {
                result.Add((l, r));
            }

            if (a[i].R < b[j].R)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return result;
    }
}
