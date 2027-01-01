using System.Runtime.InteropServices;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Layers;

/// <summary>One layer or group of a layer stack, as <see cref="StackFlattener"/> takes it.</summary>
/// <param name="Name">The name, for warnings.</param>
/// <param name="Opacity">The opacity, 0 to 1.</param>
/// <param name="BlendMode">The mode, or <see langword="null"/> when Egami has none like the layer's; it draws as Normal.</param>
/// <param name="IsVisible">Whether it is shown.</param>
/// <param name="IsClipped">Whether it is clipped to the layer below it.</param>
/// <param name="IsPassThrough">For a group: its contents draw straight onto the backdrop instead of being flattened first.</param>
/// <param name="ModeName">The app's name of the mode, for the warning when Egami has none like it.</param>
/// <param name="Compositing">How the app composites it, when that is more than <paramref name="BlendMode"/> on stored values.</param>
/// <param name="Formula">The app's own separable mode, blended in place of <paramref name="BlendMode"/>.</param>
/// <param name="ClipsToBackdrop">A clipped layer that is clipped to all that is under it in its group (Krita's inherit alpha), not to the layer below.</param>
internal readonly record struct StackLayer(string Name, float Opacity, BlendMode? BlendMode, bool IsVisible, bool IsClipped = false, bool IsPassThrough = false, string ModeName = "", LayerCompositing? Compositing = null, Func<float, float, float>? Formula = null, bool ClipsToBackdrop = false)
{
    /// <summary>For a pass-through group: its opacity goes to each layer in it and its mask is not applied, as OpenRaster says and Krita draws.</summary>
    public bool SharesOpacity { get; init; }

    /// <summary>Gets whether Hue, Saturation, Color, Luminosity, Darker and Lighter Color weigh colors as video does (Rec. 601), as Krita does.</summary>
    public bool VideoLuma { get; init; }
}

/// <summary>A layer's mask: coverage from <paramref name="Pixels"/> placed at <paramref name="Bounds"/>, and <paramref name="Outside"/> (0 to 1) elsewhere.</summary>
internal sealed record StackMask(Raster Pixels, Rect Bounds, float Outside);

/// <summary>
/// Flattens a layer stack that is not a PSD's records, bottom to top: <see cref="Add"/> for each layer, and
/// <see cref="BeginGroup"/> and <see cref="EndGroup"/> around a group's contents. Blending is the W3C compositing model on
/// stored values, with core Egami's blend modes, unless a layer brings its <see cref="LayerCompositing"/>. Layers can be
/// disposed as soon as they are added.
/// </summary>
internal sealed class StackFlattener : LayerFlattener
{
    private float[]? _shape;
    private float[]? _maskRow;

    /// <summary>Starts a flattening.</summary>
    /// <param name="width">The canvas width.</param>
    /// <param name="height">The canvas height.</param>
    /// <param name="context">The context whose limits the canvases count against.</param>
    /// <param name="warnings">Where to put what was skipped.</param>
    /// <param name="linear">Whether the layers' stored values are linear light, which <see cref="LayerCompositing"/> needs to know.</param>
    /// <param name="floating">Whether the values reach past 0 and 1, so <see cref="LayerCompositing"/> does not stop them there.</param>
    public StackFlattener(int width, int height, EgamiContext context, WarningList warnings, bool linear = false, bool floating = false)
        : base(width, height, 3, context, warnings)
    {
        (IsLinear, IsFloating) = (linear, floating);
        _frames.Add(new GroupFrame(NewCanvas(), false, default, null));
    }

    /// <summary>
    /// Gets the bytes of canvases a flattening needs at the most: the root, one per open group level, the waiting layer and
    /// the clipped one, at 16 bytes a pixel, and two coverage planes.
    /// </summary>
    public static long WorkingBytes(int width, int height, int depth) => (long)width * height * ((16L * (depth + 3)) + 8);

    /// <summary>
    /// Counts <paramref name="bytes"/> the load holds beside the canvases, such as a filter's buffers, against the same limit,
    /// until <see cref="Drop"/>.
    /// </summary>
    /// <exception cref="LimitExceededException">The canvases and what is held would break <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    public void Hold(long bytes)
    {
        if (bytes > _context.Limits.MaxTotalBytes - _bytes)
        {
            // The canvas and plane kept for reuse are not needed: give them back before refusing.
            ReleaseSpares();
        }

        if (bytes > _context.Limits.MaxTotalBytes - _bytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _context.Limits.MaxTotalBytes, _bytes + bytes);
        }

        _bytes += bytes;
    }

    /// <summary>Takes back what <see cref="Hold"/> counted.</summary>
    public void Drop(long bytes) => _bytes -= bytes;

    /// <summary>Adds a layer with its pixels at <paramref name="x"/>, <paramref name="y"/> on the canvas.</summary>
    public void Add(in StackLayer layer, Raster? pixels, int x, int y, StackMask? mask = null)
    {
        GroupFrame frame = (GroupFrame)_frames[^1];
        bool clipped = layer.IsClipped && !layer.ClipsToBackdrop && frame.Pending is not null;
        LayerPending? basis = clipped ? (LayerPending)frame.Pending! : null;
        if (!clipped)
        {
            Flush(frame);
        }

        // A layer without pixels (one that could not be read) draws nothing, whatever its mode.
        if (frame.Hidden || !layer.IsVisible || pixels is null || (basis?.Hidden ?? false))
        {
            if (!clipped)
            {
                frame.Pending = new LayerPending(null, null, default, layer, hidden: true);
            }

            return;
        }

        float[] buffer = clipped ? Scratch() : LayerCanvas();
        float[]? clip = clipped ? null : LayerPlane();
        Rect area = Render(pixels, x, y, mask, buffer, clip);
        if (clipped)
        {
            BlendClipped(buffer, Unbounded(layer) ? Canvas : area, Blend(layer), basis!);
            return;
        }

        frame.Drawing = Union(frame.Drawing, area);
        frame.Pending = new LayerPending(buffer, clip, area, layer, hidden: false);
    }

    /// <summary>
    /// Draws what is waiting, then gives the open group's canvas, premultiplied, for a filter to change in place, and the part
    /// of it layers have drawn on. Returns <see langword="false"/> in a hidden group.
    /// </summary>
    public bool TryBackdrop(out float[] canvas, out Rect drawn)
    {
        GroupFrame frame = (GroupFrame)_frames[^1];
        if (!frame.Hidden)
        {
            Flush(frame);
        }

        (canvas, drawn) = (frame.Canvas, frame.Drawing);
        if (!frame.Hidden)
        {
            // The caller may change any of it.
            frame.Content = Canvas;
        }

        return !frame.Hidden;
    }

    /// <summary>Notes that a filter drew on <paramref name="area"/> of the open group's canvas, which may lie past what its layers did.</summary>
    public void Drew(Rect area)
    {
        GroupFrame frame = (GroupFrame)_frames[^1];
        if (!frame.Hidden && area.Width > 0 && area.Height > 0)
        {
            frame.Drawing = Union(frame.Drawing, area);
        }
    }

    /// <summary>Opens a group; the layers added until <see cref="EndGroup"/> are inside it.</summary>
    public void BeginGroup(in StackLayer group, StackMask? mask = null)
    {
        GroupFrame parent = (GroupFrame)_frames[^1];
        bool clipped = group.IsClipped && !group.ClipsToBackdrop && parent.Pending is not null;
        if (!clipped)
        {
            Flush(parent);
        }

        bool hidden = parent.Hidden || !group.IsVisible || (clipped && parent.Pending!.Hidden);
        bool passThrough = group.IsPassThrough && !clipped;
        _frames.Add(new GroupFrame(GroupCanvas(parent, hidden, passThrough), hidden, group, mask, passThrough)
        {
            Drawn = passThrough && parent.Drawn,
            Content = passThrough ? parent.Content : default,
        });
    }

    /// <summary>Closes the group <see cref="BeginGroup"/> opened last.</summary>
    public void EndGroup()
    {
        if (_frames.Count > 1)
        {
            CloseOpenGroup(_frames[^1]);
        }
    }

    /// <summary>
    /// Flattens what is left and returns the canvas, always with alpha: 8 or 16 bits a channel, or 32 for floats, as
    /// <paramref name="depth"/> says; gray and alpha for a <paramref name="gray"/> document (floats stay RGBA).
    /// </summary>
    public Raster Finish(int depth, bool gray = false)
    {
        try
        {
            float[] canvas = Complete();
            return (depth, gray) switch
            {
                (8, false) => Write<Rgba8>(canvas, 3, true, 255),
                (8, true) => Write<GrayAlpha8>(canvas, 1, true, 255),
                (16, false) => Write<Rgba16>(canvas, 3, true, 65535),
                (16, true) => Write<GrayAlpha16>(canvas, 1, true, 65535),
                _ => Write<RgbaF32>(canvas, 3, true, 1),
            };
        }
        finally
        {
            ReleaseAll();
        }
    }

    private protected override bool IsLinear { get; }

    private protected override bool IsFloating { get; }

    private protected override void CloseOpenGroup(Frame open)
    {
        GroupFrame frame = (GroupFrame)open;
        Flush(frame);
        _frames.RemoveAt(_frames.Count - 1);
        GroupFrame parent = (GroupFrame)_frames[^1];
        StackLayer group = frame.Layer;
        bool toBasis = group.IsClipped && !group.ClipsToBackdrop && parent.Pending is not null;
        if (frame.Hidden)
        {
            // What is clipped to a hidden group is hidden with it.
            if (!toBasis)
            {
                parent.Pending = new LayerPending(null, null, default, group, hidden: true);
            }

            return;
        }

        parent.Drawing = Union(parent.Drawing, frame.Drawing);
        if (frame.PassThrough)
        {
            MixPassThrough(frame, parent, group.Opacity, _stride == 4 ? group.Compositing?.CompositeIn : null);
            parent.Drawn |= frame.Drawn;
            return;
        }

        // A group nothing was drawn in shows nothing, unless its mode changes what is under it where it is transparent.
        if (!Unbounded(group) && frame.Content.Width <= 0)
        {
            Recycle(frame.Canvas, frame.Content);
            if (!toBasis)
            {
                parent.Drawn = true;
                parent.Pending = new LayerPending(null, null, default, group, hidden: true);
            }

            return;
        }

        float[] clip = CutGroup(frame, 1);
        if (group.IsClipped && !group.ClipsToBackdrop && parent.Pending is { Hidden: false } basis)
        {
            BlendDown(frame.Canvas, Intersect(Unbounded(group) ? Canvas : basis.Area, basis.Area), Blend(group), basis.Buffer!, basis.Clip);
            Recycle(frame.Canvas, frame.Content);
            RecyclePlane(clip, frame.Content);
            return;
        }

        parent.Pending = new LayerPending(frame.Canvas, clip, frame.Content, group, hidden: false);
    }

    private protected override void Draw(Frame frame, Pending pending)
    {
        StackLayer layer = ((LayerPending)pending).Layer;
        GroupFrame group = (GroupFrame)frame;
        if (!group.Drawn && layer.Compositing is LayerCompositing compositing)
        {
            layer = layer with { Compositing = compositing.Lowest() };
        }

        group.Drawn = true;
        Rect area = Unbounded(layer) ? Canvas : pending.Area;
        if (!layer.ClipsToBackdrop)
        {
            BlendDown(pending.Buffer!, area, Blend(layer), frame.Canvas);
            return;
        }

        // What is under the layer is its clipping base, so it draws only where something is, and as much as it is there.
        float[] coverage = Allocate((long)_width * _height);
        for (int i = 0; i < _width * _height; i++)
        {
            coverage[i] = frame.Canvas[(4 * i) + 3];
        }

        BlendDown(pending.Buffer!, area, Blend(layer), frame.Canvas, coverage);
        Release(coverage);
    }

    private protected override void GroupMaskRow(Frame group, int y, Span<float> shape)
    {
        shape.Fill(1);
        if (((GroupFrame)group).Mask is StackMask mask)
        {
            ApplyMask(mask, y, 0, shape);
        }
    }

    private Rect Canvas => new(0, 0, _width, _height);

    /// <summary>Returns whether a mode changes the backdrop where the source is transparent, so it works on the whole canvas.</summary>
    private static bool Unbounded(in StackLayer layer) => layer.Compositing?.Unbounded ?? layer.BlendMode is BlendMode.Clear or BlendMode.Source
        or BlendMode.SourceIn or BlendMode.DestinationIn or BlendMode.SourceOut or BlendMode.DestinationAtop or BlendMode.Modulate;

    private protected override Rect DrawnArea(Pending pending) => Unbounded(((LayerPending)pending).Layer) ? Canvas : pending.Area;

    protected override string Message(string id, List<string> names) => id == "Layers.BlendModeUnknown"
        ? $"Layers with a blend mode Egami does not have were blended Normal: {Listed(names)}."
        : base.Message(id, names);

    private static LayerBlend Blend(in StackLayer layer) =>
        new(layer.BlendMode is null ? $"{layer.Name} ({layer.ModeName})" : layer.Name, layer.BlendMode, layer.Opacity, IsPassThrough: layer.IsPassThrough, Compositing: layer.Compositing, Formula: layer.Formula) { VideoLuma = layer.VideoLuma };

    /// <summary>Renders the layer's part of the canvas into <paramref name="buffer"/>, premultiplied, and its coverage into <paramref name="clip"/>.</summary>
    private Rect Render(Raster pixels, int left, int top, StackMask? mask, float[] buffer, float[]? clip)
    {
        // In longs: an offset near int.MaxValue plus the layer's size must not wrap.
        long x0 = Math.Max(0L, left), y0 = Math.Max(0L, top);
        long x1 = Math.Min(_width, (long)left + pixels.Width), y1 = Math.Min(_height, (long)top + pixels.Height);
        if (x1 <= x0 || y1 <= y0)
        {
            return default;
        }

        Rect area = new((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
        Span<float> colors = _row.AsSpan(0, _stride * area.Width);
        Span<float> shape = (_shape ??= new float[_width]).AsSpan(0, area.Width);
        for (int y = area.Y; y < area.Bottom; y++)
        {
            pixels.ReadRow(y - top, area.X - left, MemoryMarshal.Cast<float, RgbaF32>(colors));
            shape.Fill(1);
            if (mask is not null)
            {
                ApplyMask(mask, y, area.X, shape);
            }

            int row = y * _width;
            for (int x = 0; x < area.Width; x++)
            {
                float a = Math.Clamp(colors[(4 * x) + 3], 0, 1) * shape[x];
                int at = 4 * (row + area.X + x);
                buffer[at] = colors[4 * x] * a;
                buffer[at + 1] = colors[(4 * x) + 1] * a;
                buffer[at + 2] = colors[(4 * x) + 2] * a;
                buffer[at + 3] = a;
                if (clip is not null)
                {
                    clip[row + area.X + x] = a;
                }
            }
        }

        return area;
    }

    /// <summary>Multiplies a row of coverage from canvas column <paramref name="x0"/> by the mask.</summary>
    private void ApplyMask(StackMask mask, int y, int x0, Span<float> shape)
    {
        Rect bounds = mask.Bounds;
        int from = Math.Clamp(bounds.X - x0, 0, shape.Length), to = Math.Clamp(bounds.Right - x0, 0, shape.Length);
        if (y < bounds.Y || y >= bounds.Bottom || from >= to)
        {
            from = to = 0;
        }

        for (int i = 0; i < shape.Length; i++)
        {
            if (i < from || i >= to)
            {
                shape[i] *= mask.Outside;
            }
        }

        if (from < to)
        {
            Span<GrayF32> values = MemoryMarshal.Cast<float, GrayF32>((_maskRow ??= new float[_width]).AsSpan(0, to - from));
            mask.Pixels.ReadRow(y - bounds.Y, x0 + from - bounds.X, values);
            for (int i = 0; i < values.Length; i++)
            {
                shape[from + i] *= Math.Clamp(values[i].L, 0, 1);
            }
        }
    }

    private sealed class GroupFrame(float[] canvas, bool hidden, StackLayer layer, StackMask? mask, bool passThrough = false)
        : Frame(canvas, hidden, passThrough)
    {
        public StackLayer Layer { get; } = layer;

        public StackMask? Mask { get; } = mask;

        /// <summary>Gets or sets whether a layer has drawn on the canvas, so the next one has something under it.</summary>
        public bool Drawn { get; set; }

        /// <summary>Gets or sets the part of the canvas layers have drawn on.</summary>
        public Rect Drawing { get; set; }
    }

    private sealed class LayerPending(float[]? buffer, float[]? clip, Rect area, StackLayer layer, bool hidden)
        : Pending(buffer, clip, area, hidden)
    {
        public StackLayer Layer { get; } = layer;
    }
}
