using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>Text layers: the file's own character outlines, fonts, and the animators that change letters one by one.</summary>
public class LottieTextTests
{
    // A character "M" that is a square 60 wide and 70 high on the baseline, at the size of 100 its outline is given at; "I"
    // is half as wide. Both advance by 10 more than their width.
    private static readonly string Chars = "\"fonts\":{\"list\":[{\"fName\":\"T\",\"fFamily\":\"Test\",\"fStyle\":\"Regular\",\"ascent\":70}]},\"chars\":["
        + Char("M", 70, Box(0, 60)) + "," + Char("I", 40, Box(0, 30)) + "]";

    private static string Box(double left, double right) =>
        "{\"ty\":\"gr\",\"it\":[{\"ty\":\"sh\",\"ks\":{\"a\":0,\"k\":{\"c\":true,\"v\":" + FormattableString.Invariant($"[[{left},0],[{right},0],[{right},-70],[{left},-70]]")
        + ",\"i\":[[0,0],[0,0],[0,0],[0,0]],\"o\":[[0,0],[0,0],[0,0],[0,0]]}}}]}";

    private static string Char(string character, int width, string shapes) =>
        "{\"ch\":\"" + character + "\",\"size\":100,\"style\":\"Regular\",\"fFamily\":\"Test\",\"w\":" + width + ",\"data\":{\"shapes\":[" + shapes + "]}}";

    private static string Value(string value) => $$"""{"a":0,"k":{{value}}}""";

    private static string Document(string text, string extra = "") =>
        $$"""{"s":100,"f":"T","t":"{{text}}","fc":[1,0,0]{{(extra.Length > 0 ? "," + extra : "")}}}""";

    // A text layer whose origin is at (10, y).
    private static string Layer(string document, string animators = "", string more = "", int y = 80) =>
        "{\"ty\":5,\"ip\":0,\"op\":10,\"st\":0,\"ks\":{\"p\":" + Value($"[10,{y}]") + "},\"t\":{\"d\":{\"k\":[{\"t\":0,\"s\":" + document + "}]},\"a\":[" + animators + "]"
        + (more.Length > 0 ? "," + more : "") + "}}";

    private static LottieAnimation Load(string layer, LottieLoadOptions? options = null, string? assets = null) => LottieAnimation.Load(
        Encoding.UTF8.GetBytes($$"""{"v":"5.7.0","w":200,"h":200,"fr":10,"ip":0,"op":10,{{assets ?? Chars}},"layers":[{{layer}}]}"""), options);

    private static Raster<Rgba8> Draw(string layer) => Load(layer).Rasterize<Rgba8>();

    private static bool Red(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, y) is { R: > 240, G: < 15, B: < 15, A: > 240 };

    private static bool Clear(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, y).A < 15;

    // An animator of the given properties over a range of letters.
    private static string Animator(string properties, double start = 0, double end = 100, string selector = "") =>
        "{\"s\":{\"t\":0,\"s\":" + Value($"{start}") + ",\"e\":" + Value($"{end}") + (selector.Length > 0 ? "," + selector : "") + "},\"a\":{" + properties + "}}";

    [Fact]
    public void LettersAreDrawnWithTheFilesOutlinesOnTheBaseline()
    {
        LottieAnimation animation = Load(Layer(Document("MI")));
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        Assert.Empty(animation.Warnings);
        Assert.True(Red(raster, 40, 45));
        Assert.True(Red(raster, 95, 45));
        Assert.True(Clear(raster, 75, 45));
        Assert.True(Clear(raster, 115, 45));
        Assert.True(Clear(raster, 40, 85));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 30)]
    [InlineData(2, 65)]
    public void PointTextIsJustifiedAboutItsOrigin(int justify, int left)
    {
        // One "M", 60 wide and advancing 70, at an origin of 100: left, right and centre.
        using Raster<Rgba8> raster = Draw(Layer(Document("M", "\"j\":" + justify)).Replace("[10,80]", "[100,80]", StringComparison.Ordinal));

        Assert.True(Red(raster, left + 2, 45));
        Assert.True(Red(raster, left + 57, 45));
        Assert.True(Clear(raster, left - 3, 45));
        Assert.True(Clear(raster, left + 63, 45));
    }

    [Fact]
    public void LinesTrackingAndBaselineShiftMoveLetters()
    {
        using Raster<Rgba8> lines = Draw(Layer(Document("M\\rM", "\"lh\":90")));
        Assert.True(Red(lines, 40, 45));
        Assert.True(Red(lines, 40, 135));

        using Raster<Rgba8> tracked = Draw(Layer(Document("MM", "\"tr\":300")));
        Assert.True(Clear(tracked, 85, 45));
        Assert.True(Red(tracked, 115, 45));

        using Raster<Rgba8> shifted = Draw(Layer(Document("M", "\"ls\":20")));
        Assert.True(Red(shifted, 40, 0));
        Assert.True(Clear(shifted, 40, 65));
    }

    [Fact]
    public void BoxTextWrapsAtSpaces()
    {
        // A box 150 wide holds "M M" on two lines; its first baseline is the ascent below its top.
        using Raster<Rgba8> raster = Draw(Layer(Document("MM MM", "\"sz\":[150,200],\"ps\":[0,-80],\"lh\":100")));

        Assert.True(Red(raster, 40, 40));
        Assert.True(Red(raster, 110, 40));
        Assert.True(Red(raster, 40, 140));
        Assert.True(Red(raster, 110, 140));
        Assert.True(Clear(raster, 180, 40));
    }

    [Fact]
    public void AStrokeGoesOverOrUnderTheFill()
    {
        using Raster<Rgba8> over = Draw(Layer(Document("M", "\"sc\":[0,0,1],\"sw\":10,\"of\":true")));
        using Raster<Rgba8> under = Draw(Layer(Document("M", "\"sc\":[0,0,1],\"sw\":10,\"of\":false")));

        Assert.False(Red(over, 12, 45));
        Assert.True(Red(under, 12, 45));
        Assert.False(Clear(under, 7, 45));
    }

    [Fact]
    public void AnAnimatorMovesColoursAndFadesTheLettersItsRangeHolds()
    {
        // The second half of "MM" moves down and turns blue.
        string animator = Animator("\"p\":" + Value("[0,50]") + ",\"fc\":" + Value("[0,0,1]"), 50);
        using Raster<Rgba8> raster = Draw(Layer(Document("MM"), animator));

        Assert.True(Red(raster, 40, 45));
        Assert.True(Clear(raster, 110, 25));
        Assert.True(raster.GetPixel(110, 95) is { B: > 240, R: < 15, A: > 240 });

        using Raster<Rgba8> faded = Draw(Layer(Document("MM"), Animator("\"o\":" + Value("0"), 0, 50)));
        Assert.True(Clear(faded, 40, 45));
        Assert.True(Red(faded, 110, 45));
    }

    [Theory]
    [InlineData(1, 100, 100, 100, 100)]
    [InlineData(2, 12.5, 37.5, 62.5, 87.5)]
    [InlineData(3, 87.5, 62.5, 37.5, 12.5)]
    [InlineData(4, 25, 75, 75, 25)]
    [InlineData(5, 66, 97, 97, 66)]
    [InlineData(6, 15, 85, 85, 15)]
    public void TheRangesShapeSaysHowMuchEachLetterTakes(int shape, double first, double second, double third, double fourth)
    {
        // Four letters pushed down by up to 100, each as far as the shape says at its middle.
        string animator = Animator("\"p\":" + Value("[0,100]"), selector: "\"sh\":" + shape);
        using Raster<Rgba8> raster = Draw(Layer(Document("IIII"), animator));

        double[] expected = [first, second, third, fourth];
        for (int letter = 0; letter < expected.Length; letter++)
        {
            int bottom = raster.Height - 1;
            while (bottom > 0 && raster.GetPixel(25 + (letter * 40), bottom).A < 128)
            {
                bottom--;
            }

            Assert.InRange(bottom + 1 - 80, expected[letter] - 1.5, expected[letter] + 1.5);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ARangeCountsCharactersWordsOrLines(int based)
    {
        // The first one of them moves down: a letter, a letter past a space, a word or a line.
        string animator = Animator("\"p\":" + Value("[0,100]"), 0, 1, "\"b\":" + based + ",\"r\":2");
        using Raster<Rgba8> raster = Draw(Layer(Document("II I\\rI", "\"lh\":75"), animator, y: 75));

        Assert.True(Red(raster, 20, 150));
        Assert.Equal(based >= 3, Red(raster, 60, 150));
        Assert.Equal(based == 4, Red(raster, 140, 150));
    }

    [Fact]
    public void ScaleTurnAndSkewAreAboutEachLettersBaselineMiddle()
    {
        using Raster<Rgba8> small = Draw(Layer(Document("M"), Animator("\"s\":" + Value("[50,50]"))));
        Assert.True(Red(small, 40, 60));
        Assert.True(Clear(small, 15, 60));
        Assert.True(Clear(small, 40, 30));

        using Raster<Rgba8> turned = Draw(Layer(Document("M"), Animator("\"r\":" + Value("180"))));
        Assert.True(Red(turned, 40, 110));
        Assert.True(Clear(turned, 40, 45));

        using Raster<Rgba8> anchored = Draw(Layer(Document("M"), Animator("\"a\":" + Value("[-20,0]"))));
        Assert.True(Red(anchored, 80, 45));
        Assert.True(Clear(anchored, 20, 45));
    }

    [Fact]
    public void AnimatorsChangeStrokeAndTracking()
    {
        using Raster<Rgba8> wide = Draw(Layer(Document("M", "\"sc\":[0,0,1],\"sw\":2,\"of\":true"), Animator("\"sw\":" + Value("20") + ",\"sc\":" + Value("[0,1,0]"))));
        Assert.True(wide.GetPixel(2, 45) is { G: > 240, A: > 240 });

        using Raster<Rgba8> apart = Draw(Layer(Document("MM"), Animator("\"t\":" + Value("40"))));
        Assert.True(Clear(apart, 90, 45));
        Assert.True(Red(apart, 170, 45));
    }

    [Theory]
    [InlineData("\"fh\":{\"a\":0,\"k\":120}", 0, 255, 0)]
    [InlineData("\"fs\":{\"a\":0,\"k\":-100}", 255, 255, 255)]
    [InlineData("\"fb\":{\"a\":0,\"k\":-100}", 0, 0, 0)]
    public void AnimatorsShiftTheFillsHueSaturationAndBrightness(string property, int r, int g, int b)
    {
        using Raster<Rgba8> raster = Draw(Layer(Document("M"), Animator(property)));

        Assert.Equal(new Rgba8((byte)r, (byte)g, (byte)b, 255), raster.GetPixel(40, 45));
    }

    [Fact]
    public void ARandomOrderIsTheSameEveryTime()
    {
        string layer = Layer(Document("IIII"), Animator("\"p\":" + Value("[0,100]"), 0, 50, "\"rn\":1"));
        using Raster<Rgba8> first = Draw(layer);
        using Raster<Rgba8> again = Draw(layer);

        int moved = 0;
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(first.GetPixel(20 + (i * 40), 90), again.GetPixel(20 + (i * 40), 90));
            moved += Red(first, 20 + (i * 40), 150) ? 1 : 0;
        }

        Assert.Equal(2, moved);
    }

    [Fact]
    public void TheTextOfTheMomentIsDrawn()
    {
        string layer = """{"ty":5,"ip":0,"op":10,"st":0,"ks":{"p":{"a":0,"k":[10,80]}},"t":{"d":{"k":[{"t":0,"s":""" + Document("I") + """},{"t":5,"s":""" + Document("M") + "}]}}}";
        LottieAnimation animation = Load(layer);

        using Raster<Rgba8> before = animation.Rasterize<Rgba8>();
        using Raster<Rgba8> after = animation.Rasterize<Rgba8>(TimeSpan.FromSeconds(0.6));
        Assert.True(Clear(before, 55, 45));
        Assert.True(Red(after, 55, 45));
    }

    [Fact]
    public void TextWithoutOutlinesIsSetInTheAppsFonts()
    {
        FontCollection fonts = new();
        fonts.AddFile(Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf"));
        string assets = "\"fonts\":{\"list\":[{\"fName\":\"T\",\"fFamily\":\"Noto Sans\",\"fStyle\":\"Regular\",\"ascent\":70}]}";
        LottieAnimation animation = Load(Layer(Document("HH H")), new LottieLoadOptions { Fonts = fonts }, assets);
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        // The capitals stand on the baseline, about 71 high, each 74 wide: two stems and a bar.
        Assert.True(Red(raster, 22, 60));
        Assert.True(Red(raster, 96, 60));
        Assert.True(Red(raster, 46, 44));
        Assert.True(Clear(raster, 46, 20));
        Assert.True(Clear(raster, 46, 95));
    }

    [Fact]
    public void CharactersFromPicturesAndTextOnAPathAreWarnings()
    {
        string assets = "\"chars\":[{\"ch\":\"M\",\"t\":1,\"w\":50,\"data\":{}}]";
        LottieAnimation animation = Load(Layer(Document("M"), more: "\"p\":{\"m\":0}"), assets: assets);

        Assert.Equal(2, animation.Warnings.Count);
    }

    [Fact]
    public void TooMuchTextThrows()
    {
        LottieAnimation animation = Load(Layer(Document(new string('M', 20_000))));

        Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>());
    }

    [Fact]
    public void CopiesOfOutlinesMovedPastTheWidthAreDropped()
    {
        // Old exporters wrote a character twice, its tangents as points the one time, and the other copy a width further on.
        string absolute = """{"ty":"gr","it":[{"ty":"sh","ks":{"a":0,"k":{"c":true,"v":[[5,0],[60,0],[60,-70],[5,-70]],"i":[[5,0],[60,0],[60,-70],[5,-70]],"o":[[5,0],[60,0],[60,-70],[5,-70]]}}}]}""";
        string copy = Box(75, 130);
        string assets = "\"fonts\":{\"list\":[{\"fName\":\"T\",\"fFamily\":\"Test\",\"fStyle\":\"Regular\"}]},\"chars\":[" + Char("M", 70, absolute + "," + copy) + "]";
        using Raster<Rgba8> raster = Load(Layer(Document("M")), assets: assets).Rasterize<Rgba8>();

        Assert.True(Red(raster, 40, 45));
        Assert.True(Clear(raster, 100, 45));
        Assert.True(Clear(raster, 5, 45));
    }
}
