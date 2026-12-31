using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Frame timing steps on delays far longer, far shorter or emptier than usual.</summary>
public class AnimationTimingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Raster<Rgba8> Animation(double[] delays, int side = 1, EgamiContext? context = null)
    {
        Raster<Rgba8> raster = Raster.Create(side, side, new Rgba8(0, 0, 0, 255), context);
        raster.Frames[0].Metadata.Delay = TimeSpan.FromMilliseconds(delays[0]);
        for (int i = 1; i < delays.Length; i++)
        {
            using Raster<Rgba8> frame = Raster.Create(side, side, new Rgba8((byte)i, 0, 0, 255));
            raster.Frames.Add(new Frame<Rgba8>(frame.Frames[0].Plane, new FrameMetadata { Delay = TimeSpan.FromMilliseconds(delays[i]) }));
        }

        return raster;
    }

    private static double[] Delays(Raster raster) => [.. Enumerable.Range(0, raster.FrameCount).Select(i => raster.FrameMetadataAt(i).Delay.TotalMilliseconds)];

    [Fact]
    [Trait("Category", "Timing")]
    public async Task RetimeTakesAsLongAsThereAreFramesNotTicks()
    {
        using Raster<Rgba8> animation = Animation([5e10, 0, 5e10]);
        await Task.Run(() => animation.Apply(o => o.Retime(1000), Ct), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal([5e10, 5e10], Delays(animation));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task RetimeEndsOnTheLongestDelays()
    {
        using Raster<Rgba8> animation = Animation(new double[200]);
        for (int i = 0; i < 199; i++)
        {
            animation.Frames[i].Metadata.Delay = TimeSpan.MaxValue;
        }

        await Task.Run(() => animation.Apply(o => o.Retime(50), Ct), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.InRange(animation.FrameCount, 1, 200);
        Assert.All(Enumerable.Range(0, animation.FrameCount), i => Assert.True(animation.FrameMetadataAt(i).Delay >= TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void DrawingOverFramesWithNoDelayKeepsThem(int frames)
    {
        using Raster<Rgba8> background = Animation(new double[frames], 4);
        using Raster<Rgba8> sticker = Animation([0], 2);
        sticker.Row(0)[0] = new Rgba8(0, 255, 0, 255);
        using Raster<Rgba8> derived = background.Derive(o => o.DrawAnimation(sticker, new Point(0, 0)), Ct);
        background.Apply(o => o.DrawAnimation(sticker, new Point(0, 0)), Ct);
        foreach (Raster<Rgba8> result in new[] { derived, background })
        {
            Assert.Equal(frames, result.FrameCount);
            Assert.Equal(new Rgba8(0, 255, 0, 255), result.Row(0)[0]);
        }
    }

    [Fact]
    public void DrawingAShortLoopOverLongFramesStopsAtTheFrameLimit()
    {
        EgamiContext tight = EgamiContext.Default with { MaxParallelism = 1, Limits = SafetyLimits.Default with { MaxFrames = 100 } };
        using Raster<Rgba8> background = Animation([1_000_000, 1_000_000], context: tight);
        using Raster<Rgba8> sticker = Animation([1, 1]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => background.Apply(o => o.DrawAnimation(sticker, new Point(0, 0)), Ct));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1 << 20, $"{allocated} bytes");
        Assert.Equal(2, background.FrameCount);
    }
}
