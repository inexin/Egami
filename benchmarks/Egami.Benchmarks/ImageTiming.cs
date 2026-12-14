using System.Diagnostics;

using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// Step 2.4.8's image scenarios, timed with a stopwatch: the fastest of --runs=N runs (default 5) in milliseconds, at one thread
/// and at all cores, or at --one-thread or --threads=N only. tools/video/count-instructions.py runs one scenario with two run
/// counts under perf to count instructions per operation. JPEG and PNG decode and encode, resize, compose, YUV conversion and
/// the byte blur, on the benchmark photo (4000 × 3000) unless the name says otherwise. Run: <c>-- --time-image [name...]</c>,
/// where a name selects that scenario, or every scenario it starts when no scenario has that exact name; --list prints the names.
/// The jpeg-stage-* scenarios run one stage of the baseline encoder alone (<see cref="JpegStageTiming"/>), and
/// <c>--write-ppm=path [--copies=N]</c> writes the photo as PPM for count-instructions.py's cjpeg side instead of timing.
/// <c>--median</c> reports the median of the runs instead of the fastest, and <c>--warmup=N</c> runs N times untimed first
/// (tools/time-simd.py).
/// </summary>
internal static class ImageTiming
{
    private static readonly Lazy<Raster<Rgba8>> PhotoRgba = new(() => BenchImages.Photo(4000, 3000));
    private static readonly Lazy<Raster<Rgb8>> PhotoRgb = new(() => PhotoRgba.Value.As<Rgb8>());
    private static readonly Lazy<Raster<Rgb8>> ScreenshotRgb = new(() => BenchImages.Screenshot(1920, 1080));
    private static readonly Lazy<Raster<Rgba8>> Logo = new(() => FilterTiming.AlphaLogo(1000, 1000));
    private static readonly Lazy<Raster<Rgba8>> Hd = new(() => BenchImages.Photo(1920, 1080));

    private static readonly Dictionary<string, Func<EgamiContext, Action>> Scenarios = Create();

    internal static void Run(string[] args)
    {
        if (args.Contains("--list"))
        {
            Console.WriteLine(string.Join(Environment.NewLine, Scenarios.Keys));
            return;
        }

        if (args.FirstOrDefault(a => a.StartsWith("--write-ppm=", StringComparison.Ordinal)) is { } ppm)
        {
            int copies = args.FirstOrDefault(a => a.StartsWith("--copies=", StringComparison.Ordinal)) is { } c
                ? int.Parse(c["--copies=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 1;
            WritePpm(ppm["--write-ppm=".Length..], copies);
            return;
        }

        int runs = args.FirstOrDefault(a => a.StartsWith("--runs=", StringComparison.Ordinal)) is { } r
            ? int.Parse(r["--runs=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 5;
        int[] counts = args.Contains("--one-thread") ? [1] : args.FirstOrDefault(a => a.StartsWith("--threads=", StringComparison.Ordinal)) is { } t
            ? [int.Parse(t["--threads=".Length..], System.Globalization.CultureInfo.InvariantCulture)]
            : [1, Environment.ProcessorCount];
        bool median = args.Contains("--median");
        int warmups = args.FirstOrDefault(a => a.StartsWith("--warmup=", StringComparison.Ordinal)) is { } w
            ? int.Parse(w["--warmup=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 0;
        string[] names = [.. args.Where(a => !a.StartsWith("--", StringComparison.Ordinal))];
        foreach ((string name, Func<EgamiContext, Action> make) in Scenarios)
        {
            if (names.Length > 0 && !names.Any(n => Scenarios.ContainsKey(n) ? n == name : name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (int threads in counts)
            {
                Action operation = make(EgamiContext.Default with { MaxParallelism = threads });
                for (int warm = 0; warm < warmups; warm++)
                {
                    operation();
                }

                double[] times = new double[runs];
                long allocated = 0;
                for (int run = 0; run < runs; run++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    operation();
                    times[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                }

                double best = median ? Median(times) : times.Min();

                Console.WriteLine($"{name,-28} {threads,2} thread{(threads == 1 ? " " : "s")} {best,9:F2} ms {allocated,12} bytes");
            }
        }
    }

    /// <summary>The median of <paramref name="times"/>, the mean of the middle two for an even count.</summary>
    internal static double Median(double[] times)
    {
        double[] sorted = [.. times.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static Dictionary<string, Func<EgamiContext, Action>> Create()
    {
        Dictionary<string, Func<EgamiContext, Action>> scenarios = [];
        foreach (string kind in (string[])["420", "444", "progressive", "gray"])
        {
            scenarios[$"jpeg-decode-{kind}"] = context =>
            {
                byte[] file = BenchFiles.Jpeg($"photo-{kind}.jpg");
                return () => Raster.Load(file, context).Dispose();
            };
        }

        foreach (string kind in (string[])["420", "444-overlap2", "420-tiles"])
        {
            scenarios[$"jpegxr-decode-{kind}"] = context =>
            {
                byte[] file = BenchFiles.JpegXr($"photo-{kind}.jxr");
                return () => Raster.Load(file, context).Dispose();
            };
        }

        scenarios["jpeg-decode-progressive-quarter"] = context =>
        {
            byte[] file = BenchFiles.Jpeg("photo-progressive.jpg");
            return () => Raster.Load(file, context, new Formats.ReaderOptions { MinimumSize = new Size(1000, 750) }).Dispose();
        };
        AddEncode(scenarios, "jpeg-encode-q75-420", PhotoRgb, JpegFormat.Info, new JpegWriterOptions { Quality = 75 });
        AddEncode(scenarios, "jpeg-encode-q75-420-rgba", PhotoRgba, JpegFormat.Info, new JpegWriterOptions { Quality = 75 });
        AddEncode(scenarios, "jpeg-encode-q90-444", PhotoRgb, JpegFormat.Info, new JpegWriterOptions { Quality = 90, Subsampling = ChromaSubsampling.Subsample444 });
        AddEncode(scenarios, "jpeg-encode-q90-444-optimized", PhotoRgb, JpegFormat.Info,
            new JpegWriterOptions { Quality = 90, Subsampling = ChromaSubsampling.Subsample444, OptimizeHuffman = true });
        AddStages(scenarios, "jpeg-stage-q75-420", new(() => new JpegStageTiming(PhotoRgb.Value, PhotoRgba.Value, 75, subsample: true, optimize: false)), "count");
        AddStages(scenarios, "jpeg-stage-q90-444-optimized", new(() => new JpegStageTiming(PhotoRgb.Value, PhotoRgba.Value, 90, subsample: false, optimize: true)), "downsample");
        AddEncode(scenarios, "jpeg-encode-progressive", PhotoRgb, JpegFormat.Info, new JpegWriterOptions { Quality = 75, Progressive = true });
        foreach (string scenario in BenchImages.DecodeScenarios)
        {
            scenarios[$"png-decode-{scenario}"] = context =>
            {
                byte[] file = BenchImages.Png(scenario);
                return () => Raster.Load(file, context).Dispose();
            };
        }

        AddEncode(scenarios, "png-encode-photo-6", PhotoRgba, PngFormat.Info, new PngWriterOptions { CompressionLevel = 6 });
        AddEncode(scenarios, "png-encode-screenshot-6", ScreenshotRgb, PngFormat.Info, new PngWriterOptions { CompressionLevel = 6 });
        scenarios["resize-bicubic-800"] = context => Derive(PhotoRgba, context, ops => ops.Resize(800, 600));
        scenarios["resize-linear-800"] = context => Derive(PhotoRgba, context, ops => ops.Resize(800, 600, ResampleFilter.Bicubic, ColorSpace.Linear));
        scenarios["compose-logo-half"] = context => Derive(PhotoRgba, context, ops => ops.DrawImage(Logo.Value, new Point(1700, 1200), 0.5f));
        scenarios["rotate-15"] = context => Derive(PhotoRgba, context, ops => ops.Rotate(15));
        scenarios["median-2"] = context => Derive(PhotoRgba, context, ops => ops.Median(2));
        scenarios["blur-fast-20"] = context => Derive(PhotoRgba, context, ops => ops.Blur(20, ColorSpace.Encoded, BlurMethod.Fast));
        scenarios["yuv420-to-rgba8-1080p"] = context =>
        {
            Raster<Rgba8> rgba = Raster.Create<Rgba8>(1920, 1080, context);
            YuvRaster<byte> yuv = YuvRaster.FromRaster(Hd.Value, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
            return () => yuv.CopyTo(rgba);
        };
        scenarios["rgba8-to-yuv420-1080p"] = context =>
        {
            Raster<Rgba8> rgba = Copy(Hd.Value, context);
            YuvRaster<byte> yuv = YuvRaster.FromRaster(Hd.Value, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
            return () => yuv.CopyFrom(rgba);
        };
        CgmTiming.Add(scenarios);
        return scenarios;
    }

    private static void AddEncode<TPixel>(Dictionary<string, Func<EgamiContext, Action>> scenarios, string name, Lazy<Raster<TPixel>> image,
        Formats.FormatInfo format, Formats.WriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        scenarios[name] = context =>
        {
            Raster<TPixel> copy = Copy(image.Value, context);
            return () => copy.Save(Stream.Null, format, options);
        };
    }

    private static void AddStages(Dictionary<string, Func<EgamiContext, Action>> scenarios, string name, Lazy<JpegStageTiming> stages, string skip)
    {
        foreach (string stage in JpegStageTiming.Stages.Where(s => s != skip))
        {
            scenarios[$"{name}-{stage}"] = _ => stages.Value.Stage(stage);
        }
    }

    /// <summary>
    /// Writes the benchmark photo as a binary PPM, <paramref name="copies"/> times stacked top to bottom, for cjpeg in
    /// count-instructions.py: the difference between two stack heights is that many encodes of the same pixels.
    /// </summary>
    private static void WritePpm(string path, int copies)
    {
        Raster<Rgb8> photo = PhotoRgb.Value;
        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{photo.Width} {photo.Height * copies}\n255\n"));
        for (int copy = 0; copy < copies; copy++)
        {
            for (int y = 0; y < photo.Height; y++)
            {
                file.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(photo.Row(y)));
            }
        }
    }

    private static Action Derive(Lazy<Raster<Rgba8>> image, EgamiContext context, Action<RasterOps> chain)
    {
        Raster<Rgba8> copy = Copy(image.Value, context);
        return () => copy.Derive(chain).Dispose();
    }

    private static Raster<TPixel> Copy<TPixel>(Raster<TPixel> image, EgamiContext context)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> copy = Raster.Create<TPixel>(image.Width, image.Height, context);
        for (int y = 0; y < image.Height; y++)
        {
            image.Row(y).CopyTo(copy.Row(y));
        }

        return copy;
    }
}
