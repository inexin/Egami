using System.Buffers.Binary;

using Egami.Formats.Extended.Fits;
using Egami.Pixels;

using static Egami.Formats.Extended.Tests.Fits.FitsFiles;

namespace Egami.Formats.Extended.Tests.Fits;

/// <summary>Damaged and very large FITS headers and tile tables: what is checked and limited.</summary>
public sealed class FitsRobustnessTests
{
    private static readonly FitsReaderOptions Strict = new() { Recovery = RecoveryMode.Strict, Stretch = FitsStretch.None };

    [Fact]
    public void RefusesDataWhosePaddedLengthOverflows()
    {
        byte[] file = Header(Card("SIMPLE", true), Card("BITPIX", 8), Card("NAXIS", 1), Card("NAXIS1", 9223372036854775800L));

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, TestImages.Context));
        Assert.Throws<CorruptDataException>(() => Raster.Probe(new MemoryStream(file), TestImages.Context));
        Assert.Throws<CorruptDataException>(() => FitsFile.Load(new MemoryStream(file)));
    }

    [Theory]
    [InlineData(64, 64, 1L << 50, 1)]
    [InlineData(100, 100, 7, 7905747460161236407)]
    public void RefusesCompressedAxesWhoseProductOverflows(long width, long height, long third, long fourth)
    {
        long[] axes = fourth == 1 ? [width, height, third] : [width, height, third, fourth];
        long[] tile = fourth == 1 ? [width, height, 1] : [width, height, third, 1];
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 8, axes, tile, [new Tile(Gzip(new byte[16]))])];

        Assert.Throws<CorruptDataException>(() => Raster.Load(file, TestImages.Context));
    }

    [Fact]
    public void CountsTileBuffersAgainstTheMemoryLimit()
    {
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 32, [256, 256], [256, 256], [new Tile(Gzip(new byte[256 * 256 * 4]))])];
        using (Raster whole = Raster.Load(file, TestImages.Context))
        {
            Assert.Equal(256, whole.Width);
        }

        EgamiContext small = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = 600_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(file, small));
        FitsFile fits = FitsFile.Load(new MemoryStream(file), small);
        Assert.Throws<LimitExceededException>(() => fits.ReadPlane(fits.Hdus[1]));
    }

    [Fact]
    public void LimitsTheElementsTheTilesOfAPlaneHold()
    {
        // A plane of 16 by 16 pixels whose 256 tiles each span 2^19 planes: 2^27 elements to work through.
        const int Depth = 1 << 19;
        byte[] file = [.. Empty(), .. Compressed("RICE_1", 8, [16, 16, Depth], [1, 1, Depth], [])];
        EgamiContext small = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = 8 << 20 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, small));
        FitsFile fits = FitsFile.Load(new MemoryStream(file), small);
        Assert.Throws<LimitExceededException>(() => fits.ReadPlane(fits.Hdus[1]));
    }

    [Fact]
    public void DecodesAPlaneOfTilesThatSpanManyPlanes()
    {
        // 256 tiles of a row each, through 512 planes: 2^25 elements for a plane of 2^16 pixels.
        Tile row = new(Rice(new long[256 * 512], 1));
        byte[] file = [.. Empty(), .. Compressed("RICE_1", 8, [256, 256, 512], [256, 1, 512], [.. Enumerable.Repeat(row, 256)], 'B', Card("ZNAME1", "BYTEPIX"), Card("ZVAL1", 1))];
        EgamiContext small = TestImages.Context with { Limits = new SafetyLimits { MaxTotalBytes = 16 << 20 } };

        using Raster<GrayF32> plane = Raster.Load<GrayF32>(file, small, Strict);

        Assert.Equal((256, 256), (plane.Width, plane.Height));
    }

    [Fact]
    public void LoadsAPlaneWithoutDecodingTheOtherPlanes()
    {
        Tile good = new(Gzip(Samples(16, Enumerable.Range(0, 16 * 16).Select(i => (double)i))));
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 16, [16, 16, 2], [16, 16, 1], [good, new Tile([1, 2, 3, 4])])];

        using Raster<GrayF32> first = Raster.Load<GrayF32>(file, TestImages.Context, Strict);

        Assert.Equal(255, first.Row(0)[15].L);
        Assert.Throws<CorruptDataException>(() => Raster.Load<GrayF32>(file, TestImages.Context, Strict with { Image = 1 }));
    }

    [Fact]
    public void AxesOfLengthOneCostNothingForEachTile()
    {
        // 999 axes, all but the first two of length 1, and 4096 tiles of a pixel each.
        long[] axes = [64, 64, .. Enumerable.Repeat(1L, 997)];
        long[] tile = [.. Enumerable.Repeat(1L, 999)];
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 8, axes, tile, [new Tile([])])];
        FitsFile fits = FitsFile.Load(new MemoryStream(file));

        long before = GC.GetAllocatedBytesForCurrentThread();
        double[] values = fits.ReadValues(fits.Hdus[1]);

        // An array of the length of the axes for every tile would take 32 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 << 20);
        Assert.Equal(64 * 64, values.Length);
        Assert.All(values, v => Assert.True(double.IsNaN(v)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AxesOfLengthOneLeaveTheLayoutOfTilesAsItIs(int depth)
    {
        long[] axes = [5, 4, 1, 4, 1, 3, 1];
        long[] tile = [3, 3, 1, depth, 1, 2, 1];
        double[] values = [.. Enumerable.Range(0, 5 * 4 * 4 * 3).Select(i => (double)i)];
        List<Tile> tiles = [];
        for (long w = 0; w < 3; w += 2)
        {
            for (long z = 0; z < 4; z += depth)
            {
                for (long y = 0; y < 4; y += 3)
                {
                    for (long x = 0; x < 5; x += 3)
                    {
                        List<double> part = [];
                        for (long l = w; l < Math.Min(3, w + 2); l++)
                        {
                            for (long k = z; k < Math.Min(4, z + depth); k++)
                            {
                                for (long j = y; j < Math.Min(4, y + 3); j++)
                                {
                                    for (long i = x; i < Math.Min(5, x + 3); i++)
                                    {
                                        part.Add(values[(((((l * 4) + k) * 4) + j) * 5) + i]);
                                    }
                                }
                            }
                        }

                        tiles.Add(new Tile(Gzip(Samples(16, part))));
                    }
                }
            }
        }

        FitsFile fits = FitsFile.Load(new MemoryStream([.. Empty(), .. Compressed("GZIP_1", 16, axes, tile, tiles)]));

        Assert.Equal(values, fits.ReadValues(fits.Hdus[1]));
        for (int plane = 0; plane < 12; plane++)
        {
            using Raster<GrayF32> read = fits.ReadPlane(fits.Hdus[1], plane);
            Assert.Equal(values[plane * 20], read.Row(3)[0].L);
            Assert.Equal(values[(plane * 20) + 19], read.Row(0)[4].L);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyAxesCostNothingForEachRow()
    {
        // 999 axes around a plane one pixel wide and 2^20 rows high.
        const int Height = 1 << 20;
        List<string> cards = [Card("SIMPLE", true), Card("BITPIX", 8), Card("NAXIS", 999), Card("NAXIS1", 1), Card("NAXIS2", Height)];
        cards.AddRange(Enumerable.Range(3, 997).Select(i => Card("NAXIS" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), 1)));
        EgamiContext tall = TestImages.Context with { Limits = new SafetyLimits { MaxHeight = Height } };
        FitsFile fits = FitsFile.Load(new MemoryStream([.. Header([.. cards]), .. new byte[Height]]), tall);

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        using Raster<GrayF32> plane = fits.ReadPlane(fits.Hdus[0]);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
        Assert.Equal(Height, plane.Height);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EveryPlaneOfATiledCubeMatchesTheWholeCube(int depth)
    {
        // Tiles that span planes of the third and fourth axes.
        long[] axes = [5, 4, 4, 3];
        long[] tile = [3, 3, depth, 2];
        double[] values = [.. Enumerable.Range(0, 5 * 4 * 4 * 3).Select(i => (double)i)];
        List<Tile> tiles = [];
        for (long w = 0; w < 3; w += 2)
        {
            for (long z = 0; z < 4; z += depth)
            {
                for (long y = 0; y < 4; y += 3)
                {
                    for (long x = 0; x < 5; x += 3)
                    {
                        List<double> part = [];
                        for (long l = w; l < Math.Min(3, w + 2); l++)
                        {
                            for (long k = z; k < Math.Min(4, z + depth); k++)
                            {
                                for (long j = y; j < Math.Min(4, y + 3); j++)
                                {
                                    for (long i = x; i < Math.Min(5, x + 3); i++)
                                    {
                                        part.Add(values[(((((l * 4) + k) * 4) + j) * 5) + i]);
                                    }
                                }
                            }
                        }

                        tiles.Add(new Tile(Gzip(Samples(16, part))));
                    }
                }
            }
        }

        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 16, axes, tile, tiles)];
        FitsFile fits = FitsFile.Load(new MemoryStream(file));
        Assert.Equal(values, fits.ReadValues(fits.Hdus[1]));
        for (int plane = 0; plane < 12; plane++)
        {
            using Raster<GrayF32> raster = Raster.Load<GrayF32>(file, TestImages.Context, Strict with { Image = plane });
            using Raster<GrayF32> read = fits.ReadPlane(fits.Hdus[1], plane);
            TestImages.AssertEqual(raster, read);
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 5; x++)
                {
                    Assert.Equal(values[(plane * 20) + ((3 - y) * 5) + x], raster.Row(y)[x].L);
                }
            }
        }
    }

    [Fact]
    public void RefusesATileWhoseByteCountDoesNotFitAnArray()
    {
        byte[] buffer = [];

        Assert.False(FitsTiles.Gunzip(Gzip([1, 2, 3, 4]), 1L << 31, ref buffer));
    }

    [Fact]
    public void RefusesAnImageWhoseValuesCannotBeCounted()
    {
        byte[] file = Header(Card("SIMPLE", true), Card("BITPIX", 8), Card("NAXIS", 3), Card("NAXIS1", 64), Card("NAXIS2", 64), Card("NAXIS3", 1125899906842624L));

        Assert.Throws<CorruptDataException>(() => FitsFile.Load(new MemoryStream(file)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JoinsAStringOfManyContinueCardsOnce(bool blankCardsBetween)
    {
        const int Count = 3000;
        List<string> cards = [Card("SIMPLE", true), Card("BITPIX", 8), Card("NAXIS", 0), "LONGSTR = 'a&' / first"];
        for (int i = 0; i < Count; i++)
        {
            cards.Add("CONTINUE  '" + new string('x', 60) + "&'" + (i < 2 ? " / c" : ""));
            if (blankCardsBetween)
            {
                cards.Add("");
            }
        }

        cards.Add("CONTINUE  'z'");
        cards.Add(Card("AFTER", 1));
        byte[] file = Header([.. cards]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        FitsFile fits = FitsFile.Load(new MemoryStream(file));

        // Copying the string so far for every card would take hundreds of megabytes.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20 << 20);
        FitsHeader header = fits.Hdus[0].Header;
        Assert.Equal("a" + new string('x', 60 * Count) + "z", header.GetString("LONGSTR"));
        Assert.Equal("first c c", header.Find("LONGSTR")!.Comment);
        Assert.Equal(1, header.GetInteger("AFTER"));
    }

    [Fact]
    public void DecodesTilesThatShareOneArrayWithoutCopyingIt()
    {
        byte[] file = Overlapping(40);
        long before = GC.GetAllocatedBytesForCurrentThread();

        using Raster raster = Raster.Load(file, TestImages.Context, Strict);

        // The file is read once; a copy of the shared array for every tile would be 40 MB more.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 12 << 20);
        Assert.Empty(raster.Metadata.Warnings);
    }

    [Fact]
    public void LimitsTheCodedBytesTilesReadTogether()
    {
        byte[] file = Overlapping(200);

        using Raster raster = Raster.Load(file, TestImages.Context);

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Fits.TilesDamaged");
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, TestImages.Context, Strict));
    }

    /// <summary>A GZIP_1 image of one-pixel tiles whose descriptors all point at one array of 1 MB.</summary>
    private static byte[] Overlapping(int tiles)
    {
        byte[] shared = new byte[1 << 20];
        Gzip(Samples(16, [5])).CopyTo(shared, 0);
        List<Tile> list = [new Tile(shared), .. Enumerable.Repeat(new Tile([]), tiles - 1)];
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 16, [1, tiles], [1, 1], list)];

        // The rows follow the two header blocks, each row one 8-byte descriptor: all become the first.
        int rows = 2880 * 2;
        while (file[rows] == ' ' || BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(rows)) != shared.Length)
        {
            rows += 2880;
        }

        for (int i = 1; i < tiles; i++)
        {
            file.AsSpan(rows, 8).CopyTo(file.AsSpan(rows + (i * 8)));
        }

        return file;
    }

    [Fact]
    public void ReportsADescriptorWhoseEndOverflowsAsADamagedTile()
    {
        byte[] row = new byte[16];
        BinaryPrimitives.WriteInt64BigEndian(row, 0x400000007FFFFFFF);
        BinaryPrimitives.WriteInt64BigEndian(row.AsSpan(8), 0x4000000000000000);
        byte[] table = Header(
            Card("XTENSION", "BINTABLE"), Card("BITPIX", 8), Card("NAXIS", 2), Card("NAXIS1", 16), Card("NAXIS2", 1),
            Card("PCOUNT", 16), Card("GCOUNT", 1), Card("TFIELDS", 1), Card("TTYPE1", "COMPRESSED_DATA"), Card("TFORM1", "1QB"),
            Card("ZIMAGE", true), Card("ZCMPTYPE", "GZIP_1"), Card("ZBITPIX", 8), Card("ZNAXIS", 2), Card("ZNAXIS1", 4), Card("ZNAXIS2", 4),
            Card("ZTILE1", 4), Card("ZTILE2", 4));
        byte[] file = [.. Empty(), .. table, .. Pad([.. row, .. new byte[16]])];

        using Raster raster = Raster.Load(file, TestImages.Context);

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Fits.TilesDamaged");
    }
}
