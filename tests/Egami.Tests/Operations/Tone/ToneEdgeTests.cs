using Egami.Formats.Gif;
using Egami.Operations;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations.Tone;

public class ToneEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    public void GammaInAFusedChainReadsDeepShadowsExactly(int value)
    {
        using Raster<Rgba16> alone = Raster.Create(1, 1, new Rgba16((ushort)value, (ushort)value, (ushort)value, 65535));
        using Raster<Rgba16> chained = Raster.Create(1, 1, new Rgba16((ushort)value, (ushort)value, (ushort)value, 65535));
        alone.Apply(o => o.Gamma(2.2f), Ct);
        chained.Apply(o => o.Gamma(2.2f).Saturation(1.2f), Ct);
        Assert.InRange(chained.GetPixel(0, 0).R, alone.GetPixel(0, 0).R - 2, alone.GetPixel(0, 0).R + 2);

        float small = value / 65535f;
        using Raster<RgbaF32> floats = Raster.Create(1, 1, new RgbaF32(small, small, small, 1));
        floats.Apply(o => o.Gamma(2.2f), Ct);
        Assert.Equal(MathF.Pow(small, 1 / 2.2f), floats.GetPixel(0, 0).R, 1e-4f);
    }

    [Fact]
    public void ClaheGivesEveryClippedCountBackToTheHistogram()
    {
        // Two pixels in every eighth bin of L*: each at the clip limit, with the excess belonging to the bins between.
        using Raster<RgbaF32> raster = Raster.Create(8, 8, new RgbaF32(0, 0, 0, 1));
        for (int i = 0; i < 64; i++)
        {
            float v = Encoded(((i / 2 * 8) + 0.5f) * 100 / 255);
            raster.SetPixel(i % 8, i / 8, new RgbaF32(v, v, v, 1));
        }

        raster.Apply(o => o.Clahe(1, 1, 2, 256), Ct);
        Assert.True(raster.GetPixel(7, 7).R > 0.98f, $"{raster.GetPixel(7, 7).R}");
    }

    [Theory]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NaN)]
    public void LocalContrastAndAdaptiveThresholdKeepANonFiniteSampleLocal(float sample)
    {
        foreach (Action<RasterOps> operation in new Action<RasterOps>[] { o => o.LocalContrast(), o => o.AdaptiveThreshold() })
        {
            using Raster<RgbaF32> clean = Ramp(64);
            using Raster<RgbaF32> spoiled = Ramp(64);
            spoiled.SetPixel(10, 10, new RgbaF32(sample, sample, sample, 1));
            clean.Apply(operation, Ct);
            spoiled.Apply(operation, Ct);
            Assert.Equal(clean.GetPixel(50, 10), spoiled.GetPixel(50, 10));
            Assert.Equal(clean.GetPixel(10, 50), spoiled.GetPixel(10, 50));
            Assert.Equal(clean.GetPixel(60, 60), spoiled.GetPixel(60, 60));
        }
    }

    [Fact]
    public void AMeasuredStepInAScopeCountsItsCopiesAgainstTheBudget()
    {
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 6_000_000 } };
        using Raster<Rgba8> raster = Raster.Create(1000, 1000, new Rgba8(60, 90, 120, 255), context);

        // Nothing runs before the measured step, so it measures the frame itself.
        raster.Apply(o => o.Within(new Rect(0, 0, 10, 10), s => s.AutoLevel()), Ct);

        // With a step before each scope's own, both scopes measure a copy of the 4 MB frame at once.
        Assert.Throws<LimitExceededException>(() => raster.Apply(
            o => o.Within(new Rect(0, 0, 10, 10), s => s.Invert().Within(new Rect(0, 0, 8, 8), t => t.Invert().AutoLevel())), Ct));
    }

    [Theory]
    [InlineData(DitherMode.Atkinson)]
    [InlineData(DitherMode.Riemersma)]
    public void PosterizeDiffusionHoldsNoCopyOfTheFrame(DitherMode dither)
    {
        using Raster<Gray8> raster = Raster.Create(1801, 1201, new Gray8(100));
        long before = GC.GetAllocatedBytesForCurrentThread();
        raster.Apply(o => o.Posterize(4, dither), Ct);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4_000_000, $"{GC.GetAllocatedBytesForCurrentThread() - before}");
    }

    [Fact]
    public void ToRasterShowsThePaletteTransparentEntryAsSaveWritesIt()
    {
        Palette palette = Palette.FromColors([new(1, 2, 3, 255), new(4, 5, 6, 255), new(7, 8, 9, 255)], transparentIndex: 1);
        using IndexedImage image = IndexedImage.Create(2, 1, palette, [0, 1]);
        using Raster<Rgba8> raster = image.ToRaster();
        Assert.Equal(new Rgba8(1, 2, 3, 255), raster.GetPixel(0, 0));
        Assert.Equal(0, raster.GetPixel(1, 0).A);
    }

    [Fact]
    public void ATwoColorPaletteCountsItsTransparentEntry()
    {
        using Raster<Rgba8> raster = Raster.Create(4, 1, new Rgba8(0, 0, 0, 0));
        raster.SetPixel(1, 0, new Rgba8(255, 0, 0, 255));
        raster.SetPixel(2, 0, new Rgba8(0, 255, 0, 255));
        raster.SetPixel(3, 0, new Rgba8(0, 0, 255, 255));
        using MemoryStream stream = new();
        raster.Save(stream, GifFormat.Info, new GifWriterOptions { Palette = new PaletteOptions { MaxColors = 2 } });
        using IndexedImage saved = IndexedImage.Load(stream.ToArray());
        Assert.Equal(2, saved.Palette.Count);
    }

    [Fact]
    public void ColorsSharingAHistogramCellStillFillThePalette()
    {
        // 4,096 dark colors, all below 16 in every channel.
        using Raster<Rgba8> raster = Raster.Create(64, 64, new Rgba8(0, 0, 0, 255));
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                raster.SetPixel(x, y, new Rgba8((byte)(x & 15), (byte)(y & 15), (byte)((x >> 4) + (4 * (y >> 4))), 255));
            }
        }

        using IndexedImage indexed = raster.ToIndexed(new PaletteOptions { Dither = DitherMode.None });
        Assert.Equal(256, indexed.Palette.Count);
        using Raster<Rgba8> back = indexed.ToRaster();
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                Assert.InRange(back.GetPixel(x, y).R - raster.GetPixel(x, y).R, -3, 3);
                Assert.InRange(back.GetPixel(x, y).G - raster.GetPixel(x, y).G, -3, 3);
                Assert.InRange(back.GetPixel(x, y).B - raster.GetPixel(x, y).B, -3, 3);
            }
        }
    }

    /// <summary>The sRGB value whose L* is <paramref name="lightness"/>.</summary>
    private static float Encoded(float lightness)
    {
        double y = lightness > 8 ? Math.Pow((lightness + 16) / 116.0, 3) : lightness / 903.3;
        return (float)(y <= 0.0031308 ? 12.92 * y : (1.055 * Math.Pow(y, 1 / 2.4)) - 0.055);
    }

    private static Raster<RgbaF32> Ramp(int size)
    {
        Raster<RgbaF32> raster = Raster.Create<RgbaF32>(size, size);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float v = (x + y) % 8 / 8f;
                raster.SetPixel(x, y, new RgbaF32(v, v, v, 1));
            }
        }

        return raster;
    }
}
