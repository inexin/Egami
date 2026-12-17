using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Egami.Pixels;

/// <summary>
/// One way pixels are stored, read by <see cref="TensorKernels"/> as floats of the stored numbers (0 to 255, 0 to 65535, or the
/// float itself). Channels are counted in the order they are stored.
/// </summary>
internal interface ITensorSource
{
    /// <summary>The size of one pixel.</summary>
    static abstract int BytesPerPixel { get; }

    /// <summary>How many bytes <see cref="Load4"/> reads past its four pixels.</summary>
    static abstract int Overread { get; }

    /// <summary>One channel of one pixel.</summary>
    static abstract float Load(ref byte row, nint pixel, int channel);

    /// <summary>One channel of four pixels.</summary>
    static abstract Vector128<float> Load4(ref byte row, nint pixel, int channel);

    /// <summary>The channels of one pixel, with 0 in the lanes it has no channel for.</summary>
    static abstract Vector128<float> LoadPixel(ref byte row, nint pixel);
}

/// <summary>One 8-bit channel.</summary>
internal readonly struct TensorU8x1 : ITensorSource
{
    public static int BytesPerPixel => 1;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) => Unsafe.Add(ref row, pixel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel)
    {
        uint four = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref row, pixel));
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(four).AsByte());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel) => Vector128.CreateScalar((float)Unsafe.Add(ref row, pixel));
}

/// <summary>Three 8-bit channels.</summary>
internal readonly struct TensorU8x3 : ITensorSource
{
    public static int BytesPerPixel => 3;

    public static int Overread => 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) => Unsafe.Add(ref row, (pixel * 3) + channel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel)
    {
        Vector128<byte> packed = Vector128.LoadUnsafe(ref row, (nuint)(pixel * 3));
        Vector128<uint> pixels = Vector128.Shuffle(packed, Vector128.Create((byte)0, 1, 2, 0x80, 3, 4, 5, 0x80, 6, 7, 8, 0x80, 9, 10, 11, 0x80)).AsUInt32();
        return TensorLoads.Byte(pixels, channel);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel)
    {
        ref byte p = ref Unsafe.Add(ref row, pixel * 3);
        uint value = (uint)(Unsafe.ReadUnaligned<ushort>(ref p) | (Unsafe.Add(ref p, 2) << 16));
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(value).AsByte());
    }
}

/// <summary>Four 8-bit channels.</summary>
internal readonly struct TensorU8x4 : ITensorSource
{
    public static int BytesPerPixel => 4;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) => Unsafe.Add(ref row, (pixel * 4) + channel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) =>
        TensorLoads.Byte(Vector128.LoadUnsafe(ref row, (nuint)(pixel * 4)).AsUInt32(), channel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel)
    {
        uint value = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref row, pixel * 4));
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(value).AsByte());
    }
}

/// <summary>One 16-bit channel.</summary>
internal readonly struct TensorU16x1 : ITensorSource
{
    public static int BytesPerPixel => 2;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) => Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref row, pixel * 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel)
    {
        ulong four = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref row, pixel * 2));
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(four).AsUInt16());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel) => Vector128.CreateScalar(Load(ref row, pixel, 0));
}

/// <summary>Three 16-bit channels.</summary>
internal readonly struct TensorU16x3 : ITensorSource
{
    public static int BytesPerPixel => 6;

    public static int Overread => 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) =>
        Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref row, (pixel * 6) + (channel * 2)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) =>
        TensorLoads.Word(TwoPixels(ref row, pixel), TwoPixels(ref row, pixel + 2), channel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel)
    {
        ref byte p = ref Unsafe.Add(ref row, pixel * 6);
        ulong value = Unsafe.ReadUnaligned<uint>(ref p) | ((ulong)Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref p, 4)) << 32);
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(value).AsUInt16());
    }

    // Two 6-byte pixels spread over two 8-byte lanes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> TwoPixels(ref byte row, nint pixel)
    {
        Vector128<byte> packed = Vector128.LoadUnsafe(ref row, (nuint)(pixel * 6));
        return Vector128.Shuffle(packed, Vector128.Create((byte)0, 1, 2, 3, 4, 5, 0x80, 0x80, 6, 7, 8, 9, 10, 11, 0x80, 0x80)).AsUInt64();
    }
}

/// <summary>Four 16-bit channels.</summary>
internal readonly struct TensorU16x4 : ITensorSource
{
    public static int BytesPerPixel => 8;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) =>
        Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref row, (pixel * 8) + (channel * 2)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) => TensorLoads.Word(
        Vector128.LoadUnsafe(ref row, (nuint)(pixel * 8)).AsUInt64(),
        Vector128.LoadUnsafe(ref row, (nuint)((pixel * 8) + 16)).AsUInt64(),
        channel);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel)
    {
        ulong value = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref row, pixel * 8));
        return TensorLoads.Widen(Vector128.CreateScalarUnsafe(value).AsUInt16());
    }
}

/// <summary>One float channel.</summary>
internal readonly struct TensorF32x1 : ITensorSource
{
    public static int BytesPerPixel => 4;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) => Unsafe.ReadUnaligned<float>(ref Unsafe.Add(ref row, pixel * 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) =>
        Vector128.LoadUnsafe(ref row, (nuint)(pixel * 4)).AsSingle();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel) => Vector128.CreateScalar(Load(ref row, pixel, 0));
}

/// <summary>Three float channels.</summary>
internal readonly struct TensorF32x3 : ITensorSource
{
    public static int BytesPerPixel => 12;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) =>
        Unsafe.ReadUnaligned<float>(ref Unsafe.Add(ref row, (pixel * 12) + (channel * 4)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) => Vector128.Create(
        Load(ref row, pixel, channel), Load(ref row, pixel + 1, channel), Load(ref row, pixel + 2, channel), Load(ref row, pixel + 3, channel));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel) =>
        Vector128.Create(Load(ref row, pixel, 0), Load(ref row, pixel, 1), Load(ref row, pixel, 2), 0f);
}

/// <summary>Four float channels.</summary>
internal readonly struct TensorF32x4 : ITensorSource
{
    public static int BytesPerPixel => 16;

    public static int Overread => 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Load(ref byte row, nint pixel, int channel) =>
        Unsafe.ReadUnaligned<float>(ref Unsafe.Add(ref row, (pixel * 16) + (channel * 4)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load4(ref byte row, nint pixel, int channel) => Vector128.Create(
        Load(ref row, pixel, channel), Load(ref row, pixel + 1, channel), Load(ref row, pixel + 2, channel), Load(ref row, pixel + 3, channel));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LoadPixel(ref byte row, nint pixel) =>
        Vector128.LoadUnsafe(ref row, (nuint)(pixel * 16)).AsSingle();
}

/// <summary>The widening steps the sources share.</summary>
internal static class TensorLoads
{
    /// <summary>The first four bytes as floats.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> Widen(Vector128<byte> bytes) =>
        Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32());

    /// <summary>The first four words as floats.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> Widen(Vector128<ushort> words) => Vector128.ConvertToSingle(Vector128.WidenLower(words).AsInt32());

    /// <summary>One byte of each of four 4-byte pixels.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> Byte(Vector128<uint> pixels, int channel) =>
        Vector128.ConvertToSingle(((pixels >>> (channel * 8)) & Vector128.Create(0xFFu)).AsInt32());

    /// <summary>One word of each of four 8-byte pixels.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> Word(Vector128<ulong> first, Vector128<ulong> second, int channel)
    {
        Vector128<ulong> mask = Vector128.Create(0xFFFFul);
        Vector128<uint> values = Vector128.Narrow((first >>> (channel * 16)) & mask, (second >>> (channel * 16)) & mask);
        return Vector128.ConvertToSingle(values.AsInt32());
    }
}

/// <summary>
/// The SIMD kernels behind <c>Raster.CopyToTensor</c>: one multiply-add per value, <c>out = stored × a + b</c>, over one row.
/// The vector paths take <see cref="Vector128"/> (which also covers Arm64), <see cref="Vector256"/> or <see cref="Vector512"/>
/// steps as <c>vectorBits</c> allows, and a scalar loop takes what is left.
/// </summary>
internal static class TensorKernels
{
    /// <summary>Writes one channel of a row of pixels as a plane row.</summary>
    internal static void Plane<TSource>(ReadOnlySpan<byte> row, Span<float> destination, int channel, float a, float b, int vectorBits)
        where TSource : struct, ITensorSource
    {
        ref byte source = ref MemoryMarshal.GetReference(row);
        ref float target = ref MemoryMarshal.GetReference(destination);
        nint width = destination.Length;

        // A vector step may read this many pixels, counted from the start of the row.
        nint readable = (row.Length - TSource.Overread) / TSource.BytesPerPixel;
        nint limit = Math.Min(width, readable);
        nint x = 0;
        if (vectorBits >= 512 && Vector512.IsHardwareAccelerated)
        {
            Vector512<float> va = Vector512.Create(a), vb = Vector512.Create(b);
            for (; x + 16 <= limit; x += 16)
            {
                Vector512<float> v = Vector512.Create(Load8<TSource>(ref source, x, channel), Load8<TSource>(ref source, x + 8, channel));
                Vector512.MultiplyAddEstimate(v, va, vb).StoreUnsafe(ref target, (nuint)x);
            }
        }

        if (vectorBits >= 256 && Vector256.IsHardwareAccelerated)
        {
            Vector256<float> va = Vector256.Create(a), vb = Vector256.Create(b);
            for (; x + 16 <= limit; x += 16)
            {
                Vector256<float> first = Load8<TSource>(ref source, x, channel);
                Vector256<float> second = Load8<TSource>(ref source, x + 8, channel);
                Vector256.MultiplyAddEstimate(first, va, vb).StoreUnsafe(ref target, (nuint)x);
                Vector256.MultiplyAddEstimate(second, va, vb).StoreUnsafe(ref target, (nuint)(x + 8));
            }
        }

        if (vectorBits >= 128)
        {
            Vector128<float> va = Vector128.Create(a), vb = Vector128.Create(b);
            for (; x + 4 <= limit; x += 4)
            {
                Vector128.MultiplyAddEstimate(TSource.Load4(ref source, x, channel), va, vb).StoreUnsafe(ref target, (nuint)x);
            }
        }

        for (; x < width; x++)
        {
            destination[(int)x] = float.MultiplyAddEstimate(TSource.Load(ref source, x, channel), a, b);
        }
    }

    /// <summary>
    /// Writes a row of gray values of color pixels: <c>(c0 × w0 + c1 × w1 + c2 × w2) × a + b</c>, with the weights in the order
    /// the channels are stored.
    /// </summary>
    internal static void Gray<TSource>(ReadOnlySpan<byte> row, Span<float> destination, Vector128<float> weights, float a, float b, int vectorBits)
        where TSource : struct, ITensorSource
    {
        ref byte source = ref MemoryMarshal.GetReference(row);
        ref float target = ref MemoryMarshal.GetReference(destination);
        float w0 = weights.GetElement(0), w1 = weights.GetElement(1), w2 = weights.GetElement(2);
        nint width = destination.Length;
        nint limit = Math.Min(width, (row.Length - TSource.Overread) / TSource.BytesPerPixel);
        nint x = 0;
        if (vectorBits >= 512 && Vector512.IsHardwareAccelerated)
        {
            Vector512<float> va = Vector512.Create(a), vb = Vector512.Create(b);
            Vector512<float> v0 = Vector512.Create(w0), v1 = Vector512.Create(w1), v2 = Vector512.Create(w2);
            for (; x + 16 <= limit; x += 16)
            {
                Vector512<float> c0 = Vector512.Create(Load8<TSource>(ref source, x, 0), Load8<TSource>(ref source, x + 8, 0));
                Vector512<float> c1 = Vector512.Create(Load8<TSource>(ref source, x, 1), Load8<TSource>(ref source, x + 8, 1));
                Vector512<float> c2 = Vector512.Create(Load8<TSource>(ref source, x, 2), Load8<TSource>(ref source, x + 8, 2));
                Vector512<float> gray = (c0 * v0) + (c1 * v1) + (c2 * v2);
                Vector512.MultiplyAddEstimate(gray, va, vb).StoreUnsafe(ref target, (nuint)x);
            }
        }

        if (vectorBits >= 256 && Vector256.IsHardwareAccelerated)
        {
            Vector256<float> va = Vector256.Create(a), vb = Vector256.Create(b);
            Vector256<float> v0 = Vector256.Create(w0), v1 = Vector256.Create(w1), v2 = Vector256.Create(w2);
            for (; x + 8 <= limit; x += 8)
            {
                Vector256<float> gray = (Load8<TSource>(ref source, x, 0) * v0) + (Load8<TSource>(ref source, x, 1) * v1)
                    + (Load8<TSource>(ref source, x, 2) * v2);
                Vector256.MultiplyAddEstimate(gray, va, vb).StoreUnsafe(ref target, (nuint)x);
            }
        }

        if (vectorBits >= 128)
        {
            Vector128<float> va = Vector128.Create(a), vb = Vector128.Create(b);
            Vector128<float> v0 = Vector128.Create(w0), v1 = Vector128.Create(w1), v2 = Vector128.Create(w2);
            for (; x + 4 <= limit; x += 4)
            {
                Vector128<float> gray = (TSource.Load4(ref source, x, 0) * v0) + (TSource.Load4(ref source, x, 1) * v1)
                    + (TSource.Load4(ref source, x, 2) * v2);
                Vector128.MultiplyAddEstimate(gray, va, vb).StoreUnsafe(ref target, (nuint)x);
            }
        }

        for (; x < width; x++)
        {
            float gray = (TSource.Load(ref source, x, 0) * w0) + (TSource.Load(ref source, x, 1) * w1) + (TSource.Load(ref source, x, 2) * w2);
            destination[(int)x] = float.MultiplyAddEstimate(gray, a, b);
        }
    }

    /// <summary>
    /// Writes a row whose channels keep their stored order and count: value i is <c>stored[i] × a[i mod n] + b[i mod n]</c>.
    /// <typeparamref name="TElement"/> reads single values, so a row is just a run of them.
    /// </summary>
    internal static void Flat<TElement>(ReadOnlySpan<byte> row, Span<float> destination, int channels, Vector128<float> a, Vector128<float> b, int vectorBits)
        where TElement : struct, ITensorSource
    {
        // 48 values hold a whole number of pixels of 1, 3 or 4 channels, and so does every block read from it below.
        Span<float> multiply = stackalloc float[48];
        Span<float> add = stackalloc float[48];
        for (int i = 0; i < 48; i++)
        {
            multiply[i] = a.GetElement(i % channels);
            add[i] = b.GetElement(i % channels);
        }

        ref byte source = ref MemoryMarshal.GetReference(row);
        ref float target = ref MemoryMarshal.GetReference(destination);
        ref float ma = ref MemoryMarshal.GetReference(multiply);
        ref float mb = ref MemoryMarshal.GetReference(add);
        nint count = destination.Length;
        nint i0 = 0;
        if (vectorBits >= 512 && Vector512.IsHardwareAccelerated)
        {
            for (; i0 + 48 <= count; i0 += 48)
            {
                for (nint k = 0; k < 48; k += 16)
                {
                    Vector512<float> v = Vector512.Create(Load8<TElement>(ref source, i0 + k, 0), Load8<TElement>(ref source, i0 + k + 8, 0));
                    Vector512.MultiplyAddEstimate(v, Vector512.LoadUnsafe(ref ma, (nuint)k), Vector512.LoadUnsafe(ref mb, (nuint)k))
                        .StoreUnsafe(ref target, (nuint)(i0 + k));
                }
            }
        }

        if (vectorBits >= 256 && Vector256.IsHardwareAccelerated)
        {
            for (; i0 + 24 <= count; i0 += 24)
            {
                for (nint k = 0; k < 24; k += 8)
                {
                    Vector256.MultiplyAddEstimate(Load8<TElement>(ref source, i0 + k, 0), Vector256.LoadUnsafe(ref ma, (nuint)k), Vector256.LoadUnsafe(ref mb, (nuint)k))
                        .StoreUnsafe(ref target, (nuint)(i0 + k));
                }
            }
        }

        if (vectorBits >= 128)
        {
            for (; i0 + 12 <= count; i0 += 12)
            {
                for (nint k = 0; k < 12; k += 4)
                {
                    Vector128.MultiplyAddEstimate(TElement.Load4(ref source, i0 + k, 0), Vector128.LoadUnsafe(ref ma, (nuint)k), Vector128.LoadUnsafe(ref mb, (nuint)k))
                        .StoreUnsafe(ref target, (nuint)(i0 + k));
                }
            }
        }

        for (; i0 < count; i0++)
        {
            destination[(int)i0] = float.MultiplyAddEstimate(TElement.Load(ref source, i0, 0), multiply[(int)(i0 % channels)], add[(int)(i0 % channels)]);
        }
    }

    /// <summary>
    /// Writes a row interleaved with channels moved, dropped or added: output channel c of a pixel is
    /// <c>stored[order[c]] × a[c] + b[c]</c> (an a of 0 gives the constant b).
    /// </summary>
    internal static void Pixels<TSource>(ReadOnlySpan<byte> row, Span<float> destination, int channels, Vector128<int> order, Vector128<float> a, Vector128<float> b, int vectorBits)
        where TSource : struct, ITensorSource
    {
        ref byte source = ref MemoryMarshal.GetReference(row);
        ref float target = ref MemoryMarshal.GetReference(destination);
        nint width = destination.Length / channels;
        nint x = 0;
        if (vectorBits >= 128)
        {
            if (typeof(TSource) == typeof(TensorU8x3) || typeof(TSource) == typeof(TensorU8x4))
            {
                x = Bytes(row, destination, TSource.BytesPerPixel, channels, order, a, b);
            }

            // Each store writes four lanes, so a 3-channel row's last pixel is left to the loop below.
            nint limit = channels == 4 ? width : width - 1;
            for (; x < limit; x++)
            {
                Vector128<float> v = Vector128.Shuffle(TSource.LoadPixel(ref source, x), order);
                Vector128.MultiplyAddEstimate(v, a, b).StoreUnsafe(ref target, (nuint)(x * channels));
            }
        }

        for (; x < width; x++)
        {
            Vector128<float> pixel = TSource.LoadPixel(ref source, x);
            for (int c = 0; c < channels; c++)
            {
                destination[(int)(x * channels) + c] = float.MultiplyAddEstimate(pixel.GetElement(order.GetElement(c)), a.GetElement(c), b.GetElement(c));
            }
        }
    }

    // 8-bit channels moved or dropped, 12 values a step: a byte shuffle puts them in output order, then they widen like a flat
    // row. Returns the pixels written; a constant channel (an a of 0, with no byte to read) leaves them all to the caller.
    private static nint Bytes(ReadOnlySpan<byte> row, Span<float> destination, int bytesPerPixel, int channels, Vector128<int> order, Vector128<float> a, Vector128<float> b)
    {
        Span<byte> shuffle = stackalloc byte[16];
        shuffle.Fill(0x80);
        for (int i = 0; i < 12; i++)
        {
            int from = order.GetElement(i % channels);
            if (from >= bytesPerPixel)
            {
                return 0;
            }

            shuffle[i] = (byte)((i / channels * bytesPerPixel) + from);
        }

        Span<float> multiply = stackalloc float[12];
        Span<float> add = stackalloc float[12];
        for (int i = 0; i < 12; i++)
        {
            multiply[i] = a.GetElement(i % channels);
            add[i] = b.GetElement(i % channels);
        }

        Vector128<byte> mask = Vector128.Create<byte>(shuffle);
        Vector128<float> a0 = Vector128.Create<float>(multiply), a1 = Vector128.Create<float>(multiply[4..]), a2 = Vector128.Create<float>(multiply[8..]);
        Vector128<float> b0 = Vector128.Create<float>(add), b1 = Vector128.Create<float>(add[4..]), b2 = Vector128.Create<float>(add[8..]);
        ref byte source = ref MemoryMarshal.GetReference(row);
        ref float target = ref MemoryMarshal.GetReference(destination);
        int step = 12 / channels;
        nint width = destination.Length / channels;
        nint x = 0;
        for (; x + step <= width && (x * bytesPerPixel) + 16 <= row.Length; x += step)
        {
            Vector128<byte> bytes = Vector128.Shuffle(Vector128.LoadUnsafe(ref source, (nuint)(x * bytesPerPixel)), mask);
            (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(bytes);
            (Vector128<uint> first, Vector128<uint> second) = Vector128.Widen(low);
            Vector128<uint> third = Vector128.WidenLower(high);
            nuint at = (nuint)(x * channels);
            Vector128.MultiplyAddEstimate(Vector128.ConvertToSingle(first.AsInt32()), a0, b0).StoreUnsafe(ref target, at);
            Vector128.MultiplyAddEstimate(Vector128.ConvertToSingle(second.AsInt32()), a1, b1).StoreUnsafe(ref target, at + 4);
            Vector128.MultiplyAddEstimate(Vector128.ConvertToSingle(third.AsInt32()), a2, b2).StoreUnsafe(ref target, at + 8);
        }

        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Load8<TSource>(ref byte row, nint pixel, int channel)
        where TSource : struct, ITensorSource =>
        Vector256.Create(TSource.Load4(ref row, pixel, channel), TSource.Load4(ref row, pixel + 4, channel));
}
