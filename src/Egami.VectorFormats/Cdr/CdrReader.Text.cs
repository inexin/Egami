using System.Buffers.Binary;
using System.Numerics;

using Egami.Drawing;
using Egami.Fonts.Layout;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>Text objects: artistic text and paragraph text, their bodies and styles (cdr-format-note.md, 9).</summary>
internal sealed partial class CdrReader
{
    /// <summary>The size of text no style sizes, in inches (12 points).</summary>
    private const double DefaultTextSize = 12 / 72.0;

    private readonly Dictionary<ushort, CdrFont> _fonts = [];
    private readonly Dictionary<uint, List<CdrTextParagraph>> _texts = [];

    /// <summary>Reads a text body (<c>txsm</c>) into the texts by frame id; the last frame of a body gets its paragraphs (9.4).</summary>
    private void ReadTextBody(CdrNode node)
    {
        // Many records may point at the same bytes, so each body is counted by its length, and what is kept of it as it is read.
        _budget.Charge(node.Data.Length);
        (List<uint> frames, List<CdrTextParagraph> paragraphs) = CdrText.Read(node.Data.Span, _version, _budget);
        if (frames.Count > 0 && paragraphs.Count > 0)
        {
            uint frame = frames[^1];
            if (_texts.TryGetValue(frame, out List<CdrTextParagraph>? existing))
            {
                existing.AddRange(paragraphs);
            }
            else
            {
                _texts[frame] = paragraphs;
            }
        }
    }

    private CdrFont? Font(ushort id) => _fonts.TryGetValue(id, out CdrFont font) ? font : null;

    /// <summary>
    /// A text object (9.6): its body found by the object's <c>spnd</c> id, laid out in its frame (paragraph text, type 0x06) or
    /// from its first baseline (artistic text, type 0x04). Null when it has no text.
    /// </summary>
    private OdgShape? TextObject(uint objectType, ref CdrData geometry, List<(uint Type, int Offset, int Length)> arguments, ReadOnlySpan<byte> record, CdrNode obj, Matrix3x2 full)
    {
        uint objectStyle = 0;
        uint? objectFill = null, objectOutline = null;
        foreach ((uint type, int offset, int length) in arguments)
        {
            if (length < 2)
            {
                continue;
            }

            uint word = length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(record[offset..]) : BinaryPrimitives.ReadUInt16LittleEndian(record[offset..]);
            switch (type)
            {
                case 0xC8:
                    objectStyle = _version >= 600 || length < 4 ? word : BinaryPrimitives.ReadUInt16LittleEndian(record[offset..]);
                    break;
                case 0x14 when word != 0:
                    objectFill = word;
                    break;
                case 0x0A when word != 0:
                    objectOutline = word;
                    break;
            }
        }

        List<CdrTextParagraph>? body;
        bool own = _version < 500 && objectType == 0x04;
        if (own)
        {
            // CorelDRAW 4 keeps artistic text in the object itself (cdr-v3-v6-note.md, 8.1).
            body = [CdrText.ReadV4Artistic(ref geometry, objectStyle)];
        }
        else if (Own(obj, "spnd").FirstOrDefault() is not { Data.Length: >= 2 } spnd)
        {
            return null;
        }
        else
        {
            uint id = spnd.Data.Length >= 4 && _version >= 600 ? BinaryPrimitives.ReadUInt32LittleEndian(spnd.Data.Span) : BinaryPrimitives.ReadUInt16LittleEndian(spnd.Data.Span);
            if (!_texts.TryGetValue(id, out body))
            {
                return null;
            }
        }

        // Many objects may show one body, so each is counted.
        long characters = 0, runs = 0;
        foreach (CdrTextParagraph paragraph in body)
        {
            foreach (CdrTextRun run in paragraph.Runs)
            {
                characters += run.Text.Length;
            }

            runs += paragraph.Runs.Count + 1;
        }

        _budget.Charge((characters * 16) + (runs * CdrBudget.ObjectBytes));
        float opacity = Opacity(arguments, record);
        OdgText text = new();
        bool fitted = false;
        List<CdrTextParagraph> decoded = new(body.Count);
        List<int> skipped = new(body.Count);
        foreach (CdrTextParagraph paragraph in body)
        {
            fitted |= paragraph.Fitted is not null;
            CdrRunStyle base1 = StyleOf(paragraph.StyleId != 0 ? paragraph.StyleId : objectStyle, objectStyle).Over(paragraph.Default);
            // In CorelDRAW 4 the object's own fill and outline win over its style's.
            if (objectFill is uint f)
            {
                base1 = base1 with { Fill = own ? f : base1.Fill ?? f };
            }

            if (objectOutline is uint o)
            {
                base1 = base1 with { Outline = own ? o : base1.Outline ?? o };
            }

            CdrTextParagraph ready = CdrText.Decoded(paragraph, base1, Font);
            decoded.Add(ready);
            skipped.Add(AddParagraphs(text, ready, base1, opacity));
        }

        if (text.Paragraphs.Count == 0)
        {
            return null;
        }

        if (fitted)
        {
            text.Places = Places(decoded, skipped, text);
        }

        Matrix3x2 transform = Matrix3x2.CreateScale(1 / 72f, -1 / 72f) * full;
        OdgShape shape = new() { Transform = transform };
        if (objectType == 0x06)
        {
            geometry.Skip(geometry.Wide ? 4 : 2);
            float width = (float)(geometry.Coord() * 72), height = (float)(geometry.Coord() * 72);
            if (!float.IsFinite(width) || !float.IsFinite(height))
            {
                return null;
            }

            // The matrix places and sizes the frame, never the text: its corners give the frame on the page (9.6).
            Vector2 origin = Vector2.Transform(Vector2.Zero, full);
            Vector2 across = Vector2.Transform(new Vector2(width / 72, 0), full) - origin;
            Vector2 down = Vector2.Transform(new Vector2(0, -height / 72), full) - origin;
            float frameWidth = across.Length(), frameHeight = down.Length();
            if (frameWidth < 1e-3f || frameHeight < 1e-3f || !float.IsFinite(frameWidth) || !float.IsFinite(frameHeight))
            {
                return null;
            }

            Vector2 x = across / frameWidth, y = down / frameHeight;
            shape.Transform = new Matrix3x2(x.X, x.Y, y.X, y.Y, origin.X, origin.Y);
            shape.Box = new RectF(0, 0, frameWidth, frameHeight);
            text.Area = shape.Box;
            text.Wrap = true;
            text.VerticalAlign = "top";
        }
        else
        {
            shape.Box = new RectF(0, 0, 0, 0);
            text.Area = shape.Box;
            text.Wrap = false;
            text.VerticalAlign = "baseline";
            text.HorizontalAlign = text.Paragraphs[0].Align switch
            {
                TextAlign.Center => "center",
                TextAlign.Right => "right",
                _ => "left",
            };
        }

        shape.Text = text;
        return shape;
    }

    /// <summary>
    /// The places of fitted text's characters (9.4): each character's shift (hundredths of its em, y up) and rotation, in the
    /// order the laid-out runs hold them; a character without a place keeps its straight one.
    /// </summary>
    private static List<OdgCharacterPlace> Places(List<CdrTextParagraph> body, List<int> skipped, OdgText text)
    {
        List<OdgCharacterPlace> places = [];
        List<float> sizes = [.. text.Paragraphs.SelectMany(p => p.Runs).SelectMany(r => Enumerable.Repeat(r.Style.Size, r.Text.Length))];
        int index = 0;
        for (int p = 0; p < body.Count; p++)
        {
            CdrTextParagraph paragraph = body[p];
            if (skipped[p] < 0)
            {
                // The space standing in for an empty paragraph is a character of the laid-out text, so it has a place too.
                places.Add(default);
                index++;
                continue;
            }

            int length = paragraph.Runs.Sum(r => r.Text.Length);
            for (int i = skipped[p]; i < length; i++)
            {
                float size = index < sizes.Count ? sizes[index] : 12;
                CdrFittedChar place = paragraph.Fitted is { } list && i < list.Count ? list[i] : default;
                places.Add(new OdgCharacterPlace(place.XShift / 100f * size, place.YShift / 100f * size, (float)place.Rotation));
                index++;
            }
        }

        return places;
    }

    /// <summary>
    /// A paragraph of the body as Egami's paragraphs: each line break (0x0D) starts one, and a leading one makes none (9.2).
    /// Returns how many leading characters were left out, or -1 when a space stands in for a paragraph with none.
    /// </summary>
    private int AddParagraphs(OdgText text, CdrTextParagraph paragraph, CdrRunStyle baseStyle, float opacity)
    {
        OdgRunStyle paragraphStyle = RunStyle(baseStyle, opacity);
        CdrStyleLayout layout = LayoutOf(paragraph.StyleId, baseStyle);
        // A paragraph's line breaks (0x0D) break lines within it, as LibreOffice reads them; one at its very start makes none (9.2).
        List<OdgRun> runs = [];
        bool atStart = true;
        int leftOut = 0;
        foreach (CdrTextRun run in paragraph.Runs)
        {
            CdrRunStyle style = baseStyle.Over(run.Style);
            OdgRunStyle runStyle = RunStyle(style, opacity);
            if (runs.Count > 0 && runs[0].Style.Outline != runStyle.Outline)
            {
                _report.Warn("Cdr.TextOutline", "Runs of one paragraph with different character outlines are all drawn with the first run's outline.");
            }

            string value = run.Text.Replace('\n', ' ');
            if (atStart && value.StartsWith('\r'))
            {
                value = value[1..];
                leftOut++;
            }

            atStart &= value.Length == 0;
            if (value.Length > 0)
            {
                runs.Add(new OdgRun(value.Replace('\r', '\n'), runStyle));
            }
        }

        if (runs.Count == 0)
        {
            // A paragraph with no characters still takes a line, as tall as one of 18 pt in its style's font: the files'
            // thumbnails and LibreOffice agree on that height, whatever the paragraph's own size.
            OdgRunStyle empty = paragraphStyle with { Size = EmptyParagraphSize };
            NewParagraph(text, empty, layout).Runs.Add(new OdgRun(" ", empty));
            return -1;
        }

        // Each line is as tall as its own characters: the smallest run's style is the strut, so a large paragraph style does
        // not stretch lines of smaller text (artistic text whose lines differ in size).
        OdgRunStyle strut = runs.MinBy(r => r.Style.Size)!.Style;
        NewParagraph(text, strut, layout).Runs.AddRange(runs);
        return leftOut;
    }

    /// <summary>CorelDRAW's default tab stops, every half inch, in points; a style's own tab stops are not read (9.3).</summary>
    private const float DefaultTabInterval = 36;

    /// <summary>The size, in points, of the line an empty CorelDRAW paragraph takes.</summary>
    private const float EmptyParagraphSize = 18;

    private static OdgParagraph NewParagraph(OdgText text, OdgRunStyle style, CdrStyleLayout layout)
    {
        OdgParagraph paragraph = new()
        {
            Style = style,
            StyleSetsLines = true,
            Align = layout.Align,
            MarginLeft = layout.Left,
            MarginRight = layout.Right,
            Indent = layout.FirstLine - layout.Left,
            SpaceBefore = layout.Before,
            SpaceAfter = layout.After,
            LineFixed = layout.Line,
            LineProportional = layout.Multiple,
            TabInterval = DefaultTabInterval,
        };
        text.Paragraphs.Add(paragraph);
        return paragraph;
    }

    /// <summary>A paragraph's layout from its style: alignment, indents, spacing (9.3), in points.</summary>
    private readonly record struct CdrStyleLayout(TextAlign Align, float Left, float Right, float FirstLine, float Before, float After, float? Line, float? Multiple);

    private CdrStyleLayout LayoutOf(uint style, CdrRunStyle baseStyle)
    {
        uint align = baseStyle.Align ?? _styles.Of(style).Align ?? 1;
        CdrIndent indent = _styles.Of(style).Indent ?? default;
        CdrSpacing? spacing = _styles.Of(style).Spacing;
        float size = Points(baseStyle);
        float? line = null, multiple = null;
        float before = 0, after = 0;
        if (spacing is { Unit: <= 1 } sp && sp.Line > 0 && sp.Before >= 0 && sp.After >= 0)
        {
            float Length(int value) => sp.Unit == 1 ? value / 254000f * 72 : value / 1_000_000f * size;
            if (sp.Unit == 1)
            {
                line = Length(sp.Line);
                before = Length(sp.Before);
            }
            else
            {
                // In percent, line spacing is a share of the font's own line height (100 % is single spacing), and the space
                // before a paragraph is the distance from the last baseline before it, as line spacing is: CorelDRAW's
                // default of 100 % adds nothing past the line spacing.
                multiple = sp.Line / 1_000_000f;
                before = Math.Max(0, Length(sp.Before - sp.Line));
            }

            after = Length(sp.After);
        }

        TextAlign textAlign = align switch
        {
            2 => TextAlign.Center,
            3 => TextAlign.Right,
            4 or 5 => TextAlign.Justify,
            _ => TextAlign.Left,
        };
        static float Indent(double inches) => double.IsFinite(inches) ? (float)Math.Clamp(inches * 72, -1e6, 1e6) : 0;
        return new CdrStyleLayout(textAlign, Indent(indent.Left), Indent(indent.Right), Indent(indent.FirstLine), before, after, line, multiple);
    }

    /// <summary>The character formatting a style gives (9.3), following its parents, then the object's style for what it leaves.</summary>
    private CdrRunStyle StyleOf(uint style, uint objectStyle)
    {
        CdrRunStyle Of(uint s)
        {
            CdrFontEntry? font = _styles.Of(s).Font;
            return new CdrRunStyle
            {
                Font = font?.Font,
                Charset = font is { Charset: not 0 } fc ? fc.Charset : null,
                Size = font is { Size: > 0 } fs ? fs.Size : null,
                StyleWord = font?.Style,
                Fill = _styles.FillOf(s),
                Outline = _styles.OutlineOf(s),
            };
        }

        CdrRunStyle own = Of(style);
        return style != objectStyle && objectStyle != 0 ? Of(objectStyle).Over(own) : own;
    }

    /// <summary>The size of text in points, kept within what lays out.</summary>
    private static float Points(CdrRunStyle style) => (float)Math.Clamp((style.Size ?? DefaultTextSize) * 72, 0.1, 10_000);

    /// <summary>A run's formatting for the painter: its font, size, weight, slant, colour and shift.</summary>
    private OdgRunStyle RunStyle(CdrRunStyle style, float opacity)
    {
        string family = style.FontName ?? (style.Font is ushort f && Font(f) is { } font ? font.Name : "");
        float size = Points(style);
        uint word = style.StyleWord ?? 0x40;
        bool bold = style.Bold ?? word is 0x1000 or 0x2000, italic = style.Italic ?? word is 0x80 or 0x2000;
        if (style.OneColorFill)
        {
            _report.Warn("Cdr.TextFill", "Text filled with a fountain or pattern is drawn in one colour.");
        }

        RgbaF32 color = style.Color is not CdrColor c ? TextColor(style.Fill) : c == CdrColor.NoFill ? new RgbaF32(0, 0, 0, 0) : _colors.ToRgb(c);
        color = color with { A = color.A * opacity };
        float rise = style.YShift is int y ? y / 100f * size : 0;
        // A character outline shows when it is drawn and has a width (9.6); its line ends never apply to letters.
        OdgStroke? stroke = style.Outline is uint o && _outlines.TryGetValue(o, out CdrOutline? outline) && (outline.Flags & 0x06) != 0
            ? Stroke(outline, Matrix3x2.Identity) is { Width: > 0 } s ? s with { Start = null, End = null, Color = s.Color with { A = s.Color.A * opacity } } : null
            : null;
        return new OdgRunStyle(family, size, bold ? 700 : 400, italic, color, TextDecorationLines.None, TextDecorationStyle.Solid, rise, 0, null, false, Outline: stroke);
    }

    /// <summary>The colour of text filled with a fill id: a uniform fill's colour, a fountain's first, black for none.</summary>
    private RgbaF32 TextColor(uint? fillId)
    {
        if (fillId is not uint id || !_fills.TryGetValue(id, out CdrFill? fill))
        {
            return new RgbaF32(0, 0, 0, 1);
        }

        switch (fill)
        {
            case CdrSolid solid:
                return _colors.ToRgb(solid.Color);
            case CdrFountain { Stops.Length: > 0 } fountain:
                _report.Warn("Cdr.TextFill", "Text filled with a fountain or pattern is drawn in one colour.");
                return _colors.ToRgb(fountain.Stops[0].Color);
            case CdrNoFill:
                return new RgbaF32(0, 0, 0, 0);
            default:
                _report.Warn("Cdr.TextFill", "Text filled with a fountain or pattern is drawn in one colour.");
                return new RgbaF32(0, 0, 0, 1);
        }
    }
}
