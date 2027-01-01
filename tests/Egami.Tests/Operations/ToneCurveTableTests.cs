using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

public class ToneCurveTableTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A ramp far narrower than a table cell, centred on the middle of the middle cell.
    private static ToneCurve Step() => ToneCurve.FromFunction(x => x < 0.5f ? 0 : 1, samples: 65536);

    [Fact]
    public void ASteepRampIsReadAsItIs()
    {
        ToneCurve curve = Step();
        using Raster<RgbaF32> raster = Raster.Create(2, 1, new RgbaF32(0.49994f, 0.49994f, 0.49994f, 1));
        raster.SetPixel(1, 0, new RgbaF32(0.50006f, 0.50006f, 0.50006f, 1));

        using Raster<RgbaF32> result = raster.Derive(ops => ops.ApplyFilter(ColorFilter.Curves(curve)), Ct);
        Assert.Equal(0, result.GetPixel(0, 0).R, 3);
        Assert.Equal(1, result.GetPixel(1, 0).R, 3);
    }

    [Fact]
    public void ASteepRampBeforeA3DTableIsNotFoldedIntoItsShaper()
    {
        ToneCurve curve = Step();
        ColorFilter filter = ColorFilter.Curves(curve).Then(ColorFilter.FromLut(Lut3D.FromFunction(rgb => rgb, size: 2)));
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.49994f, 0.49994f, 0.49994f, 1));
        using Raster<RgbaF32> result = raster.Derive(ops => ops.ApplyFilter(filter), Ct);
        Assert.Equal(0, result.GetPixel(0, 0).R, 3);
    }
}
