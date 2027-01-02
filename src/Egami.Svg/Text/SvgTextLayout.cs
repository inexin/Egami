using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;
using Egami.Svg.Reading;

namespace Egami.Svg.Text;

/// <summary>
/// Lays out a text element's chunks into positioned glyphs (SVG 2 section 11.5): each chunk is shaped whole (bidi, spans'
/// fonts, fallback), cut into clusters, spaced (letter-spacing, word-spacing, textLength), placed with x, y, dx, dy and rotate,
/// anchored, put on its textPath or turned for vertical writing, and shifted to its baseline; decorations follow each span.
/// Translated from resvg's usvg text layout (Apache-2.0 or MIT), the reference Egami.Svg is gated against; see
/// THIRD-PARTY-NOTICES.
/// </summary>
internal static partial class SvgTextLayout
{
    /// <summary>
    /// The most characters a chunk is shaped whole for: its length times the number of fonts it is shaped in. A chunk over
    /// this shapes each later span with the text around it only.
    /// </summary>
    private const int MaxShapedCharacters = 1 << 19;

    /// <summary>The characters either side of a span that are shaped with it then.</summary>
    private const int Context = 32;

    private const float Degrees = MathF.PI / 180;

    /// <summary>One grapheme cluster: its glyphs and how it is moved.</summary>
    private sealed class Cluster
    {
        public int Index;
        public int CodePoint;
        public float Width;
        public float Advance;
        public float TextLengthSpacing;

        /// <summary>The spacing after a textLength element's last character: part of the advance, not of its box or lines.</summary>
        public float Trailing;

        /// <summary>Space an outer textLength added after what an inner one fitted, with the depth of its element.</summary>
        public List<(int Depth, float Space)>? Gaps;
        public float Ascent;
        public float Descent;
        public bool HasRelativeShift;
        public bool Visible = true;

        /// <summary>How much lengthAdjust="spacingAndGlyphs" stretches the glyphs, about the cluster's own origin.</summary>
        public float Stretch = 1;

        /// <summary>The textLength element that fitted this cluster, numbered from 1, or 0.</summary>
        public int Unit;

        public List<(Font Font, ushort Glyph, Vector2 Offset)> Glyphs = [];
        public Matrix3x2 Transform = Matrix3x2.Identity;
        public Matrix3x2 PathTransform = Matrix3x2.Identity;

        // Used while the shapings of a chunk are merged.
        public int Order;
        public LinkedListNode<Cluster>? Node;
        public Cluster? NextAtIndex;

        public float Height => Ascent - Descent;

        public Matrix3x2 Full => PathTransform * Matrix3x2.CreateScale(Stretch, 1) * Transform;
    }

    public static (List<SvgLaidSpan> Spans, RectF Bounds) Layout(
        List<SvgTextChunk> chunks, SvgCharPosition[] positions, float[] rotate, bool vertical, FontFallback fallback)
    {
        List<SvgLaidSpan> spans = [];
        RectF? bounds = null;
        float lastX = 0, lastY = 0;
        foreach (SvgTextChunk chunk in chunks)
        {
            (float x, float y) = chunk.Path is null ? (chunk.X ?? lastX, chunk.Y ?? lastY) : (0, 0);
            string text = chunk.Text.ToString();
            int[] charIndex = CharIndexes(text);
            // direction turns horizontal text: its bidi base, and which end text-anchor's start is.
            bool rtl = !vertical && chunk.Path is null && chunk.Spans[0].RightToLeft;
            List<Cluster> clusters = Shape(chunk, text, fallback, rtl ? TextDirection.RightToLeft : TextDirection.LeftToRight, Breaks(chunk, charIndex, positions, rotate));
            if (clusters.Count == 0)
            {
                continue;
            }

            if (vertical)
            {
                ApplyWritingMode(clusters);
            }

            SpanClusters members = new(chunk, clusters);
            ApplyLetterSpacing(chunk, clusters);
            ApplyWordSpacing(chunk, clusters);
            ApplyLengthAdjust(chunk, clusters);
            (float endX, float endY) = chunk.Path is SvgTextPathFlow flow
                ? PlaceOnPath(chunk, flow, charIndex, positions, rotate, vertical, clusters)
                : PlaceHorizontally(chunk, charIndex, positions, rotate, vertical, rtl, clusters);

            Matrix3x2 textTransform = Matrix3x2.Identity;
            if (vertical && chunk.Path is null)
            {
                textTransform = RotateAt(90, x, y);
            }

            // The text's box comes from the fonts' ascent and descent, not the glyphs' shapes.
            foreach (Cluster cluster in clusters)
            {
                if (!cluster.Visible)
                {
                    continue;
                }

                float advance = cluster.Advance - cluster.Trailing;
                advance = advance > 0 ? advance : 1;
                RectF box = Transform(new RectF(0, -cluster.Ascent, advance / cluster.Stretch, cluster.Height), cluster.Full * Matrix3x2.CreateTranslation(x, y) * textTransform);
                if (SvgLimits.IsSane(box))
                {
                    bounds = bounds is RectF b ? b.Union(box) : box;
                }
            }

            for (int s = 0; s < chunk.Spans.Count; s++)
            {
                SvgTextSpan span = chunk.Spans[s];
                Matrix3x2 spanTransform = Matrix3x2.CreateTranslation(x, y) * textTransform;
                if (chunk.Path is null)
                {
                    spanTransform = Matrix3x2.CreateTranslation(0, Baseline(span, vertical)) * spanTransform;
                }

                SvgTextFont font = span.Font;

                // A line's pieces depend on where it is declared: what space an outer textLength added belongs to it or not.
                Path? Line(SvgTextDecoration? declared, float dy) =>
                    declared is null ? null : Decoration(dy, font, DecorationSpans(members, s, clusters, declared.Depth), spanTransform);

                Path? underline = Line(span.Underline, vertical ? font.Height / 2 : -font.UnderlinePosition);
                Path? overline = Line(span.Overline, vertical ? -font.Height / 2 : -font.Ascent);
                Path? lineThrough = Line(span.LineThrough, vertical ? 0 : -font.LineThroughPosition);

                List<SvgPlacedGlyph> glyphs = [];
                bool any = false;
                for (int i = 0; i < members.Count(s); i++)
                {
                    Cluster cluster = clusters[members[s, i]];
                    if (!cluster.Visible)
                    {
                        continue;
                    }

                    any = true;
                    Matrix3x2 clusterTransform = cluster.Full * spanTransform;
                    foreach ((Font f, ushort glyph, Vector2 offset) in cluster.Glyphs)
                    {
                        // A glyph placed out of range is not drawn.
                        Matrix3x2 placed = Matrix3x2.CreateTranslation(offset) * clusterTransform;
                        if (SvgLimits.HasFiniteElements(placed) && SvgLimits.IsSane(placed.M31) && SvgLimits.IsSane(placed.M32))
                        {
                            glyphs.Add(new SvgPlacedGlyph(f, glyph, placed));
                        }
                    }
                }

                if (any || underline is not null || overline is not null || lineThrough is not null)
                {
                    spans.Add(new SvgLaidSpan(span, glyphs, underline, overline, lineThrough));
                }
            }

            if (vertical && chunk.Path is null)
            {
                (endX, endY) = (endY, endX);
            }

            lastX = x + endX;
            lastY = y + endY;
        }

        return (spans, bounds ?? RectF.Empty);
    }

    /// <summary>The character (code point) index of each UTF-16 index of a chunk's text.</summary>
    private static int[] CharIndexes(string text)
    {
        int[] map = new int[text.Length + 1];
        int n = 0;
        for (int i = 0; i < text.Length; i++)
        {
            map[i] = n;
            if (!(char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])))
            {
                n++;
            }
        }

        map[text.Length] = n;
        return map;
    }

    /// <summary>
    /// The UTF-16 indexes of a chunk's characters that move or turn on their own, which no ligature may take into the
    /// character before.
    /// </summary>
    private static List<int> Breaks(SvgTextChunk chunk, int[] charIndex, SvgCharPosition[] positions, float[] rotate)
    {
        List<int> breaks = [];
        int length = chunk.Text.Length;
        for (int i = 1; i < length; i++)
        {
            int cp = chunk.FirstChar + charIndex[i];
            bool moved = cp < positions.Length && ((positions[cp].Dx ?? 0) != 0 || (positions[cp].Dy ?? 0) != 0);
            bool turned = cp < rotate.Length && cp > 0 && (rotate[cp] != 0 || rotate[cp] != rotate[cp - 1]);
            if ((moved || turned) && charIndex[i] != charIndex[i - 1])
            {
                breaks.Add(i);
            }
        }

        return breaks;
    }

    /// <summary>
    /// Shapes a chunk: the whole chunk in each span's font, so kerning and ligatures carry across spans, each cluster then
    /// taking the glyphs its own span's font gave it (resvg's process_chunk); clusters are in visual order.
    /// </summary>
    private static List<Cluster> Shape(SvgTextChunk chunk, string text, FontFallback fallback, TextDirection direction, List<int> breaks)
    {
        SvgTextSpan first = chunk.Spans[0];
        List<int> changes = FontChanges(chunk);
        Shaping whole = new(Split(ShapeWith(text, first, fallback, direction, breaks, 0), text, text.Length, changes, first, fallback, direction, breaks));
        IEnumerable<Cluster> clusters = whole.Visual;
        if (chunk.Spans.Count > 1)
        {
            HashSet<(Font, bool, bool, bool)> fonts = [.. chunk.Spans.Select(Key)];
            bool around = (long)fonts.Count * text.Length > MaxShapedCharacters;
            Dictionary<(Font, bool, bool, bool), Shaping> shapings = new() { [Key(first)] = whole };
            Merger? merger = null;
            int changed = 0;
            for (int s = 1; s < chunk.Spans.Count; s++)
            {
                SvgTextSpan span = chunk.Spans[s];

                // In the first span's font, over characters nothing has replaced, a span keeps the clusters it has.
                if (Key(span) == Key(first) && span.Start >= changed)
                {
                    continue;
                }

                if (!shapings.TryGetValue(Key(span), out Shaping? shaped))
                {
                    if (around)
                    {
                        shaped = ShapeAround(text, span, changes, fallback, direction, breaks);
                    }
                    else
                    {
                        shapings[Key(span)] = shaped = new Shaping(Split(ShapeWith(text, span, fallback, direction, breaks, 0), text, text.Length, changes, span, fallback, direction, breaks));
                    }
                }

                merger ??= new Merger(whole.Visual, text.Length);
                changed = Math.Max(changed, merger.Replace(span, shaped));
            }

            clusters = merger?.Clusters ?? clusters;
        }

        List<Cluster> result = [];
        foreach (Cluster c in clusters)
        {
            if (chunk.SpanAt(c.Index) is SvgTextSpan span)
            {
                result.Add(new Cluster
                {
                    Index = c.Index,
                    CodePoint = c.CodePoint,
                    Width = c.Width,
                    Advance = c.Advance,
                    Ascent = span.Font.Ascent,
                    Descent = span.Font.Descent,
                    Glyphs = [.. c.Glyphs],
                });
            }
        }

        return result;
    }

    private static (Font, bool, bool, bool) Key(SvgTextSpan span) => (span.Font.Font, span.SmallCaps, span.Kerning, Ligates(span));

    // Letter spacing turns the optional ligatures off (CSS Text 3, section 7.2).
    private static bool Ligates(SvgTextSpan span) => span.Ligatures && span.LetterSpacing == 0;

    /// <summary>Where the font changes, in order.</summary>
    private static List<int> FontChanges(SvgTextChunk chunk)
    {
        List<int> changes = [];
        for (int s = 1; s < chunk.Spans.Count; s++)
        {
            if (Key(chunk.Spans[s]) != Key(chunk.Spans[s - 1]))
            {
                changes.Add(chunk.Spans[s].Start);
            }
        }

        return changes;
    }

    /// <summary>
    /// Shapes again, apart, the parts of each cluster a change of font runs through (a ligature), so that each letter is drawn
    /// once, in its own font.
    /// </summary>
    private static List<Cluster> Split(
        List<Cluster> clusters, string text, int end, List<int> changes, SvgTextSpan span, FontFallback fallback, TextDirection direction, List<int> breaks)
    {
        // Nearly always a cluster starts at every change, and there is nothing to split.
        if (clusters.Count == 0 || (changes.Count <= 8 && AllStartClusters(changes, clusters, end)))
        {
            return clusters;
        }

        int[] indexes = [.. clusters.Select(c => c.Index).Order()];
        List<Cluster> result = new(clusters.Count);
        foreach (Cluster cluster in clusters)
        {
            int next = Array.BinarySearch(indexes, cluster.Index) + 1;
            while (next < indexes.Length && indexes[next] == cluster.Index)
            {
                next++;
            }

            int stop = next < indexes.Length ? indexes[next] : end;
            int change = changes.BinarySearch(cluster.Index);
            change = change < 0 ? ~change : change + 1;
            if (change >= changes.Count || changes[change] >= stop)
            {
                result.Add(cluster);
                continue;
            }

            // Only between grapheme clusters: a mark stays with its letter.
            List<List<Cluster>> pieces = [];
            for (int from = cluster.Index; from < stop;)
            {
                int to = from;
                do
                {
                    to += StringInfo.GetNextTextElementLength(text.AsSpan(to, stop - to));
                    while (change < changes.Count && changes[change] < to)
                    {
                        change++;
                    }
                }
                while (to < stop && !(change < changes.Count && changes[change] == to));

                if (from == cluster.Index && to >= stop)
                {
                    pieces.Add([cluster]);
                    break;
                }

                List<Cluster> shaped = ShapeWith(text[from..to], span, fallback, direction, breaks, from);
                foreach (Cluster piece in shaped)
                {
                    piece.Index += from;
                }

                pieces.Add(shaped);
                from = to;
            }

            // Clusters are in visual order, each piece's own as shaping gave them.
            Script script = UnicodeData.GetScript(cluster.CodePoint);
            if (script == Script.Arabic || script == Script.Hebrew || script == Script.Syriac || script == Script.Nko || script == Script.Thaana)
            {
                pieces.Reverse();
            }

            foreach (List<Cluster> piece in pieces)
            {
                result.AddRange(piece);
            }
        }

        return result;
    }

    private static bool AllStartClusters(List<int> changes, List<Cluster> clusters, int end)
    {
        foreach (int change in changes)
        {
            bool found = change >= end;
            for (int i = 0; i < clusters.Count && !found; i++)
            {
                found = clusters[i].Index == change;
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A span's characters and those around them shaped in the span's font, the clusters' indexes in the chunk's text.</summary>
    private static Shaping ShapeAround(string text, SvgTextSpan span, List<int> changes, FontFallback fallback, TextDirection direction, List<int> breaks)
    {
        int from = Math.Max(0, span.Start - Context), to = Math.Min(text.Length, span.End + Context);
        from -= from > 0 && char.IsLowSurrogate(text[from]) ? 1 : 0;
        to += to < text.Length && char.IsLowSurrogate(text[to]) ? 1 : 0;
        List<Cluster> clusters = ShapeWith(text[from..to], span, fallback, direction, breaks, from);
        foreach (Cluster c in clusters)
        {
            c.Index += from;
        }

        return new Shaping(Split(clusters, text, to, changes, span, fallback, direction, breaks));
    }

    // Past this many places, ligatures are left off the whole text: every range is a cost of its own to the shaper.
    private const int MaxBreakRanges = 32;

    /// <summary>Shapes text that stands at <paramref name="offset"/> in its chunk.</summary>
    private static List<Cluster> ShapeWith(string text, SvgTextSpan span, FontFallback fallback, TextDirection direction, List<int> breaks, int offset)
    {
        List<FontFeature> features = [];
        List<(int Start, int End)> ranges = [];
        if (!Ligates(span))
        {
            ranges.Add((0, int.MaxValue));
        }
        else
        {
            int at = breaks.BinarySearch(offset);
            for (int i = at < 0 ? ~at : at; i < breaks.Count && breaks[i] - offset < text.Length && ranges.Count <= MaxBreakRanges; i++)
            {
                int start = breaks[i] - offset;
                if (ranges.Count > 0 && ranges[^1].End == start)
                {
                    ranges[^1] = (ranges[^1].Start, start + 1);
                }
                else
                {
                    ranges.Add((start, start + 1));
                }
            }

            if (ranges.Count > MaxBreakRanges)
            {
                ranges = [(0, int.MaxValue)];
            }
        }

        foreach ((int start, int end) in ranges)
        {
            features.Add(new FontFeature(new FontTag("liga"), 0, start, end));
            features.Add(new FontFeature(new FontTag("clig"), 0, start, end));
        }

        if (span.SmallCaps)
        {
            features.Add(new FontFeature(new FontTag("smcp")));
        }

        if (!span.Kerning)
        {
            features.Add(new FontFeature(new FontTag("kern"), 0));
        }

        // Fallback only where the span's font lacks a glyph, as resvg falls back: a font with the glyph keeps it, emoji too.
        ShapingOptions options = new()
        {
            Direction = direction,
            Features = features.Count > 0 ? features : null,
        };
        List<Cluster> clusters = Clusters(TextShaper.Shape(text, span.Font.Font, options), text);
        if (!clusters.Any(c => c.Glyphs.Any(g => g.Glyph == 0)))
        {
            return clusters;
        }

        // Clusters the span's font has keep its glyphs; the others take the fallback's (when the counts line up, as resvg).
        List<Cluster> fallen = Clusters(TextShaper.Shape(text, span.Font.Font, options with { Fallback = fallback }), text);
        if (fallen.Count != clusters.Count)
        {
            return fallen;
        }

        for (int i = 0; i < clusters.Count; i++)
        {
            if (clusters[i].Glyphs.Any(g => g.Glyph == 0) && fallen[i].Index == clusters[i].Index)
            {
                clusters[i] = fallen[i];
            }
        }

        return clusters;
    }

    private static List<Cluster> Clusters(ShapedText shaped, string text)
    {
        List<Cluster> clusters = [];
        foreach (ShapedLine line in shaped.Lines)
        {
            foreach (ShapedRun run in line.Runs)
            {
                GlyphBuffer buffer = run.Glyphs;
                ReadOnlySpan<int> clusterIds = buffer.Clusters;
                ReadOnlySpan<ushort> ids = buffer.GlyphIds;
                ReadOnlySpan<GlyphPosition> pos = buffer.Positions;
                Cluster? current = null;
                float x = 0;
                for (int i = 0; i < buffer.Count; i++)
                {
                    int index = clusterIds[i];
                    if (current is null || current.Index != index)
                    {
                        current = new Cluster { Index = index, CodePoint = char.ConvertToUtf32(text, index) };
                        clusters.Add(current);
                        x = 0;
                    }

                    GlyphPosition p = pos[i];
                    current.Glyphs.Add((run.Font, ids[i], new Vector2(x + p.XOffset, -p.YOffset)));
                    x += p.XAdvance;
                    current.Advance += p.XAdvance;
                    current.Width = Math.Max(current.Width, p.XAdvance);
                }
            }
        }

        return clusters;
    }

    /// <summary>Upright characters in vertical text stand on the vertical baseline; the rest are turned with the line.</summary>
    private static void ApplyWritingMode(List<Cluster> clusters)
    {
        foreach (Cluster cluster in clusters)
        {
            VerticalOrientation orientation = UnicodeData.GetVerticalOrientation(cluster.CodePoint);
            float middle = (cluster.Ascent + cluster.Descent) / 2;
            if (orientation is VerticalOrientation.Upright or VerticalOrientation.TransformedUpright)
            {
                cluster.PathTransform = RotateAt(-90, cluster.Width / 2, -middle) * Matrix3x2.CreateTranslation(0, middle);
                cluster.Ascent = cluster.Width / 2;
                cluster.Descent = -cluster.Width / 2;
            }
            else
            {
                cluster.Transform = Matrix3x2.CreateTranslation(0, middle) * cluster.Transform;
            }
        }
    }

    private static void ApplyLetterSpacing(SvgTextChunk chunk, List<Cluster> clusters)
    {
        if (!chunk.Spans.Any(s => s.LetterSpacing != 0))
        {
            return;
        }

        for (int i = 0; i < clusters.Count; i++)
        {
            Cluster cluster = clusters[i];
            if (!SupportsLetterSpacing(UnicodeData.GetScript(cluster.CodePoint)) || chunk.SpanAt(cluster.Index) is not SvgTextSpan span)
            {
                continue;
            }

            // Not after the last cluster: it would move the box and the anchor.
            if (i != clusters.Count - 1)
            {
                cluster.Advance += span.LetterSpacing;
            }

            if (!(cluster.Advance >= 0))
            {
                cluster.Width = 0;
                cluster.Advance = 0;
                cluster.Glyphs.Clear();
            }
        }
    }

    private static void ApplyWordSpacing(SvgTextChunk chunk, List<Cluster> clusters)
    {
        if (!chunk.Spans.Any(s => s.WordSpacing != 0))
        {
            return;
        }

        foreach (Cluster cluster in clusters)
        {
            if (cluster.CodePoint is 0x20 or 0xA0 or 0x1361 or 0x10100 or 0x10101 or 0x1039F or 0x1091F && chunk.SpanAt(cluster.Index) is SvgTextSpan span)
            {
                cluster.Advance += span.WordSpacing;
            }
        }
    }

    /// <summary>
    /// Fits the characters of each element with a textLength to it, the innermost first: an element inside another keeps the
    /// length it was fitted to, and the outer one spaces or stretches around it.
    /// </summary>
    private static void ApplyLengthAdjust(SvgTextChunk chunk, List<Cluster> clusters)
    {
        if (!chunk.Spans.Any(s => s.Lengths.Count > 0))
        {
            return;
        }

        // Each element's clusters, in visual order.
        Dictionary<SvgElement, (SvgTextLength Length, List<Cluster> Clusters)> elements = new(ReferenceEqualityComparer.Instance);
        foreach (Cluster cluster in clusters)
        {
            foreach (SvgTextLength length in chunk.SpanAt(cluster.Index)?.Lengths ?? [])
            {
                if (!elements.TryGetValue(length.Element, out (SvgTextLength Length, List<Cluster> Clusters) element))
                {
                    elements.Add(length.Element, element = (length, []));
                }

                element.Clusters.Add(cluster);
            }
        }

        int unit = 0;
        foreach ((SvgTextLength length, List<Cluster> own) in elements.Values.OrderByDescending(e => e.Length.Depth))
        {
            unit++;

            // What inner elements fitted stays; the rest counts its glyphs' widths, textLength replacing letter and word spacing.
            float kept = 0, free = 0;
            int units = 0, previous = 0;
            foreach (Cluster cluster in own)
            {
                if (cluster.Unit == 0)
                {
                    free += cluster.Width;
                    units++;
                }
                else
                {
                    kept += cluster.Advance;
                    units += cluster.Unit != previous ? 1 : 0;
                }

                previous = cluster.Unit;
            }

            if (!length.SpacingAndGlyphs)
            {
                // Space goes between the units and, as resvg and Chromium place it, as much after the last.
                float factor = units > 1 ? (length.Target - kept - free) / (units - 1) : 0;
                for (int i = 0; i < own.Count; i++)
                {
                    Cluster cluster = own[i];
                    float space = cluster.Unit == 0 || i == own.Count - 1 || own[i + 1].Unit != cluster.Unit ? factor : 0;
                    if (cluster.Unit == 0)
                    {
                        cluster.Advance = cluster.Width + space;
                        cluster.TextLengthSpacing = space;
                    }
                    else
                    {
                        cluster.Advance += space;
                        cluster.TextLengthSpacing += space;

                        // The element's last cluster has all its space in Trailing, below.
                        if (space != 0 && i != own.Count - 1)
                        {
                            (cluster.Gaps ??= []).Add((length.Depth, space));
                        }
                    }
                }
            }
            else
            {
                float factor = (length.Target - kept) / free;
                if (factor >= 0.001f && float.IsFinite(factor))
                {
                    foreach (Cluster cluster in own)
                    {
                        if (cluster.Unit == 0)
                        {
                            cluster.Stretch *= factor;
                            cluster.Width *= factor;
                            cluster.Advance = cluster.Width;
                            cluster.TextLengthSpacing = 0;
                        }
                    }
                }
            }

            foreach (Cluster cluster in own)
            {
                cluster.Unit = unit;
            }

            own[^1].Trailing = own[^1].TextLengthSpacing;
        }
    }

    /// <summary>dx and dy move a character and everything after it in logical order; clusters are in visual order.</summary>
    private static (Vector2[] Shifts, int[] Logical) RelativeShifts(SvgTextChunk chunk, int[] charIndex, SvgCharPosition[] positions, List<Cluster> clusters)
    {
        int[] logical = [.. Enumerable.Range(0, clusters.Count).OrderBy(i => clusters[i].Index)];
        Vector2[] shifts = new Vector2[clusters.Count];
        Vector2 shift = Vector2.Zero;
        int next = chunk.FirstChar;
        foreach (int i in logical)
        {
            // Every character up to this one counts, those inside the ligature or cluster before too.
            int cp = chunk.FirstChar + charIndex[clusters[i].Index];
            for (; next <= cp && next < positions.Length; next++)
            {
                shift += new Vector2(positions[next].Dx ?? 0, positions[next].Dy ?? 0);
            }

            shifts[i] = shift;
        }

        return (shifts, logical);
    }

    private static (float X, float Y) PlaceHorizontally(
        SvgTextChunk chunk, int[] charIndex, SvgCharPosition[] positions, float[] rotate, bool vertical, bool rtl, List<Cluster> clusters)
    {
        (Vector2[] shifts, int[] logical) = RelativeShifts(chunk, charIndex, positions, clusters);
        int first = logical[0], last = logical[^1];
        Vector2 lastShift = shifts[last];
        if (vertical)
        {
            for (int i = 0; i < shifts.Length; i++)
            {
                shifts[i] = new Vector2(shifts[i].Y, -shifts[i].X);
            }
        }

        for (int i = 1; i < clusters.Count; i++)
        {
            if (shifts[i] != shifts[i - 1])
            {
                clusters[i].HasRelativeShift = true;
            }
        }

        float left = float.PositiveInfinity, right = float.NegativeInfinity, advance = 0;
        for (int i = 0; i < clusters.Count; i++)
        {
            float start = advance + shifts[i].X;
            float end = start + clusters[i].Advance - clusters[i].TextLengthSpacing;
            left = Math.Min(left, Math.Min(start, end));
            right = Math.Max(right, Math.Max(start, end));
            advance += clusters[i].Advance;
        }

        // Right to left, text-anchor's start is the right end.
        string anchor = rtl ? chunk.Anchor switch { "middle" => "middle", "end" => "start", _ => "end" } : chunk.Anchor;
        float x = shifts[first].X - left + Anchor(anchor, right - left);
        float origin = x, turned = 0;
        for (int i = 0; i < clusters.Count; i++)
        {
            Cluster cluster = clusters[i];
            cluster.Transform = Matrix3x2.CreateTranslation(x + shifts[i].X, shifts[i].Y) * cluster.Transform;
            int cp = chunk.FirstChar + charIndex[cluster.Index];
            float turn = cp < rotate.Length ? rotate[cp] : 0;
            if (turn != 0)
            {
                cluster.Transform = Matrix3x2.CreateRotation(turn * Degrees) * cluster.Transform;
            }

            // A turned character has its own piece of a decoration line, and so has the first after it.
            if (turn != 0 || (i > 0 && turn != turned))
            {
                cluster.HasRelativeShift = true;
            }

            turned = turn;
            x += cluster.Advance;
        }

        Vector2 end2 = vertical ? new Vector2(lastShift.Y, -lastShift.X) : lastShift;
        // The text goes on from the end it reached: the left one right to left.
        return ((rtl ? origin : x) + end2.X, end2.Y);
    }

    private static float Anchor(string anchor, float width) => anchor switch
    {
        "middle" => -width / 2,
        "end" => -width,
        _ => 0,
    };

    /// <summary>
    /// The span's baseline offset from the text's (y down): baseline-shift, then alignment-baseline when set, else
    /// dominant-baseline, with the fixed metrics Chromium uses.
    /// </summary>
    public static float Baseline(SvgTextSpan span, bool vertical)
    {
        SvgTextFont font = span.Font;
        float shift = 0;
        for (int i = span.BaselineShift.Count - 1; i >= 0; i--)
        {
            (SvgBaselineShiftKind kind, float value) = span.BaselineShift[i];
            shift += kind switch
            {
                SvgBaselineShiftKind.Sub => -font.Subscript,
                SvgBaselineShiftKind.Super => font.Superscript,
                SvgBaselineShiftKind.Length => value,
                _ => 0,
            };
        }

        float result = -shift;
        if (!vertical)
        {
            result += span.AlignmentBaseline is "auto" or "baseline"
                ? font.BaselineOffset(span.DominantBaseline)
                : font.BaselineOffset(span.AlignmentBaseline);
        }

        return result;
    }

    private static (float X, float Y) PlaceOnPath(
        SvgTextChunk chunk, SvgTextPathFlow flow, int[] charIndex, SvgCharPosition[] positions, float[] rotate, bool vertical, List<Cluster> clusters)
    {
        (Vector2[] shifts, _) = RelativeShifts(chunk, charIndex, positions, clusters);
        float chunkOffset = vertical ? chunk.Y ?? 0 : chunk.X ?? 0;
        float total = clusters.Sum(c => c.Advance);
        float startOffset = chunkOffset + flow.StartOffset + Anchor(chunk.Anchor, total);
        PathMeasure measure = new(flow.Path);
        float lastX = 0, lastY = 0, advance = startOffset;
        for (int i = 0; i < clusters.Count; i++)
        {
            Cluster cluster = clusters[i];
            float half = cluster.Width / 2;
            float offset = advance + shifts[i].X + half;
            advance += cluster.Advance;
            if (!(offset >= 0) || !Point(measure, offset, out Vector2 point, out float angle))
            {
                cluster.Visible = false;
                continue;
            }

            // Each cluster breaks the decoration line on a path.
            cluster.HasRelativeShift = true;
            Matrix3x2 original = cluster.Transform;
            Matrix3x2 t = RotateAt(angle, half, 0) * Matrix3x2.CreateTranslation(point.X - half, point.Y);
            float baseline = chunk.SpanAt(cluster.Index) is SvgTextSpan span ? -Baseline(span, vertical) : 0;
            float dy = shifts[i].Y;
            if (dy != 0 || baseline != 0)
            {
                t = Matrix3x2.CreateTranslation(0, dy - baseline) * t;
            }

            int cp = chunk.FirstChar + charIndex[cluster.Index];
            if (cp < rotate.Length && rotate[cp] != 0)
            {
                t = Matrix3x2.CreateRotation(rotate[cp] * Degrees) * t;
            }

            cluster.Transform = original * t;
            lastX = point.X + cluster.Advance;
            lastY = point.Y;
        }

        return (lastX, lastY);
    }

    /// <summary>The point at a distance along a path's contours (all of them, one after another) and the tangent's angle in degrees.</summary>
    private static bool Point(PathMeasure measure, float distance, out Vector2 point, out float angle)
    {
        float start = 0;
        foreach (ContourMeasure contour in measure.Contours)
        {
            if (distance <= start + contour.Length)
            {
                float d = Math.Clamp(distance - start, 0, contour.Length);
                point = contour.GetPosition(d);
                Vector2 tangent = contour.GetTangent(d);
                angle = MathF.Atan2(tangent.Y, tangent.X) / Degrees;
                return true;
            }

            start += contour.Length;
        }

        point = default;
        angle = 0;
        return false;
    }

    /// <summary>The runs of a span's clusters one decoration line covers: a new one wherever dx, dy, rotate or a path breaks it.</summary>
    private static List<(float Width, Matrix3x2 Transform)> DecorationSpans(SpanClusters members, int span, List<Cluster> clusters, int declaredAt)
    {
        // What a line leaves bare after its last cluster: the cluster's trailing space, and the space of outer textLength
        // elements the line is declared inside of.
        float Bare(Cluster c) => c.Trailing + (c.Gaps?.Where(g => g.Depth < declaredAt).Sum(g => g.Space) ?? 0);

        List<(float, Matrix3x2)> result = [];
        bool started = false;
        float width = 0;
        Matrix3x2 transform = Matrix3x2.Identity;
        int previous = 0;
        for (int i = 0; i < members.Count(span); i++)
        {
            int at = members[span, i];
            Cluster cluster = clusters[at];

            // Another span's cluster in between ends the line too.
            if (started && (at != previous + 1 || cluster.HasRelativeShift))
            {
                started = false;
                result.Add((width - Bare(clusters[previous]), transform));
            }

            if (!started)
            {
                width = cluster.Advance;
                started = true;
                transform = cluster.Transform;
            }
            else
            {
                width += cluster.Advance;
            }

            previous = at;
        }

        if (started)
        {
            result.Add((width - Bare(clusters[previous]), transform));
        }

        return result;
    }

    private static Path? Decoration(float dy, SvgTextFont font, List<(float Width, Matrix3x2 Transform)> spans, Matrix3x2 spanTransform)
    {
        float thickness = font.UnderlineThickness;
        PathBuilder builder = new();
        bool any = false;
        foreach ((float width, Matrix3x2 transform) in spans)
        {
            if (!(width > 0) || !(thickness > 0))
            {
                continue;
            }

            Matrix3x2 m = Matrix3x2.CreateTranslation(0, dy) * transform * spanTransform;
            Vector2 a = Vector2.Transform(new Vector2(0, -thickness / 2), m), b = Vector2.Transform(new Vector2(width, -thickness / 2), m);
            Vector2 c = Vector2.Transform(new Vector2(width, thickness / 2), m), d = Vector2.Transform(new Vector2(0, thickness / 2), m);
            if (!(IsSane(a) && IsSane(b) && IsSane(c) && IsSane(d)))
            {
                continue;
            }

            builder.MoveTo(a).LineTo(b).LineTo(c).LineTo(d).Close();
            any = true;
        }

        return any ? builder.ToPath() : null;
    }

    private static bool IsSane(Vector2 p) => SvgLimits.IsSane(p.X) && SvgLimits.IsSane(p.Y);

    private static Matrix3x2 RotateAt(float degrees, float x, float y) => Matrix3x2.CreateRotation(degrees * Degrees, new Vector2(x, y));

    private static RectF Transform(RectF r, Matrix3x2 m) => RectF.FromPoints(
    [
        Vector2.Transform(new Vector2(r.Left, r.Top), m),
        Vector2.Transform(new Vector2(r.Right, r.Top), m),
        Vector2.Transform(new Vector2(r.Left, r.Bottom), m),
        Vector2.Transform(new Vector2(r.Right, r.Bottom), m),
    ]);

    private static bool SupportsLetterSpacing(Script script) =>
        script != Script.Arabic && script != Script.Syriac && script != Script.Nko && script != Script.Manichaean &&
        script != Script.PsalterPahlavi && script != Script.Mandaic && script != Script.Mongolian && script != Script.PhagsPa &&
        script != Script.Devanagari && script != Script.Bengali && script != Script.Gurmukhi && script != Script.Modi &&
        script != Script.Sharada && script != Script.SylotiNagri && script != Script.Tirhuta && script != Script.Ogham;
}
