using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

public class ComposeEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void DrawArithmeticWithoutClampingLimitsOnlyToTheTypesRange()
    {
        using Raster<Rgba8> under = Raster.Create(1, 1, new Rgba8(50, 50, 50, 255));
        using Raster<Rgba8> top = Raster.Create(1, 1, new Rgba8(100, 100, 100, 255));
        under.Apply(o => o.DrawArithmetic(top, new Point(0, 0), 0, 1, 1, 0, clamp: false), Ct);
        Assert.Equal(new Rgba8(150, 150, 150, 255), under.GetPixel(0, 0));

        using Raster<PremulRgbaF32> premultiplied = Raster.Create(1, 1, new PremulRgbaF32(0.75f, 0.5f, 0.25f, 1));
        using Raster<PremulRgbaF32> added = Raster.Create(1, 1, new PremulRgbaF32(0.75f, 0.5f, 0.25f, 1));
        premultiplied.Apply(o => o.DrawArithmetic(added, new Point(0, 0), 0, 1, 1, 0, clamp: false), Ct);
        Assert.Equal(new PremulRgbaF32(1.5f, 1, 0.5f, 2), premultiplied.GetPixel(0, 0));

        using Raster<RgbaF32> wide = Raster.Create(1, 1, new RgbaF32(0.75f, 0.5f, 0.25f, 1));
        using Raster<RgbaF32> over = Raster.Create(1, 1, new RgbaF32(0.75f, 0.5f, 0.25f, 1));
        wide.Apply(o => o.DrawArithmetic(over, new Point(0, 0), 0, 1, 1, 0, clamp: false), Ct);
        Assert.Equal(new RgbaF32(1.5f, 1, 0.5f, 1), wide.GetPixel(0, 0));
    }

    [Fact]
    public void CompositorKeepsValuesAboveOneOnFloatRows()
    {
        RgbaF32[] row = [new(0, 0, 0, 1)];
        Compositor.Blend<RgbaF32>(BlendMode.Source, new RgbaF32(4, 4, 4, 1), row, [255]);
        Assert.Equal(new RgbaF32(4, 4, 4, 1), row[0]);

        row = [new(4, 4, 4, 1)];
        Compositor.Blend<RgbaF32>(BlendMode.Source, new RgbaF32(0, 0, 0, 1), row, [0]);
        Assert.Equal(new RgbaF32(4, 4, 4, 1), row[0]);
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("blend")]
    [InlineData("arithmetic")]
    [InlineData("copyAlpha")]
    public void DrawingARasterOntoItselfGivesEveryFrameTheSameOverlay(string step)
    {
        using Raster<Rgba8> raster = Raster.Create(4, 1, new Rgba8(0, 0, 0, 255));
        for (int x = 0; x < 4; x++)
        {
            raster.Row(0)[x] = new Rgba8((byte)(x * 60), 0, 0, (byte)(255 - (x * 40)));
        }

        raster.Frames.Add(raster.Frames[0]);
        raster.Apply(
            o => _ = step switch
            {
                "draw" => o.DrawImage(raster, new Point(1, 0), 0.5f),
                "blend" => o.DrawImage(raster, new Point(1, 0), BlendMode.Multiply),
                "arithmetic" => o.DrawArithmetic(raster, new Point(1, 0), 0, 0.5f, 0.5f, 0),
                _ => o.CopyAlpha(new Mask(raster) { Offset = new Point(1, 0) }),
            },
            Ct);
        Assert.Equal(raster.Frames[0].Row(0).ToArray(), raster.Frames[1].Row(0).ToArray());
    }

    [Fact]
    public void ReplaceColorAndDespillKeepTheInksOfTheOtherPixels()
    {
        using Raster<Cmyk8> raster = Raster.Create(2, 1, new Cmyk8(0, 255, 255, 0));
        raster.Row(0)[1] = new Cmyk8(128, 128, 128, 0);
        raster.Apply(o => o.ReplaceColor(new Rgba8(255, 0, 0, 255), new Rgba8(0, 0, 255, 255)), Ct);
        Assert.Equal(new Cmyk8(128, 128, 128, 0), raster.GetPixel(1, 0));
        Assert.NotEqual(new Cmyk8(0, 255, 255, 0), raster.GetPixel(0, 0));

        using Raster<Cmyk8> screen = Raster.Create(2, 1, new Cmyk8(255, 0, 255, 0));
        screen.Row(0)[1] = new Cmyk8(128, 128, 128, 0);
        screen.Apply(o => o.Despill(), Ct);
        Assert.Equal(new Cmyk8(128, 128, 128, 0), screen.GetPixel(1, 0));
        Assert.NotEqual(new Cmyk8(255, 0, 255, 0), screen.GetPixel(0, 0));
    }

    [Fact]
    public void FloodFillStopsWhenCancelledWhileItRuns()
    {
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        CancelOnAllocate memory = new(cancel);
        EgamiContext context = EgamiContext.Default with { Memory = memory };
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(100, 100, context);
        memory.Armed = true;
        Assert.ThrowsAny<OperationCanceledException>(() => raster.Apply(o => o.FloodFill(new Point(0, 0), new Rgba8(255, 0, 0, 255)), cancel.Token));
        Assert.Equal(default, raster.GetPixel(99, 99));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void FloodFillOfACheckerboardFinishesQuickly()
    {
        using Raster<Rgba8> raster = Checkerboard(2000);
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(10));
        raster.Apply(o => o.FloodFill(new Point(0, 0), new Rgba8(255, 0, 0, 255), 0, Connectivity.Eight), cancel.Token);
        Assert.False(cancel.IsCancellationRequested);
    }

    [Theory]
    [InlineData(Connectivity.Four)]
    [InlineData(Connectivity.Eight)]
    public void FloodFillFollowsACheckerboard(Connectivity connectivity)
    {
        using Raster<Rgba8> raster = Checkerboard(65);
        raster.Apply(o => o.FloodFill(new Point(0, 0), new Rgba8(255, 0, 0, 255), 0, connectivity), Ct);
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                bool filled = connectivity == Connectivity.Eight ? ((x + y) & 1) == 0 : x == 0 && y == 0;
                Assert.Equal(filled, raster.GetPixel(x, y) == new Rgba8(255, 0, 0, 255));
            }
        }
    }

    [Fact]
    public void FloodFillOfAFlatPictureNeedsLittleMoreThanTwoBitsAPixel()
    {
        Recording memory = new();
        using Raster<Gray8> raster = Raster.Create<Gray8>(1000, 1000);
        using System.Buffers.IMemoryOwner<byte> region = Egami.Operations.Compose.FloodFill.Region(raster.Frames[0].Plane, new Point(0, 0), 0, Connectivity.Four, memory, Ct);
        Assert.InRange(memory.Bytes, 250_000, 260_000);
    }

    private static Raster<Rgba8> Checkerboard(int size)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(size, size);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                raster.Row(y)[x] = ((x + y) & 1) == 0 ? new Rgba8(0, 0, 0, 255) : new Rgba8(255, 255, 255, 255);
            }
        }

        return raster;
    }

    private sealed class Recording : IPixelMemorySource
    {
        public long Bytes { get; private set; }

        public int MaxBlockBytes => int.MaxValue;

        public System.Buffers.IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Bytes += byteLength;
            return PooledPixelMemorySource.Shared.Allocate(byteLength, clear);
        }
    }

    private sealed class CancelOnAllocate(CancellationTokenSource cancel) : IPixelMemorySource
    {
        public bool Armed { get; set; }

        public int MaxBlockBytes => int.MaxValue;

        public System.Buffers.IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            if (Armed)
            {
                cancel.Cancel();
            }

            return PooledPixelMemorySource.Shared.Allocate(byteLength, clear);
        }
    }
}
