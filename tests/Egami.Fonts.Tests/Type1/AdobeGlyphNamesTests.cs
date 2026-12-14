using Egami.Fonts.Type1;

namespace Egami.Fonts.Tests.Type1;

/// <summary>Glyph names to characters, with the examples of the Adobe Glyph List Specification, section 2.</summary>
public sealed class AdobeGlyphNamesTests
{
    [Theory]
    [InlineData("A", "A")]
    [InlineData("Lcommaaccent", "Ļ")]
    [InlineData("uni20AC0308", "€̈")]
    [InlineData("u1040C", "\U0001040C")]
    [InlineData("uniD801DC0C", "")]
    [InlineData("uni20ac", "")]
    [InlineData("Lcommaaccent_uni20AC0308_u1040C.alternate", "Ļ€̈\U0001040C")]
    [InlineData("uni013B", "Ļ")]
    [InlineData("u013B", "Ļ")]
    [InlineData("foo", "")]
    [InlineData(".notdef", "")]
    [InlineData("Ogoneksmall", "")]
    [InlineData("f_f_i", "ffi")]
    [InlineData("uD800", "")]
    [InlineData("u110000", "")]
    [InlineData("u10FFFF", "\U0010FFFF")]
    [InlineData("uni", "")]
    public void ANameSaysItsCharacters(string name, string text) => Assert.Equal(text, AdobeGlyphNames.ToText(name));

    [Fact]
    public void OnlyANameOfOneCharacterHasACodePoint()
    {
        Assert.Equal(0x1040C, AdobeGlyphNames.ToCodePoint("u1040C"));
        Assert.Equal(-1, AdobeGlyphNames.ToCodePoint("f_f"));
        Assert.Equal(-1, AdobeGlyphNames.ToCodePoint("foo"));
    }
}
