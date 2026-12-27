using Egami.Fonts.Tables;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// A run of code points mapped to glyphs: each to the same glyph when <see cref="Constant"/>, else to consecutive glyphs from
/// <see cref="Glyph"/>. A run of one code point is never constant.
/// </summary>
internal readonly record struct CmapRange(int Start, int End, int Glyph, bool Constant)
{
    public int GlyphOf(int code) => Constant ? Glyph : Glyph + (code - Start);
}

/// <summary>Sorted, disjoint runs, each added run merged into the one before it where they continue each other.</summary>
internal sealed class CmapRangeList
{
    public List<CmapRange> Items { get; } = [];

    public void Add(int start, int end, int glyph, bool constant)
    {
        constant &= end > start;
        if (Items.Count > 0 && Items[^1] is var last && start == last.End + 1)
        {
            bool single = start == end, lastSingle = last.Start == last.End;
            if (last.Constant && glyph == last.Glyph && (constant || single))
            {
                Items[^1] = last with { End = end };
                return;
            }

            if (!last.Constant && !constant && glyph == last.Glyph + (start - last.Start))
            {
                Items[^1] = last with { End = end };
                return;
            }

            if (lastSingle && glyph == last.Glyph && (constant || single))
            {
                Items[^1] = last with { End = end, Constant = true };
                return;
            }
        }

        Items.Add(new CmapRange(start, end, glyph, constant));
    }
}

/// <summary>
/// Writes a subset's cmap: format 4 for the BMP, format 12 or 13 when a character is past the BMP or format 4 cannot hold the
/// characters, and format 14 for the variation sequences.
/// </summary>
internal static class CmapWriter
{
    /// <summary>The largest format 4 subtable: its length field is 16 bits.</summary>
    private const int Format4Limit = 0xFFFF;

    /// <summary>The cmap of the characters of <paramref name="face"/> that map to the kept glyphs of <paramref name="glyphMap"/>.</summary>
    public static byte[] Write(Typeface face, Dictionary<ushort, ushort> glyphMap, SubsetOptions options) =>
        Write(MapCharacters(face, glyphMap, options), face.Cmap.Variations, glyphMap, face.Cmap.ConstantGroups, face.Cmap.Kind == CmapKind.Symbol);

    /// <summary>
    /// A cmap of <paramref name="ranges"/>: format 4 (3,1) when it fits, format 12 (3,10), or 13 when
    /// <paramref name="constantGroups"/> (the face's own subtable is format 13), when a character is past the BMP or format 4 does
    /// not fit, and format 14 (0,5) with the variation sequences of <paramref name="variations"/> whose base character or glyph the
    /// subset keeps.
    /// </summary>
    public static byte[] Write(List<CmapRange> ranges, VariationSubtable? variations = null, Dictionary<ushort, ushort>? glyphMap = null, bool constantGroups = false, bool symbol = false)
    {
        byte[]? format4 = Format4(ranges);
        bool needsFull = format4 is null || (ranges.Count > 0 && ranges[^1].End > 0xFFFF);
        byte[]? full = !needsFull ? null : constantGroups ? Format13(ranges) : Format12(ranges);
        byte[]? format14 = variations is null || glyphMap is null ? null : Format14(ranges, variations, glyphMap);

        // Encoding records sorted by platform and encoding: (0,5) first, then (3,1) and (3,10). A symbol font's format 4 stays
        // (3,0), the record whose private use codes readers also reach through U+0000 to U+00FF.
        int tables = (format4 is null ? 0 : 1) + (full is null ? 0 : 1) + (format14 is null ? 0 : 1);
        int offset = 4 + (tables * 8);
        var w = new ByteWriter(offset + (format4?.Length ?? 0) + (full?.Length ?? 0) + (format14?.Length ?? 0));
        w.U16(0);
        w.U16(tables);
        int format4At = offset, fullAt = offset + (format4?.Length ?? 0), format14At = fullAt + (full?.Length ?? 0);
        if (format14 is not null)
        {
            w.U16(0);
            w.U16(5);
            w.U32((uint)format14At);
        }

        if (format4 is not null)
        {
            w.U16(3);
            w.U16(symbol ? 0 : 1);
            w.U32((uint)format4At);
        }

        if (full is not null)
        {
            w.U16(3);
            w.U16(10);
            w.U32((uint)fullAt);
        }

        if (format4 is not null)
        {
            w.Bytes(format4);
        }

        if (full is not null)
        {
            w.Bytes(full);
        }

        if (format14 is not null)
        {
            w.Bytes(format14);
        }

        return w.Take();
    }

    // Apart from its caller, so that only a symbol font pays for the closure over the face.
    private static int[] StoredCodes(Typeface face, HashSet<int> codes) => [.. codes.Select(c => c < 0 ? c : face.Cmap.StoredCode(c)).Distinct()];

    /// <summary>
    /// Maps the kept code points of the face to new glyph ids, as runs. With <see cref="SubsetOptions.Characters"/> set, only those
    /// characters (with the shaper's stand-ins) are looked up; otherwise the face's runs are remapped run by run.
    /// </summary>
    public static List<CmapRange> MapCharacters(Typeface face, Dictionary<ushort, ushort> glyphMap, SubsetOptions options)
    {
        var kept = new CmapRangeList();
        if (options.Characters is { } characters)
        {
            HashSet<int> only = FontSubsetter.CharactersFor(face, characters);

            // The shaper inserts the dotted circle only when the face maps U+25CC, so a kept one keeps its character.
            if (options.LayoutClosure)
            {
                only.Add(0x25CC);
            }

            int[] codes = face.Cmap.Kind == CmapKind.Symbol ? StoredCodes(face, only) : [.. only];
            Array.Sort(codes);
            foreach (int code in codes)
            {
                int glyph = code < 0 ? 0 : face.Cmap.MapStored(code);
                if (glyph is > 0 and <= ushort.MaxValue && glyphMap.TryGetValue((ushort)glyph, out ushort mapped))
                {
                    kept.Add(code, code, mapped, false);
                }
            }

            return kept.Items;
        }

        face.Cmap.EnumerateRanges((start, end, glyph, constant) =>
        {
            if (constant)
            {
                if (glyphMap.TryGetValue((ushort)glyph, out ushort mapped))
                {
                    kept.Add(start, end, mapped, true);
                }

                return;
            }

            // A run of consecutive glyphs splits where a glyph is dropped or the new ids stop being consecutive.
            for (int code = start; code <= end; code++)
            {
                if (glyphMap.TryGetValue((ushort)(glyph + (code - start)), out ushort mapped))
                {
                    kept.Add(code, code, mapped, false);
                }
            }
        });
        return kept.Items;
    }

    /// <summary>
    /// Format 4 for the characters below U+FFFF, or null when it would pass 65,535 bytes. Each run of consecutive characters is cut
    /// into segments of the least size: a run of consecutive glyphs takes a segment with a delta (8 bytes), and any other stretch a
    /// segment with glyphs in the glyph array (8 bytes and 2 a character).
    /// </summary>
    private static byte[]? Format4(List<CmapRange> ranges)
    {
        // The pieces: maximal runs of consecutive characters with consecutive glyphs.
        var pieces = new List<CmapRange>();
        foreach (CmapRange range in ranges)
        {
            if (range.Start > 0xFFFE)
            {
                break;
            }

            int end = Math.Min(range.End, 0xFFFE);
            for (int code = range.Start; code <= end; code = range.Constant ? code + 1 : end + 1)
            {
                int last = range.Constant ? code : end;
                int glyph = range.GlyphOf(code);
                if (pieces.Count > 0 && pieces[^1] is var p && p.End + 1 == code && p.Glyph + (code - p.Start) == glyph)
                {
                    pieces[^1] = p with { End = last };
                }
                else
                {
                    pieces.Add(new CmapRange(code, last, glyph, false));
                }
            }
        }

        // Over each run of consecutive characters, the cheapest cut: best[j] is the least size of the run's first j pieces, from
        // a delta segment for piece j or a glyph array segment for pieces i to j (8 bytes and 2 a character).
        var segments = new List<(int Start, int End, int FirstPiece, int LastPiece, bool Array)>();
        int arrayLength = 0;
        long[] best = new long[pieces.Count + 1];
        int[] from = new int[pieces.Count + 1];
        for (int runStart = 0; runStart < pieces.Count;)
        {
            int runEnd = runStart + 1;
            while (runEnd < pieces.Count && pieces[runEnd].Start == pieces[runEnd - 1].End + 1)
            {
                runEnd++;
            }

            // best and from are indexed by the piece count past runStart; 'length' sums the run's characters so far.
            best[0] = 0;
            long length = 0, bestArray = long.MaxValue;
            int bestArrayFrom = 0;
            for (int j = 1; j <= runEnd - runStart; j++)
            {
                // An array segment may start at piece j: its cost counts from the characters before it.
                long start = best[j - 1] - (2 * length);
                if (start < bestArray)
                {
                    bestArray = start;
                    bestArrayFrom = j;
                }

                CmapRange piece = pieces[runStart + j - 1];
                length += piece.End - piece.Start + 1;
                long delta = best[j - 1] + 8, array = bestArray + 8 + (2 * length);
                (best[j], from[j]) = delta <= array ? (delta, 0) : (array, bestArrayFrom);
            }

            int at = segments.Count;
            for (int j = runEnd - runStart; j > 0;)
            {
                int first = from[j] == 0 ? j : from[j];
                CmapRange a = pieces[runStart + first - 1], b = pieces[runStart + j - 1];
                segments.Insert(at, (a.Start, b.End, runStart + first - 1, runStart + j - 1, from[j] != 0));
                if (from[j] != 0)
                {
                    arrayLength += b.End - a.Start + 1;
                }

                j = first - 1;
            }

            runStart = runEnd;
        }

        int n = segments.Count + 1;
        long size = 16 + (8L * n) + (2L * arrayLength);
        if (size > Format4Limit)
        {
            return null;
        }

        int entrySelector = 0;
        while ((2 << entrySelector) <= n)
        {
            entrySelector++;
        }

        int searchRange = 2 << entrySelector;
        var w = new ByteWriter((int)size);
        w.U16(4);
        w.U16((int)size);
        w.U16(0);
        w.U16(n * 2);
        w.U16(searchRange);
        w.U16(entrySelector);
        w.U16((n * 2) - searchRange);
        foreach (var s in segments)
        {
            w.U16(s.End);
        }

        w.U16(0xFFFF);
        w.U16(0);
        foreach (var s in segments)
        {
            w.U16(s.Start);
        }

        w.U16(0xFFFF);
        foreach (var s in segments)
        {
            w.U16(s.Array ? 0 : (pieces[s.FirstPiece].Glyph - s.Start) & 0xFFFF);
        }

        w.U16(1);

        // An idRangeOffset counts bytes from its own entry to the segment's first glyph in the array after the entries.
        int index = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            w.U16(s.Array ? (2 * (n - i)) + (2 * index) : 0);
            if (s.Array)
            {
                index += s.End - s.Start + 1;
            }
        }

        w.U16(0);
        foreach (var s in segments)
        {
            if (!s.Array)
            {
                continue;
            }

            for (int p = s.FirstPiece; p <= s.LastPiece; p++)
            {
                CmapRange piece = pieces[p];
                for (int code = piece.Start; code <= piece.End; code++)
                {
                    w.U16(piece.Glyph + (code - piece.Start));
                }
            }
        }

        return w.Take();
    }

    /// <summary>Format 12: a group for each run of consecutive characters with consecutive glyphs.</summary>
    private static byte[] Format12(List<CmapRange> ranges)
    {
        var groups = new List<CmapRange>();
        foreach (CmapRange range in ranges)
        {
            for (int code = range.Start; code <= range.End; code = range.Constant ? code + 1 : range.End + 1)
            {
                int last = range.Constant ? code : range.End;
                int glyph = range.GlyphOf(code);
                if (groups.Count > 0 && groups[^1] is var g && g.End + 1 == code && g.Glyph + (code - g.Start) == glyph)
                {
                    groups[^1] = g with { End = last };
                }
                else
                {
                    groups.Add(new CmapRange(code, last, glyph, false));
                }
            }
        }

        return Groups(12, groups);
    }

    /// <summary>Format 13: a group for each run of consecutive characters mapped to one glyph.</summary>
    private static byte[] Format13(List<CmapRange> ranges)
    {
        var groups = new List<CmapRange>();
        foreach (CmapRange range in ranges)
        {
            for (int code = range.Start; code <= range.End; code = range.Constant ? range.End + 1 : code + 1)
            {
                int last = range.Constant ? range.End : code;
                int glyph = range.GlyphOf(code);
                if (groups.Count > 0 && groups[^1] is var g && g.End + 1 == code && g.Glyph == glyph)
                {
                    groups[^1] = g with { End = last };
                }
                else
                {
                    groups.Add(new CmapRange(code, last, glyph, true));
                }
            }
        }

        return Groups(13, groups);
    }

    private static byte[] Groups(int format, List<CmapRange> groups)
    {
        var w = new ByteWriter(16 + (groups.Count * 12));
        w.U16(format);
        w.U16(0);
        w.U32((uint)(16 + (groups.Count * 12)));
        w.U32(0);
        w.U32((uint)groups.Count);
        foreach (CmapRange g in groups)
        {
            w.U32((uint)g.Start);
            w.U32((uint)g.End);
            w.U32((uint)g.Glyph);
        }

        return w.Take();
    }

    /// <summary>
    /// Format 14 for the kept characters: per selector (the first record of each, as the face reads them), the default
    /// sequences of characters the subset maps and the mappings to kept glyphs; null when no sequence is left.
    /// </summary>
    private static byte[]? Format14(List<CmapRange> map, VariationSubtable variations, Dictionary<ushort, ushort> glyphMap)
    {
        var records = new SortedDictionary<int, (List<(int Start, int Count)> Defaults, List<(int Code, int Glyph)> Mappings)>();

        // Selectors may share a table (VariationSubtable reads it once): each is cut once, and written once.
        var defaultLists = new Dictionary<(int, int)[], List<(int Start, int Count)>>();
        var mappingLists = new Dictionary<(int, int)[], List<(int Code, int Glyph)>>();
        foreach ((int selector, (int Start, int End)[] defaults, (int Code, int Glyph)[] mappings) in variations.Records)
        {
            if (records.ContainsKey(selector))
            {
                continue;
            }

            if (!mappingLists.TryGetValue(mappings, out List<(int Code, int Glyph)>? kept))
            {
                var seen = new HashSet<int>();
                mappingLists[mappings] = kept = [];
                foreach ((int code, int glyph) in mappings)
                {
                    if (seen.Add(code) && (uint)glyph <= ushort.MaxValue && glyphMap.TryGetValue((ushort)glyph, out ushort now))
                    {
                        kept.Add((code, now));
                    }
                }

                kept.Sort();
            }

            if (!defaultLists.TryGetValue(defaults, out List<(int Start, int Count)>? ranges))
            {
                defaultLists[defaults] = ranges = DefaultRanges(map, defaults);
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
        var writtenAt = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        foreach ((int selector, (List<(int Start, int Count)> defaults, List<(int Code, int Glyph)> mappings)) in records)
        {
            if (defaults.Count == 0 && mappings.Count == 0)
            {
                continue;
            }

            int defaultsAt = 0, mappingsAt = 0;
            if (defaults.Count > 0 && !writtenAt.TryGetValue(defaults, out defaultsAt))
            {
                writtenAt[defaults] = header + body.Length;
                defaultsAt = header + body.Length;
                body.U32((uint)defaults.Count);
                foreach ((int start, int count) in defaults)
                {
                    body.U24(start);
                    body.U8(count);
                }
            }

            if (mappings.Count > 0 && !writtenAt.TryGetValue(mappings, out mappingsAt))
            {
                writtenAt[mappings] = header + body.Length;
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

    /// <summary>
    /// The kept characters inside any of <paramref name="defaults"/>, as default UVS ranges of at most 256 characters (a start
    /// and the count of characters after it).
    /// </summary>
    private static List<(int Start, int Count)> DefaultRanges(List<CmapRange> map, (int Start, int End)[] defaults)
    {
        List<(int Start, int Count)> ranges = [];
        if (defaults.Length == 0 || map.Count == 0)
        {
            return ranges;
        }

        // The union of the default ranges, then its overlap with the kept runs, both sorted.
        var sorted = defaults.Where(d => d.End >= d.Start).OrderBy(d => d.Start).ToList();
        var union = new List<(int Start, int End)>();
        foreach ((int start, int end) in sorted)
        {
            if (union.Count > 0 && start <= union[^1].End + 1)
            {
                union[^1] = (union[^1].Start, Math.Max(union[^1].End, end));
            }
            else
            {
                union.Add((start, end));
            }
        }

        int u = 0;
        foreach (CmapRange range in map)
        {
            while (u < union.Count && union[u].End < range.Start)
            {
                u++;
            }

            for (int k = u; k < union.Count && union[k].Start <= range.End; k++)
            {
                int start = Math.Max(range.Start, union[k].Start), end = Math.Min(range.End, union[k].End);
                while (start <= end)
                {
                    if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Count + 1 == start && ranges[^1].Count < 255)
                    {
                        int take = Math.Min(end - start + 1, 255 - ranges[^1].Count);
                        ranges[^1] = (ranges[^1].Start, ranges[^1].Count + take);
                        start += take;
                    }
                    else
                    {
                        int take = Math.Min(end - start + 1, 256);
                        ranges.Add((start, take - 1));
                        start += take;
                    }
                }
            }
        }

        return ranges;
    }
}
