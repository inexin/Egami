using System.Buffers.Binary;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using static Egami.Metafiles.Reading.MetafileReader;

namespace Egami.Metafiles.Playback;

/// <summary>
/// Text records (design questions 8 and 9): the font is found by <see cref="MetafileFonts"/>; characters map through the face's
/// cmap without shaping, as GDI draws them, and each glyph goes where the record's dx advances put it (or the font's own
/// advances plus the character extra). Alignment, the update-current-position flag, escapement, opaque and clip rectangles,
/// underline and strikeout follow the device context. Glyph indices are used only with the face they were made for. Text is a
/// glyph run, or outlines with <see cref="MetafileRenderOptions.TextAsPaths"/>.
/// </summary>
internal sealed partial class GdiPlayer
{
    private const uint EtoOpaque = 0x2, EtoClipped = 0x4, EtoGlyphIndex = 0x10, EtoPdy = 0x2000, EtoNoRect = 0x100, EtoSmallChars = 0x200;

    private MetafileFonts? _fonts;

    private MetafileFonts Fonts => _fonts ??= new MetafileFonts(_options, _report);

    // ---- EMF ----

    private void PlayEmfText(int type, ReadOnlySpan<byte> r, long offset)
    {
        switch (type)
        {
            case 83: // EMR_EXTTEXTOUTA
            case 84: // EMR_EXTTEXTOUTW
                EmfText(r, 36, wide: type == 84);
                break;
            case 96: // EMR_POLYTEXTOUTA
            case 97: // EMR_POLYTEXTOUTW
                {
                    int n = (int)Math.Min(U32(r, 36), (uint)Math.Max(0, (r.Length - 40) / 40));
                    long drawn = 0;
                    for (int i = 0; i < n; i++)
                    {
                        // Strings that do not overlap add up to less than the record.
                        drawn += Math.Max(0, I32(r, 40 + (i * 40) + 8)) * (type == 97 ? 2L : 1);
                        if (drawn > r.Length)
                        {
                            WarnOnce("Metafile.BadRecord", "A record's strings add up to more than it holds; the rest of them are not drawn.", offset, "polytext");
                            break;
                        }

                        EmfText(r, 40 + (i * 40), wide: type == 97);
                    }

                    break;
                }

            case 108: // EMR_SMALLTEXTOUT
                {
                    int x = I32(r, 8), y = I32(r, 12), chars = I32(r, 16);
                    uint options = U32(r, 20);
                    int at = (options & EtoNoRect) != 0 ? 36 : 52;
                    RectF? rect = (options & EtoNoRect) != 0 ? null : LogicalRect(I32(r, 36), I32(r, 40), I32(r, 44), I32(r, 48));
                    bool small = (options & EtoSmallChars) != 0;
                    chars = Math.Clamp(chars, 0, (r.Length - at) / (small ? 1 : 2));
                    // Small characters are the low bytes of UTF-16 code units whose high byte is zero ([MS-EMF] 2.1.11).
                    ReadOnlySpan<byte> bytes = r.Slice(at, chars * (small ? 1 : 2));
                    ushort[]? codes = (options & EtoGlyphIndex) == 0 ? null : small ? Widen(bytes) : Utf16Codes(bytes);
                    string text = codes is not null ? "" : small ? Encoding.Latin1.GetString(bytes) : Encoding.Unicode.GetString(bytes);
                    DrawText(new Vector2(x, y), text, null, options & ~EtoGlyphIndex, rect, codes);
                    break;
                }

            default:
                Skip($"Text (EMF type {type})", offset);
                break;
        }
    }

    /// <summary>An EMRTEXT at <paramref name="at"/>: Reference, Chars, offString, Options, Rectangle, offDx (offsets from the record).</summary>
    private void EmfText(ReadOnlySpan<byte> r, int at, bool wide)
    {
        Vector2 reference = new(I32(r, at), I32(r, at + 4));
        int chars = I32(r, at + 8), offString = I32(r, at + 12), offDx = I32(r, at + 36);
        uint options = U32(r, at + 16);
        RectF? rect = (options & EtoNoRect) == 0 ? LogicalRect(I32(r, at + 20), I32(r, at + 24), I32(r, at + 28), I32(r, at + 32)) : null;
        int size = wide ? 2 : 1;
        if (chars <= 0 || offString < 0 || offString > r.Length || chars > (r.Length - offString) / size)
        {
            if (chars == 0 && rect is RectF only && (options & EtoOpaque) != 0)
            {
                OpaqueRect(only);
            }

            return;
        }

        ReadOnlySpan<byte> bytes = r.Slice(offString, chars * size);
        bool pdy = (options & EtoPdy) != 0;
        float[]? dx = null;
        if (offDx > 0 && offDx < r.Length)
        {
            int per = pdy ? 2 : 1;
            int n = Math.Min(chars * per, (r.Length - offDx) / 4);
            dx = new float[n];
            for (int i = 0; i < n; i++)
            {
                dx[i] = I32(r, offDx + (i * 4));
            }
        }

        bool glyphs = (options & EtoGlyphIndex) != 0;
        string text = glyphs ? "" : wide ? Encoding.Unicode.GetString(bytes) : MetafileFonts.Decode(bytes, _dc.Font.CharSet, ref dx, pdy ? 2 : 1);
        DrawText(reference, text, dx, options, rect, glyphIndices: glyphs ? (wide ? Utf16Codes(bytes) : Widen(bytes)) : null);
    }

    private static ushort[] Widen(ReadOnlySpan<byte> bytes)
    {
        ushort[] codes = new ushort[bytes.Length];
        for (int i = 0; i < codes.Length; i++)
        {
            codes[i] = bytes[i];
        }

        return codes;
    }

    private static ushort[] Utf16Codes(ReadOnlySpan<byte> bytes)
    {
        ushort[] codes = new ushort[bytes.Length / 2];
        for (int i = 0; i < codes.Length; i++)
        {
            codes[i] = U16(bytes, i * 2);
        }

        return codes;
    }

    private static RectF LogicalRect(int l, int t, int r, int b) => new(l, t, r - l, b - t);

    // ---- WMF ----

    private void PlayWmfText(int function, ReadOnlySpan<byte> p, long offset)
    {
        if (function == 0x0521)
        {
            // META_TEXTOUT: StringLength, the string (padded to a word), YStart, XStart.
            int length = Math.Clamp((int)U16(p, 0), 0, Math.Max(0, p.Length - 2));
            int padded = (length + 1) & ~1;
            if (2 + padded + 4 > p.Length)
            {
                return;
            }

            string line = MetafileFonts.Decode(p.Slice(2, length), _dc.Font.CharSet);
            DrawText(new Vector2(I16(p, 2 + padded + 2), I16(p, 2 + padded)), line, null, 0, null, null);
            return;
        }

        // META_EXTTEXTOUT: Y, X, StringLength, fwOpts, an optional rectangle, the string (padded), optional dx values.
        int y = I16(p, 0), x = I16(p, 2), count = U16(p, 4);
        uint options = U16(p, 6);
        int at = 8;
        RectF? rect = null;
        if ((options & (EtoOpaque | EtoClipped)) != 0 && p.Length >= 16)
        {
            rect = LogicalRect(I16(p, 8), I16(p, 10), I16(p, 12), I16(p, 14));
            at = 16;
        }

        count = Math.Clamp(count, 0, Math.Max(0, p.Length - at));
        ReadOnlySpan<byte> bytes = p.Slice(at, count);
        at += (count + 1) & ~1;
        float[]? dx = null;
        if (p.Length - at >= count * 2 && count > 0)
        {
            dx = new float[count];
            for (int i = 0; i < count; i++)
            {
                dx[i] = I16(p, at + (i * 2));
            }
        }

        bool glyphs = (options & EtoGlyphIndex) != 0;
        string text = glyphs ? "" : MetafileFonts.Decode(bytes, _dc.Font.CharSet, ref dx, 1);
        DrawText(new Vector2(x, y), text, dx, options, rect, glyphs ? Widen(bytes) : null);
        _ = offset;
    }

    // ---- Drawing ----

    /// <summary>ExtTextOut's opaque rectangle: the background color over the logical rectangle, or the rectangle added to the path.</summary>
    private void OpaqueRect(RectF rect)
    {
        if (_bracket is not null)
        {
            Draw(new PathBuilder().AddRect(DeviceRectOf(rect)), closed: true);
        }
        else
        {
            _canvas.FillRect(DeviceRectOf(rect), new SolidPaint(_dc.BkColor) { Antialias = !_aliased });
        }
    }

    /// <summary>The most points text adds to path brackets in one playback.</summary>
    private const int MaxTextPathPoints = 4 << 20;

    private int _textPathPoints;

    /// <summary>Adds a figure of text to the path bracket, as GDI does for TextOut between BeginPath and EndPath.</summary>
    private void AddTextToBracket(Path figure, Matrix3x2 textToDevice)
    {
        Path device = figure.Transform(textToDevice);
        AddToBracket(device, to: false);
        _textPathPoints += device.Points.Length;
    }

    private RectF DeviceRectOf(RectF rect)
    {
        Vector2 a = Dev(new Vector2(rect.X, rect.Y)), b = Dev(new Vector2(rect.Right, rect.Bottom));
        return new RectF(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y));
    }

    /// <summary>
    /// Draws a text record: characters (or glyph indices) placed along the baseline by dx (logical units) or the font's
    /// advances, from the reference point aligned by the text-align flags, rotated by the escapement.
    /// </summary>
    private void DrawText(Vector2 reference, string text, float[]? dx, uint options, RectF? rect, ushort[]? glyphIndices)
    {
        GdiFont f = _dc.Font;
        bool symbol = f.CharSet == 2;
        MetafileFonts.Resolved? resolved = Fonts.Resolve(f.Face, f.Weight, f.Italic);
        if (rect is RectF opaque && (options & EtoOpaque) != 0)
        {
            OpaqueRect(opaque);
        }

        int units = glyphIndices?.Length ?? text.Length;
        if (resolved is null || units == 0)
        {
            return;
        }

        if (glyphIndices is not null && !resolved.Exact)
        {
            WarnOnce("Metafile.GlyphIndices", $"Text given as glyph indices of '{f.Face}', which is not installed, is skipped (design question 9).", key: "glyphs:" + f.Face);
            return;
        }

        Typeface typeface = resolved.Typeface;
        VerticalMetrics win = typeface.WinMetrics;
        float cell = win.Ascent - win.Descent;
        if (cell <= 0)
        {
            cell = typeface.UnitsPerEm;
        }

        // The em size in logical units: a negative height is the em, a positive one the cell (ascent plus descent).
        float em = f.Height < 0 ? -f.Height : f.Height > 0 ? f.Height * typeface.UnitsPerEm / cell : 12 * 96 / 72f;
        if (f.Stock && MathF.Abs(Full.M22) > 0)
        {
            // A stock font is realized in reference device pixels, whatever the mapping.
            em = em * MathF.Abs(_deviceScale.Y) / MathF.Abs(Full.M22);
        }

        Font font = new(typeface, em) { Synthesis = resolved.Synthesis, Kerning = false };
        float scale = em / typeface.UnitsPerEm;
        float ascent = win.Ascent * scale, descent = -win.Descent * scale;

        // A LOGFONT width other than zero stretches or narrows the characters to that average width.
        float stretch = Stretch(typeface, f, scale);

        // The glyphs and their places along and across the baseline, in logical units. A surrogate pair is one glyph, which
        // both its code units' advances move past; ETO_PDY gives each unit an advance up as well.
        ushort[] glyphs = new ushort[units];
        float[] advances = new float[units], rises = new float[units];
        int[] clusters = new int[units];
        int per = (options & EtoPdy) != 0 ? 2 : 1;
        int count = 0;
        for (int i = 0; i < units; i++)
        {
            int first = i;
            Rune rune = default;
            bool pair = glyphIndices is null && !symbol && i + 1 < units && Rune.TryCreate(text[i], text[i + 1], out rune);
            ushort glyph = glyphIndices is not null ? glyphIndices[i]
                : symbol ? MetafileFonts.SymbolGlyph(typeface, f.Face, text[i], resolved.Exact)
                : pair ? typeface.GetGlyph(rune.Value)
                : char.IsSurrogate(text[i]) ? (ushort)0 : typeface.GetGlyph(text[i]);
            float advance = 0, rise = 0;
            bool given = dx is not null && (i * per) < dx.Length;
            for (int u = i; given && u <= (pair ? i + 1 : i) && u * per < dx!.Length; u++)
            {
                advance += dx[u * per];
                rise += per == 2 && (u * per) + 1 < dx.Length ? dx[(u * per) + 1] : 0;
            }

            glyphs[count] = glyph;
            advances[count] = given ? advance : (font.GetAdvance(glyph) * stretch) + _dc.TextCharExtra;
            rises[count] = rise;
            clusters[count] = first;
            count++;
            i += pair ? 1 : 0;
        }

        Array.Resize(ref glyphs, count);
        Array.Resize(ref clusters, count);
        float total = 0;
        for (int i = 0; i < count; i++)
        {
            total += advances[i];
        }

        uint align = _dc.TextAlign;
        bool updateCp = (align & 1) != 0;
        Vector2 origin = updateCp ? _dc.Position : reference;
        float startX = (align & 6) switch
        {
            6 => -total / 2, // TA_CENTER
            2 => -total, // TA_RIGHT
            _ => 0,
        };
        float baseline = (align & 24) switch
        {
            24 => 0, // TA_BASELINE
            8 => -descent, // TA_BOTTOM
            _ => ascent, // TA_TOP
        };

        // Text space: x along the baseline, y down, in logical units from the reference point; the escapement turns it
        // counterclockwise on the page, and the text stays upright even where the mapping flips an axis.
        Matrix3x2 full = Full;
        Vector2 sx = new(full.M11, full.M12), sy = new(full.M21, full.M22);
        float flipX = full.M11 < 0 && full.M12 == 0 ? -1 : 1, flipY = full.M22 < 0 && full.M21 == 0 ? -1 : 1;
        Matrix3x2 linear = new(sx.X * flipX, sx.Y * flipX, sy.X * flipY, sy.Y * flipY, 0, 0);
        float angle = -f.Escapement / 10f * MathF.PI / 180;
        Matrix3x2 textToDevice = Matrix3x2.CreateScale(stretch, 1) * Matrix3x2.CreateRotation(angle) * linear * Matrix3x2.CreateTranslation(Vector2.Transform(origin, full) + Center);

        // Text space is narrowed by the stretch, which the transform above puts back.
        Vector2[] positions = new Vector2[count];
        float pen = startX, raised = 0;
        for (int i = 0; i < count; i++)
        {
            positions[i] = new Vector2(pen / stretch, baseline - raised);
            pen += advances[i];
            raised += rises[i];
        }

        float left = startX / stretch, width = total / stretch;

        if (updateCp)
        {
            // TA_UPDATECP moves the current position past the text, in the direction of the escapement.
            float along = (align & 6) switch { 6 => 0, 2 => -total, _ => total };
            Vector2 move = Vector2.TransformNormal(new Vector2(along, 0), Matrix3x2.CreateRotation(angle) * new Matrix3x2(flipX, 0, 0, flipY, 0, 0));
            _dc.Position = origin + move;
        }

        GlyphRun run = GlyphRun.Create(font, glyphs, positions, glyphIndices is null ? text : null, glyphIndices is null ? clusters : default);
        FontExtents extents = font.Extents;
        RectF cellRect = new(left, baseline - ascent, width, ascent + descent);
        float underThick = Math.Max(extents.UnderlineThickness, em / 20), strikeThick = Math.Max(extents.StrikeoutSize, em / 20);
        RectF underline = new(left, baseline - extents.UnderlinePosition, width, underThick);
        RectF strikeout = new(left, baseline - extents.StrikeoutPosition, width, strikeThick);
        if (_bracket is not null)
        {
            // In a path bracket the text is outlines in the path, with the cell of an opaque background before them.
            if (_textPathPoints > MaxTextPathPoints || count > 0x10000)
            {
                WarnOnce("Metafile.BadRecord", "Text in a path is too long; it is left out of the path.", key: "text-path");
                return;
            }

            if (_dc.BkMode == 2 && (options & EtoOpaque) == 0)
            {
                AddTextToBracket(Path.Rect(cellRect), textToDevice);
            }

            AddTextToBracket(run.ToPath(Vector2.Zero), textToDevice);
            if (f.Underline)
            {
                AddTextToBracket(Path.Rect(underline), textToDevice);
            }

            if (f.StrikeOut)
            {
                AddTextToBracket(Path.Rect(strikeout), textToDevice);
            }

            return;
        }

        int saved = _canvas.Save();
        try
        {
            if (rect is RectF clip && (options & EtoClipped) != 0)
            {
                _canvas.ClipRect(DeviceRectOf(clip), ClipOp.Intersect, antialias: !_aliased);
            }

            _canvas.Concat(textToDevice);
            if (_dc.BkMode == 2 && (options & EtoOpaque) == 0)
            {
                // An opaque background mode fills the text's cell behind it.
                _canvas.FillRect(cellRect, new SolidPaint(_dc.BkColor) { Antialias = !_aliased });
            }

            SolidPaint paint = new(_dc.TextColor) { Antialias = !_aliased };
            if (_options.TextAsPaths)
            {
                _canvas.FillPath(run.ToPath(Vector2.Zero), paint);
            }
            else
            {
                _canvas.DrawGlyphRun(run, Vector2.Zero, paint);
            }

            if (f.Underline)
            {
                _canvas.FillRect(underline, paint);
            }

            if (f.StrikeOut)
            {
                _canvas.FillRect(strikeout, paint);
            }
        }
        finally
        {
            _canvas.RestoreToCount(saved);
        }
    }

    /// <summary>How much wider than the face's own the characters of a font with a width are drawn, within 1/16 to 16.</summary>
    private static float Stretch(Typeface typeface, GdiFont font, float scale)
    {
        // The average character width is the xAvgCharWidth of the OS/2 table.
        if (font.Width == 0 || !typeface.TryGetTable(new FontTag("OS/2"), out ReadOnlyMemory<byte> os2) || os2.Length < 4)
        {
            return 1;
        }

        float average = BinaryPrimitives.ReadInt16BigEndian(os2.Span[2..]) * scale;
        return average > 0 ? Math.Clamp(Math.Abs((float)font.Width) / average, 1f / 16, 16) : 1;
    }
}
