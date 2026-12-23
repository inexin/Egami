using Egami.Barcodes.PrintCheck;
using Egami.Pixels;

using Xunit;

namespace Egami.Barcodes.Tests;

/// <summary>The choice between the 2016 rules (the default) and the 2025 rules of a print check.</summary>
public class PrintCheckEditionTests
{
    private static BarcodePrintCheckOptions Options2025 => PrintCheckPicture.Options with { Edition = BarcodePrintEdition.Edition2025 };

    private static BarcodePrintCheck Check(PrintCheckPicture picture, BarcodePrintCheckOptions options)
    {
        using Raster<Gray8> raster = picture.Draw();
        return Assert.Single(raster.CheckBarcodePrint(options));
    }

    private static string Report(BarcodePrintCheck check) =>
        $"{check.Edition} {check.Issue} {check.Score} " + string.Join(", ", check.Measurements.Select(m => $"{m.Parameter} {m.Value}={m.Score}"));

    [Fact]
    public void The2016RulesAreTheDefault()
    {
        Assert.Equal(BarcodePrintEdition.Edition2016, BarcodePrintCheckOptions.Default.Edition);
        PrintCheckPicture picture = PrintCheckPicture.Of(Barcode.Code128("Egami-2026"));
        (picture.Paper, picture.Ink) = (70, 8);
        BarcodePrintCheck unset = Check(picture, PrintCheckPicture.Options);
        BarcodePrintCheck set = Check(picture, PrintCheckPicture.Options with { Edition = BarcodePrintEdition.Edition2016 });
        Assert.Equal(BarcodePrintEdition.Edition2016, unset.Edition);
        Assert.Equal(Report(set), Report(unset));

        // 62 % symbol contrast: 3 + 7/15, to the nearest tenth.
        Assert.Equal(3.5, unset.Measurements[(int)BarcodePrintParameter.SymbolContrast].Score);
    }

    [Theory]
    [MemberData(nameof(PrintCheckTests.Kinds), MemberType = typeof(PrintCheckTests))]
    public void CleanPrintedColorsScoreFour(string kind)
    {
        using Raster<Gray8> raster = PrintCheckTests.Make(kind).ToRaster(5);
        PrintCheckTests.Recolor(raster);
        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint(new BarcodePrintCheckOptions { Edition = BarcodePrintEdition.Edition2025 }));
        Assert.True(check.Score == 4, Report(check));
        Assert.Equal(BarcodePrintEdition.Edition2025, check.Edition);
    }

    // The guide's grade boundaries: at each the continuous grade reaches the next half, just under it does not.
    [Theory]
    [InlineData(BarcodePrintParameter.SymbolContrast, 62.5, 3.5)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 62.4, 3.4)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 47.5, 2.5)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 47.4, 2.4)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 30, 1.5)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 29.9, 1.4)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 17.5, 0.5)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 17.4, 0.4)]
    [InlineData(BarcodePrintParameter.SymbolContrast, 50, 2.6)]
    [InlineData(BarcodePrintParameter.Modulation, 65, 3.5)]
    [InlineData(BarcodePrintParameter.Modulation, 64.9, 3.4)]
    [InlineData(BarcodePrintParameter.Modulation, 55, 2.5)]
    [InlineData(BarcodePrintParameter.Modulation, 54.9, 2.4)]
    [InlineData(BarcodePrintParameter.Modulation, 45, 1.5)]
    [InlineData(BarcodePrintParameter.Modulation, 44.9, 1.4)]
    [InlineData(BarcodePrintParameter.Modulation, 35, 0.5)]
    [InlineData(BarcodePrintParameter.Modulation, 34.9, 0.4)]
    [InlineData(BarcodePrintParameter.Defects, 17.5, 3.5)]
    [InlineData(BarcodePrintParameter.Defects, 17.6, 3.4)]
    [InlineData(BarcodePrintParameter.Defects, 22.5, 2.5)]
    [InlineData(BarcodePrintParameter.Defects, 22.6, 2.4)]
    [InlineData(BarcodePrintParameter.Defects, 27.5, 1.5)]
    [InlineData(BarcodePrintParameter.Defects, 27.6, 1.4)]
    [InlineData(BarcodePrintParameter.Defects, 30, 1)]
    [InlineData(BarcodePrintParameter.Defects, 30.1, 0)]
    [InlineData(BarcodePrintParameter.Decodability, 62, 4)]
    [InlineData(BarcodePrintParameter.Decodability, 61.9, 3.9)]
    public void GradeBoundaries2025(BarcodePrintParameter parameter, double value, double score) =>
        Assert.Equal(score, PrintLimits.Score(parameter, value, BarcodePrintEdition.Edition2025), 0.001);

    [Theory]
    [InlineData(70, 7.5, 3.5)]
    [InlineData(70, 8, 3.4)]
    [InlineData(70, 22.5, 2.5)]
    [InlineData(70, 23, 2.4)]
    public void SymbolContrastOfADrawnBarcode(double paper, double ink, double score)
    {
        PrintCheckPicture picture = PrintCheckPicture.Of(Barcode.Code128("Egami-2026"));
        (picture.Paper, picture.Ink) = (paper, ink);
        BarcodePrintMeasurement contrast = Check(picture, Options2025).Measurements[(int)BarcodePrintParameter.SymbolContrast];
        Assert.Equal(paper - ink, contrast.Value, 0.01);
        Assert.Equal(score, contrast.Score);
    }

    [Fact]
    public void ThresholdSeparatesTheTwoGroupsOfSamples()
    {
        // 10 samples at 10, 30 at 70 and 60 at 90: halfway is 50, but 10 stands apart from the rest.
        float[] samples = [.. Enumerable.Repeat(90f, 30), .. Enumerable.Repeat(10f, 10), .. Enumerable.Repeat(70f, 30), .. Enumerable.Repeat(90f, 30)];
        var profile = new ScanProfile { Samples = samples, Count = samples.Length };
        profile.Cut(0, samples.Length);
        Assert.Equal(50, profile.Threshold);

        profile.Edition = BarcodePrintEdition.Edition2025;
        profile.Cut(0, samples.Length);
        Assert.Equal(40, profile.Threshold);
        Assert.Equal((10f, 90f), (profile.Darkest, profile.Lightest));
        Assert.Equal(2, profile.Edges.Count);
    }

    [Fact]
    public void LightestAndDarkestAreTheAveragesOfThreePercent()
    {
        // Of 100 samples the three at each end: (0 + 10 + 10) / 3 and (100 + 80 + 80) / 3.
        float[] samples = [80, 100, .. Enumerable.Repeat(80f, 48), 0, .. Enumerable.Repeat(10f, 49)];
        var profile = new ScanProfile { Samples = samples, Count = samples.Length, Edition = BarcodePrintEdition.Edition2025 };
        profile.Cut(0, samples.Length);
        Assert.Equal(20f / 3, profile.Darkest, 0.001f);
        Assert.Equal(260f / 3, profile.Lightest, 0.001f);
    }

    [Fact]
    public void EveryResultSaysWhichRulesWereUsed()
    {
        using Raster<Gray8> raster = Barcode.Code128("Egami-2026").ToRaster(4);
        BarcodePrintCheck check = Assert.Single(raster.CheckBarcodePrint(new BarcodePrintCheckOptions { Edition = BarcodePrintEdition.Edition2025 }));
        Assert.Equal(BarcodePrintIssue.Clipped, check.Issue);
        Assert.Equal(BarcodePrintEdition.Edition2025, check.Edition);
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarcodePrintCheckOptions { Edition = (BarcodePrintEdition)2 });
    }
}
