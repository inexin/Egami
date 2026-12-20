using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.OpenRaster;

/// <summary>What the shared layer stack does that OpenRaster files do not reach: masks, and clipping onto groups.</summary>
public class StackFlattenerTests
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255), Green = new(0, 255, 0, 255);

    private static StackLayer Layer(BlendMode mode = BlendMode.SourceOver) => new("layer", 1, mode, true);

    [Fact]
    public void AMaskCutsALayerAndAGroup()
    {
        using Raster<Rgba8> red = OraFile.Raster(4, 1, (_, _) => Red);
        using Raster<Gray8> half = OraFile.Raster(2, 1, (x, _) => new Gray8((byte)(x == 0 ? 255 : 0)));
        StackFlattener flattener = new(4, 1, EgamiContext.Default, new WarningList());
        flattener.BeginGroup(Layer(), new StackMask(half, new Rect(0, 0, 2, 1), 1));
        flattener.Add(Layer(), red, 0, 0, new StackMask(half, new Rect(2, 0, 2, 1), 1));
        flattener.EndGroup();

        using Raster flat = flattener.Finish(8);

        // Column 1 is cut by the group's mask, column 3 by the layer's.
        Assert.Equal([Red, default, Red, default], ((Raster<Rgba8>)flat).Row(0).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClippingWorksOnAndOfGroups(bool groupOnTop)
    {
        using Raster<Rgba8> red = OraFile.Raster(2, 1, (_, _) => Red), green = OraFile.Raster(4, 1, (_, _) => Green);
        StackFlattener flattener = new(4, 1, EgamiContext.Default, new WarningList());
        StackLayer clipped = Layer() with { IsClipped = true };
        if (groupOnTop)
        {
            flattener.Add(Layer(), red, 0, 0);
            flattener.BeginGroup(clipped);
            flattener.Add(Layer(), green, 0, 0);
            flattener.EndGroup();
        }
        else
        {
            flattener.BeginGroup(Layer());
            flattener.Add(Layer(), red, 0, 0);
            flattener.EndGroup();
            flattener.Add(clipped, green, 0, 0);
        }

        using Raster flat = flattener.Finish(8);

        Assert.Equal([Green, Green, default, default], ((Raster<Rgba8>)flat).Row(0).ToArray());
    }

    [Fact]
    public void ALayerWithoutPixelsDrawsNothingWhateverItsMode()
    {
        using Raster<Rgba8> red = OraFile.Raster(1, 1, (_, _) => Red);
        StackFlattener flattener = new(1, 1, EgamiContext.Default, new WarningList());
        flattener.Add(Layer(), red, 0, 0);
        flattener.Add(Layer(BlendMode.DestinationIn), null, 0, 0);

        using Raster flat = flattener.Finish(8);

        Assert.Equal(Red, ((Raster<Rgba8>)flat).Row(0)[0]);
    }
}
