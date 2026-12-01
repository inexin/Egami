using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>Read results carry the version, error level and size in modules of the symbol, both from the pure reader and the search.</summary>
public class SymbolDetailsTests
{
    [Fact]
    public void Qr()
    {
        Barcode barcode = Barcode.Qr("ORDER-1180042", new QrOptions { Version = 3, ErrorCorrection = QrErrorCorrection.H });
        foreach (BarcodeResult result in Read(barcode))
        {
            Assert.Equal(3, result.Version);
            Assert.Equal("H", result.ErrorLevel);
            Assert.Equal(new Size(29, 29), result.SymbolSize);
        }
    }

    [Theory]
    [InlineData(QrErrorCorrection.L)]
    [InlineData(QrErrorCorrection.M)]
    [InlineData(QrErrorCorrection.Q)]
    public void QrLevels(QrErrorCorrection level)
    {
        Barcode barcode = Barcode.Qr("LEVELS", new QrOptions { Version = 2, ErrorCorrection = level });
        Assert.All(Read(barcode), r => Assert.Equal(level.ToString(), r.ErrorLevel));
    }

    [Fact]
    public void MicroQr()
    {
        // M1 has no level; M3 at level M.
        Barcode m1 = Barcode.MicroQr("12345");
        foreach (BarcodeResult result in Read(m1))
        {
            Assert.Equal(1, result.Version);
            Assert.Null(result.ErrorLevel);
            Assert.Equal(new Size(11, 11), result.SymbolSize);
        }

        Barcode m3 = Barcode.MicroQr("SN 4711", new MicroQrOptions { ErrorCorrection = QrErrorCorrection.M, MinVersion = 3, RaiseErrorCorrection = false });
        foreach (BarcodeResult result in Read(m3))
        {
            Assert.Equal(3, result.Version);
            Assert.Equal("M", result.ErrorLevel);
            Assert.Equal(new Size(15, 15), result.SymbolSize);
        }
    }

    [Fact]
    public void DataMatrix()
    {
        Barcode barcode = Barcode.DataMatrix("RECTANGLE 42", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle });
        Assert.True(barcode.Modules.Width > barcode.Modules.Height);
        foreach (BarcodeResult result in Read(barcode))
        {
            Assert.Null(result.Version);
            Assert.Null(result.ErrorLevel);
            Assert.Equal(new Size(barcode.Modules.Width, barcode.Modules.Height), result.SymbolSize);
        }
    }

    [Fact]
    public void Pdf417()
    {
        Barcode barcode = Barcode.Pdf417("PDF417 symbol details", new Pdf417Options { Columns = 4, ErrorLevel = 3 });
        foreach (BarcodeResult result in Read(barcode))
        {
            Assert.Null(result.Version);
            Assert.Equal("3", result.ErrorLevel);
            Assert.Equal(4, result.SymbolSize?.Width);
            Assert.InRange(result.SymbolSize?.Height ?? 0, 3, 90);
        }
    }

    [Fact]
    public void Aztec()
    {
        Barcode barcode = Barcode.Aztec("AZTEC LAYERS", new AztecOptions { Compact = true, Layers = 2 });
        foreach (BarcodeResult result in Read(barcode))
        {
            Assert.Equal(2, result.Version);
            Assert.Equal(new Size(barcode.Modules.Width, barcode.Modules.Width), result.SymbolSize);
            Assert.Matches("^[0-9]+%$", result.ErrorLevel);
        }
    }

    [Fact]
    public void LinearHasNone()
    {
        foreach (BarcodeResult result in Read(Barcode.Code128("LINEAR")))
        {
            Assert.Null(result.Version);
            Assert.Null(result.ErrorLevel);
            Assert.Null(result.SymbolSize);
        }
    }

    private static BarcodeResult[] Read(Barcode barcode)
    {
        using Raster<Gray8> image = barcode.ToRaster(4);
        BarcodeResult? pure = image.ReadBarcode(new BarcodeReaderOptions { PureBarcode = true, Formats = barcode.Format });
        BarcodeResult? searched = image.ReadBarcode(new BarcodeReaderOptions { Formats = barcode.Format });
        Assert.NotNull(pure);
        Assert.NotNull(searched);
        return [pure, searched];
    }
}
