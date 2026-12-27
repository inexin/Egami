using Egami.Fonts.Subsetting;

namespace Egami.Fonts.TeX;

// The TFM ligature and kern program as OpenType layout. TeX's =: ligatures become a GSUB ligature lookup holding every
// sequence that reduces to one character; the other ligature operations, which keep one or both of their characters, become
// chaining contexts; kerns become GPOS pairs. A ligature whose character TeX would kern differently before (TeX kerns before
// it ligates, by the first part) gets a glyph of its own.
internal sealed partial class TexTypefaceBuilder
{
    private const int MaxLigatureLength = 8;
    private const int MaxLigatures = 4096;
    private const int MaxContexts = 512;

    // Context lookups one after another, for a ligature that goes on from what another made.
    private const int MaxPasses = 8;

    // Bytes of subtables past which they are split and go behind 32-bit extension offsets.
    private const int SubtableBytes = 30000;

    // What one first character's ligatures may take: they cannot be split over subtables, whose offsets reach 64 KB.
    private const int MaxSetBytes = 60000;

    private readonly Dictionary<int, TexLigKernRule>[] _rules = new Dictionary<int, TexLigKernRule>[256];
    private readonly Dictionary<(int Code, int First), int> _variants = [];

    private void AddLayout(SortedDictionary<uint, byte[]> tables)
    {
        for (int code = 0; code < 256; code++)
        {
            _rules[code] = _codeGlyphs[code] != 0 ? _metrics.Rules(code) : [];
        }

        if (_metrics.HasLeftBoundaryProgram)
        {
            _limits |= TexTypefaceLimits.LeftBoundary;
        }

        if (_metrics.RightBoundaryCode is >= 0 and int boundary && _rules.Any(r => r.ContainsKey(boundary)))
        {
            _limits |= TexTypefaceLimits.RightBoundary;
        }

        List<(int[] Parts, int Glyph)> ligatures = Ligatures();
        List<(int Op, int Left, int Right, int Glyph)> contexts = Contexts();
        WriteSubstitutions(ligatures, contexts, tables);
        WriteKerns(tables);
    }

    private bool Has(int code) => code is >= 0 and < 256 && _codeGlyphs[code] != 0;

    // A ligature or a kern between two codes, or null.
    private TexLigKernRule? Rule(int left, int right) => left >= 0 && _rules[left].TryGetValue(right, out TexLigKernRule rule) ? rule : null;

    private bool Ligates(int left, int right) => Rule(left, right) is { IsKern: false };

    private int Kern(int left, int right) => Rule(left, right) is { IsKern: true } rule ? Units(rule.Kern) : 0;

    // The glyph a ligature leaves: the character's own, unless some character kerns before it unlike before its first part.
    private int Variant(int code, int first)
    {
        if (_variants.TryGetValue((code, first), out int glyph))
        {
            return glyph;
        }

        glyph = _codeGlyphs[code];
        for (int left = 0; left < 256; left++)
        {
            if (Has(left) && Kern(left, code) != Kern(left, first))
            {
                Glyph own = _glyphs[glyph];
                glyph = _glyphs.Count;
                _glyphs.Add(own with { Name = $"{own.Name}.l{first:X2}", RightCode = first });
                break;
            }
        }

        _variants.Add((code, first), glyph);
        return glyph;
    }

    // Every run of codes that =: ligatures turn into one character, TeX taking them two at a time from the left.
    private List<(int[] Parts, int Glyph)> Ligatures()
    {
        var found = new List<(int[] Codes, int Result)>();
        for (int left = 0; left < 256; left++)
        {
            foreach ((int right, TexLigKernRule rule) in _rules[left].OrderBy(r => r.Key))
            {
                if (rule.Op == 0 && Has(right) && Has(rule.Character))
                {
                    found.Add(([left, right], rule.Character));
                }
            }
        }

        var setBytes = new int[256];
        foreach ((int[] codes, _) in found)
        {
            setBytes[codes[0]] += 6 + (2 * codes.Length);
        }

        for (int i = 0; i < found.Count; i++)
        {
            (int[] codes, int result) = found[i];
            foreach ((int next, TexLigKernRule rule) in _rules[result].OrderBy(r => r.Key))
            {
                if (rule.Op == 0 && Has(next) && Has(rule.Character))
                {
                    int bytes = 8 + (2 * codes.Length);
                    if (codes.Length < MaxLigatureLength && found.Count < MaxLigatures && setBytes[codes[0]] + bytes <= MaxSetBytes)
                    {
                        setBytes[codes[0]] += bytes;
                        found.Add(([.. codes, next], rule.Character));
                    }
                    else
                    {
                        _limits |= TexTypefaceLimits.CursorLigatures;
                    }
                }
            }
        }

        var ligatures = new List<(int[] Parts, int Glyph)>(found.Count);
        foreach ((int[] codes, int result) in found)
        {
            ligatures.Add(([.. codes.Select(c => _codeGlyphs[c])], Variant(result, codes[0])));
        }

        return ligatures;
    }

    // The ligatures that keep a character (=:| |=: |=:| and their > forms), noting where OpenType reads them unlike TeX: TeX
    // goes on from its cursor, a lookup from the character after its match.
    private List<(int Op, int Left, int Right, int Glyph)> Contexts()
    {
        var contexts = new List<(int Op, int Left, int Right, int Glyph)>();
        for (int left = 0; left < 256; left++)
        {
            foreach ((int right, TexLigKernRule rule) in _rules[left].OrderBy(r => r.Key))
            {
                int made = rule.Character;
                if (rule.Op <= 0 || !Has(right) || !Has(made))
                {
                    continue;
                }

                if (contexts.Count == MaxContexts)
                {
                    _limits |= TexTypefaceLimits.CursorLigatures;
                    return contexts;
                }

                bool differs = rule.Op switch
                {
                    1 => Ligates(made, right),
                    5 => Rule(made, right) is not null,
                    2 => Ligates(left, made),
                    6 => Kern(left, made) != 0,
                    3 => Ligates(left, made) || Ligates(made, right),
                    7 => Kern(left, made) != 0 || Ligates(made, right),
                    11 => Rule(left, made) is not null || Rule(made, right) is not null,
                    _ => true,
                };
                // The ligature lookup runs first, so it takes the right character before this one can see it.
                if (differs || _rules[right].Values.Any(r => r.Op == 0))
                {
                    _limits |= TexTypefaceLimits.CursorLigatures;
                }

                contexts.Add((rule.Op, left, right, rule.Op is 1 or 5 ? Variant(made, left) : _codeGlyphs[made]));
            }
        }

        return contexts;
    }

    // The contexts by the pass they apply in: each after those that make a pair it acts on where TeX's cursor has not passed,
    // and after those that start a character earlier.
    private IEnumerable<IGrouping<int, (int Op, int Left, int Right, int Glyph)>> Passes(List<(int Op, int Left, int Right, int Glyph)> contexts)
    {
        var passes = new int[contexts.Count];
        for (int round = 1; round < MaxPasses; round++)
        {
            for (int k = 0; k < contexts.Count; k++)
            {
                (_, int left, int right, _) = contexts[k];
                for (int j = 0; j < contexts.Count; j++)
                {
                    (int op, int before, int after, _) = contexts[j];
                    int made = _rules[before][after].Character;
                    // The last: J takes away the character that K's pair starts with, and TeX reaches J's pair first.
                    bool feeds = (op is 2 or 6 && left == after) || (left == made && (op is 2 or 6 || (op is 1 or 3 or 7 && right == after))) ||
                        (op is 2 or 3 && left == before && right == made);
                    if (j != k && feeds)
                    {
                        passes[k] = Math.Max(passes[k], Math.Min(MaxPasses - 1, passes[j] + 1));
                    }
                }
            }
        }

        return Enumerable.Range(0, contexts.Count).GroupBy(i => passes[i], i => contexts[i]).OrderBy(g => g.Key);
    }

    // The glyphs that stand for a code on the left of a pair, or on the right.
    private List<int> Lefts(int code) => [.. Enumerable.Range(1, _glyphs.Count - 1).Where(g => _glyphs[g].Code == code)];

    private List<int> Rights(int code) => [.. Enumerable.Range(1, _glyphs.Count - 1).Where(g => _glyphs[g].RightCode == code)];

    private void WriteSubstitutions(List<(int[] Parts, int Glyph)> ligatures, List<(int Op, int Left, int Right, int Glyph)> contexts, SortedDictionary<uint, byte[]> tables)
    {
        if (ligatures.Count == 0 && contexts.Count == 0)
        {
            return;
        }

        var graph = new OtGraph();
        var lookups = new List<(int Type, List<OtObject> Subtables)>();
        var feature = new List<int>();
        if (ligatures.Count > 0)
        {
            var subtables = new List<OtObject>();
            var chunk = new List<(int First, List<(int[] Parts, int Glyph)> Ligatures)>();
            int size = 0;
            foreach (IGrouping<int, (int[] Parts, int Glyph)> set in ligatures.GroupBy(l => l.Parts[0]).OrderBy(s => s.Key))
            {
                // Longest first, as TeX goes on ligating while it can.
                List<(int[] Parts, int Glyph)> longest = [.. set.OrderByDescending(l => l.Parts.Length)];
                int bytes = 8 + longest.Sum(l => 6 + (2 * l.Parts.Length));
                if (size + bytes > SubtableBytes && chunk.Count > 0)
                {
                    subtables.Add(LigatureSubtable(graph, chunk));
                    chunk.Clear();
                    size = 0;
                }

                chunk.Add((set.Key, longest));
                size += bytes;
            }

            subtables.Add(LigatureSubtable(graph, chunk));
            feature.Add(lookups.Count);
            lookups.Add((4, subtables));
        }

        foreach (IGrouping<int, (int Op, int Left, int Right, int Glyph)> pass in Passes(contexts))
        {
            // The context lookup first, then one lookup per substitution it makes.
            var chains = new List<OtObject>();
            feature.Add(lookups.Count);
            lookups.Add((6, chains));
            // Those that replace the right character first: where two match, TeX reaches the pair that starts earlier first.
            foreach ((int op, int left, int right, int glyph) in pass.OrderBy(c => c.Op is 2 or 6 ? 0 : 1))
            {
                bool replacesRight = op is 2 or 6;
                List<int> input = replacesRight ? Rights(right) : Lefts(left);
                if (input.Count == 0)
                {
                    continue;
                }

                OtObject coverage = LayoutCommon.WriteCoverage(graph, input);
                lookups.Add(Substitution(graph, coverage, input, glyph, keeps: op is 3 or 7 or 11));
                OtWriter chain = OtGraph.Writer();
                chain.U16(3);
                chain.U16(replacesRight ? 1 : 0);
                if (replacesRight)
                {
                    chain.Offset16(LayoutCommon.WriteCoverage(graph, Lefts(left)));
                }

                chain.U16(1);
                chain.Offset16(coverage);
                chain.U16(replacesRight ? 0 : 1);
                if (!replacesRight)
                {
                    chain.Offset16(LayoutCommon.WriteCoverage(graph, Rights(right)));
                }

                chain.U16(1);
                chain.U16(0);
                chain.U16(lookups.Count - 1);
                chains.Add(graph.Add(chain));
            }
        }

        tables[Tag("GSUB")] = Layout(graph, "liga", feature, lookups, extension: 7);
    }

    // A single substitution of every input glyph by the character, or (keeping) a multiple one of itself and the character.
    private static (int Type, List<OtObject> Subtables) Substitution(OtGraph graph, OtObject coverage, List<int> input, int glyph, bool keeps)
    {
        OtWriter w = OtGraph.Writer();
        if (keeps)
        {
            var sequences = new List<OtObject>(input.Count);
            foreach (int g in input)
            {
                OtWriter sequence = OtGraph.Writer();
                sequence.U16(2);
                sequence.U16(g);
                sequence.U16(glyph);
                sequences.Add(graph.Add(sequence));
            }

            w.U16(1);
            w.Offset16(coverage);
            w.U16(sequences.Count);
            foreach (OtObject sequence in sequences)
            {
                w.Offset16(sequence);
            }

            return (2, [graph.Add(w)]);
        }

        w.U16(2);
        w.Offset16(coverage);
        w.U16(input.Count);
        for (int i = 0; i < input.Count; i++)
        {
            w.U16(glyph);
        }

        return (1, [graph.Add(w)]);
    }

    private static OtObject LigatureSubtable(OtGraph graph, List<(int First, List<(int[] Parts, int Glyph)> Ligatures)> sets)
    {
        var written = new List<OtObject>(sets.Count);
        foreach ((_, List<(int[] Parts, int Glyph)> ligatures) in sets)
        {
            OtWriter set = OtGraph.Writer();
            set.U16(ligatures.Count);
            foreach ((int[] parts, int glyph) in ligatures)
            {
                OtWriter ligature = OtGraph.Writer();
                ligature.U16(glyph);
                ligature.U16(parts.Length);
                foreach (int part in parts.AsSpan(1))
                {
                    ligature.U16(part);
                }

                set.Offset16(graph.Add(ligature));
            }

            written.Add(graph.Add(set));
        }

        OtWriter w = OtGraph.Writer();
        w.U16(1);
        w.Offset16(LayoutCommon.WriteCoverage(graph, [.. sets.Select(s => s.First)]));
        w.U16(written.Count);
        foreach (OtObject set in written)
        {
            w.Offset16(set);
        }

        return graph.Add(w);
    }

    // PairPos format 1 subtables with x advances only.
    private void WriteKerns(SortedDictionary<uint, byte[]> tables)
    {
        // Where the subtables do not pack together, each is packed on its own, reached by its wrapper's 32-bit offset.
        if ((KernTable(separate: false, out bool any) ?? (any ? KernTable(separate: true, out _) : null)) is byte[] table)
        {
            tables[Tag("GPOS")] = table;
        }
        else if (any)
        {
            throw new UnsupportedFormatException("The TeX font's kern program does not fit OpenType's offsets.");
        }
    }

    private byte[]? KernTable(bool separate, out bool any)
    {
        var graph = new OtGraph();
        int group = 0;
        var subtables = new List<OtObject>();
        var firsts = new List<int>();
        var sets = new List<OtObject>();
        int size = 0;
        for (int left = 1; left < _glyphs.Count; left++)
        {
            int code = _glyphs[left].Code;
            var pairs = new List<(int Right, int Value)>();
            for (int right = 1; right < _glyphs.Count; right++)
            {
                if (Kern(code, _glyphs[right].RightCode) is not 0 and int value)
                {
                    pairs.Add((right, Math.Clamp(value, short.MinValue, short.MaxValue)));
                }
            }

            if (pairs.Count == 0)
            {
                continue;
            }

            if (size + (4 * pairs.Count) > SubtableBytes && firsts.Count > 0)
            {
                Flush();
            }

            if (separate && firsts.Count == 0)
            {
                graph.PushScope();
                graph.Group = ++group;
            }

            OtWriter set = OtGraph.Writer();
            set.U16(pairs.Count);
            foreach ((int right, int value) in pairs)
            {
                set.U16(right);
                set.U16(value);
            }

            firsts.Add(left);
            sets.Add(graph.Add(set));
            size += 4 * pairs.Count;
        }

        if (firsts.Count > 0)
        {
            Flush();
        }

        any = subtables.Count > 0;
        return any ? TryLayout(graph, "kern", [0], [(2, subtables)], extension: 9) : null;

        void Flush()
        {
            OtWriter w = OtGraph.Writer();
            w.U16(1);
            w.Offset16(LayoutCommon.WriteCoverage(graph, firsts));
            w.U16(4);
            w.U16(0);
            w.U16(sets.Count);
            foreach (OtObject set in sets)
            {
                w.Offset16(set);
            }

            subtables.Add(graph.Add(w));
            if (separate)
            {
                graph.PopScope();
                graph.Group = 0;
            }

            firsts.Clear();
            sets.Clear();
            size = 0;
        }
    }

    // A GSUB or GPOS table: the DFLT and latn scripts with one feature over the lookups given.
    private static byte[] Layout(OtGraph graph, string tag, List<int> featureLookups, List<(int Type, List<OtObject> Subtables)> lookups, int extension) =>
        TryLayout(graph, tag, featureLookups, lookups, extension)
            ?? throw new UnsupportedFormatException($"The TeX font's {tag} program does not fit OpenType's offsets.");

    private static byte[]? TryLayout(OtGraph graph, string tag, List<int> featureLookups, List<(int Type, List<OtObject> Subtables)> lookups, int extension)
    {
        OtWriter language = OtGraph.Writer();
        language.U16(0);
        language.U16(0xFFFF);
        language.U16(1);
        language.U16(0);
        OtWriter script = OtGraph.Writer();
        script.Offset16(graph.Add(language));
        script.U16(0);
        OtObject defaultScript = graph.Add(script);
        OtWriter scripts = OtGraph.Writer();
        scripts.U16(2);
        foreach (string name in (ReadOnlySpan<string>)["DFLT", "latn"])
        {
            scripts.U32(Tag(name));
            scripts.Offset16(defaultScript);
        }

        OtWriter feature = OtGraph.Writer();
        feature.U16(0);
        feature.U16(featureLookups.Count);
        foreach (int lookup in featureLookups)
        {
            feature.U16(lookup);
        }

        OtWriter features = OtGraph.Writer();
        features.U16(1);
        features.U32(Tag(tag));
        features.Offset16(graph.Add(feature));

        OtWriter list = OtGraph.Writer();
        list.U16(lookups.Count);
        foreach ((int type, List<OtObject> subtables) in lookups)
        {
            bool far = subtables.Count > 1 && type != 6;
            OtWriter lookup = OtGraph.Writer();
            lookup.U16(far ? extension : type);
            lookup.U16(0);
            lookup.U16(subtables.Count);
            foreach (OtObject subtable in subtables)
            {
                if (far)
                {
                    OtWriter wrapper = OtGraph.Writer();
                    wrapper.U16(1);
                    wrapper.U16(type);
                    wrapper.Offset32(subtable);
                    lookup.Offset16(graph.Add(wrapper));
                }
                else
                {
                    lookup.Offset16(subtable);
                }
            }

            list.Offset16(graph.Add(lookup));
        }

        OtWriter header = OtGraph.Writer();
        header.U32(0x00010000);
        header.Offset16(graph.Add(scripts));
        header.Offset16(graph.Add(features));
        header.Offset16(graph.Add(list));
        OtObject root = graph.Add(header);
        return OtGraph.Pack(root, breadthFirst: true) ?? OtGraph.Pack(root, breadthFirst: false);
    }
}
