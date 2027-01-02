using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

using Egami.Pixels;

namespace Egami.AnimationFrameDrawing;

/// <summary>When each frame of an animation is drawn: <paramref name="Count"/> frames at <paramref name="Rate"/> a second from <paramref name="Start"/>.</summary>
internal readonly record struct FramePlan(TimeSpan Start, long LengthTicks, long Count, double Rate, bool Loops, string? Warning)
{
    /// <summary>The plan of an animation <paramref name="lengthTicks"/> long; <paramref name="endInclusive"/> draws the moment it ends too.</summary>
    public static FramePlan Of(TimeSpan start, long lengthTicks, double rate, bool endInclusive, bool loops, string? warning)
    {
        // In double first: a long length at a high rate must not wrap round in long.
        double frames = lengthTicks / (double)TimeSpan.TicksPerSecond * rate;
        double count = endInclusive ? Math.Floor(frames + 1e-6) + 1 : Math.Max(1, Math.Ceiling(frames - 1e-6));
        return new FramePlan(start, lengthTicks, (long)Math.Min(count, long.MaxValue / 2), rate, loops, warning);
    }

    /// <summary>The ticks from the start to frame <paramref name="index"/>.</summary>
    public long Offset(long index) => (long)Math.Round(index * (TimeSpan.TicksPerSecond / Rate));

    /// <summary>The moment frame <paramref name="index"/> shows.</summary>
    public TimeSpan TimeOf(long index) => Start + TimeSpan.FromTicks(Offset(index));

    /// <summary>How long frame <paramref name="index"/> shows; the last one is cut at the animation's length.</summary>
    public TimeSpan DurationOf(long index)
    {
        long next = Offset(index + 1);
        if (index == Count - 1 && LengthTicks > Offset(index) && next > LengthTicks)
        {
            next = LengthTicks;
        }

        return TimeSpan.FromTicks(next - Offset(index));
    }
}

/// <summary>One drawn frame: its picture, which the receiver owns, its moment and how long it shows.</summary>
internal readonly record struct DrawnFrame<TPixel>(Raster<TPixel> Raster, TimeSpan Time, TimeSpan Duration)
    where TPixel : unmanaged, IPixelType<TPixel>;

/// <summary>
/// Draws the frames of an animation on several threads, merges equal neighbours and collects them into a raster. Linked into
/// each package that draws animations.
/// </summary>
internal static class AnimationFrames
{
    /// <summary>How many frames are drawn at once.</summary>
    public static int Threads(long count, int maxParallelism) => (int)Math.Max(1, Math.Min(maxParallelism, count - 1));

    /// <summary>Refuses an animation of too many frames, or one whose <paramref name="held"/> frames take too much memory.</summary>
    public static void Check<TPixel>(long count, long held, int width, int height, SafetyLimits limits)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (count > limits.MaxFrames)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), limits.MaxFrames, count);
        }

        long frameBytes = (long)width * height * Unsafe.SizeOf<TPixel>();
        if (held > limits.MaxTotalBytes / frameBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, held > long.MaxValue / frameBytes ? long.MaxValue : held * frameBytes);
        }
    }

    /// <summary>
    /// The frames of a plan in order, drawn as they are asked for: the first alone, then batches of <see cref="Threads"/>.
    /// <paramref name="draw"/> must be safe to call on several threads at once.
    /// </summary>
    public static IEnumerable<DrawnFrame<TPixel>> Draw<TPixel>(FramePlan plan, int maxParallelism, Func<TimeSpan, Raster<TPixel>> draw, bool merge)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int count = (int)plan.Count;
        int threads = Threads(count, maxParallelism);
        Raster<TPixel>?[] batch = new Raster<TPixel>?[threads];
        DrawnFrame<TPixel> pending = default;
        bool owned = false;
        try
        {
            pending = new DrawnFrame<TPixel>(draw(plan.TimeOf(0)), plan.TimeOf(0), plan.DurationOf(0));
            owned = true;
            for (int next = 1; next < count; next += threads)
            {
                int n = Math.Min(threads, count - next);
                DrawBatch(batch, n, next, plan, draw);
                for (int k = 0; k < n; k++)
                {
                    Raster<TPixel> raster = batch[k]!;
                    batch[k] = null;
                    TimeSpan duration = plan.DurationOf(next + k);
                    if (merge && SamePixels(pending.Raster, raster))
                    {
                        raster.Dispose();
                        pending = pending with { Duration = pending.Duration + duration };
                        continue;
                    }

                    DrawnFrame<TPixel> done = pending;
                    pending = new DrawnFrame<TPixel>(raster, plan.TimeOf(next + k), duration);
                    yield return done;
                }
            }

            owned = false;
            yield return pending;
        }
        finally
        {
            if (owned)
            {
                pending.Raster.Dispose();
            }

            foreach (Raster<TPixel>? raster in batch)
            {
                raster?.Dispose();
            }
        }
    }

    /// <summary>One raster of all the frames, each with its delay; it plays forever when <paramref name="loops"/>, else once.</summary>
    public static Raster<TPixel> Collect<TPixel>(IEnumerable<DrawnFrame<TPixel>> frames, bool loops)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel>? result = null;
        try
        {
            foreach (DrawnFrame<TPixel> frame in frames)
            {
                if (result is null)
                {
                    result = frame.Raster;
                    result.Frames[0].Metadata.Delay = frame.Duration;
                    continue;
                }

                using (frame.Raster)
                {
                    result.Frames.Add(frame.Raster.Frames[0]).Metadata.Delay = frame.Duration;
                }
            }

            result!.Metadata.LoopCount = loops ? 0 : 1;
            return result;
        }
        catch
        {
            result?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The frames a range picks, at least one: those before it are disposed as they come, and drawing stops after its end
    /// when it counts from the start; a range counted from the end needs every frame first.
    /// </summary>
    public static IEnumerable<DrawnFrame<TPixel>> Select<TPixel>(IEnumerable<DrawnFrame<TPixel>> frames, Range range)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (!range.Start.IsFromEnd && !range.End.IsFromEnd)
        {
            int start = range.Start.Value;
            int end = Math.Max(start + 1, range.End.Value);
            int index = 0;
            DrawnFrame<TPixel>? last = null;
            try
            {
                foreach (DrawnFrame<TPixel> frame in frames)
                {
                    if (index >= end)
                    {
                        frame.Raster.Dispose();
                        break;
                    }

                    if (index++ < start)
                    {
                        // Kept until a later one comes, so a start past the end still leaves the last frame.
                        last?.Raster.Dispose();
                        last = frame;
                        continue;
                    }

                    last?.Raster.Dispose();
                    last = null;
                    start = -1;
                    yield return frame;
                }

                if (last is DrawnFrame<TPixel> only)
                {
                    last = null;
                    yield return only;
                }
            }
            finally
            {
                // A later frame's drawing failed with this one still held.
                last?.Raster.Dispose();
            }

            yield break;
        }

        List<DrawnFrame<TPixel>> all = [];
        int handed = 0;
        try
        {
            foreach (DrawnFrame<TPixel> frame in frames)
            {
                all.Add(frame);
            }

            int offset = Math.Clamp(range.Start.GetOffset(all.Count), 0, all.Count - 1);
            int stop = Math.Clamp(range.End.GetOffset(all.Count), offset + 1, all.Count);
            while (handed < all.Count)
            {
                int i = handed++;
                if (i >= offset && i < stop)
                {
                    yield return all[i];
                }
                else
                {
                    all[i].Raster.Dispose();
                }
            }
        }
        finally
        {
            // Those not handed on: a frame failed to draw, or the caller stopped.
            for (int i = handed; i < all.Count; i++)
            {
                all[i].Raster.Dispose();
            }
        }
    }

    private static void DrawBatch<TPixel>(Raster<TPixel>?[] batch, int n, int first, FramePlan plan, Func<TimeSpan, Raster<TPixel>> draw)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (n == 1)
        {
            batch[0] = draw(plan.TimeOf(first));
            return;
        }

        try
        {
            Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = n }, k => batch[k] = draw(plan.TimeOf(first + k)));
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
        }
    }

    private static bool SamePixels<TPixel>(Raster<TPixel> a, Raster<TPixel> b)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        for (int y = 0; y < a.Height; y++)
        {
            if (!MemoryMarshal.AsBytes(a.Row(y)).SequenceEqual(MemoryMarshal.AsBytes(b.Row(y))))
            {
                return false;
            }
        }

        return true;
    }
}
