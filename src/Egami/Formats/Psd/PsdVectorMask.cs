using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Egami.Formats.Psd;

/// <summary>
/// A layer's vector mask (vmsk or vsms), rasterized: the path records of the specification's "Path resource format" (subpath
/// length records, Bézier knots in signed 8.24 fractions of the canvas's height and width, the initial fill rule), filled
/// with the non-zero rule and antialiased (sixteen sub-scanlines a row, exact coverage across), the subpaths combined by the
/// shape operation Photoshop keeps in each length record (union, subtract, intersect, exclude), as psd-tools reads it.
/// </summary>
internal static class PsdVectorMask
{
    private const int SubScanlines = 16;

    // What one crossing of an edge by a sub-scanline costs, in the pixels the work budget counts: it is sorted and spanned.
    internal const int CrossingWork = 32;

    /// <summary>
    /// Returns the mask's coverage, 0 to 1, a value a canvas pixel (width × height of them, in an array rented from the shared
    /// pool, which the caller returns), or <see langword="null"/> when the mask is disabled or its data is unreadable. An inverted
    /// mask comes back inverted.
    /// </summary>
    /// <param name="data">The block's data.</param>
    /// <param name="width">The canvas width.</param>
    /// <param name="height">The canvas height.</param>
    /// <param name="charge">Called with the work about to be done, in pixels; it throws to stop.</param>
    /// <param name="maxBytes">The memory the path's line segments may take.</param>
    public static float[]? Rasterize(ReadOnlySpan<byte> data, int width, int height, Action<long>? charge = null, long maxBytes = long.MaxValue)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(data) != 3)
        {
            return null;
        }

        uint flags = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if ((flags & 4) != 0)
        {
            return null;
        }

        List<(int Operation, List<List<Knot>> Paths)> groups = [];
        bool startFilled = false;
        List<Knot>? current = null;
        int remaining = 0;
        for (int at = 8; at + 26 <= data.Length; at += 26)
        {
            ReadOnlySpan<byte> record = data.Slice(at, 26);
            int selector = BinaryPrimitives.ReadUInt16BigEndian(record);
            switch (selector)
            {
                case 0 or 3:
                    {
                        remaining = BinaryPrimitives.ReadUInt16BigEndian(record[2..]);
                        int operation = BinaryPrimitives.ReadInt16BigEndian(record[4..]);
                        current = [];
                        if (operation == -1 && groups.Count > 0)
                        {
                            groups[^1].Paths.Add(current);
                        }
                        else
                        {
                            groups.Add((operation, [current]));
                        }

                        break;
                    }

                case 1 or 2 or 4 or 5 when current is not null && remaining > 0:
                    current.Add(new Knot(Point(record[2..], width, height), Point(record[10..], width, height), Point(record[18..], width, height)));
                    remaining--;
                    break;
                case 8:
                    startFilled = BinaryPrimitives.ReadUInt16BigEndian(record[2..]) != 0;
                    break;
            }
        }

        int count = width * height;
        charge?.Invoke(count);
        float[] mask = ArrayPool<float>.Shared.Rent(count);
        float[] plane = ArrayPool<float>.Shared.Rent(count);
        bool done = false;
        try
        {
            Combine(groups, startFilled, mask, plane, width, height, charge, maxBytes);
            if ((flags & 1) != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    mask[i] = 1 - mask[i];
                }
            }

            done = true;
            return mask;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(plane);
            if (!done)
            {
                ArrayPool<float>.Shared.Return(mask);
            }
        }
    }

    /// <summary>
    /// Combines the subpath groups into <paramref name="mask"/>, each over no more of the canvas than its operation changes: a
    /// file may hold very many groups.
    /// </summary>
    private static void Combine(
        List<(int Operation, List<List<Knot>> Paths)> groups, bool startFilled, float[] mask, float[] plane, int width, int height, Action<long>? charge, long maxBytes)
    {
        bool filled = startFilled && groups.Count == 0;
        Array.Fill(mask, filled ? 1f : 0f, 0, width * height);

        // The mask is 0 outside this.
        Box used = filled ? new Box(0, 0, width, height) : default;
        List<Edge> edges = [];
        bool first = true;
        double[] coverage = new double[width + 1]; // One for every group: a file may hold very many.
        foreach ((int operation, List<List<Knot>> paths) in groups)
        {
            Box box = Edges(paths, edges, width, height, maxBytes);
            if (first && operation is 2 or 3)
            {
                // Taking from nothing starts from everything.
                charge?.Invoke((long)width * height);
                for (int i = 0; i < width * height; i++)
                {
                    mask[i] = 1 - mask[i];
                }

                used = new Box(0, 0, width, height);
            }

            first = false;
            if (operation == 3)
            {
                // Nothing stays outside the group.
                Box kept = used.Intersect(box);
                if (kept != used)
                {
                    charge?.Invoke(used.Area);
                    for (int y = used.Top; y < used.Bottom; y++)
                    {
                        Span<float> row = mask.AsSpan(y * width, width);
                        if (y < kept.Top || y >= kept.Bottom)
                        {
                            row[used.Left..used.Right].Clear();
                        }
                        else
                        {
                            row[used.Left..kept.Left].Clear();
                            row[kept.Right..used.Right].Clear();
                        }
                    }

                    used = kept;
                }

                box = kept;
            }

            if (box.Area == 0)
            {
                continue;
            }

            charge?.Invoke(box.Area + (Crossings(edges, height) * CrossingWork));
            for (int y = box.Top; y < box.Bottom; y++)
            {
                plane.AsSpan((y * width) + box.Left, box.Right - box.Left).Clear();
            }

            Fill(edges, plane, coverage, width, box, charge);
            for (int y = box.Top; y < box.Bottom; y++)
            {
                for (int i = (y * width) + box.Left; i < (y * width) + box.Right; i++)
                {
                    float m = mask[i], p = plane[i];
                    mask[i] = operation switch
                    {
                        0 => m + p - (2 * m * p),
                        2 => Math.Max(0, m - p),
                        3 => m * p,
                        _ => m + p - (m * p),
                    };
                }
            }

            if (operation is not (2 or 3))
            {
                used = used.Union(box);
            }
        }
    }

    /// <summary>
    /// Returns the bounds of the mask's path in canvas pixels (left, top, right, bottom: the hull of its knots and control
    /// points), or <see langword="null"/> when it has no knots or its data is unreadable.
    /// </summary>
    public static (double Left, double Top, double Right, double Bottom)? Bounds(ReadOnlySpan<byte> data, int width, int height)
    {
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(data) != 3)
        {
            return null;
        }

        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (int at = 8; at + 26 <= data.Length; at += 26)
        {
            ReadOnlySpan<byte> record = data.Slice(at, 26);
            if (BinaryPrimitives.ReadUInt16BigEndian(record) is 1 or 2 or 4 or 5)
            {
                for (int p = 2; p < 26; p += 8)
                {
                    (double x, double y) = Point(record[p..], width, height);
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return right >= left && bottom >= top ? (left, top, right, bottom) : null;
    }

    private static (double X, double Y) Point(ReadOnlySpan<byte> bytes, int width, int height)
    {
        double y = BinaryPrimitives.ReadInt32BigEndian(bytes) / 16777216.0 * height;
        double x = BinaryPrimitives.ReadInt32BigEndian(bytes[4..]) / 16777216.0 * width;
        return (x, y);
    }

    /// <summary>
    /// Flattens the closed outlines of <paramref name="paths"/> into <paramref name="edges"/>, those that cross the canvas's
    /// rows, sorted by their tops. Returns the part of the canvas they can fill.
    /// </summary>
    private static Box Edges(List<List<Knot>> paths, List<Edge> edges, int width, int height, long maxBytes)
    {
        edges.Clear();
        foreach (List<Knot> path in paths)
        {
            if (path.Count < 2)
            {
                continue;
            }

            for (int i = 0; i < path.Count; i++)
            {
                Knot a = path[i], b = path[(i + 1) % path.Count];
                Flatten(a.Anchor, a.Leaving, b.Preceding, b.Anchor, width, height, edges);
                long bytes = (long)edges.Count * Unsafe.SizeOf<Edge>();
                if (bytes > maxBytes)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), maxBytes, bytes);
                }
            }
        }

        if (edges.Count == 0)
        {
            return default;
        }

        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (Edge e in edges)
        {
            left = Math.Min(left, Math.Min(e.X0, e.X1));
            right = Math.Max(right, Math.Max(e.X0, e.X1));
            top = Math.Min(top, e.Top);
            bottom = Math.Max(bottom, e.Bottom);
        }

        edges.Sort((a, b) => a.Top.CompareTo(b.Top));
        Box box = new(
            (int)Math.Clamp(Math.Floor(left), 0, width), (int)Math.Clamp(Math.Floor(top), 0, height),
            (int)Math.Clamp(Math.Ceiling(right), 0, width), (int)Math.Clamp(Math.Ceiling(bottom), 0, height));
        return box.Area == 0 ? default : box;
    }

    /// <summary>Returns how many times the sub-scanlines cross the edges, which is what filling them costs.</summary>
    private static long Crossings(List<Edge> edges, int height)
    {
        double rows = 0;
        foreach (Edge e in edges)
        {
            rows += Math.Min(e.Bottom, height) - Math.Max(e.Top, 0);
        }

        return (long)(rows * SubScanlines);
    }

    /// <summary>Fills <paramref name="edges"/> with the non-zero rule into <paramref name="plane"/> within <paramref name="box"/>, antialiased.</summary>
    private static void Fill(List<Edge> edges, float[] plane, double[] row, int width, Box box, Action<long>? charge)
    {
        List<(double X, int Winding)> crossings = [];
        List<Edge> active = [];
        int next = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        {
            charge?.Invoke(0); // The work was counted above; this is where a cancelled flattening stops.
            row.AsSpan(box.Left, box.Right + 1 - box.Left).Clear();
            bool any = false;
            for (int k = 0; k < SubScanlines; k++)
            {
                double sy = y + ((k + 0.5) / SubScanlines);
                while (next < edges.Count && edges[next].Top <= sy)
                {
                    active.Add(edges[next++]);
                }

                active.RemoveAll(e => e.Bottom <= sy);
                crossings.Clear();
                foreach (Edge e in active)
                {
                    if (e.Top <= sy && sy < e.Bottom)
                    {
                        crossings.Add((e.X0 + ((sy - e.Y0) * (e.X1 - e.X0) / (e.Y1 - e.Y0)), e.Y1 > e.Y0 ? 1 : -1));
                    }
                }

                if (crossings.Count < 2)
                {
                    continue;
                }

                crossings.Sort((a, b) => a.X.CompareTo(b.X));
                int winding = 0;
                for (int c = 0; c < crossings.Count - 1; c++)
                {
                    winding += crossings[c].Winding;
                    if (winding != 0)
                    {
                        Span(row, crossings[c].X, crossings[c + 1].X, box.Right);
                        any = true;
                    }
                }
            }

            if (!any)
            {
                continue;
            }

            int at = y * width;
            for (int x = box.Left; x < box.Right; x++)
            {
                plane[at + x] = (float)Math.Clamp(row[x], 0, 1);
            }
        }
    }

    /// <summary>Adds one sub-scanline's span from <paramref name="x0"/> to <paramref name="x1"/> to the row's coverage, exactly across pixels.</summary>
    private static void Span(double[] row, double x0, double x1, int width)
    {
        const double weight = 1.0 / SubScanlines;
        x0 = Math.Clamp(x0, 0, width);
        x1 = Math.Clamp(x1, 0, width);
        if (x1 <= x0)
        {
            return;
        }

        int i0 = (int)x0, i1 = (int)x1;
        if (i0 == i1)
        {
            row[i0] += (x1 - x0) * weight;
            return;
        }

        row[i0] += (i0 + 1 - x0) * weight;
        for (int i = i0 + 1; i < i1; i++)
        {
            row[i] += weight;
        }

        if (i1 < width)
        {
            row[i1] += (x1 - i1) * weight;
        }
    }

    /// <summary>
    /// Flattens a cubic Bézier into line segments, more of them the longer its control polygon, keeping those that cross the
    /// canvas's rows. A curve wholly to one side of the canvas fills as its chord does.
    /// </summary>
    private static void Flatten(
        (double X, double Y) p0, (double X, double Y) p1, (double X, double Y) p2, (double X, double Y) p3, int width, int height, List<Edge> edges)
    {
        if (Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)) <= 0 || Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)) >= height)
        {
            return;
        }

        if (Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)) <= 0 || Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)) >= width)
        {
            Keep(p0, p3);
            return;
        }

        double length = Distance(p0, p1) + Distance(p1, p2) + Distance(p2, p3);
        int steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(length) * 2), 1, 256);
        (double X, double Y) previous = p0;
        for (int i = 1; i <= steps; i++)
        {
            double t = (double)i / steps, u = 1 - t;
            double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            (double X, double Y) point = ((a * p0.X) + (b * p1.X) + (c * p2.X) + (d * p3.X), (a * p0.Y) + (b * p1.Y) + (c * p2.Y) + (d * p3.Y));
            Keep(previous, point);
            previous = point;
        }

        void Keep((double X, double Y) from, (double X, double Y) to)
        {
            if (from.Y != to.Y && Math.Max(from.Y, to.Y) > 0 && Math.Min(from.Y, to.Y) < height)
            {
                edges.Add(new Edge(from.X, from.Y, to.X, to.Y));
            }
        }

        static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }

    /// <summary>A path point: the control point before it, the anchor and the control point after it, in pixels.</summary>
    private readonly record struct Knot((double X, double Y) Preceding, (double X, double Y) Anchor, (double X, double Y) Leaving);

    /// <summary>A part of the canvas, in pixels.</summary>
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public long Area => Right > Left && Bottom > Top ? (long)(Right - Left) * (Bottom - Top) : 0;

        public Box Intersect(Box other)
        {
            Box both = new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
            return both.Area == 0 ? default : both;
        }

        public Box Union(Box other) => Area == 0 ? other : other.Area == 0 ? this
            : new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
    }

    private readonly record struct Edge(double X0, double Y0, double X1, double Y1)
    {
        public double Top => Math.Min(Y0, Y1);

        public double Bottom => Math.Max(Y0, Y1);
    }
}
