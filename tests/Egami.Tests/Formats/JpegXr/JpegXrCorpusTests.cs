using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

using Egami.Formats;
using Egami.Formats.JpegXr;
using Egami.Pixels;

using static Egami.Tests.Formats.JpegXr.JpegXrReference;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>
/// Decodes against jxrlib's JxrDecApp on a corpus that is not in the repository: set EGAMI_JPEGXR_CORPUS to egami-compare's
/// .corpus/jpegxr folder. Images in forms Egami does not decode yet are counted and skipped. The partial decodes also need
/// EGAMI_JXRDECAPP, the path of JxrDecApp itself. EGAMI_JPEGXR_THREADS decodes every file on that many threads, above one
/// through the parallel pipeline whatever the image's size.
/// </summary>
[Trait("Category", "Slow")]
public class JpegXrCorpusTests
{
    [Fact]
    public void MatrixImagesMatchJxrDecApp()
    {
        string root = Root("matrix");
        Compare(Directory.GetFiles(Path.Combine(root, "jxr"), "*.jxr").Select(file => (file, Path.Combine(root, "ref", Path.GetFileNameWithoutExtension(file) + ".tif"))));
    }

    [Fact]
    public void ConformanceImagesMatchJxrDecApp()
    {
        string root = Root("t834");
        Compare(Directory.GetFiles(Path.Combine(root, "jxr"), "*.jxr", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(root, "jxr"), "*.jpx", SearchOption.AllDirectories))
            .Select(file => (file, Path.Combine(root, Path.GetFileName(Path.GetDirectoryName(file))!, Path.GetFileName(file).Split('.')[0] + ".tif"))));
    }

    /// <summary>The sets egami-compare's gate adds: HD Photo 1.0 streams and the files Windows' encoder wrote.</summary>
    [Theory]
    [InlineData("legacy")]
    [InlineData("wic-written")]
    public void AddedImagesMatchJxrDecApp(string set)
    {
        string root = Root(set);
        Compare(Directory.GetFiles(Path.Combine(root, "jxr"), "*.jxr").Select(file => (file, Path.Combine(root, "ref", Path.GetFileNameWithoutExtension(file) + ".tif"))));
    }

    [Fact]
    public void SeveralThreadsDecodeAsOne()
    {
        string root = Root("matrix");
        List<string> failures = [];
        EgamiContext one = EgamiContext.Default with { MaxParallelism = 1 };
        EgamiContext several = EgamiContext.Default with { MaxParallelism = 4 };
        foreach (string file in Directory.GetFiles(Path.Combine(root, "jxr"), "*.jxr").Order())
        {
            byte[] data = File.ReadAllBytes(file);
            try
            {
                using Raster<Rgba16> expected = Raster.Load<Rgba16>(data, one);
                using Raster<Rgba16> actual = Raster.Load<Rgba16>(data, several, new JpegXrReaderOptions { ForcePipeline = true });
                for (int y = 0; y < expected.Height; y++)
                {
                    if (!expected.Row(y).SequenceEqual(actual.Row(y)))
                    {
                        failures.Add($"{Path.GetFileName(file)}: row {y}");
                        break;
                    }
                }
            }
            catch (NotSupportedException)
            {
                // Forms only SampleImage.Load reads.
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} files differ:\n{string.Join('\n', failures.Take(40))}");
    }

    [Fact]
    public void InterleavedChannelAlphaMatchesPlanar()
    {
        string root = Path.Combine(Root("t834"), "jxr");
        string[] interleaved = [.. Directory.GetFiles(root, "*channel*_alpha_Interleaved*.jxr", SearchOption.AllDirectories)];
        Assert.NotEmpty(interleaved);
        List<string> failures = [];
        foreach (string file in interleaved)
        {
            SampleImage a = SampleImage.Load(File.ReadAllBytes(file));
            SampleImage b = SampleImage.Load(File.ReadAllBytes(file.Replace("_Interleaved", "", StringComparison.Ordinal)));
            int n = a.Components.Count;
            int different = 0;
            for (int i = n - 1; i < a.Samples.Length; i += n)
            {
                different += a.Samples.Span[i] == b.Samples.Span[i] ? 0 : 1;
            }

            if (different != 0)
            {
                failures.Add($"{Path.GetFileName(file)}: {different} alpha samples differ");
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    /// <summary>
    /// Regions, quarter and sixteenth sizes and, for frequency order, decodes without flexbits, against JxrDecApp's -r, -T 2,
    /// -T 4 and -T 0 of the same files.
    /// </summary>
    [Fact]
    public void PartialDecodesMatchJxrDecApp()
    {
        string root = Root("matrix");
        string? decoder = Environment.GetEnvironmentVariable("EGAMI_JXRDECAPP");
        if (string.IsNullOrEmpty(decoder) || !File.Exists(decoder))
        {
            Assert.Skip("Set EGAMI_JXRDECAPP to jxrlib's JxrDecApp.");
        }

        string work = Directory.CreateTempSubdirectory("egami-jxr-").FullName;
        ConcurrentBag<string> failures = [];
        ConcurrentDictionary<string, int> same = [];
        ConcurrentDictionary<string, int> refused = [];
        ConcurrentDictionary<string, int> unconfirmed = [];
        try
        {
            string[] files = Directory.GetFiles(Path.Combine(root, "jxr"), "*.jxr");
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4 }, file =>
            {
                string name = Path.GetFileName(file);
                byte[] data = File.ReadAllBytes(file);
                RasterInfo info = Raster.Probe(data);
                using Raster whole = Raster.Load(data, Context, With(new JpegXrReaderOptions()));
                JpegXrDetails details = (JpegXrDetails)whole.Metadata.FormatDetails!;
                // jxrlib's thumbnails of CMYK, and of gray and n-channel samples with SHIFT_BITS, do not have the colors of
                // its whole decode, so they are no reference.
                JpegXrImageHeader header = JpegXrImageHeader.Read(data, data.AsSpan().IndexOf(JpegXrImageHeader.Signature), data.Length, headersOnly: true);
                bool otherColors = header.OutputColor == JpegXrOutputColor.Cmyk
                    || (header.Depth == JpegXrOutputDepth.Bd16 && header.Primary.Shift != 0 && header.OutputColor != JpegXrOutputColor.Rgb);
                foreach (PartialCase one in PartialCase.For(info.Width, info.Height, details.IsFrequencyOrder))
                {
                    // For a luma-only codestream of color pixels JxrDecApp writes a black thumbnail, and for RGBE ones the red
                    // byte only.
                    bool luma = details.ColorCoding == JpegXrInternalColor.YOnly && !details.PixelFormat.Contains("Gray", StringComparison.Ordinal) && details.PixelFormat != "BlackWhite";
                    if (luma && (one.Minimum is not null || details.PixelFormat == "32bppRGBE"))
                    {
                        unconfirmed.AddOrUpdate($"{one.Name} {details.PixelFormat} luma only", 1, (_, n) => n + 1);
                        continue;
                    }

                    if (otherColors && one.Minimum is not null)
                    {
                        unconfirmed.AddOrUpdate($"{one.Name} {details.PixelFormat} colors differ", 1, (_, n) => n + 1);
                        continue;
                    }

                    string output = Path.Combine(work, $"{Path.GetFileNameWithoutExtension(file)}-{one.Name}.tif");
                    try
                    {
                        if (!Run(decoder, ["-i", file, "-o", output, .. one.Arguments]))
                        {
                            refused.AddOrUpdate($"{one.Name} {details.PixelFormat}", 1, (_, n) => n + 1);
                            continue;
                        }

                        JpegXrReference reference = JpegXrReference.Read(File.ReadAllBytes(output));
                        string? difference = ComparePartial(data, details, one, reference);

                        // jxrlib's region decode can differ from its own whole decode near the region's edges: it stops short
                        // of what the overlap filters and chroma interpolation reach. There the region must match the whole.
                        string full = Path.Combine(root, "ref", Path.GetFileNameWithoutExtension(file) + ".tif");
                        if (difference is not null && one.Region is Rect r && File.Exists(full) && !Crop(JpegXrReference.Read(File.ReadAllBytes(full)), r).Samples.SequenceEqual(reference.Samples))
                        {
                            difference = ComparePartial(data, details, one, Crop(JpegXrReference.Read(File.ReadAllBytes(full)), r));
                            if (difference is null)
                            {
                                unconfirmed.AddOrUpdate($"{one.Name} where JxrDecApp differs from its own whole decode", 1, (_, n) => n + 1);
                                continue;
                            }
                        }

                        if (difference is null)
                        {
                            same.AddOrUpdate(one.Name, 1, (_, n) => n + 1);
                        }
                        else
                        {
                            failures.Add($"{name} {one.Name} ({details.PixelFormat}): {difference}");
                        }
                    }
                    catch (Exception e)
                    {
                        failures.Add($"{name} {one.Name}: {e.GetType().Name}: {e.Message}");
                    }
                    finally
                    {
                        File.Delete(output);
                    }
                }
            });
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }

        ITestOutputHelper output = TestContext.Current.TestOutputHelper!;
        string summary = string.Join(", ", same.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Value} {p.Key}"));
        output.WriteLine($"identical: {summary}; {failures.Count} different; JxrDecApp refused {refused.Values.Sum()}.");
        foreach ((string what, int count) in refused.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            output.WriteLine($"refused: {count} {what}");
        }

        foreach ((string what, int count) in unconfirmed.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            output.WriteLine($"unconfirmed: {count} {what}");
        }

        Assert.True(failures.IsEmpty, $"identical: {summary}; {failures.Count} different:\n{string.Join('\n', failures.Order(StringComparer.Ordinal).Take(400))}");
    }

    private static JpegXrReference Crop(JpegXrReference whole, Rect r)
    {
        long[] samples = new long[r.Width * r.Height * whole.Channels];
        for (int y = 0; y < r.Height; y++)
        {
            whole.Samples.AsSpan((((r.Y + y) * whole.Width) + r.X) * whole.Channels, r.Width * whole.Channels).CopyTo(samples.AsSpan(y * r.Width * whole.Channels));
        }

        return new JpegXrReference { Width = r.Width, Height = r.Height, Channels = whole.Channels, Bits = whole.Bits, Format = whole.Format, Samples = samples };
    }

    private static bool Run(string program, string[] arguments)
    {
        ProcessStartInfo start = new(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    private static string? ComparePartial(byte[] data, JpegXrDetails details, PartialCase one, JpegXrReference reference)
    {
        bool ycc = details.PixelFormat.Contains("YCC", StringComparison.Ordinal);
        JpegXrReaderOptions options = new()
        {
            Region = one.Region,
            MinimumSize = one.Minimum,
            Bands = one.Bands,
            Components = ycc ? JpegXrComponents.Raw : JpegXrComponents.Color,
        };
        using Raster decoded = Raster.Load(data, Context, With(options));
        if ((decoded.Width, decoded.Height) != (reference.Width, reference.Height))
        {
            return $"size {decoded.Width}x{decoded.Height}, expected {reference.Width}x{reference.Height}";
        }

        // With interleaved alpha beside n channels, JxrDecApp leaves the alpha samples unwritten.
        if (details.PixelFormat.EndsWith("ChannelsAlpha", StringComparison.Ordinal) && details.AlphaStorage == JpegXrAlphaStorage.Interleaved)
        {
            reference = reference.First(reference.Channels - 1);
        }

        // It writes CMYKDIRECT's first coded channel only, which is black.
        if (details.PixelFormat.Contains("CMYKDIRECT", StringComparison.Ordinal))
        {
            return Black(decoded, reference);
        }

        return ycc ? Stored(decoded, reference) : JpegXrReference.Compare(decoded, reference, details, out _, out _);
    }

    private static string? Black(Raster decoded, JpegXrReference reference)
    {
        for (int y = 0; y < decoded.Height; y++)
        {
            for (int x = 0; x < decoded.Width; x++)
            {
                int actual = decoded switch
                {
                    Raster<Cmyk8> r => r.Row(y)[x].K,
                    Raster<Cmyk16> r => r.Row(y)[x].K,
                    _ => -1,
                };
                if (actual >= 0 && actual != reference.Samples[((y * reference.Width) + x) * reference.Channels])
                {
                    return $"black at {x},{y}: {actual} for {reference.Samples[((y * reference.Width) + x) * reference.Channels]}";
                }
            }
        }

        return null;
    }

    // YCC pixels loaded as stored, against the YCC samples JxrDecApp writes; ten bit ones are spread over sixteen.
    private static string? Stored(Raster decoded, JpegXrReference reference)
    {
        for (int y = 0; y < decoded.Height; y++)
        {
            for (int x = 0; x < decoded.Width; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    long expected = reference.Samples[(((y * reference.Width) + x) * reference.Channels) + c];
                    long actual;
                    switch (decoded)
                    {
                        case Raster<Rgb8> r:
                            actual = MemoryMarshal.AsBytes(r.Row(y))[(x * 3) + c];
                            break;
                        case Raster<Rgba8> r:
                            actual = MemoryMarshal.AsBytes(r.Row(y))[(x * 4) + c];
                            break;
                        case Raster<Rgb16> r:
                            actual = MemoryMarshal.Cast<Rgb16, ushort>(r.Row(y))[(x * 3) + c];
                            break;
                        case Raster<Rgba16> r:
                            actual = MemoryMarshal.Cast<Rgba16, ushort>(r.Row(y))[(x * 4) + c];
                            break;
                        default:
                            return null;
                    }

                    if (reference.Bits == 10)
                    {
                        expected = ((expected * 65535) + 511) / 1023;
                    }

                    if (actual != expected)
                    {
                        return $"sample {c} at {x},{y}: {actual} for {expected}";
                    }
                }
            }
        }

        return null;
    }

    private sealed record PartialCase(string Name, string[] Arguments, Rect? Region, Size? Minimum, JpegXrBands Bands)
    {
        public static IEnumerable<PartialCase> For(int width, int height, bool frequency)
        {
            foreach ((int scale, string skip, string name) in new[] { (4, "2", "quarter"), (16, "4", "sixteenth") })
            {
                // The smallest size that asks for exactly this reduction, where the image is large enough to name it.
                Size size = new((width + scale - 1) / scale, (height + scale - 1) / scale);
                if (size.Width > 1 && size.Height > 1)
                {
                    yield return new PartialCase(name, ["-T", skip], null, size, JpegXrBands.All);
                }
            }

            if (width > 2 && height > 2)
            {
                Rect inner = new(width / 3, height / 3, Math.Max(1, width / 4), Math.Max(1, height / 4));
                Rect corner = new(width - (width / 3) - 1, height - (height / 3) - 1, (width / 3) + 1, (height / 3) + 1);
                yield return Crop("region", inner);
                yield return Crop("corner", corner);
            }

            if (frequency)
            {
                yield return new PartialCase("no-flexbits", ["-T", "0"], null, null, JpegXrBands.NoFlexbits);
            }
        }

        private static PartialCase Crop(string name, Rect r) =>
            new(name, ["-r", $"{r.Y}", $"{r.X}", $"{r.Height}", $"{r.Width}"], r, null, JpegXrBands.All);
    }

    private static int Threads => int.TryParse(Environment.GetEnvironmentVariable("EGAMI_JPEGXR_THREADS"), out int n) ? n : 0;

    private static EgamiContext Context => Threads > 0 ? EgamiContext.Default with { MaxParallelism = Threads } : EgamiContext.Default;

    private static JpegXrReaderOptions With(JpegXrReaderOptions options) => options with { ForcePipeline = Threads > 1 };

    private static string Root(string set)
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_JPEGXR_CORPUS");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(Path.Combine(folder, set)))
        {
            Assert.Skip("Set EGAMI_JPEGXR_CORPUS to the JPEG XR corpus folder.");
        }

        return Path.Combine(folder, set);
    }

    private static void Compare(IEnumerable<(string File, string Reference)> cases)
    {
        ConcurrentBag<string> failures = [];
        ConcurrentDictionary<string, int> partial = [];
        ConcurrentBag<string> withoutReference = [];
        ConcurrentBag<string> refused = [];
        int same = 0;
        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 2 }, one =>
        {
            string name = Path.GetFileName(one.File);
            try
            {
                byte[] data = File.ReadAllBytes(one.File);
                using Raster decoded = Raster.Load(data, Context, With(new JpegXrReaderOptions()));
                if (!File.Exists(one.Reference))
                {
                    withoutReference.Add(name);
                    return;
                }

                JpegXrReference reference = JpegXrReference.Read(File.ReadAllBytes(one.Reference));
                JpegXrDetails details = (JpegXrDetails)decoded.Metadata.FormatDetails!;

                // For a luma-only codestream of RGBE pixels, jxrlib writes the red byte only, biased as for BD8.
                if (details.PixelFormat == "32bppRGBE" && details.ColorCoding == JpegXrInternalColor.YOnly)
                {
                    withoutReference.Add(name);
                    return;
                }

                // With interleaved alpha beside n channels, JxrDecApp leaves the alpha samples unwritten.
                if (details.PixelFormat.EndsWith("ChannelsAlpha", StringComparison.Ordinal) && details.AlphaStorage == JpegXrAlphaStorage.Interleaved)
                {
                    reference = reference.First(reference.Channels - 1);
                }

                // JxrDecApp writes CMYKDIRECT's first coded channel only, which T.832 makes black (Table 187).
                if (details.PixelFormat.Contains("CMYKDIRECT", StringComparison.Ordinal))
                {
                    string? black = DirectBlack(data, reference);
                    if (black is null)
                    {
                        partial.AddOrUpdate(details.PixelFormat, 1, (_, n) => n + 1);
                    }
                    else
                    {
                        failures.Add($"{name} ({details.PixelFormat}): {black}");
                    }

                    return;
                }

                string? difference = JpegXrReference.Compare(decoded, reference, details, out int compared, out int channels)
                    ?? Samples(data, reference);
                if (difference is not null)
                {
                    failures.Add($"{name} ({details.PixelFormat}): {difference}");
                }
                else if (compared < channels)
                {
                    partial.AddOrUpdate(details.PixelFormat, 1, (_, n) => n + 1);
                }
                else
                {
                    Interlocked.Increment(ref same);
                }
            }
            catch (UnsupportedFormatException e)
            {
                refused.Add($"{name}: {e.Message}");
            }
            catch (Exception e)
            {
                failures.Add($"{name}: {e.GetType().Name}: {e.Message}");
            }
        });

        ITestOutputHelper output = TestContext.Current.TestOutputHelper!;
        output.WriteLine($"{same} identical, {failures.Count} different, {partial.Values.Sum()} identical in the channels the reference has, {withoutReference.Count} decoded without a reference, {refused.Count} refused.");
        foreach ((string format, int count) in partial.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            output.WriteLine($"partial: {count} {format}");
        }

        foreach (string line in withoutReference.Order(StringComparer.Ordinal).Take(50))
        {
            output.WriteLine($"no reference: {line}");
        }

        foreach (string line in refused.Order(StringComparer.Ordinal).Take(50))
        {
            output.WriteLine($"refused: {line}");
        }

        Assert.True(failures.IsEmpty, $"{same} identical, {failures.Count} different:\n{string.Join('\n', failures.Order(StringComparer.Ordinal).Take(400))}");
    }

    private static string? DirectBlack(byte[] data, JpegXrReference reference)
    {
        SampleImage image = SampleImage.Load(data, Context);
        ReadOnlySpan<int> samples = image.Samples.Span;
        for (int i = 0; i < image.Width * image.Height; i++)
        {
            int actual = samples[(i * image.Components.Count) + 3];
            if (actual != reference.Samples[i * reference.Channels])
            {
                return $"black at {i % image.Width},{i / image.Width}: {actual} for {reference.Samples[i * reference.Channels]}";
            }
        }

        return null;
    }

    // The stored samples of integer formats, channel for channel as far as the reference has them.
    private static string? Samples(byte[] data, JpegXrReference reference)
    {
        SampleImage image;
        try
        {
            image = SampleImage.Load(data, Context);
        }
        catch (NotSupportedException)
        {
            return null;
        }

        if ((image.Width, image.Height) != (reference.Width, reference.Height))
        {
            return $"samples are {image.Width}x{image.Height}";
        }

        int channels = image.Components.Count;
        int shared = Math.Min(channels, reference.Channels);
        ReadOnlySpan<int> samples = image.Samples.Span;
        for (int i = 0; i < image.Width * image.Height; i++)
        {
            for (int c = 0; c < shared; c++)
            {
                int expected = (int)reference.Samples[(i * reference.Channels) + c];
                if (samples[(i * channels) + c] != expected)
                {
                    return $"stored sample {c} at {i % image.Width},{i / image.Width}: {samples[(i * channels) + c]} for {expected}";
                }
            }
        }

        return null;
    }
}
