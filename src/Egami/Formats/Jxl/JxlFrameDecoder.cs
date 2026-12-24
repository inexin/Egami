namespace Egami.Formats.Jxl;

/// <summary>A decoded frame: Modular channels as coded, and for VarDCT frames the color planes, before filters and color conversion.</summary>
internal sealed class JxlFrameChannels
{
    internal JxlFrameChannels(int width, int height, List<JxlChannel> channels, int colorChannels, int extraStart)
    {
        Width = width;
        Height = height;
        Channels = channels;
        ColorChannels = colorChannels;
        ExtraStart = extraStart;
    }

    /// <summary>Gets the frame's coded width (before upsampling).</summary>
    internal int Width { get; }

    internal int Height { get; }

    /// <summary>Gets the Modular channels: the color channels (one or three, Modular frames only) then the extra channels.</summary>
    internal List<JxlChannel> Channels { get; }

    internal int ColorChannels { get; }

    /// <summary>Gets the index of the first extra channel in <see cref="Channels"/>.</summary>
    internal int ExtraStart { get; }

    /// <summary>Gets a VarDCT frame's three color planes (X, Y, B; or Cb, Y, Cr), at block-padded size, or <see langword="null"/>.</summary>
    internal float[][]? ColorPlanes { get; init; }

    /// <summary>Gets whether <see cref="ColorPlanes"/> already had the restoration filters (Gaborish, EPF), from <see cref="JxlGroupPipeline"/>.</summary>
    internal bool Filtered { get; init; }

    /// <summary>Gets the row stride of each of <see cref="ColorPlanes"/>.</summary>
    internal int[] ColorStrides { get; init; } = [];

    /// <summary>Gets the LF dequantization multipliers (X, Y, B), which convert Modular XYB samples.</summary>
    internal float[] LfDequant { get; init; } = [1f / 32, 1f / 4, 1f / 2];

    /// <summary>Gets the VarDCT state, for the EPF sigmas and JPEG reconstruction.</summary>
    internal JxlVarDct? VarDct { get; init; }

    /// <summary>Gets the frame's patches, or <see langword="null"/>.</summary>
    internal JxlPatch[]? Patches { get; init; }

    internal JxlSplines? Splines { get; init; }

    /// <summary>Gets the noise intensity table, or <see langword="null"/> when the frame has no noise.</summary>
    internal float[]? Noise { get; init; }

    /// <summary>Gets the X and B correlation with Y that splines and noise use: the VarDCT one, or 0 and 1.</summary>
    internal (float X, float B) Correlation => (VarDct?.Global.BaseCorrelationX ?? 0, VarDct?.Global.BaseCorrelationB ?? 1);
}

/// <summary>
/// Decodes a frame's sections (Annex F, G): LF global, the LF groups, HF global and the pass groups, in TOC order, for Modular
/// frames. Translated from jxl-oxide's jxl-frame and jxl-modular crates (see THIRD-PARTY-NOTICES).
/// </summary>
internal sealed class JxlFrameDecoder
{
    private readonly byte[] _codestream;
    private readonly JxlImageHeader _image;
    private readonly JxlFrameHeader _frame;
    private readonly JxlToc _toc;
    private readonly long _offset;
    private readonly SafetyLimits _limits;
    private JxlBitReader? _single;
    private int _decodedGroups;

    // What LF global and the LF groups leave for the passes.
    private JxlBitReader? _lfGlobal;
    private JxlPatch[]? _patches;
    private JxlSplines? _splines;
    private float[]? _noise;
    private float[] _lfDequant = [1f / 32, 1f / 4, 1f / 2];
    private JxlVarDct? _varDct;
    private JxlModularImage? _global;
    private int _colorChannels;
    private int _extraStart;
    private int _prefix;
    private int[]? _passOfShift;
    private bool _lfDecoded;

    // For JxlGroupPipeline: whether the pass groups were decoded into coefficient planes first, how many passes of each group
    // arrived, whether HF global did, and the LF image upsampled for the groups that show it.
    private bool _keep;
    private int[] _done = [];
    private bool _hfGlobal = true;
    private float[][]? _lfUp;

    internal JxlFrameDecoder(byte[] codestream, JxlImageHeader image, JxlFrameHeader frame, JxlToc toc, long offset, SafetyLimits limits)
    {
        _codestream = codestream;
        _image = image;
        _frame = frame;
        _toc = toc;
        _offset = offset;
        _limits = limits;
    }

    /// <summary>
    /// Gets the bytes of the whole-frame integer planes <see cref="Decode(float[][])"/> allocates: a Modular frame's color and
    /// every frame's extra channels, at four bytes a sample. One copy is counted, for the memory budget.
    /// </summary>
    internal long PlaneBytes
    {
        get
        {
            (long width, long height) = _frame.CodedSize;
            int color = !_frame.Modular ? 0 : !_image.XybEncoded && !_frame.YCbCr && _image.ColorChannels == 1 ? 1 : 3;
            return width * height * (color + _image.ExtraChannels.Count) * sizeof(int);
        }
    }

    /// <summary>Gets the global MA tree, or <see langword="null"/>.</summary>
    internal JxlTree? GlobalTree { get; private set; }

    /// <summary>Gets how many threads the groups may decode on.</summary>
    internal JxlParallel Parallel { get; init; } = JxlParallel.Single;

    /// <summary>
    /// Gets the part of the frame that is needed (x0, y0, x1, y1 in coded pixels, filter borders included), or <see langword="null"/>
    /// for all of it; the groups outside it are not decoded (design question 10) and their samples are left 0.
    /// </summary>
    internal (int X0, int Y0, int X1, int Y1)? Needed { get; init; }

    /// <summary>Gets a value indicating whether a VarDCT frame stops at its coefficients, for JPEG reconstruction.</summary>
    internal bool CoefficientsOnly { get; init; }

    /// <summary>
    /// Gets how many bytes of the codestream have arrived, for a partly downloaded file (design of PR D), or
    /// <see cref="long.MaxValue"/> when all have. Sections that have not arrived whole are left out: a Modular frame keeps zeros
    /// there, a VarDCT frame shows its LF image upsampled in the groups that have no pass yet. A frame whose LF global section
    /// or any LF group has not arrived throws <see cref="JxlNotArrivedException"/>, as libjxl shows nothing of it yet.
    /// </summary>
    internal long Arrived { get; init; } = long.MaxValue;

    /// <summary>Gets a value indicating whether a VarDCT frame's color planes skip the restoration filters, for the encoder's reconstruction.</summary>
    internal bool Unfiltered { get; init; }

    /// <summary>Gets whether every section of the frame was decoded; false when <see cref="Arrived"/> left some out.</summary>
    internal bool Complete { get; private set; } = true;

    /// <summary>Gets how many pass groups (of all passes) were decoded, and how many the frame has.</summary>
    internal (int Decoded, int Total) PassGroups => (_decodedGroups, _frame.Passes * (int)_frame.Groups);

    /// <summary>Decodes the whole frame; <paramref name="lfFrame"/> is the LF frame's X, Y and B when the frame uses one.</summary>
    internal JxlFrameChannels Decode(float[][]? lfFrame) => Decode(lfFrame, lfOnly: false);

    /// <summary>
    /// Decodes the frame; with <paramref name="lfOnly"/>, a VarDCT frame stops after its LF groups and gives its LF image (1:8)
    /// as the color planes.
    /// </summary>
    internal JxlFrameChannels Decode(float[][]? lfFrame, bool lfOnly)
    {
        DecodeLf(lfFrame, keepCoefficients: lfOnly || !Direct);
        JxlVarDct? varDct = _varDct;
        (long w, long h) = _frame.CodedSize;
        if (lfOnly && varDct is not null)
        {
            int lw = (int)Ceil(w, 8);
            int lh = (int)Ceil(h, 8);
            return new JxlFrameChannels(lw, lh, _global!.Channels, 3, _extraStart)
            {
                ColorPlanes = varDct.LfImage(),
                ColorStrides = [lw, lw, lw],
                LfDequant = _lfDequant,
                VarDct = varDct,
            };
        }

        return DecodePasses(lfFrame);
    }

    /// <summary>
    /// Decodes a VarDCT frame up to its pass groups for <see cref="JxlGroupPipeline"/>: LF global and the LF groups (unless
    /// <see cref="Decode(float[][], bool)"/> already did), HF global, and the LF prepared (from <paramref name="lfFrame"/> when
    /// the frame uses an LF frame), so that <see cref="DecodeGroupPixels"/> can take each group to pixels. A single-pass frame
    /// decoded whole has no frame-wide coefficient planes, as each group decodes straight to pixels; a frame of several passes,
    /// a region or a partial file decodes every pass that arrived into them here, as the passes add to the same coefficients.
    /// </summary>
    internal JxlVarDct BeginGroups(float[][]? lfFrame)
    {
        if (!_lfDecoded)
        {
            DecodeLf(lfFrame, keepCoefficients: !Direct);
        }

        JxlVarDct varDct = _varDct!;
        int lfGroups = (int)_frame.LfGroups;
        _keep = !Direct;
        _hfGlobal = Has(1 + lfGroups);
        if (_hfGlobal)
        {
            varDct.ReadHfGlobal(Section(1 + lfGroups), GlobalTree, lfGroups, (int)_frame.Groups);
        }

        if (_keep)
        {
            // How many passes of each group were decoded: a pass group comes after the group's earlier passes only.
            _done = new int[_frame.Groups];
            DecodeAllPasses(_done, _hfGlobal);
            if (_done.Any(d => d < _frame.Passes) && Arrived != long.MaxValue)
            {
                Complete = false;
            }
        }

        varDct.PrepareDirect((_frame.Flags & 0x20) != 0 ? lfFrame : null);
        if (!Complete)
        {
            // As libjxl's progressive flush: the groups with no pass yet show the LF image upsampled 8 times.
            int lw = (int)Ceil(_frame.CodedSize.Item1, 8);
            int lh = (int)Ceil(_frame.CodedSize.Item2, 8);
            _lfUp = [.. varDct.PreparedLfImage().Select(p => JxlFilters.Upsample(p, lw, lh, lw, 8, _image, Parallel))];
        }

        JxlStageTimes.Lap(JxlStage.Dequantize);
        return varDct;
    }

    /// <summary>Gets how many threads the pass groups may decode on: one when the frame is a single section, read in order.</summary>
    internal JxlParallel GroupParallel => _toc.Sizes.Length > 1 ? Parallel : JxlParallel.Single;

    /// <summary>Decodes pass group <paramref name="g"/> of a frame begun with <see cref="BeginGroups"/> into the scratch's pixels.</summary>
    internal void DecodeGroupPixels(int g, JxlGroupScratch scratch)
    {
        if (_keep)
        {
            _varDct!.ReconstructGroup(g, scratch, clear: Needed is not null);
            if (_lfUp is not null && (!_hfGlobal || _done[g] == 0))
            {
                FillGroupFromLf(g, scratch);
            }

            return;
        }

        int lfGroups = (int)_frame.LfGroups;
        Interlocked.Increment(ref _decodedGroups);
        JxlBitReader pr = Section(1 + lfGroups + 1 + g);
        _varDct!.DecodePassGroup(pr, 0, g, scratch);
        DecodeGroupChannels(pr, 0, g);
    }

    /// <summary>Gets extra channel <paramref name="e"/> of a frame begun with <see cref="BeginGroups"/>, after <see cref="EndGroups"/>.</summary>
    internal JxlChannel ExtraChannel(int e) => _global!.Channels[_extraStart + e];

    /// <summary>Ends a frame begun with <see cref="BeginGroups"/>: the global Modular stream's inverse transforms.</summary>
    internal void EndGroups()
    {
        _global!.Inverse(_lfGlobal!);
    }

    /// <summary>Gets whether the frame is decoded whole in one pass, so that its pass groups can go straight to pixels.</summary>
    private bool Direct => _frame.Passes == 1 && Needed is null && Arrived == long.MaxValue && !CoefficientsOnly;

    /// <summary>Copies the LF image upsampled (<see cref="_lfUp"/>) over group <paramref name="g"/>'s pixels, as <see cref="FillFromLf"/> does for a frame.</summary>
    private void FillGroupFromLf(int g, JxlGroupScratch s)
    {
        JxlVarDct varDct = _varDct!;
        int groupDim = _frame.GroupDim;
        int groupsPerRow = (int)Ceil(_frame.CodedSize.Item1, groupDim);
        int uw = (int)Ceil(_frame.CodedSize.Item1, 8) * 8;
        int lh = (int)Ceil(_frame.CodedSize.Item2, 8);
        int x0 = g % groupsPerRow * groupDim, y0 = g / groupsPerRow * groupDim;
        for (int c = 0; c < 3; c++)
        {
            int stride = varDct.PlaneBlocksX(c) * 8;
            int x1 = Math.Min(x0 + groupDim, Math.Min(stride, uw)), y1 = Math.Min(y0 + groupDim, lh * 8);
            for (int y = y0; y < y1; y++)
            {
                _lfUp![c].AsSpan((y * uw) + x0, x1 - x0).CopyTo(s.Planes[c].AsSpan((y - y0) * s.Stride));
            }
        }
    }

    /// <summary>
    /// Decodes LF global, then the LF groups: the VarDCT LF coefficients and HF metadata, and the Modular channels squeezed by 3
    /// or more both ways. Leaves the frame's state in the fields for the passes.
    /// </summary>
    private void DecodeLf(float[][]? lfFrame, bool keepCoefficients)
    {
        _lfDecoded = true;
        JxlStageTimes.Lap(JxlStage.Headers);
        (long w, long h) = _frame.CodedSize;
        int width = (int)w;
        int height = (int)h;

        // LF global: dequantization multipliers, the VarDCT globals, the global tree and the global Modular stream.
        if (!Has(0) || Enumerable.Range(1, (int)_frame.LfGroups).Any(i => !Has(i)))
        {
            throw new JxlNotArrivedException();
        }

        JxlBitReader r = Section(0);
        _lfGlobal = r;
        _patches = (_frame.Flags & 0x02) != 0 ? JxlFeatures.ReadPatches(r, _image, _frame) : null;
        _splines = (_frame.Flags & 0x10) != 0 ? JxlFeatures.ReadSplines(r, _frame) : null;
        _noise = (_frame.Flags & 0x01) != 0 ? JxlFeatures.ReadNoise(r) : null;
        float[] lfDequant = [1f / 32, 1f / 4, 1f / 2];
        if (!r.ReadBool())
        {
            lfDequant = [r.ReadF16(), r.ReadF16(), r.ReadF16()];
        }

        _lfDequant = lfDequant;
        JxlVarDct? varDct = null;
        if (!_frame.Modular)
        {
            varDct = new JxlVarDct(_image, _frame, JxlVarDctGlobal.Read(r), lfDequant, _limits, keepCoefficients);
        }

        _varDct = varDct;
        if (_splines is not null)
        {
            JxlFeatures.CheckSplineArea(_splines, varDct?.Global.BaseCorrelationX ?? 0, varDct?.Global.BaseCorrelationB ?? 1, (long)_frame.Width * _frame.Height);
        }

        int colorChannels = !_image.XybEncoded && !_frame.YCbCr && _image.ColorChannels == 1 ? 1 : 3;
        _colorChannels = colorChannels;
        long samples = (long)width * height * (colorChannels + _image.ExtraChannels.Count);
        if (r.ReadBool())
        {
            GlobalTree = JxlTree.Read(r, Math.Min(1 << 22, 1024 + (samples / 16)));
        }

        List<JxlChannel> coded = [];
        if (_frame.Modular)
        {
            for (int c = 0; c < colorChannels; c++)
            {
                (int hs, int vs) = _frame.YCbCr ? JpegShift(_frame.JpegUpsampling, c) : (0, 0);
                coded.Add(new JxlChannel(Shrink(width, hs), Shrink(height, vs), hs, vs));
            }
        }

        _extraStart = coded.Count;
        int colorUpsampling = System.Numerics.BitOperations.Log2((uint)_frame.Upsampling);
        for (int e = 0; e < _image.ExtraChannels.Count; e++)
        {
            int shift = System.Numerics.BitOperations.Log2((uint)_frame.ExtraChannelUpsampling[e]) - colorUpsampling;
            coded.Add(new JxlChannel(Shrink(width, shift), Shrink(height, shift), shift, shift));
        }

        int bitDepth = _image.BitDepth.BitsPerSample;
        JxlModularImage global = JxlModularImage.Read(r, coded, GlobalTree, bitDepth, _limits);
        _global = global;
        int groupDim = _frame.GroupDim;
        int prefix = 0;
        while (prefix < global.Channels.Count && (prefix < global.MetaChannels || (global.Channels[prefix].Width <= groupDim && global.Channels[prefix].Height <= groupDim)))
        {
            prefix++;
        }

        _prefix = prefix;
        _passOfShift = PassOfShift();
        global.Decode(r, 0, 0, prefix);

        // LF groups: VarDCT LF coefficients, the Modular channels squeezed by 3 or more both ways, then the VarDCT HF metadata.
        int lfGroups = (int)_frame.LfGroups;
        int lfGroupsPerRow = (int)Ceil(width, groupDim * 8L);
        bool useLfFrame = (_frame.Flags & 0x20) != 0;
        if (varDct is not null && useLfFrame && lfFrame is null)
        {
            throw new CorruptDataException(JxlFormat.Info.Name, -1, "A frame uses an LF frame that the codestream did not give.");
        }

        GroupParallel.For(lfGroups, lf =>
        {
            if (!Touches(lf % lfGroupsPerRow, lf / lfGroupsPerRow, groupDim * 8))
            {
                return;
            }

            if (!Has(1 + lf))
            {
                Complete = false;
                return;
            }

            JxlBitReader lr = Section(1 + lf);
            if (varDct is not null && !useLfFrame)
            {
                varDct.DecodeLfGroupCoefficients(lr, lf, GlobalTree, lfGroups);
            }

            List<(int Index, int X, int Y)> rects = [];
            List<JxlChannel> parts = [];
            for (int i = prefix; i < global.Channels.Count; i++)
            {
                JxlChannel c = global.Channels[i];
                if (c.HShift < 3 || c.VShift < 3)
                {
                    continue;
                }

                AddRect(c, i, lf % lfGroupsPerRow, lf / lfGroupsPerRow, groupDim >> (c.HShift - 3), groupDim >> (c.VShift - 3), rects, parts);
            }

            DecodeGroup(lr, 1 + lfGroups + lf, global, rects, parts, bitDepth);
            varDct?.DecodeHfMetadata(lr, lf, GlobalTree, lfGroups);
        });
        JxlStageTimes.Lap(JxlStage.LfGroups);
    }

    /// <summary>
    /// Decodes HF global and the pass groups of a frame whose LF <see cref="DecodeLf"/> decoded, then reconstructs its color:
    /// through <see cref="JxlGroupPipeline"/>, or for subsampled chroma (and JPEG reconstruction) frame-wide.
    /// </summary>
    private JxlFrameChannels DecodePasses(float[][]? lfFrame)
    {
        (long w, long h) = _frame.CodedSize;
        int width = (int)w;
        int height = (int)h;
        JxlVarDct? varDct = _varDct;
        JxlModularImage global = _global!;
        int groupDim = _frame.GroupDim;
        int lfGroups = (int)_frame.LfGroups;
        int groups = (int)_frame.Groups;
        int groupsPerRow = (int)Ceil(width, groupDim);
        bool useLfFrame = (_frame.Flags & 0x20) != 0;
        if (varDct is not null && !CoefficientsOnly && !varDct.Subsampled)
        {
            // The group pipeline: each group transformed and filtered on its own, into frame-sized planes.
            float[][] filtered = JxlGroupPipeline.Planes(this, _frame, lfFrame, filters: !Unfiltered);
            JxlStageTimes.Lap(JxlStage.Epf);
            return new JxlFrameChannels(width, height, global.Channels, 3, _extraStart)
            {
                ColorPlanes = filtered,
                ColorStrides = [width, width, width],
                Filtered = !Unfiltered,
                LfDequant = _lfDequant,
                VarDct = varDct,
                Patches = _patches,
                Splines = _splines,
                Noise = _noise,
            };
        }

        int passes = _frame.Passes;
        bool hfGlobal = Has(1 + lfGroups);
        if (hfGlobal)
        {
            varDct?.ReadHfGlobal(Section(1 + lfGroups), GlobalTree, lfGroups, groups);
        }

        // How many passes of each group were decoded: a pass group comes after the group's earlier passes only.
        int[] done = new int[groups];
        DecodeAllPasses(done, hfGlobal);

        if (done.Any(d => d < passes) && Arrived != long.MaxValue)
        {
            Complete = false;
        }

        JxlStageTimes.Lap(JxlStage.Entropy);
        global.Inverse(_lfGlobal!);
        JxlStageTimes.Lap(JxlStage.ModularInverse);
        if (varDct is null)
        {
            return new JxlFrameChannels(width, height, global.Channels, _colorChannels, _extraStart) { LfDequant = _lfDequant, Patches = _patches, Splines = _splines, Noise = _noise };
        }

        if (CoefficientsOnly)
        {
            return new JxlFrameChannels(width, height, global.Channels, 3, _extraStart) { VarDct = varDct, LfDequant = _lfDequant };
        }

        float[][] planes = varDct.Reconstruct(useLfFrame ? lfFrame : null, Parallel);
        if (!Complete)
        {
            FillFromLf(varDct, planes, done, hfGlobal, groupDim, groupsPerRow);
        }

        return new JxlFrameChannels(width, height, global.Channels, 3, _extraStart)
        {
            ColorPlanes = planes,
            ColorStrides = [varDct.PlaneBlocksX(0) * 8, varDct.PlaneBlocksX(1) * 8, varDct.PlaneBlocksX(2) * 8],
            LfDequant = _lfDequant,
            VarDct = varDct,
            Patches = _patches,
            Splines = _splines,
            Noise = _noise,
        };
    }

    /// <summary>Decodes every pass of the needed groups that has arrived, counting each group's passes in <paramref name="done"/>.</summary>
    private void DecodeAllPasses(int[] done, bool hfGlobal)
    {
        JxlVarDct? varDct = _varDct;
        int groupDim = _frame.GroupDim;
        int lfGroups = (int)_frame.LfGroups;
        int groups = (int)_frame.Groups;
        int groupsPerRow = (int)Ceil(_frame.CodedSize.Item1, groupDim);
        int passes = _frame.Passes;
        for (int p = 0; p < passes && hfGlobal; p++)
        {
            // Passes add to the same coefficients, so they run in order; the groups of a pass are independent.
            GroupParallel.For(groups, g =>
            {
                if (!Touches(g % groupsPerRow, g / groupsPerRow, groupDim))
                {
                    return;
                }

                if (done[g] != p || !Has(1 + lfGroups + 1 + (p * groups) + g))
                {
                    return;
                }

                done[g]++;
                Interlocked.Increment(ref _decodedGroups);
                JxlBitReader pr = Section(1 + lfGroups + 1 + (p * groups) + g);
                varDct?.DecodePassGroup(pr, p, g);
                DecodeGroupChannels(pr, p, g);
            });
        }
    }

    /// <summary>Decodes the Modular group channels that pass <paramref name="p"/> of group <paramref name="g"/> codes, after its VarDCT part.</summary>
    private void DecodeGroupChannels(JxlBitReader pr, int p, int g)
    {
        JxlModularImage global = _global!;
        int groupDim = _frame.GroupDim;
        int groups = (int)_frame.Groups;
        int lfGroups = (int)_frame.LfGroups;
        int groupsPerRow = (int)Ceil(_frame.CodedSize.Item1, groupDim);
        List<(int Index, int X, int Y)> rects = [];
        List<JxlChannel> parts = [];
        for (int i = _prefix; i < global.Channels.Count; i++)
        {
            JxlChannel c = global.Channels[i];
            if (c.HShift >= 3 && c.VShift >= 3)
            {
                continue;
            }

            int shift = Math.Min(c.HShift, c.VShift);
            if (shift < 0 || _passOfShift![shift] != p)
            {
                continue;
            }

            AddRect(c, i, g % groupsPerRow, g / groupsPerRow, groupDim >> c.HShift, groupDim >> c.VShift, rects, parts);
        }

        DecodeGroup(pr, 1 + (3 * lfGroups) + 17 + (p * groups) + g, global, rects, parts, _image.BitDepth.BitsPerSample);
    }

    /// <summary>
    /// Gives each pass group that has no pass yet (every group when HF global has not arrived) the LF image upsampled 8 times by
    /// the decoder's upsampling, as libjxl's progressive flush shows such groups.
    /// </summary>
    private void FillFromLf(JxlVarDct varDct, float[][] planes, int[] done, bool hfGlobal, int groupDim, int groupsPerRow)
    {
        float[][] lf = varDct.PreparedLfImage();
        float[][] up = [.. lf.Select((p, c) => JxlFilters.Upsample(p, varDct.LfSize(c).Width, varDct.LfSize(c).Height, varDct.LfSize(c).Width, 8, _image, Parallel))];
        for (int g = 0; g < done.Length; g++)
        {
            if (hfGlobal && done[g] > 0)
            {
                continue;
            }

            for (int c = 0; c < 3; c++)
            {
                // The group's place and size in the channel's own samples.
                (int lw, int lh) = varDct.LfSize(c);
                int uw = lw * 8;
                int gw = groupDim >> varDct.HShift(c), gh = groupDim >> varDct.VShift(c);
                int x0 = g % groupsPerRow * gw, y0 = g / groupsPerRow * gh;
                int stride = varDct.PlaneBlocksX(c) * 8;
                int x1 = Math.Min(x0 + gw, Math.Min(stride, uw)), y1 = Math.Min(y0 + gh, lh * 8);
                for (int y = y0; y < y1; y++)
                {
                    up[c].AsSpan((y * uw) + x0, x1 - x0).CopyTo(planes[c].AsSpan((y * stride) + x0));
                }
            }
        }
    }

    /// <summary>Gets whether section <paramref name="index"/> has arrived whole.</summary>
    private bool Has(int index)
    {
        if (Arrived == long.MaxValue)
        {
            return true;
        }

        (long offset, uint size) = _toc.Sizes.Length == 1 ? (0, _toc.Sizes[0]) : _toc.Section(index);
        return _offset + offset + size <= Arrived;
    }

    /// <summary>Gets whether the group at (<paramref name="gx"/>, <paramref name="gy"/>) of <paramref name="size"/> pixels meets the needed part.</summary>
    private bool Touches(int gx, int gy, long size)
    {
        if (Needed is not (int x0, int y0, int x1, int y1))
        {
            return true;
        }

        long left = gx * size;
        long top = gy * size;
        return left < x1 && left + size > x0 && top < y1 && top + size > y0;
    }

    /// <summary>Gets a channel's chroma subsampling shifts from the JPEG upsampling modes (jxl-oxide's reading of them).</summary>
    internal static (int H, int V) JpegShift(int[] up, int c)
    {
        bool hasH = up.Any(v => v is 1 or 2);
        bool hasV = up.Any(v => v is 1 or 3);
        (bool hh, bool vv) = up[c] switch { 0 => (hasH, hasV), 1 => (false, false), 2 => (false, hasV), _ => (hasH, false) };
        return (hh ? 1 : 0, vv ? 1 : 0);
    }

    private static int Shrink(int size, int shift) => shift <= 0 ? size : (int)Ceil(size, 1L << shift);

    private static long Ceil(long a, long b) => (a + b - 1) / b;

    private static void AddRect(JxlChannel c, int index, int gx, int gy, int gw, int gh, List<(int Index, int X, int Y)> rects, List<JxlChannel> parts)
    {
        if (gw == 0 || gh == 0)
        {
            throw new CorruptDataException(JxlFormat.Info.Name, -1, "A channel is squeezed beyond its group size.");
        }

        int x0 = gx * gw;
        int y0 = gy * gh;
        int w = Math.Min(gw, c.Width - x0);
        int h = Math.Min(gh, c.Height - y0);
        if (w <= 0 || h <= 0)
        {
            return;
        }

        rects.Add((index, x0, y0));
        parts.Add(new JxlChannel(w, h, c.HShift, c.VShift));
    }

    /// <summary>Gets which pass codes the channels of each squeeze shift (0 to 2), from the passes' downsampling (G.4.2).</summary>
    private int[] PassOfShift()
    {
        int[] pass = new int[3];
        int last = _frame.Passes - 1;
        List<(int Pass, int Min, int Max)> ranges = [];
        int max = 3;
        for (int i = 0; i < _frame.Downsample.Length; i++)
        {
            int min = System.Numerics.BitOperations.Log2((uint)_frame.Downsample[i]);
            ranges.Add((_frame.LastPass[i], min, max));
            max = min;
        }

        ranges.Add((last, 0, max));
        for (int s = 0; s < 3; s++)
        {
            pass[s] = last;
            foreach ((int p, int min, int maxShift) in ranges.OrderBy(t => t.Pass))
            {
                if (s >= min && s < maxShift)
                {
                    pass[s] = p;
                    break;
                }
            }
        }

        return pass;
    }

    private void DecodeGroup(JxlBitReader r, int stream, JxlModularImage global, List<(int Index, int X, int Y)> rects, List<JxlChannel> parts, int bitDepth)
    {
        if (parts.Count == 0)
        {
            return;
        }

        JxlModularImage image = JxlModularImage.Read(r, parts, GlobalTree, bitDepth, _limits);
        image.Decode(r, stream, 0, image.Channels.Count);
        image.Inverse(r);
        for (int k = 0; k < rects.Count; k++)
        {
            (int index, int x0, int y0) = rects[k];
            JxlChannel target = global.Channels[index];
            JxlChannel part = image.Channels[k];
            for (int y = 0; y < part.Height; y++)
            {
                part.Row(y).CopyTo(target.Data.AsSpan(((y0 + y) * target.Width) + x0, part.Width));
            }
        }
    }

    /// <summary>Gets a reader for section <paramref name="index"/>; a single-section frame shares one reader for all.</summary>
    private JxlBitReader Section(int index)
    {
        if (_toc.Sizes.Length == 1)
        {
            return _single ??= Reader(0, _toc.Sizes[0]);
        }

        (long offset, uint size) = _toc.Section(index);
        return Reader(offset, size);
    }

    private JxlBitReader Reader(long offset, uint size)
    {
        long start = _offset + offset;
        if (start + size > _codestream.Length)
        {
            throw new CorruptDataException(JxlFormat.Info.Name, start, "A frame section runs past the end of the codestream.");
        }

        return new JxlBitReader(_codestream, (int)start, (int)size);
    }
}

/// <summary>Thrown when a frame's LF global section or one of its LF groups has not arrived, so there is nothing to show yet.</summary>
internal sealed class JxlNotArrivedException : Exception
{
    public JxlNotArrivedException()
        : base("The frame's first sections have not arrived.")
    {
    }
}
