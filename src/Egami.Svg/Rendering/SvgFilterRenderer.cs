using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;
using Egami.Svg.Filters;

namespace Egami.Svg.Rendering;

/// <summary>
/// Runs a filter (stage D): the filtered content is drawn into a raster covering the filter region at the canvas's scale (times
/// FilterScale on a vector backend, question 15), the primitives run on it with Egami's operations, and the result is drawn back
/// as an image through the canvas's transform, so rotation and skew apply to the result as SVG says. Pixels are straight RGBA
/// floats; each result keeps the color space it was made in (linearRGB or sRGB, color-interpolation-filters) and is converted
/// only when a primitive needs the other.
/// </summary>
internal static class SvgFilterRenderer
{
    /// <summary>The largest filter raster, in pixels; a larger region is drawn at a lower resolution.</summary>
    private const long MaxPixels = 4096L * 4096;

    /// <summary>
    /// The most one filter may do, in units of roughly one operation on one pixel; a filter that would do more (many primitives
    /// or merge inputs, or a large kernel, over a large region) is drawn at a lower resolution.
    /// </summary>
    private const long MaxWork = 1L << 32;

    /// <summary>The weight of a primitive in <see cref="MaxWork"/>'s units, per pixel.</summary>
    private const long PrimitiveWork = 8;

    private const int BytesPerPixel = 16;

    /// <summary>
    /// The largest radius, and the longest row, feMorphology hands to the raster's dilate and erode; past either it runs its own
    /// running extreme, whose time and memory do not grow with the radius.
    /// </summary>
    private const int MaxRadius = 1000, MaxRow = 1 << 16;

    public static void Draw(Canvas canvas, SvgFilter filter, Action<Canvas> content, SvgRenderOptions options, int depth)
    {
        Matrix3x2 m = canvas.Matrix;
        float sx = MathF.Sqrt((m.M11 * m.M11) + (m.M12 * m.M12));
        float sy = MathF.Sqrt((m.M21 * m.M21) + (m.M22 * m.M22));
        if (!(sx > 0 && sy > 0 && float.IsFinite(sx) && float.IsFinite(sy)))
        {
            return;
        }

        if (!IsRaster(canvas))
        {
            sx *= options.FilterScale;
            sy *= options.FilterScale;
        }

        RectF region = filter.Region;
        EgamiContext context = options.Context ?? EgamiContext.Default;
        long budget = PixelBudget(filter, context.Limits.MaxTotalBytes);

        // What a canvas keeps of filtered images stays within what one drawing may hold: past it, a filter is drawn smaller,
        // and then not at all.
        Canvas? keeper = Keeper(canvas);
        KeptImages? kept = keeper is null ? null : s_kept.GetOrCreateValue(keeper);
        if (kept is not null)
        {
            long room = (context.Limits.MaxTotalBytes - kept.Bytes) / BytesPerPixel;
            if (room < Math.Min(budget, MinKeptPixels))
            {
                kept.Report(context);
                return;
            }

            budget = Math.Min(budget, room);
        }
        double area = Area(region, sx, sy);
        if (area > budget)
        {
            // A region far larger than what can show is cut to the visible area with a margin, so it keeps its resolution.
            RectF visible = canvas.LocalClipBounds;
            float margin = Math.Max(visible.Width, visible.Height) / 4;
            visible = visible.Inflate(margin, margin);
            float x0 = Math.Max(region.Left, visible.Left), y0 = Math.Max(region.Top, visible.Top);
            float x1 = Math.Min(region.Right, visible.Right), y1 = Math.Min(region.Bottom, visible.Bottom);
            if (!(x1 > x0 && y1 > y0))
            {
                return;
            }

            region = new RectF(x0, y0, x1 - x0, y1 - y0);
            area = Area(region, sx, sy);
        }

        // On a raster canvas without rotation or skew the raster lines up with the device pixels, so drawing it back copies them.
        bool aligned = IsRaster(canvas) && m.M12 == 0 && m.M21 == 0 && m.M11 > 0 && m.M22 > 0 && area <= budget;
        if (area > budget)
        {
            if (kept is not null && budget < PixelBudget(filter, context.Limits.MaxTotalBytes))
            {
                kept.Report(context);
            }

            float down = (float)Math.Sqrt(budget / area);
            sx *= down;
            sy *= down;

            // A side that is down to one pixel shrinks no further, so the other side takes the rest.
            if (Area(region, sx, sy) > budget)
            {
                if (region.Width * (double)sx > region.Height * (double)sy)
                {
                    sx = (float)(budget / Math.Max(1, region.Height * (double)sy) / region.Width);
                }
                else
                {
                    sy = (float)(budget / Math.Max(1, region.Width * (double)sx) / region.Height);
                }
            }

            if (!(sx > 0 && sy > 0 && float.IsFinite(1 / sx) && float.IsFinite(1 / sy)))
            {
                return;
            }
        }

        Frame frame = Frame.Of(region, sx, sy, aligned ? new Vector2(m.M31, m.M32) : Vector2.Zero);
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        Raster<RgbaF32> current = Raster.Create<RgbaF32>(frame.Width, frame.Height);
        try
        {
            using (RasterCanvas<RgbaF32> c = current.CreateCanvas())
            {
                c.Translate(-frame.X, -frame.Y);
                c.Scale(sx, sy);
                content(c);
            }

            foreach (SvgFilterGraph graph in filter.Graphs)
            {
                Raster<RgbaF32> next = new Graph(graph, frame, current, options, depth).Run();
                current.Dispose();
                current = next;
            }

            if (kept is not null)
            {
                kept.Bytes += Math.Max(MinKeptPixels, (long)frame.Width * frame.Height) * BytesPerPixel;
            }

            int count = canvas.Save();
            try
            {
                canvas.Scale(1 / sx, 1 / sy);
                RectF to = new(frame.X, frame.Y, frame.Width, frame.Height);
                if (canvas is SvgCanvas { KeepsImages: false } file)
                {
                    file.DrawImageOnce(current, to);
                }
                else
                {
                    canvas.DrawImage(keeper is null ? current : Copy(current), to);
                }
            }
            finally
            {
                canvas.RestoreToCount(count);
            }
        }
        finally
        {
            current.Dispose();
        }
    }

    // The least a kept image counts as, which also bounds how many there are.
    private const long MinKeptPixels = 256;

    // The filtered images each canvas that keeps them holds.
    private static readonly ConditionalWeakTable<Canvas, KeptImages> s_kept = [];

    private sealed class KeptImages
    {
        private bool _reported;

        public long Bytes { get; set; }

        public void Report(EgamiContext context)
        {
            if (_reported)
            {
                return;
            }

            _reported = true;
            using DiagnosticReporter reporter = context.StartDiagnostics();
            reporter.Report(new EgamiDiagnostic(DiagnosticLevel.Warning, "Svg", "Svg.FilterLimit",
                "The filtered images a canvas keeps reached MaxTotalBytes: later filters are drawn smaller or left out.", null, null));
        }
    }

    // What holds on to an image drawn on a canvas, or null where nothing does. A raster or ink canvas has drawn it when the
    // call returns, and SvgCanvas writes it at once unless it records a layer. Any other may keep it, as a recording does.
    private static Canvas? Keeper(Canvas canvas) => canvas switch
    {
        SvgCanvas file => file.LayerRecording,
        InkCanvas => null,
        _ when canvas.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(RasterCanvas<>) => null,
        _ => canvas,
    };

    // A copy in managed memory, which lives as long as what keeps it without being disposed.
    private static Raster<RgbaF32> Copy(Raster<RgbaF32> image)
    {
        RgbaF32[] pixels = GC.AllocateUninitializedArray<RgbaF32>(image.Width * image.Height);
        for (int y = 0; y < image.Height; y++)
        {
            image.Row(y).CopyTo(pixels.AsSpan(y * image.Width, image.Width));
        }

        return Raster.Wrap<RgbaF32>(pixels.AsMemory(), image.Width, image.Height);
    }

    /// <summary>A region's size in raster pixels; a side takes at least one, however thin the region.</summary>
    private static double Area(RectF region, float sx, float sy) => Math.Max(1, region.Width * (double)sx) * Math.Max(1, region.Height * (double)sy);

    /// <summary>
    /// The most pixels a filter's raster may have: <see cref="MaxPixels"/>, fewer when its work would pass
    /// <see cref="MaxWork"/> or the results it holds at once would pass <paramref name="maxBytes"/>.
    /// </summary>
    internal static long PixelBudget(SvgFilter filter, long maxBytes)
    {
        long work = 0, held = 1;
        foreach (SvgFilterGraph graph in filter.Graphs)
        {
            Plan plan = Plan.Of(graph);
            work += plan.Work;
            held = Math.Max(held, plan.Held);
        }

        return Math.Max(1, Math.Min(MaxPixels, Math.Min(MaxWork / Math.Max(1, work), maxBytes / (held * BytesPerPixel))));
    }

    private static int InputCount(SvgPrimitive primitive) => primitive switch
    {
        SvgFlood or SvgTurbulence or SvgFeImage => 0,
        SvgBlend or SvgComposite or SvgDisplacement => 2,
        SvgMerge merge => merge.Inputs.Count,
        _ => 1,
    };

    private static SvgFilterInput InputAt(SvgPrimitive primitive, int i) => primitive switch
    {
        SvgBlur p => p.In,
        SvgOffset p => p.In,
        SvgDropShadow p => p.In,
        SvgMerge p => p.Inputs[i],
        SvgBlend p => i == 0 ? p.In : p.In2,
        SvgComposite p => i == 0 ? p.In : p.In2,
        SvgDisplacement p => i == 0 ? p.In : p.In2,
        SvgColorMatrix p => p.In,
        SvgComponentTransfer p => p.In,
        SvgConvolve p => p.In,
        SvgMorphology p => p.In,
        SvgLighting p => p.In,
        SvgTile p => p.In,
        _ => SvgFilterInput.Graphic,
    };

    /// <summary>
    /// What running a graph takes: for each primitive the last one that reads its result (-1 for a result nothing uses, whose
    /// primitive is not run), the work per pixel, and the most results held at once.
    /// </summary>
    private readonly record struct Plan(int[] LastUse, long Work, int Held)
    {
        public static Plan Of(SvgFilterGraph graph)
        {
            IReadOnlyList<SvgPrimitive> primitives = graph.Primitives;
            int[] lastUse = new int[primitives.Count];
            lastUse.AsSpan().Fill(-1);
            if (primitives.Count > 0)
            {
                lastUse[^1] = primitives.Count;
            }

            long work = 0;
            for (int i = primitives.Count - 1; i >= 0; i--)
            {
                if (lastUse[i] < 0)
                {
                    continue;
                }

                SvgPrimitive primitive = primitives[i];
                work += primitive switch
                {
                    SvgConvolve convolve => Math.Max(PrimitiveWork, convolve.Taps.Length),
                    SvgMerge merge => PrimitiveWork + (merge.Inputs.Count * (PrimitiveWork / 2)),
                    _ => PrimitiveWork,
                };
                for (int k = InputCount(primitive) - 1; k >= 0; k--)
                {
                    SvgFilterInput input = InputAt(primitive, k);
                    if (input.Source == SvgFilterSource.Result && input.Index >= 0 && input.Index < i && lastUse[input.Index] < 0)
                    {
                        lastUse[input.Index] = i;
                    }
                }
            }

            int[] ending = new int[primitives.Count + 1];
            foreach (int last in lastUse)
            {
                if (last >= 0)
                {
                    ending[last]++;
                }
            }

            int held = 0, most = 0;
            for (int i = 0; i < primitives.Count; i++)
            {
                if (lastUse[i] < 0)
                {
                    continue;
                }

                most = Math.Max(most, ++held);
                held -= ending[i];
            }

            return new Plan(lastUse, work, most);
        }
    }

    /// <summary>
    /// A rectangle's dilation or erosion in place, per channel: along the rows and then down the columns, each pixel the largest
    /// or smallest within the radius, the edge pixels repeating.
    /// </summary>
    private static void RunningExtremes(Span<Vector4> pixels, int width, int height, int rx, int ry, bool max)
    {
        Vector4[] suffix = new Vector4[Math.Max(rx > 0 ? width : 0, ry > 0 ? height : 0)];
        for (int y = 0; rx > 0 && y < height; y++)
        {
            RunningExtreme(pixels[(y * width)..], 1, width, rx, max, suffix);
        }

        for (int x = 0; ry > 0 && x < width; x++)
        {
            RunningExtreme(pixels[x..], width, height, ry, max, suffix);
        }
    }

    // Van Herk and Gil-Werman over one line: in segments as long as the window, the extremes from each pixel to its segment's
    // end and from the segment's start to the window's last pixel give any window as the extreme of two.
    private static void RunningExtreme(Span<Vector4> line, int stride, int count, int radius, bool max, Vector4[] suffix)
    {
        int window = (2 * radius) + 1;
        for (int i = count - 1; i >= 0; i--)
        {
            Vector4 v = line[i * stride];
            suffix[i] = i == count - 1 || (i + 1) % window == 0 ? v : Extreme(v, suffix[i + 1], max);
        }

        Vector4 prefix = default;
        for (int i = 0, next = 0; i < count; i++)
        {
            // The window's pixels from i on are read before any of them is written.
            int first = Math.Max(0, i - radius), last = Math.Min(count - 1, i + radius);
            for (; next <= last; next++)
            {
                prefix = next % window == 0 ? line[next * stride] : Extreme(prefix, line[next * stride], max);
            }

            line[i * stride] = first / window != last / window ? Extreme(suffix[first], prefix, max) : first % window == 0 ? prefix : suffix[first];
        }
    }

    private static Vector4 Extreme(Vector4 a, Vector4 b, bool max) => max ? Vector4.Max(a, b) : Vector4.Min(a, b);

    /// <summary>Runs operations on a raster wrapped around an array and copies the result back (an operation may replace the pixels).</summary>
    private static void Operate(Raster<RgbaF32> raster, RgbaF32[] pixels, Action<RasterOps> build)
    {
        raster.Apply(build);
        raster.CopyPixelsTo(pixels);
    }

    private static bool IsRaster(Canvas canvas)
    {
        Type type = canvas.GetType();
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RasterCanvas<>);
    }

    /// <summary>
    /// The filter raster's place: the scaled user coordinates of its first pixel, its size, and the user-to-pixel scale. With a
    /// device offset its pixels fall on whole device pixels.
    /// </summary>
    private readonly record struct Frame(float X, float Y, int Width, int Height, float Sx, float Sy)
    {
        public static Frame Of(RectF region, float sx, float sy, Vector2 device)
        {
            int x0 = (int)MathF.Floor((region.Left * sx) + device.X), y0 = (int)MathF.Floor((region.Top * sy) + device.Y);
            int x1 = (int)MathF.Ceiling((region.Right * sx) + device.X), y1 = (int)MathF.Ceiling((region.Bottom * sy) + device.Y);
            return new Frame(x0 - device.X, y0 - device.Y, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0), sx, sy);
        }

        /// <summary>A user-space rectangle as pixels of the raster, clamped to it.</summary>
        public Rect Pixels(RectF r)
        {
            int x0 = Math.Clamp((int)MathF.Round((r.Left * Sx) - X), 0, Width), y0 = Math.Clamp((int)MathF.Round((r.Top * Sy) - Y), 0, Height);
            int x1 = Math.Clamp((int)MathF.Round((r.Right * Sx) - X), 0, Width), y1 = Math.Clamp((int)MathF.Round((r.Bottom * Sy) - Y), 0, Height);
            return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }

        /// <summary>A user-space point in raster pixels.</summary>
        public Vector2 Pixel(Vector2 p) => new((p.X * Sx) - X, (p.Y * Sy) - Y);
    }

    /// <summary>One result: its pixels (straight RGBA floats, frame-sized), color space and subregion.</summary>
    private sealed record Image(RgbaF32[] Pixels, bool Linear, Rect Region);

    /// <summary>One filter of the list, run over the previous filter's result.</summary>
    private sealed class Graph(SvgFilterGraph graph, Frame frame, Raster<RgbaF32> source, SvgRenderOptions options, int depth)
    {
        private readonly Image?[] _results = new Image?[graph.Primitives.Count];
        private readonly Dictionary<(SvgFilterSource, bool), Image> _sources = [];
        private readonly Rect _region = frame.Pixels(graph.Region);

        private int W => frame.Width;

        private int H => frame.Height;

        public Raster<RgbaF32> Run()
        {
            Plan plan = Plan.Of(graph);
            for (int i = 0; i < _results.Length; i++)
            {
                if (plan.LastUse[i] < 0)
                {
                    continue;
                }

                SvgPrimitive primitive = graph.Primitives[i];
                Rect sub = Intersect(frame.Pixels(primitive.Region), _region);
                RgbaF32[] pixels = Primitive(primitive, sub);

                // An feOffset that took its input's subregion keeps that subregion for feTile but is not cut to it: the moved
                // pixels stay, as resvg draws them.
                bool moved = primitive is SvgOffset { In.Source: SvgFilterSource.Result } offset && offset.In.Index < graph.Primitives.Count &&
                    graph.Primitives[offset.In.Index].Region == offset.Region;
                if (!moved)
                {
                    Clear(pixels, sub);
                }

                _results[i] = new Image(pixels, primitive.Linear, sub);

                // A result nothing reads any more is let go.
                for (int k = InputCount(primitive) - 1; k >= 0; k--)
                {
                    SvgFilterInput input = InputAt(primitive, k);
                    if (input.Source == SvgFilterSource.Result && input.Index >= 0 && input.Index < i && plan.LastUse[input.Index] == i)
                    {
                        _results[input.Index] = null;
                    }
                }
            }

            Image last = _results.Length > 0 ? _results[^1]! : Source(SvgFilterSource.SourceGraphic, false);
            RgbaF32[] result = last.Linear ? Convert(last.Pixels, toLinear: false) : (RgbaF32[])last.Pixels.Clone();
            Clear(result, _region);
            return Raster.Wrap<RgbaF32>(result.AsMemory(), W, H);
        }

        private static Rect Intersect(Rect a, Rect b)
        {
            int x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.X + a.Width, b.X + b.Width), y1 = Math.Min(a.Y + a.Height, b.Y + b.Height);
            return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }

        /// <summary>Zeroes everything outside a rectangle: a result is transparent outside its subregion.</summary>
        private void Clear(RgbaF32[] pixels, Rect keep)
        {
            for (int y = 0; y < H; y++)
            {
                Span<RgbaF32> row = pixels.AsSpan(y * W, W);
                if (y < keep.Y || y >= keep.Y + keep.Height)
                {
                    row.Clear();
                    continue;
                }

                row[..Math.Min(keep.X, W)].Clear();
                if (keep.X + keep.Width < W)
                {
                    row[(keep.X + keep.Width)..].Clear();
                }
            }
        }

        private Image Source(SvgFilterSource kind, bool linear)
        {
            if (_sources.TryGetValue((kind, linear), out Image? cached))
            {
                return cached;
            }

            RgbaF32[] pixels = new RgbaF32[W * H];
            source.CopyPixelsTo(pixels);
            Clear(pixels, _region);
            if (kind == SvgFilterSource.SourceAlpha)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new RgbaF32(0, 0, 0, pixels[i].A);
                }
            }
            else if (linear)
            {
                pixels = Convert(pixels, toLinear: true);
            }

            Image image = new(pixels, linear, _region);
            _sources[(kind, linear)] = image;
            return image;
        }

        /// <summary>An input in the color space a primitive works in.</summary>
        private Image Input(SvgFilterInput input, bool linear)
        {
            if (input.Source != SvgFilterSource.Result || input.Index < 0 || input.Index >= _results.Length || _results[input.Index] is not Image image)
            {
                return Source(input.Source == SvgFilterSource.SourceAlpha ? SvgFilterSource.SourceAlpha : SvgFilterSource.SourceGraphic, linear);
            }

            return image.Linear == linear ? image : image with { Pixels = Convert(image.Pixels, linear), Linear = linear };
        }

        private RgbaF32[] Copy(SvgFilterInput input, bool linear) => (RgbaF32[])Input(input, linear).Pixels.Clone();

        private Raster<RgbaF32> Wrap(RgbaF32[] pixels) => Raster.Wrap<RgbaF32>(pixels.AsMemory(), W, H);

        private RgbaF32[] Primitive(SvgPrimitive primitive, Rect sub)
        {
            bool linear = primitive.Linear;
            switch (primitive)
            {
                case SvgBlur blur:
                    return Blur(Copy(blur.In, linear), blur.SigmaX * frame.Sx, blur.SigmaY * frame.Sy);
                case SvgOffset offset:
                    return Offset(Copy(offset.In, linear), offset.Dx * frame.Sx, offset.Dy * frame.Sy);
                case SvgDropShadow shadow:
                    {
                        RgbaF32[] input = Copy(shadow.In, linear);
                        RgbaF32 color = linear ? ToLinear(shadow.Color) : shadow.Color;
                        RgbaF32[] shade = new RgbaF32[input.Length];
                        for (int i = 0; i < input.Length; i++)
                        {
                            shade[i] = new RgbaF32(color.R, color.G, color.B, color.A * input[i].A);
                        }

                        shade = Offset(Blur(shade, shadow.SigmaX * frame.Sx, shadow.SigmaY * frame.Sy), shadow.Dx * frame.Sx, shadow.Dy * frame.Sy);
                        return Draw(shade, input, BlendMode.SourceOver);
                    }

                case SvgFlood flood:
                    {
                        RgbaF32 color = linear ? ToLinear(flood.Color) : flood.Color;
                        RgbaF32[] pixels = new RgbaF32[W * H];
                        for (int y = sub.Y; y < sub.Y + sub.Height; y++)
                        {
                            pixels.AsSpan((y * W) + sub.X, sub.Width).Fill(color);
                        }

                        return pixels;
                    }

                case SvgMerge merge:
                    {
                        RgbaF32[] pixels = new RgbaF32[W * H];
                        foreach (SvgFilterInput input in merge.Inputs)
                        {
                            Draw(pixels, Input(input, linear).Pixels, BlendMode.SourceOver);
                        }

                        return pixels;
                    }

                case SvgBlend blend:
                    return Draw(Copy(blend.In2, linear), Input(blend.In, linear).Pixels, blend.Mode);
                case SvgComposite composite:
                    {
                        RgbaF32[] destination = Copy(composite.In2, linear);
                        RgbaF32[] top = Input(composite.In, linear).Pixels;
                        if (composite.Operator == SvgCompositeOperator.Arithmetic)
                        {
                            using Raster<RgbaF32> d = Wrap(destination);
                            using Raster<RgbaF32> s = Wrap(top);
                            Operate(d, destination, ops => ops.DrawArithmetic(s, new Point(0, 0), composite.K.X, composite.K.Y, composite.K.Z, composite.K.W, clamp: true));
                            return destination;
                        }

                        BlendMode mode = composite.Operator switch
                        {
                            SvgCompositeOperator.In => BlendMode.SourceIn,
                            SvgCompositeOperator.Out => BlendMode.SourceOut,
                            SvgCompositeOperator.Atop => BlendMode.SourceAtop,
                            SvgCompositeOperator.Xor => BlendMode.Xor,
                            SvgCompositeOperator.Lighter => BlendMode.Plus,
                            _ => BlendMode.SourceOver,
                        };
                        return Draw(destination, top, mode);
                    }

                case SvgColorMatrix matrix:
                    {
                        RgbaF32[] pixels = Copy(matrix.In, linear);
                        using Raster<RgbaF32> r = Wrap(pixels);
                        Operate(r, pixels, ops => ops.ColorMatrix(new ColorMatrix(matrix.Matrix)));
                        return pixels;
                    }

                case SvgComponentTransfer transfer:
                    {
                        RgbaF32[] pixels = Copy(transfer.In, linear);
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            RgbaF32 p = pixels[i];
                            pixels[i] = new RgbaF32(
                                Math.Clamp(transfer.R.Apply(p.R), 0, 1), Math.Clamp(transfer.G.Apply(p.G), 0, 1), Math.Clamp(transfer.B.Apply(p.B), 0, 1), Math.Clamp(transfer.A.Apply(p.A), 0, 1));
                        }

                        return pixels;
                    }

                case SvgConvolve convolve:
                    return Convolve(Copy(convolve.In, linear), convolve);
                case SvgMorphology morphology:
                    {
                        RgbaF32[] pixels = Copy(morphology.In, linear);
                        // A radius past the raster's side changes nothing more.
                        int rx = (int)Math.Clamp(MathF.Round(morphology.RadiusX * frame.Sx), 0, W), ry = (int)Math.Clamp(MathF.Round(morphology.RadiusY * frame.Sy), 0, H);
                        if (rx <= 0 && ry <= 0)
                        {
                            return pixels;
                        }

                        if (rx > MaxRadius || ry > MaxRadius || W > MaxRow)
                        {
                            RunningExtremes(MemoryMarshal.Cast<RgbaF32, Vector4>(pixels.AsSpan()), W, H, rx, ry, morphology.Dilate);
                            return pixels;
                        }

                        using Raster<RgbaF32> r = Wrap(pixels);
                        Operate(r, pixels, ops => _ = morphology.Dilate ? ops.Dilate(rx, ry) : ops.Erode(rx, ry));
                        return pixels;
                    }

                case SvgLighting lighting:
                    return Lighting(Copy(lighting.In, linear), lighting, linear);
                case SvgDisplacement displacement:
                    {
                        RgbaF32[] pixels = Copy(displacement.In, linear);
                        RgbaF32[] map = (RgbaF32[])Input(displacement.In2, linear).Pixels.Clone();
                        using Raster<RgbaF32> r = Wrap(pixels);
                        using Raster<RgbaF32> m = Wrap(map);
                        Operate(r, pixels, ops => ops.Displace(m, displacement.Scale * frame.Sx, displacement.Scale * frame.Sy, displacement.X, displacement.Y));
                        return pixels;
                    }

                case SvgTurbulence turbulence:
                    {
                        RgbaF32[] pixels = new RgbaF32[W * H];
                        if (turbulence.FrequencyX < 0 || turbulence.FrequencyY < 0)
                        {
                            return pixels;
                        }

                        // SVG's fractal noise of no octaves is the middle value everywhere, where NoisePaint draws nothing.
                        if (turbulence.Fractal && turbulence.Octaves <= 0)
                        {
                            pixels.AsSpan().Fill(new RgbaF32(0.5f, 0.5f, 0.5f, 0.5f));
                            return pixels;
                        }

                        Size? stitch = turbulence.Stitch ? new Size(Math.Max(1, (int)MathF.Round(primitive.Region.Width)), Math.Max(1, (int)MathF.Round(primitive.Region.Height))) : null;
                        NoisePaint noise = turbulence.Fractal
                            ? NoisePaint.Fractal(turbulence.FrequencyX, turbulence.FrequencyY, Math.Clamp(turbulence.Octaves, 0, NoisePaint.MaxOctaves), turbulence.Seed, stitch)
                            : NoisePaint.Turbulence(turbulence.FrequencyX, turbulence.FrequencyY, Math.Clamp(turbulence.Octaves, 0, NoisePaint.MaxOctaves), turbulence.Seed, stitch);
                        using Raster<RgbaF32> r = Wrap(pixels);
                        using RasterCanvas<RgbaF32> c = r.CreateCanvas();
                        c.Translate(-frame.X, -frame.Y);
                        c.Scale(frame.Sx, frame.Sy);
                        c.FillRect(primitive.Region, noise with { BlendMode = BlendMode.Source });
                        return pixels;
                    }

                case SvgTile tile:
                    {
                        Image input = Input(tile.In, linear);
                        Rect from = input.Region;
                        RgbaF32[] pixels = new RgbaF32[W * H];
                        if (from.Width <= 0 || from.Height <= 0)
                        {
                            return pixels;
                        }

                        for (int y = sub.Y; y < sub.Y + sub.Height; y++)
                        {
                            int sy = from.Y + Mod(y - from.Y, from.Height);
                            for (int x = sub.X; x < sub.X + sub.Width; x++)
                            {
                                pixels[(y * W) + x] = input.Pixels[(sy * W) + from.X + Mod(x - from.X, from.Width)];
                            }
                        }

                        return pixels;
                    }

                case SvgFeImage image:
                    {
                        RgbaF32[] pixels = new RgbaF32[W * H];
                        if (image.Content is SvgNode node)
                        {
                            using Raster<RgbaF32> r = Wrap(pixels);
                            using RasterCanvas<RgbaF32> c = r.CreateCanvas();
                            c.Translate(-frame.X, -frame.Y);
                            c.Scale(frame.Sx, frame.Sy);
                            SvgRenderer.Draw(c, node, options, depth + 1);
                        }

                        return linear ? Convert(pixels, toLinear: true) : pixels;
                    }

                default:
                    return new RgbaF32[W * H];
            }
        }

        private static int Mod(int a, int n) => ((a % n) + n) % n;

        /// <summary>A Gaussian blur with separate deviations in pixels, over transparency beyond the raster's edge.</summary>
        private RgbaF32[] Blur(RgbaF32[] pixels, float sigmaX, float sigmaY)
        {
            if (!(sigmaX > 0) && !(sigmaY > 0))
            {
                return pixels;
            }

            SvgGaussianBlur.Blur(pixels, W, H, Math.Max(0, sigmaX), Math.Max(0, sigmaY));
            return pixels;
        }

        /// <summary>Moves the pixels by whole pixels (rounded), transparent where nothing moves in.</summary>
        private RgbaF32[] Offset(RgbaF32[] pixels, float dx, float dy)
        {
            int ox = (int)MathF.Round(dx), oy = (int)MathF.Round(dy);
            if (ox == 0 && oy == 0)
            {
                return pixels;
            }

            RgbaF32[] result = new RgbaF32[W * H];
            for (int y = 0; y < H; y++)
            {
                int from = y - oy;
                if ((uint)from >= (uint)H)
                {
                    continue;
                }

                int x0 = Math.Max(0, ox), x1 = Math.Min(W, W + ox);
                if (x1 > x0)
                {
                    pixels.AsSpan((from * W) + x0 - ox, x1 - x0).CopyTo(result.AsSpan((y * W) + x0, x1 - x0));
                }
            }

            return result;
        }

        /// <summary>Draws <paramref name="top"/> onto <paramref name="destination"/> with a blend or compositing mode, in place.</summary>
        private RgbaF32[] Draw(RgbaF32[] destination, RgbaF32[] top, BlendMode mode)
        {
            using Raster<RgbaF32> d = Wrap(destination);
            using Raster<RgbaF32> s = Wrap(top);
            Operate(d, destination, ops => ops.DrawImage(s, new Point(0, 0), mode));
            return destination;
        }

        /// <summary>feConvolveMatrix: SVG's kernel is applied rotated half a turn, about the target pixel.</summary>
        private RgbaF32[] Convolve(RgbaF32[] pixels, SvgConvolve convolve) => SvgFilterKernels.Convolve(pixels, W, H, convolve);

        private RgbaF32[] Lighting(RgbaF32[] pixels, SvgLighting lighting, bool linear)
        {
            RgbaF32 color = linear ? ToLinear(lighting.Color) : lighting.Color;
            float scale = (frame.Sx + frame.Sy) / 2;
            SvgLight light = lighting.Light switch
            {
                SvgPointLight p => p with { Position = Position(p.Position, scale) },
                SvgSpotLight s => s with { Position = Position(s.Position, scale), PointsAt = Position(s.PointsAt, scale) },
                _ => lighting.Light,
            };
            return SvgFilterKernels.Light(pixels, W, H, lighting with { SurfaceScale = lighting.SurfaceScale }, light, color);
        }

        private Vector3 Position(Vector3 user, float scale)
        {
            Vector2 p = frame.Pixel(new Vector2(user.X, user.Y));
            return new Vector3(p.X, p.Y, user.Z * scale);
        }
    }

    private static RgbaF32 ToLinear(RgbaF32 c) => new(Linear(c.R), Linear(c.G), Linear(c.B), c.A);

    private static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float Encoded(float c) => c <= 0.0031308f ? c * 12.92f : (1.055f * MathF.Pow(c, 1 / 2.4f)) - 0.055f;

    /// <summary>Converts the color channels (straight alpha) between sRGB and linearRGB, into a new array.</summary>
    private static RgbaF32[] Convert(RgbaF32[] pixels, bool toLinear)
    {
        RgbaF32[] result = new RgbaF32[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            RgbaF32 p = pixels[i];
            result[i] = p.A <= 0 ? default : toLinear
                ? new RgbaF32(Linear(p.R), Linear(p.G), Linear(p.B), p.A)
                : new RgbaF32(Encoded(p.R), Encoded(p.G), Encoded(p.B), p.A);
        }

        return result;
    }
}
