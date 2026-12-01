using System.Numerics;

using Egami.Barcodes.Matrix;
using Egami.Drawing;
using Egami.Pixels;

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

    public static TheoryData<string, RmqrSize?, float, float> PhotoCases => new()
    {
        { "12345", null, 0, 0 },
        { "RMQR", RmqrSize.R7x43, 8, 0 },
        { "Rectangular Micro QR", null, 90, 0.1f },
        { "LOT 2026-12-01 A", RmqrSize.R9x77, 170, 0.15f },
        { "https://inexin.github.io/Egami/", RmqrSize.R11x99, 225, 0.1f },
        { new string('7', 200), RmqrSize.R17x139, 3, 0.1f },
        { "rmqr 17x139 photo text with lower case letters", RmqrSize.R17x139, 300, 0.1f },
        { "SHORT AND WIDE", RmqrSize.R7x139, 12, 0.1f },
    };

    [Theory]
    [MemberData(nameof(PhotoCases))]
    public void ReadsPhotos(string text, RmqrSize? size, float degrees, float tilt)
    {
        Barcode barcode = Barcode.Rmqr(text, new RmqrOptions { Size = size });
        int columns = barcode.Modules.Width + 4;
        float span = MathF.Min(760f, columns * 7f);
        using Raster<Gray8> photo = Photos.Render(barcode, 800, 800, Photos.Quad(new Vector2(400, 400), span, span * (barcode.Modules.Height + 4) / columns, degrees, tilt), seed: (int)degrees);
        BarcodeResult? result = photo.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr }).SingleOrDefault();
        Assert.NotNull(result);
        Assert.Equal(text, result.Text);
        Assert.Equal(BarcodeFormat.Rmqr, result.Format);
        Assert.Equal((int)Size(barcode), result.Version);
        Assert.Equal("M", result.ErrorLevel);
        Assert.Equal(new Size(barcode.Modules.Width, barcode.Modules.Height), result.SymbolSize);
    }

    [Theory]
    [InlineData(QrErrorCorrection.M)]
    [InlineData(QrErrorCorrection.H)]
    public void EverySizeReads(QrErrorCorrection level)
    {
        foreach (RmqrSize size in Enum.GetValues<RmqrSize>())
        {
            Barcode barcode = Barcode.Rmqr("1", new RmqrOptions { Size = size, ErrorCorrection = level });
            using Raster<Gray8> image = barcode.ToRaster(3);
            foreach (bool pure in new[] { true, false })
            {
                BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr, PureBarcode = pure });
                Assert.True(result is { Text: "1" }, $"{size} {level} pure: {pure}");
                Assert.Equal((int)size, result.Version);
                Assert.Equal(level.ToString(), result.ErrorLevel);
            }
        }
    }

    [Fact]
    public void MirroredReads()
    {
        Vector2[] quad = Photos.Quad(new Vector2(320, 320), 500, 500 * 17 / 63f, 15);
        (quad[0], quad[1], quad[2], quad[3]) = (quad[1], quad[0], quad[3], quad[2]);
        using Raster<Gray8> photo = Photos.Render(Barcode.Rmqr("MIRROR 42", new RmqrOptions { Size = RmqrSize.R13x59 }), 640, 640, quad);
        BarcodeResult? result = photo.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr });
        Assert.Equal("MIRROR 42", result?.Text);
        Assert.True(result?.Mirrored);
    }

    [Fact]
    public void LightOnDarkReadsInverted()
    {
        using Raster<Gray8> image = Raster.Create(400, 200, new Gray8(20));
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            canvas.DrawBarcode(Barcode.Rmqr("INVERTED", new RmqrOptions { Size = RmqrSize.R11x43 }), new RectF(40, 50, 320, 80), Rgba8.White);
        }

        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr });
        Assert.Equal("INVERTED", result?.Text);
        Assert.True(result?.Inverted);
    }

    [Fact]
    public void DamagedModulesAreCorrected()
    {
        // Level H restores about 30 % of the codewords: flipping a block of data modules still reads.
        Barcode barcode = Barcode.Rmqr("DAMAGE 2026", new RmqrOptions { Size = RmqrSize.R15x77, ErrorCorrection = QrErrorCorrection.H });
        bool[] modules = new bool[barcode.Modules.Width * barcode.Modules.Height];
        for (int y = 0; y < barcode.Modules.Height; y++)
        {
            for (int x = 0; x < barcode.Modules.Width; x++)
            {
                modules[(y * barcode.Modules.Width) + x] = barcode.Modules[x, y] ^ (x >= 30 && x < 36 && y >= 5 && y < 9);
            }
        }

        using Raster<Gray8> image = Barcode.FromModules(BarcodeFormat.Rmqr, BarcodeModules.Create(barcode.Modules.Width, barcode.Modules.Height, modules)).ToRaster(4);
        BarcodeResult? result = image.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr });
        Assert.Equal("DAMAGE 2026", result?.Text);
        Assert.True(result?.ErrorsCorrected > 0);
    }

    [Fact]
    public void NotReadUnlessAsked()
    {
        using Raster<Gray8> image = Barcode.Rmqr("OPT IN").ToRaster(4);
        Assert.Empty(image.ReadBarcodes());
        Assert.Single(image.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.All | BarcodeFormat.Rmqr }));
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
