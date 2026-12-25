using Egami.Barcodes.Matrix;
using Egami.Barcodes.Reading;
using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>Values at the edges of what a format allows, and linear symbols with modules a little over a pixel wide.</summary>
public class InputLimitTests
{
    [Fact]
    public void AYearOfZeroIsNotADate()
    {
        Assert.False(Gs1.TryParse("(7250)00000101", out _));
        Assert.Throws<FormatException>(() => Gs1.Parse("(7250)00000101"));
        Assert.True(Gs1.TryParse("(7250)00010101", out _));
    }

    [Fact]
    public void ASymbolHoldingAYearOfZeroStillReads()
    {
        QrEncoder.Result? made = QrEncoder.Encode(new QrEncoder.Input("725000000101"u8.ToArray(), Kanji: false, Eci: 0, Gs1: true), 1, false, 0, -1);
        using Raster<Gray8> image = Barcode.FromModules(BarcodeFormat.Qr, made!.Value.Modules).ToRaster(4);
        BarcodeResult result = Assert.Single(image.ReadBarcodes());
        Assert.Equal("725000000101", result.Text);
        Assert.Null(result.Gs1);
    }

    [Theory]
    [InlineData(1020)]
    [InlineData(1026)]
    [InlineData(1029)]
    public void APdf417SymbolHoldsNoMoreThan928Codewords(int length)
    {
        byte[] data = new byte[length];
        Barcode barcode = Barcode.Pdf417(data);
        using Raster<Gray8> image = barcode.ToRaster(2);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Pdf417, PureBarcode = true });
        Assert.NotNull(result);
        Assert.Equal(data, result.Bytes.ToArray());
        int columns = ((barcode.Modules.Width - 1) / 17) - 4, rows = barcode.Modules.Height / 3;
        Assert.InRange(rows * columns, 1, 928);
    }

    [Fact]
    public void ColumnsThatWouldPassTheLimitAreRefused()
    {
        // 1026 bytes make 921 codewords, and 30 columns would take 31 rows, 930.
        Assert.Throws<ArgumentException>(() => Barcode.Pdf417(new byte[1026], new Pdf417Options { Columns = 30 }));
    }

    [Theory]
    [InlineData(1.2f)]
    [InlineData(1.5f)]
    [InlineData(1.8f)]
    [InlineData(1.95f)]
    public void NarrowItfBarsRead(float module)
    {
        Barcode barcode = Barcode.Itf14("1234567890123");
        // Other print on the same line, a quiet zone away on either side.
        float[] print = [.. Enumerable.Repeat(3 * module, 11)];
        List<float> runs = [0, .. print, 40 * module];
        bool dark = false;
        for (int x = 0; x < barcode.Modules.Width; x++)
        {
            if (barcode.Modules[x, barcode.Modules.Height / 2] != dark)
            {
                dark = !dark;
                runs.Add(0);
            }

            runs[^1] += module;
        }

        runs.Add(40 * module);
        runs.AddRange(print);
        float[] offsets = new float[runs.Count + 1];
        for (int i = 0; i < runs.Count; i++)
        {
            offsets[i + 1] = offsets[i] + runs[i];
        }

        LinearRead? read = LinearDecoder.Read([.. runs], offsets, BarcodeFormat.Itf);
        Assert.Equal("12345678901231", read?.Data.Text);
    }

    [Theory]
    [InlineData(1.3f)]
    [InlineData(1.9f)]
    [InlineData(2.6f)]
    public void Code128EdgesDecodeAtFractionalModules(float module)
    {
        // Character 0, widths 2 1 2 2 2 2.
        float[] runs = [2 * module, module, 2 * module, 2 * module, 2 * module, 2 * module];
        Assert.Equal(0, LinearDecoder.EdgeDecode(runs));
    }

    [Fact]
    public void OneRowOfBarsIsNotASymbol()
    {
        using Raster<Gray8> image = Raster.Create(300, 200, new Gray8(255));
        Barcode barcode = Barcode.Code128("ONE-ROW");
        for (int x = 0; x < barcode.Modules.Width; x++)
        {
            if (barcode.Modules[x, 0])
            {
                image.Row(100).Slice(30 + (2 * x), 2).Clear();
            }
        }

        // Other print, so that the picture is searched rather than taken for a rendered symbol.
        for (int y = 10; y < 30; y++)
        {
            image.Row(y).Slice(10, 20).Clear();
        }

        Assert.Empty(image.ReadBarcodes());
    }

    [Fact]
    public void CornersSpanTheLinesASymbolWasReadOn()
    {
        using Raster<Gray8> image = Raster.Create(400, 400, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            canvas.DrawBarcode(Barcode.Code128("CORNERS"), new RectF(40, 110, 320, 70), Rgba8.Black);
        }

        // Other print above and below, so that the picture is searched rather than taken for a rendered symbol.
        image.Row(0).Slice(10, 20).Clear();
        image.Row(399).Slice(10, 20).Clear();
        BarcodeResult result = Assert.Single(image.ReadBarcodes());
        Assert.Equal(4, result.Corners.Count);
        Assert.InRange(result.Corners[3].Y - result.Corners[0].Y, 35, 70);
        Assert.InRange(result.Corners[2].Y - result.Corners[1].Y, 35, 70);
        Assert.True(result.Corners[1].X > result.Corners[0].X);
    }
}
