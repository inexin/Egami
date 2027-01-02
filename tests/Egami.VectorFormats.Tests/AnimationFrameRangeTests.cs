using Egami.AnimationFrameDrawing;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>The frames picked by a range are freed when drawing a later one fails or the caller stops.</summary>
public class AnimationFrameRangeTests
{
    private static IEnumerable<DrawnFrame<Rgba8>> Frames(List<Raster<Rgba8>> drawn, int failAt)
    {
        for (int i = 0; i < 4; i++)
        {
            if (i == failAt)
            {
                throw new InvalidOperationException("no frame");
            }

            Raster<Rgba8> raster = Raster.Create<Rgba8>(1, 1);
            drawn.Add(raster);
            yield return new DrawnFrame<Rgba8>(raster, TimeSpan.Zero, TimeSpan.Zero);
        }
    }

    private static bool IsDisposed(Raster<Rgba8> raster) => Record.Exception(() => raster.Row(0)) is ObjectDisposedException;

    [Theory]
    [InlineData(false, 3)]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public void AFailedFrameFreesThoseDrawn(bool fromEnd, int failAt)
    {
        List<Raster<Rgba8>> drawn = [];
        Range range = fromEnd ? ^2.. : 2..4;

        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (DrawnFrame<Rgba8> frame in AnimationFrames.Select(Frames(drawn, failAt), range))
            {
                frame.Raster.Dispose();
            }
        });

        Assert.All(drawn, raster => Assert.True(IsDisposed(raster)));
    }

    [Fact]
    public void StoppingEarlyFreesTheRest()
    {
        List<Raster<Rgba8>> drawn = [];
        foreach (DrawnFrame<Rgba8> frame in AnimationFrames.Select(Frames(drawn, -1), ^3..))
        {
            frame.Raster.Dispose();
            break;
        }

        Assert.All(drawn, raster => Assert.True(IsDisposed(raster)));
    }
}
