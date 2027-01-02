using Egami.Operations.Color;
using Egami.Operations.Compose;
using Egami.Operations.Filters;
using Egami.Operations.Geometry;
using Egami.Operations.Tone;

namespace Egami.Operations;

public sealed partial class RasterOps
{
    /// <summary>
    /// Returns how far a chain reads past each output pixel: the sum of its steps' reaches. Pixel-by-pixel steps (color matrices,
    /// arithmetic, color filters, blending a color, keying) reach nothing; blurs, convolutions, morphology, glows and drop shadows
    /// that keep the size (<see cref="DropShadowOptions.Expand"/> set to <see langword="false"/>) reach as far as their kernels and
    /// offsets, a shadow's offset rounded up, the same to either side (a large <see cref="Blur(float, ColorSpace)"/> run on a part comes out within two
    /// levels of the same part of the whole: its scaled-down blocks fall elsewhere; a small one on an opaque part of a partly transparent image within a level). A step whose reach is unbounded or unknown (a resize, a geometric transform, a
    /// histogram step, an error-diffusion dither, a wrapping offset, a drop shadow that expands, a custom <see cref="IRasterOperation"/>) makes the whole chain's reach unknown.
    /// </summary>
    /// <param name="build">Records the chain, as for <see cref="Raster.Apply"/>; it is recorded, not run.</param>
    /// <returns>The reach, or <see langword="null"/> when some step's reach is unknown or the sum does not fit an <see cref="int"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="build"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Extending.cs" region="reach"/>
    /// </example>
    public static OperationReach? Reach(Action<RasterOps> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        RasterOps ops = new();
        build(ops);
        return ReachOf(ops.Steps);
    }

    /// <summary>
    /// Returns what a layer's filter reads. With a drop shadow that keeps the size (<see cref="LayerRead.Shadow"/>) that is the
    /// rectangle of pixels read to make the one given, found step by step from the last to the first, and the alpha planes the
    /// shadows need; without one it is <see cref="Reach"/>. A chain with a shadow and a step of unknown reach has neither.
    /// </summary>
    internal static LayerRead ReadsOf(Action<RasterOps> build, (long Left, long Top, long Right, long Bottom) area)
    {
        RasterOps ops = new();
        build(ops);
        IReadOnlyList<IRasterOperation> steps = ops.Steps;
        bool shadow = false;
        foreach (IRasterOperation step in steps)
        {
            shadow |= step is DropShadowOperation { Expands: false };
        }

        if (!shadow)
        {
            return new LayerRead { Reach = ReachOf(steps) };
        }

        int planeX = 0, planeY = 0, planes = 0;
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            if (steps[i] is DropShadowOperation { Expands: false } drop)
            {
                area = drop.Reads(area);
                (int x, int y, int count) = drop.AlphaPlanes;
                (planeX, planeY, planes) = (Math.Max(planeX, x), Math.Max(planeY, y), Math.Max(planes, count));
            }
            else if (ReachOf(steps[i]) is OperationReach by)
            {
                area = (area.Left - by.X, area.Top - by.Y, area.Right + by.X, area.Bottom + by.Y);
            }
            else
            {
                return default;
            }
        }

        return new LayerRead { Shadow = true, Area = area, PlaneX = planeX, PlaneY = planeY, Planes = planes };
    }

    /// <summary>Whether a chain has a drop shadow that keeps the size.</summary>
    internal static bool KeepsShadow(Action<RasterOps> build)
    {
        RasterOps ops = new();
        build(ops);
        return ops.Steps.Any(step => step is DropShadowOperation { Expands: false });
    }

    /// <summary>
    /// Returns the chain as it runs on a larger plane that starts <paramref name="dx"/> pixels left of and <paramref name="dy"/>
    /// above the one it is meant for, giving the same pixels at the same places: steps that go by position (point and spot lights,
    /// dissolve) are moved. <see langword="null"/> when some step cannot be: one of unknown reach, which may go by the plane's size
    /// or corner, or one whose pattern starts at the corner.
    /// </summary>
    internal static Action<RasterOps>? MovedTo(Action<RasterOps> build, int dx, int dy)
    {
        RasterOps ops = new();
        build(ops);
        IRasterOperation[]? moved = Moved(ops.Steps, dx, dy);
        if (moved is null)
        {
            return null;
        }

        return moved.SequenceEqual(ops.Steps, ReferenceEqualityComparer.Instance)
            ? build
            : target =>
            {
                foreach (IRasterOperation step in moved)
                {
                    target.Add(step);
                }
            };
    }

    private static IRasterOperation[]? Moved(IReadOnlyList<IRasterOperation> steps, int dx, int dy)
    {
        var moved = new IRasterOperation[steps.Count];
        for (int i = 0; i < moved.Length; i++)
        {
            if (Moved(steps[i], dx, dy) is not IRasterOperation step)
            {
                return null;
            }

            moved[i] = step;
        }

        return moved;
    }

    // A step ReachOf learns that reads pixel coordinates belongs here too.
    private static IRasterOperation? Moved(IRasterOperation step, int dx, int dy)
    {
        if (ReachOf(step) is null)
        {
            return null;
        }

        if ((dx, dy) == (0, 0))
        {
            return step;
        }

        return step switch
        {
            PosterizeOperation { Dithers: true } or LightingOperation { Dissolves: true } => null,
            LightingOperation or BlendColorOperation => ((Scopes.IAreaTranslatable)step).InArea(new Rect(-dx, -dy, 1, 1)),
            LayerEffectOperation effect => Moved(effect.Layer, dx, dy) is IRasterOperation[] layer ? effect.With(layer) : null,
            _ => step,
        };
    }

    private static OperationReach? ReachOf(IReadOnlyList<IRasterOperation> steps)
    {
        long x = 0, y = 0;
        foreach (IRasterOperation step in steps)
        {
            if (ReachOf(step) is not OperationReach known)
            {
                return null;
            }

            x += known.X;
            y += known.Y;
        }

        return Fitted(x, y);
    }

    /// <summary>A reach that fits in an int, or else none that is known.</summary>
    private static OperationReach? Fitted(long x, long y)
        => x <= int.MaxValue && y <= int.MaxValue ? new OperationReach((int)x, (int)y) : null;

    private static OperationReach? ReachOf(IRasterOperation step)
        => step switch
        {
            LayerEffectOperation effect => ReachOf(effect.Layer),
            DropShadowOperation { Expands: false } drop => new OperationReach(drop.ReadReach.X, drop.ReadReach.Y),
            FastBlurOperation fast => new OperationReach(fast.ReadReach.X, fast.ReadReach.Y),
            ConvolutionOperation convolution => convolution.ReadReach is (int X, int Y) c ? new OperationReach(c.X, c.Y) : null,
            OffsetOperation { Edges: EdgeMode.Wrap } => null,
            OffsetOperation offset => Fitted(Math.Abs((long)offset.Shift.X), Math.Abs((long)offset.Shift.Y)),
            PosterizeOperation posterize => posterize.IsPointwise ? new OperationReach(0, 0) : null,
            OutsideColorOperation outside => Fitted(
                outside.ReadReach.X + Math.Abs((long)outside.Shift.X), outside.ReadReach.Y + Math.Abs((long)outside.Shift.Y)),
            Scopes.INeighbourhoodStep neighbourhood => neighbourhood.Reach is (int X, int Y) r ? new OperationReach(r.X, r.Y) : null,
            ColorMatrixOperation or ArithmeticOperation or FilterOperation or BlendColorOperation or MakeTransparentOperation
                or ChromaKeyOperation or DespillOperation
                or ReplaceColorOperation or LinearGrayscaleOperation or FlattenOperation => new OperationReach(0, 0),
            _ => null,
        };
}
