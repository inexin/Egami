using Egami.VectorFormats.Odg;
using Egami.VectorFormats.Rendering;

namespace Egami.VectorFormats.Tests;

public class OdgFontWeightTests
{
    [Theory]
    [InlineData("No Such Sans LT Black", 400, 900)]
    [InlineData("No Such Sans Heavy", 400, 900)]
    [InlineData("No Such Sans Light", 400, 300)]
    [InlineData("No Such Sans SemiBold", 400, 600)]
    [InlineData("No Such Sans", 400, 400)]
    [InlineData("No Such Sans Light", 700, 700)]
    public void AFaceThatIsNotInstalledIsSetAtTheWeightItsNameSpells(string face, int weight, int expected)
    {
        OdgFonts fonts = new(new VectorRenderOptions(), new OdgReport());
        Assert.Equal(expected, fonts.Weight(face, weight));
    }
}
