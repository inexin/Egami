using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations.Filters;

/// <summary>Convolve and Deblur where alpha or black ink holds what matters.</summary>
public class FilterInputTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ConvolutionKernel Laplacian = new(3, 3, [0, -1, 0, -1, 4, -1, 0, -1, 0], offset: 0.5f);

    [Fact]
    public void ConvolveAddsTheWholeOffsetWithoutAlpha()
    {
        using Raster<Rgb8> flat = Raster.Create(9, 9, new Rgb8(100, 100, 100));
        flat.Apply(o => o.Convolve(Laplacian), Ct);
        Assert.InRange(flat.Row(4)[4].R, 127, 128);
    }

    [Fact]
    public void ConvolveAddsTheWholeOffsetToOpaqueRows()
    {
        using Raster<Rgba8> flat = Raster.Create(9, 9, new Rgba8(100, 100, 100, 255));
        flat.Apply(o => o.Convolve(Laplacian), Ct);
        Assert.InRange(flat.Row(4)[4].R, 127, 128);
        Assert.Equal(255, flat.Row(4)[4].A);
    }

    [Fact]
    public void DeblurSharpensAShapeThatIsOnlyInAlpha()
    {
        using Raster<Rgba8> sharp = Raster.Create<Rgba8>(96, 96);
        for (int y = 32; y < 64; y++)
        {
            sharp.Row(y)[32..64].Fill(new Rgba8(0, 0, 0, 255));
        }

        using Raster<Rgba8> blurred = sharp.Derive(o => o.Blur(2), Ct);
        using Raster<Rgba8> restored = blurred.Derive(o => o.Deblur(PointSpread.Gaussian(2)), Ct);
        double before = 0, after = 0;
        for (int y = 0; y < 96; y++)
        {
            for (int x = 0; x < 96; x++)
            {
                before += Math.Abs(blurred.Row(y)[x].A - sharp.Row(y)[x].A);
                after += Math.Abs(restored.Row(y)[x].A - sharp.Row(y)[x].A);
            }
        }

        Assert.True(after < before, $"off by {after} after, {before} before");
    }

    [Fact]
    public void DeblurLeavesBlackInkAloneAcrossTiles()
    {
        using Raster<Cmyk8> cmyk = Raster.Create<Cmyk8>(600, 600);
        for (int y = 0; y < 600; y++)
        {
            for (int x = 0; x < 600; x++)
            {
                cmyk.Row(y)[x] = new Cmyk8((byte)(x % 40 < 20 ? 40 : 90), 20, 30, 0);
            }
        }

        cmyk.Apply(o => o.Deblur(PointSpread.Gaussian(2)), Ct);
        int most = 0;
        for (int y = 0; y < 600; y++)
        {
            foreach (Cmyk8 pixel in cmyk.Row(y))
            {
                most = Math.Max(most, pixel.K);
            }
        }

        Assert.InRange(most, 0, 2);
    }
}
