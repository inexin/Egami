using System.Buffers;
using System.Numerics;

using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;
using Egami.SystemDrawing.Text;

using EgamiFonts = Egami.Fonts;

namespace Egami.SystemDrawing.Internal;

/// <summary>
/// GDI+'s string layout, as measured on Windows: lines broken at spaces and hyphens (or anywhere in a word too long for a line),
/// 1/6 em of padding on each side and advances widened by 3 % with the default format (none of either with
/// <see cref="StringFormat.GenericTypographic"/>), one line spacing between baselines, alignment, trimming of the last line that
/// fits, hotkey prefixes and tab stops. Coordinates are the caller's world units, the layout rectangle's corner at the origin.
/// </summary>
internal sealed class GdiTextLayout
{
    /// <summary>How much the default format widens design advances, as measured against StringFormat.GenericTypographic.</summary>
    private const float Widening = 1.03f;

    private static readonly ShapingOptions s_noLigatures = new()
    {
        Features = [new FontFeature(new EgamiFonts.FontTag("liga"), 0), new FontFeature(new EgamiFonts.FontTag("clig"), 0)],
    };

    private static readonly SearchValues<char> s_separators = SearchValues.Create("\u0085\u2028\u2029");

    private static readonly ShapingOptions s_leftToRight = s_noLigatures with { Direction = TextDirection.LeftToRight };

    private static readonly ShapingOptions s_rightToLeft = s_noLigatures with { Direction = TextDirection.RightToLeft };

    private readonly string _text;
    // The bidi level of each character, or null when every one runs left to right.
    private readonly byte[]? _levels;
    // The original index of each character, complemented where the hotkey prefix marks it; null when the text has no prefixes, so
    // the indices are the same and nothing is marked.
    private readonly int[]? _source;
    private readonly float[] _advance;
    private readonly float[] _drawAdvance;
    private readonly List<(ushort Glyph, float Dx, float Dy)>?[] _glyphs;
    private readonly float _available;
    private readonly float _pad;
    private readonly float _em;
    private readonly StringFormat _format;
    private readonly EgamiFonts.Font _font;
    private readonly bool _sizeOnly;

    private GdiTextLayout(string text, int[]? source, Font font, float em, SizeF box, StringFormat format, float gridScale, bool glyphs, bool sizeOnly)
    {
        _sizeOnly = sizeOnly;
        _text = text;
        _source = source;
        _em = em;
        _format = format;
        bool typographic = format.Typographic;
        _pad = typographic ? 0 : em / 6;
        Box = box;
        _available = box.Width > 0 ? MathF.Max(0, box.Width - (2 * _pad)) : float.PositiveInfinity;
        (int emHeight, int ascent, int descent, int spacing) = font.FontFamily.Metrics(font.Style);
        LineSpacing = em * spacing / emHeight;
        Ascent = em * ascent / emHeight;
        Descent = em * descent / emHeight;
        _font = font.ToEgamiFont(em, kerning: false);
        _levels = Levels(text, RightToLeft);

        // Advances per character from the shaped paragraphs: widened design advances for the layout, and for drawing the hinted
        // advances at the device size GDI+ places glyphs by (grid-fitted, or near design with the typographic format).
        _advance = new float[text.Length];
        _drawAdvance = gridScale > 0 ? new float[text.Length] : _advance;
        _glyphs = glyphs ? new List<(ushort, float, float)>?[text.Length] : [];
        EgamiFonts.Font? draw = gridScale > 0
            ? font.ToEgamiFont(em * gridScale, kerning: false) with
            {
                Hinting = EgamiFonts.FontHinting.Full,
                HintingTarget = EgamiFonts.TrueTypeTarget.GdiPlus,
                Metrics = typographic ? EgamiFonts.FontMetrics.GridFittedToDesign : EgamiFonts.FontMetrics.GridFitted,
            }
            : null;
        float widen = typographic ? 1 : Widening;
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] is '\n' or '\r' or '\t')
            {
                if (i > start)
                {
                    Shape(_font, start, i, 1, widen, _advance, glyphs && draw is null);
                    if (draw is not null)
                    {
                        Shape(draw.Value, start, i, 1 / gridScale, 1, _drawAdvance, glyphs);
                    }
                }

                start = i + 1;
            }
        }

        Lines = [];
        Build();
        if (LinesRunBackwards)
        {
            // The unturned layout runs bottom up, so that turned, the first line is on the left.
            for (int i = 0; i < Lines.Count; i++)
            {
                Lines[i].Top = (Lines.Count - 1 - i) * LineSpacing;
            }
        }
    }

    /// <summary>Gets the layout box: the rectangle's size, zero along an axis it does not bound.</summary>
    public SizeF Box { get; }

    /// <summary>Gets the distance between baselines.</summary>
    public float LineSpacing { get; }

    /// <summary>Gets the ascent: from a line's top to its baseline.</summary>
    public float Ascent { get; }

    /// <summary>Gets the descent below the baseline.</summary>
    public float Descent { get; }

    /// <summary>Gets the font the glyphs are drawn with, at the em size in world units.</summary>
    public EgamiFonts.Font Font => _font;

    /// <summary>Gets the lines, top to bottom.</summary>
    public List<Line> Lines { get; }

    /// <summary>Gets a value indicating whether the lines run top to bottom, turned a quarter clockwise.</summary>
    public bool Vertical => (_format.FormatFlags & StringFormatFlags.DirectionVertical) != 0;

    /// <summary>Gets the number of characters of the original text the lines hold.</summary>
    public int CharactersFitted { get; private set; }

    /// <summary>Lays a string out in a box (zero for an unbounded side), sizes in world units.</summary>
    /// <param name="text">The text.</param>
    /// <param name="font">The font.</param>
    /// <param name="em">The em size in world units.</param>
    /// <param name="box">The layout box; vertical formats swap its sides.</param>
    /// <param name="format">The format, or null for the default.</param>
    /// <param name="gridScale">Device pixels per world unit to place glyphs by hinted advances at, or 0 to place them as measured.</param>
    /// <param name="glyphs">Whether the layout keeps the glyphs to draw; measuring needs only the advances.</param>
    /// <param name="sizeOnly">Whether only <see cref="Measure"/> and <see cref="CharactersFitted"/> are read, so lines need not keep their characters.</param>
    /// <returns>The layout.</returns>
    public static GdiTextLayout Create(ReadOnlySpan<char> text, Font font, float em, SizeF box, StringFormat? format, float gridScale = 0, bool glyphs = true, bool sizeOnly = false)
    {
        format ??= StringFormat.GenericDefault;
        if ((format.FormatFlags & StringFormatFlags.DirectionVertical) != 0)
        {
            box = new SizeF(box.Height, box.Width);
        }

        bool prefix = format.HotkeyPrefix != HotkeyPrefix.None;
        if (!prefix || !text.Contains('&'))
        {
            return new GdiTextLayout(Joined(text.ToString()), null, font, em, box, format, gridScale, glyphs, sizeOnly);
        }

        // The hotkey prefix: an ampersand marks the next character (Show underlines it); two make one ampersand.
        var display = new System.Text.StringBuilder(text.Length);
        List<int> source = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            bool mark = false;
            if (prefix && text[i] == '&' && i + 1 < text.Length)
            {
                i++;
                mark = text[i] != '&' && format.HotkeyPrefix == HotkeyPrefix.Show;
            }

            display.Append(text[i]);
            source.Add(mark ? ~i : i);
        }

        return new GdiTextLayout(Joined(display.ToString()), [.. source], font, em, box, format, gridScale, glyphs, sizeOnly);
    }

    // GDI+ breaks a line at \n and \r only: the other separator characters take no room and do not break, like a word joiner.
    private static string Joined(string text) => text.AsSpan().IndexOfAny(s_separators) < 0
        ? text
        : text.Replace('\u0085', '\u2060').Replace('\u2028', '\u2060').Replace('\u2029', '\u2060');

    /// <summary>Gets the size MeasureString reports: the widest line and the padding, the lines and an eighth em.</summary>
    public SizeF Measure()
    {
        if (_text.Length == 0)
        {
            return SizeF.Empty;
        }

        float width = 0;
        foreach (Line line in Lines)
        {
            width = MathF.Max(width, line.Width);
        }

        float extra = _format.Typographic ? 0 : _em / 8;
        float height = Lines.Count == 1 && Box.Width <= 0 ? Ascent + Descent + extra : (Lines.Count * LineSpacing) + extra;
        if (Lines.Count == 0)
        {
            height = 0;
        }

        // As GDI+, the size never passes the layout box where it has one.
        SizeF size = new(width + (2 * _pad), height);
        size = new SizeF(Box.Width > 0 ? MathF.Min(size.Width, Box.Width) : size.Width, Box.Height > 0 ? MathF.Min(size.Height, Box.Height) : size.Height);
        return Vertical ? new SizeF(size.Height, size.Width) : size;
    }

    /// <summary>The vertical offset of the first line for the line alignment.</summary>
    public float Top
    {
        get
        {
            StringAlignment alignment = _format.LineAlignment;
            if (LinesRunBackwards)
            {
                alignment = alignment == StringAlignment.Near ? StringAlignment.Far : alignment == StringAlignment.Far ? StringAlignment.Near : alignment;
            }

            if (Box.Height <= 0 && alignment == StringAlignment.Near)
            {
                return 0;
            }

            // As measured: one line is a cell (ascent and descent) tall, more lines a line spacing each, and the default format adds
            // 1/8 em.
            float block = (Lines.Count == 1 ? Ascent + Descent : Lines.Count * LineSpacing) + (_format.Typographic ? 0 : _em / 8);
            float room = Box.Height > 0 ? Box.Height : 0;
            return alignment switch
            {
                StringAlignment.Center => (room - block) / 2,
                StringAlignment.Far => room - block,
                _ => 0,
            };
        }
    }

    /// <summary>Maps a point of the unturned layout into the box: vertical text runs down from the right edge.</summary>
    public Vector2 Place(Vector2 p) => Vertical ? new Vector2(Box.Height - p.Y, p.X) : p;

    /// <summary>The turn of vertical text: a quarter clockwise.</summary>
    public Matrix3x2 Turn => Vertical ? new Matrix3x2(0, 1, -1, 0, Box.Height, 0) : Matrix3x2.Identity;

    /// <summary>The glyphs of a line, positioned from the layout's origin (y down, the baseline at y = 0 for the first line).</summary>
    public EgamiFonts.GlyphRun? Run(Line line, float top)
    {
        List<ushort> glyphs = [];
        List<Vector2> positions = [];
        float baseline = top + line.Top + Ascent;
        foreach (Item item in line.Items)
        {
            List<(ushort Glyph, float Dx, float Dy)>? cluster = item.Char < 0 ? item.Ellipsis : _glyphs.Length > 0 ? _glyphs[item.Char] : null;
            if (cluster is null)
            {
                continue;
            }

            foreach ((ushort g, float dx, float dy) in cluster)
            {
                glyphs.Add(g);
                positions.Add(new Vector2(line.X + item.X + dx, baseline + dy));
            }
        }

        return glyphs.Count == 0 ? null : EgamiFonts.GlyphRun.Create(_font, [.. glyphs], [.. positions]);
    }

    /// <summary>The underlines the hotkey prefix asks for: (left, right) per line, in layout coordinates.</summary>
    public IEnumerable<(Line Line, float X0, float X1)> Hotkeys()
    {
        foreach (Line line in Lines)
        {
            foreach (Item item in line.Items)
            {
                if (item.Char >= 0 && _source is not null && _source[item.Char] < 0)
                {
                    yield return (line, line.X + item.X, line.X + item.X + item.Advance);
                }
            }
        }
    }

    /// <summary>
    /// The spans of a range of the original text, per line: (line, left, right) in layout coordinates. A line that mixes
    /// directions has one for each stretch of the range that lies together as drawn.
    /// </summary>
    public IEnumerable<(Line Line, float X0, float X1)> Spans(int first, int length)
    {
        foreach (Line line in Lines)
        {
            float x0 = float.PositiveInfinity, x1 = float.NegativeInfinity;
            IEnumerable<Item> drawn = _levels is null ? line.Items : line.Items.OrderBy(i => i.X);
            foreach (Item item in drawn)
            {
                if (item.Char < 0)
                {
                    continue;
                }

                if (Source(item.Char) >= first && Source(item.Char) < first + length)
                {
                    x0 = MathF.Min(x0, line.X + item.X);
                    x1 = MathF.Max(x1, line.X + item.X + item.Advance);
                }
                else if (_levels is not null && item.Advance > 0 && x0 <= x1)
                {
                    yield return (line, x0, x1);
                    (x0, x1) = (float.PositiveInfinity, float.NegativeInfinity);
                }
            }

            if (x0 <= x1)
            {
                yield return (line, x0, x1);
            }
        }
    }

    private ShapingOptions Shaping => _levels is null ? s_noLigatures : RightToLeft ? s_rightToLeft : s_leftToRight;

    // Vertical text runs down its lines either way; there DirectionRightToLeft only says which way the lines follow one another.
    private bool RightToLeft => !Vertical && (_format.FormatFlags & StringFormatFlags.DirectionRightToLeft) != 0;

    // As GDI+, vertical lines follow one another left to right, and right to left only with DirectionRightToLeft.
    private bool LinesRunBackwards => Vertical && (_format.FormatFlags & StringFormatFlags.DirectionRightToLeft) == 0;

    // As GDI+, the paragraph runs left to right whatever its first letter, unless the format says right to left.
    private static byte[]? Levels(string text, bool rightToLeft)
    {
        if (!rightToLeft && !MayRunRightToLeft(text))
        {
            return null;
        }

        using BidiResult bidi = Bidi.Resolve(text, rightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight);
        return bidi.Levels.ContainsAnyExcept((byte)0) ? bidi.Levels.ToArray() : null;
    }

    // Whether the text has a character of a right-to-left script's blocks, or a bidi control that turns text around.
    private static bool MayRunRightToLeft(ReadOnlySpan<char> text)
    {
        int first = text.IndexOfAnyExceptInRange('\0', '\u058F');
        for (int i = first; i >= 0 && i < text.Length; i++)
        {
            if (text[i] is (>= '\u0590' and <= '\u08FF') or '\u200F' or '\u202B' or '\u202E' or '\u2067' or (>= '\uD802' and <= '\uD803')
                or (>= '\uD83A' and <= '\uD83B') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC'))
            {
                return true;
            }
        }

        return false;
    }

    // Where each glyph's cluster stands on the pen, as positions. In a left-to-right cluster that is where the glyphs are; in a
    // right-to-left one the marks stand before their base and are offset from it, so it is where the last glyph, the base, is.
    private Vector2[] Pens(string piece, int start, EgamiFonts.GlyphRun run)
    {
        ReadOnlySpan<int> clusters = run.Clusters;
        Vector2[] pens = run.Positions.ToArray();
        for (int g = run.Count - 2; g >= 0; g--)
        {
            if (clusters[g] == clusters[g + 1] && (_levels![Math.Clamp(clusters[g], 0, piece.Length - 1) + start] & 1) != 0)
            {
                pens[g] = pens[g + 1];
            }
        }

        return pens;
    }

    private void Shape(EgamiFonts.Font font, int start, int end, float scale, float widen, float[] advances, bool keepGlyphs)
    {
        string piece = _text[start..end];
        EgamiFonts.GlyphRun run = ShapeCache.Shape(font, piece, Shaping);
        ReadOnlySpan<ushort> glyphs = run.Glyphs;
        ReadOnlySpan<Vector2> positions = run.Positions;
        ReadOnlySpan<int> clusters = run.Clusters;
        ReadOnlySpan<Vector2> pens = _levels is null ? positions : Pens(piece, start, run);
        for (int g = 0; g < glyphs.Length; g++)
        {
            int c = Math.Clamp(clusters[g], 0, piece.Length - 1) + start;
            float next = g + 1 < glyphs.Length ? pens[g + 1].X : run.Advance;
            advances[c] += (next - pens[g].X) * scale * widen;
            if (!keepGlyphs)
            {
                continue;
            }

            List<(ushort, float, float)> list = _glyphs[c] ??= [];
            float clusterStart = pens[g].X;
            for (int h = g - 1; h >= 0 && clusters[h] == clusters[g]; h--)
            {
                clusterStart = pens[h].X;
            }

            list.Add((glyphs[g], (positions[g].X - clusterStart) * scale, positions[g].Y * scale));
        }
    }

    private int Source(int i) => _source is null ? i : _source[i] < 0 ? ~_source[i] : _source[i];

    private bool Wraps => (_format.FormatFlags & StringFormatFlags.NoWrap) == 0 && !float.IsPositiveInfinity(_available);

    private bool Space(int i) => _text[i] is ' ' or '　' or '\t';

    private void Build()
    {
        // Paragraphs: one per line break, \r\n counting once.
        List<(int Start, int End)> paragraphs = [];
        int start = 0;
        for (int i = 0; i <= _text.Length; i++)
        {
            if (i == _text.Length || _text[i] is '\n' or '\r')
            {
                paragraphs.Add((start, i));
                if (i + 1 < _text.Length && _text[i] == '\r' && _text[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
            }
        }

        if (_text.Length == 0)
        {
            return;
        }

        int maxLines = int.MaxValue;
        bool onlyOne = false;
        StringFormatFlags flags = _format.FormatFlags;
        if (Box.Height > 0)
        {
            float fit = Box.Height / LineSpacing;
            if ((flags & StringFormatFlags.LineLimit) != 0)
            {
                // As measured: the whole lines that fit, but text of a single line is drawn in any box.
                maxLines = (int)MathF.Floor(fit + 1e-4f);
                onlyOne = maxLines == 0;
                maxLines = Math.Max(maxLines, 1);
            }
            else if ((flags & StringFormatFlags.NoClip) == 0 && _format.Trimming != StringTrimming.None)
            {
                maxLines = Math.Max(1, (int)MathF.Round(fit));
            }
        }

        foreach ((int ps, int pe) in paragraphs)
        {
            int i = ps;
            do
            {
                if (Lines.Count >= maxLines)
                {
                    if (onlyOne)
                    {
                        Lines.Clear();
                        CharactersFitted = 0;
                    }

                    return;
                }

                bool last = Lines.Count == maxLines - 1;
                int end = last && _format.Trimming != StringTrimming.None ? pe : Break(i, pe);
                Line line = Trim(i, end, last && end < pe);
                if (last && _format.Trimming != StringTrimming.None && Width(i, pe) > _available + 0.01f)
                {
                    line = Trim(i, pe, true);
                }
                else if (!Wraps && !float.IsPositiveInfinity(_available) && line.Width > _available + 0.01f)
                {
                    line = Trim(i, end, true);
                }

                Add(line);
                // GDI+ counts the characters kept, but all of them when a path ellipsis keeps the start and the end.
                int fitted = _format.Trimming == StringTrimming.EllipsisPath ? line.Covers : line.End;
                CharactersFitted = fitted > 0 ? Source(fitted - 1) + 1 : CharactersFitted;
                i = end;
            }
            while (i < pe);
        }

        if (paragraphs.Count > 0 && paragraphs[^1].End < _text.Length)
        {
            CharactersFitted = _text.Length > 0 ? Source(_text.Length - 1) + 1 : 0;
        }
    }

    private void Add(Line line)
    {
        // Glyphs go where the drawing advances put them; a tab keeps the stop it reached.
        float pen = 0, inked = 0;
        int previous = -1;
        for (int k = 0; k < line.Items.Count; k++)
        {
            Item item = line.Items[k];
            // A tab before a character, at the start of the line too, puts it at the stop the tab reached. The ellipsis (character
            // -1) follows the pen, or its measured place where the drawing advances are the measuring ones, so a tab before it counts.
            bool tabbed = item.Char >= 0
                ? (previous >= 0 ? _text.AsSpan(previous, item.Char - previous).Contains('\t') : item.X > 0)
                : ReferenceEquals(_drawAdvance, _advance);
            if (tabbed)
            {
                pen = MathF.Max(pen, item.X);
            }

            float advance = item.Char >= 0 ? _drawAdvance[item.Char] : item.Advance;
            line.Items[k] = item with { X = pen, Advance = advance };
            pen += advance;
            previous = item.Char >= 0 ? item.Char : previous;
            if (item.Char < 0 || !Space(item.Char))
            {
                inked = pen;
            }
        }

        // Alignment goes by the width as placed.
        float placed = ReferenceEquals(_drawAdvance, _advance) ? line.Width : inked;
        if (_levels is not null)
        {
            Reorder(line, placed);
        }

        line.Top = Lines.Count * LineSpacing;
        bool rtl = RightToLeft;
        StringAlignment align = _format.Alignment;
        if (rtl)
        {
            align = align == StringAlignment.Near ? StringAlignment.Far : align == StringAlignment.Far ? StringAlignment.Near : align;
        }

        float room = float.IsPositiveInfinity(_available) ? 0 : _available;
        line.X = _pad + (float.IsPositiveInfinity(_available)
            ? align switch { StringAlignment.Center => -(placed / 2) - _pad, StringAlignment.Far => -placed - (2 * _pad), _ => 0 }
            : align switch { StringAlignment.Center => (room - placed) / 2, StringAlignment.Far => room - placed, _ => 0 });
        Lines.Add(line);
    }

    // Moves a line's characters from their logical places to their visual ones (UAX #9, rules L1 and L2), each stretch between
    // tabs on its own. A right-to-left line is then mirrored about its width, so its tab stops count from the right and trailing
    // spaces hang off the left.
    private void Reorder(Line line, float placed)
    {
        List<Item> items = line.Items;
        int paragraph = RightToLeft ? 1 : 0;
        int start = 0;
        for (int k = 1; k <= items.Count; k++)
        {
            if (k == items.Count || (items[k - 1].Char >= 0 && items[k].Char >= 0 && _text.AsSpan(items[k - 1].Char, items[k].Char - items[k - 1].Char).Contains('\t')))
            {
                ReorderStretch(items, start, k - start, paragraph);
                start = k;
            }
        }

        if (paragraph == 1)
        {
            for (int k = 0; k < items.Count; k++)
            {
                items[k] = items[k] with { X = placed - items[k].X - items[k].Advance };
            }
        }
    }

    private void ReorderStretch(List<Item> items, int start, int count, int paragraph)
    {
        byte[] levels = new byte[count];
        int[] order = new int[count];
        int highest = 0;
        bool trailing = true;
        for (int i = count - 1; i >= 0; i--)
        {
            int c = items[start + i].Char;
            trailing &= c >= 0 && Space(c);
            levels[i] = c < 0 || trailing ? (byte)paragraph : _levels![c];
            order[i] = start + i;
            highest = Math.Max(highest, levels[i]);
        }

        // Reverse the runs at each level from the highest down; level 1 of a right-to-left line is the mirroring.
        for (int level = highest; level > paragraph; level--)
        {
            for (int i = 0; i < count; i++)
            {
                int end = i;
                while (end < count && levels[order[end] - start] >= level)
                {
                    end++;
                }

                if (end > i)
                {
                    order.AsSpan(i, end - i).Reverse();
                    i = end;
                }
            }
        }

        if (highest > paragraph)
        {
            float x = items[start].X;
            foreach (int k in order)
            {
                items[k] = items[k] with { X = x };
                x += items[k].Advance;
            }
        }
    }

    /// <summary>Where a line starting at <paramref name="start"/> breaks: after the last space or hyphen that fits, else mid-word.</summary>
    private int Break(int start, int end)
    {
        if (!Wraps)
        {
            return end;
        }

        float x = 0;
        int lastBreak = -1;
        for (int j = start; j < end; j++)
        {
            float a = Advance(j, x);
            if (!Space(j) && j > start && x + a > _available + 0.01f)
            {
                if (lastBreak > start)
                {
                    return lastBreak;
                }

                return j;
            }

            x += a;
            if (Space(j) || _text[j] == '-')
            {
                lastBreak = j + 1;
            }
        }

        return end;
    }

    /// <summary>A character's advance at a pen position: a tab moves to the next tab stop.</summary>
    private float Advance(int i, float x)
    {
        if (_text[i] != '\t')
        {
            return _advance[i];
        }

        float[] stops = _format.TabPositions();
        foreach (float stop in stops)
        {
            if (stop > x + 0.01f)
            {
                return stop - x;
            }
        }

        if (stops.Length > 0)
        {
            return _font.GetAdvance(_font.Typeface.GetGlyph(' '));
        }

        float step = 4 * _em;
        return (MathF.Floor((x / step) + 1e-4f) + 1) * step - x;
    }

    /// <summary>The width of characters laid out from a line start, without trailing spaces unless the format measures them.</summary>
    private float Width(int start, int end)
    {
        float x = 0, inked = 0;
        for (int j = start; j < end; j++)
        {
            x += Advance(j, x);
            if (!Space(j))
            {
                inked = x;
            }
        }

        return (_format.FormatFlags & StringFormatFlags.MeasureTrailingSpaces) != 0 ? x : inked;
    }

    /// <summary>A line of characters, cut to the available width by the trimming when <paramref name="cut"/> is set.</summary>
    private Line Trim(int start, int end, bool cut)
    {
        if (!cut || Width(start, end) <= _available + 0.01f)
        {
            return Chars(start, end, end);
        }

        StringTrimming trimming = _format.Trimming;
        if (trimming == StringTrimming.None)
        {
            return Chars(start, Break(start, end), end);
        }

        bool ellipsis = trimming is StringTrimming.EllipsisCharacter or StringTrimming.EllipsisWord or StringTrimming.EllipsisPath;
        (List<(ushort, float, float)> glyphs, float width) dots = ellipsis ? Ellipsis() : ([], 0);
        float room = _available - dots.width;
        if (trimming == StringTrimming.EllipsisPath)
        {
            // Keep the start and the end: the part after the last separator, or as much of each half as fits.
            int sep = _text.LastIndexOfAny(['\\', '/'], end - 1, end - start);
            int tail = sep > start ? sep : end;
            float half = room / 2;
            if (sep <= start)
            {
                float w = 0;
                while (tail > start && w + _advance[tail - 1] <= half)
                {
                    w += _advance[--tail];
                }
            }

            float tailWidth = 0;
            for (int j = tail; j < end; j++)
            {
                tailWidth += _advance[j];
            }

            int head = Fit(start, tail, room - tailWidth, false);
            Line path = Chars(start, head, end);
            float x = Width(start, head);
            path.Items.Add(new Item(-1, x, dots.width) { Ellipsis = dots.glyphs });
            x += dots.width;
            for (int j = tail; j < end; j++)
            {
                path.Items.Add(new Item(j, x, _advance[j]));
                x += _advance[j];
            }

            path.Width = x;
            return path;
        }

        bool words = trimming is StringTrimming.Word or StringTrimming.EllipsisWord;
        int keep = Fit(start, end, room, words);
        Line line = Chars(start, keep, end);
        if (ellipsis)
        {
            float x = Width(start, keep);
            line.Items.RemoveAll(item => item.X >= x);
            line.Items.Add(new Item(-1, x, dots.width) { Ellipsis = dots.glyphs });
            line.Width = x + dots.width;
        }

        return line;
    }

    /// <summary>How many characters from <paramref name="start"/> fit in a width, ending at a word break when asked to.</summary>
    private int Fit(int start, int end, float width, bool words)
    {
        float x = 0;
        int lastBreak = -1, j = start;
        for (; j < end; j++)
        {
            float a = Advance(j, x);
            if (!Space(j) && x + a > width + 0.01f)
            {
                break;
            }

            x += a;
            if (Space(j))
            {
                lastBreak = j;
            }
        }

        // A word cut keeps the space after the last word: it counts as fitted, though it is not drawn or measured.
        return words && j < end && lastBreak > start ? lastBreak + 1 : j;
    }

    /// <summary>A line of the characters from <paramref name="start"/> to <paramref name="end"/>, covering the source up to <paramref name="covers"/>.</summary>
    private Line Chars(int start, int end, int covers)
    {
        Line line = new(_sizeOnly ? 0 : end - start) { End = end, Covers = covers };
        float x = 0;
        for (int j = start; j < end && !_sizeOnly; j++)
        {
            float a = Advance(j, x);
            if (_text[j] != '\t')
            {
                line.Items.Add(new Item(j, x, a));
            }

            x += a;
        }

        line.Width = Width(start, end);
        return line;
    }

    private (List<(ushort, float, float)> Glyphs, float Width) Ellipsis()
    {
        float k = _format.Typographic ? 1 : Widening;
        ushort glyph = _font.Typeface.GetGlyph('…');
        if (glyph != 0)
        {
            return ([(glyph, 0, 0)], _font.GetAdvance(glyph) * k);
        }

        ushort dot = _font.Typeface.GetGlyph('.');
        float a = _font.GetAdvance(dot) * k;
        return ([(dot, 0, 0), (dot, a, 0), (dot, 2 * a, 0)], 3 * a);
    }

    /// <summary>One line: its characters with their pen positions, its width, where it starts and its top.</summary>
    internal sealed class Line(int capacity = 0)
    {
        public List<Item> Items { get; } = new(capacity);

        /// <summary>Gets or sets the width, without trailing spaces unless the format measures them.</summary>
        public float Width { get; set; }

        /// <summary>Gets or sets the left of the line, the padding and alignment included.</summary>
        public float X { get; set; }

        /// <summary>Gets or sets the top of the line, below the layout's top.</summary>
        public float Top { get; set; }

        /// <summary>Gets the end of the characters it covers, a trimmed line covering the rest of its paragraph.</summary>
        public int End { get; init; }

        /// <summary>Gets the end of the characters the line stands for: its whole paragraph when a path ellipsis cuts its middle.</summary>
        public int Covers { get; init; }
    }

    /// <summary>A character on a line, or the ellipsis (character -1), at a pen position from the line's left.</summary>
    internal readonly record struct Item(int Char, float X, float Advance)
    {
        public List<(ushort Glyph, float Dx, float Dy)>? Ellipsis { get; init; }
    }
}
