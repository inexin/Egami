using Egami.Barcodes.PrintCheck;
using Egami.Pixels;

using Xunit;

namespace Egami.Barcodes.Tests;

public class MatrixPrintCheckTests
{
    private const BarcodeFormat Matrix = BarcodeFormat.Qr | BarcodeFormat.MicroQr | BarcodeFormat.DataMatrix;

    private static Barcode Make(string kind) => kind switch
    {
        "qr" => Barcode.Qr("Egami print check"),
        "qr-v1" => Barcode.Qr("EGAMI", new QrOptions { ErrorCorrection = QrErrorCorrection.L }),
        "qr-v10" => Barcode.Qr(new string('A', 300), new QrOptions { ErrorCorrection = QrErrorCorrection.M }),
        "qr-v14" => Barcode.Qr(new string('A', 500), new QrOptions { ErrorCorrection = QrErrorCorrection.M }),
        "microqr-m2" => Barcode.MicroQr("12345"),
        "microqr" => Barcode.MicroQr("Egami 1234"),
        "dm" => Barcode.DataMatrix("Egami print check"),
        "dm-24" => Barcode.DataMatrix("Egami print check 2026 abcdefghijklmnopqrstu"),
        "dm-large" => Barcode.DataMatrix(new string('a', 90)),
        "dm-wide" => Barcode.DataMatrix("Egami 1234", new DataMatrixOptions { Shape = DataMatrixShape.Rectangle }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static TheoryData<string> Kinds => ["qr", "qr-v1", "qr-v10", "microqr-m2", "microqr", "dm", "dm-24", "dm-large", "dm-wide"];

    private static MatrixPrintPicture Picture(string kind, double module = 10)
    {
        MatrixPrintPicture picture = MatrixPrintPicture.Of(Make(kind));
        picture.Module = module;
        return picture;
    }

    private static string Report(BarcodePrintCheck check) =>
        $"{check.Issue} {check.Score} X {check.BarWidth:F2} " + string.Join(", ", check.Measurements.Select(m => $"{m.Parameter} {m.Value:F1}={m.Score}"));

    private static BarcodePrintCheck Check(Raster<Gray8> raster, BarcodePrintCheckOptions? options = null) =>
        Assert.Single(raster.CheckBarcodePrint(options ?? PrintCheckPicture.Options), c => (c.Barcode.Format & Matrix) != 0);

    private static BarcodePrintCheck Check(MatrixPrintPicture picture, BarcodePrintCheckOptions? options = null)
    {
        using Raster<Gray8> raster = picture.Draw();
        return Check(raster, options);
    }

    private static BarcodePrintMeasurement Measured(MatrixPrintPicture picture, BarcodePrintParameter parameter)
    {
        BarcodePrintCheck check = Check(picture);
        Assert.True(check.Issue == BarcodePrintIssue.None, Report(check));
        return Assert.Single(check.Measurements, m => m.Parameter == parameter);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void CleanDrawnSymbolsScoreFourUprightTurnedAndMirrored(string kind)
    {
        using Raster<Gray8> raster = Picture(kind).Draw();
        using Raster<Gray8> quarter = Turned(raster, (x, y) => (y, raster.Height - 1 - x), raster.Height, raster.Width);
        using Raster<Gray8> mirrored = Turned(raster, (x, y) => (raster.Width - 1 - x, y), raster.Width, raster.Height);
        foreach (Raster<Gray8> each in (Raster<Gray8>[])[raster, quarter, mirrored])
        {
            BarcodePrintCheck check = Check(each);
            Assert.True(check.Score == 4, Report(check));
            Assert.Null(check.Lowest);
            Assert.Empty(check.ScanLines);
            Assert.Equal(10, check.BarWidth, 0.2);
        }

        using Raster<Gray8> drawn = Make(kind).ToRaster(4);
        BarcodePrintCheck own = Check(drawn, PrintCheckPicture.Options with { AcceptClipped = true });
        Assert.True(own.Score == 4, Report(own));
    }

    [Theory]
    [InlineData("qr")]
    [InlineData("microqr")]
    [InlineData("dm")]
    public void SmallTurnLargerScaleAndJpegChangeLittle(string kind)
    {
        using Raster<Gray8> clean = Picture(kind, 6).Draw();
        double score = Check(clean).Score!.Value;
        foreach (float degrees in (float[])[-7, -3, 3, 7])
        {
            using Raster<Gray8> turned = PrintCheckTests.Turn(clean, degrees);
            turned.Metadata.ColorSpace = clean.Metadata.ColorSpace;
            AssertNear(score, turned, $"{kind} {degrees} degrees");
        }

        foreach (int size in (int[])[9, 14])
        {
            using Raster<Gray8> larger = Picture(kind, size).Draw();
            AssertNear(score, larger, $"{kind} x{size}");
        }

        using var stream = new MemoryStream();
        clean.Save(stream, "jpg", new Egami.Formats.Jpeg.JpegWriterOptions { Quality = 92 });
        stream.Position = 0;
        using Raster<Gray8> jpeg = Raster.Load<Gray8>(stream);
        jpeg.Metadata.ColorSpace = clean.Metadata.ColorSpace;
        AssertNear(score, jpeg, $"{kind} JPEG");
    }

    [Theory]
    [InlineData("qr")]
    [InlineData("microqr")]
    [InlineData("dm")]
    public void MoreBlurOrLessContrastNeverScoresHigher(string kind)
    {
        double previous = 4;
        foreach (double blur in (double[])[0, 0.15, 0.25, 0.3, 0.35, 0.4, 0.5])
        {
            MatrixPrintPicture picture = Picture(kind, 8);
            picture.Blur = blur;
            using Raster<Gray8> raster = picture.Draw();
            double score = raster.CheckBarcodePrint(PrintCheckPicture.Options).FirstOrDefault(c => (c.Barcode.Format & Matrix) != 0)?.Score ?? 0;
            Assert.True(score <= previous, $"blur {blur}: {score} after {previous}");
            previous = score;
        }

        previous = 4;
        foreach (int contrast in (int[])[90, 75, 60, 50, 35, 25])
        {
            MatrixPrintPicture picture = Picture(kind, 8);
            (picture.Paper, picture.Ink) = (90, 90 - contrast);
            double score = Check(picture).Score ?? 0;
            Assert.True(score <= previous, $"contrast {contrast}: {score} after {previous}");
            previous = score;
        }
    }

    [Theory]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 62, 4)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 61, 3.9)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 50, 3)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 49, 2.9)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 37, 2)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 36, 1.9)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 25, 1)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 24, 0.8)]
    [InlineData(BarcodePrintParameter.UnusedErrorCorrection, 20, 0)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 6, 4)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 6.2, 3.9)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 8, 3)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 8.2, 2.9)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 10, 2)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 10.2, 1.9)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 12, 1)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 12.2, 0.9)]
    [InlineData(BarcodePrintParameter.AxialNonuniformity, 14, 0)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 38, 4)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 39.2, 3.9)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 50, 3)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 51.3, 2.9)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 63, 2)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 64.2, 1.9)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 75, 1)]
    [InlineData(BarcodePrintParameter.GridNonuniformity, 75.2, 0)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 10, 4)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 11.8, 3.9)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 28, 3)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 28.6, 2.9)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 34, 2)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 34.6, 1.9)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 40, 1)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 42, 0.9)]
    [InlineData(BarcodePrintParameter.PrintGrowth, 60, 0)]
    public void Limits(BarcodePrintParameter parameter, double value, double score) =>
        Assert.Equal(score, PrintLimits.Score(parameter, value), 0.001);

    [Theory]
    [InlineData(50, 4)]
    [InlineData(49, 3.9)]
    [InlineData(40, 3)]
    [InlineData(39, 2.9)]
    [InlineData(30, 2)]
    [InlineData(29, 1.9)]
    [InlineData(20, 1)]
    [InlineData(19.5, 0.8)]
    [InlineData(17.5, 0)]
    public void ModulationLimits(double value, double score) => Assert.Equal(score, PrintLimits.MatrixModulation(value), 0.001);

    [Theory]
    [InlineData(72, 4)]
    [InlineData(70, 4)]
    [InlineData(55, 3)]
    [InlineData(40, 2)]
    [InlineData(20, 1)]
    public void SymbolContrast(int percent, double score)
    {
        foreach (string kind in (string[])["qr", "dm"])
        {
            MatrixPrintPicture picture = Picture(kind);
            (picture.Paper, picture.Ink) = (percent + 4, 4);
            BarcodePrintMeasurement contrast = Measured(picture, BarcodePrintParameter.SymbolContrast);
            Assert.Equal(percent, contrast.Value, 0.6);
            Assert.Equal(score, contrast.Score, 0.11);
        }
    }

    // Light modules of the symbol printed at a level put every codeword that has one at a known modulation.
    [Theory]
    [InlineData(76, 52, 4)]
    [InlineData(74, 48, 3.8)]
    [InlineData(70, 40, 3)]
    [InlineData(65, 30, 2)]
    [InlineData(60, 20, 1)]
    [InlineData(58, 16, 0)]
    public void Modulation(int level, double value, double score)
    {
        foreach (string kind in (string[])["qr", "dm"])
        {
            MatrixPrintPicture picture = Picture(kind);
            for (int y = 0; y < picture.Rows; y++)
            {
                for (int x = 0; x < picture.Columns; x++)
                {
                    if (!picture.IsDark(x, y))
                    {
                        picture.Levels[(x, y)] = level;
                    }
                }
            }

            BarcodePrintMeasurement modulation = Measured(picture, BarcodePrintParameter.Modulation);
            Assert.Equal(value, modulation.Value, 1.1);
            Assert.Equal(score, modulation.Score, 0.11);
        }
    }

    // One module of each of the first codewords, two columns at the right edge of a version 1 symbol of 7 check words.
    [Theory]
    [InlineData(0, 100, 4)]
    [InlineData(1, 71.4, 4)]
    [InlineData(2, 42.9, 2.5)]
    [InlineData(3, 14.3, 0)]
    public void UnusedErrorCorrectionAndModulationThatItCovers(int errors, double unused, double score)
    {
        MatrixPrintPicture picture = Picture("qr-v1");
        for (int i = 0; i < errors; i++)
        {
            picture.Flip(20, 20 - (4 * i));
        }

        BarcodePrintMeasurement measured = Measured(picture, BarcodePrintParameter.UnusedErrorCorrection);
        Assert.Equal(unused, measured.Value, 0.1);
        Assert.Equal(score, measured.Score, 0.11);
        Assert.Equal(Math.Min(4, score), Measured(picture, BarcodePrintParameter.Modulation).Score, 0.11);
    }

    [Theory]
    [InlineData("qr", 1, 3)]
    [InlineData("qr", 2, 2)]
    [InlineData("qr", 3, 1)]
    [InlineData("qr", 4, 0)]
    [InlineData("microqr", 1, 3)]
    [InlineData("microqr", 3, 1)]
    public void FinderAndItsQuietZone(string kind, int wrong, double score)
    {
        MatrixPrintPicture picture = Picture(kind);
        for (int i = 0; i < wrong; i++)
        {
            picture.Flip(-2, i * 2);
        }

        Assert.Equal(score, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    // 41 timing modules between the finders of version 10.
    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 1)]
    [InlineData(6, 0)]
    public void Timing(int wrong, double score)
    {
        MatrixPrintPicture picture = Picture("qr-v10", 6);
        for (int i = 0; i < wrong; i++)
        {
            picture.Flip(9 + (i * 5), 6);
        }

        Assert.Equal(score, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    // Version 14 has 13 alignment patterns, centered on 6, 26, 46 and 66.
    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(4, 0)]
    public void Alignment(int damaged, double score)
    {
        MatrixPrintPicture picture = Picture("qr-v14", 6);
        foreach ((int x, int y) in ((int, int)[])[(26, 26), (46, 46), (26, 46), (46, 26)])
        {
            if (damaged-- > 0)
            {
                picture.Flip(x - 1, y);
            }
        }

        Assert.Equal(score, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    // The two copies of the format information are scored apart and averaged.
    [Theory]
    [InlineData(1, 3.5)]
    [InlineData(2, 3)]
    [InlineData(3, 2.5)]
    public void FormatAndVersionInformation(int wrong, double score)
    {
        MatrixPrintPicture format = Picture("qr");
        MatrixPrintPicture version = Picture("qr-v10", 6);
        for (int i = 0; i < wrong; i++)
        {
            format.Flip(i, 8);
            version.Flip(version.Columns - 11, i);
        }

        Assert.Equal(score, Measured(format, BarcodePrintParameter.FixedPatternDamage).Score);
        Assert.Equal(score, Measured(version, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    // Wrong modules along the left side or its quiet zone of a 24 by 24 symbol: 4.2, 8.3, 12.5, 16.7 and 20.8%.
    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    [InlineData(5, 0)]
    public void DataMatrixSidesAndQuietZones(int wrong, double score)
    {
        foreach (int column in (int[])[0, -1])
        {
            MatrixPrintPicture picture = Picture("dm-24");
            Assert.Equal((24, 24), (picture.Columns, picture.Rows));
            for (int i = 0; i < wrong; i++)
            {
                picture.Flip(column, 2 + (i * 4));
            }

            Assert.Equal(score, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
        }
    }

    [Fact]
    public void DataMatrixFourInARowFail()
    {
        MatrixPrintPicture picture = Picture("dm-24");
        for (int i = 0; i < 4; i++)
        {
            picture.Flip(-1, 8 + i);
        }

        Assert.Equal(0, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    // Each part alone would score 3; their average of 3.2 scores 2.4.
    [Fact]
    public void DataMatrixSmallFaultsTogetherCount()
    {
        MatrixPrintPicture picture = Picture("dm-24");
        picture.Flip(0, 10);
        picture.Flip(10, 23);
        picture.Flip(-1, 14);
        picture.Flip(14, 24);
        Assert.Equal(2.4, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score, 0.001);
    }

    // One module in the quiet zone beside the top clock track makes 2 changes against the track's 23: 8.7%.
    [Fact]
    public void DataMatrixClockTrackTransitions()
    {
        MatrixPrintPicture picture = Picture("dm-24");
        picture.Flip(11, -1);
        Assert.Equal(2, Measured(picture, BarcodePrintParameter.FixedPatternDamage).Score);
    }

    [Theory]
    [InlineData(1.04, 3.9, 4, 4)]
    [InlineData(1.07, 6.8, 3.4, 3.8)]
    [InlineData(1.09, 8.6, 2.5, 3)]
    [InlineData(1.17, 15.7, 0, 0)]
    public void AxialNonuniformity(double stretch, double value, double from, double to)
    {
        foreach (string kind in (string[])["qr", "dm"])
        {
            MatrixPrintPicture picture = Picture(kind, 12);
            picture.Stretch = stretch;
            BarcodePrintMeasurement axial = Measured(picture, BarcodePrintParameter.AxialNonuniformity);
            Assert.Equal(value, axial.Value, 0.4);
            Assert.InRange(axial.Score, from, to);
        }
    }

    [Theory]
    [InlineData(0.08, 4, 4)]
    [InlineData(0.2, 3.3, 3.6)]
    [InlineData(-0.2, 3.3, 3.6)]
    [InlineData(0.31, 2.1, 2.8)]
    public void PrintGrowth(double growth, double from, double to)
    {
        foreach (string kind in (string[])["qr", "dm"])
        {
            MatrixPrintPicture picture = Picture(kind, 20);
            picture.Growth = growth;
            BarcodePrintMeasurement measured = Measured(picture, BarcodePrintParameter.PrintGrowth);
            Assert.Equal(growth * 100, measured.Value, 3.0);
            Assert.InRange(measured.Score, from, to);
        }
    }

    [Fact]
    public void GridNonuniformityGrowsWithAMisplacedPart()
    {
        double previous = 0;
        foreach (double shift in (double[])[0, 0.15, 0.3, 0.45])
        {
            MatrixPrintPicture picture = Picture("qr-v10", 8);
            picture.Misplace = (u, v) => (u + (shift * Math.Exp(-(((u - 28) * (u - 28)) + ((v - 28) * (v - 28))) / 50)), v);
            double value = Measured(picture, BarcodePrintParameter.GridNonuniformity).Value;
            Assert.InRange(value, previous, (shift * 100) + 8);
            previous = value;
        }

        Assert.True(previous > 30, $"{previous}");
    }

    // Light that falls off across the picture: the reader's local threshold copes, one fixed threshold does not.
    [Fact]
    public void DecodeFailsWithOneThresholdUnderUnevenLight()
    {
        using Raster<Gray8> raster = Picture("qr").Draw();
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Gray8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Gray8((byte)(row[x].L * (1 - (0.9 * x / row.Length))));
            }
        }

        BarcodePrintCheck check = Check(raster);
        Assert.True(check.Score == 0, Report(check));
        Assert.Equal(0, Assert.Single(check.Measurements, m => m.Parameter == BarcodePrintParameter.Decode).Score);
    }

    [Theory]
    [InlineData("qr")]
    [InlineData("microqr")]
    [InlineData("dm")]
    public void ClippedLightOnDarkAndTooFewPixelsHaveNoScore(string kind)
    {
        using Raster<Gray8> drawn = Make(kind).ToRaster(4);
        BarcodePrintCheck clipped = Check(drawn, new BarcodePrintCheckOptions());
        Assert.Equal(BarcodePrintIssue.Clipped, clipped.Issue);
        Assert.Null(clipped.Score);
        Assert.Empty(clipped.Measurements);

        using Raster<Gray8> inverted = Turned(drawn, (x, y) => (x, y), drawn.Width, drawn.Height);
        for (int y = 0; y < inverted.Height; y++)
        {
            foreach (ref Gray8 pixel in inverted.Row(y))
            {
                pixel = new Gray8((byte)(255 - pixel.L));
            }
        }

        Assert.Equal(BarcodePrintIssue.LightOnDark, Check(inverted).Issue);

        using Raster<Gray8> small = Picture(kind, 1.6).Draw();
        Assert.All(small.CheckBarcodePrint(), c => Assert.Equal(BarcodePrintIssue.TooFewPixels, c.Issue));
    }

    [Fact]
    public void SpotIsEightTenthsOfAModule()
    {
        MatrixPrintPicture picture = Picture("qr");
        BarcodePrintCheck estimate = Check(picture);
        Assert.True(estimate.SpotEstimated);
        Assert.True(estimate.Calibrated);
        Assert.Equal(8, estimate.SpotDiameter, 0.1);
        Assert.Equal(10, estimate.BarWidth, 0.05);

        // The smallest module an application allows may be under the printed one: 0.25 mm at 600 dots per inch.
        BarcodePrintCheck sized = Check(picture, PrintCheckPicture.Options with { BarWidthMillimeters = 0.25, DotsPerInch = 600 });
        Assert.False(sized.SpotEstimated);
        Assert.Equal(0.8 * 0.25 / 25.4 * 600, sized.SpotDiameter, 0.01);
    }

    [Theory]
    [Trait("Category", "Allocation")]
    [InlineData(4)]
    [InlineData(8)]
    public void AllocationsStayWithinBudget(int size)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        MatrixPrintPicture picture = Picture("qr-v10", size);
        using Raster<Gray8> raster = picture.Draw();
        static long Fewest(Action action)
        {
            action();
            long fewest = long.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                long before = GC.GetTotalAllocatedBytes(precise: true);
                action();
                fewest = Math.Min(fewest, GC.GetTotalAllocatedBytes(precise: true) - before);
            }

            return fewest;
        }

        long check = Fewest(() => raster.CheckBarcodePrint(PrintCheckPicture.Options)) - Fewest(() => raster.ReadBarcodes(new BarcodeReaderOptions { Formats = Matrix | BarcodeFormat.Linear }));
        long budget = (raster.Width * raster.Height) + 500_000;
        TestContext.Current.TestOutputHelper?.WriteLine($"{check} bytes on {raster.Width}x{raster.Height}, budget {budget}");
        Assert.True(check < budget, $"{check} bytes, over the budget of {budget}.");
    }

    private static void AssertNear(double score, Raster<Gray8> raster, string what)
    {
        BarcodePrintCheck check = Check(raster);
        Assert.True(check.Score >= score - 0.2, $"{what}: {Report(check)}");
    }

    private static Raster<Gray8> Turned(Raster<Gray8> raster, Func<int, int, (int X, int Y)> from, int width, int height)
    {
        Raster<Gray8> turned = Raster.Create<Gray8>(width, height);
        turned.Metadata.ColorSpace = raster.Metadata.ColorSpace;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (int sx, int sy) = from(x, y);
                turned.Row(y)[x] = raster.Row(sy)[sx];
            }
        }

        return turned;
    }
}
