using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Operations.Geometry;
using Egami.Pixels;

namespace Egami.Operations.Color;

/// <summary>
/// Applies a chain of 4 × 5 color matrices to straight RGBA, clamping to 0..1 after each stage, in one pass. The planner multiplies
/// adjacent matrices into one stage unless the earlier one can push a value out of 0..1, where the chain clamps as running the
/// steps one by one would. Chains of per-channel stages on 8-bit byte-per-channel types run as lookup tables.
/// </summary>
internal sealed class ColorMatrixOperation : IRasterOperation, Scopes.IRunsOnViews
{
    private readonly ColorMatrix[] _stages;
    private readonly int _count;

    // The same chain for pixel types without alpha, where every step reads alpha as 1; null when this one already does.
    private readonly ColorMatrixOperation? _opaque;

    // The channels the result is kept in. The others have identity rows, and on floats are copied from the source, unclamped.
    private readonly ColorChannels _channels = ColorChannels.All;

    internal ColorMatrixOperation(ColorMatrix matrix)
    {
        _stages = [matrix];
        _count = 1;
    }

    private ColorMatrixOperation(ColorMatrix[] stages, int count, ColorChannels channels, ColorMatrixOperation? opaque = null)
    {
        _channels = channels;
        _stages = stages;
        _count = count;
        _opaque = opaque;
    }

    /// <summary>Gets the stages, each clamped after it runs.</summary>
    internal IReadOnlyList<ColorMatrix> Stages => new ArraySegment<ColorMatrix>(_stages, 0, _count);

    /// <summary>Gets the channels the result is kept in.</summary>
    internal ColorChannels Channels => _channels;

    /// <summary>Gets the chain that runs on pixel types without alpha, when it differs from this one.</summary>
    internal ColorMatrixOperation? Opaque => _opaque;

    public Size OutputSize(Size input)
    {
        return input;
    }

    /// <summary>
    /// Returns whether a matrix can map a color inside 0..1 to one outside. A matrix is affine, so it maps the unit cube onto the
    /// convex hull of its 16 corners' images: checking the corners decides it.
    /// </summary>
    internal static bool CanClip(ColorMatrix matrix)
    {
        for (int corner = 0; corner < 16; corner++)
        {
            for (int row = 0; row < 4; row++)
            {
                float v = matrix[row, 4];
                for (int c = 0; c < 4; c++)
                {
                    v += ((corner >> c) & 1) * matrix[row, c];
                }

                if (v < -1e-6f || v > 1 + 1e-6f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Returns this chain with each row for a channel outside <paramref name="channels"/> made the identity, so those channels pass through.</summary>
    internal ColorMatrixOperation OnlyRows(ColorChannels channels)
    {
        ColorMatrix[] stages = new ColorMatrix[_count];
        Span<float> values = stackalloc float[20];
        for (int i = 0; i < _count; i++)
        {
            for (int row = 0; row < 4; row++)
            {
                bool keep = ((int)channels & (1 << row)) != 0;
                for (int column = 0; column < 5; column++)
                {
                    values[(row * 5) + column] = keep ? _stages[i][row, column] : column == row ? 1 : 0;
                }
            }

            stages[i] = new ColorMatrix(values);
        }

        return new ColorMatrixOperation(stages, _count, _channels & channels, _opaque?.OnlyRows(channels));
    }

    /// <summary>Returns this chain followed by <paramref name="next"/>, fusing across stages that cannot clip.</summary>
    internal ColorMatrixOperation Then(ColorMatrixOperation next)
    {
        ColorMatrixOperation fused = Fuse(next);
        ColorMatrixOperation first = _opaque ?? this;
        if (!first.ChangesAlpha() && next._opaque is null)
        {
            return fused;
        }

        // A pixel type without alpha stores none between two steps, so the step after reads 1.
        ColorMatrixOperation opaque = first.WithOpaqueResult().Fuse(next._opaque ?? next);
        return new ColorMatrixOperation(fused._stages, fused._count, fused._channels, opaque);
    }

    private bool ChangesAlpha()
    {
        ColorMatrix last = _stages[_count - 1];
        return last[3, 0] != 0 || last[3, 1] != 0 || last[3, 2] != 0 || last[3, 3] != 1 || last[3, 4] != 0;
    }

    /// <summary>Returns this chain with the last stage's alpha made 1.</summary>
    private ColorMatrixOperation WithOpaqueResult()
    {
        ColorMatrix[] stages = _stages[.._count];
        Span<float> values = stackalloc float[20];
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 5; column++)
            {
                values[(row * 5) + column] = row < 3 ? stages[^1][row, column] : column == 4 ? 1 : 0;
            }
        }

        stages[^1] = new ColorMatrix(values);
        return new ColorMatrixOperation(stages, _count, _channels);
    }

    private ColorMatrixOperation Fuse(ColorMatrixOperation next)
    {
        // One array, sized for the worst case; merged stages leave its end unused rather than costing a second copy.
        ColorMatrix[] stages = new ColorMatrix[_count + next._count];
        Array.Copy(_stages, stages, _count);
        int count = _count;
        for (int i = 0; i < next._count; i++)
        {
            if (!CanClip(stages[count - 1]))
            {
                stages[count - 1] = stages[count - 1].Then(next._stages[i]);
            }
            else
            {
                stages[count++] = next._stages[i];
            }
        }

        // A channel passes through the two together only when it passes through each.
        return new ColorMatrixOperation(stages, count, _channels | next._channels);
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (_opaque is not null && TPixel.Layout.Alpha == AlphaKind.None)
        {
            _opaque.Run(input);
            return;
        }

        bool identity = true;
        for (int i = 0; i < _count; i++)
        {
            identity &= _stages[i] == ColorMatrix.Identity;
        }

        if (identity)
        {
            OperationRows.CopyIfSeparate(input);
            return;
        }

        int[]? map = ByteChannelOrder<TPixel>();
        if (map is not null)
        {
            RunBytes(input, map);
            return;
        }

        Vector4[][] rgbaStages = Columns(RgbaOrder);
        if (typeof(TPixel) == typeof(RgbaF32))
        {
            input.ForEachBand((start, end) =>
            {
                for (int y = start; y < end; y++)
                {
                    ColorKernels.ApplyFloat(
                        MemoryMarshal.Cast<TPixel, Vector4>(input.Source.Row(y)), MemoryMarshal.Cast<TPixel, Vector4>(input.Destination.Row(y)), rgbaStages, _channels);
                }
            });
            return;
        }

        // Other types go through RgbaF32: 16-bit values convert exactly, and gray types convert back through their luma.
        input.ForEachBand((start, end) =>
        {
            RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(input.Source.Width);
            try
            {
                Span<RgbaF32> row = buffer.AsSpan(0, input.Source.Width);
                for (int y = start; y < end; y++)
                {
                    PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), row);
                    Span<Vector4> pixels = MemoryMarshal.Cast<RgbaF32, Vector4>(row);
                    ColorKernels.ApplyFloat(pixels, pixels, rgbaStages, _channels);
                    PixelConvert.Convert<RgbaF32, TPixel>(row, input.Destination.Row(y));
                }
            }
            finally
            {
                ArrayPool<RgbaF32>.Shared.Return(buffer);
            }
        });
    }

    private void RunBytes<TPixel>(OperationInput<TPixel> input, int[] map)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = map.Length;
        Vector4[][] stages = Columns(channels == 4 ? map : map == RgbOrder ? RgbaOrder : BgrWithAlpha);
        bool allPerChannel = true;
        int prefix = -1;
        for (int i = 0; i < _count; i++)
        {
            if (!_stages[i].IsPerChannel)
            {
                allPerChannel = false;
                prefix = prefix < 0 ? i : prefix;
            }
        }

        // A chain of per-channel stages is four byte tables. Otherwise its leading per-channel stages (Brightness, Contrast, Invert,
        // Opacity) become float tables that replace the byte-to-float conversion, and only the stages after them run as matrices.
        // Both come from the pool: they are the only sizable allocations of a call.
        byte[]? tables = allPerChannel ? ArrayPool<byte>.Shared.Rent(channels * 256) : null;
        float[]? prefixTables = !allPerChannel && prefix > 0 && channels == 4 ? ArrayPool<float>.Shared.Rent(4 * 256) : null;
        try
        {
            if (tables is not null)
            {
                ColorKernels.BuildTables(stages, channels, tables);
            }

            if (prefixTables is not null)
            {
                ColorKernels.BuildFloatTables(stages.AsSpan(0, prefix), prefixTables);
            }

            Vector4[][] all = stages;
            int skip = prefixTables is null ? 0 : prefix;
            input.ForEachBand((start, end) =>
            {
                for (int y = start; y < end; y++)
                {
                    ReadOnlySpan<byte> source = MemoryMarshal.AsBytes(input.Source.Row(y));
                    Span<byte> destination = MemoryMarshal.AsBytes(input.Destination.Row(y));
                    if (tables is not null)
                    {
                        ColorKernels.ApplyTables(source, destination, tables, channels);
                    }
                    else if (channels == 4)
                    {
                        ColorKernels.Apply4(source, destination, all.AsSpan(skip), prefixTables);
                    }
                    else
                    {
                        ColorKernels.Apply3Scalar(source, destination, stages);
                    }
                }
            });
        }
        finally
        {
            if (tables is not null)
            {
                ArrayPool<byte>.Shared.Return(tables);
            }

            if (prefixTables is not null)
            {
                ArrayPool<float>.Shared.Return(prefixTables);
            }
        }
    }

    private Vector4[][] Columns(int[] map)
    {
        Vector4[][] columns = new Vector4[_count][];
        for (int i = 0; i < columns.Length; i++)
        {
            columns[i] = ColorKernels.MemoryOrderColumns(_stages[i], map);
        }

        return columns;
    }

    private static readonly int[] RgbaOrder = [0, 1, 2, 3];
    private static readonly int[] BgraOrder = [2, 1, 0, 3];
    private static readonly int[] RgbOrder = [0, 1, 2];
    private static readonly int[] BgrOrder = [2, 1, 0];
    private static readonly int[] BgrWithAlpha = [2, 1, 0, 3];

    /// <summary>
    /// Gets, for types that store one byte per channel, which RGBA channel each memory byte holds; null for other types.
    /// </summary>
    private static int[]? ByteChannelOrder<TPixel>()
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // Premultiplied bytes are not the straight values the color math expects, so they take the converting path.
        if (TPixel.Layout.ChannelType != PixelChannelType.Unorm8 || TPixel.Layout.Alpha == AlphaKind.Premultiplied)
        {
            return null;
        }

        return TPixel.Layout.ChannelOrder switch
        {
            PixelChannelOrder.Rgba => RgbaOrder,
            PixelChannelOrder.Bgra => BgraOrder,
            PixelChannelOrder.Rgb => RgbOrder,
            PixelChannelOrder.Bgr => BgrOrder,
            _ => null,
        };
    }
}

/// <summary>Converts toward gray in linear light: decode, take the luma, mix, encode.</summary>
internal sealed class LinearGrayscaleOperation(LumaWeights mode, float amount, Colors.LinearCurve? curve = null) : IRasterOperation, ILinearLight, Scopes.IRunsOnViews
{
    public bool UsesLinearLight => true;

    public IRasterOperation WithCurve(Colors.LinearCurve linear) => new LinearGrayscaleOperation(mode, amount, linear);

    public Size OutputSize(Size input)
    {
        return input;
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        (float wr, float wg, float wb) = ColorMatrix.Weights(mode);
        bool eightBit = TPixel.Layout.ChannelType == PixelChannelType.Unorm8;
        Colors.LinearCurve c = curve ?? Colors.LinearCurve.Srgb;
        float[] toLinear = c.LinearFrom8;
        input.ForEachBand((start, end) =>
        {
            RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(input.Source.Width);
            try
            {
                Span<RgbaF32> row = buffer.AsSpan(0, input.Source.Width);
                for (int y = start; y < end; y++)
                {
                    PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), row);
                    foreach (ref RgbaF32 p in row)
                    {
                        float r = eightBit ? toLinear[(int)((p.R * 255f) + 0.5f)] : (float)c.ToLinear(Math.Clamp(p.R, 0f, 1f));
                        float g = eightBit ? toLinear[(int)((p.G * 255f) + 0.5f)] : (float)c.ToLinear(Math.Clamp(p.G, 0f, 1f));
                        float b = eightBit ? toLinear[(int)((p.B * 255f) + 0.5f)] : (float)c.ToLinear(Math.Clamp(p.B, 0f, 1f));
                        float luma = (wr * r) + (wg * g) + (wb * b);
                        p.R = Encode(c, r + ((luma - r) * amount), eightBit);
                        p.G = Encode(c, g + ((luma - g) * amount), eightBit);
                        p.B = Encode(c, b + ((luma - b) * amount), eightBit);
                    }

                    PixelConvert.Convert<RgbaF32, TPixel>(row, input.Destination.Row(y));
                }
            }
            finally
            {
                ArrayPool<RgbaF32>.Shared.Return(buffer);
            }
        });
    }

    private static float Encode(Colors.LinearCurve curve, float linear, bool eightBit)
    {
        // Linear light ends where the curve does: at 1 for SDR, far above it for PQ and HLG.
        return eightBit ? curve.FromLinearTo8(linear) / 255f : (float)curve.FromLinear(Math.Clamp(linear, 0f, (float)curve.ToLinear(1)));
    }
}

/// <summary>
/// The inner loops of the color matrix. Each stage is five column vectors; every stage's result is clamped to 0..1 before the next
/// one reads it. Vector paths add in the same order as the scalar references.
/// </summary>
internal static class ColorKernels
{
    /// <summary>
    /// Returns the matrix as five column vectors in memory channel order: columns 0..3 weigh memory channels 0..3, column 4 is the
    /// offset. <paramref name="map"/> gives the RGBA channel of each of the four lanes; three-byte types pass alpha as lane 3,
    /// which reads 1.
    /// </summary>
    internal static Vector4[] MemoryOrderColumns(ColorMatrix matrix, int[] map)
    {
        Vector4[] columns = new Vector4[5];
        Span<float> c = stackalloc float[4];
        for (int col = 0; col < 5; col++)
        {
            for (int row = 0; row < 4; row++)
            {
                c[row] = matrix[map[row], col == 4 ? 4 : map[col]];
            }

            columns[col] = new Vector4(c[0], c[1], c[2], c[3]);
        }

        return columns;
    }

    /// <summary>Builds one 256-entry table per memory channel for a chain of per-channel stages.</summary>
    internal static byte[] BuildTables(ReadOnlySpan<Vector4[]> stages, int channels, byte[]? tables = null)
    {
        tables ??= new byte[channels * 256];
        for (int ch = 0; ch < channels; ch++)
        {
            for (int v = 0; v < 256; v++)
            {
                // The same arithmetic as the matrix path, with the zero weights left out.
                float x = v * (1f / 255f);
                foreach (Vector4[] columns in stages)
                {
                    x = Clamp01((x * columns[ch][ch]) + columns[4][ch]);
                }

                tables[(ch * 256) + v] = (byte)(int)((x * 255f) + 0.5f);
            }
        }

        return tables;
    }

    /// <summary>Maps every byte through its channel's table.</summary>
    internal static void ApplyTables(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> tables, int channels)
    {
        if (destination.Length < source.Length || tables.Length < channels * 256)
        {
            throw new ArgumentException("The destination or tables are too short.");
        }

        ref byte t = ref MemoryMarshal.GetReference(tables);
        if (channels == 4)
        {
            // A whole pixel per step: four lookups, one 32-bit store, no bounds checks (a byte index never leaves its table).
            ReadOnlySpan<uint> src = MemoryMarshal.Cast<byte, uint>(source);
            Span<uint> dst = MemoryMarshal.Cast<byte, uint>(destination);
            ref uint s = ref MemoryMarshal.GetReference(src);
            ref uint d = ref MemoryMarshal.GetReference(dst);
            for (int i = 0; i < src.Length; i++)
            {
                uint p = Unsafe.Add(ref s, i);
                Unsafe.Add(ref d, i) = Unsafe.Add(ref t, (int)(p & 0xFF))
                    | ((uint)Unsafe.Add(ref t, 256 + (int)((p >> 8) & 0xFF)) << 8)
                    | ((uint)Unsafe.Add(ref t, 512 + (int)((p >> 16) & 0xFF)) << 16)
                    | ((uint)Unsafe.Add(ref t, 768 + (int)(p >> 24)) << 24);
            }

            return;
        }

        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = Unsafe.Add(ref t, ((i % channels) * 256) + source[i]);
        }
    }

    /// <summary>
    /// Builds 256 floats per memory channel: each byte value run through per-channel stages, clamped after each, with the same
    /// arithmetic as the matrix path.
    /// </summary>
    internal static float[] BuildFloatTables(ReadOnlySpan<Vector4[]> stages, float[]? tables = null)
    {
        tables ??= new float[4 * 256];
        for (int ch = 0; ch < 4; ch++)
        {
            for (int v = 0; v < 256; v++)
            {
                float x = v * (1f / 255f);
                foreach (Vector4[] columns in stages)
                {
                    x = Clamp01((x * columns[ch][ch]) + columns[4][ch]);
                }

                tables[(ch * 256) + v] = x;
            }
        }

        return tables;
    }

    // The most stages whose columns are kept on the stack.
    private const int MaxStackStages = 64;

    /// <summary>
    /// Applies the stages to 4-byte pixels, four pixels per step in two 256-bit vectors. With <paramref name="prefixTables"/>,
    /// each byte first maps through its channel's float table (the chain's leading per-channel stages) instead of dividing by 255.
    /// </summary>
    internal static void Apply4(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<Vector4[]> stages, float[]? prefixTables = null)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated && source.Length >= 16)
        {
            // Each channel is broadcast within its pixel's half, so every lane adds its five terms in the scalar order.
            // A long chain is too much for a worker's stack: its columns are borrowed.
            Vector256<float>[]? borrowed = stages.Length > MaxStackStages ? ArrayPool<Vector256<float>>.Shared.Rent(stages.Length * 5) : null;
            Span<Vector256<float>> w = borrowed is null ? stackalloc Vector256<float>[stages.Length * 5] : borrowed.AsSpan(0, stages.Length * 5);
            for (int s = 0; s < stages.Length; s++)
            {
                for (int k = 0; k < 5; k++)
                {
                    w[(s * 5) + k] = Both(stages[s][k]);
                }
            }

            i = Apply4Vectors(source, destination, w, prefixTables);
            if (borrowed is not null)
            {
                ArrayPool<Vector256<float>>.Shared.Return(borrowed);
            }
        }

        Apply4Scalar(source[i..], destination[i..], stages, prefixTables);
    }

    // The loop of Apply4, by itself so that its columns are one span to it wherever they are kept. Returns the bytes done.
    private static int Apply4Vectors(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<Vector256<float>> w, float[]? prefixTables)
    {
        int i = 0;
        Vector256<float> scale = Vector256.Create(1f / 255f);
        if (prefixTables is not null && prefixTables.Length < 4 * 256)
        {
            throw new ArgumentException("The prefix tables are too short.");
        }

        ref float t = ref prefixTables is null ? ref Unsafe.NullRef<float>() : ref MemoryMarshal.GetArrayDataReference(prefixTables);
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref byte dst = ref MemoryMarshal.GetReference(destination);
        for (; i <= source.Length - 16; i += 16)
        {
            Vector256<float> fa, fb;
            if (prefixTables is null)
            {
                (Vector256<ushort> lo, _) = Vector256.Widen(Vector256.Create(Vector128.LoadUnsafe(ref src, (nuint)i), Vector128<byte>.Zero));
                (Vector256<uint> a, Vector256<uint> b) = Vector256.Widen(lo);
                fa = Vector256.ConvertToSingle(a.AsInt32()) * scale;
                fb = Vector256.ConvertToSingle(b.AsInt32()) * scale;
            }
            else
            {
                fa = Lookup(ref t, ref Unsafe.Add(ref src, i));
                fb = Lookup(ref t, ref Unsafe.Add(ref src, i + 8));
            }

            Vector256<int> ra = Vector256.ConvertToInt32(Transform(fa, w));
            Vector256<int> rb = Vector256.ConvertToInt32(Transform(fb, w));
            Vector256<ushort> words = Vector256.Narrow(ra.AsUInt32(), rb.AsUInt32());
            Vector256.Narrow(words, words).GetLower().StoreUnsafe(ref dst, (nuint)i);
        }

        return i;
    }

    /// <summary>Reads two pixels' floats from the prefix tables: a byte index never leaves its 256-entry table.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Lookup(ref float t, ref byte p)
    {
        return Vector256.Create(
            Unsafe.Add(ref t, p), Unsafe.Add(ref t, 256 + Unsafe.Add(ref p, 1)), Unsafe.Add(ref t, 512 + Unsafe.Add(ref p, 2)), Unsafe.Add(ref t, 768 + Unsafe.Add(ref p, 3)),
            Unsafe.Add(ref t, Unsafe.Add(ref p, 4)), Unsafe.Add(ref t, 256 + Unsafe.Add(ref p, 5)), Unsafe.Add(ref t, 512 + Unsafe.Add(ref p, 6)), Unsafe.Add(ref t, 768 + Unsafe.Add(ref p, 7)));
    }

    /// <summary>The reference for <see cref="Apply4"/>.</summary>
    internal static void Apply4Scalar(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<Vector4[]> stages, float[]? prefixTables = null)
    {
        Span<float> v = stackalloc float[4];
        Span<float> o = stackalloc float[4];
        for (int i = 0; i + 3 < source.Length; i += 4)
        {
            for (int ch = 0; ch < 4; ch++)
            {
                v[ch] = prefixTables is null ? source[i + ch] * (1f / 255f) : prefixTables[(ch * 256) + source[i + ch]];
            }

            Transform(v, o, stages);
            for (int ch = 0; ch < 4; ch++)
            {
                destination[i + ch] = (byte)(int)((v[ch] * 255f) + 0.5f);
            }
        }
    }

    /// <summary>Applies the stages to 3-byte pixels, with alpha reading 1.</summary>
    internal static void Apply3Scalar(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<Vector4[]> stages)
    {
        Span<float> v = stackalloc float[4];
        Span<float> o = stackalloc float[4];
        for (int i = 0; i + 2 < source.Length; i += 3)
        {
            for (int ch = 0; ch < 3; ch++)
            {
                v[ch] = source[i + ch] * (1f / 255f);
            }

            v[3] = 1f;
            Transform(v, o, stages);
            for (int ch = 0; ch < 3; ch++)
            {
                destination[i + ch] = (byte)(int)((v[ch] * 255f) + 0.5f);
            }
        }
    }

    /// <summary>Applies the stages to float pixels in RGBA order. Source and destination may be the same.</summary>
    internal static void ApplyFloat(ReadOnlySpan<Vector4> source, Span<Vector4> destination, Vector4[][] stages)
    {
        for (int i = 0; i < source.Length; i++)
        {
            Vector4 v = source[i];
            foreach (Vector4[] c in stages)
            {
                v = Vector4.Min(Vector4.Max((c[0] * v.X) + (c[1] * v.Y) + (c[2] * v.Z) + (c[3] * v.W) + c[4], Vector4.Zero), Vector4.One);
            }

            destination[i] = v;
        }
    }

    /// <summary>As <see cref="ApplyFloat(ReadOnlySpan{Vector4}, Span{Vector4}, Vector4[][])"/>, keeping the result in some channels only: the others are the source's, as they are.</summary>
    internal static void ApplyFloat(ReadOnlySpan<Vector4> source, Span<Vector4> destination, Vector4[][] stages, ColorChannels channels)
    {
        if (channels == ColorChannels.All)
        {
            ApplyFloat(source, destination, stages);
            return;
        }

        Vector128<float> keep = ChannelMask(channels);
        for (int i = 0; i < source.Length; i++)
        {
            Vector128<float> original = source[i].AsVector128();
            Vector4 v = HoldOthersFinite(original, keep).AsVector4();
            foreach (Vector4[] c in stages)
            {
                v = Vector4.Min(Vector4.Max((c[0] * v.X) + (c[1] * v.Y) + (c[2] * v.Z) + (c[3] * v.W) + c[4], Vector4.Zero), Vector4.One);
            }

            destination[i] = Vector128.ConditionalSelect(keep, v.AsVector128(), original).AsVector4();
        }
    }

    /// <summary>A mask of the lanes of an RGBA pixel that are among <paramref name="channels"/>.</summary>
    internal static Vector128<float> ChannelMask(ColorChannels channels) => Vector128.Create(
        (channels & ColorChannels.Red) != 0 ? -1 : 0,
        (channels & ColorChannels.Green) != 0 ? -1 : 0,
        (channels & ColorChannels.Blue) != 0 ? -1 : 0,
        (channels & ColorChannels.Alpha) != 0 ? -1 : 0).AsSingle();

    /// <summary>
    /// Makes the lanes outside <paramref name="chosen"/> finite (NaN to 0), so that a step working on the chosen channels can read
    /// the others: an infinity times a factor of 0 would not be 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> HoldOthersFinite(Vector128<float> v, Vector128<float> chosen)
    {
        // With NaN cleared first, the native min and max give the same everywhere and cost one instruction each.
        Vector128<float> held = v & Vector128.Equals(v, v);
        held = Vector128.MinNative(Vector128.MaxNative(held, Vector128.Create(-1e30f)), Vector128.Create(1e30f));
        return Vector128.ConditionalSelect(chosen, v, held);
    }

    /// <summary>Runs one pixel through every stage in place in <paramref name="v"/>, clamping after each.</summary>
    private static void Transform(Span<float> v, Span<float> o, ReadOnlySpan<Vector4[]> stages)
    {
        foreach (Vector4[] c in stages)
        {
            for (int ch = 0; ch < 4; ch++)
            {
                o[ch] = Clamp01((c[0][ch] * v[0]) + (c[1][ch] * v[1]) + (c[2][ch] * v[2]) + (c[3][ch] * v[3]) + c[4][ch]);
            }

            o.CopyTo(v);
        }
    }

    /// <summary>Runs two pixels through every stage, clamping after each, and scales the result to 0..255 plus the rounding half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Transform(Vector256<float> v, ReadOnlySpan<Vector256<float>> w)
    {
        for (int k = 0; k + 4 < w.Length; k += 5)
        {
            Vector256<float> o = (w[k] * Broadcast(v, 0)) + (w[k + 1] * Broadcast(v, 1)) + (w[k + 2] * Broadcast(v, 2))
                + (w[k + 3] * Broadcast(v, 3)) + w[k + 4];
            // The native min and max (minps, maxps) equal the scalar clamp for every finite value; the IEEE-exact versions cost
            // several instructions each.
            v = Vector256.MinNative(Vector256.MaxNative(o, Vector256<float>.Zero), Vector256<float>.One);
        }

        return (v * 255f) + Vector256.Create(0.5f);
    }

    /// <summary>Copies channel <paramref name="channel"/> of each pixel to all four lanes of that pixel's half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> Broadcast(Vector256<float> v, [ConstantExpected(Min = 0, Max = 3)] byte channel)
    {
        if (Avx.IsSupported)
        {
            // vpermilps with an immediate shuffles within each 128-bit half, which is exactly one pixel.
            return channel switch
            {
                0 => Avx.Permute(v, 0b00_00_00_00),
                1 => Avx.Permute(v, 0b01_01_01_01),
                2 => Avx.Permute(v, 0b10_10_10_10),
                _ => Avx.Permute(v, 0b11_11_11_11),
            };
        }

        int c = channel;
        return Vector256.Shuffle(v, Vector256.Create(c, c, c, c, c + 4, c + 4, c + 4, c + 4));
    }

    private static Vector256<float> Both(Vector4 column)
    {
        Vector128<float> half = column.AsVector128();
        return Vector256.Create(half, half);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Clamp01(float value)
    {
        return value > 0f ? (value < 1f ? value : 1f) : 0f;
    }
}
