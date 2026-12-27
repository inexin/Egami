using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.QuickDraw;

/// <summary>
/// A QuickDraw region: an immutable set of pixels, as QuickDraw's regions describe them (<i>Inside Macintosh: Imaging
/// With QuickDraw</i>, "Regions"). Coordinates are the port's pixels.
/// </summary>
// An immutable QuickDraw region: a set of pixels stored as horizontal bands, each a y-range with sorted,
// non-overlapping, non-touching x spans [x0, x1). Bands are sorted, non-empty, and adjacent bands with identical
// spans are merged, so equal regions have equal representations.
//
// QuickDraw stores regions as inversion points: a pixel is inside when the number of points (x', y') with
// x' <= x and y' <= y is odd. That representation is linear under XOR, which is how QuickDraw records polygon
// edges into an open region (see RegionShapes.Polygon); set operations here work on the equivalent band form.
internal sealed class Region
{
    /// <summary>The smallest rectangle enclosing the region (<c>rgnBBox</c>); empty for the empty region.</summary>
    public MacRect BoundingBox => Bounds.ToMacRect();

    /// <summary>A rectangular region (<c>RectRgn</c>); empty for an empty rectangle.</summary>
    public static Region FromRect(MacRect rect) => FromRect(PictRect.From(rect));

    /// <summary>
    /// A region from QuickDraw's stored form (a <c>'RGN '</c> resource, a picture's region operand): <c>rgnSize</c>,
    /// <c>rgnBBox</c>, then the inversion-point rows. A 10-byte region is its bounding rectangle.
    /// </summary>
    /// <exception cref="InvalidDataException">Shorter than its 10-byte header, or than its <c>rgnSize</c>.</exception>
    public static Region FromRgnData(ReadOnlyMemory<byte> data)
    {
        if (data.Length < 10)
        {
            throw new InvalidDataException($"A region needs a 10-byte header; this is {data.Length} bytes.");
        }

        var reader = new Egami.Formats.Extended.MacGraphics.BigEndianReader(data);
        int size = RgnSize(reader, 0, reader.ReadUInt16At(0));
        if (size > data.Length)
        {
            throw new InvalidDataException($"The region says it is {size} bytes; there are {data.Length}.");
        }

        return Read(reader.ReadSubReaderAt(0, Math.Max(10, size)));
    }

    /// <summary>The region in QuickDraw's stored form: <c>rgnSize</c>, <c>rgnBBox</c> and, unless it is a rectangle, its rows.</summary>
    public byte[] ToRgnData()
    {
        var rows = ToQuickDrawData();
        if (10L + 2 * rows.Length > ushort.MaxValue)
        {
            throw new NotSupportedException("The region is too complex to store: a region's data is at most 65,535 bytes.");
        }

        var writer = new BigEndianWriter(10 + 2 * rows.Length);
        writer.WriteUInt16(10 + 2 * rows.Length);
        BoundingBox.Write(writer);
        foreach (var row in rows)
        {
            writer.WriteInt16(row);
        }

        return writer.ToArray();
    }

    /// <summary>The pixels an oval inscribed in <paramref name="rect"/> covers, as <c>PaintOval</c> paints it.</summary>
    public static Region Oval(MacRect rect) => rect.IsEmpty ? Empty : RegionShapes.Oval(PictRect.From(rect));

    /// <summary>The pixels a rounded rectangle covers, as <c>PaintRoundRect</c> paints it (corner oval <paramref name="ovalWidth"/> × <paramref name="ovalHeight"/>).</summary>
    public static Region RoundRect(MacRect rect, int ovalWidth, int ovalHeight) =>
        rect.IsEmpty ? Empty : RegionShapes.RoundRect(PictRect.From(rect), ovalWidth, ovalHeight);

    /// <summary>
    /// The pixels a wedge of the oval in <paramref name="rect"/> covers, as <c>PaintArc</c> paints it: from
    /// <paramref name="startAngle"/> (degrees clockwise from 12 o'clock) through <paramref name="arcAngle"/>, by the
    /// chosen QuickDraw's rules.
    /// </summary>
    public static Region Arc(MacRect rect, int startAngle, int arcAngle, QuickDrawVersion version = QuickDrawVersion.MacOS9) =>
        rect.IsEmpty ? Empty : RegionShapes.Arc(PictRect.From(rect), startAngle, arcAngle, version == QuickDrawVersion.MacOS9);

    /// <summary>
    /// The set pixels of a 1-bit bitmap, in its own coordinates (<c>BitMapToRegion</c>). For a deeper pixel map, the
    /// pixels whose value is not 0.
    /// </summary>
    public static Region FromBitMap(PixMap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var bounds = bitmap.Bounds;
        var region = Empty;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetIndex(x, y) == 0)
                {
                    continue;
                }

                int end = x;
                while (end < bitmap.Width && bitmap.GetIndex(end, y) != 0)
                {
                    end++;
                }

                region = region.Union(FromRect(new PictRect(bounds.Top + y, bounds.Left + x, bounds.Top + y + 1, bounds.Left + end)));
                x = end;
            }
        }

        return region;
    }

    /// <summary>The pixels a polygon through <paramref name="points"/> encloses, as <c>PaintPoly</c> paints it.</summary>
    public static Region Polygon(IReadOnlyList<MacPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        return RegionShapes.Polygon(points.Select(p => ((int)p.H, (int)p.V)).ToArray());
    }

    /// <summary>Whether <paramref name="point"/> is in the region (<c>PtInRgn</c>).</summary>
    public bool Contains(MacPoint point) => Contains(point.H, point.V);

    internal readonly struct Band
    {
        public Band(int top, int bottom, int[] spans) { Top = top; Bottom = bottom; Spans = spans; }
        public readonly int Top, Bottom;
        public readonly int[] Spans;    // x0, x1, x2, x3, ... : pixels [x0, x1), [x2, x3), ...
    }

    private readonly Band[] bands;

    private Region(Band[] bands) { this.bands = bands; }

    /// <summary>The empty region.</summary>
    public static readonly Region Empty = new Region(Array.Empty<Band>());

    /// <summary>Whether the region holds no pixels (QuickDraw <c>EmptyRgn</c>).</summary>
    public bool IsEmpty => bands.Length == 0;

    internal IReadOnlyList<Band> Bands => bands;

    internal PictRect Bounds
    {
        get
        {
            if (bands.Length == 0)
            {
                return default;
            }

            int left = int.MaxValue, right = int.MinValue;
            foreach (var b in bands)
            {
                left = Math.Min(left, b.Spans[0]);
                right = Math.Max(right, b.Spans[^1]);
            }
            return new PictRect(bands[0].Top, left, bands[^1].Bottom, right);
        }
    }

    internal static Region FromRect(PictRect r) =>
        r.IsEmpty ? Empty : new Region(new[] { new Band(r.Top, r.Bottom, new[] { r.Left, r.Right }) });

    // QuickDraw region data after rgnSize and rgnBBox: rows of (y, x..., 0x7FFF) inversion points, ended by
    // 0x7FFF. A region with no rows is its bounding rectangle. 0x7FFF is also the last coordinate: points there are not
    // stored, as a span or a band left open ends at the rgnBBox edge.
    internal static Region FromQuickDrawData(PictRect bbox, ReadOnlySpan<short> data)
    {
        if (data.Length == 0 || data[0] == 0x7FFF)
        {
            return FromRect(bbox);
        }

        var rows = new List<(int y, List<int> xs)>();
        int i = 0;
        while (i < data.Length && data[i] != 0x7FFF)
        {
            int y = data[i++];
            var xs = new List<int>();
            while (i < data.Length && data[i] != 0x7FFF)
            {
                xs.Add(data[i++]);
            }

            i++;                                                    // row terminator
            rows.Add((y, xs));
        }
        return FromInversionRows(rows, bbox.Right, bbox.Bottom == short.MaxValue ? bbox.Bottom : null);
    }

    // A Region operand in a picture: u16 rgnSize (bytes, including itself and the bounding box), Rect rgnBBox,
    // then (rgnSize - 10) / 2 words of inversion-point data. A 10-byte region is its bounding rectangle.
    internal static Region Read(Egami.Formats.Extended.MacGraphics.BigEndianReader b) => Read(b, out _);

    // rgnSize, the word at offset `at`. Its top bit is a flag, except in a region of 32 KB or more, which the word ending the
    // rows bears out.
    private static int RgnSize(Egami.Formats.Extended.MacGraphics.BigEndianReader b, int at, int word) =>
        (word & 0x8000) != 0 && b.TryReadUInt16At(at + word - 2, out ushort last) && last == 0x7FFF ? word : word & 0x7FFF;

    internal static Region Read(Egami.Formats.Extended.MacGraphics.BigEndianReader b, out PictRect bbox)
    {
        int at = b.Position;
        int size = RgnSize(b, at, b.ReadUInt16());
        bbox = PictRect.Read(b);
        if (size <= 10)
        {
            return FromRect(bbox);
        }

        var data = new short[(size - 10) / 2];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = b.ReadInt16();
        }

        if ((size & 1) != 0)
        {
            b.ReadByte();
        }

        return FromQuickDrawData(bbox, data);
    }

    // Builds a region from inversion-point rows (any order; points toggle, so duplicates cancel). An unpaired point
    // (damaged data) flips everything right of it: its span runs to `right`, the rgnBBox edge QuickDraw scans to, and
    // without one, or from at or past it, adds nothing [ClassicMac].
    internal static Region FromInversionRows(IEnumerable<(int y, List<int> xs)> rows, int? right = null, int? bottom = null)
    {
        int[] Spans(SortedSet<int> points)
        {
            var spans = points.ToArray();
            if (spans.Length % 2 == 0)
            {
                return spans;
            }

            if (right is int edge && edge > spans[^1])
            {
                return [.. spans, edge];
            }

            return spans[..^1];
        }

        var byY = new SortedDictionary<int, HashSet<int>>();
        foreach (var (y, xs) in rows)
        {
            if (!byY.TryGetValue(y, out var set))
            {
                byY[y] = set = new HashSet<int>();
            }

            foreach (var x in xs)
            {
                if (!set.Remove(x))
                {
                    set.Add(x);
                }
            }
        }
        var result = new List<Band>();
        var current = new SortedSet<int>();
        int? top = null;
        var work = PictureWork.Current;
        foreach (var (y, toggles) in byY)
        {
            // Each row's spans are copied from the points that hold there.
            work?.Spend(2L * (current.Count + toggles.Count));
            if (top is int t && Spans(current) is { Length: > 0 } spans)
            {
                Append(result, t, y, spans);
            }

            foreach (var x in toggles)
            {
                if (!current.Remove(x))
                {
                    current.Add(x);
                }
            }

            top = y;
        }

        if (top is int last && bottom is int end && last < end && Spans(current) is { Length: > 0 } open)
        {
            Append(result, last, end, open);
        }

        return new Region(result.ToArray());
    }

    // Builds a region from one-pixel-high scan lines: rows[y] holds [x0, x1) runs in any order, possibly overlapping.
    internal static Region FromScanlines(SortedDictionary<int, List<int>> rows)
    {
        var result = new List<Band>();
        var pairs = new List<(int x0, int x1)>();
        foreach (var (y, runs) in rows)
        {
            pairs.Clear();
            for (int i = 0; i + 1 < runs.Count; i += 2)
            {
                pairs.Add((runs[i], runs[i + 1]));
            }

            pairs.Sort();
            var spans = new List<int>(pairs.Count * 2);
            foreach (var (x0, x1) in pairs)
            {
                if (spans.Count > 0 && x0 <= spans[^1])
                {
                    spans[^1] = Math.Max(spans[^1], x1);
                }
                else
                {
                    spans.Add(x0);
                    spans.Add(x1);
                }
            }
            Append(result, y, y + 1, spans.ToArray());
        }
        return new Region(result.ToArray());
    }

    // Canonical QuickDraw region data (without rgnSize/rgnBBox): empty for a rectangular region.
    internal short[] ToQuickDrawData()
    {
        if (bands.Length == 0 || (bands.Length == 1 && bands[0].Spans.Length == 2))
        {
            return Array.Empty<short>();
        }

        var data = new List<short>();
        int[] previous = Array.Empty<int>();
        int previousBottom = int.MinValue;
        foreach (var band in bands)
        {
            if (band.Top != previousBottom && previous.Length > 0)
            {
                EmitRow(data, previousBottom, previous, Array.Empty<int>());
                previous = Array.Empty<int>();
            }
            EmitRow(data, band.Top, previous, band.Spans);
            previous = band.Spans;
            previousBottom = band.Bottom;
        }
        EmitRow(data, previousBottom, previous, Array.Empty<int>());
        data.Add(0x7FFF);
        return data.ToArray();
    }

    // The region's inversion points (x, y): where a pixel's inside-ness differs from the XOR of its left, upper
    // and upper-left neighbours.
    internal IEnumerable<(int x, int y)> InversionPoints()
    {
        int[] previous = Array.Empty<int>();
        int previousBottom = int.MinValue;
        foreach (var band in bands)
        {
            if (band.Top != previousBottom && previous.Length > 0)
            {
                foreach (var x in Toggles(previous, Array.Empty<int>()))
                {
                    yield return (x, previousBottom);
                }

                previous = Array.Empty<int>();
            }
            foreach (var x in Toggles(previous, band.Spans))
            {
                yield return (x, band.Top);
            }

            previous = band.Spans;
            previousBottom = band.Bottom;
        }
        foreach (var x in Toggles(previous, Array.Empty<int>()))
        {
            yield return (x, previousBottom);
        }
    }

    private static SortedSet<int> Toggles(int[] before, int[] after)
    {
        var toggles = new SortedSet<int>(before);
        foreach (var x in after)
        {
            if (!toggles.Remove(x))
            {
                toggles.Add(x);
            }
        }

        return toggles;
    }

    private static void EmitRow(List<short> data, int y, int[] before, int[] after)
    {
        var toggles = new SortedSet<int>(before);
        foreach (var x in after)
        {
            if (!toggles.Remove(x))
            {
                toggles.Add(x);
            }
        }

        // 0x7FFF ends a row and the region: the edges there are left to the rgnBBox (see FromQuickDrawData).
        toggles.Remove(short.MaxValue);
        if (toggles.Count == 0 || y == short.MaxValue)
        {
            return;
        }

        data.Add((short)y);
        foreach (var x in toggles)
        {
            data.Add((short)x);
        }

        data.Add(0x7FFF);
    }

    /// <summary>Whether pixel (<paramref name="x"/>, <paramref name="y"/>) is in the region (QuickDraw <c>PtInRgn</c>).</summary>
    public bool Contains(int x, int y)
    {
        foreach (var b in bands)
        {
            if (y < b.Top)
            {
                return false;
            }

            if (y >= b.Bottom)
            {
                continue;
            }

            for (int i = 0; i < b.Spans.Length; i += 2)
            {
                if (x >= b.Spans[i] && x < b.Spans[i + 1])
                {
                    return true;
                }
            }

            return false;
        }
        return false;
    }

    // The region as disjoint rectangles, top to bottom then left to right.
    internal IEnumerable<PictRect> Rectangles()
    {
        foreach (var b in bands)
        {
            for (int i = 0; i < b.Spans.Length; i += 2)
            {
                yield return new PictRect(b.Top, b.Spans[i], b.Bottom, b.Spans[i + 1]);
            }
        }
    }

    /// <summary>The region moved by (<paramref name="dh"/>, <paramref name="dv"/>) (QuickDraw <c>OffsetRgn</c>).</summary>
    public Region Offset(int dh, int dv)
    {
        if (dh == 0 && dv == 0)
        {
            return this;
        }

        return new Region(bands.Select(b => new Band(b.Top + dv, b.Bottom + dv, b.Spans.Select(x => x + dh).ToArray())).ToArray());
    }

    /// <summary>The pixels in either region (<c>UnionRgn</c>).</summary>
    public Region Union(Region other) => Combine(this, other, (a, b) => a || b);
    /// <summary>The pixels in both regions (<c>SectRgn</c>).</summary>
    public Region Intersect(Region other) => Combine(this, other, (a, b) => a && b);
    /// <summary>The pixels in this region and not in <paramref name="other"/> (<c>DiffRgn</c>).</summary>
    public Region Difference(Region other) => Combine(this, other, (a, b) => a && !b);
    /// <summary>The pixels in exactly one of the regions (<c>XorRgn</c>).</summary>
    public Region Xor(Region other) => Combine(this, other, (a, b) => a != b);

    // QuickDraw InsetRgn: every span shrinks by dh at both ends (grows when negative, merging), then every
    // vertical run by dv — a separable erosion/dilation (Executor rhtopandinseth + hinset). A region inset to
    // nothing is empty.
    /// <summary>The region shrunk by <paramref name="dh"/> and <paramref name="dv"/> on every side, or grown when negative (<c>InsetRgn</c>).</summary>
    public Region Inset(int dh, int dv)
    {
        if (IsEmpty)
        {
            return this;
        }

        var horizontal = new List<Band>();
        foreach (var b in bands)
        {
            var spans = InsetSpans(b.Spans, dh);
            if (spans.Length > 0)
            {
                Append(horizontal, b.Top, b.Bottom, spans);
            }
        }
        var h = new Region(horizontal.ToArray());
        if (dv == 0 || h.IsEmpty)
        {
            return h;
        }

        return dv < 0 ? h.DilateVertically(-dv) : h.ErodeVertically(dv);
    }

    private static int[] InsetSpans(int[] spans, int d)
    {
        var result = new List<int>(spans.Length);
        for (int i = 0; i < spans.Length; i += 2)
        {
            int x0 = spans[i] + d, x1 = spans[i + 1] - d;
            if (x0 >= x1)
            {
                continue;
            }

            if (result.Count > 0 && x0 <= result[^1])
            {
                result[^1] = Math.Max(result[^1], x1);   // grown spans that now touch merge
            }
            else
            {
                result.Add(x0);
                result.Add(x1);
            }
        }
        return result.ToArray();
    }

    // Each band spans x-ranges over [top, bottom); dilating vertically by d extends it to [top - d, bottom + d).
    private Region DilateVertically(int d)
    {
        // The dilated bands are united in pairs, then the pairs, so that each takes part in as many unions as there are
        // rounds, not one union for every band after it.
        var parts = new List<Region>(bands.Length);
        foreach (var b in bands)
        {
            parts.Add(new Region(new[] { new Band(b.Top - d, b.Bottom + d, b.Spans) }));
        }

        while (parts.Count > 1)
        {
            int count = 0;
            for (int i = 0; i < parts.Count; i += 2)
            {
                parts[count++] = i + 1 < parts.Count ? parts[i].Union(parts[i + 1]) : parts[i];
            }

            parts.RemoveRange(count, parts.Count - count);
        }

        return parts.Count == 0 ? Empty : parts[0];
    }

    // Erosion is the complement of the dilated complement (within a frame d larger than the region).
    private Region ErodeVertically(int d)
    {
        var r = Bounds;
        var frame = FromRect(new PictRect(r.Top - d - 1, r.Left, r.Bottom + d + 1, r.Right));
        var complement = frame.Difference(this);
        return frame.Difference(complement.DilateVertically(d)).Intersect(this);
    }

    private static Region Combine(Region a, Region b, Func<bool, bool, bool> op)
    {
        var ys = new SortedSet<int>();
        foreach (var band in a.bands)
        {
            ys.Add(band.Top);
            ys.Add(band.Bottom);
        }
        foreach (var band in b.bands)
        {
            ys.Add(band.Top);
            ys.Add(band.Bottom);
        }
        var result = new List<Band>();
        int? previous = null;
        int ia = 0, ib = 0;
        var work = PictureWork.Current;
        foreach (var y in ys)
        {
            if (previous is int top)
            {
                while (ia < a.bands.Length && a.bands[ia].Bottom <= top)
                {
                    ia++;
                }

                while (ib < b.bands.Length && b.bands[ib].Bottom <= top)
                {
                    ib++;
                }

                var sa = ia < a.bands.Length && a.bands[ia].Top <= top ? a.bands[ia].Spans : Array.Empty<int>();
                var sb = ib < b.bands.Length && b.bands[ib].Top <= top ? b.bands[ib].Spans : Array.Empty<int>();
                // A band and its ends cost several pixels' worth.
                work?.Spend(8L * (4 + sa.Length + sb.Length));
                var spans = CombineSpans(sa, sb, op);
                if (spans.Length > 0)
                {
                    Append(result, top, y, spans);
                }
            }
            previous = y;
        }
        return new Region(result.ToArray());
    }

    private static int[] CombineSpans(int[] a, int[] b, Func<bool, bool, bool> op)
    {
        var result = new List<int>();
        int i = 0, j = 0;
        bool inA = false, inB = false, inside = false;
        while (i < a.Length || j < b.Length)
        {
            int x = Math.Min(i < a.Length ? a[i] : int.MaxValue, j < b.Length ? b[j] : int.MaxValue);
            while (i < a.Length && a[i] == x)
            {
                inA = !inA;
                i++;
            }
            while (j < b.Length && b[j] == x)
            {
                inB = !inB;
                j++;
            }
            bool now = op(inA, inB);
            if (now != inside)
            {
                result.Add(x);
                inside = now;
            }
        }
        return result.ToArray();
    }

    // Adds a band, merging it with the previous one when they touch and have identical spans.
    private static void Append(List<Band> bands, int top, int bottom, int[] spans)
    {
        if (bottom <= top || spans.Length == 0)
        {
            return;
        }

        if (bands.Count > 0)
        {
            var last = bands[^1];
            if (last.Bottom == top && last.Spans.AsSpan().SequenceEqual(spans))
            {
                bands[^1] = new Band(last.Top, bottom, last.Spans);
                return;
            }
        }
        bands.Add(new Band(top, bottom, spans));
    }

    /// <inheritdoc/>
    public override string ToString() => IsEmpty ? "Region(empty)" : $"Region({Bounds}, {bands.Length} bands)";
}
