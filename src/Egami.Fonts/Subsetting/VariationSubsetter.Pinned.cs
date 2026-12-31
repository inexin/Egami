using Egami.Fonts.Parsing;
using Egami.Fonts.Tables;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// The variation tables of a variable subset with pinned axes (<see cref="AxisPins"/>), partly instanced as fontTools' instancer
/// does it: fvar without the pinned axes and without the named instances away from the pins; avar's segment maps (and version 2's
/// store) for the axes left; STAT without the axis values the pins rule out; gvar, cvar, HVAR, VVAR and MVAR with each tuple or
/// region scaled at the pins and over the axes left, the parts that no longer vary folded into the glyphs, the cvt and the metrics,
/// which the subsetter writes at <see cref="AxisPins.Base"/>.
/// </summary>
internal static partial class VariationSubsetter
{
    private static void WritePinned(Typeface face, AxisPins pins, ushort[] oldIds, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables)
    {
        if (face.TryGetTable(Tags.Fvar, out ReadOnlyMemory<byte> fvar))
        {
            tables[Tags.Fvar.Value] = Fvar(fvar.Span, pins, face.TableOffset(Tags.Fvar));
        }

        if (face.TryGetTable(Tags.Avar, out ReadOnlyMemory<byte> avar) && Avar(avar, pins, face.TableOffset(Tags.Avar)) is byte[] trimmed)
        {
            tables[Tags.Avar.Value] = trimmed;
        }

        if (face.TryGetTable(Tags.Stat, out ReadOnlyMemory<byte> stat))
        {
            tables[Tags.Stat.Value] = Stat(stat.ToArray(), pins);
        }

        if (tables.TryGetValue(Tags.Cvt.Value, out byte[]? cvt) && face.TryGetTable(Tags.Cvar, out ReadOnlyMemory<byte> cvar))
        {
            (byte[] folded, byte[]? kept) = Cvar(cvt, cvar.Span, pins, face.TableOffset(Tags.Cvar));
            tables[Tags.Cvt.Value] = folded;
            if (kept is not null)
            {
                tables[Tags.Cvar.Value] = kept;
            }
        }

        bool Kept(int i) => !options.RetainGlyphIds || map.ContainsKey(oldIds[i]);
        if (face.TryGetTable(Tags.Gvar, out ReadOnlyMemory<byte> gvar))
        {
            tables[Tags.Gvar.Value] = PinnedGvar(face, gvar, pins, oldIds, Kept, face.TableOffset(Tags.Gvar));
        }

        if (face.TryGetTable(Tags.Hvar, out ReadOnlyMemory<byte> hvar))
        {
            tables[Tags.Hvar.Value] = MetricsVariations(hvar, 3, oldIds, Kept, face.TableOffset(Tags.Hvar), pins);
        }

        if (tables.ContainsKey(s_vmtx.Value) && face.TryGetTable(s_vvar, out ReadOnlyMemory<byte> vvar))
        {
            tables[s_vvar.Value] = MetricsVariations(vvar, 4, oldIds, Kept, face.TableOffset(s_vvar), pins);
        }

        if (face.TryGetTable(Tags.Mvar, out ReadOnlyMemory<byte> mvar) && Mvar(mvar, face.TableOffset(Tags.Mvar), pins) is byte[] metrics)
        {
            tables[Tags.Mvar.Value] = metrics;
        }
    }

    /// <summary>fvar with the axes left, and the named instances whose coordinates on every pinned axis are its pin, without those coordinates.</summary>
    private static byte[] Fvar(ReadOnlySpan<byte> f, AxisPins pins, long fileOffset)
    {
        if (f.Length < 16)
        {
            throw FontErrors.Corrupt(fileOffset, "The fvar table is shorter than its header.");
        }

        int axesAt = BigEndian.UInt16(f, 4), axisCount = BigEndian.UInt16(f, 8), axisSize = BigEndian.UInt16(f, 10);
        int instanceCount = BigEndian.UInt16(f, 12), instanceSize = BigEndian.UInt16(f, 14);
        int instancesAt = axesAt + (axisCount * axisSize);
        bool postScriptNames = instanceSize >= (axisCount * 4) + 6;
        if (axisCount != pins.AxisCount || instancesAt > f.Length)
        {
            throw FontErrors.Corrupt(fileOffset, "The fvar table is damaged.");
        }

        int newSize = 4 + (pins.Remaining * 4) + (postScriptNames ? 2 : 0);
        var w = new ByteWriter();
        w.Bytes(f[..4]);
        w.U16(16);
        w.U16(2);
        w.U16(pins.Remaining);
        w.U16(axisSize);
        w.U16(0);
        w.U16(newSize);
        for (int a = 0; a < axisCount; a++)
        {
            if (!pins.Pinned[a])
            {
                w.Bytes(f.Slice(axesAt + (a * axisSize), axisSize));
            }
        }

        int kept = 0;
        if (instanceSize < 4 + (axisCount * 4))
        {
            instanceCount = 0;
        }

        for (int i = 0; i < instanceCount && instancesAt + ((i + 1) * instanceSize) <= f.Length; i++)
        {
            int at = instancesAt + (i * instanceSize);
            bool matches = true;
            for (int a = 0; a < axisCount && matches; a++)
            {
                matches = !pins.Pinned[a] || (int)BigEndian.UInt32(f, at + 4 + (a * 4)) == ToFixed(pins.User[a]);
            }

            if (!matches)
            {
                continue;
            }

            w.Bytes(f.Slice(at, 4));
            for (int a = 0; a < axisCount; a++)
            {
                if (!pins.Pinned[a])
                {
                    w.Bytes(f.Slice(at + 4 + (a * 4), 4));
                }
            }

            if (postScriptNames)
            {
                w.Bytes(f.Slice(at + 4 + (axisCount * 4), 2));
            }

            kept++;
        }

        byte[] table = w.ToArray();
        table[12] = (byte)(kept >> 8);
        table[13] = (byte)kept;
        return table;
    }

    /// <summary>
    /// avar with the segment maps of the axes left; version 2 with its store partly instanced at the pins (as avar version 1 maps
    /// them) and an index map for the axes left, or version 1 when no row varies; null when no map is left that maps anything.
    /// </summary>
    private static byte[]? Avar(ReadOnlyMemory<byte> table, AxisPins pins, long fileOffset)
    {
        ReadOnlySpan<byte> d = table.Span;
        if (d.Length < 8 || BigEndian.UInt16(d, 0) is not (1 or 2))
        {
            throw FontErrors.Corrupt(fileOffset, "The avar table has a version the subset cannot keep.");
        }

        int count = BigEndian.UInt16(d, 6);
        var maps = new List<(int Start, int Length)>();
        int at = 8;
        for (int i = 0; i < count; i++)
        {
            int length = 2 + (4 * BigEndian.UInt16(d, at));
            if (at + length > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + at, "An avar segment map runs past the end of the table.");
            }

            maps.Add((at, length));
            at += length;
        }

        var segments = new ByteWriter();
        bool anyMap = false;
        for (int a = 0; a < pins.AxisCount; a++)
        {
            if (pins.Pinned[a])
            {
                continue;
            }

            if (a < maps.Count)
            {
                segments.Bytes(d.Slice(maps[a].Start, maps[a].Length));
                anyMap |= maps[a].Length > 2;
            }
            else
            {
                segments.U16(0);
            }
        }

        (int mapAt, int storeAt) = AxisPins.AvarOffsets(d);
        byte[]? store = null, indexMap = null;
        if (storeAt != 0)
        {
            DeltaSetIndexMap? old = mapAt == 0 ? null : DeltaSetIndexMap.Read(d, mapAt, fileOffset);
            StoreCut cut = StoreCut.Read(table, storeAt, fileOffset, pins, mapped: true);
            var entries = new uint[pins.Remaining];
            bool varies = false;
            for (int a = 0; a < pins.AxisCount; a++)
            {
                if (pins.NewIndex[a] is int n and >= 0)
                {
                    uint packed = old?.Get(a) ?? (uint)a;
                    varies |= cut.Varies(packed);
                    entries[n] = cut.AddOrZero(packed);
                }
            }

            if (varies)
            {
                store = cut.Write();
                indexMap = DeltaSetMap(entries);
            }
        }

        if (store is null && !anyMap)
        {
            return null;
        }

        var w = new ByteWriter();
        w.U16(store is null ? 1 : 2);
        w.U16(0);
        w.U16(0);
        w.U16(pins.Remaining);
        w.Bytes(segments.Written);
        if (store is not null)
        {
            int mapOffset = w.Length + 8;
            w.U32((uint)mapOffset);
            w.U32((uint)(mapOffset + indexMap!.Length));
            w.Bytes(indexMap);
            w.Bytes(store);
        }

        return w.ToArray();
    }

    /// <summary>STAT with its design axes, less the axis values a pinned axis's pin does not match (as fontTools' instancer drops them).</summary>
    private static byte[] Stat(byte[] s, AxisPins pins)
    {
        if (s.Length < 18)
        {
            return s;
        }

        int axisSize = BigEndian.UInt16(s, 4), axisCount = BigEndian.UInt16(s, 6);
        long axesAt = BigEndian.UInt32(s, 8);
        int valueCount = BigEndian.UInt16(s, 12);
        long valuesAt = BigEndian.UInt32(s, 14);
        int headerSize = BigEndian.UInt16(s, 2) >= 1 ? 20 : 18;
        if (axisSize < 8 || axesAt + ((long)axisCount * axisSize) > s.Length || valuesAt + (valueCount * 2L) > s.Length || headerSize > s.Length)
        {
            return s;
        }

        // Each design axis's pin as a Fixed, by the fvar axis with its tag; null where none is pinned.
        FvarAxis[] axes = pins.Root.VariationData!.Space.Axes;
        int?[] pinOf = new int?[axisCount];
        for (int i = 0; i < axisCount; i++)
        {
            uint tag = BigEndian.UInt32(s, (int)axesAt + (i * axisSize));
            for (int a = 0; a < axes.Length; a++)
            {
                if (pins.Pinned[a] && axes[a].Tag.Value == tag)
                {
                    pinOf[i] = ToFixed(pins.User[a]);
                }
            }
        }

        bool Ruled(int axis, Func<int, bool> holds) => axis < axisCount && pinOf[axis] is int pin && !holds(pin);
        int Fixed(int at) => (int)BigEndian.UInt32(s, at);
        // Many offsets can name one table, which is looked at and written once: values holds each kept offset's table, and
        // tableOf the table of each offset seen (-1 for one dropped).
        var values = new List<int>();
        var tables = new List<byte[]>();
        var tableOf = new Dictionary<int, int>();
        long read = 0;
        for (int i = 0; i < valueCount; i++)
        {
            int at = (int)valuesAt + BigEndian.UInt16(s, (int)valuesAt + (i * 2));
            if (tableOf.TryGetValue(at, out int seen))
            {
                if (seen >= 0)
                {
                    values.Add(seen);
                }

                continue;
            }

            tableOf[at] = -1;
            if (at + 8 > s.Length)
            {
                continue;
            }

            int format = BigEndian.UInt16(s, at), axis = BigEndian.UInt16(s, at + 2);
            int size = format switch { 1 => 12, 2 => 20, 3 => 16, 4 => 8 + (6 * axis), _ => 0 };
            if (size == 0 || at + size > s.Length)
            {
                continue;
            }

            read += size;
            if (read > 4L * s.Length)
            {
                throw FontErrors.Corrupt(at, "The STAT table's axis value tables overlap.");
            }

            bool dropped = format switch
            {
                // A range's value names it where the pin is its nominal value, as fontTools' instancer keeps it.
                1 or 2 or 3 => Ruled(axis, pin => pin == Fixed(at + 8)),
                _ => Enumerable.Range(0, axis).Any(k => Ruled(BigEndian.UInt16(s, at + 8 + (k * 6)), pin => pin == Fixed(at + 10 + (k * 6)))),
            };
            if (!dropped)
            {
                tableOf[at] = tables.Count;
                values.Add(tables.Count);
                tables.Add(s.AsSpan(at, size).ToArray());
            }
        }

        var w = new ByteWriter();
        w.Bytes(s.AsSpan(0, headerSize));
        int axesLength = axisCount * axisSize;
        w.PatchU32(8, (uint)(axisCount == 0 ? 0 : headerSize));
        w.Bytes(s.AsSpan((int)axesAt, axesLength));
        int offsetsAt = w.Length;
        w.PatchU16(12, values.Count);
        w.PatchU32(14, (uint)(values.Count == 0 ? 0 : offsetsAt));
        int next = values.Count * 2;
        var offsetOf = new int[tables.Count];
        for (int t = 0; t < tables.Count; t++)
        {
            offsetOf[t] = next;
            next += tables[t].Length;
        }

        foreach (int table in values)
        {
            if (offsetOf[table] > ushort.MaxValue)
            {
                throw FontErrors.Corrupt(0, "The STAT table's axis value tables are too large for their offsets.");
            }

            w.U16(offsetOf[table]);
        }

        foreach (byte[] value in tables)
        {
            w.Bytes(value);
        }

        return w.ToArray();
    }

    /// <summary>The cvt with cvar's parts that no longer vary folded in and rounded, and cvar with the tuples left (null for none).</summary>
    private static (byte[] Cvt, byte[]? Cvar) Cvar(byte[] cvt, ReadOnlySpan<byte> cvar, AxisPins pins, long fileOffset)
    {
        if (cvar.Length < 8 || BigEndian.UInt16(cvar, 0) != 1)
        {
            throw FontErrors.Corrupt(fileOffset, "The cvar table has a version the subset cannot keep.");
        }

        int count = cvt.Length / 2;
        List<TupleVariation> tuples = TupleVariations.Read(cvar, 4, pins.AxisCount, [], count, hasY: false, fileOffset);
        double[] values = new double[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = BigEndian.Int16(cvt, i * 2);
        }

        var kept = new List<TupleVariation>();
        foreach (TupleVariation t in tuples)
        {
            float scalar = pins.Scalar(t.Start, t.Peak, t.End);
            if (scalar == 0)
            {
                continue;
            }

            if (!pins.Varies(t.Start, t.Peak, t.End))
            {
                for (int i = 0; i < t.X.Length; i++)
                {
                    values[t.Points?[i] ?? i] += (double)scalar * t.X[i];
                }

                continue;
            }

            if (TupleVariations.Pin(t, pins, scalar, null, null) is TupleVariation pinned)
            {
                kept.Add(pinned);
            }
        }

        byte[] folded = (byte[])cvt.Clone();
        for (int i = 0; i < count; i++)
        {
            int v = Math.Clamp((int)Math.Floor(values[i] + 0.5), short.MinValue, short.MaxValue);
            folded[i * 2] = (byte)(v >> 8);
            folded[(i * 2) + 1] = (byte)v;
        }

        return (folded, kept.Count == 0 ? null : TupleVariations.Write(kept, null, [0, 1, 0, 0]));
    }

    /// <summary>
    /// gvar for the kept glyphs, each glyph's tuples partly instanced at the pins. Where the pins move a glyph's points (its new
    /// default outline, which the glyf writer rounds the same way), a tuple with its own point numbers infers its other points'
    /// deltas from the old outline: it keeps its points only when the new outline infers them all within half a unit, and lists
    /// every point otherwise.
    /// </summary>
    private static byte[] PinnedGvar(Typeface face, ReadOnlyMemory<byte> table, AxisPins pins, ushort[] oldIds, Func<int, bool> kept, long fileOffset)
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
        if (axisCount != pins.AxisCount || sharedAt + (2L * sharedCount * axisCount) > d.Length || 20 + ((glyphCount + 1L) * (longOffsets ? 4 : 2)) > d.Length)
        {
            throw FontErrors.Corrupt(fileOffset, "The gvar table is shorter than its header says.");
        }

        short[] shared = new short[sharedCount * axisCount];
        for (int i = 0; i < shared.Length; i++)
        {
            shared[i] = BigEndian.Int16(d, (int)sharedAt + (i * 2));
        }

        GlyfTable glyf = face.Glyf!;
        HmtxTable? hmtx = face.Hmtx;
        GvarTable? gvar = pins.Instance?.Data.Gvar;
        var written = new PackedTuples?[oldIds.Length];
        var peaks = new Dictionary<string, (short[] Peak, int Count)>();
        long held = 0, deltas = 0;

        // What pinning takes grows with the tuples times the points, so that stays in proportion to the tables they come from.
        long most = Math.Clamp(PinnedDeltasPerByte * (d.Length + (long)glyf.Data.Length), MinPinnedDeltas, MaxPinnedDeltas);
        for (int i = 0; i < oldIds.Length; i++)
        {
            int glyph = oldIds[i];
            if (!kept(i) || glyph >= glyphCount)
            {
                continue;
            }

            long start = longOffsets ? BigEndian.UInt32(d, 20 + (glyph * 4)) : BigEndian.UInt16(d, 20 + (glyph * 2)) * 2L;
            long end = longOffsets ? BigEndian.UInt32(d, 24 + (glyph * 4)) : BigEndian.UInt16(d, 22 + (glyph * 2)) * 2L;
            if (end <= start)
            {
                continue;
            }

            if (dataAt + end > d.Length)
            {
                throw FontErrors.Corrupt(fileOffset + dataAt + start, $"Glyph {glyph}'s variation data runs past the end of the gvar table.");
            }

            HoldGlyphData(ref held, end - start, d.Length, fileOffset);
            List<TupleVariation> tuples = PinGlyph(glyf, hmtx, gvar, pins, glyph, d.Slice((int)(dataAt + start), (int)(end - start)), shared, fileOffset + dataAt + start, ref deltas, most);

            written[i] = tuples.Count > 0 ? TupleVariations.Encode(tuples) : null;
            foreach (TupleVariation t in tuples)
            {
                string key = string.Join(',', t.Peak);
                peaks[key] = (t.Peak, peaks.GetValueOrDefault(key).Count + 1);
            }
        }

        // Peaks two or more tuples use are shared, the most used first.
        var sharedPeaks = peaks.Where(p => p.Value.Count > 1).OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key, StringComparer.Ordinal).Take(TupleIndexLimit).ToList();
        var sharedIndex = new Dictionary<string, int>();
        foreach (var p in sharedPeaks)
        {
            sharedIndex[p.Key] = sharedIndex.Count;
        }

        var glyphData = new byte[oldIds.Length][];
        long total = 0;
        for (int i = 0; i < oldIds.Length; i++)
        {
            glyphData[i] = written[i] is { } packed ? TupleVariations.Assemble(packed, sharedIndex, []) : [];
            total += (glyphData[i].Length + 1) & ~1;
        }

        int left = pins.Remaining;
        int sharedLength = sharedPeaks.Count * left * 2;
        bool shortOffsets = total <= 0x1FFFE;
        int offsetsLength = (oldIds.Length + 1) * (shortOffsets ? 2 : 4);
        var w = new ByteWriter(20 + offsetsLength + sharedLength + (int)total);
        w.U16(1);
        w.U16(0);
        w.U16(left);
        w.U16(sharedPeaks.Count);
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

            if (i < oldIds.Length)
            {
                offset += (uint)(shortOffsets ? (glyphData[i].Length + 1) & ~1 : glyphData[i].Length);
            }
        }

        foreach (var p in sharedPeaks)
        {
            foreach (short v in p.Value.Peak)
            {
                w.U16(v);
            }
        }

        foreach (byte[] data in glyphData)
        {
            w.Bytes(data);
            if (shortOffsets)
            {
                w.PadTo(2);
            }
        }

        return w.ToArray();
    }

    // The tuples times the points of all the glyphs pinned, which bounds the work: so many for each byte of gvar and glyf, many
    // times what a real font has, with a floor for small fonts and a ceiling a tenth of which large multiple-axis fonts have.
    private const long MinPinnedDeltas = 1L << 24;
    private const long PinnedDeltasPerByte = 64;
    private const long MaxPinnedDeltas = 1L << 31;

    // A tuple's header indexes at most 4,096 shared peaks.
    private const int TupleIndexLimit = 4096;

    /// <summary>One glyph's tuples partly instanced at the pins.</summary>
    private static List<TupleVariation> PinGlyph(GlyfTable glyf, HmtxTable? hmtx, GvarTable? gvar, AxisPins pins, int glyph, ReadOnlySpan<byte> data, short[] shared, long fileOffset, ref long deltas, long most)
    {
        // The default outline (its points, then the four phantom points), as the instancer reads it.
        ReadOnlySpan<byte> outline = glyf.GetGlyphData(glyph, out long outlineOffset);
        int advance = hmtx?.GetAdvance(glyph) ?? 0, lsb = hmtx?.GetLeftSideBearing(glyph) ?? 0;
        float[] x, y;
        IReadOnlyList<int> ends = [];
        int n;
        if (outline.IsEmpty)
        {
            n = 0;
            x = [-lsb, -lsb + advance, 0, 0];
            y = new float[4];
        }
        else
        {
            var r = new FontReader(outline, outlineOffset);
            int contours = r.ReadInt16();
            int xMin = r.ReadInt16();
            r.Skip(6);
            if (contours >= 0)
            {
                var points = new GlyphPoints();
                GlyfTable.ReadSimple(ref r, contours, points);
                n = points.Count;
                ends = points.ContourEnds;
                x = new float[n + 4];
                for (int i = 0; i < n; i++)
                {
                    x[i] = points.X(i);
                }

                y = new float[n + 4];
                for (int i = 0; i < n; i++)
                {
                    y[i] = points.Y(i);
                }
            }
            else
            {
                List<GlyphComponent> components = GlyfTable.ReadComponents(ref r);
                n = components.Count;
                x = new float[n + 4];
                y = new float[n + 4];
                for (int i = 0; i < n; i++)
                {
                    if (components[i].ArgsAreXY)
                    {
                        x[i] = components[i].Arg1;
                        y[i] = components[i].Arg2;
                    }
                }
            }

            x[n] = xMin - lsb;
            x[n + 1] = xMin - lsb + advance;
        }

        int pointCount = n + 4;
        List<TupleVariation> tuples = TupleVariations.Read(data, 0, pins.AxisCount, shared, pointCount, hasY: true, fileOffset);
        deltas += (long)tuples.Count * pointCount;
        if (deltas > most)
        {
            throw FontErrors.Corrupt(fileOffset, "The gvar table has too many tuples for its glyphs' points.");
        }

        // The new default outline, as the glyf writer rounds it: only a simple glyph's points infer deltas.
        float[]? bx = null, by = null;
        if (ends.Count > 0 && gvar is not null)
        {
            float[] dx = new float[pointCount], dy = new float[pointCount];
            gvar.AddDeltas(glyph, pins.Coords, x, y, ends, dx, dy);
            for (int i = 0; i < n && bx is null; i++)
            {
                if (Instancer.Round(x[i] + dx[i]) != x[i] || Instancer.Round(y[i] + dy[i]) != y[i])
                {
                    bx = new float[pointCount];
                    by = new float[pointCount];
                    for (int k = 0; k < pointCount; k++)
                    {
                        bx[k] = Instancer.Round(x[k] + dx[k]);
                        by[k] = Instancer.Round(y[k] + dy[k]);
                    }
                }
            }
        }

        // Tuples whose regions differ only on pinned axes cover one region of the axes left once pinned: each group is summed.
        var groups = new Dictionary<string, List<(TupleVariation T, float Scalar)>>();
        var order = new List<string>();
        foreach (TupleVariation t in tuples)
        {
            float scalar = pins.Scalar(t.Start, t.Peak, t.End);
            if (scalar == 0 || !pins.Varies(t.Start, t.Peak, t.End))
            {
                continue;
            }

            string key = RegionKey(t, pins);
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = [];
                order.Add(key);
            }

            group.Add((t, scalar));
        }

        var result = new List<TupleVariation>(order.Count);
        foreach (string key in order)
        {
            List<(TupleVariation T, float Scalar)> group = groups[key];
            (TupleVariation t, float scalar) = group[0];
            TupleVariation? pinned;
            if (group.Count > 1)
            {
                float[] sx = new float[pointCount], sy = new float[pointCount];
                foreach ((TupleVariation member, float memberScalar) in group)
                {
                    (float[] ix, float[] iy) = Dense(member, x, y, ends, pointCount);
                    for (int p = 0; p < pointCount; p++)
                    {
                        sx[p] += memberScalar * ix[p];
                        sy[p] += memberScalar * iy[p];
                    }
                }

                pinned = TupleVariations.Pin(t, pins, 1, (sx, sy), Cheaper(sx, sy, 1, ends.Count == 0 ? Moved(sx, sy) : Optimize(sx, sy, 1, bx ?? x, by ?? y, ends, pointCount)));
            }
            else if (ends.Count == 0 || (bx is null && scalar == 1))
            {
                // A composite glyph's deltas, and a tuple the pins leave as it is.
                pinned = TupleVariations.Pin(t, pins, scalar, null, null);
            }
            else
            {
                // The scaled deltas of every point, and the fewest points that infer them from the new default within half a unit.
                (float[] ix, float[] iy) = Dense(t, x, y, ends, pointCount);
                int[]? points = Cheaper(ix, iy, scalar, Optimize(ix, iy, scalar, bx ?? x, by ?? y, ends, pointCount));
                if (t.Points is { } own && TupleVariations.Size(ix, iy, scalar, own) < TupleVariations.Size(ix, iy, scalar, points)
                    && (bx is null || Holds(own, ix, iy, scalar, bx, by!, ends, pointCount)))
                {
                    points = own;
                }

                pinned = TupleVariations.Pin(t, pins, scalar, (ix, iy), points);
            }

            if (pinned is not null)
            {
                result.Add(pinned);
            }
        }

        return result;
    }

    /// <summary>A tuple's region over the axes left, as a key.</summary>
    private static string RegionKey(TupleVariation t, AxisPins pins)
    {
        var key = new System.Text.StringBuilder();
        for (int a = 0; a < pins.AxisCount; a++)
        {
            if (!pins.Pinned[a])
            {
                key.Append(t.Start[a]).Append(',').Append(t.Peak[a]).Append(',').Append(t.End[a]).Append(';');
            }
        }

        return key.ToString();
    }

    /// <summary>A tuple's deltas for every point: a sparse simple glyph's inferred, a sparse composite's 0 where it has none.</summary>
    private static (float[] X, float[] Y) Dense(TupleVariation t, float[] x, float[] y, IReadOnlyList<int> ends, int pointCount)
    {
        if (t.Points is null)
        {
            return (Floats(t.X), Floats(t.Y!));
        }

        if (ends.Count > 0)
        {
            return Infer(t, x, y, ends, pointCount);
        }

        float[] ix = new float[pointCount], iy = new float[pointCount];
        for (int i = 0; i < t.Points.Length; i++)
        {
            (ix[t.Points[i]], iy[t.Points[i]]) = (t.X[i], t.Y![i]);
        }

        return (ix, iy);
    }

    /// <summary>The points, or null (every point, without their numbers) where that takes fewer bytes.</summary>
    private static int[]? Cheaper(float[] dx, float[] dy, float scalar, int[]? points) =>
        points is null || TupleVariations.Size(dx, dy, scalar, null) <= TupleVariations.Size(dx, dy, scalar, points) ? null : points;

    /// <summary>The points whose deltas round to more than 0, or null for all of them.</summary>
    private static int[]? Moved(float[] dx, float[] dy)
    {
        int[] moved = [.. Enumerable.Range(0, dx.Length).Where(p => Instancer.Round(dx[p]) != 0 || Instancer.Round(dy[p]) != 0)];
        return moved.Length == dx.Length ? null : moved;
    }

    /// <summary>A sparse tuple's deltas for every point, inferred from <paramref name="x"/> and <paramref name="y"/>.</summary>
    private static (float[] X, float[] Y) Infer(TupleVariation t, float[] x, float[] y, IReadOnlyList<int> ends, int pointCount)
    {
        float[] ix = new float[pointCount], iy = new float[pointCount];
        bool[] touched = new bool[pointCount];
        for (int i = 0; i < t.Points!.Length; i++)
        {
            int p = t.Points[i];
            (ix[p], iy[p], touched[p]) = (t.X[i], t.Y![i], true);
        }

        GvarTable.InferDeltas(x, ix, touched, ends);
        GvarTable.InferDeltas(y, iy, touched, ends);
        return (ix, iy);
    }

    /// <summary>
    /// Whether the tuple's points, with their scaled deltas rounded, infer every point's scaled delta from the new outline within
    /// half a unit.
    /// </summary>
    private static bool Holds(int[] points, float[] ix, float[] iy, float scalar, float[] bx, float[] by, IReadOnlyList<int> ends, int pointCount)
    {
        float[] cx = new float[pointCount], cy = new float[pointCount];
        bool[] touched = new bool[pointCount];
        foreach (int p in points)
        {
            cx[p] = Instancer.Round(scalar * ix[p]);
            cy[p] = Instancer.Round(scalar * iy[p]);
            touched[p] = true;
        }

        GvarTable.InferDeltas(bx, cx, touched, ends);
        GvarTable.InferDeltas(by, cy, touched, ends);
        for (int p = 0; p < pointCount; p++)
        {
            if (MathF.Abs(cx[p] - (scalar * ix[p])) > 0.5001f || MathF.Abs(cy[p] - (scalar * iy[p])) > 0.5001f)
            {
                return false;
            }
        }

        return true;
    }

    private static float[] Floats(int[] values) => [.. values.Select(v => (float)v)];

    /// <summary>
    /// The fewest points whose scaled deltas, rounded, infer every point's scaled delta within half a unit from the outline
    /// <paramref name="bx"/>, <paramref name="by"/> (IUP, as a renderer infers them; OpenType 1.9.1, "gvar", "Inferred deltas for
    /// un-referenced point numbers"), or null for all of them. Each contour drops its points one at a time while the points left still
    /// infer the ones between their neighbours; the phantom points are kept when they move.
    /// </summary>
    private static int[]? Optimize(float[] ix, float[] iy, float scalar, float[] bx, float[] by, IReadOnlyList<int> ends, int pointCount)
    {
        float[] tx = new float[pointCount], ty = new float[pointCount];
        int[] rx = new int[pointCount], ry = new int[pointCount];
        for (int p = 0; p < pointCount; p++)
        {
            (tx[p], ty[p]) = (scalar * ix[p], scalar * iy[p]);
            (rx[p], ry[p]) = (Instancer.Round(tx[p]), Instancer.Round(ty[p]));
        }

        bool[] keep = new bool[pointCount];
        Array.Fill(keep, true);
        int start = 0;
        foreach (int end in ends)
        {
            if (end < start || end >= pointCount)
            {
                return null;
            }

            OptimizeContour(start, end, keep, tx, ty, rx, ry, bx, by);
            start = end + 1;
        }

        // Points past the contours (the phantom points) are never inferred.
        for (int p = start; p < pointCount; p++)
        {
            keep[p] = rx[p] != 0 || ry[p] != 0;
        }

        if (Array.TrueForAll(keep, k => k))
        {
            return null;
        }

        var points = new List<int>();
        for (int p = 0; p < pointCount; p++)
        {
            if (keep[p])
            {
                points.Add(p);
            }
        }

        return [.. points];
    }

    // The longest run of points one pair of referenced points may infer, which bounds the search on long contours.
    private const int Lookback = 64;

    /// <summary>
    /// A contour's fewest referenced points, by dynamic programming over the contour cut open at its largest delta: the cheapest
    /// chain of kept points from that point round to itself in which each pair of neighbours infers the points between them.
    /// </summary>
    private static void OptimizeContour(int start, int end, bool[] keep, float[] tx, float[] ty, int[] rx, int[] ry, float[] bx, float[] by)
    {
        int n = end - start + 1;

        // A contour that does not move needs no point; one that moves as a whole, one.
        bool still = true, shifted = true;
        for (int q = start; q <= end; q++)
        {
            still &= MathF.Abs(tx[q]) <= 0.5001f && MathF.Abs(ty[q]) <= 0.5001f;
        }

        if (still)
        {
            Array.Fill(keep, false, start, n);
            return;
        }

        int first = start;
        for (int q = start; q <= end; q++)
        {
            if (Math.Abs(rx[q]) + Math.Abs(ry[q]) > Math.Abs(rx[first]) + Math.Abs(ry[first]))
            {
                first = q;
            }
        }

        for (int q = start; q <= end && shifted; q++)
        {
            shifted = Inferred(q, first, first, bx, rx, tx) && Inferred(q, first, first, by, ry, ty);
        }

        Array.Fill(keep, false, start, n);
        if (shifted)
        {
            keep[first] = true;
            return;
        }

        // Position k along the cut contour is point At(k); position n is the first point again.
        int At(int k) => start + ((first - start + k) % n);
        int[] cost = new int[n + 1], from = new int[n + 1];
        Array.Fill(cost, int.MaxValue);
        cost[0] = 0;
        for (int j = 1; j <= n; j++)
        {
            for (int i = j - 1; i >= 0 && j - i <= Lookback; i--)
            {
                if (cost[i] == int.MaxValue || cost[i] + 1 >= cost[j])
                {
                    continue;
                }

                bool holds = true;
                for (int k = i + 1; k < j && holds; k++)
                {
                    holds = Inferred(At(k), At(i), At(j), bx, rx, tx) && Inferred(At(k), At(i), At(j), by, ry, ty);
                }

                if (holds)
                {
                    (cost[j], from[j]) = (cost[i] + 1, i);
                }
            }
        }

        for (int k = n; k > 0; k = from[k])
        {
            keep[At(k)] = true;
        }
    }

    // One coordinate's delta at q inferred from the referenced points a and b, against its scaled delta.
    private static bool Inferred(int q, int a, int b, float[] c, int[] r, float[] t)
    {
        float delta;
        if (a == b)
        {
            delta = r[a];
        }
        else
        {
            (float c1, float d1, float c2, float d2) = c[a] <= c[b] ? (c[a], (float)r[a], c[b], (float)r[b]) : (c[b], r[b], c[a], r[a]);
            // Where a and b share the coordinate and their deltas differ, readers infer differently: keep the point.
            delta = c1 == c2 ? (d1 == d2 ? d1 : float.NaN) : c[q] <= c1 ? d1 : c[q] >= c2 ? d2 : d1 + ((c[q] - c1) * (d2 - d1) / (c2 - c1));
        }

        return MathF.Abs(delta - t[q]) <= 0.5001f;
    }

    /// <summary>A user coordinate as a 16.16 Fixed, as fvar and STAT hold them.</summary>
    private static int ToFixed(float value) => (int)MathF.Round(value * 65536f);
}
