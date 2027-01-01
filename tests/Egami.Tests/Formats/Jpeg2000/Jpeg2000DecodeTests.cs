using System.Numerics;

using Egami.Formats;
using Egami.Formats.Jpeg2000;
using Egami.Pixels;

using static Egami.Tests.Formats.Jpeg2000.J2kTestData;

namespace Egami.Tests.Formats.Jpeg2000;

/// <summary>Decoding edges: deep samples and code-blocks, tile headers, packed headers, regions, strict reads and metadata.</summary>
public class Jpeg2000DecodeTests
{
    [Theory]
    [InlineData(26, false)]
    [InlineData(27, true)]
    [InlineData(29, false)]
    [InlineData(30, false)]
    [InlineData(30, true)]
    public void DeepLossyRowsStayInRangeAndRoundTheSameEverywhere(int precision, bool isSigned)
    {
        int shift = isSigned ? 0 : 1 << (precision - 1);
        int min = isSigned ? -(1 << (precision - 1)) : 0;
        int max = isSigned ? (1 << (precision - 1)) - 1 : (int)((1L << precision) - 1);
        float[] values = [1e12f, -1e12f, max - shift, 1, 3.5f, -2.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, min - shift, 0];

        // One longer than whole vectors by each amount, so every value is converted in the vectors and in the tail.
        for (int length = 1; length <= (2 * Vector<int>.Count) + values.Length; length++)
        {
            float[] source = [.. Enumerable.Range(0, length).Select(i => values[(i + length) % values.Length])];
            int[] target = new int[length];

            J2kDecoder.StoreRow(source, target, shift, min, max);

            int[] expected = [.. source.Select(v => (int)Math.Clamp((float.IsNaN(v) ? 0 : (long)MathF.Round(Math.Clamp(v, -2e9f, 2e9f))) + shift, min, max))];
            Assert.Equal(expected, target);
        }
    }

    [Theory]
    [InlineData(32767, false, 65535)]
    [InlineData(20000, true, 12768)]
    public void ARegionOfInterestBlockOfMoreThanThirtyBitPlanesDecodes(int value, bool negative, int expected)
    {
        // 17 magnitude planes and a region of interest shift of 19: the region's coefficient is coded in 34 planes.
        (int passes, byte[] block) = OneSample((long)value << 19, negative, 34);
        byte[] data = Codestream(1, 1, precision: 16, qcd: Qcd(2, 16), main: Marker(0x5E, [0, 0, 19]), tileParts: [TilePart(0, data: Packet((2, passes, block)))]);

        using Raster<Gray16> raster = Raster.Load<Gray16>(data);

        Assert.Equal(expected, raster.GetPixel(0, 0).L);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThirtyBitLosslessHighBandsDecodeExactly(bool highThroughput)
    {
        // A checkerboard of black and white at 30 bits: its only nonzero coefficient, in the HH band, takes 31 bit-planes.
        const long High = (1L << 31) - 2;
        (int Passes, byte[] Data) block = highThroughput ? (1, OneHtSample(High, negative: true)) : OneSample(High, negative: true, 31);
        int guard = highThroughput ? 1 : 3;
        int zeroPlanes = highThroughput ? 30 : 2;
        byte[] data = Codestream(2, 2, precision: 30, levels: 1, blockStyle: highThroughput ? 0x40 : 0, qcd: Qcd(guard, 30, 31, 31, 31),
            tileParts: [TilePart(0, data: [0, .. Packet(null, null, (zeroPlanes, block.Passes, block.Data))])]);

        SampleImage samples = SampleImage.Load(data);

        const int White = (1 << 30) - 1;
        Assert.Equal(new[] { 0, White }, samples.Row(0).ToArray());
        Assert.Equal(new[] { White, 0 }, samples.Row(1).ToArray());
        Assert.Empty(samples.Metadata.Warnings);
    }

    [Fact]
    public void AFileCutInsideATileHeaderMarkerKeepsTheEarlierTiles()
    {
        byte[] comment = Marker(0x64, [0, 1, .. new byte[40]]);
        byte[] whole = Codestream(2, 1, tileWidth: 1, tileParts: [TilePart(0, data: [0]), TilePart(1, comment, [0])]);
        byte[] cut = whole[..^25];

        using Raster<Gray8> raster = Raster.Load<Gray8>(cut);

        Assert.Equal(128, raster.GetPixel(0, 0).L);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Jpeg2000.Truncated");
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(cut, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        Assert.True(e.IsTruncation);
    }

    [Fact]
    public void PackedHeaderSegmentsAreJoinedByTheirIndex()
    {
        // PPM: one tile-part's two header bytes, the segment with index 1 first.
        byte[] ppm = [.. Marker(0x60, [1, 0xBB]), .. Marker(0x60, [0, 0, 0, 0, 2, 0xAA])];
        J2kCodestream main = J2kCodestream.Parse(Codestream(1, 1, main: ppm), SafetyLimits.Default);
        main.SplitPackedHeaders();

        Assert.Equal(new byte[] { 0xAA, 0xBB }, main.Tiles[0]!.PacketHeaders.SelectMany(h => h.ToArray()));

        byte[] ppt = [.. Marker(0x61, [2, 0xCC]), .. Marker(0x61, [0, 0xAA]), .. Marker(0x61, [1, 0xBB])];
        J2kCodestream tile = J2kCodestream.Parse(Codestream(1, 1, tileParts: [TilePart(0, ppt)]), SafetyLimits.Default);

        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, tile.Tiles[0]!.PacketHeaders.SelectMany(h => h.ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReducedLoadKeepsToTheLevelsATileHeaderGives(bool component)
    {
        byte[] fewer = component ? Marker(0x53, [0, 0, 0, 4, 4, 0, 1]) : Cod(0);
        byte[] data = Codestream(64, 64, tileWidth: 32, levels: 2, tileParts: [TilePart(0, data: [0, 0, 0]), TilePart(1, fewer, [0])]);

        using Raster<Gray8> small = Raster.Load<Gray8>(data, options: new ReaderOptions { MinimumSize = new Size(16, 16) });

        Assert.Equal((16, 16), (small.Width, small.Height));
        Assert.Equal(128, small.GetPixel(15, 15).L);
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(2, 14)]
    public void ARegionPastTheEdgesIsClippedToTheImage(int corner, int size)
    {
        byte[] data = Codestream(16, 16, levels: 1, tileParts: [TilePart(0, data: [0, 0])]);
        Rect region = new(corner, corner, int.MaxValue, int.MaxValue);

        using Raster<Gray8> raster = Raster.Load<Gray8>(data, options: new ReaderOptions { Region = region });
        using Raster<Gray8> half = Raster.Load<Gray8>(data, options: new ReaderOptions { Region = region, MinimumSize = new Size(4, 4) });

        Assert.Equal((size, size), (raster.Width, raster.Height));
        Assert.Equal(128, raster.GetPixel(size - 1, size - 1).L);
        Assert.Equal(128, half.GetPixel(half.Width - 1, half.Height - 1).L);
    }

    [Fact]
    public void AStrictStreamedReadOfSubsampledSyccFailsWhenATileEndsEarly()
    {
        byte[] file = Sycc420(16, 16, Codestream(16, 16, [(1, 1), (2, 2), (2, 2)]));
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict, Region = new Rect(0, 0, 8, 8) };

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: strict));

        Assert.True(e.IsTruncation);
        using Raster lenient = Raster.Load(file, options: new ReaderOptions { Region = new Rect(0, 0, 8, 8) });
        Assert.Equal((8, 8), (lenient.Width, lenient.Height));
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(0, 9)]
    [InlineData(9, 9)]
    public void ASubsampledSyccRegionStartingAtATileBoundaryMatchesTheWholeImage(int x, int y)
    {
        byte[] file = Sycc420(32, 32, Codestream(32, 32, [(1, 1), (2, 2), (2, 2)], tileWidth: 9, tileHeight: 9));
        using Raster<Rgb8> whole = Raster.Load<Rgb8>(file);

        using Raster<Rgb8> region = Raster.Load<Rgb8>(file, options: new ReaderOptions { Region = new Rect(x, y, 12, 12) });

        for (int row = 0; row < region.Height; row++)
        {
            Assert.True(region.Row(row).SequenceEqual(whole.Row(y + row).Slice(x, region.Width)), $"Row {row} differs.");
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManySubsampledComponentsOverManyTileRowsAreProbedQuickly()
    {
        byte[] file = Codestream(1, 65_535, [.. Enumerable.Repeat((1, 2), 4096)], tileWidth: 1, tileHeight: 2, tileParts: [TilePart(0)]);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        RasterInfo info = Raster.Probe(file);

        Assert.Equal((1, 65_535), (info.Width, info.Height));
        Assert.True(watch.Elapsed.TotalSeconds < 2, $"{watch.Elapsed}");
    }

    [Fact]
    public void AStrictReadFailsOnATileWithNoData()
    {
        // Two tiles side by side, the second with no tile-part.
        byte[] data = Codestream(2, 1, tileWidth: 1, tileParts: [TilePart(0, data: [0])]);
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };

        Assert.Throws<CorruptDataException>(() => Raster.Load(data, options: strict));
        Assert.Throws<CorruptDataException>(() => Raster.Load(data, options: strict with { Region = new Rect(0, 0, 2, 1) }));
        Assert.Throws<CorruptDataException>(() => SampleImage.Load(data, options: strict));
        Assert.Throws<CorruptDataException>(() => YuvRaster.Load(new MemoryStream(data), options: strict));
        using Raster lenient = Raster.Load(data);
        Assert.Contains(lenient.Metadata.Warnings, w => w.Id == "Jpeg2000.MissingTiles");

        // A region that leaves the missing tile out reads nothing wrong.
        using Raster left = Raster.Load(data, options: strict with { Region = new Rect(0, 0, 1, 1) });

        // Subsampled sYCC streams as the whole image.
        byte[] sycc = Sycc420(32, 16, Codestream(32, 16, [(1, 1), (2, 2), (2, 2)], tileWidth: 16, tileParts: [TilePart(0, data: [0, 0, 0])]));
        Assert.Throws<CorruptDataException>(() => Raster.Load(sycc, options: strict with { Region = new Rect(0, 0, 32, 16) }));
    }

    [Fact]
    public void StreamingSubsampledSyccCountsThePlanesItHolds()
    {
        // Six megabytes of decoded components, as many again of coefficients, and three of pixels.
        byte[] file = Sycc420(1024, 1024, Codestream(1024, 1024, [(1, 1), (2, 2), (2, 2)]));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 8 << 20 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => RasterDecoder.Open(file, context));

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        using RasterDecoder within = RasterDecoder.Open(file);
        Assert.InRange(within.Info.WorkingBytes, 12 << 20, 20 << 20);
    }

    [Theory]
    [InlineData("xmp")]
    [InlineData("icc")]
    [InlineData("comments")]
    public void MetadataAndCommentsCountAgainstTheMetadataLimit(string kind)
    {
        byte[] comment = Marker(0x64, [0, 1, .. Enumerable.Repeat((byte)'a', 1500)]);
        byte[] codestream = Codestream(1, 1, main: kind == "comments" ? [.. comment, .. comment] : null, tileParts: [TilePart(0, data: [0])]);
        byte[] xmp = Box("uuid", [0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8, 0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC, .. new byte[3000]]);
        byte[] data = kind switch
        {
            "xmp" => Jp2(codestream, Color(17), xmp),
            "icc" => Jp2(codestream, Box("colr", [2, 0, 0, .. new byte[3000]])),
            _ => codestream,
        };
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 2000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, context));

        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
        Assert.Throws<LimitExceededException>(() => Raster.ReadMetadata(data, context));
        using Raster within = Raster.Load(data);
    }

    [Fact]
    public void GrayThroughAPaletteHasNoYuvPlanes()
    {
        byte[] codestream = Codestream(4, 4, tileParts: [TilePart(0, data: [0])]);
        byte[] palette = Box("pclr", [1, 0, 1, 7, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i))]);
        byte[] file = Jp2(codestream, [.. Color(17), .. palette, .. Box("cmap", [0, 0, 1, 0])]);

        Assert.Throws<NotSupportedException>(() => YuvRaster.Load(new MemoryStream(file)));
        using Raster<Gray8> raster = Raster.Load<Gray8>(file);
        Assert.Equal(127, raster.GetPixel(0, 0).L);
    }

    [Theory]
    [InlineData(false, "Jpeg2000.Truncated")]
    [InlineData(true, "Jpeg2000.MissingTiles")]
    public void YuvLoadNotesWhatIsMissing(bool missing, string warning)
    {
        byte[] data = Codestream(2, 1, tileWidth: 1, tileParts: missing ? [TilePart(0, data: [0])] : [TilePart(0, data: [0]), TilePart(1)]);

        using YuvRaster planes = YuvRaster.Load(new MemoryStream(data));

        Assert.Contains(planes.Metadata.Warnings, w => w.Id == warning);
    }

    [Fact]
    public void TheStructureLimitCountsEveryComponentsLevels()
    {
        // The first component has no decomposition levels and the other 16,383 have 32: two tiles of them are over the limit
        // that two samples each allow, which is found before either tile is built.
        const int Count = 16384;
        byte[] levels = [.. Enumerable.Range(1, Count - 1).SelectMany(c => Marker(0x53, [(byte)(c >> 8), (byte)c, 0, 32, 4, 4, 0, 1]))];
        byte[] data = Codestream(2, 1, [.. Enumerable.Repeat((1, 1), Count)], tileWidth: 1, qcd: Qcd(2, [.. Enumerable.Repeat(8, 97)]), main: levels);
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };

        long before = GC.GetAllocatedBytesForCurrentThread();
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(data, context));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("tiles and components", e.Message, StringComparison.Ordinal);
        Assert.True(allocated < 64 << 20, $"{allocated} bytes");
    }

    private static byte[] Sycc420(int width, int height, byte[] codestream) =>
        Jp2(codestream, [.. Box("ihdr", [.. BigEndian(height), .. BigEndian(width), 0, 3, 7, 7, 0, 0]), .. Color(18)]);
}
