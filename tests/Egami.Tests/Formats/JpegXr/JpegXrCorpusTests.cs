using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

using Egami.Formats.JpegXr;
using Egami.Pixels;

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
            .Select(file => (file, Path.Combine(root, Path.GetFileName(Path.GetDirectoryName(file))!, Path.GetFileName(file).Split('.')[0] + ".tif"))));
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
        ConcurrentDictionary<string, int> skipped = [];
        int same = 0;
        int withoutReference = 0;
        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 2 }, one =>
        {
            string name = Path.GetFileName(one.File);
            if (!File.Exists(one.Reference))
            {
                Interlocked.Increment(ref withoutReference);
                return;
            }

            try
            {
                using Raster decoded = Raster.Load(File.ReadAllBytes(one.File));
                string? difference = Difference(decoded, one.Reference);
                if (difference is null)
                {
                    Interlocked.Increment(ref same);
                }
                else
                {
                    failures.Add($"{name}: {difference}");
                }
            }
            catch (UnsupportedFormatException e)
            {
                skipped.AddOrUpdate(e.Message, 1, (_, n) => n + 1);
            }
            catch (Exception e)
            {
                failures.Add($"{name}: {e.GetType().Name}: {e.Message}");
            }
        });

        TestContext.Current.TestOutputHelper!.WriteLine($"{same} identical, {failures.Count} different, {withoutReference} without a reference.");
        foreach ((string reason, int count) in skipped.OrderByDescending(s => s.Value))
        {
            TestContext.Current.TestOutputHelper!.WriteLine($"{count} skipped: {reason}");
        }

        Assert.True(failures.IsEmpty, $"{same} identical, {failures.Count} different:\n{string.Join('\n', failures.Order(StringComparer.Ordinal).Take(400))}");
    }

    private static string? Difference(Raster decoded, string reference) => decoded switch
    {
        Raster<Gray8> raster => Difference(raster, reference),
        Raster<Gray16> raster => Difference(raster, reference),
        Raster<Rgb8> raster => Difference(raster, reference),
        Raster<Rgba8> raster => Difference(raster, reference),
        Raster<Rgb16> raster => Difference(raster, reference),
        Raster<Rgba16> raster => Difference(raster, reference),
        _ => $"decoded as {decoded.GetType().GenericTypeArguments[0].Name}",
    };

    // For 32bppBGR, JxrDecApp writes four bytes a pixel (blue, green, red, padding) but says the TIFF has three samples.
    private static Raster<TPixel> Reference<TPixel>(byte[] tiff)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        Dictionary<int, int> tags = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(ifd)); i++)
        {
            ReadOnlySpan<byte> entry = tiff.AsSpan(ifd + 2 + (12 * i), 12);
            tags[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
        }

        int width = tags[256];
        int height = tags[257];
        if (tags.TryGetValue(338, out int extra) && (extra & 0xFFFF) == 1)
        {
            return Straight<TPixel>(tiff, ifd);
        }

        if ((tags[277] & 0xFFFF) != 3 || tags[279] != width * height * 4)
        {
            return Raster.Load<TPixel>(tiff);
        }

        Raster<TPixel> raster = Raster.Create<TPixel>(width, height);
        Rgb8[] pixels = new Rgb8[width];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = tiff.AsSpan(tags[273] + (y * width * 4), width * 4);
            for (int x = 0; x < width; x++)
            {
                pixels[x] = new Rgb8(row[(x * 4) + 2], row[(x * 4) + 1], row[x * 4]);
            }

            PixelConvert.Convert<Rgb8, TPixel>(pixels, raster.Row(y));
        }

        return raster;
    }

    // JxrDecApp keeps premultiplied pixels as stored. Egami's TIFF reader and its JPEG XR reader round a tie differently
    // when they divide by alpha, so the division here is the JPEG XR reader's: half up.
    private static Raster<TPixel> Straight<TPixel>(byte[] tiff, int ifd)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(ifd)); i++)
        {
            Span<byte> entry = tiff.AsSpan(ifd + 2 + (12 * i), 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry) == 338)
            {
                entry[8] = 2;
            }
        }

        Raster<TPixel> raster = Raster.Load<TPixel>(tiff);
        for (int y = 0; y < raster.Height; y++)
        {
            if (typeof(TPixel) == typeof(Rgba8))
            {
                Span<byte> row = MemoryMarshal.AsBytes(raster.Row(y));
                for (int x = 0; x < row.Length; x += 4)
                {
                    int a = row[x + 3];
                    for (int c = x; c < x + 3; c++)
                    {
                        row[c] = (byte)(a == 0 ? 0 : Math.Min(255, ((row[c] * 510) + a) / (2 * a)));
                    }
                }
            }
            else
            {
                Span<ushort> row = MemoryMarshal.Cast<TPixel, ushort>(raster.Row(y));
                for (int x = 0; x < row.Length; x += 4)
                {
                    long a = row[x + 3];
                    for (int c = x; c < x + 3; c++)
                    {
                        row[c] = (ushort)(a == 0 ? 0 : Math.Min(65535, ((row[c] * 131070L) + a) / (2 * a)));
                    }
                }
            }
        }

        return raster;
    }

    private static string? Difference<TPixel>(Raster<TPixel> decoded, string reference)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // JxrDecApp ignores the container's rotation, as Egami does, but writes no orientation either.
        using Raster<TPixel> expected = Reference<TPixel>(File.ReadAllBytes(reference));
        if ((expected.Width, expected.Height) != (decoded.Width, decoded.Height))
        {
            return $"size {decoded.Width}x{decoded.Height}, expected {expected.Width}x{expected.Height}";
        }

        int count = 0;
        string first = "";
        int most = 0;
        for (int y = 0; y < decoded.Height; y++)
        {
            ReadOnlySpan<byte> a = MemoryMarshal.AsBytes(decoded.Row(y));
            ReadOnlySpan<byte> b = MemoryMarshal.AsBytes(expected.Row(y));
            if (a.SequenceEqual(b))
            {
                continue;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    if (count++ == 0)
                    {
                        int size = a.Length / decoded.Width;
                        first = $"first at {i / size},{y} byte {i % size}: {a[i]} for {b[i]}";
                    }

                    most = Math.Max(most, Math.Abs(a[i] - b[i]));
                }
            }
        }

        return count == 0 ? null : $"{typeof(TPixel).Name}: {count} bytes differ by up to {most}, {first}";
    }
}
