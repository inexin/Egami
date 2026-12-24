using Egami.AnimationFrameDrawing;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Errors from frames drawn at the same time.</summary>
public class AnimationFrameErrorTests
{
    [Fact]
    public void ALimitBrokenByTwoFramesAtOnceIsOneLimitException()
    {
        using var both = new Barrier(2);
        FramePlan plan = FramePlan.Of(TimeSpan.Zero, 3 * TimeSpan.TicksPerSecond, 1, endInclusive: false, loops: false, warning: null);
        Raster<Rgba8> Draw(TimeSpan time)
        {
            if (time == TimeSpan.Zero)
            {
                return Raster.Create<Rgba8>(1, 1);
            }

            both.SignalAndWait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            throw new LimitExceededException("MaxPoints", 1, 2);
        }

        Assert.Throws<LimitExceededException>(() =>
        {
            foreach (DrawnFrame<Rgba8> frame in AnimationFrames.Draw(plan, 2, Draw, merge: false))
            {
                frame.Raster.Dispose();
            }
        });
    }
}
