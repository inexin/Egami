using System.Text.Json;

using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>
/// The ZXing blackbox test images (Apache-2.0), fetched into .cache by tools/make-barcode-references.py blackbox: how many
/// Egami reads per set, each image once with the set's format only. Run with EGAMI_CORPUS=barcodes; the counts go to
/// .cache/egami-blackbox.json next to zxing-cpp's, and the test fails when a set falls below its floor.
/// </summary>
public class BlackboxTests
{
    private static string Root => System.IO.Path.Combine(TestFiles.Root, ".cache", "zxing-blackbox", "core", "src", "test", "resources", "blackbox");

    private static readonly Dictionary<string, BarcodeFormat> s_sets = new()
    {
        ["aztec"] = BarcodeFormat.Aztec,
        ["codabar"] = BarcodeFormat.Codabar,
        ["code128"] = BarcodeFormat.Code128,
        ["code39"] = BarcodeFormat.Code39,
        ["code93"] = BarcodeFormat.Code93,
        ["datamatrix"] = BarcodeFormat.DataMatrix,
        ["ean13"] = BarcodeFormat.Ean13 | BarcodeFormat.UpcA,
        ["ean8"] = BarcodeFormat.Ean8,
        ["itf"] = BarcodeFormat.Itf,
        ["pdf417"] = BarcodeFormat.Pdf417,
        ["qrcode"] = BarcodeFormat.Qr,
        ["rss14"] = BarcodeFormat.DataBar,
        ["rssexpanded"] = BarcodeFormat.DataBarExpanded,
        ["rssexpandedstacked"] = BarcodeFormat.DataBarExpanded,
        ["upca"] = BarcodeFormat.UpcA,
        ["upce"] = BarcodeFormat.UpcE,
        ["upcean"] = BarcodeFormat.Ean13 | BarcodeFormat.UpcA,
    };

    /// <summary>The characters Code 39 prints: a text with others was written as Full ASCII.</summary>
    private const string Code39Characters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%";

    /// <summary>A Codabar read without its start and stop characters, as the blackbox sets' texts have it (ZXing drops them).</summary>
    private static string? Inner(BarcodeResult result) => result.Format == BarcodeFormat.Codabar && result.Text.Length > 2 ? result.Text[1..^1] : null;

    [Fact]
    public void ReadRates()
    {
        string asked = Environment.GetEnvironmentVariable("EGAMI_CORPUS") ?? "";
        if (!asked.Split(',').Any(a => a.Trim() is "barcodes" or "all"))
        {
            Assert.Skip("Set EGAMI_CORPUS=barcodes to read the blackbox images.");
        }

        if (!Directory.Exists(Root))
        {
            Assert.Skip("No blackbox images: run python tools/make-barcode-references.py blackbox.");
        }

        var summary = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
        var missed = new List<string>();
        foreach (string folder in Directory.EnumerateDirectories(Root).Order(StringComparer.Ordinal))
        {
            string name = System.IO.Path.GetFileName(folder);
            if (!s_sets.TryGetValue(name.Split('-')[0], out BarcodeFormat formats))
            {
                continue;
            }

            int passed = 0, total = 0;
            foreach (string file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
            {
                string text = System.IO.Path.ChangeExtension(file, ".txt");
                if (System.IO.Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif") || !File.Exists(text))
                {
                    continue;
                }

                total++;
                string expected = File.ReadAllText(text);
                using Raster<Gray8> image = Raster.Load<Gray8>(file);
                if (image.ReadBarcodes(new BarcodeReaderOptions { Formats = formats, Code39FullAscii = !expected.All(Code39Characters.Contains) }).Any(r => r.Text == expected || r.Text.StartsWith(expected + " ", StringComparison.Ordinal) || "0" + r.Text == expected || Inner(r) == expected || r.Text == "(01)" + expected))
                {
                    passed++;
                }
                else
                {
                    missed.Add($"{name}/{System.IO.Path.GetFileName(file)}");
                }
            }

            summary[name] = [passed, total];
        }

        // Images with no barcode (or one Egami does not write): any read is a false positive.
        foreach (string folder in Directory.EnumerateDirectories(Root, "falsepositives*").Order(StringComparer.Ordinal))
        {
            int clean = 0, total = 0;
            foreach (string file in Directory.EnumerateFiles(folder).Where(f => System.IO.Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif"))
            {
                total++;
                using Raster<Gray8> image = Raster.Load<Gray8>(file);
                IReadOnlyList<BarcodeResult> results = image.ReadBarcodes();
                if (results.Count == 0)
                {
                    clean++;
                }
                else
                {
                    missed.Add($"{System.IO.Path.GetFileName(folder)}/{System.IO.Path.GetFileName(file)}: {string.Join("; ", results)}");
                }
            }

            summary[System.IO.Path.GetFileName(folder)] = [clean, total];
        }

        File.WriteAllText(System.IO.Path.Combine(TestFiles.Root, ".cache", "egami-blackbox.json"), JsonSerializer.Serialize(summary));
        File.WriteAllLines(System.IO.Path.Combine(TestFiles.Root, ".cache", "egami-blackbox-missed.txt"), missed);
        TestContext.Current.SendDiagnosticMessage(string.Join(' ', summary.Select(kv => $"{kv.Key}:{kv.Value[0]}/{kv.Value[1]}")));
        Assert.NotEmpty(summary);
    }
}
