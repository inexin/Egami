using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Layers.Filters;
using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.OpenRaster;

/// <summary>What a group shows when filters drew past its layers, and when it is hidden.</summary>
public class LayerStackAreaTests
{
    [Fact]
    public void AFilterOnAGroupKeepsWhatAnInnerGroupsFilterDrewOutsideTheLayers()
    {
        // The inner filter fills all it is given, as a shadow reaches past its layer; the outer one changes nothing.
        LayerFilter fill = new(p =>
        {
            for (int i = 0; i < p.Length; i += 4)
            {
                (p.Data[i], p.Data[i + 1], p.Data[i + 2], p.Data[i + 3]) = (1, 0, 0, 1);
            }
        })
        { Reach = 10 };
        LayerFilter same = new(_ => { }) { Reach = 10 };
        using Raster<Rgba8> dot = Raster.Create(4, 4, Rgba8.Blue);
        LayerNode leaf = new(Layer(), null, () => dot, false, 20, 20);
        LayerNode inner = new(Layer(), [leaf], null, false, 0, 0) { Filters = [fill] };
        LayerNode outer = new(Layer(), [inner], null, false, 0, 0) { Filters = [same] };

        using Raster flat = LayerStack.Flatten(40, 40, 8, [outer], EgamiContext.Default, new WarningList(), cancellationToken: TestContext.Current.CancellationToken);
        using Raster<Rgba8> pixels = flat.As<Rgba8>();

        Assert.Equal(Rgba8.Red, pixels.Row(21)[12]);
    }

    [Fact]
    public void ALayerClippedToAHiddenGroupIsHidden()
    {
        using Raster<Rgba8> dot = Raster.Create(4, 4, Rgba8.Blue);
        LayerNode group = new(Layer() with { IsVisible = false }, [new(Layer(), null, () => dot, false, 0, 0)], null, false, 0, 0);
        LayerNode clipped = new(Layer() with { IsClipped = true }, null, () => dot, false, 0, 0);

        using Raster flat = LayerStack.Flatten(4, 4, 8, [group, clipped], EgamiContext.Default, new WarningList(), cancellationToken: TestContext.Current.CancellationToken);
        using Raster<Rgba8> pixels = flat.As<Rgba8>();

        Assert.Equal(0, pixels.Row(1)[1].A);
    }

    private static StackLayer Layer() => new("Layer", 1, BlendMode.SourceOver, IsVisible: true);
}
