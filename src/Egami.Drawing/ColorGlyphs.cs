using System.Numerics;

using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing;

/// <summary>
/// Draws color glyphs with ordinary canvas calls, so every backend gets them and vector ones stay vector: a COLR paint graph
/// becomes clips by glyph outlines, solid and gradient fills (2.6.3's linear, two-circle and sweep gradients mixing in encoded
/// sRGB), transforms and layers with blend modes; an sbix or CBDT image is decoded with Egami's own decoders and drawn scaled.
/// The whole glyph is one group whose opacity is the paint's alpha; the paint's color fills foreground entries.
/// </summary>
internal static class ColorGlyphDrawing
{
    // Bitmap glyphs shrink with a box filter, which averages the pixels each output pixel covers, and grow bilinearly.
    private static readonly SamplingOptions s_shrinkSampling = new() { Filter = ResampleFilter.Box };
    private static readonly SamplingOptions s_growSampling = new() { Filter = ResampleFilter.Bilinear };

    /// <summary>Gets whether a font draws a glyph in color.</summary>
    public static bool IsColor(Font font, Typeface face, ushort glyph)
        => font.ColorGlyphs && (face.ColorFormats & ~ColorGlyphFormats.Svg) != 0 && face.HasColorGlyph(glyph);

    /// <summary>Draws a blurred color glyph, or a shadow a file cannot hold, into an image, at no more than 1024 pixels a side, and the image onto the canvas.</summary>
    private static void DrawAsImage(Canvas canvas, Font font, Typeface face, ColorGlyph glyph, Vector2 origin, Paint paint, float sigma, Matrix3x2? glyphTransform)
    {
        // The picture being saved draws the image under its own transform. The blur's sigma is in device pixels, so it is divided
        // by that transform's scale here, and the image's resolution multiplied by it.
        float device = canvas is PictureRecorder recorder ? recorder.DeviceScale * MathF.Sqrt(MathF.Abs(canvas.Matrix.GetDeterminant())) : 1;
        if (!(device > 1e-6f && float.IsFinite(device)))
        {
            device = 1;
        }

        sigma /= device;

        // The image covers where the glyph lies in the text's coordinates: the box of its ink, or where that has no area, room for a
        // glyph that overhangs its em, slanted, turned and squeezed as Draw places it, and the blur around that.
        float size = font.Size, reach = 3 * sigma;
        RectF box = InkBox(font, face, glyph) ?? RectF.FromEdges(-0.5f * size, -1.5f * size, 2 * size, 0.75f * size);
        RectF area = Canvas.MapRect(box, Placed(font, origin, glyphTransform));
        if (area.IsEmpty)
        {
            return;
        }

        // A blurred glyph needs no more than two pixels a device pixel. A sharp shadow has to stay sharp however small the font is: a
        // picture may be drawn scaled up, so its image is no less than 256 pixels along its longer side. A glyph shrunk to under a
        // 256th of a unit gets no more for that: its scale would not stay a number.
        float longer = MathF.Max(area.Width, area.Height) + (2 * reach);
        float scale = MathF.Min(sigma > 0 ? 2 * device : MathF.Max(2 * MathF.Max(1, device), 256 / MathF.Max(longer, 1f / 256)), 1022 / longer);
        float edge = reach + (1 / scale);
        area = RectF.FromEdges(area.Left - edge, area.Top - edge, area.Right + edge, area.Bottom + edge);
        if (!area.IsFinite)
        {
            return;
        }

        // Not disposed: the recorded call holds it.
        Raster<PremulBgra8> image = Raster.Create<PremulBgra8>((int)MathF.Ceiling(area.Width * scale), (int)MathF.Ceiling(area.Height * scale));
        using (RasterCanvas<PremulBgra8> pixels = image.CreateCanvas())
        {
            pixels.Scale(scale, scale);
            pixels.Translate(-area.X, -area.Y);
            Draw(pixels, font, face, glyph, origin, paint with { Blur = sigma > 0 ? new MaskBlur(MathF.Min(sigma * scale, MaskBlur.MaxSigma)) : null, BlendMode = BlendMode.SourceOver }, glyphTransform);
        }

        canvas.DrawImage(image, new RectF(area.X, area.Y, image.Width / scale, image.Height / scale), paint: new SolidPaint(Rgba8.Black) { BlendMode = paint.BlendMode });
    }

    // The box of a glyph's ink about its origin, at the font's size and before it is placed; null where the ink has no bound.
    private static RectF? InkBox(Font font, Typeface face, ColorGlyph glyph)
    {
        float unit = font.Scale;
        return Ink(face, glyph) is GlyphExtents { IsEmpty: false } e
            ? RectF.FromEdges(e.XMin * unit, -e.YMax * unit, e.XMax * unit, -e.YMin * unit)
            : null;
    }

    // Takes a glyph from about its origin to where Draw puts it in the text's coordinates: slanted, then transformed, then moved.
    private static Matrix3x2 Placed(Font font, Vector2 origin, Matrix3x2? glyphTransform)
    {
        Matrix3x2 slant = (font.AppliedSynthesis & FontSynthesis.Italic) != 0 ? new Matrix3x2(1, 0, -Synthesis.Skew, 1, 0, 0) : Matrix3x2.Identity;
        return slant * (glyphTransform ?? Matrix3x2.Identity) * Matrix3x2.CreateTranslation(origin);
    }

    // The bounds of a glyph's layer: its ink and the reach of its blur. A layer blended with a mode that changes what lies under
    // its empty pixels keeps the whole clip, as does a glyph whose ink has no bound.
    private static RectF? LayerBounds(Canvas canvas, Font font, Typeface face, ColorGlyph glyph, Vector2 origin, BlendMode mode, float sigma, Matrix3x2? glyphTransform)
    {
        if (mode is BlendMode.Clear or BlendMode.Source or BlendMode.SourceIn or BlendMode.DestinationIn or BlendMode.SourceOut
            or BlendMode.DestinationAtop or BlendMode.Modulate
            || InkBox(font, face, glyph) is not RectF box)
        {
            return null;
        }

        // The reach is in device pixels. The least the transform stretches any direction turns it into local units.
        Matrix3x2 m = canvas.Matrix;
        float squares = (m.M11 * m.M11) + (m.M12 * m.M12) + (m.M21 * m.M21) + (m.M22 * m.M22);
        float area = MathF.Abs(m.GetDeterminant());
        float most = MathF.Sqrt((squares + MathF.Sqrt(MathF.Max(0, (squares * squares) - (4 * area * area)))) / 2);
        float reach = ((3 * sigma * canvas.MaskBlurScale) + 2) / (area / most);
        RectF placed = Canvas.MapRect(box, Placed(font, origin, glyphTransform));
        RectF bounds = RectF.FromEdges(placed.Left - reach, placed.Top - reach, placed.Right + reach, placed.Bottom + reach);
        return bounds.IsFinite ? bounds : null;
    }

    /// <summary>Draws a color glyph with its origin at a local point, at the font's size.</summary>
    public static void Draw(Canvas canvas, Font font, Typeface face, ColorGlyph glyph, Vector2 origin, Paint paint, Matrix3x2? glyphTransform = null)
    {
        (RgbaF32 foreground, Paint? foregroundPaint, float alpha) = Foreground(paint);
        if (alpha <= 0)
        {
            return;
        }

        // The text's local coordinates, in which a paint that is not one color is given.
        Matrix3x2 text = canvas.Matrix;
        // A blurred paint blurs the finished glyph, and a text shadow is its shape in the shadow's color.
        float sigma = paint.Blur is MaskBlur blur ? blur.Sigma : 0;
        bool silhouette = paint is SolidPaint { Silhouette: true };

        // A file holds no layer filter, so a picture being saved takes a blurred glyph as an image of it.
        if (sigma > 0 && canvas is PictureRecorder { ExpandText: true })
        {
            DrawAsImage(canvas, font, face, glyph, origin, paint, sigma, glyphTransform);
            return;
        }

        // A shadow is the glyph's shape in one color. A picture being saved takes the glyph with every fill in that color, which
        // stays vector and needs nothing special of the canvas it is played on. A canvas that keeps pixels recolors them in a
        // layer; another need not keep what that takes apart, so it shows the color through the shape as a mask.
        bool flat = silhouette && sigma == 0 && canvas is PictureRecorder { ExpandText: true };
        silhouette &= !flat;
        // Except where parts are added: Plus adds the color too, so that shape is recolored once it is finished, as an image.
        if (flat && glyph is PaintColorGlyph added && Adds(added.Paint))
        {
            DrawAsImage(canvas, font, face, glyph, origin, paint, sigma, glyphTransform);
            return;
        }

        if (silhouette && sigma == 0 && !canvas.DrawsAtOnce)
        {
            DrawThroughShape(canvas, font, face, glyph, origin, new SolidPaint(foreground), alpha, paint.BlendMode, glyphTransform);
            return;
        }

        Raster<Rgba8>? decoded = null;
        int count = canvas.Save();
        if (alpha < 1 || paint.BlendMode != BlendMode.SourceOver || sigma > 0 || silhouette)
        {
            canvas.SaveLayer(new LayerOptions
            {
                Opacity = alpha,
                BlendMode = paint.BlendMode,
                Filter = sigma > 0 ? new Canvas.ShadowBlur(sigma).Apply : null,
                Bounds = LayerBounds(canvas, font, face, glyph, origin, paint.BlendMode, sigma, glyphTransform),
            });
        }

        int layered = canvas.Save();

        Apply(canvas, Matrix3x2.CreateTranslation(origin));
        if (glyphTransform is Matrix3x2 transform)
        {
            Apply(canvas, transform);
        }

        if ((font.AppliedSynthesis & FontSynthesis.Italic) != 0)
        {
            // y down: x moves right by the skew times the height above the baseline.
            Apply(canvas, new Matrix3x2(1, 0, -Synthesis.Skew, 1, 0, 0));
        }

        float scale = font.Scale;
        switch (glyph)
        {
            case PaintColorGlyph paintGlyph:
                Apply(canvas, Matrix3x2.CreateScale(scale, -scale));
                if (paintGlyph.ClipBox is GlyphExtents box && !box.IsEmpty)
                {
                    canvas.ClipRect(RectF.FromEdges(box.XMin, box.YMin, box.XMax, box.YMax));
                }

                paintGlyph.Paint.Accept(new Visitor(canvas, face, foreground, foregroundPaint, text, flat));
                break;
            case BitmapColorGlyph bitmap:
                if (Decode(bitmap) is Raster<Rgba8> image)
                {
                    if (flat)
                    {
                        Raster<Rgba8> shadow = Filled(image, foreground);
                        image.Dispose();
                        image = shadow;
                    }

                    GlyphExtents b = bitmap.Bounds;
                    var target = RectF.FromEdges(b.XMin * scale, -b.YMax * scale, b.XMax * scale, -b.YMin * scale);
                    // Shrunk or grown as it lands on the canvas, its transform included.
                    Matrix3x2 m = canvas.Matrix;
                    float across = target.Width * MathF.Sqrt((m.M11 * m.M11) + (m.M12 * m.M12));
                    canvas.DrawImage(image, target, across < image.Width ? s_shrinkSampling : s_growSampling);
                    decoded = image;
                }

                break;
        }

        if (silhouette)
        {
            canvas.RestoreToCount(layered);
            canvas.DrawPaint(new SolidPaint(foreground) { BlendMode = BlendMode.SourceIn });
        }

        canvas.RestoreToCount(count);

        if (!canvas.MayKeepImages)
        {
            decoded?.Dispose();
        }
    }

    // Where a glyph's ink lies, in font units with y up, or null where nothing tells: what a paint graph reaches within its clip
    // box, which may be far larger than the ink, or without an area, and then does not clip. Each layer is measured by the outline
    // that is drawn, whatever box the font gives it.
    private static GlyphExtents? Ink(Typeface face, ColorGlyph glyph)
    {
        if (glyph is not PaintColorGlyph paint)
        {
            return Bounds(face, glyph);
        }

        var reached = new BoundsVisitor(face, outlines: true);
        paint.Paint.Accept(reached);
        GlyphExtents box = reached.Box;
        if (paint.ClipBox is not GlyphExtents { IsEmpty: false } clip)
        {
            return reached.Unbounded ? null : box;
        }

        return reached.Unbounded ? clip : new GlyphExtents(
            MathF.Max(box.XMin, clip.XMin), MathF.Max(box.YMin, clip.YMin), MathF.Min(box.XMax, clip.XMax), MathF.Min(box.YMax, clip.YMax));
    }

    // Whether a paint graph composites with Plus anywhere.
    private static bool Adds(ColorPaint paint) => paint switch
    {
        ColorCompositePaint composite => composite.Mode == BlendMode.Plus || Adds(composite.Source) || Adds(composite.Backdrop),
        ColorLayersPaint layers => layers.Layers.Any(Adds),
        ColorGlyphPaint glyph => Adds(glyph.Paint),
        ColorGlyphReferencePaint reference => Adds(reference.Paint),
        ColorTransformPaint transform => Adds(transform.Paint),
        _ => false,
    };

    // The color wherever a decoded glyph has pixels, with its alpha. In a raster of its own: the glyph's image can name a color
    // space, which the shadow's color is not in.
    private static Raster<Rgba8> Filled(Raster<Rgba8> image, RgbaF32 color)
    {
        byte r = Byte(color.R), g = Byte(color.G), b = Byte(color.B);
        Raster<Rgba8> filled = Raster.Create<Rgba8>(image.Width, image.Height);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgba8> from = image.Row(y), to = filled.Row(y);
            for (int x = 0; x < from.Length; x++)
            {
                to[x] = new Rgba8(r, g, b, from[x].A);
            }
        }

        return filled;

        static byte Byte(float c) => (byte)MathF.Round(Math.Clamp(c, 0, 1) * 255);
    }

    // A method of its own, so that only a shadow drawn this way pays for what the mask's drawing captures.
    private static void DrawThroughShape(Canvas canvas, Font font, Typeface face, ColorGlyph glyph, Vector2 origin, SolidPaint solid, float opacity, BlendMode blend, Matrix3x2? glyphTransform)
    {
        SoftMask shape = new(c => Draw(c, font, face, glyph, origin, solid, glyphTransform), SoftMaskKind.Alpha);
        int count = canvas.SaveLayer(new LayerOptions { Opacity = opacity, BlendMode = blend, Mask = shape });
        canvas.DrawPaint(solid);
        canvas.RestoreToCount(count);
    }

    // As Concat, but a product that leaves the float range draws nothing instead of throwing: a paint graph multiplies its
    // transforms together without limit.
    private static void Apply(Canvas canvas, Matrix3x2 matrix) => canvas.SetMatrix(Canvas.Compose(matrix, canvas.Matrix));

    /// <summary>The box a color glyph can paint, in font units with y up, or <see langword="null"/> when it is unbounded.</summary>
    public static GlyphExtents? Bounds(Typeface face, ColorGlyph glyph)
    {
        switch (glyph)
        {
            case BitmapColorGlyph bitmap:
                return bitmap.Bounds;
            case PaintColorGlyph paint:
                if (paint.ClipBox is GlyphExtents box)
                {
                    return box;
                }

                var bounds = new BoundsVisitor(face);
                paint.Paint.Accept(bounds);
                return bounds.Unbounded ? null : bounds.Box;
            default:
                return null;
        }
    }

    /// <summary>Decodes a bitmap glyph's image, or returns <see langword="null"/> when it cannot be read.</summary>
    public static Raster<Rgba8>? Decode(BitmapColorGlyph bitmap)
    {
        try
        {
            if (bitmap.Encoding == BitmapGlyphEncoding.PremultipliedBgra)
            {
                // Premultiplied BGRA rows; straighten them into RGBA.
                var pixels = new Rgba8[bitmap.PixelWidth * bitmap.PixelHeight];
                ReadOnlySpan<byte> data = bitmap.Data.Span;
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte b = data[i * 4], g = data[(i * 4) + 1], r = data[(i * 4) + 2], a = data[(i * 4) + 3];
                    pixels[i] = a == 0 ? default : new Rgba8(Straight(r, a), Straight(g, a), Straight(b, a), a);
                }

                return Raster.Wrap<Rgba8>(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
            }

            return Raster.Load<Rgba8>(bitmap.Data);
        }
        catch (EgamiException)
        {
            return null;
        }

        static byte Straight(byte c, byte a) => (byte)Math.Min(255, ((c * 255) + (a / 2)) / a);
    }

    // The foreground: a solid paint's color, opaque, with its alpha left for the group; another paint fills foreground entries itself.
    private static (RgbaF32 Color, Paint? Paint, float Alpha) Foreground(Paint paint)
    {
        if (paint is SolidPaint solid)
        {
            RgbaF32 c = solid.Color;
            return (c with { A = 1 }, null, Math.Clamp(c.A * solid.Opacity, 0, 1));
        }

        return (new RgbaF32(0, 0, 0, 1), paint with { Opacity = 1, BlendMode = BlendMode.SourceOver, Blur = null }, Math.Clamp(paint.Opacity, 0, 1));
    }

    private static Path GlyphPath(Typeface face, ushort glyph)
    {
        var builder = new PathBuilder();
        face.GetGlyphOutline(glyph, new UnitSink(builder));
        return builder.ToPath();
    }

    private static TileMode Tile(ColorExtend extend) => extend switch
    {
        ColorExtend.Repeat => TileMode.Repeat,
        ColorExtend.Reflect => TileMode.Mirror,
        _ => TileMode.Clamp,
    };

    /// <summary>A color line's stops brought into 0 to 1, with the fraction of the original line they span.</summary>
    private static (GradientStop[] Stops, float Start, float End) Normalize(ColorLine line, RgbaF32 foreground, bool flat)
    {
        if (line.Stops.Count == 0)
        {
            return ([new GradientStop(0, default(RgbaF32))], 0, 1);
        }

        // The extend mode applies outside the stops' own range, so a repeat's period is first stop to last, wherever they lie.
        float min = line.Stops[0].Offset, max = line.Stops[^1].Offset;
        if (max - min < 1e-6f)
        {
            max = min + 1e-6f;
        }

        var stops = new GradientStop[line.Stops.Count];
        for (int i = 0; i < stops.Length; i++)
        {
            ColorStop stop = line.Stops[i];
            float t = Math.Clamp((stop.Offset - min) / (max - min), 0, 1);
            stops[i] = new GradientStop(t, Resolve(stop.Color, foreground, flat));
        }

        return (stops, min, max);
    }

    // The color a fill or a stop takes: in a flat shadow the foreground, the shadow's color, as strong as the glyph's own.
    private static RgbaF32 Resolve(GlyphColor value, RgbaF32 foreground, bool flat)
    {
        RgbaF32 color = Clamp(value.Resolve(foreground));
        return flat ? foreground with { A = color.A } : color;
    }

    private static RgbaF32 Clamp(RgbaF32 c) => new(Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1), Math.Clamp(c.A, 0, 1));

    // A circle of negative radius is not painted. A padded color line is cut where the radius passes zero; a repeating one is
    // moved by whole periods to where the radius is positive. False when nothing is left to draw.
    private static bool KeepPositiveRadii(ColorExtend extend, ref GradientStop[] stops, ref Vector2 c0, ref float r0, ref Vector2 c1, ref float r1)
    {
        double dr = (double)r1 - r0;
        if (dr == 0)
        {
            return false;
        }

        double zero = -r0 / dr, from, to;
        if (extend == ColorExtend.Pad)
        {
            (from, to) = dr > 0 ? (zero, zero < 1 ? 1 : zero + 1) : (zero > 0 ? 0 : zero - 1, zero);
            stops = Cut(stops, extend, from, to)!;
        }
        else
        {
            double period = extend == ColorExtend.Reflect ? 2 : 1;
            from = dr > 0 ? Math.Ceiling(zero / period) * period : Math.Floor((zero - 1) / period) * period;
            to = from + 1;
        }

        // So far off that the circles' coordinates would lose their meaning.
        if (!(Math.Abs(from) <= 1e6 && Math.Abs(to) <= 1e6))
        {
            return false;
        }

        Vector2 start = c0, move = c1 - c0;
        double radius = r0;
        (c0, c1) = (start + (move * (float)from), start + (move * (float)to));
        (r0, r1) = ((float)Math.Max(0, radius + (dr * from)), (float)Math.Max(0, radius + (dr * to)));
        return float.IsFinite(c0.LengthSquared()) && float.IsFinite(c1.LengthSquared()) && float.IsFinite(r0) && float.IsFinite(r1);
    }

    /// <summary>The most stops a color line is written out to.</summary>
    private const int MaxCutStops = 4096;

    /// <summary>
    /// The colors of a line of stops from 0 to 1, extended as <paramref name="extend"/> says, between two positions on it, as stops
    /// from 0 to 1; <see langword="null"/> when they would be more than <see cref="MaxCutStops"/>.
    /// </summary>
    private static GradientStop[]? Cut(GradientStop[] stops, ColorExtend extend, double from, double to)
    {
        double first = 0, last = 0;
        if (extend != ColorExtend.Pad)
        {
            (first, last) = (Math.Floor(from), Math.Floor(to));
            if (!((last - first + 1) * stops.Length <= MaxCutStops))
            {
                return null;
            }
        }

        var line = new List<(double At, RgbaF32 Color)>();
        for (int k = 0; k <= (int)(last - first); k++)
        {
            double period = first + k;
            bool back = extend == ColorExtend.Reflect && period % 2 != 0;
            for (int i = 0; i < stops.Length; i++)
            {
                GradientStop stop = stops[back ? stops.Length - 1 - i : i];
                double at = period + (back ? 1 - stop.Offset : stop.Offset);
                line.Add((line.Count > 0 ? Math.Max(at, line[^1].At) : at, stop.Color));
            }
        }

        // At a hard edge the range starts with the later color and ends with the earlier one.
        int after = line.FindLastIndex(s => s.At <= from), before = line.FindIndex(s => s.At >= to);
        List<GradientStop> cut = [new(0, after < 0 ? line[0].Color : after == line.Count - 1 ? line[^1].Color : Between(line[after], line[after + 1], from))];
        foreach ((double at, RgbaF32 color) in line)
        {
            if (at > from && at < to)
            {
                cut.Add(new GradientStop((float)((at - from) / (to - from)), color));
            }
        }

        cut.Add(new(1, before < 0 ? line[^1].Color : before == 0 ? line[0].Color : Between(line[before - 1], line[before], to)));
        return [.. cut];

        // Premultiplied, as the gradient mixes them.
        static RgbaF32 Between((double At, RgbaF32 Color) a, (double At, RgbaF32 Color) b, double at)
        {
            float u = (float)((at - a.At) / (b.At - a.At)), alpha = a.Color.A + ((b.Color.A - a.Color.A) * u);
            if (!(alpha > 0))
            {
                return default;
            }

            float wa = a.Color.A * (1 - u) / alpha, wb = b.Color.A * u / alpha;
            return new RgbaF32((a.Color.R * wa) + (b.Color.R * wb), (a.Color.G * wa) + (b.Color.G * wb), (a.Color.B * wa) + (b.Color.B * wb), alpha);
        }
    }

    /// <summary>Walks a paint graph, drawing each node with canvas calls in font units, y up.</summary>
    private sealed class Visitor(Canvas canvas, Typeface face, RgbaF32 foreground, Paint? foregroundPaint, Matrix3x2 text, bool flat) : IColorPaintVisitor
    {
        public void VisitLayers(ColorLayersPaint paint)
        {
            foreach (ColorPaint layer in paint.Layers)
            {
                layer.Accept(this);
            }
        }

        public void VisitSolid(ColorSolidPaint paint)
        {
            if (paint.Color.IsForeground && foregroundPaint is not null)
            {
                // The paint keeps its place on the canvas; only the clip follows the paint graph.
                int count = canvas.Save();
                canvas.SetMatrix(text);
                canvas.DrawPaint(foregroundPaint with { Opacity = Math.Clamp(paint.Color.Color.A, 0, 1) });
                canvas.RestoreToCount(count);
                return;
            }

            canvas.DrawPaint(new SolidPaint(Resolve(paint.Color, foreground, flat)));
        }

        public void VisitLinearGradient(ColorLinearGradientPaint paint)
        {
            // The color line runs from P0 to P1 projected onto the normal of P0–P2, so lines of equal color run parallel to P0–P2.
            Vector2 p0 = paint.P0, p1 = paint.P1;
            Vector2 d = paint.P2 - p0, e = p1 - p0;

            // OpenType: with P1 or P2 at P0, or the two parallel, the gradient is ill-formed and not rendered.
            double cross = ((double)e.X * d.Y) - ((double)e.Y * d.X);
            if (!(Math.Abs(cross) > 1e-6 * e.Length() * d.Length()))
            {
                return;
            }

            Vector2 n = Vector2.Normalize(new Vector2(-d.Y, d.X));
            p1 = p0 + (n * Vector2.Dot(e, n));

            (GradientStop[] stops, float start, float end) = Normalize(paint.Line, foreground, flat);
            Vector2 a = Vector2.Lerp(p0, p1, start), b = Vector2.Lerp(p0, p1, end);
            if (a == b)
            {
                return;
            }

            canvas.DrawPaint(new LinearGradient(a, b, stops) { Tile = Tile(paint.Line.Extend) });
        }

        public void VisitRadialGradient(ColorRadialGradientPaint paint)
        {
            (GradientStop[] stops, float start, float end) = Normalize(paint.Line, foreground, flat);
            Vector2 c0 = Vector2.Lerp(paint.Center0, paint.Center1, start), c1 = Vector2.Lerp(paint.Center0, paint.Center1, end);
            float r0 = paint.Radius0 + ((paint.Radius1 - paint.Radius0) * start), r1 = paint.Radius0 + ((paint.Radius1 - paint.Radius0) * end);
            if ((r0 < 0 || r1 < 0) && !KeepPositiveRadii(paint.Line.Extend, ref stops, ref c0, ref r0, ref c1, ref r1))
            {
                return;
            }

            canvas.DrawPaint(new ConicalGradient(c0, Math.Max(0, r0), c1, Math.Max(0, r1), stops) { Tile = Tile(paint.Line.Extend) });
        }

        public void VisitSweepGradient(ColorSweepGradientPaint paint)
        {
            (GradientStop[] stops, float start, float end) = Normalize(paint.Line, foreground, flat);
            float a0 = paint.StartAngle + ((paint.EndAngle - paint.StartAngle) * start), a1 = paint.StartAngle + ((paint.EndAngle - paint.StartAngle) * end);
            if (a1 == a0)
            {
                return;
            }

            if (a1 < a0)
            {
                // Going clockwise: the same sweep counter-clockwise with the stops reversed.
                (a0, a1) = (a1, a0);
                stops = [.. stops.Reverse().Select(s => new GradientStop(1 - s.Offset, s.Color))];
            }

            // COLR samples a sweep from 0 up to 360 degrees only, where a SweepGradient's range may reach around: a line that
            // passes either end is written out over the one turn.
            if ((a0 < 0 || a1 > 360) && Cut(stops, paint.Line.Extend, -a0 / ((double)a1 - a0), (360.0 - a0) / ((double)a1 - a0)) is { } turn)
            {
                canvas.DrawPaint(new SweepGradient(paint.Center, 0, 360, turn));
                return;
            }

            canvas.DrawPaint(new SweepGradient(paint.Center, a0, a1, stops) { Tile = Tile(paint.Line.Extend) });
        }

        public void VisitGlyph(ColorGlyphPaint paint)
        {
            Path outline = GlyphPath(face, paint.Glyph);
            if (outline.IsEmpty)
            {
                return;
            }

            int count = canvas.Save();
            canvas.ClipPath(outline);
            paint.Paint.Accept(this);
            canvas.RestoreToCount(count);
        }

        public void VisitColorGlyph(ColorGlyphReferencePaint paint) => paint.Paint.Accept(this);

        public void VisitTransform(ColorTransformPaint paint)
        {
            int count = canvas.Save();
            Apply(canvas, paint.Matrix);
            paint.Paint.Accept(this);
            canvas.RestoreToCount(count);
        }

        public void VisitComposite(ColorCompositePaint paint)
        {
            int count = canvas.SaveLayer();
            paint.Backdrop.Accept(this);
            canvas.SaveLayer(new LayerOptions { BlendMode = flat ? Coverage(paint.Mode) : paint.Mode });
            paint.Source.Accept(this);
            canvas.RestoreToCount(count);
        }

        // With one color everywhere only the alpha a mode gives matters; the modes that mix colors would change the color. A
        // graph with Plus does not come here.
        private static BlendMode Coverage(BlendMode mode) => mode switch
        {
            BlendMode.Modulate => BlendMode.DestinationIn,
            >= BlendMode.Plus => BlendMode.SourceOver,
            _ => mode,
        };
    }

    /// <summary>The box a paint graph can paint: the union of its glyph clips, transformed; unbounded when a fill has no clip.</summary>
    private sealed class BoundsVisitor(Typeface face, bool outlines = false) : IColorPaintVisitor
    {
        private Matrix3x2 _matrix = Matrix3x2.Identity;
        private bool _clipped;

        public GlyphExtents Box { get; private set; } = GlyphExtents.Empty;

        public bool Unbounded { get; private set; }

        public void VisitLayers(ColorLayersPaint paint)
        {
            foreach (ColorPaint layer in paint.Layers)
            {
                layer.Accept(this);
            }
        }

        public void VisitSolid(ColorSolidPaint paint) => Fill();

        public void VisitLinearGradient(ColorLinearGradientPaint paint) => Fill();

        public void VisitRadialGradient(ColorRadialGradientPaint paint) => Fill();

        public void VisitSweepGradient(ColorSweepGradientPaint paint) => Fill();

        public void VisitGlyph(ColorGlyphPaint paint)
        {
            GlyphExtents e = outlines ? OutlineExtents(paint.Glyph) : face.GetGlyphExtents(paint.Glyph);
            if (e.IsEmpty)
            {
                return;
            }

            Vector2 a = Vector2.Transform(new Vector2(e.XMin, e.YMin), _matrix), b = Vector2.Transform(new Vector2(e.XMax, e.YMin), _matrix);
            Vector2 c = Vector2.Transform(new Vector2(e.XMin, e.YMax), _matrix), d = Vector2.Transform(new Vector2(e.XMax, e.YMax), _matrix);
            Vector2 min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
            if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(max.X) || !float.IsFinite(max.Y))
            {
                Unbounded = true;
                return;
            }

            var box = new GlyphExtents(min.X, min.Y, max.X, max.Y);
            Box = Box.IsEmpty ? box : new GlyphExtents(MathF.Min(Box.XMin, box.XMin), MathF.Min(Box.YMin, box.YMin), MathF.Max(Box.XMax, box.XMax), MathF.Max(Box.YMax, box.YMax));

            // The fill inside the clip is bounded by it, whatever it is.
            bool clipped = _clipped;
            _clipped = true;
            paint.Paint.Accept(this);
            _clipped = clipped;
        }

        public void VisitColorGlyph(ColorGlyphReferencePaint paint) => paint.Paint.Accept(this);

        public void VisitTransform(ColorTransformPaint paint)
        {
            Matrix3x2 saved = _matrix;
            _matrix = paint.Matrix * _matrix;
            paint.Paint.Accept(this);
            _matrix = saved;
        }

        public void VisitComposite(ColorCompositePaint paint)
        {
            paint.Backdrop.Accept(this);
            paint.Source.Accept(this);
        }

        private GlyphExtents OutlineExtents(ushort glyph)
        {
            Path outline = GlyphPath(face, glyph);
            RectF b = outline.Bounds;
            return outline.IsEmpty ? GlyphExtents.Empty : new GlyphExtents(b.Left, b.Top, b.Right, b.Bottom);
        }

        private void Fill()
        {
            if (!_clipped)
            {
                Unbounded = true;
            }
        }
    }

    /// <summary>Font units, y up, as they are: the canvas's transform does the scaling.</summary>
    private sealed class UnitSink(PathBuilder builder) : IGlyphOutlineSink
    {
        public void MoveTo(float x, float y) => builder.MoveTo(x, y);

        public void LineTo(float x, float y) => builder.LineTo(x, y);

        public void QuadTo(float cx, float cy, float x, float y) => builder.QuadTo(cx, cy, x, y);

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => builder.CubicTo(c1x, c1y, c2x, c2y, x, y);

        public void Close() => builder.Close();
    }
}
