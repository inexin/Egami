using System.Diagnostics.CodeAnalysis;

namespace Egami.Fonts.TeX;

/// <summary>Where the OpenType typeface of a <see cref="TexFont"/> does not do all that the TeX font does.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-typeface"/>
/// </example>
[Flags]
public enum TexTypefaceLimits
{
    /// <summary>The typeface has the same glyph widths, ligatures and kerns.</summary>
    None = 0,

    /// <summary>A ligature that keeps one of its characters goes on differently in OpenType than at TeX's cursor.</summary>
    CursorLigatures = 1,

    /// <summary>The font has a ligature and kern program for the start of a word, which OpenType cannot express.</summary>
    LeftBoundary = 2,

    /// <summary>The font ligates or kerns against the end of a word, which OpenType cannot express.</summary>
    RightBoundary = 4,

    /// <summary>Some character with metrics has no outline or bitmap, or only part of one.</summary>
    MissingGlyphs = 8,

    /// <summary>A bitmap font's size or a glyph's is past what an EBDT strike holds; the outlines still have the pixels.</summary>
    NoBitmapStrike = 16,
}

/// <summary>Where a <see cref="TexFont"/>'s shapes come from.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
/// </example>
public enum TexFontKind
{
    /// <summary>Only the metrics were found.</summary>
    MetricsOnly,

    /// <summary>An outline font the map names: <see cref="TexFont.Typeface"/>.</summary>
    Outline,

    /// <summary>A virtual font, made of other fonts: <see cref="TexFont.VirtualFont"/>.</summary>
    Virtual,

    /// <summary>A PK or GF bitmap font: <see cref="TexFont.BitmapFont"/>.</summary>
    Bitmap,
}

/// <summary>A font as TeX knows it: metrics by TFM name, with shapes from a <see cref="TexFontLibrary"/>. Immutable.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
/// </example>
public sealed class TexFont
{
    private readonly TexFontLibrary _library;
    private Tuple<Typeface, TexTypefaceLimits>? _built;

    internal TexFont(TexFontLibrary library, string name, TexFontMetrics metrics, double size, int resolution)
    {
        _library = library;
        Name = name;
        Metrics = metrics;
        Size = size;
        Resolution = resolution;
    }

    /// <summary>Gets the TFM name.</summary>
    public string Name { get; }

    /// <summary>Gets the metrics. Their dimensions are relative to the design size; multiply by <see cref="Size"/> for this
    /// font's.</summary>
    public TexFontMetrics Metrics { get; }

    /// <summary>Gets the size the font is used at, in TeX points.</summary>
    public double Size { get; }

    /// <summary>Gets the output resolution the font was asked for, in dots per inch.</summary>
    public int Resolution { get; }

    /// <summary>Gets where the shapes come from.</summary>
    public TexFontKind Kind { get; internal set; }

    /// <summary>Gets the outline, virtual or bitmap font's file, or <see langword="null"/>.</summary>
    public string? Path { get; internal set; }

    /// <summary>Gets the font map's line for the name, or <see langword="null"/>.</summary>
    public TexFontMapEntry? MapEntry { get; internal set; }

    /// <summary>Gets the outline font, or <see langword="null"/>. <see cref="TexFontMapEntry.Slant"/> and
    /// <see cref="TexFontMapEntry.Extend"/> of <see cref="MapEntry"/> apply when its glyphs are drawn.</summary>
    public Typeface? Typeface { get; internal set; }

    /// <summary>Gets the encoding that names the outline font's glyphs by code, or <see langword="null"/> for the font's own.</summary>
    public TexEncoding? Encoding { get; internal set; }

    /// <summary>Gets the virtual font, or <see langword="null"/>.</summary>
    public VirtualFont? VirtualFont { get; internal set; }

    /// <summary>Gets the bitmap font, or <see langword="null"/>.</summary>
    public TexBitmapFont? BitmapFont { get; internal set; }

    /// <summary>Gets the resolution of <see cref="BitmapFont"/>'s file, in dots per inch, or 0.</summary>
    public int BitmapResolution { get; internal set; }

    /// <summary>
    /// Makes an OpenType font of this TeX font, for text layout, drawing, subsetting and embedding: CFF outlines of its glyphs
    /// (from its Type 1, TrueType or OpenType outlines, its virtual characters put together, or its bitmaps' pixels) with the
    /// TFM file's widths, its ligatures as GSUB and its kerns as GPOS. A bitmap font also has an EBLC and EBDT strike. The font
    /// is made once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A character is reached by what its glyph name says (Adobe Glyph List), and every code also at U+F000 plus the code. The
    /// space is TeX's interword space. A unit is 1/4000 of the size, so a width is off by less than 1/8000 of it.
    /// </para>
    /// <para>
    /// <see cref="TexFontMetrics.Shape"/> stays the exact way to set TeX text; <see cref="TypefaceLimits"/> says where the
    /// typeface differs.
    /// </para>
    /// </remarks>
    /// <returns>The typeface.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> is <see cref="TexFontKind.MetricsOnly"/>.</exception>
    /// <exception cref="LimitExceededException">A bitmap glyph is larger than the context's <see cref="SafetyLimits.MaxWidth"/>,
    /// <see cref="SafetyLimits.MaxHeight"/> or <see cref="SafetyLimits.MaxPixels"/>, or the glyphs of a bitmap font together have
    /// more pixels than <see cref="SafetyLimits.MaxPixels"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-typeface"/>
    /// </example>
    public Typeface ToTypeface() => Build(0, new TexBuildState());

    /// <summary>Gets where the typeface <see cref="ToTypeface"/> makes differs from the TeX font, making it if needed.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> is <see cref="TexFontKind.MetricsOnly"/>.</exception>
    /// <exception cref="LimitExceededException">A bitmap glyph is larger than the context's <see cref="SafetyLimits.MaxWidth"/>,
    /// <see cref="SafetyLimits.MaxHeight"/> or <see cref="SafetyLimits.MaxPixels"/>, or the glyphs of a bitmap font together have
    /// more pixels than <see cref="SafetyLimits.MaxPixels"/>.</exception>
    public TexTypefaceLimits TypefaceLimits
    {
        get
        {
            Build(0, new TexBuildState());
            return BuiltLimits;
        }
    }

    internal TexFontLibrary Library => _library;

    internal TexTypefaceLimits BuiltLimits => _built?.Item2 ?? TexTypefaceLimits.None;

    // depth counts the virtual fonts above this one, so a font that uses itself ends.
    internal bool IsBuilt => Volatile.Read(ref _built) is not null;

    internal Typeface Build(int depth, TexBuildState state)
    {
        if (Volatile.Read(ref _built) is not { } built)
        {
            (Typeface face, TexTypefaceLimits limits) = TexTypefaceBuilder.Build(this, depth, state);
            var made = Tuple.Create(face, limits);
            built = Interlocked.CompareExchange(ref _built, made, null) ?? made;
        }

        return built.Item1;
    }

    /// <summary>Gets the outline font's glyph for a character code.</summary>
    /// <param name="code">The code, 0 to 255 (more for a font with a larger character map).</param>
    /// <param name="glyph">The glyph, or 0.</param>
    /// <returns>Whether <see cref="Typeface"/> has a glyph for the code.</returns>
    public bool TryGetGlyph(int code, out ushort glyph)
    {
        glyph = 0;
        if (Typeface is not Typeface face || code < 0)
        {
            return false;
        }

        if (Encoding is TexEncoding encoding)
        {
            return code < 256 && encoding.Glyphs[code] != ".notdef" && face.TryGetGlyphByName(encoding.Glyphs[code], out glyph);
        }

        glyph = face.BuiltInEncoding is CharacterMap map ? map.GetGlyph(code) : face.GetGlyph(code);
        return glyph != 0;
    }

    /// <summary>Gets one of the fonts a virtual font is made of, at its size within this one.</summary>
    /// <param name="number">The number the virtual font's packets name it by.</param>
    /// <param name="font">The font, or <see langword="null"/>.</param>
    /// <returns>Whether this is a virtual font that declares the number and the library has the font's metrics.</returns>
    /// <exception cref="CorruptDataException">A file of the font is damaged beyond repair.</exception>
    public bool TryGetLocalFont(int number, [NotNullWhen(true)] out TexFont? font)
    {
        font = null;
        if (VirtualFont is null)
        {
            return false;
        }

        foreach (VirtualFontReference local in VirtualFont.Fonts)
        {
            if (local.Number == number)
            {
                // The local font's scale is relative to this font's size.
                double size = local.Scale.Value * Size;
                return size > 0 && size < 1 << 20 && _library.TryGetFont(local.Name, out font, size, Resolution);
            }
        }

        return false;
    }
}
