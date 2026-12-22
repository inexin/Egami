using Egami.Formats.Av1;
using Egami.Formats.Avif;
using Egami.Formats.Heif;

namespace Egami.Tests.Formats.Avif;

/// <summary>
/// A grid's cells decode one after another into one frame and are copied into the output as they go (issue 673): each cell must
/// decode as it does alone, whatever came before it, and a bad cell or layout must give the error it gave before.
/// </summary>
public class AvifGridCellTests
{
    private static string Corpus => Path.Combine(AppContext.BaseDirectory, "images", "avif");

    /// <summary>Cells of one size and format that use different coding tools: film grain, superres, lossless, tiles and filters.</summary>
    public static TheoryData<string[]> MixedCells => new()
    {
        { ["grain", "superres", "q5", "lossless-420", "rav1e-tiles", "no-cdef"] },
        { ["restoration", "420-q60", "tiles-4x1", "grain-test1", "qm", "svt"] },
        { ["grain-test16-444", "lossless", "superres-444", "444-q60", "speed3", "chroma-deltaq"] },
        { ["10bit-420", "grain-test10-10bit", "svt-10bit", "10bit-420", "grain-test10-10bit", "svt-10bit"] },
    };

    [Theory]
    [MemberData(nameof(MixedCells))]
    public void EveryCellDecodesAsItDoesAlone(string[] names)
    {
        foreach (string[] order in new[] { names, [.. names.Reverse()] })
        {
            Cell[] cells = [.. order.Select(Read)];
            (int cw, int ch) = (cells[0].Width, cells[0].Height);

            // The last column and row reach past the output.
            using YuvRaster grid = YuvRaster.Load(Grid(cells, 3, 2, (cw * 3) - 6, (ch * 2) - 4));
            (int Width, ushort[] Samples)[] whole = Planes(grid);
            for (int t = 0; t < cells.Length; t++)
            {
                using YuvRaster alone = YuvRaster.Load(Grid([cells[t]], 1, 1, cw, ch));
                (int Width, ushort[] Samples)[] part = Planes(alone);
                Assert.Equal(part.Length, whole.Length);
                for (int p = 0; p < part.Length; p++)
                {
                    int width = part[p].Width, height = part[p].Samples.Length / width;
                    int x0 = width * (t % 3), y0 = height * (t / 3);
                    int columns = Math.Min(width, whole[p].Width - x0);
                    int rows = Math.Min(height, (whole[p].Samples.Length / whole[p].Width) - y0);
                    for (int y = 0; y < rows; y++)
                    {
                        Assert.True(part[p].Samples.AsSpan(y * width, columns).SequenceEqual(whole[p].Samples.AsSpan(((y0 + y) * whole[p].Width) + x0, columns)),
                            $"{order[t]} in cell {t}: plane {p}, row {y}");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("420-q60", "444-q60")] // chroma format
    [InlineData("420-q60", "full")] // size
    [InlineData("10bit-420", "12bit-420")] // bit depth
    public void CellsThatDifferAreRejected(string first, string second)
    {
        Cell a = Read(first);
        byte[] file = Grid([a, Read(second)], 2, 1, a.Width * 2, a.Height);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file));
        Assert.Contains("cells differ", e.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ADamagedCellGivesItsOwnErrorAheadOfTheGrids(int damaged)
    {
        Cell good = Read("420-q60");
        Cell bad = good with { Data = good.Data[..(good.Data.Length / 2)] };
        CorruptDataException alone = Assert.Throws<CorruptDataException>(() => Raster.Load(Grid([bad], 1, 1, bad.Width, bad.Height)));

        // Another cell differs too; the decode error still comes first.
        Cell[] cells = [good, good, good];
        cells[(damaged + 1) % 3] = Read("444-q60");
        cells[damaged] = bad;

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(Grid(cells, 3, 1, good.Width * 3, good.Height)));
        Assert.Equal(alone.Message, e.Message);
    }

    [Theory]
    [InlineData(650, 240, "do not cover")]
    [InlineData(320, 240, "lies outside")]
    [InlineData(639, 240, "is odd")]
    public void ABadLayoutIsRejected(int width, int height, string message)
    {
        Cell cell = Read("420-q60");

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(Grid([cell, cell], 2, 1, width, height)));
        Assert.Contains(message, e.Message);
    }

    /// <summary>Cells decoding on several threads can finish before the first, whose size the others are held to.</summary>
    [Fact]
    public void CellsMayArriveInAnyOrder()
    {
        HeifGrid grid = new(2, 2, 6, 6);
        foreach (int t in (int[])[3, 1, 0, 2])
        {
            grid.Add(t, Flat(4, 4, (ushort)(t + 1)));
        }

        // Only a bad grid reads the input it is finished with.
        HeifPlanes full = grid.Finish(null!);

        Assert.Equal([1, 1, 1, 1, 2, 2], full.Samples[0].AsSpan(0, 6).ToArray());
        Assert.Equal([3, 3, 3, 3, 4, 4], full.Samples[0].AsSpan(30, 6).ToArray());
    }

    private static HeifPlanes Flat(int width, int height, ushort value) =>
        new(width, height, 8, 0, 0, true, [[.. Enumerable.Repeat(value, width * height)]], [width]);

    /// <summary>A corpus file's primary item: its AV1 data, sequence header and coded size.</summary>
    private sealed record Cell(byte[] Data, Av1SequenceHeader Sequence, int Width, int Height);

    private static Cell Read(string name)
    {
        HeifFile heif = HeifFile.Parse(File.ReadAllBytes(Path.Combine(Corpus, $"duck-{name}.avif")), "AVIF");
        byte[] data = heif.ItemData(heif.PrimaryItem!, SafetyLimits.Default).ToArray();
        Av1Obu obu = Av1Obu.Split(data, "AVIF").First(o => o.Type == Av1ObuType.SequenceHeader);
        Av1SequenceHeader sequence = Av1SequenceHeader.Parse(data.AsSpan(obu.PayloadStart, obu.PayloadLength), "AVIF");
        (int width, int height) = Av1Decoder.FirstFrameSize(data, "AVIF")!.Value;
        return new Cell(data, sequence, width, height);
    }

    private static byte[] Grid(Cell[] cells, int columns, int rows, int width, int height)
    {
        Av1Encoder[] streams = [.. cells.Select(c => Av1Encoder.FromStream(c.Data, c.Sequence, null!))];
        AvifWriter.CodedImage image = new(streams, columns, rows, cells[0].Width, cells[0].Height);
        using MemoryStream output = new();
        AvifWriter.WriteFile(output, width, height, image, null, 1, 13, 6);
        return output.ToArray();
    }

    /// <summary>Each plane's width and samples, row by row, widened to 16 bits.</summary>
    private static (int Width, ushort[] Samples)[] Planes(YuvRaster image) => image switch
    {
        YuvRaster<byte> bytes => [.. new[] { bytes.Y, bytes.U, bytes.V }.OfType<YuvPlane<byte>>().Select(p =>
            (p.Width, (ushort[])[.. Enumerable.Range(0, p.Height).SelectMany(y => p.Row(y).ToArray()).Select(b => (ushort)b)]))],
        YuvRaster<ushort> words => [.. new[] { words.Y, words.U, words.V }.OfType<YuvPlane<ushort>>().Select(p =>
            (p.Width, (ushort[])[.. Enumerable.Range(0, p.Height).SelectMany(y => p.Row(y).ToArray())]))],
        _ => throw new InvalidOperationException(),
    };
}
