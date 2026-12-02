using BenchmarkDotNet.Attributes;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// Inpainting (hub item 2.5.9): the benchmark photo at 12 MP (4000 × 3000) and 1 MP (1000 × 1000), at one thread and all cores.
/// The fast method fills 1 % of it under scratches 3 to 12 pixels wide (<see cref="Scratches"/>); the patch method fills blobs
/// (<see cref="Blobs"/>), 1 % of the 12 MP picture and 5 % of the 1 MP one. <c>--time-filters Inpaint</c> times the same with a
/// stopwatch.
/// </summary>
[MemoryDiagnoser]
public class InpaintBenchmarks
{
    private Raster<Rgba8> _photo = null!;
    private Raster<Gray8> _mask = null!;
    private Raster<Gray8> _blobs = null!;

    [Params(1000, 4000)]
    public int Width { get; set; }

    [Params(1, 0)]
    public int Threads { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        int height = Width == 4000 ? 3000 : Width;
        using Raster<Rgba8> photo = BenchImages.Photo(Width, height);
        EgamiContext context = EgamiContext.Default with { MaxParallelism = Threads == 0 ? Environment.ProcessorCount : Threads };
        _photo = Raster.Create<Rgba8>(Width, height, context);
        for (int y = 0; y < height; y++)
        {
            photo.Row(y).CopyTo(_photo.Row(y));
        }

        _mask = Scratches(Width, height, 0.01, 1);
        _blobs = Blobs(Width, height, Width == 4000 ? 0.01 : 0.05, 1);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _photo.Dispose();
        _mask.Dispose();
        _blobs.Dispose();
    }

    [Benchmark]
    public void Fast()
    {
        _photo.Derive(ops => ops.Inpaint(new Mask(_mask))).Dispose();
    }

    [Benchmark]
    public void Patch()
    {
        _photo.Derive(ops => ops.Inpaint(new Mask(_blobs), new InpaintOptions { Method = InpaintMethod.Patch })).Dispose();
    }

    /// <summary>
    /// A mask of filled ellipses at random places, each radius from 8 pixels to a thirtieth of the shorter side, drawn until
    /// <paramref name="share"/> of the picture is covered.
    /// </summary>
    internal static Raster<Gray8> Blobs(int width, int height, double share, int seed)
    {
        Random random = new(seed);
        Raster<Gray8> mask = Raster.Create<Gray8>(width, height);
        long covered = 0, target = (long)(share * width * height);
        double largest = Math.Max(9, Math.Min(width, height) / 30.0);
        while (covered < target)
        {
            double cx = random.Next(width), cy = random.Next(height);
            double rx = 8 + (random.NextDouble() * (largest - 8)), ry = 8 + (random.NextDouble() * (largest - 8));
            for (int y = Math.Max(0, (int)(cy - ry)); y <= Math.Min(height - 1, (int)(cy + ry)); y++)
            {
                Span<Gray8> row = mask.Row(y);
                for (int x = Math.Max(0, (int)(cx - rx)); x <= Math.Min(width - 1, (int)(cx + rx)); x++)
                {
                    double dx = (x - cx) / rx, dy = (y - cy) / ry;
                    if ((dx * dx) + (dy * dy) <= 1 && row[x].L == 0)
                    {
                        row[x] = new Gray8(255);
                        covered++;
                    }
                }
            }
        }

        return mask;
    }

    /// <summary>
    /// A mask of straight scratches 3 to 12 pixels wide and 20 to 300 long at random angles, drawn until <paramref name="share"/>
    /// of the picture is covered.
    /// </summary>
    internal static Raster<Gray8> Scratches(int width, int height, double share, int seed)
    {
        Random random = new(seed);
        Raster<Gray8> mask = Raster.Create<Gray8>(width, height);
        long covered = 0, target = (long)(share * width * height);
        while (covered < target)
        {
            double x = random.Next(width), y = random.Next(height), angle = random.NextDouble() * Math.PI;
            double half = (3 + random.Next(10)) / 2.0, length = 20 + random.Next(281);
            double dx = Math.Cos(angle), dy = Math.Sin(angle);
            int left = (int)Math.Max(0, Math.Min(x, x + (length * dx)) - half - 1), right = (int)Math.Min(width - 1, Math.Max(x, x + (length * dx)) + half + 1);
            int top = (int)Math.Max(0, Math.Min(y, y + (length * dy)) - half - 1), bottom = (int)Math.Min(height - 1, Math.Max(y, y + (length * dy)) + half + 1);
            for (int py = top; py <= bottom; py++)
            {
                Span<Gray8> row = mask.Row(py);
                for (int px = left; px <= right; px++)
                {
                    // Distance across the scratch, and how far along it.
                    double ux = px - x, uy = py - y, along = (ux * dx) + (uy * dy), across = Math.Abs((uy * dx) - (ux * dy));
                    if (along >= 0 && along <= length && across <= half && row[px].L == 0)
                    {
                        row[px] = new Gray8(255);
                        covered++;
                    }
                }
            }
        }

        return mask;
    }
}
