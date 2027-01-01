using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Operations;
using Egami.Operations.Compose;
using Egami.Pixels;

namespace Egami.Formats.Layers;

/// <summary>
/// What every format's layer flattening shares: canvases of premultiplied float pixels the document's size, group frames
/// (isolated and pass-through), clipping groups, opacity, the W3C compositing model and the memory the canvases take. A format
/// derives from it and adds how its layers are rendered and what it blends otherwise.
/// </summary>
internal abstract class LayerFlattener
{
    private protected readonly int _width;
    private protected readonly int _height;
    private protected readonly EgamiContext _context;
    private protected readonly WarningList _warnings;
    private protected readonly List<Frame> _frames = [];
    private protected readonly int _channels;
    private protected readonly int _stride;
    private protected readonly float[] _row;
    private protected float[]? _scratch;
    private protected long _bytes;
    private readonly Dictionary<string, List<string>> _skipped = new(StringComparer.Ordinal);
    private readonly Dictionary<float[], long> _rented = new(ReferenceEqualityComparer.Instance);
    private long _work;

    // Cleared buffers kept for the next layer, a canvas and a coverage plane, so that a layer costs what it covers.
    private float[]? _spareCanvas;
    private float[]? _sparePlane;

    /// <summary>
    /// How many times <see cref="SafetyLimits.MaxPixels"/> one flattening's layers, groups and masks may cover together.
    /// </summary>
    internal const int WorkPerPixelLimit = 256;

    /// <summary>Gets the token that cancels the flattening.</summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>Returns the pixels a flattening, or the layers of one file, may cover together within the limits.</summary>
    internal static long WorkLimit(SafetyLimits limits) =>
        limits.MaxPixels > long.MaxValue / WorkPerPixelLimit ? long.MaxValue : limits.MaxPixels * WorkPerPixelLimit;

    /// <summary>Starts a flattening; the derived class adds the frame everything flattens into, a canvas of <see cref="NewCanvas"/>.</summary>
    /// <param name="width">The canvas width.</param>
    /// <param name="height">The canvas height.</param>
    /// <param name="channels">The color channels of a pixel, before its alpha: 3, or 4 for inks.</param>
    /// <param name="context">The context whose limits the canvases count against.</param>
    /// <param name="warnings">Where to put what was skipped.</param>
    protected LayerFlattener(int width, int height, int channels, EgamiContext context, WarningList warnings)
    {
        (_width, _height, _channels, _stride) = (width, height, channels, channels + 1);
        (_context, _warnings) = (context, warnings);
        _row = new float[_stride * width];
    }

    /// <summary>Returns a clear canvas.</summary>
    private protected float[] NewCanvas() => Allocate((long)_stride * _width * _height);

    /// <summary>Returns a clear canvas, one kept by <see cref="Recycle"/> when there is one.</summary>
    private protected float[] LayerCanvas()
    {
        float[]? spare = _spareCanvas;
        _spareCanvas = null;
        return spare ?? NewCanvas();
    }

    /// <summary>Returns a clear coverage plane of the canvas's size, one kept by <see cref="RecyclePlane"/> when there is one.</summary>
    private protected float[] LayerPlane()
    {
        float[]? spare = _sparePlane;
        _sparePlane = null;
        return spare ?? Allocate((long)_width * _height);
    }

    /// <summary>Takes back a canvas that is 0 outside <paramref name="content"/>, to clear and use again.</summary>
    private protected void Recycle(float[] canvas, Rect content)
    {
        if (_spareCanvas is null)
        {
            Clear(canvas, content);
            _spareCanvas = canvas;
        }
        else
        {
            Release(canvas);
        }
    }

    /// <summary>Takes back a coverage plane that is 0 outside <paramref name="content"/>, to clear and use again.</summary>
    private protected void RecyclePlane(float[] plane, Rect content)
    {
        if (_sparePlane is null)
        {
            for (int y = content.Y; y < content.Bottom; y++)
            {
                plane.AsSpan((y * _width) + content.X, content.Width).Clear();
            }

            _sparePlane = plane;
        }
        else
        {
            Release(plane);
        }
    }

    /// <summary>Counts <paramref name="pixels"/> of work against the limit, and stops when cancelled.</summary>
    private protected void Charge(long pixels)
    {
        CancellationToken.ThrowIfCancellationRequested();
        _work += pixels;
        long limit = WorkLimit(_context.Limits);
        if (_work > limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limit, _work);
        }
    }

    /// <summary>Returns every buffer the flattening still holds to the pool; the flattener cannot be used after.</summary>
    public virtual void ReleaseAll()
    {
        foreach (float[] buffer in _rented.Keys.ToArray())
        {
            Release(buffer);
        }

        _scratch = _spareCanvas = _sparePlane = null;
        _frames.Clear();
    }

    /// <summary>Closes the groups still open, blends what waits and returns the canvas.</summary>
    private protected float[] Complete()
    {
        while (_frames.Count > 1)
        {
            // A group whose end never came: close it as it stands.
            CloseOpenGroup(_frames[^1]);
        }

        Flush(_frames[0]);
        foreach ((string id, List<string> names) in _skipped)
        {
            _warnings.Add(id, Message(id, names));
        }

        return _frames[0].Canvas;
    }

    /// <summary>Closes the top frame, whose group never ended.</summary>
    private protected abstract void CloseOpenGroup(Frame frame);

    /// <summary>Returns the warning for the layers noted under <paramref name="id"/> with <see cref="Skip"/>.</summary>
    protected virtual string Message(string id, List<string> names) => $"{id}: {Listed(names)}.";

    /// <summary>Returns layer names for a warning: the first ten, quoted, and how many more.</summary>
    protected static string Listed(List<string> names) =>
        string.Join(", ", names.Take(10).Select(n => $"\"{n}\"")) + (names.Count > 10 ? $" and {names.Count - 10} more" : "");

    /// <summary>Notes a layer for the warning <paramref name="id"/>, added once the flattening ends.</summary>
    protected void Skip(string id, string name)
    {
        if (!_skipped.TryGetValue(id, out List<string>? names))
        {
            _skipped[id] = names = [];
        }

        if (!names.Contains(name))
        {
            names.Add(name);
        }
    }

    /// <summary>
    /// Returns the canvas a new group draws on: the parent's own when the group is hidden (nothing draws on it), a copy of it
    /// for a pass-through group, else a clear one.
    /// </summary>
    private protected float[] GroupCanvas(Frame parent, bool hidden, bool passThrough)
    {
        if (hidden)
        {
            return parent.Canvas;
        }

        float[] canvas = LayerCanvas();
        if (passThrough)
        {
            Rect content = parent.Content;
            Charge((long)content.Width * content.Height);
            for (int y = content.Y; y < content.Bottom; y++)
            {
                int at = _stride * ((y * _width) + content.X);
                parent.Canvas.AsSpan(at, _stride * content.Width).CopyTo(canvas.AsSpan(at));
            }
        }

        return canvas;
    }

    /// <summary>
    /// Ends a pass-through group: the backdrop before and after its contents, mixed by the group's
    /// <paramref name="opacity"/> and its mask (<see cref="GroupMaskRow"/>).
    /// </summary>
    private protected void MixPassThrough(Frame group, Frame parent, float opacity, BlendSpace? space = null)
    {
        float[] before = parent.Canvas;
        float[] after = group.Canvas;

        // Outside what either canvas holds, both are 0.
        Rect content = group.Content = Union(group.Content, parent.Content);
        Charge((long)content.Width * content.Height);
        for (int y = content.Y; y < content.Bottom; y++)
        {
            Span<float> shape = _row.AsSpan(0, _width);
            GroupMaskRow(group, y, shape);
            int row = _stride * y * _width;
            if (space is BlendSpace mixed)
            {
                for (int x = 0; x < _width; x++)
                {
                    shape[x] *= opacity;
                }

                LayerComposite.MixRow(mixed, after.AsSpan(row, _stride * _width), before.AsSpan(row, _stride * _width), shape, IsLinear);
                continue;
            }

            for (int x = 0; x < _width; x++)
            {
                float t = shape[x] * opacity;
                int at = row + (_stride * x);
                for (int c = 0; c < _stride; c++)
                {
                    before[at + c] += (after[at + c] - before[at + c]) * t;
                }
            }
        }

        parent.Content = content;
        Recycle(after, content);
    }

    /// <summary>
    /// Makes an isolated group's canvas a layer's pixels: cut by its mask (<see cref="GroupMaskRow"/>) and thinned by
    /// <paramref name="fill"/>. Returns its coverage, the clip of what is clipped to it.
    /// </summary>
    private protected float[] CutGroup(Frame group, float fill)
    {
        float[] buffer = group.Canvas;
        float[] clip = LayerPlane();
        Rect held = group.Content;
        for (int y = held.Y; y < held.Bottom; y++)
        {
            Span<float> shape = _row.AsSpan(0, _width);
            GroupMaskRow(group, y, shape);
            int row = y * _width;
            for (int x = held.X; x < held.Right; x++)
            {
                int at = _stride * (row + x);
                float s = shape[x];
                clip[row + x] = buffer[at + _channels] * s;
                float content = s * fill;
                for (int c = 0; c < _stride; c++)
                {
                    buffer[at + c] *= content;
                }
            }
        }

        return clip;
    }

    /// <summary>Writes a row of a group's mask coverage over the whole canvas width; all 1 when it has no mask.</summary>
    private protected virtual void GroupMaskRow(Frame group, int y, Span<float> shape) => shape.Fill(1);

    /// <summary>Blends a frame's waiting layer (and what is clipped to it) onto the frame's canvas.</summary>
    private protected void Flush(Frame frame)
    {
        if (frame.Pending is { Hidden: false, Buffer: not null } pending)
        {
            Rect drawn = DrawnArea(pending);
            frame.Content = Union(frame.Content, drawn);
            Draw(frame, pending);
            Recycle(pending.Buffer, drawn);
            if (pending.Clip is not null)
            {
                RecyclePlane(pending.Clip, pending.Area);
            }
        }

        frame.Pending = null;
    }

    /// <summary>Blends a waiting layer onto its frame's canvas.</summary>
    private protected abstract void Draw(Frame frame, Pending pending);

    /// <summary>Returns the part of the canvas drawing a waiting layer may change, outside which its buffer is 0.</summary>
    private protected virtual Rect DrawnArea(Pending pending) => pending.Area;

    /// <summary>
    /// Blends a clipped layer onto its base's content within the base's coverage, which stays the clipping group's, and clears
    /// it from the scratch buffer it was rendered into.
    /// </summary>
    private protected void BlendClipped(float[] buffer, Rect area, in LayerBlend layer, Pending basis)
    {
        // The part outside the base was rendered too.
        Rect inside = Intersect(area, basis.Area);
        Charge(((long)area.Width * area.Height) - ((long)inside.Width * inside.Height));
        BlendDown(buffer, inside, layer, basis.Buffer!, basis.Clip);
        Clear(buffer, area);
    }

    /// <summary>Gets whether the canvases hold linear light, which <see cref="LayerCompositing"/> needs to know.</summary>
    private protected virtual bool IsLinear => false;

    /// <summary>Gets whether values reach past 0 and 1, so <see cref="LayerCompositing"/> does not stop them there.</summary>
    private protected virtual bool IsFloating => false;

    /// <summary>
    /// Blends premultiplied <paramref name="source"/> within <paramref name="area"/> onto <paramref name="target"/> with the
    /// layer's mode and opacity. With a <paramref name="clip"/> (a clipping base's coverage) the target is taken relative to it,
    /// so the source blends onto the base's content as if the base were opaque, and the base's coverage stays the result's:
    /// a clipped layer draws only where its base is, and as much as the base is there.
    /// </summary>
    private protected void BlendDown(float[] source, Rect area, in LayerBlend layer, float[] target, float[]? clip = null)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        Charge((long)area.Width * area.Height);
        BlendMode mode = layer.Compositing is null && layer.Formula is null ? ModeOf(layer) : BlendMode.SourceOver;
        float[] row = ArrayPool<float>.Shared.Rent(_stride * area.Width);
        try
        {
            for (int y = area.Y; y < area.Bottom; y++)
            {
                int at = _stride * ((y * _width) + area.X);
                Span<float> s = row.AsSpan(0, _stride * area.Width);
                source.AsSpan(at, _stride * area.Width).CopyTo(s);
                Span<float> d = target.AsSpan(at, _stride * area.Width);
                if (clip is not null)
                {
                    Relative(d, clip.AsSpan((y * _width) + area.X, area.Width), divide: true);
                }

                if (layer.Ranges is uint[] ranges)
                {
                    BlendIf(ranges, s, d);
                }

                if (layer.Compositing is LayerCompositing compositing)
                {
                    LayerComposite.BlendRow(compositing, s, d, layer.Opacity, IsLinear, !IsFloating, area.X, y);
                }
                else if (layer.Formula is Func<float, float, float> formula)
                {
                    Separable(formula, s, d, layer.Opacity);
                }
                else if (layer.VideoLuma)
                {
                    BlendKernels.BlendFloat(mode, s, d, default, layer.Opacity, area.X, y, 0.299f, 0.587f, 0.114f);
                }
                else
                {
                    BlendRow(mode, s, d, layer.Opacity, layer.FillOpacity, area.X, y);
                }

                if (clip is not null)
                {
                    Relative(d, clip.AsSpan((y * _width) + area.X, area.Width), divide: false);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(row);
        }
    }

    /// <summary>
    /// Blends a row of premultiplied RGB pixels by the W3C compositing model with a <paramref name="formula"/> of one channel's
    /// backdrop and source values, both straight.
    /// </summary>
    private static void Separable(Func<float, float, float> formula, ReadOnlySpan<float> s, Span<float> d, float opacity)
    {
        for (int at = 0; at < d.Length; at += 4)
        {
            float sa = s[at + 3] * opacity, da = d[at + 3];
            if (sa <= 0)
            {
                continue;
            }

            for (int c = 0; c < 3; c++)
            {
                float source = s[at + c] * opacity;
                float mixed = da > 0 ? formula(d[at + c] / da, s[at + c] / s[at + 3]) : 0;
                d[at + c] = (source * (1 - da)) + (d[at + c] * (1 - sa)) + (sa * da * mixed);
            }

            d[at + 3] = sa + (da * (1 - sa));
        }
    }

    /// <summary>Returns the mode a layer blends with: Normal, with a warning, when Egami has none like the layer's.</summary>
    private protected virtual BlendMode ModeOf(in LayerBlend layer)
    {
        if (layer.Mode is BlendMode mode)
        {
            return mode;
        }

        if (!layer.IsPassThrough)
        {
            Skip("Layers.BlendModeUnknown", layer.Name);
        }

        return BlendMode.SourceOver;
    }

    /// <summary>Thins a row of premultiplied source pixels by a format's blending ranges against the backdrop.</summary>
    private protected virtual void BlendIf(uint[] ranges, Span<float> s, ReadOnlySpan<float> d)
    {
    }

    /// <summary>
    /// Blends a row of premultiplied <paramref name="s"/> onto <paramref name="d"/> with <paramref name="mode"/> and
    /// <paramref name="opacity"/>: core Egami's kernels, unless a format blends the mode otherwise.
    /// </summary>
    private protected virtual void BlendRow(BlendMode mode, Span<float> s, Span<float> d, float opacity, float fill, int x, int y) =>
        BlendKernels.BlendFloat(mode, s, d, default, opacity, x, y);

    /// <summary>Divides premultiplied pixels by the coverage of their clipping base (0 where it is 0), or multiplies them back.</summary>
    private protected void Relative(Span<float> pixels, ReadOnlySpan<float> coverage, bool divide)
    {
        // Floating-point colors reach past 1 and keep it; only coverage (and integer colors) stop there.
        int first = IsFloating ? _channels : 0;
        for (int i = 0; i < coverage.Length; i++)
        {
            float c = coverage[i];
            float f = divide ? (c > 0 ? 1 / c : 0) : c;
            Span<float> p = pixels.Slice(_stride * i, _stride);
            for (int k = 0; k < p.Length; k++)
            {
                p[k] = divide && k >= first ? Math.Min(p[k] * f, 1) : p[k] * f;
            }
        }
    }

    /// <summary>Returns the buffer clipped layers are rendered into, the canvas's size.</summary>
    private protected float[] Scratch() => _scratch ??= Allocate((long)_stride * _width * _height);

    /// <summary>Rents a zeroed buffer of at least <paramref name="floats"/> values from the pool, counting it against <see cref="SafetyLimits.MaxTotalBytes"/>.</summary>
    private protected float[] Allocate(long floats)
    {
        long bytes = floats * 4;
        if (_bytes + bytes > _context.Limits.MaxTotalBytes)
        {
            // The buffers kept for reuse are not needed: give them back first.
            ReleaseSpares();
        }

        Charge(floats / _stride);
        if (floats > Array.MaxLength || _bytes + bytes > _context.Limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _context.Limits.MaxTotalBytes, _bytes + bytes);
        }

        float[] buffer = ArrayPool<float>.Shared.Rent((int)floats);
        Array.Clear(buffer, 0, (int)floats);
        _rented[buffer] = bytes;
        _bytes += bytes;
        return buffer;
    }

    /// <summary>Returns the buffers kept for reuse to the pool.</summary>
    private protected void ReleaseSpares()
    {
        foreach (float[]? spare in (float[]?[])[_spareCanvas, _sparePlane])
        {
            if (spare is not null)
            {
                Release(spare);
            }
        }

        _spareCanvas = _sparePlane = null;
    }

    /// <summary>Returns a buffer from <see cref="Allocate"/> to the pool.</summary>
    private protected void Release(float[] buffer)
    {
        if (_rented.Remove(buffer, out long bytes))
        {
            _bytes -= bytes;
            ArrayPool<float>.Shared.Return(buffer);
        }
    }

    /// <summary>Clears <paramref name="area"/> of a canvas-sized buffer.</summary>
    private protected void Clear(float[] buffer, Rect area)
    {
        for (int y = area.Y; y < area.Bottom; y++)
        {
            buffer.AsSpan(_stride * ((y * _width) + area.X), _stride * area.Width).Clear();
        }
    }

    /// <summary>Returns where two areas overlap, or the empty area.</summary>
    private protected static Rect Intersect(Rect a, Rect b)
    {
        int x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.Right, b.Right), y1 = Math.Min(a.Bottom, b.Bottom);
        return x1 > x0 && y1 > y0 ? new Rect(x0, y0, x1 - x0, y1 - y0) : default;
    }

    /// <summary>Returns the smallest area holding both.</summary>
    private protected static Rect Union(Rect a, Rect b)
    {
        if (a.Width <= 0 || a.Height <= 0)
        {
            return b;
        }

        if (b.Width <= 0 || b.Height <= 0)
        {
            return a;
        }

        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Rect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    /// <summary>
    /// Returns an RGB canvas (a gray one with equal channels) as a raster of <paramref name="depth"/> bits a channel (8, 16,
    /// or 32 for floats), with alpha only when some pixel is not opaque.
    /// </summary>
    private protected Raster Output(float[] canvas, int depth, bool gray)
    {
        float full = depth == 8 ? 255 : depth == 16 ? 65535 : 1;
        bool opaque = true;
        for (int i = _channels, n = _stride * _width * _height; i < n; i += _stride)
        {
            if (MathF.Round(Math.Clamp(canvas[i], 0, 1) * (depth == 32 ? 65535 : full)) < (depth == 32 ? 65535 : full))
            {
                opaque = false;
                break;
            }
        }

        return (depth, gray, opaque) switch
        {
            (8, true, true) => Write<Gray8>(canvas, 1, false, 255),
            (8, true, false) => Write<GrayAlpha8>(canvas, 1, true, 255),
            (8, false, true) => Write<Rgb8>(canvas, 3, false, 255),
            (8, false, false) => Write<Rgba8>(canvas, 3, true, 255),
            (16, true, true) => Write<Gray16>(canvas, 1, false, 65535),
            (16, true, false) => Write<GrayAlpha16>(canvas, 1, true, 65535),
            (16, false, true) => Write<Rgb16>(canvas, 3, false, 65535),
            (16, false, false) => Write<Rgba16>(canvas, 3, true, 65535),
            (_, true, true) => Write<GrayF32>(canvas, 1, false, 1),
            (_, false, true) => Write<RgbF32>(canvas, 3, false, 1),
            _ => Write<RgbaF32>(canvas, 3, true, 1),
        };
    }

    /// <summary>Writes the canvas, straight, into a raster of <paramref name="colors"/> channels (and alpha), as bytes, 16-bit words or floats.</summary>
    private protected Raster<TPixel> Write<TPixel>(float[] canvas, int colors, bool alpha, float full)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Raster.Create<TPixel>(_width, _height, _context);
        int step = colors + (alpha ? 1 : 0);
        for (int y = 0; y < _height; y++)
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(raster.Row(y));
            for (int x = 0; x < _width; x++)
            {
                int at = 4 * ((y * _width) + x);
                float a = Math.Clamp(canvas[at + 3], 0, 1);
                for (int c = 0; c <= colors; c++)
                {
                    if (c == colors && !alpha)
                    {
                        break;
                    }

                    float v = c == colors ? a : a > 0 ? canvas[at + c] / a : 0;
                    if (full == 1)
                    {
                        MemoryMarshal.Cast<byte, float>(bytes)[(x * step) + c] = c == colors ? a : v;
                    }
                    else if (full == 255)
                    {
                        bytes[(x * step) + c] = (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
                    }
                    else
                    {
                        MemoryMarshal.Cast<byte, ushort>(bytes)[(x * step) + c] = (ushort)MathF.Round(Math.Clamp(v, 0, 1) * 65535, MidpointRounding.AwayFromZero);
                    }
                }
            }
        }

        return raster;
    }

    /// <summary>One open group: its canvas, whether it is hidden or passes through, and the layer waiting to blend down (the clipping base).</summary>
    private protected class Frame(float[] canvas, bool hidden, bool passThrough)
    {
        public float[] Canvas { get; } = canvas;

        public bool Hidden { get; } = hidden;

        public bool PassThrough { get; } = passThrough;

        public Pending? Pending { get; set; }

        /// <summary>Gets or sets the area outside which the canvas is 0.</summary>
        public Rect Content { get; set; }
    }

    /// <summary>A layer rendered and waiting to blend down: its premultiplied content, its coverage (the clip of what is clipped to it) and its area.</summary>
    private protected class Pending(float[]? buffer, float[]? clip, Rect area, bool hidden)
    {
        public float[]? Buffer { get; } = buffer;

        public float[]? Clip { get; } = clip;

        public Rect Area { get; } = area;

        public bool Hidden { get; } = hidden;
    }

    /// <summary>How a layer blends down.</summary>
    /// <param name="Name">The layer's name, for warnings.</param>
    /// <param name="Mode">Its mode, or <see langword="null"/> when Egami has none like it.</param>
    /// <param name="Opacity">Its opacity.</param>
    /// <param name="FillOpacity">Its fill opacity; 1 for formats without one.</param>
    /// <param name="IsPassThrough">Whether the mode is a group's pass through, which is Normal without a warning.</param>
    /// <param name="Ranges">Its blending ranges, or <see langword="null"/> when they hide nothing.</param>
    /// <param name="Compositing">How it composites instead of <paramref name="Mode"/>, or <see langword="null"/>.</param>
    /// <param name="Formula">A format's own separable mode, used in place of <paramref name="Mode"/>; RGB canvases only.</param>
    private protected readonly record struct LayerBlend(string Name, BlendMode? Mode, float Opacity, float FillOpacity = 1, bool IsPassThrough = false, uint[]? Ranges = null, LayerCompositing? Compositing = null, Func<float, float, float>? Formula = null)
    {
        /// <summary>Gets whether the modes that weigh colors use Rec. 601's weights; RGB canvases only.</summary>
        public bool VideoLuma { get; init; }
    }
}
