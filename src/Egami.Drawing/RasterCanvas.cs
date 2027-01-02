using System.Buffers;
using System.Numerics;

using Egami.Drawing.Geometry;
using Egami.Drawing.Rasterization;
using Egami.Operations;
using Egami.Pixels;
using Egami.Tracing;

namespace Egami.Drawing;

/// <summary>
/// The raster backend: a canvas that draws into a raster's pixels, with exact-area antialiasing, blended through Egami's
/// Compositor in the pixel type's own precision. A clip that is a pixel-aligned rectangle stays a rectangle; any other clip
/// becomes a coverage mask over the clip's bounds. A call whose area exceeds 256 KiB of destination rows spreads its rows over
/// up to <see cref="EgamiContext.MaxParallelism"/> cores, with the same pixels at any core count.
/// <para>
/// A layer from <see cref="Canvas.SaveLayer(LayerOptions?)"/> is premultiplied in the raster's class (PremulRgba8 for 8-bit
/// rasters, PremulRgbaF32 for deeper ones) and covers only its bounds inside the clip, grown by its filter's reach; its memory
/// comes from the raster's <see cref="EgamiContext"/> and is released at <see cref="Canvas.Restore"/>.
/// </para>
/// </summary>
/// <typeparam name="TPixel">The raster's pixel type.</typeparam>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="canvas"/>
/// </example>
public sealed partial class RasterCanvas<TPixel> : Canvas
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly EgamiContext _context;

    private protected override EgamiContext Context => _context;
    private readonly CoverageRasterizer _rasterizer;

    private CoverageRasterizer? _exactRasterizer;
    private readonly EdgeList _edges = new();
    private readonly DrawTools _tools;
    private readonly Stack<ClipState> _clips = new();
    private readonly Stack<Layer> _layers = new();
    private readonly bool _pixelOffset;
    private RasterTarget _target;
    private ClipState _clip;
    private PackageSession? _trace;

    /// <summary>The widest pen, in device pixels, that GDI+ draws as a thin line under <see cref="Antialiasing.GdiPlus"/>.</summary>
    private const float GdiPlusThinPen = 1.5f;

    /// <summary>Initializes a new instance of the <see cref="RasterCanvas{TPixel}"/> class over a raster's first frame.</summary>
    /// <param name="raster">The raster to draw on.</param>
    /// <param name="options">The settings, or <see langword="null"/> for <see cref="CanvasOptions.Default"/>.</param>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="canvas"/>
    /// </example>
    public RasterCanvas(Raster<TPixel> raster, CanvasOptions? options = null)
        : this(Plane(raster), raster.Context, options)
    {
    }

    internal RasterCanvas(PixelPlane<TPixel> plane, EgamiContext context, CanvasOptions? options)
        : this(new RasterTarget<TPixel>(plane), context, options)
    {
    }

    /// <summary>Initializes a new instance over any target, such as an ink raster's planes; <typeparamref name="TPixel"/> is then only the type images are read in.</summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Drawing.cs" region="ink-canvas"/>
    /// </example>
    internal RasterCanvas(RasterTarget target, EgamiContext context, CanvasOptions? options)
        : base(target.Area.Width, target.Area.Height)
    {
        _context = context;

        // Curves are what turns a small path into many edges (16 bytes each): their total follows the context's byte limit.
        _edges.CurveLimit = (int)Math.Clamp(context.Limits.MaxTotalBytes / 16, 1 << 16, Flattener.MaxCurveLines);
        Options = options ?? CanvasOptions.Default;
        _rasterizer = new CoverageRasterizer(context.Memory, context.MaxParallelism) { GdiPlus = Options.Antialiasing == Antialiasing.GdiPlus };
        _pixelOffset = Options.PixelOffset == PixelOffset.None;
        _tools = new DrawTools(_rasterizer, _edges, Options, context);
        _target = target;
        _clip = new ClipState(target.Area, null);
        _trace = PackageSession.Start(DrawingTracer.Source, DrawingTracer.Canvas);
        if (_trace?.Recorded is { } activity)
        {
            activity.SetTag("egami.width", target.Area.Width);
            activity.SetTag("egami.height", target.Area.Height);
        }
    }

    /// <summary>Gets the canvas's settings.</summary>
    public CanvasOptions Options { get; }

    /// <summary>
    /// Gets the matrix that takes paths, their paints and clips to device pixels: <see cref="Canvas.Matrix"/>, moved half a pixel
    /// right and down for <see cref="PixelOffset.None"/>. Images keep <see cref="Canvas.Matrix"/> and move by
    /// <see cref="PixelCentreShift"/> instead.
    /// </summary>
    private Matrix3x2 GeometryMatrix
    {
        get
        {
            Matrix3x2 m = Matrix;
            if (_pixelOffset)
            {
                m.M31 += 0.5f;
                m.M32 += 0.5f;
            }

            return m;
        }
    }

    /// <summary>Gets or sets the number of row bands every call uses, for tests; 0 lets the size decide.</summary>
    internal int ForcedBands
    {
        get => _rasterizer.ForcedBands;
        set => _rasterizer.ForcedBands = value;
    }

    /// <summary>Gets the device rectangle the current layer covers, for tests; the whole raster outside layers.</summary>
    internal Rect TargetArea => _target.Area;

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        _clip.Mask?.Dispose();
        _clip = new ClipState(default, null);
        _rasterizer.Dispose();
        _exactRasterizer?.Dispose();
        _glyphStrip?.Dispose();
        _trace?.End();
        _trace = null;
        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override void OnSave() => _clips.Push(_clip);

    // Text is not affected by Antialiasing.GdiPlus, and its cached masks serve every canvas, so it takes the exact areas.
    private CoverageRasterizer TextRasterizer => _rasterizer.GdiPlus
        ? _exactRasterizer ??= new CoverageRasterizer(_context.Memory, _context.MaxParallelism)
        : _rasterizer;

    // Whether a pen whose mean device width is under a pixel is a pixel or more wide in some direction, as under a transform that
    // scales the two axes very differently: then it draws as its outline, not as a faint hairline.
    private static bool IsWideOneWay(Matrix3x2 m, float width, float mean)
    {
        double a = ((double)m.M11 * m.M11) + ((double)m.M12 * m.M12), b = ((double)m.M21 * m.M21) + ((double)m.M22 * m.M22);
        double c = ((double)m.M11 * m.M21) + ((double)m.M12 * m.M22), half = (a - b) / 2;
        double widest = width * Math.Sqrt(((a + b) / 2) + Math.Sqrt((half * half) + (c * c)));
        return widest >= 1 && widest > mean * 1.0001;
    }

    /// <inheritdoc/>
    protected override void OnRestore() => PopClip();

    /// <inheritdoc/>
    /// <remarks>
    /// Allocates the layer over the options' bounds inside the clip, grown by the filter's reach (the whole bounds, or the raster,
    /// when the reach is unknown, and for a drop shadow that keeps the size also what the shadow comes from), and starts it
    /// transparent, as a copy of the backdrop, or as the filtered backdrop. Inside the layer the clip is the layer's rectangle:
    /// the clip of this call applies once, when the layer is merged.
    /// </remarks>
    protected override void OnSaveLayer(LayerOptions options)
    {
        _clips.Push(_clip);
        bool saved = false;
        try
        {
            PushLayer(options);
            saved = true;
        }
        finally
        {
            if (!saved)
            {
                _clip = _clips.Pop();
            }
        }
    }

    // A shadow layer's blur is in device pixels, as a mask blur is.
    private LayerOptions Scaled(LayerOptions options)
        => BlurScale != 1 && options.Filter?.Target is ShadowBlur shadow
            ? options with { Filter = new ShadowBlur(MathF.Min(shadow.Sigma * BlurScale, MaskBlur.MaxSigma)).Apply }
            : options;

    private void PushLayer(LayerOptions options)
    {
        options = Scaled(options);
        RasterTarget parent = _target;
        LayerPlan plan = _plan;
        Rect area = plan.Area, merge = plan.Merge, plain = plan.PlainArea;
        Rect below = _clip.Plain is not null ? _layers.Peek().PlainArea : parent.Area;

        // Steps that go by position stay where they were on the plain area; the plan refused a filter that cannot.
        if (options.Filter is not null && !plain.IsEmpty && area != plain
            && RasterOps.MovedTo(options.Filter, plain.X - area.X, plain.Y - area.Y) is Action<RasterOps> moved)
        {
            options = options with { Filter = moved };
        }
        if (merge.IsEmpty)
        {
            _layers.Push(new Layer(parent, null, options, merge, plan.PlainArea, plan.Held));
            _clip = new ClipState(default, null);
            return;
        }

        RasterTarget layer = parent.CreateLayer(area, _context, options);
        try
        {
            if (options.Backdrop is not null)
            {
                StartFromBackdrop(parent, layer, area, plain, below, options.Backdrop);
            }
            else if (!options.Isolated)
            {
                // Inside a knockout group a group's backdrop is the knockout group's first content, not what its earlier
                // elements drew (ISO 32000 11.4.6.2).
                Rect shared = area.Intersect(parent.Area);
                if (!shared.IsEmpty)
                {
                    layer.CopyFrom(parent.KnockoutBackdrop ?? parent, shared);
                }

                // Merged with a blend mode, the group's own content must be told apart from the backdrop it started as.
                if (options.BlendMode != BlendMode.SourceOver && !options.Knockout)
                {
                    RasterTarget first = layer.CreateLayer(area, _context);
                    first.CopyFrom(layer, area);
                    layer.GroupBackdrop = first;
                    layer.GroupAlpha = new float[area.Width * area.Height];
                }
            }

            if (options.Knockout)
            {
                RasterTarget first = layer.CreateLayer(area, _context);
                first.CopyFrom(layer, area);
                layer.KnockoutBackdrop = first;
            }
        }
        catch
        {
            layer.Dispose();
            throw;
        }

        if (parent.KnockoutBackdrop is not null || parent.Shape is not null)
        {
            layer.Shape = new float[area.Width * area.Height];
        }

        _layers.Push(new Layer(parent, layer, options, merge, plan.PlainArea, plan.Held));
        _target = layer;
        _clip = new ClipState(area, null, plan.Grown ? new PlainClip(plan.PlainArea) : null);
    }

    /// <inheritdoc/>
    /// <remarks>Filters the layer, multiplies it by its soft mask, and merges it with its opacity and blend mode through the restored clip.</remarks>
    protected override void OnRestoreLayer()
    {
        Layer layer = _layers.Pop();
        PopClip();
        _target = layer.Parent;
        if (layer.Target is not RasterTarget pixels)
        {
            return;
        }

        try
        {
            LayerOptions options = layer.Options;
            pixels.RemoveGroupBackdrop();
            bool spread = false;
            if (options.Filter is not null)
            {
                pixels.Filter(options.Filter);

                // A filter that reads past a pixel moves or spreads what was drawn: a knockout group then takes the shape the
                // filter gives it.
                spread = options.Isolated && options.Backdrop is null && ReadsPastAPixel(options.Filter);
                if (pixels.Shape is float[] drawn && spread)
                {
                    FilterShape(pixels, drawn, options.Filter);
                }
            }

            if (options.Mask is not null)
            {
                ApplyMask(pixels, options.Mask, layer.Merge);
            }

            Rect merge = layer.Merge.Intersect(_clip.Bounds);
            if (!merge.IsEmpty)
            {
                if (_target.GroupAlpha is not null)
                {
                    AddLayerToGroupAlpha(pixels, merge, options.Opacity);
                }

                if (_target.KnockoutBackdrop is RasterTarget backdrop && pixels.Shape is float[] shape)
                {
                    MergeKnockout(pixels, backdrop, shape, merge, options, spread);
                }
                else
                {
                    _target.Merge(pixels, merge, _clip.Mask, options.BlendMode, options.Opacity, Options.ColorSpace);
                }

                if (_target.Shape is not null && pixels.Shape is float[] own)
                {
                    float[] weight = ShapeWeights(pixels, own, merge);
                    for (int y = merge.Y; y < merge.Bottom; y++)
                    {
                        _target.AddShape(y, merge.X, weight.AsSpan((y - merge.Y) * merge.Width, merge.Width));
                    }
                }
            }
        }
        finally
        {
            pixels.Dispose();
        }
    }

    /// <inheritdoc/>
    protected override void OnClipRect(RectF rect, ClipOp op, bool antialias)
    {
        Matrix3x2 m = GeometryMatrix;
        if (op == ClipOp.Intersect && m.M12 == 0 && m.M21 == 0)
        {
            Vector2 a = Vector2.Transform(rect.Position, m), b = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), m);
            RectF device = RectF.FromEdges(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
            if (TryPixelRect(device, antialias, out Rect pixels))
            {
                SetClip(new ClipState(_clip.Bounds.Intersect(pixels), _clip.Mask, _clip.Plain?.Intersect(pixels)));
                return;
            }
        }

        OnClipPath(Path.Rect(rect), op, antialias);
    }

    /// <inheritdoc/>
    protected override void OnClipPath(Path path, ClipOp op, bool antialias)
    {
        Rect bounds = _clip.Bounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        // The shape's coverage over the current bounds, then combined with the current clip.
        _edges.Clear();
        Flattener.Flatten(path, GeometryMatrix, Options.Tolerance, _edges);
        int size = bounds.Width * bounds.Height;
        IMemoryOwner<byte> coverage = _context.Memory.Allocate(size, ClearMode.Zero);
        try
        {
            _rasterizer.Fill(_edges, bounds, path.FillRule, antialias, new BufferSink(coverage.Memory[..size], bounds), 1);
            Span<byte> c = coverage.Memory.Span[..size];
            if (op == ClipOp.Difference)
            {
                for (int i = 0; i < c.Length; i++)
                {
                    c[i] = (byte)(255 - c[i]);
                }
            }

            if (_clip.Mask is ClipMask old)
            {
                for (int y = bounds.Y; y < bounds.Bottom; y++)
                {
                    CoverageMath.Multiply(c.Slice((y - bounds.Y) * bounds.Width, bounds.Width), old.Row(y).Slice(bounds.X - old.Bounds.X, bounds.Width));
                }
            }

            // An intersection can shrink the bounds to the shape's own.
            Rect kept = op == ClipOp.Intersect ? bounds.Intersect(_edges.Bounds.RoundOut()) : bounds;
            ClipMask mask = new(bounds, coverage);
            coverage = null!;
            SetClip(new ClipState(kept, mask, op == ClipOp.Intersect ? _clip.Plain?.Intersect(_edges.Bounds.RoundOut()) : _clip.Plain));
        }
        finally
        {
            coverage?.Dispose();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Fills the clip's whole pixels directly, through its mask when it has one.</remarks>
    protected override void OnDrawPaint(Paint paint)
    {
        if (_clip.Bounds.IsEmpty)
        {
            return;
        }

        RectF b = _clip.Bounds;
        _edges.Clear();
        _edges.Add(new Vector2(b.Right, b.Top), new Vector2(b.Right, b.Bottom));
        _edges.Add(new Vector2(b.Left, b.Bottom), new Vector2(b.Left, b.Top));
        FillEdges(FillRule.NonZero, antialias: true, paint with { Blur = null }, 255);
    }

    /// <inheritdoc/>
    /// <remarks>An axis-aligned rectangle with a normal <see cref="Paint.Blur"/> is blurred exactly, from the error function.</remarks>
    protected override void OnDrawRect(RectF rect, Stroke? stroke, Paint paint)
    {
        if (stroke is null && TryAnalyticBlur(paint, out MaskBlur blur, out Matrix3x2 m))
        {
            Vector2 a = Vector2.Transform(rect.Position, m), c = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), m);
            RectF device = RectF.FromEdges(MathF.Min(a.X, c.X), MathF.Min(a.Y, c.Y), MathF.Max(a.X, c.X), MathF.Max(a.Y, c.Y));
            DrawAnalytic(paint, sink => MaskBlurs.FillRect(device, blur.Sigma, _clip.Bounds, sink));
            return;
        }

        base.OnDrawRect(rect, stroke, paint);
    }

    internal override bool DrawsWidthProfiles => true;

    internal override bool DrawsAtOnce => true;

    /// <inheritdoc/>
    protected override void OnDrawPath(Path path, Stroke? stroke, Paint paint)
    {
        if (_clip.Bounds.IsEmpty)
        {
            return;
        }

        Matrix3x2 m = GeometryMatrix;
        byte scale = 255;
        FillRule rule = path.FillRule;
        _edges.Clear();
        if (stroke is null)
        {
            Flattener.Flatten(path, m, Options.Tolerance, _edges);
        }
        else
        {
            // A width profile is outlined at any size: its coverage thins by itself, and the thin pens below have one width.
            // The stroker cuts its dashes, each with the widths of the stretch it comes from.
            bool variable = !stroke.IsHairline && stroke.Widths is { IsOne: false };
            float deviceWidth = stroke.Width * MathF.Sqrt(MathF.Abs(m.GetDeterminant()));
            bool thinPen = !variable && _rasterizer.GdiPlus && deviceWidth <= GdiPlusThinPen;
            if (stroke.Dash is not null && !variable)
            {
                // Caps do not apply to GDI+'s thin pens, so their dots are not turned.
                path = stroke.Dash.Apply(path, stroke.Cap == LineCap.Square && !stroke.IsHairline && !thinPen ? stroke.Width : 0);
            }

            rule = FillRule.NonZero;

            if (thinPen)
            {
                // GDI+'s thin pens: one pixel thick across the major axis at full strength, whatever the width and caps.
                Path outline = Hairline.GdiPlusOutline(path.TransformForDrawing(m), Options.Tolerance, _edges.CurveLimit);
                Flattener.Flatten(outline, Matrix3x2.Identity, Options.Tolerance, _edges);
            }
            else if (!variable && (stroke.IsHairline || (deviceWidth < 1 && !IsWideOneWay(m, stroke.Width, deviceWidth))))
            {
                // A hairline is one device pixel wide whatever the transform; a thinner stroke draws as one, fainter by its width.
                scale = stroke.IsHairline ? (byte)255 : (byte)Math.Clamp((int)MathF.Round(deviceWidth * 255), 0, 255);
                if (scale == 0)
                {
                    return;
                }

                Path outline = Hairline.Outline(path.TransformForDrawing(m), stroke.Cap, Options.Tolerance, _edges.CurveLimit);
                Flattener.Flatten(outline, Matrix3x2.Identity, Options.Tolerance, _edges);
            }
            else
            {
                float maxScale = MathF.Max(new Vector2(m.M11, m.M12).Length(), new Vector2(m.M21, m.M22).Length());
                Path outline = Stroker.Outline(path, stroke, Options.Tolerance / MathF.Max(maxScale, 1e-6f), _edges.CurveLimit);
                Flattener.Flatten(outline, m, Options.Tolerance, _edges);
            }
        }

        FillEdges(rule, paint.Antialias, paint, scale);
    }

    /// <inheritdoc/>
    protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
    {
        if (!_clip.Bounds.IsEmpty)
        {
            _target.DrawImage(_tools, image, source, destination, Matrix, sampling, paint, _clip.Bounds, _clip.Mask, _pixelOffset ? PixelCentreShift(source, destination) : default);
        }
    }

    /// <summary>
    /// GDI+'s image grid for <see cref="PixelOffset.None"/>, as measured in 2.7.6: source pixel centres map onto destination pixel
    /// centres, so the samples move by h − L·h device pixels, where h = (½, ½) and L is the image's scale and the canvas transform.
    /// An image drawn 1:1 does not move.
    /// </summary>
    private Vector2 PixelCentreShift(RectF source, RectF destination)
    {
        Matrix3x2 linear = Matrix3x2.CreateScale(destination.Width / source.Width, destination.Height / source.Height) * (Matrix with { M31 = 0, M32 = 0 });
        Vector2 half = new(0.5f, 0.5f);
        Vector2 shift = half - Vector2.TransformNormal(half, linear);
        return float.IsFinite(shift.X) && float.IsFinite(shift.Y) ? shift : default;
    }

    private static PixelPlane<TPixel> Plane(Raster<TPixel> raster)
    {
        ArgumentNullException.ThrowIfNull(raster);
        return raster.Frames[0].Plane;
    }

    private static Rect Grow(Rect r, OperationReach reach)
        => new(r.X - reach.X, r.Y - reach.Y, r.Width + (2 * reach.X), r.Height + (2 * reach.Y));

    /// <summary>
    /// A device rectangle that covers whole pixels: its edges are whole numbers, or, without antialiasing, the pixels whose centers
    /// it holds.
    /// </summary>
    private static bool TryPixelRect(RectF device, bool antialias, out Rect pixels)
    {
        pixels = default;
        if (!device.IsFinite)
        {
            return false;
        }

        double l = device.Left, t = device.Top, r = device.Right, b = device.Bottom;
        if (!antialias)
        {
            (l, t, r, b) = (Math.Ceiling(l - 0.5), Math.Ceiling(t - 0.5), Math.Ceiling(r - 0.5), Math.Ceiling(b - 0.5));
        }
        else if (l != Math.Round(l) || t != Math.Round(t) || r != Math.Round(r) || b != Math.Round(b))
        {
            return false;
        }

        l = Math.Clamp(l, -1e9, 1e9);
        t = Math.Clamp(t, -1e9, 1e9);
        r = Math.Clamp(r, -1e9, 1e9);
        b = Math.Clamp(b, -1e9, 1e9);
        pixels = r > l && b > t ? new Rect((int)l, (int)t, (int)(r - l), (int)(b - t)) : default;
        return true;
    }

    /// <summary>Fills the edge list with a paint through the clip, blurred when the paint asks.</summary>
    private void FillEdges(FillRule rule, bool antialias, Paint paint, byte scale)
    {
        ISpanSink? sink = _target.CreateSink(paint, GeometryMatrix, Options.ColorSpace, _clip.Mask, scale);
        if (sink is null)
        {
            return;
        }

        if (paint.Blur is { Sigma: > 0 } blur)
        {
            MaskBlurs.Fill(_tools, _edges, rule, antialias, Scaled(blur), _clip.Bounds, sink);
        }
        else
        {
            _rasterizer.Fill(_edges, _clip.Bounds, rule, antialias, sink, _target.BytesPerPixel);
        }
    }

    /// <summary>
    /// Gets or sets how many of this canvas's pixels make one device pixel of the canvas it draws for: a fallback raster at 300 dpi
    /// for a PDF page at 72 sets 300 / 72, so mask blurs, whose sigma is in device pixels, keep their size. 1 otherwise.
    /// </summary>
    internal float BlurScale { get; set; } = 1;

    internal override float MaskBlurScale => BlurScale;

    private protected override CanvasOptions? OffsetOptions => _pixelOffset ? new CanvasOptions { PixelOffset = PixelOffset.None } : null;

    private MaskBlur Scaled(MaskBlur blur) => BlurScale == 1 || blur.Sigma <= 0 ? blur : new MaskBlur(MathF.Min(blur.Sigma * BlurScale, MaskBlur.MaxSigma), blur.Style);

    /// <summary>Whether a fill can take the exact blur: a normal blur, antialiased, under a scale and translation.</summary>
    private bool TryAnalyticBlur(Paint paint, out MaskBlur blur, out Matrix3x2 m)
    {
        m = GeometryMatrix;
        blur = Scaled(paint.Blur ?? default);
        return paint.Blur is { Sigma: > 0, Style: BlurStyle.Normal } && paint.Antialias && m.M12 == 0 && m.M21 == 0 && !_clip.Bounds.IsEmpty;
    }

    private void DrawAnalytic(Paint paint, Action<ISpanSink> fill)
    {
        if (_target.CreateSink(paint, GeometryMatrix, Options.ColorSpace, _clip.Mask, 255) is ISpanSink sink)
        {
            fill(sink);
        }
    }

    /// <summary>A local rectangle's device bounds, rounded out to whole pixels.</summary>
    private Rect DeviceRect(RectF local)
    {
        if (local.IsEmpty)
        {
            return default;
        }

        Matrix3x2 m = GeometryMatrix;
        RectF device = RectF.FromPoints(
        [
            Vector2.Transform(new Vector2(local.Left, local.Top), m),
            Vector2.Transform(new Vector2(local.Right, local.Top), m),
            Vector2.Transform(new Vector2(local.Right, local.Bottom), m),
            Vector2.Transform(new Vector2(local.Left, local.Bottom), m),
        ]);
        return device.IsFinite ? device.Intersect(new RectF(-1e8f, -1e8f, 2e8f, 2e8f)).RoundOut() : default;
    }

    /// <summary>Starts a layer as the backdrop run through a chain, reading as far around the layer as the chain reaches.</summary>
    private void StartFromBackdrop(RasterTarget parent, RasterTarget layer, Rect area, Rect plain, Rect plainParent, Action<RasterOps> backdrop)
    {
        // A chain with a shadow that keeps the size reads the whole layer below, as one of unknown reach does.
        OperationReach? reach = RasterOps.KeepsShadow(backdrop) ? null : RasterOps.Reach(backdrop);
        Rect read = Read(area, parent.Area);

        // Where a layer grew for a shadow, the chain's steps that go by position stay put, or it reads what it would have.
        Rect unmoved = Read(plain, plainParent);
        if (read != unmoved && !unmoved.IsEmpty)
        {
            if (RasterOps.MovedTo(backdrop, unmoved.X - read.X, unmoved.Y - read.Y) is Action<RasterOps> moved)
            {
                backdrop = moved;
            }
            else
            {
                read = unmoved;
            }
        }

        if (read.IsEmpty)
        {
            return;
        }

        using RasterTarget copy = parent.CreateLayer(read, _context);
        copy.CopyFrom(parent, read);
        copy.Filter(backdrop);
        Rect shared = area.Intersect(read);
        if (!shared.IsEmpty)
        {
            layer.CopyFrom(copy, shared);
        }

        Rect Read(Rect of, Rect within) => (reach is OperationReach by ? Grow(of, by) : within).Intersect(within);
    }

    /// <summary>Draws a soft mask over the merge area and multiplies the layer by it.</summary>
    private void ApplyMask(RasterTarget layer, SoftMask mask, Rect area)
    {
        if (area.IsEmpty)
        {
            return;
        }

        using Raster<RgbaF32> drawn = Raster.Create<RgbaF32>(area.Width, area.Height, _context);
        using (RasterCanvas<RgbaF32> canvas = new(drawn, Options) { BlurScale = BlurScale })
        {
            if (mask.Kind == SoftMaskKind.Luminosity)
            {
                canvas.Clear(mask.Backdrop);
            }

            canvas.SetMatrix(Matrix * Matrix3x2.CreateTranslation(-area.X, -area.Y));
            mask.Draw(canvas);
        }

        float[] values = new float[area.Width];
        Func<float, float>? transfer = mask.Transfer;
        for (int y = 0; y < area.Height; y++)
        {
            ReadOnlySpan<RgbaF32> row = drawn.Row(y);
            for (int x = 0; x < values.Length; x++)
            {
                RgbaF32 c = row[x];
                float v = mask.Kind == SoftMaskKind.Alpha ? c.A : (0.2126f * c.R) + (0.7152f * c.G) + (0.0722f * c.B);
                v = Math.Clamp(v, 0, 1);
                values[x] = transfer is null ? v : Math.Clamp(transfer(v), 0, 1);
            }

            layer.Multiply(area.Y + y, area.X, values);
        }
    }

    /// <summary>Adds a layer merged into a non-isolated parent to the parent's group alpha: its alpha times the opacity and the clip.</summary>
    /// <summary>
    /// Merges a layer into a knockout layer as one of its elements: composited onto the knockout layer's first content, then
    /// replacing what the knockout layer holds by the layer's shape and the clip.
    /// </summary>
    /// <remarks>
    /// A <paramref name="spread"/> layer (filtered, and holding only what was drawn in it) has soft edges in its pixels where its
    /// filter made them so: what the mode makes of it is not weighted by the shape again, and what was there keeps what the shape
    /// leaves. Any other element is mixed in by its shape.
    /// </remarks>
    private void MergeKnockout(RasterTarget pixels, RasterTarget backdrop, float[] shape, Rect merge, LayerOptions options, bool spread)
    {
        using RasterTarget before = _target.CreateLayer(merge, _context);
        before.CopyFrom(_target, merge);
        _target.CopyFrom(backdrop, merge);
        bool replaces = spread && !KeepsDestination(options.BlendMode);
        _target.Merge(pixels, merge, spread && !replaces ? _clip.Mask : null, options.BlendMode, options.Opacity, Options.ColorSpace);
        if (!spread)
        {
            _target.Mix(before, merge, ShapeWeights(pixels, shape, merge));
        }
        else if (!replaces)
        {
            _target.Uncover(before, backdrop, merge, ShapeWeights(pixels, shape, merge));
        }
        else
        {
            // What the mode made has the filter's edges in it already: it comes in through the clip alone, and what was there
            // keeps what the shape leaves.
            if (_clip.Mask is ClipMask mask)
            {
                float[] clip = new float[merge.Width];
                for (int y = merge.Y; y < merge.Bottom; y++)
                {
                    ReadOnlySpan<byte> coverage = mask.Row(y).Slice(merge.X - mask.Bounds.X, merge.Width);
                    for (int i = 0; i < clip.Length; i++)
                    {
                        clip[i] = coverage[i] / 255f;
                    }

                    _target.Multiply(y, merge.X, clip);
                }
            }

            using RasterTarget nothing = _target.CreateLayer(merge, _context);
            _target.Uncover(before, nothing, merge, ShapeWeights(pixels, shape, merge));
        }
    }

    // Whether a blend mode leaves the destination as it is where the source is transparent.
    private static bool KeepsDestination(BlendMode mode) => mode is not (BlendMode.Clear or BlendMode.Source or BlendMode.SourceIn
        or BlendMode.SourceOut or BlendMode.DestinationIn or BlendMode.DestinationAtop or BlendMode.Modulate);

    // The shape of a filtered layer: what the filter makes of the drawn coverage, whatever the alpha of the paints, and no less
    // than the filtered layer's own alpha.
    private void FilterShape(RasterTarget pixels, float[] shape, Action<RasterOps> filter)
    {
        Rect area = pixels.Area;
        using RasterTarget coverage = pixels.CreateLayer(area, _context);
        for (int y = area.Y; y < area.Bottom; y++)
        {
            coverage.WriteAlpha(y, area.X, shape.AsSpan((y - area.Y) * area.Width, area.Width));
        }

        coverage.Filter(filter);
        float[] own = new float[area.Width];
        for (int y = area.Y; y < area.Bottom; y++)
        {
            Span<float> to = shape.AsSpan((y - area.Y) * area.Width, area.Width);
            coverage.ReadAlpha(y, area.X, to);
            pixels.ReadAlpha(y, area.X, own);
            for (int i = 0; i < to.Length; i++)
            {
                to[i] = Math.Max(to[i], own[i]);
            }
        }
    }

    /// <summary>A layer's shape over <paramref name="merge"/>, times the clip's coverage.</summary>
    private float[] ShapeWeights(RasterTarget layer, float[] shape, Rect merge)
    {
        float[] weight = new float[merge.Width * merge.Height];
        for (int y = merge.Y; y < merge.Bottom; y++)
        {
            ReadOnlySpan<byte> clip = _clip.Mask is ClipMask mask ? mask.Row(y).Slice(merge.X - mask.Bounds.X, merge.Width) : default;
            int from = ((y - layer.Area.Y) * layer.Area.Width) + (merge.X - layer.Area.X), to = (y - merge.Y) * merge.Width;
            for (int i = 0; i < merge.Width; i++)
            {
                weight[to + i] = shape[from + i] * (clip.IsEmpty ? 1 : clip[i] / 255f);
            }
        }

        return weight;
    }

    private void AddLayerToGroupAlpha(RasterTarget layer, Rect merge, float opacity)
    {
        float[] alpha = new float[merge.Width];
        for (int y = merge.Y; y < merge.Bottom; y++)
        {
            layer.ReadAlpha(y, merge.X, alpha);
            ReadOnlySpan<byte> clip = _clip.Mask is ClipMask mask ? mask.Row(y).Slice(merge.X - mask.Bounds.X, merge.Width) : default;
            for (int i = 0; i < alpha.Length; i++)
            {
                alpha[i] *= opacity * (clip.IsEmpty ? 1 : clip[i] / 255f);
            }

            _target.AddGroupAlpha(y, merge.X, alpha);
        }
    }

    private void PopClip()
    {
        ClipState restored = _clips.Pop();

        // A mask made since the matching Save is referenced by nothing else.
        if (_clip.Mask is not null && !ReferenceEquals(_clip.Mask, restored.Mask))
        {
            _clip.Mask.Dispose();
        }

        _clip = restored;
    }

    private void SetClip(ClipState next)
    {
        // The current mask is dropped unless a saved state still holds it.
        if (_clip.Mask is not null && !ReferenceEquals(_clip.Mask, next.Mask) && !(_clips.Count > 0 && ReferenceEquals(_clips.Peek().Mask, _clip.Mask)))
        {
            _clip.Mask.Dispose();
        }

        _clip = next;
    }

    private readonly record struct ClipState(Rect Bounds, ClipMask? Mask, PlainClip? Plain = null);

    /// <summary>Inside a layer grown for a shadow, the clip's pixels when nothing grows.</summary>
    private sealed record class PlainClip(Rect Bounds)
    {
        public PlainClip Intersect(Rect by) => new(Bounds.Intersect(by));
    }

    /// <summary>
    /// A layer in progress: what it draws over, its pixels (none when the clip was empty), its options and where it merges; the area
    /// it has when nothing grows and the bytes it and those below hold, for the layers inside it.
    /// </summary>
    private readonly record struct Layer(RasterTarget Parent, RasterTarget? Target, LayerOptions Options, Rect Merge, Rect PlainArea, long Held);
}
