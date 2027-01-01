using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// What one Lottie load and frame may take: work and layers counted over the frame, nesting kept shallow, values of slots shared,
/// and time in proportion to the file.
/// </summary>
public class LottieLimitTests
{
    private static string Anim(string layers, string extra = "", int width = 100, int height = 100) =>
        $$"""{"v":"5.7.0","w":{{width}},"h":{{height}},"fr":10,"ip":0,"op":100,"layers":[{{layers}}]{{(extra.Length > 0 ? "," + extra : "")}}}""";

    private static string Value(string value) => $$"""{"a":0,"k":{{value}}}""";

    private static string Shapes(string shapes, string transform = "", string more = "") =>
        $$"""{"ty":4,"ip":0,"op":100,"st":0,"ks":{{{transform}}},"shapes":[{{shapes}}]{{(more.Length > 0 ? "," + more : "")}}}""";

    private static string Solid(string more = "", string transform = "", int width = 100, int height = 100) =>
        $$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":{{width}},"sh":{{height}},"sc":"#ff0000","ks":{{{transform}}}{{(more.Length > 0 ? "," + more : "")}}}""";

    private static string Precomposition(string id, string more = "", string transform = "") =>
        $$"""{"ty":0,"refId":"{{id}}","w":100,"h":100,"ip":0,"op":100,"st":0,"ks":{{{transform}}}{{(more.Length > 0 ? "," + more : "")}}}""";

    private static readonly string Rect = $$"""{"ty":"rc","p":{{Value("[50,50]")}},"s":{{Value("[40,40]")}},"r":{{Value("0")}}}""";

    private static readonly string Fill = $$"""{"ty":"fl","c":{{Value("[1,0,0]")}},"o":{{Value("100")}}}""";

    private static string Repeater(int copies, string transform = "") => $$"""{"ty":"rp","c":{{Value($"{copies}")}},"tr":{ {{transform}} } }""";

    private static LottieAnimation Load(string json) => LottieAnimation.Load(Encoding.UTF8.GetBytes(json));

    private static string List(int count, Func<int, string> item) => string.Join(",", Enumerable.Range(0, count).Select(item));

    private static void AssertPast(string limit, string json)
    {
        LottieAnimation animation = Load(json);
        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>());
        Assert.Equal(limit, thrown.LimitName);
    }

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void AssertSoon(TimeSpan most, Action action)
    {
        Stopwatch watch = Stopwatch.StartNew();
        action();
        Assert.True(watch.Elapsed < most, $"{watch.Elapsed}");
    }

    [Fact]
    public void ADropShadowFarFromALayerDrawnLargerStillDraws()
    {
        string shadow = $$"""[{"mn":"ADBE Drop Shadow","ef":[{"v":{{Value("[0,0,0,1]")}}},{"v":{{Value("255")}}},{"v":{{Value("90")}}},{"v":{{Value("10000")}}},{"v":{{Value("0")}}},{"v":{{Value("0")}}}]}]""";
        using Raster<Rgba8> raster = Load(Anim(Solid($"\"ef\":{shadow}"))).Rasterize<Rgba8>(TimeSpan.Zero, new LottieRenderOptions { Width = 200, Height = 200 });
        Assert.Equal(255, raster.GetPixel(100, 100).R);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void ALayerThatEasesToAStopKeepsItsDirection(int seconds)
    {
        string position = """
            "a":{"a":0,"k":[0,5]},"p":{"a":1,"k":[{"t":0,"s":[400,200],"o":{"x":0.333,"y":0},"i":{"x":0.667,"y":1}},{"t":60,"s":[300,260]}]}
            """;
        using Raster<Rgba8> raster = Load(Anim(Solid("\"ao\":1", position, 50, 10), width: 500, height: 500)).Rasterize<Rgba8>(TimeSpan.FromSeconds(seconds));

        // 40 pixels along the way it travelled, up and to the right turned round: down and to the left.
        Assert.Equal(255, raster.GetPixel(266, 280).A);
        Assert.Equal(0, raster.GetPixel(340, 260).A);
    }

    [Fact]
    public void LayersNamingOneTextSlotShareItsText()
    {
        string slot = $$"""
            "slots":{"a":{"p":{"k":[{"t":0,"s":{"t":"{{new string('x', 20_000)}}","s":10} }] } } }
            """;
        string json = Anim(List(500, _ => """{"ty":5,"ip":0,"op":100,"ks":{},"t":{"d":{"sid":"a"}}}"""), slot);
        Assert.True(Allocated(() => Load(json)) < 8_000_000);
    }

    [Fact]
    public void LayersOfOnePictureSlotDoNotReadItAgain()
    {
        // 500 layers of one picture, which a slot names in 1 million characters.
        string slot = "\"slots\":{\"a\":{\"p\":{\"p\":\"data:;base64," + new string('A', 1_000_000) + "\",\"w\":10,\"h\":10}}},\"assets\":[{\"id\":\"i\",\"sid\":\"a\"}]";
        string json = Anim(List(500, _ => """{"ty":2,"refId":"i","ip":0,"op":100,"ks":{}}"""), slot);
        Load(json);

        Assert.True(Allocated(() => Load(json)) < 40_000_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LayersOfOneTextSlotDoNotLookThroughItAgain()
    {
        // 5,000 text layers of a slot with 200,000 members.
        string slot = "\"slots\":{\"a\":{\"p\":{\"k\":[{\"t\":0,\"s\":{\"t\":\"x\",\"s\":10}}]," + List(200_000, i => $"\"m{i}\":0") + "}}}";
        string json = Anim(List(5000, _ => """{"ty":5,"ip":0,"op":100,"ks":{},"t":{"d":{"sid":"a"}}}"""), slot);
        Stopwatch watch = Stopwatch.StartNew();
        Load(json);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData("""{"sid":"a"}""", true)]
    [InlineData("""{"p":2,"k":{"sid":"a"}}""", true)]
    [InlineData("""{"sid":"a"}""", false)]
    [InlineData("""{"p":2,"k":{"sid":"a"}}""", false)]
    public void GradientsNamingOneSlotShareWhatIsReadOfIt(string named, bool animated)
    {
        // 200 gradients of one slot: 5,000 keyframes, or 100,000 numbers that stand still.
        string keys = animated
            ? "{\"a\":1,\"k\":[" + List(5000, i => $$"""{"t":{{i}},"s":[0,1,0,0,1,0,0,1]}""") + "]}"
            : Value("[" + List(100_000, _ => "0") + "]");
        string slot = "\"slots\":{\"a\":{\"p\":{\"p\":" + (animated ? 2 : 25000) + ",\"k\":" + keys + "}}}";
        string gradient = $$"""{"ty":"gf","o":{{Value("100")}},"s":{{Value("[0,0]")}},"e":{{Value("[100,0]")}},"g":{{named}}}""";
        string json = Anim(Shapes(Rect + "," + List(200, _ => gradient)), slot);
        Load(json);

        Assert.True(Allocated(() => Load(json)) < 40_000_000);
    }

    [Fact]
    public void ASlotThatGivesNoValueIsReadOnce()
    {
        // 100,000 keyframes of nothing, named by 200 shapes.
        string slot = "\"slots\":{\"a\":{\"p\":{\"k\":[" + List(100_000, _ => "{}") + "]}}}";
        string json = Anim(Shapes(Rect + "," + List(200, _ => """{"ty":"rd","r":{"sid":"a"}}""")), slot);
        Load(json);

        Assert.True(Allocated(() => Load(json)) < 60_000_000);
    }

    [Fact]
    public void LayersNamingOnePathSlotShareItsPath()
    {
        string points = List(2000, i => $"[{i % 7},{i % 5}]");
        string slot = $$"""
            "slots":{"a":{"p":{"a":0,"k":{"c":true,"v":[{{points}}],"i":[{{points}}],"o":[{{points}}] } } } }
            """;
        string json = Anim(List(200, _ => Shapes("""{"ty":"sh","ks":{"sid":"a"}}""")), slot);
        Assert.True(Allocated(() => Load(json)) < 8_000_000);
    }

    [Fact]
    public void PrecompositionsUsedAgainStillNestOnlySoDeep()
    {
        // Three chains of 20: the end of each names the head of the one before, which has been read by then.
        const int chains = 3, length = 20;
        string assets = List(chains * length, n =>
        {
            int chain = n / length, at = n % length;
            string inner = at < length - 1 ? Precomposition($"{chain}_{at + 1}") : chain > 0 ? Precomposition($"{chain - 1}_0") : Solid();
            return $$"""{"id":"{{chain}}_{{at}}","layers":[{{inner}}]}""";
        });
        LottieAnimation animation = Load(Anim(List(chains, c => Precomposition($"{c}_0")), $"\"assets\":[{assets}]"));
        Assert.Contains(animation.Warnings, d => d.Id == "Lottie.TooDeep");
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void KeyframesWithoutAValueArePassedOverSoon()
    {
        string json = Anim(Solid(transform: $$"""
            "p":{"a":1,"k":[{{List(100_000, _ => "{}")}}]}
            """));
        AssertSoon(TimeSpan.FromSeconds(2), () => Load(json));
    }

    [Fact]
    public void LayersLeftOutStillCountWhatMeasuringThemTook()
    {
        string inner = Shapes(Rect + "," + Fill + "," + Repeater(1000));
        string blur = $$"""
            "ef":[{"mn":"ADBE Gaussian Blur 2","ef":[{"v":{{Value("10")}}}]}]
            """;
        string outside = "\"p\":" + Value("[100000,0]");
        AssertPast("MaxDrawingWork", Anim(List(150, _ => Precomposition("c", blur, outside)), $$""" "assets":[{"id":"c","layers":[{{inner}}]}] """));
    }

    [Fact]
    public void AChainOfMattesIsCut()
    {
        LottieAnimation animation = Load(Anim(List(40, _ => Solid("\"tt\":1"))));
        Assert.Contains(animation.Warnings, d => d.Id == "Lottie.TooDeep");
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
    }

    [Fact]
    public void GroupsFollowedByAModifierTakeMemoryInProportion()
    {
        string shapes = List(4000, _ => """{"ty":"gr"}""") + "," + $$"""{"ty":"rd","r":{{Value("1")}}}""";
        LottieAnimation animation = Load(Anim(Shapes(shapes)));
        using Raster<Rgba8> first = animation.Rasterize<Rgba8>();
        Assert.True(Allocated(() => animation.Rasterize<Rgba8>().Dispose()) < 4_000_000);
    }

    [Fact]
    public void RepeatersDrawWithinRepeatersOnlySoDeep() =>
        AssertPast("MaxRepeaterDepth", Anim(Shapes(Rect + "," + Fill + "," + List(200, _ => Repeater(1)))));

    [Fact]
    public void MattesWithEffectsReportTheLimitTheirLayerReaches()
    {
        string blur = "\"ef\":[{\"mn\":\"ADBE Gaussian Blur 2\",\"ty\":5,\"en\":1,\"ef\":[{\"v\":" + Value("5") + "}]}]";
        string matte = Solid("\"td\":1," + blur);
        string matted = Shapes(Rect + "," + Fill + "," + List(200, _ => Repeater(1)), more: "\"tt\":1," + blur);
        AssertPast("MaxRepeaterDepth", Anim(matte + "," + matted));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void LayersOfHalfOpaqueCopiesCountTheirPixels()
    {
        string half = Repeater(32, "\"so\":" + Value("50") + ",\"eo\":" + Value("50"));
        AssertPast("MaxLayerPixels", Anim(Shapes(Rect + "," + Fill + "," + half + "," + half), width: 2000, height: 2000));
    }

    [Fact]
    public void DashesCountAsWork()
    {
        string line = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[0,0],[100000,0]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}""";
        string stroke = $$"""
            {"ty":"st","c":{{Value("[0,0,0]")}},"o":{{Value("100")}},"w":{{Value("1")}},"d":[{"n":"d","v":{{Value("0.1")}}},{"n":"g","v":{{Value("0.1")}}}]}
            """;
        AssertPast("MaxDrawingWork", Anim(Shapes(line + "," + stroke + "," + Repeater(8))));
    }

    private static string Gradient(int colors, IEnumerable<float> values) => $$"""
        {"ty":"gf","t":1,"s":{{Value("[10,0]")}},"e":{{Value("[90,0]")}},"o":{{Value("100")}},"g":{"p":{{colors}},"k":{{Value("[" + string.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]")}} } }
        """;

    [Fact]
    public void GradientStopsCountAsWork()
    {
        const int colors = 10_000;
        IEnumerable<float> values = Enumerable.Range(0, colors).SelectMany(i => new[] { i / (float)colors, 1, 0, 0 });
        AssertPast("MaxDrawingWork", Anim(Shapes(Rect + "," + Gradient(colors, values) + "," + Repeater(1000) + "," + Repeater(2))));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyOpacityStopsAreMergedSoon()
    {
        const int alphas = 100_000;
        IEnumerable<float> values = new[] { 0f, 1, 0, 0 }.Concat(Enumerable.Range(0, alphas).SelectMany(i => new[] { i / (float)alphas, 1 }));
        LottieAnimation animation = Load(Anim(Shapes(Rect + "," + Gradient(1, values))));
        AssertSoon(TimeSpan.FromSeconds(2), () => animation.Rasterize<Rgba8>().Dispose());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyLinesOfTextAreSetSoon()
    {
        string layer = $$"""
            {"ty":5,"ip":0,"op":10,"ks":{},"t":{"d":{"k":[{"t":0,"s":{"s":10,"f":"T","t":"{{string.Concat(Enumerable.Repeat("\\u00a0", 10_000))}}","sz":[0,0],"ps":[0,0]} }] },"a":[]} }
            """;
        string json = $$"""
            {"w":100,"h":100,"fr":10,"ip":0,"op":10,
             "fonts":{"list":[{"fName":"T","fFamily":"Test","fStyle":"Regular","ascent":70}]},
             "chars":[{"ch":"\u00a0","size":100,"style":"Regular","fFamily":"Test","w":50,"data":{"shapes":[]} }],
             "layers":[{{List(20, _ => layer)}}]}
            """;
        LottieAnimation animation = Load(json);
        AssertSoon(TimeSpan.FromSeconds(2), () => animation.Rasterize<Rgba8>().Dispose());
    }
}
