using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Frame delays that are fractional, very short or very long.</summary>
public class AnimationDelayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Raster<Rgba8> Animation(params (int Gray, TimeSpan Delay)[] frames)
    {
        Raster<Rgba8> raster = Raster.Create(4, 4, Gray(frames[0].Gray));
        raster.Frames[0].Metadata.Delay = frames[0].Delay;
        foreach ((int gray, TimeSpan delay) in frames[1..])
        {
            using Raster<Rgba8> frame = Raster.Create(4, 4, Gray(gray));
            raster.Frames.Add(new Frame<Rgba8>(frame.Frames[0].Plane, new FrameMetadata { Delay = delay }));
        }

        return raster;
    }

    private static Rgba8 Gray(int v) => new((byte)v, (byte)v, (byte)v, 255);

    private static TimeSpan Ms(double ms) => TimeSpan.FromTicks((long)Math.Round(ms * TimeSpan.TicksPerMillisecond));

    private static TimeSpan[] Delays(Raster raster) => [.. Enumerable.Range(0, raster.FrameCount).Select(i => raster.FrameMetadataAt(i).Delay)];

    [Fact]
    public void TheLongestDelaysAreHeldWhenAddedOrDivided()
    {
        using Raster<Rgba8> merged = Animation((1, TimeSpan.MaxValue), (1, TimeSpan.MaxValue));
        merged.Apply(o => o.MergeDuplicates(), Ct);
        Assert.Equal([TimeSpan.MaxValue], Delays(merged));

        using Raster<Rgba8> speed = Animation((1, TimeSpan.MaxValue), (2, Ms(100)));
        speed.Apply(o => o.ChangeSpeed(1), Ct);
        Assert.Equal([TimeSpan.MaxValue, Ms(100)], Delays(speed));

        using Raster<Rgba8> slow = Animation((1, Ms(100)), (2, TimeSpan.Zero));
        slow.Apply(o => o.ChangeSpeed(1e-20), Ct);
        Assert.Equal([TimeSpan.MaxValue, TimeSpan.Zero], Delays(slow));
    }

    [Fact]
    public void RetimeEndsWithNoEmptyFrame()
    {
        using Raster<Rgba8> raster = Animation([.. Enumerable.Range(0, 60).Select(i => (i * 4, TimeSpan.FromTicks(166_667)))]);
        raster.Apply(o => o.Retime(30), Ct);
        Assert.All(Delays(raster), d => Assert.InRange(d, Ms(33), Ms(34)));
        Assert.Equal(1000, Delays(raster).Sum(d => d.TotalMilliseconds), 1.0);
    }

    [Fact]
    public void RetimeToATinyRateKeepsTheFirstFrameForTheWholeDuration()
    {
        using Raster<Rgba8> raster = Animation((10, Ms(100)), (20, Ms(200)));
        raster.Apply(o => o.Retime(1e-306), Ct);
        Assert.Equal([Ms(300)], Delays(raster));
    }

    [Fact]
    public void ADrawnAnimationKeepsTheTotalDuration()
    {
        using Raster<Rgba8> raster = Animation((10, Ms(10_000)), (20, Ms(10_000)));
        using Raster<Rgba8> overlay = Animation((100, TimeSpan.FromTicks(333_333)), (200, TimeSpan.FromTicks(333_333)));
        raster.Apply(o => o.DrawAnimation(overlay, new Point(0, 0)), Ct);
        Assert.Equal(20_000, Delays(raster).Sum(d => d.TotalMilliseconds), 1.0);
    }

    [Theory]
    [InlineData(100, 2, 96)]
    [InlineData(1000, 4, 100)]
    public void AVeryShortOverlayDoesNotStayToTheNextCut(int baseDelay, int overlayDelay, int start)
    {
        using Raster<Rgba8> raster = Animation((10, Ms(baseDelay)), (20, Ms(baseDelay)));
        using Raster<Rgba8> overlay = Animation((100, Ms(overlayDelay)), (200, Ms(overlayDelay)));
        raster.Apply(o => o.DrawAnimation(overlay, new Point(0, 0), new AnimationOverlayOptions { Start = Ms(start), Repeat = 1 }), Ct);
        int[] grays = [.. Enumerable.Range(0, raster.FrameCount).Select(i => (int)raster.Frames[i].Plane.Row(0)[0].R)];
        TimeSpan[] delays = Delays(raster);
        Assert.Contains(20, grays);
        for (int i = 0; i < grays.Length; i++)
        {
            if (grays[i] is 100 or 200)
            {
                Assert.InRange(delays[i], Ms(0), Ms(14));
            }
        }

        Assert.Equal(2 * baseDelay, delays.Sum(d => d.TotalMilliseconds), 1.0);
    }
}
