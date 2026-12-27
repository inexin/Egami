using System.Numerics;

namespace Egami.Formats.Av1;

/// <summary>
/// Hashes of every square luma block of the source, 8x8 to 64x64, at every sample position, so the intra block copy search finds
/// the earlier places a block's content repeats at in one lookup, as libaom's hash based search does (hash_motion.c; here a
/// polynomial rolling hash rather than libaom's CRC). Flat blocks are left out: intra prediction codes them as well. A search
/// asks only for the hashes of blocks aligned to their size, so only places holding one of those are kept, 8 bytes each.
/// </summary>
internal sealed class Av1BlockHash
{
    private const ulong P = 0x100000001b3UL, Q = 0x9e3779b97f4a7c15UL;

    /// <summary>The entries in one piece of the scratch a level is gathered in.</summary>
    private const int ChunkEntries = 1 << 13;

    private readonly ushort[] _luma;
    private readonly int _stride;

    // Each level's places in order of their hash's key, then row, then column: the key in the high half, y << 16 | x in the low.
    private readonly ulong[][] _entries = new ulong[4][];

    /// <summary>Hashes the luma plane, <paramref name="width"/> by <paramref name="height"/> samples at its stride.</summary>
    internal Av1BlockHash(ushort[] luma, int stride, int width, int height)
    {
        _luma = luma;
        _stride = stride;
        List<ulong[]> chunks = [];
        ulong[] ring = [];
        ulong[] column = [];
        for (int level = 0; level < 4; level++)
        {
            int size = 8 << level;
            int count = 0;
            if (size <= width && size <= height)
            {
                ulong[] wanted = Wanted(level, width, height);
                ulong mask = ((ulong)wanted.Length * 64) - 1;
                ulong pRoll = Power(P, size - 1), qRoll = Power(Q, size - 1), flat = Flat(size);
                int places = width - size + 1;
                if (column.Length < places)
                {
                    column = new ulong[places];
                    ring = new ulong[places * 64];
                }

                Array.Clear(column);
                for (int y = 0; y < height; y++)
                {
                    int at = y * stride;
                    ulong h = 0;
                    for (int i = 0; i < size; i++)
                    {
                        h = (h * P) + luma[at + i];
                    }

                    // The row's hash of the size samples from x, sliding along the row, into each column's hash of the size
                    // row hashes down to this row; the ring holds the rows still in the block.
                    Span<ulong> rows = ring.AsSpan((y % size) * places, places);
                    for (int x = 0; ; x++)
                    {
                        column[x] = y < size ? (column[x] * Q) + h : ((column[x] - (rows[x] * qRoll)) * Q) + h;
                        rows[x] = h;
                        if (x + 1 >= places)
                        {
                            break;
                        }

                        h = ((h - (luma[at + x] * pRoll)) * P) + luma[at + x + size];
                    }

                    int top = y - size + 1;
                    if (top < 0)
                    {
                        continue;
                    }

                    for (int x = 0; x < places; x++)
                    {
                        ulong block = column[x];
                        if (block == flat * luma[(top * stride) + x])
                        {
                            continue;
                        }

                        uint key = Key(block);
                        if ((wanted[(int)((key & mask) >> 6)] & (1UL << (int)(key & 63))) == 0)
                        {
                            continue;
                        }

                        if (count == chunks.Count * ChunkEntries)
                        {
                            chunks.Add(new ulong[ChunkEntries]);
                        }

                        chunks[count / ChunkEntries][count % ChunkEntries] = Entry(key, x, top);
                        count++;
                    }
                }
            }

            ulong[] sorted = new ulong[count];
            for (int i = 0; i < count; i += ChunkEntries)
            {
                chunks[i / ChunkEntries].AsSpan(0, Math.Min(ChunkEntries, count - i)).CopyTo(sorted.AsSpan(i));
            }

            Array.Sort(sorted);
            _entries[level] = sorted;
        }
    }

    /// <summary>
    /// Gets a bit for each key a search of a level can ask for, the keys of the blocks aligned to their size, in a table of at
    /// least 16 bits a block, so few other places pass it.
    /// </summary>
    private ulong[] Wanted(int level, int width, int height)
    {
        int size = 8 << level;
        long blocks = (long)((width + size - 1) / size) * ((height + size - 1) / size);
        ulong[] wanted = new ulong[(int)(BitOperations.RoundUpToPowerOf2((ulong)Math.Max(blocks * 16, 4096)) / 64)];
        ulong mask = ((ulong)wanted.Length * 64) - 1;
        for (int y = 0; y < height; y += size)
        {
            for (int x = 0; x < width; x += size)
            {
                // A block over the right or bottom edge reads the plane's padding, where the plane has it.
                if (x + size <= _stride && ((y + size - 1) * _stride) + x + size <= _luma.Length)
                {
                    uint key = Key(Hash(level, x, y));
                    wanted[(int)((key & mask) >> 6)] |= 1UL << (int)(key & 63);
                }
            }
        }

        return wanted;
    }

    /// <summary>Gets the 32 bits of a hash the table keeps, every bit of the hash mixed into them.</summary>
    private static uint Key(ulong hash) => (uint)(((hash ^ (hash >> 29)) * 0xff51afd7ed558ccdUL) >> 32);

    private static ulong Entry(uint key, int x, int y) => ((ulong)key << 32) | (uint)((y << 16) | x);

    /// <summary>Gets the hash level of a square block size, or -1 for a size without hashes.</summary>
    internal static int Level(int bsize) => bsize switch
    {
        Bs.B8x8 => 0,
        Bs.B16x16 => 1,
        Bs.B32x32 => 2,
        Bs.B64x64 => 3,
        _ => -1,
    };

    /// <summary>Gets the hash of the block at a place.</summary>
    internal ulong Hash(int level, int x, int y)
    {
        int size = 8 << level;
        ulong h = 0;
        for (int j = 0; j < size; j++)
        {
            ulong row = 0;
            int at = ((y + j) * _stride) + x;
            for (int i = 0; i < size; i++)
            {
                row = (row * P) + _luma[at + i];
            }

            h = (h * Q) + row;
        }

        return h;
    }

    /// <summary>
    /// Gets the places of the blocks with a hash, which must be that of a block aligned to its size, each packed as
    /// <c>y &lt;&lt; 16 | x</c> in the low half of an entry and in that order; a rare other block may be among them
    /// (<see cref="Same"/>). A repeating picture gives millions of them: both ends are found by binary search, and callers look
    /// only at those they need.
    /// </summary>
    internal ReadOnlySpan<ulong> Find(int level, ulong hash)
    {
        ulong[] entries = _entries[level];
        ulong key = (ulong)Key(hash) << 32;
        ReadOnlySpan<ulong> rest = entries.AsSpan(LowerBound(entries, key));
        return rest[..LowerBound(rest, key | uint.MaxValue)];
    }

    /// <summary>Gets the index of the first of one hash's <paramref name="places"/> not before row <paramref name="y"/>, column <paramref name="x"/>.</summary>
    internal static int LowerBound(ReadOnlySpan<ulong> places, int x, int y) =>
        places.IsEmpty ? 0 : LowerBound(places, Entry((uint)(places[0] >> 32), x, y));

    private static int LowerBound(ReadOnlySpan<ulong> entries, ulong entry)
    {
        int at = entries.BinarySearch(entry);
        return at < 0 ? ~at : at;
    }

    /// <summary>Gets whether the source blocks at two places are the same.</summary>
    internal bool Same(int level, int x0, int y0, int x1, int y1)
    {
        int size = 8 << level;
        for (int j = 0; j < size; j++)
        {
            if (!_luma.AsSpan(((y0 + j) * _stride) + x0, size).SequenceEqual(_luma.AsSpan(((y1 + j) * _stride) + x1, size)))
            {
                return false;
            }
        }

        return true;
    }

    private static ulong Power(ulong b, int e)
    {
        ulong r = 1;
        for (int i = 0; i < e; i++)
        {
            r *= b;
        }

        return r;
    }

    /// <summary>Gets the hash of a flat block of value 1; a flat block of value v hashes to v times it.</summary>
    private static ulong Flat(int size)
    {
        ulong row = 0;
        for (int i = 0; i < size; i++)
        {
            row = (row * P) + 1;
        }

        ulong h = 0;
        for (int j = 0; j < size; j++)
        {
            h = (h * Q) + row;
        }

        return h;
    }
}
