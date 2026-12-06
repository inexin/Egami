using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The float plane's sweeps with AVX2 and FMA, as <see cref="BlockBoxes"/> runs them: DropShadow's alpha plane. Across, bands of
/// sixteen rows are two groups of eight lanes, eight columns transposed at a time; down, each row's sixteen columns load as two
/// vectors, with no transposing.
/// </summary>
internal static partial class ByteBlur
{
    /// <summary>The rows of a band across: two groups of eight lanes.</summary>
    private const int BlockBand = 16;

    /// <summary>The columns of a group down: eight groups of eight lanes.</summary>
    private const int BlockColumns = 64;

    /// <summary>Gets whether <see cref="RunPlaneBlocks"/> runs: AVX2 and FMA, and a plane whose rows are stored together.</summary>
    private static bool PlaneBlocks(PixelPlane<GrayF32> plane)
    {
        return Fast && Fma.IsSupported && !new Rows<GrayF32>(plane).Band(0, plane.Height).IsEmpty;
    }

    /// <summary>
    /// Fills the plane from <paramref name="filler"/> and blurs it with <paramref name="x"/> across and <paramref name="y"/> down,
    /// the first sweep reading each band as the filler makes it; returns <see langword="false"/>, having done nothing, where the
    /// sweeps don't run.
    /// </summary>
    internal static bool TryRun(PixelPlane<GrayF32> plane, BandFiller filler, BoxCascade x, BoxCascade y, int maxParallelism, CancellationToken cancellationToken)
    {
        if (!PlaneBlocks(plane))
        {
            return false;
        }

        RunPlaneBlocks(plane, filler, x, y, maxParallelism, cancellationToken);
        return true;
    }

    /// <summary>Blurs the plane in place, or as <paramref name="filler"/> fills it, with <paramref name="x"/> across and <paramref name="y"/> down.</summary>
    private static void RunPlaneBlocks(PixelPlane<GrayF32> plane, BandFiller? filler, BoxCascade x, BoxCascade y, int maxParallelism, CancellationToken cancellationToken)
    {
        int width = plane.Width, height = plane.Height;
        int bands = (height + BlockBand - 1) / BlockBand;

        // Whether each band had a value other than 0: down, the rows above the first such band and well below the last stay 0.
        bool[] marks = ArrayPool<bool>.Shared.Rent(bands);
        try
        {
            Chunks.Run(bands, (long)width * height * 4, maxParallelism, (start, end) =>
            {
                Span<float> image = MemoryMarshal.Cast<byte, float>(new Rows<GrayF32>(plane).Band(0, height));
                using BlockBoxes boxes = new(x, 2);
                float[] scratch = ArrayPool<float>.Shared.Rent(2 * BlockBand * width);
                try
                {
                    for (int b = start; b < end; b++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        marks[b] = AcrossBlocks(boxes, image, width, height, b * BlockBand, scratch, filler);
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(scratch);
                }
            }, cancellationToken);

            int first = marks.AsSpan(0, bands).IndexOf(true), last = marks.AsSpan(0, bands).LastIndexOf(true);
            if (first < 0)
            {
                return;
            }

            int firstRow = first * BlockBand, lastRow = Math.Min(height, (last + 1) * BlockBand) - 1;
            int groups = (width + BlockColumns - 1) / BlockColumns;
            Chunks.Run(groups, (long)width * height * 4, maxParallelism, (start, end) =>
            {
                Span<float> image = MemoryMarshal.Cast<byte, float>(new Rows<GrayF32>(plane).Band(0, height));
                using BlockBoxes boxes = new(y, BlockColumns / 8);
                for (int g = start; g < end; g++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DownBlocks(boxes, image, width, height, g * BlockColumns, firstRow, lastRow);
                }
            }, cancellationToken);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(marks);
        }
    }

    /// <summary>
    /// The sweep across the band of rows from <paramref name="y0"/>, in place or from what <paramref name="filler"/> makes: a run's outputs lag its inputs, so a column is
    /// stored only after it was loaded. Past the right end the last column repeats, kept aside before it is overwritten.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool AcrossBlocks(BlockBoxes boxes, Span<float> image, int width, int height, int y0, float[] scratch, BandFiller? filler)
    {
        int rows = Math.Min(BlockBand, height - y0), lag = boxes.Lag, size = BlockBand * width;
        Span<float> band, output;
        if (filler is not null)
        {
            band = scratch.AsSpan(0, size);
            filler.Fill(y0, BlockBand, band, width, height);
            output = rows == BlockBand ? image.Slice(y0 * width, size) : scratch.AsSpan(size, size);
        }
        else
        {
            band = rows == BlockBand ? image.Slice(y0 * width, size) : scratch.AsSpan(0, size);
            if (rows < BlockBand)
            {
                for (int j = 0; j < BlockBand; j++)
                {
                    image.Slice((y0 + Math.Min(j, rows - 1)) * width, width).CopyTo(band[(j * width)..]);
                }
            }

            output = band;
        }

        // A band of zeros stays zeros: DropShadow's plane is mostly that, around a shape.
        if (!band.ContainsAnyExcept(0f))
        {
            if (filler is not null)
            {
                image.Slice(y0 * width, rows * width).Clear();
            }

            return false;
        }

        Span<Vector256<float>> values = boxes.Scratch[..16];
        Span<Vector256<float>> last = boxes.Scratch.Slice(16, 2);
        Span<float> lanes = stackalloc float[8];
        for (int g = 0; g < 2; g++)
        {
            for (int j = 0; j < 8; j++)
            {
                lanes[j] = band[(((g * 8) + j) * width) + width - 1];
            }

            last[g] = Vector256.Create<float>(lanes);
        }

        ref float from = ref MemoryMarshal.GetReference(band);
        ref float to = ref MemoryMarshal.GetReference(output);
        Vector256<float> scale = Vector256.Create(boxes.Scale);
        int start = -((8 - (lag % 8)) % 8);
        for (int s0 = start; s0 - lag < width; s0 += 8)
        {
            for (int g = 0; g < 2; g++)
            {
                ref float rows8 = ref Unsafe.Add(ref from, g * 8 * width);
                if (s0 >= 0 && s0 + 8 <= width)
                {
                    LoadBlock(ref Unsafe.Add(ref rows8, s0), width, values.Slice(g * 8, 8));
                }
                else
                {
                    for (int i = 0; i < 8; i++)
                    {
                        int column = s0 + i;
                        if (column >= width)
                        {
                            values[(g * 8) + i] = last[g];
                            continue;
                        }

                        column = Math.Max(column, 0);
                        for (int j = 0; j < 8; j++)
                        {
                            lanes[j] = Unsafe.Add(ref rows8, (j * width) + column);
                        }

                        values[(g * 8) + i] = Vector256.Create<float>(lanes);
                    }
                }
            }

            if (s0 == start)
            {
                boxes.Start(0, values[0]);
                boxes.Start(1, values[8]);
            }

            boxes.Run(0, s0 - start, values);
            if (s0 >= lag)
            {
                int x0 = s0 - lag, count = Math.Min(8, width - x0);
                for (int g = 0; g < 2; g++)
                {
                    StoreBlock(ref Unsafe.Add(ref to, (g * 8 * width) + x0), width, count, values.Slice(g * 8, 8), scale);
                }
            }
        }

        if (rows < BlockBand)
        {
            output[..(rows * width)].CopyTo(image[(y0 * width)..]);
        }

        return true;
    }

    /// <summary>Loads eight columns of eight rows <paramref name="stride"/> floats apart as eight column vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadBlock(ref float rows, int stride, Span<Vector256<float>> values)
    {
        if (values.Length < 8)
        {
            throw new ArgumentException("Too few values.", nameof(values));
        }

        Vector256<float> m0 = Vector256.LoadUnsafe(ref rows);
        Vector256<float> m1 = Vector256.LoadUnsafe(ref rows, (nuint)stride);
        Vector256<float> m2 = Vector256.LoadUnsafe(ref rows, (nuint)(2 * stride));
        Vector256<float> m3 = Vector256.LoadUnsafe(ref rows, (nuint)(3 * stride));
        Vector256<float> m4 = Vector256.LoadUnsafe(ref rows, (nuint)(4 * stride));
        Vector256<float> m5 = Vector256.LoadUnsafe(ref rows, (nuint)(5 * stride));
        Vector256<float> m6 = Vector256.LoadUnsafe(ref rows, (nuint)(6 * stride));
        Vector256<float> m7 = Vector256.LoadUnsafe(ref rows, (nuint)(7 * stride));
        Transpose(ref m0, ref m1, ref m2, ref m3, ref m4, ref m5, ref m6, ref m7);
        ref Vector256<float> at = ref MemoryMarshal.GetReference(values);
        at = m0;
        Unsafe.Add(ref at, 1) = m1;
        Unsafe.Add(ref at, 2) = m2;
        Unsafe.Add(ref at, 3) = m3;
        Unsafe.Add(ref at, 4) = m4;
        Unsafe.Add(ref at, 5) = m5;
        Unsafe.Add(ref at, 6) = m6;
        Unsafe.Add(ref at, 7) = m7;
    }

    /// <summary>Scales eight column vectors and stores their first <paramref name="count"/> columns into eight rows <paramref name="stride"/> floats apart.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreBlock(ref float rows, int stride, int count, Span<Vector256<float>> values, Vector256<float> scale)
    {
        if (values.Length < 8)
        {
            throw new ArgumentException("Too few values.", nameof(values));
        }

        ref Vector256<float> at = ref MemoryMarshal.GetReference(values);
        Vector256<float> m0 = at * scale, m1 = Unsafe.Add(ref at, 1) * scale, m2 = Unsafe.Add(ref at, 2) * scale, m3 = Unsafe.Add(ref at, 3) * scale;
        Vector256<float> m4 = Unsafe.Add(ref at, 4) * scale, m5 = Unsafe.Add(ref at, 5) * scale, m6 = Unsafe.Add(ref at, 6) * scale, m7 = Unsafe.Add(ref at, 7) * scale;
        Transpose(ref m0, ref m1, ref m2, ref m3, ref m4, ref m5, ref m6, ref m7);
        if (count == 8)
        {
            m0.StoreUnsafe(ref rows);
            m1.StoreUnsafe(ref rows, (nuint)stride);
            m2.StoreUnsafe(ref rows, (nuint)(2 * stride));
            m3.StoreUnsafe(ref rows, (nuint)(3 * stride));
            m4.StoreUnsafe(ref rows, (nuint)(4 * stride));
            m5.StoreUnsafe(ref rows, (nuint)(5 * stride));
            m6.StoreUnsafe(ref rows, (nuint)(6 * stride));
            m7.StoreUnsafe(ref rows, (nuint)(7 * stride));
            return;
        }

        Span<Vector256<float>> made = [m0, m1, m2, m3, m4, m5, m6, m7];
        for (int j = 0; j < 8; j++)
        {
            for (int i = 0; i < count; i++)
            {
                Unsafe.Add(ref rows, (j * stride) + i) = made[j].GetElement(i);
            }
        }
    }

    /// <summary>
    /// The sweep down the columns from <paramref name="x0"/>, in place: each row's sixteen columns are two groups' vectors, eight
    /// rows at a time. Rows outside <paramref name="firstRow"/> to <paramref name="lastRow"/> are all 0, so the sweep starts where
    /// an output can first see that stretch, with a past of zeros, and stops past the last output that can. Past the bottom the
    /// last row repeats, kept aside before it is overwritten.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DownBlocks(BlockBoxes boxes, Span<float> image, int width, int height, int x0, int firstRow, int lastRow)
    {
        int lag = boxes.Lag, count = Math.Min(BlockColumns, width - x0);
        if (image.Length < width * height)
        {
            throw new ArgumentException("The image is too short.", nameof(image));
        }

        int begin = Math.Max(0, firstRow - boxes.Reach), stop = lastRow == height - 1 ? height : Math.Min(height, lastRow + 1 + boxes.Reach);
        ref float first = ref Unsafe.Add(ref MemoryMarshal.GetReference(image), x0);
        Span<Vector256<float>> values = boxes.Scratch[..16];
        Span<Vector256<float>> bottom = boxes.Scratch.Slice(16, BlockColumns / 8);
        Span<float> edge = stackalloc float[16];
        Vector256<float> scale = Vector256.Create(boxes.Scale);
        for (int s0 = begin; s0 - lag < stop; s0 += 8)
        {
            for (int part = 0; part * 16 < count; part++)
            {
                int columns = Math.Min(16, count - (part * 16));
                ref float column = ref Unsafe.Add(ref first, part * 16);
                for (int i = 0; i < 8; i++)
                {
                    int row = s0 + i;
                    if (row >= height)
                    {
                        values[i] = bottom[part * 2];
                        values[8 + i] = bottom[(part * 2) + 1];
                        continue;
                    }

                    ref float at = ref Unsafe.Add(ref column, row * width);
                    if (columns == 16)
                    {
                        values[i] = Vector256.LoadUnsafe(ref at);
                        values[8 + i] = Vector256.LoadUnsafe(ref at, 8);
                    }
                    else
                    {
                        edge.Clear();
                        MemoryMarshal.CreateReadOnlySpan(ref at, columns).CopyTo(edge);
                        values[i] = Vector256.Create<float>(edge);
                        values[8 + i] = Vector256.Create<float>(edge[8..]);
                    }

                    if (row == height - 1)
                    {
                        bottom[part * 2] = values[i];
                        bottom[(part * 2) + 1] = values[8 + i];
                    }
                }

                if (s0 == begin)
                {
                    // Above begin every row is 0, as is the edge the sweep repeats when begin is the top.
                    boxes.Start(part * 2, values[0]);
                    boxes.Start((part * 2) + 1, values[8]);
                }

                boxes.Run(part * 2, s0 - begin, values);
                for (int i = 0; i < 8; i++)
                {
                    int o = s0 + i - lag;
                    if (o < begin || o >= stop)
                    {
                        continue;
                    }

                    ref float at = ref Unsafe.Add(ref column, o * width);
                    Vector256<float> a = values[i] * scale, b = values[8 + i] * scale;
                    if (columns == 16)
                    {
                        a.StoreUnsafe(ref at);
                        b.StoreUnsafe(ref at, 8);
                    }
                    else
                    {
                        a.CopyTo(edge);
                        b.CopyTo(edge[8..]);
                        edge[..columns].CopyTo(MemoryMarshal.CreateSpan(ref at, columns));
                    }
                }
            }
        }
    }
}

/// <summary>Makes the rows of a plane for <see cref="ByteBlur.TryRun"/>, a band at a time.</summary>
internal abstract class BandFiller
{
    /// <summary>
    /// Writes plane rows <paramref name="y0"/> to <paramref name="y0"/> + <paramref name="rows"/> − 1, each
    /// <paramref name="width"/> long, into <paramref name="band"/>; past <paramref name="height"/> the last row repeats.
    /// </summary>
    internal abstract void Fill(int y0, int rows, Span<float> band, int width, int height);
}
