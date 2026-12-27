using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.QuickDraw;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>Region data at its limits: 32 KB and more, and edges at the last 16-bit coordinate.</summary>
public class RegionDataTests
{
    private static Region Spans(int count)
    {
        List<int> xs = Enumerable.Range(0, 2 * count).ToList();
        return Region.FromInversionRows([(0, xs), (10, xs)]);
    }

    private static void AssertRoundTrips(Region region, bool flagged = false)
    {
        byte[] data = region.ToRgnData();
        if (flagged)
        {
            data[0] |= 0x80;
        }

        Assert.Equal(region.ToRgnData(), Region.FromRgnData(data).ToRgnData());
        Assert.Equal(region.Bands.SelectMany(Edges), Region.FromRgnData(data).Bands.SelectMany(Edges));

        static IEnumerable<int> Edges(Region.Band b) => [b.Top, b.Bottom, .. b.Spans];
    }

    [Theory]
    [InlineData(4000)]
    [InlineData(4500)]
    [InlineData(8000)]
    public void ARegionOf32KilobytesOrMoreIsReadWhole(int spans)
    {
        Region region = Spans(spans);
        AssertRoundTrips(region);
    }

    // The top bit of a small region's size is not part of it.
    [Fact]
    public void TheTopBitOfASmallRegionsSizeIsIgnored() => AssertRoundTrips(Spans(3), flagged: true);

    [Theory]
    [InlineData(0, 0, 10, 100, 20, 0, 30, 32767)]
    [InlineData(0, 0, 10, 10, 20, 20, 32767, 30)]
    [InlineData(0, 0, 10, 32767, 20, 100, 32767, 32767)]
    public void ARegionReachingTheLastCoordinateRoundTrips(int top, int left, int bottom, int right, int top2, int left2, int bottom2,
        int right2)
    {
        Region region = Region.FromRect(new MacRect((short)top, (short)left, (short)bottom, (short)right))
            .Union(Region.FromRect(new MacRect((short)top2, (short)left2, (short)bottom2, (short)right2)));

        AssertRoundTrips(region);
    }
}
