using System.Numerics;

using Egami.Drawing;
using Egami.Formats.Png;
using Egami.GdiPlus;
using Egami.Metafiles.Writing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Metafiles;

public sealed partial class EmfCanvas
{
    private PictureRecorder? _recorder;
    private int _recordDepth;
    private string? _recordReason;
    private bool _recordBackdrop;

    // Whether a layer with a filter or a backdrop filter is in the recording: a filter's sizes are in pixels, so the image is
    // then drawn at one pixel per device unit.
    private bool _recordFiltered;

    // Whether the layer being recorded is not isolated, so that what blends in it blends with what is beneath the call, and
    // whether its image may leave less there than there was.
    private bool _recordNonIsolated;
    private bool _recordRemoves;

    // Folding a layer's opacity into its shapes: whether the layer being recorded still may be, its opacity, the device boxes of
    // its shapes so far, the opacity applied while it is played back, and whether the next SaveLayer is the folded layer's own.
    private readonly List<RectF> _foldBoxes = [];
    private bool _foldable;
    private float _foldOpacity = 1;
    private float _fold = 1;
    private bool _foldEnter;

    // An isolated layer is recorded to see whether anything in it blends with what is beneath the call: whether this recording is
    // such a plain layer, whether something blends with the layer's own backdrop or with any, the depth of an isolated layer
    // inside it that keeps blending to itself, and whether a layer with nothing that blends is being played back.
    private bool _plain;
    private bool _blends;
    private bool _anyBlends;

    // Set when something recorded draws with layers of its own, which may blend: they are then not inlined.
    private bool _blendsInside;
    private int _containedAt;
    private bool _inline;

    /// <summary>How far a paint's blur reaches beyond a shape, in device units.</summary>
    private static float Reach(Paint? paint) => paint?.Blur is { Sigma: > 0 } blur ? MathF.Ceiling(3 * blur.Sigma) + 1 : 0;

    /// <summary>Whether a shape's paint does anything but draw over what is beneath it.</summary>
    private static bool Blends(Paint paint) => paint.BlendMode switch
    {
        BlendMode.SourceOver or BlendMode.Destination => false,
        BlendMode.Source => Constant(paint) is not RgbaF32 color || color.A * paint.Opacity < 1,
        _ => true,
    };

    /// <summary>Whether an image's or mesh's paint does: their own pixels may be clear where it replaces.</summary>
    private static bool BlendsPixels(Paint? paint) => paint is not null && paint.BlendMode is not (BlendMode.SourceOver or BlendMode.Destination);

    /// <summary>Notes a call recorded into a layer.</summary>
    private void Note(bool blends)
    {
        if (blends)
        {
            _anyBlends = true;
            _blends |= _containedAt == 0;
        }
    }

    /// <inheritdoc/>
    protected override void OnSaveLayer(LayerOptions options)
    {
        if (Recording())
        {
            _recorder!.SaveLayer(options);
            _recordDepth++;
            _foldable = false;
            bool blends = options.BlendMode != BlendMode.SourceOver || options.Backdrop is not null;
            Note(blends);
            _recordFiltered |= options.Filter is not null || options.Backdrop is not null;
            if (_containedAt == 0 && !blends && options.Isolated)
            {
                _containedAt = _recordDepth;
            }

            return;
        }

        if (_quiet > 0)
        {
            return;
        }

        if (_foldEnter)
        {
            // The folded layer itself, played back: a saved state clipped to its bounds, its opacity now in each shape.
            _foldEnter = false;
            WriteSave();
            if (options.Bounds is RectF folded)
            {
                WriteClip(Path.Rect(folded), folded, ClipOp.Intersect, antialias: true);
            }

            return;
        }

        string? reason = options.Filter is not null ? "a layer with a filter"
            : options.Backdrop is not null ? "a layer with a backdrop filter"
            : options.Mask is not null ? "a layer with a soft mask"
            : options.ColorSpace is not null ? "a layer in another color space"
            : options.Knockout ? "a knockout layer"
            : options.BlendMode != BlendMode.SourceOver ? $"a layer with the {options.BlendMode} blend mode"
            : options.Opacity < 1 ? "a layer with opacity"
            : null;
        if (reason is null && (!options.Isolated || _inline))
        {
            // A plain layer draws as its content does: a saved state, clipped to its bounds.
            WriteSave();
            if (options.Bounds is RectF bounds)
            {
                WriteClip(Path.Rect(bounds), bounds, ClipOp.Intersect, antialias: true);
            }

            return;
        }

        // The layer's content is recorded. A plain isolated layer is played back at its Restore unless something in it blends.  a layer with only an opacity whose shapes do not overlap is played back
        // with the opacity in each shape's paint; any other is drawn by Egami and placed as one image.
        _foldable = options.Opacity < 1 && reason == "a layer with opacity";
        _foldOpacity = options.Opacity;
        _foldBoxes.Clear();
        _recorder = new PictureRecorder(new RectF(0, 0, Width, Height));
        _recorder.SetMatrix(Matrix);
        _recorder.SaveLayer(options);
        _recordDepth = 1;
        _plain = reason is null;
        _recordFiltered = options.Filter is not null || options.Backdrop is not null;
        (_blends, _anyBlends, _blendsInside, _containedAt) = (false, false, false, 0);
        _recordReason = reason ?? "an isolated layer with a blend mode inside";
        _recordBackdrop = options.BlendMode != BlendMode.SourceOver || options.Backdrop is not null;
        _recordNonIsolated = !options.Isolated;
        _recordRemoves = RemovesAlpha(options.BlendMode) || !options.Isolated || options.Backdrop is not null;
    }

    /// <inheritdoc/>
    protected override void OnDrawImageMask(Raster mask, RectF destination, Paint paint, SamplingOptions sampling)
    {
        NoteBlur(paint);
        if (!Recording() && _quiet > 0)
        {
            return;
        }

        Raster<Rgba8> kept = MaskSnapshot(mask);
        paint = Owned(paint);
        if (Recording())
        {
            _recorder!.DrawImageMask(Pinned(kept), destination, paint, sampling);
            _foldable = false;
            Note(BlendsPixels(paint));
        }
        else
        {
            KeptImage held = Hold(kept);
            Action<Canvas> draw = c => held.Use(pixels => c.DrawImageMask(pixels, destination, paint, sampling));
            Remember(draw);
            Fallback(destination, 1, draw, "an image mask", backdrop: paint.BlendMode != BlendMode.SourceOver, removes: RemovesAlpha(paint.BlendMode));
            TrimSnapshots();
        }
    }

    /// <inheritdoc/>
    protected override void OnDrawMesh(Mesh mesh, Paint paint, BlendMode colorBlend, ReadOnlySpan<GradientStop> valueStops)
    {
        NoteBlur(paint);
        GradientStop[] stops = valueStops.ToArray();
        if (Recording())
        {
            _recorder!.DrawMesh(mesh, Owned(paint), colorBlend, stops);
            _foldable = false;
            Note(BlendsPixels(paint));
        }
        else if (_quiet == 0)
        {
            paint = Owned(paint);
            Remember(c => c.DrawMesh(mesh, paint, colorBlend, stops));
            Fallback(mesh.Bounds, 1, c => c.DrawMesh(mesh, paint, colorBlend, stops), "a mesh", backdrop: paint.BlendMode != BlendMode.SourceOver, removes: RemovesAlpha(paint.BlendMode));
        }
    }

    /// <summary>Whether calls go to the recorder of a layer being drawn as an image; if so, its transform is brought up to date.</summary>
    private bool Recording()
    {
        if (_recorder is null)
        {
            return false;
        }

        _recorder.SetMatrix(Matrix);
        return true;
    }

    private void FinishRecording()
    {
        Picture picture = _recorder!.Finish();
        _recorder = null;
        bool plain = _plain, clean = !_anyBlends && !_blendsInside;
        bool backdrop = _recordBackdrop || (_recordNonIsolated && _anyBlends);
        _plain = false;
        if (plain ? _blends : !_foldable)
        {
            _history.Add((c, under) =>
            {
                c.SetMatrix(under);
                picture.Playback(c);
            });
            Fallback(null, 0, picture.Playback, _recordReason!, backdrop: backdrop, removes: _recordRemoves, filtered: _recordFiltered);
            return;
        }

        // Shapes that cover no pixel in common look the same drawn one by one at the layer's opacity: no image needed.
        _foldable = false;
        float before = _fold;
        _fold *= plain ? 1 : _foldOpacity;
        bool held = _inline;
        _inline |= plain && clean;
        _foldEnter = true;
        int count = Save();
        try
        {
            ResetMatrix();
            picture.Playback(this);
        }
        finally
        {
            RestoreToCount(count);
            _fold = before;
            _inline = held;
            _foldEnter = false;
        }
    }

    /// <summary>
    /// Notes a shape drawn into a layer being recorded: the layer stays foldable while every shape is drawn over with a plain paint
    /// and the whole pixels they reach do not meet.
    /// </summary>
    private void NoteLayerShape(RectF local, float outset, Paint paint)
    {
        if (!_foldable)
        {
            return;
        }

        if (paint.BlendMode != BlendMode.SourceOver || paint.Blur is not null || !Invertible(Matrix))
        {
            _foldable = false;
            return;
        }

        RectF box = MapRect(local, Matrix).Inflate(outset, outset).Intersect(DeviceClipBounds);
        if (box.IsEmpty)
        {
            return;
        }

        box = RectF.FromEdges(MathF.Floor(box.Left), MathF.Floor(box.Top), MathF.Ceiling(box.Right), MathF.Ceiling(box.Bottom));
        foreach (RectF other in _foldBoxes)
        {
            if (!other.Intersect(box).IsEmpty)
            {
                _foldable = false;
                return;
            }
        }

        _foldBoxes.Add(box);
    }

    /// <summary>
    /// Draws a call into an image through <see cref="Canvas.RasterizeFallback"/> at <see cref="EmfWriteOptions.FallbackScale"/> and
    /// writes it in device coordinates: over the local bounds given (grown by an outset in device units), or over the whole clip.
    /// With bounds, <paramref name="draw"/> draws in local coordinates; without, in device coordinates. A call whose result depends
    /// on what is beneath it (a blend mode other than source-over, a backdrop filter) is drawn over everything drawn before it,
    /// replayed, and the image replaces those pixels (EMF+ CompositingModeSourceCopy). A <paramref name="filtered"/> call is a
    /// layer whose picture was remembered last: it is drawn at one pixel per device unit, and its image is remembered instead.
    /// </summary>
    private void Fallback(RectF? localBounds, float outset, Action<Canvas> draw, string what, bool plus = true, bool backdrop = false, bool gdi = true, bool removes = false, bool filtered = false)
    {
        if (!plus && !_gdi)
        {
            return;
        }

        Matrix3x2 m = Matrix;
        RectF device = DeviceClipBounds;
        if (localBounds is RectF lb)
        {
            device = device.Intersect(MapRect(lb, m).Inflate(outset, outset));
        }

        if (device.IsEmpty)
        {
            return;
        }

        FallbackImage? image, beneath = null;
        _quiet++;
        int count = Save();
        try
        {
            ResetMatrix();
            if (localBounds is not null)
            {
                ClipRect(device);
            }

            Action<Canvas> call = localBounds is null ? draw : c =>
            {
                c.SetMatrix(m * c.Matrix);
                draw(c);
            };
            int before = _history.Count - 1; // the call itself is the last one remembered
            float scale = filtered ? 1 : Options.FallbackScale;
            image = RasterizeFallback(
                !backdrop ? call : c =>
                {
                    DrawBackdrop(c, before);
                    call(c);
                },
                scale);

            // What the call may take away from the backdrop, GDI's records can only cover: that needs to know where it was.
            if (backdrop && removes && gdi && _gdi)
            {
                beneath = RasterizeFallback(c => DrawBackdrop(c, before), scale);
            }
        }
        finally
        {
            RestoreToCount(count);
            _quiet--;
        }

        if (image is null)
        {
            return;
        }

        using (image.Image)
        using (beneath?.Image)
        {
            WriteImage(image.Image, image.DeviceBounds, plus && _plus, gdi && _gdi, backdrop, beneath?.Image);
            if (filtered)
            {
                RememberImage(image.Image, image.DeviceBounds, backdrop);
            }
        }

        // A warning when a reader of the file gets the image: always but when only the GDI copy of an exact EMF+ drawing is one.
        if (plus || !_plus)
        {
            Warn(what);
        }
    }

    /// <summary>
    /// Writes an image at a device rectangle: an EMF+ image object (PNG) drawn by DrawImage, and a GDI AlphaBlend of a 32-bit DIB.
    /// </summary>
    private void WriteImage(Raster<RgbaF32> image, RectF device, bool plus, bool gdi, bool replace = false, Raster<RgbaF32>? beneath = null)
    {
        using Raster<Rgba8> rgba = image.As<Rgba8>();
        if (plus)
        {
            int id = _w.PlusObject(5, ImageObject(rgba));
            SetPlusWorld(Matrix3x2.Identity);
            if (replace)
            {
                _w.Plus(0x4023, 1, []); // SetCompositingMode: CompositingModeSourceCopy
            }

            _w.Plus(0x401A, (ushort)id, _w.Data()
                .U32(0).I32(2) // no image attributes, UnitPixel
                .F32(0).F32(0).F32(rgba.Width).F32(rgba.Height)
                .F32(device.X).F32(device.Y).F32(device.Width).F32(device.Height).Span);
            if (replace)
            {
                _w.Plus(0x4023, 0, []); // CompositingModeSourceOver
            }
        }

        if (gdi)
        {
            if (replace)
            {
                // AlphaBlend draws over what is there, which the image already holds: it covers it, on the white page GDI's
                // records draw on.
                CoverOverWhite(rgba, beneath);
            }

            WriteAlphaBlend(rgba, new RectF(0, 0, rgba.Width, rgba.Height), device, Matrix3x2.Identity, 1);
        }

        RectF clipped = device.Intersect(new RectF(0, 0, Width, Height));
        if (!clipped.IsEmpty)
        {
            _drawn = _drawn.IsEmpty ? clipped : RectF.FromEdges(MathF.Min(_drawn.Left, clipped.Left), MathF.Min(_drawn.Top, clipped.Top), MathF.Max(_drawn.Right, clipped.Right), MathF.Max(_drawn.Bottom, clipped.Bottom));
        }
    }

    private static bool RemovesAlpha(BlendMode mode) => mode is BlendMode.Clear or BlendMode.Source or BlendMode.SourceIn
        or BlendMode.DestinationIn or BlendMode.SourceOut or BlendMode.DestinationOut or BlendMode.DestinationAtop or BlendMode.Xor;

    /// <summary>
    /// Makes opaque over white the pixels an image covers, and those where the backdrop given was: what an image drawn over
    /// them needs to replace them.
    /// </summary>
    private static void CoverOverWhite(Raster<Rgba8> image, Raster<RgbaF32>? beneath)
    {
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgba8> row = image.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                Rgba8 p = row[x];
                if (p.A == 255 || (p.A == 0 && !(beneath is not null && x < beneath.Width && y < beneath.Height && beneath.Row(y)[x].A > 0)))
                {
                    continue;
                }

                byte Over(byte c) => (byte)(((c * p.A) + (255 * (255 - p.A)) + 127) / 255);
                row[x] = new Rgba8(Over(p.R), Over(p.G), Over(p.B), 255);
            }
        }
    }
}
