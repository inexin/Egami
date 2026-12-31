// The kern subsetting follows fontTools' subset module (MIT) and the shaper's reading of the table (after HarfBuzz's hb-kern.hh;
// see THIRD-PARTY-NOTICES.md); vmtx, vhea and VORG follow the OpenType specification.
using Egami.Fonts.Layout;
using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

using static Egami.Fonts.Shaping.OtData;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// The legacy kern table and the vertical metrics (vhea, vmtx, VORG) of a <see cref="SubsetOptions.LayoutClosure"/> subset, cut
/// down to the kept glyphs and renumbered, so the subset kerns and sets vertical text as the full face does.
/// </summary>
internal static class MetricsSubsetter
{
    private static readonly FontTag s_vhea = new("vhea");
    private static readonly FontTag s_vmtx = new("vmtx");
    private static readonly FontTag s_vorg = new("VORG");
    private static readonly uint s_dflt = ShapeMapBuilder.Tag("DFLT");
    private static readonly uint s_dfltLower = ShapeMapBuilder.Tag("dflt");
    private static readonly uint s_latn = ShapeMapBuilder.Tag("latn");
    private static readonly uint s_hebr = ShapeMapBuilder.Tag("hebr");
    private static readonly uint s_kern = ShapeMapBuilder.Tag("kern");

    public static void Write(Typeface face, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables, bool varied)
    {
        bool retain = options.RetainGlyphIds;
        if (face.TryGetTable(Tags.Kern, out ReadOnlyMemory<byte> kern) &&
            (options.KeepTables.Contains(Tags.Kern) || !GposKernsInstead(tables.GetValueOrDefault(Tags.Gpos.Value), kern, options.Characters)) &&
            Kern(kern.Span, map, retain) is byte[] written)
        {
            tables[Tags.Kern.Value] = written;
        }

        Vertical(face, map, retain, tables, varied);
    }

    /// <summary>
    /// Whether the shaper never reads the kern table beside the subset's GPOS: it reads it only for a run whose GPOS script and
    /// language system have no kern feature, or whose shaper turns GPOS off (Hebrew without a hebr script). So the kern table goes
    /// when every language system of every script has kern, a run of any script finds a script (DFLT, dflt or latn is there),
    /// Hebrew text finds hebr, every subtable is horizontal (vertical runs ask for vkrn) and <see cref="Typeface.GetKerning"/> finds
    /// GPOS pairs too, as pyftsubset and hb-subset drop it beside GPOS.
    /// </summary>
    internal static bool GposKernsInstead(byte[]? gpos, ReadOnlyMemory<byte> kern, IReadOnlyCollection<int>? characters)
    {
        if (gpos is null || new KernTable(kern).HasVertical)
        {
            return false;
        }

        var table = new LayoutTable(gpos, isGpos: true);
        if (!table.HasData || (table.FindScript(s_dflt) < 0 && table.FindScript(s_dfltLower) < 0 && table.FindScript(s_latn) < 0))
        {
            return false;
        }

        for (int script = 0; script < table.ScriptCount; script++)
        {
            int languages = U16(gpos, table.GetScript(script) + 2);
            for (int language = -1; language < languages; language++)
            {
                if (!HasKern(table, table.GetLangSys(script, language)))
                {
                    return false;
                }
            }
        }

        if (table.FindScript(s_hebr) < 0 && (characters is null || characters.Any(c => UnicodeData.GetScript(c).Code == "Hebr")))
        {
            return false;
        }

        return Kerning.Read(gpos, 0, [], 0) is { IsEmpty: false, FromGpos: true };
    }

    private static bool HasKern(LayoutTable table, int langSys)
    {
        if (langSys == 0)
        {
            return false;
        }

        if (table.GetFeatureTag(table.GetRequiredFeature(langSys)) == s_kern)
        {
            return true;
        }

        foreach (int feature in table.GetLangSysFeatures(langSys))
        {
            if (table.GetFeatureTag(feature) == s_kern)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The kern table with each format 0 subtable's pairs of kept glyphs, renumbered and sorted (only pairs the shaper's binary
    /// search finds, so an unsorted table kerns as before); other formats stay only while glyph ids do. Null when nothing is left.
    /// </summary>
    public static byte[]? Kern(ReadOnlySpan<byte> d, Dictionary<ushort, ushort> map, bool retain)
    {
        if (d.Length < 4)
        {
            return null;
        }

        bool apple = U16(d, 0) != 0;
        if (apple && U32(d, 0) != 0x00010000)
        {
            return null;
        }

        int headerSize = apple ? 8 : 6;
        long count = apple ? U32(d, 4) : U16(d, 2);
        int at = apple ? 8 : 4;
        List<byte[]> subtables = [];

        // A subtable is read by its counts, not its length, so many can name the same bytes: what they read is counted together,
        // pairs, the glyphs looked up in class tables and the class values alike. Far above what a font needs, whose pairs are read
        // once and whose class subtables are few.
        long read = 0, budget = Math.Max(1 << 24, 4L * d.Length);
        for (long i = 0; i < count && at + headerSize <= d.Length; i++)
        {
            long length = apple ? U32(d, at) : U16(d, at + 2);
            int format = apple ? d[at + 5] : d[at + 4];
            int end = (int)Math.Min(d.Length, at + Math.Max(length, headerSize));
            if (format == 0 && at + headerSize + 8 <= d.Length)
            {
                read += Math.Min(U16(d, at + headerSize), (d.Length - at - headerSize - 8) / 6);
            }
            else if (format == 2 && !retain)
            {
                read += map.Count;
            }

            CheckRead(read, budget, at);

            if (format == 0)
            {
                if (Format0(d, at, headerSize, map, apple) is byte[] pairs)
                {
                    subtables.Add(pairs);
                }
            }
            else if (format == 2 && !retain)
            {
                if (Format2(d, at, headerSize, map, apple, ref read, budget) is byte[] classes)
                {
                    subtables.Add(classes);
                }
            }
            else if (retain)
            {
                subtables.Add(d[at..end].ToArray());
            }

            if (length < headerSize || length > d.Length - at)
            {
                break;
            }

            at += (int)length;
        }

        if (subtables.Count == 0)
        {
            return null;
        }

        var w = new ByteWriter();
        if (apple)
        {
            w.U32(0x00010000);
            w.U32((uint)subtables.Count);
        }
        else
        {
            w.U16(0);
            w.U16(subtables.Count);
        }

        subtables.ForEach(s => w.Bytes(s));
        return w.ToArray();
    }

    private static void CheckRead(long read, long budget, int at)
    {
        if (read > budget)
        {
            throw FontErrors.Corrupt(at, "The kern table's subtables overlap.");
        }
    }

    private static byte[]? Format0(ReadOnlySpan<byte> d, int subtable, int headerSize, Dictionary<ushort, ushort> map, bool apple)
    {
        int body = subtable + headerSize;
        if (body + 8 > d.Length)
        {
            return null;
        }

        int count = U16(d, body);
        List<(uint Key, short Value)> pairs = [];
        for (int i = 0; i < count && body + 8 + (i * 6) + 6 <= d.Length; i++)
        {
            int r = body + 8 + (i * 6);
            uint key = U32(d, r);
            if (map.TryGetValue((ushort)(key >> 16), out ushort left) && map.TryGetValue((ushort)key, out ushort right) && Found(d, body, count, key) == r)
            {
                pairs.Add((((uint)left << 16) | right, (short)S16(d, r + 4)));
            }
        }

        if (pairs.Count == 0)
        {
            return null;
        }

        pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
        int entrySelector = 0;
        while ((2 << entrySelector) <= pairs.Count)
        {
            entrySelector++;
        }

        int searchRange = (1 << entrySelector) * 6;
        int length = headerSize + 8 + (pairs.Count * 6);
        var w = new ByteWriter(length);
        if (apple)
        {
            w.U32((uint)length);
            w.Bytes(d.Slice(subtable + 4, 4));
        }
        else
        {
            // The length field is 16 bits; as in fonts with more pairs, the shaper reads the pairs by their count.
            w.U16(U16(d, subtable));
            w.U16(length & 0xFFFF);
            w.Bytes(d.Slice(subtable + 4, 2));
        }

        w.U16(pairs.Count);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((pairs.Count * 6) - searchRange);
        foreach ((uint key, short value) in pairs)
        {
            w.U32(key);
            w.U16(value);
        }

        return w.ToArray();
    }

    /// <summary>
    /// A format 2 subtable cut to the kept glyphs: the rows and columns their classes name, in the order of the old ones, with class
    /// tables over the new glyph ids. Each value is the one the shaper reads for the old glyphs (0 for a missing class or an offset
    /// before the array); null when no kept pair kerns or the offsets would not fit.
    /// </summary>
    private static byte[]? Format2(ReadOnlySpan<byte> d, int subtable, int headerSize, Dictionary<ushort, ushort> map, bool apple, ref long read, long budget)
    {
        int body = subtable + headerSize;
        int leftTable = subtable + U16(d, body + 2), rightTable = subtable + U16(d, body + 4), array = subtable + U16(d, body + 6);
        var leftOf = new SortedDictionary<ushort, int>();
        var rightOf = new SortedDictionary<ushort, int>();
        var rows = new SortedSet<int>();
        var columns = new SortedSet<int>();
        foreach ((ushort old, ushort now) in map)
        {
            if (ClassValue(d, leftTable, old) is int l and not 0)
            {
                leftOf[now] = l;
                rows.Add(l);
            }

            if (ClassValue(d, rightTable, old) is int r and not 0)
            {
                rightOf[now] = r;
                columns.Add(r);
            }
        }

        int[] rowValues = [.. rows], columnValues = [.. columns];

        // The array starts with a row and a column of zeros, class 0's: a glyph without a class adds nothing to the offset, so it
        // reads them. Row i + 1 is at the array plus i + 1 rows, column j at 2 + 2j. Where the last row's offset would not fit,
        // nothing is kept, so the values are not read either.
        int leftAt = headerSize + 8, rightAt = leftAt + ClassTableSize(leftOf), arrayAt = rightAt + ClassTableSize(rightOf);
        if (arrayAt + (rowValues.Length * (columnValues.Length + 1L) * 2) > 0xFFFF)
        {
            return null;
        }

        read += (long)rowValues.Length * columnValues.Length;
        CheckRead(read, budget, subtable);
        short[] values = new short[rowValues.Length * columnValues.Length];
        bool any = false;
        for (int i = 0; i < rowValues.Length; i++)
        {
            for (int j = 0; j < columnValues.Length; j++)
            {
                int at = subtable + rowValues[i] + columnValues[j];
                short value = at < array ? (short)0 : S16(d, at);
                values[(i * columnValues.Length) + j] = value;
                any |= value != 0;
            }
        }

        if (!any)
        {
            return null;
        }

        int rowWidth = (columnValues.Length + 1) * 2;
        int length = arrayAt + ((rowValues.Length + 1) * rowWidth);
        if (!apple && length > 0xFFFF)
        {
            return null;
        }

        var w = new ByteWriter(length);
        if (apple)
        {
            w.U32((uint)length);
            w.Bytes(d.Slice(subtable + 4, 4));
        }
        else
        {
            w.U16(U16(d, subtable));
            w.U16(length);
            w.Bytes(d.Slice(subtable + 4, 2));
        }

        w.U16(rowWidth);
        w.U16(leftAt);
        w.U16(rightAt);
        w.U16(arrayAt);
        ClassTable(w, leftOf, l => arrayAt + ((Array.BinarySearch(rowValues, l) + 1) * rowWidth));
        ClassTable(w, rightOf, r => 2 + (Array.BinarySearch(columnValues, r) * 2));
        for (int k = 0; k <= columnValues.Length; k++)
        {
            w.U16(0);
        }

        for (int i = 0; i < rowValues.Length; i++)
        {
            w.U16(0);
            for (int j = 0; j < columnValues.Length; j++)
            {
                w.U16((ushort)values[(i * columnValues.Length) + j]);
            }
        }

        return w.ToArray();
    }

    private static int ClassValue(ReadOnlySpan<byte> d, int table, ushort glyph)
    {
        int i = glyph - U16(d, table);
        return i >= 0 && i < U16(d, table + 2) ? U16(d, table + 4 + (i * 2)) : 0;
    }

    private static int ClassTableSize(SortedDictionary<ushort, int> classes) => 4 + (classes.Count == 0 ? 0 : (classes.Keys.Last() - classes.Keys.First() + 1) * 2);

    private static void ClassTable(ByteWriter w, SortedDictionary<ushort, int> classes, Func<int, int> value)
    {
        if (classes.Count == 0)
        {
            w.U16(0);
            w.U16(0);
            return;
        }

        int first = classes.Keys.First(), last = classes.Keys.Last();
        w.U16(first);
        w.U16(last - first + 1);
        for (int glyph = first; glyph <= last; glyph++)
        {
            w.U16(classes.TryGetValue((ushort)glyph, out int old) ? value(old) : 0);
        }
    }

    /// <summary>The record the shaper's binary search finds for a key, or -1.</summary>
    private static int Found(ReadOnlySpan<byte> d, int body, int count, uint key)
    {
        int lo = 0, hi = count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int r = body + 8 + (mid * 6);
            uint k = r + 4 <= d.Length ? U32(d, r) : 0;
            if (key < k)
            {
                hi = mid - 1;
            }
            else if (key > k)
            {
                lo = mid + 1;
            }
            else
            {
                return r;
            }
        }

        return -1;
    }

    /// <summary>
    /// vhea and vmtx, the trailing glyphs that share the last advance sharing it, and VORG with the kept glyphs' origins, as the shaper reads them; at a
    /// variation position with the varied advances and origins, rounded.
    /// </summary>
    private static void Vertical(Typeface face, Dictionary<ushort, ushort> map, bool retain, SortedDictionary<uint, byte[]> tables, bool varied)
    {
        VerticalTables vertical = VerticalTables.For(face);
        if (!vertical.HasVmtx && !vertical.HasVorg)
        {
            return;
        }

        int glyphCount = retain ? (map.Count == 0 ? 0 : map.Keys.Max() + 1) : map.Count;
        var oldOf = new int[glyphCount];
        Array.Fill(oldOf, -1);
        foreach ((ushort old, ushort now) in map)
        {
            oldOf[now] = old;
        }

        ShapeFont? font = varied ? new ShapeFont(face) : null;
        Func<int, int?> yMax = StaticYMax(tables);
        if (vertical.HasVmtx && face.TryGetTable(s_vhea, out ReadOnlyMemory<byte> vhea) && vhea.Length >= 36)
        {
            int[] pooled = System.Buffers.ArrayPool<int>.Shared.Rent(glyphCount * 2);
            Span<int> advances = pooled.AsSpan(0, glyphCount), bearings = pooled.AsSpan(glyphCount, glyphCount);
            int advanceMax = 0;
            for (int now = 0; now < glyphCount; now++)
            {
                int old = oldOf[now];
                int advance = 0, bearing = 0;
                if (old >= 0)
                {
                    advance = vertical.GetAdvance((uint)old);
                    bearing = vertical.GetTopBearing((uint)old);
                    if (font is not null)
                    {
                        advance = -font.GetVAdvance((uint)old);
                        if (!vertical.HasVorg && face.Glyf is not null)
                        {
                            // The shaper's vertical origin is the top phantom point, the glyph's top plus its top bearing.
                            font.GetVOrigin((uint)old, out _, out int origin);
                            bearing = origin - (yMax(now) ?? 0);
                        }
                    }
                }

                advances[now] = advance;
                bearings[now] = bearing;
                advanceMax = Math.Max(advanceMax, advance);
            }

            // The glyphs at the end that share the last advance keep only their bearings, as numOfLongVerMetrics allows.
            int metrics = SfntWriter.LongMetrics(advances);
            var vmtx = new ByteWriter((metrics * 2) + (glyphCount * 2));
            for (int now = 0; now < glyphCount; now++)
            {
                if (now < metrics)
                {
                    vmtx.U16(advances[now]);
                }

                vmtx.U16(bearings[now]);
            }

            System.Buffers.ArrayPool<int>.Shared.Return(pooled);

            byte[] header = vhea[..36].ToArray();
            header[10] = (byte)(advanceMax >> 8);
            header[11] = (byte)advanceMax;
            header[34] = (byte)(metrics >> 8);
            header[35] = (byte)metrics;
            tables[s_vhea.Value] = header;
            tables[s_vmtx.Value] = vmtx.ToArray();
        }

        if (vertical.HasVorg && face.TryGetTable(s_vorg, out ReadOnlyMemory<byte> vorg))
        {
            int defaultOrigin = S16(vorg.Span, 4);
            List<(int Glyph, int Origin)> records = [];
            for (int now = 0; now < glyphCount; now++)
            {
                if (oldOf[now] < 0)
                {
                    continue;
                }

                int origin = vertical.GetYOrigin((uint)oldOf[now]);
                if (font is not null)
                {
                    font.GetVOrigin((uint)oldOf[now], out _, out origin);
                }

                if (origin != defaultOrigin)
                {
                    records.Add((now, origin));
                }
            }

            var w = new ByteWriter(8 + (records.Count * 4));
            w.U16(1);
            w.U16(0);
            w.U16(defaultOrigin);
            w.U16(records.Count);
            foreach ((int glyph, int origin) in records)
            {
                w.U16(glyph);
                w.U16(origin);
            }

            tables[s_vorg.Value] = w.ToArray();
        }
    }

    /// <summary>The top of each written glyph (its header's yMax), by new id; null for an empty glyph or without glyf.</summary>
    private static Func<int, int?> StaticYMax(SortedDictionary<uint, byte[]> tables)
    {
        if (!tables.TryGetValue(Tags.Glyf.Value, out byte[]? glyf) || !tables.TryGetValue(Tags.Loca.Value, out byte[]? loca) ||
            !tables.TryGetValue(Tags.Head.Value, out byte[]? head) || head.Length < 54)
        {
            return _ => null;
        }

        bool longLoca = U16(head, 50) != 0;
        return glyph =>
        {
            int entry = longLoca ? 4 : 2;
            if ((glyph + 2) * entry > loca.Length)
            {
                return null;
            }

            int start = longLoca ? (int)U32(loca, glyph * 4) : U16(loca, glyph * 2) * 2;
            int end = longLoca ? (int)U32(loca, (glyph + 1) * 4) : U16(loca, (glyph + 1) * 2) * 2;
            return end - start >= 10 ? Math.Max(S16(glyf, start + 4), S16(glyf, start + 8)) : null;
        };
    }
}
