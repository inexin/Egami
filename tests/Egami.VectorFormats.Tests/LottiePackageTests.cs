using System.IO.Compression;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>.lottie packages and their themes, .tgs stickers, and values for slots.</summary>
public class LottiePackageTests
{
    private const string Red = "[1,0,0]";

    private static string Value(string value, string? slot = null) => "{\"a\":0,\"k\":" + value + (slot is null ? "" : ",\"sid\":\"" + slot + "\"") + "}";

    // A square of side 60 in the middle, filled.
    private static string Square(string fill, string more = "") =>
        "{\"ty\":4,\"ip\":0,\"op\":10,\"ks\":{" + more + "},\"shapes\":[{\"ty\":\"rc\",\"p\":" + Value("[50,50]") + ",\"s\":" + Value("[60,60]") + "}," + fill + "]}";

    private static string Fill(string color, string? slot = null) => "{\"ty\":\"fl\",\"c\":" + Value(color, slot) + ",\"o\":" + Value("100") + "}";

    private static string Json(string layers, string more = "") =>
        "{\"v\":\"5.7.0\",\"w\":100,\"h\":100,\"fr\":10,\"ip\":0,\"op\":10," + more + "\"layers\":[" + layers + "]}";

    private static readonly string Slotted = Json(Square(Fill(Red, "main")), "\"slots\":{\"main\":{\"p\":" + Value("[0,1,0]") + "}},");

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in entries)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static (string, byte[]) File(string name, string text) => (name, Bytes(text));

    // A PNG of one colour.
    private static byte[] Dot(Rgba8 color)
    {
        using Raster<Rgba8> dot = Raster.Create<Rgba8>(4, 4);
        using (RasterCanvas<Rgba8> canvas = new(dot))
        {
            canvas.Clear(new RgbaF32(color.R / 255f, color.G / 255f, color.B / 255f, 1));
        }

        using MemoryStream png = new();
        dot.Save(png, Egami.Formats.Png.PngFormat.Info);
        return png.ToArray();
    }

    private static byte[] Gzip(byte[] data)
    {
        using MemoryStream stream = new();
        using (GZipStream gzip = new(stream, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return stream.ToArray();
    }

    // A version 2 package of one animation "one" and the theme "dark" with the given rules.
    private static byte[] Themed(string rules, string? animation = null, string initial = "") => Zip(
        File("manifest.json", "{\"version\":\"2\",\"animations\":[{\"id\":\"one\"" + initial + "}],\"themes\":[{\"id\":\"dark\"}]}"),
        File("a/one.json", animation ?? Slotted),
        File("t/dark.json", "{\"rules\":[" + rules + "]}"));

    private static Rgba8 Middle(LottieAnimation animation, double seconds = 0)
    {
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>(TimeSpan.FromSeconds(seconds));
        return raster.GetPixel(50, 50);
    }

    private static LottieAnimation Load(byte[] data, LottieLoadOptions? options = null) => LottieAnimation.Load(data, options);

    [Fact]
    public void ATgsIsGzippedLottie()
    {
        LottieAnimation animation = Load(Gzip(Bytes(Json(Square(Fill(Red))))));

        Assert.Empty(animation.Warnings);
        Assert.Empty(animation.AnimationIds);
        Assert.Null(animation.AnimationId);
        Assert.Equal(new Rgba8(255, 0, 0, 255), Middle(animation));
    }

    [Theory]
    [InlineData("animations/")]
    [InlineData("a/")]
    public void APackageOfEitherVersionPlaysItsFirstAnimation(string folder)
    {
        byte[] package = Zip(
            File("manifest.json", """{"version":"1","animations":[{"id":"one"},{"id":"two"}]}"""),
            File(folder + "one.json", Json(Square(Fill(Red)))),
            File(folder + "two.json", Json(Square(Fill("[0,0,1]")))));

        LottieAnimation animation = Load(package);

        Assert.Equal(["one", "two"], animation.AnimationIds);
        Assert.Equal("one", animation.AnimationId);
        Assert.Empty(animation.Warnings);
        Assert.Equal(new Rgba8(255, 0, 0, 255), Middle(animation));
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(Load(package, new LottieLoadOptions { AnimationId = "two" })));
    }

    [Theory]
    [InlineData("\"activeAnimationId\":\"two\"")]
    [InlineData("\"initial\":{\"animation\":\"two\"}")]
    public void TheManifestSaysWhichAnimationComesFirst(string initial)
    {
        byte[] package = Zip(
            File("manifest.json", "{\"animations\":[{\"id\":\"one\"},{\"id\":\"two\"}]," + initial + "}"),
            File("a/one.json", Json(Square(Fill(Red)))),
            File("a/two.json", Json(Square(Fill("[0,0,1]")))));

        Assert.Equal("two", Load(package).AnimationId);
    }

    [Fact]
    public void APackageWithoutAManifestListsItsFiles()
    {
        byte[] package = Zip(File("animations/b.json", Json("")), File("animations/a.json", Json("")));

        Assert.Equal(["a", "b"], Load(package).AnimationIds);
    }

    [Theory]
    [InlineData("images/", "", "images/dot.png")]
    [InlineData("images/", "/images/", "dot.png")]
    [InlineData("i/", "", "dot.png")]
    public void PicturesComeFromThePackage(string folder, string u, string p)
    {
        byte[] png = Dot(new Rgba8(0, 0, 255, 255));
        string json = Json("{\"ty\":2,\"refId\":\"i\",\"ip\":0,\"op\":10,\"ks\":{}}", "\"assets\":[{\"id\":\"i\",\"w\":100,\"h\":100,\"u\":\"" + u + "\",\"p\":\"" + p + "\"}],");

        LottieAnimation animation = Load(Zip(File("a/one.json", json), (folder + "dot.png", png)));

        Assert.Empty(animation.Warnings);
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(animation));
    }

    [Fact]
    public void AThemeGivesSlotsItsValues()
    {
        byte[] package = Themed("""{"id":"main","type":"Color","value":[0,0,1]}""");

        LottieAnimation plain = Load(package);
        LottieAnimation dark = Load(package, new LottieLoadOptions { ThemeId = "dark" });

        Assert.Equal(["dark"], plain.ThemeIds);
        Assert.Null(plain.ThemeId);
        Assert.Equal("dark", dark.ThemeId);
        Assert.Equal(["main"], dark.SlotIds);
        Assert.Empty(dark.Warnings);
        Assert.Equal(new Rgba8(0, 255, 0, 255), Middle(plain));
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(dark));
    }

    [Theory]
    [InlineData(null, 0, 255)]
    [InlineData("", 255, 0)]
    public void APackagesStartingThemeAppliesUnlessNoneIsAsked(string? theme, int green, int blue)
    {
        byte[] package = Themed("""{"id":"main","type":"Color","value":[0,0,1]}""", initial: ",\"initialTheme\":\"dark\"");

        Assert.Equal(new Rgba8(0, (byte)green, (byte)blue, 255), Middle(Load(package, new LottieLoadOptions { ThemeId = theme })));
    }

    [Fact]
    public void AThemesKeyframesAnimateTheSlot()
    {
        byte[] package = Themed("""{"id":"main","type":"Color","keyframes":[{"frame":0,"value":[1,0,0],"hold":true},{"frame":5,"value":[0,0,1]}]}""");

        LottieAnimation animation = Load(package, new LottieLoadOptions { ThemeId = "dark" });

        Assert.Equal(new Rgba8(255, 0, 0, 255), Middle(animation, 0.2));
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(animation, 0.7));
    }

    [Theory]
    [InlineData("""{"id":"o","type":"Scalar","value":0}""", 0)]
    [InlineData("""{"id":"o","type":"Scalar","animations":["other"],"value":0}""", 255)]
    [InlineData("""{"id":"o","type":"Scalar","animations":["one"],"value":0}""", 0)]
    [InlineData("""{"id":"p","type":"Position","value":[90,0]}""", 0)]
    [InlineData("""{"id":"p","type":"Position","keyframes":[{"frame":0,"value":[0,0],"outTangent":{"x":0,"y":0},"inTangent":{"x":1,"y":1}},{"frame":1,"value":[90,0]}]}""", 255)]
    [InlineData("""{"id":"o","type":"Scalar"}""", 255)]
    public void RulesReachTheirPropertiesInTheirAnimations(string rule, int alpha)
    {
        string animation = Json(Square(Fill(Red), "\"o\":" + Value("100", "o") + ",\"p\":" + Value("[0,0]", "p")));

        Assert.Equal(alpha, Middle(Load(Themed(rule, animation), new LottieLoadOptions { ThemeId = "dark" })).A);
    }

    [Fact]
    public void AThemeGivesAGradientStopsOfItsOwn()
    {
        string gradient = "{\"ty\":\"gf\",\"o\":" + Value("100") + ",\"t\":1,\"s\":" + Value("[0,50]") + ",\"e\":" + Value("[100,50]")
            + ",\"g\":{\"p\":2,\"k\":" + Value("[0,1,0,0,1,1,0,0]", "g") + "}}";
        byte[] package = Themed(
            """{"id":"g","type":"Gradient","value":[{"offset":0,"color":[0,0,1]},{"offset":0.5,"color":[0,0,1]},{"offset":1,"color":[0,0,1,0.5]}]}""",
            Json(Square(gradient)));

        LottieAnimation animation = Load(package, new LottieLoadOptions { ThemeId = "dark" });

        Assert.Empty(animation.Warnings);
        Rgba8 middle = Middle(animation);
        Assert.Equal((0, 0, 255), (middle.R, middle.G, middle.B));
        Assert.InRange(middle.A, 245, 255);
    }

    // One letter "M", a square 60 by 70 on a baseline at y 80, from the file's own outlines.
    private static string Letter(string document) => Json(
        "{\"ty\":5,\"ip\":0,\"op\":10,\"ks\":{\"p\":" + Value("[20,80]") + "},\"t\":{\"d\":{\"sid\":\"t\",\"k\":[{\"t\":0,\"s\":" + document + "}]},\"a\":[]}}",
        "\"fonts\":{\"list\":[{\"fName\":\"T\",\"fFamily\":\"Test\",\"fStyle\":\"Regular\"}]},\"chars\":["
        + "{\"ch\":\"M\",\"style\":\"Regular\",\"fFamily\":\"Test\",\"w\":70,\"data\":{\"shapes\":[{\"ty\":\"gr\",\"it\":[{\"ty\":\"sh\",\"ks\":{\"a\":0,\"k\":{\"c\":true,"
        + "\"v\":[[0,0],[60,0],[60,-70],[0,-70]],\"i\":[[0,0],[0,0],[0,0],[0,0]],\"o\":[[0,0],[0,0],[0,0],[0,0]]}}}]}]}}],");

    private const string Document = "{\"s\":100,\"f\":\"T\",\"t\":\"M\",\"fc\":[1,0,0]}";

    [Theory]
    [InlineData("""{"id":"t","type":"Text","value":{"fillColor":[0,0,1]}}""", 0, 0, 255, 255)]
    [InlineData("""{"id":"t","type":"Text","value":{"text":""}}""", 0, 0, 0, 0)]
    [InlineData("""{"id":"t","type":"Text","value":{"justify":"Right"}}""", 0, 0, 0, 0)]
    [InlineData("""{"id":"t","type":"Text","keyframes":[{"frame":0,"value":{"fillColor":[0,1,0]}}]}""", 0, 255, 0, 255)]
    public void AThemeChangesTextAndKeepsTheRest(string rule, int r, int g, int b, int a)
    {
        LottieAnimation animation = Load(Themed(rule, Letter(Document)), new LottieLoadOptions { ThemeId = "dark" });

        Assert.Empty(animation.Warnings);
        Assert.Equal(new Rgba8((byte)r, (byte)g, (byte)b, (byte)a), Middle(animation));
    }

    [Fact]
    public void AnExpressionInAThemeIsNotRun()
    {
        LottieAnimation animation = Load(Themed("""{"id":"main","type":"Color","value":[0,0,1],"expression":"var $bm_rt = 1;"}"""), new LottieLoadOptions { ThemeId = "dark" });

        Assert.Equal("Lottie.Expression", Assert.Single(animation.Warnings).Id);
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(animation));
    }

    [Theory]
    [InlineData("""{"id":"main","type":"Sound","value":1}""")]
    [InlineData("""{"id":"main","type":"Image","value":5}""")]
    public void ARuleThatCannotBeFollowedIsWarnedOf(string rule)
    {
        Assert.Equal("Lottie.Theme", Assert.Single(Load(Themed(rule), new LottieLoadOptions { ThemeId = "dark" }).Warnings).Id);
    }

    [Fact]
    public void AnAppsSlotValuesComeBeforeTheTheme()
    {
        byte[] package = Themed("""{"id":"main","type":"Color","value":[0,0,1]}""");
        LottieLoadOptions options = new()
        {
            ThemeId = "dark",
            Slots = new Dictionary<string, LottieSlotValue> { ["main"] = LottieSlotValue.FromColor(new RgbaF32(1, 1, 0, 1)) },
        };

        LottieAnimation animation = Load(package, options);

        Assert.Empty(animation.Warnings);
        Assert.Equal(new Rgba8(255, 255, 0, 255), Middle(animation));
    }

    [Fact]
    public void SlotValuesWorkOnAPlainFileByName()
    {
        string json = Json(Square(Fill(Red, "c"), "\"o\":" + Value("100", "o") + ",\"s\":" + Value("[100,100]", "s") + ",\"a\":" + Value("[50,50]") + ",\"p\":" + Value("[50,50]")));
        LottieSlotValue blue = LottieSlotValue.FromColor(new RgbaF32(0, 0, 1, 1));

        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(Load(Bytes(json), Slots(("c", blue)))));
        Assert.InRange(Middle(Load(Bytes(json), Slots(("o", LottieSlotValue.FromNumber(50))))).A, 126, 129);
        Assert.Equal(0, Middle(Load(Bytes(json), Slots(("s", LottieSlotValue.FromVector(new Vector2(0, 0)))))).A);
    }

    [Fact]
    public void ASlotsTextAndPictureReplaceTheFiles()
    {
        Assert.Equal(0, Middle(Load(Bytes(Letter(Document)), Slots(("t", LottieSlotValue.FromText(""))))).A);

        byte[] png = Dot(new Rgba8(0, 255, 0, 255));
        string json = Json("{\"ty\":2,\"refId\":\"i\",\"ip\":0,\"op\":10,\"ks\":{}}", "\"assets\":[{\"id\":\"i\",\"sid\":\"pic\",\"w\":100,\"h\":100,\"p\":\"missing.png\"}],");

        LottieAnimation animation = Load(Bytes(json), Slots(("pic", LottieSlotValue.FromImage(png))));

        Assert.Empty(animation.Warnings);
        Assert.Equal(new Rgba8(0, 255, 0, 255), Middle(animation));
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("main")]
    public void ASlotValueNothingTakesIsWarnedOf(string name)
    {
        LottieAnimation animation = Load(Bytes(Slotted), Slots((name, LottieSlotValue.FromText("x"))));

        Assert.Equal("Lottie.Slot", Assert.Single(animation.Warnings).Id);
    }

    [Fact]
    public void AnAppsValueOfAnotherKindLeavesTheLayerItsOwn()
    {
        // A number for a text: the slot declared by the file, then one only the text's own property names.
        string declared = Letter(Document).Replace("\"fonts\"", "\"slots\":{\"t\":{\"p\":{\"k\":[{\"t\":0,\"s\":" + Document + "}]}}},\"fonts\"", StringComparison.Ordinal);
        foreach (string json in new[] { declared, Letter(Document) })
        {
            LottieAnimation text = Load(Bytes(json), Slots(("t", LottieSlotValue.FromNumber(5))));

            Assert.Equal("Lottie.Slot", Assert.Single(text.Warnings).Id);
            Assert.Equal(new Rgba8(255, 0, 0, 255), Middle(text));
        }

        // A number for a picture.
        string source = "data:image/png;base64," + Convert.ToBase64String(Dot(new Rgba8(0, 255, 0, 255)));
        string picture = Json(
            "{\"ty\":2,\"refId\":\"i\",\"ip\":0,\"op\":10,\"ks\":{}}",
            "\"slots\":{\"pic\":{\"p\":{\"p\":\"" + source + "\",\"w\":100,\"h\":100}}},\"assets\":[{\"id\":\"i\",\"sid\":\"pic\",\"w\":100,\"h\":100}],");

        LottieAnimation image = Load(Bytes(picture), Slots(("pic", LottieSlotValue.FromNumber(5))));

        Assert.Equal("Lottie.Slot", Assert.Single(image.Warnings).Id);
        Assert.Equal(new Rgba8(0, 255, 0, 255), Middle(image));
    }

    [Theory]
    [InlineData("""{"id":"t","type":"Text","value":"blue"}""")]
    [InlineData("""{"id":"t","type":"Scalar","value":5}""")]
    public void AThemeRuleThatDoesNotSuitATextIsWarnedOfOrPassedBy(string rule)
    {
        string json = Letter(Document).Replace("\"fonts\"", "\"slots\":{\"t\":{\"p\":{\"k\":[{\"t\":0,\"s\":" + Document + "}]}}},\"fonts\"", StringComparison.Ordinal);

        LottieAnimation animation = Load(Themed(rule, json), new LottieLoadOptions { ThemeId = "dark" });

        Assert.Equal("Lottie.Theme", Assert.Single(animation.Warnings).Id);
        Assert.Equal(new Rgba8(255, 0, 0, 255), Middle(animation));
    }

    [Fact]
    public void AnOldFilesAnimatedSlotColourIsScaledOnce()
    {
        // Two layers take the slot; the first is transparent, so the second shows.
        string keys = "{\"a\":1,\"k\":[{\"t\":0,\"s\":[0,255,0],\"h\":1},{\"t\":5,\"s\":[0,255,0]}]}";
        string json = Json(
            Square(Fill(Red, "c"), "\"o\":" + Value("0")) + "," + Square(Fill(Red, "c")),
            "\"slots\":{\"c\":{\"p\":" + keys + "}},").Replace("5.7.0", "4.0.0", StringComparison.Ordinal);

        Assert.Equal(new Rgba8(0, 255, 0, 255), Middle(Load(Bytes(json))));
    }

    [Fact]
    public void OnlyTheStartOfAFileIsSearchedForAPackage()
    {
        byte[] filler = new byte[8000];
        new Random(1).NextBytes(filler);
        byte[] package = Zip(("filler.bin", filler), File("a/one.json", Json("")));

        Assert.False(VectorFormat.Lottie.Matches(package));
    }

    private static LottieLoadOptions Slots(params (string Name, LottieSlotValue Value)[] values)
        => new() { Slots = values.ToDictionary(v => v.Name, v => v.Value) };

    [Fact]
    public void SlotNumbersMustBeFinite()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LottieSlotValue.FromNumber(float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => LottieSlotValue.FromVector(new Vector2(0, float.PositiveInfinity)));
    }

    [Fact]
    public void AskingForWhatIsNotThereThrows()
    {
        byte[] package = Themed("");

        Assert.Throws<ArgumentException>(() => Load(package, new LottieLoadOptions { AnimationId = "two" }));
        Assert.Throws<ArgumentException>(() => Load(package, new LottieLoadOptions { ThemeId = "light" }));
        Assert.Throws<ArgumentException>(() => Load(Bytes(Slotted), new LottieLoadOptions { ThemeId = "dark" }));
        Assert.Throws<ArgumentException>(() => Load(Bytes(Slotted), new LottieLoadOptions { AnimationId = "one" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RasterLoadTellsPackagesAndStickersByTheirContent(bool sticker)
    {
        byte[] data = sticker ? Gzip(Bytes(Json(Square(Fill(Red))))) : Themed("");
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Lottie);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context);

        Assert.Equal(100, raster.Width);
        Assert.Equal(sticker ? new Rgba8(255, 0, 0, 255) : new Rgba8(0, 255, 0, 255), raster.GetPixel(50, 50));
    }

    [Fact]
    public void OtherArchivesAreNotTakenForPackages()
    {
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Lottie);

        foreach (byte[] data in new[]
        {
            Zip(File("manifest.json", "{\"name\":\"an add-on\"}")),
            Zip(File("a/data.json", "{\"name\":\"a table\"}")),
            Zip(File("word/document.xml", "<a/>")),
            Gzip(Bytes("<svg/>")),
            Gzip(Bytes("{\"name\":\"a table\"}")),
        })
        {
            Assert.Throws<UnsupportedFormatException>(() => Raster.Load<Rgba8>(data, context));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"animations":[{"id":"gone"}]}""")]
    public void ABrokenPackageIsCorrupt(string manifest)
    {
        Assert.Throws<CorruptDataException>(() => Load(Zip(File("manifest.json", manifest))));
    }

    [Fact]
    public void TruncatedPackagesAndStickersAreCorrupt()
    {
        byte[] package = Themed("");
        byte[] sticker = Gzip(Bytes(Slotted));

        Assert.Throws<CorruptDataException>(() => Load(package[..(package.Length / 2)]));
        Assert.Throws<CorruptDataException>(() => Load(sticker[..(sticker.Length / 2)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatUnpacksPastTheTotalSizeIsRefused(bool sticker)
    {
        byte[] large = Bytes(Json("") + new string(' ', 200_000));
        byte[] data = sticker ? Gzip(large) : Zip(("a/one.json", large));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100_000 } };

        Assert.Throws<LimitExceededException>(() => Load(data, new LottieLoadOptions { Context = context }));
    }

    [Fact]
    public void AThemeThatIsNotJsonIsWarnedOf()
    {
        byte[] package = Zip(File("a/one.json", Slotted), File("t/dark.json", "{"));

        LottieAnimation animation = Load(package, new LottieLoadOptions { ThemeId = "dark" });

        Assert.Equal("Lottie.Theme", Assert.Single(animation.Warnings).Id);
    }

    [Fact]
    public void APackagesFontsAreFoundByTheirFileNames()
    {
        byte[] font = System.IO.File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fonts", "NotoSans-Regular.ttf"));
        string text = Json("{\"ty\":5,\"ip\":0,\"op\":10,\"ks\":{\"p\":" + Value("[20,80]") + "},\"t\":{\"d\":{\"k\":[{\"t\":0,\"s\":{\"s\":60,\"f\":\"Mine\",\"t\":\"Ag\",\"fc\":[1,0,0]}}]},\"a\":[]}}");

        LottieAnimation packaged = Load(Zip(File("a/one.json", text), ("f/Mine.ttf", font)));
        Egami.Fonts.FontCollection fonts = new();
        fonts.Add(Egami.Fonts.Typeface.FromMemory(font));
        LottieAnimation given = Load(Bytes(text.Replace("\"Mine\"", "\"Noto Sans\"", StringComparison.Ordinal)), new LottieLoadOptions { Fonts = fonts });

        using Raster<Rgba8> first = packaged.Rasterize<Rgba8>();
        using Raster<Rgba8> second = given.Rasterize<Rgba8>();
        Assert.Empty(packaged.Warnings);
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                Assert.Equal(second.GetPixel(x, y), first.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void ABrokenPackagedFontIsWarnedOf()
    {
        LottieAnimation animation = Load(Zip(File("a/one.json", Json("")), ("f/Mine.ttf", Bytes("not a font"))));

        Assert.Equal("Lottie.Unsupported", Assert.Single(animation.Warnings).Id);
    }

    [Fact]
    public void LayersThatShareASlotsKeyframesReadThemOnce()
    {
        string keys = string.Join(",", Enumerable.Range(0, 2000).Select(i => "{\"t\":" + i + ",\"s\":[0,0,1]}"));
        string layers = string.Join(",", Enumerable.Repeat(Square(Fill(Red, "main")), 2000));
        string json = Json(layers, "\"slots\":{\"main\":{\"p\":{\"a\":1,\"k\":[" + keys + "]}}},");

        long before = GC.GetAllocatedBytesForCurrentThread();
        LottieAnimation animation = Load(Bytes(json));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Read anew for every layer, the keys alone would take some 500 MB.
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes");
        Assert.Equal(new Rgba8(0, 0, 255, 255), Middle(animation));
    }

    [Fact]
    public void MergingALongTextIntoManyLayersStops()
    {
        string layer = "{\"ty\":5,\"ip\":0,\"op\":10,\"ks\":{},\"t\":{\"d\":{\"sid\":\"t\",\"k\":[{\"t\":0,\"s\":" + Document + "}]},\"a\":[]}}";
        string rule = "{\"id\":\"t\",\"type\":\"Text\",\"value\":{\"text\":\"" + new string('a', 100_000) + "\"}}";

        LottieAnimation animation = Load(Themed(rule, Json(string.Join(",", Enumerable.Repeat(layer, 1000)))), new LottieLoadOptions { ThemeId = "dark" });

        Assert.Contains(animation.Warnings, w => w.Id == "Lottie.Theme");
    }
}
