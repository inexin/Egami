namespace Egami.Barcodes.Tests;

/// <summary>A sequence takes as much data as its symbols hold, without a version given.</summary>
public class QrSequenceCapacityTests
{
    [Theory]
    [InlineData('1', 14166)] // 7,083 digits a symbol.
    [InlineData('A', 8584)]  // 4,292 alphanumeric characters.
    [InlineData('漢', 3632)] // 1,816 Kanji.
    public void TwoFullSymbolsOfOneModeAreMade(char fill, int length)
    {
        var options = new QrOptions { ErrorCorrection = QrErrorCorrection.L };

        IReadOnlyList<Barcode> symbols = Barcode.QrSequence(new string(fill, length), 2, options);

        Assert.Equal(2, symbols.Count);
        Assert.All(symbols, s => Assert.Equal(177, s.Modules.Width)); // Version 40.
    }

    [Fact]
    public void OneDigitMoreThanFitsIsRefused()
    {
        var options = new QrOptions { ErrorCorrection = QrErrorCorrection.L };

        Assert.Throws<ArgumentException>(() => Barcode.QrSequence(new string('1', 14167), 2, options));
    }
}
