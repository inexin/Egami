using System.Diagnostics;
using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

/// <summary>Draws one frame of a document onto a canvas. One is made for each frame, so frames can draw at once.</summary>
internal sealed partial class Renderer(Document document)
{
    /// <summary>How many points of outlines, layers and parents one frame may work through.</summary>
    private const long MaxWork = 50_000_000;

    /// <summary>What drawing one style counts, over its points, so that repeaters within repeaters end.</summary>
    private const long PaintWork = 500;

    private static readonly LayerOptions IntersectLayer = new() { BlendMode = Operations.BlendMode.DestinationIn };
    private static readonly SolidPaint White = new(new RgbaF32(1, 1, 1, 1));

    /// <summary>
    /// How many pixels the layers for opacity, blending, masks and mattes of one frame may cover together, with what layers
    /// with effects work over beside what the clip shows, or as many as 1,024 layers the size of a larger canvas.
    /// </summary>
    private const long MaxLayerPixels = 4_000_000_000;

    /// <summary>
    /// How many pixels the layers open at once may hold together, or as many as 32 layers the size of a larger canvas: what one
    /// layer's effects and the compositions around it take at one time.
    /// </summary>
    private const long MaxHeldPixels = 1L << 26;

    /// <summary>What a layer counts at least, however little the clip shows.</summary>
    private const long LeastLayerPixels = 4096;

    /// <summary>How deep repeaters may draw within repeaters.</summary>
    private const int MaxRepeaterDepth = 128;

    /// <summary>The most dashes a stroke is cut into, and what one counts, as points of outlines do.</summary>
    private const int MaxDashes = 1_000_000;

    private const long DashWork = 16;

    private long _work;
    private long _layerPixels;

    // The pixels of the layers open now, each by its own size, and the memory they and the masks' rasters take: added where
    // one starts and taken off where it is restored.
    private Open _held;

    // The device rectangle of the innermost layer with effects that reaches past the clip, as a blurred one or one with a drop
    // shadow does: its filters read all of it, so what is drawn inside is sized to it, not to the clip's bounds, which stay at
    // the picture. Null where no such layer is open.
    private RectF? _window;

    // Whether a layer with effects is being drawn into, so that measuring again is not part of what was measured before.
    private bool _filtered;

    // The limits of the frame, set from the picture drawn: a mask's canvas may be far smaller.
    private long _mostHeld, _mostLayerPixels;

    // The memory the layers open at once may take, and what a pixel of one takes on the canvas drawn on now.
    private long _mostBytes;
    private int _pixelBytes;

    // A soft mask is drawn on a raster of 32-bit floats, whatever the picture's pixels, and so are the layers inside it.
    private const int MaskBytes = 16;

    // What is open: the pixels of the layers, and the bytes of them and of the masks' rasters.
    private readonly record struct Open(long Pixels, long Bytes);
    private int _mattes;
    private int _repeaters;

    // Whether the frame has been drawn: a mask that runs after that runs for a playback of a recording of it.
    private bool _drawn;

    // On a canvas that may run masks later, as a recording does: what each has still to count, which is done when the frame
    // ends, so that all of them together stay within what one frame may.
    private List<Action>? _pending;
    private bool _defers;

    // Whether the frame failed: what is still open is then restored without drawing its masks.
    private bool _failed;

    /// <summary>
    /// Draws the frame onto a canvas whose layers take <paramref name="pixelBytes"/> a pixel; the layers open at once may take
    /// <paramref name="mostBytes"/> together.
    /// </summary>
    public void Draw(Canvas canvas, double frame, long mostBytes, int pixelBytes)
    {
        (_mostBytes, _pixelBytes) = (mostBytes, pixelBytes);
        _mostHeld = Math.Max(MaxHeldPixels, (long)(32.0 * canvas.Width * canvas.Height));
        _mostLayerPixels = Math.Max(MaxLayerPixels, (long)(1024.0 * canvas.Width * canvas.Height));
        _defers = !(canvas is InkCanvas || (canvas.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(RasterCanvas<>)));

        try
        {
            DrawComposition(canvas, document.Root, frame);
            for (int i = 0; i < _pending?.Count; i++)
            {
                _pending[i]();
            }
        }
        catch
        {
            _failed = true;
            throw;
        }
        finally
        {
            _pending = null;
        }

        _drawn = true;
        Debug.Assert(_held == default, "Every layer counted is taken off where it is restored.");
    }

    private void Count(long work)
    {
        if ((_work += work) > MaxWork)
        {
            throw new LimitExceededException("MaxDrawingWork", MaxWork, _work);
        }
    }

    // Counts a layer about to start: it takes the memory and the time of the pixels its clip shows, which are returned. One
    // merged with a blend mode keeps what it started from and its own alpha beside it.
    private long CountLayer(Canvas canvas, Operations.BlendMode blend = Operations.BlendMode.SourceOver) =>
        CountLayer(canvas, blend == Operations.BlendMode.SourceOver ? _pixelBytes : (2 * _pixelBytes) + sizeof(float));

    // The same at so many bytes a pixel: none where the memory is counted already.
    private long CountLayer(Canvas canvas, int bytes)
    {
        if (_measuring)
        {
            return 0;
        }

        RectF shown = Shown(canvas);
        double pixels = (double)shown.Width * shown.Height;
        long held = Hold(pixels, bytes);
        CountPixels(pixels >= LeastLayerPixels ? (long)Math.Min(pixels, int.MaxValue) : LeastLayerPixels);
        return held;
    }

    private void CountPixels(long pixels)
    {
        if ((_layerPixels += pixels) > _mostLayerPixels)
        {
            throw new LimitExceededException("MaxLayerPixels", _mostLayerPixels, _layerPixels);
        }
    }

    // The device rectangle drawing can show in.
    private RectF Shown(Canvas canvas) => _window ?? canvas.DeviceClipBounds;

    private static RectF OnDevice(Matrix3x2 matrix, RectF rect) => RectF.FromPoints(
    [
        Vector2.Transform(new Vector2(rect.X, rect.Y), matrix), Vector2.Transform(new Vector2(rect.Right, rect.Y), matrix),
        Vector2.Transform(new Vector2(rect.Right, rect.Bottom), matrix), Vector2.Transform(new Vector2(rect.X, rect.Bottom), matrix),
    ]);

    // Adds a layer to those open now; Restore takes it off again.
    private long Hold(double pixels, int bytes)
    {
        long count = pixels >= LeastLayerPixels ? (long)Math.Min(pixels, long.MaxValue / 128) : LeastLayerPixels;
        _held = new Open(_held.Pixels + count, Plus(_held.Bytes, count, bytes));
        CheckHeld(_held);
        return count;
    }

    // The bytes with those of so many pixels more, as far as a number goes.
    private static long Plus(long bytes, long pixels, int each) =>
        each > 0 && pixels > (long.MaxValue - bytes) / each ? long.MaxValue : bytes + (pixels * each);

    private void CheckHeld(Open held)
    {
        if (held.Pixels > _mostHeld)
        {
            throw new LimitExceededException("MaxOpenLayerPixels", _mostHeld, held.Pixels);
        }

        if (held.Bytes > _mostBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _mostBytes, held.Bytes);
        }
    }

    // Saves the canvas and notes what is held open, which the layers started until Restore add to.
    private (int Count, Open Held) Save(Canvas canvas) => (canvas.Save(), _held);

    // Restores the canvas, which closes the layers started since, and takes them off what is held.
    private void Restore(Canvas canvas, (int Count, Open Held) saved)
    {
        canvas.RestoreToCount(saved.Count);
        _held = saved.Held;
    }

    // Starts a layer with a soft mask and counts it; returns what to restore to. The mask is drawn as the layer is restored, when
    // the layers started inside it are gone, so what is open then is what was open at its start. It is drawn on a canvas of its
    // own, where the layers around say nothing of places or sizes.
    private (int Count, Open Held) SaveMasked(Canvas canvas, LayerOptions options, Action<Renderer, Canvas> draw, SoftMaskKind kind, Func<float, float>? transfer = null)
    {
        Open held = _held, open = default;
        long pixels = 0, work = _work, layerPixels = _layerPixels;
        int mattes = _mattes, repeaters = _repeaters;
        bool ran = false;
        void Run(Renderer on, Canvas to)
        {
            (Open now, RectF? window, int bytes) = (on._held, on._window, on._pixelBytes);
            (on._held, on._window, on._pixelBytes) = (open with { Bytes = Plus(open.Bytes, pixels, MaskBytes) }, null, MaskBytes);
            on.CheckHeld(on._held);
            Open start = on._held;
            draw(on, to);
            Debug.Assert(on._held == start, "Every layer of a mask is taken off where it is restored.");
            (on._held, on._window, on._pixelBytes) = (now, window, bytes);
        }

        SoftMask mask = new(
            to =>
            {
                if (_failed)
                {
                    return;
                }

                if (!_drawn)
                {
                    ran = true;
                    Run(this, to);
                    return;
                }

                // A recording is played any number of times, on several threads at once: each run then counts on its own, from
                // what the frame had counted where the mask was made.
                Renderer on = new(document) { _work = work, _layerPixels = layerPixels, _mattes = mattes, _repeaters = repeaters };
                (on._mostBytes, on._mostHeld, on._mostLayerPixels) = (_mostBytes, _mostHeld, _mostLayerPixels);
                Run(on, to);
            },
            kind,
            transfer: transfer);
        pixels = CountLayer(canvas, options.BlendMode);
        open = _held;
        Matrix3x2 matrix = canvas.Matrix;
        float width = canvas.Width, height = canvas.Height;
        RectF clip = canvas.DeviceClipBounds;
        int count = canvas.SaveLayer(options with { Mask = mask });
        if (_defers && !_measuring && !_drawn)
        {
            (_pending ??= []).Add(() =>
            {
                if (ran)
                {
                    return;
                }

                // Runs the mask's drawing without pixels, for what it counts, within the clip it has when drawn.
                using BoundsCanvas bounds = new(width, height);
                bounds.ClipRect(clip, antialias: false);
                bounds.SetMatrix(matrix);
                (int was, int repeating) = (_mattes, _repeaters);
                (_mattes, _repeaters) = (mattes, repeaters);
                Run(this, bounds);
                (_mattes, _repeaters) = (was, repeating);
            });
        }

        return (count, held);
    }

    private void DrawMatte(Canvas canvas, Layer source, double frame)
    {
        // Mattes within precompositions within mattes add up past what one composition's chain may hold.
        if (_mattes >= Reader.MaxDepth)
        {
            throw new LimitExceededException("MaxMatteDepth", Reader.MaxDepth, _mattes + 1L);
        }

        _mattes++;

        // The matte's raster is counted with the mask's bytes; here its pixels count.
        Open held = _held;
        CountLayer(canvas, 0);
        DrawLayer(canvas, source, frame);
        _held = held;
        _mattes--;
    }

    private static bool InTime(Layer layer, double frame) => frame >= layer.InPoint && frame < layer.OutPoint;

    // The first layer of the list is on top, so they are drawn from the last.
    private void DrawComposition(Canvas canvas, Composition composition, double frame)
    {
        for (int i = composition.Layers.Length - 1; i >= 0; i--)
        {
            Layer layer = composition.Layers[i];
            Count(1);
            if (!layer.Hidden && !layer.IsMatteSource && InTime(layer, frame))
            {
                DrawLayer(canvas, layer, frame);
            }
        }
    }

    private void DrawLayer(Canvas canvas, Layer layer, double frame)
    {
        Count(1);
        float opacity = layer.Transform.OpacityAt(frame);
        if (opacity <= 0 || layer.Kind is LayerKind.Null or LayerKind.Other)
        {
            return;
        }

        if (layer.Matte is not Layer source)
        {
            if (layer.Blend == Operations.BlendMode.SourceOver)
            {
                DrawContent(canvas, layer, frame, opacity);
                return;
            }

            Open held = _held;
            CountLayer(canvas, layer.Blend);
            int blended = canvas.SaveLayer(new LayerOptions { BlendMode = layer.Blend });
            DrawContent(canvas, layer, frame, opacity);
            Restore(canvas, (blended, held));
            return;
        }

        SoftMaskKind kind = layer.MatteMode is MatteMode.Alpha or MatteMode.InvertedAlpha ? SoftMaskKind.Alpha : SoftMaskKind.Luminosity;
        Func<float, float>? transfer = layer.MatteMode is MatteMode.InvertedAlpha or MatteMode.InvertedLuma ? static v => 1 - v : null;
        (int Count, Open Held) matted = SaveMasked(
            canvas,
            new LayerOptions { BlendMode = layer.Blend },
            (renderer, to) =>
            {
                // A hidden layer still shapes a matte.
                if (InTime(source, frame))
                {
                    renderer.DrawMatte(to, source, frame);
                }
            },
            kind,
            transfer);
        DrawContent(canvas, layer, frame, opacity);
        Restore(canvas, matted);
    }

    private Matrix3x2 World(Layer layer, double frame)
    {
        Matrix3x2 matrix = layer.Transform.MatrixAt(frame, layer.AutoOrient);
        for (Layer? parent = layer.Parent; parent is not null; parent = parent.Parent)
        {
            Count(1);
            matrix *= parent.Transform.MatrixAt(frame, parent.AutoOrient);
        }

        return matrix;
    }

    private static bool IsFinite(Matrix3x2 m)
        => float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M31) && float.IsFinite(m.M32);

    private void DrawContent(Canvas canvas, Layer layer, double frame, float opacity)
    {
        Matrix3x2 world = World(layer, frame);
        // The layer's place in the composition may be finite and its place on the canvas not.
        if (!IsFinite(world * canvas.Matrix))
        {
            return;
        }

        // Effects work in the layer's own space on pictures, solids and precompositions, and in the composition's on the rest,
        // which After Effects draws at their final size before the effects.
        bool effects = layer.Effects.Length > 0;
        bool own = layer.Kind is LayerKind.Solid or LayerKind.Image or LayerKind.Precomposition;
        (int Count, Open Held) saved = Save(canvas);
        if (!effects || own)
        {
            canvas.Concat(world);
        }

        bool direct = !effects && layer.Kind is LayerKind.Solid or LayerKind.Image;
        if (opacity < 1 && !direct)
        {
            CountLayer(canvas);
            canvas.SaveLayer(opacity);
        }

        if (effects)
        {
            DrawEffects(canvas, layer, layer.Effects.Length, frame, own ? null : world);
        }
        else
        {
            DrawBody(canvas, layer, frame, direct ? opacity : 1);
        }

        Restore(canvas, saved);
    }

    // The layer itself with its masks; the opacity is what a solid or a picture is painted with.
    private void DrawBody(Canvas canvas, Layer layer, double frame, float opacity)
    {
        ApplyMasks(canvas, layer, frame);
        switch (layer.Kind)
        {
            case LayerKind.Solid:
                canvas.FillRect(new RectF(0, 0, layer.Width, layer.Height), new SolidPaint(layer.Color with { A = opacity }));
                break;
            case LayerKind.Image when layer.Image is Raster<Rgba8> image && layer.Width > 0 && layer.Height > 0:
                {
                    // The picture covers its box, as far over the edges as its proportions ask.
                    float scale = MathF.Max(layer.Width / image.Width, layer.Height / image.Height);
                    float w = image.Width * scale, h = image.Height * scale;

                    // A picture of its box's size needs no clip, which would thin its edges a second time where it is turned.
                    if (w > layer.Width + 0.01f || h > layer.Height + 0.01f)
                    {
                        canvas.ClipRect(new RectF(0, 0, layer.Width, layer.Height));
                    }

                    canvas.DrawImage(image, new RectF((layer.Width - w) / 2, (layer.Height - h) / 2, w, h), paint: opacity < 1 ? White with { Opacity = opacity } : null);
                    break;
                }

            case LayerKind.Precomposition when layer.Content is Composition content:
                {
                    double inner = layer.TimeRemap is Animatable remap
                        ? remap.Scalar(frame) * (double)document.FrameRate
                        : (frame - layer.StartTime) / layer.Stretch;
                    canvas.ClipRect(new RectF(0, 0, layer.Width, layer.Height));
                    RectF? window = _window;
                    _window = window?.Intersect(OnDevice(canvas.Matrix, new RectF(0, 0, layer.Width, layer.Height)));

                    // Blend modes inside a precomposition mix with its own layers only.
                    if (Array.Exists(content.Layers, l => l.Blend != Operations.BlendMode.SourceOver))
                    {
                        CountLayer(canvas);
                        canvas.SaveLayer(1f);
                    }

                    DrawComposition(canvas, content, inner);
                    _window = window;
                    break;
                }

            case LayerKind.Text when layer.Text is TextData text:
                DrawText(canvas, text, frame);
                break;

            case LayerKind.Shape:
                DrawGroup(canvas, layer.Shapes, layer.Shapes.Length, frame, null);
                break;
        }
    }

    private void DrawText(Canvas canvas, TextData text, double frame)
    {
        if (text.At(frame) is not TextDocument document || document.Text.Length == 0)
        {
            return;
        }

        TextSetting setting = document.Setting ??= TextSetting.Of(document, text.Sources, Outline);
        Count(setting.Letters.Length * (text.Animators.Length + 1L));
        LetterLook[] looks = TextAnimation.At(text, document, setting, frame);
        for (int i = 0; i < looks.Length; i++)
        {
            Path outline = setting.Letters[i].Outline;
            LetterLook look = looks[i];
            if (outline.IsEmpty || look.Opacity <= 0 || !IsFinite(look.Matrix * canvas.Matrix))
            {
                continue;
            }

            Count(PaintWork + outline.Points.Length);
            (int Count, Open Held) saved = Save(canvas);
            canvas.Concat(look.Matrix);
            if (look.Opacity < 1)
            {
                CountLayer(canvas);
                canvas.SaveLayer(look.Opacity);
            }

            if (!document.StrokeOverFill)
            {
                StrokeLetter(canvas, outline, look);
            }

            if (look.Fill is Vector3 fill)
            {
                canvas.FillPath(outline, new SolidPaint(new RgbaF32(fill.X, fill.Y, fill.Z, 1)));
            }

            if (document.StrokeOverFill)
            {
                StrokeLetter(canvas, outline, look);
            }

            Restore(canvas, saved);
        }
    }

    private static void StrokeLetter(Canvas canvas, Path outline, LetterLook look)
    {
        if (look.Stroke is Vector3 color && look.StrokeWidth > 0 && float.IsFinite(look.StrokeWidth))
        {
            canvas.StrokePath(outline, new Stroke(look.StrokeWidth) { Join = LineJoin.Round }, new SolidPaint(new RgbaF32(color.X, color.Y, color.Z, 1)));
        }
    }

    // A character's outline from the file, its shapes as one, scaled from the size of 100 they are given at.
    private Path Outline(ShapeItem[] shapes, float scale)
    {
        PathBuilder builder = new();
        foreach (Contour contour in Collect(shapes, shapes.Length, 0))
        {
            contour.Transform(Matrix3x2.CreateScale(scale)).AddTo(builder);
        }

        return builder.ToPath();
    }

    private void ApplyMasks(Canvas canvas, Layer layer, double frame)
    {
        if (layer.Masks.Length == 0)
        {
            return;
        }

        // Masks at full opacity with no add after the first are clips; others need the coverage drawn out.
        bool clips = true;
        for (int i = 0; i < layer.Masks.Length; i++)
        {
            Mask mask = layer.Masks[i];
            clips &= mask.Opacity.Scalar(frame, 100) >= 100 && (i == 0 || mask.Mode != MaskMode.Add)
                && mask.Mode != MaskMode.Difference && mask.Feather.Vector(frame) == default;
        }

        if (clips)
        {
            foreach (Mask mask in layer.Masks)
            {
                bool outside = (mask.Mode == MaskMode.Subtract) != mask.Inverted;
                canvas.ClipPath(MaskPath(mask, frame), outside ? ClipOp.Difference : ClipOp.Intersect);
            }

            return;
        }

        // The caller's restore closes the layer.
        SaveMasked(canvas, new LayerOptions(), (renderer, to) => renderer.DrawMasks(to, layer.Masks, frame), SoftMaskKind.Alpha);
    }

    private Path MaskPath(Mask mask, double frame)
    {
        BezierShape shape = mask.Path.Evaluate(frame);
        Count(shape.Vertices.Length);
        PathBuilder builder = new();

        // A mask is an area: its outline closes whether the file says so or not.
        Contour.From(shape with { Closed = true })?.AddTo(builder);
        Path path = builder.ToPath();
        float expansion = mask.Expansion.Scalar(frame);
        if (expansion == 0 || !float.IsFinite(expansion) || !path.Bounds.IsFinite)
        {
            return path;
        }

        Modifiers.Check(path.Points.Length, Modifiers.MaxBooleanPoints);
        Count(path.Points.Length * 100L);
        return path.Inflate(expansion, LineJoin.Round);
    }

    private void DrawMasks(Canvas canvas, Mask[] masks, double frame)
    {
        // Masks start from nothing when the first adds or differs, else from everything.
        if (masks[0].Mode is not (MaskMode.Add or MaskMode.Difference))
        {
            canvas.DrawPaint(White);
        }

        foreach (Mask mask in masks)
        {
            float opacity = Math.Clamp(mask.Opacity.Scalar(frame, 100) / 100, 0, 1);
            Path path = MaskPath(mask, frame);

            // The feather is given in the layer's units, a blur in the raster's; 0.38 of it is the sigma After Effects shows.
            Vector2 feather = mask.Feather.Vector(frame);
            float soft = MathF.Max(0, (feather.X + feather.Y) / 2);
            float sigma = soft * 0.38f * MathF.Sqrt(MathF.Abs(canvas.Matrix.GetDeterminant()));
            sigma = float.IsFinite(sigma) ? Math.Min(sigma, MaskBlur.MaxSigma) : 0;
            if (mask.Inverted)
            {
                // The outline as a hole in everything the canvas shows.
                RectF all = canvas.LocalClipBounds.Inflate(2 + (soft * 2), 2 + (soft * 2));
                path = new PathBuilder().AddRect(all.Union(path.Bounds)).AddPath(path).ToPath(FillRule.EvenOdd);
            }

            SolidPaint paint = new(new RgbaF32(1, 1, 1, opacity)) { Blur = sigma > 0.05f ? new MaskBlur(sigma) : null };
            if (mask.Mode == MaskMode.Add)
            {
                canvas.FillPath(path, paint);
            }
            else if (mask.Mode == MaskMode.Subtract)
            {
                canvas.FillPath(path, paint with { BlendMode = Operations.BlendMode.DestinationOut });
            }
            else if (mask.Mode == MaskMode.Difference)
            {
                canvas.FillPath(path, paint with { BlendMode = Operations.BlendMode.Xor });
            }
            else
            {
                Open held = _held;
                CountLayer(canvas, IntersectLayer.BlendMode);
                int count = canvas.SaveLayer(IntersectLayer);
                canvas.FillPath(path, paint);
                Restore(canvas, (count, held));
            }
        }
    }

    // A style paints the shapes before it in its group, those of groups among them included; what stands first is on top.
    // Only the items before position count are drawn; the modifiers after them still shape them.
    private void DrawGroup(Canvas canvas, ShapeItem[] items, int count, double frame, List<ShapeItem>? modifiers)
    {
        // The modifiers after the item looked at, the last first, and what a group there is shaped by.
        List<ShapeItem>? after = null;
        List<ShapeItem>? inherited = modifiers;
        bool changed = false;
        Count(items.Length - count);
        for (int i = items.Length - 1; i >= 0; i--)
        {
            ShapeItem item = items[i];
            if (i >= count)
            {
                Keep(item);
                continue;
            }

            Count(1);
            switch (item.Kind)
            {
                case ShapeKind.Group:
                    {
                        float opacity = item.Transform.OpacityAt(frame);
                        Matrix3x2 matrix = item.Transform.MatrixAt(frame);
                        if (opacity <= 0 || !IsFinite(matrix * canvas.Matrix))
                        {
                            continue;
                        }

                        // The group's own modifiers come first, then those of the groups around it.
                        if (changed)
                        {
                            inherited = Shaping(after!, modifiers);
                            changed = false;
                        }

                        (int Count, Open Held) saved = Save(canvas);
                        canvas.Concat(matrix);
                        if (opacity < 1 || item.Blend != Operations.BlendMode.SourceOver)
                        {
                            CountLayer(canvas, item.Blend);
                            canvas.SaveLayer(new LayerOptions { Opacity = Math.Min(opacity, 1), BlendMode = item.Blend });
                        }

                        DrawGroup(canvas, item.Items, item.Items.Length, frame, inherited);
                        Restore(canvas, saved);
                        break;
                    }

                case ShapeKind.Repeater:
                    // What stands before the repeater is drawn once for each copy, and not again by itself.
                    DrawCopies(canvas, items, i, frame, modifiers);
                    return;

                case ShapeKind.MergePaths:
                    // After merge paths only the styles that follow it paint the merged area.
                    return;

                case ShapeKind.Fill or ShapeKind.Stroke or ShapeKind.GradientFill or ShapeKind.GradientStroke:
                    {
                        float opacity = Math.Clamp(item.Opacity.Scalar(frame, 100) / 100, 0, 1);
                        if (opacity <= 0)
                        {
                            continue;
                        }

                        List<Contour> contours = Collect(items, i, frame);
                        if (modifiers is not null)
                        {
                            foreach (ShapeItem modifier in modifiers)
                            {
                                contours = Modify(contours, modifier, frame);
                            }
                        }

                        if (contours.Count > 0)
                        {
                            Count(PaintWork + Modifiers.Points(contours) + (item.Kind is ShapeKind.GradientFill or ShapeKind.GradientStroke ? item.Gradient.Size : 0));
                            Paint(canvas, item, contours, opacity, frame);
                        }

                        break;
                    }
            }

            Keep(item);
        }

        void Keep(ShapeItem item)
        {
            if (item.Kind != ShapeKind.Repeater && Modifiers.Is(item.Kind))
            {
                (after ??= []).Add(item);
                changed = true;
            }
        }
    }

    // A group's modifiers in file order, then those around it.
    private List<ShapeItem> Shaping(List<ShapeItem> after, List<ShapeItem>? around)
    {
        Count(after.Count + (around?.Count ?? 0L));
        List<ShapeItem> all = [.. after];
        all.Reverse();
        if (around is not null)
        {
            all.AddRange(around);
        }

        return all;
    }

    private void DrawCopies(Canvas canvas, ShapeItem[] items, int at, double frame, List<ShapeItem>? modifiers)
    {
        ShapeItem repeater = items[at];
        int copies = Modifiers.Copies(repeater, frame);
        if (++_repeaters > MaxRepeaterDepth)
        {
            throw new LimitExceededException("MaxRepeaterDepth", MaxRepeaterDepth, _repeaters);
        }

        for (int k = 0; k < copies; k++)
        {
            Count(1);

            // Later copies lie under the earlier unless the repeater says above.
            int copy = repeater.Above ? k : copies - 1 - k;
            float opacity = Modifiers.CopyOpacity(repeater, frame, copy, copies);
            Matrix3x2 matrix = Modifiers.CopyMatrix(repeater, frame, copy);
            if (opacity <= 0 || !IsFinite(matrix * canvas.Matrix))
            {
                continue;
            }

            (int Count, Open Held) saved = Save(canvas);
            canvas.Concat(matrix);
            if (opacity < 1)
            {
                CountLayer(canvas);
                canvas.SaveLayer(opacity);
            }

            DrawGroup(canvas, items, at, frame, modifiers);
            Restore(canvas, saved);
        }

        _repeaters--;
    }

    // The outlines of the shapes before position limit, reshaped by the modifiers that follow each.
    private List<Contour> Collect(ShapeItem[] items, int limit, double frame)
    {
        List<Contour> result = [];
        long points = 0;
        for (int i = 0; i < items.Length; i++)
        {
            ShapeItem item = items[i];
            Count(1);
            if (Modifiers.Is(item.Kind))
            {
                // A repeater after the style draws the style again instead.
                if (item.Kind != ShapeKind.Repeater || i < limit)
                {
                    result = Modify(result, item, frame);
                    points = Modifiers.Points(result);
                }

                continue;
            }

            if (i >= limit)
            {
                continue;
            }

            if (item.Kind == ShapeKind.Group)
            {
                Matrix3x2 matrix = item.Transform.MatrixAt(frame);
                if (!IsFinite(matrix))
                {
                    continue;
                }

                foreach (Contour contour in Collect(item.Items, item.Items.Length, frame))
                {
                    Count(contour.Points.Count);
                    result.Add(contour.Transform(matrix));
                    points += contour.Points.Count;
                }

                Modifiers.Check(points);
                continue;
            }

            BezierShape? shape = item.Kind switch
            {
                ShapeKind.Ellipse => ShapeGeometry.Ellipse(item.Position.Vector(frame), item.Size.Vector(frame)),
                ShapeKind.Rectangle => ShapeGeometry.Rectangle(item.Position.Vector(frame), item.Size.Vector(frame), item.Roundness.Scalar(frame)),
                ShapeKind.Path => item.Path!.Evaluate(frame),
                ShapeKind.PolyStar => ShapeGeometry.PolyStar(
                    item.Position.Vector(frame),
                    (int)Math.Clamp(MathF.Round(item.Points.Scalar(frame)), 0, ShapeGeometry.MaxPoints),
                    item.Rotation.Scalar(frame),
                    item.OuterRadius.Scalar(frame),
                    item.OuterRoundness.Scalar(frame),
                    item.InnerRadius.Scalar(frame),
                    item.InnerRoundness.Scalar(frame),
                    item.Star),
                _ => null,
            };
            if (shape is not null && Contour.From(shape) is Contour made)
            {
                Count(made.Points.Count);
                result.Add(item.Reversed ? made.Reverse() : made);
                points += made.Points.Count;
            }
        }

        return result;
    }

    private List<Contour> Trim(List<Contour> contours, ShapeItem trim, double frame)
    {
        foreach (Contour contour in contours)
        {
            // Measuring samples each segment many times.
            Count(contour.Segments * 32L);
        }

        return Trimmer.Trim(contours, trim.TrimStart.Scalar(frame), trim.TrimEnd.Scalar(frame, 100), trim.TrimOffset.Scalar(frame), trim.Sequential);
    }

    private List<Contour> Modify(List<Contour> contours, ShapeItem modifier, double frame)
    {
        long points = Modifiers.Points(contours);
        switch (modifier.Kind)
        {
            case ShapeKind.Repeater:
                Count(points * Modifiers.Copies(modifier, frame));
                return Modifiers.Repeat(contours, modifier, frame);
            case ShapeKind.MergePaths:
                Count(points * 100);
                return Modifiers.Merge(contours, modifier.Mode);
            case ShapeKind.OffsetPaths:
                Count(points * 100);
                return Modifiers.Offset(contours, modifier.Amount.Scalar(frame), modifier.Join, modifier.MiterLimit.Scalar(frame, 4));
            case ShapeKind.ZigZag:
                {
                    int ridges = (int)Math.Clamp(MathF.Round(modifier.Ridges.Scalar(frame)), 0, 1000);
                    Count(points * (ridges + 1));
                    return Modifiers.ZigZag(contours, modifier.Amount.Scalar(frame), ridges, modifier.PointType.Scalar(frame, 1) >= 1.5f);
                }

            case ShapeKind.RoundCorners:
                Count(points * 3);
                return Modifiers.RoundCorners(contours, modifier.Amount.Scalar(frame));
            case ShapeKind.PuckerBloat:
                Count(points);
                return Modifiers.PuckerBloat(contours, modifier.Amount.Scalar(frame) / 100);
            default:
                return Trim(contours, modifier, frame);
        }
    }

    private void Paint(Canvas canvas, ShapeItem style, List<Contour> contours, float opacity, double frame)
    {
        PathBuilder builder = new();
        foreach (Contour contour in contours)
        {
            contour.AddTo(builder);
        }

        bool stroke = style.Kind is ShapeKind.Stroke or ShapeKind.GradientStroke;
        Path path = builder.ToPath(stroke ? FillRule.NonZero : style.FillRule);
        if (!path.Bounds.IsFinite)
        {
            return;
        }

        Paint? paint;
        if (style.Kind is ShapeKind.Fill or ShapeKind.Stroke)
        {
            Span<float> color = [0, 0, 0];
            style.Color.Evaluate(frame, color);
            paint = new SolidPaint(new RgbaF32(Unit(color[0]), Unit(color[1]), Unit(color[2]), opacity));
        }
        else
        {
            paint = Gradient(style, frame) is Gradient gradient ? gradient with { Opacity = opacity } : null;
        }

        if (paint is null)
        {
            return;
        }

        if (style.Blend != Operations.BlendMode.SourceOver)
        {
            paint = paint with { BlendMode = style.Blend };
        }

        if (!stroke)
        {
            canvas.FillPath(path, paint);
            return;
        }

        float width = style.Width.Scalar(frame);
        if (!(width > 0))
        {
            return;
        }

        DashPattern? dash = Dashes(style, frame);
        if (dash is not null)
        {
            CountDashes(contours, dash);
        }

        canvas.StrokePath(
            path,
            new Stroke(width)
            {
                Cap = style.Cap,
                Join = style.Join,
                MiterLimit = Math.Max(1, style.MiterLimit.Scalar(frame, 4)),
                Dash = dash,
            },
            paint);
    }

    // Each dash is outlined by itself. The lines through the control points are no shorter than the curves they steer.
    private void CountDashes(List<Contour> contours, DashPattern dash)
    {
        IReadOnlyList<float> intervals = dash.Intervals;
        double period = 0;
        for (int i = 0; i < intervals.Count; i++)
        {
            period += intervals[i];
        }

        double length = 0;
        foreach (Contour contour in contours)
        {
            for (int i = 1; i < contour.Points.Count; i++)
            {
                length += Vector2.Distance(contour.Points[i - 1], contour.Points[i]);
            }

            if (contour.Points.Count > 1)
            {
                length += Vector2.Distance(contour.Points[^1], contour.Points[0]);
            }
        }

        double dashes = length / period * (intervals.Count / 2);
        Count(dashes < MaxDashes ? (long)dashes * DashWork : MaxDashes * DashWork);
    }

    private static DashPattern? Dashes(ShapeItem style, double frame)
    {
        int n = style.Dashes.Length;
        if (n == 0)
        {
            return null;
        }

        // An odd count repeats with dashes and gaps changed about.
        float[] intervals = new float[n % 2 == 0 ? n : n * 2];
        float total = 0;
        for (int i = 0; i < intervals.Length; i++)
        {
            intervals[i] = Math.Max(0, style.Dashes[i % n].Scalar(frame));
            total += intervals[i];
        }

        return total > 0 ? new DashPattern(intervals, style.DashOffset?.Scalar(frame) ?? 0) : null;
    }

    private static float Unit(float value) => Math.Clamp(value, 0, 1);

    private static Gradient? Gradient(ShapeItem style, double frame)
    {
        float[] values = new float[style.Gradient.Size];
        style.Gradient.Evaluate(frame, values);
        GradientStop[] stops = Stops(values, style.ColorStops);
        if (stops.Length == 0)
        {
            return null;
        }

        Vector2 start = style.Start.Vector(frame), end = style.End.Vector(frame);
        if (!style.Radial)
        {
            return new LinearGradient(start, end, stops) { Premultiplied = false };
        }

        float radius = Vector2.Distance(start, end);
        float length = Math.Clamp(style.HighlightLength.Scalar(frame) / 100, -0.99f, 0.99f);
        if (length == 0 || radius == 0)
        {
            return new RadialGradient(start, radius, stops) { Premultiplied = false };
        }

        // The highlight lies from the center toward the end point, turned by its angle.
        (float sin, float cos) = MathF.SinCos(MathF.Atan2(end.Y - start.Y, end.X - start.X) + (style.HighlightAngle.Scalar(frame) * (MathF.PI / 180)));
        return new ConicalGradient(start + (new Vector2(cos, sin) * (radius * length)), 0, start, radius, stops) { Premultiplied = false };
    }

    // The colour stops (offset, red, green, blue), then the opacity stops (offset, alpha); each set is read at the other's offsets.
    private static GradientStop[] Stops(float[] values, int count)
    {
        int colors = Math.Min(count <= 0 ? values.Length / 4 : count, values.Length / 4);
        if (colors == 0)
        {
            return [];
        }

        int alphas = (values.Length - (colors * 4)) / 2;
        float last = 0;
        float[] colorAt = new float[colors];
        for (int i = 0; i < colors; i++)
        {
            colorAt[i] = last = Math.Clamp(values[i * 4], last, 1);
        }

        float[] alphaAt = new float[alphas];
        last = 0;
        for (int i = 0; i < alphas; i++)
        {
            alphaAt[i] = last = Math.Clamp(values[(colors * 4) + (i * 2)], last, 1);
        }

        if (alphas == 0)
        {
            // Without opacity stops the colour stops stand as they are, two at one offset included.
            GradientStop[] plain = new GradientStop[colors];
            for (int i = 0; i < colors; i++)
            {
                plain[i] = new GradientStop(colorAt[i], new RgbaF32(Unit(values[(i * 4) + 1]), Unit(values[(i * 4) + 2]), Unit(values[(i * 4) + 3]), 1));
            }

            return plain;
        }

        // Both lists rise, so one walk meets every offset of either once, in order. Where a list holds an offset twice, a hard
        // edge, the colours and opacities just before it and just after it each make a stop there.
        List<GradientStop> stops = [];
        for (int c = 0, o = 0; c < colors || o < alphas;)
        {
            float offset = o >= alphas || (c < colors && colorAt[c] <= alphaAt[o]) ? colorAt[c] : alphaAt[o];
            (int a, int b, float f) = Between(colorAt, c, offset);
            (int x, int y, float g) = Between(alphaAt, o, offset);
            RgbaF32 before = At(a, b, f, x, y, g);
            int firstColor = c, firstAlpha = o;
            while (c < colors && colorAt[c] <= offset)
            {
                c++;
            }

            while (o < alphas && alphaAt[o] <= offset)
            {
                o++;
            }

            // Just after the offset each list holds its last stop there, or, without one there, what it held just before.
            if (c > firstColor)
            {
                (a, b, f) = (c - 1, c - 1, 0);
            }

            if (o > firstAlpha)
            {
                (x, y, g) = (o - 1, o - 1, 0);
            }

            RgbaF32 after = At(a, b, f, x, y, g);
            stops.Add(new GradientStop(offset, before));
            if (after != before && (c - firstColor > 1 || o - firstAlpha > 1))
            {
                stops.Add(new GradientStop(offset, after));
            }
        }

        return [.. stops];

        RgbaF32 At(int a, int b, float f, int x, int y, float g)
        {
            float Channel(int channel) => Unit(float.Lerp(values[(a * 4) + channel], values[(b * 4) + channel], f));
            float alpha = Unit(float.Lerp(values[(colors * 4) + (x * 2) + 1], values[(colors * 4) + (y * 2) + 1], g));
            return new RgbaF32(Channel(1), Channel(2), Channel(3), alpha);
        }
    }

    // The stops around an offset, where after is the first stop not before it.
    private static (int Before, int After, float Factor) Between(float[] offsets, int after, float at)
    {
        if (after == 0)
        {
            return (0, 0, 0);
        }

        if (after == offsets.Length)
        {
            return (after - 1, after - 1, 0);
        }

        float span = offsets[after] - offsets[after - 1];
        return (after - 1, after, span > 0 ? (at - offsets[after - 1]) / span : 1);
    }
}
