using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>Equal linear symbols below each other are each a symbol; one symbol with a marked middle stays one.</summary>
public class ReadStackedTests
{
    private const int Module = 2, Tall = 60, Margin = 20;

    private static Barcode Symbol(BarcodeFormat format) => format switch
    {
        BarcodeFormat.Code39 => Barcode.Code39("ABC123"),
        BarcodeFormat.Code128 => Barcode.Create(format, "ABC123"),
        BarcodeFormat.Ean13 => Barcode.Create(format, "4006381333931"),
        _ => Barcode.Create(format, "12345678"),
    };

    // A sheet of equal labels, their bars Tall pixels high and gap pixels apart.
    private static Raster<Gray8> Sheet(BarcodeFormat format, int columns, int rows, int gap, out int cell)
    {
        BarcodeModules modules = Symbol(format).Modules!;
        cell = (modules.Width * Module) + (2 * Margin);
        Raster<Gray8> image = Raster.Create(columns * cell, (rows * (Tall + gap)) + Margin, new Gray8(255));
        for (int i = 0; i < columns * rows; i++)
        {
            int left = (i % columns * cell) + Margin, top = (i / columns * (Tall + gap)) + Margin;
            for (int y = 0; y < Tall; y++)
            {
                for (int x = 0; x < modules.Width * Module; x++)
                {
                    if (modules[x / Module, 0])
                    {
                        image.Row(top + y)[left + x] = new Gray8(0);
                    }
                }
            }
        }

        return image;
    }

    [Theory]
    [InlineData(BarcodeFormat.Code39, 1, 40)]
    [InlineData(BarcodeFormat.Code128, 1, 40)]
    [InlineData(BarcodeFormat.Ean13, 1, 40)]
    [InlineData(BarcodeFormat.Itf, 1, 40)]
    [InlineData(BarcodeFormat.Code39, 3, 40)]
    [InlineData(BarcodeFormat.Code39, 1, 8)]
    public void EqualSymbolsBelowEachOtherAreEachRead(BarcodeFormat format, int columns, int gap)
    {
        const int Rows = 5;
        using Raster<Gray8> image = Sheet(format, columns, Rows, gap, out int cell);
        foreach (bool inverted in new[] { false, true })
        {
            if (inverted)
            {
                for (int y = 0; y < image.Height; y++)
                {
                    foreach (ref Gray8 pixel in image.Row(y))
                    {
                        pixel = new Gray8((byte)(255 - pixel.L));
                    }
                }
            }

            IReadOnlyList<BarcodeResult> results = image.ReadBarcodes(new BarcodeReaderOptions { Formats = format, TryInverted = inverted });

            Assert.Equal(columns * Rows, results.Count);
            Assert.All(results, r => Assert.True(r.Corners.Max(c => c.Y) - r.Corners.Min(c => c.Y) <= Tall, "one label's height"));
            Assert.Equal(columns * Rows, results.Select(r => ((int)r.Corners[0].X / cell, (int)(r.Corners[0].Y - Margin) / (Tall + gap))).Distinct().Count());
        }
    }

    [Fact]
    public void EqualSymbolsTurnedOnTheirSidesAreEachRead()
    {
        using Raster<Gray8> flat = Sheet(BarcodeFormat.Code39, 1, 5, 40, out _);
        using Raster<Gray8> image = Raster.Create(flat.Height, flat.Width, new Gray8(255));
        for (int y = 0; y < flat.Height; y++)
        {
            for (int x = 0; x < flat.Width; x++)
            {
                image.Row(x)[flat.Height - 1 - y] = flat.Row(y)[x];
            }
        }

        Assert.Equal(5, image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Code39 }).Count);
    }

    [Theory]
    [InlineData(1, 1f, (byte)255)]   // A scratch across the whole symbol.
    [InlineData(2, 1f, (byte)255)]
    [InlineData(20, 0.8f, (byte)255)] // A wide patch that leaves some bars.
    [InlineData(20, 1f, (byte)150)]   // Glare that leaves the bars fainter.
    public void ASymbolWithAMarkedMiddleIsOne(int height, float width, byte level)
    {
        using Raster<Gray8> image = Sheet(BarcodeFormat.Code39, 1, 1, 20, out int cell);
        for (int y = Margin + 20; y < Margin + 20 + height; y++)
        {
            Span<Gray8> row = image.Row(y);
            for (int x = 0; x < (int)(cell * width); x++)
            {
                row[x] = level == 255 ? new Gray8(255) : new Gray8(Math.Max(row[x].L, level));
            }
        }

        Assert.Single(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Code39 }));
    }
}
