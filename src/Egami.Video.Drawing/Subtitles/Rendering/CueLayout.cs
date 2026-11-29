using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// The script-wide settings layout needs: the script resolution positions and sizes are in, whether borders and shadows scale
/// with it, the wrap style, and for WebVTT the CSS look (sizes are em sizes, boxes hug each line).
/// </summary>
internal sealed record ScriptSettings(double PlayResX, double PlayResY, bool ScaledBorderAndShadow, int WrapStyle, Size? LayoutRes, bool Css, bool UnicodeWrap = true,
    (YuvMatrix Matrix, YuvRange Range)? Colors = null)
{
    /// <summary>Reads the settings of a document: ASS's [Script Info], and the built-in ones of SRT and WebVTT.</summary>
    public static ScriptSettings Of(SubtitleDocument document, Size? authored)
    {
        if (document.Format == SubtitleFormat.WebVtt)
        {
            return new ScriptSettings(384, 288, true, 0, authored, true);
        }

        if (document.Format == SubtitleFormat.Srt)
        {
            return new ScriptSettings(384, 288, true, 0, authored, false);
        }

        double x = Number(document, "PlayResX"), y = Number(document, "PlayResY");
        (x, y) = (x, y) switch
        {
            ( > 0, > 0) => (x, y),
            ( > 0, _) => (x, x == 1280 ? 1024 : x * 3 / 4),
            (_, > 0) => (y == 1024 ? 1280 : y * 4 / 3, y),
            _ => (384, 288),
        };
        string? scaled = Text(document, "ScaledBorderAndShadow");
        double lx = Number(document, "LayoutResX"), ly = Number(document, "LayoutResY");
        Size? layout = lx > 0 && ly > 0 ? new Size((int)lx, (int)ly) : authored;
        int wrap = (int)Number(document, "WrapStyle");
        // FFmpeg's subtitles filter has libass wrap an ASS script at spaces only, as VSFilter does, and converted subtitles (SRT,
        // WebVTT) at every UAX #14 opportunity.
        return new ScriptSettings(x, y, scaled is not null && scaled.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase), wrap is >= 0 and <= 3 ? wrap : 0, layout, false, UnicodeWrap: false,
            ColorsOf(Text(document, "YCbCr Matrix")));
    }

    /// <summary>
    /// The YCbCr an ASS script's colors are given in (its <c>YCbCr Matrix</c>), as FFmpeg's subtitles filter takes it: TV.709 and
    /// PC.709 in BT.709, at limited and full range; TV.601 and PC.601 in BT.601; None in the video's own; any other value, and no
    /// line at all, in limited-range BT.601 (measured on FFmpeg 8.1, whatever the video is tagged).
    /// </summary>
    private static (YuvMatrix, YuvRange)? ColorsOf(string? matrix) => matrix?.Trim().ToUpperInvariant() switch
    {
        "NONE" => null,
        "TV.709" => (YuvMatrix.Bt709, YuvRange.Limited),
        "PC.709" => (YuvMatrix.Bt709, YuvRange.Full),
        "PC.601" => (YuvMatrix.Bt601, YuvRange.Full),
        _ => (YuvMatrix.Bt601, YuvRange.Limited),
    };

    private static string? Text(SubtitleDocument document, string key)
    {
        foreach (KeyValuePair<string, string> pair in document.ScriptInfo)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static double Number(SubtitleDocument document, string key) =>
        double.TryParse(Text(document, key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
}

/// <summary>
/// Lays out one cue and draws it into an <see cref="CueImage"/>: lines broken the way libass breaks them (greedy, then the
/// balancing of wrap styles 0 and 3), each line shaped by Egami.Fonts, placed by its alignment and margins, then drawn as
/// shadow, outline (or box) and fill.
/// </summary>
internal sealed partial class CueLayout
{
    private readonly FontResolver _fonts;
    private readonly ScriptSettings _script;
    private readonly Dictionary<Typeface, float> _emRatios = [];

    /// <summary>
    /// Kerning and standard ligatures off, as libass shapes ASS for compatibility with VSFilter, which drew with GDI and neither
    /// kerned nor joined letters.
    /// </summary>
    private static readonly IReadOnlyList<FontFeature> AssFeatures =
        [new FontFeature(new FontTag("kern"), 0), new FontFeature(new FontTag("liga"), 0), new FontFeature(new FontTag("clig"), 0)];

    public CueLayout(FontResolver fonts, ScriptSettings script)
    {
        _fonts = fonts;
        _script = script;
    }

    /// <summary>One shaped line: its layout, width, ascent and descent before ScaleX and ScaleY, and where it starts in the cue's text.</summary>
    private sealed record Line(TextLayout? Layout, float Width, float Ascent, float Descent, float LastAdvance = 0, int Start = 0);

    /// <summary>Lays a cue out and draws it where the layout puts it, or returns <see langword="null"/> when nothing shows.</summary>
    public CueImage? Draw(SubtitleCue cue, SubtitleStyle style, int width, int height, EgamiContext egami) =>
        Lay(cue, cue.Spans, style, width, height, default) is { } laid ? Render(laid, Vector2.Zero, null, width, height, egami) : null;

    /// <summary>
    /// Lays a cue out for a frame of a size: its lines broken and shaped and placed by the alignment and margins, or by the
    /// frame's anchor or box, and turned into the shapes to draw. Returns <see langword="null"/> when nothing shows.
    /// </summary>
    public LaidCue? Lay(SubtitleCue cue, IReadOnlyList<SubtitleSpan> spans, SubtitleStyle style, int width, int height, in CueFrame frame, AssLook[]? looks = null, AssEvent? ev = null)
    {
        double scaleX = width / _script.PlayResX, scaleY = height / _script.PlayResY;
        double fontScale = _script.Css ? 1 : scaleY;
        double stretch = _script.LayoutRes is Size authored && authored.Width > 0 && authored.Height > 0
            ? ((double)width / authored.Width) / ((double)height / authored.Height) : 1;
        double styleScaleX = AssOverrides.Scale(style.ScaleX), styleScaleY = AssOverrides.Scale(style.ScaleY);
        if (looks is not null && FirstLook(spans, looks) is AssLook firstLook)
        {
            // The cue's scale is its first span's; spans scaled otherwise are scaled relative to it.
            styleScaleX = firstLook.ScaleX;
            styleScaleY = firstLook.ScaleY;
        }

        float sx = (float)(styleScaleX / 100 * stretch), sy = (float)(styleScaleY / 100);
        if (sx <= 0 || sy <= 0 || !float.IsFinite(sx) || !float.IsFinite(sy))
        {
            return null;
        }

        // The text and its style runs; with full ASS, drawings (\p) are placeholders as wide and tall as the drawing.
        var text = new StringBuilder();
        var runs = new List<(int Start, int Length, TextStyle Style)>();
        var spanAt = new List<int>();
        var drawings = new List<(int Index, Path Path, RectF Box, int Span)>();
        for (int s = 0; s < spans.Count; s++)
        {
            SubtitleSpan span = spans[s];
            AssLook? look = looks?[s];
            if (span.Text.Length == 0 || (span.IsDrawing && look is null))
            {
                continue;
            }

            if (span.IsDrawing)
            {
                if (DrawingOf(span.Text, look!, scaleX * stretch, scaleY) is not (Path drawn, RectF drawnBox))
                {
                    continue;
                }

                TextStyle? holder = StyleOf(span, style, fontScale, _script.Css ? 1 : scaleX, height, look);
                if (holder is null)
                {
                    continue;
                }

                drawings.Add((text.Length, drawn, drawnBox, s));
                runs.Add((text.Length, 1, holder));
                text.Append('￼');
                spanAt.Add(s);
                continue;
            }

            // A span scaled otherwise than the first: its width by the font size, its height stretched when drawn (Advanced).
            double relative = look is null || styleScaleX <= 0 ? 1 : look.ScaleX / styleScaleX;
            TextStyle? textStyle = StyleOf(span, style, fontScale * relative, _script.Css ? 1 : scaleX, height, look);
            if (textStyle is null)
            {
                continue;
            }

            runs.Add((text.Length, span.Text.Length, textStyle));
            text.Append(span.Text.Replace('￼', ' '));
            for (int i = 0; i < span.Text.Length; i++)
            {
                spanAt.Add(s);
            }
        }

        string all = text.ToString();
        if ((all.Trim().Length == 0 && drawings.Count == 0) || runs.Count == 0)
        {
            return null;
        }

        var holders = new Placeholder[drawings.Count];
        for (int i = 0; i < drawings.Count; i++)
        {
            // A drawing stands on the baseline, moved down by \pbo: its ascent is its height less that.
            RectF drawnBox = drawings[i].Box;
            AssLook look = looks![drawings[i].Span];
            double lowered = look.DrawingBaseline * scaleY * look.ScaleY / 100;
            holders[i] = new Placeholder(drawnBox.Width / sx, drawnBox.Height / sy, PlaceholderAlignment.Baseline, (float)((drawnBox.Height - lowered) / sy));
        }

        // A span scaled otherwise than the first is laid out at its width's size: its height, and its line's, is stretched back.
        float[]? tall = null;
        if (looks is not null)
        {
            tall = new float[spanAt.Count];
            for (int i = 0; i < tall.Length; i++)
            {
                AssLook look = looks[spanAt[i]];
                double t = look.ScaleX > 0 && styleScaleY > 0 ? (look.ScaleY / styleScaleY) / (look.ScaleX / styleScaleX) : 1;
                tall[i] = double.IsFinite(t) && t > 0 ? (float)t : 1;
            }
        }

        var content = new Content(holders, drawings.ConvertAll(d => d.Index), tall);
        int wrapStyle = ev?.Wrap ?? _script.WrapStyle;

        int marginLeft = cue.MarginLeft != 0 ? cue.MarginLeft : (ev?.Style ?? style).MarginLeft;
        int marginRight = cue.MarginRight != 0 ? cue.MarginRight : (ev?.Style ?? style).MarginRight;
        int marginVertical = cue.MarginVertical != 0 ? cue.MarginVertical : (ev?.Style ?? style).MarginVertical;
        float left = (float)(marginLeft * scaleX), right = (float)(width - (marginRight * scaleX));
        if (frame.BoxWidth is float boxWidth)
        {
            // A WebVTT cue box: the lines wrap to it and align in it.
            left = frame.BoxLeft;
            right = frame.BoxLeft + boxWidth;
        }

        float maxWidth = Math.Max(1, right - left);
        // Fields a span leaves unset come from the paragraph's default style, so it carries no decoration or language of its own.
        ParagraphStyle paragraph = new() { Fallback = _fonts.Fallback, DefaultStyle = runs[0].Style with { Decoration = null, Language = null } };

        if (!_script.Css)
        {
            runs = ItalicOverhangs(all, runs, paragraph, holders);
        }

        // Lines: each hard break (\N) starts a segment, and each segment wraps to the margins.
        var lines = new List<Line>();
        int segmentStart = 0;
        while (segmentStart <= all.Length)
        {
            int end = all.IndexOf('\n', segmentStart);
            if (end < 0)
            {
                end = all.Length;
            }

            foreach ((int a, int b) in Wrap(all, segmentStart, end, runs, paragraph, maxWidth / sx, wrapStyle, content))
            {
                lines.Add(Shape(all, a, b, runs, paragraph, content));
            }

            segmentStart = end + 1;
        }

        // Vertical place: the lines stack at their ascent plus descent, the block sits by the alignment and margin.
        float total = 0;
        foreach (Line line in lines)
        {
            total += (line.Ascent + line.Descent) * sy;
        }

        SubtitleAlignment alignment = cue.Alignment ?? style.Alignment;
        int row = ((int)alignment - 1) / 3, column = frame.Column ?? ((int)alignment - 1) % 3;
        float top = row switch
        {
            0 => (float)(height - (marginVertical * scaleY)) - total,
            2 => (float)(marginVertical * scaleY),
            _ => (height - total) / 2,
        };

        if (frame.BoxWidth is not null)
        {
            // A WebVTT cue starts at the top; its line settings move it.
            top = 0;
        }

        bool box = style.BorderStyle == 3;
        // Scaled borders and shadows scale as the script's x and y do (libass), so they are wider than tall on a 4:3 script
        // shown at 16:9; WebVTT's are in frame pixels.
        bool scaled = _script.ScaledBorderAndShadow && !_script.Css;
        float border = (float)(Math.Max(0, style.Outline) * (_script.ScaledBorderAndShadow ? scaleY : 1));
        float borderX = (float)(Math.Max(0, style.Outline) * (scaled ? scaleX : _script.ScaledBorderAndShadow ? scaleY : 1));
        float shadow = (float)(style.Shadow * (_script.ScaledBorderAndShadow ? scaleY : 1));
        float shadowX = (float)(style.Shadow * (scaled ? scaleX : _script.ScaledBorderAndShadow ? scaleY : 1));
        // libass counts the borders, rounded, in the rectangle collisions are found with.
        int collisionBorderY = (int)(border + 0.5f), collisionBorderX = (int)(borderX + 0.5f);
        if (box && !_script.Css)
        {
            // libass pads an opaque box by at least a pixel.
            border = Math.Max(1, border);
            borderX = Math.Max(1, borderX);
        }

        // Each line's pen origin: aligned between the margins (or in the cue box), stacked from the top.
        var origins = new Vector2[lines.Count];
        float y = top, minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            float w = line.Width * sx;
            float x = column switch
            {
                0 => left,
                2 => right - w,
                _ => ((left + right) / 2) - (w / 2),
            };
            origins[i] = new Vector2(x, y + (line.Ascent * sy));
            y += (line.Ascent + line.Descent) * sy;
            if (line.Layout is not null)
            {
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x + w);
            }
        }

        if (minX > maxX)
        {
            return null;
        }

        if (frame.Anchor is Vector2 anchor)
        {
            // \pos and \move: the alignment's point of the text's box goes to the position (libass's base point).
            float baseX = column switch
            {
                0 => minX,
                2 => maxX,
                _ => (minX + maxX) / 2,
            };
            float baseY = row switch
            {
                0 => top + total,
                2 => top,
                _ => top + (total / 2),
            };
            var move = new Vector2(anchor.X - baseX, anchor.Y - baseY);
            for (int i = 0; i < origins.Length; i++)
            {
                origins[i] += move;
            }

            minX += move.X;
            maxX += move.X;
            top += move.Y;
        }

        var placed = new List<(Line Line, Vector2 Origin)>(lines.Count);
        var lineBoxes = new List<RectF>(lines.Count);
        RectF bounds = default;
        bool any = false;
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            Vector2 origin = origins[i];
            RectF extent = new(origin.X, origin.Y - (line.Ascent * sy), line.Width * sx, (line.Ascent + line.Descent) * sy);
            lineBoxes.Add(extent);
            if (line.Layout is null)
            {
                continue;
            }

            placed.Add((line, origin));
            bounds = any ? Union(bounds, extent) : extent;
            any = true;
        }

        if (looks is not null)
        {
            return Advanced(new AdvancedInput(cue, style, looks, ev, spanAt, drawings, placed, lineBoxes, bounds, sx, sy, box, border, borderX, shadow, shadowX,
                new RectF(minX, top, maxX - minX, total), collisionBorderX, collisionBorderY, row, column, scaleX, scaleY, (float)stretch, width, height));
        }

        // The shapes, in frame pixels: each line's glyphs and decorations with their colors, its outline and its box.
        Matrix3x2 Place(Vector2 origin) => Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(origin);
        var fills = new List<(Path Path, Rgba8 Color)>();
        var outline = new PathBuilder();
        var boxes = new PathBuilder();
        foreach ((Line line, Vector2 origin) in placed)
        {
            TextLayout layout = line.Layout!;
            TextLine first = layout.Lines[0];
            var at = new Vector2(-first.Left, -first.Baseline);
            Matrix3x2 matrix = Place(origin);
            foreach (TextLine textLine in layout.Lines)
            {
                foreach (LayoutRun run in textLine.Runs)
                {
                    if (run.Glyphs is GlyphRun glyphs && glyphs.Count > 0)
                    {
                        Path path = LibassPath(glyphs, at);
                        float reslant = Reslant(glyphs.Font);
                        if (reslant != 0)
                        {
                            float baseline = at.Y + textLine.Baseline;
                            path = path.Transform(new Matrix3x2(1, 0, -reslant, 1, reslant * baseline, 0));
                        }

                        path = path.Transform(matrix);
                        fills.Add((path, layout.Paragraph.GetStyle(run.StyleIndex).Color ?? style.PrimaryColor));
                        outline.AddPath(path);
                        bounds = Union(bounds, path.Bounds);
                    }
                }
            }

            foreach (DecorationShape decoration in layout.Decorations)
            {
                float spacing = layout.Paragraph.GetStyle(decoration.StyleIndex).LetterSpacing ?? 0;
                (float lineTop, float thickness) = DecorationLine(layout, decoration);
                var pieces = new PathBuilder();
                for (int i = 0; i < decoration.Segments.Count; i++)
                {
                    DecorationSegment segment = decoration.Segments[i];
                    if (spacing != 0)
                    {
                        // libass lines each glyph's own advance, so letter spacing leaves gaps between the pieces.
                        Spaced(pieces, layout.Lines[decoration.LineIndex], decoration.StyleIndex, segment, spacing, at, lineTop, thickness);
                        continue;
                    }

                    pieces.AddRect(new RectF(segment.Left + at.X, lineTop + at.Y, segment.Right - segment.Left, thickness));
                }

                Path path = pieces.ToPath().Transform(matrix);
                fills.Add((path, decoration.Color));
                outline.AddPath(path);
                bounds = Union(bounds, path.Bounds);
            }

            if (box)
            {
                RectF lineBox = BoxOf(line, origin, sx, sy, borderX, border);
                boxes.AddRect(lineBox);
                bounds = Union(bounds, lineBox);
            }
        }

        float reach = Math.Max(border, borderX) + 2;
        RectF area = new(bounds.X - reach, bounds.Y - reach, bounds.Width + (2 * reach), bounds.Height + (2 * reach));
        if (shadow != 0 || shadowX != 0)
        {
            area = Union(area, new RectF(area.X + shadowX, area.Y + shadow, area.Width, area.Height));
        }

        // libass's rectangle for collisions: the text's box and its rounded borders, in whole pixels.
        var collision = new CueRect(
            (int)(minX - collisionBorderX + 0.5f),
            (int)(top - collisionBorderY),
            (int)(maxX - minX + (2 * collisionBorderX) + 0.5f),
            (int)(total + (2 * collisionBorderY)));
        return new LaidCue(style, fills, outline.ToPath(), boxes.ToPath(), area, box, border, borderX, shadow, shadowX)
        {
            Block = new RectF(minX, top, maxX - minX, total),
            LineBoxes = lineBoxes,
            Collision = collision,
            BoxOutlined = style.Outline > 0 || _script.Css,
        };
    }

    /// <summary>Draws a laid-out cue moved by an offset and cut to a clip rectangle, or returns <see langword="null"/> when nothing shows.</summary>
    public static CueImage? Render(LaidCue laid, Vector2 offset, RectF? clip, int width, int height, EgamiContext egami)
    {
        RectF area = laid.Area;
        float ax = area.X + offset.X, ay = area.Y + offset.Y;
        int x0 = Math.Max(0, (int)Math.Floor(ax)), y0 = Math.Max(0, (int)Math.Floor(ay));
        int x1 = Math.Min(width, (int)Math.Ceiling(ax + area.Width)), y1 = Math.Min(height, (int)Math.Ceiling(ay + area.Height));
        if (clip is RectF c)
        {
            x0 = Math.Max(x0, (int)Math.Round(c.X));
            y0 = Math.Max(y0, (int)Math.Round(c.Y));
            x1 = Math.Min(x1, (int)Math.Round(c.Right));
            y1 = Math.Min(y1, (int)Math.Round(c.Bottom));
        }

        if (laid.Groups is not null)
        {
            return RenderAdvanced(laid, offset, clip, width, height, egami);
        }

        if (x1 <= x0 || y1 <= y0)
        {
            return null;
        }

        SubtitleStyle style = laid.Style;
        float border = laid.Border, borderX = laid.BorderX, shadow = laid.Shadow, shadowX = laid.ShadowX;
        Path outlinePath = laid.Outline, boxPath = laid.Boxes;
        Raster<Rgba8> raster = Raster.Create<Rgba8>(x1 - x0, y1 - y0, egami);
        try
        {
            using (RasterCanvas<Rgba8> canvas = raster.CreateCanvas())
            {
                canvas.Translate(offset.X - x0, offset.Y - y0);
                Stroke? pen = border > 0 ? new Stroke(2 * border) { Join = LineJoin.Round, Cap = LineCap.Round } : null;
                if (laid.IsBox)
                {
                    // BorderStyle 3: an opaque box in the outline color around each line, its shadow in the back color. At Outline 0
                    // libass draws the shadow box alone (measured on FFmpeg 8.1); WebVTT's box has no outline and is always drawn.
                    if (shadow != 0 && style.BackColor.A > 0)
                    {
                        Layer(canvas, style.BackColor, c =>
                        {
                            c.Translate(shadowX, shadow);
                            c.FillPath(boxPath, Opaque(style.BackColor));
                        });
                    }

                    if (laid.BoxOutlined && style.OutlineColor.A > 0)
                    {
                        Layer(canvas, style.OutlineColor, c => c.FillPath(boxPath, Opaque(style.OutlineColor)));
                    }
                }
                else
                {
                    // BorderStyle 1: the shadow is the text with its outline, moved; the outline is the text widened.
                    if (shadow != 0 && style.BackColor.A > 0)
                    {
                        Layer(canvas, style.BackColor, c =>
                        {
                            c.Translate(shadowX, shadow);
                            Widened(c, outlinePath, pen, borderX / border, Opaque(style.BackColor));
                        });
                    }

                    if (pen is not null && style.OutlineColor.A > 0)
                    {
                        Layer(canvas, style.OutlineColor, c => Widened(c, outlinePath, pen, borderX / border, Opaque(style.OutlineColor)));
                    }
                }

                foreach ((Path path, Rgba8 color) in laid.Fills)
                {
                    if (color.A > 0)
                    {
                        canvas.FillPath(path, color);
                    }
                }
            }

            return CueImage.From(raster, x0, y0);
        }
        finally
        {
            raster.Dispose();
        }
    }

    /// <summary>Adds one decoration piece per glyph of a stretch, each the glyph's advance without the letter spacing after it.</summary>
    private static void Spaced(PathBuilder pieces, TextLine line, int styleIndex, DecorationSegment segment, float spacing, Vector2 at, float top, float thickness)
    {
        foreach (LayoutRun run in line.Runs)
        {
            if (run.StyleIndex != styleIndex || run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
            {
                continue;
            }

            ReadOnlySpan<Vector2> positions = glyphs.Positions;
            for (int g = 0; g < glyphs.Count; g++)
            {
                float x = positions[g].X, next = g + 1 < glyphs.Count ? positions[g + 1].X : glyphs.Advance;
                float advance = Math.Abs(next - x) - spacing;
                float left = Math.Min(x, x + (next < x ? -advance : 0));
                if (advance > 0 && left >= segment.Left - 0.5f && left < segment.Right - 0.5f)
                {
                    pieces.AddRect(new RectF(left + at.X, top + at.Y, advance, thickness));
                }
            }
        }
    }

    /// <summary>
    /// How much more x per unit of height above the baseline libass slants a synthetic italic than Egami.Fonts does (tan 14°):
    /// libass shears an outline by 0x5700 / 65536 (about tan 18.77°, as GDI does), or by 0x2d24 / 65536 (tan 10°) when the font
    /// has PostScript (CFF) outlines; 0 when the font is not a synthetic italic. The advance stays the same.
    /// </summary>
    internal static float Reslant(Font font)
    {
        if ((font.Synthesis & FontSynthesis.Italic) == 0 || !font.AllowSynthesis)
        {
            return 0;
        }

        return (font.Typeface.Outlines == FontOutlines.Cff ? 0x2d24 : 0x5700) / 65536f - EgamiSkew;
    }

    /// <summary>
    /// libass's synthetic bold for a font that has it: FreeType's emboldening by an em/64 strength, which grows the outline by the
    /// strength to the right and up while its left and bottom stay, and leaves the advance alone. Egami.Fonts' own synthetic bold
    /// grows every side by more, so the font comes back without it and with half the strength as an outset, and the shift that
    /// keeps the left and bottom edges in place.
    /// </summary>
    private static (Font Font, Vector2 Shift) LibassBold(Font font)
    {
        if ((font.Synthesis & FontSynthesis.Bold) == 0 || !font.AllowSynthesis)
        {
            return (font, Vector2.Zero);
        }

        float half = font.Size / 128;
        return (new Font(font.Typeface, font.Size) { Synthesis = font.Synthesis & ~FontSynthesis.Bold, Embolden = half }, new Vector2(half, -half));
    }

    /// <summary>
    /// A glyph run's outline as libass draws it, synthetic bold included (synthetic italic's slant is left to the caller). Bold
    /// glyphs are emboldened one at a time, as FreeType does, and overlap under the nonzero rule: emboldening the whole run as one
    /// outline costs a boolean over every glyph at once, seconds for a long bold line.
    /// </summary>
    private static Path LibassPath(GlyphRun glyphs, Vector2 origin)
    {
        (Font font, Vector2 shift) = LibassBold(glyphs.Font);
        if (shift == Vector2.Zero || !glyphs.Transforms.IsEmpty)
        {
            return glyphs.ToPath(origin);
        }

        var builder = new PathBuilder();
        var outlines = new Dictionary<ushort, Path>();
        ReadOnlySpan<ushort> ids = glyphs.Glyphs;
        ReadOnlySpan<Vector2> positions = glyphs.Positions;
        for (int i = 0; i < ids.Length; i++)
        {
            if (!outlines.TryGetValue(ids[i], out Path? outline))
            {
                outline = BoldGlyph(font, ids[i]);
                outlines.Add(ids[i], outline);
            }

            if (!outline.IsEmpty)
            {
                builder.AddPath(outline, Matrix3x2.CreateTranslation(origin + shift + positions[i]));
            }
        }

        return builder.ToPath();
    }

    /// <summary>The size bold outlines are emboldened at once per glyph and scaled from; larger sizes are emboldened as drawn.</summary>
    private const float BoldReference = 256;

    /// <summary>Emboldened glyph outlines at <see cref="BoldReference"/>, per face, keyed by glyph and whether it is slanted.</summary>
    private static readonly ConditionalWeakTable<Typeface, ConcurrentDictionary<int, Path>> s_boldGlyphs = new();

    /// <summary>
    /// A glyph's outline in a font from <see cref="LibassBold"/>, origin at (0, 0), y down. Its embolden strength grows with the
    /// size, so the outline is the one at <see cref="BoldReference"/> scaled: an outset costs a path boolean, which an animated
    /// <c>\fs</c> or <c>\fscx</c> would otherwise run for every glyph on every frame.
    /// </summary>
    private static Path BoldGlyph(Font font, ushort glyph)
    {
        if (!(font.Size > 0 && font.Size <= BoldReference))
        {
            return font.GetGlyphPath(glyph);
        }

        Typeface face = font.EffectiveTypeface;
        bool italic = (font.Synthesis & FontSynthesis.Italic) != 0;
        ConcurrentDictionary<int, Path> outlines = s_boldGlyphs.GetValue(face, static _ => new ConcurrentDictionary<int, Path>());
        int key = glyph | (italic ? 1 << 16 : 0);
        if (!outlines.TryGetValue(key, out Path? outline))
        {
            var reference = new Font(face, BoldReference)
            {
                Synthesis = italic ? FontSynthesis.Italic : FontSynthesis.None,
                Embolden = BoldReference / 128,
                OpticalSizing = OpticalSizing.None,
            };
            outline = outlines.GetOrAdd(key, reference.GetGlyphPath(glyph));
        }

        return outline.IsEmpty ? outline : outline.Transform(Matrix3x2.CreateScale(font.Size / BoldReference));
    }

    /// <summary>A glyph's ink, y up, as libass draws it: with libass's synthetic bold and italic slant.</summary>
    private static GlyphExtents Ink(Font font, ushort glyph)
    {
        (Font drawn, Vector2 shift) = LibassBold(font);
        GlyphExtents ink = drawn.GetGlyphExtents(glyph);
        if (ink.IsEmpty)
        {
            return ink;
        }

        float reslant = Reslant(font);
        return new GlyphExtents(
            ink.XMin + shift.X + (reslant * Math.Min(ink.YMin, 0)),
            ink.YMin - shift.Y,
            ink.XMax + shift.X + (reslant * Math.Max(ink.YMax - shift.Y, 0)),
            ink.YMax - shift.Y);
    }

    private static readonly float EgamiSkew = MathF.Tan(14 * MathF.PI / 180);

    /// <summary>
    /// Where libass draws an underline or strikeout: centered on the decorated text's font's own position, at its thickness (OS/2 and post), not
    /// at the lowest and thickest of the line as CSS does.
    /// </summary>
    private static (float Top, float Thickness) DecorationLine(TextLayout layout, DecorationShape decoration)
    {
        TextLine line = layout.Lines[decoration.LineIndex];
        foreach (LayoutRun run in line.Runs)
        {
            if (run.StyleIndex == decoration.StyleIndex && run.Glyphs is GlyphRun glyphs && glyphs.Count > 0)
            {
                // libass centers the line on the font's position rather than hanging it from it.
                FontExtents extents = glyphs.Font.Extents;
                (float position, float thickness) = decoration.Line == TextDecorationLines.LineThrough
                    ? (extents.StrikeoutPosition, Math.Max(extents.StrikeoutSize, 1e-3f))
                    : (extents.UnderlinePosition, Math.Max(extents.UnderlineThickness, 1e-3f));
                return (line.Baseline - position - (thickness / 2), thickness);
            }
        }

        return (decoration.Top, decoration.Thickness);
    }

    /// <summary>Fills a path and strokes it with a pen <paramref name="stretch"/> times as wide across as it is tall.</summary>
    private static void Widened(Canvas canvas, Path path, Stroke? pen, float stretch, Rgba8 color)
    {
        canvas.FillPath(path, color);
        if (pen is null)
        {
            return;
        }

        if (!float.IsFinite(stretch) || stretch <= 0 || Math.Abs(stretch - 1) < 1e-4f)
        {
            canvas.StrokePath(path, pen, color);
            return;
        }

        canvas.Save();
        canvas.Scale(stretch, 1);
        canvas.StrokePath(path.Transform(Matrix3x2.CreateScale(1 / stretch, 1)), pen, color);
        canvas.Restore();
    }

    /// <summary>Draws opaque shapes in a layer merged at the color's alpha, so overlapping shapes fade as one.</summary>
    private static void Layer(Canvas canvas, Rgba8 color, Action<Canvas> draw)
    {
        if (color.A == 255)
        {
            canvas.Save();
            draw(canvas);
            canvas.Restore();
            return;
        }

        canvas.SaveLayer(color.A / 255f);
        draw(canvas);
        canvas.Restore();
    }

    private static Rgba8 Opaque(Rgba8 color) => new(color.R, color.G, color.B, 255);

    private static RectF Union(RectF a, RectF b)
    {
        float l = Math.Min(a.X, b.X), t = Math.Min(a.Y, b.Y);
        return new RectF(l, t, Math.Max(a.Right, b.Right) - l, Math.Max(a.Bottom, b.Bottom) - t);
    }

    /// <summary>The Egami.Fonts style of a span: its family, the size in frame pixels, weight, slant, color and decorations.</summary>
    private TextStyle? StyleOf(SubtitleSpan span, SubtitleStyle style, double fontScale, double spacingScale, int height, AssLook? look = null)
    {
        FontFamily? family = _fonts.Resolve(look?.Font ?? span.Font ?? style.FontName);
        if (family is null)
        {
            return null;
        }

        bool italic = look?.Italic ?? span.Italic;
        var fontStyle = new FontStyle(look is not null ? Math.Clamp(look.Weight, 1, 1000) : span.Bold ? 700 : 400, 5, italic ? FontSlant.Italic : FontSlant.Upright);
        double size = look?.FontSize ?? span.FontSize ?? style.FontSize;
        float em;
        if (_script.Css)
        {
            // WebVTT: CSS sizes are em sizes, 5% of the video's height by default (W3C WebVTT, the default ::cue font).
            em = (float)(size / 288 * height);
        }
        else
        {
            // ASS sizes are cell heights, as Windows GDI takes them: the Windows ascent plus descent is the size.
            em = (float)(size * fontScale * EmRatio(family.Match(fontStyle).Typeface));
        }

        if (!(em > 0) || !float.IsFinite(em))
        {
            return null;
        }

        TextDecorationLines lines = ((look?.Underline ?? span.Underline) ? TextDecorationLines.Underline : TextDecorationLines.None)
            | ((look?.Strikeout ?? span.Strikeout) ? TextDecorationLines.LineThrough : TextDecorationLines.None);
        double spacing = look?.Spacing ?? style.Spacing;
        return new TextStyle
        {
            FontFamilies = [family],
            Size = Math.Min(em, 4096),
            FontStyle = fontStyle,
            Color = look?.C1 ?? span.Color ?? style.PrimaryColor,
            // libass draws underlines straight through descenders; WebVTT keeps CSS's skip-ink auto, as browsers draw it.
            Decoration = lines == TextDecorationLines.None ? null
                : new TextDecoration { Lines = lines, SkipInk = _script.Css ? TextDecorationSkipInk.Auto : TextDecorationSkipInk.None },
            LetterSpacing = spacing == 0 ? null : (float)(spacing * spacingScale), // libass spaces letters in script x units
            Language = span.Language,
            Features = _script.Css ? null : AssFeatures,
        };
    }

    /// <summary>The em size of a face whose Windows ascent plus descent is one pixel.</summary>
    private float EmRatio(Typeface face)
    {
        if (!_emRatios.TryGetValue(face, out float ratio))
        {
            VerticalMetrics win = face.WinMetrics, hhea = face.HheaMetrics;
            int cell = win.Ascent - win.Descent;
            if (cell <= 0)
            {
                cell = hhea.Ascent - hhea.Descent;
            }

            ratio = cell > 0 ? (float)face.UnitsPerEm / cell : 1;
            _emRatios[face] = ratio;
        }

        return ratio;
    }

    /// <summary>
    /// Breaks a segment of the text into lines no wider than <paramref name="maxWidth"/> at UAX #14 break opportunities: fills
    /// each line in turn, then for wrap styles 0 and 3 moves the last word of a line down while that evens out the pair.
    /// </summary>
    private List<(int Start, int End)> Wrap(string text, int start, int end, List<(int Start, int Length, TextStyle Style)> runs, ParagraphStyle paragraph, float maxWidth, int wrapStyle, Content content)
    {
        var result = new List<(int, int)>();
        if (end - start == 0 || wrapStyle == 2)
        {
            result.Add((start, end));
            return result;
        }

        string segment = text[start..end];
        (float[] advances, float[] leftBearings, float[] rightBearings) = Advances(segment, Slice(runs, start, end), paragraph, content.Slice(start, end));
        var prefix = new float[advances.Length + 1];
        for (int i = 0; i < advances.Length; i++)
        {
            prefix[i + 1] = prefix[i] + advances[i];
        }

        float Width(int a, int b)
        {
            while (b > a && IsSpace(segment[b - 1]))
            {
                b--;
            }

            while (a < b && IsSpace(segment[a]))
            {
                a++;
            }

            if (b == a)
            {
                return 0;
            }

            // libass measures a line by its ink: from the first letter's ink to the last one's, without their side bearings or
            // the spacing after the last.
            return prefix[b] - prefix[a] - leftBearings[a] - rightBearings[b - 1];
        }

        // The break opportunities, as the index of the first character after each: after each space in an ASS script, at each
        // UAX #14 opportunity in SRT and WebVTT.
        var breaks = new List<int>();
        var allowed = new bool[segment.Length + 1];
        if (_script.UnicodeWrap)
        {
            foreach (LineBreak lineBreak in LineBreaks.Enumerate(segment))
            {
                int at = Math.Min(lineBreak.Index, segment.Length);
                if (at > 0 && (breaks.Count == 0 || breaks[^1] < at))
                {
                    breaks.Add(at);
                    allowed[at] = true;
                }
            }
        }
        else
        {
            for (int i = 0; i < segment.Length; i++)
            {
                if (segment[i] == ' ' || i == segment.Length - 1)
                {
                    breaks.Add(i + 1);
                    allowed[i + 1] = true;
                }
            }
        }

        // Greedy (libass): as much as fits on each line; a word wider than the line stays whole and overflows.
        var ends = new List<int>();
        int lineStart = 0, k = 0;
        while (lineStart < segment.Length && k < breaks.Count)
        {
            int best = -1;
            for (int j = k; j < breaks.Count; j++)
            {
                if (Width(lineStart, breaks[j]) <= maxWidth || best < 0 && j == k)
                {
                    best = j;
                }
                else
                {
                    break;
                }
            }

            ends.Add(breaks[best]);
            lineStart = breaks[best];
            k = best + 1;
        }

        if (wrapStyle is 0 or 3 && ends.Count > 1)
        {
            // Balance as libass does, for wrap styles 0 and 3 alike: while it brings two lines' widths closer, move the upper line's
            // last word down. The word starts after the last space before the line's end or, after a hyphen or another break that
            // is no space, at that character itself, which so moves down with the word ("self" / "-evident").
            bool moved;
            do
            {
                moved = false;
                for (int i = 1; i < ends.Count; i++)
                {
                    int s1 = i > 1 ? ends[i - 2] : 0, s2 = ends[i - 1], s3 = ends[i];
                    int w = s2 - 1;
                    while (w > s1 && IsSpace(segment[w]))
                    {
                        w--;
                    }

                    int lastOld = w;
                    while (w > s1 && !allowed[w + 1])
                    {
                        w--;
                    }

                    int last = w;
                    while (last > s1 && IsSpace(segment[last]))
                    {
                        last--;
                    }

                    if (IsSpace(segment[w]))
                    {
                        w++;
                    }

                    if (w <= s1)
                    {
                        continue;
                    }

                    float l1 = Width(s1, lastOld + 1), l2 = Width(s2, s3), n1 = Width(s1, last + 1), n2 = Width(w, s3);
                    if (Math.Abs(n1 - n2) < Math.Abs(l1 - l2))
                    {
                        ends[i - 1] = w;
                        moved = true;
                    }
                }
            }
            while (moved);
        }

        int from = 0;
        foreach (int e in ends)
        {
            result.Add((start + from, start + e));
            from = e;
        }

        return result;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '　' or '​';

    /// <summary>
    /// Each character's advance on one unwrapped line, and the gaps between its pen box and its ink on the left and right (the
    /// letter spacing after it in the right one).
    /// </summary>
    /// <summary>
    /// Widens the glyph that ends an italic stretch before upright text, as libass does: it walks back over the stretch's inkless
    /// glyphs (spaces) to the last glyph with ink and raises that glyph's advance to its ink's right edge when the ink reaches
    /// further, before the letter spacing; an italic "f" before an upright space gets the room its overhang takes.
    /// </summary>
    private static List<(int Start, int Length, TextStyle Style)> ItalicOverhangs(string text, List<(int Start, int Length, TextStyle Style)> runs, ParagraphStyle paragraph, Placeholder[] holders)
    {
        static bool Italic(TextStyle style) => style.FontStyle is { Slant: not FontSlant.Upright };

        bool any = false;
        for (int r = 1; r < runs.Count && !any; r++)
        {
            any = Italic(runs[r - 1].Style) && !Italic(runs[r].Style);
        }

        if (!any)
        {
            return runs;
        }

        var italic = new bool[text.Length];
        foreach ((int start, int length, TextStyle style) in runs)
        {
            italic.AsSpan(start, length).Fill(Italic(style));
        }

        // Each character's advance without its letter spacing, and how far its ink reaches right of its origin.
        var advances = new float[text.Length];
        var reach = new float[text.Length];
        var inked = new bool[text.Length];
        List<StyleSpan> spans = runs.ConvertAll(r => new StyleSpan(r.Start, r.Length, r.Style));
        TextLayout layout = Paragraph.Create(new RichText(text, spans, holders), paragraph).Layout(float.PositiveInfinity);
        foreach (TextLine line in layout.Lines)
        {
            foreach (LayoutRun run in line.Runs)
            {
                if (run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
                {
                    continue;
                }

                float spacing = layout.Paragraph.GetStyle(run.StyleIndex).LetterSpacing ?? 0;
                ReadOnlySpan<Vector2> positions = glyphs.Positions;
                ReadOnlySpan<int> clusters = glyphs.Clusters;
                for (int g = 0; g < glyphs.Count; g++)
                {
                    int cluster = clusters.Length > g ? clusters[g] : 0;
                    if ((uint)cluster >= (uint)text.Length)
                    {
                        continue;
                    }

                    float next = g + 1 < glyphs.Count ? positions[g + 1].X : glyphs.Advance;
                    advances[cluster] = Math.Abs(next - positions[g].X) - spacing;
                    GlyphExtents ink = Ink(glyphs.Font, glyphs.Glyphs[g]);
                    if (!ink.IsEmpty)
                    {
                        inked[cluster] = true;
                        reach[cluster] = Math.Max(reach[cluster], ink.XMax);
                    }
                }
            }
        }

        var extra = new SortedDictionary<int, float>();
        for (int i = 1; i < text.Length; i++)
        {
            if (!italic[i - 1] || italic[i])
            {
                continue;
            }

            int k = i - 1;
            while (k > 0 && italic[k] && !inked[k])
            {
                k--;
            }

            if (inked[k] && reach[k] > advances[k])
            {
                extra[k] = reach[k] - advances[k];
            }
        }

        if (extra.Count == 0)
        {
            return runs;
        }

        // Each widened character becomes a run of its own with that much more letter spacing.
        var result = new List<(int Start, int Length, TextStyle Style)>();
        foreach ((int start, int length, TextStyle style) in runs)
        {
            int from = start;
            foreach ((int at, float more) in extra)
            {
                if (at < start || at >= start + length)
                {
                    continue;
                }

                if (at > from)
                {
                    result.Add((from, at - from, style));
                }

                result.Add((at, 1, style with { LetterSpacing = (style.LetterSpacing ?? 0) + more }));
                from = at + 1;
            }

            if (from < start + length)
            {
                result.Add((from, start + length - from, style));
            }
        }

        return result;
    }

    private static (float[] Advances, float[] LeftBearings, float[] RightBearings) Advances(string text, List<StyleSpan> spans, ParagraphStyle paragraph, List<Placeholder>? holders = null)
    {
        var advances = new float[text.Length];
        var leftBearings = new float[text.Length];
        var rightBearings = new float[text.Length];
        TextLayout layout = Paragraph.Create(new RichText(text, spans, holders), paragraph).Layout(float.PositiveInfinity);
        foreach (TextLine line in layout.Lines)
        {
            foreach (LayoutRun run in line.Runs)
            {
                if (run.Kind == LayoutRunKind.Placeholder && holders is not null && (uint)run.Start < (uint)advances.Length)
                {
                    // A drawing: its box is its ink.
                    advances[run.Start] = holders[run.Placeholder].Width;
                    continue;
                }

                if (run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
                {
                    continue;
                }

                ReadOnlySpan<Vector2> positions = glyphs.Positions;
                ReadOnlySpan<int> clusters = glyphs.Clusters;
                TextStyle runStyle = layout.Paragraph.GetStyle(run.StyleIndex);
                bool decorated = (runStyle.Decoration?.Lines ?? TextDecorationLines.None) != TextDecorationLines.None;
                float spacing = runStyle.LetterSpacing ?? 0;
                for (int g = 0; g < glyphs.Count; g++)
                {
                    float next = g + 1 < glyphs.Count ? positions[g + 1].X : glyphs.Advance;
                    int cluster = clusters.Length > g ? clusters[g] : 0;
                    if ((uint)cluster < (uint)advances.Length)
                    {
                        float advance = Math.Abs(next - positions[g].X);
                        advances[cluster] += advance;
                        GlyphExtents ink = Ink(glyphs.Font, glyphs.Glyphs[g]);
                        float left = ink.IsEmpty ? 0 : ink.XMin;
                        float right = ink.IsEmpty ? 0 : advance - ink.XMax;
                        if (decorated)
                        {
                            // An underline or strikeout is ink too, from the pen to the advance before the spacing (libass).
                            left = Math.Min(left, 0);
                            right = Math.Min(right, spacing);
                        }

                        leftBearings[cluster] = left;
                        rightBearings[cluster] = right;
                    }
                }
            }
        }

        return (advances, leftBearings, rightBearings);
    }

    /// <summary>The style runs that fall in [start, end), moved to start at 0.</summary>
    private static List<StyleSpan> Slice(List<(int Start, int Length, TextStyle Style)> runs, int start, int end)
    {
        var spans = new List<StyleSpan>();
        foreach ((int s, int length, TextStyle style) in runs)
        {
            int a = Math.Max(s, start), b = Math.Min(s + length, end);
            if (b > a)
            {
                spans.Add(new StyleSpan(a - start, b - a, style));
            }
        }

        return spans;
    }

    /// <summary>
    /// The opaque box (<c>BorderStyle</c> 3) of a line placed with its baseline at <paramref name="origin"/>. WebVTT's is the line's
    /// extent padded by the border. libass's grows with <c>ScaleX</c> and <c>ScaleY</c> as if scaled twice: it hangs from the
    /// line's top, (ascent + descent) × ScaleY² tall, and its last glyph's box is that glyph's advance × ScaleX² wide (measured on
    /// FFmpeg 8.1's <c>subtitles</c> filter).
    /// </summary>
    private RectF BoxOf(Line line, Vector2 origin, float sx, float sy, float borderX, float border)
    {
        float top = origin.Y - (line.Ascent * sy);
        if (_script.Css)
        {
            return new RectF(origin.X - borderX, top - border, (line.Width * sx) + (2 * borderX), ((line.Ascent + line.Descent) * sy) + (2 * border));
        }

        float width = (line.Width * sx) + (line.LastAdvance * sx * (sx - 1));
        float height = (line.Ascent + line.Descent) * sy * sy;
        return new RectF(origin.X - borderX, top - border, width + (2 * borderX), height + (2 * border));
    }

    /// <summary>Shapes one line, without the spaces at its ends, and measures its width and the tallest font's ascent and descent.</summary>
    private static Line Shape(string text, int start, int end, List<(int Start, int Length, TextStyle Style)> runs, ParagraphStyle paragraph, Content? content = null)
    {
        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }

        while (start < end && IsSpace(text[start]))
        {
            start++;
        }

        List<StyleSpan> spans = Slice(runs, start, Math.Max(end, start + 1));
        if (end == start)
        {
            // An empty line (\N\N) is as tall as the font at its place.
            TextStyle style = spans.Count > 0 ? spans[0].Style : paragraph.DefaultStyle;
            (float a, float d) = Metrics(style);
            return new Line(null, 0, a, d, 0, start);
        }

        List<Placeholder>? holders = content?.Slice(start, end);
        TextLayout layout = Paragraph.Create(new RichText(text[start..end], spans, holders), paragraph).Layout(float.PositiveInfinity);
        float ascent = 0, descent = 0, width = 0;
        bool drawn = false;
        foreach (TextLine line in layout.Lines)
        {
            width = Math.Max(width, line.Width);
            foreach (LayoutRun run in line.Runs)
            {
                if (run.Glyphs is GlyphRun glyphs && glyphs.Count > 0)
                {
                    (float a, float d) = Metrics(glyphs.Font);
                    float tall = content?.TallAt(start + run.Start) ?? 1;
                    ascent = Math.Max(ascent, a * tall);
                    descent = Math.Max(descent, d * tall);
                }
                else if (run.Kind == LayoutRunKind.Placeholder && holders is not null)
                {
                    // A drawing stands on the baseline, as tall as it is, less what \pbo moves it down.
                    Placeholder holder = holders[run.Placeholder];
                    ascent = Math.Max(ascent, holder.BaselineOffset);
                    descent = Math.Max(descent, holder.Height - holder.BaselineOffset);
                    drawn = true;
                }
            }
        }

        if (ascent == 0 && descent == 0 && !drawn)
        {
            (ascent, descent) = Metrics(spans[0].Style);
        }

        // libass counts the spacing after a line's last letter in its width.
        float lastAdvance = 0;
        TextLine lastLine = layout.Lines[^1];
        for (int r = lastLine.Runs.Count - 1; r >= 0; r--)
        {
            if (lastLine.Runs[r].Glyphs is GlyphRun glyphs && glyphs.Count > 0)
            {
                lastAdvance = glyphs.Advance - glyphs.Positions[glyphs.Count - 1].X;
                break;
            }
        }

        return new Line(layout, width, ascent, descent, lastAdvance, start);
    }

    private static (float Ascent, float Descent) Metrics(TextStyle style)
    {
        if (style.FontFamilies is not { Count: > 0 } families || style.Size is not float size)
        {
            return (0, 0);
        }

        return Metrics(new Font(families[0].Match(style.FontStyle ?? FontStyle.Normal).Typeface, size));
    }

    /// <summary>
    /// A font's ascent and descent in pixels, as GDI and libass take them: OS/2's Windows ascent and descent, else hhea's, else
    /// OS/2's typographic ones. With the size rule of <see cref="EmRatio"/>, a line is as tall as the ASS font size.
    /// </summary>
    private static (float Ascent, float Descent) Metrics(Font font)
    {
        Typeface face = font.Typeface;
        VerticalMetrics m = face.WinMetrics;
        if (m.Ascent == 0 && m.Descent == 0)
        {
            m = face.HheaMetrics;
        }

        if (m.Ascent == 0 && m.Descent == 0)
        {
            m = face.TypoMetrics;
        }

        return (m.Ascent * font.Scale, -m.Descent * font.Scale);
    }
}
