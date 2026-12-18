using System.Runtime.InteropServices;

using Egami.Formats.Jxl;
using Egami.Pixels;
using Egami.Tests.Formats.Tiff;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// The group pipeline straight into pixels (roadmap 2.4.11, D1, D2 and D7) gives the same pixels as the frame rendered in planes
/// and converted after, bit for bit: on the lossy files of the corpus (alpha, progressive, 16-bit, float, gray, HDR, wide gamut,
/// every EPF setting) and on odd sizes whose groups and seams fall at the frame's edges, in the natural type, as floats and on
/// one thread. A damaged file fails on both.
/// </summary>
public class JxlGroupPipelineTests
{
    private static readonly string Corpus = Path.Combine(AppContext.BaseDirectory, "images", "jxl");

    public static TheoryData<string> Files => [.. Directory.GetFiles(Corpus, "*.jxl").Select(f => Path.GetFileName(f)).Where(f => !f.Contains("lossless", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public void PixelsAreTheSameAsThePlanePath(string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Corpus, file));
        Same(data, file);
    }

    [Theory]
    [InlineData(5, 3)]
    [InlineData(260, 9)]
    [InlineData(257, 300)]
    [InlineData(513, 40)]
    [InlineData(8, 600)]
    public void OddSizesAreTheSameAsThePlanePath(int width, int height)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        uint seed = 7;
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                seed = (seed * 1664525) + 1013904223;
                row[x] = new Rgba8((byte)((x * 7) + (seed >> 28)), (byte)(y * 3), (byte)(seed >> 24), (byte)((x + y) * 5));
            }
        }

        foreach (JxlWriterOptions options in (JxlWriterOptions[])[new() { Distance = 1f, Effort = 7 }, new() { Distance = 2f, Effort = 3, Progressive = true }])
        {
            using MemoryStream stream = new();
            raster.Save(stream, JxlFormat.Info, options);
            Same(stream.ToArray(), $"{width}×{height} {options.Effort}");
        }
    }

    /// <summary>
    /// The tiled restoration filters give the whole-frame filters' planes bit for bit when blocks with a sigma under 0.3, which
    /// the tiles only copy, lie scattered among filtered ones.
    /// </summary>
    [Theory]
    [InlineData(5, 3, 1)]
    [InlineData(61, 45, 2)]
    [InlineData(300, 280, 1)]
    [InlineData(300, 280, 2)]
    [InlineData(531, 140, 3)]
    public void FiltersWithSkippedBlocksAreTheSameAsTheWholeFrame(int width, int height, int iterations)
    {
        JxlFrameHeader frame = new() { LoopFilter = new JxlLoopFilter { EpfIterations = iterations } };
        int blocksX = (width + 7) / 8;
        float[] sigma = new float[blocksX * ((height + 7) / 8)];
        float[][] planes = [new float[width * height], new float[width * height], new float[width * height]];
        uint seed = 11;
        float Next() => (seed = (seed * 1664525) + 1013904223) >> 24;
        for (int i = 0; i < sigma.Length; i++)
        {
            // Half the blocks are skipped, some with exactly the smallest filtered sigma.
            sigma[i] = (int)(Next() % 4) switch { 0 => 0, 1 => 0.29f, 2 => 0.3f, _ => 1 + (Next() / 64) };
        }

        foreach (float[] plane in planes)
        {
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] = Next() / 2048;
            }
        }

        JxlParallel parallel = new(1, CancellationToken.None);
        float[][] tiled = JxlGroupPipeline.Filter([.. planes.Select(p => (float[])p.Clone())], width, height, frame, sigma, blocksX, parallel);
        float[][] whole = [.. planes.Select(p => (float[])p.Clone())];
        JxlFilters.Gaborish(whole, width, height, width, frame.LoopFilter.GaborishWeights, parallel);
        JxlFilters.Epf(whole, width, height, width, frame.LoopFilter, (bx, by) => sigma[(by * blocksX) + bx], parallel);
        for (int c = 0; c < 3; c++)
        {
            Assert.True(MemoryMarshal.AsBytes(whole[c].AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(tiled[c].AsSpan())), $"channel {c}");
        }
    }

    private static void Same(byte[] data, string name)
    {
        JxlGroupPipeline.Disabled = true;
        byte[] expected;
        byte[] expectedFloat;
        try
        {
            using Raster whole = Raster.Load(data);
            using Raster<RgbaF32> wholeFloat = Raster.Load<RgbaF32>(data, options: new JxlReaderOptions { LinearOutput = true });
            expected = TiffReference.Bytes(whole);
            expectedFloat = TiffReference.Bytes(wholeFloat);
        }
        catch (CorruptDataException)
        {
            // A damaged file is damaged on both paths.
            JxlGroupPipeline.Disabled = false;
            Assert.Throws<CorruptDataException>(() => Raster.Load(data).Dispose());
            return;
        }
        finally
        {
            JxlGroupPipeline.Disabled = false;
        }

        using Raster groups = Raster.Load(data);
        using Raster one = Raster.Load(data, EgamiContext.Default with { MaxParallelism = 1 });
        using Raster<RgbaF32> groupsFloat = Raster.Load<RgbaF32>(data, options: new JxlReaderOptions { LinearOutput = true });
        Assert.True(expected.AsSpan().SequenceEqual(TiffReference.Bytes(groups)), name);
        Assert.True(expected.AsSpan().SequenceEqual(TiffReference.Bytes(one)), $"{name}, one thread");
        Assert.True(expectedFloat.AsSpan().SequenceEqual(TiffReference.Bytes(groupsFloat)), $"{name}, linear floats");
    }
}
