using System.Buffers;
using System.Text;

using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>What effects and loops hold to: the memory of layers, values that stay finite, and what reaches past the picture.</summary>
public class LottieBoundsTests
{
    private static string Value(string value) => $$$$"""{"a":0,"k":{{{{value}}}}}""";

    private static string Effect(string name, params string?[] values) =>
        "{\"mn\":\"" + name + "\",\"ty\":5,\"en\":1,\"ef\":[" + string.Join(",", values.Select(v => v is null ? "{}" : "{\"v\":" + Value(v) + "}")) + "]}";

    private static string Numbered(int type, params string?[] values) =>
        "{\"ty\":" + type + ",\"en\":1,\"ef\":[" + string.Join(",", values.Select(v => v is null ? "{}" : "{\"v\":" + Value(v) + "}")) + "]}";

    private static string Shadow(int direction, int distance, int softness = 0, int only = 0) =>
        Effect("ADBE Drop Shadow", "[0,0,0,1]", "255", $"{direction}", $"{distance}", $"{softness}", $"{only}");

    private static string Blur(int blurriness) => Effect("ADBE Gaussian Blur 2", $"{blurriness}", "1", "0");

    private static string Solid(string effects, int x = 0, int y = 0, int width = 40, int height = 40, string transform = "", string more = "") =>
        $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":{{{{width}}}},"sh":{{{{height}}}},"sc":"#ff0000","ks":{"p":{{{{Value($"[{x},{y}]")}}}}{{{{transform}}}}},"ef":[{{{{effects}}}}]{{{{more}}}}}""";

    private static string Anim(string layers, string extra = "", int width = 100, int height = 100) =>
        $$$$"""{"v":"5.7.0","w":{{{{width}}}},"h":{{{{height}}}},"fr":10,"ip":0,"op":100,"layers":[{{{{layers}}}}]{{{{extra}}}}}""";

    private static LottieAnimation Load(string json) => LottieAnimation.Load(Encoding.UTF8.GetBytes(json));

    private static LottieRenderOptions Guarded() => new() { Context = new EgamiContext { Memory = new Counting() } };

    private static Raster<Rgba8> Draw(string json, int frame = 0) => Load(json).Rasterize<Rgba8>(TimeSpan.FromSeconds(frame / 10.0));

    private static string List(int count, Func<int, string> item) => string.Join(",", Enumerable.Range(0, count).Select(item));

    // The pixel memory a render asks for, in bytes, all rents together.
    private sealed class Counting : IPixelMemorySource
    {
        private long _taken;

        public long Taken => Interlocked.Read(ref _taken);

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            // A render that runs away stops here, before it takes the machine's memory.
            if (Interlocked.Add(ref _taken, byteLength) > 1L << 30)
            {
                throw new InvalidOperationException("The render asked for more than 1 GB of pixels.");
            }

            return PooledPixelMemorySource.Shared.Allocate(byteLength, clear);
        }
    }

    [Theory]
    [InlineData(-50, 10, 90, 30, 30)]
    [InlineData(120, 10, 270, 70, 30)]
    [InlineData(10, -50, 180, 30, 30)]
    public void AShadowOfWhatLiesOutsideThePictureShows(int x, int y, int direction, int shadowX, int shadowY)
    {
        using Raster<Rgba8> raster = Draw(Anim(Solid(Shadow(direction, 60), x, y)));

        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(shadowX, shadowY));
    }

    [Fact]
    public void AShadowOfWhatLiesOutsideShowsThroughALaterEffectAndAPrecomposition()
    {
        string tint = Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "1");
        using Raster<Rgba8> later = Draw(Anim(Solid(Shadow(90, 60) + "," + tint, -50, 10)));
        using Raster<Rgba8> inside = Draw(Anim(
            """{"ty":0,"refId":"c","w":100,"h":100,"ip":0,"op":100,"st":0,"ks":{},"ef":[""" + tint + "]}",
            ",\"assets\":[{\"id\":\"c\",\"layers\":[" + Solid(Shadow(90, 60), -50, 10) + "]}]"));

        Assert.Equal(new Rgba8(0, 0, 255, 255), later.GetPixel(30, 30));
        Assert.Equal(new Rgba8(0, 0, 255, 255), inside.GetPixel(30, 30));
    }

    [Theory]
    [InlineData(135)]
    [InlineData(45)]
    public void AShadowThrownFarOffTakesNoMoreMemoryThanANearOne(int direction)
    {
        LottieAnimation far = Load(Anim(Solid(Shadow(direction, 9000, only: 0))));
        Counting memory = new();
        using Raster<Rgba8> raster = far.Rasterize<Rgba8>(TimeSpan.Zero, new LottieRenderOptions { Context = new EgamiContext { Memory = memory } });

        Assert.Equal(255, raster.GetPixel(20, 20).R);
        Assert.Equal(0, raster.GetPixel(70, 70).A);
        Assert.InRange(memory.Taken, 1, 4 << 20);
    }

    [Fact]
    public void AShadowAloneThrownFarOffLeavesNothing()
    {
        using Raster<Rgba8> raster = Draw(Anim(Solid(Shadow(135, 9000, only: 1))));

        Assert.Equal(0, raster.GetPixel(20, 20).A);
    }

    [Theory]
    [InlineData(16, 1000)]
    [InlineData(32, 1000)]
    public void BlursThatWouldGrowALayerPastWhatItMayHoldAreRefused(int blurs, int blurriness)
    {
        LottieAnimation animation = Load(Anim(Solid(List(blurs, _ => Blur(blurriness)))));
        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero, Guarded()));
        Assert.Equal("MaxOpenLayerPixels", thrown.LimitName);
    }

    [Fact]
    public void LayersOpenAtOnceAreLimitedTogether()
    {
        string half = Effect("ADBE Geometry2", "[0,0]", "[0,0]", "0", "100", "100", "0", "0", "0", "99");
        string effects = List(32, _ => half);
        string assets = List(8, i => $$$$"""{"id":"c{{{{i}}}}","layers":[{"ty":0,"refId":"c{{{{i + 1}}}}","w":1024,"h":1024,"ip":0,"op":100,"st":0,"ks":{},"ef":[{{{{effects}}}}]}]}""")
            + ",{\"id\":\"c8\",\"layers\":[" + Solid("") + "]}";
        LottieAnimation animation = Load(Anim(
            """{"ty":0,"refId":"c0","w":1024,"h":1024,"ip":0,"op":100,"st":0,"ks":{}}""", ",\"assets\":[" + assets + "]", 1024, 1024));

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero, Guarded()));
        Assert.Equal("MaxOpenLayerPixels", thrown.LimitName);
    }

    // 100,000 times over. Seven of these, one in another, are still a number; eight are not.
    private const string Huge = """{"a":0,"k":[1e7,1e7]}""";
    private const string Box = """{"ty":"rc","p":{"a":0,"k":[50,50]},"s":{"a":0,"k":[10,10]},"r":{"a":0,"k":0}},{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}}""";

    private static string Group(string items, int deep = 1)
        => deep == 0 ? items : $$$$"""{"ty":"gr","it":[{{{{Group(items, deep - 1)}}}},{"ty":"tr","s":{{{{Huge}}}}}]}""";

    private static string Copies(int count) => $$$$"""{"ty":"rp","c":{"a":0,"k":{{{{count}}}}},"tr":{"s":{{{{Huge}}}}}}""";

    private static string Shapes(string items, string more = "") => $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{}{{{{more}}}},"shapes":[{{{{items}}}}]}""";

    // Null layers 1 to count, each the next one's parent and each scaled.
    private static string Parents(int count)
        => List(count, i => $$$$"""{"ty":3,"ind":{{{{i + 1}}}},{{{{(i == 0 ? "" : $"\"parent\":{i},")}}}}"ip":0,"op":100,"st":0,"ks":{"s":{{{{Huge}}}}}}""");

    public static TheoryData<string> ShapesScaledPastAnyNumber() => new()
    {
        Shapes(Group(Box, 8)),
        Shapes(Group(Box, 1), ",\"parent\":7") + "," + Parents(7),
        Shapes(Group(Box + "," + Copies(8), 2)),
        Shapes(Box + "," + Copies(8) + "," + Copies(8)),

        // The style outside the groups and repeaters, which then shape the outline it paints.
        Shapes(Group("""{"ty":"rc","p":{"a":0,"k":[50,50]},"s":{"a":0,"k":[10,10]},"r":{"a":0,"k":0}}""", 8) + """,{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}}"""),
        Shapes(Group("""{"ty":"rc","p":{"a":0,"k":[50,50]},"s":{"a":0,"k":[10,10]},"r":{"a":0,"k":0}},""" + Copies(8), 2) + """,{"ty":"st","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100},"w":{"a":0,"k":2}}"""),

        // A Transform effect's scale on top of the layer's place, which its parents have scaled.
        Shapes(Box, ",\"parent\":7,\"ef\":[" + Effect("ADBE Geometry2", "[0,0]", "[0,0]", "0", "10000000", "10000000", "0", "0", "0", "100") + "]") + "," + Parents(7),
    };

    [Theory]
    [MemberData(nameof(ShapesScaledPastAnyNumber))]
    public void ShapesScaledPastAnyNumberAreLeftOut(string shapes)
    {
        using Raster<Rgba8> raster = Draw(Anim(shapes + "," + Solid("")));

        Assert.Equal(255, raster.GetPixel(20, 20).A);
    }

    [Fact]
    public void ALetterScaledPastAnyNumberIsLeftOut()
    {
        string text = $$$$"""
            {"ty":5,"parent":7,"ip":0,"op":100,"st":0,"ks":{},"t":{"d":{"k":[{"t":0,"s":{"t":"a","s":10,"f":"T","fc":[0,0,0]}}]},
             "a":[{"s":{"s":{"a":0,"k":0},"e":{"a":0,"k":100}},"a":{"s":{{{{Huge}}}}}}]}}
            """;
        string glyph = """{"ty":"gr","it":[{"ty":"sh","ks":{"a":0,"k":{"c":true,"v":[[0,0],[50,0],[50,-50]],"i":[[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0]]}}}]}""";
        string fonts = $$$$""","fonts":{"list":[{"fName":"T","fFamily":"Test","fStyle":"Regular","ascent":70}]},"chars":[{"ch":"a","size":100,"style":"Regular","fFamily":"Test","w":50,"data":{"shapes":[{{{{glyph}}}}]}}]""";

        using Raster<Rgba8> raster = Draw(Anim(text + "," + Parents(7) + "," + Solid(""), fonts));

        Assert.Equal(255, raster.GetPixel(20, 20).A);
    }

    // A precomposition of 40 by 40 layer pixels at (x, y), with the given effects.
    private static string Inside(string layers, string effects, int x, int y)
        => $$$$"""{"ty":0,"refId":"p","w":40,"h":40,"ip":0,"op":100,"st":0,"ks":{"p":{"a":0,"k":[{{{{x}}}},{{{{y}}}}]}},"ef":[{{{{effects}}}}]}""";

    private static string Precomposition(string layers) => $$$$""","assets":[{"id":"p","layers":[{{{{layers}}}}]}]""";

    [Theory]
    [InlineData(-50)]
    [InlineData(-20)]
    public void ALayerWithItsOwnEffectCastsItsPrecompositionsShadowFromOutside(int x)
    {
        string fill = Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "1");
        using Raster<Rgba8> raster = Draw(Anim(Inside("", Shadow(90, 60), x, 30), Precomposition(Solid(fill))));

        // The shadow is the square 60 to the right of the precomposition, all of it.
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(x + 62, 50));
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(x + 98, 50));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AShadowThrownFarOffBesideAnotherStepDoesNotRefuseThePicture(int shadows)
    {
        string far = List(shadows, _ => Shadow(135, 9000));
        string effects = (shadows == 1 ? Blur(20) + "," : "") + far;

        using Raster<Rgba8> raster = Draw(Anim(Solid(effects, width: 512, height: 512), width: 512, height: 512));

        Assert.Equal(255, raster.GetPixel(256, 256).A);
    }

    [Fact]
    public void AShadowsWorkingMemoryCountsTowardTheLayerLimit()
    {
        // The content lies 3000 pixels up and left of the picture it shadows: the layer is 3100 across, the buffer 9100.
        LottieAnimation animation = Load(Anim(Solid(Shadow(135, 4243), -3000, -3000)));

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero, Guarded()));
        Assert.Equal("MaxOpenLayerPixels", thrown.LimitName);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void LayersInsideAShadowedLayerCountAtItsSize()
    {
        // The shadowed layer is 2100 pixels square; each of the 950 see-through layers inside it works over all of it.
        string inner = List(950, _ => """{"ty":4,"ip":0,"op":100,"st":0,"ks":{"o":{"a":0,"k":50}},"shapes":[{"ty":"rc","p":{"a":0,"k":[2,2]},"s":{"a":0,"k":[4,4]},"r":{"a":0,"k":0}},{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}}]}""");
        string outer = """{"ty":0,"refId":"p","w":2100,"h":2100,"ip":0,"op":100,"st":0,"ks":{"p":{"a":0,"k":[-2000,-2000]}},"ef":[""" + Shadow(135, 2828) + "]}";
        LottieAnimation animation = Load(Anim(outer, Precomposition(inner)));

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero));
        Assert.Equal("MaxLayerPixels", thrown.LimitName);
    }

    [Fact]
    public void ACyclingPositionFacesForwardJustBeforeItStartsAgain()
    {
        string move = """{"a":1,"k":[{"t":0,"s":[10,20]},{"t":10,"s":[50,20]}],"x":"loopOut('cycle')"}""";
        string bar = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":30,"sh":4,"sc":"#ff0000","ao":1,"ks":{"a":{{{{Value("[0,2]")}}}},"p":{{{{move}}}}}}""";
        using Raster<Rgba8> raster = Load(Anim(bar)).Rasterize<Rgba8>(TimeSpan.FromSeconds(1.9995));

        Assert.Equal(255, raster.GetPixel(65, 20).A);
        Assert.Equal(0, raster.GetPixel(35, 20).A);
    }

    [Fact]
    public void APingPongingPositionFacesBackAsItEasesIntoItsStart()
    {
        string move = """{"a":1,"k":[{"t":0,"s":[50,20],"o":{"x":0.9,"y":0},"i":{"x":1,"y":1}},{"t":10,"s":[90,20]}],"x":"loopOut('pingpong')"}""";
        string bar = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":30,"sh":4,"sc":"#ff0000","ao":1,"ks":{"a":{{{{Value("[0,2]")}}}},"p":{{{{move}}}}}}""";
        using Raster<Rgba8> raster = Load(Anim(bar)).Rasterize<Rgba8>(TimeSpan.FromSeconds(1.99));

        Assert.Equal(255, raster.GetPixel(35, 20).A);
        Assert.Equal(0, raster.GetPixel(65, 20).A);
    }

    [Fact]
    public void ManyLayersWithEffectsOneAfterAnotherDraw()
    {
        string fill = Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "1");
        using Raster<Rgba8> raster = Draw(Anim(List(60, _ => Solid(fill, width: 100, height: 100, transform: ",\"o\":" + Value("50"))), width: 2048, height: 2048));

        Assert.Equal(255, raster.GetPixel(50, 50).B);
    }

    [Fact]
    public void ManySmallLayersWithAnEffectDrawOnALargePicture()
    {
        string fill = Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "1");
        using Raster<Rgba8> raster = Draw(Anim(List(60, _ => Solid(fill)), width: 4096, height: 4096));

        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.GetPixel(20, 20));
    }

    [Theory]
    [InlineData(8, "10000000")]
    [InlineData(32, "100000000")]
    public void EffectsWhoseScalesMultiplyPastAllNumbersShowNothing(int effects, string scale)
    {
        string huge = Effect("ADBE Geometry2", "[0,0]", "[0,0]", "0", scale, scale, "0", "0", "0", "100");
        using Raster<Rgba8> raster = Draw(Anim(Solid(List(effects, _ => huge))));

        Assert.Equal(0, raster.GetPixel(20, 20).A);
    }

    [Theory]
    [InlineData("1e-35")]
    [InlineData("1e-4")]
    public void ALoopOverAlmostNoTimeKeepsTheKeyframesValue(string end)
    {
        string width = $$$$"""{"a":1,"k":[{"t":0,"s":[1]},{"t":{{{{end}}}},"s":[10]}],"x":"loopOut('offset')"}""";
        string stroke = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{},"shapes":[{"ty":"rc","p":{{{{Value("[50,50]")}}}},"s":{{{{Value("[40,40]")}}}},"r":{{{{Value("0")}}}}},{"ty":"st","c":{{{{Value("[0,0,0,1]")}}}},"o":{{{{Value("100")}}}},"w":{{{{width}}}}}]}""";
        using Raster<Rgba8> raster = Draw(Anim(stroke), 1);

        Assert.Equal(255, raster.GetPixel(30, 50).A);
        Assert.Equal(0, raster.GetPixel(50, 50).A);
    }

    [Fact]
    public void ContinueAfterAHeldValueStaysWhereItIs()
    {
        string position = """{"a":1,"k":[{"t":0,"s":[10,10],"h":1},{"t":10,"s":[30,10]}],"x":"loopOut('continue')"}""";
        string solid = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":20,"sh":20,"sc":"#ff0000","ks":{"p":{{{{position}}}}}}""";
        using Raster<Rgba8> raster = Draw(Anim(solid), 20);

        Assert.Equal(255, raster.GetPixel(40, 20).A);
    }

    // A bar 30 long and 4 wide goes right for a second, then down for one, and repeats: it lies along the way it goes.
    [Theory]
    [InlineData("cycle", 25, 30, 20, true)]
    [InlineData("offset", 25, 70, 60, true)]
    [InlineData("offset", 35, 90, 80, false)]
    [InlineData("continue", 25, 50, 80, false)]
    public void ALoopedPositionFacesTheWayItGoes(string loop, int frame, int x, int y, bool flat)
    {
        string move = $$$$"""{"a":1,"k":[{"t":0,"s":[10,20]},{"t":10,"s":[50,20]},{"t":20,"s":[50,60]}],"x":"loopOut('{{{{loop}}}}')"}""";
        string solid = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":30,"sh":4,"sc":"#ff0000","ao":1,"ks":{"a":{{{{Value("[15,2]")}}}},"p":{{{{move}}}}}}""";
        using Raster<Rgba8> raster = Draw(Anim(solid, width: 200, height: 200), frame);

        Assert.Equal(255, raster.GetPixel(x + (flat ? 12 : 0), y + (flat ? 0 : 12)).A);
        Assert.Equal(0, raster.GetPixel(x + (flat ? 0 : 12), y + (flat ? 12 : 0)).A);
    }

    [Fact]
    public void AOneWayBlurTurnsWithItsLayer()
    {
        // Across the layer, which is turned a quarter: up and down on the picture.
        string across = Effect("ADBE Gaussian Blur 2", "20", "2", "0");
        using Raster<Rgba8> raster = Draw(Anim(Solid(across, 70, 30, transform: ",\"r\":" + Value("90"))));

        Assert.InRange(raster.GetPixel(50, 27).A, 20, 235);
        Assert.Equal(0, raster.GetPixel(27, 50).A);
    }

    [Theory]
    [InlineData(26)]
    [InlineData(35)]
    public void AnEffectGivenByItsNumberAloneIsDrawn(int type)
    {
        string effect = type == 26
            ? Numbered(26, "100", "0", "[20,20]", "1", "0")
            : Numbered(35, "[0,0]", "[50,0]", "0", "100", "100", "0", "0", "0", "100");
        LottieAnimation animation = Load(Anim(Solid(effect)));
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        Assert.Empty(animation.Warnings);
        Assert.Equal(0, raster.GetPixel(20, 20).A);
    }

    [Fact]
    public void LoopsThatCannotBePlayedAreSaidToBeLeftOut()
    {
        string shape = """{"i":[[0,0],[0,0]],"o":[[0,0],[0,0]],"v":[[0,0],[10,10]],"c":false}""";
        string path = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{},"shapes":[{"ty":"sh","ks":{"a":1,"k":[{"t":0,"s":[{{{{shape}}}}]},{"t":10,"s":[{{{{shape}}}}]}],"x":"loopOut('offset')"}}]}""";
        string text = """{"ty":5,"ip":0,"op":100,"st":0,"ks":{},"t":{"d":{"k":[{"t":0,"s":{"t":"a","s":10,"f":"x","fc":[0,0,0]}}],"x":"loopOut('cycle')"},"a":[]}}""";

        Assert.Contains(Load(Anim(path)).Warnings, w => w.Id == "Lottie.Expression");
        Assert.Contains(Load(Anim(text)).Warnings, w => w.Id == "Lottie.Expression");
        Assert.DoesNotContain(Load(Anim(path.Replace("offset", "cycle"))).Warnings, w => w.Id == "Lottie.Expression");
    }
}
