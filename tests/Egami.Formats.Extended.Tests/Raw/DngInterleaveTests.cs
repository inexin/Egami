using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// Raw data whose rows or columns are stored in fields (DNG's RowInterleaveFactor and DNG 1.7.1's ColumnInterleaveFactor), as
/// Adobe DNG Converter stores a colour filter array in JPEG XL: the stored image holds the fields one after another and is
/// then cut into strips or tiles.
/// </summary>
public class DngInterleaveTests
{
    private static EgamiContext Context => TestImages.Context;

    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    public static TheoryData<int, int, int, int> Layouts => new()
    {
        { 1, 0, 2, 2 },
        { 1, 8, 2, 2 },
        { 7, 0, 2, 1 },
        { 7, 8, 1, 2 },
        { 8, 8, 2, 2 },
        { 8, 0, 3, 2 },
        { 52546, 8, 2, 2 },
        { 52546, 16, 2, 2 },
        { 52546, 0, 2, 2 },
        { 52546, 8, 3, 3 },
        { 52546, 16, 6, 6 },
    };

    private static DngFile Mosaicked(int compression, int tile, int rowFactor, int columnFactor, int width = 21, int height = 13) =>
        new DngFile
        {
            Width = width,
            Height = height,
            Compression = compression,
            Tile = tile,
            RowsPerStrip = tile == 0 ? 5 : 0,
            RowInterleave = rowFactor,
            ColumnInterleave = columnFactor,
        }.Fill((x, y, _) => ((x * 7919) + (y * 104729) + (x * y * 31)) % 65536);

    private static void Equal(DngFile dng, Raster<Gray16> mosaic)
    {
        Assert.Equal((dng.Width, dng.Height), (mosaic.Width, mosaic.Height));
        for (int y = 0; y < dng.Height; y++)
        {
            for (int x = 0; x < dng.Width; x++)
            {
                Assert.Equal(dng.Samples[(y * dng.Width) + x], mosaic.Row(y)[x].L);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void FieldsReadBackInPlace(int compression, int tile, int rowFactor, int columnFactor)
    {
        DngFile dng = Mosaicked(compression, tile, rowFactor, columnFactor);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, Mosaic);
        Equal(dng, mosaic);
        Assert.Empty(mosaic.Metadata.Warnings);
    }

    [Fact]
    public void FieldsSpanTheImageNotEachTile()
    {
        // With 2 × 2 fields over the image, a 704-wide tile of a 6216-wide image holds image columns 0, 2, 4 and so on: the
        // first tile is not the image's top-left corner. Tiles of 8 on a 32 × 16 image show the same with fewer pixels.
        DngFile dng = Mosaicked(1, 8, 2, 2, 32, 16);
        dng.RowInterleave = 1;
        dng.ColumnInterleave = 1;
        byte[] plain = dng.Build();
        dng.RowInterleave = 2;
        dng.ColumnInterleave = 2;
        byte[] fields = dng.Build();
        Assert.NotEqual(plain, fields);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(fields, Context, Mosaic);
        Equal(dng, mosaic);
    }

    [Fact]
    public void LinearRawAndFloats()
    {
        DngFile linear = new DngFile { Width = 19, Height = 11, LinearRaw = true, Compression = 52546, Tile = 8, RowInterleave = 2, ColumnInterleave = 2 }
            .Fill((x, y, s) => ((x * 4099) + (y * 257) + (s * 12345)) % 65536);
        using Raster<Rgb16> rgb = Raster.Load<Rgb16>(linear.Build(), Context, Mosaic);
        for (int y = 0; y < linear.Height; y++)
        {
            for (int x = 0; x < linear.Width; x++)
            {
                int i = ((y * linear.Width) + x) * 3;
                Assert.Equal(new Rgb16(linear.Samples[i], linear.Samples[i + 1], linear.Samples[i + 2]), rgb.Row(y)[x]);
            }
        }

        foreach (int compression in new[] { 1, 52546 })
        {
            DngFile floats = new() { Width = 13, Height = 9, Bits = 32, Compression = compression, Tile = 8, RowInterleave = 2, ColumnInterleave = 3, White = 1 };
            floats.FloatSamples = [.. Enumerable.Range(0, floats.Width * floats.Height).Select(i => ((i * 37) % 101) / 100f)];
            using Raster<GrayF32> mosaic = Raster.Load<GrayF32>(floats.Build(), Context, Mosaic);
            for (int y = 0; y < floats.Height; y++)
            {
                for (int x = 0; x < floats.Width; x++)
                {
                    Assert.Equal(floats.FloatSamples[(y * floats.Width) + x], mosaic.Row(y)[x].L);
                }
            }
        }
    }

    [Fact]
    public void OneThreadMatchesMany()
    {
        byte[] file = Mosaicked(52546, 8, 2, 2, 40, 24).Build();
        using Raster<Gray16> serial = Raster.Load<Gray16>(file, Context with { MaxParallelism = 1 }, Mosaic);
        using Raster<Gray16> parallel = Raster.Load<Gray16>(file, Context with { MaxParallelism = 8 }, Mosaic);
        Assert.True(double.IsPositiveInfinity(Raster.Compare(serial, parallel).Overall.Psnr));
    }

    [Fact]
    public void ADamagedTileLeavesItsOwnPixelsBlack()
    {
        DngFile dng = Mosaicked(1, 8, 2, 2, 16, 16);
        byte[] file = dng.Build();

        // Cut the last tile short: its stored pixels, spread over the image, read as black; every other pixel reads back.
        int cut = file.Length - 64;
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file.AsMemory(0, cut), Context, Mosaic);
        Assert.NotEmpty(mosaic.Metadata.Warnings);
        int[] rows = [.. Enumerable.Range(0, 8).Select(i => i * 2).Concat(Enumerable.Range(0, 8).Select(i => (i * 2) + 1))];
        int[] cols = rows;
        HashSet<(int, int)> lost = [];
        for (int sy = 8; sy < 16; sy++)
        {
            for (int sx = 8; sx < 16; sx++)
            {
                lost.Add((cols[sx], rows[sy]));
            }
        }

        int black = 0;
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                if (!lost.Contains((x, y)))
                {
                    Assert.Equal(dng.Samples[(y * 16) + x], mosaic.Row(y)[x].L);
                }
                else if (mosaic.Row(y)[x].L == 0)
                {
                    black++;
                }
            }
        }

        Assert.True(black > 0);
    }

    [Fact]
    public void AConversionStoresTheRowsInOrder()
    {
        DngFile dng = Mosaicked(52546, 8, 2, 2, 24, 16);
        dng.ExtraRaw.Add(TiffTag.Float(52553, 0));
        dng.ExtraRaw.Add(TiffTag.Long(52554, 7));
        using MemoryStream input = new(dng.Build());
        using MemoryStream output = new();
        RawFormat.ConvertToDng(input, output, new DngWriterOptions { Preview = DngPreview.None }, Context);
        byte[] converted = output.ToArray();
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(converted, Context, Mosaic);
        Equal(dng, mosaic);

        // The source's fields and JPEG XL settings describe its own coding, so they stay behind.
        foreach (int tag in new[] { 50975, 52547, 52553, 52554 })
        {
            Assert.False(HasTag(converted, tag), $"Tag {tag} was copied.");
        }
    }

    [Fact]
    public void ThePatternStartsAtTheActiveArea()
    {
        // Adobe pads a lossy JPEG XL mosaic by an odd number of rows and columns and keeps CFAPattern as it was: the pattern
        // starts at the active area's corner, so from the image's corner, one row and column up and left, it reads BGGR.
        DngFile dng = Mosaicked(1, 0, 1, 1, 22, 14);
        dng.ActiveArea = [1, 1, 13, 21];
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, Mosaic);
        Assert.Equal("BGGR", Assert.IsType<RawDetails>(mosaic.Metadata.FormatDetails).CfaPattern);

        // A DNG written from it keeps the active area and writes the pattern from its corner again.
        using MemoryStream input = new(dng.Build());
        using MemoryStream output = new();
        RawFormat.ConvertToDng(input, output, new DngWriterOptions { Preview = DngPreview.None }, Context);
        using Raster<Gray16> copy = Raster.Load<Gray16>(output.ToArray(), Context, Mosaic);
        RawDetails details = Assert.IsType<RawDetails>(copy.Metadata.FormatDetails);
        Assert.Equal("BGGR", details.CfaPattern);
        Assert.Equal(new Rect(1, 1, 20, 12), details.ActiveArea);
        Assert.True(double.IsPositiveInfinity(Raster.Compare(mosaic, copy).Overall.Psnr));
    }

    /// <summary>Gets whether any IFD entry of a little-endian TIFF carries the tag (a scan of its entries, good enough for a test).</summary>
    internal static bool HasTag(byte[] tiff, int tag)
    {
        Queue<long> ifds = new([BitConverter.ToUInt32(tiff, 4)]);
        HashSet<long> seen = [];
        while (ifds.Count > 0)
        {
            long at = ifds.Dequeue();
            if (at <= 0 || at + 2 > tiff.Length || !seen.Add(at))
            {
                continue;
            }

            int n = BitConverter.ToUInt16(tiff, (int)at);
            for (int i = 0; i < n; i++)
            {
                int e = (int)at + 2 + (i * 12);
                int t = BitConverter.ToUInt16(tiff, e);
                if (t == tag)
                {
                    return true;
                }

                if (t == 330)
                {
                    int count = (int)BitConverter.ToUInt32(tiff, e + 4);
                    long values = count == 1 ? e + 8 : BitConverter.ToUInt32(tiff, e + 8);
                    for (int k = 0; k < count; k++)
                    {
                        ifds.Enqueue(BitConverter.ToUInt32(tiff, (int)values + (k * 4)));
                    }
                }
            }

            ifds.Enqueue(BitConverter.ToUInt32(tiff, (int)at + 2 + (n * 12)));
        }

        return false;
    }
}
