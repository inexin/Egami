using System.Buffers.Binary;
using System.Text;

using Egami.Fonts.Tables;

namespace Egami.Fonts.Subsetting;

/// <summary>A growable big-endian byte buffer.</summary>
internal sealed class ByteWriter
{
    private byte[] _buffer;

    public ByteWriter(int capacity = 256)
    {
        _buffer = new byte[Math.Max(16, capacity)];
    }

    public int Length { get; private set; }

    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, Length);

    public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();

    /// <summary>The written bytes without a copy when the buffer is exactly full; the writer must not be used afterwards.</summary>
    public byte[] Take() => Length == _buffer.Length ? _buffer : ToArray();

    public void U8(int value)
    {
        Ensure(1);
        _buffer[Length++] = (byte)value;
    }

    public void U16(int value)
    {
        Ensure(2);
        BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(Length), (ushort)value);
        Length += 2;
    }

    public void U24(int value)
    {
        U8(value >> 16);
        U16(value & 0xFFFF);
    }

    public void U32(uint value)
    {
        Ensure(4);
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(Length), value);
        Length += 4;
    }

    public void Bytes(ReadOnlySpan<byte> bytes)
    {
        Ensure(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(Length));
        Length += bytes.Length;
    }

    public void PadTo(int alignment)
    {
        while (Length % alignment != 0)
        {
            U8(0);
        }
    }

    public void Clear() => Length = 0;

    public void PatchU8(int at, int value) => _buffer[at] = (byte)value;

    public void PatchU16(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(at), (ushort)value);

    public void PatchU32(int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(at), value);

    private void Ensure(int extra)
    {
        if (Length + extra > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + extra));
        }
    }
}

/// <summary>Writes an sfnt from tables: a sorted directory, 4-byte aligned tables, checksums and head's checksum adjustment.</summary>
internal static class SfntWriter
{
    public static byte[] Write(uint version, SortedDictionary<uint, byte[]> tables)
    {
        int count = tables.Count;
        int entrySelector = 0;
        while ((2 << entrySelector) <= count)
        {
            entrySelector++;
        }

        int searchRange = (1 << entrySelector) * 16;
        var w = new ByteWriter(12 + (count * 16) + tables.Values.Sum(t => t.Length + 3));
        w.U32(version);
        w.U16(count);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((count * 16) - searchRange);
        int directory = w.Length;
        for (int i = 0; i < count; i++)
        {
            w.U32(0);
            w.U32(0);
            w.U32(0);
            w.U32(0);
        }

        int headOffset = -1;
        int index = 0;
        foreach ((uint tag, byte[] data) in tables)
        {
            int offset = w.Length;
            if (tag == Tags.Head.Value)
            {
                headOffset = offset;
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0);
            }

            w.Bytes(data);
            w.PadTo(4);
            int at = directory + (index * 16);
            w.PatchU32(at, tag);
            w.PatchU32(at + 4, Checksum(data));
            w.PatchU32(at + 8, (uint)offset);
            w.PatchU32(at + 12, (uint)data.Length);
            index++;
        }

        byte[] font = w.ToArray();
        if (headOffset >= 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), 0xB1B0AFBA - Checksum(font));
        }

        return font;
    }

    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        for (; i + 4 <= data.Length; i += 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        }

        if (i < data.Length)
        {
            Span<byte> last = stackalloc byte[4];
            data[i..].CopyTo(last);
            sum += BinaryPrimitives.ReadUInt32BigEndian(last);
        }

        return sum;
    }

    /// <summary>A post table version 3: the header only, no glyph names.</summary>
    public static byte[] Post(Typeface face)
    {
        var w = new ByteWriter(32);
        w.U32(0x00030000);
        w.U32((uint)(int)Math.Round(face.Post.ItalicAngle * 65536));
        w.U16(face.Post.UnderlinePosition);
        w.U16(face.Post.UnderlineThickness);
        w.U32(face.Post.IsFixedPitch);
        w.U32(0);
        w.U32(0);
        w.U32(0);
        w.U32(0);
        return w.ToArray();
    }

    /// <summary>
    /// A minimal name table: IDs 1 to 6 for the Windows platform in US English, the prefix on the PostScript name, and the
    /// <paramref name="more"/> ids (above 6, ascending) the face has English names for, such as the axis names fvar refers to.
    /// </summary>
    public static byte[] Name(Typeface face, string? prefix, IEnumerable<int>? more = null)
    {
        string family = face.Name.GetEnglish(1) ?? face.FamilyName;
        string subfamily = face.Instance is null ? face.Name.GetEnglish(2) ?? face.SubfamilyName : face.SubfamilyName;
        string[] values =
        [
            face.Name.GetEnglish(0) ?? string.Empty,
            family,
            subfamily,
            prefix + (face.Name.GetEnglish(3) ?? face.PostScriptName),
            face.FullName,
            face.Name.GetEnglish(5) ?? "Version 1.0",
            prefix + face.PostScriptName,
        ];
        var records = new List<(int Id, byte[] Text)>();
        for (int id = 0; id < values.Length; id++)
        {
            if (id == 0 && values[id].Length == 0)
            {
                continue;
            }

            records.Add((id, Encoding.BigEndianUnicode.GetBytes(values[id])));
        }

        foreach (int id in more ?? [])
        {
            if (face.Name.GetEnglish(id) is string text)
            {
                records.Add((id, Encoding.BigEndianUnicode.GetBytes(text)));
            }
        }

        // A string several records hold is stored once, at the first one's offset.
        var w = new ByteWriter();
        w.U16(0);
        w.U16(records.Count);
        w.U16(6 + (records.Count * 12));
        var at = new int[records.Count];
        int offset = 0;
        for (int r = 0; r < records.Count; r++)
        {
            (int id, byte[] text) = records[r];
            at[r] = offset;
            for (int earlier = 0; earlier < r; earlier++)
            {
                if (at[earlier] >= 0 && records[earlier].Text.AsSpan().SequenceEqual(text))
                {
                    at[r] = -1 - at[earlier];
                    break;
                }
            }

            w.U16(3);
            w.U16(1);
            w.U16(0x409);
            w.U16(id);
            w.U16(text.Length);
            w.U16(at[r] >= 0 ? at[r] : -1 - at[r]);
            if (at[r] >= 0)
            {
                offset += text.Length;
            }
        }

        for (int r = 0; r < records.Count; r++)
        {
            if (at[r] >= 0)
            {
                w.Bytes(records[r].Text);
            }
        }

        return w.ToArray();
    }

    /// <summary>A cmap of format 4 for the BMP and, when needed, format 12 for every code point.</summary>
    /// <summary>
    /// A cmap of the subset's characters: format 4, format 12 when a character is past the BMP, and format 14 with the variation
    /// sequences of <paramref name="variations"/> whose base character or glyph the subset keeps.
    /// </summary>
    public static byte[] Cmap(SortedDictionary<int, ushort> map, VariationSubtable? variations = null, Dictionary<ushort, ushort>? glyphMap = null)
    {
        bool needsFull = map.Count > 0 && map.Keys.Max() > 0xFFFF;
        byte[] format4 = Format4(map);
        byte[]? format12 = needsFull ? Format12(map) : null;
        byte[]? format14 = variations is null || glyphMap is null ? null : Format14(map, variations, glyphMap);

        // Encoding records sorted by platform and encoding: (0,5) first, then (3,1) and (3,10).
        var w = new ByteWriter();
        w.U16(0);
        int tables = 1 + (format12 is null ? 0 : 1) + (format14 is null ? 0 : 1);
        w.U16(tables);
        int offset = 4 + (tables * 8);
        if (format14 is not null)
        {
            w.U16(0);
            w.U16(5);
            w.U32((uint)(offset + format4.Length + (format12?.Length ?? 0)));
        }

        w.U16(3);
        w.U16(1);
        w.U32((uint)offset);
        if (format12 is not null)
        {
            w.U16(3);
            w.U16(10);
            w.U32((uint)(offset + format4.Length));
        }

        w.Bytes(format4);
        if (format12 is not null)
        {
            w.Bytes(format12);
        }

        if (format14 is not null)
        {
            w.Bytes(format14);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Format 14 for the kept characters: per selector (the first record of each, as the face reads them), the default
    /// sequences of characters the subset maps and the mappings to kept glyphs; null when no sequence is left.
    /// </summary>
    private static byte[]? Format14(SortedDictionary<int, ushort> map, VariationSubtable variations, Dictionary<ushort, ushort> glyphMap)
    {
        var records = new SortedDictionary<int, (List<(int Start, int Count)> Defaults, List<(int Code, int Glyph)> Mappings)>();
        foreach ((int selector, (int Start, int End)[] defaults, (int Code, int Glyph)[] mappings) in variations.Records)
        {
            if (records.ContainsKey(selector))
            {
                continue;
            }

            var seen = new HashSet<int>();
            List<(int Code, int Glyph)> kept = [];
            foreach ((int code, int glyph) in mappings)
            {
                if (seen.Add(code) && (uint)glyph <= ushort.MaxValue && glyphMap.TryGetValue((ushort)glyph, out ushort now))
                {
                    kept.Add((code, now));
                }
            }

            kept.Sort();
            List<(int Start, int Count)> ranges = [];
            foreach (int code in map.Keys)
            {
                if (!Array.Exists(defaults, r => code >= r.Start && code <= r.End))
                {
                    continue;
                }

                if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Count + 1 == code && ranges[^1].Count < 255)
                {
                    ranges[^1] = (ranges[^1].Start, ranges[^1].Count + 1);
                }
                else
                {
                    ranges.Add((code, 0));
                }
            }

            records[selector] = (ranges, kept);
        }

        var body = new ByteWriter();
        var offsets = new List<(int Selector, int Defaults, int Mappings)>();
        int kept14 = records.Count(r => r.Value.Defaults.Count > 0 || r.Value.Mappings.Count > 0);
        if (kept14 == 0)
        {
            return null;
        }

        int header = 10 + (kept14 * 11);
        foreach ((int selector, (List<(int Start, int Count)> defaults, List<(int Code, int Glyph)> mappings)) in records)
        {
            if (defaults.Count == 0 && mappings.Count == 0)
            {
                continue;
            }

            int defaultsAt = 0, mappingsAt = 0;
            if (defaults.Count > 0)
            {
                defaultsAt = header + body.Length;
                body.U32((uint)defaults.Count);
                foreach ((int start, int count) in defaults)
                {
                    body.U24(start);
                    body.U8(count);
                }
            }

            if (mappings.Count > 0)
            {
                mappingsAt = header + body.Length;
                body.U32((uint)mappings.Count);
                foreach ((int code, int glyph) in mappings)
                {
                    body.U24(code);
                    body.U16(glyph);
                }
            }

            offsets.Add((selector, defaultsAt, mappingsAt));
        }

        var w = new ByteWriter(header + body.Length);
        w.U16(14);
        w.U32((uint)(header + body.Length));
        w.U32((uint)offsets.Count);
        foreach ((int selector, int defaultsAt, int mappingsAt) in offsets)
        {
            w.U24(selector);
            w.U32((uint)defaultsAt);
            w.U32((uint)mappingsAt);
        }

        w.Bytes(body.Written);
        return w.ToArray();
    }

    private static byte[] Format4(SortedDictionary<int, ushort> map)
    {
        // One segment per run of consecutive code points whose glyphs are consecutive too, then the 0xFFFF end segment.
        var segments = new List<(int Start, int End, int Delta)>();
        foreach ((int cp, ushort glyph) in map)
        {
            if (cp > 0xFFFE)
            {
                break;
            }

            if (segments.Count > 0)
            {
                (int s, int e, int d) = segments[^1];
                if (cp == e + 1 && ((cp + d) & 0xFFFF) == glyph)
                {
                    segments[^1] = (s, cp, d);
                    continue;
                }
            }

            segments.Add((cp, cp, (glyph - cp) & 0xFFFF));
        }

        segments.Add((0xFFFF, 0xFFFF, 1));
        int n = segments.Count;
        int entrySelector = 0;
        while ((2 << entrySelector) <= n)
        {
            entrySelector++;
        }

        int searchRange = 2 << entrySelector;
        var w = new ByteWriter(16 + (n * 8));
        w.U16(4);
        w.U16(16 + (n * 8));
        w.U16(0);
        w.U16(n * 2);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((n * 2) - searchRange);
        foreach (var s in segments)
        {
            w.U16(s.End);
        }

        w.U16(0);
        foreach (var s in segments)
        {
            w.U16(s.Start);
        }

        foreach (var s in segments)
        {
            w.U16(s.Delta);
        }

        foreach (var _ in segments)
        {
            w.U16(0);
        }

        return w.ToArray();
    }

    private static byte[] Format12(SortedDictionary<int, ushort> map)
    {
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach ((int cp, ushort glyph) in map)
        {
            if (groups.Count > 0)
            {
                (int s, int e, int g) = groups[^1];
                if (cp == e + 1 && glyph == g + (cp - s))
                {
                    groups[^1] = (s, cp, g);
                    continue;
                }
            }

            groups.Add((cp, cp, glyph));
        }

        var w = new ByteWriter(16 + (groups.Count * 12));
        w.U16(12);
        w.U16(0);
        w.U32((uint)(16 + (groups.Count * 12)));
        w.U32(0);
        w.U32((uint)groups.Count);
        foreach (var g in groups)
        {
            w.U32((uint)g.Start);
            w.U32((uint)g.End);
            w.U32((uint)g.Glyph);
        }

        return w.ToArray();
    }

    /// <summary>Maps the kept code points of the face to new glyph ids.</summary>
    public static SortedDictionary<int, ushort> MapCharacters(Typeface face, Dictionary<ushort, ushort> glyphMap, SubsetOptions options)
    {
        var map = new SortedDictionary<int, ushort>();
        HashSet<int>? only = options.Characters is { } characters ? FontSubsetter.CharactersFor(face, characters) : null;

        // The shaper inserts the dotted circle only when the face maps U+25CC, so a kept one keeps its character.
        if (options.LayoutClosure)
        {
            only?.Add(0x25CC);
        }

        face.Cmap.Enumerate((cp, glyph) =>
        {
            if (glyph != 0 && (only is null || only.Contains(cp)) && glyphMap.TryGetValue((ushort)glyph, out ushort mapped))
            {
                map[cp] = mapped;
            }
        });
        return map;
    }

    /// <summary>
    /// hmtx for the new glyphs and the matching hhea; an instance passes its rounded <paramref name="advances"/> and
    /// <paramref name="bearings"/> by new glyph id. The glyphs at the end that share the last advance keep only their bearings,
    /// as numberOfHMetrics allows.
    /// </summary>
    public static (byte[] Hmtx, byte[] Hhea) Metrics(Typeface face, ushort[] oldIds, Dictionary<ushort, ushort> map, bool retain, int[]? advances = null, int[]? bearings = null)
    {
        int[] pooled = System.Buffers.ArrayPool<int>.Shared.Rent(oldIds.Length * 2);
        Span<int> advance = pooled.AsSpan(0, oldIds.Length), lsb = pooled.AsSpan(oldIds.Length, oldIds.Length);
        int advanceMax = 0;
        for (int i = 0; i < oldIds.Length; i++)
        {
            ushort old = oldIds[i];
            bool kept = !retain || map.ContainsKey(old);
            advance[i] = !kept ? 0 : advances is not null ? advances[i] : (int)Math.Round(face.GetAdvance(old));
            lsb[i] = !kept ? 0 : bearings is not null ? bearings[i] : (int)Math.Round(face.GetLeftSideBearing(old));
            advanceMax = Math.Max(advanceMax, advance[i]);
        }

        int metrics = LongMetrics(advance);
        var w = new ByteWriter((metrics * 2) + (oldIds.Length * 2));
        for (int i = 0; i < oldIds.Length; i++)
        {
            if (i < metrics)
            {
                w.U16(advance[i]);
            }

            w.U16(lsb[i]);
        }

        System.Buffers.ArrayPool<int>.Shared.Return(pooled);

        Tables.HheaTable? h = face.Hhea;
        FontExtents e = face.Extents;
        var hhea = new ByteWriter(36);
        hhea.U32(0x00010000);
        hhea.U16(h?.Ascender ?? (int)e.Ascent);
        hhea.U16(h?.Descender ?? (int)e.Descent);
        hhea.U16(h?.LineGap ?? (int)e.LineGap);
        hhea.U16(advanceMax);
        hhea.U16(h?.MinLeftSideBearing ?? 0);
        hhea.U16(h?.MinRightSideBearing ?? 0);
        hhea.U16(h?.XMaxExtent ?? 0);
        hhea.U16(h?.CaretSlopeRise ?? 1);
        hhea.U16(h?.CaretSlopeRun ?? 0);
        hhea.U16(h?.CaretOffset ?? 0);
        hhea.U32(0);
        hhea.U32(0);
        hhea.U16(0);
        hhea.U16(metrics);
        return (w.ToArray(), hhea.ToArray());
    }

    /// <summary>
    /// How many glyphs get their own advance: the rest share the last one's (numberOfHMetrics, numOfLongVerMetrics). One glyph
    /// alone keeps its own, as the 2 bytes it saves go to padding and break the even run of metrics, so WOFF2 compresses worse.
    /// </summary>
    public static int LongMetrics(ReadOnlySpan<int> advances)
    {
        int n = advances.Length;
        while (n > 1 && advances[n - 1] == advances[n - 2])
        {
            n--;
        }

        return n >= advances.Length - 1 ? advances.Length : n;
    }

    /// <summary>The face's head table with its loca format changed; the checksum adjustment is set when the font is written.</summary>
    public static byte[] Head(Typeface face, int indexToLocFormat)
    {
        byte[] head;
        if (face.TryGetTable(Tags.Head, out ReadOnlyMemory<byte> original) && original.Length >= Tables.HeadTable.Size)
        {
            head = original[..Tables.HeadTable.Size].ToArray();
        }
        else
        {
            var w = new ByteWriter(Tables.HeadTable.Size);
            w.U32(0x00010000);
            w.U32(0x00010000);
            w.U32(0);
            w.U32(0x5F0F3CF5);
            w.U16(0x000B);
            w.U16(face.UnitsPerEm);
            w.U32(0);
            w.U32(0);
            w.U32(0);
            w.U32(0);
            w.U16(face.Head.XMin);
            w.U16(face.Head.YMin);
            w.U16(face.Head.XMax);
            w.U16(face.Head.YMax);
            w.U16(face.Head.MacStyle);
            w.U16(8);
            w.U16(2);
            w.U16(0);
            w.U16(0);
            head = w.ToArray();
        }

        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), (ushort)face.UnitsPerEm);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), (short)indexToLocFormat);
        return head;
    }

    /// <summary>
    /// maxp with the new glyph count: version 1.0 fields kept for TrueType, version 0.5 for CFF; without hinting, the zones,
    /// twilight points, storage, definitions, stack and instruction size say none.
    /// </summary>
    public static byte[] Maxp(Typeface face, int glyphCount, bool trueType, bool noHinting = false)
    {
        var w = new ByteWriter(32);
        byte[] fields = face.Maxp?.TrueTypeFields ?? [];
        if (trueType)
        {
            w.U32(0x00010000);
            w.U16(glyphCount);
            if (fields.Length == 26 && noHinting)
            {
                // maxPoints to maxCompositeContours stay; maxZones 1; maxTwilightPoints to maxSizeOfInstructions 0; the component fields stay.
                w.Bytes(fields.AsSpan(0, 8));
                w.U16(1);
                for (int i = 0; i < 6; i++)
                {
                    w.U16(0);
                }

                w.Bytes(fields.AsSpan(22, 4));
            }
            else if (fields.Length == 26)
            {
                w.Bytes(fields);
            }
            else
            {
                for (int i = 0; i < 13; i++)
                {
                    w.U16(i is 4 or 5 ? 1 : 0);
                }
            }
        }
        else
        {
            w.U32(0x00005000);
            w.U16(glyphCount);
        }

        return w.ToArray();
    }

    /// <summary>
    /// Writes the layout tables for a layout closure, cut down to the kept glyphs, then copies the tables the options keep, except
    /// the variation tables a variable face's subset drops.
    /// </summary>
    public static void KeepTables(Typeface face, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables)
    {
        if (options.LayoutClosure)
        {
            LayoutSubsetter.Write(face, map, options, tables);

            // With pinned axes, the vertical metrics are those of the new default position, which VVAR varies from.
            MetricsSubsetter.Write(options.Pins?.Base ?? face, map, options, tables, varied: options.Pins is not null || (face.IsVariable && !options.KeepVariations));
        }

        foreach (FontTag tag in options.KeepTables)
        {
            if (!tables.ContainsKey(tag.Value) && !(face.IsVariable && !options.KeepVariations && Instancer.VariationTables.Contains(tag)))
            {
                CopyTable(face, tag, tables);
            }
        }
    }

    public static void CopyTable(Typeface face, FontTag tag, SortedDictionary<uint, byte[]> into)
    {
        if (face.TryGetTable(tag, out ReadOnlyMemory<byte> data))
        {
            into[tag.Value] = data.ToArray();
        }
    }
}
