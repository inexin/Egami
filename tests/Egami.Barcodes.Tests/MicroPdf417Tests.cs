using System.Numerics;

using Egami.Barcodes.Matrix;
using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

public class MicroPdf417Tests
{
    [Fact]
    public void TablesAreConsistent()
    {
        var seen = new HashSet<(int, int)>();
        for (int size = 1; size <= 34; size++)
        {
            int columns = MicroPdf417Encoder.Columns(size), rows = MicroPdf417Encoder.Rows(size);
            Assert.InRange(columns, 1, 4);
            Assert.True(seen.Add((columns, rows)));
            Assert.InRange(MicroPdf417Encoder.DataCodewords(size), 1, MicroPdf417Encoder.MaxDataCodewords);
        }

        // Every pattern is 10 modules of 3 bars and 3 spaces, dark first; no two alike.
        foreach (ushort pattern in MicroPdf417Tables.SidePatterns.ToArray().Concat(MicroPdf417Tables.CentrePatterns.ToArray()))
        {
            Assert.InRange(pattern, 0x200, 0x3FF);
            Assert.Equal(0, pattern & 1);
        }

        Assert.Equal(104, MicroPdf417Tables.SidePatterns.ToArray().Concat(MicroPdf417Tables.CentrePatterns.ToArray()).Distinct().Count());
    }

    [Theory]
    [InlineData("MICRO PDF", 3, 6)]
    [InlineData("THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG", 2, 17)]
    [InlineData("12345678901234567890123456789012345678901234", 1, 24)]
    public void PicksZintsSize(string text, int columns, int rows)
    {
        Barcode barcode = Barcode.MicroPdf417(text);
        Assert.Equal(BarcodeFormat.MicroPdf417, barcode.Format);
        Assert.Equal(1, barcode.QuietZone);
        Assert.Equal(MicroPdf417Encoder.Width(columns), barcode.Modules.Width);
        Assert.Equal(rows * MicroPdf417Encoder.RowHeight, barcode.Modules.Height);
    }

    [Fact]
    public void OptionsAreHonoured()
    {
        Assert.Equal(99, Barcode.MicroPdf417("A", new MicroPdf417Options { Columns = 4 }).Modules.Width);
        Assert.Equal(38, Barcode.MicroPdf417("A", new MicroPdf417Options { Columns = 1 }).Modules.Width);
        Assert.Equal(ReferenceTests.Grid(Barcode.MicroPdf417("HELLO").Modules), ReferenceTests.Grid(Barcode.Create(BarcodeFormat.MicroPdf417, "HELLO").Modules));
        Assert.Equal(ReferenceTests.Grid(Barcode.MicroPdf417("HELLO").Modules), ReferenceTests.Grid(Barcode.MicroPdf417("HELLO"u8).Modules));
        Assert.Equal(1, Barcode.FromModules(BarcodeFormat.MicroPdf417, Barcode.MicroPdf417("1").Modules).QuietZone);
        Assert.Throws<ArgumentException>(() => Barcode.MicroPdf417(""));
        Assert.Throws<ArgumentException>(() => Barcode.MicroPdf417(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentException>(() => Barcode.MicroPdf417(new string('a', 300)));
        Assert.Throws<ArgumentException>(() => Barcode.MicroPdf417(new string('A', 60), new MicroPdf417Options { Columns = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MicroPdf417Options { Columns = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new MicroPdf417Options { Columns = 5 });
    }

    [Fact]
    public void EverySizeReads()
    {
        for (int size = 1; size <= 34; size++)
        {
            int columns = MicroPdf417Encoder.Columns(size);
            string text = Fill(size);
            Barcode barcode = Barcode.MicroPdf417(text, new MicroPdf417Options { Columns = columns });
            Assert.Equal(MicroPdf417Encoder.Rows(size) * MicroPdf417Encoder.RowHeight, barcode.Modules.Height);
            using Raster<Gray8> image = barcode.ToRaster(3);
            foreach (bool pure in new[] { true, false })
            {
                BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417, PureBarcode = pure });
                Assert.True(result?.Text == text, $"size {size} pure: {pure}: {result?.Text}");
                Assert.NotNull(result);
                Assert.Equal(BarcodeFormat.MicroPdf417, result.Format);
                Assert.Equal(size, result.Version);
                Assert.Equal(new Size(columns, MicroPdf417Encoder.Rows(size)), result.SymbolSize);
                int total = columns * MicroPdf417Encoder.Rows(size);
                Assert.Equal($"{MicroPdf417Encoder.CheckCodewords(size) * 100 / total}%", result.ErrorLevel);
            }
        }
    }

    [Theory]
    [InlineData("1234567890123")]
    [InlineData("Mixed text: Egami 1.1, 50% off!")]
    [InlineData("\u00e9t\u00e9 \u00e0 Paris")]
    [InlineData("\u0395\u03bb\u03bb\u03b7\u03bd\u03b9\u03ba\u03ac")]
    [InlineData("a")]
    [InlineData("\u00e9")]
    public void TextRoundTrips(string text)
    {
        using Raster<Gray8> image = Barcode.MicroPdf417(text).ToRaster(2);
        Assert.Equal(text, image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417 })?.Text);
    }

    [Fact]
    public void BytesRoundTrip()
    {
        byte[] bytes = [.. Enumerable.Range(0, 100).Select(i => (byte)(i * 37))];
        using Raster<Gray8> image = Barcode.MicroPdf417(bytes).ToRaster(2);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417 });
        Assert.Equal(bytes, result?.Bytes.ToArray());
    }

    public static TheoryData<string, int?, float, float> PhotoCases => new()
    {
        { "MICRO PDF", null, 0, 0 },
        { "12345678901234567890", 2, 8, 0 },
        { "MicroPDF417 photo", 3, 90, 0.03f },
        { "LOT 2026-12-01 A", 4, 180, 0.03f },
        { "https://inexin.github.io/Egami/", 4, 5, 0.03f },
        { "TALL AND NARROW", 1, 30, 0.1f },
        { "SHORT AND WIDE", 4, 183, 0.03f },
        { "micropdf417 with lower case letters", 3, 263, 0.03f },
    };

    [Theory]
    [MemberData(nameof(PhotoCases))]
    public void ReadsPhotos(string text, int? columns, float degrees, float tilt)
    {
        Barcode barcode = Barcode.MicroPdf417(text, new MicroPdf417Options { Columns = columns });
        int across = barcode.Modules.Width + 2;
        float span = MathF.Min(700f, across * 6f);
        using Raster<Gray8> photo = Photos.Render(barcode, 800, 800, Photos.Quad(new Vector2(400, 400), span, span * (barcode.Modules.Height + 2) / across, degrees, tilt), seed: (int)degrees);
        BarcodeResult? result = photo.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417 }).SingleOrDefault();
        Assert.NotNull(result);
        Assert.Equal(text, result.Text);
        Assert.Equal(BarcodeFormat.MicroPdf417, result.Format);
    }

    [Fact]
    public void LightOnDarkReadsInverted()
    {
        using Raster<Gray8> image = Raster.Create(400, 200, new Gray8(20));
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            canvas.DrawBarcode(Barcode.MicroPdf417("INVERTED", new MicroPdf417Options { Columns = 2 }), new RectF(40, 50, 320, 100), Rgba8.White);
        }

        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417 });
        Assert.Equal("INVERTED", result?.Text);
        Assert.True(result?.Inverted);
    }

    [Fact]
    public void DamagedModulesAreCorrected()
    {
        // A block of flipped modules over two codeword columns of a few rows: Reed-Solomon restores them.
        Barcode barcode = Barcode.MicroPdf417("DAMAGE 2026 MICRO PDF417", new MicroPdf417Options { Columns = 4 });
        bool[] modules = new bool[barcode.Modules.Width * barcode.Modules.Height];
        for (int y = 0; y < barcode.Modules.Height; y++)
        {
            for (int x = 0; x < barcode.Modules.Width; x++)
            {
                modules[(y * barcode.Modules.Width) + x] = barcode.Modules[x, y] ^ (x >= 30 && x < 34 && y >= 2 && y < 6);
            }
        }

        using Raster<Gray8> image = Barcode.FromModules(BarcodeFormat.MicroPdf417, BarcodeModules.Create(barcode.Modules.Width, barcode.Modules.Height, modules)).ToRaster(4);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417 });
        Assert.Equal("DAMAGE 2026 MICRO PDF417", result?.Text);
        Assert.True(result?.ErrorsCorrected > 0);
    }

    /// <summary>Uppercase text that fills a size's data codewords: a latch to text, then two letters a codeword.</summary>
    private static string Fill(int size) =>
        new([.. Enumerable.Range(0, 2 * (MicroPdf417Encoder.DataCodewords(size) - 1)).Select(i => (char)('A' + ((i * 7) % 26)))]);
}
