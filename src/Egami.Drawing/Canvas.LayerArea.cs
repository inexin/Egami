using Egami.Operations;

namespace Egami.Drawing;

/// <summary>
/// What a layer holds. Without a drop shadow that is what its bounds, the clip and the filter's reach give. A layer whose filter
/// casts a drop shadow that keeps the size also holds what the shadow comes from, which may lie off the canvas or outside the
/// clip, and the clip bounds inside it cover that, so that nothing casting a shadow is skipped. Every canvas decides it here.
/// </summary>
public abstract partial class Canvas
{
    /// <summary>A layer may grow for a drop shadow to four canvases' pixels, and on a small canvas to this many.</summary>
    private const long GrownPixelsFloor = 4L << 20;

    /// <summary>Gets the bytes of one pixel of a layer this canvas, or the raster canvas drawing for it, makes.</summary>
    private protected virtual int LayerBytesPerPixel => 16;

    /// <summary>Gets what the layer being saved holds, during <see cref="OnSaveLayer"/>.</summary>
    private protected LayerPlan CurrentPlan { get; private set; }

    /// <summary>
    /// Returns what the layer being saved holds, before its state is set; <see langword="null"/> when that changes nothing. A raster
    /// canvas answers from the pixels it has.
    /// </summary>
    private protected virtual LayerPlan? PlanLayer(LayerOptions options)
    {
        Growth? growth = _state.Growth;
        if (growth is null && options.Filter is null)
        {
            return null;
        }

        Rect surface = Pixels(_surface);
        return Plan(
            options,
            Pixels(_state.ClipBounds),
            growth?.Area ?? surface,
            Pixels(growth?.Clip ?? _state.ClipBounds),
            growth?.PlainArea ?? surface,
            options.Bounds is RectF b ? Pixels(MapRect(b, _state.Matrix)) : null,
            growth is not null,
            growth?.Held ?? 0);
    }

    /// <summary>
    /// Decides what a layer holds. Its plain area is the one it has when no layer grows for a shadow: the merge area grown by the
    /// filter's reach, or the bounds or the parent's area where the reach is unknown, as it is for a drop shadow. A layer with a
    /// shadow, and every layer inside one, may be larger than that, within <see cref="Fits"/>; else it takes the plain area, so
    /// that growing never needs more than a limit allows.
    /// </summary>
    /// <param name="options">The layer's options.</param>
    /// <param name="clip">The clip's pixels.</param>
    /// <param name="parent">The pixels the layer below holds.</param>
    /// <param name="plainClip">The clip's pixels when nothing grows; <paramref name="clip"/> unless <paramref name="grown"/>.</param>
    /// <param name="plainParent">The plain area of the layer below; <paramref name="parent"/> unless <paramref name="grown"/>.</param>
    /// <param name="bounds">The pixels of the options' bounds.</param>
    /// <param name="grown">Whether a layer below grew for a shadow.</param>
    /// <param name="held">The bytes the layers below hold.</param>
    private protected LayerPlan Plan(LayerOptions options, Rect clip, Rect parent, Rect plainClip, Rect plainParent, Rect? bounds, bool grown, long held)
    {
        Rect merge = Limit(clip.Intersect(parent), bounds);
        Rect plainMerge = grown ? Limit(plainClip.Intersect(plainParent), bounds) : merge;
        if (merge.IsEmpty)
        {
            return new LayerPlan { Merge = merge, Area = merge, PlainArea = plainMerge, Grown = grown, Held = held };
        }

        LayerRead read = options.Filter is null ? default : RasterOps.ReadsOf(options.Filter, (merge.X, merge.Y, merge.Right, merge.Bottom));
        Rect area = Around(merge, parent);
        Rect plain = plainMerge.IsEmpty ? default : grown ? Around(plainMerge, plainParent) : area;
        Rect covered = default;
        if (read.Shadow)
        {
            covered = Union(Limit(Clamped(read.Area), bounds), merge);
            area = Union(area, covered);
        }

        bool refused = false;
        if ((long)area.Width * area.Height > (long)plain.Width * plain.Height && !Fits(area, options, read, held))
        {
            refused = true;
            area = plain;
            merge = plainMerge;
            covered = Union(covered.Intersect(plain), plainMerge);
        }

        return new LayerPlan
        {
            Merge = merge,
            Area = area,
            PlainArea = plain,
            Covered = covered,
            Grown = grown || read.Shadow,
            Shadow = read.Shadow,
            Refused = refused,
            Held = held + (long)Math.Min((double)area.Width * area.Height * LayerBytesPerPixel * Copies(options), long.MaxValue / 64),
        };

        // Grown by the filter's reach so a blur near the clip's edge sees what is drawn just outside it.
        Rect Around(Rect inside, Rect below)
        {
            if (options.Filter is null)
            {
                return inside;
            }

            Rect around = read.Reach is OperationReach by
                ? new Rect(inside.X - by.X, inside.Y - by.Y, inside.Width + (2 * by.X), inside.Height + (2 * by.Y))
                : bounds ?? below;
            return Union(Limit(around, bounds), inside);
        }
    }

    /// <summary>
    /// Whether a layer larger than its plain area may be made: no more pixels than <see cref="SafetyLimits.MaxPixels"/> and than
    /// four canvases have, measured against the canvas so that nested layers do not add up, and with its copies, the filter's result
    /// and the shadows' alpha planes no more than half of what the layers below leave of <see cref="SafetyLimits.MaxTotalBytes"/>.
    /// The other half is left for what the chain's other steps hold.
    /// </summary>
    private bool Fits(Rect area, LayerOptions options, in LayerRead read, long held)
    {
        SafetyLimits limits = Context.Limits;
        double pixels = (double)area.Width * area.Height;
        if (pixels > Math.Max(4 * Math.Ceiling((double)Width) * Math.Ceiling((double)Height), GrownPixelsFloor) || pixels > limits.MaxPixels)
        {
            return false;
        }

        double bytes = pixels * LayerBytesPerPixel * Copies(options);
        if (options.Filter is not null)
        {
            bytes += pixels * LayerBytesPerPixel;
            bytes += 4.0 * read.Planes * (area.Width + (2.0 * read.PlaneX)) * (area.Height + (2.0 * read.PlaneY));
        }

        // A soft mask is drawn in floats, and a backdrop filter runs on a copy.
        bytes += (options.Mask is null ? 0 : pixels * 16) + (options.Backdrop is null ? 0 : pixels * LayerBytesPerPixel * 2);
        return bytes <= (limits.MaxTotalBytes - held) / 2;
    }

    // The layer itself, and the copies a knockout or a blended non-isolated group keeps.
    private static int Copies(LayerOptions options)
        => options.Knockout ? 2 : !options.Isolated && options.BlendMode != BlendMode.SourceOver ? 3 : 1;

    private static Rect Limit(Rect rect, Rect? bounds) => bounds is Rect limit ? rect.Intersect(limit) : rect;

    private static Rect Union(Rect a, Rect b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            return a.IsEmpty ? b : a;
        }

        int left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
        return new Rect(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
    }

    // Far beyond any layer that can be made, and small enough that a width fits an int.
    private static Rect Clamped((long Left, long Top, long Right, long Bottom) r)
    {
        const long Far = 1 << 29;
        int left = (int)Math.Clamp(r.Left, -Far, Far), top = (int)Math.Clamp(r.Top, -Far, Far);
        return new Rect(left, top, (int)Math.Clamp(r.Right, -Far, Far) - left, (int)Math.Clamp(r.Bottom, -Far, Far) - top);
    }

    /// <summary>The whole pixels of a device rectangle.</summary>
    private static Rect Pixels(RectF device)
        => device.IsFinite && !device.IsEmpty ? device.Intersect(new RectF(-1e8f, -1e8f, 2e8f, 2e8f)).RoundOut() : default;

    /// <summary>What a layer holds, from <see cref="Plan"/>.</summary>
    private protected readonly record struct LayerPlan
    {
        /// <summary>Gets where the layer merges.</summary>
        public Rect Merge { get; init; }

        /// <summary>Gets the pixels the layer holds.</summary>
        public Rect Area { get; init; }

        /// <summary>Gets the pixels it holds when nothing grows.</summary>
        public Rect PlainArea { get; init; }

        /// <summary>Gets, for a layer with a shadow, what of the area its clip bounds cover.</summary>
        public Rect Covered { get; init; }

        /// <summary>Gets a value indicating whether this layer or one below grew for a shadow.</summary>
        public bool Grown { get; init; }

        /// <summary>Gets a value indicating whether the layer's filter casts a shadow that keeps the size.</summary>
        public bool Shadow { get; init; }

        /// <summary>Gets a value indicating whether a larger area was refused.</summary>
        public bool Refused { get; init; }

        /// <summary>Gets the bytes this layer and those below hold.</summary>
        public long Held { get; init; }
    }

    /// <summary>
    /// What a state inside a grown layer keeps beside its clip bounds: the clip bounds, and the layer's area, when nothing grows.
    /// </summary>
    private sealed record class Growth(RectF Clip, Rect Area, Rect PlainArea, long Held);
}
