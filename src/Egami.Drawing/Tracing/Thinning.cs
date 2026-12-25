namespace Egami.Drawing.Tracing;

/// <summary>
/// Thins ink to an 8-connected skeleton one pixel wide, written from T. Y. Zhang and C. Y. Suen, "A fast parallel algorithm
/// for thinning digital patterns" (Communications of the ACM 27(3), 1984): two sub-iterations, each removing at once the border
/// pixels whose removal keeps the pattern connected and its ends, the first from the south-east and the second from the
/// north-west, until neither removes any. The method takes the end of a diagonal line two pixels wide for a border pixel and
/// then eats the whole line from its ends, so such an end is kept. The staircase corners the method leaves are then removed, so
/// every skeleton pixel along a line has exactly two neighbours.
/// </summary>
internal static class Thinning
{
    /// <summary>Returns the skeleton of <paramref name="ink"/> (1 for ink) as a new map, 1 on the skeleton.</summary>
    internal static byte[] Skeleton(ReadOnlySpan<byte> ink, int width, int height, CancellationToken cancellationToken)
    {
        byte[] map = ink.ToArray();

        // A sub-iteration can only remove a pixel whose neighbourhood changed since the same sub-iteration last looked at it,
        // which is one next to a removal of the last two; to begin with, one that has paper next to it. So the work grows with
        // the ink's area, not with its area times its thickness.
        List<int> boundary = [];
        for (int i = 0; i < map.Length; i++)
        {
            if (map[i] != 0 && Neighbours(map, width, height, i) != 0xFF)
            {
                boundary.Add(i);
            }
        }

        bool[] queued = new bool[map.Length];
        List<int> candidates = [], marked = [], previous = [];

        // Kept diagonal ends depend on pixels two steps away, so they are looked at again in every sub-iteration.
        HashSet<int> ends = [];
        for (int pass = 0, idle = 0; idle < 2; pass++)
        {
            if ((pass & 1) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            candidates.Clear();
            if (pass < 2)
            {
                foreach (int i in boundary)
                {
                    if (map[i] != 0)
                    {
                        queued[i] = true;
                        candidates.Add(i);
                    }
                }
            }

            foreach (int i in ends)
            {
                if (map[i] != 0 && !queued[i])
                {
                    queued[i] = true;
                    candidates.Add(i);
                }
            }

            AddNeighbours(map, width, height, previous, queued, candidates);
            AddNeighbours(map, width, height, marked, queued, candidates);

            // Each sub-iteration marks all the pixels it removes before removing any.
            (previous, marked) = (marked, previous);
            marked.Clear();
            foreach (int i in candidates)
            {
                queued[i] = false;
                if (Removable(map, width, height, i, pass & 1))
                {
                    if (EndsDiagonal(map, width, height, i))
                    {
                        ends.Add(i);
                    }
                    else
                    {
                        marked.Add(i);
                    }
                }
            }

            foreach (int i in marked)
            {
                map[i] = 0;
            }

            // The first two sub-iterations look at the whole boundary; a full iteration that removes nothing ends it.
            idle = marked.Count == 0 ? idle + 1 : 0;
        }

        RemoveStairs(map, width, height);
        return map;
    }

    /// <summary>Adds the ink next to the removed pixels to <paramref name="candidates"/>, each once.</summary>
    private static void AddNeighbours(byte[] map, int width, int height, List<int> removed, bool[] queued, List<int> candidates)
    {
        foreach (int i in removed)
        {
            int y = i / width, x = i - (y * width);
            for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
            {
                for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                {
                    int n = (ny * width) + nx;
                    if (map[n] != 0 && !queued[n])
                    {
                        queued[n] = true;
                        candidates.Add(n);
                    }
                }
            }
        }
    }

    /// <summary>The neighbours of pixel i, P2 (north) to P9 (north-west) clockwise as in the paper, as bits 0 to 7.</summary>
    internal static int Neighbours(byte[] map, int width, int height, int i)
    {
        int y = i / width, x = i - (y * width);
        if (x > 0 && x + 1 < width && y > 0 && y + 1 < height)
        {
            // Inside the image every neighbour is there to read.
            int up = i - width, down = i + width;
            return (map[up] != 0 ? 1 : 0) | (map[up + 1] != 0 ? 2 : 0) | (map[i + 1] != 0 ? 4 : 0) | (map[down + 1] != 0 ? 8 : 0)
                | (map[down] != 0 ? 16 : 0) | (map[down - 1] != 0 ? 32 : 0) | (map[i - 1] != 0 ? 64 : 0) | (map[up - 1] != 0 ? 128 : 0);
        }

        int bits = 0;
        for (int k = 0; k < 8; k++)
        {
            int nx = x + Dx[k], ny = y + Dy[k];
            if ((uint)nx < (uint)width && (uint)ny < (uint)height && map[(ny * width) + nx] != 0)
            {
                bits |= 1 << k;
            }
        }

        return bits;
    }

    /// <summary>The steps to P2 (north), P3, ..., P9 (north-west), clockwise on screen.</summary>
    internal static ReadOnlySpan<int> Dx => [0, 1, 1, 1, 0, -1, -1, -1];

    /// <summary>The steps to P2 (north), P3, ..., P9 (north-west), clockwise on screen.</summary>
    internal static ReadOnlySpan<int> Dy => [-1, -1, 0, 1, 1, 1, 0, -1];

    private static bool Removable(byte[] map, int width, int height, int i, int pass)
    {
        int p = Neighbours(map, width, height, i);
        int b = System.Numerics.BitOperations.PopCount((uint)p);
        if (b < 2 || b > 6)
        {
            return false;
        }

        // A: the 0 to 1 transitions round P2, P3, ..., P9, P2.
        int a = 0;
        for (int k = 0; k < 8; k++)
        {
            if ((p & (1 << k)) == 0 && (p & (1 << ((k + 1) & 7))) != 0)
            {
                a++;
            }
        }

        if (a != 1)
        {
            return false;
        }

        bool p2 = (p & 1) != 0, p4 = (p & 4) != 0, p6 = (p & 16) != 0, p8 = (p & 64) != 0;
        return pass == 0
            ? !(p2 && p4 && p6) && !(p4 && p6 && p8)
            : !(p2 && p4 && p8) && !(p2 && p6 && p8);
    }

    /// <summary>
    /// Whether pixel i ends a diagonal line two pixels wide: its only neighbours are one beside it and the one at the corner
    /// next to that, and the line goes on diagonally through the corner without widening.
    /// </summary>
    private static bool EndsDiagonal(byte[] map, int width, int height, int i)
    {
        int p = Neighbours(map, width, height, i);
        if (System.Numerics.BitOperations.PopCount((uint)p) != 2)
        {
            return false;
        }

        // The two neighbours as bit numbers: a side is even, a corner odd.
        int first = System.Numerics.BitOperations.TrailingZeroCount(p);
        int second = System.Numerics.BitOperations.Log2((uint)p);
        if (second - first is not (1 or 7))
        {
            return false;
        }

        (int side, int corner) = (first & 1) == 0 ? (first, second) : (second, first);
        int y = i / width, x = i - (y * width);
        int sx = Dx[side], sy = Dy[side], cx = Dx[corner], cy = Dy[corner];
        return IsInk(x + sx + cx, y + sy + cy) && IsInk(x + (2 * cx), y + (2 * cy)) && !IsInk(x + (2 * sx), y + (2 * sy));

        bool IsInk(int nx, int ny) => (uint)nx < (uint)width && (uint)ny < (uint)height && map[(ny * width) + nx] != 0;
    }

    /// <summary>
    /// Removes each pixel that only turns a staircase corner: two 4-neighbours at right angles, which touch each other at a
    /// corner, with nothing on the opposite side. Its neighbours stay connected through each other.
    /// </summary>
    private static void RemoveStairs(byte[] map, int width, int height)
    {
        for (int i = 0; i < map.Length; i++)
        {
            if (map[i] == 0)
            {
                continue;
            }

            int p = Neighbours(map, width, height, i);

            // Bits: 0 N, 1 NE, 2 E, 3 SE, 4 S, 5 SW, 6 W, 7 NW. For each pair of 4-neighbours at right angles, the three pixels on
            // the far side must be paper.
            if (Corner(p, 0, 2, 0b0111_0000) || Corner(p, 2, 4, 0b1100_0001) || Corner(p, 4, 6, 0b0000_0111) || Corner(p, 6, 0, 0b0001_1100))
            {
                map[i] = 0;
            }
        }
    }

    private static bool Corner(int p, int first, int second, int opposite)
    {
        return (p & (1 << first)) != 0 && (p & (1 << second)) != 0 && (p & opposite) == 0;
    }
}
