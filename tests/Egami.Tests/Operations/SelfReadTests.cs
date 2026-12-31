using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Steps that take pixels from the raster they change read the same pixels on every frame, in a scope or not.</summary>
public class SelfReadTests
{
    private static Raster<Rgba8> Animation()
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(40, 40);
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                raster.Row(y)[x] = new Rgba8((byte)(x * 6), (byte)(y * 6), (byte)((x + y) % 7 * 36), (byte)(x < 10 ? 0 : 255));
            }
        }

        raster.Frames.Add(raster.Frames[0]);
        return raster;
    }

    private static void Apply(RasterOps ops, Raster raster, string step)
    {
        switch (step)
        {
            case "draw":
                ops.DrawImage(raster, new Point(10, 0), 0.5f);
                break;
            case "arithmetic":
                ops.DrawArithmetic(raster, new Point(10, 0), 0, 0.5f, 0.5f, 0);
                break;
            case "alpha":
                ops.CopyAlpha(new Mask(raster) { Channel = MaskChannel.Alpha, Offset = new Point(10, 0) });
                break;
            case "mask":
                ops.Within(new Mask(raster) { Channel = MaskChannel.Red }, inside => inside.Invert());
                break;
            default:
                ops.Inpaint(new Mask(raster) { Channel = MaskChannel.Blue });
                break;
        }
    }

    private static void AssertFramesEqual(Raster<Rgba8> raster)
    {
        for (int y = 0; y < raster.Height; y++)
        {
            Assert.Equal(raster.Frames[0].Row(y).ToArray(), raster.Frames[1].Row(y).ToArray());
        }
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("arithmetic")]
    [InlineData("alpha")]
    [InlineData("mask")]
    [InlineData("inpaint")]
    public void EveryFrameReadsTheSamePixelsAfterAStepOnNewPlanes(string step)
    {
        using Raster<Rgba8> raster = Animation();

        raster.Apply(o => Apply(o.Blur(2), raster, step), TestContext.Current.CancellationToken);

        AssertFramesEqual(raster);
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("arithmetic")]
    [InlineData("alpha")]
    [InlineData("inpaint")]
    public void EveryFrameReadsTheSamePixelsInAScope(string step)
    {
        using Raster<Rgba8> raster = Animation();
        using Raster<Rgba8> unscoped = Animation();

        raster.Apply(o => o.Within(new Rect(0, 0, 40, 40), inside => Apply(inside, raster, step)), TestContext.Current.CancellationToken);
        unscoped.Apply(o => Apply(o, unscoped, step), TestContext.Current.CancellationToken);

        AssertFramesEqual(raster);
        for (int y = 0; y < raster.Height; y++)
        {
            Assert.Equal(unscoped.Row(y).ToArray(), raster.Row(y).ToArray());
        }
    }

    [Theory]
    [InlineData("measured")]
    [InlineData("plain")]
    public void AMeasuredStepReadsASelfMaskAsTheScopeHasLeftIt(string inner)
    {
        using Raster<Rgb8> scoped = Ramp();
        using Raster<Rgb8> direct = Ramp();

        // In the scope the self mask is read after Invert, which is what the two steps applied one after the other give.
        scoped.Apply(o => o.Within(new Rect(0, 0, 4, 1), s => Steps(s.Invert(), scoped)), TestContext.Current.CancellationToken);
        direct.Apply(o => o.Invert(), TestContext.Current.CancellationToken);
        direct.Apply(o => Steps(o, direct), TestContext.Current.CancellationToken);

        Assert.Equal(direct.Row(0).ToArray(), scoped.Row(0).ToArray());

        void Steps(RasterOps ops, Raster<Rgb8> raster)
        {
            if (inner == "plain")
            {
                ops.Within(new Mask(raster) { Channel = MaskChannel.Red }, i => i.Brightness(0.5f)).AutoLevel();
            }
            else
            {
                ops.Within(new Mask(raster) { Channel = MaskChannel.Red }, i => i.AutoLevel());
            }
        }
    }

    private static Raster<Rgb8> Ramp()
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 1);
        ReadOnlySpan<byte> values = [0, 60, 100, 140];
        for (int x = 0; x < 4; x++)
        {
            raster.Row(0)[x] = new Rgb8(values[x], values[x], values[x]);
        }

        return raster;
    }
}
