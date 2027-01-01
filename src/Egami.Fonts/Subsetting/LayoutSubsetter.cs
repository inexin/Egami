// After HarfBuzz's hb-subset-plan-layout.cc and the subset methods of hb-ot-layout-common.hh, hb-ot-layout-gsubgpos.hh and
// OT/Layout/GDEF/GDEF.hh (MIT; see THIRD-PARTY-NOTICES.md), with fontTools' subset
// module as a second reference.

using System.Runtime.CompilerServices;

using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;

using static Egami.Fonts.Shaping.OtData;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// Writes a subset's GDEF, GSUB and GPOS cut down to the kept glyphs and renumbered through the glyph map, as hb-subset does: the
/// features of <see cref="SubsetOptions.LayoutFeatures"/> in every script and language system, the lookups they and their
/// contextual rules name that still apply to a kept glyph, and in each lookup the entries for kept glyphs.
/// </summary>
internal static class LayoutSubsetter
{
    /// <summary>Adds the layout tables of a <see cref="SubsetOptions.LayoutClosure"/> subset to <paramref name="tables"/>.</summary>
    public static void Write(Typeface face, Dictionary<ushort, ushort> map, SubsetOptions options, SortedDictionary<uint, byte[]> tables)
    {
        var glyphs = new GlyphRemap(map);
        bool keep = options.KeepVariations && face.IsVariable;
        VariationBake? bake = options.Pins is { } pins ? VariationBake.ForPins(pins) : keep ? null : VariationBake.For(face);
        HashSet<uint> filter = [.. (options.LayoutFeatures ?? OpenTypeLayout.DefaultClosureFeatures).Select(t => t.Value)];
        bool hasGdef = Read(face, Tags.Gdef, d => LayoutSanitizer.SanitizeGdef(d), out ReadOnlyMemory<byte> gdef, out long gdefOffset) && !GdefBlocklist.Holds(face);

        // A variable subset cuts GDEF's variation store to the rows the kept device tables name, so GDEF goes last.
        StoreCut? devices = keep && hasGdef ? GdefWriter.Store(gdef, gdefOffset, options.Pins) : null;
        foreach ((FontTag tag, bool gpos) in (ReadOnlySpan<(FontTag, bool)>)[(Tags.Gsub, false), (Tags.Gpos, true)])
        {
            if (Read(face, tag, d => LayoutSanitizer.SanitizeLayout(d, gpos), out ReadOnlyMemory<byte> data, out long offset))
            {
                tables[tag.Value] = LayoutTableWriter.Write(data, gpos, glyphs, filter, bake, options.ExtensionLookups, devices)
                    ?? throw FontErrors.Corrupt(offset, $"The {tag} table is too large to write.");
            }
        }

        // MATH, cut down and renumbered too; one the face cannot read is left out, as the face has no math data either.
        if (face.Math is not null && face.TryGetTable(Tags.Math, out ReadOnlyMemory<byte> math))
        {
            tables[Tags.Math.Value] = MathSubsetter.Write(math, glyphs, bake, devices) ?? throw FontErrors.Corrupt(face.TableOffset(Tags.Math), "The MATH table is too large to write.");
        }

        if (hasGdef)
        {
            tables[Tags.Gdef.Value] = GdefWriter.Write(gdef, glyphs, bake, devices) ?? throw FontErrors.Corrupt(gdefOffset, "The GDEF table is too large to write.");
        }
    }

    private delegate bool Sanitizer(ReadOnlySpan<byte> data);

    /// <summary>The face's table when it has one; a table the shaper would leave out as damaged throws.</summary>
    private static bool Read(Typeface face, FontTag tag, Sanitizer sound, out ReadOnlyMemory<byte> data, out long offset)
    {
        offset = 0;
        if (!face.TryGetTable(tag, out data))
        {
            return false;
        }

        face.GetTableSpan(tag, out int at);
        offset = at;
        if (!sound(data.Span))
        {
            throw FontErrors.Corrupt(offset, $"The {tag} table is damaged, so the subset cannot keep it.");
        }

        // A major version other than 1 passes the checks because the shaper reads the table as empty; the subset leaves it out.
        return U16(data.Span, 0) == 1;
    }
}

/// <summary>Writes a GSUB or GPOS table cut down to the kept glyphs.</summary>
internal sealed class LayoutTableWriter
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly bool _gpos;
    private readonly GlyphRemap _glyphs;
    private readonly HashSet<int> _covered = [];
    private readonly LayoutTable _table;
    private readonly SortedSet<int> _features;
    private readonly Dictionary<int, int> _featureMap = [];

    // The features the feature list writes, by old index: one of each set of features merged by MergeFeatures, else all.
    private List<int>? _written;
    private readonly Dictionary<int, int> _lookupMap = [];
    private readonly VariationBake? _bake;
    private readonly int _variations = -1;
    private readonly StoreCut? _devices;

    // Whether a variable subset's PairPos format 2 subtables may merge, and whether a build merged any.
    private bool _mergeVariable = true;
    private bool _mergedVariable;

    private static readonly uint s_dflt = new FontTag("dflt").Value;

    private LayoutTableWriter(ReadOnlyMemory<byte> data, bool gpos, GlyphRemap glyphs, IReadOnlySet<uint> filter, VariationBake? bake, StoreCut? devices)
    {
        _data = data;
        _devices = devices;
        _gpos = gpos;
        _glyphs = glyphs;
        _bake = bake;
        _table = new LayoutTable(data, gpos);

        // A static subset of a variable face takes the feature variations that hold at its position into its features.
        // With pinned axes, the first record that always holds there does, and the ones after it never apply.
        _variations = bake is null ? -1 : bake.Pins is { } pins ? AlwaysHolds(pins) : _table.FindFeatureVariations(bake.Coords);
        _features = GsubClosure.CollectFeatures(_table, filter);
        foreach (int feature in _features)
        {
            _featureMap[feature] = _featureMap.Count;
        }
    }

    private ReadOnlySpan<byte> D => _data.Span;

    // A static subset's bake: its deltas go into the values, and the feature variations into the features.
    private bool Static => _bake is { Partial: false };

    private AxisPins? Pins => _bake?.Pins;

    /// <summary>The table, or null when it cannot be packed with every offset in range.</summary>
    public static byte[]? Write(ReadOnlyMemory<byte> data, bool gpos, GlyphRemap glyphs, IReadOnlySet<uint> filter, VariationBake? bake = null, bool extension = false, StoreCut? devices = null, StrongBox<long>? compared = null)
    {
        var writer = new LayoutTableWriter(data, gpos, glyphs, filter, bake, devices);
        writer.KeepLookups();
        writer.PruneFeatures();
        writer.MergeFeatures(compared);

        // As hb-repacker: first plainly (and where variable PairPos subtables were merged, then without that); then with every
        // lookup an extension lookup, each subtable packed on its own.
        var indexes = new List<int>();
        byte[]? table = extension ? null : OtGraph.Pack(writer.Build(extension: false), breadthFirst: true, indexes);
        if (table is null && !extension && writer._mergedVariable)
        {
            writer._mergeVariable = false;
            table = OtGraph.Pack(writer.Build(extension: false), breadthFirst: true, indexes);
        }

        table ??= OtGraph.Pack(writer.Build(extension: true), breadthFirst: true, indexes)
            ?? OtGraph.Pack(writer.Build(extension: true), breadthFirst: false, indexes);
        if (table is not null)
        {
            devices?.Patch(table, indexes);
        }

        return table;
    }

    /// <summary>
    /// The lookups the subset keeps: those of the kept features and their feature variations, and those the contextual rules
    /// that can still match call, less any left with no subtable that applies to a kept glyph.
    /// </summary>
    private void KeepLookups()
    {
        SortedSet<int> roots = [];
        HashSet<int> restored = RestoredFeatures();
        foreach (int feature in _features)
        {
            roots.UnionWith(_table.GetFeatureLookups(feature, _variations));
            if (restored.Contains(feature))
            {
                roots.UnionWith(_table.GetFeatureLookups(feature, -1));
            }
        }

        if (!Static)
        {
            _table.CollectFeatureVariationLookups(_features, roots);
        }

        var seen = new HashSet<int>(roots);
        var pending = new Queue<int>(roots);
        var kept = new SortedSet<int>();
        var probe = new SubtableWriter(_data, new OtGraph(), _glyphs, index =>
        {
            if (seen.Add(index))
            {
                pending.Enqueue(index);
            }

            return index;
        }, _gpos, _bake);
        while (pending.Count > 0)
        {
            int index = pending.Dequeue();
            if (_table.GetLookup(index) is not LayoutLookup lookup)
            {
                continue;
            }

            bool any = false;
            for (int i = 0; i < lookup.Subtables.Length; i++)
            {
                any |= probe.Write(lookup.SubtableTypes[i], lookup.Subtables[i]) is not null;
            }

            if (any)
            {
                kept.Add(index);
            }
        }

        foreach (int index in kept)
        {
            _lookupMap[index] = _lookupMap.Count;
        }
    }

    private static readonly HashSet<int> s_noFeatures = [];

    /// <summary>
    /// The features whose own lookups the records before a folded one still need: those the folded record substitutes, which the
    /// records before it restore (see <see cref="Substitution"/>).
    /// </summary>
    private HashSet<int> RestoredFeatures()
    {
        if (Pins is null || _variations <= 0)
        {
            return s_noFeatures;
        }

        ReadOnlySpan<byte> d = D;
        int fv = Off32(d, 0, 10);
        return [.. SubstitutedFeatures(Off32(d, fv, fv + 8 + (_variations * 8) + 4))];
    }

    /// <summary>
    /// Features a shaper asks for by presence, so they stay with no lookups left: the fraction, mirroring, vertical, kerning and
    /// mark checks of the shape plan, the Arabic joining forms (whose absence switches on the fallback shaping), 'rclt' and
    /// 'stch', and 'pref' as hb-subset keeps it.
    /// </summary>
    private static readonly HashSet<uint> s_presenceFeatures =
    [
        .. new[] { "frac", "numr", "dnom", "rtlm", "vert", "kern", "vkrn", "mark", "isol", "fina", "fin2", "fin3", "medi", "med2", "init", "rlig", "rclt", "stch", "pref" }
            .Select(t => new FontTag(t).Value),
    ];

    /// <summary>
    /// Leaves out the features with no kept lookup, as hb-subset's prune_features: not one with parameters ('size', stylistic
    /// sets, character variants), one whose feature variation substitutes keep a lookup, or one a shaper checks is there.
    /// </summary>
    private void PruneFeatures()
    {
        ReadOnlySpan<byte> d = D;
        int list = Off16(d, 0, 6);
        List<int> empty = [];
        HashSet<int> restored = RestoredFeatures();
        foreach (int index in _features)
        {
            uint tag = _table.GetFeatureTag(index);
            if (s_presenceFeatures.Contains(tag) || _table.GetFeatureLookups(index, _variations).Any(l => _lookupMap.ContainsKey(l))
                || (restored.Contains(index) && _table.GetFeatureLookups(index, -1).Any(_lookupMap.ContainsKey)))
            {
                continue;
            }

            int feature = Off16(d, list, list + 2 + (index * 6) + 4);
            if (_variations >= 0 && _table.FindFeatureSubstitute(_variations, index) is int substitute and not 0)
            {
                feature = substitute;
            }

            if (ParamsAt(feature, tag) != 0)
            {
                continue;
            }

            if (!Static)
            {
                SortedSet<int> alternates = [];
                _table.CollectFeatureVariationLookups(new HashSet<int> { index }, alternates);
                if (alternates.Any(_lookupMap.ContainsKey))
                {
                    continue;
                }
            }

            empty.Add(index);
        }

        if (empty.Count == 0)
        {
            return;
        }

        _features.ExceptWith(empty);
        _featureMap.Clear();
        foreach (int feature in _features)
        {
            _featureMap[feature] = _featureMap.Count;
        }
    }

    /// <summary>
    /// Merges the features that are the same after the cut (the same tag, the same kept lookups and no parameters), as fontTools'
    /// subsetter does: fonts often give each language system its own copy of a feature, which keeps every language system
    /// apart. A shaper finds a feature by its tag in the language system, so the merged ones select the same lookups. Not when
    /// feature variations are written, whose substitutions name features by index.
    /// </summary>
    private void MergeFeatures(StrongBox<long>? compared)
    {
        ReadOnlySpan<byte> d = D;
        int featureVariations = U16(d, 2) >= 1 ? Off32(d, 0, 10) : 0;
        if (!Static && featureVariations != 0)
        {
            return;
        }

        // Compared in place, so nothing is allocated unless two features are alike.
        int list = Off16(d, 0, 6);
        bool any = false;
        long steps = 0;
        HashSet<int>? groups = null;
        foreach (int index in _features)
        {
            if (Representative(list, index, ref steps, ref groups) != index)
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            Count(compared, steps, groups);
            return;
        }

        var written = new List<int>(_features.Count);
        var now = new Dictionary<int, int>(_features.Count);
        foreach (int index in _features)
        {
            int same = Representative(list, index, ref steps, ref groups);
            if (same == index)
            {
                now[index] = written.Count;
                written.Add(index);
            }

            _featureMap[index] = now[same];
        }

        _written = written;
        Count(compared, steps, groups);
    }

    // For tests: the steps the search for alike features took.
    private static void Count(StrongBox<long>? compared, long steps, HashSet<int>? groups)
    {
        if (compared is not null)
        {
            compared.Value = steps + (groups?.Comparer is AlikeFeatures alike ? alike.Steps : 0);
        }
    }

    // The first feature written alike to the one at index (itself when none is): the same tag, no parameters and the same kept
    // lookups in order. A feature with parameters is alike none, so none is searched for. The others are compared with those
    // before them, which allocates nothing; a long search, beyond that of any real font, groups them all by a hash once.
    private int Representative(int list, int index, ref long steps, ref HashSet<int>? groups)
    {
        if (HasParameters(list, index))
        {
            return index;
        }

        if (groups is null && steps <= MaxSearchSteps)
        {
            foreach (int other in _features)
            {
                if (other == index)
                {
                    return index;
                }

                if (Alike(list, other, index, ref steps))
                {
                    return other;
                }

                if (steps > MaxSearchSteps)
                {
                    break;
                }
            }
        }

        groups ??= GroupByContent(list);
        return groups.TryGetValue(index, out int first) ? first : index;
    }

    // One of each set of alike features without parameters: the first, as they are added in order.
    private HashSet<int> GroupByContent(int list)
    {
        var groups = new HashSet<int>(new AlikeFeatures(this, list));
        foreach (int index in _features)
        {
            if (!HasParameters(list, index))
            {
                groups.Add(index);
            }
        }

        return groups;
    }

    private bool HasParameters(int list, int index)
    {
        int feature = FeatureAt(list, index);
        return ParamsAt(feature, _table.GetFeatureTag(index)) != 0;
    }

    // A hash of what Alike compares: the tag and the lookups the feature is written with.
    private int ContentHash(int list, int index, ref long steps)
    {
        int feature = FeatureAt(list, index);
        int count = feature == 0 ? 0 : U16(D, feature + 2);
        steps += count;
        HashCode hash = default;
        hash.Add(_table.GetFeatureTag(index));
        for (int i = 0; i < count; i++)
        {
            int now = MapLookup(U16(D, feature + 4 + (i * 2)));
            if (now >= 0)
            {
                hash.Add(now);
            }
        }

        return hash.ToHashCode();
    }

    private bool Alike(int list, int a, int b, ref long steps)
    {
        steps++;
        if (_table.GetFeatureTag(a) != _table.GetFeatureTag(b))
        {
            return false;
        }

        // b has no parameters: the callers look.
        if (HasParameters(list, a))
        {
            return false;
        }

        ReadOnlySpan<byte> d = D;
        int fa = FeatureAt(list, a), fb = FeatureAt(list, b);

        // The lookups each is written with: those the subset drops are left out.
        int ca = fa == 0 ? 0 : U16(d, fa + 2), cb = fb == 0 ? 0 : U16(d, fb + 2);
        steps += ca + cb;
        int i = 0, j = 0;
        while (true)
        {
            int la = -1, lb = -1;
            while (i < ca && (la = MapLookup(U16(d, fa + 4 + (i++ * 2)))) < 0)
            {
            }

            while (j < cb && (lb = MapLookup(U16(d, fb + 4 + (j++ * 2)))) < 0)
            {
            }

            if (la != lb)
            {
                return false;
            }

            if (la < 0)
            {
                return true;
            }
        }
    }

    // The features compared and lookups read in the search for alike features, before it groups them by hash instead.
    private const long MaxSearchSteps = 1 << 20;

    private sealed class AlikeFeatures(LayoutTableWriter writer, int list) : IEqualityComparer<int>
    {
        public long Steps;

        public bool Equals(int x, int y) => writer.Alike(list, x, y, ref Steps);

        public int GetHashCode(int index) => writer.ContentHash(list, index, ref Steps);
    }

    private int FeatureAt(int list, int index)
    {
        int feature = Off16(D, list, list + 2 + (index * 6) + 4);
        return _variations >= 0 && _table.FindFeatureSubstitute(_variations, index) is int substitute and not 0 ? substitute : feature;
    }

    private int MapLookup(int old) => _lookupMap.TryGetValue(old, out int now) ? now : -1;

    /// <summary>
    /// How many PairPos format 2 subtables from <paramref name="i"/> write as one in a variable face's static instance or
    /// variable subset, where the font split them for the offsets of its full glyph set's matrix and device tables: 1 when the
    /// one at i is written alone (always for a face without axes). A static instance's merged matrix
    /// stays within 32 KB; where the device tables stay, the matrix and at most what it places after it (coverage, classes and
    /// devices, counted as though none were shared) stay within the 16-bit offsets that reach them.
    /// </summary>
    private int PairPos2Run(SubtableWriter subtables, LayoutLookup lookup, int i)
    {
        const int MaxMatrix = 0x8000;
        const int MaxSubtable = 0xFFFF;
        if (!_gpos || lookup.SubtableTypes[i] != 2 || (!Static && (_devices is null || !_mergeVariable)))
        {
            return 1;
        }

        HashSet<int> covered = _covered;
        covered.Clear();
        int first = lookup.Subtables[i];
        int rows = 0, children = 0, n = 1;
        while (i + n < lookup.Subtables.Length && lookup.SubtableTypes[i + n] == 2)
        {
            int next = lookup.Subtables[i + n];
            if (rows == 0)
            {
                rows = subtables.PairPos2Rows(first);
                children = Static ? 0 : subtables.PairPos2Children(first);
            }

            int more = subtables.PairPos2Rows(next);
            int moreChildren = Static ? 0 : subtables.PairPos2Children(next);
            int matrix = subtables.PairPos2MatrixSize(first, rows + more);
            bool fits = Static ? matrix <= MaxMatrix : 16L + matrix + children + moreChildren <= MaxSubtable;
            if (!fits || !subtables.CanMergePairPos2(first, next, covered))
            {
                break;
            }

            rows += more;
            children += moreChildren;
            n++;
        }

        _mergedVariable |= n > 1 && !Static;
        return n;
    }

    private OtObject Build(bool extension)
    {
        var graph = new OtGraph { Devices = _devices };
        var subtables = new SubtableWriter(_data, graph, _glyphs, MapLookup, _gpos, _bake);
        int extensionType = _gpos ? 9 : 7;
        int group = 1;
        List<OtObject> lookups = [];
        foreach (int index in _lookupMap.Keys.Order())
        {
            LayoutLookup lookup = _table.GetLookup(index)!;
            List<(int Type, OtObject Subtable)> written = [];
            for (int i = 0; i < lookup.Subtables.Length; i++)
            {
                if (extension)
                {
                    graph.PushScope();
                }

                graph.Group = extension ? group++ : 1;
                int merged = extension ? 1 : PairPos2Run(subtables, lookup, i);
                if (merged > 1)
                {
                    if (subtables.PairPosFormat2Merged(lookup.Subtables[i..(i + merged)]) is { } subtable)
                    {
                        written.Add((2, subtable));
                    }

                    i += merged - 1;
                }
                else if (subtables.Write(lookup.SubtableTypes[i], lookup.Subtables[i]) is { } subtable)
                {
                    written.Add((lookup.SubtableTypes[i], subtable));
                }

                if (extension)
                {
                    graph.PopScope();
                }

                subtables.ForgetPairPos2(i + 1 < lookup.Subtables.Length ? lookup.Subtables[i + 1] : -1);
            }

            graph.Group = 0;

            // A lookup whose subtables differ in type (only possible through extension subtables) stays an extension lookup.
            bool asExtension = extension || written.Any(s => s.Type != lookup.Type);
            OtWriter w = OtGraph.Writer();
            w.U16(asExtension ? extensionType : lookup.Type);
            int flag = lookup.Props & 0xFFFF;
            w.U16(flag);
            w.U16(written.Count);
            foreach ((int type, OtObject subtable) in written)
            {
                if (asExtension)
                {
                    OtWriter e = OtGraph.Writer();
                    e.U16(1);
                    e.U16(type);
                    e.Offset32(subtable);
                    w.Offset16(graph.Add(e));
                }
                else
                {
                    w.Offset16(subtable);
                }
            }

            if ((flag & LookupFlag.UseMarkFilteringSet) != 0)
            {
                w.U16(lookup.Props >>> 16);
            }

            lookups.Add(graph.Add(w));
        }

        graph.Group = 0;
        OtWriter list = OtGraph.Writer();
        list.U16(lookups.Count);
        lookups.ForEach(list.Offset16);
        OtObject lookupList = graph.Add(list);

        ReadOnlySpan<byte> d = D;
        int scriptList = Off16(d, 0, 4);
        int featureList = Off16(d, 0, 6);
        int featureVariations = U16(d, 2) >= 1 ? Off32(d, 0, 10) : 0;
        OtObject? variations = !Static && featureVariations != 0 && U16(d, featureVariations) == 1 ? FeatureVariations(graph, featureVariations) : null;

        OtWriter header = OtGraph.Writer();
        header.U16(1);
        header.U16(variations is null ? 0 : 1);
        header.Offset16(ScriptList(graph, scriptList));
        header.Offset16(FeatureList(graph, featureList));
        header.Offset16(lookupList);
        if (variations is not null)
        {
            header.Offset32(variations);
        }

        return graph.Add(header);
    }

    /// <summary>
    /// Every script, each with the kept features its language systems list. A language system the same as its script's default
    /// after the cut is left out, as hb-subset's prune_langsys: the shaper falls back to the default one.
    /// </summary>
    private OtObject ScriptList(OtGraph graph, int list)
    {
        ReadOnlySpan<byte> d = D;
        int count = list == 0 ? 0 : U16(d, list);
        OtWriter w = OtGraph.Writer();
        w.U16(count);
        for (int i = 0; i < count; i++)
        {
            int record = list + 2 + (i * 6);
            int script = Off16(d, list, record + 4);
            OtObject? written = null;
            if (script != 0)
            {
                int defaultOffset = Off16(d, script, script);
                int[]? defaults = defaultOffset == 0 ? null : MapLangSys(defaultOffset);
                int languages = U16(d, script + 2);

                // A 'dflt' language record comes before the default language system when a language is missing, so none goes.
                bool prune = true;
                for (int j = 0; j < languages; j++)
                {
                    prune &= Tag(d, script + 4 + (j * 6)) != s_dflt;
                }

                List<(uint Tag, int[]? LangSys)> kept = [];
                for (int j = 0; j < languages; j++)
                {
                    int langRecord = script + 4 + (j * 6);
                    int langSys = Off16(d, script, langRecord + 4);
                    int[]? mapped = langSys == 0 ? null : MapLangSys(langSys);
                    if (!prune || !SameLangSys(mapped, defaults))
                    {
                        kept.Add((Tag(d, langRecord), mapped));
                    }
                }

                OtWriter sw = OtGraph.Writer();
                sw.Offset16(LangSys(graph, defaults));
                sw.U16(kept.Count);
                foreach ((uint tag, int[]? langSys) in kept)
                {
                    sw.U32(tag);
                    sw.Offset16(LangSys(graph, langSys));
                }

                written = graph.Add(sw);
            }

            w.U32(Tag(d, record));
            w.Offset16(written);
        }

        return graph.Add(w);
    }

    /// <summary>A language system's required feature (0xFFFF for none) and then its features, by their new indexes.</summary>
    private int[] MapLangSys(int langSys)
    {
        ReadOnlySpan<byte> d = D;
        int required = U16(d, langSys + 2);
        int count = U16(d, langSys + 4);
        List<int> mapped = [_featureMap.TryGetValue(required, out int requiredNow) ? requiredNow : 0xFFFF];
        for (int i = 0; i < count; i++)
        {
            // Merged features can meet in one language system: the first stays, as the shaper finds the first.
            if (_featureMap.TryGetValue(U16(d, langSys + 6 + (i * 2)), out int now) && (_written is null || mapped.IndexOf(now, 1) < 0))
            {
                mapped.Add(now);
            }
        }

        return [.. mapped];
    }

    /// <summary>Whether two language systems select the same features; a missing one selects none.</summary>
    private static bool SameLangSys(int[]? a, int[]? b)
    {
        ReadOnlySpan<int> none = [0xFFFF];
        return (a ?? none).SequenceEqual(b ?? none);
    }

    private static OtObject? LangSys(OtGraph graph, int[]? mapped)
    {
        if (mapped is null)
        {
            return null;
        }

        OtWriter w = OtGraph.Writer();
        w.U16(0);
        w.U16(mapped[0]);
        w.U16(mapped.Length - 1);
        for (int i = 1; i < mapped.Length; i++)
        {
            w.U16(mapped[i]);
        }

        return graph.Add(w);
    }

    /// <summary>The kept features, each with the kept lookups it lists.</summary>
    private OtObject FeatureList(OtGraph graph, int list)
    {
        ReadOnlySpan<byte> d = D;
        OtWriter w = OtGraph.Writer();
        List<int> written = _written ?? [.. _features];
        w.U16(written.Count);
        foreach (int index in written)
        {
            int record = list + 2 + (index * 6);
            uint tag = Tag(d, record);
            int feature = Off16(d, list, record + 4);
            if (_variations >= 0 && _table.FindFeatureSubstitute(_variations, index) is int substitute and not 0)
            {
                feature = substitute;
            }

            w.U32(tag);
            w.Offset16(Feature(graph, feature, tag));
        }

        return graph.Add(w);
    }

    private OtObject Feature(OtGraph graph, int feature, uint tag)
    {
        ReadOnlySpan<byte> d = D;
        int count = feature == 0 ? 0 : U16(d, feature + 2);
        List<int> lookups = [];
        for (int i = 0; i < count; i++)
        {
            int now = MapLookup(U16(d, feature + 4 + (i * 2)));
            if (now >= 0)
            {
                lookups.Add(now);
            }
        }

        OtWriter w = OtGraph.Writer();
        w.Offset16(FeatureParams(graph, ParamsAt(feature, tag), tag));
        w.U16(lookups.Count);
        lookups.ForEach(w.U16);
        return graph.Add(w);
    }

    /// <summary>The parameters of a 'size', stylistic set or character variant feature; other features have none.</summary>
    private OtObject? FeatureParams(OtGraph graph, int at, uint tag)
    {
        if (at == 0)
        {
            return null;
        }

        int size = ParamsSize(at, tag);
        return size == 0 ? null : LayoutCommon.Blob(graph, D, at, size);
    }

    /// <summary>
    /// Where a feature's parameters are, or 0 when it has none that are sound. A 'size' offset that reads only from the start of
    /// the feature list, as some fonts store it, is followed from there.
    /// </summary>
    private int ParamsAt(int feature, uint tag)
    {
        int offset = feature == 0 ? 0 : U16(D, feature);
        if (offset == 0)
        {
            return 0;
        }

        if (ParamsSize(feature + offset, tag) != 0)
        {
            return feature + offset;
        }

        int list = Off16(D, 0, 6);
        return tag == ShapeMapBuilder.Tag("size") && offset >= feature - list && ParamsSize(list + offset, tag) != 0 ? list + offset : 0;
    }

    /// <summary>The size of the parameters at <paramref name="at"/> of a feature, or 0 when the subset keeps none there.</summary>
    private int ParamsSize(int at, uint tag)
    {
        if (at == 0)
        {
            return 0;
        }

        string name = new FontTag(tag).ToString();
        int size = name switch
        {
            "size" => 10,
            _ when name.StartsWith("ss", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out int n) && n is >= 1 and <= 20 => 4,
            _ when name.StartsWith("cv", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out int n) && n is >= 1 and <= 99 =>
                at + 14 <= D.Length ? 14 + (3 * U16(D, at + 12)) : 0,
            _ => 0,
        };
        if (size == 0 || at + (long)size > D.Length)
        {
            return 0;
        }

        return name != "size" || SizeParamsSound(at) ? size : 0;
    }

    // The 'size' rules of the feature registry: a design size, alone or inside its range with a name for the range.
    private bool SizeParamsSound(int at)
    {
        int designSize = U16(D, at), subfamilyId = U16(D, at + 2), nameId = U16(D, at + 4), rangeStart = U16(D, at + 6), rangeEnd = U16(D, at + 8);
        if (designSize == 0)
        {
            return false;
        }

        return (subfamilyId == 0 && nameId == 0 && rangeStart == 0 && rangeEnd == 0) ||
            (designSize >= rangeStart && designSize <= rangeEnd && nameId >= 256 && nameId <= 32767);
    }

    /// <summary>
    /// The feature variations with each substitution's kept features and their kept lookups. Every record stays, as the first
    /// whose conditions hold wins, except one whose conditions can never hold. With pinned axes, a record whose condition on a
    /// pinned axis fails at its pin goes, the conditions that hold there go from the others, the axes left are renumbered, and the
    /// first record that always holds goes into the features themselves (<see cref="_variations"/>), with the records after it; a
    /// record before it then substitutes the face's own features for the ones it took over. Null when no record is left.
    /// </summary>
    private OtObject? FeatureVariations(OtGraph graph, int fv)
    {
        ReadOnlySpan<byte> d = D;
        uint count = U32(d, fv + 4);
        AxisPins? pins = Pins;
        List<int>? folded = pins is not null && _variations >= 0 ? SubstitutedFeatures(Off32(d, fv, fv + 8 + (_variations * 8) + 4)) : null;
        List<(OtObject? Conditions, OtObject? Substitution)> records = [];
        for (int i = 0; i < count && i < 65536; i++)
        {
            if (pins is not null && i == _variations)
            {
                break;
            }

            int record = fv + 8 + (i * 8);
            int set = Off32(d, fv, record);
            OtObject? conditions = null;
            if (pins is not null)
            {
                if (Conditions(fv, record, pins) is not List<int> left)
                {
                    continue;
                }

                OtWriter cw = OtGraph.Writer();
                cw.U16(left.Count);
                foreach (int condition in left)
                {
                    OtWriter c = OtGraph.Writer();
                    c.U16(1);
                    c.U16(pins.NewIndex[U16(d, condition + 2)]);
                    c.U16(U16(d, condition + 4));
                    c.U16(U16(d, condition + 6));
                    cw.Offset32(graph.Add(c));
                }

                conditions = graph.Add(cw);
            }
            else if (set != 0)
            {
                int n = U16(d, set);
                OtWriter cw = OtGraph.Writer();
                cw.U16(n);
                bool holds = true;
                for (int j = 0; j < n && holds; j++)
                {
                    int condition = Off32(d, set, set + 2 + (j * 4));
                    holds = condition != 0 && U16(d, condition) == 1;
                    cw.Offset32(holds ? LayoutCommon.Blob(graph, d, condition, 8) : null);
                }

                if (!holds)
                {
                    continue;
                }

                conditions = graph.Add(cw);
            }

            records.Add((conditions, Substitution(graph, Off32(d, fv, record + 4), folded)));
        }

        if (pins is not null && records.Count == 0)
        {
            return null;
        }

        OtWriter w = OtGraph.Writer();
        w.U16(1);
        w.U16(0);
        w.U32((uint)records.Count);
        foreach ((OtObject? conditions, OtObject? substitution) in records)
        {
            w.Offset32(conditions);
            w.Offset32(substitution);
        }

        return graph.Add(w);
    }

    /// <summary>
    /// A record's conditions with pinned axes: null when one on a pinned axis fails at its pin (or the subset cannot read one), and
    /// otherwise the ones on the axes left, none when it always holds. A condition on an axis past fvar's reads coordinate 0.
    /// </summary>
    private List<int>? Conditions(int fv, int record, AxisPins pins)
    {
        ReadOnlySpan<byte> d = D;
        int set = Off32(d, fv, record);
        List<int> left = [];
        int n = set == 0 ? 0 : U16(d, set);
        for (int j = 0; j < n; j++)
        {
            int condition = Off32(d, set, set + 2 + (j * 4));
            if (condition == 0 || U16(d, condition) != 1)
            {
                return null;
            }

            int axis = U16(d, condition + 2);
            if (axis < pins.AxisCount && !pins.Pinned[axis])
            {
                left.Add(condition);
                continue;
            }

            int pin = axis < pins.AxisCount ? pins.Pin(axis) : 0;
            if (pin < S16(d, condition + 4) || pin > S16(d, condition + 6))
            {
                return null;
            }
        }

        return left;
    }

    /// <summary>The first feature variation record that always holds at the pins, or -1.</summary>
    private int AlwaysHolds(AxisPins pins)
    {
        ReadOnlySpan<byte> d = D;
        int fv = U16(d, 2) >= 1 ? Off32(d, 0, 10) : 0;
        if (fv == 0 || U16(d, fv) != 1)
        {
            return -1;
        }

        uint count = U32(d, fv + 4);
        for (int i = 0; i < count && i < 65536; i++)
        {
            if (Conditions(fv, fv + 8 + (i * 8), pins) is { Count: 0 })
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The features a feature table substitution replaces, by their old indexes.</summary>
    private List<int> SubstitutedFeatures(int table)
    {
        ReadOnlySpan<byte> d = D;
        List<int> features = [];
        if (table == 0 || U16(d, table) != 1)
        {
            return features;
        }

        int count = U16(d, table + 4);
        for (int i = 0; i < count; i++)
        {
            features.Add(U16(d, table + 6 + (i * 6)));
        }

        return features;
    }

    /// <summary>
    /// A feature table substitution with its kept features; and the face's own feature for each of <paramref name="restore"/> it
    /// does not substitute, as those features take a folded record's lookups now.
    /// </summary>
    private OtObject? Substitution(OtGraph graph, int table, List<int>? restore)
    {
        ReadOnlySpan<byte> d = D;
        bool valid = table != 0 && U16(d, table) == 1;
        if (!valid && (restore is null || restore.Count == 0))
        {
            return null;
        }

        int count = valid ? U16(d, table + 4) : 0;
        List<(int Feature, OtObject Alternate)> kept = [];
        HashSet<int>? substituted = restore is { Count: > 0 } ? [] : null;
        for (int i = 0; i < count; i++)
        {
            int record = table + 6 + (i * 6);
            int old = U16(d, record);
            substituted?.Add(old);
            if (_featureMap.TryGetValue(old, out int now))
            {
                kept.Add((now, Feature(graph, Off32(d, table, record + 2), _table.GetFeatureTag(old))));
            }
        }

        int list = Off16(d, 0, 6);
        if (restore is not null)
        {
            foreach (int old in restore)
            {
                if (!substituted!.Contains(old) && _featureMap.TryGetValue(old, out int now))
                {
                    kept.Add((now, Feature(graph, Off16(d, list, list + 2 + (old * 6) + 4), _table.GetFeatureTag(old))));
                }
            }
        }

        if (restore is { Count: > 0 })
        {
            kept.Sort((a, b) => a.Feature.CompareTo(b.Feature));
        }

        OtWriter w = OtGraph.Writer();
        w.U16(1);
        w.U16(0);
        w.U16(kept.Count);
        foreach ((int feature, OtObject alternate) in kept)
        {
            w.U16(feature);
            w.Offset32(alternate);
        }

        return graph.Add(w);
    }
}

/// <summary>Writes a GDEF table cut down to the kept glyphs: glyph and mark attachment classes, attach points, ligature carets and mark glyph sets.</summary>
internal static class GdefWriter
{
    /// <summary>GDEF's variation store (GDEF 1.3) to cut, or null when it has none.</summary>
    public static StoreCut? Store(ReadOnlyMemory<byte> data, long fileOffset, AxisPins? pins = null)
    {
        ReadOnlySpan<byte> d = data.Span;
        int store = U16(d, 2) >= 3 ? Off32(d, 0, 14) : 0;
        return store == 0 ? null : StoreCut.Read(data, store, fileOffset, pins, regroup: true);
    }

    /// <summary>
    /// The table; with <paramref name="devices"/>, its variation store is that cut store, written after every table whose device
    /// tables add rows to it.
    /// </summary>
    public static byte[]? Write(ReadOnlyMemory<byte> data, GlyphRemap glyphs, VariationBake? bake = null, StoreCut? devices = null)
    {
        ReadOnlySpan<byte> d = data.Span;
        var graph = new OtGraph { Devices = devices };
        int minor = U16(d, 2);
        int glyphClassDef = Off16(d, 0, 4);
        int attachList = Off16(d, 0, 6);
        int ligCaretList = Off16(d, 0, 8);
        int markAttachClassDef = Off16(d, 0, 10);
        int markGlyphSets = minor >= 2 ? Off16(d, 0, 12) : 0;
        int varStore = minor >= 3 ? Off32(d, 0, 14) : 0;

        // A static subset of a variable face has its deltas baked in, so no variation store.
        if (bake is { Partial: false })
        {
            minor = Math.Min(minor, 2);
        }

        OtObject? glyphClasses = glyphClassDef == 0 ? null : LayoutCommon.WriteClassDef(graph, d, glyphClassDef, glyphs, null);
        OtObject? attachments = AttachList(graph, d, attachList, glyphs);
        OtObject? carets = LigCaretList(graph, d, ligCaretList, glyphs, bake);
        OtObject? markClasses = markAttachClassDef == 0 ? null : LayoutCommon.WriteClassDef(graph, d, markAttachClassDef, glyphs, null);

        // A cut store no kept device table names is left out.
        if (devices is { IsEmpty: true })
        {
            minor = Math.Min(minor, 2);
        }

        OtWriter w = OtGraph.Writer();
        w.U16(1);
        w.U16(Math.Min(minor, 3));
        w.Offset16(glyphClasses);
        w.Offset16(attachments);
        w.Offset16(carets);
        w.Offset16(markClasses);
        if (minor >= 2)
        {
            w.Offset16(MarkGlyphSets(graph, d, markGlyphSets, glyphs));
        }

        if (minor >= 3)
        {
            w.Offset32(devices is null ? VariationStore(graph, d, varStore) : StoreBlob(graph, devices.Write()));
        }

        OtObject root = graph.Add(w);
        var indexes = new List<int>();
        byte[]? table = OtGraph.Pack(root, breadthFirst: true, indexes) ?? OtGraph.Pack(root, breadthFirst: false, indexes);
        if (table is not null)
        {
            devices?.Patch(table, indexes);
        }

        return table;
    }

    private static OtObject? AttachList(OtGraph graph, ReadOnlySpan<byte> d, int list, GlyphRemap glyphs)
    {
        if (list == 0)
        {
            return null;
        }

        int count = U16(d, list + 2);
        List<int> covered = [];
        List<OtObject> points = [];
        foreach ((int old, int index) in LayoutCommon.Covered(d, Off16(d, list, list), glyphs))
        {
            int point = index < count ? Off16(d, list, list + 4 + (index * 2)) : 0;
            if (point != 0)
            {
                covered.Add(glyphs.Map(old));
                points.Add(LayoutCommon.Blob(graph, d, point, 2 + (2 * U16(d, point)))!);
            }
        }

        return covered.Count == 0 ? null : CoveredOffsets(graph, covered, points);
    }

    private static OtObject? LigCaretList(OtGraph graph, ReadOnlySpan<byte> d, int list, GlyphRemap glyphs, VariationBake? bake)
    {
        if (list == 0)
        {
            return null;
        }

        int count = U16(d, list + 2);
        List<int> covered = [];
        List<OtObject> ligatures = [];
        foreach ((int old, int index) in LayoutCommon.Covered(d, Off16(d, list, list), glyphs))
        {
            int ligGlyph = index < count ? Off16(d, list, list + 4 + (index * 2)) : 0;
            if (ligGlyph == 0)
            {
                continue;
            }

            int carets = U16(d, ligGlyph);
            OtWriter lw = OtGraph.Writer();
            lw.U16(carets);
            for (int i = 0; i < carets; i++)
            {
                int caret = Off16(d, ligGlyph, ligGlyph + 2 + (i * 2));
                OtObject? written = null;
                if (caret != 0 && U16(d, caret) == 3 && bake is { Partial: false })
                {
                    OtWriter cw = OtGraph.Writer();
                    cw.U16(1);
                    cw.U16(U16(d, caret + 2) + bake.Delta(d, Off16(d, caret, caret + 4)));
                    written = graph.Add(cw);
                }
                else if (caret != 0 && U16(d, caret) == 3)
                {
                    OtWriter cw = OtGraph.Writer();
                    cw.U16(3);
                    cw.U16(U16(d, caret + 2) + (bake?.Fold(d, Off16(d, caret, caret + 4)) ?? 0));
                    cw.Offset16(LayoutCommon.Device(graph, d, Off16(d, caret, caret + 4)));
                    written = graph.Add(cw);
                }
                else if (caret != 0)
                {
                    written = LayoutCommon.Blob(graph, d, caret, 4);
                }

                lw.Offset16(written);
            }

            covered.Add(glyphs.Map(old));
            ligatures.Add(graph.Add(lw));
        }

        return covered.Count == 0 ? null : CoveredOffsets(graph, covered, ligatures);
    }

    /// <summary>Every mark glyph set (lookups name them by index), each cut to the kept glyphs.</summary>
    private static OtObject? MarkGlyphSets(OtGraph graph, ReadOnlySpan<byte> d, int sets, GlyphRemap glyphs)
    {
        if (sets == 0 || U16(d, sets) != 1)
        {
            return null;
        }

        int count = U16(d, sets + 2);
        OtWriter w = OtGraph.Writer();
        w.U16(1);
        w.U16(count);
        for (int i = 0; i < count; i++)
        {
            int coverage = Off32(d, sets, sets + 4 + (i * 4));
            w.Offset32(coverage == 0 ? null : LayoutCommon.WriteCoverage(graph, [.. LayoutCommon.Covered(d, coverage, glyphs).Select(c => glyphs.Map(c.Old))]));
        }

        return graph.Add(w);
    }

    /// <summary>The item variation store, copied: it holds no glyph ids, and GPOS device tables name its entries.</summary>
    private static OtObject StoreBlob(OtGraph graph, byte[] store)
    {
        OtWriter w = OtGraph.Writer();
        w.Bytes(store);
        return graph.Add(w);
    }

    private static OtObject? VariationStore(OtGraph graph, ReadOnlySpan<byte> d, int store)
    {
        if (store == 0)
        {
            return null;
        }

        int regions = Off32(d, store, store + 2);
        int count = U16(d, store + 6);
        OtWriter w = OtGraph.Writer();
        w.U16(U16(d, store));
        w.Offset32(regions == 0 ? null : LayoutCommon.Blob(graph, d, regions, 4 + (U16(d, regions) * U16(d, regions + 2) * 6)));
        w.U16(count);
        for (int i = 0; i < count; i++)
        {
            int data = Off32(d, store, store + 8 + (i * 4));
            OtObject? written = null;
            if (data != 0)
            {
                int items = U16(d, data);
                int wordDeltaCount = U16(d, data + 2);
                int regionIndexes = U16(d, data + 4);
                int words = wordDeltaCount & 0x7FFF;
                bool longWords = (wordDeltaCount & 0x8000) != 0;
                int rowSize = longWords ? (4 * words) + (2 * (regionIndexes - words)) : (2 * words) + (regionIndexes - words);
                written = LayoutCommon.Blob(graph, d, data, 6 + (2 * regionIndexes) + (items * Math.Max(rowSize, 0)));
            }

            w.Offset32(written);
        }

        return graph.Add(w);
    }

    private static OtObject CoveredOffsets(OtGraph graph, List<int> covered, List<OtObject> targets)
    {
        OtWriter w = OtGraph.Writer();
        w.Offset16(LayoutCommon.WriteCoverage(graph, covered));
        w.U16(targets.Count);
        targets.ForEach(w.Offset16);
        return graph.Add(w);
    }
}
