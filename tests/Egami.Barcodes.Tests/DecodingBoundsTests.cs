using Egami.Barcodes.Matrix;
using Egami.Barcodes.Reading;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>What the decoders make of data laid out in less common but valid ways, and of damaged or cut symbols.</summary>
public class DecodingBoundsTests
{
    private const string Gtin = "0109506000134352";

    [Fact]
    public void AnAztecFnc1AfterALatchIsTheFirstCharacter()
    {
        var bits = new BitBuffer();
        bits.Append(30, 5); // latch to digits
        bits.Append(0, 4); // shift to punctuation
        bits.Append(0, 5); // FLG(n)
        bits.Append(0, 3); // n = 0: FNC1
        foreach (char digit in Gtin)
        {
            bits.Append(digit - '0' + 2, 4);
        }

        DecodedData? data = AztecDecoder.Parse(bits);

        Assert.Equal("(01)09506000134352", data?.Text);
        Assert.NotNull(data?.Gs1);
    }

    [Fact]
    public void ADataMatrixDigitPairBelongsToTheEciCharacterSet()
    {
        // ECI 25 (UTF-16BE): 00 31 30 42, its middle two bytes written as one digit pair.
        DecodedData? data = DataMatrixDecoder.Parse([241, 26, 1, 140, 67]);

        Assert.Equal("1あ", data?.Text);
    }

    [Fact]
    public void ADataMatrixFnc1AfterAStructuredAppendHeaderMarksGs1()
    {
        DecodedData? data = DataMatrixDecoder.Parse([233, 1, 1, 1, 232, 131, 139, 180, 190, 130, 143, 173, 182]);

        Assert.Equal("(01)09506000134352", data?.Text);
        Assert.NotNull(data?.Gs1);
    }

    [Theory]
    [InlineData(0, new byte[] { 0x81 }, "ü")]
    [InlineData(2, new byte[] { 0x81 }, "ü")]
    [InlineData(13, new byte[] { 0xA1 }, "ก")]
    [InlineData(31, new byte[] { 0xD6, 0xD0 }, "中")]
    [InlineData(32, new byte[] { 0xD6, 0xD0 }, "中")]
    [InlineData(34, new byte[] { 0, 0, 0, 0x41 }, "A")]
    [InlineData(35, new byte[] { 0x41, 0, 0, 0 }, "A")]
    public void BytesAreReadInTheCharacterSetTheirEciNames(int eci, byte[] bytes, string expected)
    {
        var text = new TextBuilder();
        text.SetEci(eci);
        text.Append(bytes);

        Assert.Equal(expected, text.Text());
    }

    [Theory]
    [InlineData(new[] { 901, 927, 26, 195, 164 }, false, "ä")]
    [InlineData(new[] { 901, 65, 66, 927, 26, 67 }, false, "ABC")]
    [InlineData(new[] { 927, 26, 195, 164 }, true, "ä")]
    [InlineData(new[] { 902, 1, 624, 434, 632, 282, 200, 927, 26, 1, 624, 434, 632, 282, 200 }, false, "000213298174000000213298174000")]
    public void APdf417EciLeavesTheCompactionModeAsItWas(int[] codewords, bool micro, string expected)
    {
        Assert.Equal(expected, Pdf417Decoder.Parse(codewords, micro)?.Text);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(6, -1)]
    [InlineData(7, -1)]
    public void Pdf417ErasuresLeaveTwoCheckCodewords(int erased, int result)
    {
        // All zeros is a codeword of the code.
        int[] codewords = new int[11];

        Assert.Equal(result, Pdf417Decoder.Correct(codewords, 7, [.. Enumerable.Range(0, erased)]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    public void AnRmqrSymbolWithFnc1InSecondPositionReads(int version)
    {
        int micro = RmqrEncoder.Variant + version;
        var bits = new BitBuffer();
        bits.Append(0b110, 3);
        bits.Append(37, 8);
        bits.Append(0b001, 3);
        bits.Append(3, QrEncoder.CountBits(0, 0, micro));
        bits.Append(123, 10);

        Assert.Equal("123", QrDecoder.Parse(bits.ToBytes(), version, micro: micro, length: bits.Count)?.Text);
    }

    [Fact]
    public void AQrPercentSignIsTheSeparatorWithFnc1InSecondPosition()
    {
        var bits = new BitBuffer();
        bits.Append(0b1001, 4);
        bits.Append(37, 8);
        bits.Append(0b0010, 4);
        bits.Append(6, 9);
        const string Set = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        const string Data = "AB%C%%";
        for (int i = 0; i < Data.Length; i += 2)
        {
            bits.Append((Set.IndexOf(Data[i], StringComparison.Ordinal) * 45) + Set.IndexOf(Data[i + 1], StringComparison.Ordinal), 11);
        }

        DecodedData? data = QrDecoder.Parse(bits.ToBytes(), 1);

        Assert.Equal("AB\u001DC%", data?.Text);
        Assert.Null(data?.Gs1);
    }

    [Theory]
    [InlineData("12345670")]
    [InlineData("1234567895")]
    public void AnItfCutByThePictureEdgeDoesNotReadAsAShorterNumber(string digits)
    {
        using Raster<Gray8> whole = Barcode.Itf(digits).ToRaster(3);
        var options = new BarcodeReaderOptions { Formats = BarcodeFormat.Itf };
        for (int width = whole.Width / 3; width < whole.Width; width += 2)
        {
            using Raster<Gray8> cut = Raster.Create(width, whole.Height, new Gray8(255));
            for (int y = 0; y < cut.Height; y++)
            {
                whole.Row(y)[..width].CopyTo(cut.Row(y));
            }

            string? text = cut.ReadBarcode(options)?.Text;
            Assert.True(text is null || text == digits, $"Cut to {width} pixels it reads {text}.");
        }
    }

    [Fact]
    public void ManyDataBarExpandedSymbolsInOnePictureAreAllRead()
    {
        const int Across = 5, Count = 75, Scale = 2;
        Raster<Gray8>[] symbols = [.. Enumerable.Range(1, Count).Select(i => Barcode.DataBarExpanded($"(01)09506000134352(10)LOT{i}").ToRaster(Scale))];
        try
        {
            int width = symbols.Max(s => s.Width) + 40, height = symbols.Max(s => s.Height) + 20;
            using Raster<Gray8> sheet = Raster.Create(width * Across, height * (Count / Across), new Gray8(255));
            for (int i = 0; i < Count; i++)
            {
                for (int y = 0; y < symbols[i].Height; y++)
                {
                    symbols[i].Row(y).CopyTo(sheet.Row((i / Across * height) + 10 + y)[((i % Across * width) + 20)..]);
                }
            }

            IReadOnlyList<BarcodeResult> results = sheet.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.DataBarExpanded });

            Assert.Equal(Count, results.Select(r => r.Text).Distinct().Count());
        }
        finally
        {
            foreach (Raster<Gray8> symbol in symbols)
            {
                symbol.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pdf417CornersTakeInTheStopPatternAndTheLastRow(bool pure)
    {
        const int Scale = 4;
        Barcode barcode = Barcode.Pdf417("CORNERS", new Pdf417Options { Columns = 2 });
        using Raster<Gray8> image = barcode.ToRaster(Scale);
        int first = Enumerable.Range(0, image.Height).First(y => image.Row(y).Contains(new Gray8(0)));
        int left = image.Row(first).IndexOf(new Gray8(0)), right = image.Row(first).LastIndexOf(new Gray8(0)) + 1;

        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Pdf417, PureBarcode = pure });

        Assert.NotNull(result);
        Assert.InRange(result.Corners[0].X, left - Scale, left + Scale);
        Assert.InRange(result.Corners[1].X, right - (2 * Scale), right + (2 * Scale));
        Assert.InRange(result.Corners[2].X, right - (2 * Scale), right + (2 * Scale));

        // Read as a rendered symbol, every row of pixels is looked at, and the bottom corners are on its lower edge.
        int end = Enumerable.Range(0, image.Height).Last(y => image.Row(y).Contains(new Gray8(0))) + 1;
        float slack = pure ? 0.5f : Scale;
        Assert.InRange(result.Corners[2].Y, end - slack, end + slack);
    }
}
