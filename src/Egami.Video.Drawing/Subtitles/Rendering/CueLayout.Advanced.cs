using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// A run of glyphs (and drawings) of an ASS event that libass draws as one bitmap: the same colors, borders, shadow, blur and
/// karaoke syllable. Its shapes are in frame pixels, already turned and sheared; the outline shapes are the fill widened by the
/// border.
/// </summary>
internal sealed class CueGroup
{
    public List<Path> Fill { get; } = [];

    public List<Path> Outline { get; } = [];

    public Rgba8 C1 { get; init; }

    public Rgba8 C2 { get; init; }

    public Rgba8 C3 { get; init; }

    public Rgba8 C4 { get; init; }

    public float ShadowX { get; init; }

    public float ShadowY { get; init; }

    /// <summary>The Gaussian blur's standard deviation in pixels (<c>\blur</c>) and the edge blur's passes (<c>\be</c>).</summary>
    public float Blur { get; init; }

    public int EdgeBlur { get; init; }

    public bool HasBorder { get; init; }

    /// <summary>Whether the outline is hidden: a <c>\ko</c> syllable not sung yet.</summary>
    public bool HideOutline { get; init; }

    /// <summary>Where a <c>\kf</c> sweep has got to: left of it the fill is <see cref="C1"/>, right of it <see cref="C2"/>.</summary>
    public float Split { get; set; } = float.PositiveInfinity;

    public bool Sweeps { get; init; }

    public double Done { get; init; } = 1;

    public RectF FillBounds { get; set; }
}

internal sealed partial class CueLayout
{
    /// <summary>The distance libass's 3D rotations are seen from, in frame pixels whatever the frame's size (20000 in 26.6 fixed point).</summary>
    private const double PerspectiveDistance = 312.5;

    /// <summary>The drawings of a cue's text, by the index of their object replacement character.</summary>
    private sealed class Content(Placeholder[] holders, List<int> indices, float[]? tall = null)
    {
        /// <summary>How much taller than laid out the character at an index is drawn: its span's vertical scale against its horizontal one.</summary>
        public float TallAt(int index) => tall is not null && index >= 0 && index < tall.Length ? tall[index] : 1;

        /// <summary>The placeholders of the characters in [start, end), or <see langword="null"/> for none.</summary>
        public List<Placeholder>? Slice(int start, int end)
        {
            List<Placeholder>? result = null;
            for (int i = 0; i < indices.Count; i++)
            {
                if (indices[i] >= start && indices[i] < end)
                {
                    (result ??= []).Add(holders[i]);
                }
            }

            return result;
        }
    }

    private sealed record AdvancedInput(
        SubtitleCue Cue, SubtitleStyle Style, AssLook[] Looks, AssEvent? Event, List<int> SpanAt, List<(int Index, Path Path, RectF Box, int Span)> Drawings,
        List<(Line Line, Vector2 Origin)> Placed, List<RectF> LineBoxes, RectF Bounds, float Sx, float Sy, bool Box, float Border, float BorderX, float Shadow,
        float ShadowX, RectF Block, int CollisionBorderX, int CollisionBorderY, int Row, int Column, double ScaleX, double ScaleY, float Stretch, int Width, int Height);

    private readonly record struct GroupKey(double BorderX, double BorderY, double ShadowX, double ShadowY, Rgba8 C1, Rgba8 C2, Rgba8 C3, Rgba8 C4,
        double Blur, double EdgeBlur, char Karaoke, int Syllable, double Done);

    private static AssLook? FirstLook(IReadOnlyList<SubtitleSpan> spans, AssLook[] looks)
    {
        for (int s = 0; s < spans.Count && s < looks.Length; s++)
        {
            if (spans[s].Text.Length > 0)
            {
                return looks[s];
            }
        }

        return looks.Length > 0 ? looks[0] : null;
    }

    /// <summary>
    /// An ASS drawing in frame pixels at the look's drawing scale and ScaleX and ScaleY, and its box: the drawing is placed with its
    /// box's top-left corner where its coordinates' origin is, so a drawing whose points start away from 0 keeps that gap.
    /// </summary>
    private static (Path Path, RectF Box)? DrawingOf(string commands, AssLook look, double scaleX, double scaleY)
    {
        double unit = 1.0 / (1 << (Math.Max(1, look.Drawing) - 1));
        float kx = (float)(unit * scaleX * look.ScaleX / 100), ky = (float)(unit * scaleY * look.ScaleY / 100);
        if (AssDrawing.Parse(commands, kx, ky, out RectF bounds) is not Path path || path.IsEmpty)
        {
            return null;
        }

        // libass sizes a drawing by the points its commands name.
        if (!(bounds.Width >= 0) || !(bounds.Height >= 0))
        {
            return null;
        }

        return (path, new RectF(bounds.X, bounds.Y, Math.Max(bounds.Width, 1e-3f), Math.Max(bounds.Height, 1e-3f)));
    }

    /// <summary>Builds the groups of an event with full ASS: per glyph its look's colors, border, shadow, blur, karaoke and 3D transform.</summary>
    private LaidCue? Advanced(AdvancedInput input)
    {
        bool scaled = _script.ScaledBorderAndShadow && !_script.Css;
        double borderScaleY = _script.ScaledBorderAndShadow ? input.ScaleY : 1;
        double borderScaleX = scaled ? input.ScaleX : _script.ScaledBorderAndShadow ? input.ScaleY : 1;
        float sx = input.Sx, sy = input.Sy;

        // The rotation origin: \org, else the text's base point by its alignment.
        Vector2 center = input.Event?.Origin is Vector2 org
            ? new Vector2((float)(org.X * input.ScaleX), (float)(org.Y * input.ScaleY))
            : new Vector2(
                input.Column switch { 0 => input.Block.X, 2 => input.Block.Right, _ => input.Block.X + (input.Block.Width / 2) },
                input.Row switch { 0 => input.Block.Bottom, 2 => input.Block.Y, _ => input.Block.Y + (input.Block.Height / 2) });
        double distance = PerspectiveDistance;

        var groups = new List<CueGroup>();
        var byKey = new Dictionary<GroupKey, CueGroup>();
        GroupKey? lastKey = null;
        CueGroup? current = null;

        CueGroup GroupOf(AssLook look)
        {
            var key = new GroupKey(look.BorderX, look.BorderY, look.ShadowX, look.ShadowY, look.C1, look.C2, look.C3, look.C4, look.Blur, look.EdgeBlur,
                look.Karaoke, look.Syllable, look.KaraokeDone);
            if (current is not null && lastKey == key)
            {
                return current;
            }

            bool sung = look.KaraokeDone >= 1;
            current = new CueGroup
            {
                C1 = look.Karaoke is 'k' or 'o' && !sung ? look.C2 : look.C1,
                C2 = look.C2,
                C3 = look.C3,
                C4 = look.C4,
                ShadowX = (float)(look.ShadowX * borderScaleX),
                ShadowY = (float)(look.ShadowY * borderScaleY),
                Blur = (float)(Math.Min(look.Blur, 100) * borderScaleY / Math.Sqrt(2 * Math.Log(2))),
                EdgeBlur = (int)Math.Round(Math.Min(look.EdgeBlur, 127)),
                HasBorder = look.BorderX > 0 || look.BorderY > 0,
                HideOutline = look.Karaoke == 'o' && !sung,
                Sweeps = look.Karaoke == 'f' && look.KaraokeDone < 1,
                Done = look.KaraokeDone,
            };
            groups.Add(current);
            byKey[key] = current;
            lastKey = key;
            return current;
        }

        void Add(CueGroup group, AssLook look, Path path, Vector2 pen, float ascent, float lineLeft)
        {
            // The border widens the glyph before it is turned, so it is seen in perspective too.
            float border = (float)(look.BorderY * borderScaleY), borderX = (float)(look.BorderX * borderScaleX);
            Path? widened = null;
            if (border > 0 || borderX > 0)
            {
                widened = Widen(path, border, borderX);
            }

            if (look.IsTransformed)
            {
                var shadow = new Vector2((float)(look.ShadowX * borderScaleX), (float)(look.ShadowY * borderScaleY));
                Homography h = GlyphTransform(look, pen, ascent, lineLeft, center, shadow, distance);
                path = Project(path, h);
                widened = widened is null ? null : Project(widened, h);
            }

            if (path.IsEmpty)
            {
                return;
            }

            group.Fill.Add(path);
            group.FillBounds = group.Fill.Count == 1 ? path.Bounds : Union(group.FillBounds, path.Bounds);
            if (widened is not null && !widened.IsEmpty)
            {
                group.Outline.Add(path);
                group.Outline.Add(widened);
            }
        }

        Matrix3x2 Place(Vector2 origin) => Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(origin);
        var boxes = new PathBuilder();
        AssLook first = FirstLook(input.Cue.Spans, input.Looks) ?? input.Looks[0];
        foreach ((Line line, Vector2 origin) in input.Placed)
        {
            TextLayout layout = line.Layout!;
            TextLine firstLine = layout.Lines[0];
            var at = new Vector2(-firstLine.Left, -firstLine.Baseline);
            Matrix3x2 matrix = Place(origin);
            float ascent = line.Ascent * sy;
            foreach (TextLine textLine in layout.Lines)
            {
                foreach (LayoutRun run in textLine.Runs)
                {
                    if (run.Kind == LayoutRunKind.Placeholder)
                    {
                        int index = line.Start + run.Start;
                        foreach ((int Index, Path Path, RectF Box, int Span) d in input.Drawings)
                        {
                            if (d.Index != index)
                            {
                                continue;
                            }

                            Vector2 pen = Vector2.Transform(new Vector2(run.X, textLine.Baseline) + at, matrix);
                            AssLook look = input.Looks[d.Span];
                            float baseline = (float)(look.DrawingBaseline * input.ScaleY * look.ScaleY / 100);
                            Path placed = d.Path.Transform(Matrix3x2.CreateTranslation(pen.X, pen.Y - d.Box.Height + baseline));
                            Add(GroupOf(look), look, placed, pen, ascent, origin.X);
                        }

                        continue;
                    }

                    if (run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
                    {
                        continue;
                    }

                    ReadOnlySpan<int> clusters = glyphs.Clusters;
                    ReadOnlySpan<Vector2> positions = glyphs.Positions;
                    (Font font, Vector2 shift) = LibassBold(glyphs.Font);
                    float reslant = Reslant(glyphs.Font);
                    float baselineY = at.Y + textLine.Baseline;
                    for (int g = 0; g < glyphs.Count; g++)
                    {
                        int cluster = clusters.Length > g ? clusters[g] : 0;
                        int charIndex = Math.Clamp(line.Start + cluster, 0, input.SpanAt.Count - 1);
                        AssLook look = input.Looks[input.SpanAt[charIndex]];
                        Path path = !glyphs.Transforms.IsEmpty
                            ? GlyphRun.Create(glyphs.Font, glyphs.Glyphs.Slice(g, 1), positions.Slice(g, 1)).ToPath(at)
                            : shift != Vector2.Zero
                            ? BoldGlyph(font, glyphs.Glyphs[g]).Transform(Matrix3x2.CreateTranslation(at + shift + positions[g]))
                            : GlyphRun.Create(font, glyphs.Glyphs.Slice(g, 1), positions.Slice(g, 1)).ToPath(at);
                        if (path.IsEmpty)
                        {
                            continue;
                        }

                        if (reslant != 0)
                        {
                            path = path.Transform(new Matrix3x2(1, 0, -reslant, 1, reslant * baselineY, 0));
                        }

                        // A span scaled otherwise than the first was laid out at its width's size; stretch its height to its own.
                        double tall = look.ScaleX > 0 && first.ScaleY > 0 ? (look.ScaleY / first.ScaleY) / (look.ScaleX / first.ScaleX) : 1;
                        if (Math.Abs(tall - 1) > 1e-6 && double.IsFinite(tall))
                        {
                            path = path.Transform(Matrix3x2.CreateScale(1, (float)tall, new Vector2(0, baselineY)));
                        }

                        path = path.Transform(matrix);
                        Vector2 pen = Vector2.Transform(positions[g] + at, matrix);
                        Add(GroupOf(look), look, path, pen, ascent, origin.X);
                    }
                }
            }

            foreach (DecorationShape decoration in layout.Decorations)
            {
                // A decoration goes with the span of the first run of its style on its line.
                AssLook? look = null;
                Vector2 pen = origin;
                foreach (LayoutRun run in layout.Lines[decoration.LineIndex].Runs)
                {
                    if (run.StyleIndex == decoration.StyleIndex)
                    {
                        int charIndex = Math.Clamp(line.Start + run.Start, 0, input.SpanAt.Count - 1);
                        look = input.Looks[input.SpanAt[charIndex]];
                        pen = Vector2.Transform(new Vector2(run.X, layout.Lines[decoration.LineIndex].Baseline) + at, matrix);
                        break;
                    }
                }

                if (look is null)
                {
                    continue;
                }

                float spacing = layout.Paragraph.GetStyle(decoration.StyleIndex).LetterSpacing ?? 0;
                (float lineTop, float thickness) = DecorationLine(layout, decoration);
                var pieces = new PathBuilder();
                foreach (DecorationSegment segment in decoration.Segments)
                {
                    if (spacing != 0)
                    {
                        Spaced(pieces, layout.Lines[decoration.LineIndex], decoration.StyleIndex, segment, spacing, at, lineTop, thickness);
                        continue;
                    }

                    pieces.AddRect(new RectF(segment.Left + at.X, lineTop + at.Y, segment.Right - segment.Left, thickness));
                }

                Path path = pieces.ToPath().Transform(matrix);
                if (!path.IsEmpty)
                {
                    Add(byKey.TryGetValue(KeyOf(look), out CueGroup? owner) ? owner : GroupOf(look), look, path, pen, ascent, origin.X);
                }
            }

            if (input.Box)
            {
                float border = (float)(Math.Max(1, first.BorderY * borderScaleY)), borderX = (float)(Math.Max(1, first.BorderX * borderScaleX));
                RectF lineBox = BoxOf(line, origin, sx, sy, borderX, border);
                boxes.AddRect(lineBox);
            }
        }

        if (groups.Count == 0 && boxes.IsEmpty)
        {
            return null;
        }

        // Karaoke sweeps (\kf): across each syllable's ink before its transform, as libass sweeps them.
        foreach (CueGroup group in groups)
        {
            if (group.Sweeps && group.Fill.Count > 0)
            {
                group.Split = group.FillBounds.X + (float)(group.FillBounds.Width * group.Done);
            }
        }

        // What the shapes reach: their outlines, blurs and shadows.
        bool any = false;
        RectF reach = default;
        foreach (CueGroup group in groups)
        {
            foreach (Path path in group.Outline.Count > 0 ? group.Outline : group.Fill)
            {
                RectF b = path.Bounds;
                float blur = (3 * group.Blur) + group.EdgeBlur + 2;
                b = new RectF(b.X - blur, b.Y - blur, b.Width + (2 * blur), b.Height + (2 * blur));
                b = Union(b, new RectF(b.X + group.ShadowX, b.Y + group.ShadowY, b.Width, b.Height));
                reach = any ? Union(reach, b) : b;
                any = true;
            }
        }

        if (!boxes.IsEmpty)
        {
            RectF b = boxes.ToPath().Bounds;
            float shadowX = (float)(first.ShadowX * borderScaleX), shadowY = (float)(first.ShadowY * borderScaleY);
            b = new RectF(b.X - 2, b.Y - 2, b.Width + 4, b.Height + 4);
            b = Union(b, new RectF(b.X + shadowX, b.Y + shadowY, b.Width, b.Height));
            reach = any ? Union(reach, b) : b;
        }

        float firstBorder = (float)(first.BorderY * borderScaleY), firstBorderX = (float)(first.BorderX * borderScaleX);
        int collisionY = (int)(firstBorder + 0.5f), collisionX = (int)(firstBorderX + 0.5f);
        RectF block = input.Block;
        var collision = new CueRect((int)(block.X - collisionX + 0.5f), (int)(block.Y - collisionY), (int)(block.Width + (2 * collisionX) + 0.5f), (int)(block.Height + (2 * collisionY)));

        // The clip, in frame pixels.
        RectF? clipRect = null;
        Path? clipPath = null;
        bool inverse = false;
        if (input.Event is AssEvent ev)
        {
            inverse = ev.ClipInverse;
            if (ev.ClipRect is double[] r)
            {
                clipRect = new RectF((float)(r[0] * input.ScaleX), (float)(r[1] * input.ScaleY), (float)((r[2] - r[0]) * input.ScaleX), (float)((r[3] - r[1]) * input.ScaleY));
            }
            else if (ev.ClipDrawing is string drawing)
            {
                double unit = 1.0 / (1 << (Math.Max(1, ev.ClipScale) - 1));
                clipPath = AssDrawing.Parse(drawing, (float)(unit * input.ScaleX), (float)(unit * input.ScaleY)) ?? new PathBuilder().ToPath();
            }
        }

        return new LaidCue(input.Style, [], new PathBuilder().ToPath(), boxes.ToPath(), reach, input.Box, 0, 0, 0, 0)
        {
            Block = block,
            LineBoxes = input.LineBoxes,
            Collision = collision,
            Groups = groups,
            // At Outline 0 libass draws the shadow box alone.
            BoxColor = first.BorderX > 0 || first.BorderY > 0 ? first.C3 : default,
            BoxShadowColor = first.C4,
            BoxShadow = new Vector2((float)(first.ShadowX * borderScaleX), (float)(first.ShadowY * borderScaleY)),
            ClipRect = clipRect,
            ClipPath = clipPath,
            ClipInverse = inverse,
        };
    }

    private static GroupKey KeyOf(AssLook look) => new(look.BorderX, look.BorderY, look.ShadowX, look.ShadowY, look.C1, look.C2, look.C3, look.C4, look.Blur,
        look.EdgeBlur, look.Karaoke, look.Syllable, look.KaraokeDone);

    /// <summary>A shape widened by a border <paramref name="border"/> tall and <paramref name="borderX"/> wide, round-joined.</summary>
    private static Path Widen(Path path, float border, float borderX)
    {
        float b = Math.Max(border, 1e-3f), stretch = borderX / b;
        if (!float.IsFinite(stretch) || stretch <= 0)
        {
            stretch = 1;
        }

        var pen = new Stroke(2 * b) { Join = LineJoin.Round, Cap = LineCap.Round };
        if (Math.Abs(stretch - 1) < 1e-4f)
        {
            return pen.ToPath(path);
        }

        return pen.ToPath(path.Transform(Matrix3x2.CreateScale(1 / stretch, 1))).Transform(Matrix3x2.CreateScale(stretch, 1));
    }

    private static Path Project(Path path, Homography h)
    {
        try
        {
            return path.Transform(h);
        }
        catch (ArgumentException)
        {
            // A point behind the viewer: the glyph is not seen.
            return new PathBuilder().ToPath();
        }
    }

    /// <summary>
    /// libass's transform of one glyph, from frame pixels to frame pixels: sheared by <c>\fax</c> (about the line's top) and
    /// <c>\fay</c> (from the line's start), turned by <c>\frz</c>, <c>\frx</c> and <c>\fry</c> about the origin, and seen in
    /// perspective from a distance in front of it.
    /// </summary>
    internal static Homography GlyphTransform(AssLook look, Vector2 pen, float ascent, float lineLeft, Vector2 center, Vector2 shadow, double distance)
    {
        double frx = look.RotateX * Math.PI / 180, fry = look.RotateY * Math.PI / 180, frz = look.RotateZ * Math.PI / 180;
        double sx = -Math.Sin(frx), cx = Math.Cos(frx);
        double sy = Math.Sin(fry), cy = Math.Cos(fry);
        double sz = -Math.Sin(frz), cz = Math.Cos(frz);
        double fax = look.ShearX, fay = look.ShearY;
        // libass turns the glyph as if moved by its shadow, then moves it back: a shadow changes the perspective a little.
        double shiftX = pen.X - center.X + shadow.X, shiftY = pen.Y - center.Y + shadow.Y;
        center -= shadow;

        // Coefficients over the glyph's own coordinates (x, y, 1), y down from the pen.
        Span<double> x1 = [1, fax, (fax * ascent) + shiftX];
        Span<double> y1 = [fay, 1, shiftY + (fay * (pen.X - lineLeft))];
        Span<double> x2 = stackalloc double[3], y2 = stackalloc double[3], y3 = stackalloc double[3], z3 = stackalloc double[3], x4 = stackalloc double[3], z4 = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            x2[i] = (x1[i] * cz) - (y1[i] * sz);
            y2[i] = (x1[i] * sz) + (y1[i] * cz);
            y3[i] = y2[i] * cx;
            z3[i] = y2[i] * sx;
            x4[i] = (x2[i] * cy) - (z3[i] * sy);
            z4[i] = (x2[i] * sy) + (z3[i] * cy);
        }

        z4[2] += distance;

        // Homogeneous X, Y, W over (x, y, 1), then over the frame's (X, Y, 1) with x = X - pen.X, y = Y - pen.Y.
        Span<double> cX = stackalloc double[3], cY = stackalloc double[3], cW = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            cX[i] = (distance * x4[i]) + (center.X * z4[i]);
            cY[i] = (distance * y3[i]) + (center.Y * z4[i]);
            cW[i] = z4[i];
        }

        static double Move(Span<double> c, Vector2 p) => c[2] - (c[0] * p.X) - (c[1] * p.Y);
        return new Homography(cX[0], cY[0], cW[0], cX[1], cY[1], cW[1], Move(cX, pen), Move(cY, pen), Move(cW, pen));
    }

    /// <summary>Draws an event with full ASS: every group's shadow, then every outline, then every fill, each blurred as it asks, then the clip.</summary>
    private static CueImage? RenderAdvanced(LaidCue laid, Vector2 offset, RectF? clip, int width, int height, EgamiContext egami)
    {
        RectF area = laid.Area;
        float ax = area.X + offset.X, ay = area.Y + offset.Y;
        int x0 = Math.Max(0, (int)Math.Floor(ax)), y0 = Math.Max(0, (int)Math.Floor(ay));
        int x1 = Math.Min(width, (int)Math.Ceiling(ax + area.Width)), y1 = Math.Min(height, (int)Math.Ceiling(ay + area.Height));
        if (clip is RectF c)
        {
            x0 = Math.Max(x0, (int)Math.Round(c.X));
            y0 = Math.Max(y0, (int)Math.Round(c.Y));
            x1 = Math.Min(x1, (int)Math.Round(c.Right));
            y1 = Math.Min(y1, (int)Math.Round(c.Bottom));
        }

        if (laid.ClipRect is RectF r && !laid.ClipInverse)
        {
            x0 = Math.Max(x0, (int)Math.Round(r.X));
            y0 = Math.Max(y0, (int)Math.Round(r.Y));
            x1 = Math.Min(x1, (int)Math.Round(r.Right));
            y1 = Math.Min(y1, (int)Math.Round(r.Bottom));
        }

        if (x1 <= x0 || y1 <= y0)
        {
            return null;
        }

        int w = x1 - x0, h = y1 - y0;
        Raster<Rgba8> raster = Raster.Create<Rgba8>(w, h, egami);
        Raster<Rgba8> mask = Raster.Create<Rgba8>(w, h, egami);
        var coverage = new float[w * h];
        float[]? fill = null;
        try
        {
            Vector2 move = new(offset.X - x0, offset.Y - y0);
            List<CueGroup> groups = laid.Groups!;
            Path boxes = laid.Boxes;

            // Shadows.
            if (laid.IsBox && !boxes.IsEmpty && laid.BoxShadow != Vector2.Zero && laid.BoxShadowColor.A > 0)
            {
                Cover(mask, coverage, [boxes], move + laid.BoxShadow, 0, 0);
                Composite(raster, coverage, laid.BoxShadowColor, laid.BoxShadowColor, float.PositiveInfinity);
            }

            foreach (CueGroup group in groups)
            {
                if (group.C4.A == 0 || (group.ShadowX == 0 && group.ShadowY == 0))
                {
                    continue;
                }

                List<Path> shapes = group.HasBorder ? group.Outline : group.Fill;
                Cover(mask, coverage, shapes, move + new Vector2(group.ShadowX, group.ShadowY), group.Blur, group.EdgeBlur);
                Composite(raster, coverage, group.C4, group.C4, float.PositiveInfinity);
            }

            // Outlines (and BorderStyle 3's boxes).
            if (laid.IsBox && !boxes.IsEmpty && laid.BoxColor.A > 0)
            {
                Cover(mask, coverage, [boxes], move, 0, 0);
                Composite(raster, coverage, laid.BoxColor, laid.BoxColor, float.PositiveInfinity);
            }

            foreach (CueGroup group in groups)
            {
                if (!group.HasBorder || group.HideOutline || group.C3.A == 0 || laid.IsBox)
                {
                    continue;
                }

                Cover(mask, coverage, group.Outline, move, group.Blur, group.EdgeBlur);

                // Under a see-through fill libass takes the glyph out of its border, so the border does not show through.
                if (group.C1.A < 255)
                {
                    fill ??= new float[w * h];
                    (coverage, fill) = (fill, coverage);
                    Cover(mask, coverage, group.Fill, move, 0, 0);
                    (coverage, fill) = (fill, coverage);
                    for (int i = 0; i < coverage.Length; i++)
                    {
                        coverage[i] = coverage[i] > fill[i] ? coverage[i] - (fill[i] / 2) : 0;
                    }
                }

                Composite(raster, coverage, group.C3, group.C3, float.PositiveInfinity);
            }

            // Fills: blurred only when there is no border, split at a karaoke sweep.
            foreach (CueGroup group in groups)
            {
                if (group.C1.A == 0 && (!group.Sweeps || group.C2.A == 0))
                {
                    continue;
                }

                bool blurred = !group.HasBorder || laid.IsBox;
                Cover(mask, coverage, group.Fill, move, blurred ? group.Blur : 0, blurred ? group.EdgeBlur : 0);
                Composite(raster, coverage, group.C1, group.C2, group.Sweeps ? group.Split + offset.X - x0 : float.PositiveInfinity);
            }

            if (laid.ClipRect is not null || laid.ClipPath is not null)
            {
                Clip(raster, mask, coverage, laid, x0, y0);
            }

            return CueImage.From(raster, x0, y0);
        }
        finally
        {
            raster.Dispose();
            mask.Dispose();
        }
    }

    /// <summary>Draws shapes opaque into the mask and reads its coverage, 0 to 1, blurred by <c>\be</c> passes and a Gaussian.</summary>
    private static void Cover(Raster<Rgba8> mask, float[] coverage, List<Path> shapes, Vector2 move, float sigma, int edgeBlur)
    {
        int w = mask.Width, h = mask.Height;
        for (int y = 0; y < h; y++)
        {
            mask.Row(y).Clear();
        }

        using (RasterCanvas<Rgba8> canvas = mask.CreateCanvas())
        {
            canvas.Translate(move.X, move.Y);
            var white = new Rgba8(255, 255, 255, 255);
            foreach (Path path in shapes)
            {
                canvas.FillPath(path, white);
            }
        }

        for (int y = 0; y < h; y++)
        {
            Span<Rgba8> row = mask.Row(y);
            for (int x = 0; x < w; x++)
            {
                coverage[(y * w) + x] = row[x].A / 255f;
            }
        }

        for (int pass = 0; pass < edgeBlur; pass++)
        {
            EdgeBlurPass(coverage, w, h);
        }

        if (sigma > 0.05f)
        {
            Gaussian(coverage, w, h, sigma);
        }
    }

    /// <summary>One pass of <c>\be</c>: the 3 × 3 kernel 1 2 1 across and down, as libass blurs edges.</summary>
    private static void EdgeBlurPass(float[] a, int w, int h)
    {
        var line = new float[Math.Max(w, h)];
        for (int y = 0; y < h; y++)
        {
            int o = y * w;
            for (int x = 0; x < w; x++)
            {
                float l = x > 0 ? a[o + x - 1] : 0, r = x + 1 < w ? a[o + x + 1] : 0;
                line[x] = (l + (2 * a[o + x]) + r) / 4;
            }

            Array.Copy(line, 0, a, o, w);
        }

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                float u = y > 0 ? a[((y - 1) * w) + x] : 0, d = y + 1 < h ? a[((y + 1) * w) + x] : 0;
                line[y] = (u + (2 * a[(y * w) + x]) + d) / 4;
            }

            for (int y = 0; y < h; y++)
            {
                a[(y * w) + x] = line[y];
            }
        }
    }

    /// <summary>Three box blurs across and down whose variances add up to σ², close to a Gaussian (W. Wells, 1986).</summary>
    private static void BoxBlurs(float[] a, int w, int h, float sigma)
    {
        // Box widths 2r + 1, some r and some r + 1, so the three variances ((2r + 1)² - 1) / 12 sum to σ².
        double ideal = Math.Sqrt((4 * sigma * sigma) + 1);
        int lower = (int)Math.Floor(ideal);
        if (lower % 2 == 0)
        {
            lower--;
        }

        int upper = lower + 2;
        int m = (int)Math.Round(((12 * sigma * sigma) - (3 * lower * lower) - (12 * lower) - 9) / (-4.0 * lower - 4));
        var line = new float[Math.Max(w, h)];
        var copy = new float[Math.Max(w, h)];
        for (int pass = 0; pass < 3; pass++)
        {
            int radius = ((pass < m ? lower : upper) - 1) / 2;
            float scale = 1f / ((2 * radius) + 1);
            for (int y = 0; y < h; y++)
            {
                Array.Copy(a, y * w, copy, 0, w);
                Box(copy, line, w, radius, scale);
                Array.Copy(line, 0, a, y * w, w);
            }

            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    copy[y] = a[(y * w) + x];
                }

                Box(copy, line, h, radius, scale);
                for (int y = 0; y < h; y++)
                {
                    a[(y * w) + x] = line[y];
                }
            }
        }

        static void Box(float[] source, float[] target, int n, int radius, float scale)
        {
            double sum = 0;
            for (int i = 0; i <= Math.Min(radius, n - 1); i++)
            {
                sum += source[i];
            }

            for (int i = 0; i < n; i++)
            {
                target[i] = (float)(sum * scale);
                int enter = i + radius + 1, leave = i - radius;
                if (enter < n)
                {
                    sum += source[enter];
                }

                if (leave >= 0)
                {
                    sum -= source[leave];
                }
            }
        }
    }

    /// <summary>A separable Gaussian blur of the coverage, zero outside.</summary>
    private static void Gaussian(float[] a, int w, int h, float sigma)
    {
        if (sigma > 6)
        {
            // Wide blurs: three box blurs as wide as make the same variance, in time that does not grow with the width.
            BoxBlurs(a, w, h, sigma);
            return;
        }

        int radius = (int)Math.Ceiling(3 * sigma);
        var kernel = new float[(2 * radius) + 1];
        float sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = MathF.Exp(-(i * i) / (2 * sigma * sigma));
            sum += kernel[i + radius];
        }

        for (int i = 0; i < kernel.Length; i++)
        {
            kernel[i] /= sum;
        }

        var line = new float[Math.Max(w, h)];
        for (int y = 0; y < h; y++)
        {
            int o = y * w;
            for (int x = 0; x < w; x++)
            {
                float v = 0;
                int from = Math.Max(-radius, -x), to = Math.Min(radius, w - 1 - x);
                for (int k = from; k <= to; k++)
                {
                    v += a[o + x + k] * kernel[k + radius];
                }

                line[x] = v;
            }

            Array.Copy(line, 0, a, o, w);
        }

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                float v = 0;
                int from = Math.Max(-radius, -y), to = Math.Min(radius, h - 1 - y);
                for (int k = from; k <= to; k++)
                {
                    v += a[((y + k) * w) + x] * kernel[k + radius];
                }

                line[y] = v;
            }

            for (int y = 0; y < h; y++)
            {
                a[(y * w) + x] = line[y];
            }
        }
    }

    /// <summary>Blends a color over the raster through the coverage (straight alpha); right of <paramref name="split"/> in <paramref name="right"/>.</summary>
    private static void Composite(Raster<Rgba8> raster, float[] coverage, Rgba8 left, Rgba8 right, float split)
    {
        int w = raster.Width, h = raster.Height;
        int cut = float.IsPositiveInfinity(split) ? w : Math.Clamp((int)Math.Floor(split), 0, w);
        for (int y = 0; y < h; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            int o = y * w;
            for (int x = 0; x < w; x++)
            {
                float m = coverage[o + x];
                if (m <= 0)
                {
                    continue;
                }

                Rgba8 color = x < cut ? left : right;
                float sa = color.A / 255f * Math.Min(m, 1);
                if (sa <= 0)
                {
                    continue;
                }

                Rgba8 d = row[x];
                float da = d.A / 255f;
                float oa = sa + (da * (1 - sa));
                float k = da * (1 - sa);
                row[x] = new Rgba8(
                    (byte)Math.Clamp((int)MathF.Round(((color.R * sa) + (d.R * k)) / oa), 0, 255),
                    (byte)Math.Clamp((int)MathF.Round(((color.G * sa) + (d.G * k)) / oa), 0, 255),
                    (byte)Math.Clamp((int)MathF.Round(((color.B * sa) + (d.B * k)) / oa), 0, 255),
                    (byte)Math.Clamp((int)MathF.Round(oa * 255), 0, 255));
            }
        }
    }

    /// <summary>Cuts the drawn cue to its clip: a rectangle in whole pixels, or a drawing's antialiased shape; <c>\iclip</c> keeps the outside.</summary>
    private static void Clip(Raster<Rgba8> raster, Raster<Rgba8> mask, float[] coverage, LaidCue laid, int x0, int y0)
    {
        int w = raster.Width, h = raster.Height;
        if (laid.ClipRect is RectF r)
        {
            int l = (int)Math.Round(r.X) - x0, t = (int)Math.Round(r.Y) - y0, rr = (int)Math.Round(r.Right) - x0, b = (int)Math.Round(r.Bottom) - y0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    bool inside = x >= l && x < rr && y >= t && y < b;
                    coverage[(y * w) + x] = inside != laid.ClipInverse ? 1 : 0;
                }
            }
        }
        else
        {
            Cover(mask, coverage, [laid.ClipPath!], new Vector2(-x0, -y0), 0, 0);
            if (laid.ClipInverse)
            {
                for (int i = 0; i < coverage.Length; i++)
                {
                    coverage[i] = 1 - coverage[i];
                }
            }
        }

        for (int y = 0; y < h; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < w; x++)
            {
                float m = coverage[(y * w) + x];
                if (m >= 1)
                {
                    continue;
                }

                Rgba8 p = row[x];
                row[x] = new Rgba8(p.R, p.G, p.B, (byte)Math.Clamp((int)MathF.Round(p.A * m), 0, 255));
            }
        }
    }
}
