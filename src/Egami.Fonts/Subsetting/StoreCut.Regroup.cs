// The regrouping follows the idea of fontTools' VarStore optimize (fontTools/varLib/varStore.py, MIT): rows grouped by the width
// each column needs, and groups merged while that saves bytes.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Egami.Fonts.Subsetting;

internal sealed partial class StoreCut
{
    // Past these the rows are written as they were cut: the dense rows would take too much memory, or the widths of a row's
    // columns (2 bits each) would not fit a 64-bit key.
    private const long MaxRegroupCells = 1 << 22;
    private const int MaxRegroupRegions = 32;

    // Past this many groups a first pass gathers them (Gather) before every pair left is weighed (Merge), which takes time
    // with the square of the groups; past the most, the groups gathered are written unmerged.
    private const int GatherAbove = 32;
    private const int MaxMergedGroups = 256;

    // A set's header (row count, word count, region count) and its offset in the store.
    private const int SetOverhead = 10;

    /// <summary>
    /// Renumbers the variation index tables at <paramref name="at"/> in <paramref name="table"/> (each an outer and an inner
    /// index as <see cref="Add"/> gave them) to the rows' indexes in the written store: now when the store is written, else when
    /// <see cref="Write"/> writes it. Nothing to do for a store not read to regroup.
    /// </summary>
    public void Patch(byte[] table, List<int> at)
    {
        if (!_regroup || at.Count == 0)
        {
            return;
        }

        if (!_written)
        {
            (_patches ??= []).Add((table, [.. at]));
            return;
        }

        Renumber(table, at);
    }

    private void Renumber(byte[] table, IReadOnlyList<int> at)
    {
        if (_final is null)
        {
            return;
        }

        foreach (int p in at)
        {
            Span<byte> index = table.AsSpan(p, 4);
            int outer = BinaryPrimitives.ReadUInt16BigEndian(index), inner = BinaryPrimitives.ReadUInt16BigEndian(index[2..]);
            if (outer < _final.Length && inner < _final[outer].Length)
            {
                BinaryPrimitives.WriteUInt32BigEndian(index, _final[outer][inner]);
            }
        }
    }

    /// <summary>
    /// Writes the store regrouped: the distinct rows, over the written regions, grouped by the width each column needs (0, 1, 2 or
    /// 4 bytes), groups merged while a merge saves bytes, each group a set; sets <see cref="_final"/>. Null when the rows are too
    /// many or the regions too many to regroup.
    /// </summary>
    private byte[]? WriteRegrouped(int[][][] deltas, int[][]? regionsBySet, List<int>[] columns, int[] regionMap, bool[] used, int regionSpace, int regions)
    {
        int total = 0;
        foreach (int[][] set in deltas)
        {
            total += set.Length;
        }

        if (regions > MaxRegroupRegions || (long)total * Math.Max(regions, 1) > MaxRegroupCells)
        {
            return null;
        }

        // Every row dense over the written regions, the distinct ones first in order: a row equal to one before takes its id
        // and its slot is used again.
        int width = Math.Max(regions, 1);
        var dense = new int[total * width];
        var distinct = new Dictionary<int, int>(total, new DenseRows(dense, width));
        var of = new int[total];
        int count = 0, k = 0;
        for (int s = 0; s < deltas.Length; s++)
        {
            int[] regionsOf = regionsBySet?[s] ?? (_new[s].OldOuter == ZeroSet ? [] : _sets[_new[s].OldOuter].Regions);
            foreach (int[] row in deltas[s])
            {
                Span<int> slot = dense.AsSpan(count * width, width);
                slot.Clear();
                foreach (int c in columns[s])
                {
                    slot[regionMap[regionsOf[c]]] = row[c];
                }

                if (!distinct.TryGetValue(count, out int id))
                {
                    id = count++;
                    distinct.Add(id, id);
                }

                of[k++] = id;
            }
        }

        // Rows by their columns' widths, 2 bits a column: 0 for no delta, 1 for a byte, 2 for 16 bits, 3 for 32.
        var groupOf = new int[count];
        Dictionary<ulong, int>? byWidths = null;
        var widths = new List<ulong>();
        var rows = new List<int>();
        for (int id = 0; id < count; id++)
        {
            ulong key = 0;
            ReadOnlySpan<int> row = dense.AsSpan(id * width, width);
            for (int c = 0; c < row.Length; c++)
            {
                int v = row[c];
                ulong bits = v == 0 ? 0UL : v is >= sbyte.MinValue and <= sbyte.MaxValue ? 1UL : v is >= short.MinValue and <= short.MaxValue ? 2UL : 3UL;
                key |= bits << (2 * c);
            }

            // Few groups are looked for in order, many by their widths.
            int g = byWidths is null ? widths.IndexOf(key) : byWidths.GetValueOrDefault(key, -1);
            if (g < 0)
            {
                g = widths.Count;
                widths.Add(key);
                rows.Add(0);
                if (byWidths is not null)
                {
                    byWidths[key] = g;
                }
                else if (widths.Count == 16)
                {
                    byWidths = [];
                    for (int i = 0; i < widths.Count; i++)
                    {
                        byWidths[widths[i]] = i;
                    }
                }
            }

            groupOf[id] = g;
            rows[g]++;
        }

        int[] into = Gather(widths, rows);
        int keptCount = 0;
        var keptAt = new int[widths.Count];
        for (int g = 0; g < into.Length; g++)
        {
            if (into[g] == g)
            {
                keptAt[g] = keptCount++;
            }
        }

        if (keptCount is > 1 and <= MaxMergedGroups)
        {
            var kept = new int[keptCount];
            var keptWidths = new ulong[keptCount];
            var keptRows = new int[keptCount];
            for (int g = 0, i = 0; g < into.Length; g++)
            {
                if (into[g] == g)
                {
                    (kept[i], keptWidths[i], keptRows[i]) = (g, widths[g], rows[g]);
                    i++;
                }
            }

            int[] merged = Merge(keptWidths, keptRows);
            for (int i = 0; i < keptCount; i++)
            {
                widths[kept[i]] = keptWidths[i];
            }

            for (int g = 0; g < into.Length; g++)
            {
                into[g] = kept[merged[keptAt[into[g]]]];
            }
        }

        // Each group left a set, in the order of its first row, its rows in order; one past 65,535 rows split.
        var setOf = new int[widths.Count];
        Array.Fill(setOf, -1);
        var sets = new List<(ulong Widths, List<int> Rows)>();
        var index = new uint[count];
        for (int id = 0; id < count; id++)
        {
            int g = into[groupOf[id]];
            if (setOf[g] < 0 || sets[setOf[g]].Rows.Count == MaxSetRows)
            {
                setOf[g] = sets.Count;
                sets.Add((widths[g], []));
            }

            List<int> members = sets[setOf[g]].Rows;
            index[id] = ((uint)setOf[g] << 16) | (uint)members.Count;
            members.Add(id);
        }

        if (sets.Count > 0xFFFF)
        {
            return null;
        }

        _final = new uint[deltas.Length][];
        k = 0;
        for (int s = 0; s < deltas.Length; s++)
        {
            _final[s] = new uint[deltas[s].Length];
            for (int r = 0; r < deltas[s].Length; r++)
            {
                _final[s][r] = index[of[k++]];
            }
        }

        var w = new ByteWriter();
        WriteHeader(w, sets.Count, used, regionSpace, regions);
        Span<int> order = stackalloc int[MaxRegroupRegions];
        for (int s = 0; s < sets.Count; s++)
        {
            w.PatchU32(8 + (s * 4), (uint)w.Length);
            ulong key = sets[s].Widths;
            bool longWords = false;
            for (int c = 0; c < regions; c++)
            {
                longWords |= ((key >> (2 * c)) & 3) == 3;
            }

            // Word columns first, then the narrow ones, each by region.
            ulong word = longWords ? 3UL : 2UL;
            int n = 0;
            for (int c = 0; c < regions; c++)
            {
                if (((key >> (2 * c)) & 3) >= word)
                {
                    order[n++] = c;
                }
            }

            int wordColumns = n;
            for (int c = 0; c < regions; c++)
            {
                ulong cw = (key >> (2 * c)) & 3;
                if (cw != 0 && cw < word)
                {
                    order[n++] = c;
                }
            }

            w.U16(sets[s].Rows.Count);
            w.U16(wordColumns | (longWords ? 0x8000 : 0));
            w.U16(n);
            for (int i = 0; i < n; i++)
            {
                w.U16(order[i]);
            }

            foreach (int id in sets[s].Rows)
            {
                ReadOnlySpan<int> row = dense.AsSpan(id * width, width);
                for (int i = 0; i < n; i++)
                {
                    int v = row[order[i]];
                    if (i < wordColumns)
                    {
                        if (longWords)
                        {
                            w.U32((uint)v);
                        }
                        else
                        {
                            w.U16(v);
                        }
                    }
                    else if (longWords)
                    {
                        w.U16(v);
                    }
                    else
                    {
                        w.U8(v);
                    }
                }
            }
        }

        return w.ToArray();
    }

    /// <summary>
    /// Merges the pair of groups whose merge saves the most bytes, again and again while one saves any: a merged group takes each
    /// column's wider width, so its rows may grow, but it has one set's header and region list instead of two. Returns the
    /// group each group ends in; <paramref name="widths"/> is updated for those, and <paramref name="rows"/> is used up.
    /// </summary>
    private static int[] Merge(ulong[] widths, int[] rows)
    {
        int n = widths.Length;
        var cost = new long[n];
        var into = new int[n];
        var alive = new bool[n];
        var best = new int[n];
        var saved = new long[n];

        // A stale group's saved is only an upper bound on what its best pair saves: a partner of its grew and saves less now.
        // It is weighed again only once it could be the best pair, as a lazy greedy does.
        var stale = new bool[n];
        for (int g = 0; g < n; g++)
        {
            into[g] = g;
            alive[g] = true;
            cost[g] = Cost(widths[g], rows[g]);
            best[g] = -1;
        }

        // Each group's best partner, each pair weighed once; ties go to the earlier partner.
        for (int g = 0; g < n; g++)
        {
            for (int h = g + 1; h < n; h++)
            {
                long now = Saved(widths, rows, cost, g, h);
                if (now > saved[g])
                {
                    (best[g], saved[g]) = (h, now);
                }

                if (now > saved[h])
                {
                    (best[h], saved[h]) = (g, now);
                }
            }
        }

        while (true)
        {
            // The pair that saves most; ties go to the earlier group, so the result is the same every time.
            int a = -1;
            for (int g = 0; g < n; g++)
            {
                if (alive[g] && saved[g] > 0 && (a < 0 || saved[g] > saved[a]))
                {
                    a = g;
                }
            }

            if (a < 0)
            {
                break;
            }

            if (stale[a])
            {
                Best(widths, rows, cost, alive, best, saved, a);
                stale[a] = false;
                continue;
            }

            int b = best[a];
            widths[a] = Wider(widths[a], widths[b]);
            rows[a] += rows[b];
            cost[a] = Cost(widths[a], rows[a]);
            alive[b] = false;
            into[b] = a;
            (best[a], saved[a]) = (-1, 0);
            for (int g = 0; g < n; g++)
            {
                if (!alive[g] || g == a)
                {
                    continue;
                }

                long now = Saved(widths, rows, cost, g, a);
                if (now > saved[a])
                {
                    (best[a], saved[a]) = (g, now);
                }

                if (best[g] == a || best[g] == b)
                {
                    // Its other pairs are unchanged: the merged group is still its best if it saves at least as much.
                    if (now > 0 && now >= saved[g])
                    {
                        (best[g], saved[g], stale[g]) = (a, now, false);
                    }
                    else
                    {
                        stale[g] = true;
                    }
                }
                else if (now > 0 && (now > saved[g] || (now == saved[g] && !stale[g] && a < best[g])))
                {
                    (best[g], saved[g], stale[g]) = (a, now, false);
                }
            }
        }

        // Groups merged into ones merged later end in the last.
        for (int g = 0; g < n; g++)
        {
            int end = g;
            while (into[end] != end)
            {
                end = into[end];
            }

            into[g] = end;
        }

        return into;
    }

    /// <summary>
    /// A first pass where the groups are many, so that the pairs <see cref="Merge"/> weighs are few: the groups by their rows,
    /// most first, each joining the group kept before that a merge saves most with, else kept. Returns the group each group
    /// joined (itself when kept);
    /// <paramref name="widths"/> and <paramref name="rows"/> are updated for the kept ones.
    /// </summary>
    private static int[] Gather(List<ulong> widths, List<int> rows)
    {
        int n = widths.Count;
        var into = new int[n];
        if (n <= GatherAbove)
        {
            for (int g = 0; g < n; g++)
            {
                into[g] = g;
            }

            return into;
        }

        int[] order = [.. Enumerable.Range(0, n)];
        long[] byRows = [.. Enumerable.Range(0, n).Select(g => ((long)-rows[g] << 32) | (uint)g)];
        Array.Sort(byRows, order);
        var kept = new List<int>();
        foreach (int g in order)
        {
            int join = -1;
            long most = 0, own = Cost(widths[g], rows[g]);
            foreach (int k in kept)
            {
                int count = rows[k] + rows[g];
                long now = count > 0x10000 ? 0 : Cost(widths[k], rows[k]) + own - Cost(Wider(widths[k], widths[g]), count);
                if (now > most)
                {
                    (join, most) = (k, now);
                }
            }

            if (join < 0)
            {
                into[g] = g;
                kept.Add(g);
            }
            else
            {
                into[g] = join;
                widths[join] = Wider(widths[join], widths[g]);
                rows[join] += rows[g];
            }
        }

        return into;
    }

    // Group g's best partner over every group alive.
    private static void Best(ulong[] widths, int[] rows, long[] cost, bool[] alive, int[] best, long[] saved, int g)
    {
        (best[g], saved[g]) = (-1, 0);
        for (int h = 0; h < alive.Length; h++)
        {
            if (h != g && alive[h])
            {
                long now = Saved(widths, rows, cost, g, h);
                if (now > saved[g])
                {
                    (best[g], saved[g]) = (h, now);
                }
            }
        }
    }

    // The bytes merging groups g and h saves; 0 when the merge would have more than 65,536 rows.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Saved(ulong[] widths, int[] rows, long[] cost, int g, int h)
    {
        int count = rows[g] + rows[h];
        return count > 0x10000 ? 0 : cost[g] + cost[h] - Cost(Wider(widths[g], widths[h]), count);
    }

    private const ulong LowBits = 0x5555_5555_5555_5555;

    // Each column's wider width of two keys (2 bits a column, wider widths greater), all columns at once: b's field is
    // greater where its high bit is set and a's is not, or the high bits match and only b's low bit is set.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Wider(ulong a, ulong b)
    {
        ulong a1 = (a >> 1) & LowBits, a0 = a & LowBits, b1 = (b >> 1) & LowBits, b0 = b & LowBits;
        ulong greater = (b1 & ~a1) | (~(a1 ^ b1) & b0 & ~a0 & LowBits);
        ulong mask = greater | (greater << 1);
        return (a & ~mask) | (b & mask);
    }

    // The bytes of a set of rows with the columns' widths of key.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Cost(ulong key, int rows)
    {
        ulong high = (key >> 1) & LowBits, low = key & LowBits;
        int bytes = System.Numerics.BitOperations.PopCount(low & ~high);
        int words = System.Numerics.BitOperations.PopCount(high & ~low);
        int wide = System.Numerics.BitOperations.PopCount(high & low);
        int columns = bytes + words + wide;

        // With a 32-bit column the narrower ones take 16 bits, else the 8-bit ones take 8.
        int row = wide > 0 ? (4 * wide) + (2 * (words + bytes)) : (2 * words) + bytes;
        return SetOverhead + (2L * columns) + ((long)rows * row);
    }

    // Rows compared by their deltas in the dense array, by the index of their first delta's slot.
    private sealed class DenseRows(int[] dense, int width) : IEqualityComparer<int>
    {
        public bool Equals(int x, int y) => dense.AsSpan(x * width, width).SequenceEqual(dense.AsSpan(y * width, width));

        public int GetHashCode(int obj)
        {
            uint hash = 2166136261;
            foreach (int v in dense.AsSpan(obj * width, width))
            {
                hash = (hash ^ (uint)v) * 16777619;
            }

            return (int)(hash ^ (hash >> 15));
        }
    }
}
