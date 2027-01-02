using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats.Jxl;

/// <summary>A Modular image being encoded: its channels after the transforms so far, meta channels first.</summary>
internal sealed class JxlEncodeImage(int bitDepth)
{
    internal List<JxlChannel> Channels { get; } = [];

    internal int Meta { get; set; }

    internal List<JxlTransform> Transforms { get; } = [];

    internal int BitDepth { get; } = bitDepth;

    /// <summary>Gets or sets the weighted predictor's parameters for this stream (the default set unless effort 8 and up picked another).</summary>
    internal JxlWpParams Wp { get; set; } = new();

    /// <summary>Gets the number of channels a stream codes: meta channels, then channels up to the first larger than a group.</summary>
    internal int CodedPrefix(int maxSize)
    {
        int n = 0;
        while (n < Channels.Count && (n < Meta || (Channels[n].Width <= maxSize && Channels[n].Height <= maxSize)))
        {
            n++;
        }

        return n;
    }
}

/// <summary>
/// The lossless Modular encoder (Annex H, inverted): global and per-group palettes and color transforms, an MA tree learned
/// from samples of every stream or a fixed one, and the residuals of each stream entropy coded with one set of distributions.
/// The choices at each effort follow libjxl 0.12.0's enc_modular.cc and enc_encoding.cc (see THIRD-PARTY-NOTICES).
/// </summary>
internal sealed class JxlModularEncoder
{
    private static readonly int[] PropertyOrder = [0, 1, 15, 9, 10, 11, 12, 13, 14, 2, 3, 4, 5, 6, 7, 8];

    private static readonly int[] FixedCutoffs =
        [-500, -392, -255, -191, -127, -95, -63, -47, -31, -23, -15, -11, -7, -4, -3, -1, 0, 1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255, 392, 500];

    private readonly int _effort;
    private readonly int _width;
    private readonly int _height;
    private readonly int _groupDim;
    private readonly int _groupsX;
    private readonly int _groups;
    private readonly int _lfGroups;
    private readonly JxlEncodeImage[] _streams;
    private readonly bool _color;
    private readonly ParallelOptions _parallel;
    private float[]? _lfDequant;
    private int _lastPass;
    private bool _chunk;

    // While a frame is coded, the weighted predictor's predictions and max errors of each (stream, channel) tree learning has
    // worked out, for coding to take instead of running the predictor again.
    private System.Collections.Concurrent.ConcurrentDictionary<(int Stream, int Channel), WpRows>? _wpRows;

    // Token lists the streams coded with trees of their own pass on, so the groups' threads reuse them.
    private readonly System.Collections.Concurrent.ConcurrentBag<List<JxlToken>> _tokenLists = [];

    // Tree learning's sample buffers and kept WP rows, handed back once used so the next stream's learning reuses them.
    private readonly Reuse<long> _longs = new();
    private readonly Reuse<int> _ints = new();

    // What opens the LF global section before the LF dequantization: a frame's patch dictionary.
    private JxlBitWriter? _lfGlobalStart;
    private bool _inPlace;

    private JxlModularEncoder(int effort, int width, int height, int groupShift, int streams, bool color, int parallelism)
    {
        _effort = effort;
        _parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism) };
        _width = width;
        _height = height;
        _groupDim = 128 << groupShift;
        _groupsX = Ceil(width, _groupDim);
        _groups = _groupsX * Ceil(height, _groupDim);
        int lfDim = _groupDim * 8;
        _lfGroups = Ceil(width, lfDim) * Ceil(height, lfDim);
        _streams = new JxlEncodeImage[streams];
        _color = color;
    }

    /// <summary>Gets the group size shift libjxl picks for a lossless frame (GetGroupSizeShift).</summary>
    internal static int GroupShift(int width, int height) => width <= 128 && height <= 128 ? 0 : width <= 256 && height <= 256 ? 1 : width <= 400 && height <= 400 ? 2 : 1;

    /// <summary>
    /// Encodes a frame's channels (one or three color channels, then the extra channels, all <paramref name="width"/> by
    /// <paramref name="height"/> integers of <paramref name="bitDepth"/> bits) and gives its sections in TOC order; a Modular XYB
    /// frame names its LF dequantization multipliers (times 128) in <paramref name="lfDequant"/>. With
    /// <paramref name="inPlace"/>, the frame's color transform may overwrite the channels' samples.
    /// </summary>
    internal static List<byte[]> Encode(List<JxlChannel> channels, int colorChannels, int bitDepth, int effort, int width, int height, int groupShift, int parallelism, float[]? lfDequant = null, JxlBitWriter? lfGlobalStart = null, bool inPlace = false)
    {
        int groupDim = 128 << groupShift;
        int groups = Ceil(width, groupDim) * Ceil(height, groupDim);
        int lfDim = groupDim * 8;
        int lfGroups = Ceil(width, lfDim) * Ceil(height, lfDim);
        int streams = 1 + (3 * lfGroups) + 17 + groups;
        JxlModularEncoder e = new(effort, width, height, groupShift, streams, colorChannels == 3, parallelism);
        e._lfDequant = lfDequant;
        e._lfGlobalStart = lfGlobalStart;
        e._inPlace = inPlace;
        return e.Run(channels, bitDepth);
    }

    /// <summary>
    /// Prepares the extra channels of a VarDCT frame (Phase 2.9.7), coded losslessly beside the VarDCT data: global palettes, the
    /// channels larger than a group split into the groups' streams (with local palettes), and the tree for them; gives every
    /// stream of the frame by id, the extra channels' alone filled. A channel with a distance above 0 (in
    /// <paramref name="distances"/>) makes them all go through libjxl's lossy Modular instead (squeezed and quantized). With
    /// several <paramref name="passes"/>, the channels go with the last. A <paramref name="chunk"/> of a larger frame takes
    /// no global palettes, puts every channel in the groups and learns no decision on the stream.
    /// </summary>
    internal static (JxlEncodeImage[] Streams, List<JxlTreeNode> Tree) PrepareExtraChannels(List<JxlChannel> channels, int[] bits, int imageBits, float[] distances, int effort, int width, int height, int parallelism, int passes = 1, bool chunk = false)
    {
        // The Modular image has the image header's bit depth, which a decoder takes for the palette's implicit colors.
        int bitDepth = imageBits;
        int groups = Ceil(width, 256) * Ceil(height, 256);
        int lfGroups = Ceil(width, 2048) * Ceil(height, 2048);
        JxlModularEncoder e = new(effort, width, height, 1, 1 + (3 * lfGroups) + 17 + (passes * groups), false, parallelism) { _lastPass = (passes - 1) * groups, _chunk = chunk };
        for (int i = 0; i < e._streams.Length; i++)
        {
            e._streams[i] = new JxlEncodeImage(bitDepth);
        }

        JxlEncodeImage gi = e._streams[0];
        gi.Channels.AddRange(channels);
        if (distances.Any(d => d > 0))
        {
            // enc_modular's extra channel quantizers: luma table, bit depth corrected.
            float[] quantizers = [.. distances.Select((d, i) => 0.25f * d * (((1 << bits[i]) - 1) / 255.0f))];
            return e.PrepareLossy(gi, (comp, shift) => (int)(quantizers[comp] * 0.35f * 1.1f * LumaTable[shift]), lfGroups, channel => bits[channel] > MaxSqueezedBits);
        }

        // A chunk of a larger frame (libjxl's streaming mode) has no global palettes, and every channel goes to the groups.
        if (!chunk)
        {
            e.TryPalettes(gi, effort >= 2 || bitDepth > 8 ? 95 : 0);
        }

        int prefix = chunk ? 0 : gi.CodedPrefix(e._groupDim);
        if (prefix < gi.Channels.Count)
        {
            Parallel.For(0, e._groups, e._parallel, g => e.PrepareGroup(gi, g, prefix));
            for (int lf = 0; lf < lfGroups; lf++)
            {
                e.PrepareLfGroup(gi, lf, prefix);
            }

            for (int c = prefix; c < gi.Channels.Count; c++)
            {
                gi.Channels[c].Data = [];
            }
        }

        return (e._streams, e.BuildTree());
    }

    private static int Ceil(int a, int b) => (a + b - 1) / b;

    // enc_modular's squeeze quantization tables: luma (and extra channels), and Y, X and B - Y of XYB.
    private static readonly float[] LumaTable = [163.84f, 81.92f, 40.96f, 20.48f, 10.24f, 5.12f, 2.56f, 1.28f, 0.64f, 0.32f, 0.16f, 0.08f, 0.04f, 0.02f, 0.01f, 0.005f];

    private static readonly float[][] XybTable =
    [
        [163.84f, 81.92f, 40.96f, 20.48f, 10.24f, 5.12f, 2.56f, 1.28f, 0.64f, 0.32f, 0.16f, 0.08f, 0.04f, 0.02f, 0.01f, 0.005f],
        [1024, 512, 256, 128, 64, 32, 16, 8, 4, 2, 1, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f],
        [2048, 1024, 512, 256, 128, 64, 32, 16, 8, 4, 2, 1, 0.5f, 0.5f, 0.5f, 0.5f],
    ];

    /// <summary>
    /// Encodes a lossy Modular XYB frame's channels (Y, X and B - Y as integers, then zero extra channels) as libjxl does for a
    /// progressive LF frame: squeezed, quantized on the XYB tables at <paramref name="distance"/>, with the LF dequantization
    /// multipliers (times 128) in <paramref name="lfDequant"/>; gives the sections in TOC order.
    /// </summary>
    internal static List<byte[]> EncodeLossyXyb(List<JxlChannel> channels, float distance, int effort, int width, int height, int parallelism, float[] lfDequant)
    {
        int groups = Ceil(width, 256) * Ceil(height, 256);
        int lfGroups = Ceil(width, 2048) * Ceil(height, 2048);
        JxlModularEncoder e = new(effort, width, height, 1, 1 + (3 * lfGroups) + 17 + groups, false, parallelism) { _lfDequant = lfDequant };
        for (int i = 0; i < e._streams.Length; i++)
        {
            e._streams[i] = new JxlEncodeImage(12);
        }

        JxlEncodeImage gi = e._streams[0];
        gi.Channels.AddRange(channels);
        float q0 = 0.25f * MathF.Pow(distance, 1.2f);
        (_, List<JxlTreeNode> tree) = e.PrepareLossy(gi, (comp, shift) =>
        {
            if (comp >= 3)
            {
                return 1;
            }

            float q = q0 * 4.0f * XybTable[comp][shift];
            return (int)(comp == 0 ? q * 1.5f : q);
        }, lfGroups);
        return e.WriteFrame(tree, lfGroups);
    }

    // enc_modular's squeeze table for the chroma of YCoCg (Co and Cg): for 8-bit samples about 4:2:0.
    private static readonly float[] ChromaTable = [1024, 512, 256, 128, 64, 32, 16, 8, 4, 2, 1, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f];

    /// <summary>
    /// Encodes a lossy Modular frame without XYB (<see cref="JxlLossyMode.Modular"/>), as libjxl does for cjxl -m with
    /// uses_original_profile: the color through YCoCg, then every channel squeezed and quantized at <paramref name="distance"/>
    /// (luma on the luma table, Co and Cg on the chroma table, each scaled for its bit depth), the alpha channel (the first
    /// after the color, when <paramref name="hasAlpha"/>) at <paramref name="alphaDistance"/> (0 keeps it exact) and every
    /// other channel (black, extra channels) exact; gives the sections in TOC order.
    /// </summary>
    internal static List<byte[]> EncodeLossy(List<JxlChannel> channels, int colorChannels, int[] bits, float distance, bool hasAlpha, float alphaDistance, int effort, int width, int height, int groupShift, int parallelism)
    {
        int groupDim = 128 << groupShift;
        int groups = Ceil(width, groupDim) * Ceil(height, groupDim);
        int lfGroups = Ceil(width, groupDim * 8) * Ceil(height, groupDim * 8);
        JxlModularEncoder e = new(effort, width, height, groupShift, 1 + (3 * lfGroups) + 17 + groups, colorChannels == 3, parallelism);
        for (int i = 0; i < e._streams.Length; i++)
        {
            e._streams[i] = new JxlEncodeImage(bits[0]);
        }

        JxlEncodeImage gi = e._streams[0];
        gi.Channels.AddRange(channels);
        bool ycocg = colorChannels == 3 && bits[0] + 1 < 32;
        if (ycocg)
        {
            ForwardRct(gi, 0, 6, e._parallel, inPlace: true);
        }

        // enc_modular's quantizers: 0.25 · d^1.2 for color, 0.25 · d for alpha, times maxval / 255; 0 is lossless.
        float[] quantizers = new float[channels.Count];
        for (int c = 0; c < channels.Count; c++)
        {
            float correction = (float)(((1L << bits[c]) - 1) / 255.0);
            quantizers[c] = c < colorChannels ? 0.25f * MathF.Pow(distance, 1.2f) * correction
                : c == colorChannels && hasAlpha ? 0.25f * alphaDistance * correction : 0;
        }

        (_, List<JxlTreeNode> fixedTree) = e.PrepareLossy(gi, (comp, shift) =>
        {
            float q = ycocg && comp is 1 or 2
                ? quantizers[comp] * 0.35f * ChromaTable[shift]
                : quantizers[comp] * 0.35f * 1.1f * LumaTable[shift];
            return (int)q;
        }, lfGroups, channel => channel >= colorChannels && bits[channel] > MaxSqueezedBits);

        // From effort 4 the tree is learned, as libjxl learns it below its Falcon tier.
        List<JxlTreeNode> tree = effort >= 4 ? e.LearnLossyTree() : fixedTree;
        return e.WriteFrame(tree, lfGroups);
    }

    /// <summary>Codes the streams under <paramref name="tree"/> and gives the frame's sections: LF global, LF groups, HF global, groups.</summary>
    private List<byte[]> WriteFrame(List<JxlTreeNode> tree, int lfGroups)
    {
        List<List<JxlToken>> treeTokens = [[]];
        List<int> multipliers = [];
        (int[] property, int[] value, int[] left, int[] right, int[] predictor, int[] context) = TokenizeTree(tree, treeTokens[0], multipliers);
        int[] multiplier = [.. multipliers];
        bool usesWp = property.Any(p => p == 15) || property.Select((p, i) => p < 0 && predictor[i] == 6).Any(b => b);
        List<(int Stream, int Channel)> units = Units();
        List<JxlToken>[] parts = new List<JxlToken>[units.Count];
        Parallel.For(0, units.Count, _parallel, u =>
        {
            (int st, int ch) = units[u];
            parts[u] = Tokenize(_streams[st].Channels[ch], ch, st, property, value, left, right, predictor, context, usesWp, multiplier);
        });
        // Each stream's list is made at its final size, as one copy of its channels' tokens.
        int[] counts = new int[_streams.Length];
        for (int u = 0; u < units.Count; u++)
        {
            counts[units[u].Stream] += parts[u].Count;
        }

        List<List<JxlToken>> tokens = [.. counts.Select(n => new List<JxlToken>(n))];
        int[] widths = new int[_streams.Length];
        for (int u = 0; u < units.Count; u++)
        {
            (int st, int ch) = units[u];
            tokens[st].AddRange(parts[u]);
            widths[st] = Math.Max(widths[st], _streams[st].Channels[ch].Width);
        }

        JxlHistogramParams p = JxlHistogramParams.ForModular(_effort) with { Parallel = _parallel };
        JxlBitWriter global = new();
        global.WriteBool(_lfDequant is null);
        foreach (float m in _lfDequant ?? [])
        {
            global.WriteF16(m);
        }

        global.WriteBool(true);
        JxlEntropyCode treeCode = JxlEntropyCode.Write(global, p, 6, treeTokens);
        treeCode.WriteTokens(global, treeTokens[0]);
        JxlEntropyCode code = JxlEntropyCode.Write(global, p with { ImageWidths = widths }, context.Max() + 1, tokens);
        WriteStream(global, _streams[0], code, tokens[0]);
        List<JxlBitWriter> sections = [global];
        for (int lf = 0; lf < lfGroups; lf++)
        {
            JxlBitWriter w = new();
            WriteStream(w, _streams[1 + lfGroups + lf], code, tokens[1 + lfGroups + lf]);
            sections.Add(w);
        }

        sections.Add(new JxlBitWriter());
        for (int g = 0; g < _groups; g++)
        {
            JxlBitWriter w = new();
            WriteStream(w, _streams[GroupStream(g)], code, tokens[GroupStream(g)]);
            sections.Add(w);
        }

        if (_groups == 1)
        {
            JxlBitWriter all = sections[0];
            for (int i = 1; i < sections.Count; i++)
            {
                all.AppendBits(sections[i]);
            }

            all.ZeroPadToByte();
            return [all.ToArray()];
        }

        return [.. sections.Select(w =>
        {
            w.ZeroPadToByte();
            return w.ToArray();
        })];
    }

    /// <summary>
    /// libjxl's lossy Modular for a VarDCT frame's extra channels: the default squeeze (cut where shifts would pass 8, or 11
    /// once both pass 3), each channel quantized by its distance and its shift on the luma table, the squeezed channels
    /// split into the global stream, the LF groups' (shifts of 3 and more both ways) and the groups'; coded under a tree that
    /// gives each stream's channel the gradient predictor and its quantizer as the residual multiplier.
    /// </summary>
    private (JxlEncodeImage[] Streams, List<JxlTreeNode> Tree) PrepareLossy(JxlEncodeImage gi, Func<int, int, int> quantizer, int lfGroups, Func<int, bool>? unsqueezed = null)
    {
        int n = gi.Channels.Count;
        List<bool> wide = [.. Enumerable.Range(0, n).Select(i => unsqueezed?.Invoke(i) == true)];
        List<JxlSqueezeStep> steps = [];
        int w = gi.Channels[0].Width, h = gi.Channels[0].Height;
        if (n > 2 && gi.Channels[1].Width == w && gi.Channels[1].Height == h)
        {
            // Channels 1 and 2 taken as chroma, squeezed first for 4:2:0 previews.
            steps.Add(new JxlSqueezeStep(true, false, 1, 2));
            steps.Add(new JxlSqueezeStep(false, false, 1, 2));
        }

        if (w <= h && h > 8)
        {
            steps.Add(new JxlSqueezeStep(false, true, 0, n));
            h = (h + 1) / 2;
        }

        while (w > 8 || h > 8)
        {
            if (w > 8)
            {
                steps.Add(new JxlSqueezeStep(true, true, 0, n));
                w = (w + 1) / 2;
            }

            if (h > 8)
            {
                steps.Add(new JxlSqueezeStep(false, true, 0, n));
                h = (h + 1) / 2;
            }
        }

        bool truncated = false;
        int hs = 0, vs = 0;
        // A subsampled extra channel starts with shifts of its own, which count toward the limit a group sets.
        List<(int H, int V)> shifts = [.. gi.Channels.Where((_, i) => !wide[i]).Select(c => (c.HShift, c.VShift)).Distinct()];
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Horizontal)
            {
                hs++;
            }
            else
            {
                vs++;
            }

            if (shifts.Exists(s => Math.Max(hs + s.H, vs + s.V) > (Math.Min(hs + s.H, vs + s.V) >= 3 ? 11 : 8)))
            {
                steps.RemoveRange(Math.Max(0, i - 1), steps.Count - Math.Max(0, i - 1));
                truncated = true;
                break;
            }
        }

        List<int> component = [.. Enumerable.Range(0, n)];
        List<JxlSqueezeStep>? split = wide.Contains(true) ? [] : null;
        // Where each planned channel's average is now: residuals inserted before a channel left whole move it along.
        int[] places = [.. Enumerable.Range(0, n)];
        foreach (JxlSqueezeStep planned in steps)
        {
            foreach (JxlSqueezeStep step in split is null ? [planned] : Runs(planned, wide, places))
            {
                split?.Add(step);
                int offset = step.InPlace ? step.Begin + step.Count : gi.Channels.Count;
                for (int c = step.Begin; c < step.Begin + step.Count; c++)
                {
                    (JxlChannel avg, JxlChannel res) = step.Horizontal ? SqueezeHorizontal(gi.Channels[c]) : SqueezeVertical(gi.Channels[c]);
                    gi.Channels[c] = avg;
                    int at = offset + (c - step.Begin);
                    gi.Channels.Insert(at, res);
                    component.Insert(at, component[c]);
                    wide.Insert(at, false);
                    for (int k = 0; k < places.Length; k++)
                    {
                        places[k] += places[k] >= at ? 1 : 0;
                    }
                }
            }
        }

        // No steps written means the default ones, so a squeeze with none to take is left out altogether.
        if (split is null)
        {
            gi.Transforms.Add(new JxlSqueeze(truncated ? steps : []));
        }
        else if (split.Count > 0)
        {
            gi.Transforms.Add(new JxlSqueeze(split));
        }
        int[] quant = new int[gi.Channels.Count];
        for (int i = 0; i < gi.Channels.Count; i++)
        {
            JxlChannel ch = gi.Channels[i];
            int shift = Math.Min(16, ch.HShift + ch.VShift);
            if (shift > 0)
            {
                shift--;
            }

            int q = Math.Max(quantizer(component[i], Math.Min(shift, 15)), 1);
            quant[i] = q;
            if (q > 1)
            {
                int[] d = ch.Data;
                for (int k = 0; k < d.Length; k++)
                {
                    d[k] = d[k] < 0 ? -((-d[k] + (q / 2)) / q) * q : ((d[k] + (q / 2)) / q) * q;
                }
            }
        }

        // The streams: the global prefix, then channels squeezed 3 or more both ways by LF group, the rest by group.
        int prefix = gi.CodedPrefix(_groupDim);
        Dictionary<int, List<int>> channelsOf = new() { [0] = [.. Enumerable.Range(0, prefix)] };
        int lfDim = _groupDim * 8;
        int lfGroupsX = Ceil(_width, lfDim);
        for (int c = prefix; c < gi.Channels.Count; c++)
        {
            JxlChannel fc = gi.Channels[c];
            bool lf = fc.HShift >= 3 && fc.VShift >= 3;
            int dim = lf ? lfDim : _groupDim;
            int count = lf ? lfGroups : _groups;
            int perRow = lf ? lfGroupsX : _groupsX;
            for (int g = 0; g < count; g++)
            {
                int cx = g % perRow * dim >> fc.HShift;
                int cy = g / perRow * dim >> fc.VShift;
                int gw = Math.Min(dim >> fc.HShift, fc.Width - cx);
                int gh = Math.Min(dim >> fc.VShift, fc.Height - cy);
                if (gw <= 0 || gh <= 0)
                {
                    continue;
                }

                JxlChannel part = new(gw, gh, fc.HShift, fc.VShift);
                for (int y = 0; y < gh; y++)
                {
                    Array.Copy(fc.Data, ((cy + y) * fc.Width) + cx, part.Data, y * gw, gw);
                }

                // With three passes (cjxl -p), a channel squeezed twice goes in the first, once in the second.
                int pass = _lastPass == 0 ? 0 : Math.Min(fc.HShift, fc.VShift) switch { 2 => 0, 1 => 1, _ => 2 };
                int id = lf ? 1 + lfGroups + g : 1 + (3 * lfGroups) + 17 + (pass * _groups) + g;
                _streams[id].Channels.Add(part);
                (channelsOf.TryGetValue(id, out List<int>? list) ? list : channelsOf[id] = []).Add(c);
            }
        }

        for (int c = prefix; c < gi.Channels.Count; c++)
        {
            gi.Channels[c].Data = [];
        }

        // The tree: the stream id, then the channel index within the stream, to a gradient leaf with that channel's quantizer.
        List<JxlTreeNode> tree = [];
        int[] ids = [.. channelsOf.Keys.Where(id => _streams[id].Channels.Count > 0).Order()];
        if (ids.Length == 0)
        {
            return (_streams, [JxlTreeNode.Leaf(5)]);
        }

        int Build(int lo, int hi, Func<int, int> key, Func<int, int> leaf, int property)
        {
            int at = tree.Count;
            tree.Add(default);
            if (lo == hi)
            {
                tree[at] = default;
                tree.RemoveAt(at);
                return leaf(lo);
            }

            int mid = (lo + hi + 1) / 2;
            int left = Build(mid, hi, key, leaf, property);
            int right = Build(lo, mid - 1, key, leaf, property);
            tree[at] = new JxlTreeNode { Property = property, SplitValue = key(mid - 1), Left = left, Right = right };
            return at;
        }

        int StreamLeaf(int k)
        {
            List<int> list = channelsOf[ids[k]];
            if (list.Count == 0)
            {
                tree.Add(JxlTreeNode.Leaf(5));
                return tree.Count - 1;
            }

            return Build(0, list.Count - 1, i => i, i =>
            {
                tree.Add(new JxlTreeNode { Property = -1, Predictor = 5, Multiplier = quant[list[i]] });
                return tree.Count - 1;
            }, 0);
        }

        Build(0, ids.Length - 1, k => ids[k], StreamLeaf, 1);
        _lossyChannels = channelsOf;
        _lossyQuant = quant;
        return (_streams, tree);
    }

    // After PrepareLossy: each stream's channels by their index in the squeezed image, and each such channel's quantizer.
    private Dictionary<int, List<int>>? _lossyChannels;
    private int[]? _lossyQuant;

    // libjxl's property order for squeezed residuals (enc_modular, responsive): the stream and channel come first.
    private static readonly int[] SqueezePropertyOrder = [0, 1, 4, 5, 6, 7, 8, 15, 9, 10, 11, 12, 13, 14, 2, 3];

    /// <summary>
    /// Learns the tree for lossy Modular after <see cref="PrepareLossy"/>, as libjxl's ComputeTree does with its multiplier
    /// ranges: the streams and channels fall into regions of one quantizer each (a run of channels with the same quantizer,
    /// over a run of streams laid out alike); each region's tree is learned on its samples divided by the quantizer, with the
    /// zero predictor, and its leaves take the quantizer as their multiplier; a tree on the stream and channel picks the region.
    /// </summary>
    private List<JxlTreeNode> LearnLossyTree()
    {
        Dictionary<int, List<int>> channelsOf = _lossyChannels!;
        int[] quant = _lossyQuant!;

        // Each stream's channel runs: (first, end, quantizer).
        SortedDictionary<int, List<(int Lo, int Hi, int Q)>> runs = [];
        foreach ((int id, List<int> list) in channelsOf)
        {
            // The global stream can hold channels and code none of them.
            if (_streams[id].Channels.Count == 0 || list.Count == 0)
            {
                continue;
            }

            List<(int Lo, int Hi, int Q)> r = [];
            for (int i = 0; i < list.Count; i++)
            {
                int q = quant[list[i]];
                if (r.Count > 0 && r[^1].Q == q)
                {
                    r[^1] = (r[^1].Lo, i + 1, q);
                }
                else
                {
                    r.Add((i, i + 1, q));
                }
            }

            runs[id] = r;
        }

        if (runs.Count == 0)
        {
            return [JxlTreeNode.Leaf(0)];
        }

        // Consecutive streams with the same runs share their regions.
        List<(int Lo, int Hi, List<(int Lo, int Hi, int Q)> Runs)> spans = [];
        foreach ((int id, List<(int Lo, int Hi, int Q)> r) in runs)
        {
            if (spans.Count > 0 && spans[^1].Runs.SequenceEqual(r))
            {
                spans[^1] = (spans[^1].Lo, id + 1, spans[^1].Runs);
            }
            else
            {
                spans.Add((id, id + 1, r));
            }
        }

        // libjxl's properties for the speed tier, less the stream and channel the regions already fix.
        int count = _effort switch { >= 9 => 16, 8 => 10, 7 => 7, 6 => 5, 5 => 4, _ => 3 };
        int[] properties = [.. SqueezePropertyOrder.Take(count).Where(p => p >= 2)];
        List<JxlTreeNode>[][] subtrees = new List<JxlTreeNode>[spans.Count][];
        for (int sp = 0; sp < spans.Count; sp++)
        {
            (int lo, int hi, List<(int Lo, int Hi, int Q)> r) = spans[sp];
            subtrees[sp] = new List<JxlTreeNode>[r.Count];
            for (int k = 0; k < r.Count; k++)
            {
                (int cLo, int cHi, int q) = r[k];
                JxlModularEncoder region = new(_effort, _width, _height, GroupShiftOf(_groupDim), _streams.Length, _color, _parallel.MaxDegreeOfParallelism);
                for (int i = 0; i < region._streams.Length; i++)
                {
                    region._streams[i] = new JxlEncodeImage(_streams[0].BitDepth);
                }

                for (int id = lo; id < hi; id++)
                {
                    for (int c = cLo; c < cHi && c < _streams[id].Channels.Count; c++)
                    {
                        JxlChannel ch = _streams[id].Channels[c];
                        JxlChannel copy = new(ch.Width, ch.Height, ch.HShift, ch.VShift);
                        for (int i = 0; i < ch.Data.Length; i++)
                        {
                            copy.Data[i] = ch.Data[i] / q;
                        }

                        region._streams[id].Channels.Add(copy);
                    }
                }

                List<JxlTreeNode> sub = region.LearnTree([.. Enumerable.Range(lo, hi - lo)], predictorSet: [0], propertySet: properties);
                for (int i = 0; i < sub.Count; i++)
                {
                    if (sub[i].Property < 0)
                    {
                        sub[i] = sub[i] with { Multiplier = q };
                    }
                    else if (sub[i].Property >= 4)
                    {
                        // Learned on divided samples and tested on undivided ones; x and y (2 and 3) are not samples.
                        sub[i] = sub[i] with { SplitValue = (int)Math.Clamp((long)sub[i].SplitValue * q, int.MinValue, int.MaxValue) };
                    }
                }

                subtrees[sp][k] = sub;
            }
        }

        // The router: stream spans (property 1), then channel runs (property 0), each leaf a copy of its region's tree.
        List<JxlTreeNode> tree = [];
        int Append(List<JxlTreeNode> sub)
        {
            int offset = tree.Count;
            foreach (JxlTreeNode n in sub)
            {
                tree.Add(n.Property < 0 ? n : n with { Left = n.Left + offset, Right = n.Right + offset });
            }

            return offset;
        }

        int Route(int lo, int hi, Func<int, int> lower, Func<int, int> leaf, int property)
        {
            if (lo == hi)
            {
                return leaf(lo);
            }

            int at = tree.Count;
            tree.Add(default);
            int mid = (lo + hi + 1) / 2;
            int left = Route(mid, hi, lower, leaf, property);
            int right = Route(lo, mid - 1, lower, leaf, property);
            tree[at] = new JxlTreeNode { Property = property, SplitValue = lower(mid) - 1, Left = left, Right = right };
            return at;
        }

        Route(0, spans.Count - 1, sp => spans[sp].Lo, sp => Route(0, spans[sp].Runs.Count - 1, k => spans[sp].Runs[k].Lo, k => Append(subtrees[sp][k]), 0), 1);
        return tree;
    }

    private static int GroupShiftOf(int groupDim) => System.Numerics.BitOperations.Log2((uint)(groupDim / 128));

    /// <summary>libjxl's FwdHSqueeze: averages of pairs, and their differences less the smooth tendency.</summary>
    private static (JxlChannel Average, JxlChannel Residual) SqueezeHorizontal(JxlChannel input)
    {
        int ow = (input.Width + 1) / 2, rw = input.Width - ow;
        JxlChannel avg = new(ow, input.Height, input.HShift + 1, input.VShift);
        JxlChannel res = new(rw, input.Height, input.HShift + 1, input.VShift);
        for (int y = 0; y < input.Height; y++)
        {
            ReadOnlySpan<int> p = input.Row(y);
            Span<int> o = avg.Row(y);
            Span<int> r = res.Row(y);
            for (int x = 0; x < rw; x++)
            {
                int a = p[x * 2], b = p[(x * 2) + 1];
                int average = Average(a, b);
                o[x] = average;
                int next = average;
                if (x + 1 < rw)
                {
                    next = Average(p[(x * 2) + 2], p[(x * 2) + 3]);
                }
                else if ((input.Width & 1) != 0)
                {
                    next = p[(x * 2) + 2];
                }

                int left = x > 0 ? p[(x * 2) - 1] : average;
                r[x] = a - b - Tendency(left, average, next);
            }

            if ((input.Width & 1) != 0)
            {
                o[ow - 1] = p[(ow - 1) * 2];
            }
        }

        return (avg, res);
    }

    /// <summary>libjxl's FwdVSqueeze, the same down the columns.</summary>
    private static (JxlChannel Average, JxlChannel Residual) SqueezeVertical(JxlChannel input)
    {
        int w = input.Width, oh = (input.Height + 1) / 2, rh = input.Height - oh;
        JxlChannel avg = new(w, oh, input.HShift, input.VShift + 1);
        JxlChannel res = new(w, rh, input.HShift, input.VShift + 1);
        int[] p = input.Data;
        for (int y = 0; y < rh; y++)
        {
            int row = 2 * y * w;
            for (int x = 0; x < w; x++)
            {
                int a = p[row + x], b = p[row + w + x];
                int average = Average(a, b);
                avg.Data[(y * w) + x] = average;
                int next = average;
                if (y + 1 < rh)
                {
                    next = Average(p[row + (2 * w) + x], p[row + (3 * w) + x]);
                }
                else if ((input.Height & 1) != 0)
                {
                    next = p[row + (2 * w) + x];
                }

                int top = y > 0 ? p[row - w + x] : average;
                res.Data[(y * w) + x] = a - b - Tendency(top, average, next);
            }
        }

        if ((input.Height & 1) != 0)
        {
            Array.Copy(p, (input.Height - 1) * w, avg.Data, (oh - 1) * w, w);
        }

        return (avg, res);
    }

    private static int Average(int x, int y) => (x + y + (x > y ? 1 : 0)) >> 1;

    /// <summary>The smooth tendency (libjxl's SmoothTendency, H.6.2.2).</summary>
    private static int Tendency(int b, int a, int n)
    {
        long diff = 0;
        if (b >= a && a >= n)
        {
            diff = ((4L * b) - (3L * n) - a + 6) / 12;
            if (diff - (diff & 1) > 2L * (b - a))
            {
                diff = (2L * (b - a)) + 1;
            }

            if (diff + (diff & 1) > 2L * (a - n))
            {
                diff = 2L * (a - n);
            }
        }
        else if (b <= a && a <= n)
        {
            diff = ((4L * b) - (3L * n) - a - 6) / 12;
            if (diff + (diff & 1) < 2L * (b - a))
            {
                diff = (2L * (b - a)) - 1;
            }

            if (diff - (diff & 1) < 2L * (a - n))
            {
                diff = 2L * (a - n);
            }
        }

        return (int)diff;
    }

    // The group streams of the last pass, which hold every channel not squeezed (all of them when there is one pass).
    private int GroupStream(int g) => 1 + (3 * _lfGroups) + 17 + _lastPass + g;

    private List<byte[]> Run(List<JxlChannel> channels, int bitDepth)
    {
        // Stream 0 holds the whole image: global palettes and, at the lower efforts, YCoCg.
        JxlEncodeImage gi = new(bitDepth);
        gi.Channels.AddRange(channels);
        int maxBitDepth = bitDepth + 1;
        float channelColors = _effort >= 2 || bitDepth > 8 ? 95 : 0;

        // libjxl codes a frame of more than 8 groups group by group (its streaming mode, CanDoStreamingEncoding): no global
        // palettes, and each group with its own tree and distributions, a fixed one at effort 2 and a learned one at 8 and 9.
        // Efforts 3 to 7 keep one tree for the frame, which comes out as small; effort 10 never streams.
        bool local = (_effort == 2 || _effort is 8 or 9) && _groups > 8 && _lfDequant is null;
        if (!local)
        {
            TryPalettes(gi, channelColors);
        }


        if (_effort <= 4 && _color && gi.Channels.Count - gi.Meta >= 3 && maxBitDepth + 1 < 32)
        {
            ForwardRct(gi, gi.Meta, 6, _parallel, _inPlace);
        }

        for (int i = 0; i < _streams.Length; i++)
        {
            _streams[i] = new JxlEncodeImage(bitDepth);
        }

        _streams[0] = gi;
        if (_groups == 1)
        {
            SearchRct(gi);
        }
        else
        {
            int prefixBefore = gi.CodedPrefix(_groupDim);
            Parallel.For(0, _groups, _parallel, g => PrepareGroup(gi, g, prefixBefore));
            for (int lf = 0; lf < _lfGroups; lf++)
            {
                PrepareLfGroup(gi, lf, prefixBefore);
            }


        }

        // The channels the groups now hold leave the global stream, which keeps their sizes for the prefix test.
        int prefix = gi.CodedPrefix(_groupDim);
        for (int c = prefix; c < gi.Channels.Count; c++)
        {
            gi.Channels[c].Data = [];
        }

        JxlStageTimes.Lap(JxlStage.Transforms);
        if (local)
        {
            return WriteLocal();
        }

        _wpRows = new();
        List<JxlTreeNode> tree = BuildTree();
        JxlStageTimes.Lap(JxlStage.Tree);
        List<List<JxlToken>> treeTokens = [[]];
        (int[] property, int[] value, int[] left, int[] right, int[] predictor, int[] context) = TokenizeTree(tree, treeTokens[0]);
        bool usesWp = property.Any(p => p == 15) || property.Select((p, i) => p < 0 && predictor[i] == 6).Any(b => b);

        List<(int Stream, int Channel)> units = Units();

        // Each stream's list is made at its final size, its channels' tokens (one a sample, in unit order) coded straight into it.
        int[] counts = new int[_streams.Length];
        int[] offsets = new int[units.Count];
        int[] widths = new int[_streams.Length];
        for (int u = 0; u < units.Count; u++)
        {
            (int st, int ch) = units[u];
            JxlChannel channel = _streams[st].Channels[ch];
            offsets[u] = counts[st];
            counts[st] += channel.Width * channel.Height;
            widths[st] = Math.Max(widths[st], channel.Width);
        }

        List<List<JxlToken>> tokens = [.. counts.Select(n =>
        {
            List<JxlToken> list = new(n);
            CollectionsMarshal.SetCount(list, n);
            return list;
        })];
        Parallel.For(0, units.Count, _parallel, u =>
        {
            (int st, int ch) = units[u];
            JxlChannel channel = _streams[st].Channels[ch];
            WpRows? rows = TakeWpRows(st, ch);
            Span<JxlToken> output = CollectionsMarshal.AsSpan(tokens[st]).Slice(offsets[u], channel.Width * channel.Height);
            Tokenize(output, channel, ch, st, property, value, left, right, predictor, context, usesWp, null, _streams[st].Wp, rows);
            ReturnWpRows(rows);
        });
        _wpRows = null;
        JxlStageTimes.Lap(JxlStage.Tokens);

        JxlHistogramParams p = JxlHistogramParams.ForModular(_effort) with { Parallel = _parallel };

        // LF global: the LF dequantization, the global tree and the data distributions, then the global stream.
        JxlBitWriter global = new();
        if (_lfGlobalStart is not null)
        {
            global.AppendBits(_lfGlobalStart);
        }

        global.WriteBool(_lfDequant is null);
        foreach (float m in _lfDequant ?? [])
        {
            global.WriteF16(m);
        }

        global.WriteBool(true);
        JxlEntropyCode treeCode = JxlEntropyCode.Write(global, p, 6, treeTokens);
        treeCode.WriteTokens(global, treeTokens[0]);
        JxlEntropyCode code = JxlEntropyCode.Write(global, p with { ImageWidths = widths }, context.Max() + 1, tokens);
        JxlStageTimes.Lap(JxlStage.Histograms);
        WriteStream(global, _streams[0], code, tokens[0]);

        if (_groups == 1)
        {
            return [global.ToArray()];
        }

        List<byte[]> sections = [global.ToArray()];
        for (int lf = 0; lf < _lfGroups; lf++)
        {
            JxlBitWriter w = new();
            WriteStream(w, _streams[LfStream(lf)], code, tokens[LfStream(lf)]);
            sections.Add(w.ToArray());
        }

        sections.Add([]);
        byte[][] groupSections = new byte[_groups][];
        Parallel.For(0, _groups, _parallel, g =>
        {
            int s = GroupStream(g);
            JxlBitWriter w = new();
            WriteStream(w, _streams[s], code, tokens[s]);
            groupSections[g] = w.ToArray();
        });
        sections.AddRange(groupSections);

        return sections;
    }

    /// <summary>
    /// Writes the frame with a tree and distributions of each stream's own (libjxl's ModularGenericCompress per stream): the
    /// LF global section with no global tree and the global stream, then each group's stream.
    /// </summary>
    private List<byte[]> WriteLocal()
    {
        _wpRows = new();
        JxlHistogramParams p = JxlHistogramParams.ForModular(_effort);
        JxlBitWriter global = new();
        if (_lfGlobalStart is not null)
        {
            global.AppendBits(_lfGlobalStart);
        }

        global.WriteBool(true); // default LF dequantization
        global.WriteBool(false); // no global tree
        WriteLocalStream(global, 0, p);
        List<byte[]> sections = [global.ToArray()];
        for (int lf = 0; lf < _lfGroups; lf++)
        {
            JxlBitWriter w = new();
            WriteLocalStream(w, LfStream(lf), p);
            sections.Add(w.ToArray());
        }

        sections.Add([]);
        JxlStageTimes.Lap(JxlStage.LocalSerial);

        byte[][] groupSections = new byte[_groups][];
        Parallel.For(0, _groups, _parallel, g =>
        {
            JxlBitWriter w = new();
            WriteLocalStream(w, GroupStream(g), p);
            groupSections[g] = w.ToArray();
        });
        sections.AddRange(groupSections);
        _wpRows = null;
        JxlStageTimes.Lap(JxlStage.LocalGroups);
        return sections;
    }

    /// <summary>Writes a stream with its own tree (the fixed one for its coded pixels) and distributions, or nothing when it has no channels.</summary>
    private void WriteLocalStream(JxlBitWriter w, int stream, JxlHistogramParams p)
    {
        JxlEncodeImage image = _streams[stream];
        if (image.Channels.Count == 0)
        {
            return;
        }

        JxlStageClock clock = default;
        JxlStageTimes.Begin(ref clock);
        int prefix = image.CodedPrefix(_groupDim);
        long pixels = 0;
        int width = 0;
        for (int c = 0; c < prefix; c++)
        {
            pixels += (long)image.Channels[c].Width * image.Channels[c].Height;
            width = Math.Max(width, image.Channels[c].Width);
        }

        List<JxlTreeNode> tree = _effort == 2 ? FixedTree(9, 5, Math.Max(1, pixels), image.BitDepth) : LearnTree([stream], sequential: true);
        JxlStageTimes.Split(ref clock, JxlStage.Tree);
        List<List<JxlToken>> treeTokens = [[]];
        (int[] property, int[] value, int[] left, int[] right, int[] predictor, int[] context) = TokenizeTree(tree, treeTokens[0]);
        bool usesWp = property.Any(q => q == 15) || property.Select((q, i) => q < 0 && predictor[i] == 6).Any(b => b);
        // The channels' tokens go straight into one list of the stream's size, reused from stream to stream.
        List<JxlToken> tokens = _tokenLists.TryTake(out List<JxlToken>? kept) ? kept : [];
        CollectionsMarshal.SetCount(tokens, (int)pixels);
        Span<JxlToken> all = CollectionsMarshal.AsSpan(tokens);
        int at = 0;
        for (int c = 0; c < prefix; c++)
        {
            JxlChannel ch = image.Channels[c];
            if (ch.Width > 0 && ch.Height > 0)
            {
                int n = ch.Width * ch.Height;
                WpRows? rows = TakeWpRows(stream, c);
                Tokenize(all.Slice(at, n), ch, c, stream, property, value, left, right, predictor, context, usesWp, null, image.Wp, rows);
                ReturnWpRows(rows);
                at += n;
            }
        }

        JxlStageTimes.Split(ref clock, JxlStage.Tokens);
        WriteStreamHeader(w, image, useGlobalTree: false);
        JxlEntropyCode treeCode = JxlEntropyCode.Write(w, p, 6, treeTokens);
        treeCode.WriteTokens(w, treeTokens[0]);
        // LZ77 may replace the stream's tokens: what goes out is what the code was built for.
        List<List<JxlToken>> streams = [tokens];
        JxlEntropyCode code = JxlEntropyCode.Write(w, p with { ImageWidths = [width] }, context.Max() + 1, streams);
        JxlStageTimes.Split(ref clock, JxlStage.Histograms);
        code.WriteTokens(w, streams[0]);
        JxlStageTimes.Split(ref clock, JxlStage.Write);
        _tokenLists.Add(tokens);
    }

    /// <summary>Writes a stream: its header (global tree, default WP parameters, transforms) and tokens, or nothing when it has no channels.</summary>
    internal static void WriteStream(JxlBitWriter w, JxlEncodeImage image, JxlEntropyCode code, List<JxlToken> tokens)
    {
        if (image.Channels.Count == 0)
        {
            return;
        }

        WriteStreamHeader(w, image, useGlobalTree: true);

        // The ANS state follows even when every channel is left to the groups (as libjxl writes it): libjxl's decoder skips
        // a stream with nothing to code, but jxl-oxide reads the state of every stream that has channels.
        code.WriteTokens(w, tokens);
    }

    /// <summary>Writes a stream's header (H.2): whether it uses the global tree, default WP parameters, and its transforms.</summary>
    private static void WriteStreamHeader(JxlBitWriter w, JxlEncodeImage image, bool useGlobalTree)
    {
        w.WriteBool(useGlobalTree);
        JxlWpParams wp = image.Wp;
        bool defaultWp = wp == new JxlWpParams();
        w.WriteBool(defaultWp);
        if (!defaultWp)
        {
            foreach (int v in (ReadOnlySpan<int>)[wp.P1, wp.P2, wp.P3a, wp.P3b, wp.P3c, wp.P3d, wp.P3e])
            {
                w.Write((ulong)v, 5);
            }

            foreach (int v in (ReadOnlySpan<int>)[wp.W0, wp.W1, wp.W2, wp.W3])
            {
                w.Write((ulong)v, 4);
            }
        }

        w.WriteU32(new JxlU32(0, 0, 1, 0, 2, 4, 18, 8), (uint)image.Transforms.Count);
        JxlU32 beginC = new(0, 3, 8, 6, 72, 10, 1096, 13);
        foreach (JxlTransform t in image.Transforms)
        {
            switch (t)
            {
                case JxlRct rct:
                    w.Write(0, 2);
                    w.WriteU32(beginC, (uint)rct.Begin);
                    w.WriteU32(new JxlU32(6, 0, 0, 2, 2, 4, 10, 6), (uint)rct.Type);
                    break;
                case JxlSqueeze squeeze:
                    w.Write(2, 2);
                    w.WriteU32(new JxlU32(0, 0, 1, 4, 9, 6, 41, 8), (uint)squeeze.Steps.Count);
                    foreach (JxlSqueezeStep step in squeeze.Steps)
                    {
                        w.WriteBool(step.Horizontal);
                        w.WriteBool(step.InPlace);
                        w.WriteU32(beginC, (uint)step.Begin);
                        w.WriteU32(new JxlU32(1, 0, 2, 0, 3, 0, 4, 4), (uint)step.Count);
                    }

                    break;
                case JxlPalette palette:
                    w.Write(1, 2);
                    w.WriteU32(beginC, (uint)palette.Begin);
                    w.WriteU32(new JxlU32(1, 0, 3, 0, 4, 0, 1, 13), (uint)palette.Count);
                    w.WriteU32(new JxlU32(0, 8, 256, 10, 1280, 12, 5376, 16), (uint)palette.Colours);
                    w.WriteU32(new JxlU32(0, 0, 1, 8, 257, 10, 1281, 16), (uint)palette.Deltas);
                    w.Write((ulong)palette.Predictor, 4);
                    break;
            }
        }
    }

    /// <summary>Gets whether a channel past the global prefix goes in the LF groups' streams: one subsampled 3 or more times both ways (H.4).</summary>
    private static bool InLfGroups(JxlChannel channel) => channel.HShift >= 3 && channel.VShift >= 3;

    /// <summary>Gets the stream id of LF group <paramref name="lf"/>'s Modular stream (ModularLfGroup).</summary>
    private int LfStream(int lf) => 1 + _lfGroups + lf;

    /// <summary>Copies LF group <paramref name="lf"/>'s part of every channel past the prefix subsampled 3 or more times both ways into its stream.</summary>
    private void PrepareLfGroup(JxlEncodeImage full, int lf, int prefix)
    {
        JxlEncodeImage gi = new(full.BitDepth);
        int dim = _groupDim * 8;
        int perRow = Ceil(_width, dim);
        int x0 = lf % perRow * dim;
        int y0 = lf / perRow * dim;
        for (int c = prefix; c < full.Channels.Count; c++)
        {
            JxlChannel fc = full.Channels[c];
            if (!InLfGroups(fc))
            {
                continue;
            }

            int cx = x0 >> fc.HShift;
            int cy = y0 >> fc.VShift;
            int w = Math.Min(dim >> fc.HShift, fc.Width - cx);
            int h = Math.Min(dim >> fc.VShift, fc.Height - cy);
            if (w <= 0 || h <= 0)
            {
                continue;
            }

            JxlChannel part = new(w, h, fc.HShift, fc.VShift);
            for (int y = 0; y < h; y++)
            {
                Array.Copy(fc.Data, ((cy + y) * fc.Width) + cx, part.Data, y * w, w);
            }

            gi.Channels.Add(part);
        }

        _streams[LfStream(lf)] = gi;
    }

    /// <summary>
    /// Copies a group's part of every channel larger than a group into its streams, one a pass, then tries local palettes and
    /// RCTs.
    /// </summary>
    private void PrepareGroup(JxlEncodeImage full, int g, int prefix)
    {
        int passes = (_lastPass / _groups) + 1;
        for (int pass = 0; pass < passes; pass++)
        {
            PrepareGroup(full, g, prefix, pass, passes);
        }
    }

    private void PrepareGroup(JxlEncodeImage full, int g, int prefix, int pass, int passes)
    {
        JxlEncodeImage gi = new(full.BitDepth);
        int x0 = g % _groupsX * _groupDim;
        int y0 = g / _groupsX * _groupDim;
        for (int c = prefix; c < full.Channels.Count; c++)
        {
            JxlChannel fc = full.Channels[c];

            // With three passes, a channel subsampled by 4 goes in the first, by 2 in the second (the decoder looks there).
            int shift = Math.Min(fc.HShift, fc.VShift);
            if (InLfGroups(fc) || (passes > 1 && (shift >= 2 ? 0 : shift == 1 ? 1 : passes - 1) != pass))
            {
                continue;
            }

            int cx = x0 >> fc.HShift;
            int cy = y0 >> fc.VShift;
            int w = Math.Min(_groupDim >> fc.HShift, fc.Width - cx);
            int h = Math.Min(_groupDim >> fc.VShift, fc.Height - cy);
            if (w <= 0 || h <= 0)
            {
                continue;
            }

            // Every sample is copied below.
            JxlChannel gc = new(w, h, fc.HShift, fc.VShift, GC.AllocateUninitializedArray<int>(w * h));
            for (int y = 0; y < h; y++)
            {
                Array.Copy(fc.Data, ((cy + y) * fc.Width) + cx, gc.Data, y * w, w);
            }

            gi.Channels.Add(gc);
        }

        _streams[1 + (3 * _lfGroups) + 17 + (pass * _groups) + g] = gi;
        if (gi.Channels.Count == 0)
        {
            return;
        }

        if (_effort >= 5)
        {
            TryPalettes(gi, 80);
        }

        SearchRct(gi);
        ChooseWp(gi);
    }

    // The widest palette the field holds: 5376 + 65535.
    private const int MaxPaletteColors = 70911;

    // Above this many bits (float32's) a squeeze's differences can pass 32 bits, so such a channel is left unsqueezed.
    private const int MaxSqueezedBits = 28;

    // A planned step, on channels by their number before any squeeze, cut to the runs of channels it may squeeze, at the places
    // those channels have now; last first, so an earlier run's places stay as they were.
    private static List<JxlSqueezeStep> Runs(JxlSqueezeStep step, List<bool> wide, int[] places)
    {
        List<JxlSqueezeStep> runs = [];
        for (int end = step.Begin + step.Count; end > step.Begin;)
        {
            if (wide[places[end - 1]])
            {
                end--;
                continue;
            }

            int begin = end - 1;
            while (begin > step.Begin && !wide[places[begin - 1]] && places[begin - 1] == places[begin] - 1)
            {
                begin--;
            }

            runs.Add(new JxlSqueezeStep(step.Horizontal, step.InPlace, places[begin], end - begin));
            end = begin;
        }

        return runs;
    }

    // weighted::PredictorMode: libjxl's five parameter sets of the weighted predictor.
    private static readonly JxlWpParams[] WpModes =
    [
        new(16, 10, 7, 7, 7, 0, 0, 13, 12, 12, 12),
        new(8, 8, 4, 0, 3, 23, 2, 13, 12, 12, 11),
        new(10, 9, 7, 0, 0, 16, 9, 13, 12, 13, 12),
        new(16, 8, 0, 16, 0, 23, 0, 13, 13, 12, 12),
        new(10, 10, 5, 5, 5, 12, 4, 13, 12, 12, 12),
    ];

    private static readonly int[] WpCutoffs = [-500, -392, -255, -191, -127, -95, -63, -47, -31, -23, -15, -11, -7, -4, -3, -1, 0, 1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255, 392, 500];

    /// <summary>At effort 8 (two sets) and 9 and up (five), gives the stream the weighted predictor parameters that cost least (EstimateWPCost).</summary>
    private void ChooseWp(JxlEncodeImage gi)
    {
        int modes = _effort >= 9 ? 5 : _effort == 8 ? 2 : 1;
        if (modes == 1)
        {
            return;
        }

        float best = float.MaxValue;
        foreach (JxlWpParams mode in WpModes.Take(modes))
        {
            float cost = WpCost(gi, mode);
            if (cost < best)
            {
                (best, gi.Wp) = (cost, mode);
            }
        }
    }

    /// <summary>Estimates the bits of a stream's channels under the weighted predictor alone, by the entropy of residuals sorted by its error property.</summary>
    private static float WpCost(JxlEncodeImage gi, JxlWpParams mode)
    {
        JxlUintConfig config = JxlEntropyCode.Config(4, 2, 0);
        JxlHistogram[] histograms = new JxlHistogram[WpCutoffs.Length + 1];
        float cost = 0;
        long extra = 0;
        foreach (JxlChannel ch in gi.Channels)
        {
            int width = ch.Width, height = ch.Height;
            int[] d = ch.Data;
            if (width == 0 || height == 0 || d.Length == 0)
            {
                continue;
            }

            for (int i = 0; i < histograms.Length; i++)
            {
                histograms[i] = new JxlHistogram();
            }

            JxlWeightedPredictor wp = new(width, mode);
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int at = row + x;
                    int w = x > 0 ? d[at - 1] : y > 0 ? d[at - width] : 0;
                    int n = y > 0 ? d[at - width] : w;
                    int nw = x > 0 && y > 0 ? d[at - width - 1] : w;
                    int ne = x + 1 < width && y > 0 ? d[at - width + 1] : n;
                    int nn = y > 1 ? d[at - (2 * width)] : n;
                    long prediction = wp.Predict(n, nw, ne, w, nn);
                    int ctx = 0;
                    foreach (int c in WpCutoffs)
                    {
                        ctx += c >= wp.MaxError ? 1 : 0;
                    }

                    long guess = JxlModularDecoder.Predict(6, w, n, nw, ne, nn, w, ne, prediction);
                    long residual = d[at] - guess;
                    if (residual is > int.MaxValue or < int.MinValue)
                    {
                        return float.MaxValue;
                    }

                    (uint tok, int nbits, _) = JxlEntropyCode.Split(config, JxlTreeLearner.PackSigned((int)residual));
                    histograms[ctx].Add(tok);
                    extra += nbits;
                    wp.Record(d[at]);
                }
            }

            foreach (JxlHistogram h in histograms)
            {
                cost += h.ShannonEntropy();
            }
        }

        return cost + extra;
    }

    /// <summary>At effort 5 and up, keeps whichever of a few RCTs (none and YCoCg first) makes the cheapest estimate (PrepareStreamParams).</summary>
    private void SearchRct(JxlEncodeImage gi)
    {
        int tries = _effort switch { >= 9 => 19, 8 => 9, 7 => 7, 6 => 5, 5 => 4, _ => 0 };
        if (!_color || gi.Channels.Count - gi.Meta < 3 || tries == 0)
        {
            return;
        }

        int[] order = [0, 6, 5, 10, 26, 40, 12, 19, 8, 4, 9, 15, 16, 17, 32, 33, 2, 1, 3];
        int begin = gi.Meta;
        JxlChannel[] original = [gi.Channels[begin], gi.Channels[begin + 1], gi.Channels[begin + 2]];
        if (!original[0].SameShape(original[1]) || !original[0].SameShape(original[2]))
        {
            return;
        }

        (long, float, long)[] baseCosts = new (long, float, long)[gi.Channels.Count];
        Parallel.For(0, gi.Channels.Count, _parallel, c => baseCosts[c] = ChannelCost(gi.Channels[c]));
        float[] costs = new float[tries];
        costs[0] = Combine(baseCosts);
        Parallel.For(1, tries, _parallel, k =>
        {
            // A channel the RCT only moves keeps its cost.
            (int[]? a, int[]? b, int[]? c) = ApplyRct(original, order[k], changedOnly: true);
            (int i0, int i1, int i2) = RctInputs(order[k]);
            (long, float, long)[] mine = [.. baseCosts];
            JxlChannel shape = original[0];
            mine[begin] = a is null ? baseCosts[begin + i0] : ChannelCost(Wrap(shape, a));
            mine[begin + 1] = b is null ? baseCosts[begin + i1] : ChannelCost(Wrap(shape, b));
            mine[begin + 2] = c is null ? baseCosts[begin + i2] : ChannelCost(Wrap(shape, c));
            costs[k] = Combine(mine);
            foreach (int[]? rented in (ReadOnlySpan<int[]?>)[a, b, c])
            {
                if (rented is not null)
                {
                    ArrayPool<int>.Shared.Return(rented);
                }
            }
        });

        float best = costs[0];
        int bestRct = 0;
        for (int k = 1; k < tries; k++)
        {
            if (costs[k] < best)
            {
                (best, bestRct) = (costs[k], order[k]);
            }
        }

        if (bestRct != 0)
        {
            ForwardRct(gi, begin, bestRct);
        }
    }

    private static JxlChannel Wrap(JxlChannel shape, int[] data) => new(shape.Width, shape.Height, shape.HShift, shape.VShift, data);

    private static void ForwardRct(JxlEncodeImage gi, int begin, int type, ParallelOptions? parallel = null, bool inPlace = false)
    {
        JxlChannel[] input = [gi.Channels[begin], gi.Channels[begin + 1], gi.Channels[begin + 2]];
        if (!input[0].SameShape(input[1]) || !input[0].SameShape(input[2]))
        {
            return;
        }

        (int[]? a, int[]? b, int[]? c) = ApplyRct(input, type, false, parallel, inPlace);
        JxlChannel shape = input[0];
        gi.Channels[begin] = new JxlChannel(shape.Width, shape.Height, shape.HShift, shape.VShift, a!);
        gi.Channels[begin + 1] = new JxlChannel(shape.Width, shape.Height, shape.HShift, shape.VShift, b!);
        gi.Channels[begin + 2] = new JxlChannel(shape.Width, shape.Height, shape.HShift, shape.VShift, c!);
        gi.Transforms.Add(new JxlRct(begin, type));
    }

    /// <summary>Gets the input channel each output of an RCT starts from: its channel order.</summary>
    private static (int First, int Second, int Third) RctInputs(int type)
    {
        int permutation = type / 7;
        return (permutation % 3, (permutation + 1 + (permutation / 3)) % 3, (permutation + 2 - (permutation / 3)) % 3);
    }

    /// <summary>The forward RCT (enc_rct.cc): a channel order, then one of six lifting steps or YCoCg.</summary>
    private static (int[] A, int[] B, int[] C) ApplyRct(JxlChannel[] input, int type, ParallelOptions? parallel = null) => ApplyRct(input, type, false, parallel)!;

    /// <summary>
    /// The forward RCT; with <paramref name="changedOnly"/>, an output that is only its input moved comes back
    /// <see langword="null"/>, and the others in pooled arrays (possibly longer than the channel) the caller returns.
    /// </summary>
    private static (int[]? A, int[]? B, int[]? C) ApplyRct(JxlChannel[] input, int type, bool changedOnly, ParallelOptions? parallel = null, bool inPlace = false)
    {
        int transform = type % 7;
        (int i0, int i1, int i2) = RctInputs(type);
        int[] p0 = input[i0].Data;
        int[] p1 = input[i1].Data;
        int[] p2 = input[i2].Data;
        int n = p0.Length;
        int second = transform >> 1;
        bool third = (transform & 1) != 0;
        if (changedOnly && transform != 6)
        {
            int[]? s1 = null;
            int[]? s2 = null;
            if (second != 0)
            {
                s1 = ArrayPool<int>.Shared.Rent(n);
                for (int i = 0; i < n; i++)
                {
                    s1[i] = unchecked(second == 1 ? p1[i] - p0[i] : p1[i] - ((p0[i] + p2[i]) >> 1));
                }
            }

            if (third)
            {
                s2 = ArrayPool<int>.Shared.Rent(n);
                for (int i = 0; i < n; i++)
                {
                    s2[i] = unchecked(p2[i] - p0[i]);
                }
            }

            return (null, s1, s2);
        }

        // Every sample is written below (YCoCg changes all three channels, which then come from the pool too). In place, each
        // sample's three inputs are read before its outputs are written, so the inputs' arrays take the outputs.
        int[] o0 = inPlace ? p0 : changedOnly ? ArrayPool<int>.Shared.Rent(n) : GC.AllocateUninitializedArray<int>(n);
        int[] o1 = inPlace ? p1 : changedOnly ? ArrayPool<int>.Shared.Rent(n) : GC.AllocateUninitializedArray<int>(n);
        int[] o2 = inPlace ? p2 : changedOnly ? ArrayPool<int>.Shared.Rent(n) : GC.AllocateUninitializedArray<int>(n);
        int blocks = Blocks(n, parallel);
        if (blocks > 1)
        {
            Parallel.For(0, blocks, parallel!, blk => RctBlock(p0, p1, p2, o0, o1, o2, (int)((long)n * blk / blocks), (int)((long)n * (blk + 1) / blocks), transform, second, third));
        }
        else
        {
            RctBlock(p0, p1, p2, o0, o1, o2, 0, n, transform, second, third);
        }

        return (o0, o1, o2);
    }

    private static void RctBlock(int[] p0, int[] p1, int[] p2, int[] o0, int[] o1, int[] o2, int start, int end, int transform, int second, bool third)
    {
        for (int i = start; i < end; i++)
        {
            unchecked
            {
                if (transform == 6)
                {
                    int r = p0[i];
                    int g = p1[i];
                    int b = p2[i];
                    int co = r - b;
                    int tmp = b + (co >> 1);
                    int cg = g - tmp;
                    o0[i] = tmp + (cg >> 1);
                    o1[i] = co;
                    o2[i] = cg;
                    continue;
                }

                int first = p0[i];
                int s = p1[i];
                int t = p2[i];
                s = second switch { 1 => s - first, 2 => s - ((first + t) >> 1), _ => s };
                if (third)
                {
                    t -= first;
                }

                o0[i] = first;
                o1[i] = s;
                o2[i] = t;
            }
        }
    }

    /// <summary>libjxl's EstimateCost: gradient residuals in 18 contexts by the neighbours' spread, entropy plus raw bits.</summary>
    private static float EstimateCost(JxlEncodeImage img, ParallelOptions? parallel = null) => Combine([.. img.Channels.Select(ch => ChannelCost(ch, parallel))]);

    /// <summary>Adds up channel costs as EstimateCost does: whole bits, fractions and raw bits apart, in channel order.</summary>
    private static float Combine((long Histo, float Frac, long Extra)[] costs)
    {
        long histo = 0;
        float frac = 0;
        long extra = 0;
        foreach ((long h, float f, long e) in costs)
        {
            histo += h;
            frac += f;
            extra += e;
        }

        return histo + frac + extra;
    }

    /// <summary>One channel's part of <see cref="EstimateCost"/>.</summary>
    private static (long Histo, float Frac, long Extra) ChannelCost(JxlChannel ch) => ChannelCost(ch, null);

    /// <summary>
    /// One channel's part of <see cref="EstimateCost"/>; with <paramref name="parallel"/>, a large channel's rows are counted in
    /// blocks on all threads and the counts added up after, which gives the same counts.
    /// </summary>
    private static (long Histo, float Frac, long Extra) ChannelCost(JxlChannel ch, ParallelOptions? parallel)
    {
        const int Tokens = 256;
        const int Size = 18 * Tokens;
        int w = ch.Width;
        int h = ch.Height;
        int threads = parallel is null ? 1 : parallel.MaxDegreeOfParallelism > 0 ? parallel.MaxDegreeOfParallelism : Environment.ProcessorCount;
        int blocks = threads > 1 && w > 1 && (long)w * h >= 1 << 18 ? Math.Min(2 * threads, h / 16) : 1;
        long extra = 0;
        int[] histo = ArrayPool<int>.Shared.Rent(Size);
        Array.Clear(histo, 0, Size);
        if (blocks <= 1)
        {
            extra = CountRows(ch.Data, w, 0, h, histo);
        }
        else
        {
            int[][] parts = new int[blocks][];
            long[] extras = new long[blocks];
            Parallel.For(0, blocks, parallel!, b =>
            {
                int[] part = parts[b] = ArrayPool<int>.Shared.Rent(Size);
                Array.Clear(part, 0, Size);
                extras[b] = CountRows(ch.Data, w, (int)((long)h * b / blocks), (int)((long)h * (b + 1) / blocks), part);
            });
            for (int b = 0; b < blocks; b++)
            {
                for (int i = 0; i < Size; i++)
                {
                    histo[i] += parts[b][i];
                }

                extra += extras[b];
                ArrayPool<int>.Shared.Return(parts[b]);
            }
        }

        long histoCost = 0;
        float frac = 0;
        for (int c = 0; c < 18; c++)
        {
            float f = Entropy(histo.AsSpan(c * Tokens, Tokens));
            long i = (long)f;
            histoCost += i;
            frac += f - i;
        }

        ArrayPool<int>.Shared.Return(histo);
        return (histoCost, frac, extra);
    }

    // The context of a spread: the number of cutoffs (0, 1, 3, 5, ..., 500) it is below, for spreads up to 500; entry 501 stands
    // for every larger spread.
    private static readonly byte[] SpreadContext = MakeSpreadContext();

    private static byte[] MakeSpreadContext()
    {
        ReadOnlySpan<uint> cutoffs = [0, 1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255, 392, 500];
        byte[] contextOf = new byte[502];
        for (int v = 0; v <= 500; v++)
        {
            int ctx = 0;
            foreach (uint c in cutoffs)
            {
                ctx += (uint)v < c ? 1 : 0;
            }

            contextOf[v] = (byte)ctx;
        }

        return contextOf;
    }

    /// <summary>Counts rows <paramref name="y0"/> to <paramref name="y1"/> of a channel into the histograms and gives their raw bits.</summary>
    private static long CountRows(int[] d, int w, int y0, int y1, int[] histo)
    {
        const int Tokens = 256;
        ReadOnlySpan<byte> contextOf = SpreadContext;
        long extra = 0;
        for (int y = y0; y < y1; y++)
        {
            int row = y * w;
            if (y > 0 && w > 1)
            {
                extra += CostRow(d, row, w, contextOf, histo);
                continue;
            }

            for (int x = 0; x < w; x++)
            {
                int at = row + x;
                long left = x > 0 ? d[at - 1] : y > 0 ? d[at - w] : 0;
                long top = y > 0 ? d[at - w] : left;
                long topleft = x > 0 && y > 0 ? d[at - 1 - w] : left;
                long max = Math.Max(left, Math.Max(top, topleft));
                long min = Math.Min(left, Math.Min(top, topleft));
                ulong spread = (ulong)(max - min);
                int ctx = spread <= 500 ? contextOf[(int)spread] : 0;
                long grad = Math.Clamp(top + left - topleft, min, max);
                uint v = JxlTreeLearner.PackSigned(unchecked(d[at] - (int)grad));

                // The 4, 2, 0 hybrid integer token and raw bits.
                uint tok;
                if (v < 16)
                {
                    tok = v;
                }
                else
                {
                    int n = System.Numerics.BitOperations.Log2(v);
                    tok = (uint)(16 + ((n - 4) << 2) + ((v - (1u << n)) >> (n - 2)));
                    extra += n - 2;
                }

                histo[(ctx * Tokens) + tok]++;
            }
        }

        return extra;
    }

    /// <summary>
    /// Counts a row below the first into <see cref="ChannelCost(JxlChannel, ParallelOptions?)"/>'s histograms, without branches the data would mispredict,
    /// and gives back its raw bits.
    /// </summary>
    private static long CostRow(int[] data, int row, int width, ReadOnlySpan<byte> contextOf, int[] histo)
    {
        ref int d = ref MemoryMarshal.GetArrayDataReference(data);
        ref int h = ref MemoryMarshal.GetArrayDataReference(histo);
        ref byte contexts = ref MemoryMarshal.GetReference(contextOf);
        long extra = 0;
        int up = row - width;
        for (int x = 0; x < width; x++)
        {
            // The first column's left and top-left are its top.
            long top = Unsafe.Add(ref d, up + x);
            long left = x > 0 ? Unsafe.Add(ref d, row + x - 1) : top;
            long topleft = x > 0 ? Unsafe.Add(ref d, up + x - 1) : top;
            long max = JxlBranchFree.Max(left, JxlBranchFree.Max(top, topleft));
            long min = JxlBranchFree.Min(left, JxlBranchFree.Min(top, topleft));
            int ctx = Unsafe.Add(ref contexts, (nint)JxlBranchFree.Min(max - min, 501));
            long grad = JxlBranchFree.Clamp(top + left - topleft, min, max);
            uint v = JxlTreeLearner.PackSigned(unchecked(Unsafe.Add(ref d, row + x) - (int)grad));

            // The 4, 2, 0 hybrid integer token and raw bits; values below 16 are their own token.
            int n = System.Numerics.BitOperations.Log2(v | 16);
            long large = (15L - v) >> 63;
            uint tok = (uint)(v ^ ((v ^ (uint)(16 + ((n - 4) << 2) + ((v - (1u << n)) >> (n - 2)))) & (uint)large));
            extra += (n - 2) & large;
            Unsafe.Add(ref h, (ctx * 256) + (int)tok)++;
        }

        return extra;
    }

    private static float Entropy(ReadOnlySpan<int> counts)
    {
        long total = 0;
        foreach (int c in counts)
        {
            total += c;
        }

        if (total == 0)
        {
            return 0;
        }

        float inv = 1f / total;
        float e = 0;
        foreach (int c in counts)
        {
            if (c != 0 && c != total)
            {
                e -= c * MathF.Log2(c * inv);
            }
        }

        return e;
    }

    /// <summary>
    /// Tries palettes (try_palettes): of all channels, else all but the last (RGB with alpha apart), then of each remaining
    /// channel alone when few of its values occur.
    /// </summary>
    private void TryPalettes(JxlEncodeImage gi, float channelColorsPercent)
    {
        int nbChans = gi.Channels.Count - gi.Meta;
        if (nbChans <= 0)
        {
            return;
        }

        float pixels = (float)gi.Channels[gi.Meta].Width * gi.Channels[gi.Meta].Height;
        float costBefore = _effort >= 7 ? EstimateCost(gi, _parallel) : pixels * 0.2f * gi.BitDepth * nbChans;
        int maxColors = Math.Min((int)((costBefore * 0.0005f) + (pixels / 128) + 128), 1024);
        bool did = false;
        if (nbChans > 1)
        {
            did = Palette(gi, gi.Meta, nbChans, maxColors, costBefore);
        }

        if (!did && nbChans > 3)
        {
            did = Palette(gi, gi.Meta, nbChans - 1, maxColors, costBefore);
        }

        if (channelColorsPercent <= 0)
        {
            return;
        }

        int remaining = gi.Channels.Count - gi.Meta - (did ? 1 : 0);
        int start = did ? 1 : 0;
        // Above effort 7 a palette must pay for itself; the estimate changes only when one is kept.
        float cost = _effort >= 8 ? EstimateCost(gi, _parallel) : 0;

        // The stream header counts at most 273 transforms; one is left for the color transform.
        for (int i = start; i < remaining + start && gi.Transforms.Count < 272; i++)
        {
            JxlChannel ch = gi.Channels[gi.Meta + i];
            (int min, int max) = MinMax(ch.Data, _parallel);
            long colors = (long)max - min + 1;
            int limit = (int)Math.Min(MaxPaletteColors, Math.Min(pixels / 16, channelColorsPercent / 100.0 * colors));
            if (Palette(gi, gi.Meta + i, 1, limit, cost) && _effort >= 8)
            {
                cost = EstimateCost(gi, _parallel);
            }
        }
    }

    /// <summary>The smallest and largest values; a large array in blocks on all threads.</summary>
    private static (int Min, int Max) MinMax(int[] data, ParallelOptions? parallel)
    {
        int blocks = Blocks(data.Length, parallel);
        if (blocks <= 1)
        {
            return MinMax(data);
        }

        (int Min, int Max)[] parts = new (int, int)[blocks];
        Parallel.For(0, blocks, parallel!, b =>
        {
            int start = (int)((long)data.Length * b / blocks), end = (int)((long)data.Length * (b + 1) / blocks);
            int min = int.MaxValue, max = int.MinValue;
            foreach (int v in data.AsSpan(start, end - start))
            {
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }

            parts[b] = (min, max);
        });
        return (parts.Min(m => m.Min), parts.Max(m => m.Max));
    }

    // How many blocks to split n samples into for the threads of parallel: one when it is null or n is small.
    private static int Blocks(int n, ParallelOptions? parallel)
    {
        if (parallel is null || n < 1 << 17)
        {
            return 1;
        }

        int threads = parallel.MaxDegreeOfParallelism > 0 ? parallel.MaxDegreeOfParallelism : Environment.ProcessorCount;
        return Math.Max(1, Math.Min(2 * threads, n >> 16));
    }

    private static (int Min, int Max) MinMax(int[] data)
    {
        if (data.Length == 0)
        {
            return (0, 0);
        }

        int min = int.MaxValue;
        int max = int.MinValue;
        foreach (int v in data)
        {
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }

        return (min, max);
    }

    /// <summary>
    /// Replaces channels [begin, begin + count) by palette indices when at most <paramref name="colors"/> distinct colors occur
    /// (FwdPalette, lossless): the palette becomes meta channel 0. Above effort 7 a palette that does not lower the estimate is undone.
    /// </summary>
    private bool Palette(JxlEncodeImage gi, int begin, int count, int colors, float costBefore)
    {
        if (gi.BitDepth >= 32 || colors < 2)
        {
            return false;
        }

        JxlChannel first = gi.Channels[begin];
        for (int c = 1; c < count; c++)
        {
            if (!gi.Channels[begin + c].SameShape(first))
            {
                return false;
            }
        }

        if (first.Width == 0 || first.Height == 0)
        {
            return false;
        }

        List<JxlChannel> before = [.. gi.Channels];
        int metaBefore = gi.Meta;
        bool done = count == 1 ? ChannelPalette(gi, begin, colors, _parallel) : PackedColorPalette(gi, begin, count, colors, _parallel) ?? ColorPalette(gi, begin, count, colors);
        if (!done)
        {
            return false;
        }

        if (_effort >= 8 && EstimateCost(gi, _parallel) > costBefore)
        {
            gi.Channels.Clear();
            gi.Channels.AddRange(before);
            gi.Meta = metaBefore;
            gi.Transforms.RemoveAt(gi.Transforms.Count - 1);
            return false;
        }

        return true;
    }

    /// <summary>A one-channel palette: the values that occur, in increasing order, and each sample's index among them.</summary>
    private static bool ChannelPalette(JxlEncodeImage gi, int begin, int colors, ParallelOptions? parallel)
    {
        JxlChannel ch = gi.Channels[begin];
        (int min, int max) = MinMax(ch.Data, parallel);
        long range = (long)max - min + 1;
        SortedSet<int> values = [];
        int blocks = Blocks(ch.Data.Length, parallel);
        if (range <= 1 << 16)
        {
            bool[] seen = new bool[range];
            if (blocks > 1)
            {
                // Each block marks the values it holds; one with too many has the image's answer, and so has the union.
                bool[][] parts = new bool[blocks][];
                int tooMany = 0;
                Parallel.For(0, blocks, parallel!, b =>
                {
                    bool[] mine = parts[b] = ArrayPool<bool>.Shared.Rent((int)range);
                    Array.Clear(mine, 0, (int)range);
                    int start = (int)((long)ch.Data.Length * b / blocks), end = (int)((long)ch.Data.Length * (b + 1) / blocks);
                    int found = 0;
                    for (int i = start; i < end; i++)
                    {
                        ref bool marked = ref mine[ch.Data[i] - min];
                        if (!marked)
                        {
                            marked = true;
                            if (++found > colors)
                            {
                                Volatile.Write(ref tooMany, 1);
                                return;
                            }
                        }
                    }
                });
                int union = 0;
                for (int i = 0; i < range; i++)
                {
                    foreach (bool[] part in parts)
                    {
                        if (part[i])
                        {
                            seen[i] = true;
                            union++;
                            break;
                        }
                    }
                }

                foreach (bool[] part in parts)
                {
                    ArrayPool<bool>.Shared.Return(part);
                }

                if (tooMany != 0 || union > colors)
                {
                    return false;
                }
            }
            else
            {
                int found = 0;
                foreach (int v in ch.Data)
                {
                    if (!seen[v - min])
                    {
                        seen[v - min] = true;
                        if (++found > colors)
                        {
                            return false;
                        }
                    }
                }
            }

            for (int i = 0; i < range; i++)
            {
                if (seen[i])
                {
                    values.Add(i + min);
                }
            }
        }
        else
        {
            foreach (int v in ch.Data)
            {
                if (values.Add(v) && values.Count > colors)
                {
                    return false;
                }
            }
        }

        int[] palette = [.. values];
        int[] indices = new int[ch.Data.Length];
        if (range <= 1 << 16)
        {
            int[] lookup = new int[range];
            for (int i = 0; i < palette.Length; i++)
            {
                lookup[palette[i] - min] = i;
            }

            if (blocks > 1)
            {
                Parallel.For(0, blocks, parallel!, b =>
                {
                    int start = (int)((long)indices.Length * b / blocks), end = (int)((long)indices.Length * (b + 1) / blocks);
                    for (int i = start; i < end; i++)
                    {
                        indices[i] = lookup[ch.Data[i] - min];
                    }
                });
            }
            else
            {
                for (int i = 0; i < indices.Length; i++)
                {
                    indices[i] = lookup[ch.Data[i] - min];
                }
            }
        }
        else
        {
            Dictionary<int, int> index = [];
            for (int i = 0; i < palette.Length; i++)
            {
                index[palette[i]] = i;
            }

            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = index[ch.Data[i]];
            }
        }

        JxlChannel pch = new(palette.Length, 1, -1, -1, palette);
        gi.Channels[begin] = new JxlChannel(ch.Width, ch.Height, ch.HShift, ch.VShift, indices);
        gi.Channels.Insert(0, pch);
        gi.Meta++;
        gi.Transforms.Add(new JxlPalette(begin, 1, palette.Length, 0, 0, new JxlWpParams()));
        return true;
    }

    /// <summary>
    /// A palette of several channels: colors in image order (the common ones before the rare ones, each by luma, for three
    /// channels or more), the implicit cube colors left to the decoder unless they are frequent.
    /// </summary>
    private static bool ColorPalette(JxlEncodeImage gi, int begin, int count, int colors)
    {
        JxlChannel first = gi.Channels[begin];
        int n = first.Data.Length;
        int[][] planes = [.. Enumerable.Range(0, count).Select(c => gi.Channels[begin + c].Data)];

        // The implicit colors, as the decoder makes them.
        Dictionary<ColorKey, int> implicitColors = [];
        List<int[]> implicitList = [];
        for (int k = 0; k < 64 + 125; k++)
        {
            int[] color = [.. Enumerable.Range(0, count).Select(c => ImplicitColor(k, c, gi.BitDepth))];
            implicitColors.TryAdd(new ColorKey(color), k);
            implicitList.Add(color);
        }

        HashSet<ColorKey> candidate = [];
        List<int[]> imageOrder = [];
        Dictionary<ColorKey, int> frequency = [];
        int implicitUsed = 0;
        int[] scratch = new int[count];
        for (int i = 0; i < n; i++)
        {
            for (int c = 0; c < count; c++)
            {
                scratch[c] = planes[c][i];
            }

            ColorKey key = new([.. scratch]);
            if (candidate.Add(key))
            {
                if (implicitColors.ContainsKey(key))
                {
                    implicitUsed++;
                }
                else
                {
                    imageOrder.Add(key.Values);
                    if (imageOrder.Count > colors)
                    {
                        return false;
                    }
                }
            }

            frequency[key] = frequency.GetValueOrDefault(key) + 1;
        }

        int nbColors = imageOrder.Count;
        if (nbColors + implicitUsed == 1)
        {
            return false;
        }

        // Frequent implicit colors still join the explicit palette.
        foreach (int[] color in implicitList)
        {
            if (frequency.GetValueOrDefault(new ColorKey(color)) > 10)
            {
                nbColors++;
                imageOrder.Add(color);
            }
        }

        Dictionary<ColorKey, int> inverse = [];
        for (int k = 0; k < implicitList.Count; k++)
        {
            inverse[new ColorKey(implicitList[k])] = nbColors + k;
        }

        if (count >= 3)
        {
            const float FreqThreshold = 4;
            float Luma(int[] p)
            {
                float y = (0.299f * p[0]) + (0.587f * p[1]) + (0.114f * p[2]) + 0.1f;
                if (p.Length > 3)
                {
                    y *= 1f + p[3];
                }

                return frequency.GetValueOrDefault(new ColorKey(p)) > FreqThreshold ? -y : y;
            }

            imageOrder = [.. imageOrder.OrderBy(Luma)];
        }

        int[] palette = new int[nbColors * count];
        for (int k = 0; k < imageOrder.Count; k++)
        {
            for (int c = 0; c < count; c++)
            {
                palette[(c * nbColors) + k] = imageOrder[k][c];
            }

            inverse[new ColorKey(imageOrder[k])] = k;
        }

        int[] indices = new int[n];
        for (int i = 0; i < n; i++)
        {
            for (int c = 0; c < count; c++)
            {
                scratch[c] = planes[c][i];
            }

            indices[i] = inverse[new ColorKey(scratch)];
        }

        JxlChannel pch = new(nbColors, count, -1, -1, palette);
        gi.Channels.RemoveRange(begin + 1, count - 1);
        gi.Channels[begin] = new JxlChannel(first.Width, first.Height, first.HShift, first.VShift, indices);
        gi.Channels.Insert(0, pch);
        gi.Meta++;
        gi.Transforms.Add(new JxlPalette(begin, count, nbColors, 0, 0, new JxlWpParams()));
        return true;
    }

    /// <summary>
    /// <see cref="ColorPalette"/> with each color packed into one <see langword="long"/> and the image scanned in blocks on all
    /// threads, the blocks' colors then joined in block order, which is image order; <see langword="null"/> when the colors don't
    /// fit in 63 bits.
    /// </summary>
    private static bool? PackedColorPalette(JxlEncodeImage gi, int begin, int count, int colors, ParallelOptions parallel)
    {
        JxlChannel first = gi.Channels[begin];
        int n = first.Data.Length;
        int[][] planes = [.. Enumerable.Range(0, count).Select(c => gi.Channels[begin + c].Data)];
        int[] mins = new int[count];
        int[] shifts = new int[count + 1];
        for (int c = 0; c < count; c++)
        {
            (int min, int max) = MinMax(planes[c]);
            mins[c] = min;
            long range = (long)max - min;
            shifts[c + 1] = shifts[c] + (range == 0 ? 0 : 64 - BitOperations.LeadingZeroCount((ulong)range));
            if (shifts[c + 1] > 63)
            {
                return null;
            }
        }

        // Whether a color lies in the image's ranges (no other can occur in it), and its key.
        bool Fits(ReadOnlySpan<int> color)
        {
            for (int c = 0; c < count; c++)
            {
                long v = (long)color[c] - mins[c];
                if (v < 0 || v >= 1L << (shifts[c + 1] - shifts[c]))
                {
                    return false;
                }
            }

            return true;
        }

        long Pack(ReadOnlySpan<int> color)
        {
            long key = 0;
            for (int c = 0; c < count; c++)
            {
                key |= ((long)color[c] - mins[c]) << shifts[c];
            }

            return key;
        }

        // The implicit colors, as the decoder makes them.
        HashSet<long> implicitColors = [];
        List<int[]> implicitList = [];
        for (int k = 0; k < 64 + 125; k++)
        {
            int[] color = [.. Enumerable.Range(0, count).Select(c => ImplicitColor(k, c, gi.BitDepth))];
            if (Fits(color))
            {
                implicitColors.Add(Pack(color));
            }

            implicitList.Add(color);
        }

        // Each block's colors in order of first use and how often each occurs; a block with too many explicit colors ends them all.
        // The first block goes alone, so that an image with too many colors ends there, as it would on one thread.
        const int MinBlock = 1 << 16;
        int head = Math.Min(n, MinBlock);
        int rest = Math.Max(0, Math.Min(Math.Max(1, parallel.MaxDegreeOfParallelism) * 2, (n - head) / MinBlock));
        if (rest == 0 && head < n)
        {
            rest = 1;
        }

        int blocks = 1 + rest;
        int[] bounds = new int[blocks + 1];
        bounds[1] = head;
        for (int b = 1; b <= rest; b++)
        {
            bounds[b + 1] = head + (int)((long)(n - head) * b / rest);
        }

        List<long>[] orders = new List<long>[blocks];
        Dictionary<long, int>[] counts = new Dictionary<long, int>[blocks];
        int tooMany = 0;
        void ScanBlock(int b)
        {
            int start = bounds[b], end = bounds[b + 1];
            List<long> order = [];
            Dictionary<long, int> freq = [];
            int explicitColors = 0;
            for (int i = start; i < end; i++)
            {
                long key = 0;
                for (int c = 0; c < count; c++)
                {
                    key |= ((long)planes[c][i] - mins[c]) << shifts[c];
                }

                ref int f = ref CollectionsMarshal.GetValueRefOrAddDefault(freq, key, out bool exists);
                f++;
                if (!exists)
                {
                    order.Add(key);
                    if (!implicitColors.Contains(key) && ++explicitColors > colors)
                    {
                        Volatile.Write(ref tooMany, 1);
                        return;
                    }

                    if ((order.Count & 255) == 0 && Volatile.Read(ref tooMany) != 0)
                    {
                        return;
                    }
                }
            }

            orders[b] = order;
            counts[b] = freq;
        }

        ScanBlock(0);
        if (tooMany == 0 && rest > 0)
        {
            Parallel.For(1, blocks, parallel, ScanBlock);
        }

        if (tooMany != 0)
        {
            return false;
        }

        List<long> imageOrder = [];
        Dictionary<long, int> frequency = [];
        int implicitUsed = 0;
        for (int b = 0; b < blocks; b++)
        {
            foreach (long key in orders[b])
            {
                ref int f = ref CollectionsMarshal.GetValueRefOrAddDefault(frequency, key, out bool exists);
                f += counts[b][key];
                if (exists)
                {
                    continue;
                }

                if (implicitColors.Contains(key))
                {
                    implicitUsed++;
                }
                else
                {
                    imageOrder.Add(key);
                    if (imageOrder.Count > colors)
                    {
                        return false;
                    }
                }
            }
        }

        int nbColors = imageOrder.Count;
        if (nbColors + implicitUsed == 1)
        {
            return false;
        }

        int[] Unpack(long key)
        {
            int[] color = new int[count];
            for (int c = 0; c < count; c++)
            {
                color[c] = (int)(((key >> shifts[c]) & ((1L << (shifts[c + 1] - shifts[c])) - 1)) + mins[c]);
            }

            return color;
        }

        int Frequency(int[] color) => Fits(color) ? frequency.GetValueOrDefault(Pack(color)) : 0;

        List<int[]> ordered = [.. imageOrder.Select(Unpack)];

        // Frequent implicit colors still join the explicit palette.
        foreach (int[] color in implicitList)
        {
            if (Frequency(color) > 10)
            {
                nbColors++;
                ordered.Add(color);
            }
        }

        if (count >= 3)
        {
            const float FreqThreshold = 4;
            float Luma(int[] p)
            {
                float y = (0.299f * p[0]) + (0.587f * p[1]) + (0.114f * p[2]) + 0.1f;
                if (p.Length > 3)
                {
                    y *= 1f + p[3];
                }

                return Frequency(p) > FreqThreshold ? -y : y;
            }

            ordered = [.. ordered.OrderBy(Luma)];
        }

        // Implicit color k is index nbColors + k (the last k of a repeated color), unless it is explicit.
        Dictionary<long, int> inverse = [];
        for (int k = 0; k < implicitList.Count; k++)
        {
            if (Fits(implicitList[k]))
            {
                inverse[Pack(implicitList[k])] = nbColors + k;
            }
        }

        int[] palette = new int[nbColors * count];
        for (int k = 0; k < ordered.Count; k++)
        {
            for (int c = 0; c < count; c++)
            {
                palette[(c * nbColors) + k] = ordered[k][c];
            }

            inverse[Pack(ordered[k])] = k;
        }

        int[] indices = new int[n];
        Parallel.For(0, blocks, parallel, b =>
        {
            for (int i = bounds[b]; i < bounds[b + 1]; i++)
            {
                long key = 0;
                for (int c = 0; c < count; c++)
                {
                    key |= ((long)planes[c][i] - mins[c]) << shifts[c];
                }

                indices[i] = inverse[key];
            }
        });

        JxlChannel pch = new(nbColors, count, -1, -1, palette);
        gi.Channels.RemoveRange(begin + 1, count - 1);
        gi.Channels[begin] = new JxlChannel(first.Width, first.Height, first.HShift, first.VShift, indices);
        gi.Channels.Insert(0, pch);
        gi.Meta++;
        gi.Transforms.Add(new JxlPalette(begin, count, nbColors, 0, 0, new JxlWpParams()));
        return true;
    }

    /// <summary>Gets implicit palette color <paramref name="k"/>'s channel <paramref name="c"/> (0 beyond the third) as the decoders make it.</summary>
    private static int ImplicitColor(int k, int c, int bitDepth)
    {
        if (c >= 3)
        {
            return 0;
        }

        if (k < 64)
        {
            return (((k >> (2 * c)) % 4) * ((1 << bitDepth) - 1) / 4) + (1 << Math.Max(bitDepth - 3, 0));
        }

        k -= 64;
        for (int i = 0; i < c; i++)
        {
            k /= 5;
        }

        return (k % 5) * ((1 << bitDepth) - 1) / 4;
    }

    /// <summary>Builds the tree: learned from samples at effort 4 and up, else libjxl's fixed trees.</summary>
    private List<JxlTreeNode> BuildTree()
    {
        if (_effort >= 4)
        {
            return LearnTree();
        }

        long pixels = 0;
        int bitDepth = 0;
        foreach (JxlEncodeImage img in _streams)
        {
            bitDepth = Math.Max(bitDepth, img.BitDepth);
            foreach (JxlChannel c in img.Channels)
            {
                pixels += (long)c.Width * c.Height;
            }
        }

        return _effort switch
        {
            3 => FixedTree(15, 6, pixels, bitDepth),
            2 => FixedTree(9, 5, pixels, bitDepth),
            _ => [JxlTreeNode.Leaf(5)],
        };
    }

    /// <summary>libjxl's MakeFixedTree: a balanced tree over the cutoffs of one property, shallower for small images.</summary>
    internal static List<JxlTreeNode> FixedTree(int property, int predictor, long pixels, int bitDepth)
    {
        int logPixels = pixels <= 1 ? 0 : 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)(pixels - 1));
        int minGap = logPixels < 14 ? 8 * (14 - logPixels) : 0;
        int shift = bitDepth > 11 ? Math.Min(4, bitDepth - 11) : 0;
        int mul = 1 << shift;
        List<JxlTreeNode> tree = [JxlTreeNode.Leaf(predictor)];
        Queue<(int Begin, int End, int Pos)> q = new();
        q.Enqueue((0, FixedCutoffs.Length, 0));
        while (q.Count > 0)
        {
            (int begin, int end, int pos) = q.Dequeue();
            if (begin + minGap >= end)
            {
                continue;
            }

            int split = (begin + end) / 2;
            tree[pos] = JxlTreeNode.Split(property, FixedCutoffs[split] * mul, tree.Count);
            q.Enqueue((split + 1, end, tree.Count));
            tree.Add(JxlTreeNode.Leaf(predictor));
            q.Enqueue((begin, split, tree.Count));
            tree.Add(JxlTreeNode.Leaf(predictor));
        }

        return tree;
    }

    /// <summary>Learns the tree from samples of every stream (libjxl's LearnTree, CollectPixelSamples and GatherTreeData).</summary>
    /// <summary>Learns one tree from samples of the given streams, or of every stream.</summary>
    /// <param name="only">The streams to learn from, or <see langword="null"/> for all.</param>
    /// <param name="sequential">Whether to learn on one thread, as each group does when the groups learn side by side.</param>
    /// <param name="predictorSet">The predictors to try, or <see langword="null"/> for the effort's.</param>
    /// <param name="propertySet">The properties to split on, or <see langword="null"/> for the effort's.</param>
    private List<JxlTreeNode> LearnTree(int[]? only = null, bool sequential = false, int[]? predictorSet = null, int[]? propertySet = null)
    {
        ParallelOptions parallel = sequential ? new ParallelOptions { MaxDegreeOfParallelism = 1 } : _parallel;
        // enc_modular's settings by speed tier: e8 (kitten) 10 properties, e9 and e10 (tortoise, glacier) all 16.
        int count = _effort switch { >= 9 => 16, 8 => 10, 7 => 7, 6 => 5, 5 => 4, _ => 3 };
        int maxValues = _effort switch { >= 9 => 256, 8 => 128, 7 => 96, 6 => 64, 5 => 48, _ => 32 };
        float repeats = 0.5f * _effort switch { >= 9 => 1.3f, 8 => 1.1f, 7 => 1f, 6 => 0.7f, 5 => 0.5f, _ => 0.3f };
        float threshold = 75 + (14 * (10 - _effort));
        List<int> order = [.. PropertyOrder];
        if ((_streams.Length < 30 && _effort < 9) || _chunk)
        {
            // Few groups: the group is no use as a property.
            order.RemoveAt(1);
        }

        int[] properties = propertySet ?? [.. order.Take(count)];

        // Weighted and gradient (libjxl's Best) up to e9; every predictor (Variable) at e10.
        int[] predictors = predictorSet ?? (_effort >= 10 ? [.. Enumerable.Range(0, 14)] : [6, 5]);

        List<long> groupPixels = [];
        List<long> channelPixels = [];
        int[] streams = only ?? [.. Enumerable.Range(0, _streams.Length)];
        foreach (int s in streams)
        {
            CountPixels(_streams[s], s, groupPixels, channelPixels);
        }

        // The sampled pixel values and differences, counted by value; each thread counts the streams it samples, and the counts
        // add up to the same on any number of threads.
        long[] pixelCounts = new long[(2 * JxlTreeLearner.SampleRange) + 1];
        long[] diffCounts = new long[(2 * JxlTreeLearner.SampleRange) + 1];
        Parallel.For(
            0,
            streams.Length,
            parallel,
            () => (Pixels: new long[pixelCounts.Length], Diffs: new long[diffCounts.Length]),
            (i, _, mine) =>
            {
                CollectPixelSamples(_streams[streams[i]], streams[i], repeats, mine.Pixels, mine.Diffs);
                return mine;
            },
            mine =>
            {
                lock (pixelCounts)
                {
                    for (int v = 0; v < pixelCounts.Length; v++)
                    {
                        pixelCounts[v] += mine.Pixels[v];
                        diffCounts[v] += mine.Diffs[v];
                    }
                }
            });

        int start = streams.FirstOrDefault(s => _streams[s].Channels.Count > 0, -1);
        long totalPixels = 0;
        if (start >= 0)
        {
            JxlEncodeImage first = _streams[start];
            for (int c = 0; c < first.CodedPrefix(_groupDim); c++)
            {
                totalPixels += (long)first.Channels[c].Width * first.Channels[c].Height;
            }
        }

        totalPixels = Math.Max(totalPixels, 1);
        List<(int Stream, int Channel)> units = [.. Units().Where(u => only is null || only.Contains(u.Stream))];
        // First each channel's weighted predictions, which run down the rows, and which samples the xorshift takes in each band
        // of rows; the largest channels start first, so the threads finish together.
        long Size(int u) => (long)_streams[units[u].Stream].Channels[units[u].Channel].Width * _streams[units[u].Stream].Channels[units[u].Channel].Height;
        int[] largestFirst = [.. Enumerable.Range(0, units.Count).OrderByDescending(Size)];
        GatherPlan[] plans = new GatherPlan[units.Count];
        Parallel.ForEach(Partitioner.Create(largestFirst, EnumerablePartitionerOptions.NoBuffering), parallel, u =>
        {
            (int st, int ch) = units[u];
            plans[u] = PlanTreeData(_streams[st].Channels[ch], repeats, _streams[st].Wp, _longs, _ints);
        });

        // Each channel's samples keep their place, so the learner, sized for every sample, takes the bands in any order.
        int[] at = new int[units.Count + 1];
        int[] firstBand = new int[units.Count + 1];
        for (int u = 0; u < units.Count; u++)
        {
            totalPixels += Size(u);
            at[u + 1] = at[u] + plans[u].Offsets[^1];
            firstBand[u + 1] = firstBand[u] + plans[u].Bands;
        }

        JxlTreeLearner learner = new(predictors, properties, Math.Max(1 << 10, at[^1]));
        learner.Quantize(groupPixels, channelPixels, pixelCounts, diffCounts, maxValues);
        Parallel.For(0, firstBand[^1], parallel, i =>
        {
            // The last channel whose first band is at or before i; channels with no bands share their start with the next.
            int u = Array.BinarySearch(firstBand, i);
            u = u >= 0 ? u : ~u - 1;
            while (firstBand[u + 1] <= i)
            {
                u++;
            }

            (int st, int ch) = units[u];
            GatherBand(plans[u], i - firstBand[u], ch, st, predictors, properties, learner, at[u]);
        });

        for (int u = 0; u < units.Count; u++)
        {
            if (_wpRows is not null)
            {
                _wpRows[units[u]] = plans[u].Rows;
            }
            else
            {
                ReturnWpRows(plans[u].Rows);
            }
        }

        learner.AddAll(at[^1], parallel);

        if (learner.SampleCount == 0)
        {
            return [JxlTreeNode.Leaf(predictors[0])];
        }

        float fraction = learner.SampleCount * 1f / totalPixels;
        float required = (fraction * 0.9f) + 0.1f;
        return learner.Learn(threshold * required, 1.001f, parallel.MaxDegreeOfParallelism);
    }

    /// <summary>Adds a stream's pixels, of the channels the tree samples, to its group's and each channel's count.</summary>
    private void CountPixels(JxlEncodeImage img, int stream, List<long> groupPixels, List<long> channelPixels)
    {
        while (groupPixels.Count <= stream)
        {
            groupPixels.Add(0);
        }

        while (channelPixels.Count < img.Channels.Count)
        {
            channelPixels.Add(0);
        }

        for (int i = 0; i < img.CodedPrefix(_groupDim); i++)
        {
            JxlChannel ch = img.Channels[i];
            if (ch.Width > 1 && ch.Height > 0)
            {
                long px = (long)ch.Width * ch.Height;
                groupPixels[stream] += px;
                channelPixels[i] += px;
            }
        }
    }

    /// <summary>Samples a stream's pixel values and their differences from the pixel to the left, counting them by value.</summary>
    private void CollectPixelSamples(JxlEncodeImage img, int stream, float repeats, long[] pixelCounts, long[] diffCounts)
    {
        JxlRng rng = new((ulong)stream);
        float fraction = Math.Min(repeats * 0.1f, 0.99f);
        float dist = (float)(1.0 / Math.Log(1 - fraction));
        List<int> ids = [];
        int prefix = img.CodedPrefix(_groupDim);
        for (int i = 0; i < prefix; i++)
        {
            JxlChannel ch = img.Channels[i];
            if (ch.Width <= 1 || ch.Height == 0)
            {
                continue;
            }

            ids.Add(i);
        }

        if (ids.Count == 0)
        {
            return;
        }

        int k = 0;
        int y = 0;
        int x = 0;
        bool Advance(uint amount)
        {
            x += (int)amount;
            while (x >= img.Channels[ids[k]].Width)
            {
                x -= img.Channels[ids[k]].Width;
                y++;
                if (y == img.Channels[ids[k]].Height)
                {
                    k++;
                    y = 0;
                    if (k >= ids.Count)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        if (!Advance(rng.Geometric(dist)))
        {
            return;
        }

        while (k < ids.Count)
        {
            JxlChannel ch = img.Channels[ids[k]];
            int row = y * ch.Width;
            int xp = x == 0 ? 1 : x - 1;
            pixelCounts[Math.Clamp(ch.Data[row + x], -JxlTreeLearner.SampleRange, JxlTreeLearner.SampleRange) + JxlTreeLearner.SampleRange]++;
            diffCounts[Math.Clamp(unchecked(ch.Data[row + x] - ch.Data[row + xp]), -JxlTreeLearner.SampleRange, JxlTreeLearner.SampleRange) + JxlTreeLearner.SampleRange]++;
            if (!Advance(rng.Geometric(dist) + 1))
            {
                break;
            }
        }
    }

    /// <summary>
    /// What the tree samples of one channel: the weighted predictions of every sample, and for each band of rows the xorshift's
    /// state at its start and the samples taken before it (the last entry the channel's count).
    /// </summary>
    private sealed record GatherPlan(JxlChannel Channel, WpRows Rows, int BandRows, int Bands, ulong Threshold, ulong[] State, int[] Offsets);

    // The samples a band of rows holds, about: enough that a band is worth a thread's while, few enough to share the work out.
    private const int GatherBandPixels = 8192;

    /// <summary>Arrays handed back for reuse within one encode; one too short for a request is dropped.</summary>
    private sealed class Reuse<T>
    {
        private readonly System.Collections.Concurrent.ConcurrentBag<T[]> _kept = [];

        internal T[] Rent(int length)
        {
            while (_kept.TryTake(out T[]? a))
            {
                if (a.Length >= length)
                {
                    return a;
                }
            }

            return new T[length];
        }

        internal void Return(T[]? a)
        {
            if (a is { Length: > 0 })
            {
                _kept.Add(a);
            }
        }
    }

    private void ReturnWpRows(WpRows? rows)
    {
        if (rows is not null)
        {
            _longs.Return(rows.Prediction);
            _ints.Return(rows.MaxError);
        }
    }

    /// <summary>
    /// Plans the samples of one channel that libjxl's GatherTreeData takes with its xorshift: runs the weighted predictor down
    /// the rows and the xorshift over every sample, keeping its state at the start of each band of rows.
    /// </summary>
    private static GatherPlan PlanTreeData(JxlChannel ch, float repeats, JxlWpParams wpParams, Reuse<long> longs, Reuse<int> ints)
    {
        int width = ch.Width;
        int height = ch.Height;
        double fraction = Math.Min(1.0f, repeats);
        if (fraction > 0)
        {
            fraction = Math.Max(fraction, Math.Min(1.0, 1024.0 / ((double)width * height)));
        }

        ulong threshold = (ulong)((ulong.MaxValue >> 32) * fraction);
        JxlWeightedPredictor wp = new(width, wpParams);
        WpRows rows = new(longs.Rent(width * height), ints.Rent(width * height));
        for (int y = 0; y < height; y++)
        {
            wp.Row(ch.Data, y, rows.Prediction.AsSpan(y * width, width), rows.MaxError.AsSpan(y * width, width));
        }

        int bandRows = Math.Max(1, GatherBandPixels / Math.Max(1, width));
        int bands = width == 0 ? 0 : (height + bandRows - 1) / bandRows;
        ulong[] state = new ulong[2 * bands];
        int[] offsets = new int[bands + 1];
        ulong s0 = 0x94D049BB133111EB;
        ulong s1 = 0xBF58476D1CE4E5B9;
        int count = 0;
        for (int band = 0; band < bands; band++)
        {
            state[2 * band] = s0;
            state[(2 * band) + 1] = s1;
            offsets[band] = count;
            int pixels = (Math.Min(height, (band + 1) * bandRows) - (band * bandRows)) * width;
            for (int i = 0; i < pixels; i++)
            {
                ulong a = s0;
                ulong b = s1;
                ulong bits = a + b;
                s0 = b;
                a ^= a << 23;
                a ^= b ^ (a >> 18) ^ (b >> 5);
                s1 = a;
                if ((bits >> 32) <= threshold)
                {
                    count++;
                }
            }
        }

        offsets[bands] = count;
        return new GatherPlan(ch, rows, bandRows, bands, threshold, state, offsets);
    }

    /// <summary>
    /// Gives the learner the samples of one band of rows, at the places the plan keeps for them after <paramref name="at"/>:
    /// each sample's value, properties and predictions.
    /// </summary>
    private static void GatherBand(GatherPlan plan, int band, int c, int stream, int[] predictors, int[] properties, JxlTreeLearner learner, int at)
    {
        JxlChannel ch = plan.Channel;
        int width = ch.Width;
        int[] d = ch.Data;
        Span<int> props = stackalloc int[16];
        Span<long> near = stackalloc long[8];
        Span<int> chosen = stackalloc int[properties.Length];
        Span<long> predictions = stackalloc long[predictors.Length];
        props[0] = c;
        props[1] = stream;
        ulong threshold = plan.Threshold;
        ulong s0 = plan.State[2 * band];
        ulong s1 = plan.State[(2 * band) + 1];
        int n = at + plan.Offsets[band];
        int end = Math.Min(ch.Height, (band + 1) * plan.BandRows);
        for (int y = band * plan.BandRows; y < end; y++)
        {
            props[2] = y;
            int row = y * width;
            ReadOnlySpan<long> wpRow = plan.Rows.Prediction.AsSpan(row, width);
            ReadOnlySpan<int> errorRow = plan.Rows.MaxError.AsSpan(row, width);
            for (int x = 0; x < width; x++)
            {
                ulong a = s0;
                ulong b = s1;
                ulong bits = a + b;
                s0 = b;
                a ^= a << 23;
                a ^= b ^ (a >> 18) ^ (b >> 5);
                s1 = a;
                if ((bits >> 32) > threshold)
                {
                    continue;
                }

                // Entry 9 carries the gradient of the sample to the left, as working along the row would leave it.
                props[9] = x == 0 ? 0 : Gradient(d, width, x - 1, y, row);
                Compute(d, width, x, y, row, props, near, wpRow[x], errorRow[x], false);
                for (int k = 0; k < chosen.Length; k++)
                {
                    chosen[k] = props[properties[k]];
                }

                for (int k = 0; k < predictions.Length; k++)
                {
                    predictions[k] = JxlModularDecoder.Predict(predictors[k], (int)near[1], (int)near[2], (int)near[3], (int)near[4], (int)near[5], (int)near[6], (int)near[7], near[0]);
                }

                learner.Set(n++, d[row + x], chosen, predictions);
            }
        }
    }

    /// <summary>The gradient W + N - NW of sample (x, y), as <see cref="Compute"/> leaves it in entry 9.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Gradient(int[] d, int width, int x, int y, int row)
    {
        int at = row + x;
        int w = x > 0 ? d[at - 1] : y > 0 ? d[at - width] : 0;
        int n = y > 0 ? d[at - width] : w;
        int nw = x > 0 && y > 0 ? d[at - width - 1] : w;
        return unchecked(w + n - nw);
    }

    /// <summary>
    /// Works out the properties (H.4.1) of sample (x, y) into <paramref name="p"/>, whose channel, stream and row entries the
    /// caller sets and whose entry 9 carries the previous sample's gradient, and every predictor's prediction.
    /// </summary>
    private static void Compute(int[] d, int width, int x, int y, int row, Span<int> p, Span<long> preds, long wpPrediction, int maxError, bool all)
    {
        int at = row + x;
        int w = x > 0 ? d[at - 1] : y > 0 ? d[at - width] : 0;
        int n = y > 0 ? d[at - width] : w;
        int nw = x > 0 && y > 0 ? d[at - width - 1] : w;
        int ne = x + 1 < width && y > 0 ? d[at - width + 1] : n;
        int ww = x > 1 ? d[at - 2] : w;
        int nn = y > 1 ? d[at - (2 * width)] : n;
        int nee = x + 2 < width && y > 0 ? d[at - width + 2] : ne;
        unchecked
        {
            p[3] = x;
            p[4] = (int)(uint)Math.Abs((long)n);
            p[5] = (int)(uint)Math.Abs((long)w);
            p[6] = n;
            p[7] = w;
            p[8] = w - p[9];
            p[9] = w + n - nw;
            p[10] = w - nw;
            p[11] = nw - n;
            p[12] = n - ne;
            p[13] = n - nn;
            p[14] = w - ww;
        }

        p[15] = maxError;

        if (all)
        {
            for (int k = 0; k < 14; k++)
            {
                preds[k] = JxlModularDecoder.Predict(k, w, n, nw, ne, nn, ww, nee, wpPrediction);
            }
        }
        else
        {
            preds[0] = wpPrediction;
            preds[1] = w;
            preds[2] = n;
            preds[3] = nw;
            preds[4] = ne;
            preds[5] = nn;
            preds[6] = ww;
            preds[7] = nee;
        }
    }

    /// <summary>
    /// Writes the tree's tokens in breadth-first order (TokenizeTree) and gives it back as the decoder will lay it out: each
    /// node's property (−1 for a leaf), split value, children, predictor and leaf context.
    /// </summary>
    internal static (int[] Property, int[] Value, int[] Left, int[] Right, int[] Predictor, int[] Context) TokenizeTree(List<JxlTreeNode> tree, List<JxlToken> tokens) => TokenizeTree(tree, tokens, null);

    /// <summary>Tokenizes the tree as <see cref="TokenizeTree(List{JxlTreeNode}, List{JxlToken})"/>, also giving each node's residual multiplier.</summary>
    internal static (int[] Property, int[] Value, int[] Left, int[] Right, int[] Predictor, int[] Context) TokenizeTree(List<JxlTreeNode> tree, List<JxlToken> tokens, List<int>? multipliers)
    {
        List<int> property = [];
        List<int> value = [];
        List<int> left = [];
        List<int> right = [];
        List<int> predictor = [];
        List<int> context = [];
        Queue<int> q = new();
        q.Enqueue(0);
        int leaves = 0;
        while (q.Count > 0)
        {
            int cur = q.Dequeue();
            JxlTreeNode node = tree[cur];
            tokens.Add(new JxlToken(1, (uint)(node.Property + 1)));
            if (node.Property < 0)
            {
                tokens.Add(new JxlToken(2, (uint)node.Predictor));
                tokens.Add(new JxlToken(3, 0));

                // The multiplier is (mul_bits + 1) << mul_log.
                int mul = Math.Max(1, node.Multiplier);
                int log = System.Numerics.BitOperations.TrailingZeroCount(mul);
                tokens.Add(new JxlToken(4, (uint)log));
                tokens.Add(new JxlToken(5, (uint)((mul >> log) - 1)));
                multipliers?.Add(mul);
                property.Add(-1);
                value.Add(0);
                left.Add(0);
                right.Add(0);
                predictor.Add(node.Predictor);
                context.Add(leaves++);
                continue;
            }

            property.Add(node.Property);
            value.Add(node.SplitValue);
            left.Add(property.Count + q.Count);
            right.Add(property.Count + q.Count + 1);
            predictor.Add(0);
            context.Add(-1);
            multipliers?.Add(1);
            q.Enqueue(node.Left);
            q.Enqueue(node.Right);
            tokens.Add(new JxlToken(0, JxlTreeLearner.PackSigned(node.SplitValue)));
        }

        return ([.. property], [.. value], [.. left], [.. right], [.. predictor], [.. context]);
    }

    /// <summary>Gets each stream's coded channels that have samples, in coding order: the units tokens and samples are made in.</summary>
    private List<(int Stream, int Channel)> Units()
    {
        List<(int, int)> units = [];
        for (int s = 0; s < _streams.Length; s++)
        {
            JxlEncodeImage img = _streams[s];
            int prefix = img.CodedPrefix(_groupDim);
            for (int c = 0; c < prefix; c++)
            {
                if (img.Channels[c].Width > 0 && img.Channels[c].Height > 0)
                {
                    units.Add((s, c));
                }
            }
        }

        return units;
    }

    /// <summary>Takes the weighted predictor's rows tree learning kept for a channel, if it kept them.</summary>
    private WpRows? TakeWpRows(int stream, int channel) => _wpRows is { } kept && kept.TryRemove((stream, channel), out WpRows? rows) ? rows : null;

    /// <summary>The weighted predictor's prediction and max error (property 15) for each sample of a channel, or of one row.</summary>
    internal sealed record WpRows(long[] Prediction, int[] MaxError);

    /// <summary>Codes one channel as residual tokens through the tree (ModularCompress's per-channel loop).</summary>
    internal static List<JxlToken> Tokenize(JxlChannel ch, int c, int stream, int[] property, int[] value, int[] left, int[] right, int[] predictor, int[] context, bool usesWp, int[]? multiplier = null, JxlWpParams? wpParams = null, WpRows? wpRows = null)
    {
        List<JxlToken> tokens = new(ch.Width * ch.Height);
        CollectionsMarshal.SetCount(tokens, ch.Width * ch.Height);
        Tokenize(CollectionsMarshal.AsSpan(tokens), ch, c, stream, property, value, left, right, predictor, context, usesWp, multiplier, wpParams, wpRows);
        return tokens;
    }

    /// <summary>Codes one channel as residual tokens through the tree into <paramref name="output"/>, one token a sample.</summary>
    private static void Tokenize(Span<JxlToken> output, JxlChannel ch, int c, int stream, int[] property, int[] value, int[] left, int[] right, int[] predictor, int[] context, bool usesWp, int[]? multiplier, JxlWpParams? wpParams, WpRows? wpRows)
    {
        if (SingleProperty(property, value, left, right, c, stream, out int only, out int range) is int[] lut)
        {
            TokenizeLookup(output, ch, only, lut, range, predictor, context, multiplier, wpParams);
            return;
        }

        Span<int> props = stackalloc int[16];
        Span<long> near = stackalloc long[8];
        int width = ch.Width;
        int[] d = ch.Data;
        // The predictions tree learning kept, or a row at a time.
        bool kept = usesWp && wpRows is not null;
        JxlWeightedPredictor? wp = usesWp && !kept ? new JxlWeightedPredictor(width, wpParams ?? new JxlWpParams()) : null;
        WpRows rows = kept ? wpRows! : new(new long[width], new int[width]);
        props[0] = c;
        props[1] = stream;
        for (int y = 0; y < ch.Height; y++)
        {
            props[2] = y;
            props[9] = 0;
            int row = y * width;
            Span<long> wpRow = rows.Prediction.AsSpan(kept ? row : 0, width);
            Span<int> errorRow = rows.MaxError.AsSpan(kept ? row : 0, width);
            wp?.Row(d, y, wpRow, errorRow);
            for (int x = 0; x < width; x++)
            {
                Compute(d, width, x, y, row, props, near, wpRow[x], errorRow[x], false);
                int node = 0;
                while (property[node] >= 0)
                {
                    node = props[property[node]] > value[node] ? left[node] : right[node];
                }

                long guess = JxlModularDecoder.Predict(predictor[node], (int)near[1], (int)near[2], (int)near[3], (int)near[4], (int)near[5], (int)near[6], (int)near[7], near[0]);
                int residual = unchecked(d[row + x] - (int)guess);
                if (multiplier is not null && multiplier[node] > 1)
                {
                    residual /= multiplier[node];
                }

                output[row + x] = new JxlToken(context[node], JxlTreeLearner.PackSigned(residual));
            }
        }
    }

    /// <summary>
    /// Gets, when the tree's decisions for this channel and stream test only the gradient (9) or the WP error (15), the leaf
    /// for each value of that property from −range to range − 1, values beyond taking the nearest end (as libjxl's
    /// TreeToLookupTable, with the range widened to the split values).
    /// </summary>
    private static int[]? SingleProperty(int[] property, int[] value, int[] left, int[] right, int c, int stream, out int only, out int range)
    {
        only = -1;
        range = 512;
        Stack<int> pending = new();
        pending.Push(0);
        while (pending.Count > 0)
        {
            int n = pending.Pop();
            int p = property[n];
            if (p < 0)
            {
                continue;
            }

            if (p is 0 or 1)
            {
                pending.Push((p == 0 ? c : stream) > value[n] ? left[n] : right[n]);
                continue;
            }

            if (p is not (9 or 15) || (only >= 0 && only != p) || Math.Abs((long)value[n]) > 1 << 15)
            {
                return null;
            }

            only = p;
            range = Math.Max(range, Math.Abs(value[n]) + 2);
            pending.Push(left[n]);
            pending.Push(right[n]);
        }

        if (only < 0)
        {
            only = 9;
        }

        int[] lut = new int[2 * range];
        for (int v = -range; v < range; v++)
        {
            int n = 0;
            while (property[n] >= 0)
            {
                int pv = property[n] switch { 0 => c, 1 => stream, _ => v };
                n = pv > value[n] ? left[n] : right[n];
            }

            lut[v + range] = n;
        }

        return lut;
    }

    /// <summary>Codes one channel through a lookup table on one property, as libjxl's gradient-only and WP-only paths do.</summary>
    private static void TokenizeLookup(Span<JxlToken> output, JxlChannel ch, int only, int[] lut, int range, int[] predictor, int[] context, int[]? multiplier, JxlWpParams? wpParams)
    {
        int width = ch.Width;
        int height = ch.Height;
        int[] d = ch.Data;
        bool usesWp = only == 15 || lut.Any(leaf => predictor[leaf] == 6);
        JxlWeightedPredictor? wp = usesWp ? new JxlWeightedPredictor(width, wpParams ?? new JxlWpParams()) : null;
        bool gradient = wp is null && lut.All(leaf => predictor[leaf] == 5 && (multiplier is null || multiplier[leaf] <= 1));
        if (wp is not null && only == 15 && lut.All(leaf => predictor[leaf] == 6 && (multiplier is null || multiplier[leaf] <= 1)))
        {
            // Every leaf predicts with the WP and splits only on its largest error: each token straight from the WP row.
            for (int y = 0; y < height; y++)
            {
                WpTokens sink = new(d, y * width, lut, range, context, output);
                wp.Row(d, y, ref sink);
            }

            return;
        }

        long[] wpRow = wp is null ? [] : new long[width];
        int[] errorRow = wp is null ? [] : new int[width];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            if (gradient && y > 0 && width > 1)
            {
                GradientRow(d, row, width, lut, range, context, output);
                continue;
            }

            wp?.Row(d, y, wpRow, errorRow);

            for (int x = 0; x < width; x++)
            {
                int at = row + x;
                int w = x > 0 ? d[at - 1] : y > 0 ? d[at - width] : 0;
                int n = y > 0 ? d[at - width] : w;
                int nw = x > 0 && y > 0 ? d[at - width - 1] : w;
                int ne = x + 1 < width && y > 0 ? d[at - width + 1] : n;
                int nn = y > 1 ? d[at - (2 * width)] : n;
                long wpPrediction = wp is null ? 0 : wpRow[x];
                int v = only == 15 ? errorRow[x] : unchecked(w + n - nw);
                int leaf = lut[Math.Clamp(v, -range, range - 1) + range];
                int pr = predictor[leaf];
                long guess;
                if (pr == 5)
                {
                    long grad = (long)n + w - nw;
                    guess = Math.Clamp(grad, Math.Min(w, n), Math.Max(w, n));
                }
                else
                {
                    int ww = x > 1 ? d[at - 2] : w;
                    int nee = x + 2 < width && y > 0 ? d[at - width + 2] : ne;
                    guess = JxlModularDecoder.Predict(pr, w, n, nw, ne, nn, ww, nee, wpPrediction);
                }

                int residual = unchecked(d[at] - (int)guess);
                if (multiplier is not null && multiplier[leaf] > 1)
                {
                    residual /= multiplier[leaf];
                }

                output[at] = new JxlToken(context[leaf], JxlTreeLearner.PackSigned(residual));
            }
        }
    }

    /// <summary>The tokens of a row whose leaves all use the WP and test only its largest error, as the loop in TokenizeLookup makes them.</summary>
    private ref struct WpTokens(int[] data, int row, int[] lut, int range, int[] context, Span<JxlToken> output) : JxlWeightedPredictor.IRowSink
    {
        private readonly Span<JxlToken> _output = output;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void Put(int x, long prediction, int maxError)
        {
            int leaf = lut[Math.Clamp(maxError, -range, range - 1) + range];
            long guess = (prediction + 3) >> 3;
            _output[row + x] = new JxlToken(context[leaf], JxlTreeLearner.PackSigned(unchecked(data[row + x] - (int)guess)));
        }
    }

    /// <summary>
    /// Codes a row below the first of a channel whose tree leaves all use the gradient predictor and test only the gradient
    /// property (effort 2 and the gradient-only lookup).
    /// </summary>
    private static void GradientRow(int[] data, int row, int width, int[] lut, int range, int[] context, Span<JxlToken> output)
    {
        ref int d = ref MemoryMarshal.GetArrayDataReference(data);
        ref int leaves = ref MemoryMarshal.GetArrayDataReference(lut);
        ref int contexts = ref MemoryMarshal.GetArrayDataReference(context);
        ref JxlToken o = ref MemoryMarshal.GetReference(output);
        int up = row - width;

        // The first column: west is north and so is north-west.
        int n0 = Unsafe.Add(ref d, up);
        int l0 = Unsafe.Add(ref leaves, Math.Clamp(n0, -range, range - 1) + range);
        Unsafe.Add(ref o, row) = new JxlToken(Unsafe.Add(ref contexts, l0), JxlTreeLearner.PackSigned(unchecked(Unsafe.Add(ref d, row) - n0)));
        for (int x = 1; x < width; x++)
        {
            int w = Unsafe.Add(ref d, row + x - 1);
            int n = Unsafe.Add(ref d, up + x);
            int nw = Unsafe.Add(ref d, up + x - 1);
            int v = unchecked(w + n - nw);
            int leaf = Unsafe.Add(ref leaves, Math.Clamp(v, -range, range - 1) + range);
            long grad = (long)n + w - nw;
            long guess = Math.Clamp(grad, Math.Min(w, n), Math.Max(w, n));
            Unsafe.Add(ref o, row + x) = new JxlToken(Unsafe.Add(ref contexts, leaf), JxlTreeLearner.PackSigned(unchecked(Unsafe.Add(ref d, row + x) - (int)guess)));
        }
    }

    /// <summary>A color's channel values, compared by value.</summary>
    private readonly struct ColorKey(int[] values) : IEquatable<ColorKey>
    {
        internal int[] Values { get; } = values;

        public bool Equals(ColorKey other) => Values.AsSpan().SequenceEqual(other.Values);

        public override bool Equals(object? obj) => obj is ColorKey k && Equals(k);

        public override int GetHashCode()
        {
            HashCode h = default;
            foreach (int v in Values)
            {
                h.Add(v);
            }

            return h.ToHashCode();
        }
    }
}

/// <summary>libjxl's Rng (xorshift128+), for the same sample positions.</summary>
internal struct JxlRng(ulong seed)
{
    private ulong _s0 = 0x94D049BB133111EB;
    private ulong _s1 = 0xBF58476D1CE4E5B9 + seed;

    internal ulong Next()
    {
        ulong a = _s0;
        ulong b = _s1;
        ulong bits = a + b;
        _s0 = b;
        a ^= a << 23;
        a ^= b ^ (a >> 18) ^ (b >> 5);
        _s1 = a;
        return bits;
    }

    internal uint Geometric(float invLog1mp)
    {
        uint u = (uint)(Next() >> (64 - 23)) | 0x3F800000;
        float f = BitConverter.UInt32BitsToSingle(u) - 1.0f;
        return (uint)(MathF.Log(1 - f) * invLog1mp);
    }
}
