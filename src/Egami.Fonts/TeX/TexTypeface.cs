using Egami.Fonts.Color;
using Egami.Fonts.Parsing;
using Egami.Fonts.Subsetting;

namespace Egami.Fonts.TeX;

// Builds an OpenType font (CFF outlines) of one TeX font: a glyph for each code the TFM file has, with its width, the glyph's
// outline or bitmap, a cmap from the glyph names, and the ligature and kern program as GSUB and GPOS.
internal sealed partial class TexTypefaceBuilder
{
    // Fine enough that a width is off by less than 1/8000 em, and coordinates of 8 em still fit a charstring.
    private const int UnitsPerEm = 4000;

    // Where every code has a character of its own, whatever its name: U+F000 to U+F0FF.
    private const int CodeArea = 0xF000;

    // How deep virtual fonts may use virtual fonts.
    private const int MaxDepth = 4;

    // Outline segments all virtual characters together may draw: a small packet can repeat a large glyph without end.
    private const int MaxSegments = 1 << 21;

    // Local fonts one typeface may have built for it: each size of a local font is a font of its own.
    private const int MaxBuiltFonts = 512;

    private int _segments;
    private readonly TexBuildState _state;

    private readonly TexFont _font;
    private readonly TexFontMetrics _metrics;
    private readonly int _depth;
    private readonly List<Glyph> _glyphs = [];
    private readonly int[] _codeGlyphs = new int[256];
    private TexTypefaceLimits _limits;

    private TexTypefaceBuilder(TexFont font, int depth, TexBuildState state)
    {
        _state = state;
        _font = font;
        _metrics = font.Metrics;
        _depth = depth;
    }

    public static (Typeface Face, TexTypefaceLimits Limits) Build(TexFont font, int depth, TexBuildState state)
    {
        if (font.Kind == TexFontKind.MetricsOnly)
        {
            throw new InvalidOperationException($"The TeX font {font.Name} has metrics only: no outline, virtual or bitmap font was found.");
        }

        var builder = new TexTypefaceBuilder(font, depth, state);
        bool virtualFont = font.Kind == TexFontKind.Virtual && state.Using.Add(font.Name);
        try
        {
            builder.AddGlyphs();
        }
        finally
        {
            if (virtualFont)
            {
                state.Using.Remove(font.Name);
            }
        }

        var tables = new SortedDictionary<uint, byte[]>();
        builder.AddLayout(tables);
        byte[] data = builder.Write(tables);
        return (Typeface.FromMemory(data, 0, font.Library.LoadOptions), builder._limits);
    }

    private void AddGlyphs()
    {
        int missing = Units(_metrics.Quad.Raw / 2);
        _glyphs.Add(new Glyph(-1, ".notdef", missing, CffEncoding.CharString(new OutlineRecorder(), missing), GlyphExtents.Empty) { RightCode = -1 });
        var names = new HashSet<string>(StringComparer.Ordinal) { ".notdef" };

        // The names for characters the drawing source has none for: a bitmap's map encoding, or the coding scheme's.
        TexEncoding? scheme = _font.Library.CodingSchemeEncoding(_metrics.CodingScheme);
        if (_font.Kind == TexFontKind.Bitmap && _font.MapEntry?.EncodingFile is string file)
        {
            scheme = _font.Library.FindEncoding(file) ?? scheme;
        }

        var outline = new OutlineRecorder();
        for (int code = 0; code < 256; code++)
        {
            if (!_metrics.TryGetCharacter((byte)code, out TexCharacterMetrics character))
            {
                continue;
            }

            outline.Clear();
            (string? name, EmbeddedBitmap? bitmap) = Draw(code, outline);
            name ??= scheme?.Glyphs[code] is string listed && listed != ".notdef" ? listed : $"c{code:X2}";
            if (!names.Add(name))
            {
                // What follows a period says nothing about the character.
                name = $"{name}.c{code:X2}";
                names.Add(name);
            }

            int advance = Units(character.Width.Raw);
            _codeGlyphs[code] = _glyphs.Count;
            _glyphs.Add(new Glyph(code, name, advance, CffEncoding.CharString(outline, advance), outline.ComputeBounds()) { Bitmap = bitmap, RightCode = code });
        }
    }

    // Draws a code's glyph into the recorder, in this font's units, and gives the name the drawing source has for it.
    private (string? Name, EmbeddedBitmap? Bitmap) Draw(int code, OutlineRecorder outline)
    {
        switch (_font.Kind)
        {
            case TexFontKind.Outline:
                if (!_font.TryGetGlyph(code, out ushort glyph))
                {
                    _limits |= TexTypefaceLimits.MissingGlyphs;
                    return (null, null);
                }

                Typeface face = _font.Typeface!;
                float scale = (float)UnitsPerEm / face.UnitsPerEm;
                face.GetGlyphOutline(glyph, outline);
                outline.Finish();

                // The map's ExtendFont widens first, then SlantFont leans.
                outline.Transform((float)(_font.MapEntry?.Extend ?? 1) * scale, 0, (float)(_font.MapEntry?.Slant ?? 0) * scale, scale, 0, 0);
                return (face.GetGlyphName(glyph), null);

            case TexFontKind.Virtual:
                return (DrawVirtual(code, outline), null);

            default:
                return (null, DrawBitmap(code, outline));
        }
    }

    // Draws what a virtual character's packet typesets (tex.web, sections 585 to 590), and names it when that is one character.
    private string? DrawVirtual(int code, OutlineRecorder outline)
    {
        VirtualFont virtualFont = _font.VirtualFont!;
        if (!virtualFont.TryGetCharacter(code, out VirtualCharacter character))
        {
            _limits |= TexTypefaceLimits.MissingGlyphs;
            return null;
        }

        int number = virtualFont.Fonts.Count > 0 ? virtualFont.Fonts[0].Number : 0;
        (long H, long V, long W, long X, long Y, long Z) at = default;
        var stack = new Stack<(long H, long V, long W, long X, long Y, long Z)>();
        var part = new OutlineRecorder();
        string? name = null;
        int drawn = 0;
        var reader = new DviCommandReader(character.Packet.Span);
        while (reader.TryRead(out DviCommand command))
        {
            if (_segments + outline.Verbs.Length > MaxSegments)
            {
                _limits |= TexTypefaceLimits.MissingGlyphs;
                break;
            }

            switch (command.Kind)
            {
                case DviCommandKind.SetCharacter or DviCommandKind.PutCharacter:
                    long width = DrawLocal(number, command.Value, at.H, at.V, part, outline, out string? local);
                    name = drawn++ == 0 && at.H == 0 && at.V == 0 ? local : null;
                    at.H += command.Kind == DviCommandKind.SetCharacter ? width : 0;
                    break;
                case DviCommandKind.SetRule or DviCommandKind.PutRule:
                    if (command.Height > 0 && command.Width > 0)
                    {
                        Rectangle(outline, Fix(at.H), Fix(-at.V), Fix(at.H + command.Width), Fix(command.Height - at.V));
                        drawn++;
                        name = null;
                    }

                    at.H += command.Kind == DviCommandKind.SetRule ? command.Width : 0;
                    break;
                case DviCommandKind.Push when stack.Count < 100:
                    stack.Push(at);
                    break;
                case DviCommandKind.Pop when stack.Count > 0:
                    at = stack.Pop();
                    break;
                case DviCommandKind.Right:
                    at.H += command.Value;
                    break;
                case DviCommandKind.MoveW:
                    at.W = command.HasDistance ? command.Value : at.W;
                    at.H += at.W;
                    break;
                case DviCommandKind.MoveX:
                    at.X = command.HasDistance ? command.Value : at.X;
                    at.H += at.X;
                    break;
                case DviCommandKind.Down:
                    at.V += command.Value;
                    break;
                case DviCommandKind.MoveY:
                    at.Y = command.HasDistance ? command.Value : at.Y;
                    at.V += at.Y;
                    break;
                case DviCommandKind.MoveZ:
                    at.Z = command.HasDistance ? command.Value : at.Z;
                    at.V += at.Z;
                    break;
                case DviCommandKind.SelectFont:
                    number = command.Value;
                    break;
            }
        }

        _segments += outline.Verbs.Length;
        return drawn == 1 ? name : null;

        static float Fix(long value) => (float)(value * (double)UnitsPerEm / (1 << 20));
    }

    // One character of a local font at (h, v); returns its width in this font's fix_word units.
    private long DrawLocal(int number, int code, long h, long v, OutlineRecorder part, OutlineRecorder outline, out string? name)
    {
        name = null;
        VirtualFontReference? reference = _font.VirtualFont!.Fonts.FirstOrDefault(f => f.Number == number);
        if (reference is null || !_font.TryGetLocalFont(number, out TexFont? local) || code is < 0 or > 255 ||
            !local.Metrics.TryGetCharacter((byte)code, out TexCharacterMetrics character))
        {
            _limits |= TexTypefaceLimits.MissingGlyphs;
            return 0;
        }

        long scale = reference.Scale.Raw;
        long width = (character.Width.Raw * scale) >> 20;
        // A virtual font that uses itself, at this size or another, never ends.
        if (local.Kind == TexFontKind.MetricsOnly || _depth >= MaxDepth ||
            (local.Kind == TexFontKind.Virtual && _state.Using.Contains(local.Name)) ||
            (!local.IsBuilt && _state.Fonts >= MaxBuiltFonts))
        {
            _limits |= TexTypefaceLimits.MissingGlyphs;
            return width;
        }

        _state.Fonts += local.IsBuilt ? 0 : 1;
        Typeface face = local.Build(_depth + 1, _state);
        _limits |= local.BuiltLimits & TexTypefaceLimits.MissingGlyphs;
        ushort glyph = face.GetGlyph(CodeArea + code);
        part.Clear();
        face.GetGlyphOutline(glyph, part);
        part.Finish();
        float size = (float)(scale / (double)(1 << 20));
        part.Transform(size, 0, 0, size, (float)(h * (double)UnitsPerEm / (1 << 20)), (float)(-v * (double)UnitsPerEm / (1 << 20)));
        outline.Append(part.Verbs, part.Coordinates);
        name = face.GetGlyphName(glyph);
        return width;
    }

    private static void Rectangle(OutlineRecorder outline, float left, float bottom, float right, float top)
    {
        outline.MoveTo(left, bottom);
        outline.LineTo(right, bottom);
        outline.LineTo(right, top);
        outline.LineTo(left, top);
        outline.Close();
    }

    // A fix_word in design-size units as font units.
    private static int Units(int fix) => (int)Math.Clamp(Math.Round(fix * (double)UnitsPerEm / (1 << 20)), short.MinValue, ushort.MaxValue);

    private static uint Tag(string tag) => new FontTag(tag).Value;

    private sealed record Glyph(int Code, string Name, int Advance, byte[] CharString, GlyphExtents Bounds)
    {
        // The code a kern before this glyph goes by: of a ligature, its first part's, as TeX kerns before it ligates.
        public int RightCode { get; init; }

        public EmbeddedBitmap? Bitmap { get; init; }
    }
}

/// <summary>What one typeface's virtual fonts share: the fonts in use above, and how many have been built.</summary>
internal sealed class TexBuildState
{
    public HashSet<string> Using { get; } = new(StringComparer.Ordinal);

    public int Fonts { get; set; }
}
