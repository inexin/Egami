using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

public class StructuredAppendTests
{
    private const string Message = "Structured append splits one message over several symbols: 0123456789012345678901234567890 ABCDEFGHIJ.";

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(16)]
    public void QrSequenceJoins(int count)
    {
        IReadOnlyList<Barcode> symbols = Barcode.QrSequence(Message, count);
        Assert.Equal(count, symbols.Count);
        List<BarcodeResult> parts = [.. symbols.Select(Read)];
        int parity = Message.Aggregate(0, (p, c) => p ^ c);
        for (int i = 0; i < count; i++)
        {
            StructuredAppend info = parts[i].StructuredAppend!;
            Assert.Equal(i, info.Position);
            Assert.Equal(count, info.Count);
            Assert.Equal(parity.ToString(System.Globalization.CultureInfo.InvariantCulture), info.Id);
            Assert.Equal(i == count - 1, info.IsLast);
        }

        Assert.Equal(Message, string.Concat(parts.Select(p => p.Text)));
        parts.Reverse();
        BarcodeResult? joined = BarcodeResult.Join(parts);
        Assert.NotNull(joined);
        Assert.Equal(Message, joined.Text);
        Assert.Null(joined.StructuredAppend);
    }

    [Theory]
    [InlineData("\u00c9t\u00e9 \u00e0 Paris, caf\u00e9 cr\u00e8me")]
    [InlineData("\u0395\u03bb\u03bb\u03b7\u03bd\u03b9\u03ba\u03ac \u03ba\u03b1\u03b9 \u0395\u03bb\u03bb\u03ac\u03b4\u03b1")]
    [InlineData("\u65e5\u672c\u8a9e\u306e\u30c6\u30ad\u30b9\u30c8\u3092\u5206\u3051\u308b")]
    public void QrSequenceKeepsCharactersWhole(string text)
    {
        List<BarcodeResult> parts = [.. Barcode.QrSequence(text, 3).Select(Read)];
        Assert.Equal(text, BarcodeResult.Join(parts)?.Text);
    }

    [Fact]
    public void QrSequenceSplitsWhereAPartCostsMoreThanTheWhole()
    {
        // Found by fuzzing: a part may take more bits than the whole message, which the split must allow for.
        List<BarcodeResult> parts = [.. Barcode.QrSequence("===22", 2).Select(Read)];
        Assert.Equal("===22", BarcodeResult.Join(parts)?.Text);
    }

    [Fact]
    public void QrSequenceOfBytesJoins()
    {
        byte[] bytes = [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 7))];
        List<BarcodeResult> parts = [.. Barcode.QrSequence(bytes, 4, new QrOptions { ErrorCorrection = QrErrorCorrection.L }).Select(Read)];
        Assert.Equal(bytes, BarcodeResult.Join(parts)?.Bytes.ToArray());
    }

    [Fact]
    public void Pdf417SequenceJoins()
    {
        var macro = new MacroPdf417Options { FileId = "123456", FileName = "notes.txt" };
        IReadOnlyList<Barcode> symbols = Barcode.Pdf417Sequence(Message, 3, null, macro);
        List<BarcodeResult> parts = [.. symbols.Select(Read)];
        for (int i = 0; i < 3; i++)
        {
            StructuredAppend info = parts[i].StructuredAppend!;
            Assert.Equal(i, info.Position);
            Assert.Equal(3, info.Count);
            Assert.Equal("123456", info.Id);
            Assert.Equal("notes.txt", info.FileName);
            Assert.Equal(i == 2, info.IsLast);
        }

        Assert.Equal(Message, BarcodeResult.Join([parts[2], parts[0], parts[1]])?.Text);
    }

    [Fact]
    public void Pdf417SequenceWithoutCountJoinsByItsLastSegment()
    {
        List<BarcodeResult> parts = [.. Barcode.Pdf417Sequence(Message, 4, null, new MacroPdf417Options { SegmentCount = false }).Select(Read)];
        Assert.All(parts, p => Assert.Null(p.StructuredAppend!.Count));
        Assert.Equal(6, parts[0].StructuredAppend!.Id.Length);
        Assert.Equal(Message, BarcodeResult.Join(parts)?.Text);
        Assert.Null(BarcodeResult.Join(parts.Take(3)));
    }

    [Fact]
    public void JoinRefusesIncompleteOrMixedSets()
    {
        List<BarcodeResult> qr = [.. Barcode.QrSequence(Message, 3).Select(Read)];
        List<BarcodeResult> other = [.. Barcode.QrSequence(Message + "!", 3).Select(Read)];
        Assert.Null(BarcodeResult.Join(qr.Take(2)));
        Assert.Null(BarcodeResult.Join([qr[0], qr[1], other[2]]));
        Assert.Null(BarcodeResult.Join([]));
        Assert.Null(BarcodeResult.Join([Read(Barcode.Qr("PLAIN"))]));
        Assert.Equal(Message, BarcodeResult.Join([.. qr, qr[1]])?.Text);
        Assert.Throws<ArgumentNullException>(() => BarcodeResult.Join(null!));
    }

    [Fact]
    public void AllPartsReadFromOneImage()
    {
        IReadOnlyList<Barcode> symbols = Barcode.QrSequence(Message, 4);
        using Raster<Gray8> image = Raster.Create(1000, 260, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            for (int i = 0; i < symbols.Count; i++)
            {
                canvas.DrawBarcode(symbols[i], new RectF(20 + (i * 245), 20, 220, 220), Rgba8.Black);
            }
        }

        IReadOnlyList<BarcodeResult> results = image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Qr });
        Assert.Equal(4, results.Count);
        Assert.Equal(Message, BarcodeResult.Join(results)?.Text);
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Barcode.QrSequence(Message, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Barcode.QrSequence(Message, 17));
        Assert.Throws<ArgumentException>(() => Barcode.QrSequence("AB", 3));
        Assert.Throws<ArgumentException>(() => Barcode.QrSequence(Message, 2, new QrOptions { Version = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Barcode.Pdf417Sequence(Message, 1));
        Assert.Throws<ArgumentException>(() => new MacroPdf417Options { FileId = "12" });
        Assert.Throws<ArgumentException>(() => new MacroPdf417Options { FileId = "900" });
        Assert.Throws<ArgumentException>(() => new MacroPdf417Options { FileName = "caf\u00e9" });
    }

    private static BarcodeResult Read(Barcode barcode)
    {
        using Raster<Gray8> image = barcode.ToRaster(3);
        return image.ReadBarcode(new BarcodeReaderOptions { Formats = barcode.Format, PureBarcode = true })
            ?? throw new InvalidOperationException("The symbol did not read.");
    }
}
