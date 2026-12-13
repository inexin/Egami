namespace Egami.Fonts.TeX;

/// <summary>Which fonts TeX treats specially, told by the start of the coding scheme.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public enum TexFontType
{
    /// <summary>Any other font.</summary>
    Text,

    /// <summary>A math symbol font (<c>TeX math symbols</c>), with 22 parameters.</summary>
    MathSymbols,

    /// <summary>A math extension font (<c>TeX math extension</c>), with 13 parameters.</summary>
    MathExtension,
}

/// <summary>One character of a TeX font. All sizes are in units of the design size.</summary>
/// <param name="Code">The character code.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height above the baseline.</param>
/// <param name="Depth">The depth below the baseline.</param>
/// <param name="ItalicCorrection">The italic correction.</param>
/// <param name="NextLarger">The next larger version of the character, such as of a parenthesis, or <see langword="null"/>.</param>
/// <param name="Extensible">How to build the character at any size, or <see langword="null"/>.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public readonly record struct TexCharacterMetrics(
    byte Code,
    TexFixWord Width,
    TexFixWord Height,
    TexFixWord Depth,
    TexFixWord ItalicCorrection,
    byte? NextLarger,
    TexExtensibleRecipe? Extensible);

/// <summary>The pieces of an extensible character, such as a tall bracket: character codes, repeated as often as needed.</summary>
/// <param name="Top">The top piece, or <see langword="null"/>.</param>
/// <param name="Middle">The middle piece, or <see langword="null"/>.</param>
/// <param name="Bottom">The bottom piece, or <see langword="null"/>.</param>
/// <param name="Repeated">The piece repeated to make the character as tall as wanted.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public readonly record struct TexExtensibleRecipe(byte? Top, byte? Middle, byte? Bottom, byte Repeated);

/// <summary>Parameters 8 to 22 of a math symbol font, in units of the design size.</summary>
/// <param name="Num1">Numerator shift in display style.</param>
/// <param name="Num2">Numerator shift in text style with a rule.</param>
/// <param name="Num3">Numerator shift in text style without a rule.</param>
/// <param name="Denom1">Denominator shift in display style.</param>
/// <param name="Denom2">Denominator shift in text style.</param>
/// <param name="Sup1">Superscript shift in display style.</param>
/// <param name="Sup2">Superscript shift in text style.</param>
/// <param name="Sup3">Superscript shift in cramped style.</param>
/// <param name="Sub1">Subscript shift without a superscript.</param>
/// <param name="Sub2">Subscript shift with a superscript.</param>
/// <param name="SupDrop">How far a superscript's baseline drops below the top of a large nucleus.</param>
/// <param name="SubDrop">How far a subscript's baseline drops below the bottom of a large nucleus.</param>
/// <param name="Delim1">Delimiter size in display style.</param>
/// <param name="Delim2">Delimiter size in text style.</param>
/// <param name="AxisHeight">The height of the math axis above the baseline.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public sealed record TexMathSymbolParameters(
    TexFixWord Num1,
    TexFixWord Num2,
    TexFixWord Num3,
    TexFixWord Denom1,
    TexFixWord Denom2,
    TexFixWord Sup1,
    TexFixWord Sup2,
    TexFixWord Sup3,
    TexFixWord Sub1,
    TexFixWord Sub2,
    TexFixWord SupDrop,
    TexFixWord SubDrop,
    TexFixWord Delim1,
    TexFixWord Delim2,
    TexFixWord AxisHeight);

/// <summary>Parameters 8 to 13 of a math extension font, in units of the design size.</summary>
/// <param name="DefaultRuleThickness">The thickness of fraction bars and other rules.</param>
/// <param name="BigOpSpacing1">The smallest space above a big operator.</param>
/// <param name="BigOpSpacing2">The smallest space below a big operator.</param>
/// <param name="BigOpSpacing3">The baseline distance of a limit above.</param>
/// <param name="BigOpSpacing4">The baseline distance of a limit below.</param>
/// <param name="BigOpSpacing5">The extra space above and below limits.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public sealed record TexMathExtensionParameters(
    TexFixWord DefaultRuleThickness,
    TexFixWord BigOpSpacing1,
    TexFixWord BigOpSpacing2,
    TexFixWord BigOpSpacing3,
    TexFixWord BigOpSpacing4,
    TexFixWord BigOpSpacing5);

/// <summary>Which of the invisible boundary characters <see cref="TexFontMetrics.Shape"/> puts around the text.</summary>
/// <remarks>Leaving one out is TeX's <c>\noboundary</c>.</remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-shape"/>
/// </example>
[Flags]
public enum TexBoundaries
{
    /// <summary>Neither.</summary>
    None = 0,

    /// <summary>The one before the first character.</summary>
    Left = 1,

    /// <summary>The one after the last character.</summary>
    Right = 2,

    /// <summary>Both, as TeX sets a word.</summary>
    Both = Left | Right,
}

/// <summary>One character <see cref="TexFontMetrics.Shape"/> produced.</summary>
/// <param name="Code">The character code to draw.</param>
/// <param name="Kern">The extra space after the character, in units of the design size; often negative.</param>
/// <param name="InputStart">The index of the first input code the character stands for.</param>
/// <param name="InputLength">
/// How many input codes the character stands for: 1 when unchanged, more for a ligature, 0 for a character the program inserted.
/// </param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-shape"/>
/// </example>
public readonly record struct TexShapedCharacter(byte Code, TexFixWord Kern, int InputStart, int InputLength);

/// <summary>A run of characters after the font's ligatures and kerns.</summary>
/// <remarks>Where TeX would put two kerns in a row, the run has one, their sum.</remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-shape"/>
/// </example>
public sealed class TexShapedRun
{
    private readonly TexShapedCharacter[] _characters;

    internal TexShapedRun(TexShapedCharacter[] characters, TexFixWord leadingKern, int missingCount)
    {
        _characters = characters;
        LeadingKern = leadingKern;
        MissingCount = missingCount;
    }

    internal static TexShapedRun Empty { get; } = new([], default, 0);

    /// <summary>Gets the characters in order.</summary>
    public ReadOnlySpan<TexShapedCharacter> Characters => _characters;

    /// <summary>Gets the space before the first character, which a font's left boundary program can ask for.</summary>
    public TexFixWord LeadingKern { get; }

    /// <summary>Gets how many input codes the font has no character for. They are left out, as TeX leaves them out.</summary>
    public int MissingCount { get; }
}
