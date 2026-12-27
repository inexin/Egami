using System.Diagnostics;
using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>That the search finds every symbol of a picture, gives its corners in order, and keeps its work bounded.</summary>
public class SearchCompletenessTests
{
    private static Raster<Gray8> Picture(int width, int height, byte paper, params (Barcode Barcode, RectF Place)[] symbols)
    {
        Raster<Gray8> image = Raster.Create(width, height, new Gray8(paper));
        using RasterCanvas<Gray8> canvas = image.CreateCanvas();
        foreach ((Barcode barcode, RectF place) in symbols)
        {
            canvas.DrawBarcode(barcode, place, Rgba8.Black);
        }

        return image;
    }

    private static void Fill(Raster<Gray8> image, int left, int top, int width, int height, byte level)
    {
        for (int y = top; y < top + height; y++)
        {
            for (int x = left; x < left + width; x++)
            {
                image.Row(y)[x] = new Gray8(level);
            }
        }
    }

    /// <summary>Draws a symbol's modules as squares of whole pixels.</summary>
    private static void Stamp(Raster<Gray8> image, Barcode barcode, int left, int top, int module, byte level = 0, bool turned = false)
    {
        BarcodeModules modules = barcode.Modules!;
        for (int y = 0; y < modules.Height; y++)
        {
            for (int x = 0; x < modules.Width; x++)
            {
                if (modules[x, y])
                {
                    (int column, int row) = turned ? (modules.Height - 1 - y, x) : (x, y);
                    Fill(image, left + (column * module), top + (row * module), module, module, level);
                }
            }
        }
    }

    [Fact]
    public void AnAztecCodeInADarkFrameIsFound()
    {
        using Raster<Gray8> image = Raster.Create(400, 400, new Gray8(0));
        Fill(image, 50, 50, 300, 300, 255);
        Barcode aztec = Barcode.Aztec("framed");
        int side = aztec.Modules!.Width * 6;
        Stamp(image, aztec, (400 - side) / 2, (400 - side) / 2, 6);
        BarcodeResult result = Assert.Single(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Aztec }));
        Assert.Equal("framed", result.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AztecCornersStartAtTheSymbolsTopLeft(int quarterTurns)
    {
        using Raster<Gray8> upright = Picture(360, 360, 255);
        Barcode aztec = Barcode.Aztec("which way up");
        int side = aztec.Modules!.Width * 6, left = (360 - side) / 2;
        Stamp(upright, aztec, left, left, 6);

        // Turned clockwise, with a speck that keeps the pure reader from taking the picture as one upright symbol.
        using Raster<Gray8> image = Raster.Create(360, 360, new Gray8(255));
        for (int y = 0; y < 360; y++)
        {
            for (int x = 0; x < 360; x++)
            {
                (int tx, int ty) = (x, y);
                for (int turn = 0; turn < quarterTurns; turn++)
                {
                    (tx, ty) = (359 - ty, tx);
                }

                image.Row(ty)[tx] = upright.Row(y)[x];
            }
        }

        Fill(image, 2, 2, 6, 6, 0);
        BarcodeResult result = Assert.Single(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Aztec }));

        // The symbol's top left corner is the picture's top left, then top right, bottom right and bottom left as it turns.
        Vector2[] places = [new(left, left), new(360 - left, left), new(360 - left, 360 - left), new(left, 360 - left)];
        for (int i = 0; i < 4; i++)
        {
            Assert.True(Vector2.Distance(places[(i + quarterTurns) % 4], result.Corners[i]) < 8, $"corner {i} is at {result.Corners[i]}");
        }
    }

    [Theory]
    [InlineData(37)]
    [InlineData(63)]
    public void TheLongestRectangularDataMatrixSymbolsAreFound(int length)
    {
        string text = new('~', length);
        Barcode barcode = Barcode.DataMatrix(text, new DataMatrixOptions { Shape = DataMatrixShape.Rectangle, AllowDmre = true });
        BarcodeModules modules = barcode.Modules!;
        Assert.True(modules.Width >= modules.Height * 10);
        using Raster<Gray8> image = Picture((modules.Width * 5) + 80, 200, 255);
        Stamp(image, barcode, 40, 40, 5);
        Fill(image, 2, 180, 6, 6, 0);
        BarcodeResult result = Assert.Single(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.DataMatrix }));
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public void ALargeScanWithShadedPaperKeepsTheShadingLight()
    {
        using Raster<Gray8> image = Raster.Create(1700, 2340, new Gray8(228));
        Fill(image, 0, 2100, 1700, 240, 204);
        Barcode qr = Barcode.Qr("on a large page");
        Stamp(image, qr, 500, 700, 28, 20);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { PureBarcode = true });
        Assert.Equal("on a large page", result?.Text);
    }

    [Fact]
    public void EveryLinearSymbolInARowIsRead()
    {
        using Raster<Gray8> image = Picture(
            1200, 200, 255,
            (Barcode.Code128("LEFT"), new RectF(20, 40, 320, 120)),
            (Barcode.Code128("MIDDLE"), new RectF(420, 40, 340, 120)),
            (Barcode.Code128("RIGHT"), new RectF(850, 40, 320, 120)));
        IReadOnlyList<BarcodeResult> results = image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Code128 });
        Assert.Equal(["LEFT", "MIDDLE", "RIGHT"], results.Select(r => r.Text));
    }

    [Theory]
    [InlineData(40, 640)]
    [InlineData(700, 40)]
    public void EqualLinearSymbolsApartAreTwoResults(int x, int y)
    {
        Barcode ean = Barcode.Ean13("4006381333931");
        using Raster<Gray8> image = Picture(1100, 820, 255, (ean, new RectF(40, 40, 380, 160)), (ean, new RectF(x, y, 380, 160)));
        IReadOnlyList<BarcodeResult> results = image.ReadBarcodes();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.Corners.Max(c => c.X) - r.Corners.Min(c => c.X) < 400, "one result spans both"));
    }

    [Fact]
    public void EqualSymbolsSideBySideAreTwoResults()
    {
        Barcode qr = Barcode.Qr("twin");
        using Raster<Gray8> image = Picture(520, 260, 255);
        Stamp(image, qr, 32, 40, 8);
        Stamp(image, qr, 264, 40, 8);
        IReadOnlyList<BarcodeResult> results = image.ReadBarcodes();
        Assert.Equal(["twin", "twin"], results.Select(r => r.Text));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MicroPdf417AskedForAloneIsSearched(bool lightOnDark)
    {
        byte paper = lightOnDark ? (byte)0 : (byte)255, ink = lightOnDark ? (byte)255 : (byte)0;
        Barcode micro = Barcode.MicroPdf417("alone");
        using Raster<Gray8> image = Picture(400, 300, paper);
        Stamp(image, micro, 150, 40, 3, ink, turned: true);
        Fill(image, 10, 10, 60, 60, ink);
        var options = new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417, Effort = lightOnDark ? 5 : 4 };
        BarcodeResult result = Assert.Single(image.ReadBarcodes(options));
        Assert.Equal("alone", result.Text);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ManyStartPatternsTakeBoundedWork()
    {
        // Every row repeats the pattern that starts a PDF417 row, so every column of it looks like a symbol's edge.
        ReadOnlySpan<int> pattern = [8, 1, 1, 1, 1, 1, 1, 3];
        using Raster<Gray8> image = Raster.Create(1600, 1600, new Gray8(255));
        for (int y = 0; y < 1600; y++)
        {
            for (int x = 0, i = 0; x < 1600; x += pattern[i++ % 8])
            {
                for (int d = 0; i % 2 == 0 && d < pattern[i % 8] && x + d < 1600; d++)
                {
                    image.Row(y)[x + d] = new Gray8(0);
                }
            }
        }

        var options = new BarcodeReaderOptions { Formats = BarcodeFormat.Pdf417, Effort = 2, Context = new EgamiContext { MaxParallelism = 1 } };
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(image.ReadBarcodes(options));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1_000_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyFinderPatternsOfNoSymbolTakeBoundedTime()
    {
        // Bare finder patterns in a grid: any three in a corner could be a symbol's, and none has the rest.
        const int Module = 16, Pitch = 9 * Module;
        using Raster<Gray8> image = Raster.Create(8 * Pitch, 8 * Pitch, new Gray8(255));
        for (int row = 0; row < 8; row++)
        {
            for (int column = 0; column < 8; column++)
            {
                int x = (column * Pitch) + Module, y = (row * Pitch) + Module;
                Fill(image, x, y, 7 * Module, 7 * Module, 0);
                Fill(image, x + Module, y + Module, 5 * Module, 5 * Module, 255);
                Fill(image, x + (2 * Module), y + (2 * Module), 3 * Module, 3 * Module, 0);
            }
        }

        var clock = Stopwatch.StartNew();
        Assert.Empty(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Qr, TryInverted = false }));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(6), $"took {clock.Elapsed}");
    }

    [Fact]
    [Trait("Category", "Timing")]
    [Trait("Category", "Slow")]
    public void APictureFullOfFinderPatternsTakesBoundedTime()
    {
        const int Size = 3600;
        using Raster<Gray8> image = Raster.Create(Size, Size, new Gray8(255));
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int u = x % 9, v = y % 9;
                if (u < 7 && v < 7 && (Math.Max(Math.Abs(u - 3), Math.Abs(v - 3)) != 2))
                {
                    image.Row(y)[x] = new Gray8(0);
                }
            }
        }

        var clock = Stopwatch.StartNew();
        image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Qr, TryInverted = false });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }
}
