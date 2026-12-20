using Egami.Formats.Layers;

using Xunit;

namespace Egami.Tests;

public class LayerModeTests
{
    // Jens Gruschel's formulas (pegtop.net, "Blend Modes"), on 8-bit values: backdrop, layer, result.
    [Theory]
    [InlineData("Reflect", 100, 50, 49)]
    [InlineData("Reflect", 200, 100, 255)]
    [InlineData("Reflect", 0, 255, 255)]
    [InlineData("Glow", 50, 100, 49)]
    [InlineData("Glow", 255, 0, 255)]
    [InlineData("Negation", 100, 50, 150)]
    [InlineData("Negation", 200, 100, 210)]
    [InlineData("Xor", 0xF0, 0x3C, 0xCC)]
    [InlineData("Xor", 255, 255, 0)]
    public void BlendsTheEightBitValues(string mode, int backdrop, int layer, int expected)
    {
        LayerCompositing compositing = new(Enum.Parse<LayerMode>(mode), CompositeMode.Union, BlendSpace.Stored, BlendSpace.Stored);
        float[] source = [layer / 255f, layer / 255f, layer / 255f, 1];
        float[] destination = [backdrop / 255f, backdrop / 255f, backdrop / 255f, 1];

        LayerComposite.BlendRow(compositing, source, destination, 1, false, true, 0, 0);

        Assert.Equal(expected, (int)MathF.Round(destination[0] * 255));
        Assert.Equal(1, destination[3]);
    }
}
