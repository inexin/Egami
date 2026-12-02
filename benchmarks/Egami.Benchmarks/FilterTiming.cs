using System.Diagnostics;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// The Phase 2.5.4 speed scenarios on the 4000 × 3000 benchmark photo, timed with a stopwatch at one thread and at all cores:
/// the fastest of several runs, in milliseconds. egami-compare times the same scenarios against the other libraries; this is
/// the quick check while a kernel changes; the lighting scenarios run on a generated 2000 × 2000 alpha logo, and inpainting on
/// the photo at 1 and 12 MP with 1 % under scratches. Run:
/// <c>-- --time-filters [name...]</c>.
/// </summary>
internal static class FilterTiming
{
    internal static readonly Dictionary<string, Action<RasterOps>> Scenarios = new()
    {
        ["Blur-Exact-20"] = o => o.Blur(20),
        ["Blur-Fast-20"] = o => o.Blur(20, ColorSpace.Encoded, BlurMethod.Fast),
        ["Blur-Fast-60"] = o => o.Blur(60, ColorSpace.Encoded, BlurMethod.Fast),
        ["Blur-150"] = o => o.Blur(150),
        ["BoxBlur-4"] = o => o.BoxBlur(4),
        ["BoxBlur-50"] = o => o.BoxBlur(50),
        ["BoxBlur-16"] = o => o.BoxBlur(16),
        ["Median-2"] = o => o.Median(2),
        ["Median-10"] = o => o.Median(10),
        ["LensBlur-32"] = o => o.LensBlur(32),
        ["Deblur-Gaussian-2"] = o => o.Deblur(PointSpread.Gaussian(2), new DeblurOptions { Noise = 0.5f / 255 }),
        ["Deblur-Disc-4"] = o => o.Deblur(PointSpread.Disc(4), new DeblurOptions { Noise = 0.5f / 255 }),
        ["Deblur-Motion-15-30"] = o => o.Deblur(PointSpread.Motion(15, 30), new DeblurOptions { Noise = 0.5f / 255 }),
        ["Deblur-Motion-31-Auto"] = o => o.Deblur(PointSpread.Motion(31, 0)),
        ["Deblur-RL-Gaussian-2"] = o => o.Deblur(PointSpread.Gaussian(2), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Noise = 0.5f / 255 }),
        ["Deblur-RL-Disc-4"] = o => o.Deblur(PointSpread.Disc(4), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Noise = 0.5f / 255 }),
        ["Deblur-RL-Motion-15-30"] = o => o.Deblur(PointSpread.Motion(15, 30), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Noise = 0.5f / 255 }),
        ["Deblur-RL-Motion-31"] = o => o.Deblur(PointSpread.Motion(31, 0), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Noise = 0.5f / 255 }),
        ["Bilateral-3"] = o => o.BilateralBlur(3, 0.1f),
        ["Bilateral-10"] = o => o.BilateralBlur(10, 0.1f),
        ["MotionBlur-30"] = o => o.MotionBlur(15, 5, 30),
        ["RotationalBlur-10"] = o => o.RotationalBlur(10),
        ["AddNoise-Gaussian"] = o => o.AddNoise(NoiseKind.Gaussian),
        ["Despeckle"] = o => o.Despeckle(),
        ["Emboss"] = o => o.Emboss(),
        ["Shade"] = o => o.Shade(),
        ["Edges-Sobel"] = o => o.Edges(),
        ["CannyEdges-1"] = o => o.CannyEdges(1),
        ["Dilate-5"] = o => o.Dilate(5),
        ["Dilate-25"] = o => o.Dilate(25),
        ["Erode-5"] = o => o.Erode(5),
        ["Erode-25"] = o => o.Erode(25),
        ["Dilate-Disk-5"] = o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Disk(5)),
        ["Dilate-Disk-25"] = o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Disk(25)),
        ["Vignette"] = o => o.Vignette(),
        ["Pixelate"] = o => o.Pixelate(16),
        ["OilPaint"] = o => o.OilPaint(),
        ["OilPaint-256"] = o => o.OilPaint(3, 256),
    };

    /// <summary>The scenarios that light an alpha shape: 2000 × 2000 with alpha (<see cref="AlphaLogo"/>), as the design names them.</summary>
    internal static readonly Dictionary<string, Action<RasterOps>> AlphaScenarios = new()
    {
        ["Lighting-Distant"] = o => o.Lighting(new DistantLight(225, 40), LightingModel.Diffuse(), new LightingOptions { SurfaceScale = 4 }),
        ["Lighting-Spot"] = o => o.Lighting(new SpotLight(new System.Numerics.Vector3(400, 300, 600), new System.Numerics.Vector3(1200, 1400, 0), 4, 35), LightingModel.Specular(1, 20), new LightingOptions { SurfaceScale = 4 }),
    };

    /// <summary>Scenarios on a 1000 × 1000 logo with alpha (an opaque rounded badge and a soft disc on transparent black).</summary>
    internal static readonly Dictionary<string, Action<RasterOps>> LogoScenarios = new()
    {
        ["DropShadow-10"] = o => o.DropShadow(8, 8, 10, new Rgba8(0, 0, 0, 160)),
    };

    internal static void Run(string[] names)
    {
        using Raster<Rgba8> photo = BenchImages.Photo(4000, 3000);
        RunAll(photo, Scenarios, names);
        using Raster<Rgba8> logo = AlphaLogo(2000, 2000);
        RunAll(logo, AlphaScenarios, names);
        using Raster<Rgba8> badge = Logo(1000, 1000);
        RunAll(badge, LogoScenarios, names);
        foreach ((int width, int height) in new[] { (1000, 1000), (4000, 3000) })
        {
            string name = $"Inpaint-{width * height / 1_000_000}MP";
            if (names.Length == 0 || names.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
            {
                using Raster<Rgba8> picture = BenchImages.Photo(width, height);
                using Raster<Gray8> scratches = InpaintBenchmarks.Scratches(width, height, 0.01, 1);
                Report(name, picture, o => o.Inpaint(new Mask(scratches)));
            }
        }
    }

    /// <summary>Soft-edged discs and a rounded square on transparent black, so alpha has edges and slopes to light.</summary>
    internal static Raster<Rgba8> AlphaLogo(int width, int height)
    {
        Raster<Rgba8> logo = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = logo.Row(y);
            for (int x = 0; x < width; x++)
            {
                double u = (x + 0.5) / width, v = (y + 0.5) / height;
                double square = Math.Max(Math.Abs(u - 0.35), Math.Abs(v - 0.4));
                double disc = Math.Sqrt(((u - 0.7) * (u - 0.7)) + ((v - 0.65) * (v - 0.65)));
                double a = Math.Max(Math.Clamp((0.25 - square) * 80, 0, 1), Math.Clamp((0.22 - disc) * 12, 0, 1));
                row[x] = new Rgba8((byte)(40 + (150 * u)), 110, (byte)(220 - (120 * v)), (byte)Math.Round(a * 255));
            }
        }

        return logo;
    }

    private static void RunAll(Raster<Rgba8> image, Dictionary<string, Action<RasterOps>> scenarios, string[] names)
    {
        foreach ((string name, Action<RasterOps> chain) in scenarios)
        {
            if (names.Length == 0 || names.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
            {
                Report(name, image, chain);
            }
        }
    }

    private static void Report(string name, Raster<Rgba8> image, Action<RasterOps> chain)
    {
        double one = Time(image, chain, 1);
        double all = Time(image, chain, Environment.ProcessorCount);
        Console.WriteLine($"{name,-24} 1 thread {one,8:F1} ms   {Environment.ProcessorCount} threads {all,8:F1} ms");
    }

    /// <summary>A logo with alpha: an opaque rounded badge with antialiased corners and a disc with a soft edge.</summary>
    private static Raster<Rgba8> Logo(int width, int height)
    {
        Raster<Rgba8> logo = Raster.Create<Rgba8>(width, height);
        float scale = width / 160f;
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = logo.Row(y);
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / scale, v = (y + 0.5f) / scale;
                float cx = Math.Clamp(u, 22, 98), cy = Math.Clamp(v, 32, 88);
                float cover = u is >= 10 and < 110 && v is >= 20 and < 100 ? Math.Clamp(12.5f - MathF.Sqrt(((u - cx) * (u - cx)) + ((v - cy) * (v - cy))), 0, 1) : 0;
                Rgba8 p = cover > 0 ? new Rgba8(40, 110, 220, (byte)MathF.Round(255 * cover)) : default;
                float d = MathF.Sqrt(((u - 125) * (u - 125)) + ((v - 60) * (v - 60)));
                if (d < 30)
                {
                    p = new Rgba8(240, 180, 30, (byte)MathF.Round(255 * Math.Clamp((30 - d) / 10, 0, 1)));
                }

                row[x] = p;
            }
        }

        return logo;
    }

    private static double Time(Raster<Rgba8> photo, Action<RasterOps> chain, int threads)
    {
        using Raster<Rgba8> copy = Raster.Create<Rgba8>(photo.Width, photo.Height, EgamiContext.Default with { MaxParallelism = threads });
        for (int y = 0; y < photo.Height; y++)
        {
            photo.Row(y).CopyTo(copy.Row(y));
        }

        double best = double.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            long start = Stopwatch.GetTimestamp();
            copy.Derive(chain).Dispose();
            best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        return best;
    }
}
