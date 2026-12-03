using Egami.Fuzz;

namespace Egami.VectorFormats.Tests;

/// <summary>The fuzz target runs on the test files and on broken copies of them without anything but Egami's exceptions.</summary>
public class FuzzTargetTests
{
    [Fact]
    public void TheTargetRunsOnGoodAndBrokenDrawings()
    {
        byte[][] seeds =
        [
            OdgFiles.FlatPage("<draw:rect svg:width=\"1cm\" svg:height=\"1cm\"/>"),
            OdgFiles.Package("<draw:page draw:master-page-name=\"Default\"><draw:ellipse svg:width=\"1cm\" svg:height=\"1cm\"/></draw:page>"),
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
