using System.Text;

using Egami.Formats;
using Egami.Formats.Avif;
using Egami.Formats.Heif;
using Egami.Pixels;

namespace Egami.Tests.Formats.Heif;

/// <summary>What a HEIF file may claim is held to its own size and to the safety limits before anything is allocated or decoded.</summary>
public class HeifLimitTests
{
    private static readonly int[] Primary = [1];

    private static EgamiContext Limited(SafetyLimits limits) => EgamiContext.Default with { Limits = limits, MaxParallelism = 1 };

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void AGridDescriptionIsReadToItsOwnLengthOnly()
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        byte[] grid = TestHeif.Grid(1, 1, 64, 64);
        TestHeif.Item described = new(2, "grid", grid, [1])
        {
            // The description, then 4,000 more extents over the whole file.
            Extents = at => [(at, grid.Length), .. Enumerable.Repeat((0L, 0L), 4000)],
        };
        byte[] file = TestHeif.Build([new(1, "av01", data, [1, 2, 3]), described], properties, 2, [("dimg", 2, [1])]);

        long allocated = Allocated(() => Raster.Probe(file));
        Assert.True(allocated < 2_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public void AnItemsExtentsMayNotAddUpToMoreThanTheFile()
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        TestHeif.Item item = new(1, "av01", data, [1, 2, 3])
        {
            Extents = at => [(at, data.Length), (0, 0)],
        };
        byte[] file = TestHeif.Build([item], properties, 1);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file));
        Assert.Contains("extents add up", e.Message);
    }

    [Theory]
    [InlineData("application/rdf+xml")]
    [InlineData(null)]
    public void MetadataItemsAreHeldToTheMetadataLimit(string? contentType)
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        byte[] metadata = contentType is null ? [0, 0, 0, 0, .. "II*\0\x08\0\0\0\0\0"u8, .. new byte[3000]] : Encoding.ASCII.GetBytes(new string('x', 3000));
        TestHeif.Item extra = new(2, contentType is null ? "Exif" : "mime", metadata, []) { ContentType = contentType };
        byte[] file = TestHeif.Build([new(1, "av01", data, [1, 2, 3]), extra], properties, 1, [("cdsc", 2, [1])]);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, Limited(new SafetyLimits { MaxMetadataBytes = 1000 })));
        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
    }

    [Fact]
    public void AnAuxiliaryTypeIsDecodedOnceHoweverOftenItIsNamed()
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        byte[] auxC = HeifWriter.AuxiliaryType(new string('a', 40_000));
        int named = properties.Length + 1;
        List<TestHeif.Item> items = [new(1, "av01", data, [1, 2, 3])];
        items.AddRange(Enumerable.Range(2, 20).Select(id => new TestHeif.Item(id, "av01", data, [.. Enumerable.Repeat(named, 120)])));
        byte[] file = TestHeif.Build(items, [.. properties, auxC], 1, [.. Enumerable.Range(2, 20).Select(id => ("auxl", id, Primary))]);

        long allocated = Allocated(() => Raster.Probe(file));
        Assert.True(allocated < 3_000_000, $"{allocated} bytes allocated");
        allocated = Allocated(() => AvifImage.Items(AvifFile.Open(HeifFile.Parse(file, "AVIF"))));
        Assert.True(allocated < 3_000_000, $"{allocated} bytes allocated");
    }

    /// <summary>A grid of 255 rows and 256 columns of one 256 x 256 item: more output pixels than a signed 32-bit count holds.</summary>
    private static byte[] HugeGrid(bool alpha)
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(256, 256);
        byte[] auxC = HeifWriter.AuxiliaryType(AvifProperties.AlphaUrn);
        int[] to = [.. Enumerable.Repeat(1, 255 * 256)];
        TestHeif.Item grid = new(2, "grid", TestHeif.Grid(255, 256, 65_536, 65_280), alpha ? [properties.Length + 1] : []);
        (string, int, int[])[] references = alpha ? [("dimg", 2, to), ("auxl", 2, [1])] : [("dimg", 2, to)];
        return TestHeif.Build([new(1, "av01", data, [1, 2, 3]), grid], [.. properties, auxC], 1, references);
    }

    [Fact]
    public void AnAlphaGridOfAnotherSizeIsRefusedBeforeItDecodes()
    {
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(HugeGrid(alpha: true), Limited(new SafetyLimits())));
        Assert.Contains("alpha image", e.Message);
    }

    [Fact]
    public void AGridReadOnItsOwnIsHeldToTheLimits()
    {
        using MemoryStream file = new(HugeGrid(alpha: false));
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => AvifImage.ReadItem(file, 2, context: Limited(new SafetyLimits())));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    /// <summary>An overlay of the 64 x 64 items given (by id, from 1), each at its offset.</summary>
    private static byte[] Overlay(int width, int height, int items, (int Item, int X, int Y)[] layers, byte[]? clap = null, byte[]? damaged = null)
    {
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        List<byte> overlay = [0, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. TestHeif.U32(width), .. TestHeif.U32(height)];
        foreach ((_, int x, int y) in layers)
        {
            overlay.AddRange([.. TestHeif.U32(x), .. TestHeif.U32(y)]);
        }

        List<byte[]> all = [.. properties, TestHeif.Size(width, height)];
        List<int> own = [all.Count];
        if (clap is not null)
        {
            all.Add(clap);
            own.Add(all.Count);
        }

        int id = items + 1;
        List<TestHeif.Item> list = [.. Enumerable.Range(1, items).Select(i => new TestHeif.Item(i, "av01", i == items && damaged is not null ? damaged : data, [1, 2, 3]))];
        list.Add(new(id, "iovl", [.. overlay], [.. own]));
        return TestHeif.Build(list, all, id, [("dimg", id, [.. layers.Select(l => l.Item)])]);
    }

    [Fact]
    public void AnOverlayCanvasBehindASmallCleanApertureIsHeldToTheLimits()
    {
        byte[] one = [.. TestHeif.U32(1), .. TestHeif.U32(1)];
        byte[] clap = HeifWriter.Box("clap", one, one, TestHeif.U32(1), TestHeif.U32(2), TestHeif.U32(1), TestHeif.U32(2));
        // A canvas whose size in bytes, counted in 64 bits, comes round to a small number.
        byte[] file = Overlay(1_518_500_000, 1_518_500_000, 1, [(1, 0, 0)], clap);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file));
    }

    [Fact]
    public void AnOverlayDecodesOnlyWhatReachesItsCanvas()
    {
        byte[] file = Overlay(64, 64, 2, [(1, 0, 0), (2, 64, 0), (2, -64, 0), (2, 0, 1000)], damaged: new byte[16]);

        using Raster raster = Raster.Load(file);
        Assert.Equal((64, 64), (raster.Width, raster.Height));
    }

    [Fact]
    public void AnOverlayUsesARepeatedLayersPlanesAgain()
    {
        byte[] file = Overlay(64, 64, 1, [.. Enumerable.Range(0, 500).Select(i => (1, 63, 63))]);

        long allocated = Allocated(() => Raster.Load(file, Limited(new SafetyLimits())).Dispose());
        Assert.True(allocated < 4_000_000, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void AnOverlaysWorkIsHeldToTheLimits(int items)
    {
        // Two items in turn decode 12 layers; one item drawn 12 times over the whole canvas draws as much.
        byte[] file = Overlay(64, 64, items, [.. Enumerable.Range(0, 12).Select(i => ((i % items) + 1, 0, 0))]);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, Limited(new SafetyLimits { MaxPixels = 64 * 64 })));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOverlayCountsThePictureALayerDecodesTo(bool alpha)
    {
        // Two items in turn, each a 128 x 128 picture that states 1 x 1: what is decoded passes four times MaxPixels.
        (byte[] data, byte[][] properties) = TestHeif.Coded(128, 128);
        byte[] auxC = HeifWriter.AuxiliaryType(AvifProperties.AlphaUrn);
        List<byte[]> all = [TestHeif.Size(1, 1), properties[1], properties[2], properties[3], auxC, TestHeif.Size(128, 128)];
        byte[] overlay = [0, 0, .. new byte[8], .. TestHeif.U16(1), .. TestHeif.U16(1), .. new byte[4 * 12]];
        List<TestHeif.Item> items = [new(1, "av01", data, [1, 2, 3]), new(2, "av01", data, [1, 2, 3]), new(3, "iovl", overlay, [1])];
        List<(string, int, int[])> references = [("dimg", 3, [.. Enumerable.Range(0, 12).Select(i => (i % 2) + 1)])];
        if (alpha)
        {
            items.Add(new(4, "av01", data, [6, 2, 3, 5]));
            references.AddRange([("auxl", 4, [1]), ("auxl", 4, [2])]);
        }

        byte[] file = TestHeif.Build(items, all, 3, references);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, Limited(new SafetyLimits { MaxPixels = 128 * 128 })));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Theory]
    [InlineData(64, "lies outside")]
    [InlineData(128, "differ")]
    public void AGridThatCannotBeAssembledStopsDecoding(int second, string message)
    {
        // Cells after the two that show the fault are damaged: decoding one of them would report that instead.
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        (byte[] other, byte[][] otherProperties) = TestHeif.Coded(second, second);
        int width = second == 64 ? 64 : 512;
        byte[] grid = TestHeif.Grid(1, 8, width, 64);
        byte[] file = TestHeif.Build(
            [
                new(1, "av01", data, [1, 2, 3]), new(2, "av01", other, [4, 5, 6]), new(3, "av01", new byte[16], [1, 2, 3]),
                new(4, "grid", grid, [7]),
            ],
            [properties[0], properties[1], properties[2], otherProperties[0], otherProperties[1], otherProperties[2], TestHeif.Size(width, 64)],
            4, [("dimg", 4, [1, 2, 3, 3, 3, 3, 3, 3])]);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file, Limited(new SafetyLimits())));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void AGridCountsWhatItsCellsDecodeTo()
    {
        // One column of 128 x 128 cells shown 2 wide: the fifth passes four times MaxPixels, and none after it is decoded.
        (byte[] data, byte[][] properties) = TestHeif.Coded(128, 128);
        List<byte[]> all = [.. properties, TestHeif.Size(2, 1024)];
        List<TestHeif.Item> items = [new(1, "av01", data, [1, 2, 3]), new(2, "av01", new byte[16], [1, 2, 3]), new(3, "grid", TestHeif.Grid(8, 1, 2, 1024), [5])];
        byte[] file = TestHeif.Build(items, all, 3, [("dimg", 3, [1, 1, 1, 1, 1, 2, 2, 2])]);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, Limited(new SafetyLimits { MaxPixels = 128 * 128 })));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Fact]
    public void AnOverlayCountsWhatALayersAlphaDecodesTo()
    {
        // Two 64 x 64 layers in turn share an alpha grid whose two 256 x 32 cells hold four times what it shows.
        (byte[] data, byte[][] properties) = TestHeif.Coded(64, 64);
        (byte[] cell, byte[][] cellProperties) = TestHeif.Coded(256, 32);
        byte[] auxC = HeifWriter.AuxiliaryType(AvifProperties.AlphaUrn);
        byte[] overlay = [0, 0, .. new byte[8], .. TestHeif.U16(64), .. TestHeif.U16(64), .. new byte[4 * 6]];
        List<TestHeif.Item> items =
        [
            new(1, "av01", data, [1, 2, 3]), new(2, "av01", data, [1, 2, 3]), new(3, "iovl", overlay, [8]),
            new(4, "grid", TestHeif.Grid(2, 1, 64, 64), [8, 9]), new(5, "av01", cell, [5, 6, 7]),
        ];
        byte[] file = TestHeif.Build(
            items, [.. properties, .. cellProperties.Take(3), TestHeif.Size(64, 64), auxC], 3,
            [("dimg", 3, [1, 2, 1, 2, 1, 2]), ("dimg", 4, [5, 5]), ("auxl", 4, [1]), ("auxl", 4, [2])]);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, Limited(new SafetyLimits { MaxPixels = 128 * 128 })));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    private static byte[] Configuration() => TestHeif.Coded(64, 64).Properties[2];

    [Fact]
    public void TheTracksShareOneBudgetOfSamples()
    {
        byte[] config = Configuration();
        byte[][] table = [TestHeif.Sizes(1, uint.MaxValue), TestHeif.OneChunk(uint.MaxValue), TestHeif.Chunk(0)];
        byte[] file = TestHeif.Sequence("avis", TestHeif.Track(1, "av01", config, table), TestHeif.Track(2, "av01", config, table));

        Assert.Throws<CorruptDataException>(() => HeifTracks.Read(HeifFile.Parse(file, "AVIF")));
    }

    [Fact]
    public void ASampleTableHasOneSizeBox()
    {
        byte[] file = TestHeif.Sequence("avis", TestHeif.Track(1, "av01", Configuration(), TestHeif.Sizes(100, 1), TestHeif.Sizes(100, 1), TestHeif.Chunk(0)));

        Assert.Throws<CorruptDataException>(() => HeifTracks.Read(HeifFile.Parse(file, "AVIF")));
    }

    [Fact]
    public void ASampleAtTheEndOfTheOffsetRangeLiesPastTheFile()
    {
        byte[] file = TestHeif.Sequence("avis", TestHeif.Track(1, "av01", Configuration(), TestHeif.Sizes(100, 1), TestHeif.OneChunk(1), TestHeif.Chunk(long.MaxValue)));

        Assert.Throws<CorruptDataException>(() => Raster.Load(file));
    }
}
