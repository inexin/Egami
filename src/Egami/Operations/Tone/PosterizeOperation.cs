using System.Buffers;
using System.Runtime.CompilerServices;

using Egami.Operations.Geometry;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Operations.Tone;

/// <summary>
/// Dithered posterize: red, green and blue rounded to evenly spaced levels with an ordered pattern added first (1.4's 8 × 8 Bayer,
/// or another map), Riemersma's Hilbert walk, or error diffusion: Floyd–Steinberg (7, 3, 5 and 1 sixteenths, left to right on
/// every row) or another published kernel. Alpha is kept.
/// </summary>
internal sealed class PosterizeOperation(int levels, DitherMode dither) : IRasterOperation
{
    // The side of the squares the Riemersma walk loads, a power of two.
    private const int Tile = 64;

    public Size OutputSize(Size input) => input;

    /// <summary>Gets whether a pixel's result depends on no other pixel: an ordered map, not error diffusion.</summary>
    internal bool IsPointwise => dither is DitherMode.None or DitherMode.Ordered || DitherKernels.Ordered(dither) is not null;

    /// <summary>Gets whether there is a dither, whose pattern starts at the image's corner.</summary>
    internal bool Dithers => dither != DitherMode.None;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = input.Source.Width;
        float n = levels - 1;
        if (dither is not (DitherMode.Ordered or DitherMode.FloydSteinberg))
        {
            RunOther(input);
            return;
        }

        if (dither == DitherMode.Ordered)
        {
            input.ForEachBand((start, end) =>
            {
                RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(width);
                try
                {
                    Span<RgbaF32> row = buffer.AsSpan(0, width);
                    for (int y = start; y < end; y++)
                    {
                        PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), row);
                        for (int x = 0; x < width; x++)
                        {
                            // The pattern spans one level step, centred on zero.
                            float offset = ((FrameMapper.Bayer[((y & 7) * 8) + (x & 7)] + 0.5f) / 64f) - 0.5f;
                            ref RgbaF32 p = ref row[x];
                            p.R = Round(p.R, offset);
                            p.G = Round(p.G, offset);
                            p.B = Round(p.B, offset);
                        }

                        PixelConvert.Convert<RgbaF32, TPixel>(row, input.Destination.Row(y));
                    }
                }
                finally
                {
                    ArrayPool<RgbaF32>.Shared.Return(buffer);
                }
            });
            return;
        }

        // Error diffusion runs row after row on one thread.
        RgbaF32[] rows = ArrayPool<RgbaF32>.Shared.Rent(width);
        float[] errors = ArrayPool<float>.Shared.Rent(2 * 3 * (width + 2));
        try
        {
            Span<RgbaF32> row = rows.AsSpan(0, width);
            Span<float> current = errors.AsSpan(0, 3 * (width + 2)), next = errors.AsSpan(3 * (width + 2), 3 * (width + 2));
            current.Clear();
            next.Clear();
            for (int y = 0; y < input.Source.Height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), row);
                for (int x = 0; x < width; x++)
                {
                    ref RgbaF32 p = ref row[x];
                    p.R = Diffuse(p.R, x, 0, current, next);
                    p.G = Diffuse(p.G, x, 1, current, next);
                    p.B = Diffuse(p.B, x, 2, current, next);
                }

                PixelConvert.Convert<RgbaF32, TPixel>(row, input.Destination.Row(y));
                Span<float> swap = current;
                current = next;
                next = swap;
                next.Clear();
            }
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(rows);
            ArrayPool<float>.Shared.Return(errors);
        }

        float Round(float v, float offset)
        {
            return MathF.Floor((Unit(v) * n) + 0.5f + offset) is float q ? Math.Clamp(q, 0, n) / n : 0;
        }

        float Diffuse(float v, int x, int c, Span<float> current, Span<float> next)
        {
            int at = ((x + 1) * 3) + c;
            float wanted = Unit(v + current[at]);
            float chosen = MathF.Floor((wanted * n) + 0.5f) / n;
            float error = wanted - chosen;
            current[at + 3] += error * (7f / 16);
            next[at - 3] += error * (3f / 16);
            next[at] += error * (5f / 16);
            next[at + 3] += error * (1f / 16);
            return chosen;
        }
    }

    /// <summary>
    /// The other modes: any ordered map, spanning one level step; Riemersma's Hilbert-curve walk; or a published kernel, left to
    /// right on every row. Error is kept per channel in the 0 to 1 scale.
    /// </summary>
    private void RunOther<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = input.Source.Width, height = input.Source.Height;
        float n = levels - 1;
        float Level(float v) => Math.Clamp(MathF.Floor((Unit(v) * n) + 0.5f), 0, n) / n;
        if (DitherKernels.Ordered(dither) is (byte[] map, int size))
        {
            int cells = size * size;
            input.ForEachBand((start, end) =>
            {
                RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(width);
                try
                {
                    Span<RgbaF32> row = buffer.AsSpan(0, width);
                    for (int y = start; y < end; y++)
                    {
                        PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), row);
                        for (int x = 0; x < width; x++)
                        {
                            float offset = (((map[((y % size) * size) + (x % size)] + 0.5f) / cells) - 0.5f) / n;
                            ref RgbaF32 p = ref row[x];
                            p.R = Level(p.R + offset);
                            p.G = Level(p.G + offset);
                            p.B = Level(p.B + offset);
                        }

                        PixelConvert.Convert<RgbaF32, TPixel>(row, input.Destination.Row(y));
                    }
                }
                finally
                {
                    ArrayPool<RgbaF32>.Shared.Return(buffer);
                }
            });
            return;
        }

        if (dither == DitherMode.Riemersma)
        {
            RunRiemersma(input);
        }
        else
        {
            RunKernel(input);
        }
    }

    /// <summary>
    /// Riemersma's walk. The curve fills each aligned square of <see cref="Tile"/> pixels before leaving it, so one such square
    /// of working pixels is all it holds.
    /// </summary>
    private void RunRiemersma<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = input.Source.Width, height = input.Source.Height;
        float n = levels - 1;
        const int History = 16;
        float[] weights = new float[History];
        float sum = 0;
        for (int i = 0; i < History; i++)
        {
            weights[i] = MathF.Pow(History, (float)i / (History - 1));
            sum += weights[i];
        }

        float[] errors = new float[History * 3];
        int head = 0;
        int side = 1;
        while (side < Math.Max(width, height))
        {
            side *= 2;
        }

        int tile = Math.Min(side, Tile);
        long points = (long)tile * tile, count = (long)side * side;
        RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(tile * tile);
        try
        {
            for (long first = 0; first < count; first += points)
            {
                (int x0, int y0) = Quantization.GeneralMapper.HilbertPoint(side, first);
                x0 &= -tile;
                y0 &= -tile;
                if (x0 >= width || y0 >= height)
                {
                    continue;
                }

                input.CancellationToken.ThrowIfCancellationRequested();
                int columns = Math.Min(tile, width - x0), rows = Math.Min(tile, height - y0);
                for (int y = 0; y < rows; y++)
                {
                    PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y0 + y).Slice(x0, columns), buffer.AsSpan(y * tile, columns));
                }

                for (long d = first; d < first + points; d++)
                {
                    (int x, int y) = Quantization.GeneralMapper.HilbertPoint(side, d);
                    if (x >= width || y >= height)
                    {
                        continue;
                    }

                    ref RgbaF32 p = ref buffer[((y - y0) * tile) + (x - x0)];
                    for (int c = 0; c < 3; c++)
                    {
                        float correction = 0;
                        for (int k = 0; k < History; k++)
                        {
                            correction += errors[(((head + k) % History) * 3) + c] * weights[k] / sum;
                        }

                        ref float v = ref c == 0 ? ref p.R : ref c == 1 ? ref p.G : ref p.B;
                        float wanted = Unit(v + correction);
                        v = Math.Clamp(MathF.Floor((wanted * n) + 0.5f), 0, n) / n;
                        errors[(head * 3) + c] = wanted - v;
                    }

                    head = (head + 1) % History;
                }

                for (int y = 0; y < rows; y++)
                {
                    PixelConvert.Convert<RgbaF32, TPixel>(buffer.AsSpan(y * tile, columns), input.Destination.Row(y0 + y).Slice(x0, columns));
                }
            }
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(buffer);
        }
    }

    /// <summary>Error diffusion with a published kernel, holding one row of pixels and the error pending for the rows it reaches.</summary>
    private void RunKernel<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = input.Source.Width, height = input.Source.Height;
        float n = levels - 1;
        (int Dx, int Dy, double Weight)[] taps = DitherKernels.Kernel(dither)!.Taps;
        int depth = 1 + taps.Max(t => t.Dy), rowLength = width * 3;
        RgbaF32[] pixels = ArrayPool<RgbaF32>.Shared.Rent(width);
        float[] pending = ArrayPool<float>.Shared.Rent(depth * rowLength);
        try
        {
            pending.AsSpan(0, depth * rowLength).Clear();
            for (int y = 0; y < height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                PixelConvert.Convert<TPixel, RgbaF32>(input.Source.Row(y), pixels.AsSpan(0, width));
                int row = (y % depth) * rowLength;
                for (int x = 0; x < width; x++)
                {
                    ref RgbaF32 p = ref pixels[x];
                    for (int c = 0; c < 3; c++)
                    {
                        ref float v = ref c == 0 ? ref p.R : ref c == 1 ? ref p.G : ref p.B;
                        float wanted = Unit(v + pending[row + (x * 3) + c]);
                        v = Math.Clamp(MathF.Floor((wanted * n) + 0.5f), 0, n) / n;
                        float error = wanted - v;
                        foreach ((int dx, int dy, double weight) in taps)
                        {
                            int tx = x + dx, ty = y + dy;
                            if (tx >= 0 && tx < width && ty < height)
                            {
                                pending[((ty % depth) * rowLength) + (tx * 3) + c] += error * (float)weight;
                            }
                        }
                    }
                }

                PixelConvert.Convert<RgbaF32, TPixel>(pixels.AsSpan(0, width), input.Destination.Row(y));
                pending.AsSpan(row, rowLength).Clear();
            }
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(pixels);
            ArrayPool<float>.Shared.Return(pending);
        }
    }

    /// <summary>Returns <paramref name="v"/> held to 0..1, with NaN read as 0, so that it cannot spread with the error.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Unit(float v) => v > 0 ? (v < 1 ? v : 1) : 0;
}
