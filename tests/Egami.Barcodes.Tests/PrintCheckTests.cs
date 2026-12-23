using Egami.Pixels;

using Xunit;

namespace Egami.Barcodes.Tests;

public class PrintCheckTests
{
    private static Barcode Code128 => Barcode.Code128("Egami-2026");

    private static BarcodePrintCheck Check(PrintCheckPicture picture, BarcodePrintCheckOptions? options = null)
    {
        using Raster<Gray8> raster = picture.Draw();
        return Assert.Single(raster.CheckBarcodePrint(options ?? PrintCheckPicture.Options));
    }

    private static BarcodePrintMeasurement Measured(BarcodePrintCheck check, BarcodePrintParameter parameter)
    {
        Assert.Equal(BarcodePrintIssue.None, check.Issue);
        return check.Measurements[(int)parameter];
    }

    public static TheoryData<string> Kinds => ["ean13", "ean13-addon", "ean8", "upca", "upce", "code128", "gs1-128", "itf14", "itf", "code39", "code93", "codabar", "databar", "databar-truncated", "databar-limited", "databar-expanded"];

    internal static Barcode Make(string kind) => kind switch
    {
        "ean13" => Barcode.Ean13("978020137962"),
        "ean13-addon" => Barcode.Ean13("978020137962", new EanUpcOptions { AddOn = "51295" }),
        "ean8" => Barcode.Ean8("9638507"),
        "upca" => Barcode.UpcA("03600029145"),
        "upce" => Barcode.UpcE("0425261"),
        "code128" => Code128,
        "gs1-128" => Barcode.Gs1Code128("(01)09501101530003(10)AB-123"),
        "itf14" => Barcode.Itf14("1540014128876"),
        "itf" => Barcode.Itf("12345670"),
        "code39" => Barcode.Code39("EGAMI-39"),
        "code93" => Barcode.Code93("EGAMI 93"),
        "codabar" => Barcode.Codabar("31117013206375"),
        "databar" => Barcode.DataBar("0950110153000"),
        "databar-truncated" => Barcode.DataBar("0950110153000", new DataBarOptions { Kind = DataBarKind.Truncated }),
        "databar-limited" => Barcode.DataBarLimited("0950110153000"),
        "databar-expanded" => Barcode.DataBarExpanded("(01)09501101530003(3103)000123"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Report(BarcodePrintCheck check) =>
        $"{check.Issue} {check.Score} X {check.BarWidth:F2} " + string.Join(", ", check.Measurements.Select(m => $"{m.Parameter} {m.Value:F1}={m.Score}"));

    private static void AssertFour(Raster<Gray8> raster, BarcodePrintCheckOptions? options)
    {
        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint(options));
        Assert.True(check.Score == 4, Report(check));
        Assert.Null(check.Lowest);
        Assert.Equal(10, check.ScanLines.Count);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void CleanDrawnBarcodesScoreFour(string kind)
    {
        using Raster<Gray8> raster = Make(kind).ToRaster(4);
        AssertFour(raster, new BarcodePrintCheckOptions { AcceptClipped = true });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void CleanPrintedColorsScoreFourUprightAndTurned(string kind)
    {
        using Raster<Gray8> raster = Make(kind).ToRaster(4);
        Recolor(raster);
        AssertFour(raster, null);
        using Raster<Gray8> turned = Raster.Create<Gray8>(raster.Height, raster.Width);
        for (int y = 0; y < turned.Height; y++)
        {
            for (int x = 0; x < turned.Width; x++)
            {
                turned.Row(y)[x] = raster.Row(raster.Height - 1 - x)[y];
            }
        }

        AssertFour(turned, null);
    }

    /// <summary>Paper at sRGB 245 and ink at 30, as a good print scans: nothing is clipped.</summary>
    internal static void Recolor(Raster<Gray8> raster)
    {
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Gray8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Gray8((byte)(30 + (row[x].L * 215 / 255)));
            }
        }
    }

    [Theory]
    [InlineData(70, 4.0)]
    [InlineData(69, 3.9)]
    [InlineData(55, 3.0)]
    [InlineData(54, 2.9)]
    [InlineData(40, 2.0)]
    [InlineData(39, 2.0)]
    [InlineData(20, 1.0)]
    [InlineData(19, 0.8)]
    [InlineData(16, 0.2)]
    public void SymbolContrast(int percent, double score)
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        picture.Paper = 80;
        picture.Ink = 80 - percent;
        BarcodePrintMeasurement contrast = Measured(Check(picture), BarcodePrintParameter.SymbolContrast);
        Assert.Equal(percent, contrast.Value, 0.5);
        Assert.Equal(score, contrast.Score);
    }

    [Theory]
    [InlineData(70, 4.0)]
    [InlineData(69, 3.9)]
    [InlineData(60, 3.0)]
    [InlineData(59, 2.9)]
    [InlineData(50, 2.0)]
    [InlineData(49, 1.9)]
    [InlineData(40, 1.0)]
    [InlineData(39, 0.9)]
    public void Modulation(int percent, double score)
    {
        // A weak narrow space next to a weak narrow bar: their edge has the share of the contrast asked for.
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        int bar = NarrowPair(picture.Widths);
        picture.Levels[bar] = 50 - (percent / 2.0);
        picture.Levels[bar + 1] = 50 + (percent / 2.0);
        BarcodePrintCheck check = Check(picture);
        BarcodePrintMeasurement modulation = Measured(check, BarcodePrintParameter.Modulation);
        Assert.Equal(percent, modulation.Value, 0.5);
        Assert.Equal(score, modulation.Score);
    }

    private static int NarrowPair(double[] widths)
    {
        for (int i = 6; i + 1 < widths.Length; i += 2)
        {
            if (widths[i] == 1 && widths[i + 1] == 1)
            {
                return i;
            }
        }

        throw new InvalidOperationException("No narrow bar with a narrow space after it.");
    }

    [Theory]
    [InlineData(15, 4.0)]
    [InlineData(16, 3.8)]
    [InlineData(20, 3.0)]
    [InlineData(21, 2.8)]
    [InlineData(25, 2.0)]
    [InlineData(26, 1.8)]
    [InlineData(30, 1.0)]
    [InlineData(31, 0.0)]
    public void Defects(int percent, double score)
    {
        foreach (bool spot in (bool[])[true, false])
        {
            PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
            int element = WideElement(picture.Widths, spot ? 1 : 0);
            picture.Mark(element, 1, picture.Widths[element] - 2, spot ? 100 - percent : percent);
            BarcodePrintMeasurement defects = Measured(Check(picture), BarcodePrintParameter.Defects);
            Assert.Equal(percent, defects.Value, 0.5);
            Assert.Equal(score, defects.Score);
        }
    }

    private static int WideElement(double[] widths, int parity)
    {
        for (int i = parity; i < widths.Length; i += 2)
        {
            if (widths[i] >= 3)
            {
                return i;
            }
        }

        throw new InvalidOperationException("No wide element.");
    }

    [Theory]
    [InlineData(62, 4.0)]
    [InlineData(61, 3.9)]
    [InlineData(50, 3.0)]
    [InlineData(49, 2.9)]
    [InlineData(37, 2.0)]
    [InlineData(36, 1.9)]
    [InlineData(25, 1.0)]
    [InlineData(24, 0.8)]
    public void Decodability(int percent, double score)
    {
        // An edge moved by d modules leaves 1 - 2d of the room.
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        picture.Module = 40;
        picture.MoveEdge(NarrowPair(picture.Widths), (100 - percent) / 200.0);
        BarcodePrintMeasurement decodability = Measured(Check(picture), BarcodePrintParameter.Decodability);
        Assert.Equal(percent, decodability.Value, 0.4);
        Assert.Equal(score, decodability.Score);
    }

    [Theory]
    [InlineData("ean13")]
    [InlineData("code93")]
    [InlineData("code39")]
    [InlineData("codabar")]
    [InlineData("itf-14-digits")]
    [InlineData("databar")]
    public void MovedEdgeLowersDecodability(string kind)
    {
        double previous = 104;
        foreach (double move in (double[])[0, 0.1, 0.2, 0.3])
        {
            // Drawn without ITF-14's bearer bar, which this picture has no place for.
            PrintCheckPicture picture = PrintCheckPicture.Of(kind == "itf-14-digits" ? Barcode.Itf("15400141288763") : Make(kind));
            picture.Module = 20;

            // Widen the narrower of two neighbors: toward where it reads as another width.
            int edge = picture.Widths.Length / 2;
            while (picture.Widths[edge] >= picture.Widths[edge + 1])
            {
                edge++;
            }

            picture.MoveEdge(edge, move);
            BarcodePrintMeasurement decodability = Measured(Check(picture), BarcodePrintParameter.Decodability);
            Assert.True(decodability.Value < previous - 3, $"{kind} {move}: {decodability.Value} after {previous}");
            previous = decodability.Value;
        }
    }

    [Theory]
    [InlineData(50, 4.0)]
    [InlineData(51, 0.0)]
    public void MinimumReflectance(int share, double score)
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        picture.Paper = 100;
        picture.Ink = share;
        BarcodePrintCheck check = Check(picture);
        Assert.Equal(score, Measured(check, BarcodePrintParameter.MinimumReflectance).Score);
        if (score == 0)
        {
            Assert.Equal(0, check.Score);
        }
    }

    [Theory]
    [InlineData(16, 4.0)]
    [InlineData(14, 0.0)]
    public void MinimumEdgeContrast(int percent, double score)
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        int bar = NarrowPair(picture.Widths);
        picture.Levels[bar] = 50 - (percent / 2.0);
        picture.Levels[bar + 1] = 50 + (percent / 2.0);
        BarcodePrintMeasurement edge = Measured(Check(picture), BarcodePrintParameter.MinimumEdgeContrast);
        Assert.Equal(percent, edge.Value, 0.5);
        Assert.Equal(score, edge.Score);
    }

    [Theory]
    [InlineData("code128", 10, 10, true)]
    [InlineData("code128", 9.8, 10, false)]
    [InlineData("code128", 10, 9.8, false)]
    [InlineData("ean13", 10, 6.2, true)]
    [InlineData("ean13", 9.8, 6.2, false)]
    [InlineData("ean13", 10, 6, false)]
    [InlineData("ean8", 6.2, 6.2, true)]
    [InlineData("ean8", 6, 6.2, false)]
    [InlineData("upca", 8, 8, true)]
    [InlineData("upca", 8, 7.8, false)]
    [InlineData("upce", 8, 6.2, true)]
    [InlineData("upce", 7.8, 6.2, false)]
    public void QuietZone(string kind, double before, double after, bool passes)
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Make(kind));
        picture.QuietBefore = before;
        picture.QuietAfter = after;

        // Something dark beyond the quiet zones, so their ends are edges, not the picture's.
        BarcodePrintCheck check = CheckBetweenFrames(picture);
        BarcodePrintMeasurement quiet = Measured(check, BarcodePrintParameter.QuietZone);
        Assert.Equal(passes ? 4 : 0, quiet.Score);
    }

    private static BarcodePrintCheck CheckBetweenFrames(PrintCheckPicture picture)
    {
        using Raster<Gray8> symbol = picture.Draw();
        using Raster<Gray8> framed = Raster.Create<Gray8>(symbol.Width + 80, symbol.Height);
        framed.Metadata.ColorSpace = symbol.Metadata.ColorSpace;
        for (int y = 0; y < framed.Height; y++)
        {
            framed.Row(y).Clear();
            symbol.Row(y).CopyTo(framed.Row(y)[40..]);
        }

        return Assert.Single(framed.CheckBarcodePrint(PrintCheckPicture.Options with { Reader = new BarcodeReaderOptions { TryInverted = false } }));
    }

    [Fact]
    public void WidthAndColorChangeLittle()
    {
        foreach (string kind in (string[])["ean13", "code128", "code39"])
        {
            using Raster<Gray8> clean = Make(kind).ToRaster(5);
            Recolor(clean);
            double score = clean.CheckBarcodePrint()[0].Score!.Value;
            foreach (float degrees in (float[])[-7, -3, 3, 7])
            {
                using Raster<Gray8> turned = Turn(clean, degrees);
                AssertNear(score, turned, $"{kind} {degrees} degrees");
            }

            foreach (int size in (int[])[7, 12])
            {
                using Raster<Gray8> larger = Make(kind).ToRaster(size);
                Recolor(larger);
                AssertNear(score, larger, $"{kind} x{size}");
            }

            using var stream = new MemoryStream();
            clean.Save(stream, "jpg", new Egami.Formats.Jpeg.JpegWriterOptions { Quality = 92 });
            stream.Position = 0;
            using Raster<Gray8> jpeg = Raster.Load<Gray8>(stream);
            AssertNear(score, jpeg, $"{kind} JPEG");
        }
    }

    private static void AssertNear(double score, Raster<Gray8> raster, string what)
    {
        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint());
        Assert.True(check.Score >= score - 0.2, $"{what}: {Report(check)}");
    }

    /// <summary>The picture turned about its middle, on white, between pixels.</summary>
    internal static Raster<Gray8> Turn(Raster<Gray8> raster, float degrees)
    {
        int size = (int)Math.Ceiling(Math.Sqrt((raster.Width * raster.Width) + (raster.Height * raster.Height)));
        Raster<Gray8> turned = Raster.Create<Gray8>(size, size);
        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
        double Value(int x, int y) => (uint)x < (uint)raster.Width && (uint)y < (uint)raster.Height ? raster.Row(y)[x].L : 245;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double sum = 0;
                for (int sample = 0; sample < 16; sample++)
                {
                    double dx = x + (((sample % 4) + 0.5) / 4) - (size / 2.0), dy = y + (((sample / 4) + 0.5) / 4) - (size / 2.0);
                    sum += Value((int)Math.Floor((dx * cos) + (dy * sin) + (raster.Width / 2.0)), (int)Math.Floor((dy * cos) - (dx * sin) + (raster.Height / 2.0)));
                }

                turned.Row(y)[x] = new Gray8((byte)Math.Round(sum / 16));
            }
        }

        return turned;
    }

    [Theory]
    [InlineData("ean13")]
    [InlineData("code128")]
    [InlineData("code39")]
    public void MoreBlurOrLessContrastNeverScoresHigher(string kind)
    {
        double previous = 4;
        foreach (float sigma in (float[])[0, 0.6f, 1, 1.4f, 1.8f, 2.2f, 2.6f])
        {
            using Raster<Gray8> raster = Make(kind).ToRaster(5);
            Recolor(raster);
            if (sigma > 0)
            {
                raster.Apply(o => o.Blur(sigma), TestContext.Current.CancellationToken);
            }

            IReadOnlyList<BarcodePrintCheck> checks = raster.CheckBarcodePrint();
            double score = checks.Count == 0 ? 0 : checks[0].Score ?? 0;
            Assert.True(score <= previous, $"blur {sigma}: {score} after {previous}");
            previous = score;
        }

        previous = 4;
        foreach (int contrast in (int[])[90, 75, 60, 50, 35, 25])
        {
            PrintCheckPicture picture = PrintCheckPicture.Of(Make(kind));
            picture.Paper = 90;
            picture.Ink = 90 - contrast;
            using Raster<Gray8> raster = picture.Draw();
            IReadOnlyList<BarcodePrintCheck> checks = raster.CheckBarcodePrint(PrintCheckPicture.Options);
            double score = checks.Count == 0 ? 0 : checks[0].Score ?? 0;
            Assert.True(score <= previous, $"contrast {contrast}: {score} after {previous}");
            previous = score;
        }
    }

    [Fact]
    public void ClippedPictureHasNoScoreUnlessAccepted()
    {
        using Raster<Gray8> raster = Code128.ToRaster(4);
        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint());
        Assert.Equal(BarcodePrintIssue.Clipped, check.Issue);
        Assert.Null(check.Score);
        Assert.Empty(check.ScanLines);
        Assert.Equal("Egami-2026", check.Barcode.Text);
    }

    [Fact]
    public void LightOnDarkHasNoScore()
    {
        using Raster<Gray8> raster = Code128.ToRaster(4);
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (ref Gray8 pixel in raster.Row(y))
            {
                pixel = new Gray8((byte)(255 - pixel.L));
            }
        }

        Assert.Equal(BarcodePrintIssue.LightOnDark, Assert.Single(raster.CheckBarcodePrint()).Issue);
    }

    [Fact]
    public void NarrowBarsUnderTheSmallestSizeHaveNoScore()
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        picture.Module = 1.5;
        using Raster<Gray8> raster = picture.Draw();
        IReadOnlyList<BarcodePrintCheck> checks = raster.CheckBarcodePrint(PrintCheckPicture.Options);
        Assert.All(checks, c => Assert.Equal(BarcodePrintIssue.TooFewPixels, c.Issue));
    }

    [Fact]
    public void SpotComesFromTheRealSizeOrIsAnEstimate()
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Code128);
        BarcodePrintCheck estimate = Check(picture);
        Assert.True(estimate.SpotEstimated);
        Assert.True(estimate.Calibrated);
        Assert.Equal(8, estimate.SpotDiameter, 0.1);
        Assert.Equal(10, estimate.BarWidth, 0.05);

        // X 0.25 mm takes the 0.125 mm spot: half a bar.
        BarcodePrintCheck sized = Check(picture, PrintCheckPicture.Options with { BarWidthMillimeters = 0.25 });
        Assert.False(sized.SpotEstimated);
        Assert.Equal(5, sized.SpotDiameter, 0.1);

        // 1000 dots per inch make 10 pixels 0.254 mm.
        BarcodePrintCheck dense = Check(picture, PrintCheckPicture.Options with { DotsPerInch = 1000 });
        Assert.False(dense.SpotEstimated);
        Assert.Equal(0.125 / 25.4 * 1000, dense.SpotDiameter, 0.1);
    }

    [Fact]
    public void RedInkIsInvisibleToTheCheck()
    {
        using Raster<Gray8> gray = Code128.ToRaster(4);
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(gray.Width, gray.Height);
        for (int y = 0; y < gray.Height; y++)
        {
            for (int x = 0; x < gray.Width; x++)
            {
                raster.Row(y)[x] = gray.Row(y)[x].L == 0 ? new Rgba8(200, 0, 0, 255) : new Rgba8(245, 245, 245, 255);
            }
        }

        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint());
        Assert.Equal(0, check.Score);
    }

    /// <summary>
    /// What the check allocates beyond the read it starts with: the red channel, a byte a pixel, and what measuring ten lines
    /// takes (EGAMI_ALLOCATION_TESTS=1; run alone, in Release).
    /// </summary>
    [Theory]
    [Trait("Category", "Allocation")]
    [InlineData(4)]
    [InlineData(8)]
    public void AllocationsStayWithinBudget(int size)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        using Raster<Gray8> raster = Code128.ToRaster(size);
        Recolor(raster);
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

        // One thread, so that what reading allocates does not vary from run to run.
        var reader = new BarcodeReaderOptions
        {
            Formats = BarcodeFormat.Linear | BarcodeFormat.Qr | BarcodeFormat.MicroQr | BarcodeFormat.DataMatrix,
            Context = new EgamiContext { MaxParallelism = 1 },
        };
        long check = Fewest(() => raster.CheckBarcodePrint(new BarcodePrintCheckOptions { Reader = reader })) - Fewest(() => raster.ReadBarcodes(reader));
        long budget = (raster.Width * raster.Height) + 200_000;
        TestContext.Current.TestOutputHelper?.WriteLine($"{check} bytes on {raster.Width}x{raster.Height}, budget {budget}");
        Assert.True(check < budget, $"{check} bytes, over the budget of {budget}.");
    }

    // In this class so that no other allocation test runs beside it.
    [Theory]
    [Trait("Category", "Allocation")]
    [InlineData(4)]
    [InlineData(8)]
    public void MatrixAllocationsStayWithinBudget(int size)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        MatrixPrintPicture picture = MatrixPrintPicture.Of(Barcode.Qr(new string('A', 300), new QrOptions { ErrorCorrection = QrErrorCorrection.M }));
        picture.Module = size;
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

        long check = Fewest(() => raster.CheckBarcodePrint(PrintCheckPicture.Options)) - Fewest(() => raster.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Qr | BarcodeFormat.MicroQr | BarcodeFormat.DataMatrix | BarcodeFormat.Linear }));
        long budget = (raster.Width * raster.Height) + 500_000;
        TestContext.Current.TestOutputHelper?.WriteLine($"{check} bytes on {raster.Width}x{raster.Height}, budget {budget}");
        Assert.True(check < budget, $"{check} bytes, over the budget of {budget}.");
    }

    [Fact]
    public void BadArgumentsThrow()
    {
        Assert.Throws<ArgumentNullException>(() => ((Raster<Gray8>)null!).CheckBarcodePrint());
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarcodePrintCheckOptions { BarWidthMillimeters = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarcodePrintCheckOptions { DotsPerInch = double.NaN });
        Assert.Throws<ArgumentException>(() => new BarcodePrintCheckOptions { Calibration = new BarcodePrintCalibration(10, 0.9, 20, 0) });
        using Raster<Gray8> empty = Raster.Create(50, 50, new Gray8(255));
        Assert.Empty(empty.CheckBarcodePrint());
        Assert.Empty(empty.CheckBarcodePrint(new BarcodePrintCheckOptions { Reader = new BarcodeReaderOptions { Formats = BarcodeFormat.Qr } }));
    }
}
