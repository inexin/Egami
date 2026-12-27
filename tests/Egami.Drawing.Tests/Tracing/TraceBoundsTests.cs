using Egami.Drawing.Tracing;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Tracing;

/// <summary>Tracing large or unusual pictures: long strokes, many junctions, noise, long runs and transparency.</summary>
public class TraceBoundsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AStrokeKeepsItsShapePastAHundredThousandPoints()
    {
        using Raster<Gray8> raster = Raster.Create(120_000, 24, new Gray8(255));
        for (int x = 2; x < 119_998; x++)
        {
            // A level line with one bump near its far end.
            int y = 18 - Math.Max(0, 12 - Math.Abs(x - 110_000));
            raster.Row(y)[x] = new Gray8(0);
        }

        TraceResult result = raster.Trace(CenterlineTraceTests.Centerline);

        Assert.InRange(Assert.Single(result.Shapes).Path.Bounds.Y, 4, 9);
    }

    [Fact]
    public void JoiningManyJunctionsAllocatesInProportionToThem()
    {
        // A line with a tooth every fourth pixel, all of whose junctions are close enough to become one.
        const int width = 16_000, height = 10;
        byte[] skeleton = new byte[width * height];
        for (int x = 1; x < width - 1; x++)
        {
            skeleton[width + x] = 1;
            if (x % 4 == 0)
            {
                for (int y = 2; y < 8; y++)
                {
                    skeleton[(y * width) + x] = 1;
                }
            }
        }

        double[] toPaper = new double[skeleton.Length];
        Array.Fill(toPaper, 1e9);
        CenterlineTracer.Graph graph = CenterlineTracer.Graph.Build(skeleton, width, height, Ct);

        long before = GC.GetAllocatedBytesForCurrentThread();
        graph.MergeJunctions(toPaper, Ct);
        List<CenterlineTracer.Chain> chains = graph.Chains(Ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(chains.Count, 1000, 8100);
        Assert.InRange(allocated, 0, 20_000_000);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => CenterlineTracer.Graph.Build(skeleton, width, height, Ct).MergeJunctions(toPaper, cancelled.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PixelArtRefusesAnOutlineThatWouldNotFitInTheByteLimit(bool exact)
    {
        using Raster<Gray8> checkerboard = Raster.Create(256, 256, new Gray8(0));
        for (int y = 0; y < 256; y++)
        {
            for (int x = y & 1; x < 256; x += 2)
            {
                checkerboard.Row(y)[x] = new Gray8(255);
            }
        }

        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 10_000_000 } };

        LimitExceededException exceeded = Assert.Throws<LimitExceededException>(() => checkerboard.Trace(TraceOptions.PixelArt with { Exact = exact }, context));

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), exceeded.LimitName);
    }

    [Fact]
    public void PixelArtKeepsAJunctionAtTheEndOfALongRun()
    {
        using Raster<Rgba8> raster = Raster.Create(12_000, 4, new Rgba8(0, 0, 255, 255));
        for (int y = 0; y < 4; y++)
        {
            raster.Row(y)[..100].Fill(new Rgba8(255, 0, 0, 255));
        }

        TraceResult result = raster.Trace(TraceOptions.PixelArt with { Layering = TraceLayering.Abutting });

        TracedShape red = Assert.Single(result.Shapes, s => s.Color == new Rgba8(255, 0, 0, 255));
        Assert.InRange(red.Path.Bounds.Width, 99, 102);
    }

    [Theory]
    [InlineData(TraceMode.BlackAndWhite)]
    [InlineData(TraceMode.Centerline)]
    public void TheAutomaticThresholdCountsTransparentPaper(TraceMode mode)
    {
        using Raster<Rgba8> raster = Raster.Create(60, 20, default(Rgba8));
        using Raster<Rgba16> deep = Raster.Create(60, 20, default(Rgba16));
        for (int y = 5; y < 8; y++)
        {
            raster.Row(y)[5..25].Fill(new Rgba8(0, 0, 0, 255));
            raster.Row(y)[35..55].Fill(new Rgba8(100, 100, 100, 255));
            deep.Row(y)[5..25].Fill(new Rgba16(0, 0, 0, 65535));
            deep.Row(y)[35..55].Fill(new Rgba16(25700, 25700, 25700, 65535));
        }

        TraceOptions options = new() { Mode = mode, IgnoreWhite = true };

        Assert.Equal(2, raster.Trace(options).Shapes.Count);
        Assert.Equal(2, deep.Trace(options).Shapes.Count);
    }

    [Fact]
    public void ASingleLightInkOnTransparencyIsTraced()
    {
        using Raster<Rgba8> raster = Raster.Create(30, 30, default(Rgba8));
        for (int y = 5; y < 25; y++)
        {
            raster.Row(y)[5..25].Fill(new Rgba8(255, 165, 0, 255));
        }

        Assert.Single(raster.Trace(TraceOptions.BlackAndWhite with { IgnoreWhite = true }).Shapes);
    }
}
