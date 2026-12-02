using System.Buffers;
using System.Numerics;

using Egami.Operations.Scopes;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// A mask read as a hole for inpainting: coverage, 0 to 255, over the box around it (any coverage above 0 reads as at least 1),
/// grown when asked, then cut into runs of hole pixels along rows and grouped into 8-connected parts by union-find. Every hole
/// pixel has an index, run by run in row order, into the buffer of filled values. Arrays come from the shared pool.
/// </summary>
internal sealed class HoleMap : IDisposable
{
    private int[] _parent = [];

    private HoleMap()
    {
    }

    /// <summary>Gets the box around the hole, in the image's coordinates; run and part coordinates are relative to it.</summary>
    internal Rect Box { get; private set; }

    /// <summary>Gets the coverage of each pixel of the box, row by row.</summary>
    internal byte[] Coverage { get; private set; } = [];

    /// <summary>Gets the number of hole pixels.</summary>
    internal int HoleCount { get; private set; }

    /// <summary>Gets the number of runs.</summary>
    internal int RunCount { get; private set; }

    /// <summary>Gets each run's row.</summary>
    internal int[] RunY { get; private set; } = [];

    /// <summary>Gets each run's first column.</summary>
    internal int[] RunX0 { get; private set; } = [];

    /// <summary>Gets the column after each run's last.</summary>
    internal int[] RunX1 { get; private set; } = [];

    /// <summary>Gets the index of each run's first hole pixel.</summary>
    internal int[] RunStart { get; private set; } = [];

    /// <summary>Gets the part each run belongs to.</summary>
    internal int[] RunComponent { get; private set; } = [];

    /// <summary>Gets, for each row of the box and one past the last, its first run.</summary>
    internal int[] RowFirst { get; private set; } = [];

    /// <summary>Gets the number of 8-connected parts.</summary>
    internal int Components { get; private set; }

    /// <summary>Gets the runs of each part, part by part, in row order.</summary>
    internal int[] PartRuns { get; private set; } = [];

    /// <summary>Gets, for each part and one past the last, its first entry in <see cref="PartRuns"/>.</summary>
    internal int[] PartFirst { get; private set; } = [];

    /// <summary>Gets each part's left column.</summary>
    internal int[] PartX0 { get; private set; } = [];

    /// <summary>Gets each part's top row.</summary>
    internal int[] PartY0 { get; private set; } = [];

    /// <summary>Gets the column after each part's right column.</summary>
    internal int[] PartX1 { get; private set; } = [];

    /// <summary>Gets the row after each part's bottom row.</summary>
    internal int[] PartY1 { get; private set; } = [];

    /// <summary>Reads <paramref name="coverage"/> over an image of <paramref name="width"/> by <paramref name="height"/>.</summary>
    internal static HoleMap Build(MaskCoverage coverage, int width, int height, int grow, CancellationToken cancellationToken)
    {
        HoleMap map = new();
        Rect bounds = coverage.Bounds;
        if (bounds.IsEmpty)
        {
            return map;
        }

        Rect box = new Rect(bounds.X - grow, bounds.Y - grow, bounds.Width + (2 * grow), bounds.Height + (2 * grow)).Intersect(new Rect(0, 0, width, height));
        if (box.IsEmpty)
        {
            return map;
        }

        map.Box = box;
        map.Coverage = Read(coverage, box, cancellationToken);
        if (grow > 0)
        {
            byte[] grown = Grow(map.Coverage, box.Width, box.Height, grow, cancellationToken);
            ArrayPool<byte>.Shared.Return(map.Coverage);
            map.Coverage = grown;
        }

        map.FindRuns();
        if (map.RunCount > 0)
        {
            map.Group();
        }

        return map;
    }

    public void Dispose()
    {
        Return(Coverage);
        Return(RunY);
        Return(RunX0);
        Return(RunX1);
        Return(RunStart);
        Return(RunComponent);
        Return(RowFirst);
        Return(PartRuns);
        Return(PartFirst);
        Return(PartX0);
        Return(PartY0);
        Return(PartX1);
        Return(PartY1);
        Return(_parent);
    }

    private static void Return<T>(T[] array)
    {
        if (array.Length > 0)
        {
            ArrayPool<T>.Shared.Return(array);
        }
    }

    private static T[] Rent<T>(int length) => ArrayPool<T>.Shared.Rent(Math.Max(length, 1));

    /// <summary>Reads the box's coverage; float masks round up, so any coverage above 0 makes a hole.</summary>
    private static byte[] Read(MaskCoverage coverage, Rect box, CancellationToken cancellationToken)
    {
        byte[] bytes = Rent<byte>(box.Width * box.Height);
        if (coverage.Source.Layout.ChannelType == PixelChannelType.Unorm8)
        {
            for (int y = 0; y < box.Height; y++)
            {
                coverage.Row8(box.Y + y, box.X, bytes.AsSpan(y * box.Width, box.Width));
            }

            return bytes;
        }

        float[] row = ArrayPool<float>.Shared.Rent(box.Width);
        try
        {
            for (int y = 0; y < box.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Span<float> values = row.AsSpan(0, box.Width);
                coverage.RowFloat(box.Y + y, box.X, values);
                Span<byte> target = bytes.AsSpan(y * box.Width, box.Width);
                for (int x = 0; x < values.Length; x++)
                {
                    float v = values[x];
                    target[x] = v > 0 ? (byte)Math.Max(1, (int)((v * 255) + 0.5f)) : (byte)0;
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(row);
        }

        return bytes;
    }

    /// <summary>
    /// Dilates the coverage by a disc of radius <paramref name="grow"/>: each pixel takes the highest coverage within that distance.
    /// Each run of equal coverage stamps one span per row of the disc.
    /// </summary>
    private static byte[] Grow(byte[] coverage, int width, int height, int grow, CancellationToken cancellationToken)
    {
        byte[] grown = Rent<byte>(width * height);
        coverage.AsSpan(0, width * height).CopyTo(grown);
        Span<int> reach = stackalloc int[(2 * grow) + 1];
        for (int dy = -grow; dy <= grow; dy++)
        {
            reach[dy + grow] = (int)Math.Sqrt((grow * grow) - (dy * dy));
        }

        for (int y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> row = coverage.AsSpan(y * width, width);
            int x = 0;
            while (x < width)
            {
                int start = row[x..].IndexOfAnyExcept((byte)0);
                if (start < 0)
                {
                    break;
                }

                x += start;
                byte value = row[x];
                int end = x + 1;
                while (end < width && row[end] == value)
                {
                    end++;
                }

                for (int dy = Math.Max(-grow, -y); dy <= Math.Min(grow, height - 1 - y); dy++)
                {
                    int r = reach[dy + grow], from = Math.Max(x - r, 0), to = Math.Min(end + r, width);
                    Raise(grown.AsSpan(((y + dy) * width) + from, to - from), value);
                }

                x = end;
            }
        }

        return grown;
    }

    /// <summary>Raises each value of <paramref name="span"/> to at least <paramref name="value"/>.</summary>
    private static void Raise(Span<byte> span, byte value)
    {
        if (value == 255)
        {
            span.Fill(255);
            return;
        }

        int i = 0;
        if (Vector.IsHardwareAccelerated && span.Length >= Vector<byte>.Count)
        {
            Vector<byte> v = new(value);
            for (; i + Vector<byte>.Count <= span.Length; i += Vector<byte>.Count)
            {
                Span<byte> chunk = span.Slice(i, Vector<byte>.Count);
                Vector.Max(new Vector<byte>(chunk), v).CopyTo(chunk);
            }
        }

        for (; i < span.Length; i++)
        {
            span[i] = Math.Max(span[i], value);
        }
    }

    /// <summary>Cuts the hole into runs along rows and numbers its pixels.</summary>
    private void FindRuns()
    {
        int width = Box.Width, height = Box.Height, count = 0, holes = 0;
        int capacity = Math.Max(16, height);
        RunY = Rent<int>(capacity);
        RunX0 = Rent<int>(capacity);
        RunX1 = Rent<int>(capacity);
        RunStart = Rent<int>(capacity);
        RowFirst = Rent<int>(height + 1);
        for (int y = 0; y < height; y++)
        {
            RowFirst[y] = count;
            ReadOnlySpan<byte> row = Coverage.AsSpan(y * width, width);
            int x = 0;
            while (x < width)
            {
                int start = row[x..].IndexOfAnyExcept((byte)0);
                if (start < 0)
                {
                    break;
                }

                x += start;
                int length = row[x..].IndexOf((byte)0);
                int end = length < 0 ? width : x + length;
                if (count == RunY.Length)
                {
                    RunY = Larger(RunY, count);
                    RunX0 = Larger(RunX0, count);
                    RunX1 = Larger(RunX1, count);
                    RunStart = Larger(RunStart, count);
                }

                RunY[count] = y;
                RunX0[count] = x;
                RunX1[count] = end;
                RunStart[count] = holes;
                holes += end - x;
                count++;
                x = end;
            }
        }

        RowFirst[height] = count;
        RunCount = count;
        HoleCount = holes;
    }

    private static int[] Larger(int[] array, int count)
    {
        int[] larger = ArrayPool<int>.Shared.Rent(count * 2);
        array.AsSpan(0, count).CopyTo(larger);
        ArrayPool<int>.Shared.Return(array);
        return larger;
    }

    /// <summary>Joins runs that touch, sideways or at a corner, into parts, numbered in order of their first run.</summary>
    private void Group()
    {
        int runs = RunCount;
        _parent = Rent<int>(runs);
        for (int r = 0; r < runs; r++)
        {
            _parent[r] = r;
        }

        for (int y = 1; y < Box.Height; y++)
        {
            int a = RowFirst[y - 1], aEnd = RowFirst[y], b = RowFirst[y], bEnd = RowFirst[y + 1];
            while (a < aEnd && b < bEnd)
            {
                // Runs [a0, a1) and [b0, b1) on neighbouring rows touch when they overlap or meet at a corner.
                if (RunX0[a] <= RunX1[b] && RunX0[b] <= RunX1[a])
                {
                    Union(a, b);
                }

                if (RunX1[a] < RunX1[b])
                {
                    a++;
                }
                else
                {
                    b++;
                }
            }
        }

        RunComponent = Rent<int>(runs);
        int parts = 0;
        for (int r = 0; r < runs; r++)
        {
            int root = Find(r);
            RunComponent[r] = root == r ? parts++ : RunComponent[root];
        }

        Components = parts;
        PartFirst = Rent<int>(parts + 1);
        PartX0 = Rent<int>(parts);
        PartY0 = Rent<int>(parts);
        PartX1 = Rent<int>(parts);
        PartY1 = Rent<int>(parts);
        PartRuns = Rent<int>(runs);
        PartFirst.AsSpan(0, parts + 1).Clear();
        PartX0.AsSpan(0, parts).Fill(int.MaxValue);
        PartY0.AsSpan(0, parts).Fill(int.MaxValue);
        PartX1.AsSpan(0, parts).Fill(int.MinValue);
        PartY1.AsSpan(0, parts).Fill(int.MinValue);
        for (int r = 0; r < runs; r++)
        {
            int c = RunComponent[r];
            PartFirst[c + 1]++;
            PartX0[c] = Math.Min(PartX0[c], RunX0[r]);
            PartX1[c] = Math.Max(PartX1[c], RunX1[r]);
            PartY0[c] = Math.Min(PartY0[c], RunY[r]);
            PartY1[c] = Math.Max(PartY1[c], RunY[r] + 1);
        }

        for (int c = 0; c < parts; c++)
        {
            PartFirst[c + 1] += PartFirst[c];
        }

        // Counting sort into PartRuns, using _parent as each part's next free slot.
        for (int c = 0; c < parts; c++)
        {
            _parent[c] = PartFirst[c];
        }

        for (int r = 0; r < runs; r++)
        {
            PartRuns[_parent[RunComponent[r]]++] = r;
        }
    }

    private int Find(int r)
    {
        while (_parent[r] != r)
        {
            _parent[r] = _parent[_parent[r]];
            r = _parent[r];
        }

        return r;
    }

    private void Union(int a, int b)
    {
        int ra = Find(a), rb = Find(b);
        if (ra != rb)
        {
            // The lower run stays the root, so a part's root is its first run.
            if (ra < rb)
            {
                _parent[rb] = ra;
            }
            else
            {
                _parent[ra] = rb;
            }
        }
    }
}
