using Egami.Formats.Jxl;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What a frame's size, patches, splines, LF frame, coefficient orders and duration are held to.</summary>
public class JxlFeatureBoundsTests
{
    [Fact]
    public void APatchIsCheckedBeforeAnythingItsSizeIsAllocated()
    {
        JxlPatch[] patches = [new(0, 0, 0, 20_000_000, 0, [new(0, 0, [new(JxlPatchBlendMode.Add, 0, false)])])];
        JxlPlanes frame = Planes(8, 8);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<CorruptDataException>(() => JxlFeatures.ApplyPatches(frame, patches, [null, null, null, null], new JxlImageHeader()));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void PatchesMayNotPasteFarMoreThanTheFrameHolds()
    {
        JxlPatchTarget target = new(0, 0, [new(JxlPatchBlendMode.Add, 0, false)]);
        JxlPatch[] patches = [new(0, 0, 0, 64, 64, [.. Enumerable.Repeat(target, 20_000)])];
        JxlReference reference = new(Planes(64, 64), true, 0, 0);

        Assert.Throws<CorruptDataException>(() => JxlFeatures.ApplyPatches(Planes(64, 64), patches, [reference, null, null, null], new JxlImageHeader()));
    }

    [Fact]
    public void ALongSplineWithoutColorCountsItsLength()
    {
        (long X, long Y)[] points = [.. Enumerable.Range(0, 1000).Select(i => (i % 2 == 0 ? 0L : 8_000_000L, 0L))];
        JxlSplines splines = new([new JxlQuantSpline(points, 999 * 8_000_000L, Coefficients(), new int[32])], 0);

        Assert.False(JxlFeatures.SplineAreaFits(splines, 0, 1, 64 * 64));
    }

    [Fact]
    public void AWideSplineDoesNotWrapToNothing()
    {
        int[][] color = Coefficients();
        color[1][0] = 8;
        int[] sigma = new int[32];
        sigma[0] = int.MaxValue;
        JxlSplines splines = new([new JxlQuantSpline([(0, 0), (100, 0)], 100, color, sigma)], 0);

        Assert.False(JxlFeatures.SplineAreaFits(splines, 0, 1, 64 * 64));
    }

    [Theory]
    [InlineData(32_767)]
    [InlineData(32_768)]
    public void AHugeQuantAdjustmentDoesNotWrapTheAreaToNothing(int length)
    {
        int[] sigma = [.. Enumerable.Repeat(134_217_727, 32)];
        JxlSplines splines = new([new JxlQuantSpline([(0, 0), (length, 0)], length, Coefficients(), sigma)], -(1 << 30));

        Assert.False(JxlFeatures.SplineAreaFits(splines, 0, 1, 64 * 64));
    }

    [Fact]
    public void ABrightSplineIsHeldToThePixelsItDraws()
    {
        // The estimate takes the logarithm of the color; each sample reaches as far as the color itself says. The planes are
        // empty, as the refusal comes before any pixel is drawn.
        int[] sigma = new int[32], color = new int[32];
        sigma[0] = 1;
        color[0] = 1 << 30;
        JxlSplines splines = new([new JxlQuantSpline([(0, 512), (1023, 512)], 1023, [new int[32], color, new int[32]], sigma)], 0);
        Assert.True(JxlFeatures.SplineAreaFits(splines, 0, 1, 1024 * 1024));

        CorruptDataException e = Assert.Throws<CorruptDataException>(
            () => JxlFeatures.RenderSplines(new JxlPlanes(1024, 1024, [[], [], []]), splines, 0, 1, new JxlParallel(1, TestContext.Current.CancellationToken)));
        Assert.Contains("far more pixels", e.Message);
    }

    [Fact]
    public void WideSoftSplinesWithinTheAreaLimitAreDrawn()
    {
        const int Size = 1024;
        int[] sigma = new int[32], luma = new int[32];
        sigma[0] = 60;
        luma[0] = 10;
        JxlSplines splines = new([.. Enumerable.Range(0, 30).Select(i => new JxlQuantSpline([(12, 80 + (i * 29)), (1012, 80 + (i * 29))], 1000, [new int[32], luma, new int[32]], sigma))], 0);
        Assert.True(JxlFeatures.SplineAreaFits(splines, 0, 1, Size * Size));
        float[][] planes = [new float[Size * Size], new float[Size * Size], new float[Size * Size]];

        JxlFeatures.RenderSplines(new JxlPlanes(Size, Size, planes), splines, 0, 1, new JxlParallel(4, TestContext.Current.CancellationToken));

        Assert.NotEqual(0, planes[1][(80 * Size) + 500]);
    }

    [Fact]
    public void ALargeAreaEstimateDoesNotRaiseThePixelsASmallFrameAllows()
    {
        // Each sample covers the whole frame. The planes are empty, as the refusal comes before any pixel is drawn.
        int[] sigma = new int[32];
        sigma[0] = 100;
        JxlSplines splines = new([.. Enumerable.Range(0, 8000).Select(_ => new JxlQuantSpline([(12, 32), (52, 32)], 40, Coefficients(), sigma))], 0);
        Assert.True(JxlFeatures.SplineAreaFits(splines, 0, 1, 64 * 64));

        CorruptDataException e = Assert.Throws<CorruptDataException>(
            () => JxlFeatures.RenderSplines(new JxlPlanes(64, 64, [[], [], []]), splines, 0, 1, new JxlParallel(1, TestContext.Current.CancellationToken)));
        Assert.Contains("far more pixels", e.Message);
    }

    [Theory]
    [InlineData(1L << 25, 0L)]
    [InlineData(0L, 1L << 23)]
    public void ASplineFarFromTheOriginIsRefused(long x, long y)
    {
        JxlSplines splines = new([new JxlQuantSpline([(x, y), (x + 100, y)], 100, Coefficients(), new int[32])], 0);
        JxlBitWriter w = new();
        JxlSplineSearch.Write(w, splines);
        w.ZeroPadToByte();
        byte[] data = w.ToArray();

        Assert.Throws<CorruptDataException>(() => JxlFeatures.ReadSplines(new JxlBitReader(data, 0, data.Length), new JxlFrameHeader { Width = 64, Height = 64 }));
    }

    [Fact]
    public void AFrameDurationLongerThanATimeSpanIsCapped()
    {
        JxlImageHeader image = new() { Animation = new JxlAnimation(1, 1024, 0, false) };

        Assert.Equal(TimeSpan.MaxValue, JxlImageDecoder.Delay(new JxlFrameHeader { Duration = uint.MaxValue }, image));
    }

    [Fact]
    public void AnLfFrameOfTheWrongSizeIsRefused()
    {
        JxlBitWriter w = new();
        w.Write(0, 13); // global scale
        w.Write(0, 2); // LF quantizer
        w.Write(1, 1); // the default block context map
        w.Write(1, 1); // the default chroma from luma
        w.ZeroPadToByte();
        byte[] bits = w.ToArray();
        JxlVarDctGlobal global = JxlVarDctGlobal.Read(new JxlBitReader(bits, 0, bits.Length));
        JxlVarDct varDct = new(new JxlImageHeader { Width = 64, Height = 64 }, new JxlFrameHeader { Width = 64, Height = 64 }, global,
            [1, 1, 1], SafetyLimits.Default, keepCoefficients: false);

        Assert.Throws<CorruptDataException>(() => varDct.PrepareDirect([new float[16], new float[16], new float[16]]));
    }

    [Fact]
    public void APreviewOfAPartlyArrivedSubsampledJpegIsDrawn()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "jxl", "jpeg-duck-420.jxl"));
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        Raster<Rgb8>? preview = null;
        try
        {
            for (int at = 0; at < data.Length; at += 997)
            {
                decoder.Append(data.AsSpan(at, Math.Min(997, data.Length - at)));
                if (decoder.HeaderRead)
                {
                    preview ??= Raster.Create<Rgb8>(decoder.Info.Width, decoder.Info.Height);
                    decoder.RenderPreview(preview);
                }
            }

            Assert.NotNull(preview);
        }
        finally
        {
            preview?.Dispose();
        }
    }

    [Fact]
    public void AFrameBeyondTheLimitsIsRefused()
    {
        using MemoryStream file = new();
        using JxlLayer small = new(Raster.Create<Rgb8>(64, 64));
        using JxlLayer large = new(Raster.Create<Rgb8>(3000, 3000));
        JxlWriter.WriteLayers(file, 64, 64, [small, large], new JxlWriterOptions { Lossless = true, Effort = 3 }, EgamiContext.Default);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1_000_000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file.ToArray(), context));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Fact]
    public void DecodingPlanesCountAgainstTheMemoryBudget()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(2048, 2048);
        using MemoryStream file = new();
        raster.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 3 });

        // The raster is 4 MB and the integer plane decoded for it 16 MB.
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 10_000_000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file.ToArray(), context));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LargeCoefficientOrdersAreReadQuickly()
    {
        // A permutation of 65,536 entries whose every Lehmer value is 0, coded in no bits a value.
        const int Size = 65_536, Skip = Size / 64, End = Size - Skip, Orders = 24;
        List<JxlToken> tokens = [];
        for (int o = 0; o < Orders; o++)
        {
            tokens.Add(new JxlToken(7, End));
            tokens.Add(new JxlToken(0, 0));
            tokens.AddRange(Enumerable.Repeat(new JxlToken(0, 0), End - 1));
        }

        JxlBitWriter w = new();
        JxlEntropyCode code = JxlEntropyCode.Write(w, new JxlHistogramParams(), 8, [tokens]);
        code.WriteTokens(w, tokens);
        w.ZeroPadToByte();
        byte[] stream = w.ToArray();
        JxlBitReader r = new(stream, 0, stream.Length);
        JxlEntropyDecoder decoder = JxlEntropyDecoder.Read(r, 8);
        decoder.Begin(r);

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        for (int o = 0; o < Orders; o++)
        {
            int[] permutation = decoder.ReadPermutation(r, Size, Skip);
            Assert.Equal(Enumerable.Range(0, Size), permutation);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
    }

    private static int[][] Coefficients() => [new int[32], new int[32], new int[32]];

    private static JxlPlanes Planes(int width, int height) => new(width, height, [new float[width * height], new float[width * height], new float[width * height]]);
}
