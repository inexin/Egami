using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Simd;

namespace Egami.Formats.Av1;

/// <summary>
/// Loop restoration on 128-bit vectors, where 256-bit ones are not accelerated (Arm64, or x86 without AVX2): the AVX2 forms'
/// window and steps, eight Wiener outputs and four self-guided positions at a time, the self-guided table read lane by lane
/// where AVX2 gathers it. Every step is the scalar filter's arithmetic, wrapping where it wraps.
/// </summary>
internal static partial class Av1Restoration
{
    private sealed partial class PlaneFilter<T>
    {
        /// <summary><see cref="Wiener"/> on the window: eight outputs a step in both passes.</summary>
        private void WienerVector128(ref Av1RestorationUnit unit, int hStart, int hEnd, int v, int h)
        {
            int bd = _bitDepth;
            int round0 = bd == 12 ? 5 : 3, round1 = bd == 12 ? 9 : 11;
            int width = hEnd - hStart;
            int tw = (width + 15) & ~15, ws = tw + 16;
            Window(hStart, width, v, h, ws);
            Grow(ref _temp, (tw * (h + 7)) + 16);

            // The middle tap with the 128 the filter adds the source with.
            Vector128<short> h01 = Pair128(unit.H0, unit.H1), h23 = Pair128(unit.H2, 128 - (2 * (unit.H0 + unit.H1 + unit.H2)));
            Vector128<short> h45 = Pair128(unit.H2, unit.H1), h6 = Pair128(unit.H0, 0);
            Vector128<int> offset0 = Vector128.Create((1 << (bd + 6)) + (1 << (round0 - 1)));
            Vector128<int> limit = Vector128.Create((1 << (bd + 1 + 7 - round0)) - 1);
            ref short w0 = ref MemoryMarshal.GetArrayDataReference(_window);
            ref short t0 = ref MemoryMarshal.GetArrayDataReference(_temp);
            for (int r = 0; r < h + 6; r++)
            {
                for (int x = 0; x < tw; x += 8)
                {
                    ref short p = ref Unsafe.Add(ref w0, (r * ws) + x);
                    Vector128<int> lo = offset0, hi = offset0;
                    Taps128(ref p, 0, 1, h01, ref lo, ref hi);
                    Taps128(ref p, 2, 1, h23, ref lo, ref hi);
                    Taps128(ref p, 4, 1, h45, ref lo, ref hi);
                    Taps128(ref p, 6, 1, h6, ref lo, ref hi);
                    lo = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(lo, round0), Vector128<int>.Zero), limit);
                    hi = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(hi, round0), Vector128<int>.Zero), limit);
                    Simd128.PackSignedSaturate(lo, hi).StoreUnsafe(ref Unsafe.Add(ref t0, (r * tw) + x));
                }
            }

            Vector128<short> v01 = Pair128(unit.V0, unit.V1), v23 = Pair128(unit.V2, 128 - (2 * (unit.V0 + unit.V1 + unit.V2)));
            Vector128<short> v45 = Pair128(unit.V2, unit.V1), v6 = Pair128(unit.V0, 0);
            Vector128<int> offset1 = Vector128.Create((1 << (round1 - 1)) - (1 << (bd + round1 - 1)));
            Vector128<int> max = Vector128.Create((1 << bd) - 1);
            Span<T> tail = stackalloc T[8];
            for (int r = 0; r < h; r++)
            {
                Span<T> line = _output.AsSpan(((v + r) * _stride) + hStart, width);
                for (int x = 0; x < width; x += 8)
                {
                    ref short p = ref Unsafe.Add(ref t0, (r * tw) + x);
                    Vector128<int> lo = offset1, hi = offset1;
                    Taps128(ref p, 0, tw, v01, ref lo, ref hi);
                    Taps128(ref p, 2, tw, v23, ref lo, ref hi);
                    Taps128(ref p, 4, tw, v45, ref lo, ref hi);
                    Taps128(ref p, 6, tw, v6, ref lo, ref hi);
                    lo = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(lo, round1), Vector128<int>.Zero), max);
                    hi = Vector128.Min(Vector128.Max(Vector128.ShiftRightArithmetic(hi, round1), Vector128<int>.Zero), max);
                    Store8(Simd128.PackUnsignedSaturate(lo, hi), line, x, tail);
                }
            }
        }

        /// <summary><see cref="SelfGuided"/> on the window, four positions a step.</summary>
        private void SelfGuidedVector128(ref Av1RestorationUnit unit, int hStart, int hEnd, int v, int h)
        {
            ReadOnlySpan<int> parameters = SgrParams.Slice(unit.SgrSet * 4, 4);
            int r0 = parameters[0], r1 = parameters[1];
            int width = hEnd - hStart;
            int w8 = (width + 2 + 7) & ~7, bs = w8 + 8, ws = bs + 8;
            Window(hStart, width, v, h, ws);
            int count = (bs * (h + 2)) + 16;
            Grow(ref _a, count);
            Grow(ref _b, count);
            Grow(ref _columns, ws + 16);
            Grow(ref _squareColumns, ws + 16);
            int fw = (width + 7) & ~7;
            if (r0 > 0)
            {
                Grow(ref _flt0, (fw * h) + 16);
                BoxVector128(ws, bs, w8, width, h, r0, parameters[2], fast: true, _flt0);
            }

            if (r1 > 0)
            {
                Grow(ref _flt1, (fw * h) + 16);
                BoxVector128(ws, bs, w8, width, h, r1, parameters[3], fast: false, _flt1);
            }

            // av1_decode_xq
            int xq0 = r0 == 0 ? 0 : unit.Xqd0;
            int xq1 = r0 == 0 ? 128 - unit.Xqd1 : r1 == 0 ? 0 : 128 - unit.Xqd0 - unit.Xqd1;
            Vector128<int> xq0V = Vector128.Create(xq0), xq1V = Vector128.Create(xq1), round = Vector128.Create(1 << 10);
            Vector128<int> max = Vector128.Create((1 << _bitDepth) - 1);
            ref short w0 = ref MemoryMarshal.GetArrayDataReference(_window);
            ref int f0 = ref MemoryMarshal.GetArrayDataReference(_flt0), f1 = ref MemoryMarshal.GetArrayDataReference(_flt1);
            Span<T> tail = stackalloc T[4];
            for (int i = 0; i < h; i++)
            {
                Span<T> line = _output.AsSpan(((v + i) * _stride) + hStart, width);
                for (int j = 0; j < width; j += 4)
                {
                    Vector128<int> u = Vector128.ShiftLeft(Widen4(ref w0, ((i + 3) * ws) + j + 3), 4);
                    Vector128<int> value = Vector128.ShiftLeft(u, 7);
                    if (r0 > 0)
                    {
                        value += xq0V * (Vector128.LoadUnsafe(ref f0, (nuint)((i * fw) + j)) - u);
                    }

                    if (r1 > 0)
                    {
                        value += xq1V * (Vector128.LoadUnsafe(ref f1, (nuint)((i * fw) + j)) - u);
                    }

                    // (short) of the rounded value, then clamped.
                    Vector128<int> w = Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(Vector128.ShiftRightArithmetic(value + round, 11), 16), 16);
                    w = Vector128.Min(Vector128.Max(w, Vector128<int>.Zero), max);
                    Store4(w, line, j, tail);
                }
            }
        }

        /// <summary><see cref="BoxVector"/> four positions at a time.</summary>
        private void BoxVector128(int ws, int bs, int w8, int width, int height, int r, int s, bool fast, int[] output)
        {
            int n = ((2 * r) + 1) * ((2 * r) + 1);
            int bd = _bitDepth;
            ref short w0 = ref MemoryMarshal.GetArrayDataReference(_window);
            ref int c0 = ref MemoryMarshal.GetArrayDataReference(_columns), q0 = ref MemoryMarshal.GetArrayDataReference(_squareColumns);
            ref int a0 = ref MemoryMarshal.GetArrayDataReference(_a), b0 = ref MemoryMarshal.GetArrayDataReference(_b);
            ref int table = ref MemoryMarshal.GetArrayDataReference(XByXPlus1);
            Vector128<int> nV = Vector128.Create(n), sV = Vector128.Create(s), half20 = Vector128.Create(1 << 19), max255 = Vector128.Create(255);
            Vector128<int> v256 = Vector128.Create(256), oneByX = Vector128.Create((int)Av1Tables.OneByX[n - 1]), half12 = Vector128.Create(1 << 11);
            int sumBits = bd - 8, squareBits = 2 * (bd - 8);
            for (int i = -1; i < height + 1; i += fast ? 2 : 1)
            {
                // Window columns 0 to bs + 4 summed over rows i - r to i + r (window rows i - r + 3 on).
                for (int x = 0; x < bs + 8; x += 8)
                {
                    Vector128<int> sumLo = Vector128<int>.Zero, sumHi = Vector128<int>.Zero, sqLo = Vector128<int>.Zero, sqHi = Vector128<int>.Zero;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        Vector128<short> row = Vector128.LoadUnsafe(ref w0, (nuint)(((i + dy + 3) * ws) + x));
                        Vector128<int> lo = Vector128.WidenLower(row), hi = Vector128.WidenUpper(row);
                        sumLo += lo;
                        sumHi += hi;
                        sqLo += lo * lo;
                        sqHi += hi * hi;
                    }

                    sumLo.StoreUnsafe(ref c0, (nuint)x);
                    sumHi.StoreUnsafe(ref c0, (nuint)(x + 4));
                    sqLo.StoreUnsafe(ref q0, (nuint)x);
                    sqHi.StoreUnsafe(ref q0, (nuint)(x + 4));
                }

                // Position j (from -1) sums columns j - r + 3 to j + r + 3, stored at k = (i + 1) * bs + j + 1.
                int rowAt = (i + 1) * bs;
                for (int j = 0; j < w8; j += 4)
                {
                    Vector128<int> sum = Vector128<int>.Zero, squares = Vector128<int>.Zero;
                    for (int dx = -r; dx <= r; dx++)
                    {
                        sum += Vector128.LoadUnsafe(ref c0, (nuint)(j + 2 + dx));
                        squares += Vector128.LoadUnsafe(ref q0, (nuint)(j + 2 + dx));
                    }

                    Vector128<int> aa = RoundPower(squares, squareBits), bb = RoundPower(sum, sumBits);
                    Vector128<int> an = aa * nV, b2 = bb * bb;
                    Vector128<int> p = Vector128.AndNot(an - b2, Vector128.LessThan(an.AsUInt32(), b2.AsUInt32()).AsInt32());
                    Vector128<uint> z = Vector128.Min(Vector128.ShiftRightLogical(((p * sV) + half20).AsUInt32(), 20), max255.AsUInt32());
                    Vector128<int> a = Vector128.Create(Unsafe.Add(ref table, (int)z.GetElement(0)), Unsafe.Add(ref table, (int)z.GetElement(1)),
                        Unsafe.Add(ref table, (int)z.GetElement(2)), Unsafe.Add(ref table, (int)z.GetElement(3)));
                    a.StoreUnsafe(ref a0, (nuint)(rowAt + j));
                    Vector128.ShiftRightLogical(((v256 - a) * sum * oneByX + half12).AsUInt32(), 12).AsInt32().StoreUnsafe(ref b0, (nuint)(rowAt + j));
                }
            }

            int fw = (width + 7) & ~7;
            ref int o0 = ref MemoryMarshal.GetArrayDataReference(output);
            Vector128<int> three = Vector128.Create(3), four = Vector128.Create(4), five = Vector128.Create(5), six = Vector128.Create(6);
            for (int i = 0; i < height; i++)
            {
                int shift = !fast || (i & 1) == 0 ? 9 : 8;
                Vector128<int> half = Vector128.Create(1 << (shift - 1));
                for (int j = 0; j < fw; j += 4)
                {
                    int k = ((i + 1) * bs) + j + 1;
                    Vector128<int> source = Widen4(ref w0, ((i + 3) * ws) + j + 3);
                    Vector128<int> av, bv;
                    if (!fast)
                    {
                        av = (Cross(ref a0, k, bs) * four) + (Corners(ref a0, k, bs) * three);
                        bv = (Cross(ref b0, k, bs) * four) + (Corners(ref b0, k, bs) * three);
                    }
                    else if ((i & 1) == 0)
                    {
                        av = ((At(ref a0, k - bs) + At(ref a0, k + bs)) * six) + (Corners(ref a0, k, bs) * five);
                        bv = ((At(ref b0, k - bs) + At(ref b0, k + bs)) * six) + (Corners(ref b0, k, bs) * five);
                    }
                    else
                    {
                        av = (At(ref a0, k) * six) + ((At(ref a0, k - 1) + At(ref a0, k + 1)) * five);
                        bv = (At(ref b0, k) * six) + ((At(ref b0, k - 1) + At(ref b0, k + 1)) * five);
                    }

                    Vector128.ShiftRightArithmetic((av * source) + bv + half, shift).StoreUnsafe(ref o0, (nuint)((i * fw) + j));
                }
            }

            static Vector128<int> At(ref int p, int k) => Vector128.LoadUnsafe(ref p, (nuint)k);

            static Vector128<int> Cross(ref int p, int k, int bs) => At(ref p, k) + At(ref p, k - 1) + At(ref p, k + 1) + At(ref p, k - bs) + At(ref p, k + bs);

            static Vector128<int> Corners(ref int p, int k, int bs) => At(ref p, k - 1 - bs) + At(ref p, k - 1 + bs) + At(ref p, k + 1 - bs) + At(ref p, k + 1 + bs);

            static Vector128<int> RoundPower(Vector128<int> value, int bits) =>
                bits == 0 ? value : Vector128.ShiftRightArithmetic(value + Vector128.Create(1 << (bits - 1)), bits);
        }

        /// <summary>Four 16-bit window samples at <paramref name="at"/> as 32-bit lanes.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<int> Widen4(ref short window, int at) =>
            Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<short, byte>(ref Unsafe.Add(ref window, at)))).AsInt16());

        /// <summary>Adds taps m and m + 1 of eight outputs, from samples <paramref name="step"/> apart: outputs 0-3 to <paramref name="lo"/>, 4-7 to <paramref name="hi"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Taps128(ref short p, int m, int step, Vector128<short> taps, ref Vector128<int> lo, ref Vector128<int> hi)
        {
            Vector128<short> a = Vector128.LoadUnsafe(ref p, (nuint)(m * step)), b = Vector128.LoadUnsafe(ref p, (nuint)((m + 1) * step));
            lo += Simd128.MultiplyAddAdjacent(Simd128.ZipLow(a, b), taps);
            hi += Simd128.MultiplyAddAdjacent(Simd128.ZipHigh(a, b), taps);
        }

        /// <summary>Two taps repeated for pmaddwd: the first in the low half of each 32-bit lane.</summary>
        private static Vector128<short> Pair128(int first, int second) => Vector128.Create((int)(ushort)first | (second << 16)).AsInt16();

        /// <summary>Stores eight samples, each 0 to the largest value, at <paramref name="x"/> of <paramref name="line"/>, or those before its end.</summary>
        private static void Store8(Vector128<ushort> words, Span<T> line, int x, Span<T> tail)
        {
            Span<T> to = x + 8 <= line.Length ? line.Slice(x, 8) : tail;
            Av1Samples.Store8(ref MemoryMarshal.GetReference(to), 0, words);
            if (x + 8 > line.Length)
            {
                tail[..(line.Length - x)].CopyTo(line[x..]);
            }
        }

        /// <summary>Stores four samples, each 0 to the largest value, at <paramref name="x"/> of <paramref name="line"/>, or those before its end.</summary>
        private static void Store4(Vector128<int> samples, Span<T> line, int x, Span<T> tail)
        {
            Span<T> to = x + 4 <= line.Length ? line.Slice(x, 4) : tail;
            Av1Samples.Store4(ref MemoryMarshal.GetReference(to), 0, Av1Samples.Pack(samples));
            if (x + 4 > line.Length)
            {
                tail[..(line.Length - x)].CopyTo(line[x..]);
            }
        }
    }
}
