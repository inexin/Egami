using System.Buffers;

using Egami.Metadata;
using Egami.Operations.Compose;
using Egami.Pixels;

namespace Egami.Operations.Animation;

/// <summary>One frame while a chain with frame steps runs: its plane, its metadata, and whether the chain owns the plane.</summary>
internal sealed class FrameSlot<TPixel>(PixelPlane<TPixel> plane, FrameMetadata metadata, bool owned)
    where TPixel : unmanaged, IPixelType<TPixel>
{
    internal PixelPlane<TPixel> Plane { get; set; } = plane;

    internal FrameMetadata Metadata { get; set; } = metadata;

    internal bool Owned { get; set; } = owned;
}

/// <summary>
/// A step on the whole animation rather than on each frame: it drops, merges, reorders or makes frames. The planner runs the
/// per-frame steps before it on every frame, then this, then the rest; a frame step keeps the frame size.
/// </summary>
internal interface IFrameStep : IRasterOperation
{
    /// <summary>
    /// Returns the new frames. Slots it keeps may be reused as they are; a dropped slot's plane is disposed here when the chain
    /// owns it, and every new plane comes from <paramref name="memory"/> and is owned.
    /// </summary>
    List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>;
}

/// <summary>The common part of the frame steps: their frame size is the input's and they never run frame by frame.</summary>
internal abstract class FrameStep : IFrameStep
{
    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        throw new InvalidOperationException($"{GetType().Name} works on whole animations; run it through Apply, Derive or Transcode.");
    }

    public abstract List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>;

    /// <summary>Disposes the plane of a slot that is dropped, when the chain owns it.</summary>
    protected static void Drop<TPixel>(FrameSlot<TPixel> slot)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (slot.Owned)
        {
            slot.Plane.Dispose();
        }
    }

    /// <summary>Returns whether every pixel of two frames lies within <paramref name="tolerance"/> by 2.5.1's fuzz distance.</summary>
    protected static bool Same<TPixel>(PixelPlane<TPixel> a, PixelPlane<TPixel> b, float tolerance)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (tolerance == 0)
        {
            for (int y = 0; y < a.Height; y++)
            {
                if (!a.Row(y).SequenceEqual(b.Row(y)))
                {
                    return false;
                }
            }

            return true;
        }

        double threshold = FuzzColor.Threshold(tolerance);
        RgbaF32[] ra = ArrayPool<RgbaF32>.Shared.Rent(a.Width);
        RgbaF32[] rb = ArrayPool<RgbaF32>.Shared.Rent(a.Width);
        try
        {
            for (int y = 0; y < a.Height; y++)
            {
                PixelConvert.Convert<TPixel, RgbaF32>(a.Row(y), ra.AsSpan(0, a.Width));
                PixelConvert.Convert<TPixel, RgbaF32>(b.Row(y), rb.AsSpan(0, a.Width));
                for (int x = 0; x < a.Width; x++)
                {
                    if (new FuzzColor(ra[x]).Distance2(rb[x]) > threshold)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(ra);
            ArrayPool<RgbaF32>.Shared.Return(rb);
        }
    }

    /// <summary>Returns a delay rounded to whole milliseconds.</summary>
    protected static TimeSpan Milliseconds(double ms) => TimeSpan.FromMilliseconds(Math.Round(ms, MidpointRounding.AwayFromZero));
}

/// <summary>
/// ImageMagick's -layers RemoveDups: a frame equal to the one before it (every pixel within the tolerance) is removed and its
/// delay added to the frame that stays.
/// </summary>
internal sealed class MergeDuplicatesStep(float tolerance) : FrameStep
{
    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        List<FrameSlot<TPixel>> kept = [];
        List<FrameSlot<TPixel>> dropped = [];
        for (int i = 0; i < frames.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 0 && Same(frames[i - 1].Plane, frames[i].Plane, tolerance))
            {
                kept[^1].Metadata.Delay += frames[i].Metadata.Delay;
                dropped.Add(frames[i]);
                continue;
            }

            kept.Add(frames[i]);
        }

        // Dropped planes go once every comparison is done, since each frame is compared with the one before it.
        foreach (FrameSlot<TPixel> slot in dropped)
        {
            Drop(slot);
        }

        return kept;
    }
}

/// <summary>
/// ImageMagick's -layers RemoveZero: frames with no delay, which viewers never show, are removed; when every frame has none,
/// nothing is, as ImageMagick does, since the animation then has no timing to keep.
/// </summary>
internal sealed class DropZeroDelayStep : FrameStep
{
    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        if (!frames.Any(f => f.Metadata.Delay > TimeSpan.Zero))
        {
            return frames;
        }

        List<FrameSlot<TPixel>> kept = [];
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Metadata.Delay > TimeSpan.Zero)
            {
                kept.Add(frames[i]);
            }
            else
            {
                Drop(frames[i]);
            }
        }

        return kept;
    }
}

/// <summary>Divides every delay by a factor, rounding to whole milliseconds.</summary>
internal sealed class ChangeSpeedStep(double factor) : FrameStep
{
    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        foreach (FrameSlot<TPixel> frame in frames)
        {
            frame.Metadata.Delay = Milliseconds(frame.Metadata.Delay.TotalMilliseconds / factor);
        }

        return frames;
    }
}

/// <summary>Plays the animation backwards; each delay moves with its frame.</summary>
internal sealed class ReverseStep : FrameStep
{
    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        frames.Reverse();
        return frames;
    }
}

/// <summary>
/// Resamples the timeline to fixed ticks of 1 / fps seconds, as ffmpeg's fps filter: each tick shows the frame visible at its
/// start, then neighbours showing the same frame merge. Frames are never added, and frames no tick starts on are dropped.
/// Tick boundaries are rounded to whole milliseconds and the last tick ends with the animation, so the total duration is kept.
/// A rate at or above the animation's own (one frame per shortest delay) changes nothing.
/// </summary>
internal sealed class RetimeStep(double framesPerSecond) : FrameStep
{
    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        double tick = 1000 / framesPerSecond;
        double[] start = new double[frames.Count + 1];
        for (int i = 0; i < frames.Count; i++)
        {
            start[i + 1] = start[i] + frames[i].Metadata.Delay.TotalMilliseconds;
        }

        double total = start[^1];
        double shortest = frames.Min(f => f.Metadata.Delay.TotalMilliseconds);
        if (frames.Count < 2 || total <= 0 || (shortest > 0 && tick <= shortest))
        {
            // A rate at or above the animation's own (its shortest delay) changes nothing.
            return frames;
        }

        // Which frame each tick shows, and the tick start times rounded to whole milliseconds. It takes one step a frame, not
        // one a tick: the ticks of a long delay outnumber the frames by far.
        List<(int Frame, double Start)> shown = [];
        for (int i = 0; i < frames.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The first tick at or after the frame's start, which shows it if it comes before the frame ends.
            double k = Math.Ceiling(start[i] / tick);
            while (k > 0 && (k - 1) * tick >= start[i])
            {
                k--;
            }

            while (k * tick < start[i])
            {
                k++;
            }

            double t = k * tick;
            if (t < start[i + 1])
            {
                shown.Add((i, Math.Round(t, MidpointRounding.AwayFromZero)));
            }
        }

        List<FrameSlot<TPixel>> result = [];
        HashSet<int> used = [.. shown.Select(s => s.Frame)];
        for (int i = 0; i < shown.Count; i++)
        {
            FrameSlot<TPixel> slot = frames[shown[i].Frame];
            double end = i + 1 < shown.Count ? shown[i + 1].Start : total;
            slot.Metadata.Delay = Milliseconds(end - shown[i].Start);
            result.Add(slot);
        }

        for (int i = 0; i < frames.Count; i++)
        {
            if (!used.Contains(i))
            {
                Drop(frames[i]);
            }
        }

        return result;
    }
}

/// <summary>
/// Draws one animation over another. By time, both timelines are cut at every frame boundary of either (boundaries closer than
/// 10 ms snap together, as GIF stores delays in 10 ms units) and each piece becomes a frame: the base frame of that moment with
/// the overlay frame of that moment drawn on it; pieces showing the same pair merge. By index, base frame i takes overlay frame i,
/// as ImageMagick's -layers Composite. The output frame count is checked against MaxFrames and MaxTotalBytes before anything is drawn.
/// </summary>
internal sealed class DrawAnimationStep(Raster overlay, Point position, AnimationOverlayOptions options) : FrameStep
{
    private const double Snap = 10;

    /// <summary>
    /// The cuts looked at for each frame MaxFrames allows. Cuts that show the same pair merge, so there may be more cuts than
    /// frames, but the work stays bounded.
    /// </summary>
    private const int CutsPerFrame = 100;

    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        int overlayCount = overlay.FrameCount;
        double[] overlayDelays = [.. Enumerable.Range(0, overlayCount).Select(i => overlay.FrameMetadataAt(i).Delay.TotalMilliseconds)];
        List<(int Base, int Overlay, double Length)> pieces = options.Timing == AnimationTiming.ByIndex
            ? ByIndex(frames, overlayCount)
            : ByTime(frames, overlayDelays, context.Limits, cancellationToken);

        Size size = new(frames[0].Plane.Width, frames[0].Plane.Height);
        context.Limits.CheckFrameCount(pieces.Count);
        memory.Check((long)pieces.Count * size.Width * size.Height * System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>());

        // A still base takes the overlay's loop count, since the result now moves as the overlay does.
        if (frames.Count == 1 && overlayCount > 1)
        {
            metadata.LoopCount = overlay.Metadata.LoopCount;
        }

        using Raster<TPixel> typed = overlay.As<TPixel>();
        List<FrameSlot<TPixel>> result = [];
        try
        {
            foreach ((int b, int o, double length) in pieces)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PixelPlane<TPixel> plane = PixelPlane.Allocate<TPixel>(size.Width, size.Height, memory);
                result.Add(new FrameSlot<TPixel>(plane, frames[b].Metadata.Copy(), owned: true));
                for (int y = 0; y < size.Height; y++)
                {
                    frames[b].Plane.Row(y).CopyTo(plane.Row(y));
                }

                if (o >= 0)
                {
                    using Raster<TPixel> single = typed.CopyFrame(o);
                    new DrawImageOperation(single, position, options.Opacity, options.Blend).Run(
                        new OperationInput<TPixel>(plane, plane, context, result.Count - 1, cancellationToken) { Memory = memory });
                }

                if (options.Timing == AnimationTiming.ByTime)
                {
                    result[^1].Metadata.Delay = Milliseconds(length);
                }
            }
        }
        catch
        {
            foreach (FrameSlot<TPixel> slot in result)
            {
                slot.Plane.Dispose();
            }

            throw;
        }

        foreach (FrameSlot<TPixel> slot in frames)
        {
            Drop(slot);
        }

        return result;
    }

    /// <summary>Base frame i with overlay frame i, repeating the overlay as Repeat allows; the base's delays stay.</summary>
    private List<(int, int, double)> ByIndex<TPixel>(List<FrameSlot<TPixel>> frames, int overlayCount)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        long shown = options.Repeat == 0 ? long.MaxValue : (long)options.Repeat * overlayCount;
        return [.. frames.Select((f, i) => (i, i < shown ? i % overlayCount : -1, f.Metadata.Delay.TotalMilliseconds))];
    }

    /// <summary>Cuts both timelines at every boundary and returns each piece's base frame, overlay frame (−1 for none) and length.</summary>
    private List<(int, int, double)> ByTime<TPixel>(List<FrameSlot<TPixel>> frames, double[] overlayDelays, SafetyLimits limits, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        double cycle = overlayDelays.Sum();
        double begin = options.Start.TotalMilliseconds;
        bool stillOverlay = overlayDelays.Length == 1 || cycle <= 0;
        int repeat = options.Repeat;

        // The base's timeline; a still base lasts as long as the overlay plays.
        double[] baseStart = new double[frames.Count + 1];
        for (int i = 0; i < frames.Count; i++)
        {
            baseStart[i + 1] = baseStart[i] + frames[i].Metadata.Delay.TotalMilliseconds;
        }

        double total = baseStart[^1];
        if (frames.Count == 1)
        {
            total = stillOverlay ? Math.Max(total, begin) : begin + (cycle * Math.Max(repeat, 1));
            baseStart[1] = total;
        }

        // With no time at all there is nothing to cut: each base frame stays, with the overlay's first frame unless it starts later.
        if (total <= 0)
        {
            return [.. frames.Select((f, i) => (i, begin <= 0 ? 0 : -1, 0.0))];
        }

        double overlayEnd = stillOverlay || repeat == 0 ? total : Math.Min(total, begin + (cycle * repeat));

        // Where each overlay frame starts within a cycle.
        double[] starts = new double[overlayDelays.Length];
        for (int i = 1; i < starts.Length; i++)
        {
            starts[i] = starts[i - 1] + overlayDelays[i - 1];
        }

        // The cuts are walked in order from one to the next at least 10 ms later (closer ones snap onto it), so nothing is
        // held for the ones in between.
        List<(int Base, int Overlay, double Length)> pieces = [];
        long cuts = 0;
        int b = 0, nextBase = 1;
        double t = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            limits.CheckFrameCount(++cuts / CutsPerFrame);
            while (b + 1 < frames.Count && baseStart[b + 1] <= t)
            {
                b++;
            }

            // The next cut: a base frame, the overlay's start or end, or an overlay frame.
            double earliest = t + Snap;
            double end = total;
            while (nextBase < frames.Count && baseStart[nextBase] < earliest)
            {
                nextBase++;
            }

            if (nextBase < frames.Count)
            {
                end = Math.Min(end, baseStart[nextBase]);
            }

            if (begin < total)
            {
                if (begin >= earliest)
                {
                    end = Math.Min(end, begin);
                }

                if (overlayEnd >= earliest)
                {
                    end = Math.Min(end, overlayEnd);
                }

                if (!stillOverlay && NextOverlayCut(starts, cycle, begin, earliest) is double cut && cut < overlayEnd)
                {
                    end = Math.Min(end, cut);
                }
            }

            int o = -1;
            if (t >= begin && t < overlayEnd)
            {
                o = 0;
                if (!stillOverlay)
                {
                    double local = (t - begin) % cycle;

                    // The last frame that has started, by halving.
                    int high = starts.Length;
                    while (high - o > 1)
                    {
                        int middle = (o + high) / 2;
                        if (starts[middle] <= local)
                        {
                            o = middle;
                        }
                        else
                        {
                            high = middle;
                        }
                    }
                }
            }

            if (pieces.Count > 0 && pieces[^1].Base == b && pieces[^1].Overlay == o)
            {
                pieces[^1] = (b, o, pieces[^1].Length + (end - t));
            }
            else
            {
                pieces.Add((b, o, end - t));
                limits.CheckFrameCount(pieces.Count);
            }

            if (end >= total)
            {
                return pieces;
            }

            t = end;
        }
    }

    /// <summary>The first overlay frame boundary at or after <paramref name="from"/> and after the overlay's start.</summary>
    private static double NextOverlayCut(double[] starts, double cycle, double begin, double from)
    {
        double turn = Math.Max(Math.Floor((from - begin) / cycle), 0);
        double first = begin + (turn * cycle);
        int low = 0, high = starts.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            double at = first + starts[middle];
            if (at < from || at <= begin)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low < starts.Length ? first + starts[low] : begin + ((turn + 1) * cycle);
    }
}
