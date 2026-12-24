using System.Diagnostics;

using Egami.Formats.Extended.MacFonts;
using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Formats.Extended.QuickTime;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>What playing a picture, reading its fonts and a QuickTime image file count and bound.</summary>
public sealed class PictLimitTests
{
    private static byte[] Words(params int[] words) => [.. words.SelectMany(w => new[] { (byte)(w >> 8), (byte)w })];

    /// <summary>A strike header for the characters 'A' to 'A', followed by <paramref name="rest"/>.</summary>
    private static byte[] Strike(int fontType, int rectHeight, int rowWords, int owTLoc, params int[] rest)
        => Words([fontType, 65, 65, 1, 0, 0, 1, rectHeight, owTLoc, rectHeight, 0, 0, rowWords, .. rest]);

    [Fact]
    public void ARomStrikeOfPixelsDeeperThanAPixelMapsIsRejected()
    {
        byte[] data = Strike(0x0018, 1, 1, 8, 0xFFFF);
        Assert.Throws<InvalidDataException>(() => BitmapFont.Read(new BigEndianReader(data), null, rom: true));
    }

    [Fact]
    public void AStrikeKeepsOnlyTheBytesItHas()
    {
        byte[] data = Strike(0x000C, 1000, 1000, 8);
        long before = GC.GetAllocatedBytesForCurrentThread();
        BitmapFont font = BitmapFont.Read(new BigEndianReader(data), null, rom: false);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
        Assert.Equal(0, font.Pixel(10, 10));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(56)]
    public void AFamilyTableOffsetPastTheRecordIsShortData(int at)
    {
        byte[] fond = new byte[80];
        fond[7] = 1;                                             // characters 0 to 1
        fond[51] = 1;                                            // version 1, for the bounding boxes
        fond[52] = fond[53] = 0xFF;                              // no associations
        new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }.CopyTo(fond, at);
        FontLibrary library = new();
        library.AddFamily(3, "X", fond);
        Assert.True(library.TryGetFamilyByName("X", out _));
    }

    /// <summary>A fork of one data block of 10,000 bytes, which every reference of the one list points at.</summary>
    private static byte[] Overlapping(string type, int references)
    {
        List<byte> data = [0, 0, 0x27, 0x10, .. new byte[10_000]];
        List<byte> map = [.. new byte[24], 0, 28, 0, 28, 0, 0];
        map.AddRange(System.Text.Encoding.ASCII.GetBytes(type));
        map.AddRange(Words(references - 1, 10));
        for (int i = 0; i < references; i++)
        {
            map.AddRange(Words(i, 0xFFFF, 0, 0, 0, 0));
        }

        return [.. Words(0, 16, 0, 16 + data.Count, 0, data.Count, 0, map.Count), .. data, .. map];
    }

    [Fact]
    public void ResourcesLaidOverOneAnotherAreNoResourceFork()
    {
        Assert.Throws<ArgumentException>(() => new FontLibrary().AddResourceFork(Overlapping("NFNT", 200)));
    }

    [Fact]
    public void OnlyFontResourcesAreCopied()
    {
        byte[] fork = Overlapping("PICT", 200);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, new FontLibrary().AddResourceFork(fork));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AGlyphIsLookedForOnlyInTheStrikeTheDataHolds()
    {
        const int Side = 2000;
        FontLibrary library = new();
        library.AddFont((400 * 128) + 9, Strike(0x9000, Side, 0, 8, 0, Side, Side, 1, 0xFFFF, 0xFFFF));
        PictBuilder b = PictBuilder.V2(0, 0, 16, 16);
        b.U16(0x0003).U16(400).U16(0x000D).U16(9).U16(0x0028).Point(8, 2).Text(new string('A', 255)).Align().U16(0x00FF);
        Stopwatch watch = Stopwatch.StartNew();
        PictReader.Decode(b.ToArray(), new PictDecodeOptions { Fonts = library });
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1.5);
    }

    [Fact]
    public void APictureThatRepaintsFarMoreThanItsSizeNeedsIsDamaged()
    {
        PictBuilder b = PictBuilder.V2(0, 0, 1024, 1024);
        b.U16(0x0031).Rect(0, 0, 1024, 1024);
        for (int i = 0; i < 400; i++)
        {
            b.U16(0x0039);                                       // paintSameRect
        }

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => PictReader.Decode(b.U16(0x00FF).ToArray()));
        Assert.Contains("far more drawing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APictureThatRepaintsItsSizeAFewTimesIsDrawn()
    {
        PictBuilder b = PictBuilder.V2(0, 0, 1024, 1024);
        for (int i = 0; i < 50; i++)
        {
            b.U16(0x0031).Rect(0, 0, 1024, 1024);
        }

        Assert.Equal(new RgbaColor(0, 0, 0), PictReader.Decode(b.U16(0x00FF).ToArray())[1023, 1023]);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RowsThatAreOneRowOfABitmapAreReadOnce()
    {
        const int Half = 4000;
        PictBuilder b = PictBuilder.V2(0, 0, 16, 16);
        for (int i = 0; i < 20; i++)
        {
            // A 1-bit BitsRect of no bytes a row, shrunk from a huge rectangle.
            b.U16(0x0098).U16(0).Rect(-Half, -Half, Half, Half).Rect(-Half, -Half, Half, Half).Rect(0, 0, 16, 16).U16(0);
        }

        Stopwatch watch = Stopwatch.StartNew();
        PictReader.Decode(b.U16(0x00FF).ToArray());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1.5);
    }

    /// <summary>Rows one scan line high, each with a span at its own place.</summary>
    private static Region Bands(int count)
    {
        SortedDictionary<int, List<int>> rows = [];
        for (int y = 0; y < count; y++)
        {
            rows[y] = [y % 37, (y % 37) + 3 + (y % 5), 60 + (y % 11), 90];
        }

        return Region.FromScanlines(rows);
    }

    [Fact]
    public void GrowingARegionMatchesGrowingEachPixel()
    {
        Region region = Bands(100);
        Region grown = region.Inset(-2, -3);
        for (int y = -5; y < 106; y++)
        {
            for (int x = -4; x < 96; x++)
            {
                bool expected = false;
                for (int dy = -3; dy <= 3 && !expected; dy++)
                {
                    for (int dx = -2; dx <= 2 && !expected; dx++)
                    {
                        expected = region.Contains(x + dx, y + dy);
                    }
                }

                Assert.True(expected == grown.Contains(x, y), $"({x}, {y})");
            }
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void GrowingARegionTakesTimeThatGrowsWithItsRows()
    {
        Region region = Bands(8000);
        Stopwatch watch = Stopwatch.StartNew();
        Assert.False(region.Inset(-1, -1).IsEmpty);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1);
    }

    [Fact]
    public void APolygonKeepsOnlyTheCrossingsThatDoNotCancel()
    {
        const int Side = 2000;
        (int h, int v)[] points = [.. Enumerable.Range(0, 2000).Select(i => i % 2 == 0 ? (0, 0) : (Side, Side))];
        long before = GC.GetAllocatedBytesForCurrentThread();
        Region region = RegionShapes.Polygon(points, 0, Side);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 << 20);
        Assert.True(region.IsEmpty);
    }

    [Fact]
    public void APolygonDrawnManyTimesCrossedMatchesItsEvenAndOddCrossings()
    {
        // The same edges 101 times over: an odd number, so the region is that of the edges once.
        (int h, int v)[] once = [(0, 0), (90, 10), (40, 80)];
        (int h, int v)[] often = [.. Enumerable.Range(0, 101).SelectMany(_ => once)];
        Assert.Equal(RegionShapes.Polygon(once).ToString(), RegionShapes.Polygon(often).ToString());
        Assert.Equal(RegionShapes.Polygon(once).Rectangles(), RegionShapes.Polygon(often).Rectangles());
    }

    private static byte[] Atom(long size, string type, bool wide)
    {
        List<byte> atom = [.. Words(0, wide ? 1 : (int)size), .. System.Text.Encoding.ASCII.GetBytes(type)];
        if (wide)
        {
            atom.AddRange(Words((int)(size >> 48) & 0xFFFF, (int)(size >> 32) & 0xFFFF, (int)(size >> 16) & 0xFFFF, (int)size & 0xFFFF));
        }

        return [.. atom];
    }

    [Fact]
    public void AnAtomSizeFarPastTheEndCutsTheAtomThere()
    {
        byte[] data = [.. Atom(8, "iicc", false), .. Atom(long.MaxValue, "idsc", true)];
        Assert.Throws<NotSupportedException>(() => QuickTimeImageFile.ReadDescription(data));
    }

    [Fact]
    public async Task AnAtomSizeFarPastTheEndEndsTheSearch()
    {
        byte[] data = [.. Atom(40, "iicc", false), .. new byte[16], .. Atom(long.MaxValue - 23, "free", true), .. Atom(long.MaxValue - 15, "free", true)];
        Task search = Task.Run(() => QuickTimeImageFile.ReadDescription(data), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<NotSupportedException>(() => search.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }
}
