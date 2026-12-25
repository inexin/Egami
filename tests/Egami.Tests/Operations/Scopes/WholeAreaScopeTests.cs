using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations.Scopes;

/// <summary>Steps that look at their whole area give under a full mask what they give without one.</summary>
public class WholeAreaScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Steps => ["clahe", "local-contrast", "adaptive-threshold"];

    [Theory]
    [MemberData(nameof(Steps))]
    public void AFullMaskChangesNothing(string step)
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(200, 200);
        for (int y = 0; y < 200; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                source.Row(y)[x] = new Rgba8((byte)(y + (x % 16)), (byte)x, (byte)((x + y) / 2), 255);
            }
        }

        using Raster<Gray8> full = Raster.Create(200, 200, new Gray8(255));
        Action<RasterOps> run = o => _ = step switch
        {
            "clahe" => o.Clahe(),
            "local-contrast" => o.LocalContrast(0.2f, 1),
            _ => o.AdaptiveThreshold(),
        };
        using Raster<Rgba8> plain = source.Derive(run, Ct);
        using Raster<Rgba8> masked = source.Derive(o => o.Within(new Mask(full), run), Ct);
        Assert.True(Raster.Compare(plain, masked).IsIdentical);
    }
}
