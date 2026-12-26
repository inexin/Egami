using System.Numerics;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

public class FilterEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void BilateralBlurKeepsABlackInkEdge()
    {
        using Raster<Cmyk8> raster = Raster.Create(32, 8, new Cmyk8(0, 0, 0, 0));
        for (int y = 0; y < 8; y++)
        {
            for (int x = 16; x < 32; x++)
            {
                raster.SetPixel(x, y, new Cmyk8(0, 0, 0, 255));
            }
        }

        raster.Apply(o => o.BilateralBlur(3, 0.1f), Ct);
        Assert.Equal(new Cmyk8(0, 0, 0, 0), raster.GetPixel(15, 4));
        Assert.Equal(new Cmyk8(0, 0, 0, 255), raster.GetPixel(16, 4));
    }

    [Theory]
    [InlineData(float.PositiveInfinity, BlurMethod.Fast)]
    [InlineData(float.NaN, BlurMethod.Fast)]
    [InlineData(1e30f, BlurMethod.Fast)]
    public void FastBlurKeepsAnExtremeSampleWithinItsReach(float sample, BlurMethod method)
    {
        using Raster<RgbaF32> raster = Raster.Create(64, 64, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(5, 5, new RgbaF32(sample, sample, sample, 1));
        raster.Apply(o => o.Blur(3, ColorSpace.Encoded, method), Ct);
        Assert.Equal(0.5f, raster.GetPixel(40, 5).R, 0.01f);
        Assert.Equal(0.5f, raster.GetPixel(5, 40).R, 0.01f);
        Assert.Equal(0.5f, raster.GetPixel(60, 60).R, 0.01f);
    }

    [Fact]
    public void BoxBlurKeepsAnInfiniteSampleWithinItsReach()
    {
        using Raster<RgbaF32> raster = Raster.Create(64, 200, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(5, 5, new RgbaF32(float.PositiveInfinity, 0.5f, 0.5f, 1));
        raster.Apply(o => o.BoxBlur(2), Ct);
        Assert.Equal(0.5f, raster.GetPixel(40, 5).R, 0.01f);
        Assert.Equal(0.5f, raster.GetPixel(5, 40).R, 0.01f);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void CannyEdgesFindsEdgesAwayFromANonFiniteSample(float sample)
    {
        using Raster<GrayF32> raster = Raster.Create(64, 64, new GrayF32(0));
        for (int y = 0; y < 64; y++)
        {
            for (int x = 16; x < 64; x++)
            {
                raster.SetPixel(x, y, new GrayF32(1));
            }
        }

        raster.SetPixel(50, 50, new GrayF32(sample));
        raster.Apply(o => o.CannyEdges(), Ct);
        Assert.Contains(Enumerable.Range(13, 6), x => raster.GetPixel(x, 10).L > 0.5f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvolveAppliesAGainTheSameInEveryOpaqueNeighbourhood(bool separableOffset)
    {
        using Raster<Rgba8> raster = Raster.Create(32, 32, new Rgba8(60, 60, 60, 255));
        raster.SetPixel(0, 16, new Rgba8(60, 60, 60, 254));
        float[] values = [0, 0, 0, 0, 2, 0, 0, 0, 0];
        ConvolutionKernel kernel = new(3, 3, values, offset: separableOffset ? 0.1f : 0);
        raster.Apply(o => o.Convolve(kernel), Ct);
        Rgba8 expected = raster.GetPixel(20, 4);
        Assert.Equal(separableOffset ? 146 : 120, expected.R);
        for (int y = 14; y < 19; y++)
        {
            Assert.Equal(expected, raster.GetPixel(20, y));
            Assert.Equal(expected, raster.GetPixel(2, y));
        }
    }

    [Fact]
    public void ConvolveOffsetOnCmykIgnoresBlack()
    {
        using Raster<Cmyk8> light = Raster.Create(1, 1, new Cmyk8(51, 51, 51, 0));
        using Raster<Cmyk8> black = Raster.Create(1, 1, new Cmyk8(51, 51, 51, 255));
        ConvolutionKernel kernel = new(1, 1, [1], offset: 0.2f);
        light.Apply(o => o.Convolve(kernel), Ct);
        black.Apply(o => o.Convolve(kernel), Ct);
        Assert.Equal(102, light.GetPixel(0, 0).C);
        Assert.Equal(102, black.GetPixel(0, 0).C);
    }

    [Theory]
    [InlineData(100_000f)]
    [InlineData(1e8f)]
    [InlineData(1e30f)]
    public void RotationalBlurTakesACenterFarFromThePicture(float x)
    {
        using Raster<Rgba8> raster = Raster.Create(32, 32, new Rgba8(90, 120, 150, 255));
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        bound.CancelAfter(TimeSpan.FromSeconds(30));
        raster.Apply(o => o.RotationalBlur(5, new Vector2(x, 16)), bound.Token);
        Assert.Equal(new Rgba8(90, 120, 150, 255), raster.GetPixel(0, 0));
        Assert.Equal(new Rgba8(90, 120, 150, 255), raster.GetPixel(31, 31));
    }

    [Fact]
    public void RotationalBlurAboutAFarCenterBlursAlongTheArc()
    {
        // The center is far to the right, so the arcs run almost straight down: vertical stripes stay, horizontal ones mix.
        using Raster<Gray8> upright = Raster.Create(32, 64, new Gray8(0));
        using Raster<Gray8> level = Raster.Create(32, 64, new Gray8(0));
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                upright.SetPixel(x, y, new Gray8((byte)(x / 8 % 2 * 200)));
                level.SetPixel(x, y, new Gray8((byte)(y / 2 % 2 * 200)));
            }
        }

        upright.Apply(o => o.RotationalBlur(1, new Vector2(5000, 32)), Ct);
        level.Apply(o => o.RotationalBlur(1, new Vector2(5000, 32)), Ct);
        Assert.InRange(upright.GetPixel(4, 32).L, 0, 2);
        Assert.InRange(upright.GetPixel(12, 32).L, 198, 200);
        Assert.InRange(level.GetPixel(12, 32).L, 80, 120);
    }

    [Fact]
    public void KuwaharaKeepsABlackInkEdge()
    {
        using Raster<Cmyk8> raster = Raster.Create(32, 32, new Cmyk8(0, 0, 0, 0));
        for (int y = 8; y < 24; y++)
        {
            for (int x = 8; x < 24; x++)
            {
                raster.SetPixel(x, y, new Cmyk8(0, 0, 0, 255));
            }
        }

        raster.Apply(o => o.Kuwahara(3), Ct);
        Assert.Equal(255, raster.GetPixel(8, 8).K);
        Assert.Equal(255, raster.GetPixel(23, 23).K);
        Assert.Equal(0, raster.GetPixel(7, 7).K);
        Assert.Equal(0, raster.GetPixel(24, 24).K);
    }

    [Fact]
    public void LensBlurHighlightGainOnCmykBrightensPaperNotInk()
    {
        using Raster<Cmyk8> raster = Raster.Create(64, 32, new Cmyk8(0, 0, 0, 0));
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                raster.SetPixel(x, y, new Cmyk8(255, 0, 0, 0));
            }
        }

        raster.Apply(o => o.LensBlur(6, new LensBlurOptions { HighlightGain = 4 }), Ct);

        // Near the edge the paper's lifted light takes cyan away, on both sides of it.
        Assert.InRange(raster.GetPixel(30, 16).C, 100, 160);
        Assert.InRange(raster.GetPixel(34, 16).C, 0, 60);
        Assert.Equal(0, raster.GetPixel(50, 16).C);
    }

    [Fact]
    public void LightingColorsAPremultipliedBgraRasterLikeAnRgbaOne()
    {
        using Raster<Rgba8> rgba = Raster.Create(8, 8, new Rgba8(128, 128, 128, 255));
        using Raster<PremulBgra8> bgra = rgba.As<PremulBgra8>();
        DistantLight light = new(0, 90) { Color = new Rgba8(255, 0, 0, 255) };
        rgba.Apply(o => o.Lighting(light, LightingModel.Diffuse()), Ct);
        bgra.Apply(o => o.Lighting(light, LightingModel.Diffuse()), Ct);
        using Raster<Rgba8> back = bgra.As<Rgba8>();
        Assert.Equal(rgba.GetPixel(4, 4), back.GetPixel(4, 4));
        Assert.True(back.GetPixel(4, 4).R > back.GetPixel(4, 4).B);
    }

    [Theory]
    [InlineData(NoiseKind.Impulse)]
    [InlineData(NoiseKind.Gaussian)]
    public void AddNoiseDrawsOnceForAGrayValue(NoiseKind kind)
    {
        using Raster<Gray8> gray = Raster.Create(64, 64, new Gray8(128));
        using Raster<Gray8> monochrome = Raster.Create(64, 64, new Gray8(128));
        gray.Apply(o => o.AddNoise(kind, 2, monochrome: false, seed: 5), Ct);
        monochrome.Apply(o => o.AddNoise(kind, 2, monochrome: true, seed: 5), Ct);
        for (int x = 0; x < 64; x++)
        {
            Assert.Equal(monochrome.GetPixel(x, x), gray.GetPixel(x, x));
            if (kind == NoiseKind.Impulse)
            {
                Assert.Contains(gray.GetPixel(x, x).L, new byte[] { 0, 128, 255 });
            }
        }
    }

    [Theory]
    [InlineData(100f)]
    [InlineData(1000f)]
    public void PoissonNoiseKeepsTheMeanOfBrightValues(float value)
    {
        using Raster<RgbaF32> raster = Raster.Create(16, 16, new RgbaF32(value, value, value, 1));
        raster.Apply(o => o.AddNoise(NoiseKind.Poisson, 1, seed: 3), Ct);
        double mean = 0;
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                mean += raster.GetPixel(x, y).R / 256.0;
            }
        }

        Assert.InRange(mean, value * 0.99, value * 1.01);
    }

    [Fact]
    public void PatchInpaintingStartsBelowALevelWithoutAWholePatch()
    {
        // A mesh of thin lines: patches fit between them at full size, but not once the picture is halved three times.
        const int Size = 1600;
        using Raster<Rgba8> raster = Raster.Create(Size, Size, new Rgba8(0, 0, 0, 255));
        using Raster<Gray8> mask = Raster.Create(Size, Size, new Gray8(0));
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                raster.SetPixel(x, y, new Rgba8((byte)(x % 8 * 32), 0, 0, 255));
            }
        }

        for (int y = 700; y < 796; y++)
        {
            for (int x = 700; x < 796; x++)
            {
                if (x % 48 < 2 || y % 48 < 2)
                {
                    mask.SetPixel(x, y, new Gray8(255));
                }
            }
        }

        // A hole over every line across the whole picture would take long to fill; dots far apart leave the coarse level as bare.
        for (int y = 8; y < Size; y += 40)
        {
            for (int x = 8; x < Size; x += 40)
            {
                mask.SetPixel(x, y, new Gray8(255));
            }
        }

        using Raster<Rgba8> fast = raster.As<Rgba8>();
        raster.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch }), Ct);
        fast.Apply(o => o.Inpaint(new Mask(mask)), Ct);

        // The picture repeats every 8 pixels, so the patch method restores it exactly, which the fast method cannot.
        for (int x = 700; x < 796; x++)
        {
            Assert.Equal(x % 8 * 32, raster.GetPixel(x, 720).R);
        }

        Assert.Contains(Enumerable.Range(700, 96), x => fast.GetPixel(x, 720).R != x % 8 * 32);
    }

    [Fact]
    public void PatchInpaintingTakesAnyNonNegativeSearchRadius()
    {
        using Raster<Rgba8> whole = Noise(500, 420);
        using Raster<Rgba8> huge = whole.As<Rgba8>();
        using Raster<Gray8> mask = Square(500, 420, 200, 200, 24);
        whole.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch, SearchRadius = 100_000 }), Ct);
        huge.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch, SearchRadius = int.MaxValue }), Ct);
        AssertSame(whole, huge);
    }

    [Fact]
    public void PatchInpaintingPassesOverAPatchWithANonFiniteSample()
    {
        using Raster<RgbaF32> raster = Raster.Create(64, 64, new RgbaF32(0, 0, 0, 1));
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                raster.SetPixel(x, y, new RgbaF32(x % 8 / 8f, y % 8 / 8f, 0.5f, 1));
            }
        }

        raster.SetPixel(2, 2, new RgbaF32(float.NaN, float.NaN, float.NaN, 1));
        using Raster<Gray8> mask = Square(64, 64, 24, 24, 16);
        raster.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch }), Ct);
        for (int y = 24; y < 40; y++)
        {
            for (int x = 24; x < 40; x++)
            {
                Assert.Equal(new RgbaF32(x % 8 / 8f, y % 8 / 8f, 0.5f, 1), raster.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void PatchInpaintingMeasuresDistancesAcrossAVeryWidePicture()
    {
        using Raster<Rgba8> raster = Raster.Create(50_000, 12, new Rgba8(10, 200, 10, 255));
        for (int y = 0; y < 12; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                raster.SetPixel(x, y, new Rgba8(200, 10, 10, 255));
            }
        }

        using Raster<Gray8> mask = Square(50_000, 12, 49_000, 4, 4);
        raster.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch, PatchSize = 5 }), Ct);
        Assert.Equal(new Rgba8(10, 200, 10, 255), raster.GetPixel(49_001, 5));
    }

    [Theory]
    [InlineData(1001, 101)]
    [InlineData(101, 1001)]
    public void VignetteIsSmoothThroughTheCenterOfALongPicture(int width, int height)
    {
        using Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(255, 255, 255, 255));
        raster.Apply(o => o.Vignette(), Ct);
        int x = width / 2, y = height / 2;
        for (int step = -3; step <= 3; step++)
        {
            Assert.InRange(raster.GetPixel(x, y + step).R - raster.GetPixel(x, y).R, -2, 2);
            Assert.InRange(raster.GetPixel(x + step, y).R - raster.GetPixel(x, y).R, -2, 2);
        }
    }

    private static Raster<Rgba8> Noise(int width, int height)
    {
        Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(0, 0, 0, 255));
        Random random = new(1);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                raster.SetPixel(x, y, new Rgba8((byte)random.Next(256), (byte)random.Next(256), 0, 255));
            }
        }

        return raster;
    }

    private static Raster<Gray8> Square(int width, int height, int left, int top, int side)
    {
        Raster<Gray8> mask = Raster.Create(width, height, new Gray8(0));
        for (int y = top; y < top + side; y++)
        {
            for (int x = left; x < left + side; x++)
            {
                mask.SetPixel(x, y, new Gray8(255));
            }
        }

        return mask;
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
            }
        }
    }
}
