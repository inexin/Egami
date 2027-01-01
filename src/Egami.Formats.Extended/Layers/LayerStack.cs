using System.Runtime.InteropServices;

using Egami.Formats.Extended.Layers.Filters;
using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Layers;

/// <summary>A layer or group to flatten: its settings, its group's contents bottom to top, and how to get its pixels.</summary>
/// <param name="Layer">The settings.</param>
/// <param name="Children">A group's contents, or <see langword="null"/> for a layer.</param>
/// <param name="Pixels">Gets the layer's pixels, or is <see langword="null"/> when it has none.</param>
/// <param name="Owned">Whether the pixels are disposed once drawn.</param>
/// <param name="X">The left edge on the canvas.</param>
/// <param name="Y">The top edge on the canvas.</param>
/// <param name="Mask">The mask, or <see langword="null"/>.</param>
internal sealed record LayerNode(StackLayer Layer, List<LayerNode>? Children, Func<Raster?>? Pixels, bool Owned, int X, int Y, StackMask? Mask = null)
{
    /// <summary>Gets the filters applied to the layer's or group's own pixels, or <see langword="null"/>.</summary>
    public IReadOnlyList<LayerFilter>? Filters { get; init; }

    /// <summary>Gets whether the mask is applied before the filters rather than after them.</summary>
    public bool MaskFirst { get; init; }

    /// <summary>Gets whether the node is a filter layer: its filters change what is under it, where its mask shows.</summary>
    public bool Adjusts { get; init; }
}

/// <summary>Flattens a tree of layers with <see cref="StackFlattener"/>, one layer at a time.</summary>
internal static class LayerStack
{
    public static bool Is16Bit(Raster pixels) => pixels.Layout.ChannelType == PixelChannelType.Unorm16;

    /// <summary>Flattens the nodes, bottom to top.</summary>
    /// <param name="width">The canvas width.</param>
    /// <param name="height">The canvas height.</param>
    /// <param name="depth">The bits a channel of the result.</param>
    /// <param name="nodes">The layers and groups.</param>
    /// <param name="context">The context whose limits apply.</param>
    /// <param name="warnings">Where to put what was skipped.</param>
    /// <param name="gray">Whether the result is gray and alpha.</param>
    /// <param name="linear">Whether the layers store linear light.</param>
    /// <param name="held">The bytes the caller holds for the whole flattening, such as masks, counted with the canvases.</param>
    /// <param name="cancellationToken">Stops the flattening.</param>
    public static Raster Flatten(int width, int height, int depth, List<LayerNode> nodes, EgamiContext context, WarningList warnings, bool gray = false, bool linear = false, long held = 0, CancellationToken cancellationToken = default)
    {
        StackFlattener flattener = new(width, height, context, warnings, linear, depth == 32) { CancellationToken = cancellationToken };
        LayerWork filtering = LayerWork.Filtering(context.Limits, cancellationToken);
        try
        {
            flattener.Hold(held);
            Add(flattener, nodes, new Rect(0, 0, width, height), context, filtering);
            return flattener.Finish(depth, gray);
        }
        finally
        {
            flattener.ReleaseAll();
        }
    }

    // share: the opacity of the pass-through groups around, which each layer takes.
    // clipAll: a pass-through group around inherits alpha, so each layer in it does.
    private static void Add(StackFlattener flattener, List<LayerNode> nodes, Rect canvas, EgamiContext context, LayerWork filtering, float share = 1, bool clipAll = false)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            LayerNode node = nodes[i];
            filtering.Add(0); // Stops a cancelled load before the next layer is decoded.
            if (node.Adjusts)
            {
                if (node.Layer.IsVisible && node.Filters is { Count: > 0 } && flattener.TryBackdrop(out float[] backdrop, out _))
                {
                    flattener.Drew(Filter(flattener, backdrop, canvas, canvas, share == 1 ? node.Filters : [.. node.Filters.Select(f => f with { Opacity = f.Opacity * share })], node.Mask, null, context, filtering));
                }

                continue;
            }

            if (node.Children is List<LayerNode> children)
            {
                // A pass-through group that something is clipped to is isolated: the clip needs its contents as one layer.
                // So is one with filters, which change that one layer.
                // Krita draws a pass-through group's layers as if there were no group: without its masks and filters, each
                // layer taking its opacity and inherit alpha. Its inherit alpha clips to all under it, so needs no isolation.
                bool shares = node.Layer is { IsPassThrough: true, SharesOpacity: true };
                bool isolate = !shares && (node.Filters is { Count: > 0 } || (i + 1 < nodes.Count && nodes[i + 1].Layer is { IsClipped: true, ClipsToBackdrop: false }));
                StackLayer group = Shared(node.Layer, clipAll) with
                {
                    IsPassThrough = node.Layer.IsPassThrough && !isolate,
                    Opacity = shares ? 1 : node.Layer.Opacity * share,
                };
                // A mask under the group's filters is applied to what is in the group before them, not to what they give.
                bool maskFirst = !shares && node is { MaskFirst: true, Mask: not null, Filters.Count: > 0 };
                flattener.BeginGroup(group, shares || maskFirst ? null : node.Mask);
                Add(flattener, children, canvas, context, filtering, shares ? share * node.Layer.Opacity : 1, shares && (clipAll || node.Layer.IsClipped));
                if (!shares && node.Filters is { Count: > 0 } && flattener.TryBackdrop(out float[] inside, out Rect drawn) && drawn.Width > 0)
                {
                    flattener.Drew(Filter(flattener, inside, canvas, drawn, node.Filters, null, maskFirst ? node.Mask : null, context, filtering));
                }

                flattener.EndGroup();
                continue;
            }

            Raster? pixels = node.Layer.IsVisible ? node.Pixels?.Invoke() : null;
            Raster? filtered = null;
            long held = 0;
            try
            {
                (int x, int y, StackMask? mask) = (node.X, node.Y, node.Mask);
                if (pixels is not null && node.Filters is { Count: > 0 })
                {
                    // The layer's pixels stay while its filters run.
                    held = (long)pixels.Width * pixels.Height * pixels.Layout.BytesPerPixel;
                    flattener.Hold(held);
                    if (Filtered(flattener, pixels, x, y, node, canvas, context, filtering) is (Raster made, Rect bounds))
                    {
                        filtered = made;
                        held += Size(bounds);
                        (x, y) = (bounds.X, bounds.Y);
                        mask = node.MaskFirst ? null : mask;
                    }
                }

                flattener.Add(Shared(node.Layer, clipAll) with { Opacity = node.Layer.Opacity * share }, filtered ?? pixels, x, y, mask);
            }
            finally
            {
                flattener.Drop(held);
                filtered?.Dispose();
                if (node.Owned)
                {
                    pixels?.Dispose();
                }
            }
        }
    }

    private static StackLayer Shared(in StackLayer layer, bool clipAll) => clipAll ? layer with { IsClipped = true, ClipsToBackdrop = true } : layer;

    /// <summary>
    /// Returns a layer's pixels with its filters applied, and where they are on the canvas; <see langword="null"/> for a layer
    /// too far off the canvas to show.
    /// </summary>
    private static (Raster, Rect)? Filtered(StackFlattener flattener, Raster pixels, int left, int top, LayerNode node, Rect canvas, EgamiContext context, LayerWork filtering)
    {
        IReadOnlyList<LayerFilter> filters = node.Filters!;
        long reach = filters.Sum(f => (long)f.Reach);
        if (left >= canvas.Width + reach || top >= canvas.Height + reach || (long)left + pixels.Width <= -reach || (long)top + pixels.Height <= -reach)
        {
            return null;
        }

        Rect bounds = new(left, top, pixels.Width, pixels.Height);
        FilterPixels buffer = Buffer(flattener, bounds, context);
        for (int y = 0; y < bounds.Height; y++)
        {
            Span<float> row = buffer.Data.AsSpan(4 * y * bounds.Width, 4 * bounds.Width);
            pixels.ReadRow(y, 0, MemoryMarshal.Cast<float, RgbaF32>(row));
            for (int i = 0; i < row.Length; i += 4)
            {
                float a = Math.Clamp(row[i + 3], 0, 1);
                row[i] *= a;
                row[i + 1] *= a;
                row[i + 2] *= a;
                row[i + 3] = a;
            }
        }

        if (node.MaskFirst && node.Mask is StackMask mask)
        {
            Cover(buffer, bounds, new FilterRegion(mask.Pixels, mask.Bounds, mask.Outside));
        }

        (buffer, bounds) = Run(flattener, buffer, bounds, canvas, filters, context, filtering);

        flattener.Hold(Size(bounds)); // The raster, which the caller drops.
        Raster<RgbaF32> made = Raster.Create<RgbaF32>(bounds.Width, bounds.Height, context);
        for (int y = 0; y < bounds.Height; y++)
        {
            Span<float> row = MemoryMarshal.Cast<RgbaF32, float>(made.Row(y));
            buffer.Data.AsSpan(4 * y * bounds.Width, row.Length).CopyTo(row);
            for (int i = 0; i < row.Length; i += 4)
            {
                float a = row[i + 3];
                if (a > 0)
                {
                    row[i] /= a;
                    row[i + 1] /= a;
                    row[i + 2] /= a;
                }
            }
        }

        flattener.Drop(Size(bounds)); // The buffer.
        return (made, bounds);
    }

    /// <summary>
    /// Applies filters to the <paramref name="part"/> of a premultiplied canvas, where the <paramref name="mask"/> shows, and
    /// returns the part of the canvas they wrote.
    /// </summary>
    private static Rect Filter(StackFlattener flattener, float[] target, Rect canvas, Rect part, IReadOnlyList<LayerFilter> filters, StackMask? mask, StackMask? under, EgamiContext context, LayerWork filtering)
    {
        FilterPixels buffer = Buffer(flattener, part, context);
        for (int y = 0; y < part.Height; y++)
        {
            target.AsSpan(4 * (((part.Y + y) * canvas.Width) + part.X), 4 * part.Width).CopyTo(buffer.Data.AsSpan(4 * y * part.Width));
        }

        if (under is not null)
        {
            Cover(buffer, part, new FilterRegion(under.Pixels, under.Bounds, under.Outside));
        }

        (buffer, Rect bounds) = Run(flattener, buffer, part, canvas, filters, context, filtering);
        FilterRegion? region = mask is null ? null : new FilterRegion(mask.Pixels, mask.Bounds, mask.Outside);
        int x0 = Math.Max(bounds.X, 0), x1 = Math.Min(bounds.Right, canvas.Width);
        float[] weights = new float[Math.Max(x1 - x0, 0)];
        for (int y = Math.Max(bounds.Y, 0); y < Math.Min(bounds.Bottom, canvas.Height) && weights.Length > 0; y++)
        {
            weights.AsSpan().Fill(1);
            region?.Multiply(weights, x0, y);
            int from = 4 * (((y - bounds.Y) * bounds.Width) + x0 - bounds.X), to = 4 * ((y * canvas.Width) + x0);
            for (int i = 0; i < 4 * weights.Length; i++)
            {
                target[to + i] += (buffer.Data[from + i] - target[to + i]) * weights[i / 4];
            }
        }

        flattener.Drop(Size(bounds));
        int y0 = Math.Max(bounds.Y, 0);
        return new Rect(x0, y0, Math.Max(x1 - x0, 0), Math.Max(Math.Min(bounds.Bottom, canvas.Height) - y0, 0));
    }

    /// <summary>Runs each filter on the pixels in turn, giving it the room it asks for.</summary>
    private static (FilterPixels, Rect) Run(StackFlattener flattener, FilterPixels buffer, Rect bounds, Rect canvas, IReadOnlyList<LayerFilter> filters, EgamiContext context, LayerWork filtering)
    {
        long after = filters.Sum(f => (long)f.Reach);
        foreach (LayerFilter filter in filters)
        {
            // As far as the filter reaches, but not further past the canvas than it, or the filters after it, can bring back.
            int reach = filter.Reach;
            after -= reach;
            int past = (int)Math.Min(Math.Max(reach, after), int.MaxValue / 2);
            int x0 = Math.Min(bounds.X, Math.Max(bounds.X - reach, -past)), y0 = Math.Min(bounds.Y, Math.Max(bounds.Y - reach, -past));
            int x1 = Math.Max(bounds.Right, Math.Min(bounds.Right + reach, canvas.Width + past)), y1 = Math.Max(bounds.Bottom, Math.Min(bounds.Bottom + reach, canvas.Height + past));
            if (filter.WholeCanvas)
            {
                (x0, y0, x1, y1) = (Math.Min(x0, 0), Math.Min(y0, 0), Math.Max(x1, canvas.Width), Math.Max(y1, canvas.Height));
            }

            Rect wider = new(x0, y0, x1 - x0, y1 - y0);
            filtering.Add((long)wider.Width * wider.Height);
            if (wider != bounds)
            {
                FilterPixels more = Buffer(flattener, wider, context);
                for (int y = 0; y < bounds.Height; y++)
                {
                    buffer.Data.AsSpan(4 * y * bounds.Width, 4 * bounds.Width).CopyTo(more.Data.AsSpan(4 * (((y + bounds.Y - y0) * wider.Width) + bounds.X - x0)));
                }

                flattener.Drop(Size(bounds));
                (buffer, bounds) = (more, wider);
            }

            long working = (long)bounds.Width * bounds.Height * filter.WorkingPerPixel;
            flattener.Hold(working);
            filter.Apply(buffer with { Work = filtering }, bounds.X, bounds.Y);
            flattener.Drop(working);
        }

        return (buffer, bounds);
    }

    /// <summary>Returns the bytes of a filter buffer, or of the raster made from it.</summary>
    private static long Size(Rect bounds) => (long)bounds.Width * bounds.Height * 16;

    /// <summary>Returns a clear buffer, held until the caller drops its <see cref="Size"/>.</summary>
    private static FilterPixels Buffer(StackFlattener flattener, Rect bounds, EgamiContext context)
    {
        context.Limits.CheckFrameSize(bounds.Width, bounds.Height);
        long bytes = Size(bounds);
        flattener.Hold(bytes);
        if (bytes / 4 > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, bytes);
        }

        return new FilterPixels(new float[bytes / 4], bounds.Width, bounds.Height);
    }

    private static void Cover(FilterPixels pixels, Rect bounds, FilterRegion region)
    {
        float[] weights = new float[bounds.Width];
        for (int y = 0; y < bounds.Height; y++)
        {
            weights.AsSpan().Fill(1);
            region.Multiply(weights, bounds.X, bounds.Y + y);
            for (int i = 0; i < 4 * bounds.Width; i++)
            {
                pixels.Data[(4 * y * bounds.Width) + i] *= weights[i / 4];
            }
        }
    }
}
