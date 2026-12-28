using Egami.Formats.Avif;
using Egami.Formats.Heif;
using Egami.Pixels;
using Egami.Streaming;
using Egami.Tests.Formats.Heif;

namespace Egami.Tests.Formats.Avif;

/// <summary>A layered item's frames, extents and layer format are checked, loaded whole and while its bytes arrive.</summary>
public class AvifLayerLimitTests
{
    private static readonly string Corpus = Path.Combine(AppContext.BaseDirectory, "images", "avif");

    /// <summary>duck-layered-3.avif's item, rebuilt with a property changed and, if given, other data and extents.</summary>
    private static byte[] Layered(Func<string, byte[], byte[]>? change = null, int copies = 1, Func<long, int, (long, long)[]>? extents = null)
    {
        (byte[] data, byte[][] properties) = TestHeif.Primary(File.ReadAllBytes(Path.Combine(Corpus, "duck-layered-3.avif")));
        byte[] all = [.. Enumerable.Range(0, copies).SelectMany(_ => data)];
        properties = [.. properties.Select(p => change?.Invoke(System.Text.Encoding.ASCII.GetString(p, 4, 4), [.. p]) ?? p)];
        TestHeif.Item item = new(1, "av01", all, [.. Enumerable.Range(1, properties.Length)])
        {
            Extents = extents is null ? null : at => extents(at, all.Length),
        };
        return TestHeif.Build([item], properties, 1);
    }

    /// <summary>Zeroes the layer sizes, so the whole item is one range.</summary>
    private static byte[] OneRange(string type, byte[] box) => type == "a1lx" ? HeifWriter.Box("a1lx", new byte[7]) : box;

    private static void Arrive(RasterDecoder decoder, byte[] file)
    {
        decoder.Append(file);
        decoder.EndOfInput();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void ALayeredItemWithoutItsLayerIndexGivesTheLayerAskedFor(int? lsel)
    {
        string path = Path.Combine(Corpus, "duck-layered-3.avif");
        (byte[] data, byte[][] properties) = TestHeif.Primary(File.ReadAllBytes(path));
        properties = [.. properties.Where(p => System.Text.Encoding.ASCII.GetString(p, 4, 4) is not ("a1lx" or "lsel"))];
        if (lsel is int id)
        {
            properties = [.. properties, HeifWriter.Box("lsel", [0, (byte)id])];
        }

        byte[] file = TestHeif.Build([new TestHeif.Item(1, "av01", data, [.. Enumerable.Range(1, properties.Length)])], properties, 1);

        using Raster<Rgb8> expected = Raster.Load<Rgb8>(path, options: new AvifReaderOptions { Layer = lsel });
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.Equal((expected.Width, expected.Height), (loaded.Width, loaded.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Frames[0].Row(y).SequenceEqual(loaded.Frames[0].Row(y)), $"Row {y} differs.");
        }
    }

    [Fact]
    public void ALayeredItemShowsAtMostFourFrames()
    {
        using Raster whole = Raster.Load(Layered(OneRange));
        byte[] file = Layered(OneRange, copies: 2);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file));
        Assert.Contains("more than 4 frames", e.Message);
        e = Assert.Throws<CorruptDataException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.OpenIncremental();
            Arrive(decoder, file);
            using Raster<Rgb8> preview = Raster.Create<Rgb8>(decoder.Info.Width, decoder.Info.Height);
            decoder.RenderPreview(preview);
        });
        Assert.Contains("more than 4 frames", e.Message);
    }

    [Fact]
    public void APreviewRefusesALayerOfAnotherDepthThanTheConfiguration()
    {
        // av1C's high_bitdepth bit claims 10 bits over 8-bit layers.
        byte[] file = Layered((type, box) =>
        {
            if (type == "av1C")
            {
                box[10] |= 0x40;
            }

            return box;
        });
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        decoder.Append(file);
        Assert.True(decoder.HeaderRead);
        using Raster<Rgb8> preview = Raster.Create<Rgb8>(decoder.Info.Width, decoder.Info.Height);

        Assert.Throws<CorruptDataException>(() => decoder.RenderPreview(preview));
    }

    [Fact]
    public void ExtentsAddingUpPastTheNumberRangeDoNotOverflow()
    {
        byte[] file = Layered(extents: (at, _) => [(at, 0x7000_0000_0000_0000), (at, 0x7000_0000_0000_0000)]);

        Assert.ThrowsAny<EgamiException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.OpenIncremental();
            Arrive(decoder, file);
        });
    }

    [Fact]
    public void AnArrivingFileAllocatesNothingForWhereTheFileSaysTheRestLies()
    {
        byte[] file = Layered(extents: (at, length) => [(at, length), (64 << 20, 1)]);
        using RasterDecoder decoder = RasterDecoder.OpenIncremental(context: EgamiContext.Default with { MaxParallelism = 1 });
        long before = GC.GetAllocatedBytesForCurrentThread();

        decoder.Append(file);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(decoder.HeaderRead);
        Assert.True(allocated < 16L << 20, $"{allocated} bytes allocated");
    }

    [Fact]
    public void AnArrivingFileCountsNoByteTwice()
    {
        // A thousand extents over the same 10,000 bytes, and a first layer of 4 MB, which the file does not hold.
        byte[] large = HeifWriter.Box("a1lx", [1, 0x00, 0x3D, 0x09, 0x00, 0, 0, 0, 0, 0, 0, 0, 0]);
        (byte[] data, byte[][] properties) = TestHeif.Primary(File.ReadAllBytes(Path.Combine(Corpus, "duck-layered-3.avif")));
        properties = [.. properties.Select(p => System.Text.Encoding.ASCII.GetString(p, 4, 4) == "a1lx" ? large : p)];
        TestHeif.Item item = new(1, "av01", [.. data, .. new byte[10_000]], [.. Enumerable.Range(1, properties.Length)])
        {
            Extents = at => [.. Enumerable.Repeat((at, 10_000L), 1_000)],
        };
        byte[] file = TestHeif.Build([item], properties, 1);
        using RasterDecoder decoder = RasterDecoder.OpenIncremental(context: EgamiContext.Default with { MaxParallelism = 1 });
        long before = GC.GetAllocatedBytesForCurrentThread();

        decoder.Append(file);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(decoder.HeaderRead);
        Assert.True(allocated < 2_000_000, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOddSizedGridLoadsAtItsOwnSize(bool alpha)
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(151, 101, new Rgba8(200, 100, 50, alpha ? (byte)128 : (byte)255));
        using MemoryStream file = new();
        source.Save(file, AvifFormat.Info, new AvifWriterOptions { GridTileSize = new Size(64, 64), Effort = 0 });

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file.ToArray());

        Assert.Equal((151, 101), (loaded.Width, loaded.Height));
        Assert.Equal((151, 101), (Raster.Probe(file.ToArray()).Width, Raster.Probe(file.ToArray()).Height));
    }
}
