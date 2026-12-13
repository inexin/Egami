using Egami.Pixels;

namespace Egami.Fonts.TeX;

/// <summary>The file format of a <see cref="TexBitmapFont"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
/// </example>
public enum TexBitmapFontFormat
{
    /// <summary>A packed font (<c>PK</c>), what drivers usually read.</summary>
    Pk,

    /// <summary>A generic font (<c>GF</c>), what METAFONT writes.</summary>
    Gf,
}

/// <summary>A note METAFONT, or another program, left in a bitmap font: a <c>special</c> or a <c>numspecial</c>.</summary>
/// <param name="Text">The bytes of a <c>special</c>; empty for a number.</param>
/// <param name="Number">The value of a <c>numspecial</c>, a number multiplied by 65,536; otherwise <see langword="null"/>.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
/// </example>
public readonly record struct TexFontSpecial(ReadOnlyMemory<byte> Text, int? Number);

/// <summary>One character of a <see cref="TexBitmapFont"/>.</summary>
/// <remarks>
/// <para>
/// The <em>reference pixel</em> is the pixel just above the baseline whose left edge is where TeX puts the character. The
/// mask's left column is <see cref="XOffset"/> pixels left of it, and its top row <see cref="YOffset"/> pixels above it. So
/// with the origin on the baseline at the character's position and y growing down, the mask's top-left corner is at
/// (<c>-XOffset</c>, <c>-YOffset - 1</c>).
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
/// </example>
public sealed class TexBitmapGlyph
{
    private readonly TexBitmapFont _font;

    internal TexBitmapGlyph(TexBitmapFont font) => _font = font;

    /// <summary>Gets the character code.</summary>
    public int Code { get; internal init; }

    /// <summary>Gets the advance width relative to the design size, as the font's TFM file has it.</summary>
    public TexFixWord Width { get; internal set; }

    /// <summary>Gets how many pixels to move right after the character.</summary>
    public double EscapementX { get; internal set; }

    /// <summary>Gets how many pixels to move up after the character; zero for TeX's fonts.</summary>
    public double EscapementY { get; internal set; }

    /// <summary>Gets the mask's width in pixels; zero for a blank character.</summary>
    public int MaskWidth { get; internal init; }

    /// <summary>Gets the mask's height in pixels; zero for a blank character.</summary>
    public int MaskHeight { get; internal init; }

    /// <summary>Gets how many pixels the reference pixel is right of the mask's left column.</summary>
    public int XOffset { get; internal init; }

    /// <summary>Gets how many pixels the reference pixel is below the mask's top row.</summary>
    public int YOffset { get; internal init; }

    // Where the character's raster is in the file, and how to read it.
    internal int DataStart { get; init; }

    internal int DataLength { get; init; }

    // PK: the flag byte.
    internal int Flag { get; init; }

    // GF: the mask's left column and top row, counted from the boc's min_m and max_n.
    internal long Column { get; init; }

    internal long Row { get; init; }

    /// <summary>Draws the character's pixels.</summary>
    /// <param name="context">The context to allocate from, or <see langword="null"/> for the one the font was loaded with.</param>
    /// <returns>
    /// A new mask, 255 where there is ink and 0 elsewhere, which the caller must dispose; <see langword="null"/> for a blank
    /// character.
    /// </returns>
    /// <exception cref="LimitExceededException">
    /// The mask is larger than the context's <see cref="SafetyLimits.MaxWidth"/>, <see cref="SafetyLimits.MaxHeight"/> or
    /// <see cref="SafetyLimits.MaxPixels"/>.
    /// </exception>
    public Raster<Gray8>? CreateMask(EgamiContext? context = null) => _font.CreateMask(this, context);
}
