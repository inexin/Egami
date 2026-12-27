using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>What the factories and the drawing do with unusual, long or borderline input.</summary>
public class EncodingBoundsTests
{
    [Fact]
    public void CreateMakesAMaxiCode()
    {
        Assert.Equal(BarcodeFormat.MaxiCode, Barcode.Create(BarcodeFormat.MaxiCode, "THIS IS A TEST").Format);
    }

    [Fact]
    public void MaxiCodeRefusesLongDataWithoutEncodingIt()
    {
        string text = new('1', 1_000_000);
        byte[] data = new byte[1_000_000];

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode(text));
        Assert.Throws<ArgumentException>(() => Barcode.MaxiCode(data));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Fact]
    public void ALongPdf417SequenceEncodesAboutItsOwnLengthForEachLimit()
    {
        byte[] data = new byte[60_000];
        new Random(1).NextBytes(data);

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<Barcode> symbols = Barcode.Pdf417Sequence(data, 100);

        Assert.Equal(100, symbols.Count);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 400_000_000);
    }

    [Fact]
    public void SequencesRefuseDataThatCannotFitBeforeSplittingIt()
    {
        byte[] data = new byte[2_000_000];

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ArgumentException>(() => Barcode.Pdf417Sequence(data, 2));
        Assert.Throws<ArgumentException>(() => Barcode.QrSequence(data, 16));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-1)]
    public void QrOptionsRefuseALevelThatIsNotOne(int level)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new QrOptions { ErrorCorrection = (QrErrorCorrection)level });
    }

    [Theory]
    [InlineData(13.92f, 300)]
    [InlineData(27.84f, 300)]
    [InlineData(27.84f, 150)]
    public void ASymbolThatFitsExactlyGetsWholePixelModules(float points, int dpi)
    {
        Barcode barcode = Barcode.Qr("A");
        int across = barcode.ToRaster(1).Width;
        int pixels = (int)MathF.Round(points * dpi / 72);
        float side = across * (pixels / across) * 72f / dpi;
        using Raster<Rgba8> page = Raster.Create(pixels + 8, pixels + 8, Rgba8.White);

        using (RasterCanvas<Rgba8> canvas = page.CreateCanvas())
        {
            canvas.Scale(dpi / 72f);
            canvas.DrawBarcode(barcode, new RectF(0, 0, side, side), Rgba8.Black);
        }

        // The finder pattern's outer ring is seven modules wide.
        int first = Enumerable.Range(0, pixels).First(x => page.Row(x)[x].R < 128);
        int ring = Enumerable.Range(first, pixels - first).TakeWhile(x => page.Row(first)[x].R < 128).Count();
        Assert.Equal(7 * (pixels / across), ring);
    }

    [Theory]
    [InlineData("aイABCDEFGH漢字漢字漢字漢字")]
    [InlineData("aレモメリルd")]
    [InlineData("イABCDEFGH123456789012イイイイイイ漢字abcdefgh")]
    public void QrKeepsDoubleByteCharactersWholeAcrossSegments(string text)
    {
        foreach (Barcode barcode in new[] { Barcode.Qr(text), Barcode.Rmqr(text) })
        {
            using Raster<Gray8> image = barcode.ToRaster(4);
            BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = barcode.Format, PureBarcode = true });
            Assert.Equal(text, result?.Text);
        }
    }
}
