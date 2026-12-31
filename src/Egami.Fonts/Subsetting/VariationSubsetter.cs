using Egami.Fonts.Parsing;
using Egami.Fonts.Tables;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// Writes the variation tables of a <see cref="SubsetOptions.KeepVariations"/> TrueType subset: fvar, avar, STAT and cvar as the
/// face has them, gvar with each kept glyph's variation data in the new order, and HVAR, VVAR and MVAR with their item variation
/// stores cut to the rows the subset uses (OpenType 1.9.1, "OpenType font variations").
/// </summary>
internal static partial class VariationSubsetter
{
    private static readonly FontTag s_vvar = new("VVAR");
    private static readonly FontTag s_vmtx = new("vmtx");

    /// <summary>Adds the variation tables to <paramref name="tables"/>; <paramref name="oldIds"/> are the old ids by new id.</summary>
    public static void Write(Typeface face, ushort[] oldIds, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables)
    {
        if (options.Pins is AxisPins pins)
        {
            WritePinned(face, pins, oldIds, map, options, tables);
            return;
        }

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

        if (face.TryGetTable(Tags.Mvar, out ReadOnlyMemory<byte> mvar) && Mvar(mvar, face.TableOffset(Tags.Mvar)) is byte[] metrics)
        {
            tables[Tags.Mvar.Value] = metrics;
        }
    }

    /// <summary>The name ids the subset's fvar and STAT refer to, past the six the subset's name table always holds.</summary>
    public static SortedSet<int> NameIds(SortedDictionary<uint, byte[]> tables)
    {
        SortedSet<int> ids = [];
        void Add(int id)
        {
            if (id > 6 && id != 0xFFFF)
            {
                ids.Add(id);
            }
        }

        if (tables.TryGetValue(Tags.Fvar.Value, out byte[]? fvarTable) && fvarTable.Length >= 16)
        {
            ReadOnlySpan<byte> f = fvarTable;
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

        if (tables.TryGetValue(Tags.Stat.Value, out byte[]? statTable) && statTable.Length >= 18)
        {
            ReadOnlySpan<byte> s = statTable;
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
        long sharedSize = 2L * sharedCount * axisCount;
        if (sharedAt + sharedSize > d.Length || 20 + ((glyphCount + 1L) * (longOffsets ? 4 : 2)) > d.Length)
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
        int sharedLength = (int)sharedSize;
        long total = 0, held = 0;
        for (int i = 0; i < oldIds.Length; i++)
        {
            if (kept(i))
            {
                int length = Data(oldIds[i]).Length;
                HoldGlyphData(ref held, length, d.Length, fileOffset);
                total += (length + 1) & ~1;
            }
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

    // Offsets out of order let glyphs share data, each copied again; glyphs with data of their own cannot together hold more
    // than the table.
    private static void HoldGlyphData(ref long held, long length, int tableLength, long fileOffset)
    {
        held += length;
        if (held > tableLength)
        {
            throw FontErrors.Corrupt(fileOffset, "The gvar table's glyph data overlaps.");
        }
    }

    /// <summary>
    /// HVAR (three maps: advance, left and right side bearing) or VVAR (four: advance, top and bottom side bearing, vertical
    /// origin) for the new glyph ids: the store cut to the rows the kept glyphs use, with a new advance map or, when smaller, the
    /// implicit one (the glyph id as the row of the first set).
    /// </summary>
    private static byte[] MetricsVariations(ReadOnlyMemory<byte> table, int mapCount, ushort[] oldIds, Func<int, bool> kept, long fileOffset, AxisPins? pins = null)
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

        byte[] mapped = Build(StoreCut.Read(table, storeAt, fileOffset, pins), implicitAdvances: false);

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

        // The implicit form has a row for every glyph: where even a byte for each column its rows need would not be smaller, it
        // is not built.
        StoreCut probe = StoreCut.Read(table, storeAt, fileOffset, pins);
        if (outer >= 0 && (long)oldIds.Length * probe.Width(outer) > SmallImplicit)
        {
            var rows = new HashSet<uint>();
            for (int i = 0; i < oldIds.Length; i++)
            {
                rows.Add(Old(0, i));
            }

            if ((long)oldIds.Length * probe.ColumnsNeeded(rows) >= mapped.Length)
            {
                return mapped;
            }
        }

        byte[] implicitMap = Build(StoreCut.Read(table, storeAt, fileOffset, pins), implicitAdvances: true);
        return implicitMap.Length < mapped.Length ? implicitMap : mapped;
    }

    // The glyphs times columns past which the implicit form's size is estimated before it is built.
    internal const long SmallImplicit = 1 << 22;

    /// <summary>
    /// MVAR with its store cut to the rows its value records name; with pins, partly instanced, without the records whose rows no
    /// longer vary (null when none is left).
    /// </summary>
    private static byte[]? Mvar(ReadOnlyMemory<byte> table, long fileOffset, AxisPins? pins = null)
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

        StoreCut cut = StoreCut.Read(table, storeAt, fileOffset, pins);
        var records = new (uint Tag, uint Index)[count];
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * recordSize);
            uint packed = ((uint)BigEndian.UInt16(d, at + 4) << 16) | BigEndian.UInt16(d, at + 6);
            if (pins is null || cut.Varies(packed))
            {
                records[kept++] = (BigEndian.UInt32(d, at), cut.Add(packed));
            }
        }

        if (kept == 0)
        {
            return null;
        }

        count = kept;

        byte[] store = cut.Write();
        var w = new ByteWriter(12 + (count * 8) + store.Length);
        w.U16(1);
        w.U16(0);
        w.U16(0);
        w.U16(8);
        w.U16(count);
        w.U16(12 + (count * 8));
        foreach ((uint tag, uint index) in records.AsSpan(0, count))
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
/// written store has only those rows, only the regions they use, and each set's columns as narrow as its deltas allow. A store
/// read to regroup (GDEF's, which only variation index tables name) is written with its rows regrouped instead, and
/// <see cref="Patch"/> renumbers the tables that name them.
/// </summary>
internal sealed partial class StoreCut
{
    private const int ZeroSet = -1;

    // A set's row count is 16 bits.
    private const int MaxSetRows = 0xFFFF;

    private readonly ReadOnlyMemory<byte> _table;
    private readonly int _axisCount;
    private readonly int _regionsAt;
    private readonly int _regionCount;
    private readonly OldSet[] _sets;
    private readonly List<NewSet> _new = [];
    private readonly Dictionary<int, int> _shared = [];

    // Regrouping: whether to, and once written each new set's rows' indexes in the written store (null where they stay) and the
    // tables to renumber, until then.
    private readonly bool _regroup;
    private bool _written;
    private uint[][]? _final;
    private List<(byte[] Table, int[] At)>? _patches;

    // With pins: the regions left, in one object so that a store cut without pins is no larger.
    private readonly Pinning? _pin;

    private StoreCut(ReadOnlyMemory<byte> table, int axisCount, int regionsAt, int regionCount, OldSet[] sets, AxisPins? pins, bool mapped, bool regroup)
    {
        _regroup = regroup;
        _table = table;
        _axisCount = axisCount;
        _regionsAt = regionsAt;
        _regionCount = regionCount;
        _sets = sets;
        if (pins is null)
        {
            return;
        }

        if (axisCount != pins.AxisCount)
        {
            throw FontErrors.Corrupt(regionsAt, $"An ItemVariationStore has {axisCount} axes; fvar has {pins.AxisCount}.");
        }

        Pinning pin = _pin = new Pinning(pins, new float[regionCount], new int[regionCount], []);
        ReadOnlySpan<byte> d = table.Span;
        Span<short> scratch = axisCount <= 64 ? stackalloc short[3 * axisCount] : new short[3 * axisCount];
        Span<short> start = scratch[..axisCount], peak = scratch.Slice(axisCount, axisCount), end = scratch[(2 * axisCount)..];
        var known = new Dictionary<string, int>();
        for (int r = 0; r < regionCount; r++)
        {
            int at = regionsAt + 4 + (r * axisCount * 6);
            for (int a = 0; a < axisCount; a++)
            {
                start[a] = BigEndian.Int16(d, at + (a * 6));
                peak[a] = BigEndian.Int16(d, at + (a * 6) + 2);
                end[a] = BigEndian.Int16(d, at + (a * 6) + 4);
            }

            pin.Scalars[r] = pins.Scalar(start, peak, end, mapped);
            pin.Region[r] = -1;
            if (pin.Scalars[r] == 0 || !pins.Varies(start, peak, end))
            {
                continue;
            }

            short[] region = new short[pins.Remaining * 3];
            for (int a = 0; a < axisCount; a++)
            {
                if (pins.NewIndex[a] is int n and >= 0)
                {
                    (region[n * 3], region[(n * 3) + 1], region[(n * 3) + 2]) = (start[a], peak[a], end[a]);
                }
            }

            string key = string.Join(',', region);
            if (!known.TryGetValue(key, out int index))
            {
                index = known[key] = pin.Regions.Count;
                pin.Regions.Add(region);
            }

            pin.Region[r] = index;
        }
    }

    /// <summary>Gets whether no row was added.</summary>
    public bool IsEmpty => _new.Count == 0;

    /// <summary>
    /// Reads the store at <paramref name="offset"/> of <paramref name="table"/>; with <paramref name="pins"/>, the rows it writes are
    /// partly instanced at them (their parts that fold into the defaults left out), at <see cref="AxisPins.Mapped"/> for
    /// <paramref name="mapped"/> (avar version 2's store). With <paramref name="regroup"/>, <see cref="Write"/> regroups the rows
    /// and every table that names one must be renumbered with <see cref="Patch"/>.
    /// </summary>
    public static StoreCut Read(ReadOnlyMemory<byte> table, int offset, long fileOffset, AxisPins? pins = null, bool mapped = false, bool regroup = false)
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

        // Sets at one offset are read once; sets that do not overlap name no more regions than the table has bytes.
        var read = new Dictionary<uint, OldSet>();
        long named = 0;
        for (int s = 0; s < setCount; s++)
        {
            uint relative = BigEndian.UInt32(d, offset + 8 + (s * 4));
            if (relative == 0)
            {
                sets[s] = new OldSet(0, 0, 0, false, []);
                continue;
            }

            if (read.TryGetValue(relative, out OldSet shared))
            {
                sets[s] = shared;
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

            named += indexCount;
            if (named > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + at, "The item variation data sets overlap.");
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

            sets[s] = read[relative] = new OldSet((int)at + 6 + (indexCount * 2), items, words, longWords, regions);
        }

        return new StoreCut(table, axisCount, regionsAt, regionCount, sets, pins, mapped, regroup);
    }

    /// <summary>Gets whether the store is cut with pinned axes.</summary>
    public bool Pinned => _pin is not null;

    /// <summary>
    /// The new packed index of the row at old packed index <paramref name="packed"/>, the same for every call with it; no variation
    /// (or a row the store does not have, which varies nothing, or with pins one that varies nothing along the axes left) stays
    /// <see cref="ItemVariationStore.NoVariation"/>.
    /// </summary>
    public uint Add(uint packed)
    {
        int outer = (int)(packed >> 16), inner = (int)(packed & 0xFFFF);
        if (packed == ItemVariationStore.NoVariation || outer >= _sets.Length || inner >= _sets[outer].Items)
        {
            return ItemVariationStore.NoVariation;
        }

        if (_pin is null)
        {
            return Shared(outer, inner);
        }

        // With pins a row is decoded to tell where it goes: once for each, however many glyphs name it.
        if (!_pin.Added.TryGetValue(packed, out uint added))
        {
            _pin.Added[packed] = added = Varies(packed) ? Shared(outer, inner) : ItemVariationStore.NoVariation;
        }

        return added;
    }

    /// <summary>The columns of old set <paramref name="outer"/>.</summary>
    public int Width(int outer) => (uint)outer < (uint)_sets.Length ? _sets[outer].Regions.Length : 0;

    /// <summary>How many columns the rows at the old packed indexes <paramref name="packed"/>, all of one set, have a delta in.</summary>
    public int ColumnsNeeded(HashSet<uint> packed)
    {
        bool[]? needed = null;
        List<int> one = [0];
        foreach (uint p in packed)
        {
            int outer = (int)(p >> 16), inner = (int)(p & 0xFFFF);
            if (p == ItemVariationStore.NoVariation || outer >= _sets.Length || inner >= _sets[outer].Items)
            {
                continue;
            }

            one[0] = inner;
            int[] row = Rows(outer, one).Rows[0];
            needed ??= new bool[row.Length];
            for (int c = 0; c < row.Length; c++)
            {
                needed[c] |= row[c] != 0;
            }
        }

        return needed?.Count(n => n) ?? 0;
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
        if (_pin is not null)
        {
            return SharedByRegions(outer, inner);
        }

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
            if (row >= MaxSetRows)
            {
                throw new InvalidOperationException("A cut item variation data set has more than 65,535 rows.");
            }

            s.Index[inner] = row;
            s.Rows.Add(outer == ZeroSet ? -1 : inner);
        }

        return ((uint)set << 16) | (uint)row;
    }

    // With pins, rows go to a set by the regions left they vary in, whichever old sets they come from, so that the pins' sets merge.
    private uint SharedByRegions(int outer, int inner)
    {
        (int[] regions, int[][] rows) = Rows(outer, [outer == ZeroSet ? -1 : inner]);
        int[] varying = [.. Enumerable.Range(0, regions.Length).Where(c => rows[0][c] != 0).Select(c => regions[c]).Order()];
        string key = string.Join(",", varying);
        Dictionary<string, int> byRegions = _pin!.SharedByRegions ??= [];
        if (!byRegions.TryGetValue(key, out int set))
        {
            set = _new.Count;
            byRegions[key] = set;
            _new.Add(new MergedSet([], [], [], varying));
        }

        // The sets of the same regions share one index, of each row's new packed index.
        NewSet s = _new[set];
        int packed = (outer << 16) | (inner & 0xFFFF);
        if (!s.Index!.TryGetValue(packed, out int now))
        {
            if (s.Rows.Count == MaxSetRows)
            {
                // A set is full: the rows after it go into another for the same regions.
                set = _new.Count;
                byRegions[key] = set;
                _new.Add(new MergedSet([], s.Index, [], varying));
                s = _new[set];
            }

            now = (set << 16) | s.Rows.Count;
            s.Index![packed] = now;
            s.Rows.Add(outer == ZeroSet ? -1 : inner);
            ((MergedSet)s).Outers.Add(outer);
        }

        return (uint)now;
    }

    /// <summary>
    /// Whether the row at old packed index <paramref name="packed"/> varies anything as written: with pins, along the axes left.
    /// </summary>
    public bool Varies(uint packed)
    {
        int outer = (int)(packed >> 16), inner = (int)(packed & 0xFFFF);
        if (packed == ItemVariationStore.NoVariation || outer >= _sets.Length || inner >= _sets[outer].Items)
        {
            return false;
        }

        (_, int[][] rows) = Rows(outer, [inner]);
        return Array.Exists(rows[0], v => v != 0);
    }

    /// <summary>Whether the row at old packed index <paramref name="packed"/> has a delta, before rounding, in a region that varies along the axes left.</summary>
    public bool VariesAlongAxesLeft(uint packed)
    {
        int outer = (int)(packed >> 16), inner = (int)(packed & 0xFFFF);
        if (_pin is null || packed == ItemVariationStore.NoVariation || outer >= _sets.Length || inner >= _sets[outer].Items)
        {
            return false;
        }

        OldSet old = _sets[outer];
        int[] row = new int[old.Regions.Length];
        ReadRow(_table.Span, old, inner, row);
        for (int c = 0; c < row.Length; c++)
        {
            if (row[c] != 0 && _pin!.Region[old.Regions[c]] >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// For CFF2's blends with pins: each of old set <paramref name="outer"/>'s columns' new column (-1 where its region drops or
    /// folds into the default) and scalar, and the new set's width.
    /// </summary>
    public (int[] Columns, float[] Scalars, int Width) Blend(int outer)
    {
        (int[] column, int[] regions, float[] scalars) = Columns((uint)outer < (uint)_sets.Length ? outer : ZeroSet);
        return (column, scalars, regions.Length);
    }

    /// <summary>
    /// For CFF2 with pins: the store with every old set in its place, each with the regions over the axes left that
    /// <see cref="Blend"/> gives it, in its order, and no rows.
    /// </summary>
    public byte[] WriteBlendRegions()
    {
        // Sets at one offset are one set here too: its regions are worked out and written once.
        var used = new bool[_pin!.Regions.Count];
        var written = new Dictionary<int[], uint>(ReferenceEqualityComparer.Instance);
        for (int s = 0; s < _sets.Length; s++)
        {
            if (written.TryAdd(_sets[s].Regions, 0))
            {
                foreach (int region in Columns(s).Regions)
                {
                    used[region] = true;
                }
            }
        }

        var regionMap = new int[used.Length];
        int regions = 0;
        for (int r = 0; r < used.Length; r++)
        {
            regionMap[r] = used[r] ? regions++ : -1;
        }

        var w = new ByteWriter();
        w.U16(1);
        w.U32((uint)(8 + (4 * _sets.Length)));
        w.U16(_sets.Length);
        for (int s = 0; s < _sets.Length; s++)
        {
            w.U32(0);
        }

        w.U16(_pin!.Pins.Remaining);
        w.U16(regions);
        for (int r = 0; r < used.Length; r++)
        {
            if (used[r])
            {
                foreach (short v in _pin!.Regions[r])
                {
                    w.U16(v);
                }
            }
        }

        for (int s = 0; s < _sets.Length; s++)
        {
            int[] old = _sets[s].Regions;
            uint at = written[old];
            if (at == 0)
            {
                written[old] = at = (uint)w.Length;
                int[] left = Columns(s).Regions;
                w.U16(0);
                w.U16(0);
                w.U16(left.Length);
                foreach (int region in left)
                {
                    w.U16(regionMap[region]);
                }
            }

            w.PatchU32(8 + (s * 4), at);
        }

        return w.ToArray();
    }

    /// <summary>
    /// The rows <paramref name="inners"/> (-1 for zeros) of old set <paramref name="outer"/> (or none), by region: the old set's
    /// regions, or with pins the regions over the axes left that its regions become, each delta the sum of the old ones scaled by
    /// their scalars, rounded.
    /// </summary>
    private (int[] Regions, int[][] Rows) Rows(int outer, List<int> inners)
    {
        ReadOnlySpan<byte> d = _table.Span;
        OldSet old = outer == ZeroSet ? default : _sets[outer];
        int[] oldRegions = old.Regions ?? [];
        int width = oldRegions.Length;
        if (_pin is null)
        {
            var plain = new int[inners.Count][];
            for (int r = 0; r < inners.Count; r++)
            {
                plain[r] = new int[width];
                if (inners[r] >= 0)
                {
                    ReadRow(d, old, inners[r], plain[r]);
                }
            }

            return (oldRegions, plain);
        }

        (int[] column, int[] regions, _) = Columns(outer);
        int[] raw = new int[width];
        double[] sums = new double[regions.Length];
        var rows = new int[inners.Count][];
        for (int r = 0; r < inners.Count; r++)
        {
            rows[r] = new int[regions.Length];
            if (inners[r] < 0)
            {
                continue;
            }

            ReadRow(d, old, inners[r], raw);
            Array.Clear(sums);
            for (int c = 0; c < width; c++)
            {
                if (column[c] >= 0)
                {
                    sums[column[c]] += (double)_pin!.Scalars[oldRegions[c]] * raw[c];
                }
            }

            for (int c = 0; c < sums.Length; c++)
            {
                rows[r][c] = (int)Math.Floor(sums[c] + 0.5);
            }
        }

        return (regions, rows);
    }

    // With pins, each old column's new column (where its region over the axes left first appears, -1 for one that drops or
    // folds) and the new columns' regions, worked out once for each old set.
    private (int[] Column, int[] Regions, float[] Scalars) Columns(int outer)
    {
        int[] oldRegions = outer == ZeroSet ? [] : _sets[outer].Regions;
        if (!_pin!.Columns.TryGetValue(oldRegions, out var columns))
        {
            var at = new Dictionary<int, int>();
            var regions = new List<int>();
            int[] column = new int[oldRegions.Length];
            for (int c = 0; c < oldRegions.Length; c++)
            {
                int region = _pin.Region[oldRegions[c]];
                column[c] = -1;
                if (region >= 0 && !at.TryGetValue(region, out column[c]))
                {
                    at[region] = column[c] = regions.Count;
                    regions.Add(region);
                }
            }

            float[] scalars = new float[oldRegions.Length];
            for (int c = 0; c < oldRegions.Length; c++)
            {
                scalars[c] = _pin.Scalars[oldRegions[c]];
            }

            _pin.Columns[oldRegions] = columns = (column, [.. regions], scalars);
        }

        return columns;
    }

    // Rows() for the in-order set, whose items can name a row many times over: a large one holds each row once, and also gives
    // the rows that differ.
    private (int[] Regions, int[][] Rows, int[][] Distinct) InOrderRows(int outer, List<int> inners)
    {
        if ((long)inners.Count * Width(outer) <= VariationSubsetter.SmallImplicit)
        {
            (int[] small, int[][] all) = Rows(outer, inners);
            return (small, all, all);
        }

        var at = new Dictionary<int, int>();
        var one = new List<int>();
        foreach (int inner in inners)
        {
            if (at.TryAdd(inner, one.Count))
            {
                one.Add(inner);
            }
        }

        (int[] regions, int[][] distinct) = Rows(outer, one);
        var rows = new int[inners.Count][];
        for (int r = 0; r < rows.Length; r++)
        {
            rows[r] = distinct[at[inners[r]]];
        }

        return (regions, rows, distinct);
    }

    /// <summary>A set of rows from several old sets, by its regions left: each row's deltas moved to those regions' columns.</summary>
    private (int[] Regions, int[][] Rows) MergedRows(MergedSet set)
    {
        int[] regions = set.Regions;
        var columnOf = new Dictionary<int, int>(regions.Length);
        for (int c = 0; c < regions.Length; c++)
        {
            columnOf[regions[c]] = c;
        }

        var rows = new int[set.Rows.Count][];
        for (int r = 0; r < rows.Length; r++)
        {
            rows[r] = new int[regions.Length];
            if (set.Rows[r] < 0)
            {
                continue;
            }

            (int[] own, int[][] values) = Rows(set.Outers[r], [set.Rows[r]]);
            for (int c = 0; c < own.Length; c++)
            {
                if (values[0][c] != 0)
                {
                    rows[r][columnOf[own[c]]] = values[0][c];
                }
            }
        }

        return (regions, rows);
    }

    /// <summary>Writes the store: format 1, the regions the rows use, then each set with its columns narrowed.</summary>
    public byte[] Write()
    {
        ReadOnlySpan<byte> d = _table.Span;

        // Each new set's deltas by region, and the columns any row needs.
        int regionSpace = _pin is null ? _regionCount : _pin.Regions.Count;
        var deltas = new int[_new.Count][][];
        // Without pins each set's regions are its old set's, so only pins need them kept.
        int[][]? regionsBySet = _pin is null ? null : new int[_new.Count][];
        var used = new bool[regionSpace];
        var columns = new List<int>[_new.Count];
        for (int s = 0; s < _new.Count; s++)
        {
            NewSet set = _new[s];
            int[] regionsOfSet;
            int[][]? differing = null;
            if (set is MergedSet merged)
            {
                (regionsOfSet, deltas[s]) = MergedRows(merged);
            }
            else if (set.Index is null)
            {
                (regionsOfSet, deltas[s], differing) = InOrderRows(set.OldOuter, set.Rows);
            }
            else
            {
                (regionsOfSet, deltas[s]) = Rows(set.OldOuter, set.Rows);
            }

            if (regionsBySet is not null)
            {
                regionsBySet[s] = regionsOfSet;
            }

            int width = regionsOfSet.Length;
            var any = new bool[width];
            foreach (int[] row in differing ?? deltas[s])
            {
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
                    used[regionsOfSet[c]] = true;
                }
            }
        }

        var regionMap = new int[regionSpace];
        int regions = 0;
        for (int r = 0; r < regionSpace; r++)
        {
            regionMap[r] = used[r] ? regions++ : -1;
        }

        _written = true;
        if (_regroup && WriteRegrouped(deltas, regionsBySet, columns, regionMap, used, regionSpace, regions) is { } store)
        {
            foreach ((byte[] patched, int[] at) in _patches ?? [])
            {
                Renumber(patched, at);
            }

            _patches = null;
            return store;
        }

        _patches = null;
        var w = new ByteWriter();
        WriteHeader(w, _new.Count, used, regionSpace, regions);
        for (int s = 0; s < _new.Count; s++)
        {
            w.PatchU32(8 + (s * 4), (uint)w.Length);
            int[] regionsOf = regionsBySet?[s] ?? (_new[s].OldOuter == ZeroSet ? [] : _sets[_new[s].OldOuter].Regions);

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

    // Format 1, room for the offsets of setCount sets, and the region list of the used regions.
    private void WriteHeader(ByteWriter w, int setCount, bool[] used, int regionSpace, int regions)
    {
        ReadOnlySpan<byte> d = _table.Span;
        w.U16(1);
        w.U32((uint)(8 + (4 * setCount)));
        w.U16(setCount);
        for (int s = 0; s < setCount; s++)
        {
            w.U32(0);
        }

        w.U16(_pin?.Pins.Remaining ?? _axisCount);
        w.U16(regions);
        for (int r = 0; r < regionSpace; r++)
        {
            if (!used[r])
            {
                continue;
            }

            if (_pin is null)
            {
                w.Bytes(d.Slice(_regionsAt + 4 + (r * _axisCount * 6), _axisCount * 6));
            }
            else
            {
                foreach (short v in _pin!.Regions[r])
                {
                    w.U16(v);
                }
            }
        }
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

    // A new set: rows of one old set.
    private record NewSet(int OldOuter, List<int> Rows, Dictionary<int, int>? Index);

    // With pins, rows of any old sets (Outers) whose deltas fall in the same regions left.
    private sealed record MergedSet(List<int> Rows, Dictionary<int, int> Index, List<int> Outers, int[] Regions) : NewSet(ZeroSet, Rows, Index);

    // Each old region's scalar over the pinned axes and its region over the axes left (-1 when it drops or folds into the defaults),
    // those regions (three F2Dot14 values per axis left), and the new sets by the regions their rows vary in.
    private sealed class Pinning(AxisPins pins, float[] scalars, int[] region, List<short[]> regions)
    {
        public AxisPins Pins { get; } = pins;

        public float[] Scalars { get; } = scalars;

        public int[] Region { get; } = region;

        public List<short[]> Regions { get; } = regions;

        public Dictionary<string, int>? SharedByRegions { get; set; }

        // Each row's new packed index, by its old one, and each old set's new columns.
        public Dictionary<uint, uint> Added { get; } = [];

        // By the old set's region array, which sets at one offset share.
        public Dictionary<int[], (int[] Column, int[] Regions, float[] Scalars)> Columns { get; } = new(ReferenceEqualityComparer.Instance);
    }
}
