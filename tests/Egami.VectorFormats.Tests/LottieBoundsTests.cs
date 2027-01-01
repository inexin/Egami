using System.Buffers;
using System.Text;

using Egami.Colors;
using Egami.Drawing;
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
        // The shadowed layer is about 2000 pixels square; each of the 1050 see-through layers inside it works over all of it.
        string inner = List(1050, _ => """{"ty":4,"ip":0,"op":100,"st":0,"ks":{"o":{"a":0,"k":50}},"shapes":[{"ty":"rc","p":{"a":0,"k":[2,2]},"s":{"a":0,"k":[4,4]},"r":{"a":0,"k":0}},{"ty":"fl","c":{"a":0,"k":[1,0,0]},"o":{"a":0,"k":100}}]}""");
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
    public void AnAxisThatHasArrivedDoesNotTurnAPositionSplitByAxis()
    {
        // Across until frame 10, down from frame 5 to frame 50, slowing to a stop: at its end it still faces down.
        string x = """{"a":1,"k":[{"t":0,"s":[20]},{"t":10,"s":[100]}]}""";
        string y = """{"a":1,"k":[{"t":5,"s":[20],"o":{"x":0,"y":0},"i":{"x":0,"y":1}},{"t":50,"s":[150]}]}""";
        string solid = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":30,"sh":4,"sc":"#ff0000","ao":1,"ks":{"a":{{{{Value("[15,2]")}}}},"p":{"s":true,"x":{{{{x}}}},"y":{{{{y}}}}}}}""";
        using Raster<Rgba8> raster = Draw(Anim(solid, width: 200, height: 200), 60);

        Assert.Equal(255, raster.GetPixel(100, 162).A);
        Assert.Equal(0, raster.GetPixel(112, 150).A);
    }

    [Fact]
    public void AnAxisThatJumpsAtItsLastKeyframeDoesNotTurnAPositionThatEases()
    {
        // Across, slowing to a stop at frame 10, where the other axis jumps from where it held.
        string x = """{"a":1,"k":[{"t":0,"s":[20],"o":{"x":0,"y":0},"i":{"x":0,"y":1}},{"t":10,"s":[100]}]}""";
        string y = """{"a":1,"k":[{"t":0,"s":[50],"h":1},{"t":10,"s":[150]}]}""";
        string solid = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":30,"sh":4,"sc":"#ff0000","ao":1,"ks":{"a":{{{{Value("[15,2]")}}}},"p":{"s":true,"x":{{{{x}}}},"y":{{{{y}}}}}}}""";
        using Raster<Rgba8> raster = Draw(Anim(solid, width: 200, height: 200), 10);

        Assert.Equal(255, raster.GetPixel(112, 150).A);
        Assert.Equal(0, raster.GetPixel(100, 162).A);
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

    // A matte source with an effect of its own, and the layer it shapes.
    private static string Matted(string more = "") =>
        Solid(Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "1"), more: ",\"td\":1") + "," + Solid("", more: ",\"tt\":1" + more);

    private static string Nested(string id, int width, int height, int x = 0, int y = 0, string effects = "", int opacity = 100) =>
        $$$$"""{"ty":0,"refId":"{{{{id}}}}","w":{{{{width}}}},"h":{{{{height}}}},"ip":0,"op":100,"st":0,"ks":{"p":{{{{Value($"[{x},{y}]")}}}},"o":{{{{Value($"{opacity}")}}}}},"ef":[{{{{effects}}}}]}""";

    [Fact]
    public void TheMasksOfARecordingStayWithinWhatOneFrameMay()
    {
        // Each matte shape has 10,000 copies; 600 of them together pass a frame's drawing work.
        string copies = """{"ty":"rp","c":{"a":0,"k":10000},"tr":{}}""";
        string source = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{},"td":1,"shapes":[{{{{Box}}}},{"ty":"fl","c":{{{{Value("[0,0,0,1]")}}}},"o":{{{{Value("100")}}}}},{{{{copies}}}}]}""";
        string pair = source + "," + Solid("", width: 10, height: 10, more: ",\"tt\":1");
        LottieAnimation animation = Load(Anim(string.Join(",", Enumerable.Repeat(pair, 600))));

        Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero));
        using PictureRecorder recorder = new(new RectF(0, 0, 100, 100));
        Assert.Throws<LimitExceededException>(() => animation.Draw(recorder, new RectF(0, 0, 100, 100)));
    }

    [Fact]
    public void ARecordingCountsAMaskWithinTheClipAsADirectDrawDoes()
    {
        // A small composition with a matte, in a large frame: its masks' layers are as small as the clip.
        string source = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{"o":{{{{Value("50")}}}}},"td":1,"shapes":[{{{{Box}}}},{"ty":"fl","c":{{{{Value("[0,0,0,1]")}}}},"o":{{{{Value("100")}}}}}]}""";
        string pair = source + "," + Solid("", width: 64, height: 64, more: ",\"tt\":1");
        string precomposed = """{"ty":0,"ip":0,"op":100,"st":0,"ks":{},"refId":"a","w":64,"h":64}""";
        LottieLoadOptions options = new() { Context = new EgamiContext { Limits = SafetyLimits.Default with { MaxTotalBytes = 24 << 20 } } };
        LottieAnimation animation = LottieAnimation.Load(Encoding.UTF8.GetBytes(Anim(precomposed, Compositions(("a", pair)), 1920, 1080)), options);

        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>(TimeSpan.Zero);
        using PictureRecorder recorder = new(new RectF(0, 0, 1920, 1080));
        animation.Draw(recorder, new RectF(0, 0, 1920, 1080));
    }

    [Fact]
    public void AFrameThatFailsLeavesTheCanvasAsItWas()
    {
        string copies = """{"ty":"rp","c":{"a":0,"k":100},"tr":{}}""";
        string shapes = $$$$"""{{{{Box}}}},{"ty":"fl","c":{{{{Value("[0,0,0,1]")}}}},"o":{{{{Value("100")}}}}},{{{{copies}}}},{{{{copies}}}},{{{{copies}}}},{{{{copies}}}}""";
        string mask = $$$$"""{"mode":"a","o":{{{{Value("50")}}}},"pt":{"a":0,"k":{"c":true,"v":[[0,0],[50,0],[50,50]],"i":[[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0]]}}}""";
        string layer = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{},"masksProperties":[{{{{mask}}}}],"shapes":[{{{{shapes}}}}]}""";
        LottieAnimation animation = Load(Anim(layer));

        using Raster<Rgba8> raster = Raster.Create<Rgba8>(100, 100);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        int saved = canvas.SaveCount;
        Assert.Throws<LimitExceededException>(() => animation.Draw(canvas, new RectF(0, 0, 100, 100)));
        Assert.Equal(saved, canvas.SaveCount);
    }

    private static string Compositions(params (string Id, string Layers)[] all) =>
        ",\"assets\":[" + string.Join(",", all.Select(c => $$$$"""{"id":"{{{{c.Id}}}}","layers":[{{{{c.Layers}}}}]}""")) + "]";

    [Fact]
    public async Task ARecordedMatteCountsEachPlaybackByItself()
    {
        // A matte shape with 1,000 copies: 150 playbacks together would pass a frame's drawing work.
        string copies = """{"ty":"rp","c":{"a":0,"k":1000},"tr":{}}""";
        string source = $$$$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{},"td":1,"shapes":[{{{{Box}}}},{"ty":"fl","c":{{{{Value("[0,0,0,1]")}}}},"o":{{{{Value("100")}}}}},{{{{copies}}}}]}""";
        LottieAnimation animation = Load(Anim(source + "," + Solid("", width: 100, height: 100, more: ",\"tt\":1")));
        using PictureRecorder recorder = new(new RectF(0, 0, 100, 100));
        animation.Draw(recorder, new RectF(0, 0, 100, 100));
        Picture picture = recorder.Finish();
        using Raster<Rgba8> first = picture.ToRaster<Rgba8>();

        await Parallel.ForAsync(0, 150, TestContext.Current.CancellationToken, (_, _) =>
        {
            using Raster<Rgba8> again = picture.ToRaster<Rgba8>();
            Assert.Equal(first.GetPixel(50, 50), again.GetPixel(50, 50));
            return ValueTask.CompletedTask;
        });
    }

    [Fact]
    public void AMatteInsideAShadowedPrecompositionDrawsFarFromTheOrigin()
    {
        using Raster<Rgba8> raster = Draw(Anim(Nested("p", 30, 30, 150, 150, Shadow(90, 5)), Compositions(("p", Matted())), 200, 200));

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(160, 160));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ShadowLayersCountWhatLiesBesideThePictureForEveryStep()
    {
        // Each of the 32 shadows of the 5 layers works over about 25 million pixels, nearly all of them beside the picture.
        string layer = Solid(List(32, _ => Shadow(135, 217)), -6000, -6000, 6070, 6070);
        LottieAnimation animation = Load(Anim(List(5, _ => layer), width: 64, height: 64));
        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero));
        Assert.Equal("MaxLayerPixels", thrown.LimitName);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(100, 20)]
    [InlineData(800, 0)]
    [InlineData(1500, 50)]
    public void ALargeFrameOfManySmallShadowedLayersDraws(int distance, int softness)
    {
        // 384 layers of 40 pixels in rows across a picture of 1920 by 1080.
        string layers = List(384, i => Solid(Shadow(135, distance, softness), i % 24 * 80, i / 24 * 66));
        using Raster<Rgba8> raster = Draw(Anim(layers, width: 1920, height: 1080));

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(20, 20));
    }

    [Fact]
    public void AMatteInASmallPrecompositionKeepsTheLimitOfTheWholePicture()
    {
        // A shadowed layer the size of the picture, a see-through one and a matted one: more than 64 million pixels at once,
        // far less than 32 times the picture.
        string json = Anim(
            Nested("p", 4800, 4800, effects: Shadow(90, 5)),
            Compositions(("p", Nested("q", 30, 30, opacity: 50)), ("q", Matted())),
            4800,
            4800);
        using Raster<Rgba8> raster = Draw(json);

        Assert.InRange(raster.GetPixel(2, 10).A, 120, 135);
    }

    [Fact]
    public void AMatteCountsWhatItsOwnCanvasHoldsNotTheShadowedLayerAroundIt()
    {
        // The shadowed layer is about 16 million pixels, and each of the three layers open in it counts as much; the matte of
        // the last one is 30 pixels square.
        string json = Anim(
            Nested("p", 12600, 1400, -11000, 0, Shadow(90, 10000)),
            Compositions(
                ("p", Nested("r", 12600, 1400, opacity: 50) + "," + Solid("", width: 12600, height: 1400)),
                ("r", Nested("s", 12600, 1400, opacity: 50)),
                ("s", Nested("q", 30, 30, 11010, 10)),
                ("q", Matted())),
            1400,
            1400);
        using Raster<Rgba8> raster = Draw(json);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(20, 20));
    }

    [Fact]
    public void ARadialWipeReachesWhatCastsAShadowFromFarOutside()
    {
        // The wipe takes a small slice about a centre in the picture; the layer is 9,000 pixels to its left.
        string wipe = Effect("ADBE Radial Wipe", "1", "0", "[9050,40]", "1", "0");
        using Raster<Rgba8> raster = Draw(Anim(Solid(wipe + "," + Shadow(90, 9030), -9000, 10)));

        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(50, 30));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void LayersInsideABlurredLayerCountAtItsSize()
    {
        // The blurs make the layer about 30 million pixels around a picture of 10,000; each see-through layer in it works over all.
        string empty = """{"ty":4,"ip":0,"op":100,"st":0,"ks":{"o":{"a":0,"k":50}},"shapes":[]}""";
        string json = Anim(
            Nested("p", 8000, 8000, -4000, -4000, List(3, _ => Blur(1000))),
            Compositions(("p", List(150, _ => empty) + "," + Solid("", width: 8000, height: 8000))));
        LottieAnimation animation = Load(json);

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero));
        Assert.Equal("MaxLayerPixels", thrown.LimitName);
    }

    [Fact]
    public void MeasuringALayerAgainForEachRunOfEffectsCountsAsWork()
    {
        // 16 runs of effects apart, each of which looks at all 8,000 paints to size its layer.
        string half = Effect("ADBE Geometry2", "[0,0]", "[0,0]", "0", "100", "100", "0", "0", "0", "99");
        string copies = """{"ty":"rp","c":{"a":0,"k":1000},"tr":{}}""";
        string shapes = List(8, _ => "{\"ty\":\"gr\",\"it\":[" + Box + "," + copies + ",{\"ty\":\"tr\"}]}");
        LottieAnimation animation = Load(Anim(Shapes(shapes, ",\"ef\":[" + List(16, _ => Blur(10) + "," + half) + "]")));

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero, Guarded()));
        Assert.Equal("MaxDrawingWork", thrown.LimitName);
    }

    [Fact]
    public void MeasuringInsideAFilteredPrecompositionCountsAsWork()
    {
        // Eight precompositions, one in another, each with 32 effects in 16 runs: the shapes at the bottom are looked at for
        // every run at every level.
        string half = Effect("ADBE Geometry2", "[0,0]", "[0,0]", "0", "100", "100", "0", "0", "0", "99");
        string effects = List(16, _ => Blur(1) + "," + half);
        string copies = """{"ty":"rp","c":{"a":0,"k":1000},"tr":{}}""";
        string shapes = List(4, _ => "{\"ty\":\"gr\",\"it\":[" + Box + "," + copies + ",{\"ty\":\"tr\"}]}");
        (string, string)[] compositions =
        [
            .. Enumerable.Range(0, 7).Select(i => ($"c{i}", Nested($"c{i + 1}", 100, 100, effects: effects))),
            ("c7", Shapes(shapes)),
        ];
        LottieAnimation animation = Load(Anim(Nested("c0", 100, 100, effects: effects), Compositions(compositions)));

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>(TimeSpan.Zero, Guarded()));
        Assert.Equal("MaxDrawingWork", thrown.LimitName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayersOpenAtOnceStayWithinTheContextsMemory(bool deep)
    {
        // Twelve see-through precompositions of 512 pixels square, one in another, each drawn over a solid: 3 million pixels
        // open at once, 12 MB of bytes and 48 MB of floats.
        string empty = ",\"assets\":[" + List(12, i => $$$$"""{"id":"c{{{{i}}}}","layers":[{{{{Nested($"c{i + 1}", 512, 512, opacity: 99)}}}},{{{{Solid("", width: 512, height: 512)}}}}]}""")
            + ",{\"id\":\"c12\",\"layers\":[" + Solid("", width: 512, height: 512) + "]}]";
        LottieAnimation animation = Load(Anim(Nested("c0", 512, 512), empty, 512, 512));
        static EgamiContext Within(long bytes) => new() { Limits = SafetyLimits.Default with { MaxTotalBytes = bytes } };

        // A limit of 32 MB holds the layers of bytes and not those of floats.
        LottieRenderOptions options = new() { Context = Within(deep ? 32 << 20 : 8 << 20) };
        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() =>
        {
            if (deep)
            {
                animation.Rasterize<RgbaF32>(TimeSpan.Zero, options).Dispose();
            }
            else
            {
                animation.Rasterize<Rgba8>(TimeSpan.Zero, options).Dispose();
            }
        });

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), thrown.LimitName);
    }

    [Theory]
    [InlineData("gray", 8)]
    [InlineData("rgba16", 32)]
    [InlineData("rgba16 canvas", 32)]
    [InlineData("masked", 2)]
    [InlineData("ink canvas", 24)]
    public void LayersAreCountedAsTheRastersThatHoldThem(string what, int megabytes)
    {
        // Layers are 4 bytes a pixel over 8-bit pictures, 16 over deeper ones, and a soft mask is drawn in 16 whatever the
        // picture: none of these is counted at the size of the picture's own pixel.
        string empty = ",\"assets\":[" + List(12, i => $$$$"""{"id":"c{{{{i}}}}","layers":[{{{{Nested($"c{i + 1}", 512, 512, opacity: 99)}}}},{{{{Solid("", width: 512, height: 512)}}}}]}""")
            + ",{\"id\":\"c12\",\"layers\":[" + Solid("", width: 512, height: 512) + "]}]";
        string square = """{"c":true,"v":[[0,0],[512,0],[512,512],[0,512]],"i":[[0,0],[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0],[0,0]]}""";
        string mask = $$$$""","hasMask":true,"masksProperties":[{"mode":"a","pt":{{{{Value(square)}}}},"o":{{{{Value("100")}}}},"f":{{{{Value("[1,1]")}}}}}]""";
        LottieAnimation animation = Load(what == "masked"
            ? Anim(Solid("", width: 512, height: 512, more: mask), width: 512, height: 512)
            : Anim(Nested("c0", 512, 512), empty, 512, 512));
        LottieRenderOptions options = new() { Context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = megabytes << 20 } } };

        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() =>
        {
            switch (what)
            {
                case "gray":
                    animation.Rasterize<Gray8>(TimeSpan.Zero, options).Dispose();
                    break;
                case "rgba16":
                    animation.Rasterize<Rgba16>(TimeSpan.Zero, options).Dispose();
                    break;
                case "rgba16 canvas":
                    {
                        using Raster<Rgba16> raster = Raster.Create<Rgba16>(512, 512);
                        using RasterCanvas<Rgba16> canvas = new(raster);
                        LottieAnimation limited = LottieAnimation.Load(Encoding.UTF8.GetBytes(Anim(Nested("c0", 512, 512), empty, 512, 512)), new LottieLoadOptions { Context = options.Context });
                        limited.Draw(canvas, new RectF(0, 0, 512, 512));
                        break;
                    }

                case "ink canvas":
                    {
                        // Four 16-bit plates and the alpha plane: 10 bytes a pixel.
                        using InkRaster plates = new(InkSet.FromProfile(ColorProfile.Fogra39), 512, 512, InkDepth.Unorm16);
                        using InkCanvas canvas = new(plates);
                        LottieAnimation limited = LottieAnimation.Load(Encoding.UTF8.GetBytes(Anim(Nested("c0", 512, 512), empty, 512, 512)), new LottieLoadOptions { Context = options.Context });
                        limited.Draw(canvas, new RectF(0, 0, 512, 512));
                        break;
                    }

                default:
                    animation.Rasterize<Rgba8>(TimeSpan.Zero, options).Dispose();
                    break;
            }
        });

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), thrown.LimitName);
    }

    [Fact]
    public void AMattesRasterIsCountedOnce()
    {
        // A matted solid of 512 pixels square: a layer of 4 bytes a pixel and the matte's raster of 16.
        string matted = Solid("", width: 512, height: 512, more: ",\"td\":1") + "," + Solid("", width: 512, height: 512, more: ",\"tt\":1");
        LottieRenderOptions options = new() { Context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 6 << 20 } } };

        Load(Anim(matted, width: 512, height: 512)).Rasterize<Rgba8>(TimeSpan.Zero, options).Dispose();
    }

    // A precomposition of 200 pixels over a picture of 100, 50 past it on every side, blurred.
    private static Raster<Rgba8> Blurred(string layers) =>
        Draw(Anim(Nested("p", 200, 200, -50, -50, Blur(30)), Compositions(("p", layers), ("q", Solid("", width: 200, height: 200)))));

    private static string Filled(string color) => Effect("ADBE Fill", null, null, color, null, null, null, "1");

    [Theory]
    [InlineData("fill")]
    [InlineData("shadow")]
    [InlineData("blur")]
    [InlineData("matte")]
    [InlineData("matted")]
    public void ABlurredPrecompositionKeepsItsEdgesWithEffectsInside(string inner)
    {
        // Each draws the same red square over the whole precomposition, which the blur reads past the picture's edges.
        string red = "[1,0,0,1]";
        using Raster<Rgba8> raster = Blurred(inner switch
        {
            "fill" => Solid(Filled(red), width: 200, height: 200),
            "shadow" => Solid(Shadow(135, 0), width: 200, height: 200),
            "blur" => Nested("q", 200, 200, effects: Filled(red)),
            "matte" => Solid(Filled(red), width: 200, height: 200, more: ",\"td\":1") + "," + Solid("", width: 200, height: 200, more: ",\"tt\":1"),
            _ => Solid("", width: 200, height: 200, more: ",\"td\":1") + "," + Solid(Filled(red), width: 200, height: 200, more: ",\"tt\":1"),
        });

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(0, 50));
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(99, 99));
    }

    [Fact]
    public void ALayerWithAnEffectJustOutsideThePictureShowsInABlur()
    {
        using Raster<Rgba8> raster = Blurred(Solid(Filled("[0,0,1,1]"), 20, 20, 28, 160));

        Assert.InRange(raster.GetPixel(0, 50).A, 10, 200);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void EffectsInsideAWideBlurCountTheWorkOfWhatThePictureShows()
    {
        // The blur reads 900 pixels past a picture of 200, so each of the 250 layers with an effect reaches far past it.
        string layers = List(250, _ => Solid(Filled("[1,0,0,1]"), width: 2200, height: 2200));
        using Raster<Rgba8> raster = Draw(Anim(Nested("p", 2200, 2200, -1000, -1000, Blur(1000)), Compositions(("p", layers)), 200, 200));

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(0, 100));
    }

    [Fact]
    public void LayersInsideASmallPrecompositionCountTheirOwnSizeUnderAWideBlur()
    {
        // The blur's layer holds some 5 million pixels; each precomposition of 10 inside it fades in a layer of that size only.
        (string, string)[] chain =
        [
            .. Enumerable.Range(0, 20).Select(i => ($"c{i}", Nested($"c{i + 1}", 10, 10, opacity: 99))),
            ("c20", Solid("", width: 10, height: 10)),
            ("p", Solid("", width: 2200, height: 2200) + "," + Nested("c0", 10, 10, 1100, 1100)),
        ];
        using Raster<Rgba8> raster = Draw(Anim(Nested("p", 2200, 2200, -1000, -1000, Blur(1000)), Compositions(chain), 200, 200));

        Assert.Equal(255, raster.GetPixel(100, 100).A);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void LayersClosedBeforeAMatteIsDrawnAreNotCounted()
    {
        // Each matted layer fades, is masked softly and blends inside, and all of that is merged before its matte is drawn.
        string square = """{"c":true,"v":[[0,0],[1000,0],[1000,1000],[0,1000]],"i":[[0,0],[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0],[0,0]]}""";
        string mask = $$$$""","hasMask":true,"masksProperties":[{"mode":"a","pt":{{{{Value(square)}}}},"o":{{{{Value("100")}}}},"f":{{{{Value("[1,1]")}}}}}]""";
        string Link(int i) => $$$$"""{"ty":0,"refId":"m","w":1000,"h":1000,"ip":0,"op":100,"st":0,"ks":{"o":{{{{Value("99")}}}}}{{{{mask}}}}{{{{(i > 0 ? ",\"td\":1" : "")}}}}{{{{(i < 14 ? ",\"tt\":1" : "")}}}}}""";
        string blended = Solid("", width: 1000, height: 1000, more: ",\"bm\":1");

        // The first of the list is the last of the chain: each layer below it is matted by the one above.
        string layers = List(15, i => Link(14 - i));
        using Raster<Rgba8> raster = Draw(Anim(layers, Compositions(("m", blended)), 1000, 1000));

        Assert.InRange(raster.GetPixel(500, 500).A, 100, 255);
    }
}
