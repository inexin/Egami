using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests;

/// <summary>Small fonts built table by table, for the subsetter's checks and limits.</summary>
internal static class SubsetTestFonts
{
    public static byte[] Join(params byte[][] parts) => [.. parts.SelectMany(p => p)];

    public static byte[] Repeat(int count, params byte[] part) => [.. Enumerable.Range(0, count).SelectMany(_ => part)];

    public static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    public static byte[] U24(int value) => [(byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public static byte[] U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public static byte[] Tag(string tag) => Encoding.ASCII.GetBytes(tag);

    public static ushort[] Glyphs(int count) => [.. Enumerable.Range(0, count).Select(i => (ushort)i)];

    public static Typeface Load(IReadOnlyDictionary<string, byte[]> tables) => Typeface.FromMemory(Sfnt(tables));

    public static byte[] Sfnt(IReadOnlyDictionary<string, byte[]> tables)
    {
        KeyValuePair<string, byte[]>[] sorted = [.. tables.OrderBy(t => t.Key, StringComparer.Ordinal)];
        var w = new MemoryStream();
        w.Write(U32(tables.ContainsKey("CFF2") ? 0x4F54544F : 0x00010000));
        w.Write(U16(sorted.Length));
        w.Write(new byte[6]);
        int offset = 12 + (16 * sorted.Length);
        foreach ((string tag, byte[] data) in sorted)
        {
            w.Write(Tag(tag));
            w.Write(U32(0));
            w.Write(U32(offset));
            w.Write(U32(data.Length));
            offset += (data.Length + 3) & ~3;
        }

        foreach ((_, byte[] data) in sorted)
        {
            w.Write(data);
            w.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        return w.ToArray();
    }

    /// <summary>A square simple glyph.</summary>
    public static byte[] Box() => Join(
        U16(1), U16(0), U16(0), U16(500), U16(700), U16(3), U16(0),
        [1, 1, 1, 1],
        U16(0), U16(0), U16(500), U16(0), U16(0), U16(700), U16(0), U16(-700));

    /// <summary>A TrueType font of the glyphs given, "A" mapped to glyph 1.</summary>
    public static Dictionary<string, byte[]> TrueType(IReadOnlyList<byte[]> glyphs)
    {
        var glyf = new MemoryStream();
        var loca = new MemoryStream();
        foreach (byte[] glyph in glyphs)
        {
            loca.Write(U32(glyf.Length));
            glyf.Write(glyph);
            if (glyf.Length % 2 != 0)
            {
                glyf.WriteByte(0);
            }
        }

        loca.Write(U32(glyf.Length));
        Dictionary<string, byte[]> tables = Common(glyphs.Count, 0x00010000);
        tables["glyf"] = glyf.Length == 0 ? [0, 0] : glyf.ToArray();
        tables["loca"] = loca.ToArray();
        return tables;
    }

    /// <summary>A TrueType font of <paramref name="count"/> square glyphs.</summary>
    public static Dictionary<string, byte[]> Boxes(int count) => TrueType([.. Enumerable.Repeat(Box(), count)]);

    private static Dictionary<string, byte[]> Common(int glyphs, uint maxpVersion)
    {
        byte[] head = Join(
            U32(0x00010000), U32(0x00010000), U32(0), U32(0x5F0F3CF5), U16(0), U16(1000), new byte[16],
            U16(0), U16(0), U16(1000), U16(1000), U16(0), U16(8), U16(2), U16(1), U16(0));
        byte[] maxp = maxpVersion == 0x00005000
            ? Join(U32(maxpVersion), U16(glyphs))
            : Join(U32(maxpVersion), U16(glyphs), U16(65535), U16(1000), U16(65535), U16(1000), U16(2), U16(64), U16(64), U16(64), U16(16), U16(512), U16(65535), U16(200), U16(16));
        return new()
        {
            ["head"] = head,
            ["hhea"] = Join(U32(0x00010000), U16(800), U16(-200), U16(0), U16(1000), new byte[22], U16(glyphs)),
            ["maxp"] = maxp,
            ["hmtx"] = Repeat(glyphs, Join(U16(500), U16(0))),
            ["cmap"] = Join(U16(0), U16(1), U16(3), U16(10), U32(12), Format12()),
        };
    }

    public static byte[] Format12() => Join(U16(12), U16(0), U32(28), U32(0), U32(1), U32(0x41), U32(0x41), U32(1));

    /// <summary>fvar with the axes wght (400 to 900) and, with two, wdth (50 to 200, default 100).</summary>
    public static byte[] Fvar(int axes, int instanceCount = 0, int instanceSize = 0)
    {
        byte[] weight = Join(Tag("wght"), U32(100 << 16), U32(400 << 16), U32(900 << 16), U16(0), U16(256));
        byte[] width = Join(Tag("wdth"), U32(50 << 16), U32(100 << 16), U32(200 << 16), U16(0), U16(257));
        return Join(
            U32(0x00010000), U16(16), U16(2), U16(axes), U16(20), U16(instanceCount), U16(instanceSize == 0 ? 4 + (4 * axes) : instanceSize),
            weight, axes > 1 ? width : []);
    }

    /// <summary>A gvar table with the long offsets given and no shared tuples.</summary>
    public static byte[] Gvar(int axes, long[] offsets, byte[] data) => Join(
        U16(1), U16(0), U16(axes), U16(0), U32(20), U16(offsets.Length - 1), U16(1), U32(20 + (4 * offsets.Length)),
        Join([.. offsets.Select(o => U32(o))]), data);

    /// <summary>gvar for <paramref name="glyphs"/> glyphs, none of which varies.</summary>
    public static byte[] EmptyGvar(int axes, int glyphs) => Gvar(axes, new long[glyphs + 1], []);

    /// <summary>An ItemVariationStore of regions (start, peak and end for each axis) and sets (region indexes, then byte rows).</summary>
    public static byte[] Store(int axes, short[][] regions, params (int[] Regions, int Items, byte[] Rows)[] sets)
    {
        var data = new MemoryStream();
        var offsets = new List<byte[]>();
        int first = 8 + (4 * sets.Length);
        foreach ((int[] indexes, int items, byte[] rows) in sets)
        {
            offsets.Add(U32(first + data.Length));
            data.Write(Join(U16(items), U16(0), U16(indexes.Length), Join([.. indexes.Select(U16)]), rows));
        }

        return Join(
            U16(1), U32(first + data.Length), U16(sets.Length), Join([.. offsets]), data.ToArray(),
            U16(axes), U16(regions.Length), Join([.. regions.Select(r => Join([.. r.Select(v => U16(v))]))]));
    }

    /// <summary>HVAR over a store, with up to three delta-set index maps of 4-byte entries (null for none).</summary>
    public static byte[] Hvar(byte[] store, params uint[]?[] maps)
    {
        byte[][] written = [.. maps.Select(m => m is null ? [] : Join([0, 0x3F], U16(m.Length), Join([.. m.Select(e => U32(e))])))];
        var offsets = new List<byte[]>();
        int next = 20 + store.Length;
        for (int m = 0; m < 3; m++)
        {
            byte[] map = m < written.Length ? written[m] : [];
            offsets.Add(U32(map.Length == 0 ? 0 : next));
            next += map.Length;
        }

        return Join(U32(0x00010000), U32(20), Join([.. offsets]), store, Join(written));
    }

    /// <summary>A CFF2 font over two axes: its charstrings, global subroutines and variation store.</summary>
    public static Dictionary<string, byte[]> Cff2(IReadOnlyList<byte[]> charStrings, IReadOnlyList<byte[]>? subrs = null, byte[]? store = null)
    {
        static byte[] Index(IReadOnlyList<byte[]> items)
        {
            if (items.Count == 0)
            {
                return U32(0);
            }

            var offsets = new List<byte[]> { U32(1) };
            int next = 1;
            foreach (byte[] item in items)
            {
                offsets.Add(U32(next += item.Length));
            }

            return Join(U32(items.Count), [4], Join([.. offsets]), Join([.. items]));
        }

        static byte[] Int(int v) => Join([29], U32(v));
        store ??= Store(2, [[0, 0x4000, 0x4000, 0, 0, 0]], ([0], 0, []));
        static byte[] Top(int strings, int fonts, int variations) => Join([29], U32(strings), [17], [29], U32(fonts), [12, 36], [29], U32(variations), [24]);
        byte[] global = Index(subrs ?? []);
        int stringsAt = 5 + Top(0, 0, 0).Length + global.Length;
        byte[] strings = Index(charStrings);
        int fontsAt = stringsAt + strings.Length;
        byte[] fonts = Index([Join(Int(0), Int(stringsAt), [18])]);
        byte[] top = Top(stringsAt, fontsAt, fontsAt + fonts.Length);
        Dictionary<string, byte[]> tables = Common(charStrings.Count, 0x00005000);
        tables["CFF2"] = Join([2, 0, 5], U16(top.Length), top, global, strings, fonts, U16(store.Length), store);
        tables["fvar"] = Fvar(2);
        return tables;
    }

    /// <summary>Type 2 charstring numbers.</summary>
    public static byte[] Numbers(params int[] values) => Join([.. values.Select(v => Join([28], U16(v)))]);

    /// <summary>A call of one of fewer than 1,240 global subroutines.</summary>
    public static byte[] CallGlobal(int index) => [(byte)(index - 107 + 139), 29];

    /// <summary>A GPOS of one "kern" feature whose lookups all have the one subtable given per lookup.</summary>
    public static byte[] Gpos(int type, params byte[][][] lookups)
    {
        byte[] scripts = Join(U16(1), Tag("DFLT"), U16(8), U16(4), U16(0), U16(0), U16(0xFFFF), U16(1), U16(0));
        byte[] features = Join(U16(1), Tag("kern"), U16(8), U16(0), U16(lookups.Length), Join([.. Enumerable.Range(0, lookups.Length).Select(U16)]));
        byte[][] written = [.. lookups.Select(subtables =>
        {
            // Every subtable after the lookup's offsets, as extension lookups, so that 16-bit offsets always reach.
            var w = new MemoryStream();
            w.Write(Join(U16(9), U16(0), U16(subtables.Length)));
            int header = 6 + (2 * subtables.Length);
            for (int i = 0; i < subtables.Length; i++)
            {
                w.Write(U16(header + (8 * i)));
            }

            long at = header + (8L * subtables.Length);
            for (int i = 0; i < subtables.Length; i++)
            {
                w.Write(Join(U16(1), U16(type), U32(at - (header + (8 * i)))));
                at += subtables[i].Length;
            }

            foreach (byte[] subtable in subtables)
            {
                w.Write(subtable);
            }

            return w.ToArray();
        })];
        var list = new MemoryStream();
        list.Write(U16(written.Length));
        int offset = 2 + (2 * written.Length);
        foreach (byte[] lookup in written)
        {
            list.Write(U16(offset));
            offset += lookup.Length;
        }

        foreach (byte[] lookup in written)
        {
            list.Write(lookup);
        }

        return Join(U32(0x00010000), U16(10), U16(10 + scripts.Length), U16(10 + scripts.Length + features.Length), scripts, features, list.ToArray());
    }

    /// <summary>A format 2 coverage or class table of range records.</summary>
    public static byte[] Ranges(int count, int first, int last, int value = 0) => Join(U16(2), U16(count), Repeat(count, Join(U16(first), U16(last), U16(value))));

    /// <summary>The bytes this thread allocates running <paramref name="action"/>.</summary>
    public static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    public static ReadOnlySpan<byte> Table(FontSubset subset, string tag)
    {
        ReadOnlySpan<byte> font = subset.Data.Span;
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font[4..]); i++)
        {
            int record = 12 + (16 * i);
            if (font.Slice(record, 4).SequenceEqual(Tag(tag)))
            {
                return font.Slice(BinaryPrimitives.ReadInt32BigEndian(font[(record + 8)..]), BinaryPrimitives.ReadInt32BigEndian(font[(record + 12)..]));
            }
        }

        return default;
    }
}
