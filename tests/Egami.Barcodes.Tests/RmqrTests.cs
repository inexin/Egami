using Egami.Barcodes.Matrix;

namespace Egami.Barcodes.Tests;

public class RmqrTests
{
    [Fact]
    public void FormatWordsAreBchCodesUnderTheirMasks()
    {
        // Data 0 is the mask itself; every word is a BCH(18, 6) code word under its mask: a multiple of the generator 0x1F25.
        Assert.Equal(0x1FAB2, RmqrEncoder.FormatBits(0, finderSide: true));
        Assert.Equal(0x20A7B, RmqrEncoder.FormatBits(0, finderSide: false));
        for (int data = 0; data < 64; data++)
        {
            foreach ((bool side, int mask) in new[] { (true, 0x1FAB2), (false, 0x20A7B) })
            {
                int word = RmqrEncoder.FormatBits(data, side) ^ mask;
                Assert.Equal(data, word >> 12);
                int remainder = word;
                for (int i = 17; i >= 12; i--)
                {
                    if (((remainder >> i) & 1) != 0)
                    {
                        remainder ^= 0x1F25 << (i - 12);
                    }
                }

                Assert.Equal(0, remainder);
            }
        }
    }

    [Fact]
    public void TablesAreConsistent()
    {
        foreach (RmqrSize size in Enum.GetValues<RmqrSize>())
        {
            int version = (int)size;
            string name = size.ToString();
            Assert.Equal(name, $"R{RmqrEncoder.Height(version)}x{RmqrEncoder.Width(version)}");
            Assert.Equal(version, RmqrEncoder.VersionOf(RmqrEncoder.Width(version), RmqrEncoder.Height(version)));
            foreach (int level in new[] { 1, 3 })
            {
                int data = RmqrEncoder.DataCodewords(version, level), check = RmqrEncoder.Total(version) - data;
                Assert.InRange(data, 1, RmqrEncoder.Total(version) - 1);
                Assert.Equal(0, check % RmqrEncoder.Blocks(version, level));
            }

            // The data modules hold every codeword, with fewer than 8 left over.
            int free = RmqrEncoder.FunctionMask(version).Count(f => !f);
            Assert.InRange(free - (RmqrEncoder.Total(version) * 8), 0, 7);
        }

        Assert.Equal(32, Enum.GetValues<RmqrSize>().Length);
    }

    [Theory]
    [InlineData("1", RmqrSize.R11x27)]
    [InlineData("RMQR CODE", RmqrSize.R13x27)]
    [InlineData("Rectangular Micro QR", RmqrSize.R9x59)]
    [InlineData("https://inexin.github.io/Egami/", RmqrSize.R15x43)]
    public void PicksTheSmallestArea(string text, RmqrSize expected)
    {
        Barcode barcode = Barcode.Rmqr(text);
        Assert.Equal(expected, Size(barcode));
        Assert.Equal(BarcodeFormat.Rmqr, barcode.Format);
        Assert.Equal(2, barcode.QuietZone);

        // No symbol of smaller area holds the text.
        foreach (RmqrSize smaller in Enum.GetValues<RmqrSize>().Where(s => Area(s) < Area(expected)))
        {
            Assert.Throws<ArgumentException>(() => Barcode.Rmqr(text, new RmqrOptions { Size = smaller }));
        }
    }

    [Fact]
    public void OptionsAreHonoured()
    {
        Barcode fixedSize = Barcode.Rmqr("1", new RmqrOptions { Size = RmqrSize.R17x139, ErrorCorrection = QrErrorCorrection.H });
        Assert.Equal((RmqrSize.R17x139, 'H'), (Size(fixedSize), Level(fixedSize)));
        Assert.Equal('M', Level(Barcode.Rmqr("1")));
        Assert.Equal(ReferenceTests.Grid(Barcode.Rmqr("HELLO").Modules), ReferenceTests.Grid(Barcode.Create(BarcodeFormat.Rmqr, "HELLO").Modules));
        Assert.Equal(ReferenceTests.Grid(Barcode.Rmqr("HELLO").Modules), ReferenceTests.Grid(Barcode.Rmqr("HELLO"u8).Modules));
        Assert.Equal(2, Barcode.FromModules(BarcodeFormat.Rmqr, Barcode.Rmqr("1").Modules).QuietZone);
        Assert.Equal("(01)09501101530003(10)AB12", Barcode.Rmqr(Gs1.Parse("(01)09501101530003(10)AB12")).HumanReadableText);
        Assert.Null(Barcode.Rmqr("text").HumanReadableText);

        // Capacity of R17x139 at level M: 361 digits, 219 alphanumerics, 150 bytes.
        Assert.Equal(RmqrSize.R17x139, Size(Barcode.Rmqr(new string('9', 361))));
        Assert.Equal(RmqrSize.R17x139, Size(Barcode.Rmqr(new string('A', 219))));
        Assert.Equal(RmqrSize.R17x139, Size(Barcode.Rmqr(new string('a', 150))));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(new string('9', 362)));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(new string('A', 220)));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(new string('a', 151)));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(new string('a', 100), new RmqrOptions { ErrorCorrection = QrErrorCorrection.H }));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(""));
        Assert.Throws<ArgumentException>(() => Barcode.Rmqr(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RmqrOptions { ErrorCorrection = QrErrorCorrection.L });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RmqrOptions { ErrorCorrection = QrErrorCorrection.Q });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RmqrOptions { Size = (RmqrSize)0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new RmqrOptions { Size = (RmqrSize)33 });
    }

    [Fact]
    public void FunctionPatternsAreInPlace()
    {
        BarcodeModules m = Barcode.Rmqr("PATTERNS", new RmqrOptions { Size = RmqrSize.R11x59 }).Modules;
        int w = m.Width, h = m.Height;
        Assert.Equal((59, 11), (w, h));

        // Finder at the top left, sub-finder at the bottom right, timing on the edges, corner patterns.
        for (int i = 0; i < 7; i++)
        {
            Assert.True(m[i, 0] && m[0, i] && m[i, 6] && m[6, i]);
        }

        Assert.True(m[w - 5, h - 5] && m[w - 1, h - 1] && !m[w - 4, h - 4] && m[w - 3, h - 3]);
        // The alignment columns (19 and 39) are dark at both ends.
        for (int x = 8; x < w - 5; x++)
        {
            Assert.Equal(x % 2 == 0 || x is 19 or 39, m[x, 0]);
            Assert.Equal(x % 2 == 0 || x is 19 or 39, m[x, h - 1]);
        }

        Assert.True(m[w - 2, 0] && !m[w - 2, 1] && m[w - 1, 1]);
        Assert.True(m[0, h - 2] && !m[1, h - 2] && m[1, h - 1]);

        // The alignment columns of R11x59 at 19 and 39: timing down them, 3 x 3 rings at the ends.
        foreach (int c in new[] { 19, 39 })
        {
            for (int y = 0; y < h; y++)
            {
                Assert.Equal(y % 2 == 0, m[c, y]);
            }

            Assert.True(m[c - 1, 1] && m[c + 1, 1] && m[c - 1, h - 2] && m[c + 1, h - 2]);
        }
    }

    private static RmqrSize Size(Barcode barcode) => (RmqrSize)RmqrEncoder.VersionOf(barcode.Modules.Width, barcode.Modules.Height);

    private static int Area(RmqrSize size) => RmqrEncoder.Width((int)size) * RmqrEncoder.Height((int)size);

    /// <summary>The level in the format word beside the finder.</summary>
    private static char Level(Barcode barcode)
    {
        int version = (int)Size(barcode), word = 0;
        foreach ((int x, int y, int bit) in RmqrEncoder.FormatPositions(version, finderSide: true))
        {
            word |= (barcode.Modules[x, y] ? 1 : 0) << bit;
        }

        int data = Enumerable.Range(0, 64).Single(d => RmqrEncoder.FormatBits(d, finderSide: true) == word);
        Assert.Equal(version - 1, data & 31);
        return data >= 32 ? 'H' : 'M';
    }
}
