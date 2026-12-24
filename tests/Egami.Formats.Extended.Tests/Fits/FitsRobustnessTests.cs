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
    public void LoadsAPlaneWithoutDecodingTheOtherPlanes()
    {
        Tile good = new(Gzip(Samples(16, Enumerable.Range(0, 16 * 16).Select(i => (double)i))));
        byte[] file = [.. Empty(), .. Compressed("GZIP_1", 16, [16, 16, 2], [16, 16, 1], [good, new Tile([1, 2, 3, 4])])];

        using Raster<GrayF32> first = Raster.Load<GrayF32>(file, TestImages.Context, Strict);

        Assert.Equal(255, first.Row(0)[15].L);
        Assert.Throws<CorruptDataException>(() => Raster.Load<GrayF32>(file, TestImages.Context, Strict with { Image = 1 }));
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
