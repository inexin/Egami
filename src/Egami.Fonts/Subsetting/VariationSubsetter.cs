using Egami.Fonts.Parsing;
using Egami.Fonts.Tables;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// Writes the variation tables of a <see cref="SubsetOptions.KeepVariations"/> TrueType subset: fvar, avar, STAT and cvar as the
/// face has them, gvar with each kept glyph's variation data in the new order, and HVAR, VVAR and MVAR with their item variation
/// stores cut to the rows the subset uses (OpenType 1.9.1, "OpenType font variations").
/// </summary>
internal static class VariationSubsetter
{
    private static readonly FontTag s_vvar = new("VVAR");
    private static readonly FontTag s_vmtx = new("vmtx");

    /// <summary>Adds the variation tables to <paramref name="tables"/>; <paramref name="oldIds"/> are the old ids by new id.</summary>
    public static void Write(Typeface face, ushort[] oldIds, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables)
    {
        foreach (FontTag tag in (ReadOnlySpan<FontTag>)[Tags.Fvar, Tags.Avar, Tags.Stat])
        {
            SfntWriter.CopyTable(face, tag, tables);
        }

        // cvar varies the cvt, so it goes with it.
        if (tables.ContainsKey(Tags.Cvt.Value))
        {
            SfntWriter.CopyTable(face, Tags.Cvar, tables);
        }

        bool Kept(int i) => !options.RetainGlyphIds || map.ContainsKey(oldIds[i]);
        if (face.TryGetTable(Tags.Gvar, out ReadOnlyMemory<byte> gvar))
        {
            tables[Tags.Gvar.Value] = Gvar(gvar, oldIds, Kept, face.TableOffset(Tags.Gvar));
        }

        if (face.TryGetTable(Tags.Hvar, out ReadOnlyMemory<byte> hvar))
        {
            tables[Tags.Hvar.Value] = MetricsVariations(hvar, 3, oldIds, Kept, face.TableOffset(Tags.Hvar));
        }

        // Vertical metric variations only with the vertical metrics they vary.
        if (tables.ContainsKey(s_vmtx.Value) && face.TryGetTable(s_vvar, out ReadOnlyMemory<byte> vvar))
        {
            tables[s_vvar.Value] = MetricsVariations(vvar, 4, oldIds, Kept, face.TableOffset(s_vvar));
        }

        if (face.TryGetTable(Tags.Mvar, out ReadOnlyMemory<byte> mvar))
        {
            tables[Tags.Mvar.Value] = Mvar(mvar, face.TableOffset(Tags.Mvar));
        }
    }

    /// <summary>The name ids fvar and STAT refer to, past the six the subset's name table always holds.</summary>
    public static SortedSet<int> NameIds(Typeface face)
    {
        SortedSet<int> ids = [];
        void Add(int id)
        {
            if (id > 6 && id != 0xFFFF)
            {
                ids.Add(id);
            }
        }

        if (face.TryGetTable(Tags.Fvar, out ReadOnlyMemory<byte> fvarTable) && fvarTable.Length >= 16)
        {
            ReadOnlySpan<byte> f = fvarTable.Span;
            int axesAt = BigEndian.UInt16(f, 4), axisCount = BigEndian.UInt16(f, 8), axisSize = BigEndian.UInt16(f, 10);
            int instanceCount = BigEndian.UInt16(f, 12), instanceSize = BigEndian.UInt16(f, 14);
            for (int i = 0; i < axisCount && axesAt + ((i + 1) * axisSize) <= f.Length && axisSize >= 20; i++)
            {
                Add(BigEndian.UInt16(f, axesAt + (i * axisSize) + 18));
            }

            int instancesAt = axesAt + (axisCount * axisSize);
            for (int i = 0; i < instanceCount && instancesAt + ((i + 1) * instanceSize) <= f.Length && instanceSize >= 4; i++)
            {
                int at = instancesAt + (i * instanceSize);
                Add(BigEndian.UInt16(f, at));
                if (instanceSize >= (axisCount * 4) + 6)
                {
                    Add(BigEndian.UInt16(f, at + 4 + (axisCount * 4)));
                }
            }
        }

        if (face.TryGetTable(Tags.Stat, out ReadOnlyMemory<byte> statTable) && statTable.Length >= 18)
        {
            ReadOnlySpan<byte> s = statTable.Span;
            int minor = BigEndian.UInt16(s, 2), axisSize = BigEndian.UInt16(s, 4), axisCount = BigEndian.UInt16(s, 6);
            long axesAt = BigEndian.UInt32(s, 8);
            int valueCount = BigEndian.UInt16(s, 12);
            long valuesAt = BigEndian.UInt32(s, 14);
            if (minor >= 1 && s.Length >= 20)
            {
                Add(BigEndian.UInt16(s, 18));
            }

            for (int i = 0; i < axisCount && axisSize >= 6 && axesAt + ((i + 1L) * axisSize) <= s.Length; i++)
            {
                Add(BigEndian.UInt16(s, (int)axesAt + (i * axisSize) + 4));
            }

            for (int i = 0; i < valueCount && valuesAt + ((i + 1L) * 2) <= s.Length; i++)
            {
                long value = valuesAt + BigEndian.UInt16(s, (int)valuesAt + (i * 2));
                if (value + 8 <= s.Length)
                {
                    Add(BigEndian.UInt16(s, (int)value + 6));
                }
            }
        }

        return ids;
    }

    /// <summary>gvar with the glyph variation data of each kept glyph, in the new order, and the shared tuples as they are.</summary>
    private static byte[] Gvar(ReadOnlyMemory<byte> table, ushort[] oldIds, Func<int, bool> kept, long fileOffset)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (d.Length < 20 || BigEndian.UInt16(d, 0) != 1)
        {
            throw FontErrors.Corrupt(fileOffset, "The gvar table has a version the subset cannot keep.");
        }

        int axisCount = BigEndian.UInt16(d, 4), sharedCount = BigEndian.UInt16(d, 6);
        long sharedAt = BigEndian.UInt32(d, 8);
        int glyphCount = BigEndian.UInt16(d, 12), flags = BigEndian.UInt16(d, 14);
        long dataAt = BigEndian.UInt32(d, 16);
        bool longOffsets = (flags & 1) != 0;
        int sharedLength = sharedCount * axisCount * 2;
        if (sharedAt + sharedLength > d.Length || 20 + ((glyphCount + 1L) * (longOffsets ? 4 : 2)) > d.Length)
        {
            throw FontErrors.Corrupt(fileOffset, "The gvar table is shorter than its header says.");
        }

        ReadOnlySpan<byte> Data(int glyph)
        {
            ReadOnlySpan<byte> d = table.Span;
            if (glyph >= glyphCount)
            {
                return default;
            }

            long start = longOffsets ? BigEndian.UInt32(d, 20 + (glyph * 4)) : BigEndian.UInt16(d, 20 + (glyph * 2)) * 2L;
            long end = longOffsets ? BigEndian.UInt32(d, 24 + (glyph * 4)) : BigEndian.UInt16(d, 22 + (glyph * 2)) * 2L;
            if (end <= start)
            {
                return default;
            }

            if (dataAt + end > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + dataAt + start, $"Glyph {glyph}'s variation data runs past the end of the gvar table.");
            }

            return d.Slice((int)(dataAt + start), (int)(end - start));
        }

        // Each glyph's data padded to an even length, so the short offsets (halved) can address it.
        long total = 0;
        for (int i = 0; i < oldIds.Length; i++)
        {
            total += kept(i) ? (Data(oldIds[i]).Length + 1) & ~1 : 0;
        }

        bool shortOffsets = total <= 0x1FFFE;
        int offsetsLength = (oldIds.Length + 1) * (shortOffsets ? 2 : 4);
        var w = new ByteWriter(20 + offsetsLength + sharedLength + (int)total);
        w.U16(1);
        w.U16(0);
        w.U16(axisCount);
        w.U16(sharedCount);
        w.U32((uint)(20 + offsetsLength));
        w.U16(oldIds.Length);
        w.U16(shortOffsets ? 0 : 1);
        w.U32((uint)(20 + offsetsLength + sharedLength));
        uint offset = 0;
        for (int i = 0; i <= oldIds.Length; i++)
        {
            if (shortOffsets)
            {
                w.U16((int)(offset / 2));
            }
            else
            {
                w.U32(offset);
            }

            if (i < oldIds.Length && kept(i))
            {
                offset += (uint)(shortOffsets ? (Data(oldIds[i]).Length + 1) & ~1 : Data(oldIds[i]).Length);
            }
        }

        w.Bytes(d.Slice((int)sharedAt, sharedLength));
        for (int i = 0; i < oldIds.Length; i++)
        {
            if (kept(i))
            {
                w.Bytes(Data(oldIds[i]));
                if (shortOffsets)
                {
                    w.PadTo(2);
                }
            }
        }

        return w.ToArray();
    }

    /// <summary>
    /// HVAR (three maps: advance, left and right side bearing) or VVAR (four: advance, top and bottom side bearing, vertical
    /// origin) for the new glyph ids: the store cut to the rows the kept glyphs use, with a new advance map or, when smaller, the
    /// implicit one (the glyph id as the row of the first set).
    /// </summary>
    private static byte[] MetricsVariations(ReadOnlyMemory<byte> table, int mapCount, ushort[] oldIds, Func<int, bool> kept, long fileOffset)
    {
        ReadOnlySpan<byte> d = table.Span;
        int header = 8 + (mapCount * 4);
        if (d.Length < header || BigEndian.UInt16(d, 0) != 1)
        {
            throw FontErrors.Corrupt(fileOffset, "A metrics variations table has a version the subset cannot keep.");
        }

        int storeAt = (int)BigEndian.UInt32(d, 4);
        var maps = new DeltaSetIndexMap?[mapCount];
        for (int m = 0; m < mapCount; m++)
        {
            int at = (int)BigEndian.UInt32(d, 8 + (m * 4));
            maps[m] = at == 0 ? null : DeltaSetIndexMap.Read(d, at, fileOffset);
        }

        uint Old(int map, int i) => !kept(i) ? ItemVariationStore.NoVariation
            : maps[map] is DeltaSetIndexMap m ? m.Get(oldIds[i]) : map == 0 ? oldIds[i] : ItemVariationStore.NoVariation;

        byte[] Build(StoreCut cut, bool implicitAdvances)
        {
            var written = new byte[mapCount][];
            int first = implicitAdvances ? 1 : 0;
            if (implicitAdvances)
            {
                cut.AddInOrder(oldIds.Length, i => Old(0, i));
            }

            for (int m = first; m < mapCount; m++)
            {
                if (m == 0 || maps[m] is not null)
                {
                    var entries = new uint[oldIds.Length];
                    for (int i = 0; i < entries.Length; i++)
                    {
                        entries[i] = cut.AddOrZero(Old(m, i));
                    }

                    written[m] = DeltaSetMap(entries);
                }
            }

            byte[] store = cut.Write();
            var w = new ByteWriter();
            w.U16(1);
            w.U16(0);
            w.U32((uint)header);
            uint next = (uint)(header + store.Length);
            for (int m = 0; m < mapCount; m++)
            {
                w.U32(written[m] is null ? 0 : next);
                next += (uint)(written[m]?.Length ?? 0);
            }

            w.Bytes(store);
            foreach (byte[]? map in written)
            {
                w.Bytes(map);
            }

            return w.ToArray();
        }

        byte[] mapped = Build(StoreCut.Read(table, storeAt, fileOffset), implicitAdvances: false);

        // The implicit advance map needs every kept glyph's advance row in one set, in glyph order.
        int outer = -1;
        bool oneSet = true;
        for (int i = 0; i < oldIds.Length && oneSet; i++)
        {
            uint packed = Old(0, i);
            if (packed != ItemVariationStore.NoVariation)
            {
                oneSet = outer < 0 || outer == (int)(packed >> 16);
                outer = (int)(packed >> 16);
            }
        }

        if (!oneSet || oldIds.Length > 0xFFFF)
        {
            return mapped;
        }

        byte[] implicitMap = Build(StoreCut.Read(table, storeAt, fileOffset), implicitAdvances: true);
        return implicitMap.Length < mapped.Length ? implicitMap : mapped;
    }

    /// <summary>MVAR with its store cut to the rows its value records name.</summary>
    private static byte[] Mvar(ReadOnlyMemory<byte> table, long fileOffset)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (d.Length < 12 || BigEndian.UInt16(d, 0) != 1)
        {
            throw FontErrors.Corrupt(fileOffset, "The MVAR table has a version the subset cannot keep.");
        }

        int recordSize = BigEndian.UInt16(d, 6), count = BigEndian.UInt16(d, 8), storeAt = BigEndian.UInt16(d, 10);
        if (storeAt == 0 || count == 0 || recordSize < 8 || 12 + ((long)recordSize * count) > d.Length)
        {
            return d.ToArray();
        }

        StoreCut cut = StoreCut.Read(table, storeAt, fileOffset);
        var records = new (uint Tag, uint Index)[count];
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * recordSize);
            uint packed = ((uint)BigEndian.UInt16(d, at + 4) << 16) | BigEndian.UInt16(d, at + 6);
            records[i] = (BigEndian.UInt32(d, at), cut.Add(packed));
        }

        byte[] store = cut.Write();
        var w = new ByteWriter(12 + (count * 8) + store.Length);
        w.U16(1);
        w.U16(0);
        w.U16(0);
        w.U16(8);
        w.U16(count);
        w.U16(12 + (count * 8));
        foreach ((uint tag, uint index) in records)
        {
            w.U32(tag);
            w.U16((int)(index >> 16));
            w.U16((int)(index & 0xFFFF));
        }

        w.Bytes(store);
        return w.ToArray();
    }

    /// <summary>
    /// A DeltaSetIndexMap of <paramref name="entries"/> (packed outer and inner indexes) in the smallest entry format, without the
    /// trailing entries that repeat the last, as items past the end use it.
    /// </summary>
    internal static byte[] DeltaSetMap(uint[] entries)
    {
        int count = entries.Length;
        while (count > 1 && entries[count - 1] == entries[count - 2])
        {
            count--;
        }

        uint maxOuter = 0, maxInner = 0;
        for (int i = 0; i < count; i++)
        {
            maxOuter = Math.Max(maxOuter, entries[i] >> 16);
            maxInner = Math.Max(maxInner, entries[i] & 0xFFFF);
        }

        int innerBits = Math.Max(1, 32 - System.Numerics.BitOperations.LeadingZeroCount(maxInner));
        int outerBits = 32 - System.Numerics.BitOperations.LeadingZeroCount(maxOuter);
        int entrySize = Math.Max(1, (innerBits + outerBits + 7) / 8);
        bool wide = count > 0xFFFF;
        var w = new ByteWriter((wide ? 6 : 4) + (count * entrySize));
        w.U8(wide ? 1 : 0);
        w.U8(((entrySize - 1) << 4) | (innerBits - 1));
        if (wide)
        {
            w.U32((uint)count);
        }
        else
        {
            w.U16(count);
        }

        for (int i = 0; i < count; i++)
        {
            uint entry = ((entries[i] >> 16) << innerBits) | (entries[i] & 0xFFFF);
            for (int b = entrySize - 1; b >= 0; b--)
            {
                w.U8((int)(entry >> (8 * b)));
            }
        }

        return w.ToArray();
    }
}

/// <summary>
/// An ItemVariationStore cut to the rows a subset uses: rows are added by their old outer and inner index and get new ones; the
/// written store has only those rows, only the regions they use, and each set's columns as narrow as its deltas allow.
/// </summary>
internal sealed class StoreCut
{
    private const int ZeroSet = -1;

    private readonly ReadOnlyMemory<byte> _table;
    private readonly int _axisCount;
    private readonly int _regionsAt;
    private readonly int _regionCount;
    private readonly OldSet[] _sets;
    private readonly List<NewSet> _new = [];
    private readonly Dictionary<int, int> _shared = [];

    private StoreCut(ReadOnlyMemory<byte> table, int axisCount, int regionsAt, int regionCount, OldSet[] sets)
    {
        _table = table;
        _axisCount = axisCount;
        _regionsAt = regionsAt;
        _regionCount = regionCount;
        _sets = sets;
    }

    /// <summary>Gets whether no row was added.</summary>
    public bool IsEmpty => _new.Count == 0;

    /// <summary>Reads the store at <paramref name="offset"/> of <paramref name="table"/>.</summary>
    public static StoreCut Read(ReadOnlyMemory<byte> table, int offset, long fileOffset)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (offset <= 0 || offset + 8L > d.Length || BigEndian.UInt16(d, offset) != 1)
        {
            throw FontErrors.Corrupt(fileOffset + offset, "An ItemVariationStore the subset keeps is damaged.");
        }

        int regionsAt = offset + (int)BigEndian.UInt32(d, offset + 2);
        int setCount = BigEndian.UInt16(d, offset + 6);
        if (regionsAt + 4L > d.Length || offset + 8L + (setCount * 4L) > d.Length)
        {
            throw FontErrors.Corrupt(fileOffset + offset, "An ItemVariationStore the subset keeps is damaged.");
        }

        int axisCount = BigEndian.UInt16(d, regionsAt), regionCount = BigEndian.UInt16(d, regionsAt + 2);
        if (regionsAt + 4L + ((long)regionCount * axisCount * 6) > d.Length)
        {
            throw FontErrors.Corrupt(fileOffset + regionsAt, "An ItemVariationStore's region list is larger than its table.");
        }

        var sets = new OldSet[setCount];
        for (int s = 0; s < setCount; s++)
        {
            uint relative = BigEndian.UInt32(d, offset + 8 + (s * 4));
            if (relative == 0)
            {
                sets[s] = new OldSet(0, 0, 0, false, []);
                continue;
            }

            long at = offset + (long)relative;
            if (at + 6 > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + offset, "An item variation data set lies past the end of its table.");
            }

            int items = BigEndian.UInt16(d, (int)at), wordCount = BigEndian.UInt16(d, (int)at + 2), indexCount = BigEndian.UInt16(d, (int)at + 4);
            bool longWords = (wordCount & 0x8000) != 0;
            int words = wordCount & 0x7FFF;
            int rowSize = longWords ? (4 * words) + (2 * (indexCount - words)) : (2 * words) + (indexCount - words);
            if (words > indexCount || at + 6 + (indexCount * 2L) + ((long)rowSize * items) > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + at, "An item variation data set runs past the end of its table.");
            }

            var regions = new int[indexCount];
            for (int i = 0; i < indexCount; i++)
            {
                regions[i] = BigEndian.UInt16(d, (int)at + 6 + (i * 2));
                if (regions[i] >= regionCount)
                {
                    throw FontErrors.Corrupt(fileOffset + at, $"An item variation data set names region {regions[i]} of {regionCount}.");
                }
            }

            sets[s] = new OldSet((int)at + 6 + (indexCount * 2), items, words, longWords, regions);
        }

        return new StoreCut(table, axisCount, regionsAt, regionCount, sets);
    }

    /// <summary>
    /// The new packed index of the row at old packed index <paramref name="packed"/>, the same for every call with it; no variation
    /// (or a row the store does not have, which varies nothing) stays <see cref="ItemVariationStore.NoVariation"/>.
    /// </summary>
    public uint Add(uint packed)
    {
        int outer = (int)(packed >> 16), inner = (int)(packed & 0xFFFF);
        if (packed == ItemVariationStore.NoVariation || outer >= _sets.Length || inner >= _sets[outer].Items)
        {
            return ItemVariationStore.NoVariation;
        }

        return Shared(outer, inner);
    }

    /// <summary>As <see cref="Add"/>, but no variation gets a row of zero deltas, for a delta-set index map, which must name one.</summary>
    public uint AddOrZero(uint packed)
    {
        uint added = Add(packed);
        return added == ItemVariationStore.NoVariation ? Shared(ZeroSet, 0) : added;
    }

    /// <summary>
    /// Adds the first set, before any other row, with one row per item in order (an implicit delta-set index map's), from the rows
    /// <paramref name="packed"/> names, all in one old set; an item with no variation gets zero deltas.
    /// </summary>
    public void AddInOrder(int count, Func<int, uint> packed)
    {
        if (_new.Count != 0)
        {
            throw new InvalidOperationException("The in-order set must be the store's first.");
        }

        int outer = ZeroSet;
        var rows = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            uint p = packed(i);
            int o = (int)(p >> 16), inner = (int)(p & 0xFFFF);
            bool valid = p != ItemVariationStore.NoVariation && o < _sets.Length && inner < _sets[o].Items;
            outer = valid ? o : outer;
            rows.Add(valid ? inner : -1);
        }

        _new.Add(new NewSet(outer, rows, null));
    }

    private uint Shared(int outer, int inner)
    {
        if (!_shared.TryGetValue(outer, out int set))
        {
            set = _new.Count;
            _shared[outer] = set;
            _new.Add(new NewSet(outer, [], []));
        }

        NewSet s = _new[set];
        if (!s.Index!.TryGetValue(inner, out int row))
        {
            row = s.Rows.Count;
            if (row > 0xFFFF)
            {
                throw new InvalidOperationException("A cut item variation data set has more than 65,536 rows.");
            }

            s.Index[inner] = row;
            s.Rows.Add(outer == ZeroSet ? -1 : inner);
        }

        return ((uint)set << 16) | (uint)row;
    }

    /// <summary>Writes the store: format 1, the regions the rows use, then each set with its columns narrowed.</summary>
    public byte[] Write()
    {
        ReadOnlySpan<byte> d = _table.Span;

        // Each new set's deltas by its old set's columns, and the columns any row needs.
        var deltas = new int[_new.Count][][];
        var used = new bool[_regionCount];
        var columns = new List<int>[_new.Count];
        for (int s = 0; s < _new.Count; s++)
        {
            NewSet set = _new[s];
            OldSet old = set.OldOuter == ZeroSet ? default : _sets[set.OldOuter];
            int width = old.Regions?.Length ?? 0;
            deltas[s] = new int[set.Rows.Count][];
            var any = new bool[width];
            for (int r = 0; r < set.Rows.Count; r++)
            {
                int[] row = new int[width];
                if (set.Rows[r] >= 0)
                {
                    ReadRow(d, old, set.Rows[r], row);
                }

                deltas[s][r] = row;
                for (int c = 0; c < width; c++)
                {
                    any[c] |= row[c] != 0;
                }
            }

            columns[s] = [];
            for (int c = 0; c < width; c++)
            {
                if (any[c])
                {
                    columns[s].Add(c);
                    used[old.Regions![c]] = true;
                }
            }
        }

        var regionMap = new int[_regionCount];
        int regions = 0;
        for (int r = 0; r < _regionCount; r++)
        {
            regionMap[r] = used[r] ? regions++ : -1;
        }

        var w = new ByteWriter();
        w.U16(1);
        int regionListAt = 8 + (4 * _new.Count);
        w.U32((uint)regionListAt);
        w.U16(_new.Count);
        for (int s = 0; s < _new.Count; s++)
        {
            w.U32(0);
        }

        w.U16(_axisCount);
        w.U16(regions);
        for (int r = 0; r < _regionCount; r++)
        {
            if (used[r])
            {
                w.Bytes(d.Slice(_regionsAt + 4 + (r * _axisCount * 6), _axisCount * 6));
            }
        }

        for (int s = 0; s < _new.Count; s++)
        {
            w.PatchU32(8 + (s * 4), (uint)w.Length);
            int[] regionsOf = _new[s].OldOuter == ZeroSet ? [] : _sets[_new[s].OldOuter].Regions;

            // Columns by size: 32-bit ones, then 16-bit, then 8-bit; a set with a 32-bit column has 16-bit ones at least.
            List<int> cols = columns[s];
            var size = new int[cols.Count];
            for (int c = 0; c < cols.Count; c++)
            {
                size[c] = 1;
                foreach (int[] row in deltas[s])
                {
                    int v = row[cols[c]];
                    size[c] = Math.Max(size[c], v is >= sbyte.MinValue and <= sbyte.MaxValue ? 1 : v is >= short.MinValue and <= short.MaxValue ? 2 : 4);
                }
            }

            bool longWords = size.Contains(4);
            int[] order = [.. Enumerable.Range(0, cols.Count).OrderByDescending(c => longWords ? (size[c] == 4 ? 1 : 0) : (size[c] >= 2 ? 1 : 0)).ThenBy(c => c)];
            int wordColumns = order.Count(c => longWords ? size[c] == 4 : size[c] >= 2);
            w.U16(_new[s].Rows.Count);
            w.U16(wordColumns | (longWords ? 0x8000 : 0));
            w.U16(cols.Count);
            foreach (int c in order)
            {
                w.U16(regionMap[regionsOf[cols[c]]]);
            }

            foreach (int[] row in deltas[s])
            {
                for (int k = 0; k < order.Length; k++)
                {
                    int v = row[cols[order[k]]];
                    bool word = k < wordColumns;
                    if (longWords)
                    {
                        if (word)
                        {
                            w.U32((uint)v);
                        }
                        else
                        {
                            w.U16(v);
                        }
                    }
                    else if (word)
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

    private static void ReadRow(ReadOnlySpan<byte> d, OldSet set, int inner, Span<int> row)
    {
        int count = set.Regions.Length;
        int rowSize = set.LongWords ? (4 * set.Words) + (2 * (count - set.Words)) : (2 * set.Words) + (count - set.Words);
        int at = set.RowsAt + (inner * rowSize);
        for (int c = 0; c < count; c++)
        {
            bool word = c < set.Words;
            if (set.LongWords)
            {
                row[c] = word ? (int)BigEndian.UInt32(d, at) : BigEndian.Int16(d, at);
                at += word ? 4 : 2;
            }
            else
            {
                row[c] = word ? BigEndian.Int16(d, at) : (sbyte)d[at];
                at += word ? 2 : 1;
            }
        }
    }

    private readonly record struct OldSet(int RowsAt, int Items, int Words, bool LongWords, int[] Regions);

    private sealed record NewSet(int OldOuter, List<int> Rows, Dictionary<int, int>? Index);
}
