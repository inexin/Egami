using Egami.Fonts.Cff;
using Egami.Fonts.Parsing;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// A <see cref="SubsetOptions.KeepVariations"/> subset of a CFF2 face (OpenType 1.9.1, "CFF2"): a CFF2 table with the kept
/// charstrings as they are, blends and vsindex included, the subroutines they call renumbered, FDSelect and the FDArray cut to the
/// font dicts they use, each Private DICT's bytes kept (blends too) with its Subrs offset written again, and the VariationStore
/// copied; then the variation tables of a variable subset.
/// </summary>
internal static partial class CffSubsetter
{
    private static FontSubset SubsetCff2Variable(Typeface face, SortedSet<ushort> wanted, SubsetOptions options, SubsetFormat format)
    {
        CffFont cff = face.Cff!;
        var usage = new SubrUsage(cff.Privates.Length);
        CharStringInterpreter interpreter = CharStringInterpreter.For(cff);
        foreach (ushort glyph in wanted)
        {
            interpreter.Draw(glyph, null, usage);
        }

        (ushort[] oldIds, Dictionary<ushort, ushort> map) = FontSubsetter.Number(wanted, options.RetainGlyphIds);
        AxisPins? pins = options.Pins;
        Cff2Pinner? pinner = pins is null ? null : new Cff2Pinner(cff, pins, options.DropHinting);
        byte[] cff2 = WriteCff2(cff, oldIds, map, usage, options, pinner);
        var tables = new SortedDictionary<uint, byte[]>
        {
            [Tags.Cff2.Value] = cff2,
            [Tags.Head.Value] = SfntWriter.Head(face, 0),
            [Tags.Maxp.Value] = SfntWriter.Maxp(face, oldIds.Length, trueType: false),
            [Tags.Post.Value] = pins?.Instance is { } instance ? Instancer.Post(face, instance, pins) : SfntWriter.Post(face),
        };

        // With pins, the new default's metrics: the face's at the pins, rounded as the static instance rounds them.
        int[]? advances = null, bearings = null;
        if (pins is not null)
        {
            (advances, bearings) = (new int[oldIds.Length], new int[oldIds.Length]);
            for (int i = 0; i < oldIds.Length; i++)
            {
                ushort old = oldIds[i];
                if (!options.RetainGlyphIds || map.ContainsKey(old))
                {
                    advances[i] = Instancer.Round(pins.Base.GetAdvance(old));
                    GlyphExtents box = pins.Base.GetGlyphExtents(old);
                    bearings[i] = box.IsEmpty ? 0 : (int)MathF.Floor(box.XMin);
                }
            }
        }

        (byte[] hmtx, byte[] hhea) = SfntWriter.Metrics(face, oldIds, map, options.RetainGlyphIds, advances, bearings);
        tables[Tags.Hmtx.Value] = hmtx;
        tables[Tags.Hhea.Value] = hhea;
        if (options.KeepCmap)
        {
            tables[Tags.Cmap.Value] = SfntWriter.Cmap(SfntWriter.MapCharacters(face, map, options), face.Cmap.Variations, map);
        }

        SfntWriter.CopyTable(face, Tags.OS2, tables);
        if (pins?.Instance is { } at && Instancer.Os2(face, at, pins) is byte[] os2)
        {
            tables[Tags.OS2.Value] = os2;
        }

        SfntWriter.KeepTables(face, map, options, tables);
        VariationSubsetter.Write(face, oldIds, map, options, tables);
        tables[Tags.Name.Value] = SfntWriter.Name(face, options.FontNamePrefix, VariationSubsetter.NameIds(tables));
        return new FontSubset(SfntWriter.Write(SfntDirectory.OpenTypeVersion, tables), format, oldIds, map);
    }

    private static byte[] WriteCff2(CffFont cff, ushort[] oldIds, Dictionary<ushort, ushort> map, SubrUsage usage, SubsetOptions options, Cff2Pinner? pinner)
    {
        ReadOnlySpan<byte> data = cff.Data.Span;
        int glyphCount = oldIds.Length;
        bool Kept(int g) => map.TryGetValue(oldIds[g], out ushort now) && now == g;

        // Font dicts the kept glyphs use, renumbered densely.
        var fdMap = new SortedDictionary<int, int>();
        foreach (ushort old in map.Keys)
        {
            fdMap.TryAdd(cff.FontDictOf(old), 0);
        }

        int[] fds = [.. fdMap.Keys];
        for (int i = 0; i < fds.Length; i++)
        {
            fdMap[fds[i]] = i;
        }

        // Subroutines, as for CFF: renumbered when every call's operand is a literal and one local numbering serves the globals.
        bool globalsCallLocals = usage.Sites.Any(p => p.Key.Kind == CharStringKind.Global && p.Value.Values.Any(site => !site.Global));
        bool renumber = !usage.Unrewritable && !(globalsCallLocals && fds.Length > 1);
        Dictionary<int, int> globalMap = SubrMap(usage.Global, cff.GlobalSubrs.Count, renumber);
        var localMaps = new Dictionary<int, int>[cff.Privates.Length];
        foreach (int fd in fds)
        {
            localMaps[fd] = SubrMap(usage.Local[fd], cff.Privates[fd].LocalSubrs?.Count ?? 0, renumber);
        }

        var charStrings = new List<byte[]>(glyphCount);
        for (int g = 0; g < glyphCount; g++)
        {
            if (!Kept(g))
            {
                // CFF2 has no endchar: an empty charstring draws nothing.
                charStrings.Add([]);
                continue;
            }

            ushort old = oldIds[g];
            int fd = cff.FontDictOf(old);
            if (pinner is not null)
            {
                charStrings.Add(pinner.CharString(old));
                continue;
            }

            charStrings.Add(Rewrite(cff.CharStrings[old], new CharStringId(CharStringKind.Glyph, fd, old), usage, globalMap, localMaps[fd], cff, fd, renumber));
        }

        // Partly instanced charstrings have their subroutines inlined.
        List<byte[]> globalSubrs = pinner is not null ? [] : Subrs(cff.GlobalSubrs, globalMap, i => new CharStringId(CharStringKind.Global, 0, i), usage, globalMap, localMaps[fds[0]], cff, -1, renumber);
        var localSubrs = new Dictionary<int, List<byte[]>>();
        foreach (int fd in fds)
        {
            CffIndex? local = cff.Privates[fd].LocalSubrs;
            localSubrs[fd] = local is null || pinner is not null ? [] : Subrs(local.Value, localMaps[fd], i => new CharStringId(CharStringKind.Local, fd, i), usage, globalMap, localMaps[fd], cff, fd, renumber);
        }

        // Where the hints cannot come out byte by byte, the charstrings and Private DICTs keep them; nothing else draws a CFF2
        // charstring anew.
        bool stripped = options.DropHinting && (pinner is not null || CffHintStripper.Strip(charStrings, globalSubrs, localSubrs, g => cff.FontDictOf(oldIds[g]), Kept,
            vsindex => cff.VariationStore?.RegionCountOf(vsindex) ?? 0, fd => cff.Privates[fd].VsIndex));

        // The VariationStore as it is, after its 16-bit length, which is written again from the store's own extent: a reader reads
        // the store from its offsets, so a length field that understates it must not cut it short.
        int storeAt = cff.Top.GetInt(CffFont.OpVariationStore, 0);
        byte[] store = [];
        if (pinner is not null)
        {
            store = pinner.Store();
        }
        else if (cff.VariationStore is { } variationStore && storeAt > 0)
        {
            int extent = (int)Math.Min(variationStore.Extent, data.Length - storeAt - 2);
            var sw = new ByteWriter(2 + extent);
            sw.U16(Math.Min(extent, ushort.MaxValue));
            sw.Bytes(data.Slice(storeAt + 2, extent));
            store = sw.ToArray();
        }

        // Private DICTs: the face's bytes less Subrs (and the hinting entries without hints), then Subrs at a fixed width.
        var privates = new List<(byte[] Dict, byte[] Subrs)>();
        foreach (int fd in fds)
        {
            PrivateData priv = cff.Privates[fd];
            var w = new ByteWriter();
            if (pinner is not null)
            {
                w.Bytes(pinner.Private(fd));
            }
            else if (priv.PrivateOffset >= 0)
            {
                ReadOnlySpan<byte> dict = data.Slice(priv.PrivateOffset, priv.PrivateSize);
                foreach ((int op, int start, int end) in DictEntries(dict))
                {
                    if (op != CffFont.OpSubrs && !(stripped && Instancer.HintingPrivateEntries.Contains(op)))
                    {
                        w.Bytes(dict[start..end]);
                    }
                }
            }

            List<byte[]> subrs = localSubrs[fd];
            if (subrs.Count > 0)
            {
                CffEncoding.WideInteger(w, w.Length + 6);
                w.U8(CffFont.OpSubrs);
            }

            privates.Add((w.ToArray(), subrs.Count > 0 ? CffEncoding.Index(subrs, cff2: true) : []));
        }

        byte[] globalIndex = CffEncoding.Index(globalSubrs, cff2: true);
        byte[] charStringIndex = CffEncoding.Index(charStrings, cff2: true);
        byte[]? fdSelect = fds.Length > 1 ? FdSelect(cff, oldIds, fdMap) : null;
        double[]? matrix = cff.Top.Get(CffFont.OpFontMatrix);

        // Lay out: header, Top DICT, Global Subr INDEX, VariationStore, FDSelect, CharStrings, FDArray, Privates.
        byte[] Top(int charStringsAt, int storeOffset, int fdSelectAt, int fdArrayAt)
        {
            var entries = new List<(int, double[])>();
            if (matrix is not null)
            {
                entries.Add((CffFont.OpFontMatrix, matrix));
            }

            entries.Add((CffFont.OpCharStrings, [charStringsAt]));
            if (store.Length > 0)
            {
                entries.Add((CffFont.OpVariationStore, [storeOffset]));
            }

            if (fdSelect is not null)
            {
                entries.Add((CffFont.OpFdSelect, [fdSelectAt]));
            }

            entries.Add((CffFont.OpFdArray, [fdArrayAt]));
            return CffEncoding.Dict(entries, s_cff2Offsets, cff2: true);
        }

        int topSize = Top(0, 0, 0, 0).Length;
        int at = 5 + topSize + globalIndex.Length;
        int storeOffsetAt = at;
        at += store.Length;
        int fdSelectAt = at;
        at += fdSelect?.Length ?? 0;
        int charStringsAt = at;
        at += charStringIndex.Length;

        List<byte[]> FdDicts(int privateStart)
        {
            var dicts = new List<byte[]>();
            int p = privateStart;
            foreach ((byte[] dict, byte[] subrs) in privates)
            {
                dicts.Add(CffEncoding.Dict([(CffFont.OpPrivate, [dict.Length, p])], s_offsets));
                p += dict.Length + subrs.Length;
            }

            return dicts;
        }

        int fdArrayAt = at;
        int privateAt = at + CffEncoding.Index(FdDicts(0), cff2: true).Length;
        byte[] fdArray = CffEncoding.Index(FdDicts(privateAt), cff2: true);
        byte[] top = Top(charStringsAt, storeOffsetAt, fdSelectAt, fdArrayAt);
        if (top.Length != topSize)
        {
            throw new InvalidOperationException("The CFF2 Top DICT changed size while laying out.");
        }

        var output = new ByteWriter(privateAt + privates.Sum(p => p.Dict.Length + p.Subrs.Length));
        output.Bytes([2, 0, 5]);
        output.U16(top.Length);
        output.Bytes(top);
        output.Bytes(globalIndex);
        output.Bytes(store);
        if (fdSelect is not null)
        {
            output.Bytes(fdSelect);
        }

        output.Bytes(charStringIndex);
        output.Bytes(fdArray);
        foreach ((byte[] dict, byte[] subrs) in privates)
        {
            output.Bytes(dict);
            output.Bytes(subrs);
        }

        return output.ToArray();
    }

    private static readonly HashSet<int> s_cff2Offsets = [CffFont.OpCharStrings, CffFont.OpVariationStore, CffFont.OpFdSelect, CffFont.OpFdArray];

    /// <summary>
    /// A DICT's entries as byte ranges, each its operands and operator; a CFF2 blend (23) is part of the entry whose operands it
    /// makes. A DICT that ends inside an entry, or holds a reserved byte, throws.
    /// </summary>
    internal static List<(int Op, int Start, int End)> DictEntries(ReadOnlySpan<byte> dict)
    {
        var entries = new List<(int, int, int)>();
        int start = 0, i = 0;
        while (i < dict.Length)
        {
            int b0 = dict[i];
            if (b0 == 30)
            {
                // A real: nibbles until one is 0xF.
                i++;
                while (i < dict.Length && (dict[i] & 0x0F) != 0x0F && (dict[i] & 0xF0) != 0xF0)
                {
                    i++;
                }

                i++;
            }
            else if (b0 is >= 32 and <= 246)
            {
                i++;
            }
            else if (b0 is >= 247 and <= 254)
            {
                i += 2;
            }
            else if (b0 == 28)
            {
                i += 3;
            }
            else if (b0 == 29)
            {
                i += 5;
            }
            else if (b0 == 23)
            {
                i++;
            }
            else if (b0 <= 24)
            {
                int op = b0;
                i++;
                if (b0 == 12)
                {
                    if (i >= dict.Length)
                    {
                        break;
                    }

                    op = 1200 + dict[i++];
                }

                entries.Add((op, start, i));
                start = i;
            }
            else
            {
                throw FontErrors.Corrupt(0, $"A CFF2 DICT holds the reserved byte {b0}.");
            }
        }

        if (i > dict.Length || start != dict.Length)
        {
            throw FontErrors.Corrupt(0, "A CFF2 DICT ends inside an entry.");
        }

        return entries;
    }
}
