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

    [Fact]
    public void DeriveMeasuresWhatItsStepsReadFromTheRasterAsItIs()
    {
        using Raster<Rgb8> raster = Ramp();
        Rgb8[] before = raster.Row(0).ToArray();

        // Derive changes a raster of its own, so a step that draws the source reads it unchanged.
        using Raster<Rgb8> derived = raster.Derive(
            o => o.Within(new Rect(0, 0, 4, 1), s => s.Invert().DrawImage(raster, new Point(2, 0)).AutoLevel()), TestContext.Current.CancellationToken);
        using Raster<Rgb8> expected = raster.Derive(o => o.Invert().DrawImage(raster, new Point(2, 0)), TestContext.Current.CancellationToken);
        expected.Apply(o => o.AutoLevel(), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Row(0).ToArray(), derived.Row(0).ToArray());
        Assert.Equal(before, raster.Row(0).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMeasuredStepInAScopeMaskedByTheRasterUsesTheMaskTheScopeStartedWith(bool nested)
    {
        using Raster<Rgb8> self = Ramp();
        using Raster<Rgb8> other = Ramp();
        using Raster<Rgb8> mask = Ramp();

        Run(self, self);
        Run(other, mask);

        Assert.Equal(other.Row(0).ToArray(), self.Row(0).ToArray());

        void Run(Raster<Rgb8> raster, Raster<Rgb8> coverage)
        {
            raster.Apply(
                o => o.Within(new Mask(coverage) { Channel = MaskChannel.Red }, s =>
                {
                    if (nested)
                    {
                        s.Within(new Rect(0, 0, 4, 1), t => t.Invert().DrawImage(raster, new Point(2, 0)).AutoLevel());
                    }
                    else
                    {
                        s.Invert().DrawImage(raster, new Point(2, 0)).AutoLevel();
                    }
                }),
                TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData("reverse", false)]
    [InlineData("reverse", true)]
    [InlineData("drop", false)]
    [InlineData("drop", true)]
    [InlineData("blur", false)]
    [InlineData("blur", true)]
    public void AMeasuredStepReadsTheRasterItDrawsAsItRunsAfterFramesMove(string move, bool changedFirst)
    {
        using Raster<Rgb8> raster = Frames();
        using Raster<Rgb8> expected = Frames();
        using Raster<Rgb8> original = Frames();

        // The step draws the raster's own first frame, which the step before has moved, dropped or put on a new plane.
        raster.Apply(o => Move(o).Within(new Rect(0, 0, 4, 1), s => Draw(s, raster).Equalize()), TestContext.Current.CancellationToken);

        expected.Apply(o => Move(o), TestContext.Current.CancellationToken);
        expected.Apply(o => o.Within(new Rect(0, 0, 4, 1), s => Draw(s, original)), TestContext.Current.CancellationToken);
        expected.Apply(o => o.Within(new Rect(0, 0, 4, 1), s => s.Equalize()), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Frames.Count, raster.Frames.Count);
        for (int i = 0; i < expected.Frames.Count; i++)
        {
            Assert.Equal(expected.Frames[i].Row(0).ToArray(), raster.Frames[i].Row(0).ToArray());
        }

        RasterOps Move(RasterOps ops) => move switch
        {
            "reverse" => ops.Reverse(),
            "drop" => ops.DropZeroDelay(),
            _ => ops.Blur(1),
        };

        RasterOps Draw(RasterOps scope, Raster<Rgb8> drawn)
        {
            if (changedFirst)
            {
                scope.Invert();
            }

            return scope.DrawImage(drawn, new Point(2, 0), 0.5f);
        }

        static Raster<Rgb8> Frames()
        {
            Raster<Rgb8> raster = Ramp();
            ReadOnlySpan<byte> values = [20, 40, 80, 200, 250, 10, 30, 90];
            for (int f = 0; f < 2; f++)
            {
                using Raster<Rgb8> next = Ramp();
                for (int x = 0; x < 4; x++)
                {
                    byte v = values[(f * 4) + x];
                    next.Row(0)[x] = new Rgb8(v, v, v);
                }

                raster.Frames.Add(next.Frames[0]);
            }

            for (int f = 0; f < raster.Frames.Count; f++)
            {
                raster.Frames[f].Metadata.Delay = TimeSpan.FromMilliseconds(f == 0 ? 0 : 100);
            }

            return raster;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AScopeThatFailsWhileItIsMeasuredReturnsTheCopiesItsStepsTook(bool nested)
    {
        PooledPixelMemorySource memory = new() { PoolThresholdBytes = 1 };
        EgamiContext context = new() { Memory = memory };
        Raster<Rgb8> raster = Raster.Create(8, 8, new Rgb8(40, 90, 200), context);
        raster.Frames.Add(raster.Frames[0]);
        raster.Frames.Add(raster.Frames[0]);

        // A copy a step takes on the first frame is kept for the frames after it, so the failure comes before the last one.
        Assert.Throws<InvalidDataException>(() => raster.Apply(
            o => o.Within(new Rect(0, 0, 8, 8), s =>
            {
                if (nested)
                {
                    // The masked scope is measured first, then run while the step after it is measured.
                    s.Within(new Mask(raster) { Channel = MaskChannel.Red }, t => t.AutoLevel()).Add(new FailOnTheSecondFrame()).AutoLevel();
                }
                else
                {
                    s.DrawImage(raster, new Point(2, 0)).Add(new FailOnTheSecondFrame()).AutoLevel();
                }
            }),
            TestContext.Current.CancellationToken));

        raster.Dispose();
        Assert.Equal(0, memory.Usage.LiveBlocks);
    }

    private sealed class FailOnTheSecondFrame : IRasterOperation
    {
        public Size OutputSize(Size input) => input;

        public void Run<TPixel>(OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            if (input.FrameIndex > 0)
            {
                throw new InvalidDataException();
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
