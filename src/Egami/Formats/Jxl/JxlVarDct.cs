using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Egami.Formats.Jxl;

/// <summary>
/// Decodes a VarDCT frame's color (Annex I): the LF coefficients and HF metadata of each LF group, the HF coefficients of each
/// pass group, then dequantization, chroma from luma, adaptive LF smoothing and the inverse transforms. Works over the whole
/// frame at once; the result is the X, Y and B planes (or Cb, Y and Cr for recompressed JPEGs) at block-padded size.
/// Translated from jxl-oxide's jxl-vardct and jxl-render crates (see THIRD-PARTY-NOTICES).
/// </summary>
internal sealed class JxlVarDct
{
    private static readonly int[] CoeffFreqContext =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 15, 16, 16, 17, 17, 18, 18, 19, 19, 20, 20, 21, 21, 22, 22, 23, 23, 23, 23,
        24, 24, 24, 24, 25, 25, 25, 25, 26, 26, 26, 26, 27, 27, 27, 27, 28, 28, 28, 28, 29, 29, 29, 29, 30, 30, 30, 30,
    ];

    private static readonly int[] CoeffNumNonzeroContext =
    [
        0, 31, 62, 62, 93, 93, 93, 93, 123, 123, 123, 123, 152, 152, 152, 152, 152, 152, 152, 152, 180, 180, 180, 180, 180, 180, 180,
        180, 180, 180, 180, 180, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206,
        206, 206, 206, 206, 206, 206, 206, 206, 206, 206, 206,
    ];

    // The X, Y and B bits of a set of channels.
    private const int AllChannels = 7;

    // The zero density contexts (I.3.3) before the last bit: twice CoeffNumNonzeroContext[n] + CoeffFreqContext[k], at n * 64 + k.
    private static readonly int[] ZeroDensityContext = MakeZeroDensityContext();

    // The products of the LLF scales a large varblock's LF coefficients are divided by, by log2 of its width and height in blocks.
    private static readonly float[]?[] LlfMultipliers = new float[36][];

    private readonly JxlImageHeader _image;
    private readonly JxlFrameHeader _frame;
    private readonly JxlVarDctGlobal _global;
    private readonly float[] _lfDequant;
    private readonly SafetyLimits _limits;
    private readonly int _groupDim;
    private readonly int[] _hs = new int[3];
    private readonly int[] _vs = new int[3];
    private readonly bool _hasH;
    private readonly bool _hasV;

    // Frame-wide state, at luma block resolution unless shifted.
    private readonly sbyte[] _blockType;
    private readonly int[] _hfMul;
    private readonly float[] _epfSigma;
    private readonly int[] _xFromY;
    private readonly int[] _bFromY;
    private readonly int _tiles;
    private readonly float[][] _lf = new float[3][];
    private readonly int[][] _lfQuant = new int[3][];
    private readonly int[][] _coeffs = new int[3][];
    private JxlHfGlobal? _hf;

    // The dequantization constants (I.4.2), for varblocks transformed as their group decodes.
    private float[] _quantBias = [];
    private float _numerator;
    private float[] _qmScale = [];

    /// <summary>
    /// Creates the frame's VarDCT state; without <paramref name="keepCoefficients"/> no frame-wide coefficient planes are made
    /// (unless chroma is subsampled), as each pass group then goes straight to pixels
    /// (<see cref="DecodePassGroup(JxlBitReader, int, int, JxlGroupScratch?)"/>).
    /// </summary>
    internal JxlVarDct(JxlImageHeader image, JxlFrameHeader frame, JxlVarDctGlobal global, float[] lfDequant, SafetyLimits limits, bool keepCoefficients = true)
    {
        _image = image;
        _frame = frame;
        _global = global;
        _lfDequant = lfDequant;
        _limits = limits;
        _groupDim = frame.GroupDim;
        (long w, long h) = frame.CodedSize;
        Width = (int)w;
        Height = (int)h;
        int[] up = frame.YCbCr ? frame.JpegUpsampling : [0, 0, 0];
        _hasH = up.Any(v => v is 1 or 2);
        _hasV = up.Any(v => v is 1 or 3);
        for (int c = 0; c < 3; c++)
        {
            (bool hh, bool vv) = up[c] switch { 0 => (_hasH, _hasV), 1 => (false, false), 2 => (false, _hasV), _ => (_hasH, false) };
            _hs[c] = hh ? 1 : 0;
            _vs[c] = vv ? 1 : 0;
        }

        BlocksX = (int)Ceil(Width, 8);
        BlocksY = (int)Ceil(Height, 8);
        if (_hasH)
        {
            BlocksX = (int)Ceil(BlocksX, 2) * 2;
        }

        if (_hasV)
        {
            BlocksY = (int)Ceil(BlocksY, 2) * 2;
        }

        long blocks = (long)BlocksX * BlocksY;
        // What is allocated here: per block a type, a multiplier and a sigma, and per block of each channel's own size an LF
        // sample twice and, when the coefficients are kept, 64 of them.
        long planeBlocks = 0;
        for (int c = 0; c < 3; c++)
        {
            planeBlocks += (long)PlaneBlocksX(c) * PlaneBlocksY(c);
        }

        long bytes = (blocks * (1 + 4 + 4)) + (planeBlocks * ((2 * 4) + (keepCoefficients || _hasH || _hasV ? 64 * 4 : 0)));
        if (bytes > limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, bytes);
        }

        _blockType = new sbyte[blocks];
        Array.Fill(_blockType, (sbyte)-1);
        _hfMul = new int[blocks];
        _epfSigma = new float[blocks];
        _tiles = (int)Ceil(Width, 64);
        int tileRows = (int)Ceil(Height, 64);
        _xFromY = new int[(long)_tiles * tileRows];
        _bFromY = new int[(long)_tiles * tileRows];
        for (int c = 0; c < 3; c++)
        {
            _lf[c] = new float[(long)PlaneBlocksX(c) * PlaneBlocksY(c)];
            _lfQuant[c] = new int[_lf[c].Length];
            _coeffs[c] = keepCoefficients || _hasH || _hasV ? new int[_lf[c].Length * 64] : [];
        }
    }

    internal int Width { get; }

    internal int Height { get; }

    /// <summary>Gets the luma width in blocks, rounded up to even when chroma is subsampled horizontally.</summary>
    internal int BlocksX { get; }

    internal int BlocksY { get; }

    /// <summary>Gets whether a channel is subsampled; chroma from luma applies only when none is (equal JPEG sampling factors, such as all 1×2, are not).</summary>
    internal bool Subsampled => _hs.Any(s => s != 0) || _vs.Any(s => s != 0);

    internal int HShift(int c) => _hs[c];

    internal int VShift(int c) => _vs[c];

    internal int PlaneBlocksX(int c) => _hs[c] == 1 ? BlocksX / 2 : BlocksX;

    internal int PlaneBlocksY(int c) => _vs[c] == 1 ? BlocksY / 2 : BlocksY;

    /// <summary>Gets the per-block EPF sigma, frame-wide.</summary>
    internal float[] EpfSigma => _epfSigma;

    /// <summary>Gets the dequantization matrices (for JPEG reconstruction).</summary>
    internal JxlHfGlobal? HfGlobal => _hf;

    internal JxlVarDctGlobal Global => _global;

    /// <summary>Gets a plane's quantized coefficients, frame-wide (for JPEG reconstruction).</summary>
    internal int[] Coefficients(int c) => _coeffs[c];

    /// <summary>Gets a plane's quantized LF (DC) coefficients, one a block.</summary>
    internal int[] LfQuant(int c) => _lfQuant[c];

    /// <summary>Gets the X from Y chroma-from-luma factors, one a 64×64 tile.</summary>
    internal int[] XFromY => _xFromY;

    /// <summary>Gets the B from Y factors, one a 64×64 tile.</summary>
    internal int[] BFromY => _bFromY;

    /// <summary>Gets the number of 64×64 tiles in a row.</summary>
    internal int Tiles => _tiles;

    /// <summary>Decodes the VarDCT part of LF group <paramref name="index"/>: the LF coefficients, then the HF metadata.</summary>
    internal void DecodeLfGroupCoefficients(JxlBitReader r, int index, JxlTree? tree, int numLf)
    {
        (int lx, int ly, int lfw, int lfh) = LfGroupRect(index);
        int extraPrecision = (int)r.ReadBits(2);
        int bw = (int)Ceil(lfw, 8);
        int bh = (int)Ceil(lfh, 8);
        int[] order = [1, 0, 2];
        List<JxlChannel> channels = [];
        foreach (int c in order)
        {
            channels.Add(new JxlChannel(ShiftSize(bw, _hasH, _hs[c] == 1), ShiftSize(bh, _hasV, _vs[c] == 1), _hs[c], _vs[c]));
        }

        JxlModularImage image = JxlModularImage.Read(r, channels, tree, _image.BitDepth.BitsPerSample, _limits);
        image.Decode(r, 1 + index, 0, image.Channels.Count);
        image.Inverse(r);
        double scaleInv = (double)_global.GlobalScale * _global.QuantLf;
        for (int k = 0; k < 3; k++)
        {
            int c = order[k];
            JxlChannel q = image.Channels[k];
            float scale = (float)(_lfDequant[c] * (1 << (9 - extraPrecision)) / scaleInv);
            int stride = PlaneBlocksX(c);
            int x0 = (lx * _groupDim) >> _hs[c];
            int y0 = (ly * _groupDim) >> _vs[c];
            for (int y = 0; y < q.Height && y0 + y < PlaneBlocksY(c); y++)
            {
                for (int x = 0; x < q.Width && x0 + x < stride; x++)
                {
                    int v = q.Data[(y * q.Width) + x];
                    _lfQuant[c][((y0 + y) * stride) + x0 + x] = v;
                    _lf[c][((y0 + y) * stride) + x0 + x] = v * scale;
                }
            }
        }
    }

    /// <summary>Decodes the HF metadata of LF group <paramref name="index"/> (I.2.2): chroma from luma, transforms, HF multipliers and EPF sharpness.</summary>
    internal void DecodeHfMetadata(JxlBitReader r, int index, JxlTree? tree, int numLf)
    {
        (int lx, int ly, int lfw, int lfh) = LfGroupRect(index);
        int bw = (int)Ceil(lfw, 8);
        int bh = (int)Ceil(lfh, 8);
        if (_hasH)
        {
            bw = (int)Ceil(bw, 2) * 2;
        }

        if (_hasV)
        {
            bh = (int)Ceil(bh, 2) * 2;
        }

        int bits = JxlEntropyDecoder.CeilLog2Plus1((uint)(bw * bh) - 1);
        int count = 1 + (int)r.ReadBits(bw * bh == 1 ? 0 : bits);
        int tw = (int)Ceil(lfw, 64);
        int th = (int)Ceil(lfh, 64);
        List<JxlChannel> channels = [new(tw, th, 0, 0), new(tw, th, 0, 0), new(count, 2, 0, 0), new(bw, bh, 0, 0)];
        JxlModularImage image = JxlModularImage.Read(r, channels, tree, _image.BitDepth.BitsPerSample, _limits);
        image.Decode(r, 1 + (2 * numLf) + index, 0, image.Channels.Count);
        image.Inverse(r);
        JxlChannel xfy = image.Channels[0];
        JxlChannel bfy = image.Channels[1];
        JxlChannel info = image.Channels[2];
        JxlChannel sharpness = image.Channels[3];
        int tx0 = lx * _groupDim / 8;
        int ty0 = ly * _groupDim / 8;
        for (int y = 0; y < th; y++)
        {
            for (int x = 0; x < tw; x++)
            {
                int at = ((ty0 + y) * _tiles) + tx0 + x;
                if (at < _xFromY.Length && tx0 + x < _tiles)
                {
                    _xFromY[at] = xfy.Data[(y * tw) + x];
                    _bFromY[at] = bfy.Data[(y * tw) + x];
                }
            }
        }

        JxlLoopFilter lf = _frame.LoopFilter;
        bool epf = lf.EpfIterations > 0;
        float sigmaBase = lf.QuantMul * 65536f / _global.GlobalScale;
        int bx0 = lx * _groupDim;
        int by0 = ly * _groupDim;
        int next = 0;
        for (int y = 0; y < bh; y++)
        {
            for (int x = 0; x < bw;)
            {
                int at = ((by0 + y) * BlocksX) + bx0 + x;
                if (_blockType[at] != -1)
                {
                    x++;
                    continue;
                }

                if (next >= info.Width)
                {
                    throw r.Corrupt("The block list does not fill the LF group.");
                }

                int type = info.Data[next];
                int hfMul = info.Data[info.Width + next] + 1;
                next++;
                if (type < 0 || type > (int)JxlTransformType.Dct128x256 || hfMul <= 0)
                {
                    throw r.Corrupt($"A varblock has transform {type} or HF multiplier {hfMul}.");
                }

                JxlTransformType t = (JxlTransformType)type;
                (int dw, int dh) = JxlTransforms8.Size(t);
                if ((x % 32) + dw > 32 || (y % 32) + dh > 32 || x + dw > bw || y + dh > bh)
                {
                    throw r.Corrupt("A varblock crosses a group border or leaves the LF group.");
                }

                float sigma = sigmaBase / hfMul;
                for (int dy = 0; dy < dh; dy++)
                {
                    for (int dx = 0; dx < dw; dx++)
                    {
                        int b = ((by0 + y + dy) * BlocksX) + bx0 + x + dx;
                        if (_blockType[b] != -1)
                        {
                            throw r.Corrupt("Varblocks overlap.");
                        }

                        _blockType[b] = dx == 0 && dy == 0 ? (sbyte)type : (sbyte)-2;
                        _hfMul[b] = hfMul;
                        if (epf)
                        {
                            int s = sharpness.Data[((y + dy) * bw) + x + dx];
                            if ((uint)s >= 8)
                            {
                                throw r.Corrupt($"An EPF sharpness of {s} is out of range.");
                            }

                            _epfSigma[b] = sigma * lf.SharpLut[s];
                        }
                    }
                }

                x += dw;
            }
        }
    }

    /// <summary>Reads HF global (I.2.4, I.3).</summary>
    internal void ReadHfGlobal(JxlBitReader r, JxlTree? tree, int numLf, int numGroups)
    {
        JxlDequantMatrices matrices = JxlDequantMatrices.Read(r, tree, _image.BitDepth.BitsPerSample, 1 + (3 * numLf), _limits);
        int presets = 1 + (int)r.ReadBits(numGroups <= 1 ? 0 : JxlEntropyDecoder.CeilLog2Plus1((uint)numGroups - 1));
        // Each pass keeps a context map of a byte per preset and context.
        long contexts = 495L * presets * _global.BlockClusters * _frame.Passes;
        if (contexts > _limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _limits.MaxTotalBytes, contexts);
        }

        JxlHfPass[] passes = new JxlHfPass[_frame.Passes];
        for (int p = 0; p < passes.Length; p++)
        {
            passes[p] = JxlHfPass.Read(r, presets, _global.BlockClusters);
        }

        _hf = new JxlHfGlobal { Matrices = matrices, Presets = presets, Passes = passes };
    }

    /// <summary>
    /// Decodes the HF coefficients of pass group <paramref name="group"/> in pass <paramref name="pass"/> (I.3.3): into the frame's
    /// coefficient planes, or with <paramref name="direct"/> (single-pass frames without subsampling, after <see cref="PrepareDirect"/>)
    /// each varblock dequantized and transformed into the group's pixels as soon as its coefficients are read.
    /// </summary>
    internal void DecodePassGroup(JxlBitReader r, int pass, int group, JxlGroupScratch? direct = null)
    {
        JxlHfGlobal hf = _hf ?? throw r.Corrupt("A pass group comes before HF global.");
        JxlHfPass hfPass = hf.Passes[pass];
        int groupsPerRow = (int)Ceil(Width, _groupDim);
        int gx = group % groupsPerRow;
        int gy = group / groupsPerRow;
        int gb = _groupDim / 8;
        int bx0 = gx * gb;
        int by0 = gy * gb;
        int gbw = Math.Min(gb, BlocksX - bx0);
        int gbh = Math.Min(gb, BlocksY - by0);
        if (gbw <= 0 || gbh <= 0)
        {
            return;
        }

        direct?.Begin(bx0, by0);
        int shift = _frame.Shifts.Length > pass ? _frame.Shifts[pass] : 0;
        int presets = hf.Presets;
        int presetBits = presets <= 1 ? 0 : JxlEntropyDecoder.CeilLog2Plus1((uint)presets - 1);
        int preset = (int)r.ReadBits(presetBits);
        if (preset >= presets)
        {
            throw r.Corrupt($"The pass group selects HF preset {preset} of {presets}.");
        }

        int nbc = _global.BlockClusters;
        int ctxSize = 495 * nbc;
        JxlEntropyDecoder decoder = hfPass.Decoder.Clone();
        ReadOnlySpan<byte> clusters = decoder.Clusters.Slice(ctxSize * preset, ctxSize);
        decoder.Begin(r);
        if (decoder.UsesLz77)
        {
            DecodePassGroup(r, new JxlLz77UintReader(decoder, 0), hfPass, clusters, shift, bx0, by0, gbw, gbh, direct);
        }
        else if (decoder.IsAns)
        {
            DecodePassGroup(r, new JxlAnsUintReader(decoder), hfPass, clusters, shift, bx0, by0, gbw, gbh, direct);
        }
        else
        {
            DecodePassGroup(r, new JxlPrefixUintReader(decoder), hfPass, clusters, shift, bx0, by0, gbw, gbh, direct);
        }

        decoder.Finish(r);
    }

    /// <summary>Decodes a pass group's varblocks with the stream's reader as a type argument.</summary>
    private void DecodePassGroup<TReader>(JxlBitReader r, TReader decoder, JxlHfPass hfPass, ReadOnlySpan<byte> clusters, int shift, int bx0, int by0, int gbw, int gbh, JxlGroupScratch? direct)
        where TReader : struct, IJxlUintReader
    {
        int nbc = _global.BlockClusters;
        int[][] lfThresholds = _global.LfThresholds;
        int[] qfThresholds = _global.QfThresholds;
        int lfMul = (lfThresholds[0].Length + 1) * (lfThresholds[1].Length + 1) * (lfThresholds[2].Length + 1);
        int hfMulCount = qfThresholds.Length + 1;
        int[][] nonZeros = new int[3][];
        for (int c = 0; c < 3; c++)
        {
            nonZeros[c] = new int[ShiftSize(gbw, _hasH, _hs[c] == 1)];
        }

        ReadOnlySpan<int> channelOrder = [1, 0, 2];
        for (int y = 0; y < gbh; y++)
        {
            for (int x = 0; x < gbw; x++)
            {
                int at = ((by0 + y) * BlocksX) + bx0 + x;
                int type = _blockType[at];
                if (type < 0)
                {
                    continue;
                }

                JxlTransformType t = (JxlTransformType)type;
                (int w8, int h8) = JxlTransforms8.Size(t);
                int numBlocks = w8 * h8;
                int logBlocks = System.Numerics.BitOperations.Log2((uint)numBlocks);
                int orderId = JxlTransforms8.OrderId(t);
                int qf = _hfMul[at];
                // Without LF thresholds (the usual case) every block has LF index 0.
                int lfIndex = 0;
                foreach (int c2 in lfMul > 1 ? (ReadOnlySpan<int>)[0, 2, 1] : [])
                {
                    int[] thresholds = lfThresholds[c2];
                    lfIndex *= thresholds.Length + 1;
                    int q = _lfQuant[c2][(((by0 + y) >> _vs[c2]) * PlaneBlocksX(c2)) + ((bx0 + x) >> _hs[c2])];
                    foreach (int threshold in thresholds)
                    {
                        if (q > threshold)
                        {
                            lfIndex++;
                        }
                    }
                }

                int hfIndex = 0;
                foreach (int threshold in qfThresholds)
                {
                    if (qf > threshold)
                    {
                        hfIndex++;
                    }
                }

                // The channels with coefficients, a bit each.
                int coded = 0;
                for (int k = 0; k < 3; k++)
                {
                    int c = channelOrder[k];
                    int chIdx = (k * 13) + orderId;
                    int sx = x >> _hs[c];
                    int sy = y >> _vs[c];
                    if (_hs[c] != 0 || _vs[c] != 0)
                    {
                        if (sx << _hs[c] != x || sy << _vs[c] != y)
                        {
                            continue;
                        }

                        if (_blockType[((by0 + sy) * BlocksX) + bx0 + sx] < 0)
                        {
                            continue;
                        }
                    }

                    int blockCtx = _global.BlockContextMap[(((chIdx * hfMulCount) + hfIndex) * lfMul) + lfIndex];
                    int[] row = nonZeros[c];
                    int predicted = sy == 0 ? (sx == 0 ? 32 : row[sx - 1]) : sx == 0 ? row[sx] : (row[sx] + row[sx - 1] + 1) >> 1;
                    int nzIndex = predicted >= 8 ? 4 + (predicted / 2) : predicted;
                    int nzCtx = blockCtx + (nzIndex * nbc);
                    uint nz = decoder.Read(r, clusters[nzCtx]);
                    if (nz > (uint)(63 << logBlocks))
                    {
                        throw r.Corrupt("A varblock has too many nonzero coefficients.");
                    }

                    int nzValue = (int)((nz + (uint)numBlocks - 1) >> logBlocks);
                    for (int dx = 0; dx < w8 && sx + dx < row.Length; dx++)
                    {
                        row[sx + dx] = nzValue;
                    }

                    if (nz == 0)
                    {
                        continue;
                    }

                    coded |= 1 << c;

                    // The frame's plane, or the varblock's own coefficients in the scratch.
                    int[] plane = direct is null ? _coeffs[c] : direct.Coefficients[c];
                    int stride = direct is null ? PlaneBlocksX(c) * 8 : w8 * 8;
                    int origin = direct is null ? ((((by0 >> _vs[c]) + sy) * 8 * stride) + (((bx0 >> _hs[c]) + sx) * 8)) : 0;
                    int prevNonzero = nz <= (uint)(numBlocks * 4) ? 1 : 0;
                    int[] order = hfPass.Order(orderId, c);
                    int logWidth = System.Numerics.BitOperations.Log2((uint)JxlHfPass.OrderWidth(orderId));
                    int widthMask = (1 << logWidth) - 1;

                    // A coefficient at column dx and row dy of the order's grid adds to place dx * mx + dy * my (swapped for
                    // the transforms coded across).
                    bool transposed = JxlTransforms8.Transposed(t);
                    int mx = transposed ? stride : 1;
                    int my = transposed ? 1 : stride;
                    int end = order.Length;
                    if (plane.Length - origin <= (widthMask * mx) + (((end - 1) >> logWidth) * my) || (uint)blockCtx >= (uint)nbc)
                    {
                        throw r.Corrupt("A varblock lies outside its coefficient plane or block contexts.");
                    }

                    ref int target = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(plane), origin);
                    ref int place = ref MemoryMarshal.GetArrayDataReference(order);
                    ref byte contexts = ref Unsafe.Add(ref MemoryMarshal.GetReference(clusters), (blockCtx * 458) + (37 * nbc));
                    ref int density = ref MemoryMarshal.GetArrayDataReference(ZeroDensityContext);
                    ref int row64 = ref Unsafe.Add(ref density, (int)((nz - 1) >> logBlocks) * 64);
                    for (int i = numBlocks; i < end; i++)
                    {
                        int ctx = Unsafe.Add(ref row64, (i - numBlocks) >> logBlocks) + prevNonzero;
                        if (ctx >= 458)
                        {
                            throw r.Corrupt("Too many zeros in a varblock's HF coefficients.");
                        }

                        uint u = decoder.Read(r, Unsafe.Add(ref contexts, ctx));
                        if (u == 0)
                        {
                            prevNonzero = 0;
                            continue;
                        }

                        int pos = Unsafe.Add(ref place, i);
                        Unsafe.Add(ref target, ((pos & widthMask) * mx) + ((pos >> logWidth) * my)) += JxlHeaders.UnpackSigned(u) << shift;
                        prevNonzero = 1;
                        if (--nz == 0)
                        {
                            break;
                        }

                        row64 = ref Unsafe.Add(ref density, (int)((nz - 1) >> logBlocks) * 64);
                    }
                }

                if (direct is not null)
                {
                    ReconstructVarblock(direct, bx0 + x, by0 + y, t, qf, direct.Coefficients, 0, w8 * 8, coded);
                }
            }
        }
    }

    private static int[] MakeZeroDensityContext()
    {
        int[] table = new int[64 * 64];
        for (int n = 0; n < CoeffNumNonzeroContext.Length; n++)
        {
            for (int k = 0; k < CoeffFreqContext.Length; k++)
            {
                table[(n * 64) + k] = (CoeffNumNonzeroContext[n] + CoeffFreqContext[k]) * 2;
            }
        }

        return table;
    }

    /// <summary>
    /// Transforms the varblocks of pass group <paramref name="group"/> into the scratch's pixels from the frame's coefficient
    /// planes, once every pass that arrived is decoded (after <see cref="PrepareDirect"/>). With <paramref name="clear"/>, the
    /// group's pixels start at 0, as places no varblock covers (groups not decoded) are 0 in <see cref="Reconstruct"/>'s planes.
    /// </summary>
    internal void ReconstructGroup(int group, JxlGroupScratch s, bool clear)
    {
        int groupsPerRow = (int)Ceil(Width, _groupDim);
        int gb = _groupDim / 8;
        int bx0 = group % groupsPerRow * gb;
        int by0 = group / groupsPerRow * gb;
        int gbw = Math.Min(gb, BlocksX - bx0);
        int gbh = Math.Min(gb, BlocksY - by0);
        int stride = BlocksX * 8;
        s.Begin(bx0, by0);
        if (clear)
        {
            foreach (float[] plane in s.Planes)
            {
                Array.Clear(plane, 0, s.Stride * s.Stride);
            }
        }

        if (_hf is null)
        {
            // HF global has not arrived: the group shows its LF alone, filled in by the caller.
            return;
        }

        for (int y = 0; y < gbh; y++)
        {
            for (int x = 0; x < gbw; x++)
            {
                int at = ((by0 + y) * BlocksX) + bx0 + x;
                int type = _blockType[at];
                if (type < 0)
                {
                    continue;
                }

                ReconstructVarblock(s, bx0 + x, by0 + y, (JxlTransformType)type, _hfMul[at], _coeffs, ((by0 + y) * 8 * stride) + ((bx0 + x) * 8), stride, AllChannels);
            }
        }
    }

    /// <summary>
    /// Gets ready for <see cref="DecodePassGroup(JxlBitReader, int, int, JxlGroupScratch?)"/> to transform varblocks as their
    /// group decodes: the LF prepared (from <paramref name="lfFrame"/>, or with chroma from luma and smoothing, as
    /// <see cref="Reconstruct"/> does first) and the dequantization constants worked out.
    /// </summary>
    internal void PrepareDirect(float[][]? lfFrame)
    {
        PrepareLf(lfFrame);
        float[]? oim = _image.OpsinInverse;
        _quantBias = oim is null ? [1 - 0.05465007330715401f, 1 - 0.07005449891748593f, 1 - 0.049935103337343655f] : [oim[12], oim[13], oim[14]];
        _numerator = oim is null ? 0.145f : oim[15];
        _qmScale = [MathF.Pow(0.8f, _frame.XqmScale - 2), 1, MathF.Pow(0.8f, _frame.BqmScale - 2)];
    }

    /// <summary>
    /// Dequantizes the varblock at (<paramref name="bx"/>, <paramref name="by"/>) from the scratch's coefficients, applies chroma
    /// from luma, places its LF and runs its inverse transform into the scratch's group pixels: the steps of
    /// <see cref="Reconstruct"/>, in its order and with its arithmetic, for one varblock. The coefficients are read from
    /// <paramref name="coefficients"/> from <paramref name="from"/>, <paramref name="rowStride"/> a row; the scratch's own are
    /// cleared after use. <paramref name="coded"/> has a bit for each channel that has coefficients. A channel of a one-block
    /// varblock with none, and none from chroma from luma, is its LF value all over, whatever the transform, so it is only
    /// filled (jxl-rs does the same, <c>frame/group.rs</c>).
    /// </summary>
    private void ReconstructVarblock(JxlGroupScratch s, int bx, int by, JxlTransformType t, int hfMul, int[][] coefficients, int from, int rowStride, int coded)
    {
        JxlHfGlobal hf = _hf!;
        (int w8, int h8) = JxlTransforms8.Size(t);
        int width = w8 * 8;
        int height = h8 * 8;
        int stride = s.Stride;
        int o = ((by - s.By0) * 8 * stride) + ((bx - s.Bx0) * 8);
        int tileRows = _xFromY.Length / _tiles;
        bool luma = (coded & 2) != 0;

        int flat = 0;
        if (width == 8 && height == 8 && coded != AllChannels)
        {
            int tile = (Math.Min(by / 8, tileRows - 1) * _tiles) + Math.Min(bx / 8, _tiles - 1);
            flat = ~coded & AllChannels;
            if (luma)
            {
                // Chroma from luma gives X and B the Y channel's coefficients, unless the factor is 0.
                if (_global.BaseCorrelationX + (_xFromY[tile] / (float)_global.ColourFactor) != 0)
                {
                    flat &= ~1;
                }

                if (_global.BaseCorrelationB + (_bFromY[tile] / (float)_global.ColourFactor) != 0)
                {
                    flat &= ~4;
                }
            }
        }

        for (int c = 0; c < 3; c++)
        {
            float[] plane = s.Planes[c];
            if ((flat & (1 << c)) != 0)
            {
                continue;
            }

            if ((coded & (1 << c)) == 0)
            {
                // No coefficients: they all dequantize to 0, and nothing was written that would need clearing.
                for (int y = 0; y < height; y++)
                {
                    plane.AsSpan(o + (y * stride), width).Clear();
                }

                continue;
            }

            int[] coeffs = coefficients[c];
            float mul = 65536f / (_global.GlobalScale * (float)hfMul) * _qmScale[c];
            DequantizeBlock(coeffs.AsSpan(from, ((height - 1) * rowStride) + width), rowStride, hf.Matrices.Get(c, t), plane.AsSpan(o, ((height - 1) * stride) + width), stride,
                width, height, _quantBias[c], _numerator, mul);
            if (coefficients == s.Coefficients)
            {
                coeffs.AsSpan(0, width * height).Clear();
            }
        }

        // Chroma from luma, with each 64×64 tile's factors (the last tile also takes any columns or rows past it). Without
        // Y coefficients it adds nothing.
        if (luma)
        {
            float[] px = s.Planes[0];
            float[] py = s.Planes[1];
            float[] pb = s.Planes[2];
            for (int x0 = 0; x0 < width; x0 += 64)
            {
                int column = Math.Min(((bx * 8) + x0) / 64, _tiles - 1);
                for (int y = 0; y < height;)
                {
                    // The rows from y on that lie in the same tile.
                    int tileRow = Math.Min(((by * 8) + y) / 64, tileRows - 1);
                    int end = tileRow == tileRows - 1 ? height : Math.Min(height, ((tileRow + 1) * 64) - (by * 8));
                    int tile = (tileRow * _tiles) + column;
                    float kx = _global.BaseCorrelationX + (_xFromY[tile] / (float)_global.ColourFactor);
                    float kb = _global.BaseCorrelationB + (_bFromY[tile] / (float)_global.ColourFactor);
                    for (; y < end; y++)
                    {
                        ChromaFromLumaRow(px, py, pb, o + (y * stride) + x0, Math.Min(width - x0, 64), kx, kb);
                    }
                }
            }
        }

        for (int c = 0; c < 3; c++)
        {
            if ((flat & (1 << c)) != 0)
            {
                Fill8x8(s.Planes[c], o, stride, _lf[c][(by * PlaneBlocksX(c)) + bx]);
            }
            else
            {
                PlaceLfAndTransform(s.Planes[c], o, stride, _lf[c], PlaneBlocksX(c), bx, by, t);
            }
        }
    }

    private static void Fill8x8(float[] plane, int o, int stride, float value)
    {
        for (int y = 0; y < 8; y++)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                Vector256.Create(value).CopyTo(plane, o + (y * stride));
            }
            else
            {
                plane.AsSpan(o + (y * stride), 8).Fill(value);
            }
        }
    }

    /// <summary><see cref="DequantizeRow"/> over a varblock of coefficients <paramref name="from"/> a row into pixels <paramref name="stride"/> a row.</summary>
    private static void DequantizeBlock(ReadOnlySpan<int> coeffs, int from, ReadOnlySpan<float> matrix, Span<float> output, int stride, int width, int height, float bias, float numerator, float mul)
    {
        if (!JxlColor.Fused256)
        {
            for (int y = 0; y < height; y++)
            {
                DequantizeRow(coeffs.Slice(y * from, width), matrix.Slice(y * width, width), output.Slice(y * stride, width), bias, numerator, mul);
            }

            return;
        }

        // Varblock widths are multiples of 8. The spans' lengths are checked once, here.
        if (coeffs.Length < ((height - 1) * from) + width || matrix.Length < width * height || output.Length < ((height - 1) * stride) + width)
        {
            throw new ArgumentException("A varblock lies outside its planes.");
        }

        ref int c = ref MemoryMarshal.GetReference(coeffs);
        ref float m = ref MemoryMarshal.GetReference(matrix);
        ref float to = ref MemoryMarshal.GetReference(output);
        Vector256<float> vBias = Vector256.Create(bias);
        Vector256<float> vNumerator = Vector256.Create(numerator);
        Vector256<float> vMul = Vector256.Create(mul);
        Vector256<float> two = Vector256.Create(2f);
        for (int y = 0; y < height; y++)
        {
            nuint ci = (nuint)(y * from);
            nuint mi = (nuint)(y * width);
            nuint oi = (nuint)(y * stride);
            for (nuint x = 0; x < (nuint)width; x += 8)
            {
                // At q = 0 the reciprocal is infinite and the large form NaN, in a lane not chosen.
                Vector256<float> q = Vector256.ConvertToSingle(Vector256.LoadUnsafe(ref c, ci + x));
                Vector256<float> small = Vector256.LessThanOrEqual(Vector256.Abs(q), Vector256<float>.One);
                Vector256<float> r = System.Runtime.Intrinsics.X86.Avx.Reciprocal(q);
                r *= System.Runtime.Intrinsics.X86.Fma.MultiplyAddNegated(q, r, two);
                q = Vector256.ConditionalSelect(small, q * vBias, System.Runtime.Intrinsics.X86.Fma.MultiplyAddNegated(vNumerator, r, q));
                (q * Vector256.LoadUnsafe(ref m, mi + x) * vMul).StoreUnsafe(ref to, oi + x);
            }
        }
    }

    /// <summary>
    /// Dequantizes a row of a varblock's HF coefficients (I.2.4): a quantized ±1 or 0 times the bias, any other q as
    /// q − numerator / q, then times the matrix entry and the scale. With FMA eight at a time, the division as the reciprocal
    /// estimate refined by one Newton step; without it four at a time in 128-bit vectors (Arm64, and x86 without AVX2) with the
    /// scalar operations, so the same samples as the scalar loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DequantizeRow(ReadOnlySpan<int> coeffs, ReadOnlySpan<float> matrix, Span<float> output, float bias, float numerator, float mul)
    {
        int width = output.Length;
        int x = 0;
        if (JxlColor.Fused256 && coeffs.Length >= width && matrix.Length >= width)
        {
            ref int c = ref MemoryMarshal.GetReference(coeffs);
            ref float m = ref MemoryMarshal.GetReference(matrix);
            ref float to = ref MemoryMarshal.GetReference(output);
            Vector256<float> vBias = Vector256.Create(bias);
            Vector256<float> vNumerator = Vector256.Create(numerator);
            Vector256<float> vMul = Vector256.Create(mul);
            for (; x + 8 <= width; x += 8)
            {
                Vector256<int> qi = Vector256.LoadUnsafe(ref c, (nuint)x);
                // At q = 0 the reciprocal is infinite and the large form NaN, in a lane not chosen.
                Vector256<float> q = Vector256.ConvertToSingle(qi);
                Vector256<float> small = Vector256.LessThanOrEqual(Vector256.Abs(q), Vector256<float>.One);
                Vector256<float> r = System.Runtime.Intrinsics.X86.Avx.Reciprocal(q);
                r *= System.Runtime.Intrinsics.X86.Fma.MultiplyAddNegated(q, r, Vector256.Create(2f));
                q = Vector256.ConditionalSelect(small, q * vBias, System.Runtime.Intrinsics.X86.Fma.MultiplyAddNegated(vNumerator, r, q));
                (q * Vector256.LoadUnsafe(ref m, (nuint)x) * vMul).StoreUnsafe(ref to, (nuint)x);
            }
        }
        else if (Vector128.IsHardwareAccelerated && coeffs.Length >= width && matrix.Length >= width)
        {
            x = DequantizeRow128(coeffs, matrix, output, bias, numerator, mul);
        }

        for (; x < width; x++)
        {
            float q = coeffs[x];
            q = MathF.Abs(q) <= 1 ? q * bias : q - (numerator / q);
            output[x] = q * matrix[x] * mul;
        }
    }

    /// <summary>The 128-bit part of <see cref="DequantizeRow"/>: the samples it did, a multiple of four, the same as the scalar loop's.</summary>
    internal static int DequantizeRow128(ReadOnlySpan<int> coeffs, ReadOnlySpan<float> matrix, Span<float> output, float bias, float numerator, float mul)
    {
        int width = Math.Min(output.Length, Math.Min(coeffs.Length, matrix.Length));
        ref int c = ref MemoryMarshal.GetReference(coeffs);
        ref float m = ref MemoryMarshal.GetReference(matrix);
        ref float to = ref MemoryMarshal.GetReference(output);
        Vector128<float> vBias = Vector128.Create(bias);
        Vector128<float> vNumerator = Vector128.Create(numerator);
        Vector128<float> vMul = Vector128.Create(mul);
        int x = 0;
        for (; x + 4 <= width; x += 4)
        {
            // At q = 0 the large form is NaN, in a lane not chosen.
            Vector128<float> q = Vector128.ConvertToSingle(Vector128.LoadUnsafe(ref c, (nuint)x));
            Vector128<float> small = Vector128.LessThanOrEqual(Vector128.Abs(q), Vector128<float>.One);
            q = Vector128.ConditionalSelect(small, q * vBias, q - (vNumerator / q));
            (q * Vector128.LoadUnsafe(ref m, (nuint)x) * vMul).StoreUnsafe(ref to, (nuint)x);
        }

        return x;
    }

    /// <summary>Chroma from luma (I.2.5) on <paramref name="count"/> samples from <paramref name="at"/>: X += kx · Y and B += kb · Y, fused where there is FMA.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ChromaFromLumaRow(float[] px, float[] py, float[] pb, int at, int count, float kx, float kb)
    {
        if (!System.Runtime.Intrinsics.X86.Fma.IsSupported)
        {
            int done = Vector128.IsHardwareAccelerated ? ChromaFromLumaRow128(px.AsSpan(at, count), py.AsSpan(at, count), pb.AsSpan(at, count), kx, kb) : 0;
            for (int i = at + done; i < at + count; i++)
            {
                float yv = py[i];
                px[i] += kx * yv;
                pb[i] += kb * yv;
            }

            return;
        }

        Span<float> sx = px.AsSpan(at, count);
        Span<float> sy = py.AsSpan(at, count);
        Span<float> sb = pb.AsSpan(at, count);
        ref float rx = ref MemoryMarshal.GetReference(sx);
        ref float ry = ref MemoryMarshal.GetReference(sy);
        ref float rb = ref MemoryMarshal.GetReference(sb);
        Vector256<float> vkx = Vector256.Create(kx);
        Vector256<float> vkb = Vector256.Create(kb);
        int x = 0;
        for (; x + 8 <= count; x += 8)
        {
            Vector256<float> yv = Vector256.LoadUnsafe(ref ry, (nuint)x);
            System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(vkx, yv, Vector256.LoadUnsafe(ref rx, (nuint)x)).StoreUnsafe(ref rx, (nuint)x);
            System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(vkb, yv, Vector256.LoadUnsafe(ref rb, (nuint)x)).StoreUnsafe(ref rb, (nuint)x);
        }

        for (; x < count; x++)
        {
            sx[x] = MathF.FusedMultiplyAdd(kx, sy[x], sx[x]);
            sb[x] = MathF.FusedMultiplyAdd(kb, sy[x], sb[x]);
        }
    }

    /// <summary>
    /// The unfused part of <see cref="ChromaFromLumaRow"/> (no FMA: Arm64, and x86 without AVX2) four at a time, with the scalar
    /// loop's multiply and add; returns the samples done.
    /// </summary>
    internal static int ChromaFromLumaRow128(Span<float> sx, ReadOnlySpan<float> sy, Span<float> sb, float kx, float kb)
    {
        int count = Math.Min(sx.Length, Math.Min(sy.Length, sb.Length));
        ref float rx = ref MemoryMarshal.GetReference(sx);
        ref float ry = ref MemoryMarshal.GetReference(sy);
        ref float rb = ref MemoryMarshal.GetReference(sb);
        Vector128<float> vkx = Vector128.Create(kx);
        Vector128<float> vkb = Vector128.Create(kb);
        int x = 0;
        for (; x + 4 <= count; x += 4)
        {
            Vector128<float> yv = Vector128.LoadUnsafe(ref ry, (nuint)x);
            (Vector128.LoadUnsafe(ref rx, (nuint)x) + (vkx * yv)).StoreUnsafe(ref rx, (nuint)x);
            (Vector128.LoadUnsafe(ref rb, (nuint)x) + (vkb * yv)).StoreUnsafe(ref rb, (nuint)x);
        }

        return x;
    }

    /// <summary>Puts a varblock's LF coefficients into its dequantized HF (the LLF of a large varblock via a DCT) and runs its inverse transform.</summary>
    private static void PlaceLfAndTransform(float[] plane, int o, int stride, float[] lf, int lfStride, int bx, int by, JxlTransformType t)
    {
        if (JxlTransforms8.IsSmall(t))
        {
            plane[o] = lf[(by * lfStride) + bx];
        }
        else
        {
            (int bw, int bh) = JxlTransforms8.Size(t);
            for (int y = 0; y < bh; y++)
            {
                for (int x = 0; x < bw; x++)
                {
                    plane[o + (y * stride) + x] = lf[((by + y) * lfStride) + bx + x];
                }
            }

            JxlDct.Dct2D(plane, o, stride, bw, bh, forward: true);
            int logW = System.Numerics.BitOperations.Log2((uint)bw);
            int logH = System.Numerics.BitOperations.Log2((uint)bh);
            float[] multipliers = LlfMultipliers[(logH * 6) + logW] ??= MakeLlfMultipliers(logW, logH);
            for (int y = 0; y < bh; y++)
            {
                int x = 0;
                if (Vector256.IsHardwareAccelerated)
                {
                    for (; x + 8 <= bw; x += 8)
                    {
                        Span<float> row = plane.AsSpan(o + (y * stride) + x, 8);
                        (Vector256.Create(row) * Vector256.Create(multipliers.AsSpan((y * bw) + x, 8))).CopyTo(row);
                    }
                }
                else if (Vector128.IsHardwareAccelerated)
                {
                    for (; x + 4 <= bw; x += 4)
                    {
                        Span<float> row = plane.AsSpan(o + (y * stride) + x, 4);
                        (Vector128.Create(row) * Vector128.Create(multipliers.AsSpan((y * bw) + x, 4))).CopyTo(row);
                    }
                }

                for (; x < bw; x++)
                {
                    plane[o + (y * stride) + x] *= multipliers[(y * bw) + x];
                }
            }
        }

        JxlDct.Inverse(t, plane, o, stride);
    }

    private static float[] MakeLlfMultipliers(int logW, int logH)
    {
        int bw = 1 << logW;
        int bh = 1 << logH;
        float[] multipliers = new float[bw * bh];
        for (int y = 0; y < bh; y++)
        {
            for (int x = 0; x < bw; x++)
            {
                multipliers[(y * bw) + x] = 1 / (JxlDct.Scale(y, 5 - logH) * JxlDct.Scale(x, 5 - logW));
            }
        }

        return multipliers;
    }

    /// <summary>Gets the LF image alone (1:8, X, Y and B, cropped to the frame), after chroma from luma and smoothing.</summary>
    internal float[][] LfImage()
    {
        PrepareLf(null);
        return PreparedLfImage();
    }

    /// <summary>Gets the size of channel <paramref name="c"/>'s LF image as <see cref="PreparedLfImage"/> returns it.</summary>
    internal (int Width, int Height) LfSize(int c) => (((int)Ceil(Width, 8) + _hs[c]) >> _hs[c], ((int)Ceil(Height, 8) + _vs[c]) >> _vs[c]);

    /// <summary>Gets the LF image (1:8) as <see cref="Reconstruct"/> left it: chroma from luma and smoothing already applied.</summary>
    internal float[][] PreparedLfImage()
    {
        float[][] planes = new float[3][];
        for (int c = 0; c < 3; c++)
        {
            // A subsampled channel has its own, smaller image.
            (int width, int height) = LfSize(c);
            planes[c] = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                _lf[c].AsSpan(y * PlaneBlocksX(c), width).CopyTo(planes[c].AsSpan(y * width));
            }
        }

        return planes;
    }

    /// <summary>
    /// Reconstructs the color planes: LF (from the LF groups, or <paramref name="lfFrame"/>), dequantized HF, chroma from luma
    /// and the inverse transforms. Returns the three planes at block-padded size, row stride <see cref="PlaneBlocksX"/> × 8.
    /// </summary>
    internal float[][] Reconstruct(float[][]? lfFrame, JxlParallel parallel)
    {
        PrepareLf(lfFrame);
        float[][] planes = new float[3][];
        JxlHfGlobal? hf = _hf;
        float[]? oim = _image.OpsinInverse;
        float[] quantBias = oim is null ? [1 - 0.05465007330715401f, 1 - 0.07005449891748593f, 1 - 0.049935103337343655f] : [oim[12], oim[13], oim[14]];
        float numerator = oim is null ? 0.145f : oim[15];
        float[] qmScale = [MathF.Pow(0.8f, _frame.XqmScale - 2), 1, MathF.Pow(0.8f, _frame.BqmScale - 2)];
        for (int c = 0; c < 3; c++)
        {
            int stride = PlaneBlocksX(c) * 8;
            float[] plane = new float[(long)stride * PlaneBlocksY(c) * 8];
            planes[c] = plane;
            if (hf is null)
            {
                continue;
            }

            int[] coeffs = _coeffs[c];
            ForEachVarblock(c, parallel, (bx, by, t, hfMul) =>
            {
                (int w8, int h8) = JxlTransforms8.Size(t);
                int width = w8 * 8;
                float mul = 65536f / (_global.GlobalScale * (float)hfMul) * qmScale[c];
                float[] matrix = hf.Matrices.Get(c, t);
                int o = (by * 8 * stride) + (bx * 8);
                float bias = quantBias[c];
                for (int y = 0; y < h8 * 8; y++)
                {
                    int row = o + (y * stride);
                    DequantizeRow(coeffs.AsSpan(row, width), matrix.AsSpan(y * width, width), plane.AsSpan(row, width), bias, numerator, mul);
                }
            });
        }

        if (hf is not null && !Subsampled)
        {
            ChromaFromLumaHf(planes, parallel);
        }

        JxlStageTimes.Lap(JxlStage.Dequantize);

        for (int c = 0; c < 3; c++)
        {
            int stride = PlaneBlocksX(c) * 8;
            float[] plane = planes[c];
            float[] lf = _lf[c];
            int lfStride = PlaneBlocksX(c);
            ForEachVarblock(c, parallel, (bx, by, t, _) => PlaceLfAndTransform(plane, (by * 8 * stride) + (bx * 8), stride, lf, lfStride, bx, by, t));
        }

        JxlStageTimes.Lap(JxlStage.Idct);
        return planes;
    }

    /// <summary>Fills the LF coefficients from the LF frame, or applies chroma from luma and adaptive smoothing to the coded ones.</summary>
    private void PrepareLf(float[][]? lfFrame)
    {
        if (lfFrame is not null)
        {
            long blocks = Ceil(Width, 8) * Ceil(Height, 8);
            if (lfFrame.Any(plane => plane.Length != blocks))
            {
                throw new CorruptDataException(JxlFormat.Info.Name, -1, "A frame's LF frame is not the size the frame needs.");
            }

            for (int c = 0; c < 3; c++)
            {
                int stride = PlaneBlocksX(c);
                int lfw = (int)Ceil(Width, 8);
                for (int y = 0; y < PlaneBlocksY(c); y++)
                {
                    for (int x = 0; x < stride; x++)
                    {
                        int sx = Math.Min(x, lfw - 1);
                        int sy = Math.Min(y, (int)Ceil(Height, 8) - 1);
                        _lf[c][(y * stride) + x] = lfFrame[c][(sy * lfw) + sx];
                    }
                }
            }
        }
        else
        {
            if (!Subsampled)
            {
                float kx = _global.BaseCorrelationX + ((_global.XFactorLf - 128) / (float)_global.ColourFactor);
                float kb = _global.BaseCorrelationB + ((_global.BFactorLf - 128) / (float)_global.ColourFactor);
                for (int i = 0; i < _lf[1].Length; i++)
                {
                    float yv = _lf[1][i];
                    _lf[0][i] += kx * yv;
                    _lf[2][i] += kb * yv;
                }
            }

            // Adaptive smoothing works on three same-size LF planes, so like libjxl it runs only without chroma subsampling; a
            // subsampled frame that does not set the skip flag (found by fuzzing) indexed past its smaller chroma planes.
            if ((_frame.Flags & 0x80) == 0 && !Subsampled)
            {
                SmoothLf();
            }
        }
    }

    private static int ShiftSize(int size, bool has, bool subsampled) => !has ? size : subsampled ? (size + 1) / 2 : ((size + 1) / 2) * 2;

    private static long Ceil(long a, long b) => (a + b - 1) / b;

    private (int Lx, int Ly, int W, int H) LfGroupRect(int index)
    {
        int lfDim = _groupDim * 8;
        int perRow = (int)Ceil(Width, lfDim);
        int lx = index % perRow;
        int ly = index / perRow;
        return (lx, ly, Math.Min(lfDim, Width - (lx * lfDim)), Math.Min(lfDim, Height - (ly * lfDim)));
    }

    /// <summary>Calls <paramref name="action"/> for each varblock a channel codes, at that channel's block coordinates.</summary>
    private void ForEachVarblock(int c, JxlParallel parallel, Action<int, int, JxlTransformType, int> action)
    {
        int hs = _hs[c];
        int vs = _vs[c];

        // Each varblock writes only its own area, so rows of blocks run on several threads.
        parallel.For(BlocksY, by =>
        {
            for (int bx = 0; bx < BlocksX; bx++)
            {
                int at = (by * BlocksX) + bx;
                int type = _blockType[at];
                if (type < 0)
                {
                    continue;
                }

                int sbx = bx >> hs;
                int sby = by >> vs;
                if (hs != 0 || vs != 0)
                {
                    if (sbx << hs != bx || sby << vs != by)
                    {
                        continue;
                    }

                    // The block at the shifted position, within the same group, must start a varblock too.
                    int gb = _groupDim / 8;
                    int gx0 = bx / gb * gb;
                    int gy0 = by / gb * gb;
                    int local = ((gy0 + ((by - gy0) >> vs)) * BlocksX) + gx0 + ((bx - gx0) >> hs);
                    if (_blockType[local] < 0)
                    {
                        continue;
                    }

                    sbx = (gx0 >> hs) + ((bx - gx0) >> hs);
                    sby = (gy0 >> vs) + ((by - gy0) >> vs);

                    // A varblock larger than one block can leave its group or the smaller chroma plane once shifted; that
                    // indexed past the plane (found by fuzzing), and blocks crossing groups would be written by two threads.
                    (int w8, int h8) = JxlTransforms8.Size((JxlTransformType)type);
                    if (((bx - gx0) >> hs) + w8 > gb >> hs || ((by - gy0) >> vs) + h8 > gb >> vs
                        || sbx + w8 > PlaneBlocksX(c) || sby + h8 > PlaneBlocksY(c))
                    {
                        throw new CorruptDataException(JxlFormat.Info.Name, -1, "A varblock does not fit its subsampled chroma group.");
                    }
                }

                action(sbx, sby, (JxlTransformType)type, _hfMul[at]);
            }
        }, minimumPerThread: 8);
    }

    private void ChromaFromLumaHf(float[][] planes, JxlParallel parallel)
    {
        int stride = BlocksX * 8;
        int height = BlocksY * 8;
        float[] px = planes[0];
        float[] py = planes[1];
        float[] pb = planes[2];
        parallel.For(height, y =>
        {
            int tileRow = Math.Min(y / 64, (_xFromY.Length / _tiles) - 1) * _tiles;
            for (int x0 = 0; x0 < stride; x0 += 64)
            {
                // One tile's factors for its 64 columns (the last tile also takes any columns past it).
                int tile = tileRow + Math.Min(x0 / 64, _tiles - 1);
                float kx = _global.BaseCorrelationX + (_xFromY[tile] / (float)_global.ColourFactor);
                float kb = _global.BaseCorrelationB + (_bFromY[tile] / (float)_global.ColourFactor);
                ChromaFromLumaRow(px, py, pb, (y * stride) + x0, Math.Min(stride, x0 + 64) - x0, kx, kb);
            }
        });
    }

    /// <summary>Adaptive LF smoothing (I.5.3), on the LF image as a whole.</summary>
    private void SmoothLf()
    {
        const float ScaleSelf = 0.052262735f;
        const float ScaleSide = 0.2034514f;
        const float ScaleDiag = 0.03348292f;
        int width = BlocksX;
        int height = BlocksY;
        if (width <= 2 || height <= 2)
        {
            return;
        }

        double scaleInv = (double)_global.GlobalScale * _global.QuantLf;
        float[] lfScale = [(float)(512.0 * _lfDequant[0] / scaleInv), (float)(512.0 * _lfDequant[1] / scaleInv), (float)(512.0 * _lfDequant[2] / scaleInv)];
        float[][] ud = new float[3][];
        for (int c = 0; c < 3; c++)
        {
            float[] g = _lf[c];
            ud[c] = new float[width * (height - 2)];
            for (int y = 0; y < height - 2; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    ud[c][(y * width) + x] = g[(y * width) + x] + g[((y + 2) * width) + x];
                }
            }
        }

        Span<float> self = stackalloc float[3];
        Span<float> wa = stackalloc float[3];
        Span<float> prev = stackalloc float[3];
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            int urow = (y - 1) * width;
            for (int c = 0; c < 3; c++)
            {
                prev[c] = _lf[c][row];
            }

            for (int x = 1; x < width - 1; x++)
            {
                float gap = 0.5f;
                for (int c = 0; c < 3; c++)
                {
                    float[] g = _lf[c];
                    float s = g[row + x];
                    float side = prev[c] + g[row + x + 1] + ud[c][urow + x];
                    float diag = ud[c][urow + x - 1] + ud[c][urow + x + 1];
                    self[c] = s;
                    wa[c] = (s * ScaleSelf) + (side * ScaleSide) + (diag * ScaleDiag);
                    gap = MathF.Max(gap, MathF.Abs(wa[c] - s) / lfScale[c]);
                }

                float gapScale = MathF.Max(0, 3 - (4 * gap));
                for (int c = 0; c < 3; c++)
                {
                    _lf[c][row + x] = ((wa[c] - self[c]) * gapScale) + self[c];
                    prev[c] = self[c];
                }
            }
        }
    }
}
