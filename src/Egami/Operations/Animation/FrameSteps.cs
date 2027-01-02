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

    /// <summary>Returns a delay rounded to whole milliseconds, at most <see cref="TimeSpan.MaxValue"/>.</summary>
    protected static TimeSpan Milliseconds(double ms)
    {
        double whole = Math.Round(ms, MidpointRounding.AwayFromZero);
        return whole < TimeSpan.MaxValue.TotalMilliseconds ? TimeSpan.FromMilliseconds(whole) : TimeSpan.MaxValue;
    }

    /// <summary>Returns the sum of two tick counts, held to the range of a long.</summary>
    protected static long Add(long a, long b) => (long)Int128.Clamp((Int128)a + b, long.MinValue, long.MaxValue);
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
                kept[^1].Metadata.Delay = TimeSpan.FromTicks(Add(kept[^1].Metadata.Delay.Ticks, frames[i].Metadata.Delay.Ticks));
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
        // Held finite, so that the first tick stays at 0 for a rate too small to have a finite tick.
        double tick = Math.Min(1000 / framesPerSecond, double.MaxValue);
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

            // The first tick at or after the frame's start, which shows it if it comes before the frame ends. The division
            // is at most one tick off; past 2^53 ticks a double no longer counts by ones, so each correction is made once.
            double k = Math.Ceiling(start[i] / tick);
            if (k > 0 && (k - 1) * tick >= start[i])
            {
                k--;
            }

            if (k * tick < start[i])
            {
                k++;
            }

            // A tick that would leave less than half a millisecond to the end is no frame of its own.
            double t = k * tick;
            double rounded = Math.Round(t, MidpointRounding.AwayFromZero);
            if (t < start[i + 1] && (shown.Count == 0 || total - rounded >= 0.5))
            {
                shown.Add((i, rounded));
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
internal sealed class DrawAnimationStep(Raster overlay, Point position, AnimationOverlayOptions options) : FrameStep, IReadsRaster
{
    private const long Snap = 10 * TimeSpan.TicksPerMillisecond;

    public Raster? Reads => overlay;

    /// <summary>
    /// The cuts looked at for each frame MaxFrames allows. Cuts that show the same pair merge, so there may be more cuts than
    /// frames, but the work stays bounded.
    /// </summary>
    private const int CutsPerFrame = 100;

    public override List<FrameSlot<TPixel>> Apply<TPixel>(List<FrameSlot<TPixel>> frames, RasterMetadata metadata, EgamiContext context, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        int overlayCount = overlay.FrameCount;
        long[] overlayDelays = [.. Enumerable.Range(0, overlayCount).Select(i => overlay.FrameMetadataAt(i).Delay.Ticks)];
        List<(int Base, int Overlay, long Length)> pieces = options.Timing == AnimationTiming.ByIndex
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
            // By time, the pieces' ends are rounded to whole milliseconds, not their lengths, so that the total is kept.
            long ticks = 0;
            foreach ((int b, int o, long length) in pieces)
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
                    long next = Add(ticks, length);
                    result[^1].Metadata.Delay = Milliseconds(WholeMilliseconds(next) - WholeMilliseconds(ticks));
                    ticks = next;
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

    private static double WholeMilliseconds(long ticks)
        => Math.Round(ticks / (double)TimeSpan.TicksPerMillisecond, MidpointRounding.AwayFromZero);

    /// <summary>Base frame i with overlay frame i, repeating the overlay as Repeat allows; the base's delays stay.</summary>
    private List<(int, int, long)> ByIndex<TPixel>(List<FrameSlot<TPixel>> frames, int overlayCount)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        long shown = options.Repeat == 0 ? long.MaxValue : (long)options.Repeat * overlayCount;
        return [.. frames.Select((f, i) => (i, i < shown ? i % overlayCount : -1, f.Metadata.Delay.Ticks))];
    }

    /// <summary>
    /// Cuts both timelines at every boundary and returns each piece's base frame, overlay frame (−1 for none) and length. Times
    /// are whole ticks, so a boundary reached by adding delays is the same number as the one looked up.
    /// </summary>
    private List<(int, int, long)> ByTime<TPixel>(List<FrameSlot<TPixel>> frames, long[] overlayDelays, SafetyLimits limits, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        long cycle = 0;
        foreach (long delay in overlayDelays)
        {
            cycle = Add(cycle, delay);
        }

        long begin = options.Start.Ticks;
        bool stillOverlay = overlayDelays.Length == 1 || cycle <= 0;
        int repeat = options.Repeat;

        // The base's timeline; a still base lasts as long as the overlay plays.
        long[] baseStart = new long[frames.Count + 1];
        for (int i = 0; i < frames.Count; i++)
        {
            baseStart[i + 1] = Add(baseStart[i], frames[i].Metadata.Delay.Ticks);
        }

        long total = baseStart[^1];
        if (frames.Count == 1)
        {
            total = stillOverlay ? Math.Max(total, Add(begin, cycle)) : Add(begin, Times(cycle, Math.Max(repeat, 1)));
            baseStart[1] = total;
        }

        // With no time at all there is nothing to cut: each base frame stays, with the overlay's first frame unless it starts later.
        if (total <= 0)
        {
            return [.. frames.Select((f, i) => (i, begin <= 0 ? 0 : -1, 0L))];
        }

        long overlayEnd = stillOverlay || repeat == 0 ? total : Math.Min(total, Add(begin, Times(cycle, repeat)));

        // Where each overlay frame starts within a cycle.
        long[] starts = new long[overlayDelays.Length];
        for (int i = 1; i < starts.Length; i++)
        {
            starts[i] = Add(starts[i - 1], overlayDelays[i - 1]);
        }

        // The cuts are walked in order from one to the next at least 10 ms later, so nothing is held for the ones in between.
        // Those closer together snap: the piece starts at the first and shows what starts at the last.
        List<(int Base, int Overlay, long Length)> pieces = [];
        long cuts = 0;
        int b = 0, nextBase = 1;
        long t = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            limits.CheckFrameCount(++cuts / CutsPerFrame);

            // The next cut: a base frame, the overlay's start or end, or an overlay frame.
            long earliest = Add(t, Snap);
            long end = total;
            while (nextBase < frames.Count && baseStart[nextBase] < earliest)
            {
                nextBase++;
            }

            // The last cut of this piece's group, whose frames it shows.
            long at = t;
            Snapped(baseStart[nextBase - 1]);
            if (nextBase < frames.Count)
            {
                end = Math.Min(end, baseStart[nextBase]);
            }

            if (begin < total)
            {
                Snapped(begin);
                Snapped(overlayEnd);
                if (begin >= earliest)
                {
                    end = Math.Min(end, begin);
                }

                if (overlayEnd >= earliest)
                {
                    end = Math.Min(end, overlayEnd);
                }

                if (!stillOverlay)
                {
                    if (LastOverlayCut(starts, cycle, begin, Math.Min(earliest, overlayEnd)) is long last)
                    {
                        Snapped(last);
                    }

                    if (NextOverlayCut(starts, cycle, begin, earliest) is long cut && cut < overlayEnd)
                    {
                        end = Math.Min(end, cut);
                    }
                }

                // An overlay that starts and ends within one group is still shown, as it is when it starts on a cut.
                if (begin >= t && begin < overlayEnd && at >= overlayEnd)
                {
                    at = begin;

                    // The piece ends with the overlay, or 10 ms on, so that what follows it is shown too.
                    end = Math.Min(end, Math.Max(overlayEnd, earliest));
                }
            }

            while (b + 1 < frames.Count && baseStart[b + 1] <= at)
            {
                b++;
            }

            int o = -1;
            if (at >= begin && at < overlayEnd)
            {
                o = 0;
                if (!stillOverlay)
                {
                    long local = (at - begin) % cycle;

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
                pieces[^1] = (b, o, Add(pieces[^1].Length, end - t));
            }
            else
            {
                pieces.Add((b, o, end - t));
                limits.CheckFrameCount(pieces.Count);
            }

            if (end >= total)
            {
                // A still overlay with no time of its own that starts as a still base ends gets a last frame.
                if (frames.Count == 1 && stillOverlay && begin >= total)
                {
                    pieces.Add((b, 0, 0));
                    limits.CheckFrameCount(pieces.Count);
                }

                return pieces;
            }

            t = end;

            void Snapped(long cut)
            {
                if (cut > at && cut < earliest && cut < total)
                {
                    at = cut;
                }
            }
        }
    }

    private static long Times(long a, int b) => (long)Int128.Clamp((Int128)a * b, long.MinValue, long.MaxValue);

    /// <summary>The last overlay frame boundary before <paramref name="before"/>, or null when the overlay has not started by then.</summary>
    private static long? LastOverlayCut(long[] starts, long cycle, long begin, long before)
    {
        if (before <= begin)
        {
            return null;
        }

        long turn = (before - 1 - begin) / cycle;
        long first = begin + (turn * cycle);
        int low = 0, high = starts.Length;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (starts[middle] < before - first)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return first + starts[low];
    }

    /// <summary>The first overlay frame boundary at or after <paramref name="from"/> and after the overlay's start.</summary>
    private static long NextOverlayCut(long[] starts, long cycle, long begin, long from)
    {
        long turn = Math.Max(from - begin, 0) / cycle;
        long first = begin + (turn * cycle);
        int low = 0, high = starts.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            long at = Add(first, starts[middle]);
            if (at < from || at <= begin)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low < starts.Length ? Add(first, starts[low]) : Add(begin, (long)Int128.Clamp((Int128)(turn + 1) * cycle, long.MinValue, long.MaxValue));
    }
}
