using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// The Lottie reader against the 1.0.1 specification, a property at a time: each test draws a small file and looks at pixels.
/// Canvases are 100 by 100 and keys are written as the specification names them.
/// </summary>
public class LottieTests
{
    private const string Red = "1,0,0";
    private const string Blue = "0,0,1";

    private static string Anim(string layers, string extra = "") =>
        $$"""{"v":"5.7.0","w":100,"h":100,"fr":10,"ip":0,"op":10,"layers":[{{layers}}]{{(extra.Length > 0 ? "," + extra : "")}}}""";

    private static string Fixed(string value) => $$"""{"a":0,"k":{{value}}}""";

    private static string Ks(string extra = "") => "\"ks\":{" + extra + "}";

    private static string ShapeLayer(string shapes, string extra = "", string transform = "") =>
        $$"""{"ty":4,"ip":0,"op":10,"st":0,{{Ks(transform)}},"shapes":[{{shapes}}]{{(extra.Length > 0 ? "," + extra : "")}}}""";

    private static string Solid(string color, string extra = "", string transform = "", int width = 100, int height = 100) =>
        $$"""{"ty":1,"ip":0,"op":10,"st":0,"sw":{{width}},"sh":{{height}},"sc":"{{color}}",{{Ks(transform)}}{{(extra.Length > 0 ? "," + extra : "")}}}""";

    private static string Rect(double x, double y, double w, double h, double radius = 0, int direction = 1) =>
        $$"""{"ty":"rc","d":{{direction}},"p":{{Fixed($"[{x},{y}]")}},"s":{{Fixed($"[{w},{h}]")}},"r":{{Fixed($"{radius}")}}}""";

    private static string Ellipse(double x, double y, double w, double h) =>
        $$"""{"ty":"el","p":{{Fixed($"[{x},{y}]")}},"s":{{Fixed($"[{w},{h}]")}}}""";

    private static string Fill(string color, int opacity = 100, int rule = 1) =>
        $$"""{"ty":"fl","r":{{rule}},"c":{{Fixed($"[{color}]")}},"o":{{Fixed($"{opacity}")}}}""";

    private static string Stroke(string color, double width, string extra = "") =>
        $$"""{"ty":"st","c":{{Fixed($"[{color}]")}},"o":{{Fixed("100")}},"w":{{Fixed($"{width}")}}{{(extra.Length > 0 ? "," + extra : "")}}}""";

    private static string Group(string items, string transform = "") =>
        $$"""{"ty":"gr","it":[{{items}},{"ty":"tr"{{(transform.Length > 0 ? "," + transform : "")}}}]}""";

    private static LottieAnimation Load(string json, LottieLoadOptions? options = null) => LottieAnimation.Load(Encoding.UTF8.GetBytes(json), options);

    private static Raster<Rgba8> Draw(string layers, double time = 0, string extra = "") =>
        Load(Anim(layers, extra)).Rasterize<Rgba8>(TimeSpan.FromSeconds(time));

    private static bool Is(Raster<Rgba8> raster, int x, int y, int r, int g, int b, int a = 255, int tolerance = 8)
    {
        Rgba8 p = raster.GetPixel(x, y);
        return a == 0 ? p.A <= tolerance : Math.Abs(p.R - r) <= tolerance && Math.Abs(p.G - g) <= tolerance && Math.Abs(p.B - b) <= tolerance && Math.Abs(p.A - a) <= tolerance;
    }

    private static bool IsRed(Raster<Rgba8> raster, int x, int y) => Is(raster, x, y, 255, 0, 0);

    private static bool IsClear(Raster<Rgba8> raster, int x, int y) => Is(raster, x, y, 0, 0, 0, 0);

    [Fact]
    public void TheCompositionIsReadFromItsRootKeys()
    {
        LottieAnimation animation = Load("""
            {"ver":10001,"nm":"Test","w":120,"h":80,"fr":25,"ip":50,"op":100,"layers":[],
             "markers":[{"cm":"go","tm":75,"dr":5}],"slots":{"tint":{"p":{"a":0,"k":[1,0,0]}}}}
            """);

        Assert.Equal(new Vector2(120, 80), animation.Size);
        Assert.Equal(25, animation.FrameRate);
        Assert.Equal(TimeSpan.FromSeconds(2), animation.Duration);
        Assert.Equal("Test", animation.Name);
        Assert.Equal(10001, animation.SpecVersion);
        Assert.Equal(new LottieMarker("go", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.2)), Assert.Single(animation.Markers));
        Assert.Equal("tint", Assert.Single(animation.SlotIds));
        Assert.Empty(animation.Warnings);
    }

    [Fact]
    public void ANewerVersionIsAWarning()
    {
        LottieAnimation animation = Load("""{"ver":20000,"w":1,"h":1,"fr":1,"ip":0,"op":1,"layers":[]}""");

        Assert.Equal("Lottie.Version", Assert.Single(animation.Warnings).Id);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"layers":[]}""")]
    [InlineData("""{"w":10,"h":10,"fr":0,"layers":[]}""")]
    [InlineData("""{"w":10,"h":10,"fr":10,"layers":[""")]
    public void WhatIsNotAnAnimationThrows(string json)
    {
        Assert.Throws<CorruptDataException>(() => Load(json));
    }

    [Fact]
    public void TextThatIsNotTextReadsAsNone()
    {
        // Half a surrogate pair, escaped, as a name, a mode, a slot id and a colour.
        const string Bad = "\\ud800";
        string layer = "{\"ty\":1,\"nm\":\"" + Bad + "\",\"ip\":0,\"op\":10,\"sw\":100,\"sh\":100,\"sc\":\"" + Bad + "\",\"ks\":{\"o\":{\"sid\":\"" + Bad + "\"}}}";
        LottieAnimation animation = Load(Anim(layer, "\"nm\":\"" + Bad + "\",\"markers\":[{\"cm\":\"" + Bad + "\",\"tm\":0,\"dr\":0}]"));

        Assert.Equal("", animation.Name);
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
    }

    [Theory]
    [InlineData("""{"w":1,"h":1,"fr":1,"layers":[],"slots":{"\ud800":{"p":1}}}""")]
    [InlineData("""{"\ud800":1,"w":1,"h":1,"fr":1,"layers":[]}""")]
    public void AKeyThatIsNotTextNeverEscapesAsAnotherException(string json)
    {
        Exception? thrown = Record.Exception(() => Load(json));
        Assert.True(thrown is null or CorruptDataException, thrown?.ToString());
        VectorFormat.Lottie.Matches(Encoding.UTF8.GetBytes(json));
    }

    [Fact]
    public void ASolidFillsItsSizeInItsColour()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", width: 50, height: 40));

        Assert.True(IsRed(raster, 25, 20));
        Assert.True(IsClear(raster, 75, 20));
        Assert.True(IsClear(raster, 25, 60));
    }

    [Fact]
    public void TheFirstLayerIsOnTop()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000") + "," + Solid("#0000ff"));

        Assert.True(IsRed(raster, 50, 50));
    }

    [Fact]
    public void ALayerShowsFromItsInPointToItsOutPoint()
    {
        string layer = """{"ty":1,"ip":2,"op":5,"sw":100,"sh":100,"sc":"#ff0000","ks":{}}""";

        Assert.True(IsClear(Draw(layer, 0.1), 5, 5));
        Assert.True(IsRed(Draw(layer, 0.2), 5, 5));
        Assert.True(IsRed(Draw(layer, 0.4), 5, 5));
        Assert.True(IsClear(Draw(layer, 0.5), 5, 5));
    }

    [Fact]
    public void HiddenLayersAreNotDrawnButStillParent()
    {
        string parent = """{"ty":3,"ind":1,"hd":true,"ip":0,"op":10,"ks":{"p":{"a":0,"k":[50,0]}}}""";
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", """ "parent":1 """, width: 20, height: 20) + "," + parent + "," + Solid("#0000ff", """ "hd":true """));

        Assert.True(IsRed(raster, 60, 10));
        Assert.True(IsClear(raster, 10, 10));
    }

    [Fact]
    public void AParentsTransformAppliesButNotItsOpacity()
    {
        string parent = """{"ty":3,"ind":7,"ip":0,"op":10,"ks":{"p":{"a":0,"k":[40,40]},"s":{"a":0,"k":[200,200]},"o":{"a":0,"k":0}}}""";
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", """ "parent":7 """, width: 10, height: 10) + "," + parent);

        Assert.True(IsRed(raster, 58, 58));
        Assert.True(IsClear(raster, 62, 62));
        Assert.True(IsClear(raster, 38, 38));
    }

    [Fact]
    public void ParentCyclesAndMissingParentsAreWarnings()
    {
        LottieAnimation animation = Load(Anim(
            Solid("#ff0000", """ "ind":1,"parent":2 """) + "," + Solid("#ff0000", """ "ind":2,"parent":1 """) + "," + Solid("#ff0000", """ "parent":9 """)));

        Assert.Equal(["Lottie.Cycle", "Lottie.MissingLayer"], animation.Warnings.Select(w => w.Id).Order());
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
        Assert.True(IsRed(raster, 50, 50));
    }

    [Theory]
    [InlineData("\"p\":{\"a\":0,\"k\":[30,20]}", 35, 25)]
    [InlineData("\"p\":{\"s\":true,\"x\":{\"a\":0,\"k\":30},\"y\":{\"a\":0,\"k\":20}}", 35, 25)]
    [InlineData("\"a\":{\"a\":0,\"k\":[5,5]},\"p\":{\"a\":0,\"k\":[50,50]}", 50, 50)]
    [InlineData("\"s\":{\"a\":0,\"k\":[300,100]}", 25, 5)]
    [InlineData("\"p\":{\"a\":0,\"k\":[50,50]},\"r\":{\"a\":0,\"k\":90}", 45, 55)]
    [InlineData("\"p\":{\"a\":0,\"k\":[50,50]},\"sk\":{\"a\":0,\"k\":45},\"sa\":{\"a\":0,\"k\":0}", 45, 58)]
    public void TheTransformMovesScalesTurnsAndSkews(string transform, int x, int y)
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", transform: transform, width: 10, height: 10));

        Assert.True(IsRed(raster, x, y));
    }

    [Fact]
    public void SkewAlongATurnedAxisKeepsTheAxisInPlace()
    {
        // At 90 degrees the slant runs down instead of across.
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", transform: """ "sk":{"a":0,"k":45},"sa":{"a":0,"k":90} """, width: 20, height: 20));

        Assert.True(IsRed(raster, 15, 30));
        Assert.True(IsClear(raster, 30, 5));
    }

    [Fact]
    public void KeyframesInterpolateLinearlyHoldAndEase()
    {
        static string Moving(string keys) => Solid("#ff0000", transform: $$""" "p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 10);

        string linear = """{"t":0,"s":[0,0],"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":10,"s":[90,0]}""";
        Assert.True(IsRed(Draw(Moving(linear), 0.5), 50, 5));
        Assert.True(IsClear(Draw(Moving(linear), 0.5), 30, 5));

        string hold = """{"t":0,"s":[0,0],"h":1},{"t":10,"s":[90,0]}""";
        Assert.True(IsRed(Draw(Moving(hold), 0.9), 5, 5));

        // Easing in slowly: at half time well short of half way.
        string ease = """{"t":0,"s":[0,0],"o":{"x":0.8,"y":0},"i":{"x":1,"y":1}},{"t":10,"s":[90,0]}""";
        Assert.True(IsClear(Draw(Moving(ease), 0.5), 50, 5));
        Assert.True(IsRed(Draw(Moving(ease), 0.5), 19, 5));
    }

    [Fact]
    public void EachDimensionEasesByItsOwnHandles()
    {
        string keys = """{"t":0,"s":[0,0],"o":{"x":[0,0.8],"y":[0,0]},"i":{"x":[1,1],"y":[1,1]}},{"t":10,"s":[90,90]}""";
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", transform: $$""" "p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 10), 0.5);

        Assert.True(IsRed(raster, 50, 19));
    }

    [Fact]
    public void OvershootingEasingGoesPastTheValues()
    {
        string keys = """{"t":0,"s":[0,0],"o":{"x":0.5,"y":2},"i":{"x":0.5,"y":2}},{"t":10,"s":[50,0]}""";
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", transform: $$""" "p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 10), 0.5);

        Assert.True(IsRed(raster, 86, 5));
    }

    [Fact]
    public void OutsideTheKeyframesTheValueHolds()
    {
        string keys = """{"t":4,"s":[20,0],"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":6,"s":[60,0]}""";
        string layer = Solid("#ff0000", transform: $$""" "p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 10);

        Assert.True(IsRed(Draw(layer, 0.0), 25, 5));
        Assert.True(IsRed(Draw(layer, 0.9), 65, 5));
    }

    [Fact]
    public void OldFilesWithEndValuesAndABareLastKeyframeAnimate()
    {
        string keys = """{"t":0,"s":[0,0],"e":[90,0],"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":10}""";
        string layer = Solid("#ff0000", transform: $$""" "p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 10);

        Assert.True(IsRed(Draw(layer, 0.5), 50, 5));
        Assert.True(IsRed(Draw(layer, 0.9), 85, 5));
    }

    [Fact]
    public void TangentsCurveThePositionsPathAndAutoOrientFollowsIt()
    {
        string keys = """{"t":0,"s":[10,50],"to":[0,-40],"ti":[0,-40],"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":10,"s":[90,50]}""";
        string straight = Solid("#ff0000", transform: $$""" "a":{"a":0,"k":[5,1]},"p":{"a":1,"k":[{{keys}}]} """, width: 10, height: 2);

        // Half way along the arc: 30 above the chord.
        Assert.True(IsRed(Draw(straight, 0.5), 50, 20));

        string oriented = Solid("#ff0000", """ "ao":1 """, $$""" "a":{"a":0,"k":[10,1]},"p":{"a":1,"k":[{{keys}}]} """, width: 20, height: 2);
        using Raster<Rgba8> start = Draw(oriented);

        // Setting off upward, the bar stands on end.
        Assert.True(IsRed(start, 10, 42));
        Assert.True(IsClear(start, 2, 50));
    }

    [Fact]
    public void AnEllipseAndARoundedRectangleKeepTheirCornersClear()
    {
        using Raster<Rgba8> ellipse = Draw(ShapeLayer(Ellipse(50, 50, 80, 60) + "," + Fill(Red)));
        Assert.True(IsRed(ellipse, 50, 23));
        Assert.True(IsRed(ellipse, 13, 50));
        Assert.True(IsClear(ellipse, 15, 25));

        using Raster<Rgba8> rounded = Draw(ShapeLayer(Rect(50, 50, 80, 80, 20) + "," + Fill(Red)));
        Assert.True(IsRed(rounded, 50, 11));
        Assert.True(IsClear(rounded, 12, 12));

        using Raster<Rgba8> square = Draw(ShapeLayer(Rect(50, 50, 80, 80) + "," + Fill(Red)));
        Assert.True(IsRed(square, 12, 12));
    }

    [Fact]
    public void APathDrawsItsBeziersAndCloses()
    {
        string path = """{"ty":"sh","ks":{"a":0,"k":{"c":true,"v":[[10,10],[90,10],[50,90]],"i":[[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0]]}}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(path + "," + Fill(Red)));

        Assert.True(IsRed(raster, 50, 30));
        Assert.True(IsClear(raster, 15, 80));
    }

    [Fact]
    public void AnOpenPathsStrokeLeavesItOpen()
    {
        string path = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[10,10],[90,10],[90,90]],"i":[[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0]]}}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(path + "," + Stroke(Red, 6)));

        Assert.True(IsRed(raster, 50, 10));
        Assert.True(IsClear(raster, 50, 50));
    }

    [Fact]
    public void AnAnimatedPathMovesItsVertices()
    {
        static string Shape(int x) => $$"""[{"c":true,"v":[[{{x}},10],[{{x + 20}},10],[{{x + 20}},30],[{{x}},30]],"i":[[0,0],[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0],[0,0]]}]""";
        string path = $$$"""{"ty":"sh","ks":{"a":1,"k":[{"t":0,"s":{{{Shape(0)}}},"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":10,"s":{{{Shape(80)}}}}]}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(path + "," + Fill(Red)), 0.5);

        Assert.True(IsRed(raster, 50, 20));
        Assert.True(IsClear(raster, 10, 20));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void StarsAndPolygonsPointUpFirst(int type)
    {
        string star = $$"""{"ty":"sr","sy":{{type}},"p":{{Fixed("[50,50]")}},"pt":{{Fixed("4")}},"r":{{Fixed("0")}},"or":{{Fixed("45")}},"os":{{Fixed("0")}},"ir":{{Fixed("10")}},"is":{{Fixed("0")}}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(star + "," + Fill(Red)));

        Assert.True(IsRed(raster, 50, 12));
        Assert.True(IsClear(raster, 65, 35) == (type == 1));
    }

    [Fact]
    public void RoundnessSwellsAPolygon()
    {
        static string Polygon(int roundness) => $$"""{"ty":"sr","sy":2,"p":{{Fixed("[50,50]")}},"pt":{{Fixed("4")}},"or":{{Fixed("45")}},"os":{{Fixed($"{roundness}")}}}""";

        Assert.True(IsClear(Draw(ShapeLayer(Polygon(0) + "," + Fill(Red))), 77, 23));
        Assert.True(IsRed(Draw(ShapeLayer(Polygon(100) + "," + Fill(Red))), 77, 23));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void TheFillRuleDecidesHoles(int rule, bool hole)
    {
        // Both rectangles run the same way: nonzero fills the inner one, even-odd leaves it out.
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 80, 80) + "," + Rect(50, 50, 40, 40) + "," + Fill(Red, rule: rule)));

        Assert.True(IsRed(raster, 20, 50));
        Assert.True(hole ? IsClear(raster, 50, 50) : IsRed(raster, 50, 50));
    }

    [Fact]
    public void AReversedShapeCutsAHoleUnderNonzero()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 80, 80) + "," + Rect(50, 50, 40, 40, direction: 3) + "," + Fill(Red)));

        Assert.True(IsClear(raster, 50, 50));
    }

    [Fact]
    public void StylesPaintTheShapesBeforeThemLaterOnesBelow()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(30, 30, 20, 20) + "," + Fill(Red) + "," + Rect(70, 70, 20, 20) + "," + Fill(Blue)));

        // The blue fill paints both squares, under the red one.
        Assert.True(IsRed(raster, 30, 30));
        Assert.True(Is(raster, 70, 70, 0, 0, 255));
    }

    [Fact]
    public void AStyleReachesShapesInGroupsAndAGroupsTransformMovesThem()
    {
        string group = Group(Rect(0, 0, 20, 20), """ "p":{"a":0,"k":[70,30]} """);
        using Raster<Rgba8> raster = Draw(ShapeLayer(group + "," + Fill(Red)));

        Assert.True(IsRed(raster, 70, 30));
        Assert.True(IsClear(raster, 30, 30));
    }

    [Fact]
    public void GroupOpacityFadesTheWholeGroupAtOnce()
    {
        string group = Group(Rect(40, 50, 40, 40) + "," + Fill(Red) + "," + Rect(60, 50, 40, 40) + "," + Fill(Red), """ "o":{"a":0,"k":50} """);
        using Raster<Rgba8> raster = Draw(ShapeLayer(group));

        // Where the squares overlap the group is as faint as anywhere else.
        Assert.True(Is(raster, 50, 50, 255, 0, 0, 128));
        Assert.True(Is(raster, 25, 50, 255, 0, 0, 128));
    }

    [Fact]
    public void LayerAndFillOpacityMultiply()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + Fill(Red, 50), transform: """ "o":{"a":0,"k":50} """));

        Assert.True(Is(raster, 50, 50, 255, 0, 0, 64));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void LineCapsExtendTheEnds(int cap, bool past)
    {
        string line = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[30,50],[70,50]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(line + "," + Stroke(Red, 20, $$""" "lc":{{cap}} """)));

        Assert.True(past ? IsRed(raster, 75, 50) : IsClear(raster, 75, 50));
    }

    [Theory]
    [InlineData(1, 4, true)]
    [InlineData(1, 1, false)]
    [InlineData(2, 4, false)]
    [InlineData(3, 4, false)]
    public void LineJoinsAndTheMiterLimitShapeCorners(int join, int limit, bool sharp)
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 50, 50) + "," + Stroke(Red, 20, $$""" "lj":{{join}},"ml":{{limit}} """)));

        Assert.True(sharp ? IsRed(raster, 16, 16) : IsClear(raster, 16, 16));
    }

    [Fact]
    public void TheAnimatedMiterLimitWinsOverTheFixedOne()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 50, 50) + "," + Stroke(Red, 20, """ "lj":1,"ml":4,"ml2":{"a":0,"k":1} """)));

        Assert.True(IsClear(raster, 16, 16));
    }

    [Fact]
    public void DashesAlternateRepeatAndShiftByTheirOffset()
    {
        string line = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[0,50],[100,50]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}""";
        string Dashed(string dashes) => ShapeLayer(line + "," + Stroke(Red, 10, $$""" "lc":1,"d":[{{dashes}}] """));

        using Raster<Rgba8> plain = Draw(Dashed("""{"n":"d","v":{"a":0,"k":10}},{"n":"g","v":{"a":0,"k":10}}"""));
        Assert.True(IsRed(plain, 5, 50));
        Assert.True(IsClear(plain, 15, 50));
        Assert.True(IsRed(plain, 25, 50));

        using Raster<Rgba8> shifted = Draw(Dashed("""{"n":"d","v":{"a":0,"k":10}},{"n":"g","v":{"a":0,"k":10}},{"n":"o","v":{"a":0,"k":10}}"""));
        Assert.True(IsClear(shifted, 5, 50));
        Assert.True(IsRed(shifted, 15, 50));

        // An odd list runs again with dashes and gaps changed about: 10 on, 10 off.
        using Raster<Rgba8> odd = Draw(Dashed("""{"n":"d","v":{"a":0,"k":10}}"""));
        Assert.True(IsRed(odd, 5, 50));
        Assert.True(IsClear(odd, 15, 50));
    }

    [Fact]
    public void ALinearGradientRunsFromStartToEndWithItsOpacityStops()
    {
        static string Gradient(string stops) => $$"""{"ty":"gf","t":1,"s":{{Fixed("[10,0]")}},"e":{{Fixed("[90,0]")}},"g":{"p":2,"k":{{Fixed($"[{stops}]")}}},"o":{{Fixed("100")}}}""";

        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + Gradient("0,1,0,0,1,0,0,1")));
        Assert.True(IsRed(raster, 5, 50));
        Assert.True(Is(raster, 95, 50, 0, 0, 255));
        Assert.True(Is(raster, 50, 50, 126, 0, 129, tolerance: 12));

        using Raster<Rgba8> fading = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + Gradient("0,1,0,0,1,1,0,0,0,1,1,0")));
        Assert.True(IsRed(fading, 5, 50));
        Assert.True(IsClear(fading, 97, 50));
        Assert.True(Is(fading, 50, 50, 255, 0, 0, 126, tolerance: 12));
    }

    [Fact]
    public void ARadialGradientSpreadsFromItsCenterAndTheHighlightMovesTheFocus()
    {
        static string Gradient(int highlight) => $$"""{"ty":"gf","t":2,"s":{{Fixed("[50,50]")}},"e":{{Fixed("[90,50]")}},"h":{{Fixed($"{highlight}")}},"a":{{Fixed("0")}},"g":{"p":2,"k":{{Fixed("[0,1,0,0,1,0,0,1]")}}},"o":{{Fixed("100")}}}""";

        using Raster<Rgba8> centered = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + Gradient(0)));
        Assert.True(IsRed(centered, 50, 50));
        Assert.True(Is(centered, 95, 50, 0, 0, 255));

        using Raster<Rgba8> moved = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + Gradient(75)));
        Assert.True(Is(moved, 80, 50, 255, 0, 0, tolerance: 20));
    }

    [Fact]
    public void AGradientStrokePaintsTheOutline()
    {
        string stroke = $$"""{"ty":"gs","t":1,"s":{{Fixed("[10,0]")}},"e":{{Fixed("[90,0]")}},"g":{"p":2,"k":{{Fixed("[0,1,0,0,1,0,0,1]")}}},"o":{{Fixed("100")}},"w":{{Fixed("10")}}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 80, 80) + "," + stroke));

        Assert.True(IsRed(raster, 10, 50));
        Assert.True(Is(raster, 90, 50, 0, 0, 255));
        Assert.True(IsClear(raster, 50, 50));
    }

    [Fact]
    public void ColoursOpacitiesAndGradientsAnimate()
    {
        const string Ease = "\"o\":{\"x\":0,\"y\":0},\"i\":{\"x\":1,\"y\":1}";
        static string Keys(string from, string to) => "{\"a\":1,\"k\":[{\"t\":0,\"s\":[" + from + "]," + Ease + "},{\"t\":10,\"s\":[" + to + "]}]}";

        string fill = "{\"ty\":\"fl\",\"c\":" + Keys("1,0,0", "0,0,1") + ",\"o\":" + Keys("100", "0") + "}";
        using Raster<Rgba8> solid = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + fill), 0.5);
        Assert.True(Is(solid, 50, 50, 128, 0, 128, 128));

        string gradient = "{\"ty\":\"gf\",\"t\":1,\"s\":" + Fixed("[0,0]") + ",\"e\":" + Fixed("[100,0]") + ",\"o\":" + Fixed("100")
            + ",\"g\":{\"p\":2,\"k\":" + Keys("0,1,0,0,1,1,0,0", "0,0,0,1,1,0,0,1") + "}}";
        using Raster<Rgba8> blended = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + gradient), 0.5);
        Assert.True(Is(blended, 50, 50, 128, 0, 128));
    }

    [Fact]
    public void TheHighlightAngleTurnsTheFocus()
    {
        string gradient = "{\"ty\":\"gf\",\"t\":2,\"s\":" + Fixed("[50,50]") + ",\"e\":" + Fixed("[90,50]") + ",\"h\":" + Fixed("75") + ",\"a\":" + Fixed("180")
            + ",\"o\":" + Fixed("100") + ",\"g\":{\"p\":2,\"k\":" + Fixed("[0,1,0,0,1,0,0,1]") + "}}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 100, 100) + "," + gradient));

        Assert.True(Is(raster, 20, 50, 255, 0, 0, tolerance: 20));
    }

    [Fact]
    public void AStarTurnsAndRoundsItsInnerPoints()
    {
        static string Star(int rotation, int inner) => "{\"ty\":\"sr\",\"sy\":1,\"p\":" + Fixed("[50,50]") + ",\"pt\":" + Fixed("4") + ",\"r\":" + Fixed($"{rotation}")
            + ",\"or\":" + Fixed("45") + ",\"os\":" + Fixed("0") + ",\"ir\":" + Fixed("15") + ",\"is\":" + Fixed($"{inner}") + "}";

        using Raster<Rgba8> turned = Draw(ShapeLayer(Star(45, 0) + "," + Fill(Red)));
        Assert.True(IsClear(turned, 50, 12));
        Assert.True(IsRed(turned, 74, 26));

        // Roundness at the inner points draws the edges in between them and the outer points.
        Assert.True(IsRed(Draw(ShapeLayer(Star(0, 0) + "," + Fill(Red))), 54, 23));
        Assert.True(IsClear(Draw(ShapeLayer(Star(0, 200) + "," + Fill(Red))), 54, 23));
    }

    [Fact]
    public void HiddenShapesAreLeftOut()
    {
        string hidden = "{\"ty\":\"fl\",\"hd\":true,\"c\":" + Fixed("[0,0,1]") + ",\"o\":" + Fixed("100") + "}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + hidden + "," + Fill(Red)));

        Assert.True(IsRed(raster, 50, 50));
    }

    private static string Trim(double start, double end, double offset = 0, int mode = 1) =>
        $$"""{"ty":"tm","s":{{Fixed($"{start}")}},"e":{{Fixed($"{end}")}},"o":{{Fixed($"{offset}")}},"m":{{mode}}}""";

    [Fact]
    public void TrimKeepsAPartOfEachOutlineByItsLength()
    {
        // The rectangle starts at its top right and runs clockwise: a quarter is the right side.
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + Trim(0, 25) + "," + Stroke(Red, 6)));
        Assert.True(IsRed(raster, 80, 50));
        Assert.True(IsClear(raster, 50, 80));
        Assert.True(IsClear(raster, 50, 20));

        // Turned by a quarter it is the bottom, and past the end it goes on from the start.
        using Raster<Rgba8> turned = Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + Trim(0, 25, 90) + "," + Stroke(Red, 6)));
        Assert.True(IsRed(turned, 50, 80));
        Assert.True(IsClear(turned, 80, 50));

        using Raster<Rgba8> wrapped = Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + Trim(0, 50, -90) + "," + Stroke(Red, 6)));
        Assert.True(IsRed(wrapped, 50, 20));
        Assert.True(IsRed(wrapped, 80, 50));
        Assert.True(IsClear(wrapped, 50, 80));
    }

    [Fact]
    public void TrimOfNothingDrawsNothingAndOfAllDrawsAll()
    {
        Assert.True(IsClear(Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + Trim(40, 40) + "," + Fill(Red))), 50, 50));
        Assert.True(IsRed(Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + Trim(100, 0) + "," + Fill(Red))), 50, 50));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void TrimRunsAlongEachShapeOrAllOfThemAsOne(int mode, bool second)
    {
        string lines = """
            {"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[10,30],[90,30]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}},
            {"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[10,70],[90,70]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}
            """;
        using Raster<Rgba8> raster = Draw(ShapeLayer(lines + "," + Trim(0, 50, mode: mode) + "," + Stroke(Red, 6)));

        Assert.True(IsRed(raster, 20, 30));
        Assert.Equal(second, IsRed(raster, 20, 70));
    }

    [Fact]
    public void ATrimAfterAGroupCutsTheShapesInsideIt()
    {
        string group = Group(Rect(50, 50, 60, 60) + "," + Stroke(Red, 6));
        using Raster<Rgba8> raster = Draw(ShapeLayer(group + "," + Trim(0, 25)));

        Assert.True(IsRed(raster, 80, 50));
        Assert.True(IsClear(raster, 20, 50));
    }

    private static string Mask(string mode, double x, double width, int opacity = 100, bool inverted = false, string extra = "") =>
        $$$"""{"mode":"{{{mode}}}","inv":{{{(inverted ? "true" : "false")}}},"o":{{{Fixed($"{opacity}")}}}{{{extra}}},"pt":{"a":0,"k":{"c":true,"v":[[{{{x}}},0],[{{{x + width}}},0],[{{{x + width}}},100],[{{{x}}},100]],"i":[[0,0],[0,0],[0,0],[0,0]],"o":[[0,0],[0,0],[0,0],[0,0]]} } }""";

    private static Raster<Rgba8> Masked(params string[] masks) => Draw(Solid("#ff0000", $$""" "hasMask":true,"masksProperties":[{{string.Join(",", masks)}}] """));

    [Fact]
    public void MasksAddSubtractAndIntersect()
    {
        using Raster<Rgba8> added = Masked(Mask("a", 0, 30), Mask("a", 60, 20));
        Assert.True(IsRed(added, 10, 50));
        Assert.True(IsClear(added, 45, 50));
        Assert.True(IsRed(added, 70, 50));

        using Raster<Rgba8> subtracted = Masked(Mask("s", 0, 30));
        Assert.True(IsClear(subtracted, 10, 50));
        Assert.True(IsRed(subtracted, 50, 50));

        using Raster<Rgba8> intersected = Masked(Mask("a", 0, 60), Mask("i", 30, 60));
        Assert.True(IsClear(intersected, 10, 50));
        Assert.True(IsRed(intersected, 45, 50));
        Assert.True(IsClear(intersected, 75, 50));

        using Raster<Rgba8> none = Masked(Mask("n", 0, 10));
        Assert.True(IsRed(none, 50, 50));
    }

    [Fact]
    public void MasksLightenDarkenAndDiffer()
    {
        using Raster<Rgba8> lighter = Masked(Mask("a", 0, 30), Mask("l", 60, 20));
        Assert.True(IsRed(lighter, 10, 50));
        Assert.True(IsRed(lighter, 70, 50));
        Assert.True(IsClear(lighter, 45, 50));

        using Raster<Rgba8> darker = Masked(Mask("a", 0, 60), Mask("d", 40, 60));
        Assert.True(IsRed(darker, 50, 50));
        Assert.True(IsClear(darker, 20, 50));
        Assert.True(IsClear(darker, 80, 50));

        using Raster<Rgba8> different = Masked(Mask("a", 0, 60), Mask("f", 40, 60));
        Assert.True(IsRed(different, 20, 50));
        Assert.True(IsClear(different, 50, 50));
        Assert.True(IsRed(different, 80, 50));

        // The first mask starts from nothing when it differs.
        using Raster<Rgba8> alone = Masked(Mask("f", 0, 30));
        Assert.True(IsRed(alone, 10, 50));
        Assert.True(IsClear(alone, 50, 50));
    }

    [Theory]
    [InlineData(10, 45, true)]
    [InlineData(0, 45, false)]
    [InlineData(-10, 35, false)]
    [InlineData(0, 35, true)]
    public void AMasksExpansionGrowsAndShrinksIt(int expansion, int x, bool shown)
    {
        using Raster<Rgba8> raster = Masked(Mask("a", 0, 40, extra: ",\"x\":" + Fixed($"{expansion}")));

        Assert.Equal(shown, IsRed(raster, x, 50));
    }

    [Fact]
    public void AMasksFeatherSoftensItsEdge()
    {
        using Raster<Rgba8> sharp = Masked(Mask("a", -50, 100));
        using Raster<Rgba8> soft = Masked(Mask("a", -50, 100, extra: ",\"f\":" + Fixed("[20,20]")));

        Assert.True(IsRed(sharp, 45, 50));
        Assert.True(IsClear(sharp, 55, 50));

        // Half the mask at the edge, more to the inside, less to the outside.
        Assert.InRange(soft.GetPixel(50, 50).A, 100, 155);
        Assert.InRange(soft.GetPixel(42, 50).A, 180, 250);
        Assert.InRange(soft.GetPixel(58, 50).A, 5, 75);
    }

    [Theory]
    [InlineData(0, 0, 0, 255)]
    [InlineData(1, 0, 0, 0)]
    [InlineData(2, 255, 0, 255)]
    [InlineData(10, 255, 0, 255)]
    [InlineData(16, 255, 0, 255)]
    public void ALayersBlendModeMixesItWithTheLayersUnderIt(int mode, int r, int g, int b)
    {
        using Raster<Rgba8> raster = Draw(Solid("#0000ff", $"\"bm\":{mode}") + "," + Solid("#ff0000"));

        Assert.True(Is(raster, 50, 50, r, g, b));
    }

    [Fact]
    public void GroupsAndStylesTakeBlendModesToo()
    {
        string under = Rect(50, 50, 80, 80) + "," + Fill(Red);
        string blue = "{\"ty\":\"fl\",\"bm\":1,\"c\":" + Fixed("[0,0,1]") + ",\"o\":" + Fixed("100") + "}";
        using Raster<Rgba8> style = Draw(ShapeLayer(Group(Rect(50, 50, 40, 40) + "," + blue) + "," + Group(under)));
        using Raster<Rgba8> group = Draw(ShapeLayer(
            "{\"ty\":\"gr\",\"bm\":1,\"it\":[" + Rect(50, 50, 40, 40) + "," + Fill(Blue) + "]}," + Group(under)));

        Assert.True(Is(style, 50, 50, 0, 0, 0));
        Assert.True(Is(group, 50, 50, 0, 0, 0));
        Assert.True(IsRed(style, 15, 50));
        Assert.True(IsRed(group, 15, 50));
    }

    [Fact]
    public void BlendModesInAPrecompositionMixWithItsOwnLayersOnly()
    {
        string assets = "\"assets\":[{\"id\":\"a\",\"layers\":[" + Solid("#0000ff", "\"bm\":1") + "]}]";
        using Raster<Rgba8> raster = Draw("""{"ty":0,"refId":"a","w":100,"h":100,"ip":0,"op":10,"st":0,"ks":{}},""" + Solid("#ff0000"), extra: assets);

        Assert.True(Is(raster, 50, 50, 0, 0, 255));
    }

    [Fact]
    public void AnUnknownBlendModeIsAWarning()
    {
        LottieAnimation animation = Load(Anim(Solid("#ff0000", "\"bm\":99")));

        Assert.Equal("Lottie.Unsupported", Assert.Single(animation.Warnings).Id);
    }

    [Fact]
    public void MasksInvertAndTakeTheirOpacity()
    {
        using Raster<Rgba8> inverted = Masked(Mask("a", 0, 30, inverted: true));
        Assert.True(IsClear(inverted, 10, 50));
        Assert.True(IsRed(inverted, 50, 50));

        using Raster<Rgba8> half = Masked(Mask("a", 0, 50, 50));
        Assert.True(Is(half, 25, 50, 255, 0, 0, 128));
        Assert.True(IsClear(half, 75, 50));

        using Raster<Rgba8> partly = Masked(Mask("a", 0, 100), Mask("s", 0, 50, 50));
        Assert.True(Is(partly, 25, 50, 255, 0, 0, 128));
        Assert.True(IsRed(partly, 75, 50));

        using Raster<Rgba8> kept = Masked(Mask("a", 0, 100), Mask("i", 0, 50, 50));
        Assert.True(Is(kept, 25, 50, 255, 0, 0, 128));
        Assert.True(IsClear(kept, 75, 50));

        using Raster<Rgba8> both = Masked(Mask("a", 0, 30, 50, inverted: true));
        Assert.True(IsClear(both, 10, 50));
        Assert.True(Is(both, 50, 50, 255, 0, 0, 128));
    }

    [Theory]
    [InlineData(1, 255, 0)]
    [InlineData(2, 0, 255)]
    [InlineData(3, 255, 0)]
    [InlineData(4, 0, 255)]
    public void TrackMattesShapeByAlphaOrLuma(int type, int left, int right)
    {
        // A white square on the left is the matte: it has alpha and full luma there, neither on the right.
        string matte = Solid("#ffffff", """ "td":1 """, width: 50);
        using Raster<Rgba8> raster = Draw(matte + "," + Solid("#ff0000", $$""" "tt":{{type}} """));

        Assert.Equal(left, raster.GetPixel(25, 50).A);
        Assert.Equal(right, raster.GetPixel(75, 50).A);
    }

    [Fact]
    public void ALumaMatteTakesTheBrightnessOfItsSource()
    {
        using Raster<Rgba8> raster = Draw(Solid("#00ff00", """ "td":1 """) + "," + Solid("#ff0000", """ "tt":3 """));

        // Rec. 709: green counts 0.7152.
        Assert.InRange(raster.GetPixel(50, 50).A, 180, 185);
    }

    [Fact]
    public void AMatteSourceNamedByItsIndexMayStandAnywhereAndBeHidden()
    {
        string matte = Solid("#ffffff", """ "ind":5,"td":1,"hd":true """, width: 50);
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", """ "tt":1,"tp":5 """, height: 40) + "," + Solid("#0000ff", transform: """ "p":{"a":0,"k":[0,60]} """) + "," + matte);

        Assert.True(IsRed(raster, 25, 20));
        Assert.True(IsClear(raster, 75, 20));
        Assert.True(Is(raster, 75, 70, 0, 0, 255));
    }

    private static string Comp(string layers) => $$""" "assets":[{"id":"inner","layers":[{{layers}}]}] """;

    private static string Precomp(string extra = "", int w = 100, int h = 100) =>
        $$"""{"ty":0,"refId":"inner","ip":0,"op":10,"w":{{w}},"h":{{h}},"ks":{}{{(extra.Length > 0 ? "," + extra : "")}}}""";

    [Fact]
    public void APrecompositionDrawsItsLayersClippedToItsSize()
    {
        using Raster<Rgba8> raster = Draw(Precomp(w: 50, h: 50), extra: Comp(Solid("#ff0000")));

        Assert.True(IsRed(raster, 25, 25));
        Assert.True(IsClear(raster, 75, 25));
    }

    [Theory]
    [InlineData("\"st\":5", 0.4, false)]
    [InlineData("\"st\":5", 0.7, true)]
    [InlineData("\"sr\":2", 0.3, false)]
    [InlineData("\"sr\":2", 0.5, true)]
    [InlineData("\"tm\":{\"a\":0,\"k\":0}", 0.5, false)]
    [InlineData("\"tm\":{\"a\":0,\"k\":0.3}", 0, true)]
    public void PrecompositionTimeStartsStretchesAndRemaps(string timing, double time, bool shows)
    {
        // Inside, the solid shows from frame 2.
        string inner = """{"ty":1,"ip":2,"op":10,"sw":100,"sh":100,"sc":"#ff0000","ks":{}}""";
        using Raster<Rgba8> raster = Draw(Precomp(timing), time, Comp(inner));

        Assert.Equal(shows, IsRed(raster, 50, 50));
    }

    [Fact]
    public void APrecompositionThatHoldsItselfIsCut()
    {
        LottieAnimation animation = Load(Anim(Precomp(), Comp(Precomp() + "," + Solid("#ff0000"))));

        Assert.Equal("Lottie.Cycle", Assert.Single(animation.Warnings).Id);
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
        Assert.True(IsRed(raster, 50, 50));
    }

    [Fact]
    public void PrecompositionsThatMultiplyPastTheLimitAreRefused()
    {
        // Each holds the next twice over: 2 to the 30th layers in all.
        string assets = string.Join(",", Enumerable.Range(0, 30).Select(i =>
            $$$"""{"id":"c{{{i}}}","layers":[{"ty":0,"refId":"c{{{i + 1}}}","ks":{}},{"ty":0,"refId":"c{{{i + 1}}}","ks":{}}]}"""));

        Assert.Throws<LimitExceededException>(() => Load(Anim("""{"ty":0,"refId":"c0","ks":{}}""", $$""" "assets":[{{assets}},{"id":"c30","layers":[]}] """)));
    }

    [Fact]
    public void SlotsGiveAPropertyItsValue()
    {
        string fill = """{"ty":"fl","c":{"sid":"tint"},"o":{"a":0,"k":100}}""";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + fill), extra: """ "slots":{"tint":{"p":{"a":0,"k":[1,0,0]}}} """);

        Assert.True(IsRed(raster, 50, 50));
    }

    [Fact]
    public void ColoursOfOldBodymovinRunTo255()
    {
        using Raster<Rgba8> raster = Load($$"""{"v":"4.0.0","w":100,"h":100,"fr":10,"ip":0,"op":10,"layers":[{{ShapeLayer(Rect(50, 50, 40, 40) + "," + Fill("255,0,0"))}}]}""").Rasterize<Rgba8>();

        Assert.True(IsRed(raster, 50, 50));
    }

    private static string Png(Rgba8 color)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(10, 10, color);
        using MemoryStream stream = new();
        raster.Save(stream, Egami.Formats.Png.PngFormat.Info);
        return Convert.ToBase64String(stream.ToArray());
    }

    private static string Picture(string asset) => Anim("""{"ty":2,"refId":"pic","ip":0,"op":10,"ks":{}}""", $$""" "assets":[{"id":"pic","w":40,"h":40,{{asset}}}] """);

    [Fact]
    public void AnEmbeddedPictureCoversItsBox()
    {
        using Raster<Rgba8> raster = Load(Picture($$""" "u":"","p":"data:image/png;base64,{{Png(new Rgba8(255, 0, 0, 255))}}","e":1 """)).Rasterize<Rgba8>();

        Assert.True(IsRed(raster, 30, 30));
        Assert.True(IsClear(raster, 50, 50));
    }

    [Fact]
    public void APictureOutsideTheFileNeedsAResolver()
    {
        string json = Picture(""" "u":"images/","p":"red.png" """);
        byte[] png = Convert.FromBase64String(Png(new Rgba8(255, 0, 0, 255)));

        LottieAnimation closed = Load(json);
        Assert.Equal("Lottie.Image", Assert.Single(closed.Warnings).Id);
        Assert.True(IsClear(closed.Rasterize<Rgba8>(), 30, 30));

        List<Uri> asked = [];
        LottieAnimation open = Load(json, new LottieLoadOptions
        {
            BaseUri = new Uri("file:///animations/a.json"),
            Resolver = uri =>
            {
                asked.Add(uri);
                return new MemoryStream(png);
            },
        });
        Assert.Empty(open.Warnings);
        Assert.Equal("file:///animations/images/red.png", Assert.Single(asked).AbsoluteUri);
        Assert.True(IsRed(open.Rasterize<Rgba8>(), 30, 30));
    }

    [Theory]
    [InlineData("\"p\":\"data:image/png;base64,!!!\"")]
    [InlineData("\"p\":\"data:image/png;base64,AAAA\"")]
    [InlineData("\"p\":\"data:image/png,abc\"")]
    [InlineData("\"p\":\"\"")]
    public void ABrokenPictureIsAWarning(string asset)
    {
        LottieAnimation animation = Load(Picture(asset));

        Assert.Equal("Lottie.Image", Assert.Single(animation.Warnings).Id);
    }

    private static string Repeater(double copies, string position, string extra = "", int composite = 1, double offset = 0) =>
        "{\"ty\":\"rp\",\"c\":" + Fixed($"{copies}") + ",\"o\":" + Fixed($"{offset}") + $",\"m\":{composite},\"tr\":{{\"p\":" + Fixed(position) + (extra.Length > 0 ? "," + extra : "") + "}}";

    private static string Merge(int mode) => $$"""{"ty":"mm","mm":{{mode}}}""";

    [Fact]
    public void ARepeaterDrawsWhatStandsBeforeItForEachCopy()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(15, 50, 20, 20) + "," + Fill(Red) + "," + Repeater(3, "[30,0]")));

        Assert.True(IsRed(raster, 15, 50));
        Assert.True(IsRed(raster, 45, 50));
        Assert.True(IsRed(raster, 75, 50));
        Assert.True(IsClear(raster, 30, 50));
        Assert.True(IsClear(raster, 95, 50));
    }

    [Fact]
    public void AStyleAfterARepeaterPaintsItsCopies()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(15, 50, 20, 20) + "," + Repeater(3, "[30,0]") + "," + Fill(Red)));

        Assert.True(IsRed(raster, 15, 50));
        Assert.True(IsRed(raster, 75, 50));
        Assert.True(IsClear(raster, 30, 50));
    }

    [Fact]
    public void ARepeatersOffsetScaleAndRotationCompound()
    {
        // Offset by one, the first copy stands where the second would; each copy twice the one before about its anchor.
        using Raster<Rgba8> moved = Draw(ShapeLayer(Rect(15, 50, 20, 20) + "," + Fill(Red) + "," + Repeater(1, "[30,0]", offset: 1)));
        Assert.True(IsClear(moved, 15, 50));
        Assert.True(IsRed(moved, 45, 50));

        string scale = "\"a\":" + Fixed("[50,50]") + ",\"s\":" + Fixed("[200,200]");
        using Raster<Rgba8> scaled = Draw(ShapeLayer(Rect(50, 50, 10, 10) + "," + Stroke(Red, 2) + "," + Repeater(3, "[0,0]", scale)));
        Assert.True(IsRed(scaled, 55, 50));
        Assert.True(IsRed(scaled, 60, 50));
        Assert.True(IsRed(scaled, 70, 50));

        string turn = "\"a\":" + Fixed("[50,50]") + ",\"r\":" + Fixed("90");
        using Raster<Rgba8> turned = Draw(ShapeLayer(Rect(80, 50, 10, 10) + "," + Fill(Red) + "," + Repeater(2, "[0,0]", turn)));
        Assert.True(IsRed(turned, 80, 50));
        Assert.True(IsRed(turned, 50, 80));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void ARepeatersCompositeSaysWhichCopyIsOnTop(int composite, bool firstOnTop)
    {
        // Two copies of a red square with a blue rim, overlapping, the second fading to half.
        string opacity = "\"so\":" + Fixed("100") + ",\"eo\":" + Fixed("0");
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(40, 50, 40, 40) + "," + Stroke(Blue, 4) + "," + Fill(Red) + "," + Repeater(2, "[20,0]", opacity, composite)));

        Assert.Equal(firstOnTop, Is(raster, 60, 40, 0, 0, 255));
        Assert.Equal(firstOnTop, IsRed(raster, 40, 60));
        Assert.True(Is(raster, 70, 50, 255, 0, 0, 128));
    }

    [Theory]
    [InlineData(1, true, true, true)]
    [InlineData(2, true, true, true)]
    [InlineData(3, true, false, false)]
    [InlineData(4, false, true, false)]
    [InlineData(5, true, false, true)]
    public void MergePathsJoinsTheShapesAsItsModeSays(int mode, bool firstOnly, bool both, bool secondOnly)
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(
            Rect(35, 50, 40, 40) + "," + Rect(65, 50, 40, 40) + "," + Merge(mode) + "," + Fill(Red)));

        Assert.Equal(firstOnly, IsRed(raster, 25, 50));
        Assert.Equal(both, IsRed(raster, 50, 50));
        Assert.Equal(secondOnly, IsRed(raster, 75, 50));
    }

    [Fact]
    public void AStyleBeforeMergePathsIsNotDrawn()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + Fill(Red) + "," + Merge(2)));

        Assert.True(IsClear(raster, 50, 50));
    }

    [Theory]
    [InlineData(10, 25, true)]
    [InlineData(10, 15, false)]
    [InlineData(-10, 35, false)]
    [InlineData(-10, 45, true)]
    public void OffsetPathsGrowsAndShrinksTheShape(int amount, int x, bool painted)
    {
        string offset = "{\"ty\":\"op\",\"a\":" + Fixed($"{amount}") + ",\"lj\":1,\"ml\":4}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + offset + "," + Fill(Red)));

        Assert.Equal(painted, IsRed(raster, x, 50));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ZigZagSwingsTheOutlineOneWayAndTheOther(int pointType)
    {
        // A line across the middle with three ridges: the points alternate below and above it, starting at its ends.
        string line = """{"ty":"sh","ks":{"a":0,"k":{"c":false,"v":[[10,50],[90,50]],"i":[[0,0],[0,0]],"o":[[0,0],[0,0]]}}}""";
        string zigzag = "{\"ty\":\"zz\",\"s\":" + Fixed("20") + ",\"r\":" + Fixed("3") + ",\"pt\":" + Fixed($"{pointType}") + "}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(line + "," + zigzag + "," + Stroke(Red, 4)));

        Assert.True(IsRed(raster, 30, 30));
        Assert.True(IsRed(raster, 50, 70));
        Assert.True(IsRed(raster, 70, 30));
        Assert.True(IsClear(raster, 50, 50));
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(0, true)]
    public void RoundCornersRoundsSharpCorners(int radius, bool corner)
    {
        string round = "{\"ty\":\"rd\",\"r\":" + Fixed($"{radius}") + "}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 60, 60) + "," + round + "," + Fill(Red)));

        Assert.Equal(corner, IsRed(raster, 22, 22));
        Assert.True(IsRed(raster, 50, 22));
        Assert.True(IsRed(raster, 30, 30));
    }

    [Theory]
    [InlineData(-50, false, false, true)]
    [InlineData(0, false, true, false)]
    [InlineData(50, true, true, false)]
    public void PuckerAndBloatBendsTheSides(int amount, bool beyondASide, bool insideASide, bool beyondACorner)
    {
        // A negative amount pushes the corners of a square out and pulls its sides in; a positive one the other way around.
        string pucker = "{\"ty\":\"pb\",\"a\":" + Fixed($"{amount}") + "}";
        using Raster<Rgba8> raster = Draw(ShapeLayer(Rect(50, 50, 40, 40) + "," + pucker + "," + Fill(Red)));

        Assert.Equal(beyondASide, IsRed(raster, 73, 50));
        Assert.Equal(insideASide, IsRed(raster, 68, 50));
        Assert.Equal(beyondACorner, IsRed(raster, 71, 71));
        Assert.True(IsRed(raster, 50, 50));
    }

    [Fact]
    public void RepeatersWithinRepeatersEndAtTheWorkLimit()
    {
        string repeat = Repeater(1024, "[0,0]");
        LottieAnimation animation = Load(Anim(ShapeLayer(Rect(50, 50, 90, 90) + "," + Fill(Red) + "," + repeat + "," + repeat + "," + repeat)));

        Assert.Throws<LimitExceededException>(() => animation.Rasterize<Rgba8>());
    }

    [Fact]
    public void WhatIsNotDrawnIsAWarning()
    {
        string layers = """
            {"ty":5,"ks":{}},
            {"ty":4,"ddd":1,"bm":3,"ef":[{"ty":5}],"ks":{"o":{"a":0,"k":100,"x":"wiggle(1,5)"}},"shapes":[{"ty":"tw"},{"ty":"qq"}]},
            {"ty":0,"refId":"missing","ks":{}}
            """;

        LottieAnimation animation = Load(Anim(layers));

        string[] ids = [.. animation.Warnings.Select(w => w.Id).Distinct().Order()];
        Assert.Equal(["Lottie.Expression", "Lottie.MissingAsset", "Lottie.ThreeD", "Lottie.Unsupported"], ids);
        Assert.Contains(animation.Warnings, w => w.Message == "Twist is not applied.");
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
        Assert.True(IsClear(raster, 50, 50));
    }

    [Fact]
    public void WarningsReachTheContextsDiagnostics()
    {
        List<EgamiDiagnostic> seen = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = seen.Add };

        Load(Anim("""{"ty":4,"ks":{},"shapes":[{"ty":"tw"}]}"""), new LottieLoadOptions { Context = context });

        Assert.Contains(seen, d => d.Id == "Lottie.Unsupported");
    }

    [Fact]
    public void RoundTripsOfNumbersOutOfReachDoNotHang()
    {
        using Raster<Rgba8> raster = Draw(ShapeLayer(
            Rect(1e300, -1e300, 1e300, 1e300) + "," + Ellipse(50, 50, 1e30, 1e30) + "," + Stroke(Red, 1e30, """ "d":[{"n":"d","v":{"a":0,"k":1e-30}}] """),
            transform: """ "s":{"a":0,"k":[1e300,1e300]},"sk":{"a":0,"k":90} """));

        Assert.Equal(100, raster.Width);
    }

    // A square that moves for half the animation and then stays.
    private static string Moving() => Anim(Solid("#ff0000", transform: """ "p":{"a":1,"k":[{"t":0,"s":[0,0],"o":{"x":0,"y":0},"i":{"x":1,"y":1}},{"t":5,"s":[50,0]}]} """, width: 10, height: 10));

    [Fact]
    public void AnAnimationHasAFrameForEachMomentAndMergesEqualOnes()
    {
        using Raster<Rgba8> merged = Load(Moving()).RasterizeAnimation<Rgba8>();
        Assert.Equal(6, merged.FrameCount);
        Assert.Equal(TimeSpan.FromSeconds(0.5), merged.Frames[5].Metadata.Delay);
        Assert.Equal(0, merged.Metadata.LoopCount);

        using Raster<Rgba8> all = Load(Moving()).RasterizeAnimation<Rgba8>(new LottieAnimationOptions { MergeDuplicates = false });
        Assert.Equal(10, all.FrameCount);
        Assert.All(all.Frames, f => Assert.Equal(TimeSpan.FromSeconds(0.1), f.Metadata.Delay));
    }

    [Fact]
    public void TheDefaultFrameRateIsTheFilesCappedAtThirty()
    {
        string json = """{"w":10,"h":10,"fr":60,"ip":0,"op":60,"layers":[]}""";

        using Raster<Rgba8> animation = Load(json).RasterizeAnimation<Rgba8>(new LottieAnimationOptions { MergeDuplicates = false });

        Assert.Equal(30, animation.FrameCount);
    }

    [Fact]
    public void StartLengthAndFrameRatePickFrames()
    {
        LottieAnimation animation = Load(Moving());

        Assert.Throws<ArgumentOutOfRangeException>(() => new LottieAnimationOptions { Length = TimeSpan.Zero });
        List<LottieFrame<Rgba8>> frames = [.. animation.RenderFrames<Rgba8>(new LottieAnimationOptions { Start = TimeSpan.FromSeconds(0.2), Length = TimeSpan.FromSeconds(0.2), FrameRate = 20 })];

        Assert.Equal([0.2, 0.25, 0.3, 0.35], frames.Select(f => f.Time.TotalSeconds));
        Assert.All(frames, f => f.Raster.Dispose());
    }

    [Fact]
    public void FramesAreTheSameOnOneThreadAndOnMany()
    {
        LottieAnimation animation = Load(Moving());
        using Raster<Rgba8> one = animation.RasterizeAnimation<Rgba8>(new LottieAnimationOptions { Render = new LottieRenderOptions { Context = EgamiContext.Default with { MaxParallelism = 1 } } });
        using Raster<Rgba8> many = animation.RasterizeAnimation<Rgba8>(new LottieAnimationOptions { Render = new LottieRenderOptions { Context = EgamiContext.Default with { MaxParallelism = 8 } } });

        Assert.Equal(one.FrameCount, many.FrameCount);
        for (int f = 0; f < one.FrameCount; f++)
        {
            for (int y = 0; y < one.Height; y++)
            {
                Assert.True(one.Frames[f].Row(y).SequenceEqual(many.Frames[f].Row(y)));
            }
        }
    }

    [Fact]
    public void RenderOptionsSizeAndBackground()
    {
        LottieAnimation animation = Load(Anim(Solid("#ff0000", width: 50)));

        using Raster<Rgba8> wide = animation.Rasterize<Rgba8>(options: new LottieRenderOptions { Width = 200, Background = new RgbaF32(0, 0, 1, 1) });
        Assert.Equal((200, 200), (wide.Width, wide.Height));
        Assert.True(IsRed(wide, 90, 100));
        Assert.True(Is(wide, 110, 100, 0, 0, 255));

        using Raster<Rgba8> tall = animation.Rasterize<Rgba8>(options: new LottieRenderOptions { Height = 50 });
        Assert.Equal((50, 50), (tall.Width, tall.Height));
    }

    [Fact]
    public void PastTheEndShowsTheLastMoment()
    {
        using Raster<Rgba8> raster = Load(Moving()).Rasterize<Rgba8>(TimeSpan.FromSeconds(100));

        Assert.True(IsRed(raster, 55, 5));
    }

    [Fact]
    public void DrawingOnACanvasStretchesIntoTheBox()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(100, 100);
        using (RasterCanvas<Rgba8> canvas = raster.CreateCanvas())
        {
            Load(Anim(Solid("#ff0000", width: 200, height: 200))).Draw(canvas, new RectF(10, 20, 40, 20));
        }

        Assert.True(IsRed(raster, 30, 30));
        Assert.True(IsClear(raster, 60, 30));
        Assert.True(IsClear(raster, 30, 50));
    }

    [Theory]
    [InlineData("""{"v":"5.5.2","fr":30,"ip":0,"op":60,"w":500,"h":500,"layers":[""", true)]
    [InlineData("""{"assets":[],"layers":[{"ddd":0,"ty":4,""", true)]
    [InlineData("""  {"assets":[{"id":"i","w":1,"h":1,"u":"","p":"data:image/png;base64,iVBOR""", true)]
    [InlineData("""{"nm":"x","fr":30,"w":1,"h":1}""", true)]
    [InlineData("""{"name":"egami","version":"1.0.0","files":[]}""", false)]
    [InlineData("""{"layers":[{"name":"a"}],"assets":[{"id":"a"}]}""", false)]
    [InlineData("""{"fr":1}""", false)]
    [InlineData("""[{"fr":30,"w":1,"h":1}]""", false)]
    [InlineData("<svg/>", false)]
    [InlineData("{oops", false)]
    public void DetectionLooksForLottiesKeys(string start, bool lottie)
    {
        Assert.Equal(lottie, VectorFormat.Lottie.Matches(Encoding.UTF8.GetBytes(start)));
    }

    [Fact]
    public void TheFormatLoadsEveryFrameAndARangeOfThem()
    {
        byte[] data = Encoding.UTF8.GetBytes(Moving());
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Lottie);

        RasterInfo info = Raster.Probe(data, context);
        Assert.Equal((VectorFormat.Lottie, 100, 100, 10), (info.Format, info.Width, info.Height, info.FrameCount));

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context);
        Assert.Equal(6, raster.FrameCount);

        using Raster<Rgba8> first = Raster.Load<Rgba8>(data, context, new ReaderOptions { Frames = ..1 });
        Assert.Equal(1, first.FrameCount);

        using Raster<Rgba8> larger = Raster.Load<Rgba8>(data, context, new VectorDecodeOptions { Dpi = 192, Frames = ..1 });
        Assert.Equal(200, larger.Width);

        using MemoryStream gif = new();
        raster.Save(gif, GifFormat.Info);
        using Raster<Rgba8> again = Raster.Load<Rgba8>(gif.ToArray());
        Assert.Equal(raster.FrameCount, again.FrameCount);
    }

    [Fact]
    public void FrameLimitsAreKept()
    {
        LottieAnimation animation = Load("""{"w":10,"h":10,"fr":30,"ip":0,"op":1000000,"layers":[]}""");

        Assert.Throws<LimitExceededException>(() => animation.RasterizeAnimation<Rgba8>());
        Assert.Throws<LimitExceededException>(() => Load("""{"w":1000000,"h":1000000,"fr":30,"ip":0,"op":1,"layers":[]}""").Rasterize<Rgba8>());
    }
}
