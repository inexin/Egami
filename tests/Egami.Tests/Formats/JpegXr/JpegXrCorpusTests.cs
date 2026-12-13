using System.Collections.Concurrent;

using Egami.Formats;
using Egami.Formats.JpegXr;

using static Egami.Tests.Formats.JpegXr.JpegXrReference;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>
/// Decodes against jxrlib's JxrDecApp on a corpus that is not in the repository: set EGAMI_JPEGXR_CORPUS to egami-compare's
/// .corpus/jpegxr folder. Images in forms Egami does not decode yet are counted and skipped.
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
                using Raster decoded = Raster.Load(data);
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
        SampleImage image = SampleImage.Load(data);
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
            image = SampleImage.Load(data);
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
