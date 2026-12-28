using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;
using Egami.Simd;

namespace Egami.Operations.Resampling;

/// <summary>
/// The inner loops of resize, on working rows of four floats per pixel (premultiplied RGBA). Each kernel has a scalar reference that
/// defines its result; the vector paths add in the same order, so they match it bit for bit.
/// </summary>
internal static class ResizeKernels
{
    /// <summary>
    /// The horizontal pass. Each output pixel sums its even taps and its odd taps separately, then adds the two, which lets a
    /// 256-bit vector hold one tap pair. <paramref name="pairs"/> holds, per output pixel, <paramref name="pairStride"/> groups of
    /// eight floats: the even tap's weight four times, then the odd tap's four times (zero past the last tap).
    /// <paramref name="source"/> must hold one zeroed pixel past the last tap.
    /// </summary>
    internal static void Horizontal(ReadOnlySpan<float> source, ReadOnlySpan<int> first, ReadOnlySpan<int> pairCount, ReadOnlySpan<float> pairs, int pairStride, int xLow, Span<float> destination)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref float src = ref MemoryMarshal.GetReference(source);
            ref float w = ref MemoryMarshal.GetReference(pairs);
            ref float dst = ref MemoryMarshal.GetReference(destination);
            int width = destination.Length / 4;
            if (pairs.Length < width * pairStride * 8 || first.Length < width || pairCount.Length < width)
            {
                throw new ArgumentException("The weight tables are too short.");
            }

            for (int x = 0; x < width; x++)
            {
                int start = (first[x] - xLow) * 4;
                int n = pairCount[x];
                if ((uint)(start + (n * 8)) > (uint)source.Length)
                {
                    throw new ArgumentException("The source row is too short.");
                }

                nuint wi = (nuint)(x * pairStride * 8);
                Vector256<float> sum = Vector256<float>.Zero;
                for (int p = 0; p < n; p++)
                {
                    sum += Vector256.LoadUnsafe(ref src, (nuint)(start + (p * 8))) * Vector256.LoadUnsafe(ref w, wi + (nuint)(p * 8));
                }

                (sum.GetLower() + sum.GetUpper()).StoreUnsafe(ref dst, (nuint)(x * 4));
            }

            return;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Horizontal128(source, first, pairCount, pairs, pairStride, xLow, destination);
            return;
        }

        HorizontalScalar(source, first, pairCount, pairs, pairStride, xLow, destination);
    }

    /// <summary><see cref="Horizontal"/> in 128-bit vectors (Arm64, and x86 without AVX2): a pixel a vector, even and odd taps summed apart.</summary>
    internal static void Horizontal128(ReadOnlySpan<float> source, ReadOnlySpan<int> first, ReadOnlySpan<int> pairCount, ReadOnlySpan<float> pairs, int pairStride, int xLow, Span<float> destination)
    {
        ref float src = ref MemoryMarshal.GetReference(source);
        ref float w = ref MemoryMarshal.GetReference(pairs);
        ref float dst = ref MemoryMarshal.GetReference(destination);
        int width = destination.Length / 4;
        if (pairs.Length < width * pairStride * 8 || first.Length < width || pairCount.Length < width)
        {
            throw new ArgumentException("The weight tables are too short.");
        }

        for (int x = 0; x < width; x++)
        {
            int start = (first[x] - xLow) * 4;
            int n = pairCount[x];
            if ((uint)(start + (n * 8)) > (uint)source.Length)
            {
                throw new ArgumentException("The source row is too short.");
            }

            nuint wi = (nuint)(x * pairStride * 8);
            Vector128<float> even = Vector128<float>.Zero;
            Vector128<float> odd = Vector128<float>.Zero;
            for (int p = 0; p < n; p++)
            {
                nuint at = (nuint)(start + (p * 8));
                nuint wp = wi + (nuint)(p * 8);
                even += Vector128.LoadUnsafe(ref src, at) * Vector128.LoadUnsafe(ref w, wp);
                odd += Vector128.LoadUnsafe(ref src, at + 4) * Vector128.LoadUnsafe(ref w, wp + 4);
            }

            (even + odd).StoreUnsafe(ref dst, (nuint)(x * 4));
        }
    }

    /// <summary>The fixed-point weight scale: weights are 1.14 integers, and each output position's weights sum to exactly this.</summary>
    internal const int FixedOne = 1 << 14;

    /// <summary>The most taps the fixed-point pass takes: past it each weight is only a few units, and the float pass is used.</summary>
    internal const int MaxFixedTaps = 1024;

    /// <summary>
    /// The horizontal pass for opaque 4-byte pixels, in fixed point: 16-bit weights times bytes into 32-bit sums, four taps per
    /// step. <paramref name="weights"/> holds, per output pixel, <paramref name="groupStride"/> groups of sixteen shorts: taps 0
    /// and 1 interleaved four times, then taps 2 and 3. <paramref name="source"/> must hold three zeroed pixels past the last tap.
    /// The sums are written as floats in 0..1, straight (which is premultiplied, since alpha is 1).
    /// </summary>
    internal static void HorizontalFixed8(ReadOnlySpan<byte> source, ReadOnlySpan<int> first, ReadOnlySpan<int> groupCount, ReadOnlySpan<short> weights, int groupStride, int xLow, Span<float> destination)
    {
        if (Avx2.IsSupported)
        {
            int width = destination.Length / 4;
            if (weights.Length < width * groupStride * 16 || first.Length < width || groupCount.Length < width)
            {
                throw new ArgumentException("The weight tables are too short.");
            }

            ref byte src = ref MemoryMarshal.GetReference(source);
            ref short w = ref MemoryMarshal.GetReference(weights);
            ref float dst = ref MemoryMarshal.GetReference(destination);
            Vector128<byte> interleave = Vector128.Create((byte)0, 4, 1, 5, 2, 6, 3, 7, 8, 12, 9, 13, 10, 14, 11, 15);
            Vector128<float> scale = Vector128.Create(1f / (255f * FixedOne));
            for (int x = 0; x < width; x++)
            {
                int start = (first[x] - xLow) * 4;
                int n = groupCount[x];
                if ((uint)(start + (n * 16)) > (uint)source.Length)
                {
                    throw new ArgumentException("The source row is too short.");
                }

                nuint wi = (nuint)(x * groupStride * 16);
                Vector256<int> sum = Vector256<int>.Zero;
                for (int g = 0; g < n; g++)
                {
                    Vector128<byte> pixels = Vector128.Shuffle(Vector128.LoadUnsafe(ref src, (nuint)(start + (g * 16))), interleave);
                    sum += Avx2.MultiplyAddAdjacent(Avx2.ConvertToVector256Int16(pixels), Vector256.LoadUnsafe(ref w, wi + (nuint)(g * 16)));
                }

                (Vector128.ConvertToSingle(sum.GetLower() + sum.GetUpper()) * scale).StoreUnsafe(ref dst, (nuint)(x * 4));
            }

            return;
        }

        if (Simd128.IsSupported)
        {
            HorizontalFixed8For128(source, first, groupCount, weights, groupStride, xLow, destination);
            return;
        }

        HorizontalFixed8Scalar(source, first, groupCount, weights, groupStride, xLow, destination);
    }

    /// <summary><see cref="HorizontalFixed8"/> in 128-bit vectors (Arm64, and x86 without AVX2): the AVX2 kernel's 16-lane steps as two of eight.</summary>
    internal static void HorizontalFixed8For128(ReadOnlySpan<byte> source, ReadOnlySpan<int> first, ReadOnlySpan<int> groupCount, ReadOnlySpan<short> weights, int groupStride, int xLow, Span<float> destination)
    {
        int width = destination.Length / 4;
        if (weights.Length < width * groupStride * 16 || first.Length < width || groupCount.Length < width)
        {
            throw new ArgumentException("The weight tables are too short.");
        }

        ref byte src = ref MemoryMarshal.GetReference(source);
        ref short w = ref MemoryMarshal.GetReference(weights);
        ref float dst = ref MemoryMarshal.GetReference(destination);
        Vector128<byte> interleave = Vector128.Create((byte)0, 4, 1, 5, 2, 6, 3, 7, 8, 12, 9, 13, 10, 14, 11, 15);
        Vector128<float> scale = Vector128.Create(1f / (255f * FixedOne));
        for (int x = 0; x < width; x++)
        {
            int start = (first[x] - xLow) * 4;
            int n = groupCount[x];
            if ((uint)(start + (n * 16)) > (uint)source.Length)
            {
                throw new ArgumentException("The source row is too short.");
            }

            nuint wi = (nuint)(x * groupStride * 16);
            Vector128<int> sum = Vector128<int>.Zero;
            for (int g = 0; g < n; g++)
            {
                Vector128<byte> pixels = Simd128.Shuffle(Vector128.LoadUnsafe(ref src, (nuint)(start + (g * 16))), interleave);
                (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(pixels);
                sum += Simd128.MultiplyAddAdjacent(low.AsInt16(), Vector128.LoadUnsafe(ref w, wi + (nuint)(g * 16)))
                    + Simd128.MultiplyAddAdjacent(high.AsInt16(), Vector128.LoadUnsafe(ref w, wi + (nuint)(g * 16) + 8));
            }

            (Vector128.ConvertToSingle(sum) * scale).StoreUnsafe(ref dst, (nuint)(x * 4));
        }
    }

    /// <summary>The reference for <see cref="HorizontalFixed8"/>. Integer sums are exact, so any order gives the same result.</summary>
    internal static void HorizontalFixed8Scalar(ReadOnlySpan<byte> source, ReadOnlySpan<int> first, ReadOnlySpan<int> groupCount, ReadOnlySpan<short> weights, int groupStride, int xLow, Span<float> destination)
    {
        const float Scale = 1f / (255f * FixedOne);
        for (int x = 0; x < destination.Length / 4; x++)
        {
            int start = (first[x] - xLow) * 4;
            ReadOnlySpan<short> w = weights.Slice(x * groupStride * 16, groupCount[x] * 16);
            for (int c = 0; c < 4; c++)
            {
                int sum = 0;
                for (int g = 0; g < groupCount[x]; g++)
                {
                    // Group g holds taps (4g, 4g+1) interleaved in its first eight shorts and (4g+2, 4g+3) in its last eight.
                    int s = start + (g * 16) + c;
                    sum += (source[s] * w[g * 16]) + (source[s + 4] * w[(g * 16) + 1])
                        + (source[s + 8] * w[(g * 16) + 8]) + (source[s + 12] * w[(g * 16) + 9]);
                }

                destination[(x * 4) + c] = sum * Scale;
            }
        }
    }

    /// <summary>The reference for <see cref="Horizontal"/>.</summary>
    internal static void HorizontalScalar(ReadOnlySpan<float> source, ReadOnlySpan<int> first, ReadOnlySpan<int> pairCount, ReadOnlySpan<float> pairs, int pairStride, int xLow, Span<float> destination)
    {
        Span<float> even = stackalloc float[4];
        Span<float> odd = stackalloc float[4];
        for (int x = 0; x < destination.Length / 4; x++)
        {
            int start = (first[x] - xLow) * 4;
            ReadOnlySpan<float> w = pairs.Slice(x * pairStride * 8, pairCount[x] * 8);
            even.Clear();
            odd.Clear();
            for (int p = 0; p < pairCount[x]; p++)
            {
                for (int c = 0; c < 4; c++)
                {
                    even[c] += source[start + (p * 8) + c] * w[(p * 8) + c];
                    odd[c] += source[start + (p * 8) + 4 + c] * w[(p * 8) + 4 + c];
                }
            }

            for (int c = 0; c < 4; c++)
            {
                destination[(x * 4) + c] = even[c] + odd[c];
            }
        }
    }

    /// <summary>
    /// The vertical pass: <c>destination = rows[0] * weights[0] + rows[1] * weights[1] + ...</c>, added left to right, element by
    /// element. <paramref name="ring"/> holds <paramref name="ringRows"/> rows of <paramref name="rowLength"/> floats; tap k reads ring
    /// row <c>(first + k) % ringRows</c>.
    /// </summary>
    internal static void Vertical(ReadOnlySpan<float> ring, int rowLength, int ringRows, int first, ReadOnlySpan<float> weights, Span<float> destination)
    {
        destination = destination[..rowLength];
        if (ring.Length < rowLength * ringRows || weights.Length == 0)
        {
            throw new ArgumentException("The ring is too short.");
        }

        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float d = ref MemoryMarshal.GetReference(destination);
            nuint[]? rented = weights.Length > MaxStackTaps ? ArrayPool<nuint>.Shared.Rent(weights.Length) : null;
            Span<nuint> rows = rented is null ? stackalloc nuint[weights.Length] : rented.AsSpan(0, weights.Length);
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= rowLength - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> sum = Vector256.LoadUnsafe(ref r, rows[0] + (nuint)i) * weights[0];
                for (int k = 1; k < rows.Length; k++)
                {
                    sum += Vector256.LoadUnsafe(ref r, rows[k] + (nuint)i) * weights[k];
                }

                sum.StoreUnsafe(ref d, (nuint)i);
            }

            Return(rented);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref float r = ref MemoryMarshal.GetReference(ring);
            ref float d = ref MemoryMarshal.GetReference(destination);
            nuint[]? rented = weights.Length > MaxStackTaps ? ArrayPool<nuint>.Shared.Rent(weights.Length) : null;
            Span<nuint> rows = rented is null ? stackalloc nuint[weights.Length] : rented.AsSpan(0, weights.Length);
            for (int k = 0; k < rows.Length; k++)
            {
                rows[k] = (nuint)((first + k) % ringRows * rowLength);
            }

            for (; i <= rowLength - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> sum = Vector128.LoadUnsafe(ref r, rows[0] + (nuint)i) * weights[0];
                for (int k = 1; k < rows.Length; k++)
                {
                    sum += Vector128.LoadUnsafe(ref r, rows[k] + (nuint)i) * weights[k];
                }

                sum.StoreUnsafe(ref d, (nuint)i);
            }

            Return(rented);
        }

        VerticalScalar(ring, rowLength, ringRows, first, weights, destination, i);

        static void Return(nuint[]? rented)
        {
            if (rented is not null)
            {
                ArrayPool<nuint>.Shared.Return(rented);
            }
        }
    }

    /// <summary>The most vertical taps whose row offsets go on the stack; a very tall reduction has millions.</summary>
    private const int MaxStackTaps = 512;

    /// <summary>The reference for <see cref="Vertical"/>, from element <paramref name="from"/> on.</summary>
    internal static void VerticalScalar(ReadOnlySpan<float> ring, int rowLength, int ringRows, int first, ReadOnlySpan<float> weights, Span<float> destination, int from = 0)
    {
        for (int i = from; i < rowLength; i++)
        {
            float sum = ring[(first % ringRows * rowLength) + i] * weights[0];
            for (int k = 1; k < weights.Length; k++)
            {
                sum += ring[((first + k) % ringRows * rowLength) + i] * weights[k];
            }

            destination[i] = sum;
        }
    }

    /// <summary>
    /// One tap of the vertical pass taken a row at a time: adds <paramref name="row"/> times <paramref name="weight"/> to
    /// <paramref name="sum"/>, or writes it there for the first tap. The sums equal those of <see cref="Vertical"/>.
    /// </summary>
    internal static void Accumulate(ReadOnlySpan<float> row, Span<float> sum, float weight, bool first)
    {
        row = row[..sum.Length];
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            ReadOnlySpan<Vector<float>> rows = MemoryMarshal.Cast<float, Vector<float>>(row);
            Span<Vector<float>> sums = MemoryMarshal.Cast<float, Vector<float>>(sum);
            for (int v = 0; v < sums.Length; v++)
            {
                sums[v] = first ? rows[v] * weight : sums[v] + (rows[v] * weight);
            }

            i = sums.Length * Vector<float>.Count;
        }

        for (; i < sum.Length; i++)
        {
            sum[i] = first ? row[i] * weight : sum[i] + (row[i] * weight);
        }
    }

    /// <summary>
    /// Loads 4-byte pixels with alpha last (Rgba8 or Bgra8) as floats in 0..1, premultiplied unless the row is opaque.
    /// </summary>
    /// <returns><see langword="true"/> if every pixel was opaque, so nothing was premultiplied.</returns>
    internal static bool Load8(ReadOnlySpan<byte> source, Span<float> destination)
    {
        bool opaque = IsOpaque8(source);
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref byte src = ref MemoryMarshal.GetReference(source);
            ref float dst = ref MemoryMarshal.GetReference(destination);
            if (destination.Length < source.Length)
            {
                throw new ArgumentException("The destination is too short.");
            }

            Vector256<float> scale = Vector256.Create(1f / 255f);
            for (; i <= source.Length - 16; i += 16)
            {
                (Vector256<ushort> lo, _) = Vector256.Widen(Vector256.Create(Vector128.LoadUnsafe(ref src, (nuint)i), Vector128<byte>.Zero));
                (Vector256<uint> a, Vector256<uint> b) = Vector256.Widen(lo);
                Vector256<float> fa = Vector256.ConvertToSingle(a.AsInt32()) * scale;
                Vector256<float> fb = Vector256.ConvertToSingle(b.AsInt32()) * scale;
                if (!opaque)
                {
                    fa = Premultiply(fa);
                    fb = Premultiply(fb);
                }

                fa.StoreUnsafe(ref dst, (nuint)i);
                fb.StoreUnsafe(ref dst, (nuint)(i + 8));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            i = Load128(source, destination, opaque);
        }

        Load8Scalar(source[i..], destination[i..], opaque);
        return opaque;
    }

    /// <summary>Loads 8-bit pixels as floats scaled to 0..1 without premultiplying: premultiplied pixels, already the working form.</summary>
    internal static void LoadRaw8(ReadOnlySpan<byte> source, Span<float> destination)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref byte src = ref MemoryMarshal.GetReference(source);
            ref float dst = ref MemoryMarshal.GetReference(destination);
            if (destination.Length < source.Length)
            {
                throw new ArgumentException("The destination is too short.");
            }

            Vector256<float> scale = Vector256.Create(1f / 255f);
            for (; i <= source.Length - 16; i += 16)
            {
                (Vector256<ushort> lo, _) = Vector256.Widen(Vector256.Create(Vector128.LoadUnsafe(ref src, (nuint)i), Vector128<byte>.Zero));
                (Vector256<uint> a, Vector256<uint> b) = Vector256.Widen(lo);
                (Vector256.ConvertToSingle(a.AsInt32()) * scale).StoreUnsafe(ref dst, (nuint)i);
                (Vector256.ConvertToSingle(b.AsInt32()) * scale).StoreUnsafe(ref dst, (nuint)(i + 8));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            i = Load128(source, destination, opaque: true);
        }

        Load8Scalar(source[i..], destination[i..], opaque: true);
    }

    /// <summary>The 128-bit loop of <see cref="Load8"/> and <see cref="LoadRaw8"/>: 16 bytes at a time; returns where it stopped.</summary>
    private static int Load128(ReadOnlySpan<byte> source, Span<float> destination, bool opaque)
    {
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref float dst = ref MemoryMarshal.GetReference(destination);
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("The destination is too short.");
        }

        Vector128<float> scale = Vector128.Create(1f / 255f);
        int i = 0;
        for (; i <= source.Length - 16; i += 16)
        {
            (Vector128<ushort> lo, Vector128<ushort> hi) = Vector128.Widen(Vector128.LoadUnsafe(ref src, (nuint)i));
            (Vector128<uint> a, Vector128<uint> b) = Vector128.Widen(lo);
            (Vector128<uint> c, Vector128<uint> d) = Vector128.Widen(hi);
            Vector128<float> fa = Vector128.ConvertToSingle(a.AsInt32()) * scale;
            Vector128<float> fb = Vector128.ConvertToSingle(b.AsInt32()) * scale;
            Vector128<float> fc = Vector128.ConvertToSingle(c.AsInt32()) * scale;
            Vector128<float> fd = Vector128.ConvertToSingle(d.AsInt32()) * scale;
            if (!opaque)
            {
                fa = Premultiply(fa);
                fb = Premultiply(fb);
                fc = Premultiply(fc);
                fd = Premultiply(fd);
            }

            fa.StoreUnsafe(ref dst, (nuint)i);
            fb.StoreUnsafe(ref dst, (nuint)(i + 4));
            fc.StoreUnsafe(ref dst, (nuint)(i + 8));
            fd.StoreUnsafe(ref dst, (nuint)(i + 12));
        }

        return i;
    }

    /// <summary>
    /// Stores premultiplied working pixels as 8-bit premultiplied pixels with alpha last, clamping a filter's overshoot exactly as
    /// the straight path does when it divides out alpha, clamps and multiplies again: color = clamp(c, 0, a) / max(a, 1) and
    /// alpha = clamp(a, 0, 1), then rounded.
    /// </summary>
    internal static void StoreRaw8(Span<float> source, Span<byte> destination)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            if (source.Length < destination.Length)
            {
                throw new ArgumentException("The source is too short.");
            }

            ref float src = ref MemoryMarshal.GetReference(source);
            ref byte dst = ref MemoryMarshal.GetReference(destination);
            Vector256<int> alphaLanes = Vector256.Create(3, 3, 3, 3, 7, 7, 7, 7);
            for (; i <= destination.Length - 16; i += 16)
            {
                Vector256<int> a = Vector256.ConvertToInt32(Clamp(Vector256.LoadUnsafe(ref src, (nuint)i), alphaLanes));
                Vector256<int> b = Vector256.ConvertToInt32(Clamp(Vector256.LoadUnsafe(ref src, (nuint)(i + 8)), alphaLanes));
                Vector256<ushort> words = Vector256.Narrow(a.AsUInt32(), b.AsUInt32());
                Vector256.Narrow(words, words).GetLower().StoreUnsafe(ref dst, (nuint)i);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            if (source.Length < destination.Length)
            {
                throw new ArgumentException("The source is too short.");
            }

            ref float src = ref MemoryMarshal.GetReference(source);
            ref byte dst = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 16; i += 16)
            {
                Vector128<int> a = Vector128.ConvertToInt32(Clamp128(Vector128.LoadUnsafe(ref src, (nuint)i)));
                Vector128<int> b = Vector128.ConvertToInt32(Clamp128(Vector128.LoadUnsafe(ref src, (nuint)(i + 4))));
                Vector128<int> c = Vector128.ConvertToInt32(Clamp128(Vector128.LoadUnsafe(ref src, (nuint)(i + 8))));
                Vector128<int> d = Vector128.ConvertToInt32(Clamp128(Vector128.LoadUnsafe(ref src, (nuint)(i + 12))));
                Vector128.Narrow(Vector128.Narrow(a.AsUInt32(), b.AsUInt32()), Vector128.Narrow(c.AsUInt32(), d.AsUInt32())).StoreUnsafe(ref dst, (nuint)i);
            }
        }

        StoreRaw8Scalar(source[i..], destination[i..]);

        static Vector128<float> Clamp128(Vector128<float> v)
        {
            Vector128<float> raw = Alpha(v);
            Vector128<float> clamped = Vector128.Min(Vector128.Max(v, Vector128<float>.Zero), Vector128.Max(raw, Vector128<float>.Zero));
            if (Vector128.GreaterThanAny(raw, Vector128<float>.One))
            {
                clamped /= Vector128.Max(raw, Vector128<float>.One);
            }

            return Vector128.Floor((clamped * 255f) + Vector128.Create(0.5f));
        }

        static Vector256<float> Clamp(Vector256<float> v, Vector256<int> alphaLanes)
        {
            Vector256<float> raw = Vector256.Shuffle(v, alphaLanes);
            Vector256<float> clamped = Vector256.Min(Vector256.Max(v, Vector256<float>.Zero), Vector256.Max(raw, Vector256<float>.Zero));

            // Dividing by 1 changes nothing, so the division runs only where a filter pushed alpha above 1.
            if (Vector256.GreaterThanAny(raw, Vector256<float>.One))
            {
                clamped /= Vector256.Max(raw, Vector256<float>.One);
            }

            return Vector256.Floor((clamped * 255f) + Vector256.Create(0.5f));
        }
    }

    /// <summary>The reference for <see cref="StoreRaw8"/>.</summary>
    internal static void StoreRaw8Scalar(ReadOnlySpan<float> source, Span<byte> destination)
    {
        for (int i = 0; i < destination.Length; i += 4)
        {
            float raw = source[i + 3];
            float high = MathF.Max(raw, 0f), scale = MathF.Max(raw, 1f);
            for (int c = 0; c < 4; c++)
            {
                destination[i + c] = (byte)(int)((MathF.Floor(((MathF.Min(MathF.Max(source[i + c], 0f), high) / scale) * 255f) + 0.5f)));
            }
        }
    }

    /// <summary>Clamps premultiplied float pixels in place as <see cref="StoreRaw8"/> does: color = clamp(c, 0, a) / max(a, 1).</summary>
    internal static void ClampPremultiplied(Span<float> pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float raw = pixels[i + 3];
            float high = MathF.Max(raw, 0f), scale = MathF.Max(raw, 1f);
            for (int c = 0; c < 4; c++)
            {
                pixels[i + c] = MathF.Min(MathF.Max(pixels[i + c], 0f), high) / scale;
            }
        }
    }

    /// <summary>The reference for <see cref="Load8"/>, with the opacity already known.</summary>
    internal static void Load8Scalar(ReadOnlySpan<byte> source, Span<float> destination, bool opaque)
    {
        for (int i = 0; i < source.Length; i += 4)
        {
            float a = source[i + 3] * (1f / 255f);
            float m = opaque ? 1f : a;
            for (int c = 0; c < 3; c++)
            {
                float v = source[i + c] * (1f / 255f);
                destination[i + c] = opaque ? v : v * m;
            }

            destination[i + 3] = a;
        }
    }

    /// <summary>Premultiplies a row of float pixels in place, unless every alpha is 1.</summary>
    /// <returns><see langword="true"/> if every pixel was opaque.</returns>
    internal static bool PremultiplyRow(Span<float> pixels)
    {
        bool opaque = true;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 1f)
            {
                opaque = false;
                break;
            }
        }

        if (opaque)
        {
            return true;
        }

        int j = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float p = ref MemoryMarshal.GetReference(pixels);
            for (; j <= pixels.Length - 8; j += 8)
            {
                Premultiply(Vector256.LoadUnsafe(ref p, (nuint)j)).StoreUnsafe(ref p, (nuint)j);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref float p = ref MemoryMarshal.GetReference(pixels);
            for (; j <= pixels.Length - 4; j += 4)
            {
                Premultiply(Vector128.LoadUnsafe(ref p, (nuint)j)).StoreUnsafe(ref p, (nuint)j);
            }
        }

        PremultiplyScalar(pixels, j);
        return false;
    }

    /// <summary>The reference for <see cref="PremultiplyRow"/> on a row that is not opaque, from element <paramref name="from"/> on.</summary>
    internal static void PremultiplyScalar(Span<float> pixels, int from = 0)
    {
        for (int j = from; j < pixels.Length; j += 4)
        {
            float a = pixels[j + 3];
            pixels[j] *= a;
            pixels[j + 1] *= a;
            pixels[j + 2] *= a;
        }
    }

    /// <summary>
    /// Stores working pixels as 4-byte pixels with alpha last, dividing out alpha and clamping the filter's overshoot.
    /// In an <paramref name="opaque"/> band alpha is written as 255 and nothing is divided.
    /// </summary>
    internal static void Store8(Span<float> source, Span<byte> destination, bool opaque)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            if (source.Length < destination.Length)
            {
                throw new ArgumentException("The source is too short.");
            }

            ref float src = ref MemoryMarshal.GetReference(source);
            ref byte dst = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 16; i += 16)
            {
                Vector256<int> a = Vector256.ConvertToInt32(Straighten(Vector256.LoadUnsafe(ref src, (nuint)i), opaque));
                Vector256<int> b = Vector256.ConvertToInt32(Straighten(Vector256.LoadUnsafe(ref src, (nuint)(i + 8)), opaque));
                Vector256<ushort> words = Vector256.Narrow(a.AsUInt32(), b.AsUInt32());
                Vector256.Narrow(words, words).GetLower().StoreUnsafe(ref dst, (nuint)i);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            if (source.Length < destination.Length)
            {
                throw new ArgumentException("The source is too short.");
            }

            ref float src = ref MemoryMarshal.GetReference(source);
            ref byte dst = ref MemoryMarshal.GetReference(destination);
            for (; i <= destination.Length - 16; i += 16)
            {
                Vector128<int> a = Vector128.ConvertToInt32(Straighten(Vector128.LoadUnsafe(ref src, (nuint)i), opaque));
                Vector128<int> b = Vector128.ConvertToInt32(Straighten(Vector128.LoadUnsafe(ref src, (nuint)(i + 4)), opaque));
                Vector128<int> c = Vector128.ConvertToInt32(Straighten(Vector128.LoadUnsafe(ref src, (nuint)(i + 8)), opaque));
                Vector128<int> d = Vector128.ConvertToInt32(Straighten(Vector128.LoadUnsafe(ref src, (nuint)(i + 12)), opaque));
                Vector128.Narrow(Vector128.Narrow(a.AsUInt32(), b.AsUInt32()), Vector128.Narrow(c.AsUInt32(), d.AsUInt32())).StoreUnsafe(ref dst, (nuint)i);
            }
        }

        Store8Scalar(source[i..], destination[i..], opaque);
    }

    /// <summary>The reference for <see cref="Store8"/>.</summary>
    internal static void Store8Scalar(ReadOnlySpan<float> source, Span<byte> destination, bool opaque)
    {
        for (int i = 0; i < destination.Length; i += 4)
        {
            float raw = source[i + 3];
            for (int c = 0; c < 3; c++)
            {
                float v = opaque ? source[i + c] : raw > 0f ? source[i + c] / raw : 0f;
                destination[i + c] = (byte)(int)((Clamp01(v) * 255f) + 0.5f);
            }

            destination[i + 3] = (byte)(int)(((opaque ? 1f : Clamp01(raw)) * 255f) + 0.5f);
        }
    }

    /// <summary>Divides out alpha in place, clamping to 0..1; alpha becomes 1 in an <paramref name="opaque"/> band.</summary>
    internal static void Unpremultiply(Span<float> pixels, bool opaque)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref float p = ref MemoryMarshal.GetReference(pixels);
            for (; i <= pixels.Length - 8; i += 8)
            {
                Straight01(Vector256.LoadUnsafe(ref p, (nuint)i), opaque).StoreUnsafe(ref p, (nuint)i);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref float p = ref MemoryMarshal.GetReference(pixels);
            for (; i <= pixels.Length - 4; i += 4)
            {
                Straight01(Vector128.LoadUnsafe(ref p, (nuint)i), opaque).StoreUnsafe(ref p, (nuint)i);
            }
        }

        UnpremultiplyScalar(pixels, opaque, i);
    }

    /// <summary>The reference for <see cref="Unpremultiply"/>, from element <paramref name="from"/> on.</summary>
    internal static void UnpremultiplyScalar(Span<float> pixels, bool opaque, int from = 0)
    {
        for (int i = from; i < pixels.Length; i += 4)
        {
            float raw = pixels[i + 3];
            for (int c = 0; c < 3; c++)
            {
                pixels[i + c] = Clamp01(opaque ? pixels[i + c] : raw > 0f ? pixels[i + c] / raw : 0f);
            }

            pixels[i + 3] = opaque ? 1f : Clamp01(raw);
        }
    }

    /// <summary>Returns whether every alpha byte of a row of 4-byte pixels with alpha last is 255.</summary>
    internal static bool IsOpaque8(ReadOnlySpan<byte> source)
    {
        ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(source);
        uint alpha = BitConverter.IsLittleEndian ? 0xFF000000u : 0xFFu;
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<uint> mask = Vector256.Create(alpha);
            for (; i <= pixels.Length - 8; i += 8)
            {
                if ((Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(pixels), (nuint)i) & mask) != mask)
                {
                    return false;
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<uint> mask = Vector128.Create(alpha);
            for (; i <= pixels.Length - 4; i += 4)
            {
                if ((Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(pixels), (nuint)i) & mask) != mask)
                {
                    return false;
                }
            }
        }

        for (; i < pixels.Length; i++)
        {
            if ((pixels[i] & alpha) != alpha)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Multiplies the color lanes of two pixels by their alpha.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Premultiply(Vector256<float> v)
    {
        Vector256<float> alpha = Color.ColorKernels.Broadcast(v, 3);
        return v * Vector256.ConditionalSelect(AlphaLanes, Vector256<float>.One, alpha);
    }

    /// <summary>
    /// Turns two premultiplied pixels into straight values scaled to 0..255 plus 0.5, ready to truncate to bytes, matching
    /// <see cref="Store8Scalar"/> lane by lane.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Straighten(Vector256<float> v, bool opaque)
    {
        return (Straight01(v, opaque) * 255f) + Vector256.Create(0.5f);
    }

    /// <summary>Divides two premultiplied pixels by their alpha and clamps to 0..1; alpha becomes 1 when <paramref name="opaque"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Straight01(Vector256<float> v, bool opaque)
    {
        if (opaque)
        {
            return Vector256.ConditionalSelect(AlphaLanes, Vector256<float>.One, Clamp01(v));
        }

        // Color divides by the unclamped alpha, so ringing that pushes alpha past 1 does not brighten the color. Lanes with zero
        // or negative alpha divide to NaN or infinity, but the select drops them.
        Vector256<float> alpha = Color.ColorKernels.Broadcast(v, 3);
        Vector256<float> color = Vector256.ConditionalSelect(Vector256.GreaterThan(alpha, Vector256<float>.Zero), Clamp01(v / alpha), Vector256<float>.Zero);
        return Vector256.ConditionalSelect(AlphaLanes, Clamp01(alpha), color);
    }

    /// <summary>Multiplies the color lanes of a pixel by its alpha.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Premultiply(Vector128<float> v) => v * Vector128.ConditionalSelect(AlphaLanes128, Vector128<float>.One, Alpha(v));

    /// <summary><see cref="Straighten(Vector256{float}, bool)"/> on one pixel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Straighten(Vector128<float> v, bool opaque) => (Straight01(v, opaque) * 255f) + Vector128.Create(0.5f);

    /// <summary><see cref="Straight01(Vector256{float}, bool)"/> on one pixel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Straight01(Vector128<float> v, bool opaque)
    {
        if (opaque)
        {
            return Vector128.ConditionalSelect(AlphaLanes128, Vector128<float>.One, Clamp01(v));
        }

        Vector128<float> alpha = Alpha(v);
        Vector128<float> color = Vector128.ConditionalSelect(Vector128.GreaterThan(alpha, Vector128<float>.Zero), Clamp01(v / alpha), Vector128<float>.Zero);
        return Vector128.ConditionalSelect(AlphaLanes128, Clamp01(alpha), color);
    }

    /// <summary>The pixel's alpha in all four lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Alpha(Vector128<float> v) => Vector128.Shuffle(v, Vector128.Create(3));

    private static Vector128<float> AlphaLanes128 => Vector128.Create(0, 0, 0, -1).AsSingle();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Clamp01(Vector128<float> v) => Vector128.MinNative(Vector128.MaxNative(v, Vector128<float>.Zero), Vector128<float>.One);

    private static Vector256<float> AlphaLanes => Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Clamp01(Vector256<float> v)
    {
        // The native min and max equal the scalar clamp for finite values; NaN lanes are dropped by the callers' selects.
        return Vector256.MinNative(Vector256.MaxNative(v, Vector256<float>.Zero), Vector256<float>.One);
    }

    private static float Clamp01(float v)
    {
        return v > 0f ? (v < 1f ? v : 1f) : 0f;
    }
}
