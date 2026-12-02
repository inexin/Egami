using System.Numerics;
using System.Text.Json;

using Egami.Drawing;
using Egami.Pixels;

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

    public static TheoryData<string> ReferenceCases => [.. ReferenceTests.Names("MaxiCode")];

    /// <summary>
    /// Every reference case reads back as zxing-cpp reads it: in modes 2 and 3 the postal code, country and class of service
    /// come first, each followed by GS (after the header of a carrier's message). zxing-cpp shows the UTF-8 after a header and
    /// its ECI as ISO 8859-1; Egami follows the ECI.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReferenceCases))]
    public void ReadsTheReferenceCases(string name)
    {
        JsonElement test = ReferenceTests.Case(name);
        Barcode barcode = ReferenceTests.Make(test);
        string expected = Expected(test);
        using Raster<Gray8> image = barcode.ToRaster(4);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MaxiCode });
        Assert.NotNull(result);
        Assert.Equal(BarcodeFormat.MaxiCode, result.Format);
        Assert.Equal(expected, result.Text);
        Assert.Equal(0, result.ErrorsCorrected);
        Assert.Equal(new Size(30, 33), result.SymbolSize);
        int mode = test.TryGetProperty("options", out JsonElement options) && options.TryGetProperty("mode", out JsonElement m) ? m.GetInt32()
            : options.ValueKind == JsonValueKind.Object && options.TryGetProperty("postal", out JsonElement postal) ? (postal.GetString()!.All(char.IsAsciiDigit) ? 2 : 3)
            : 4;
        Assert.Equal(mode, result.Version);
    }

    /// <summary>The text a reference case reads back as: zxing-cpp's, but with the ECI followed after a carrier's header.</summary>
    internal static string Expected(JsonElement test) => test.GetProperty("name").GetString() == "maxi-m4-utf8-scm"
        ? test.GetProperty("data").GetString()!
        : (test.TryGetProperty("read", out JsonElement read) ? read : test.GetProperty("text")).GetString()!;

    public static TheoryData<float, float, int> PhotoCases => new()
    {
        { 0, 0, 640 },
        { 17, 0, 640 },
        { 95, 0.02f, 640 },
        { 200, 0.03f, 640 },
        { 311, 0, 300 },
    };

    [Theory]
    [MemberData(nameof(PhotoCases))]
    public void ReadsTurnedPhotos(float degrees, float tilt, int size)
    {
        const string Text = "MaxiCode on a parcel label, turned and tilted";
        Barcode barcode = Barcode.MaxiCode(Text);
        using Raster<Gray8> photo = Photos.Render(barcode, size, size, Photos.Quad(new Vector2(size / 2f, size / 2f), size * 0.6f, size * 0.58f, degrees, tilt), seed: (int)degrees);
        Assert.Contains(photo.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.MaxiCode }), r => r.Format == BarcodeFormat.MaxiCode && r.Text == Text);
    }

    [Fact]
    public void MirroredReads()
    {
        Barcode barcode = Barcode.MaxiCode("Mirrored");
        Vector2[] quad = Photos.Quad(new Vector2(320, 240), 300, 290, 12);
        (quad[0], quad[1], quad[2], quad[3]) = (quad[1], quad[0], quad[3], quad[2]);
        using Raster<Gray8> photo = Photos.Render(barcode, 640, 480, quad);
        BarcodeResult? result = photo.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MaxiCode });
        Assert.Equal("Mirrored", result?.Text);
        Assert.True(result?.Mirrored);
    }

    [Fact]
    public void DamageIsCorrected()
    {
        Barcode barcode = Barcode.MaxiCode("Error correction", new MaxiCodeOptions { Mode = 5 });
        using Raster<Gray8> image = barcode.ToRaster(6);
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            // A white bar across the top rows.
            canvas.FillRect(new RectF(6, 6, 120, 15), new Rgba8(255, 255, 255, 255));
        }

        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MaxiCode });
        Assert.Equal("Error correction", result?.Text);
        Assert.True(result?.ErrorsCorrected > 0);
    }

    [Fact]
    public void ReadWithTheDefaults()
    {
        using Raster<Gray8> image = Barcode.MaxiCode("Found").ToRaster(4);
        Assert.Contains(image.ReadBarcodes(), r => r.Format == BarcodeFormat.MaxiCode && r.Text == "Found");
        Assert.DoesNotContain(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Linear }), r => r.Format == BarcodeFormat.MaxiCode);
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
