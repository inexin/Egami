using Egami.Operations;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations;

public class ColorInputTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Lut3D IdentityLut() => Lut3D.FromFunction(v => v);

    [Fact]
    public void SteppedCurveKeepsItsStepBeforeATable()
    {
        using Raster<Rgba8> image = Raster.Create(1, 1, new Rgba8(100, 100, 100, 255));
        ColorFilter filter = ColorFilter.Threshold(100 / 255f, ThresholdMode.Channels).Then(ColorFilter.FromLut(IdentityLut()));
        image.Apply(ops => ops.ApplyFilter(filter), Ct);
        Assert.Equal(new Rgba8(0, 0, 0, 255), image.Row(0)[0]);
    }

    [Fact]
    public void SteepGammaStaysExactBeforeATable()
    {
        const float value = 0.5f / 4095;
        using Raster<RgbaF32> image = Raster.Create(1, 1, new RgbaF32(value, value, value, 1));
        ColorFilter filter = ColorFilter.Gamma(2.2f).Then(ColorFilter.FromLut(IdentityLut()));
        image.Apply(ops => ops.ApplyFilter(filter), Ct);
        Assert.Equal(MathF.Pow(value, 1 / 2.2f), image.Row(0)[0].R, 0.001f);
    }

    [Theory]
    [InlineData(0.50002f, 0f)]
    [InlineData(0.50008f, 1f)]
    public void SharpCurveIsReadExactlyOnFloatPixels(float value, float expected)
    {
        ColorFilter filter = ColorFilter.Curves(ToneCurve.FromPoints([(0, 0), (0.50004f, 0), (0.50006f, 1), (1, 1)]));
        using Raster<RgbaF32> image = Raster.Create(1, 1, new RgbaF32(value, value, value, 1));
        image.Apply(ops => ops.ApplyFilter(filter), Ct);
        Assert.Equal(expected, image.Row(0)[0].R, 0.001f);
    }

    [Theory]
    [InlineData(ColorSpace.Encoded)]
    [InlineData(ColorSpace.Linear)]
    public void UncoveredPixelsKeepTheirValues(ColorSpace space)
    {
        Rgba8[] row = [new(200, 100, 50, 10), new(255, 0, 0, 0), new(200, 100, 50, 10)];
        Rgba8[] black = [new(0, 0, 0, 255), new(0, 0, 0, 255), new(0, 0, 0, 255)];
        Compositor.Blend<Rgba8>(BlendMode.SourceOver, black, row, [0, 0, 255], 1, space);
        Assert.Equal([new(200, 100, 50, 10), new(255, 0, 0, 0), new(0, 0, 0, 255)], row);

        Rgba8[] solid = [new(200, 100, 50, 10), new(255, 0, 0, 0)];
        Compositor.Blend<Rgba8>(BlendMode.SourceOver, new Rgba8(0, 0, 0, 255), solid, [0, 0], 1, space);
        Assert.Equal([new(200, 100, 50, 10), new(255, 0, 0, 0)], solid);
    }

    [Fact]
    public void UncoveredFloatPixelKeepsItsColorAtZeroAlpha()
    {
        RgbaF32[] row = [new(1, 0.5f, 0.25f, 0)];
        Compositor.Blend<RgbaF32>(BlendMode.SourceOver, new Rgba8(0, 0, 0, 255), row, [0]);
        Assert.Equal(new RgbaF32(1, 0.5f, 0.25f, 0), row[0]);
    }

    [Fact]
    public void ReadsAOneDimensionalCubeWithItsInputRange()
    {
        using MemoryStream stream = new("LUT_1D_SIZE 2\nLUT_1D_INPUT_RANGE 0.0 2.0\n0 0 0\n1 1 1\n"u8.ToArray());
        Lut3D lut = CubeFile.Read(stream);
        using Raster<RgbaF32> image = Raster.Create(1, 1, new RgbaF32(1, 1, 1, 1));
        image.Apply(ops => ops.ApplyFilter(ColorFilter.FromLut(lut)), Ct);
        Assert.Equal(0.5f, image.Row(0)[0].R, 0.001f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    [InlineData(30f)]
    public void InnerShadowComesInFromTheImagesEdges(float sigma)
    {
        Rgba8 black = new(0, 0, 0, 255), white = new(255, 255, 255, 255);
        using Raster<Rgba8> image = Raster.Create(96, 80, white);
        image.Apply(ops => ops.InnerShadow(sigma == 0 ? 3 : 0, 0, sigma, black), Ct);

        // The same shape with transparent pixels around it.
        const int margin = 128;
        using Raster<Rgba8> wide = Raster.Create<Rgba8>(96 + (2 * margin), 80 + (2 * margin));
        for (int y = 0; y < 80; y++)
        {
            for (int x = 0; x < 96; x++)
            {
                wide.Row(margin + y)[margin + x] = white;
            }
        }

        wide.Apply(ops => ops.InnerShadow(sigma == 0 ? 3 : 0, 0, sigma, black), Ct);
        Assert.True(image.Row(40)[0].R < 200);
        foreach ((int x, int y) in new[] { (0, 0), (0, 40), (48, 0), (95, 79), (48, 40) })
        {
            Assert.InRange(image.Row(y)[x].R - wide.Row(margin + y)[margin + x].R, -3, 3);
        }
    }

    [Theory]
    [InlineData(DitherMode.FloydSteinberg)]
    [InlineData(DitherMode.Atkinson)]
    [InlineData(DitherMode.Riemersma)]
    public void ReachIsUnknownForErrorDiffusion(DitherMode dither)
    {
        Assert.Null(RasterOps.Reach(ops => ops.Posterize(4, dither)));
    }

    [Fact]
    public void ReachOfOrderedDitherAndOffsets()
    {
        Assert.Equal(new OperationReach(0, 0), RasterOps.Reach(ops => ops.Posterize(4, DitherMode.Ordered)));
        Assert.Null(RasterOps.Reach(ops => ops.Offset(5, 0)));
        Assert.Equal(new OperationReach(5, 0), RasterOps.Reach(ops => ops.Offset(5, 0, EdgeMode.Mirror)));
        Assert.NotNull(RasterOps.Reach(ops => ops.InnerShadow(2, 0, 3, new Rgba8(0, 0, 0, 255))));
    }
}
