using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations;

/// <summary>Results at the edges of the value range: exact 16-bit arithmetic, dissolves, and NaN or infinite float samples.</summary>
public class PixelValueEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(2055, PixelMath.Add, 0.1f, 8609)]
    [InlineData(87, PixelMath.Multiply, 1.5f, 131)]
    public void SixteenBitGrayArithmeticIsExact(int value, PixelMath op, float constant, int expected)
    {
        using Raster<Gray16> gray = Raster.Create(1, 1, new Gray16((ushort)value));
        gray.Apply(o => o.Arithmetic(op, constant), Ct);
        Assert.Equal(expected, gray.GetPixel(0, 0).L);

        using Raster<GrayAlpha16> alpha = Raster.Create(1, 1, new GrayAlpha16((ushort)value, 1234));
        alpha.Apply(o => o.Arithmetic(op, constant), Ct);
        Assert.Equal(new GrayAlpha16((ushort)expected, 1234), alpha.GetPixel(0, 0));
    }

    [Fact]
    public void ToneMapMapsNegativeChannelsToZero()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(2, -0.2f, 0.5f, 1));
        raster.Apply(o => o.ToneMap(), Ct);
        RgbaF32 p = raster.GetPixel(0, 0);
        Assert.Equal(0, p.G);
        Assert.InRange(p.R, 0.5f, 1);
        Assert.True(p.B > 0);
    }

    [Theory]
    [InlineData(ColorSpace.Encoded)]
    [InlineData(ColorSpace.Linear)]
    public void ADissolvedColorIsDrawnAsGiven(ColorSpace space)
    {
        using Raster<Rgba8> raster = Raster.Create(64, 64, new Rgba8(0, 0, 0, 255));
        raster.Apply(o => o.BlendColor(new Rgba8(200, 100, 50, 10), BlendMode.Dissolve, colorSpace: space), Ct);
        int drawn = 0;
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                if (raster.GetPixel(x, y) != new Rgba8(0, 0, 0, 255))
                {
                    Assert.Equal(new Rgba8(200, 100, 50, 255), raster.GetPixel(x, y));
                    drawn++;
                }
            }
        }

        Assert.NotEqual(0, drawn);
    }

    [Fact]
    public void ADissolveInsideAScopeKeepsTheWholeImagesPattern()
    {
        using Raster<Rgba8> other = Raster.Create(40, 40, new Rgba8(255, 0, 0, 255));
        using Raster<Rgba8> whole = Raster.Create(40, 40, new Rgba8(0, 0, 0, 255));
        using Raster<Rgba8> scoped = Raster.Create(40, 40, new Rgba8(0, 0, 0, 255));
        whole.Apply(o => o.DrawImage(other, new Point(0, 0), BlendMode.Dissolve, 0.5f), Ct);
        scoped.Apply(o => o.Within(new Rect(5, 3, 30, 30), s => s.DrawImage(other, new Point(0, 0), BlendMode.Dissolve, 0.5f)), Ct);
        for (int y = 3; y < 33; y++)
        {
            for (int x = 5; x < 35; x++)
            {
                Assert.Equal(whole.GetPixel(x, y), scoped.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void FloodFillLeavesNaNPixels()
    {
        using Raster<RgbaF32> raster = Raster.Create(3, 2, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(1, 0, new RgbaF32(float.NaN, float.NaN, float.NaN, 1));
        raster.Apply(o => o.FloodFill(new Point(1, 1), Rgba8.Black, 0.1f), Ct);
        Assert.True(float.IsNaN(raster.GetPixel(1, 0).R));
        Assert.Equal(0, raster.GetPixel(0, 0).R);

        using Raster<RgbaF32> infinite = Raster.Create(2, 1, new RgbaF32(float.PositiveInfinity, 0, 0, 1));
        infinite.Apply(o => o.FloodFill(new Point(0, 0), Rgba8.Black), Ct);
        Assert.Equal(0, infinite.GetPixel(1, 0).R);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void AReducedBlurTakesOutTheResamplingsVariance(int factor)
    {
        const double Sigma = 32;

        // The downscaling triangle over 2f taps, and linear interpolation between cells at each of the f pixel positions.
        double total = 0, down = 0, up = 0;
        for (int i = 0; i < 2 * factor; i++)
        {
            double weight = (2 * Math.Min(i, (2 * factor) - 1 - i)) + 1, d = i + 0.5 - factor;
            total += weight;
            down += weight * d * d;
        }

        for (int i = 0; i < factor; i++)
        {
            double t = (i + 0.5) / factor;
            up += factor * factor * t * (1 - t) / factor;
        }

        double reduced = ByteBlur.ReducedSigma(Sigma, factor);
        Assert.Equal(Sigma * Sigma, (reduced * reduced * factor * factor) + (down / total) + up, 6);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    public void MorphologySpreadsNaNTheSameAtEveryColumn(int width)
    {
        using Raster<RgbaF32> raster = Raster.Create(width, 1, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(width - 2, 0, new RgbaF32(float.NaN, 0.5f, 0.5f, 1));
        raster.Apply(o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Square(1)), Ct);
        for (int x = 0; x < width; x++)
        {
            Assert.Equal(x >= width - 3, float.IsNaN(raster.GetPixel(x, 0).R));
        }
    }

    [Fact]
    public void ABoxBlurKeepsANaNPixelToItsWindow()
    {
        using Raster<GrayF32> raster = Raster.Create(200, 200, new GrayF32(0.5f));
        raster.SetPixel(10, 0, new GrayF32(float.NaN));
        raster.Apply(o => o.BoxBlur(1), Ct);
        Assert.Equal(0.5f, raster.GetPixel(100, 0).L, 5);
        Assert.Equal(0.5f, raster.GetPixel(10, 40).L, 5);
    }

    [Fact]
    public void ANaNPixelDoesNotBlackOutADeblurredPicture()
    {
        using Raster<RgbaF32> raster = Raster.Create(96, 96, new RgbaF32(0.5f, 0.25f, 0.75f, 1));
        raster.SetPixel(3, 3, new RgbaF32(float.NaN, 0.25f, 0.75f, 1));
        raster.Apply(o => o.Deblur(PointSpread.Gaussian(1.5f)), Ct);
        RgbaF32 far = raster.GetPixel(90, 90);
        Assert.InRange(far.R, 0.45f, 0.55f);
        Assert.InRange(far.A, 0.99f, 1.01f);
    }

    [Theory]
    [InlineData("cmyk")]
    [InlineData("alpha")]
    public void DeblurTakesTheGivenNoiseAsItIsForValuesNoCurveConverts(string kind)
    {
        if (kind == "cmyk")
        {
            SameInBothSpaces(Square(new Cmyk8(5, 5, 5, 5), new Cmyk8(60, 30, 10, 20)));
        }
        else
        {
            SameInBothSpaces(Square(new Rgba8(0, 0, 0, 0), new Rgba8(0, 0, 0, 255)));
        }

        static Raster<T> Square<T>(T paper, T ink)
            where T : unmanaged, IPixelType<T>
        {
            Raster<T> raster = Raster.Create(48, 48, paper);
            for (int y = 16; y < 32; y++)
            {
                for (int x = 16; x < 32; x++)
                {
                    raster.SetPixel(x, y, ink);
                }
            }

            raster.Apply(o => o.Blur(1.5f), TestContext.Current.CancellationToken);
            return raster;
        }

        static void SameInBothSpaces<T>(Raster<T> blurred)
            where T : unmanaged, IPixelType<T>
        {
            using Raster<T> linear = blurred;
            using Raster<T> encoded = linear.Copy();
            linear.Apply(o => o.Deblur(PointSpread.Gaussian(1.5f), new DeblurOptions { Noise = 0.02f }), Ct);
            encoded.Apply(o => o.Deblur(PointSpread.Gaussian(1.5f), new DeblurOptions { Noise = 0.02f, ColorSpace = ColorSpace.Encoded }), Ct);
            for (int y = 0; y < 48; y++)
            {
                for (int x = 0; x < 48; x++)
                {
                    // A clear pixel's color says nothing.
                    if (encoded.GetPixel(x, y) is Rgba8 { A: 0 } && linear.GetPixel(x, y) is Rgba8 { A: 0 })
                    {
                        continue;
                    }

                    Assert.Equal(encoded.GetPixel(x, y), linear.GetPixel(x, y));
                }
            }
        }
    }

    [Fact]
    public void AZoomBlurAboutAVeryFarCenterStillBlurs()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(64, 8);
        for (int y = 0; y < 8; y++)
        {
            raster.SetPixel(32, y, new Gray8(255));
        }

        raster.Apply(o => o.ZoomBlur(1, new Vector2(1e10f, 0)), Ct);
        Assert.NotEqual(255, raster.GetPixel(32, 4).L);
    }

    [Theory]
    [InlineData(1e25f, 1)]
    [InlineData(2e16f, 0)]
    public void AVignetteFarFromTheImageCoversIt(float at, float radius)
    {
        using Raster<Rgba8> raster = Raster.Create(100, 100, Rgba8.White);
        raster.Apply(o => o.Vignette(radius, center: new Vector2(at, 0)), Ct);
        Assert.Equal(Rgba8.Black, raster.GetPixel(0, 0));
        Assert.Equal(Rgba8.Black, raster.GetPixel(99, 99));
    }

    [Fact]
    public void WhiteBalanceRaisesBlueAtLowTemperaturesWithAnyGreenTint()
    {
        foreach (float temperature in (float[])[1500, 2000, 3000])
        {
            for (float tint = 0; tint <= 1; tint += 0.25f)
            {
                using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
                raster.Apply(o => o.ApplyFilter(ColorFilter.WhiteBalance(temperature, tint)), Ct);
                Assert.True(raster.GetPixel(0, 0).B > 0.5f, $"{temperature} K, tint {tint}: {raster.GetPixel(0, 0)}");
            }
        }
    }

    [Fact]
    public void ASteppedCurveOnOneChannelLeavesTheOthers()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.3f, 2, -0.1f, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Posterize(4)), Ct);
        RgbaF32 p = raster.GetPixel(0, 0);
        Assert.Equal((2f, -0.1f), (p.G, p.B));
    }

    [Fact]
    public void FilteringOneChannelOfAnInfiniteSampleGivesTheFiltersValue()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(float.PositiveInfinity, 0.5f, 0.5f, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.SimulateColorBlindness(ColorVisionDeficiency.Protanopia)), Ct);
        RgbaF32 p = raster.GetPixel(0, 0);
        Assert.True(float.IsFinite(p.R));
        Assert.Equal(0.5f, p.G);
    }

    [Fact]
    public void AMatrixOnOneChannelLeavesTheOthersOfAFloatPicture()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.5f, 2, float.PositiveInfinity, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Brightness(0.5f)), Ct);
        Assert.Equal(new RgbaF32(0.25f, 2, float.PositiveInfinity, 1), raster.GetPixel(0, 0));
    }

    [Fact]
    public void MatricesOnTwoChannelsInTurnLeaveTheOthers()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.5f, 0.5f, float.NegativeInfinity, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Brightness(0.5f)).OnChannels(ColorChannels.Green, c => c.Brightness(0.5f)), Ct);
        Assert.Equal(new RgbaF32(0.25f, 0.25f, float.NegativeInfinity, 1), raster.GetPixel(0, 0));
    }

    [Fact]
    public void AMatrixOnOneChannelBeforeAFilterLeavesTheOthers()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.5f, 2, -1, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Brightness(0.5f)).OnChannels(ColorChannels.Red, c => c.Posterize(8)), Ct);
        RgbaF32 p = raster.GetPixel(0, 0);
        Assert.Equal((2f, -1f), (p.G, p.B));
    }

    [Fact]
    public void AMatrixOnOneChannelLeavesTheOthersOfAFloatPictureWithoutAlpha()
    {
        using Raster<RgbF32> raster = Raster.Create(1, 1, new RgbF32(0.5f, 2, float.PositiveInfinity));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Brightness(0.5f)), Ct);
        Assert.Equal(new RgbF32(0.25f, 2, float.PositiveInfinity), raster.GetPixel(0, 0));
    }

    [Fact]
    public void AFilterOnOneChannelReadsAnInfiniteOtherChannel()
    {
        using Raster<RgbaF32> raster = Raster.Create(1, 1, new RgbaF32(0.5f, float.PositiveInfinity, 0.5f, 1));
        raster.Apply(o => o.OnChannels(ColorChannels.Red, c => c.Brightness(0.5f).Posterize(5)), Ct);
        RgbaF32 p = raster.GetPixel(0, 0);
        Assert.Equal((0.25f, float.PositiveInfinity), (p.R, p.G));
    }

    [Fact]
    public void AdaptiveThresholdOfAFlatPictureIsFlatForLargeWindows()
    {
        using Raster<Gray8> raster = Raster.Create(600, 600, new Gray8(255));
        raster.Apply(o => o.AdaptiveThreshold(limit: 0, window: 257), Ct);
        Assert.Equal(raster.GetPixel(0, 0), raster.GetPixel(300, 300));
    }

    [Theory]
    [InlineData(DitherMode.FloydSteinberg)]
    [InlineData(DitherMode.Atkinson)]
    [InlineData(DitherMode.Riemersma)]
    public void ANaNSampleDoesNotSpreadThroughPosterize(DitherMode dither)
    {
        using Raster<RgbaF32> raster = Raster.Create(16, 16, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(0, 0, new RgbaF32(float.NaN, 0.5f, 0.5f, 1));
        raster.Apply(o => o.Posterize(4, dither), Ct);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                Assert.False(float.IsNaN(raster.GetPixel(x, y).R));
            }
        }
    }

    [Fact]
    public void AnInfiniteSampleNearAHoleStillLetsItFill()
    {
        using Raster<RgbaF32> raster = Raster.Create(64, 64, new RgbaF32(0.5f, 0.5f, 0.5f, 1));
        raster.SetPixel(22, 30, new RgbaF32(float.PositiveInfinity, 0.5f, 0.5f, 1));
        using Raster<Gray8> mask = Raster.Create<Gray8>(64, 64);
        foreach (int y in (int[])[30, 31])
        {
            mask.SetPixel(24, y, new Gray8(255));
            raster.SetPixel(24, y, new RgbaF32(0.9f, 0.9f, 0.9f, 1));
        }

        raster.Apply(o => o.Inpaint(new Mask(mask), new InpaintOptions { Method = InpaintMethod.Patch, PatchSize = 9 }), Ct);
        Assert.NotEqual(0.9f, raster.GetPixel(24, 30).G);
        Assert.NotEqual(0.9f, raster.GetPixel(24, 31).G);
    }

    [Fact]
    public void BilateralBlurWithATinyRangeSigmaKeepsThePicture()
    {
        using Raster<RgbaF32> raster = Raster.Create(9, 9, new RgbaF32(0.25f, 0.5f, 0.75f, 1));
        raster.SetPixel(4, 4, new RgbaF32(0.9f, 0.1f, 0.2f, 1));
        using Raster<RgbaF32> before = raster.Copy();
        raster.Apply(o => o.BilateralBlur(2, 1e-24f), Ct);
        for (int y = 0; y < 9; y++)
        {
            for (int x = 0; x < 9; x++)
            {
                RgbaF32 a = before.GetPixel(x, y), b = raster.GetPixel(x, y);
                Assert.Equal(a.R, b.R, 5);
                Assert.Equal(a.G, b.G, 5);
                Assert.Equal(a.B, b.B, 5);
            }
        }
    }

    [Fact]
    public void ANaNMaskSampleCoversNothing()
    {
        using Raster<GrayF32> mask = Raster.Create(2, 1, new GrayF32(float.NaN));
        using Raster<RgbaF32> raster = Raster.Create(2, 1, new RgbaF32(1, 1, 1, 1));
        raster.Apply(o => o.Within(new Mask(mask), s => s.FillColor(Rgba8.Black)), Ct);
        Assert.Equal(new RgbaF32(1, 1, 1, 1), raster.GetPixel(0, 0));
    }
}
