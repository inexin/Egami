using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Formats.Av1;

/// <summary>
/// The constrained directional enhancement filter, after libaom's cdef.c and cdef_block.c (BSD 2-clause, see
/// THIRD-PARTY-NOTICES): each 8x8 block that codes a residual is filtered along its luma direction, every tap read from the
/// deblocked frame and samples outside the frame left out.
/// </summary>
internal static class Av1Cdef
{
    private const int VeryLarge = 0x4000;

    private static ReadOnlySpan<int> DivTable => [0, 840, 420, 280, 210, 168, 140, 120, 105];

    private static ReadOnlySpan<sbyte> Conv422 => [7, 0, 2, 4, 5, 6, 6, 6];

    private static ReadOnlySpan<sbyte> Conv440 => [1, 2, 2, 2, 3, 4, 6, 0];

    /// <summary>cdef_directions: the two taps of each direction, as (row, column) offsets.</summary>
    private static ReadOnlySpan<sbyte> Directions =>
    [
        -1, 1, -2, 2, 0, 1, -1, 2, 0, 1, 0, 2, 0, 1, 1, 2, 1, 1, 2, 2, 1, 0, 2, 1, 1, 0, 2, 0, 1, 0, 2, -1,
    ];

    /// <summary>Gets whether the frame is filtered.</summary>
    internal static bool Enabled(Av1Frame frame)
    {
        Av1FrameHeader h = frame.Header;
        return !h.CodedLossless && !h.AllowIntrabc && (h.CdefBits != 0 || h.CdefYPriStrength[0] != 0 || h.CdefYSecStrength[0] != 0
            || h.CdefUvPriStrength[0] != 0 || h.CdefUvSecStrength[0] != 0);
    }

    /// <summary>
    /// Filters rows <paramref name="fbrStart"/> to <paramref name="fbrEnd"/> - 1 of 64x64 units in place, reading
    /// <paramref name="deblocked"/>, a copy of the deblocked planes whose rows the units' taps reach are final.
    /// </summary>
    internal static void FilterRows<T>(Av1Frame frame, Memory<T>[] deblocked, int fbrStart, int fbrEnd)
        where T : unmanaged => Filter(frame, deblocked, fbrStart, fbrEnd);

    /// <summary>Filters the frame's planes in place.</summary>
    internal static void Apply<T>(Av1Frame frame)
        where T : unmanaged
    {
        Av1FrameHeader h = frame.Header;
        if (!Enabled(frame))
        {
            return;
        }

        int planes = h.NumPlanes;
        // The deblocked frame, in buffers of the memory source: a frame's planes are large, and fresh memory costs more than
        // the copy.
        Memory<T>[] source = new Memory<T>[planes];
        IDisposable?[] buffers = new IDisposable?[planes];
        try
        {
            for (int plane = 0; plane < planes; plane++)
            {
                T[] deblocked = frame.Plane<T>(plane);
                Av1Buffer<T> buffer = new(frame.MemorySource, deblocked.Length);
                buffers[plane] = buffer;
                source[plane] = buffer.Memory;
                deblocked.AsSpan().CopyTo(source[plane].Span);
            }

            Filter(frame, source, 0, (frame.MiRows + 15) >> 4);
        }
        finally
        {
            foreach (IDisposable? buffer in buffers)
            {
                buffer?.Dispose();
            }
        }
    }

    private static void Filter<T>(Av1Frame frame, Memory<T>[] source, int fbrStart, int fbrEnd)
        where T : unmanaged
    {
        Av1FrameHeader h = frame.Header;
        int planes = h.NumPlanes;
        int coeffShift = frame.Sequence.BitDepth - 8;
        int ssx = frame.Sequence.SubsamplingX, ssy = frame.Sequence.SubsamplingY;
        int rows64 = (frame.MiRows + 15) >> 4, cols64 = (frame.MiCols + 15) >> 4;
        // Every tap reads the deblocked copy, so the rows of 64x64 units filter on their own.
        frame.For(Math.Min(fbrEnd, rows64) - fbrStart, i =>
        {
            int fbr = fbrStart + i;
            Span<int> dirs = stackalloc int[64];
            Span<int> vars = stackalloc int[64];
            Span<byte> list = stackalloc byte[64];
            for (int fbc = 0; fbc < cols64; fbc++)
            {
                int index = frame.CdefIndex[(fbr * frame.CdefStride) + fbc];
                if (index < 0)
                {
                    continue;
                }

                int yPri = h.CdefYPriStrength[index], ySec = h.CdefYSecStrength[index];
                int uvPri = h.CdefUvPriStrength[index], uvSec = h.CdefUvSecStrength[index];
                if (yPri == 0 && ySec == 0 && (planes == 1 || (uvPri == 0 && uvSec == 0)))
                {
                    continue;
                }

                // av1_cdef_compute_sb_list: the 8x8 blocks with a residual somewhere in them.
                int maxr = Math.Min(frame.MiRows - (fbr * 16), 16), maxc = Math.Min(frame.MiCols - (fbc * 16), 16);
                int count = 0;
                for (int r = 0; r < maxr; r += 2)
                {
                    for (int c = 0; c < maxc; c += 2)
                    {
                        if (!AllSkip(frame, (fbr * 16) + r, (fbc * 16) + c))
                        {
                            list[count++] = (byte)(((r >> 1) << 3) | (c >> 1));
                        }
                    }
                }

                if (count == 0)
                {
                    continue;
                }

                for (int plane = 0; plane < planes; plane++)
                {
                    int pri = plane == 0 ? yPri : uvPri, sec = plane == 0 ? ySec : uvSec;
                    if (plane > 0 && pri == 0 && sec == 0)
                    {
                        continue;
                    }

                    int xdec = plane > 0 ? ssx : 0, ydec = plane > 0 ? ssy : 0;
                    FilterUnit<T>(frame, source[plane].Span, plane, fbr, fbc, list[..count], dirs, vars, pri, sec, xdec, ydec, coeffShift, ssx, ssy);
                }
            }
        });
    }

    private static bool AllSkip(Av1Frame frame, int miRow, int miCol)
    {
        for (int r = 0; r < 2; r++)
        {
            for (int c = 0; c < 2; c++)
            {
                if (!frame.Grid[((miRow + r) * frame.MiCols) + miCol + c]!.Skip)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void FilterUnit<T>(Av1Frame frame, ReadOnlySpan<T> src, int plane, int fbr, int fbc, ReadOnlySpan<byte> list, Span<int> dirs, Span<int> vars,
        int level, int secStrength, int xdec, int ydec, int coeffShift, int ssx, int ssy)
        where T : unmanaged
    {
        T[] dst = frame.Plane<T>(plane);
        int stride = frame.Strides[plane];
        int width = (frame.MiCols * 4) >> xdec, height = (frame.MiRows * 4) >> ydec;
        int priStrength = level << coeffShift;
        secStrength <<= coeffShift;
        int damping = frame.Header.CdefDamping + coeffShift - (plane > 0 ? 1 : 0);
        int bw = 8 >> xdec, bh = 8 >> ydec;
        int unitX = (fbc * 64) >> xdec, unitY = (fbr * 64) >> ydec;
        if (plane == 0)
        {
            foreach (byte entry in list)
            {
                int by = entry >> 3, bx = entry & 7;
                dirs[entry] = FindDirection(src, ((unitY + (by * 8)) * stride) + unitX + (bx * 8), stride, coeffShift, out vars[entry]);
            }
        }
        else if (plane == 1 && xdec != ydec)
        {
            foreach (byte entry in list)
            {
                dirs[entry] = (xdec != 0 ? Conv422 : Conv440)[dirs[entry]];
            }
        }

        foreach (byte entry in list)
        {
            int by = entry >> 3, bx = entry & 7;
            int t = plane > 0 ? priStrength : AdjustStrength(priStrength, vars[entry]);
            int dir = priStrength != 0 ? dirs[entry] : 0;
            FilterBlock(src, dst, stride, unitX + (bx * bw), unitY + (by * bh), bw, bh, width, height, t, secStrength, dir, damping, coeffShift);
        }
    }

    private static int AdjustStrength(int strength, int variance)
    {
        int i = variance >> 6 != 0 ? Math.Min(31 - int.LeadingZeroCount(variance >> 6), 12) : 0;
        return variance != 0 ? ((strength * (4 + i)) + 8) >> 4 : 0;
    }

    // The weight of each position's square, DivTable[n] for a partial sum of n samples: positions 0-3, 4-7, 8-11 and 12-15 of
    // the diagonal directions (0, 4) and of the steep ones (1, 3, 5, 7); lanes past the last position are 0.
    private static readonly Vector128<int> Diagonal0 = Vector128.Create(840, 420, 280, 210), Diagonal1 = Vector128.Create(168, 140, 120, 105);
    private static readonly Vector128<int> Diagonal2 = Vector128.Create(120, 140, 168, 210), Diagonal3 = Vector128.Create(280, 420, 840, 0);
    private static readonly Vector128<int> Steep0 = Vector128.Create(420, 210, 140, 105), Steep1 = Vector128.Create(105);
    private static readonly Vector128<int> Steep2 = Vector128.Create(140, 210, 420, 0);

    /// <summary>cdef_find_dir: the direction of an 8x8 luma block, and how much more variance it has across than along.</summary>
    internal static int FindDirection<T>(ReadOnlySpan<T> img, int at, int stride, int coeffShift, out int variance)
        where T : unmanaged
    {
        if (Ssse3.IsSupported && Sse41.IsSupported)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)(at + (7 * stride) + 8), (uint)img.Length, nameof(at));
            return FindDirectionVector(ref Unsafe.Add(ref MemoryMarshal.GetReference(img), at), stride, coeffShift, out variance);
        }

        return FindDirectionScalar(img, at, stride, coeffShift, out variance);
    }

    /// <summary>
    /// <see cref="FindDirection"/> with each row of the block in a vector of eight 16-bit lanes. A direction's partial sums are
    /// rows (or a row's column pairs, or pairs of rows) moved along by their offset into a low and a high vector of positions 0-7
    /// and 8-15, and its cost is the squares weighted by position: the same integers as the scalar form, in the same wrapping
    /// 32-bit arithmetic.
    /// </summary>
    private static int FindDirectionVector<T>(ref T origin, int stride, int coeffShift, out int variance)
        where T : unmanaged
    {
        Vector128<short> r0 = Row(ref origin, 0, stride, coeffShift), r1 = Row(ref origin, 1, stride, coeffShift);
        Vector128<short> r2 = Row(ref origin, 2, stride, coeffShift), r3 = Row(ref origin, 3, stride, coeffShift);
        Vector128<short> r4 = Row(ref origin, 4, stride, coeffShift), r5 = Row(ref origin, 5, stride, coeffShift);
        Vector128<short> r6 = Row(ref origin, 6, stride, coeffShift), r7 = Row(ref origin, 7, stride, coeffShift);
        Span<int> cost = stackalloc int[8];

        // Direction 2: the sum of each row; 6: of each column.
        Vector128<short> rows = Ssse3.HorizontalAdd(Ssse3.HorizontalAdd(Ssse3.HorizontalAdd(r0, r1), Ssse3.HorizontalAdd(r2, r3)),
            Ssse3.HorizontalAdd(Ssse3.HorizontalAdd(r4, r5), Ssse3.HorizontalAdd(r6, r7)));
        cost[2] = SumOfSquares(rows) * DivTable[8];
        cost[6] = SumOfSquares(r0 + r1 + r2 + r3 + r4 + r5 + r6 + r7) * DivTable[8];

        // Direction 0: row i at offset i; 4: each row reversed, at offset i.
        (Vector128<short> lo, Vector128<short> hi) = Diagonal(r0, r1, r2, r3, r4, r5, r6, r7);
        cost[0] = Weighted(lo, hi, steep: false);
        Vector128<byte> reverse = Vector128.Create((byte)14, 15, 12, 13, 10, 11, 8, 9, 6, 7, 4, 5, 2, 3, 0, 1);
        (lo, hi) = Diagonal(Shuffle(r0, reverse), Shuffle(r1, reverse), Shuffle(r2, reverse), Shuffle(r3, reverse), Shuffle(r4, reverse),
            Shuffle(r5, reverse), Shuffle(r6, reverse), Shuffle(r7, reverse));
        cost[4] = Weighted(lo, hi, steep: false);

        // Direction 1: row i's column pairs at offset i; 3: the pairs reversed. 7: pairs of rows at offset i / 2; 5: at 3 - i / 2.
        Vector128<short> zero = Vector128<short>.Zero;
        Vector128<short> p0 = Ssse3.HorizontalAdd(r0, zero), p1 = Ssse3.HorizontalAdd(r1, zero), p2 = Ssse3.HorizontalAdd(r2, zero);
        Vector128<short> p3 = Ssse3.HorizontalAdd(r3, zero), p4 = Ssse3.HorizontalAdd(r4, zero), p5 = Ssse3.HorizontalAdd(r5, zero);
        Vector128<short> p6 = Ssse3.HorizontalAdd(r6, zero), p7 = Ssse3.HorizontalAdd(r7, zero);
        (lo, hi) = Diagonal(p0, p1, p2, p3, p4, p5, p6, p7);
        cost[1] = Weighted(lo, hi, steep: true);
        Vector128<byte> reversePairs = Vector128.Create((byte)6, 7, 4, 5, 2, 3, 0, 1, 8, 9, 10, 11, 12, 13, 14, 15);
        (lo, hi) = Diagonal(Shuffle(p0, reversePairs), Shuffle(p1, reversePairs), Shuffle(p2, reversePairs), Shuffle(p3, reversePairs),
            Shuffle(p4, reversePairs), Shuffle(p5, reversePairs), Shuffle(p6, reversePairs), Shuffle(p7, reversePairs));
        cost[3] = Weighted(lo, hi, steep: true);
        Vector128<short> q0 = r0 + r1, q1 = r2 + r3, q2 = r4 + r5, q3 = r6 + r7;
        lo = q0 + Up(q1, 2) + Up(q2, 4) + Up(q3, 6);
        hi = Down(q1, 14) + Down(q2, 12) + Down(q3, 10);
        cost[7] = Weighted(lo, hi, steep: true);
        lo = Up(q0, 6) + Up(q1, 4) + Up(q2, 2) + q3;
        hi = Down(q0, 10) + Down(q1, 12) + Down(q2, 14);
        cost[5] = Weighted(lo, hi, steep: true);

        int bestCost = 0, bestDir = 0;
        for (int i = 0; i < 8; i++)
        {
            if (cost[i] > bestCost)
            {
                bestCost = cost[i];
                bestDir = i;
            }
        }

        variance = (bestCost - cost[(bestDir + 4) & 7]) >> 10;
        return bestDir;
    }

    /// <summary>Row <paramref name="i"/> of the block as (sample >> coeffShift) - 128 in 16-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Row<T>(ref T origin, int i, int stride, int coeffShift)
        where T : unmanaged
    {
        ref T row = ref Unsafe.Add(ref origin, i * stride);
        Vector128<short> samples = Av1Samples.IsByte<T>()
            ? Sse41.ConvertToVector128Int16(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<T, byte>(ref row))).AsByte())
            : Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref Unsafe.As<T, ushort>(ref row)), coeffShift).AsInt16();
        return samples - Vector128.Create((short)128);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Shuffle(Vector128<short> v, Vector128<byte> order) => Ssse3.Shuffle(v.AsByte(), order).AsInt16();

    /// <summary>Lanes at offsets 0 to 7: positions 0-7 in the first vector, 8-15 in the second.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<short> Low, Vector128<short> High) Diagonal(Vector128<short> a0, Vector128<short> a1, Vector128<short> a2,
        Vector128<short> a3, Vector128<short> a4, Vector128<short> a5, Vector128<short> a6, Vector128<short> a7)
    {
        Vector128<short> lo = a0 + Up(a1, 2) + Up(a2, 4) + Up(a3, 6) + Up(a4, 8) + Up(a5, 10) + Up(a6, 12) + Up(a7, 14);
        Vector128<short> hi = Down(a1, 14) + Down(a2, 12) + Down(a3, 10) + Down(a4, 8) + Down(a5, 6) + Down(a6, 4) + Down(a7, 2);
        return (lo, hi);
    }

    /// <summary>Moves lanes up by <paramref name="bytes"/> / 2, zeros coming in.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Up(Vector128<short> v, [ConstantExpected] byte bytes) => Sse2.ShiftLeftLogical128BitLane(v, bytes);

    /// <summary>Moves lanes down by <paramref name="bytes"/> / 2, zeros coming in.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Down(Vector128<short> v, [ConstantExpected] byte bytes) => Sse2.ShiftRightLogical128BitLane(v, bytes);

    /// <summary>The sum of the squares of eight lanes, in wrapping 32-bit arithmetic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SumOfSquares(Vector128<short> v) => Vector128.Sum(Sse2.MultiplyAddAdjacent(v, v));

    /// <summary>The sum of each position's square times its weight, in wrapping 32-bit arithmetic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Weighted(Vector128<short> lo, Vector128<short> hi, bool steep)
    {
        Vector128<int> l0 = Sse41.ConvertToVector128Int32(lo), l1 = Sse41.ConvertToVector128Int32(Sse2.ShiftRightLogical128BitLane(lo, 8));
        Vector128<int> h0 = Sse41.ConvertToVector128Int32(hi), h1 = Sse41.ConvertToVector128Int32(Sse2.ShiftRightLogical128BitLane(hi, 8));
        Vector128<int> sum = steep
            ? (l0 * l0 * Steep0) + (l1 * l1 * Steep1) + (h0 * h0 * Steep2)
            : (l0 * l0 * Diagonal0) + (l1 * l1 * Diagonal1) + (h0 * h0 * Diagonal2) + (h1 * h1 * Diagonal3);
        return Vector128.Sum(sum);
    }

    /// <summary><see cref="FindDirection"/> one sample at a time, where SSSE3 or SSE4.1 is missing.</summary>
    internal static int FindDirectionScalar<T>(ReadOnlySpan<T> img, int at, int stride, int coeffShift, out int variance)
        where T : unmanaged
    {
        Span<int> cost = stackalloc int[8];
        Span<int> partial = stackalloc int[8 * 15];
        for (int i = 0; i < 8; i++)
        {
            for (int j = 0; j < 8; j++)
            {
                int x = (Av1Samples.Get(img[at + (i * stride) + j]) >> coeffShift) - 128;
                partial[(0 * 15) + i + j] += x;
                partial[(1 * 15) + i + (j / 2)] += x;
                partial[(2 * 15) + i] += x;
                partial[(3 * 15) + 3 + i - (j / 2)] += x;
                partial[(4 * 15) + 7 + i - j] += x;
                partial[(5 * 15) + 3 - (i / 2) + j] += x;
                partial[(6 * 15) + j] += x;
                partial[(7 * 15) + (i / 2) + j] += x;
            }
        }

        for (int i = 0; i < 8; i++)
        {
            cost[2] += partial[(2 * 15) + i] * partial[(2 * 15) + i];
            cost[6] += partial[(6 * 15) + i] * partial[(6 * 15) + i];
        }

        cost[2] *= DivTable[8];
        cost[6] *= DivTable[8];
        for (int i = 0; i < 7; i++)
        {
            cost[0] += ((partial[i] * partial[i]) + (partial[14 - i] * partial[14 - i])) * DivTable[i + 1];
            cost[4] += ((partial[(4 * 15) + i] * partial[(4 * 15) + i]) + (partial[(4 * 15) + 14 - i] * partial[(4 * 15) + 14 - i])) * DivTable[i + 1];
        }

        cost[0] += partial[7] * partial[7] * DivTable[8];
        cost[4] += partial[(4 * 15) + 7] * partial[(4 * 15) + 7] * DivTable[8];
        for (int i = 1; i < 8; i += 2)
        {
            for (int j = 0; j < 5; j++)
            {
                cost[i] += partial[(i * 15) + 3 + j] * partial[(i * 15) + 3 + j];
            }

            cost[i] *= DivTable[8];
            for (int j = 0; j < 3; j++)
            {
                cost[i] += ((partial[(i * 15) + j] * partial[(i * 15) + j]) + (partial[(i * 15) + 10 - j] * partial[(i * 15) + 10 - j])) * DivTable[(2 * j) + 2];
            }
        }

        int bestCost = 0, bestDir = 0;
        for (int i = 0; i < 8; i++)
        {
            if (cost[i] > bestCost)
            {
                bestCost = cost[i];
                bestDir = i;
            }
        }

        variance = (bestCost - cost[(bestDir + 4) & 7]) >> 10;
        return bestDir;
    }

    /// <summary>constrain() with the threshold's shift worked out once a block: the difference pulled toward 0 as it grows.</summary>
    private static int Constrain(int diff, int threshold, int shift)
    {
        int abs = Math.Abs(diff);
        int magnitude = Math.Min(Math.Max(threshold - (abs >> shift), 0), abs);
        return diff < 0 ? -magnitude : magnitude;
    }

    private static int DampingShift(int threshold, int damping) => threshold == 0 ? 0 : Math.Max(0, damping - (31 - int.LeadingZeroCount(threshold)));

    private static void FilterBlock<T>(ReadOnlySpan<T> src, T[] dst, int stride, int x0, int y0, int bw, int bh, int width, int height, int priStrength,
        int secStrength, int dir, int damping, int coeffShift)
        where T : unmanaged
    {
        bool primary = priStrength != 0, secondary = secStrength != 0;
        bool clipping = primary && secondary;
        int priTap0 = ((priStrength >> coeffShift) & 1) == 0 ? 4 : 3, priTap1 = ((priStrength >> coeffShift) & 1) == 0 ? 2 : 3;
        int priShift = DampingShift(priStrength, damping), secShift = DampingShift(secStrength, damping);
        ReadOnlySpan<sbyte> d = Directions;
        int dirP = dir * 4, dirS1 = ((dir + 2) & 7) * 4, dirS2 = ((dir + 6) & 7) * 4;
        bool inside = x0 >= 2 && y0 >= 2 && x0 + bw + 2 <= width && y0 + bh + 2 <= height;
        if (Vector128.IsHardwareAccelerated && (bw == 8 || (bw == 4 && (bh & 1) == 0)))
        {
            Strengths strengths = new(priStrength, secStrength, priTap0, priTap1, priShift, secShift);
            ref T output = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(dst), (y0 * stride) + x0);
            if (inside)
            {
                FilterVector(ref Unsafe.Add(ref MemoryMarshal.GetReference(src), (y0 * stride) + x0), stride, ref output, stride, bw, bh,
                    TapsOf(d, dirP, dirS1, dirS2, stride), strengths, border: false);
                return;
            }

            // At the frame's border: the block and two samples around it, those outside the frame unavailable (VeryLarge), as
            // the taps below read them.
            const int Padded = 16;
            Span<ushort> block = stackalloc ushort[Padded * 12];
            for (int i = -2; i < bh + 2; i++)
            {
                for (int j = -2; j < bw + 2; j++)
                {
                    block[((i + 2) * Padded) + j + 2] = (ushort)Fetch(src, stride, width, height, y0 + i, x0 + j);
                }
            }

            FilterVector(ref block[(2 * Padded) + 2], Padded, ref output, stride, bw, bh, TapsOf(d, dirP, dirS1, dirS2, Padded), strengths, border: true);
            return;
        }

        if (inside)
        {
            // Every tap is inside the frame: offsets instead of coordinates, and no unavailable samples to leave out.
            int p0 = (d[dirP] * stride) + d[dirP + 1], p1 = (d[dirP + 2] * stride) + d[dirP + 3];
            int a0 = (d[dirS1] * stride) + d[dirS1 + 1], a1 = (d[dirS1 + 2] * stride) + d[dirS1 + 3];
            int b0 = (d[dirS2] * stride) + d[dirS2 + 1], b1 = (d[dirS2 + 2] * stride) + d[dirS2 + 3];

            for (int i = 0; i < bh; i++)
            {
                int row = ((y0 + i) * stride) + x0;
                for (int j = 0; j < bw; j++)
                {
                    int at = row + j;
                    int value = Av1Samples.Get(src[at]);
                    int sum = 0, max = value, min = value;
                    if (primary)
                    {
                        int q0 = Av1Samples.Get(src[at + p0]), q1 = Av1Samples.Get(src[at - p0]), q2 = Av1Samples.Get(src[at + p1]), q3 = Av1Samples.Get(src[at - p1]);
                        sum += priTap0 * (Constrain(q0 - value, priStrength, priShift) + Constrain(q1 - value, priStrength, priShift));
                        sum += priTap1 * (Constrain(q2 - value, priStrength, priShift) + Constrain(q3 - value, priStrength, priShift));
                        if (clipping)
                        {
                            max = Math.Max(Math.Max(q0, q1), Math.Max(Math.Max(q2, q3), max));
                            min = Math.Min(Math.Min(q0, q1), Math.Min(Math.Min(q2, q3), min));
                        }
                    }

                    if (secondary)
                    {
                        int s0 = Av1Samples.Get(src[at + a0]), s1 = Av1Samples.Get(src[at - a0]), s2 = Av1Samples.Get(src[at + b0]), s3 = Av1Samples.Get(src[at - b0]);
                        int s4 = Av1Samples.Get(src[at + a1]), s5 = Av1Samples.Get(src[at - a1]), s6 = Av1Samples.Get(src[at + b1]), s7 = Av1Samples.Get(src[at - b1]);
                        sum += 2 * (Constrain(s0 - value, secStrength, secShift) + Constrain(s1 - value, secStrength, secShift)
                            + Constrain(s2 - value, secStrength, secShift) + Constrain(s3 - value, secStrength, secShift));
                        sum += Constrain(s4 - value, secStrength, secShift) + Constrain(s5 - value, secStrength, secShift)
                            + Constrain(s6 - value, secStrength, secShift) + Constrain(s7 - value, secStrength, secShift);
                        if (clipping)
                        {
                            max = Math.Max(Math.Max(Math.Max(s0, s1), Math.Max(s2, s3)), Math.Max(Math.Max(Math.Max(s4, s5), Math.Max(s6, s7)), max));
                            min = Math.Min(Math.Min(Math.Min(s0, s1), Math.Min(s2, s3)), Math.Min(Math.Min(Math.Min(s4, s5), Math.Min(s6, s7)), min));
                        }
                    }

                    int result = value + ((8 + sum - (sum < 0 ? 1 : 0)) >> 4);
                    dst[at] = Av1Samples.From<T>(clipping ? Math.Clamp(result, min, max) : result);
                }
            }

            return;
        }

        for (int i = 0; i < bh; i++)
        {
            int y = y0 + i;
            for (int j = 0; j < bw; j++)
            {
                int x = x0 + j;
                int value = Av1Samples.Get(src[(y * stride) + x]);
                int sum = 0, max = value, min = value;
                for (int k = 0; k < 2; k++)
                {
                    int tapPri = k == 0 ? priTap0 : priTap1, tapSec = k == 0 ? 2 : 1;
                    if (primary)
                    {
                        int p0 = Fetch(src, stride, width, height, y + d[dirP + (2 * k)], x + d[dirP + (2 * k) + 1]);
                        int p1 = Fetch(src, stride, width, height, y - d[dirP + (2 * k)], x - d[dirP + (2 * k) + 1]);
                        sum += tapPri * Constrain(p0 - value, priStrength, priShift);
                        sum += tapPri * Constrain(p1 - value, priStrength, priShift);
                        if (clipping)
                        {
                            max = MaxAvailable(p0, MaxAvailable(p1, max));
                            min = Math.Min(p0, Math.Min(p1, min));
                        }
                    }

                    if (secondary)
                    {
                        int s0 = Fetch(src, stride, width, height, y + d[dirS1 + (2 * k)], x + d[dirS1 + (2 * k) + 1]);
                        int s1 = Fetch(src, stride, width, height, y - d[dirS1 + (2 * k)], x - d[dirS1 + (2 * k) + 1]);
                        int s2 = Fetch(src, stride, width, height, y + d[dirS2 + (2 * k)], x + d[dirS2 + (2 * k) + 1]);
                        int s3 = Fetch(src, stride, width, height, y - d[dirS2 + (2 * k)], x - d[dirS2 + (2 * k) + 1]);
                        if (clipping)
                        {
                            max = MaxAvailable(s0, MaxAvailable(s1, MaxAvailable(s2, MaxAvailable(s3, max))));
                            min = Math.Min(Math.Min(s0, s1), Math.Min(Math.Min(s2, s3), min));
                        }

                        sum += tapSec * Constrain(s0 - value, secStrength, secShift);
                        sum += tapSec * Constrain(s1 - value, secStrength, secShift);
                        sum += tapSec * Constrain(s2 - value, secStrength, secShift);
                        sum += tapSec * Constrain(s3 - value, secStrength, secShift);
                    }
                }

                int result = value + ((8 + sum - (sum < 0 ? 1 : 0)) >> 4);
                if (clipping)
                {
                    result = Math.Clamp(result, min, max);
                }

                dst[(y * stride) + x] = Av1Samples.From<T>(result);
            }
        }

        static int MaxAvailable(int sample, int max) => sample != VeryLarge && sample > max ? sample : max;
    }

    /// <summary>The offsets of a block's taps: primary p0 and p1, secondary a0, a1, b0 and b1.</summary>
    private readonly record struct Taps(int P0, int P1, int A0, int A1, int B0, int B1);

    /// <summary>A block's strengths, taps and damping shifts.</summary>
    private readonly record struct Strengths(int Primary, int Secondary, int Tap0, int Tap1, int PrimaryShift, int SecondaryShift);

    private static Taps TapsOf(ReadOnlySpan<sbyte> d, int dirP, int dirS1, int dirS2, int stride) => new(
        (d[dirP] * stride) + d[dirP + 1], (d[dirP + 2] * stride) + d[dirP + 3],
        (d[dirS1] * stride) + d[dirS1 + 1], (d[dirS1 + 2] * stride) + d[dirS1 + 3],
        (d[dirS2] * stride) + d[dirS2 + 1], (d[dirS2 + 2] * stride) + d[dirS2 + 3]);

    /// <summary>
    /// Filters a block eight samples at a time: a row of an 8-wide block, or two rows of a 4-wide one. Samples are at most 12
    /// bits and unavailable ones 0x4000, so every difference, constrained tap and sum fits 16 bits and the result is the scalar
    /// one. On the <paramref name="border"/>, unavailable samples are left out of the clipping maximum, as the scalar filter does.
    /// </summary>
    private static void FilterVector<TSource, T>(ref TSource s, int sourceStride, ref T o, int stride, int bw, int bh, Taps t, Strengths k, bool border)
        where TSource : unmanaged
        where T : unmanaged
    {
        bool primary = k.Primary != 0, secondary = k.Secondary != 0, clipping = primary && secondary;
        Vector128<short> pri = Vector128.Create((short)k.Primary), sec = Vector128.Create((short)k.Secondary);
        Vector128<short> tap0 = Vector128.Create((short)k.Tap0), tap1 = Vector128.Create((short)k.Tap1);
        Vector128<short> large = Vector128.Create((short)VeryLarge);
        int priShift = k.PrimaryShift, secShift = k.SecondaryShift;
        int step = bw == 8 ? 1 : 2;
        for (int i = 0; i < bh; i += step)
        {
            int at = i * sourceStride;
            int next = bw == 8 ? -1 : at + sourceStride;
            Vector128<short> value = Load(ref s, at, next, 0);
            Vector128<short> sum = Vector128<short>.Zero, max = value, min = value;
            if (primary)
            {
                Vector128<short> q0 = Load(ref s, at, next, t.P0), q1 = Load(ref s, at, next, -t.P0);
                Vector128<short> q2 = Load(ref s, at, next, t.P1), q3 = Load(ref s, at, next, -t.P1);
                sum += tap0 * (Constrain(q0 - value, pri, priShift) + Constrain(q1 - value, pri, priShift));
                sum += tap1 * (Constrain(q2 - value, pri, priShift) + Constrain(q3 - value, pri, priShift));
                if (clipping)
                {
                    max = Vector128.Max(Vector128.Max(Vector128.Max(Available(q0), Available(q1)), Vector128.Max(Available(q2), Available(q3))), max);
                    min = Vector128.Min(Vector128.Min(Vector128.Min(q0, q1), Vector128.Min(q2, q3)), min);
                }
            }

            if (secondary)
            {
                Vector128<short> s0 = Load(ref s, at, next, t.A0), s1 = Load(ref s, at, next, -t.A0);
                Vector128<short> s2 = Load(ref s, at, next, t.B0), s3 = Load(ref s, at, next, -t.B0);
                Vector128<short> s4 = Load(ref s, at, next, t.A1), s5 = Load(ref s, at, next, -t.A1);
                Vector128<short> s6 = Load(ref s, at, next, t.B1), s7 = Load(ref s, at, next, -t.B1);
                Vector128<short> near = Constrain(s0 - value, sec, secShift) + Constrain(s1 - value, sec, secShift)
                    + Constrain(s2 - value, sec, secShift) + Constrain(s3 - value, sec, secShift);
                sum += near + near;
                sum += Constrain(s4 - value, sec, secShift) + Constrain(s5 - value, sec, secShift)
                    + Constrain(s6 - value, sec, secShift) + Constrain(s7 - value, sec, secShift);
                if (clipping)
                {
                    max = Vector128.Max(Vector128.Max(Vector128.Max(Vector128.Max(Available(s0), Available(s1)), Vector128.Max(Available(s2), Available(s3))),
                        Vector128.Max(Vector128.Max(Available(s4), Available(s5)), Vector128.Max(Available(s6), Available(s7)))), max);
                    min = Vector128.Min(Vector128.Min(Vector128.Min(Vector128.Min(s0, s1), Vector128.Min(s2, s3)),
                        Vector128.Min(Vector128.Min(s4, s5), Vector128.Min(s6, s7))), min);
                }
            }

            // value + ((8 + sum - (sum < 0)) >> 4): the comparison's all-ones lanes are -1.
            Vector128<short> result = value + Vector128.ShiftRightArithmetic(Vector128.Create((short)8) + sum + Vector128.LessThan(sum, Vector128<short>.Zero), 4);
            if (clipping)
            {
                result = Vector128.Min(Vector128.Max(result, min), max);
            }

            Vector128<ushort> samples = result.AsUInt16();
            int to = i * stride;
            if (Av1Samples.IsByte<T>())
            {
                Vector128<uint> bytes = Vector128.Narrow(samples, samples).AsUInt32();
                if (bw == 8)
                {
                    Unsafe.WriteUnaligned(ref Unsafe.As<T, byte>(ref Unsafe.Add(ref o, to)), bytes.AsUInt64().ToScalar());
                }
                else
                {
                    Unsafe.WriteUnaligned(ref Unsafe.As<T, byte>(ref Unsafe.Add(ref o, to)), bytes.ToScalar());
                    Unsafe.WriteUnaligned(ref Unsafe.As<T, byte>(ref Unsafe.Add(ref o, to + stride)), bytes.GetElement(1));
                }
            }
            else if (bw == 8)
            {
                samples.StoreUnsafe(ref Unsafe.As<T, ushort>(ref o), (nuint)to);
            }
            else
            {
                Unsafe.WriteUnaligned(ref Unsafe.As<T, byte>(ref Unsafe.Add(ref o, to)), samples.GetLower());
                Unsafe.WriteUnaligned(ref Unsafe.As<T, byte>(ref Unsafe.Add(ref o, to + stride)), samples.GetUpper());
            }
        }

        // An unavailable sample counts as 0 towards the maximum, which never exceeds the block's own sample.
        Vector128<short> Available(Vector128<short> sample) => border ? Vector128.AndNot(sample, Vector128.Equals(sample, large)) : sample;

        // Eight samples at an offset from a row, or four from each of two rows.
        static Vector128<short> Load(ref TSource s, int at, int next, int offset)
        {
            if (Av1Samples.IsByte<TSource>())
            {
                ref byte b = ref Unsafe.As<TSource, byte>(ref s);
                ulong bytes = next < 0
                    ? Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref b, at + offset))
                    : Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref b, at + offset)) | ((ulong)Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref b, next + offset)) << 32);
                return Vector128.WidenLower(Vector128.CreateScalarUnsafe(bytes).AsByte()).AsInt16();
            }

            ref ushort w = ref Unsafe.As<TSource, ushort>(ref s);
            return next < 0
                ? Vector128.LoadUnsafe(ref Unsafe.Add(ref w, at + offset)).AsInt16()
                : Vector128.Create(Unsafe.ReadUnaligned<Vector64<ushort>>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref w, at + offset))),
                    Unsafe.ReadUnaligned<Vector64<ushort>>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref w, next + offset)))).AsInt16();
        }

        static Vector128<short> Constrain(Vector128<short> diff, Vector128<short> threshold, int shift)
        {
            Vector128<short> abs = Vector128.Abs(diff);
            Vector128<short> magnitude = Vector128.Min(Vector128.Max(threshold - Vector128.ShiftRightArithmetic(abs, shift), Vector128<short>.Zero), abs);
            return Vector128.ConditionalSelect(Vector128.LessThan(diff, Vector128<short>.Zero), -magnitude, magnitude);
        }
    }

    private static int Fetch<T>(ReadOnlySpan<T> src, int stride, int width, int height, int y, int x)
        where T : unmanaged =>
        (uint)x < (uint)width && (uint)y < (uint)height ? Av1Samples.Get(src[(y * stride) + x]) : VeryLarge;
}
