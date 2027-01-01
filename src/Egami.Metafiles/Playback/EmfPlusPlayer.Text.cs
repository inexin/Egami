using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.GdiPlus;
using Egami.Pixels;

using static Egami.Metafiles.Reading.MetafileReader;

namespace Egami.Metafiles.Playback;

/// <summary>
/// EMF+ text: DrawString lays the string out in its layout rectangle through Egami's paragraph layout (alignment, line
/// alignment, wrapping, trimming with an ellipsis, tab stops, the hotkey prefix), and DrawDriverString places glyphs at the
/// given positions. Faces resolve as for GDI text (design question 8).
/// </summary>
internal sealed partial class EmfPlusPlayer
{
    private MetafileFonts? _fonts;

    private MetafileFonts Fonts => _fonts ??= new MetafileFonts(_options, _report);

    /// <summary>The font's em size in world units: its own unit, through the page unit and scale.</summary>
    private float EmWorld(PlusFont font) =>
        font.Unit is 0 ? font.EmSize : font.EmSize * UnitScale(font.Unit) / UnitScale(_state.PageUnit) / _state.PageScale;

    /// <summary>
    /// The paint of text drawn under <paramref name="drawn"/>. A brush is placed as for shapes, which are drawn already
    /// transformed, so the matrix the canvas applies to the text is taken off it again.
    /// </summary>
    private Paint TextPaint(ushort flags, uint brush, Matrix3x2 drawn)
    {
        PlusFill fill = BrushPaint(flags, brush);
        Paint paint = fill.Paint ?? Solid(new Rgba8(0, 0, 0, 255));
        if (paint is not SolidPaint && Matrix3x2.Invert(drawn, out Matrix3x2 inverse))
        {
            paint = paint with { LocalMatrix = paint.LocalMatrix * inverse };
        }

        // TextRenderingHint SingleBitPerPixel (1, 2) draws aliased text; the others antialias.
        return paint with { Antialias = _state.TextHint is not (1 or 2) };
    }

    /// <summary>DrawString: font in the flags' low byte; brush, string format, length, layout rectangle, then the string.</summary>
    private void DrawString(ushort flags, ReadOnlySpan<byte> d)
    {
        if (_objects[flags & 0xFF] is not PlusFont font)
        {
            return;
        }

        uint brush = U32(d, 0), formatId = U32(d, 4);
        int length = I32(d, 8);
        RectF layout = new(F32(d, 12), F32(d, 16), F32(d, 20), F32(d, 24));
        if (length <= 0 || length > (d.Length - 28) / 2)
        {
            return;
        }

        string text = Encoding.Unicode.GetString(d.Slice(28, length * 2));
        GdiPlusStringFormat format = formatId < 64 && _objects[formatId] is PlusStringFormat f ? f.Format : new GdiPlusStringFormat();

        // Show's underline is not drawn.
        text = format.DisplayText(text);

        MetafileFonts.Resolved? resolved = Fonts.Resolve(font.Family, (font.Style & 1) != 0 ? 700 : 400, (font.Style & 2) != 0);
        if (resolved is null || !Fonts.Collection.TryGetFamily(resolved.Typeface.FamilyName, out FontFamily family))
        {
            return;
        }

        float em = EmWorld(font);

        // Vertical text is laid out in the box with its sides swapped and turned a quarter clockwise. Its lines run from left to
        // right, and from right to left with the right-to-left flag, as GDI+ draws them.
        bool vertical = (format.Flags & GdiPlusStringFormat.DirectionVertical) != 0;
        bool rightToLeft = (format.Flags & GdiPlusStringFormat.DirectionRightToLeft) != 0;
        Matrix3x2 turn = Matrix3x2.Identity;
        if (vertical)
        {
            turn = new Matrix3x2(0, 1, -1, 0, layout.X + layout.Width, layout.Y);
            layout = new RectF(0, 0, layout.Height, layout.Width);
        }

        bool reverseLines = vertical && !rightToLeft;
        rightToLeft &= !vertical;
        bool noWrap = (format.Flags & GdiPlusStringFormat.NoWrap) != 0, noClip = (format.Flags & GdiPlusStringFormat.NoClip) != 0;
        TextDecoration? decoration = (font.Style & 12) switch
        {
            4 => new TextDecoration { Lines = TextDecorationLines.Underline },
            8 => new TextDecoration { Lines = TextDecorationLines.LineThrough },
            12 => new TextDecoration { Lines = TextDecorationLines.Underline | TextDecorationLines.LineThrough },
            _ => null,
        };
        ParagraphStyle style = new()
        {
            DefaultStyle = new TextStyle
            {
                FontFamilies = [family],
                Size = em,
                FontStyle = new FontStyle((font.Style & 1) != 0 ? 700 : 400, 5, (font.Style & 2) != 0 ? FontSlant.Italic : FontSlant.Upright),
                Paint = TextPaint(flags, brush, turn * Full),
                Decoration = decoration,
            },
            Align = format.Alignment switch { GdiPlusStringFormat.AlignCenter => TextAlign.Center, GdiPlusStringFormat.AlignFar => TextAlign.End, _ => TextAlign.Start },
            Direction = rightToLeft ? Egami.Fonts.Unicode.TextDirection.RightToLeft : Egami.Fonts.Unicode.TextDirection.LeftToRight,
            MaxLines = reverseLines ? MaxTurnedLines : null,
            MaxHeight = layout.Height > 0 && !noClip ? layout.Height : null,
            Ellipsis = format.Ellipsis ? "…" : null,
            TabStops = Tabs(format, em),
        };

        // GDI+ leaves a sixth of the em as a margin on each side of the layout box.
        float margin = em / 6;
        float width = layout.Width - (2 * margin);
        float left = layout.X + margin;
        if (noWrap || !(layout.Width > 0))
        {
            // Unwrapped text aligns within the layout box, or about the origin where it has no width: a box wider than the text,
            // placed so that its near edge, middle or far edge is where the text's belongs.
            float stops = format.TabStops.Length == 0 ? 0 : format.TabPositions().LastOrDefault();
            width = MathF.Min(MathF.Max(MathF.Max(layout.Width, (text.Length * em * 4) + stops), 1), 1e6f);
            int side = format.Alignment switch { GdiPlusStringFormat.AlignCenter => 1, GdiPlusStringFormat.AlignFar => 2, _ => 0 };
            side = rightToLeft ? 2 - side : side;
            left = side switch
            {
                0 => layout.X + margin,
                1 => layout.X + (MathF.Max(layout.Width, 0) / 2) - (width / 2),
                _ => layout.X + MathF.Max(layout.Width, 0) - margin - width,
            };
        }

        RectF box = new(left, layout.Y, MathF.Max(width, 1), layout.Height);
        VerticalAlign align = format.LineAlignment switch { GdiPlusStringFormat.AlignCenter => VerticalAlign.Center, GdiPlusStringFormat.AlignFar => VerticalAlign.Bottom, _ => VerticalAlign.Top };
        if (layout.Width <= 0 && format.Alignment != 0)
        {
            WarnOnce("Metafile.TextApproximated", "A DrawString without a layout width is aligned from its origin.", "text-nowidth");
        }

        int count = _canvas.Save();
        try
        {
            _canvas.Concat(Full);
            _canvas.Concat(turn);
            if (layout.Width > 0 && layout.Height > 0 && !noClip)
            {
                _canvas.ClipRect(layout, ClipOp.Intersect, antialias: Smooth);
            }

            if (!(layout.Height > 0))
            {
                // Without a height the block is aligned about the origin.
                float height = MathF.Min(MathF.Max(em * 2 * (text.Length + 1), 1), 1e6f);
                float above = align switch { VerticalAlign.Center => height / 2, VerticalAlign.Bottom => height, _ => 0 };
                box = box with { Y = layout.Y - above, Height = height };
            }

            if (reverseLines)
            {
                DrawReversed(text, box, style, align, layout.Top + layout.Bottom);
            }
            else
            {
                _canvas.DrawText(text, box, style, align);
            }
        }
        finally
        {
            _canvas.RestoreToCount(count);
        }
    }

    /// <summary>The most lines of vertical text set out from left to right, as each is drawn on its own.</summary>
    private const int MaxTurnedLines = 1024;

    /// <summary>Draws the lines <see cref="Canvas.DrawText(string, RectF, ParagraphStyle, VerticalAlign)"/> would, each mirrored to
    /// the other side of the line <c>y = sum / 2</c>.</summary>
    private void DrawReversed(string text, RectF box, ParagraphStyle style, VerticalAlign align, float sum)
    {
        TextLayout laid = Paragraph.Create(new RichText(text), style).Layout(box.Width);
        float factor = align switch { VerticalAlign.Center => 0.5f, VerticalAlign.Bottom => 1, _ => 0 };
        Vector2 origin = new(box.X, box.Y + ((box.Height - laid.Height) * factor));
        foreach (TextLine line in laid.Lines)
        {
            float top = origin.Y + line.Top;
            RectF band = new(-1e6f, top, 2e6f, line.Height);
            int count = _canvas.Save();
            try
            {
                // The line is moved, not the canvas: a brush stays where it is.
                Vector2 move = new(0, sum - (2 * top) - line.Height);
                RectF moved = band with { Y = band.Y + move.Y };
                _canvas.ClipRect(moved, ClipOp.Intersect, antialias: Smooth);
                _canvas.DrawTextLayout(laid, origin + move, moved);
            }
            finally
            {
                _canvas.RestoreToCount(count);
            }
        }
    }

    /// <summary>GDI+ tab stops: the first offset, then intervals, each from the last; the default is four ems.</summary>
    private static List<TabStop>? Tabs(GdiPlusStringFormat format, float em)
    {
        if (format.TabStops.Length == 0)
        {
            return null;
        }

        _ = em;
        return [.. format.TabPositions().Select(at => new TabStop(at))];
    }

    /// <summary>
    /// DrawDriverString: font in the flags' low byte; brush, options (1: the values are characters to map through the cmap),
    /// a transform flag, the glyph count, the glyphs, their positions, and the optional transform.
    /// </summary>
    private void DrawDriverString(ushort flags, ReadOnlySpan<byte> d)
    {
        if (_objects[flags & 0xFF] is not PlusFont font)
        {
            return;
        }

        uint brush = U32(d, 0);
        int options = I32(d, 4), matrixPresent = I32(d, 8), count = I32(d, 12);
        if (count <= 0 || count > (d.Length - 16) / 10)
        {
            return;
        }

        MetafileFonts.Resolved? resolved = Fonts.Resolve(font.Family, (font.Style & 1) != 0 ? 700 : 400, (font.Style & 2) != 0);
        if (resolved is null)
        {
            return;
        }

        bool cmap = (options & 1) != 0;
        if (!cmap && !resolved.Exact)
        {
            WarnOnce("Metafile.GlyphIndices", $"Glyph indices of '{font.Family}', which is not installed, are skipped (design question 9).", "glyphs:" + font.Family);
            return;
        }

        ushort[] glyphs = new ushort[count];
        Vector2[] positions = new Vector2[count];
        StringBuilder chars = new();
        for (int i = 0; i < count; i++)
        {
            ushort value = U16(d, 16 + (i * 2));
            glyphs[i] = cmap ? resolved.Typeface.GetGlyph(value) : value;
            if (cmap)
            {
                chars.Append((char)value);
            }
        }

        int at = 16 + (count * 2);
        for (int i = 0; i < count; i++)
        {
            positions[i] = new Vector2(F32(d, at + (i * 8)), F32(d, at + (i * 8) + 4));
        }

        at += count * 8;
        Matrix3x2 transform = matrixPresent != 0 && at + 24 <= d.Length ? Matrix(d, at) : Matrix3x2.Identity;
        Font egamiFont = new(resolved.Typeface, EmWorld(font)) { Synthesis = resolved.Synthesis, Kerning = false };
        string? text = cmap && chars.Length == count ? chars.ToString() : null;
        GlyphRun run = GlyphRun.Create(egamiFont, glyphs, positions, text, text is null ? default : Enumerable.Range(0, count).ToArray());
        int saved = _canvas.Save();
        try
        {
            _canvas.Concat(transform * Full);
            Paint paint = TextPaint(flags, brush, transform * Full);
            if (_options.TextAsPaths)
            {
                _canvas.FillPath(run.ToPath(Vector2.Zero), paint);
            }
            else
            {
                _canvas.DrawGlyphRun(run, Vector2.Zero, paint);
            }
        }
        finally
        {
            _canvas.RestoreToCount(saved);
        }
    }
}
