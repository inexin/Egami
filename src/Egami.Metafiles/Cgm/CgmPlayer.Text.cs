using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Metafiles.Playback;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// TEXT, RESTRICTED TEXT and APPEND TEXT: a string is gathered until its final part, then laid out, aligned as one and drawn.
/// CHARACTER HEIGHT is the height of capitals; every text precision is drawn as stroke precision.
/// </summary>
internal sealed partial class CgmPlayer
{
    private PendingText? _pending;
    private (CgmPath? Of, Vector2[] Points, float[] Lengths) _measured;
    private MetafileFonts? _metafileFonts;

    /// <summary>A part of a string, with the values in force when it was given.</summary>
    private readonly record struct TextPart(
        string Text, int Font, double Expansion, double Spacing, CgmColour Colour, double? Height, int Score, bool Symbol, bool Hidden);

    /// <summary>A string not yet drawn: where it goes, how it is turned and aligned, and its parts.</summary>
    private sealed record PendingText(CgmPoint Position, CgmAttributes Placement, (double Width, double Height)? Box)
    {
        public List<TextPart> Parts { get; } = [];
    }

    private void Text()
    {
        CgmPoint position = _reader.ReadPoint();
        BeginText(position, null);
    }

    private void RestrictedText()
    {
        double width = Math.Abs(_reader.ReadVdc()), height = Math.Abs(_reader.ReadVdc());
        CgmPoint position = _reader.ReadPoint();
        BeginText(position, (width, height));
    }

    private void BeginText(CgmPoint position, (double Width, double Height)? box)
    {
        bool final = _reader.ReadEnum(["NOTFINAL", "FINAL"]) == 1;
        _pending = new PendingText(position, _a with { }, box);
        AddPart();
        if (final)
        {
            FlushText();
        }
    }

    private void AppendText()
    {
        bool final = _reader.ReadEnum(["NOTFINAL", "FINAL"]) == 1;
        if (_pending is null)
        {
            NotApplied("there is no text to append to");
            return;
        }

        AddPart();
        if (final)
        {
            FlushText();
        }
    }

    private void AddPart()
    {
        (int Type, string Tail) set = _a.CharacterSet >= 1 && _a.CharacterSet <= _characterSets.Count
            ? _characterSets[_a.CharacterSet - 1]
            : default;
        string text = DecodeText(_reader.ReadString(), set);
        bool found = (_a.Bundled & (31 << 6)) != 0 && _textBundles.ContainsKey(_a.TextBundle);
        CgmTextBundle bundle = found ? _textBundles[_a.TextBundle] : default;
        _pending!.Parts.Add(new TextPart(
            text,
            found && IsBundled(6) ? bundle.Font : _a.TextFont,
            found && IsBundled(8) ? bundle.Expansion : _a.Expansion,
            found && IsBundled(9) ? bundle.Spacing : _a.Spacing,
            found && IsBundled(10) ? bundle.Colour : _a.TextColour,
            _a.CharacterHeight,
            _a.Score,
            set.Tail is "*:",
            _veiled is not null));
    }

    /// <summary>The characters of a graphical string in its character set: UTF-8, UTF-16 or Latin-1.</summary>
    private string DecodeText(ReadOnlySpan<byte> bytes, (int Type, string Tail) set)
    {
        Encoding encoding = (set.Type == 4 ? UnicodeTail(set.Tail) : null) ?? Encoding.Latin1;
        if (UnicodeEscape(bytes, out int skip) is Encoding escaped)
        {
            bytes = bytes[skip..];
            encoding = escaped;
        }

        string text = encoding.GetString(bytes);
        if (!text.AsSpan().ContainsAny('\u001b', '\u000e', '\u000f'))
        {
            return text;
        }

        NotApplied("character set switches inside text are not applied");
        StringBuilder kept = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\u001b')
            {
                while (i + 1 < text.Length && text[i + 1] is >= ' ' and <= '/')
                {
                    i++;
                }

                i++;
            }
            else if (text[i] is not ('\u000e' or '\u000f'))
            {
                kept.Append(text[i]);
            }
        }

        return kept.ToString();
    }

    /// <summary>The family, weight and slant a font list name such as "Times-BoldItalic" asks for.</summary>
    private static (string Family, int Weight, bool Italic) ParseFontName(string name)
    {
        string family = name.Replace('_', '-').Trim();
        int weight = 400;
        bool italic = false;
        for (int at = family.LastIndexOfAny(['-', ',']); at > 0; at = family.LastIndexOfAny(['-', ',']))
        {
            string style = family[(at + 1)..].ToUpperInvariant();
            bool bold = style.StartsWith("BOLD", StringComparison.Ordinal);
            string rest = bold ? style[4..] : style;
            if (rest is "ITALIC" or "OBLIQUE")
            {
                italic = true;
            }
            else if (rest is not ("" or "ROMAN" or "REGULAR"))
            {
                break;
            }

            weight = bold ? 700 : weight;
            family = family[..at];
        }

        return (family, weight, italic);
    }

    /// <summary>A glyph of the string being laid out; positions are in points along the base and down from the baseline.</summary>
    private struct PlacedGlyph
    {
        public int Part;
        public ushort Glyph;
        public float Advance;
        public float X;
        public float Y;
    }

    /// <summary>What the parts of a string are drawn with.</summary>
    private readonly record struct PartFont(int Source, Font Font, float Stretch, float Gap, float Ascent, float Descent, float Cap)
    {
        public float Drop { get; init; }
    }

    private void FlushText()
    {
        if (_pending is not PendingText text)
        {
            return;
        }

        _pending = null;

        // A structure that is not visible may hold only some parts of a string: the others are still drawn.
        Canvas? canvas = _canvas ?? _veiled;
        if (canvas is null || text.Parts.TrueForAll(static p => p.Hidden))
        {
            return;
        }

        Canvas? held = _canvas;
        _canvas = canvas;
        try
        {
            DrawText(text);
        }
        finally
        {
            _canvas = held;
        }
    }

    private void DrawText(PendingText text)
    {

        CgmAttributes place = text.Placement;

        // The orientation: only the directions and the ratio of the lengths count.
        double extentSide = _realVdc ? 1 : 32767;
        CgmPoint given = place.Up ?? new CgmPoint(0, extentSide), along = place.Base ?? new CgmPoint(extentSide, 0);

        // A segment's transformation turns the vectors and stretches the sizes measured along them.
        CgmPoint up = _matrix.ApplyVector(given), @base = _matrix.ApplyVector(along);
        double ratio = @base.Length / up.Length;
        double tall = up.Length / given.Length, broad = @base.Length / along.Length;
        if (!(ratio > 0 && double.IsFinite(ratio)))
        {
            return;
        }

        List<PlacedGlyph> glyphs = [];
        List<PartFont> fonts = new(text.Parts.Count);
        for (int i = 0; i < text.Parts.Count; i++)
        {
            AddGlyphs(i, text.Parts[i], ratio, tall, fonts, glyphs);
        }

        if (glyphs.Count == 0)
        {
            return;
        }

        int path = place.TextPath;
        float ascent = 0, descent = 0, cap = 0, widest = 0;
        foreach (PlacedGlyph g in glyphs)
        {
            PartFont f = fonts[g.Part];
            (ascent, descent, cap) = (Math.Max(ascent, f.Ascent), Math.Max(descent, f.Descent), Math.Max(cap, f.Cap));
            widest = Math.Max(widest, g.Advance);
        }

        float x0, x1;
        if (path < 2) // right, or left: the same places taken in the other order
        {
            float pen = 0;
            x1 = 0;
            for (int n = 0; n < glyphs.Count; n++)
            {
                int i = path == 0 ? n : glyphs.Count - 1 - n;
                PlacedGlyph g = glyphs[i];
                g.X = pen;
                glyphs[i] = g;
                x1 = pen + g.Advance;
                pen = x1 + fonts[g.Part].Gap;
            }

            x0 = 0;
        }
        else // up or down: the bodies centred on a line
        {
            float y = 0;
            for (int i = 0; i < glyphs.Count; i++)
            {
                PlacedGlyph g = glyphs[i];
                PartFont f = fonts[g.Part];
                g.X = -g.Advance / 2;
                g.Y = y;
                glyphs[i] = g;
                float step = ascent + descent + f.Drop;
                y += path == 2 ? -step : step;
            }

            (x0, x1) = (-widest / 2, widest / 2);
        }

        float yTop = float.MaxValue, yBottom = float.MinValue;
        foreach (PlacedGlyph g in glyphs)
        {
            (yTop, yBottom) = (Math.Min(yTop, g.Y), Math.Max(yBottom, g.Y));
        }

        float top = yTop - ascent, capLine = yTop - cap, bottom = yBottom + descent;

        float fitX = 1, fitY = 1;
        if (text.Box is (double boxWidth, double boxHeight))
        {
            // Bounded as coordinates are, so that the factors and places below stay finite.
            float width = (float)Math.Min(boxWidth * broad * _scale, 1e7), height = (float)Math.Min(boxHeight * tall * _scale, 1e7);
            float wide = x1 - x0, all = bottom - top, caps = yBottom - capLine;
            float Ratio(float to, float from) => from > 0 ? Math.Min(to / from, 1e9f) : 1;
            switch (place.RestrictedTextType)
            {
                case 2: // boxed, baseline to capline
                    (fitX, fitY) = (Ratio(width, wide), Ratio(height, caps));
                    break;
                case 3: // boxed, bottom to top
                    (fitX, fitY) = (Ratio(width, wide), Ratio(height, all));
                    break;
                case 4: // isotropic, by capitals
                    fitX = fitY = Math.Min(Ratio(width, wide), Ratio(height, caps));
                    break;
                case 5: // isotropic, by the whole body
                    fitX = fitY = Math.Min(Ratio(width, wide), Ratio(height, all));
                    break;
                case 6 when path < 2 && glyphs.Count > 1: // justified: the gaps take up the difference
                    float extra = (width - wide) / (glyphs.Count - 1);
                    for (int n = 0; n < glyphs.Count; n++)
                    {
                        int i = path == 0 ? n : glyphs.Count - 1 - n;
                        PlacedGlyph g = glyphs[i];
                        g.X += n * extra;
                        glyphs[i] = g;
                    }

                    x1 = x0 + width;
                    break;
                default: // basic: shrunk to stay inside
                    (fitX, fitY) = (Math.Min(1, Ratio(width, wide)), Math.Min(1, Ratio(height, all)));
                    break;
            }
        }

        // The alignment point of the whole string.
        float alignX = place.AlignH switch
        {
            1 => x0,
            2 => (x0 + x1) / 2,
            3 => x1,
            4 => x0 + ((float)place.ContinuousH * (x1 - x0)),
            _ => path switch { 0 => x0, 1 => x1, _ => (x0 + x1) / 2 },
        };
        float alignY = place.AlignV switch
        {
            1 => top,
            2 => capLine,
            3 => (capLine + yBottom) / 2,
            4 => yBottom,
            5 => bottom,
            6 => bottom + ((float)place.ContinuousV * (top - bottom)),
            _ => path == 3 ? top : yBottom,
        };

        Vector2 alongBase = Direction(@base), alongDown = -Direction(up);
        if (place.TextPathMode != 0 && _textPath is { IsEmpty: false } curve)
        {
            if (path < 2)
            {
                float fraction = place.AlignH switch
                {
                    1 => 0,
                    2 => 0.5f,
                    3 => 1,
                    4 => (float)place.ContinuousH,
                    _ => path,
                };
                EnsureClip();
                DrawAlongPath(text, fonts, glyphs, curve, new PathPlacement(
                    fraction, alignX, alignY, fitX, fitY, alongBase, alongDown, Turn: place.TextPathMode == 2));
                return;
            }

            NotApplied("up or down text is not placed along a path");
        }

        Vector2 origin = Map(text.Position);
        Matrix3x2 toFrame = Matrix3x2.CreateTranslation(-alignX, -alignY)
            * new Matrix3x2(alongBase.X * fitX, alongBase.Y * fitX, alongDown.X * fitY, alongDown.Y * fitY, origin.X, origin.Y);
        if (!float.IsFinite(toFrame.M11 + toFrame.M12 + toFrame.M21 + toFrame.M22 + toFrame.M31 + toFrame.M32))
        {
            return;
        }

        EnsureClip();
        int saved = _canvas!.Save();
        try
        {
            _canvas.Concat(toFrame);
            if (!_a.Transparent)
            {
                _canvas.FillRect(new RectF(x0, top, x1 - x0, bottom - top), Paint(_a.Auxiliary));
            }

            DrawParts(text, fonts, glyphs, path < 2);
        }
        finally
        {
            _canvas.RestoreToCount(saved);
        }

        Vector2 Direction(CgmPoint v)
        {
            double length = v.Length;
            return new Vector2((float)(v.X / length * _signX), (float)(-v.Y / length * _signY));
        }
    }

    private void AddGlyphs(int source, TextPart part, double ratio, double tall, List<PartFont> fonts, List<PlacedGlyph> glyphs)
    {
        string name = part.Font >= 1 && part.Font <= _fonts.Count ? _fonts[part.Font - 1] : "Helvetica";
        (string family, int weight, bool italic) = ParseFontName(name);
        bool symbol = part.Symbol || family.Equals("Symbol", StringComparison.OrdinalIgnoreCase);
        _metafileFonts ??= new MetafileFonts(_options!, _report, advances: "");
        MetafileFonts.Resolved? resolved = _metafileFonts.Resolve(symbol ? "Symbol" : family, weight, italic);

        // The default height is a hundredth of the default VDC extent's longer side.
        float capHeight = (float)Math.Clamp((part.Height ?? ((_realVdc ? 1 : 32767) / 100.0)) * tall * _scale, 0, 1e6);
        float expansion = (float)Math.Clamp(Math.Abs(part.Expansion), 1e-3, 1e3);
        float stretch = (float)Math.Clamp(expansion * ratio, 1e-4, 1e4);
        float gap = (float)Math.Clamp(part.Spacing, -100, 100) * capHeight * (stretch / expansion);
        if (resolved is null || capHeight <= 0)
        {
            return;
        }

        Typeface typeface = resolved.Typeface;
        float capRatio = new Font(typeface, 1000).Extents.CapHeight / 1000;
        capRatio = capRatio > 0.1f ? capRatio : 0.7f;
        Font font = new(typeface, capHeight / capRatio) { Synthesis = resolved.Synthesis, Kerning = false };
        FontExtents extents = font.Extents;
        int index = fonts.Count;
        // The spacing is a fraction of the character height: along the base it widens with the characters, down it does not.
        float drop = (float)Math.Clamp(part.Spacing, -100, 100) * capHeight;
        fonts.Add(new PartFont(source, font, stretch, gap, extents.Ascent, -extents.Descent, capHeight) { Drop = drop });
        foreach (Rune rune in part.Text.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                continue;
            }

            ushort glyph = symbol && rune.Value < 0x100
                ? MetafileFonts.SymbolGlyph(typeface, "Symbol", (char)rune.Value, resolved.Exact)
                : typeface.GetGlyph(rune.Value);
            (int at, Font used) = (index, font);
            if (glyph == 0 && !symbol && _metafileFonts.Fallback(rune, typeface.Style) is Typeface other)
            {
                // Another face has the character, at the same size: a run of its own.
                used = new Font(other, font.Size) { Kerning = false };
                glyph = other.GetGlyph(rune.Value);
                if (fonts[^1].Font.Typeface != other)
                {
                    fonts.Add(fonts[index] with { Font = used });
                }

                at = fonts.Count - 1;
            }

            glyphs.Add(new PlacedGlyph { Part = at, Glyph = glyph, Advance = used.GetAdvance(glyph) * stretch });
        }
    }

    /// <summary>How the glyphs of a string stand on a compound text path.</summary>
    private readonly record struct PathPlacement(
        float Fraction, float AlignX, float AlignY, float FitX, float FitY, Vector2 Base, Vector2 Down, bool Turn);

    /// <summary>
    /// Text along a compound text path (ISO/IEC 8632-1 6.7.8): each character's alignment point stands on the path, as far
    /// along it as it stands along the straight string; past an end the path goes on along its tangent. Axis-tangential text
    /// is turned with the path. The TEXT position takes no part.
    /// </summary>
    private void DrawAlongPath(PendingText text, List<PartFont> fonts, List<PlacedGlyph> glyphs, CgmPath curve, in PathPlacement at)
    {
        (Vector2[] points, float[] lengths) = Measure(curve);
        float total = lengths.Length > 0 ? lengths[^1] : 0;
        if (!(total > 0 && float.IsFinite(total)))
        {
            NotApplied("a text path of no length places no text");
            return;
        }

        ushort[] one = new ushort[1];
        Vector2[] zero = new Vector2[1];
        foreach (PlacedGlyph g in glyphs)
        {
            (int from, Font font, float stretch, _, _, _, _) = fonts[g.Part];
            if (text.Parts[from].Hidden)
            {
                continue;
            }

            float anchor = at.Fraction * g.Advance;
            float s = (at.Fraction * total) + ((g.X + anchor - at.AlignX) * at.FitX);
            int segment = Array.BinarySearch(lengths, s);
            segment = Math.Clamp(segment < 0 ? ~segment : segment, 1, points.Length - 1);
            float run = Vector2.Distance(points[segment - 1], points[segment]);
            Vector2 tangent = run > 0 ? (points[segment] - points[segment - 1]) / run : Vector2.UnitX;
            Vector2 place = points[segment - 1] + (tangent * (s - lengths[segment - 1]));
            (Vector2 right, Vector2 down) = (at.Base, at.Down);
            if (at.Turn)
            {
                // Turned by the angle from the positive x direction of the VDC to the path's tangent.
                float cos = tangent.X * (float)_signX, sin = tangent.Y * (float)_signX;
                (right, down) = (Rotate(right, cos, sin), Rotate(down, cos, sin));
            }

            int saved = _canvas!.Save();
            _canvas.Concat(Matrix3x2.CreateTranslation(-anchor, -at.AlignY) * new Matrix3x2(
                right.X * at.FitX, right.Y * at.FitX, down.X * at.FitY, down.Y * at.FitY, place.X, place.Y));
            _canvas.Concat(Matrix3x2.CreateScale(stretch, 1));
            one[0] = g.Glyph;
            GlyphRun glyph = GlyphRun.Create(font, one, zero, null, null);
            SolidPaint paint = Paint(text.Parts[from].Colour);
            if (_options!.TextAsPaths)
            {
                _canvas.FillPath(glyph.ToPath(Vector2.Zero), paint);
            }
            else
            {
                _canvas.DrawGlyphRun(glyph, Vector2.Zero, paint);
            }

            _canvas.RestoreToCount(saved);
        }

        static Vector2 Rotate(Vector2 v, float cos, float sin) => new((v.X * cos) - (v.Y * sin), (v.X * sin) + (v.Y * cos));
    }

    /// <summary>
    /// The path as points that stand apart, and the length up to each. Kept for the last path, which many strings may follow.
    /// </summary>
    private (Vector2[] Points, float[] Lengths) Measure(CgmPath curve)
    {
        if (_measured.Of != curve)
        {
            List<Vector2> flat = [];
            curve.Flatten(flat);
            List<Vector2> points = [];
            List<float> lengths = [];
            foreach (Vector2 point in flat)
            {
                float so = points.Count == 0 ? 0 : lengths[^1] + Vector2.Distance(points[^1], point);
                if (points.Count == 0 || so > lengths[^1])
                {
                    points.Add(point);
                    lengths.Add(so);
                }
            }

            _measured = (curve, [.. points], [.. lengths]);
        }

        return (_measured.Points, _measured.Lengths);
    }

    private void DrawParts(PendingText text, List<PartFont> fonts, List<PlacedGlyph> glyphs, bool horizontal)
    {
        for (int start = 0, end; start < glyphs.Count; start = end)
        {
            int part = glyphs[start].Part;
            end = start + 1;
            while (end < glyphs.Count && glyphs[end].Part == part)
            {
                end++;
            }

            (int from, Font font, float stretch, _, float ascent, _, _) = fonts[part];
            if (text.Parts[from].Hidden)
            {
                continue;
            }

            ushort[] ids = new ushort[end - start];
            Vector2[] positions = new Vector2[end - start];
            float left = float.MaxValue, right = float.MinValue;
            for (int i = start; i < end; i++)
            {
                PlacedGlyph g = glyphs[i];
                ids[i - start] = g.Glyph;
                positions[i - start] = new Vector2(g.X / stretch, g.Y);
                (left, right) = (Math.Min(left, g.X), Math.Max(right, g.X + g.Advance));
            }

            // The text goes along where there is a glyph to each of its characters, so exports keep it.
            string source = text.Parts[from].Text;
            int[]? clusters = null;
            if (source.Length == ids.Length)
            {
                clusters = new int[ids.Length];
                for (int i = 0; i < ids.Length; i++)
                {
                    clusters[i] = i;
                }
            }

            SolidPaint paint = Paint(text.Parts[from].Colour);
            GlyphRun run = GlyphRun.Create(font, ids, positions, clusters is null ? null : source, clusters);
            int saved = _canvas!.Save();
            _canvas.Concat(Matrix3x2.CreateScale(stretch, 1));
            if (_options!.TextAsPaths)
            {
                _canvas.FillPath(run.ToPath(Vector2.Zero), paint);
            }
            else
            {
                _canvas.DrawGlyphRun(run, Vector2.Zero, paint);
            }

            _canvas.RestoreToCount(saved);

            int score = text.Parts[from].Score;
            if (score != 0 && horizontal)
            {
                FontExtents extents = font.Extents;
                float thick = Math.Max(extents.UnderlineThickness, font.Size / 20);
                if ((score & (1 << 1)) != 0)
                {
                    _canvas.FillRect(new RectF(left, -extents.UnderlinePosition, right - left, thick), paint);
                }

                if ((score & (1 << 2)) != 0)
                {
                    _canvas.FillRect(new RectF(left, -ascent, right - left, thick), paint);
                }

                if ((score & (1 << 3)) != 0)
                {
                    _canvas.FillRect(new RectF(left, -extents.StrikeoutPosition, right - left, thick), paint);
                }
            }
        }
    }
}
