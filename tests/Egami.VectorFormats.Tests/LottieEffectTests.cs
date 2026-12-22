using System.Text;

using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>The effects that are drawn, and the loop expressions that are played.</summary>
public class LottieEffectTests
{
    private static string Value(string value) => "{\"a\":0,\"k\":" + value + "}";

    // An effect with the settings at their places; null is a setting without a value.
    private static string Effect(string name, params string?[] values) =>
        "{\"mn\":\"" + name + "\",\"ty\":5,\"en\":1,\"ef\":[" + string.Join(",", values.Select(v => v is null ? "{}" : "{\"v\":" + Value(v) + "}")) + "]}";

    // A solid of a colour with its top left corner at (x, y).
    private static string Solid(string color, string effects, int x = 0, int y = 0, int width = 100, int height = 100, string more = "") =>
        "{\"ty\":1,\"ip\":0,\"op\":100,\"st\":0,\"sw\":" + width + ",\"sh\":" + height + ",\"sc\":\"" + color + "\",\"ks\":{\"p\":" + Value($"[{x},{y}]")
        + "},\"ef\":[" + effects + "]" + (more.Length > 0 ? "," + more : "") + "}";

    private static LottieAnimation Load(string layer) => LottieAnimation.Load(
        Encoding.UTF8.GetBytes("{\"v\":\"5.7.0\",\"w\":100,\"h\":100,\"fr\":10,\"ip\":0,\"op\":100,\"layers\":[" + layer + "]}"));

    private static Raster<Rgba8> Draw(string layer)
    {
        LottieAnimation animation = Load(layer);
        Assert.Empty(animation.Warnings);
        return animation.Rasterize<Rgba8>();
    }

    private static void Near(Raster<Rgba8> raster, int x, int y, int r, int g, int b, int a = 255)
    {
        Rgba8 pixel = raster.GetPixel(x, y);
        Assert.InRange(pixel.A, a - 3, a + 3);
        if (a > 0)
        {
            Assert.InRange(pixel.R, r - 3, r + 3);
            Assert.InRange(pixel.G, g - 3, g + 3);
            Assert.InRange(pixel.B, b - 3, b + 3);
        }
    }

    [Fact]
    public void FillGivesEveryPixelTheColorAndScalesItsAlpha()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Fill", null, null, "[0,0,1,1]", null, null, null, "0.5"), 20, 20, 40, 40));

        Near(raster, 40, 40, 0, 0, 255, 128);
        Near(raster, 10, 10, 0, 0, 0, 0);
    }

    [Theory]
    [InlineData("#ffffff", 100, 0, 255, 0)]
    [InlineData("#000000", 100, 0, 0, 255)]
    [InlineData("#ffffff", 0, 255, 255, 255)]
    [InlineData("#ffffff", 50, 128, 255, 128)]
    public void TintMovesPixelsTowardTheColorOfTheirLuminance(string color, int amount, int r, int g, int b)
    {
        using Raster<Rgba8> raster = Draw(Solid(color, Effect("ADBE Tint", "[0,0,1,1]", "[0,1,0,1]", $"{amount}")));

        Near(raster, 50, 50, r, g, b);
    }

    [Theory]
    [InlineData("#ffffff", 0, 255, 0, 0)]
    [InlineData("#000000", 0, 0, 0, 255)]
    [InlineData("#808080", 0, 0, 255, 0)]
    [InlineData("#808080", 100, 128, 128, 128)]
    public void TritoneColorsShadowsMidtonesAndHighlights(string color, int blend, int r, int g, int b)
    {
        using Raster<Rgba8> raster = Draw(Solid(color, Effect("ADBE Tritone", "[1,0,0,1]", "[0,1,0,1]", "[0,0,1,1]", $"{blend}")));

        Near(raster, 50, 50, r, g, b);
    }

    [Theory]
    [InlineData(1, 128, 128, 128)]
    [InlineData(2, 128, 255, 255)]
    [InlineData(3, 255, 128, 255)]
    [InlineData(4, 255, 255, 128)]
    public void LevelsChangeTheChosenChannel(int channel, int r, int g, int b)
    {
        using Raster<Rgba8> raster = Draw(Solid("#ffffff", Effect("ADBE Easy Levels2", $"{channel}", null, "0", "1", "1", "0", "0.5")));

        Near(raster, 50, 50, r, g, b);
    }

    [Fact]
    public void LevelsStretchTheInputRange()
    {
        using Raster<Rgba8> raster = Draw(Solid("#404040", Effect("ADBE Easy Levels2", "1", null, "0.25", "0.75", "1", "0", "1")));

        Near(raster, 50, 50, 0, 0, 0);
    }

    [Fact]
    public void ProLevelsTakeTheChannelsOwnSettingsAndThenThoseOfAll()
    {
        string?[] values = new string?[39];
        values[7] = "0.5";
        values[14] = "0.5";
        using Raster<Rgba8> raster = Draw(Solid("#ffffff", Effect("ADBE Pro Levels2", values)));

        Near(raster, 50, 50, 64, 128, 128);
    }

    [Theory]
    [InlineData(0, 255)]
    [InlineData(1, 0)]
    public void ADropShadowFallsAlongItsDirection(int only, int alpha)
    {
        // To the right by 30.
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Drop Shadow", "[0,0,0,1]", "255", "90", "30", "0", $"{only}"), 10, 10, 40, 40));

        Near(raster, 70, 30, 0, 0, 0);
        Near(raster, 20, 30, 255, 0, 0, alpha);
        Near(raster, 90, 30, 0, 0, 0, 0);
        Near(raster, 30, 70, 0, 0, 0, 0);
    }

    [Theory]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    public void AGaussianBlurSpreadsBothWaysOrOne(int ways, bool across, bool down)
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Gaussian Blur 2", "20", $"{ways}", "0"), 30, 30, 40, 40));

        Assert.Equal(across, raster.GetPixel(73, 50).A > 10);
        Assert.Equal(down, raster.GetPixel(50, 73).A > 10);
    }

    // A layer with effects is only as large as what they can change, which must cut nothing away.
    [Fact]
    public void ABlurReachesInFromContentOutsideThePicture()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Gaussian Blur 2", "40", "1", "0"), -42, 30, 40, 40));

        Assert.True(raster.GetPixel(1, 50).A > 5);
    }

    [Fact]
    public void LevelsOnTheAlphaChannelFillTheWholePicture()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Easy Levels2", "5", null, "0", "1", "1", "0.5", "1"), 30, 30, 40, 40));

        Near(raster, 5, 5, 0, 0, 0, 128);
        Near(raster, 50, 50, 255, 0, 0);
    }

    [Fact]
    public void ABlurOfContentAnEarlierEffectMovedIsNotCut()
    {
        string moved = Effect("ADBE Geometry2", "[0,0]", "[50,0]", "0", "100", "100", "0", "0", "0", "100");

        using Raster<Rgba8> raster = Draw(Solid("#ff0000", moved + "," + Effect("ADBE Gaussian Blur 2", "20", "1", "0"), 10, 30, 20, 40));

        Near(raster, 5, 50, 0, 0, 0, 0);
        Assert.True(raster.GetPixel(70, 50).A > 200);
        Assert.True(raster.GetPixel(84, 50).A > 5);
    }

    [Theory]
    [InlineData(25, 1, true, false, false, false)]
    [InlineData(25, 2, false, false, false, true)]
    [InlineData(50, 3, true, false, false, true)]
    public void ARadialWipeCutsASliceAboutItsCenter(int done, int way, bool topRight, bool bottomRight, bool bottomLeft, bool topLeft)
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Radial Wipe", $"{done}", "0", "[50,50]", $"{way}", "0")));

        Assert.Equal(topRight, raster.GetPixel(75, 25).A == 0);
        Assert.Equal(bottomRight, raster.GetPixel(75, 75).A == 0);
        Assert.Equal(bottomLeft, raster.GetPixel(25, 75).A == 0);
        Assert.Equal(topLeft, raster.GetPixel(25, 25).A == 0);
    }

    [Theory]
    [InlineData(0, 255)]
    [InlineData(100, 0)]
    public void AFinishedRadialWipeLeavesNothing(int done, int alpha)
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Radial Wipe", $"{done}", "0", "[50,50]", "1", "0")));

        Near(raster, 75, 25, 255, 0, 0, alpha);
    }

    [Fact]
    public void AFeatheredRadialWipeHasASoftEdge()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Radial Wipe", "50", "0", "[50,50]", "1", "20")));

        Assert.InRange(raster.GetPixel(50, 80).A, 60, 195);
        Near(raster, 10, 50, 255, 0, 0);
    }

    [Fact]
    public void ATransformEffectMovesScalesAndFadesTheLayer()
    {
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Geometry2", "[0,0]", "[50,50]", "0", "50", "25", "0", "0", "0", "50")));

        Near(raster, 60, 90, 255, 0, 0, 128);
        Near(raster, 80, 90, 0, 0, 0, 0);
        Near(raster, 60, 40, 0, 0, 0, 0);
    }

    [Theory]
    [InlineData(1, 255, 255)]
    [InlineData(2, 255, 0)]
    [InlineData(3, 0, 0)]
    public void TheStrokeEffectPaintsAlongAMask(int style, int lineAlpha, int insideAlpha)
    {
        // A mask over the middle of a red solid, stroked 10 wide in blue.
        string mask = "\"masksProperties\":[{\"mode\":\"a\",\"pt\":" + Value("{\"c\":true,\"v\":[[20,20],[80,20],[80,80],[20,80]],\"i\":[[0,0],[0,0],[0,0],[0,0]],\"o\":[[0,0],[0,0],[0,0],[0,0]]}") + ",\"o\":" + Value("100") + "}]";
        string stroke = Effect("ADBE Stroke", "1", "0", "0", "[0,0,1,1]", "5", "1", "1", "0", "100", "15", $"{style}");
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", stroke, more: mask));

        // Inside the mask, the stroke's inner half.
        if (style == 3)
        {
            Near(raster, 22, 50, 255, 0, 0);
        }
        else
        {
            Near(raster, 22, 50, 0, 0, 255, lineAlpha);
        }

        Near(raster, 50, 50, 255, 0, 0, insideAlpha);
    }

    [Fact]
    public void TheStrokeEffectIsTrimmed()
    {
        string mask = "\"masksProperties\":[{\"mode\":\"n\",\"pt\":" + Value("{\"c\":false,\"v\":[[10,50],[90,50]],\"i\":[[0,0],[0,0]],\"o\":[[0,0],[0,0]]}") + ",\"o\":" + Value("100") + "}]";
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", Effect("ADBE Stroke", "1", "0", "0", "[0,0,1,1]", "5", "1", "1", "0", "50", "15", "2"), more: mask));

        Near(raster, 30, 50, 0, 0, 255);
        Near(raster, 75, 50, 0, 0, 0, 0);
    }

    [Fact]
    public void EffectsRunInTheirOrder()
    {
        string fill = Effect("ADBE Fill", null, null, "[1,1,1,1]", null, null, null, "1");
        string tint = Effect("ADBE Tint", "[0,0,1,1]", "[0,1,0,1]", "100");

        using Raster<Rgba8> filled = Draw(Solid("#000000", fill + "," + tint));
        using Raster<Rgba8> tinted = Draw(Solid("#000000", tint + "," + fill));

        Near(filled, 50, 50, 0, 255, 0);
        Near(tinted, 50, 50, 255, 255, 255);
    }

    [Fact]
    public void AnEffectSwitchedOffAndValuesForExpressionsDrawNothing()
    {
        string off = Effect("ADBE Fill", null, null, "[0,0,1,1]").Replace("\"en\":1", "\"en\":0", StringComparison.Ordinal);
        using Raster<Rgba8> raster = Draw(Solid("#ff0000", off + "," + Effect("ADBE Slider Control", "5") + "," + Effect("Pseudo/Rig", "5")));

        Near(raster, 50, 50, 255, 0, 0);
    }

    [Theory]
    [InlineData("ADBE Twirl", "kind that is not drawn")]
    [InlineData("ADBE Gaussian Blur 2", "repeat edge pixels")]
    public void WhatIsNotDrawnIsWarnedOf(string effect, string warning)
    {
        LottieAnimation animation = Load(Solid("#ff0000", Effect(effect, "0", "1", "1")));

        Assert.Contains(animation.Warnings, w => w.Message.Contains(warning, StringComparison.Ordinal));
    }

    [Fact]
    public void TooManyEffectsKeepTheFirst()
    {
        LottieAnimation animation = Load(Solid("#ff0000", string.Join(",", Enumerable.Repeat(Effect("ADBE Fill", null, null, "[0,0,1,1]"), 40))));

        Assert.Contains(animation.Warnings, w => w.Message.Contains("more than 32", StringComparison.Ordinal));
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();
        Near(raster, 50, 50, 0, 0, 255);
    }

    [Theory]
    [InlineData("""[{"mn":"ADBE Fill","ef":{}}]""")]
    [InlineData("""[{"mn":"ADBE Drop Shadow","ef":[{"v":{"a":0,"k":"x"}},{"v":{"a":0,"k":1e40}},{"v":5},null,{"v":{"a":0,"k":1e39}}]}]""")]
    [InlineData("""[{"mn":"ADBE Geometry2","ef":[{"v":{"a":0,"k":[1e39,1e39]}},{"v":{"a":0,"k":[-1e39,0]}},{"v":{"a":0,"k":1}},{"v":{"a":0,"k":1e39}}]}]""")]
    [InlineData("""[{"mn":"ADBE Gaussian Blur 2","ef":[{"v":{"a":0,"k":1e30}},{"v":{"a":0,"k":2}}]},{"mn":"ADBE Radial Wipe","ef":[{"v":{"a":0,"k":50}},{"v":{"a":0,"k":1e39}},{"v":{"a":0,"k":[1e30,1]}}]}]""")]
    [InlineData("""[{"mn":"ADBE Stroke"},{"mn":"ADBE Easy Levels2","ef":[{},{},{"v":{"a":0,"k":1}},{"v":{"a":0,"k":1}},{"v":{"a":0,"k":-5}}]},{"ty":25},{"ty":99}]""")]
    public void HostileEffectsDoNotFail(string effects)
    {
        LottieAnimation animation = Load("""{"ty":1,"ip":0,"op":100,"sw":100,"sh":100,"sc":"#ff0000","ks":{},"ef":""" + effects + "}");

        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        Assert.Equal(100, raster.Width);
    }

    // A 10-wide square whose left edge goes from 0 to 40 between frames 10 and 20, then on as the script says.
    private static string Looped(string script) =>
        "{\"ty\":1,\"ip\":0,\"op\":100,\"st\":0,\"sw\":10,\"sh\":100,\"sc\":\"#ff0000\",\"ks\":{\"p\":{\"a\":1,\"k\":["
        + "{\"t\":10,\"s\":[0,0],\"o\":{\"x\":0,\"y\":0},\"i\":{\"x\":1,\"y\":1}},{\"t\":20,\"s\":[40,0]}],\"x\":\"" + script + "\"}}}";

    private static int Left(LottieAnimation animation, int frame)
    {
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>(TimeSpan.FromSeconds(frame / 10.0));
        return Enumerable.Range(0, raster.Width).FirstOrDefault(x => raster.GetPixel(x, 50).A > 127, -1);
    }

    [Theory]
    [InlineData("var $bm_rt;\\n$bm_rt = loopOut('cycle');", 5, 0)]
    [InlineData("var $bm_rt;\\n$bm_rt = loopOut('cycle');", 25, 20)]
    [InlineData("loopOut()", 35, 20)]
    [InlineData("loop_out('pingpong')", 23, 28)]
    [InlineData("thisProperty.loopOut('offset', 0); // again", 25, 60)]
    [InlineData("loopOut(\\\"continue\\\")", 25, 60)]
    [InlineData("loopOutDuration('cycle', 0.5)", 22, 28)]
    [InlineData("loopIn('cycle')", 5, 20)]
    [InlineData("loop_in('cycle')", 25, 40)]
    [InlineData("loopInDuration('offset', 1)", 5, -1)]
    public void LoopExpressionsRepeatTheKeyframes(string script, int frame, int left)
    {
        LottieAnimation animation = Load(Looped(script));

        Assert.Empty(animation.Warnings);
        Assert.Equal(left, Left(animation, frame));
    }

    [Theory]
    [InlineData("wiggle(1, 5)")]
    [InlineData("loopOut('cycle') + 1")]
    [InlineData("var x = loopOut(); x")]
    public void OtherExpressionsKeepTheKeyframes(string script)
    {
        LottieAnimation animation = Load(Looped(script));

        Assert.Contains(animation.Warnings, w => w.Message.Contains("loopOut", StringComparison.Ordinal));
        Assert.Equal(40, Left(animation, 25));
    }
}
