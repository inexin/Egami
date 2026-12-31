using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>Pictures with many equal symbols, and symbols at the picture's edge.</summary>
public class ReadCrowdedTests
{
    // Draws the symbol's modules, the top left one at (left, top), each module scale pixels wide.
    private static void Stamp(Raster<Gray8> image, BarcodeModules modules, int left, int top, int scale, int height)
    {
        for (int y = 0; y < height; y++)
        {
            Span<Gray8> row = image.Row(top + y);
            for (int x = 0; x < modules.Width * scale; x++)
            {
                if (modules[x / scale, y * modules.Height / height])
                {
                    row[left + x] = new Gray8(0);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompactPdf417EndingAtTheRightEdgeIsRead(bool pure)
    {
        const string Text = "Compact symbol at the edge";
        BarcodeModules modules = Barcode.Pdf417(Text, new Pdf417Options { Compact = true }).Modules;
        const int Scale = 3, Margin = 20;
        int height = modules.Height * Scale;
        using Raster<Gray8> image = Raster.Create((modules.Width * Scale) + Margin, height + (2 * Margin), new Gray8(255));
        Stamp(image, modules, Margin, Margin, Scale, height);

        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Pdf417, PureBarcode = pure });

        Assert.Equal(Text, result?.Text);
    }

    [Fact]
    public void ManyEqualSymbolsAreEachFoundOnce()
    {
        const int Columns = 24, Rows = 2;
        BarcodeModules modules = Barcode.Code39("A").Modules;
        int cell = (modules.Width * 2) + 40;
        using Raster<Gray8> image = Raster.Create(Columns * cell, Rows * 200, new Gray8(255));
        for (int i = 0; i < Columns * Rows; i++)
        {
            Stamp(image, modules, (i % Columns * cell) + 20, (i / Columns * 200) + 10, 2, 100);
        }

        IReadOnlyList<BarcodeResult> results = image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Code39 });

        Assert.Equal(Columns * Rows, results.Count);
        Assert.All(results, r => Assert.Equal("A", r.Text));
        Assert.Equal(Columns * Rows, results.Select(r => ((int)r.Corners[0].X / cell, (int)r.Corners[0].Y / 200)).Distinct().Count());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongPageOfSymbolsOnSingleLinesIsReadQuickly()
    {
        BarcodeModules modules = Barcode.Code39("A").Modules;
        using Raster<Gray8> image = Raster.Create(32_000, 1_500, new Gray8(255));
        for (int k = 1; k <= 29; k++)
        {
            for (int left = 6; left + modules.Width + 6 <= image.Width; left += modules.Width + 6)
            {
                Stamp(image, modules, left, 50 * k, 1, 1);
            }
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Code39 });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }
}
