using System.Text;

using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>Text that Shift JIS holds, in the QR family: whatever mode each character lands in, the symbol says what it is.</summary>
public class JapaneseTextTests
{
    public static TheoryData<string, bool> Texts => new()
    {
        // The text, and whether a character of it can only be written in bytes, so that the symbol needs the Shift JIS ECI.
        { "a円", false },
        { "5円a", false },
        { "日a", false },
        { "ABC漢DEF", false },
        { "漢字テキスト abc 123", false },
        { "ｱｲｳ", true },
        { "髙", true },
        { "ｱ漢字", true },
        { Ibm(6), true },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void QrReadsBack(string text, bool eci) => Check(Barcode.Qr(text), text, eci ? 20 : null);

    [Theory]
    [MemberData(nameof(Texts))]
    public void RmqrReadsBack(string text, bool eci) => Check(Barcode.Rmqr(text), text, eci ? 20 : null);

    [Theory]
    [InlineData("a円")]
    [InlineData("5円a")]
    [InlineData("日a")]
    [InlineData("±é§")]
    [InlineData("漢§±")]
    public void MicroQrReadsBack(string text) => Check(Barcode.MicroQr(text), text, null);

    [Theory]
    [InlineData("ｱｲｳ")]
    [InlineData("髙")]
    [InlineData("漢ｱ")]
    [InlineData("a円ｱ")]
    public void MicroQrRefusesWhatKanjiModeCannotHold(string text)
    {
        ArgumentException refused = Assert.Throws<ArgumentException>(() => Barcode.MicroQr(text));
        Assert.Contains("rMQR", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASequenceReadsBack()
    {
        const string text = "a円ｱｲｳbcdef漢字";
        IReadOnlyList<Barcode> symbols = Barcode.QrSequence(text, 3);
        BarcodeResult[] parts = [.. symbols.Select(Read)];
        Assert.Equal(text, string.Concat(parts.Select(p => p.Text)));
        Assert.Equal(text, BarcodeResult.Join(parts)?.Text);
    }

    /// <summary>Characters outside Kanji mode's range whose second byte could start a Kanji pair with the next one's first.</summary>
    private static string Ibm(int count)
    {
        Encoding shiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
        return shiftJis.GetString([.. Enumerable.Range(0, count).SelectMany(_ => new byte[] { 0xFA, 0x93 })]);
    }

    private static BarcodeResult Read(Barcode barcode)
    {
        using Raster<Gray8> image = barcode.ToRaster(4);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = barcode.Format, PureBarcode = true });
        Assert.NotNull(result);
        return result;
    }

    private static void Check(Barcode barcode, string text, int? eci)
    {
        BarcodeResult result = Read(barcode);
        Assert.Equal(text, result.Text);
        Assert.Equal(eci, result.Eci);
    }
}
