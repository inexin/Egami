using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Pixels;

namespace Egami.Formats.Jxl;

/// <summary>
/// One thread's working memory for a pass group: the coefficients of the varblock being read, and the group's pixels after the
/// inverse transforms (X, Y and B, <see cref="Stride"/> samples a row, the group's top left corner at index 0).
/// </summary>
internal sealed class JxlGroupScratch
{
    // The largest varblock, 256×256.
    private const int MaxVarblock = 256 * 256;

    internal JxlGroupScratch(int groupDim)
    {
        Stride = groupDim;
        Planes = [Rent(groupDim * groupDim), Rent(groupDim * groupDim), Rent(groupDim * groupDim)];
        Coefficients = [RentZeroed(), RentZeroed(), RentZeroed()];
    }

    internal int Stride { get; }

    /// <summary>Gets the group's X, Y and B pixels.</summary>
    internal float[][] Planes { get; }

    /// <summary>Gets the varblock's coefficients, one plane a channel, 0 outside the varblock being read (each varblock clears its own).</summary>
    internal int[][] Coefficients { get; }

    /// <summary>Gets the group's first block column, in the frame.</summary>
    internal int Bx0 { get; private set; }

    internal int By0 { get; private set; }

    internal void Begin(int bx0, int by0) => (Bx0, By0) = (bx0, by0);

    internal void Return()
    {
        foreach (float[] plane in Planes)
        {
            ArrayPool<float>.Shared.Return(plane);
        }

        foreach (int[] coefficients in Coefficients)
        {
            ArrayPool<int>.Shared.Return(coefficients);
        }
    }

    private static float[] Rent(int length) => ArrayPool<float>.Shared.Rent(length);

    private static int[] RentZeroed()
    {
        int[] array = ArrayPool<int>.Shared.Rent(MaxVarblock);
        Array.Clear(array, 0, MaxVarblock);
        return array;
    }
}

/// <summary>
/// Renders a frame group by group, libjxl's way (roadmap 2.4.11, D1 and D2). For a VarDCT frame each pass group is decoded,
/// dequantized and transformed into a per-thread buffer, then rendered there: the restoration filters (Gaborish, the EPF
/// steps), then either the color conversion and the pixel type straight into the output plane, or the filtered XYB into
/// frame-sized planes for the steps that work on the whole frame (patches, splines, upsampling, noise, blending). The filters
/// reach <see cref="_border"/> pixels across, so a group renders only the pixels at least that far from its neighbours; it keeps
/// the 2 × border rows and columns next to each seam in frame-wide strips, from which the seams are rendered once every group is
/// in. A frame already in planes (Modular, subsampled chroma) is filtered in tiles read straight from them. Every step does
/// what <see cref="JxlVarDct.Reconstruct"/> and <see cref="JxlFilters"/> do, in the same order with the same arithmetic and the
/// same mirroring at the frame's edges, so the pixels are the same.
/// </summary>
internal sealed class JxlGroupPipeline
{
    // The largest piece rendered at once: a group's width, and up to 128 rows, so a thread's buffers stay near its L2 cache.
    private const int TileRows = 128;

    // Blocks with a smaller EPF sigma are not filtered.
    private const float MinSigma = 0.3f;

    // EPF tap offsets (x, y) and the patch offsets summed for each tap, by step.
    private static readonly int[] EpfKernel0 = [0, -2, -1, -1, 0, -1, 1, -1, -2, 0, -1, 0, 1, 0, 2, 0, -1, 1, 0, 1, 1, 1, 0, 2];
    private static readonly int[] EpfKernel12 = [0, -1, 0, 1, -1, 0, 1, 0];
    private static readonly int[] EpfDistance0 = [0, -1, 1, 0, 0, 0, -1, 0, 0, 1];
    private static readonly int[] EpfDistance1 = [0, -1, 0, 0, 0, 1, -1, 0, 1, 0];
    private static readonly int[] EpfDistance2 = [0, 0];

    [ThreadStatic]
    private static bool t_disabled;

    private readonly JxlFrameDecoder? _decoder;
    private readonly JxlFrameHeader _frame;
    private readonly JxlFile? _file;
    private readonly JxlParallel _parallel;
    private readonly float[][]? _lfFrame;
    private readonly int _width;
    private readonly int _height;
    private readonly int _groupDim;
    private readonly int _groupsX;
    private readonly int _groupsY;

    // The filter steps in order (-1 Gaborish, 0 to 2 the EPF steps), how far each reaches, and their sum.
    private readonly int[] _steps;
    private readonly int[] _reach;
    private readonly int _border;
    private readonly ConcurrentBag<Worker> _workers = [];

    // The frame's planes when it is filtered from them rather than decoded group by group.
    private readonly float[][]? _source;

    // A frame with subsampled chroma (a recompressed JPEG), already decoded into its planes, to be upsampled and converted.
    private JxlFrameChannels? _subsampled;

    // XYB to 8-bit sRGB in one step, when the output is plain sRGB (see WriteSrgbBytes).
    private readonly JxlXyb8? _srgb8;

    // The same in 128-bit vectors (Arm64), when the 256-bit form does not run (see WriteSrgbBytes128).
    private readonly JxlXyb4? _srgb4;

    // The EPF sigma of each block (BlocksX a row), or the one sigma of a Modular frame.
    private float[]? _sigma;
    private int _sigmaBlocksX;
    private float _modularSigma;

    // The pixels after the inverse transforms within 2 × border of each seam: rows of the whole width for the seams between
    // group rows, columns of the whole height for those between group columns.
    private float[][][] _rowStrips = [];
    private float[][][] _columnStrips = [];

    private JxlGroupPipeline(JxlFrameDecoder? decoder, JxlFrameHeader frame, JxlFile? file, int width, int height, JxlParallel parallel, bool filters, float[][]? lfFrame, float[][]? source)
    {
        _decoder = decoder;
        _frame = frame;
        _file = file;
        _parallel = parallel;
        _lfFrame = lfFrame;
        _source = source;
        _width = width;
        _height = height;
        _groupDim = frame.GroupDim;
        _groupsX = (_width + _groupDim - 1) / _groupDim;
        _groupsY = (_height + _groupDim - 1) / _groupDim;
        List<int> steps = [];
        if (frame.Gaborish && filters)
        {
            steps.Add(-1);
        }

        int iterations = filters ? frame.EpfIterations : 0;
        if (iterations == 3)
        {
            steps.Add(0);
        }

        if (iterations >= 1)
        {
            steps.Add(1);
        }

        if (iterations >= 2)
        {
            steps.Add(2);
        }

        _steps = [.. steps];
        if (file is { Output: JxlOutput o } && file.Header.XybEncoded && o is { Transform: null, Gray: false } && (o.Matrix is null || o.Opsin is not null)
            && o.Curve is { Gamma: 0, TransferFunction: not (1 or 8 or 16 or 17 or 18) })
        {
            if (JxlColor.Fused256 && System.Runtime.Intrinsics.X86.Avx2.IsSupported)
            {
                _srgb8 = new JxlXyb8(o.Opsin ?? JxlColor.Opsin(file.Header), file.Header.ToneMapping.IntensityTarget);
            }
            else if (JxlColor.Fused128)
            {
                _srgb4 = new JxlXyb4(o.Opsin ?? JxlColor.Opsin(file.Header), file.Header.ToneMapping.IntensityTarget);
            }
        }

        _reach = [.. steps.Select(s => s switch { -1 => 1, 0 => 3, 1 => 2, _ => 1 })];
        _border = _reach.Sum();
    }

    /// <summary>Gets or sets whether decodes started on this thread take the whole-frame path, for tests that compare the two.</summary>
    internal static bool Disabled
    {
        get => t_disabled;
        set => t_disabled = value;
    }

    /// <summary>
    /// Gets a pipeline that decodes the frame straight into pixels when it can: a VarDCT frame, the only frame shown (after any
    /// LF frames, whose image is <paramref name="lfFrame"/>), with XYB or plain color but no subsampled chroma, patches, splines,
    /// noise, upsampling, crop or blending, and no extra channel other than straight alpha and channels the pixels do not show,
    /// none upsampled; decoded whole. Otherwise <see langword="null"/>, and the frame is rendered in planes.
    /// </summary>
    internal static JxlGroupPipeline? For(JxlFrameDecoder decoder, JxlFrameHeader f, JxlImageHeader h, JxlFile file, int regularFrames, float[][]? lfFrame)
    {
        bool fits = Renderable(f, h, regularFrames) && !Subsampled(f) && ((f.Flags & 0x20) == 0 || lfFrame is not null)
            && decoder.Needed is null && decoder.Arrived == long.MaxValue && !decoder.CoefficientsOnly;
        (long w, long ht) = f.CodedSize;
        return fits ? new JxlGroupPipeline(decoder, f, file, (int)w, (int)ht, decoder.Parallel, filters: true, lfFrame, source: null) : null;
    }

    /// <summary>
    /// Gets a pipeline that upsamples and converts a decoded frame with subsampled chroma (a recompressed JPEG's) straight into
    /// pixels, a tile at a time, when nothing else is to be done to it: otherwise as <see cref="For"/>, with no restoration
    /// filter and no alpha channel. Returns <see langword="null"/> otherwise.
    /// </summary>
    internal static JxlGroupPipeline? ForSubsampled(JxlFrameChannels frame, JxlFrameHeader f, JxlImageHeader h, JxlFile file, int regularFrames)
    {
        bool fits = Renderable(f, h, regularFrames) && Subsampled(f) && frame.ColorPlanes is not null && !frame.Filtered
            && !f.Gaborish && f.EpfIterations == 0 && h.AlphaIndex < 0;
        return fits
            ? new JxlGroupPipeline(null, f, file, frame.Width, frame.Height, file.Parallel, filters: false, null, frame.ColorPlanes) { _subsampled = frame }
            : null;
    }

    private static bool Renderable(JxlFrameHeader f, JxlImageHeader h, int regularFrames) =>
        !t_disabled && regularFrames == 1 && f is { Modular: false, Upsampling: 1, HaveCrop: false, Type: JxlFrameType.Regular, IsLast: true }
        && (f.Flags & (0x01 | 0x02 | 0x10)) == 0 && f.Blending.Mode == JxlBlendMode.Replace
        && f.ExtraChannelBlending.All(b => b.Mode == JxlBlendMode.Replace) && f.ExtraChannelUpsampling.All(u => u == 1)
        && !h.ExtraChannels.Any(e => e.Type is JxlExtraChannelType.SpotColor or JxlExtraChannelType.Black || e.AlphaAssociated);

    // Channels with differing sampling modes differ in size; with one mode for all three, none is subsampled.
    private static bool Subsampled(JxlFrameHeader f) => f.YCbCr && f.JpegUpsampling.Any(m => m != f.JpegUpsampling[0]);

    /// <summary>
    /// Decodes a VarDCT frame without subsampled chroma group by group into its X, Y and B planes (the coded size, a row the
    /// frame's width), after the restoration filters when <paramref name="filters"/> is set; begins and ends the frame's groups.
    /// </summary>
    internal static float[][] Planes(JxlFrameDecoder decoder, JxlFrameHeader f, float[][]? lfFrame, bool filters)
    {
        (long w, long h) = f.CodedSize;
        JxlGroupPipeline pipeline = new(decoder, f, null, (int)w, (int)h, decoder.Parallel, filters, lfFrame, source: null);
        float[][] planes = [GC.AllocateUninitializedArray<float>((int)(w * h)), GC.AllocateUninitializedArray<float>((int)(w * h)), GC.AllocateUninitializedArray<float>((int)(w * h))];
        pipeline.Run(new PlaneSink(planes, (int)w));
        return planes;
    }

    /// <summary>
    /// Applies the frame's restoration filters to planes of <paramref name="width"/> × <paramref name="height"/> (a row the
    /// width), as <see cref="JxlFilters.Gaborish"/> and <see cref="JxlFilters.Epf"/> do, in tiles; returns new planes, or
    /// <paramref name="planes"/> when the frame has no filter. EPF takes each block's sigma from <paramref name="sigma"/>
    /// (<paramref name="blocksX"/> a row), or the frame's Modular sigma.
    /// </summary>
    internal static float[][] Filter(float[][] planes, int width, int height, JxlFrameHeader f, float[]? sigma, int blocksX, JxlParallel parallel)
    {
        if (!f.Gaborish && f.EpfIterations == 0)
        {
            return planes;
        }

        JxlGroupPipeline pipeline = new(null, f, null, width, height, parallel, filters: true, null, planes)
        {
            _sigma = sigma,
            _sigmaBlocksX = blocksX,
            _modularSigma = f.LoopFilter.SigmaForModular,
        };
        float[][] result = [GC.AllocateUninitializedArray<float>(width * height), GC.AllocateUninitializedArray<float>(width * height), GC.AllocateUninitializedArray<float>(width * height)];
        pipeline.Run(new PlaneSink(result, width));
        return result;
    }

    /// <summary>Decodes the frame into <paramref name="output"/>, which is the frame's size.</summary>
    internal void Render<TPixel>(PixelPlane<TPixel> output)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Run(new PixelSink<TPixel>(this, output));

        // Last, as every color step writes an alpha of 1.
        WriteAlpha(output);
        JxlStageTimes.Lap(JxlStage.Render);
    }

    /// <summary>Renders every pixel of the frame into <paramref name="sink"/>: group by group from the decoder, or in tiles from the frame's planes.</summary>
    private void Run(ISink sink)
    {
        try
        {
            if (_subsampled is not null)
            {
                RunSubsampled(_subsampled, sink);
            }
            else if (_decoder is null)
            {
                RunPlanes(sink);
            }
            else
            {
                RunGroups(_decoder, sink);
            }
        }
        finally
        {
            while (_workers.TryTake(out Worker? worker))
            {
                worker.Return();
            }
        }
    }

    /// <summary>Renders a frame from its planes, in tiles of a group's width and up to <see cref="TileRows"/> rows.</summary>
    private void RunPlanes(ISink sink)
    {
        Window source = new(_source!, 0, 0, _width);
        int tilesX = (_width + _groupDim - 1) / _groupDim;
        int tilesY = (_height + TileRows - 1) / TileRows;
        _parallel.For(tilesX * tilesY, t =>
        {
            int x0 = t % tilesX * _groupDim;
            int y0 = t / tilesX * TileRows;
            Worker worker = Take();
            try
            {
                RenderTile(source, x0, y0, Math.Min(_width, x0 + _groupDim), Math.Min(_height, y0 + TileRows), worker, sink);
            }
            finally
            {
                _workers.Add(worker);
            }
        });
    }

    /// <summary>
    /// Renders a frame with subsampled chroma from its planes, in tiles: Cb and Cr upsampled to the tile (read straight from
    /// their planes, so tiles have no seams), then all three converted to RGB and given to the sink.
    /// </summary>
    private void RunSubsampled(JxlFrameChannels frame, ISink sink)
    {
        float[][] planes = frame.ColorPlanes!;
        int[] strides = frame.ColorStrides;
        JxlVarDct varDct = frame.VarDct!;
        int tilesX = (_width + _groupDim - 1) / _groupDim;
        int tilesY = (_height + TileRows - 1) / TileRows;
        _parallel.For(tilesX * tilesY, t =>
        {
            int x0 = t % tilesX * _groupDim;
            int y0 = t / tilesX * TileRows;
            int x1 = Math.Min(_width, x0 + _groupDim);
            int y1 = Math.Min(_height, y0 + TileRows);
            Worker worker = Take();
            try
            {
                Area area = new(x0, y0, x1 - x0, y1 - y0);
                worker.Ensure(area.Stride * area.Rows);
                float[][] tile = worker.Input;
                for (int c = 0; c < 3; c++)
                {
                    int hs = varDct.HShift(c);
                    int vs = varDct.VShift(c);
                    JxlChromaUpsampler.Tile(planes[c], strides[c], (_width + (1 << hs) - 1) >> hs, (_height + (1 << vs) - 1) >> vs, hs, vs,
                        x0, y0, x1, y1, tile[c], worker.Factor(JxlChromaUpsampler.Scratch(x1 - x0)));
                }

                sink.Write(tile, area, x0, y0, x1, y1, worker);
            }
            finally
            {
                _workers.Add(worker);
            }
        });
    }

    /// <summary>Decodes and renders the frame's pass groups, then the seams between them from the strips.</summary>
    private void RunGroups(JxlFrameDecoder decoder, ISink sink)
    {
        JxlVarDct varDct = decoder.BeginGroups(_lfFrame);
        _sigma = varDct.EpfSigma;
        _sigmaBlocksX = varDct.BlocksX;
        int b2 = 2 * _border;
        if (_border > 0)
        {
            _rowStrips = new float[_groupsY - 1][][];
            for (int j = 0; j < _rowStrips.Length; j++)
            {
                int y = (j + 1) * _groupDim;
                int rows = Math.Min(_height, y + b2) - (y - b2);
                _rowStrips[j] = [new float[rows * _width], new float[rows * _width], new float[rows * _width]];
            }

            _columnStrips = new float[_groupsX - 1][][];
            for (int i = 0; i < _columnStrips.Length; i++)
            {
                int x = (i + 1) * _groupDim;
                int columns = Math.Min(_width, x + b2) - (x - b2);
                _columnStrips[i] = [new float[columns * _height], new float[columns * _height], new float[columns * _height]];
            }
        }

        // Each group: decoded, kept next to its seams, and its inner part rendered.
        decoder.GroupParallel.For(_groupsX * _groupsY, g =>
        {
            Worker worker = Take();
            try
            {
                decoder.DecodeGroupPixels(g, worker.Group);
                int gx = g % _groupsX;
                int gy = g / _groupsX;
                int x0 = gx * _groupDim;
                int y0 = gy * _groupDim;
                int x1 = Math.Min(_width, x0 + _groupDim);
                int y1 = Math.Min(_height, y0 + _groupDim);
                Window source = new(worker.Group.Planes, x0, y0, _groupDim);
                KeepStrips(source, x0, y0, x1, y1);
                int ix0 = gx > 0 ? x0 + _border : x0;
                int iy0 = gy > 0 ? y0 + _border : y0;
                int ix1 = gx < _groupsX - 1 ? x1 - _border : x1;
                int iy1 = gy < _groupsY - 1 ? y1 - _border : y1;
                RenderArea(source, ix0, iy0, ix1, iy1, worker, sink);
            }
            finally
            {
                _workers.Add(worker);
            }
        });
        decoder.EndGroups();
        JxlStageTimes.Lap(JxlStage.Entropy);

        // The seams: the rows across every seam between group rows, then the columns across those between group columns.
        List<(int Strip, bool Rows, int X0, int Y0, int X1, int Y1)> seams = [];
        for (int j = 0; j < _rowStrips.Length; j++)
        {
            int y = (j + 1) * _groupDim;
            for (int x = 0; x < _width; x += _groupDim)
            {
                seams.Add((j, true, x, y - _border, Math.Min(_width, x + _groupDim), Math.Min(_height, y + _border)));
            }
        }

        for (int i = 0; i < _columnStrips.Length; i++)
        {
            int x = (i + 1) * _groupDim;
            for (int gy = 0; gy < _groupsY; gy++)
            {
                int y0 = (gy * _groupDim) + (gy > 0 ? _border : 0);
                int y1 = Math.Min(_height, (gy + 1) * _groupDim) - (gy < _groupsY - 1 ? _border : 0);
                if (y1 > y0)
                {
                    seams.Add((i, false, x - _border, y0, Math.Min(_width, x + _border), y1));
                }
            }
        }

        _parallel.For(seams.Count, k =>
        {
            (int strip, bool rows, int x0, int y0, int x1, int y1) = seams[k];
            Window source = rows
                ? new Window(_rowStrips[strip], 0, ((strip + 1) * _groupDim) - b2, _width)
                : new Window(_columnStrips[strip], ((strip + 1) * _groupDim) - b2, 0, Math.Min(_width, ((strip + 1) * _groupDim) + b2) - (((strip + 1) * _groupDim) - b2));
            Worker worker = Take();
            try
            {
                RenderArea(source, x0, y0, x1, y1, worker, sink);
            }
            finally
            {
                _workers.Add(worker);
            }
        }, minimumPerThread: 4);
    }

    /// <summary>Writes the alpha sample of every pixel from the alpha channel, as <c>JxlImageDecoder.Plane</c> does; the color steps left it 1.</summary>
    private void WriteAlpha<TPixel>(PixelPlane<TPixel> output)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        JxlImageHeader h = _file!.Header;
        int index = h.AlphaIndex;
        PixelLayoutInfo layout = TPixel.Layout;
        if (index < 0 || !layout.HasAlpha)
        {
            return;
        }

        int[] data = _decoder!.ExtraChannel(index).Data;
        JxlBitDepth depth = h.ExtraChannels[index].BitDepth;
        int samples = layout.ChannelCount;
        int width = _width;
        _parallel.For(_height, y =>
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(output.Row(y));
            int at = y * width;
            for (int x = 0; x < width; x++)
            {
                float f = JxlImageDecoder.Float(data[at + x], depth);
                int i = (x * samples) + samples - 1;
                switch (layout.ChannelType)
                {
                    case PixelChannelType.Unorm8:
                        bytes[i] = (byte)MathF.Round(Math.Clamp(f, 0, 1) * 255);
                        break;
                    case PixelChannelType.Unorm16:
                        MemoryMarshal.Cast<byte, ushort>(bytes)[i] = (ushort)MathF.Round(Math.Clamp(f, 0, 1) * 65535);
                        break;
                    case PixelChannelType.Float16:
                        MemoryMarshal.Cast<byte, Half>(bytes)[i] = (Half)f;
                        break;
                    default:
                        MemoryMarshal.Cast<byte, float>(bytes)[i] = f;
                        break;
                }
            }
        }, minimumPerThread: 16);
    }

    private Worker Take() => _workers.TryTake(out Worker? worker) ? worker : new Worker(_groupDim, _border);

    /// <summary>Copies the part of a group's pixels within 2 × border of a seam into that seam's strip.</summary>
    private void KeepStrips(Window source, int x0, int y0, int x1, int y1)
    {
        int b2 = 2 * _border;
        for (int j = 0; j < _rowStrips.Length; j++)
        {
            int top = ((j + 1) * _groupDim) - b2;
            int from = Math.Max(y0, top);
            int to = Math.Min(y1, Math.Min(_height, top + (2 * b2)));
            for (int c = 0; c < 3; c++)
            {
                for (int y = from; y < to; y++)
                {
                    source.Planes[c].AsSpan(source.Index(x0, y), x1 - x0).CopyTo(_rowStrips[j][c].AsSpan(((y - top) * _width) + x0));
                }
            }
        }

        for (int i = 0; i < _columnStrips.Length; i++)
        {
            int left = ((i + 1) * _groupDim) - b2;
            int stride = Math.Min(_width, left + (2 * b2)) - left;
            int from = Math.Max(x0, left);
            int to = Math.Min(x1, left + stride);
            if (to <= from)
            {
                continue;
            }

            for (int c = 0; c < 3; c++)
            {
                for (int y = y0; y < y1; y++)
                {
                    source.Planes[c].AsSpan(source.Index(from, y), to - from).CopyTo(_columnStrips[i][c].AsSpan((y * stride) + from - left));
                }
            }
        }
    }

    /// <summary>Renders the pixels from (<paramref name="x0"/>, <paramref name="y0"/>) to (<paramref name="x1"/>, <paramref name="y1"/>) into the output, in tiles.</summary>
    private void RenderArea(Window source, int x0, int y0, int x1, int y1, Worker worker, ISink sink)
    {
        for (int ty = y0; ty < y1; ty += TileRows)
        {
            for (int tx = x0; tx < x1; tx += _groupDim)
            {
                RenderTile(source, tx, ty, Math.Min(x1, tx + _groupDim), Math.Min(y1, ty + TileRows), worker, sink);
            }
        }
    }

    /// <summary>
    /// Renders one tile: its pixels and the border around it fetched from <paramref name="source"/> (mirrored past the frame's
    /// edges), each filter step over a smaller area, then the sink.
    /// </summary>
    private void RenderTile(Window source, int x0, int y0, int x1, int y1, Worker worker, ISink sink)
    {
        int b = _border;
        Area area = new(x0 - b, y0 - b, x1 - x0 + (2 * b), y1 - y0 + (2 * b));
        worker.Ensure(area.Stride * area.Rows);
        float[][] input = worker.Input;
        Fetch(source, input, area, x0 - b, y0 - b, x1 + b, y1 + b);
        int rem = b;
        for (int k = 0; k < _steps.Length; k++)
        {
            rem -= _reach[k];
            int ax0 = x0 - rem, ay0 = y0 - rem, ax1 = x1 + rem, ay1 = y1 + rem;
            float[][] result = worker.Output;
            int fx0 = Math.Max(0, ax0), fy0 = Math.Max(0, ay0), fx1 = Math.Min(_width, ax1), fy1 = Math.Min(_height, ay1);
            if (_steps[k] < 0)
            {
                Gaborish(input, result, area, fx0, fy0, fx1, fy1);
            }
            else
            {
                Epf(_steps[k], input, result, area, fx0, fy0, fx1, fy1, worker);
            }

            MirrorEdges(result, area, ax0, ay0, ax1, ay1);
            worker.Swap();
            input = worker.Input;
        }

        sink.Write(input, area, x0, y0, x1, y1, worker);
    }

    /// <summary>Fills an area's buffer with the source's pixels; places past the frame's edges take the pixel mirrored into it.</summary>
    private void Fetch(Window source, float[][] buffer, Area area, int x0, int y0, int x1, int y1)
    {
        int inX0 = Math.Max(0, x0);
        int inX1 = Math.Min(_width, x1);
        for (int c = 0; c < 3; c++)
        {
            float[] from = source.Planes[c];
            float[] to = buffer[c];
            for (int y = y0; y < y1; y++)
            {
                int sy = JxlFilters.Mirror(y, _height);
                int row = area.Index(0, y);
                from.AsSpan(source.Index(inX0, sy), inX1 - inX0).CopyTo(to.AsSpan(row + inX0));
                for (int x = x0; x < inX0; x++)
                {
                    to[row + x] = from[source.Index(JxlFilters.Mirror(x, _width), sy)];
                }

                for (int x = inX1; x < x1; x++)
                {
                    to[row + x] = from[source.Index(JxlFilters.Mirror(x, _width), sy)];
                }
            }
        }
    }

    /// <summary>Fills the places of (x0, y0) to (x1, y1) past the frame's edges with the pixels mirrored into it, as the whole-frame filters read them.</summary>
    private void MirrorEdges(float[][] buffer, Area area, int x0, int y0, int x1, int y1)
    {
        int inX0 = Math.Max(0, x0);
        int inX1 = Math.Min(_width, x1);
        int inY0 = Math.Max(0, y0);
        int inY1 = Math.Min(_height, y1);
        if (inX0 == x0 && inX1 == x1 && inY0 == y0 && inY1 == y1)
        {
            return;
        }

        for (int c = 0; c < 3; c++)
        {
            float[] p = buffer[c];
            for (int y = inY0; y < inY1; y++)
            {
                int row = area.Index(0, y);
                for (int x = x0; x < inX0; x++)
                {
                    p[row + x] = p[row + JxlFilters.Mirror(x, _width)];
                }

                for (int x = inX1; x < x1; x++)
                {
                    p[row + x] = p[row + JxlFilters.Mirror(x, _width)];
                }
            }

            for (int y = y0; y < y1; y++)
            {
                if (y >= inY0 && y < inY1)
                {
                    continue;
                }

                p.AsSpan(area.Index(x0, JxlFilters.Mirror(y, _height)), x1 - x0).CopyTo(p.AsSpan(area.Index(x0, y)));
            }
        }
    }

    /// <summary>Gaborish (J.2) on (x0, y0) to (x1, y1): <see cref="JxlFilters.Gaborish"/>'s arithmetic with fused multiply-adds, the neighbours read from the buffer's border.</summary>
    private void Gaborish(float[][] input, float[][] output, Area area, int x0, int y0, int x1, int y1)
    {
        float[] weights = _frame.LoopFilter.GaborishWeights;
        for (int c = 0; c < 3; c++)
        {
            float w0 = weights[2 * c];
            float w1 = weights[(2 * c) + 1];
            float norm = 1 / (1 + (4 * w0) + (4 * w1));
            ref float p = ref MemoryMarshal.GetArrayDataReference(input[c]);
            ref float o = ref MemoryMarshal.GetArrayDataReference(output[c]);
            for (int y = y0; y < y1; y++)
            {
                int row = area.Index(x0, y);
                GaborishRow(ref Unsafe.Add(ref p, row - area.Stride), ref Unsafe.Add(ref p, row), ref Unsafe.Add(ref p, row + area.Stride), ref Unsafe.Add(ref o, row), x1 - x0, w0, w1, norm);
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="n"/> pixels of one row of Gaborish from the pixels above, at and below them. The places of the
    /// 3×3 window are stepped along together; the last vector ends at the row's end.
    /// </summary>
    private static void GaborishRow(ref float up, ref float mid, ref float down, ref float o, nint n, float w0, float w1, float norm)
    {
        nint lanes = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && n >= lanes)
        {
            Vector<float> vw0 = new(w0);
            Vector<float> vw1 = new(w1);
            Vector<float> vnorm = new(norm);
            ref float upLeft = ref Unsafe.Subtract(ref up, 1);
            ref float midLeft = ref Unsafe.Subtract(ref mid, 1);
            ref float downLeft = ref Unsafe.Subtract(ref down, 1);
            ref float upRight = ref Unsafe.Add(ref up, 1);
            ref float midRight = ref Unsafe.Add(ref mid, 1);
            ref float downRight = ref Unsafe.Add(ref down, 1);
            for (nint next = 0; next < n; next += lanes)
            {
                nuint x = (nuint)Math.Min(next, n - lanes);
                Vector<float> side = Vector.LoadUnsafe(ref up, x) + Vector.LoadUnsafe(ref down, x) + Vector.LoadUnsafe(ref midLeft, x) + Vector.LoadUnsafe(ref midRight, x);
                Vector<float> diag = Vector.LoadUnsafe(ref upLeft, x) + Vector.LoadUnsafe(ref upRight, x) + Vector.LoadUnsafe(ref downLeft, x) + Vector.LoadUnsafe(ref downRight, x);
                (MulAdd(diag, vw1, MulAdd(side, vw0, Vector.LoadUnsafe(ref mid, x))) * vnorm).StoreUnsafe(ref o, x);
            }

            return;
        }

        for (nint x = 0; x < n; x++)
        {
            float side = Unsafe.Add(ref up, x) + Unsafe.Add(ref down, x) + Unsafe.Add(ref mid, x - 1) + Unsafe.Add(ref mid, x + 1);
            float diag = Unsafe.Add(ref up, x - 1) + Unsafe.Add(ref up, x + 1) + Unsafe.Add(ref down, x - 1) + Unsafe.Add(ref down, x + 1);
            Unsafe.Add(ref o, x) = MulAdd(diag, w1, MulAdd(side, w0, Unsafe.Add(ref mid, x))) * norm;
        }
    }

    /// <summary>
    /// One EPF step (J.3) on (x0, y0) to (x1, y1): <see cref="JxlFilters.Epf"/>'s arithmetic, the rows of one block row at a
    /// time, the neighbours read from the buffer's border. Blocks whose sigma is under 0.3 keep their input, so they are only
    /// copied (libjxl's kMinSigma, <c>stage_epf.cc</c>), and only the runs of filtered blocks between them are worked out.
    /// </summary>
    private void Epf(int step, float[][] input, float[][] output, Area area, int x0, int y0, int x1, int y1, Worker worker)
    {
        float[]? sigma = _sigma;
        int blocksX = _sigmaBlocksX;

        // The runs of filtered blocks of one block row, as (first pixel, end) pairs.
        Span<int> runs = stackalloc int[(x1 - x0) / 8 + 4];
        for (int band = y0; band < y1;)
        {
            int bandEnd = Math.Min(y1, (band & ~7) + 8);
            int row = sigma is null ? 0 : (band >> 3) * blocksX;
            int count = 0;
            for (int x = x0; x < x1;)
            {
                bool skip = !(BlockSigma(sigma, row, x) >= MinSigma);
                int end = Math.Min(x1, (x & ~7) + 8);
                while (end < x1 && !(BlockSigma(sigma, row, end) >= MinSigma) == skip)
                {
                    end = Math.Min(x1, end + 8);
                }

                if (skip)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        for (int y = band; y < bandEnd; y++)
                        {
                            int at = area.Index(x, y);
                            input[c].AsSpan(at, end - x).CopyTo(output[c].AsSpan(at));
                        }
                    }
                }
                else
                {
                    runs[count++] = x;
                    runs[count++] = end;
                }

                x = end;
            }

            if (count > 0)
            {
                EpfBand(step, input, output, area, x0, band, x1, bandEnd, row, runs[..count], worker);
            }

            band = bandEnd;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float BlockSigma(float[]? sigma, int row, int x) => sigma is null ? _modularSigma : sigma[row + (x >> 3)];

    /// <summary>
    /// Filters the <paramref name="runs"/> of blocks in the rows <paramref name="band"/> to <paramref name="bandEnd"/> of one
    /// block row, within the columns <paramref name="x0"/> to <paramref name="x1"/>. Each tap's patch
    /// distance (its weighted differences summed over the patch) is worked out once for the rows' pixels, and only for one tap
    /// of each opposite pair: the distance for âˆ’t at z is the one for t at z âˆ’ t, since the differences are absolute, so the
    /// other tap reads it shifted. The weights are applied with fused multiply-adds and the sums divided by one reciprocal.
    /// </summary>
    private void EpfBand(int step, float[][] input, float[][] output, Area area, int x0, int band, int x1, int bandEnd, int sigmaRow, ReadOnlySpan<int> runs, Worker worker)
    {
        JxlLoopFilter lf = _frame.LoopFilter;
        int[] kernel = step == 0 ? EpfKernel0 : EpfKernel12;
        int[] dist = step switch { 0 => EpfDistance0, 1 => EpfDistance1, _ => EpfDistance2 };
        float stepMultiplier = step == 0 ? lf.Pass0SigmaScale : step == 2 ? lf.Pass2SigmaScale : 1;
        float k0 = lf.ChannelScale[0];
        float k1 = lf.ChannelScale[1];
        float k2 = lf.ChannelScale[2];
        int taps = kernel.Length / 2;
        int reach = step == 2 ? 0 : 1;
        int width = x1 - x0;
        float[] p0 = input[0];
        float[] p1 = input[1];
        float[] p2 = input[2];

        // Each tap's pair (the tap of the two with ty > 0, or ty = 0 and tx > 0, holds the distances) and where it reads them:
        // at z for that tap, at z + t for its opposite.
        Span<int> pairOf = stackalloc int[taps];
        Span<int> pairTap = stackalloc int[taps];
        int pairs = 0;
        for (int k = 0; k < taps; k++)
        {
            int tx = kernel[2 * k];
            int ty = kernel[(2 * k) + 1];
            if (ty > 0 || (ty == 0 && tx > 0))
            {
                pairTap[pairs] = k;
                pairOf[k] = pairs++;
            }
        }

        for (int k = 0; k < taps; k++)
        {
            int tx = kernel[2 * k];
            int ty = kernel[(2 * k) + 1];
            if (!(ty > 0 || (ty == 0 && tx > 0)))
            {
                for (int j = 0; j < pairs; j++)
                {
                    if (kernel[2 * pairTap[j]] == -tx && kernel[(2 * pairTap[j]) + 1] == -ty)
                    {
                        pairOf[k] = j;
                    }
                }
            }
        }

        // A pair's distances cover the columns and, toward âˆ’t, |t| more, so its opposite can read them shifted.
        Span<int> sx0 = stackalloc int[pairs];
        Span<int> sy0 = stackalloc int[pairs];
        Span<int> sWidth = stackalloc int[pairs];
        Span<int> sStart = stackalloc int[pairs];
        Span<int> sRows = stackalloc int[pairs];
        Span<int> tapAt = stackalloc int[taps];
        Span<int> tapOffsets = stackalloc int[taps];
        for (int k = 0; k < taps; k++)
        {
            tapOffsets[k] = (kernel[(2 * k) + 1] * area.Stride) + kernel[2 * k];
        }

        int total = 0;
        int scratch = 0;
        for (int j = 0; j < pairs; j++)
        {
            int tx = kernel[2 * pairTap[j]];
            int ty = kernel[(2 * pairTap[j]) + 1];
            sx0[j] = x0 + Math.Min(0, -tx);
            sy0[j] = band + Math.Min(0, -ty);
            sWidth[j] = width + Math.Abs(tx);
            int rows = bandEnd - band + Math.Abs(ty);
            sStart[j] = total;
            sRows[j] = rows;
            total += sWidth[j] * rows;
            scratch = Math.Max(scratch, (sWidth[j] + (2 * reach)) * (rows + (2 * reach)));
        }

        float[] w = worker.Differences(total + (reach == 0 ? 0 : scratch));
        for (int run = 0; run < runs.Length; run += 2)
        {
            // The columns of a pair's distances that this run reads.
            int column = runs[run] - x0;
            for (int j = 0; j < pairs; j++)
            {
                int tx = kernel[2 * pairTap[j]];
                int shift = tapOffsets[pairTap[j]];
                int columns = runs[run + 1] - runs[run] + Math.Abs(tx);
                int rows = sRows[j];
                int to = sStart[j] + column;
                int left = sx0[j] + column;
                if (reach == 0)
                {
                    // A one-place patch: the distances are the differences.
                    Differences(p0, p1, p2, w, to, sWidth[j], columns, rows, area.Index(left, sy0[j]), area.Stride, shift, k0, k1, k2);
                    continue;
                }

                // The differences one place further each way, then each place's sum over the patch in the patch's order.
                int dWidth = columns + (2 * reach);
                Differences(p0, p1, p2, w, total, dWidth, dWidth, rows + (2 * reach), area.Index(left - reach, sy0[j] - reach), area.Stride, shift, k0, k1, k2);
                PatchSums(w, total, dWidth, w.AsSpan(to, (sWidth[j] * (rows - 1)) + columns), sWidth[j], columns, rows, dist, reach);
            }
        }

        // The factors, 6.6 (√0.5 − 1) / sigma · sm, one row for the block row's inner rows (whose first and last columns in
        // each block take the edge factor) and one for its first and last rows.
        float scaleFactor = 6.6f * (MathF.Sqrt(0.5f) - 1);
        float edgeMultiplier = stepMultiplier * lf.BorderSadMul;
        Span<float> factors = worker.Factor(2 * width);
        Span<float> inner = factors[..width];
        Span<float> border = factors.Slice(width, width);
        float[]? sigma = _sigma;
        for (int run = 0; run < runs.Length; run += 2)
        {
            for (int x = runs[run]; x < runs[run + 1];)
            {
                int end = Math.Min(runs[run + 1], (x & ~7) + 8);
                float t = scaleFactor / BlockSigma(sigma, sigmaRow, x);
                float fi = t * stepMultiplier;
                float fe = t * edgeMultiplier;
                border[(x - x0)..(end - x0)].Fill(fe);
                for (; x < end; x++)
                {
                    inner[x - x0] = (x & 7) is 0 or 7 ? fe : fi;
                }
            }
        }

        // Where each tap's distances for the first row's first column are, and how far the next row's are.
        Span<int> tapRow = stackalloc int[taps];
        for (int k = 0; k < taps; k++)
        {
            int j = pairOf[k];
            bool own = pairTap[j] == k;
            int ox = own ? 0 : kernel[2 * k];
            int oy = own ? 0 : kernel[(2 * k) + 1];
            tapAt[k] = sStart[j] + ((band + oy - sy0[j]) * sWidth[j]) + x0 + ox - sx0[j];
            tapRow[k] = sWidth[j];
        }

        ref float r0 = ref MemoryMarshal.GetArrayDataReference(p0);
        ref float r1 = ref MemoryMarshal.GetArrayDataReference(p1);
        ref float r2 = ref MemoryMarshal.GetArrayDataReference(p2);
        ref float o0 = ref MemoryMarshal.GetArrayDataReference(output[0]);
        ref float o1 = ref MemoryMarshal.GetArrayDataReference(output[1]);
        ref float o2 = ref MemoryMarshal.GetArrayDataReference(output[2]);
        ref float wr = ref MemoryMarshal.GetArrayDataReference(w);
        Span<int> rowAt = stackalloc int[taps];
        for (int run = 0; run < runs.Length; run += 2)
        {
            int column = runs[run] - x0;
            int length = runs[run + 1] - runs[run];
            for (int y = band; y < bandEnd; y++)
            {
                Span<float> factor = (((y + 1) & 6) == 0 ? border : inner).Slice(column, length);
                for (int k = 0; k < taps; k++)
                {
                    rowAt[k] = tapAt[k] + ((y - band) * tapRow[k]) + column;
                }

                int at = area.Index(runs[run], y);
                if (Vector.IsHardwareAccelerated && length >= Vector<float>.Count)
                {
                    ref float fr = ref MemoryMarshal.GetReference(factor);
                    if (step == 0)
                    {
                        Epf12(ref r0, ref r1, ref r2, ref o0, ref o1, ref o2, ref wr, rowAt, ref fr, at, area.Stride, length);
                    }
                    else
                    {
                        Epf4(ref r0, ref r1, ref r2, ref o0, ref o1, ref o2, ref wr, rowAt, ref fr, at, area.Stride, length);
                    }

                    continue;
                }

                for (int px = 0; px < length; px++)
                {
                    int a = at + px;
                    float f = factor[px];
                    float s0 = p0[a];
                    float s1 = p1[a];
                    float s2 = p2[a];
                    float sumW = 1;
                    for (int k = 0; k < taps; k++)
                    {
                        float weight = MathF.Max(0, MulAdd(w[rowAt[k] + px], f, 1));
                        int t = a + tapOffsets[k];
                        sumW += weight;
                        s0 = MulAdd(weight, p0[t], s0);
                        s1 = MulAdd(weight, p1[t], s1);
                        s2 = MulAdd(weight, p2[t], s2);
                    }

                    float inverse = 1 / sumW;
                    output[0][a] = s0 * inverse;
                    output[1][a] = s1 * inverse;
                    output[2][a] = s2 * inverse;
                }
            }
        }
    }

    /// <summary>
    /// A row of EPF step 1 or 2, a vector at a time: the four taps of <see cref="EpfKernel12"/> written out. The last vector
    /// ends at the row's end, over pixels already filtered, which come out the same.
    /// </summary>
    private static void Epf4(ref float r0, ref float r1, ref float r2, ref float o0, ref float o1, ref float o2, ref float wr,
        ReadOnlySpan<int> tapAt, ref float factor, nint at, nint stride, nint width)
    {
        ref float d0 = ref Unsafe.Add(ref wr, tapAt[0]);
        ref float d1 = ref Unsafe.Add(ref wr, tapAt[1]);
        ref float d2 = ref Unsafe.Add(ref wr, tapAt[2]);
        ref float d3 = ref Unsafe.Add(ref wr, tapAt[3]);
        nint lanes = Vector<float>.Count;
        for (nint next = 0; next < width; next += lanes)
        {
            nint x = Math.Min(next, width - lanes);
            nint a = at + x;
            Vector<float> f = Vector.LoadUnsafe(ref factor, (nuint)x);
            Vector<float> s0 = Vector.LoadUnsafe(ref r0, (nuint)a);
            Vector<float> s1 = Vector.LoadUnsafe(ref r1, (nuint)a);
            Vector<float> s2 = Vector.LoadUnsafe(ref r2, (nuint)a);
            Vector<float> sumW = Vector<float>.One;
            EpfTap(Vector.LoadUnsafe(ref d0, (nuint)x), f, a - stride, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref d1, (nuint)x), f, a + stride, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref d2, (nuint)x), f, a - 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref d3, (nuint)x), f, a + 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            Vector<float> inverse = Vector<float>.One / sumW;
            (s0 * inverse).StoreUnsafe(ref o0, (nuint)a);
            (s1 * inverse).StoreUnsafe(ref o1, (nuint)a);
            (s2 * inverse).StoreUnsafe(ref o2, (nuint)a);
        }
    }

    /// <summary>A row of EPF step 0: as <see cref="Epf4"/>, with the twelve taps of <see cref="EpfKernel0"/>.</summary>
    private static void Epf12(ref float r0, ref float r1, ref float r2, ref float o0, ref float o1, ref float o2, ref float wr,
        ReadOnlySpan<int> tapAt, ref float factor, nint at, nint stride, nint width)
    {
        nint d0 = tapAt[0], d1 = tapAt[1], d2 = tapAt[2], d3 = tapAt[3], d4 = tapAt[4], d5 = tapAt[5];
        nint d6 = tapAt[6], d7 = tapAt[7], d8 = tapAt[8], d9 = tapAt[9], d10 = tapAt[10], d11 = tapAt[11];
        nint lanes = Vector<float>.Count;
        for (nint next = 0; next < width; next += lanes)
        {
            nint x = Math.Min(next, width - lanes);
            nint a = at + x;
            Vector<float> f = Vector.LoadUnsafe(ref factor, (nuint)x);
            Vector<float> s0 = Vector.LoadUnsafe(ref r0, (nuint)a);
            Vector<float> s1 = Vector.LoadUnsafe(ref r1, (nuint)a);
            Vector<float> s2 = Vector.LoadUnsafe(ref r2, (nuint)a);
            Vector<float> sumW = Vector<float>.One;
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d0 + x)), f, a - (2 * stride), ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d1 + x)), f, a - stride - 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d2 + x)), f, a - stride, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d3 + x)), f, a - stride + 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d4 + x)), f, a - 2, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d5 + x)), f, a - 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d6 + x)), f, a + 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d7 + x)), f, a + 2, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d8 + x)), f, a + stride - 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d9 + x)), f, a + stride, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d10 + x)), f, a + stride + 1, ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            EpfTap(Vector.LoadUnsafe(ref wr, (nuint)(d11 + x)), f, a + (2 * stride), ref r0, ref r1, ref r2, ref sumW, ref s0, ref s1, ref s2);
            Vector<float> inverse = Vector<float>.One / sumW;
            (s0 * inverse).StoreUnsafe(ref o0, (nuint)a);
            (s1 * inverse).StoreUnsafe(ref o1, (nuint)a);
            (s2 * inverse).StoreUnsafe(ref o2, (nuint)a);
        }
    }

    /// <summary>Adds the samples at <paramref name="t"/>, weighted by the patch distance <paramref name="d"/>, to the sums.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EpfTap(Vector<float> d, Vector<float> f, nint t, ref float r0, ref float r1, ref float r2,
        ref Vector<float> sumW, ref Vector<float> s0, ref Vector<float> s1, ref Vector<float> s2)
    {
        Vector<float> weight = MaxZero(MulAdd(d, f, Vector<float>.One));
        sumW += weight;
        s0 = MulAdd(weight, Vector.LoadUnsafe(ref r0, (nuint)t), s0);
        s1 = MulAdd(weight, Vector.LoadUnsafe(ref r1, (nuint)t), s1);
        s2 = MulAdd(weight, Vector.LoadUnsafe(ref r2, (nuint)t), s2);
    }

    /// <summary>
    /// Writes each place's patch distance: the sum of the differences (<paramref name="dWidth"/> a row from
    /// <paramref name="dStart"/> in <paramref name="w"/>, <paramref name="reach"/> places more each way) over the patch offsets
    /// <paramref name="dist"/>, added in their order.
    /// </summary>
    private static void PatchSums(float[] w, int dStart, int dWidth, Span<float> sums, int sStride, int columns, int rows, int[] dist, int reach)
    {
        // Both patches of more than one place have five.
        int center = dStart + (reach * dWidth) + reach;
        nint o0 = center + (dist[1] * dWidth) + dist[0];
        nint o1 = center + (dist[3] * dWidth) + dist[2];
        nint o2 = center + (dist[5] * dWidth) + dist[4];
        nint o3 = center + (dist[7] * dWidth) + dist[6];
        nint o4 = center + (dist[9] * dWidth) + dist[8];
        ref float wr = ref MemoryMarshal.GetArrayDataReference(w);
        ref float sr = ref MemoryMarshal.GetReference(sums);
        int lanes = Vector<float>.Count;
        bool vectors = Vector.IsHardwareAccelerated && columns >= lanes;
        for (int r = 0; r < rows; r++)
        {
            nint from = r * dWidth;
            nint to = r * sStride;
            if (vectors)
            {
                for (int next = 0; next < columns; next += lanes)
                {
                    int x = Math.Min(next, columns - lanes);
                    nint at = from + x;
                    Vector<float> d = Vector.LoadUnsafe(ref wr, (nuint)(o0 + at)) + Vector.LoadUnsafe(ref wr, (nuint)(o1 + at))
                        + Vector.LoadUnsafe(ref wr, (nuint)(o2 + at)) + Vector.LoadUnsafe(ref wr, (nuint)(o3 + at)) + Vector.LoadUnsafe(ref wr, (nuint)(o4 + at));
                    d.StoreUnsafe(ref sr, (nuint)(to + x));
                }

                continue;
            }

            for (int x = 0; x < columns; x++)
            {
                nint at = from + x;
                Unsafe.Add(ref sr, to + x) = Unsafe.Add(ref wr, o0 + at) + Unsafe.Add(ref wr, o1 + at) + Unsafe.Add(ref wr, o2 + at)
                    + Unsafe.Add(ref wr, o3 + at) + Unsafe.Add(ref wr, o4 + at);
            }
        }
    }

    /// <summary>
    /// Writes the weighted three-channel difference |p(z + shift) − p(z)| for a rectangle of <paramref name="columns"/> ×
    /// <paramref name="rows"/> places, the first at <paramref name="from"/> in the planes (rows <paramref name="stride"/>
    /// apart), into <paramref name="w"/> from <paramref name="to"/> (rows <paramref name="toStride"/> apart).
    /// </summary>
    private static void Differences(float[] p0, float[] p1, float[] p2, float[] w, int to, int toStride, int columns, int rows,
        int from, int stride, int shift, float k0, float k1, float k2)
    {
        ref float r0 = ref MemoryMarshal.GetArrayDataReference(p0);
        ref float r1 = ref MemoryMarshal.GetArrayDataReference(p1);
        ref float r2 = ref MemoryMarshal.GetArrayDataReference(p2);
        ref float wr = ref MemoryMarshal.GetArrayDataReference(w);
        int lanes = Vector<float>.Count;
        if (Vector.IsHardwareAccelerated && columns >= lanes)
        {
            Vector<float> v0 = new(k0);
            Vector<float> v1 = new(k1);
            Vector<float> v2 = new(k2);
            for (int r = 0; r < rows; r++)
            {
                int b = from + (r * stride);
                for (int next = 0; next < columns; next += lanes)
                {
                    int z = Math.Min(next, columns - lanes);
                    int here = b + z;
                    Vector<float> d = MulAdd(v2, Vector.Abs(Load(ref r2, here + shift) - Load(ref r2, here)),
                        MulAdd(v1, Vector.Abs(Load(ref r1, here + shift) - Load(ref r1, here)), v0 * Vector.Abs(Load(ref r0, here + shift) - Load(ref r0, here))));
                    Store(ref wr, to + (r * toStride) + z, d);
                }
            }

            return;
        }

        for (int r = 0; r < rows; r++)
        {
            int b = from + (r * stride);
            for (int z = 0; z < columns; z++)
            {
                int here = b + z;
                w[to + (r * toStride) + z] = MulAdd(k2, MathF.Abs(p2[here + shift] - p2[here]),
                    MulAdd(k1, MathF.Abs(p1[here + shift] - p1[here]), k0 * MathF.Abs(p0[here + shift] - p0[here])));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> MaxZero(Vector<float> v) => JxlFilters.MaxZero(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MulAdd(float a, float b, float c) => JxlFilters.MulAdd(a, b, c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> MulAdd(Vector<float> a, Vector<float> b, Vector<float> c) => JxlFilters.MulAdd(a, b, c);

    /// <summary>
    /// Writes a row of pixels from the color planes at <paramref name="at"/>: what <c>JxlImageDecoder.Plane</c> writes for float
    /// color with no alpha channel coded (alpha 1), clamped, scaled and rounded to nearest even for integer types.
    /// </summary>
    private static void WriteRow<TPixel>(Span<TPixel> row, float[][] color, int at)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        PixelLayoutInfo layout = TPixel.Layout;
        int samples = layout.ChannelCount;
        bool alpha = layout.HasAlpha;
        int colorSamples = alpha ? samples - 1 : samples;
        int width = row.Length;
        Span<byte> bytes = MemoryMarshal.AsBytes(row);
        if (layout.ChannelType == PixelChannelType.Unorm8 && (samples is 1 or 3 ? !alpha : samples == 4 && alpha) && Vector128.IsHardwareAccelerated)
        {
            if (System.Runtime.Intrinsics.X86.Avx2.IsSupported && Vector256.IsHardwareAccelerated)
            {
                WriteBytes(bytes, color, at, samples);
            }
            else
            {
                WriteBytes128(bytes, color, at, samples);
            }

            return;
        }

        for (int s = 0; s < samples; s++)
        {
            float[]? plane = alpha && s == samples - 1 ? null : color[Math.Min(s, colorSamples - 1) % 3];
            switch (layout.ChannelType)
            {
                case PixelChannelType.Unorm8:
                    {
                        int x0 = 0;
                        if (plane is not null && System.Runtime.Intrinsics.X86.Avx.IsSupported)
                        {
                            Span<int> rounded = stackalloc int[8];
                            Vector256<float> zero = Vector256<float>.Zero;
                            Vector256<float> one = Vector256<float>.One;
                            Vector256<float> max = Vector256.Create(255f);
                            for (; x0 + 8 <= width; x0 += 8)
                            {
                                Vector256<float> f = Vector256.Create(plane.AsSpan(at + x0, 8));
                                f = Vector256.Min(Vector256.Max(f, zero), one) * max;
                                System.Runtime.Intrinsics.X86.Avx.ConvertToVector256Int32(System.Runtime.Intrinsics.X86.Avx.RoundToNearestInteger(f)).CopyTo(rounded);
                                for (int k = 0; k < 8; k++)
                                {
                                    bytes[((x0 + k) * samples) + s] = (byte)rounded[k];
                                }
                            }
                        }

                        for (int x = x0; x < width; x++)
                        {
                            float f = plane is null ? 1f : plane[at + x];
                            bytes[(x * samples) + s] = (byte)MathF.Round(Math.Clamp(f, 0, 1) * 255);
                        }

                        break;
                    }

                case PixelChannelType.Unorm16:
                    {
                        Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(bytes);
                        for (int x = 0; x < width; x++)
                        {
                            float f = plane is null ? 1f : plane[at + x];
                            words[(x * samples) + s] = (ushort)MathF.Round(Math.Clamp(f, 0, 1) * 65535);
                        }

                        break;
                    }

                case PixelChannelType.Float16:
                    {
                        Span<Half> halves = MemoryMarshal.Cast<byte, Half>(bytes);
                        for (int x = 0; x < width; x++)
                        {
                            halves[(x * samples) + s] = (Half)(plane is null ? 1f : plane[at + x]);
                        }

                        break;
                    }

                default:
                    {
                        Span<float> floats = MemoryMarshal.Cast<byte, float>(bytes);
                        for (int x = 0; x < width; x++)
                        {
                            floats[(x * samples) + s] = plane is null ? 1f : plane[at + x];
                        }

                        break;
                    }
            }
        }
    }

    /// <summary>
    /// Writes a row of 8-bit gray, RGB or RGBA (alpha 255), eight pixels at a time: each sample clamped, scaled and rounded to
    /// nearest even as <see cref="WriteRow"/> does, then narrowed to bytes and the channels interleaved with byte shuffles.
    /// </summary>
    private static void WriteBytes(Span<byte> bytes, float[][] color, int at, int samples)
    {
        int width = bytes.Length / samples;
        ref byte to = ref MemoryMarshal.GetReference(bytes);
        float[] p0 = color[0];
        float[] p1 = color[samples == 1 ? 0 : 1];
        float[] p2 = color[samples == 1 ? 0 : 2];
        int x = 0;
        for (; x + 8 <= width; x += 8)
        {
            Store8(ref to, x, samples, Round8(Load8(p0, at + x)), Round8(Load8(p1, at + x)), Round8(Load8(p2, at + x)));
        }

        WriteBytesTail(bytes, color, at, samples, x);
    }

    /// <summary>
    /// Writes a row of XYB as 8-bit sRGB gray, RGB or RGBA (alpha 255), eight pixels at a time with each step kept in registers:
    /// the same arithmetic as <see cref="JxlImageDecoder.ToColorSpace(float[][], int, int, JxlFile)"/> (XYB to linear sRGB,
    /// the sRGB curve) and <see cref="WriteBytes"/>; a row of under eight pixels through those.
    /// </summary>
    internal static void WriteSrgbBytes(Span<byte> bytes, float[][] color, int at, int samples, in JxlXyb8 xyb, JxlFile file)
    {
        int width = bytes.Length / samples;
        ref byte to = ref MemoryMarshal.GetReference(bytes);
        float[] p0 = color[0];
        float[] p1 = color[1];
        float[] p2 = color[2];
        int x = 0;
        for (; x + 8 <= width; x += 8)
        {
            (Vector256<float> r, Vector256<float> g, Vector256<float> b) = xyb.ToLinear(Load8(p0, at + x), Load8(p1, at + x), Load8(p2, at + x));
            Vector256<int> ri = Round8(JxlColor.EncodeSrgb8(r));
            Store8(ref to, x, samples, ri, samples == 1 ? ri : Round8(JxlColor.EncodeSrgb8(g)), samples == 1 ? ri : Round8(JxlColor.EncodeSrgb8(b)));
        }

        if (x < width && width >= 8)
        {
            // The last pixels as the last eight of the row, writing some again with the same values.
            x = width - 8;
            (Vector256<float> r, Vector256<float> g, Vector256<float> b) = xyb.ToLinear(Load8(p0, at + x), Load8(p1, at + x), Load8(p2, at + x));
            Vector256<int> ri = Round8(JxlColor.EncodeSrgb8(r));
            Store8(ref to, x, samples, ri, samples == 1 ? ri : Round8(JxlColor.EncodeSrgb8(g)), samples == 1 ? ri : Round8(JxlColor.EncodeSrgb8(b)));
        }
        else if (x < width)
        {
            JxlImageDecoder.ToColorSpace(color, at + x, at + width, file);
            WriteBytesTail(bytes, color, at, samples, x);
        }
    }

    /// <summary><see cref="WriteBytes"/> in 128-bit vectors (Arm64, and x86 without AVX2), eight pixels at a time.</summary>
    internal static void WriteBytes128(Span<byte> bytes, float[][] color, int at, int samples)
    {
        int width = bytes.Length / samples;
        ref byte to = ref MemoryMarshal.GetReference(bytes);
        float[] p0 = color[0];
        float[] p1 = color[samples == 1 ? 0 : 1];
        float[] p2 = color[samples == 1 ? 0 : 2];
        int x = 0;
        for (; x + 8 <= width; x += 8)
        {
            Store8(
                ref to, x, samples, Narrow(Round4(Load4(p0, at + x)), Round4(Load4(p0, at + x + 4))), Narrow(Round4(Load4(p1, at + x)), Round4(Load4(p1, at + x + 4))),
                Narrow(Round4(Load4(p2, at + x)), Round4(Load4(p2, at + x + 4))));
        }

        WriteBytesTail(bytes, color, at, samples, x);
    }

    /// <summary><see cref="WriteSrgbBytes"/> in 128-bit vectors (Arm64, needs FMA), eight pixels at a time.</summary>
    internal static void WriteSrgbBytes128(Span<byte> bytes, float[][] color, int at, int samples, in JxlXyb4 xyb, JxlFile file)
    {
        int width = bytes.Length / samples;
        ref byte to = ref MemoryMarshal.GetReference(bytes);
        int x = 0;
        for (; x + 8 <= width; x += 8)
        {
            Srgb8(ref to, x, samples, color, at, xyb);
        }

        if (x < width && width >= 8)
        {
            // The last pixels as the last eight of the row, writing some again with the same values.
            Srgb8(ref to, width - 8, samples, color, at, xyb);
        }
        else if (x < width)
        {
            JxlImageDecoder.ToColorSpace(color, at + x, at + width, file);
            WriteBytesTail(bytes, color, at, samples, x);
        }
    }

    /// <summary>Converts and stores the eight pixels at <paramref name="x"/> for <see cref="WriteSrgbBytes128"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Srgb8(ref byte to, int x, int samples, float[][] color, int at, in JxlXyb4 xyb)
    {
        float[] p0 = color[0];
        float[] p1 = color[1];
        float[] p2 = color[2];
        (Vector128<float> r0, Vector128<float> g0, Vector128<float> b0) = xyb.ToLinear(Load4(p0, at + x), Load4(p1, at + x), Load4(p2, at + x));
        (Vector128<float> r1, Vector128<float> g1, Vector128<float> b1) = xyb.ToLinear(Load4(p0, at + x + 4), Load4(p1, at + x + 4), Load4(p2, at + x + 4));
        Vector128<short> r = Narrow(Round4(JxlColor.EncodeSrgb4(r0)), Round4(JxlColor.EncodeSrgb4(r1)));
        if (samples == 1)
        {
            Store8(ref to, x, samples, r, r, r);
        }
        else
        {
            Store8(
                ref to, x, samples, r, Narrow(Round4(JxlColor.EncodeSrgb4(g0)), Round4(JxlColor.EncodeSrgb4(g1))),
                Narrow(Round4(JxlColor.EncodeSrgb4(b0)), Round4(JxlColor.EncodeSrgb4(b1))));
        }
    }

    /// <summary>
    /// Stores eight pixels of gray, RGB or RGBA (alpha 255) from their rounded samples (0 to 255 in 16-bit lanes) at pixel
    /// <paramref name="x"/>: the byte layout of the 256-bit <c>Store8</c>, by the same shuffles.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store8(ref byte to, int x, int samples, Vector128<short> r, Vector128<short> g, Vector128<short> b)
    {
        if (samples == 3)
        {
            Vector128<byte> first = Vector128.Narrow(r.AsUInt16(), g.AsUInt16());
            Vector128<byte> second = Vector128.Narrow(b.AsUInt16(), Vector128<ushort>.Zero);
            Vector128<byte> out0 = Vector128.Shuffle(first, Vector128.Create((byte)0, 8, 0x80, 1, 9, 0x80, 2, 10, 0x80, 3, 11, 0x80, 4, 12, 0x80, 5))
                | Vector128.Shuffle(second, Vector128.Create((byte)0x80, 0x80, 0, 0x80, 0x80, 1, 0x80, 0x80, 2, 0x80, 0x80, 3, 0x80, 0x80, 4, 0x80));
            Vector128<byte> out1 = Vector128.Shuffle(first, Vector128.Create((byte)13, 0x80, 6, 14, 0x80, 7, 15, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80))
                | Vector128.Shuffle(second, Vector128.Create((byte)0x80, 5, 0x80, 0x80, 6, 0x80, 0x80, 7, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80));
            out0.StoreUnsafe(ref to, (nuint)(x * 3));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, (x * 3) + 16), out1.AsUInt64().ToScalar());
        }
        else if (samples == 4)
        {
            // R, G, B and an alpha of 255 (the alpha channel, if any, is written later).
            Vector128<byte> first = Vector128.Narrow(r.AsUInt16(), g.AsUInt16());
            Vector128<byte> second = Vector128.Narrow(b.AsUInt16(), Vector128.Create((ushort)255));
            (Vector128.Shuffle(first, Vector128.Create((byte)0, 8, 0x80, 0x80, 1, 9, 0x80, 0x80, 2, 10, 0x80, 0x80, 3, 11, 0x80, 0x80))
                | Vector128.Shuffle(second, Vector128.Create((byte)0x80, 0x80, 0, 8, 0x80, 0x80, 1, 9, 0x80, 0x80, 2, 10, 0x80, 0x80, 3, 11))).StoreUnsafe(ref to, (nuint)(x * 4));
            (Vector128.Shuffle(first, Vector128.Create((byte)4, 12, 0x80, 0x80, 5, 13, 0x80, 0x80, 6, 14, 0x80, 0x80, 7, 15, 0x80, 0x80))
                | Vector128.Shuffle(second, Vector128.Create((byte)0x80, 0x80, 4, 12, 0x80, 0x80, 5, 13, 0x80, 0x80, 6, 14, 0x80, 0x80, 7, 15))).StoreUnsafe(ref to, (nuint)((x * 4) + 16));
        }
        else
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, x), Vector128.Narrow(r.AsUInt16(), Vector128<ushort>.Zero).AsUInt64().ToScalar());
        }
    }

    /// <summary>Narrows two sets of four samples of 0 to 255 to 16-bit lanes in order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Narrow(Vector128<int> a, Vector128<int> b) => Vector128.Narrow(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Load4(float[] plane, int at) => Vector128.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(plane), (nuint)at);

    /// <summary>
    /// Four samples clamped to 0 to 1, scaled to 255 and rounded to nearest even, as <c>MathF.Round(Math.Clamp(f, 0, 1) * 255)</c>
    /// (a NaN gives 0 there and here).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Round4(Vector128<float> f)
    {
        f = Vector128.MinNative(Vector128.MaxNative(f, Vector128<float>.Zero), Vector128<float>.One) * Vector128.Create(255f);
        return Vector128.Max(Vector128.ConvertToInt32Native(Vector128.Round(f)), Vector128<int>.Zero);
    }

    /// <summary>Stores eight pixels of gray, RGB or RGBA (alpha 255) from their rounded samples at pixel <paramref name="x"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store8(ref byte to, int x, int samples, Vector256<int> r, Vector256<int> g, Vector256<int> b)
    {
        if (samples == 3)
        {
            Vector128<byte> lowR = Vector128.Create((byte)0, 8, 0x80, 1, 9, 0x80, 2, 10, 0x80, 3, 11, 0x80, 4, 12, 0x80, 5);
            Vector128<byte> lowB = Vector128.Create((byte)0x80, 0x80, 0, 0x80, 0x80, 1, 0x80, 0x80, 2, 0x80, 0x80, 3, 0x80, 0x80, 4, 0x80);
            Vector128<byte> highR = Vector128.Create((byte)13, 0x80, 6, 14, 0x80, 7, 15, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
            Vector128<byte> highB = Vector128.Create((byte)0x80, 5, 0x80, 0x80, 6, 0x80, 0x80, 7, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
            Vector256<short> rg = Pack(r, g);
            Vector256<short> bz = Pack(b, Vector256<int>.Zero);
            Vector256<byte> all = Pack(rg, bz);
            Vector128<byte> first = all.GetLower();
            Vector128<byte> second = all.GetUpper();
            Vector128<byte> out0 = System.Runtime.Intrinsics.X86.Ssse3.Shuffle(first, lowR) | System.Runtime.Intrinsics.X86.Ssse3.Shuffle(second, lowB);
            Vector128<byte> out1 = System.Runtime.Intrinsics.X86.Ssse3.Shuffle(first, highR) | System.Runtime.Intrinsics.X86.Ssse3.Shuffle(second, highB);
            out0.StoreUnsafe(ref to, (nuint)(x * 3));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, (x * 3) + 16), out1.AsUInt64().ToScalar());
        }
        else if (samples == 4)
        {
            // R, G, B and an alpha of 255 (the alpha channel, if any, is written later).
            Vector128<byte> lowRg = Vector128.Create((byte)0, 8, 0x80, 0x80, 1, 9, 0x80, 0x80, 2, 10, 0x80, 0x80, 3, 11, 0x80, 0x80);
            Vector128<byte> lowBa = Vector128.Create((byte)0x80, 0x80, 0, 8, 0x80, 0x80, 1, 9, 0x80, 0x80, 2, 10, 0x80, 0x80, 3, 11);
            Vector128<byte> highRg = Vector128.Create((byte)4, 12, 0x80, 0x80, 5, 13, 0x80, 0x80, 6, 14, 0x80, 0x80, 7, 15, 0x80, 0x80);
            Vector128<byte> highBa = Vector128.Create((byte)0x80, 0x80, 4, 12, 0x80, 0x80, 5, 13, 0x80, 0x80, 6, 14, 0x80, 0x80, 7, 15);
            Vector256<short> rg = Pack(r, g);
            Vector256<short> ba = Pack(b, Vector256.Create(255));
            Vector256<byte> all = Pack(rg, ba);
            Vector128<byte> first = all.GetLower();
            Vector128<byte> second = all.GetUpper();
            (System.Runtime.Intrinsics.X86.Ssse3.Shuffle(first, lowRg) | System.Runtime.Intrinsics.X86.Ssse3.Shuffle(second, lowBa)).StoreUnsafe(ref to, (nuint)(x * 4));
            (System.Runtime.Intrinsics.X86.Ssse3.Shuffle(first, highRg) | System.Runtime.Intrinsics.X86.Ssse3.Shuffle(second, highBa)).StoreUnsafe(ref to, (nuint)((x * 4) + 16));
        }
        else
        {
            Vector256<short> v = Pack(r, Vector256<int>.Zero);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, x), Pack(v, Vector256<short>.Zero).GetLower().AsUInt64().ToScalar());
        }
    }

    /// <summary>Writes pixels <paramref name="x"/> onward of a row of 8-bit gray, RGB or RGBA (alpha 255) one at a time.</summary>
    internal static void WriteBytesTail(Span<byte> bytes, float[][] color, int at, int samples, int x)
    {
        int width = bytes.Length / samples;
        float[] p0 = color[0];
        float[] p1 = color[samples == 1 ? 0 : 1];
        float[] p2 = color[samples == 1 ? 0 : 2];
        for (; x < width; x++)
        {
            bytes[x * samples] = (byte)MathF.Round(Math.Clamp(p0[at + x], 0, 1) * 255);
            if (samples >= 3)
            {
                bytes[(x * samples) + 1] = (byte)MathF.Round(Math.Clamp(p1[at + x], 0, 1) * 255);
                bytes[(x * samples) + 2] = (byte)MathF.Round(Math.Clamp(p2[at + x], 0, 1) * 255);
            }

            if (samples == 4)
            {
                bytes[(x * 4) + 3] = 255;
            }
        }
    }

    /// <summary>Narrows samples of 0 to 255 to shorts in order (a then b), as Vector256.Narrow would, with a saturating pack and no masking.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Pack(Vector256<int> a, Vector256<int> b) =>
        System.Runtime.Intrinsics.X86.Avx2.Permute4x64(System.Runtime.Intrinsics.X86.Avx2.PackSignedSaturate(a, b).AsInt64(), 0xD8).AsInt16();

    /// <summary>Narrows samples of 0 to 255 to bytes in order (a then b).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> Pack(Vector256<short> a, Vector256<short> b) =>
        System.Runtime.Intrinsics.X86.Avx2.Permute4x64(System.Runtime.Intrinsics.X86.Avx2.PackUnsignedSaturate(a, b).AsInt64(), 0xD8).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Load8(float[] plane, int at) => Vector256.LoadUnsafe(ref MemoryMarshal.GetArrayDataReference(plane), (nuint)at);

    /// <summary>Eight samples clamped to 0 to 1, scaled to 255 and rounded to nearest even.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Round8(Vector256<float> f)
    {
        // The processor's max and min (NaN gives 0), not Vector256's, which keep NaN at a cost of four more instructions each.
        f = System.Runtime.Intrinsics.X86.Avx.Min(System.Runtime.Intrinsics.X86.Avx.Max(f, Vector256<float>.Zero), Vector256<float>.One) * Vector256.Create(255f);
        return System.Runtime.Intrinsics.X86.Avx.ConvertToVector256Int32(System.Runtime.Intrinsics.X86.Avx.RoundToNearestInteger(f));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Load(ref float origin, int at) => Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref origin, at)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(ref float origin, int at, Vector<float> value) => Unsafe.WriteUnaligned(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref origin, at)), value);

    /// <summary>Where a tile's filtered pixels go.</summary>
    private interface ISink
    {
        /// <summary>Takes the pixels (x0, y0) to (x1, y1) from the tile's planes.</summary>
        void Write(float[][] planes, Area area, int x0, int y0, int x1, int y1, Worker worker);
    }

    /// <summary>Converts a tile's pixels to the output color space, a row at a time, and writes them as <typeparamref name="TPixel"/>.</summary>
    private sealed class PixelSink<TPixel>(JxlGroupPipeline pipeline, PixelPlane<TPixel> output) : ISink
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        public void Write(float[][] planes, Area area, int x0, int y0, int x1, int y1, Worker worker)
        {
            JxlFile file = pipeline._file!;
            JxlOutput outputSpace = file.Output!;
            float[][] color = worker.Color;
            (color[0], color[1], color[2]) = (planes[0], planes[1], planes[2]);
            if (pipeline._frame.YCbCr)
            {
                // A recompressed JPEG: Cb, Y and Cr become R, G and B in the tile's own buffers.
                for (int y = y0; y < y1; y++)
                {
                    int at = area.Index(x0, y);
                    JxlColor.YCbCrToRgb(color[0].AsSpan(at, x1 - x0), color[1].AsSpan(at, x1 - x0), color[2].AsSpan(at, x1 - x0));
                }
            }
            PixelLayoutInfo layout = TPixel.Layout;
            bool bytes = layout.ChannelType == PixelChannelType.Unorm8 && (layout.ChannelCount is 1 or 3 ? !layout.HasAlpha : layout.ChannelCount == 4 && layout.HasAlpha);
            if (bytes && pipeline._srgb4 is JxlXyb4 xyb4)
            {
                for (int y = y0; y < y1; y++)
                {
                    WriteSrgbBytes128(MemoryMarshal.AsBytes(output.Row(y).Slice(x0, x1 - x0)), color, area.Index(x0, y), layout.ChannelCount, xyb4, file);
                }

                return;
            }

            if (bytes && pipeline._srgb8 is JxlXyb8 xyb)
            {
                for (int y = y0; y < y1; y++)
                {
                    WriteSrgbBytes(MemoryMarshal.AsBytes(output.Row(y).Slice(x0, x1 - x0)), color, area.Index(x0, y), layout.ChannelCount, xyb, file);
                }

                return;
            }

            for (int y = y0; y < y1; y++)
            {
                int at = area.Index(x0, y);
                JxlImageDecoder.ToColorSpace(color, at, at + x1 - x0, file);
            }

            if (outputSpace.Transform?.Target.Model == Colors.ColorModel.Gray)
            {
                color[1] = color[0];
                color[2] = color[0];
            }
            else if (outputSpace.Transform is null && outputSpace.Gray)
            {
                color[0] = color[1];
                color[2] = color[1];
            }

            for (int y = y0; y < y1; y++)
            {
                WriteRow(output.Row(y).Slice(x0, x1 - x0), color, area.Index(x0, y));
            }
        }
    }

    /// <summary>Copies a tile's pixels into frame-sized planes, <paramref name="width"/> a row.</summary>
    private sealed class PlaneSink(float[][] planes, int width) : ISink
    {
        public void Write(float[][] tile, Area area, int x0, int y0, int x1, int y1, Worker worker)
        {
            for (int c = 0; c < 3; c++)
            {
                for (int y = y0; y < y1; y++)
                {
                    tile[c].AsSpan(area.Index(x0, y), x1 - x0).CopyTo(planes[c].AsSpan((y * width) + x0));
                }
            }
        }
    }

    /// <summary>Planes holding a rectangle of the frame from (<see cref="X0"/>, <see cref="Y0"/>), <see cref="Stride"/> samples a row.</summary>
    private readonly record struct Window(float[][] Planes, int X0, int Y0, int Stride)
    {
        internal int Index(int x, int y) => ((y - Y0) * Stride) + x - X0;
    }

    /// <summary>A tile's buffers: the frame from (<see cref="X0"/>, <see cref="Y0"/>), <see cref="Stride"/> by <see cref="Rows"/> samples.</summary>
    private readonly record struct Area(int X0, int Y0, int Stride, int Rows)
    {
        internal int Index(int x, int y) => ((y - Y0) * Stride) + x - X0;
    }

    /// <summary>One thread's buffers: a group's scratch, a tile's input and output planes (swapped after each filter step) and the EPF's.</summary>
    private sealed class Worker
    {
        private float[] _differences = [];
        private float[] _factor = [];

        internal Worker(int groupDim, int border)
        {
            Group = new JxlGroupScratch(groupDim);
            int size = (groupDim + (2 * border)) * (Math.Min(groupDim, TileRows) + (2 * border));
            Input = [Rent(size), Rent(size), Rent(size)];
            Output = [Rent(size), Rent(size), Rent(size)];
        }

        internal JxlGroupScratch Group { get; }

        internal float[][] Input { get; private set; }

        internal float[][] Output { get; private set; }

        /// <summary>Gets three plane references for the color step to rearrange without touching <see cref="Input"/>.</summary>
        internal float[][] Color { get; } = new float[3][];

        internal void Ensure(int size)
        {
            if (Input[0].Length < size)
            {
                Return(Input);
                Return(Output);
                Input = [Rent(size), Rent(size), Rent(size)];
                Output = [Rent(size), Rent(size), Rent(size)];
            }
        }

        internal void Swap() => (Input, Output) = (Output, Input);

        internal float[] Differences(int size)
        {
            if (_differences.Length < size)
            {
                Release(_differences);
                _differences = Rent(size);
            }

            return _differences;
        }

        internal Span<float> Factor(int size)
        {
            if (_factor.Length < size)
            {
                Release(_factor);
                _factor = Rent(size);
            }

            return _factor.AsSpan(0, size);
        }

        internal void Return()
        {
            Group.Return();
            Return(Input);
            Return(Output);
            Release(_differences);
            Release(_factor);
        }

        private static void Release(float[] array)
        {
            if (array.Length > 0)
            {
                ArrayPool<float>.Shared.Return(array);
            }
        }

        private static float[] Rent(int size) => ArrayPool<float>.Shared.Rent(size);

        private static void Return(float[][] planes)
        {
            foreach (float[] plane in planes)
            {
                ArrayPool<float>.Shared.Return(plane);
            }
        }
    }
}
