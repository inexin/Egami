using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>A variable face without outlines, such as one of bitmaps only.</summary>
public class OutlinelessVariationTests
{
    [Fact]
    public void AGlyphOfAVariableFaceWithoutOutlinesIsEmpty()
    {
        Typeface face = Typeface.FromMemory(MadeFonts.Sfnt(
            0x00010000,
            ("head", MadeFonts.Head()), ("maxp", Join(U32(0x00005000), U16(2))), ("hhea", MadeFonts.Hhea(2)), ("hmtx", MadeFonts.Hmtx(2)),
            ("cmap", MadeFonts.Cmap()), ("fvar", Fvar(1))));
        Typeface varied = face.WithVariations(new FontVariation(face.VariationAxes[0].Tag, face.VariationAxes[0].Max));

        Assert.True(varied.GetGlyphExtents(1).IsEmpty);
        Assert.Equal(face.GetAdvance(1), varied.GetAdvance(1));
        Assert.True(new Font(varied, 16).MeasureText("A").InkBounds.IsEmpty);
    }
}
