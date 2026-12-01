namespace Egami.Barcodes.Tests;

public class MaxiCodeTests
{
    [Fact]
    public void SymbolIsFixedSize()
    {
        Barcode barcode = Barcode.MaxiCode("FIXED");
        Assert.Equal(BarcodeFormat.MaxiCode, barcode.Format);
        Assert.Equal(30, barcode.Modules.Width);
        Assert.Equal(33, barcode.Modules.Height);
        Assert.True(barcode.Modules.IsHexagonal);
        Assert.Equal(1, barcode.QuietZone);
        Assert.Null(barcode.HumanReadableText);

        // The orientation modules are always dark, and an odd row's last module always light.
        Assert.True(barcode.Modules[28, 0] && barcode.Modules[29, 0] && barcode.Modules[10, 9] && barcode.Modules[11, 9]);
        Assert.All(Enumerable.Range(0, 16), r => Assert.False(barcode.Modules[29, (2 * r) + 1]));
    }

    [Theory]
    [InlineData(4, 93)]
    [InlineData(6, 93)]
    [InlineData(5, 77)]
    public void CapacityFollowsTheMode(int mode, int letters)
    {
        Assert.NotNull(Barcode.MaxiCode(new string('A', letters), new MaxiCodeOptions { Mode = mode }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode(new string('A', letters + 1), new MaxiCodeOptions { Mode = mode }));
    }

    [Fact]
    public void DigitsTakeLessRoom()
    {
        // Nine digits in six codewords: 138 digits fit in mode 4's 93 codewords.
        Assert.NotNull(Barcode.MaxiCode(new string('7', 138)));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode(new string('7', 147)));
    }

    [Fact]
    public void PostalModesNeedTheirData()
    {
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 2 }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 2, PostalCode = "1234567890" }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 2, PostalCode = "12A" }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 3, PostalCode = "TOOLONG" }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 3, PostalCode = "A\tB" }));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode("X", new MaxiCodeOptions { Mode = 4, PostalCode = "12345" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaxiCodeOptions { Mode = 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaxiCodeOptions { CountryCode = 1000 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaxiCodeOptions { ServiceClass = -1 });
    }

    [Fact]
    public void PostalCodePicksTheMode()
    {
        var numeric = new MaxiCodeOptions { PostalCode = "90210", CountryCode = 840, ServiceClass = 1 };
        Assert.True(Same(Barcode.MaxiCode("A", numeric with { Mode = 2 }), Barcode.MaxiCode("A", numeric)));
        var alphanumeric = new MaxiCodeOptions { PostalCode = "w1a 1a", CountryCode = 826 };
        Assert.True(Same(Barcode.MaxiCode("A", alphanumeric with { Mode = 3, PostalCode = "W1A 1A" }), Barcode.MaxiCode("A", alphanumeric)));
    }

    [Fact]
    public void BytesAndTextAgree()
    {
        Assert.True(Same(Barcode.MaxiCode("Café"), Barcode.MaxiCode([0x43, 0x61, 0x66, 0xE9])));
    }

    private static bool Same(Barcode a, Barcode b)
    {
        for (int y = 0; y < 33; y++)
        {
            for (int x = 0; x < 30; x++)
            {
                if (a.Modules[x, y] != b.Modules[x, y])
                {
                    return false;
                }
            }
        }

        return true;
    }
}
