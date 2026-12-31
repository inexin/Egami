using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

/// <summary>
/// A canvas that draws nothing and keeps the device rectangle what is drawn on it can reach, so that a layer with effects need
/// only be as large as its content. Clips and masks only take away, so they are not looked at.
/// </summary>
internal sealed class BoundsCanvas(float width, float height) : Canvas(width, height)
{
    private readonly Stack<(RectF Below, OperationReach? Reach)> _layers = new();
    private RectF _extent;
    private bool _anywhere;

    /// <summary>Gets what the drawing reaches, or <see langword="null"/> where that is not known.</summary>
    public RectF? Extent => _anywhere || (!_extent.IsEmpty && !_extent.IsFinite) ? null : _extent;

    /// <summary>Sets how far the filter of the next layer saved reads, for one that <see cref="RasterOps.Reach"/> does not tell.</summary>
    public OperationReach? NextReach { private get; set; }

    /// <summary>Records that the drawing may reach any pixel.</summary>
    public void Anywhere() => _anywhere = true;

    protected override void OnSaveLayer(LayerOptions options)
    {
        OperationReach? reach = options.Filter is null ? new OperationReach(0, 0) : NextReach ?? RasterOps.Reach(options.Filter);
        NextReach = null;
        _layers.Push((_extent, reach));
        _extent = RectF.Empty;
    }

    protected override void OnRestoreLayer()
    {
        (RectF below, OperationReach? reach) = _layers.Pop();
        if (reach is not OperationReach by)
        {
            _anywhere = true;
        }
        else if (!_extent.IsEmpty)
        {
            below = below.Union(_extent.Inflate(by.X, by.Y));
        }

        _extent = below;
    }

    protected override void OnClipPath(Drawing.Path path, ClipOp op, bool antialias)
    {
    }

    protected override void OnClipRect(RectF rect, ClipOp op, bool antialias)
    {
    }

    protected override void OnDrawPaint(Paint paint) => _anywhere = true;

    protected override void OnDrawRect(RectF rect, Stroke? stroke, Paint paint) => Add(rect, stroke, paint);

    protected override void OnDrawPath(Drawing.Path path, Stroke? stroke, Paint paint)
    {
        if (!path.IsEmpty)
        {
            Add(path.Bounds, stroke, paint);
        }
    }

    protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
        => Add(destination, null, paint);

    private void Add(RectF local, Stroke? stroke, Paint? paint)
    {
        // A join's point reaches the miter limit times half the width, a square cap's corner 1.42 times.
        float outset = stroke is null ? 0 : stroke.Width / 2 * Math.Max(1.42f, stroke.Join == LineJoin.Miter ? stroke.MiterLimit : 1);
        if (paint?.Blur is MaskBlur blur)
        {
            outset += 3 * blur.Sigma;
        }

        local = local.Inflate(outset, outset);
        Matrix3x2 m = Matrix;
        Vector2 a = Vector2.Transform(local.Position, m), b = Vector2.Transform(new Vector2(local.Right, local.Y), m);
        Vector2 c = Vector2.Transform(new Vector2(local.X, local.Bottom), m), d = Vector2.Transform(new Vector2(local.Right, local.Bottom), m);
        Vector2 min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        if (!float.IsFinite(min.X + min.Y + max.X + max.Y))
        {
            _anywhere = true;
            return;
        }

        // A pixel more for antialiasing and hairlines.
        _extent = _extent.Union(RectF.FromEdges(min.X - 1, min.Y - 1, max.X + 1, max.Y + 1));
    }
}
