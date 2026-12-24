using System.Diagnostics;

namespace Egami.Nal.Tests;

/// <summary>more_rbsp_data() over a unit that ends in many zero bytes.</summary>
public class NalTrailingZeroTests
{
    private static byte[] Unit(int data, int zeros) => [.. new byte[data], 0x80, .. new byte[zeros]];

    [Fact]
    public void TrailingZeroBytesAreNotData()
    {
        NalBitReader r = new(Unit(2, 100));
        for (int i = 0; i < 16; i++)
        {
            Assert.True(r.MoreRbspData());
            r.Flag("data");
        }

        Assert.False(r.MoreRbspData());
        Assert.False(new NalBitReader(new byte[4]).MoreRbspData());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TrailingZeroBytesAreScannedOnce()
    {
        NalBitReader r = new(Unit(12_500, 100_000));
        var watch = Stopwatch.StartNew();
        int bits = 0;
        while (r.MoreRbspData() && watch.Elapsed.TotalSeconds < 2)
        {
            r.Flag("data");
            bits++;
        }

        Assert.Equal(100_000, bits);
    }
}
