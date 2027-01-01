using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations.Filters;

/// <summary>What <see cref="RasterOps.Reach"/> returns for a drop shadow.</summary>
public class DropShadowReachTests
{
    private static OperationReach? Reach(float dx, float dy, float sigma, bool expand = false, BlurMethod method = BlurMethod.Fast)
        => RasterOps.Reach(o => o.DropShadow(dx, dy, sigma, Rgba8.Black, new DropShadowOptions { Expand = expand, Method = method }));

    [Fact]
    public void AShadowThatKeepsTheSizeReachesItsOffsetRoundedUpAndItsBlur()
    {
        Assert.Equal(new OperationReach(61, 3), Reach(-60.5f, 2.5f, 0));
        Assert.Equal(new OperationReach(16, 9), Reach(10, -3, 2, method: BlurMethod.Exact));
        OperationReach blur = RasterOps.Reach(o => o.DropShadow(0, 0, 8, Rgba8.Black, new DropShadowOptions { Expand = false }))!.Value;
        Assert.True(blur.X >= 16);
        Assert.Equal(new OperationReach(blur.X + 10, blur.Y + 4), Reach(10, 4, 8));
    }

    [Fact]
    public void AShadowThatExpandsHasNoReach() => Assert.Null(Reach(10, 4, 2, expand: true));

    [Fact]
    public void ASumThatDoesNotFitAnIntHasNoReach()
        => Assert.Null(RasterOps.Reach(o =>
        {
            for (int i = 0; i < 215_000; i++)
            {
                o.DropShadow(10000, 0, 0, Rgba8.Black, new DropShadowOptions { Expand = false });
            }
        }));
}
