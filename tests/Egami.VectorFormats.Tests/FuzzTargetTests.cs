using Egami.Fuzz;

namespace Egami.VectorFormats.Tests;

/// <summary>The fuzz target runs on the test files (OpenDocument, CorelDRAW and CMX) and on broken copies of them without anything but Egami's exceptions.</summary>
public class FuzzTargetTests
{
    [Fact]
    public void TheTargetRunsOnGoodAndBrokenDrawings()
    {
        byte[][] seeds =
        [
            OdgFiles.FlatPage("<draw:rect svg:width=\"1cm\" svg:height=\"1cm\"/>"),
            OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"><draw:ellipse svg:width=\"1cm\" svg:height=\"1cm\"/></draw:page>"),
            .. CdrSeeds().Select(s => s.Seed),
        ];

        Random random = new(7);
        foreach (byte[] seed in seeds)
        {
            VectorFormatsFuzzTarget.Run(new MemoryStream(seed), EgamiContext.Default);
            for (int i = 0; i < 40; i++)
            {
                byte[] broken = (byte[])seed.Clone();
                for (int k = 0; k < 8; k++)
                {
                    broken[random.Next(broken.Length)] = (byte)random.Next(256);
                }

                VectorFormatsFuzzTarget.Run(new MemoryStream(broken), EgamiContext.Default);
            }
        }
    }

    [Theory]
    [InlineData("shapes.json")]
    [InlineData("layers.json")]
    [InlineData("text.json")]
    [InlineData("effects.json")]
    [InlineData("package.lottie")]
    [InlineData("sticker.tgs")]
    public void TheTargetRunsOnLottieSeedsAndBrokenCopies(string name)
    {
        byte[] seed = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "images", "fuzz", "lottie-seeds", name));
        Assert.Empty(LottieAnimation.Load(seed).Warnings);

        Random random = new(7);
        VectorFormatsFuzzTarget.Run(new MemoryStream(seed), EgamiContext.Default);
        for (int i = 0; i < 300; i++)
        {
            byte[] broken = (byte[])seed.Clone();
            for (int k = 0; k < 1 + (i % 4); k++)
            {
                // A digit or a bracket most of the time, so much of it still reads.
                broken[1 + random.Next(broken.Length - 1)] = (byte)"0123456789-.e[]{},:\"x"[random.Next(21)];
            }

            VectorFormatsFuzzTarget.Run(new MemoryStream(broken), EgamiContext.Default);
        }
    }

    [Fact]
    public void FuzzSeedsLoad()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "images", "fuzz", "odg-seeds");
        if (Environment.GetEnvironmentVariable("EGAMI_WRITE_ODG_SEEDS") == "1")
        {
            Directory.CreateDirectory(folder);
            int n = 0;
            foreach ((byte[] seed, string extension) in Seeds())
            {
                File.WriteAllBytes(Path.Combine(folder, $"seed{n++}.{extension}"), seed);
            }
        }

        string[] seeds = Directory.GetFiles(folder);
        Assert.NotEmpty(seeds);
        foreach (string seed in seeds)
        {
            VectorDrawing drawing = VectorDrawing.Load(seed, new VectorLoadOptions { Password = "fuzz" });
            Assert.NotEmpty(drawing.Pages);
        }
    }

    [Fact]
    public void CdrFuzzSeedsLoad()
    {
        string images = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "images");
        string folder = Path.Combine(images, "fuzz", "cdr-seeds");
        if (Environment.GetEnvironmentVariable("EGAMI_WRITE_CDR_SEEDS") == "1")
        {
            Directory.CreateDirectory(folder);
            int n = 0;
            foreach ((byte[] seed, string extension) in CdrSeeds())
            {
                File.WriteAllBytes(Path.Combine(folder, $"seed{n++}.{extension}"), seed);
            }

            Directory.CreateDirectory(Path.Combine(images, "cdr"));
            File.WriteAllBytes(Path.Combine(images, "cdr", "sample.cdr"), CdrDrawTests.Sampler(new CdrFiles(1300)));
        }

        string[] seeds = Directory.GetFiles(folder);
        Assert.NotEmpty(seeds);
        foreach (string seed in seeds)
        {
            Assert.NotEmpty(VectorDrawing.Load(seed).Pages);
        }

        Assert.Equal(CdrDrawTests.Sampler(new CdrFiles(1300)), File.ReadAllBytes(Path.Combine(images, "cdr", "sample.cdr")));
    }

    /// <summary>CorelDRAW and CMX seeds: the sampler as a RIFF file of several versions, in X4 and X6 ZIPs and in a compressed list; text; the CMX sampler; CorelDRAW 3 to 6.</summary>
    private static IEnumerable<(byte[] Seed, string Extension)> CdrSeeds()
    {
        yield return (CdrDrawTests.Sampler(new CdrFiles(700)), "cdr");
        yield return (CdrDrawTests.Sampler(new CdrFiles(1300)), "cdr");
        yield return (ZipX4(CdrDrawTests.Sampler(new CdrFiles(1400))), "cdr");
        yield return (ZipX6(CdrDrawTests.Sampler(new CdrFiles(1700))), "cdr");
        CdrFiles w = new(1100);
        byte[] square = CdrFiles.Object(CdrFiles.Loda(1, w.Rect(2, 2, 0.3), fill: 1), w.Trfd(a: 0.8, b: -0.6, c: 0.6, d: 0.8));
        yield return (w.Document(10, 5, [w.Uniform(1, CdrFiles.Cmyk(0, 100, 100, 0))], [CdrFiles.Compressed(CdrFiles.Page([CdrFiles.Layer([square])]))]), "cdr");

        // Text: an artistic text object in two runs and a paragraph frame, with a font, the style table and a fill.
        const int V = 1300;
        CdrFiles t = new(V);
        byte[] runs = CdrTextFiles.Paragraph(V, 100, [CdrTextFiles.Run(V, font: 2, points: 24, fill: 1), CdrTextFiles.Run(V, points: 12, word: 0x2000)], "Hi there", runs: [0, 0, 0, 1]);
        byte[] body = CdrTextFiles.Txsm(V, [7, 9], [runs, CdrTextFiles.Paragraph(V, 100, [CdrTextFiles.Run(V)], "\rOne\rTwo")]);
        byte[] stlt = CdrTextFiles.Stlt([new CdrTextFiles.Style(100, 0, "base", Font: 20, Align: 30)], fonts: [(20, 2, 0, 18, 0)], aligns: [(30, 2)]);
        yield return (t.Document(
            10, 5,
            [t.Uniform(1, CdrFiles.Rgb(255, 0, 0)), CdrTextFiles.Font(V, 2, "Arial"), stlt, body],
            [CdrFiles.Page([CdrFiles.Layer([CdrTextFiles.TextObject(t, 7, t.Trfd(tx: -2, ty: 1)), CdrTextFiles.TextObject(t, 9, t.Trfd(tx: 1, ty: 2), paragraph: (3, 1.5))])])]), "cdr");

        // CMX: the sampler in 32-bit, 16-bit and big-endian files, and as packed clip art.
        yield return (CmxTests.Sampler(new CmxFiles()), "cmx");
        yield return (CmxTests.Sampler(new CmxFiles(wide: false)), "cmx");
        yield return (CmxTests.Sampler(new CmxFiles(big: true)), "cmx");
        yield return (CmxFiles.ClipArt(CmxTests.Sampler(new CmxFiles(wide: false))), "cdr");

        // CorelDRAW 3 to 6: a square, with artistic text and a bitmap where the version keeps them in the object.
        foreach (int version in (int[])[300, 400, 500, 600])
        {
            yield return (CdrOldVersionTests.Sample(version), "cdr");
        }
    }

    private static byte[] ZipX4(byte[] riff) => CdrFiles.ZipX4(riff);

    private static byte[] ZipX6(byte[] riff) => CdrFiles.ZipX6(riff);

    private static IEnumerable<(byte[] Seed, string Extension)> Seeds()
    {
        const string Styles =
            "<draw:gradient draw:name=\"g\" draw:style=\"ellipsoid\" draw:start-color=\"#000000\" draw:end-color=\"#ffffff\" draw:cx=\"50%\" draw:cy=\"50%\" draw:angle=\"300\" draw:border=\"10%\"/>"
            + "<draw:hatch draw:name=\"h\" draw:style=\"triple\" draw:color=\"#000000\" draw:distance=\"2mm\" draw:rotation=\"450\"/>"
            + "<draw:marker draw:name=\"Arrow\" svg:viewBox=\"0 0 20 30\" svg:d=\"M10 0 L20 30 L0 30 Z\"/>"
            + "<draw:stroke-dash draw:name=\"d\" draw:style=\"rect\" draw:dots1=\"1\" draw:dots1-length=\"2mm\" draw:distance=\"1mm\"/>"
            + "<draw:opacity draw:name=\"o\" draw:style=\"linear\" draw:start=\"0%\" draw:end=\"100%\" draw:angle=\"900\"/>";
        const string Automatic =
            "<style:style style:name=\"g1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"gradient\" draw:fill-gradient-name=\"g\" draw:opacity-name=\"o\" draw:shadow=\"visible\" draw:shadow-offset-x=\"1mm\" draw:shadow-offset-y=\"1mm\"/></style:style>"
            + "<style:style style:name=\"g2\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"hatch\" draw:fill-hatch-name=\"h\" draw:fill-hatch-solid=\"true\" draw:fill-color=\"#ffff00\" draw:stroke=\"dash\" draw:stroke-dash=\"d\"/></style:style>"
            + "<style:style style:name=\"g3\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"solid\" svg:stroke-width=\"0.5mm\" draw:marker-start=\"Arrow\" draw:marker-end=\"Arrow\" draw:marker-end-width=\"4mm\"/></style:style>"
            + "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:text-align=\"center\"/><style:text-properties fo:font-size=\"12pt\" fo:font-weight=\"bold\"/></style:style>";
        const string Shapes =
            "<draw:rect draw:style-name=\"g1\" svg:x=\"5mm\" svg:y=\"5mm\" svg:width=\"30mm\" svg:height=\"20mm\" draw:corner-radius=\"3mm\"><text:p text:style-name=\"P1\">Hi <text:span>there</text:span><text:tab/>x</text:p></draw:rect>"
            + "<draw:ellipse draw:style-name=\"g2\" svg:x=\"40mm\" svg:y=\"5mm\" svg:width=\"30mm\" svg:height=\"20mm\" draw:kind=\"arc\" draw:start-angle=\"30\" draw:end-angle=\"300\"/>"
            + "<draw:line draw:style-name=\"g3\" svg:x1=\"5mm\" svg:y1=\"40mm\" svg:x2=\"90mm\" svg:y2=\"30mm\"/>"
            + "<draw:path draw:style-name=\"g2\" draw:transform=\"rotate (0.3) translate (60mm 30mm)\" svg:width=\"20mm\" svg:height=\"10mm\" svg:viewBox=\"0 0 2000 1000\" svg:d=\"M0 0 C500 1000 1500 -500 2000 1000 Z\"/>"
            + "<draw:g><draw:polygon svg:x=\"75mm\" svg:y=\"5mm\" svg:width=\"20mm\" svg:height=\"20mm\" svg:viewBox=\"0 0 10 10\" draw:points=\"0,10 5,0 10,10\"/>"
            + "<draw:custom-shape svg:x=\"75mm\" svg:y=\"30mm\" svg:width=\"20mm\" svg:height=\"15mm\"><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"star5\" draw:enhanced-path=\"M 10800 0 L 21600 21600 0 21600 Z N\"/></draw:custom-shape></draw:g>";

        string page = $"<draw:page draw:name=\"p\" draw:master-page-name=\"Default\">{Shapes}</draw:page>";
        yield return (OdgFiles.FlatPage(Shapes, Automatic, Styles), "fodg");
        yield return (OdgFiles.Package(page + page, Styles, Automatic, layers: "<draw:layer-set><draw:layer draw:name=\"layout\"/><draw:layer draw:name=\"hidden\" draw:display=\"none\"/></draw:layer-set>"), "odg");
        byte[] plain = OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"><draw:rect svg:width=\"10mm\" svg:height=\"10mm\"/></draw:page>");
        yield return (OdgFiles.Encrypt(OdgFiles.Unzip(plain), "fuzz", OdgCipher.AesCbc), "odg");
        yield return (OdgFiles.Encrypt(OdgFiles.Unzip(plain), "fuzz", OdgCipher.Blowfish), "odg");
    }
}
