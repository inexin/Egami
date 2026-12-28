using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>After a chain fails part way, the raster's size is still the size of its frames.</summary>
public class FailedApplyTests
{
    [Fact]
    public void AMeasuredChainThatFailsAfterAResizeLeavesSizeAndRowsAlike()
    {
        using Raster<Rgba8> raster = Raster.Create(100, 100, new Rgba8(7, 7, 7, 255));
        Assert.Throws<ArgumentOutOfRangeException>(() => raster.Apply(ops => ops.Resize(50, 100).AutoLevel().Crop(new Rect(60, 0, 10, 10)), TestContext.Current.CancellationToken));
        AssertAlike(raster);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChainThatFailsOnTheSecondFrameKeepsEveryFrameAlike(bool measured)
    {
        using Raster<Rgba8> raster = Raster.Create(100, 100, new Rgba8(7, 7, 7, 255));
        using (Raster<Rgba8> second = Raster.Create(100, 100, new Rgba8(9, 9, 9, 255)))
        {
            raster.Frames.Add(second.Frames[0]);
        }

        Assert.Throws<InvalidOperationException>(() => raster.Apply(ops =>
        {
            ops.Resize(50, 80);
            if (measured)
            {
                ops.AutoLevel();
            }

            ops.Add(new FailsOnItsSecondRun());
        }, TestContext.Current.CancellationToken));
        AssertAlike(raster);
    }

    [Fact]
    public void AChainWithAFrameStepThatFailsLeavesTheRasterUsable()
    {
        using Raster<Rgba8> raster = Raster.Create(100, 100, new Rgba8(7, 7, 7, 255));
        using (Raster<Rgba8> second = Raster.Create(100, 100, new Rgba8(9, 9, 9, 255)))
        {
            raster.Frames.Add(second.Frames[0]);
            raster.Frames.Add(second.Frames[0]);
        }

        static void Chain(RasterOps ops) => ops.Resize(50, 50).Reverse().Add(new FailsOnItsSecondRun());
        Assert.Throws<InvalidOperationException>(() => raster.Apply(Chain, TestContext.Current.CancellationToken));
        AssertAlike(raster);
        raster.Apply(o => o.Invert(), TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => raster.Derive(Chain, TestContext.Current.CancellationToken));
        AssertAlike(raster);
    }

    private static void AssertAlike(Raster<Rgba8> raster)
    {
        foreach (Frame<Rgba8> frame in raster.Frames)
        {
            for (int y = 0; y < raster.Height; y++)
            {
                Assert.Equal(raster.Width, frame.Row(y).Length);
            }
        }
    }

    private sealed class FailsOnItsSecondRun : IRasterOperation
    {
        private int _runs;

        public Size OutputSize(Size input) => input;

        public void Run<TPixel>(OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            if (++_runs == 2)
            {
                throw new InvalidOperationException("The second frame.");
            }

            for (int y = 0; y < input.Source.Height; y++)
            {
                input.Source.Row(y).CopyTo(input.Destination.Row(y));
            }
        }
    }
}
