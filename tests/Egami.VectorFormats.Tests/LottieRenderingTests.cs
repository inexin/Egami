using System.Diagnostics;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Pixels;
using Egami.VectorFormats.Lottie;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// Lottie drawing details: effects on empty pixels and turned layers, path modifiers on closed outlines, gradients with hard
/// edges, tracked right-to-left text and the cost of many groups.
/// </summary>
public class LottieRenderingTests
{
    private static string Value(string value) => "{\"a\":0,\"k\":" + value + "}";

    private static LottieAnimation Load(string layer) => LottieAnimation.Load(
        Encoding.UTF8.GetBytes("{\"v\":\"5.7.0\",\"w\":100,\"h\":100,\"fr\":10,\"ip\":0,\"op\":10,\"layers\":[" + layer + "]}"));

    private static string Effect(string name, string?[] values) =>
        "{\"mn\":\"" + name + "\",\"ty\":5,\"en\":1,\"ef\":[" + string.Join(",", values.Select(v => v is null ? "{}" : "{\"v\":" + Value(v) + "}")) + "]}";

    [Fact]
    public void LevelsOfEachChannelThatRaiseTheAlphaFillTheWholeFrame()
    {
        // Setting 34 is the alpha's output black.
        string?[] values = new string?[39];
        values[34] = "0.5";
        LottieAnimation animation = Load("{\"ty\":1,\"ip\":0,\"op\":10,\"st\":0,\"sw\":10,\"sh\":10,\"sc\":\"#000000\",\"ks\":{},\"ef\":[" + Effect("ADBE Pro Levels2", values) + "]}");

        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        Assert.InRange(raster.GetPixel(80, 80).A, 125, 131);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(45)]
    public void AOneWayBlurFollowsTheLayersOwnAxis(int rotation)
    {
        // A 60 x 60 solid centered on the frame, blurred along its own x axis.
        LottieAnimation animation = Load("{\"ty\":1,\"ip\":0,\"op\":10,\"st\":0,\"sw\":60,\"sh\":60,\"sc\":\"#ff0000\",\"ks\":{\"p\":" + Value("[50,50]")
            + ",\"a\":" + Value("[30,30]") + ",\"r\":" + Value($"{rotation}") + "},\"ef\":[" + Effect("ADBE Gaussian Blur 2", ["30", "2", "0"]) + "]}");

        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        // Beyond an edge the axis crosses the alpha spreads out; beyond an edge along the axis it stops.
        (int x, int y, int otherX, int otherY) = rotation == 90 ? (50, 84, 16, 50) : (74, 74, 24, 76);
        Assert.True(raster.GetPixel(x, y).A > 20, $"{raster.GetPixel(x, y).A} across");
        Assert.True(raster.GetPixel(otherX, otherY).A < 5, $"{raster.GetPixel(otherX, otherY).A} along");
    }

    private static Contour Square(float x) => Contour.From(ShapeGeometry.Rectangle(new Vector2(x, 0), new Vector2(100, 100), 0))!;

    [Fact]
    public void ATrimStartingJustBeforeTheEndKeepsEachOutlineByItself()
    {
        List<Contour> trimmed = Trimmer.Trim([Square(0), Square(200)], 0, 50, -0.00005f, sequential: false);

        Assert.All(trimmed, c => Assert.True(c.Points.Max(p => p.X) - c.Points.Min(p => p.X) <= 100.01f));
    }

    [Fact]
    public void AZigZagOnAClosedOutlineEndsWhereItStarts()
    {
        Contour triangle = Contour.From(ShapeGeometry.PolyStar(default, 3, 0, 40, 0, 20, 0, star: false))!;

        Contour zigzag = Assert.Single(Modifiers.ZigZag([triangle], 10, 2, smooth: false));

        Assert.True(zigzag.Closed);
        Assert.Equal(zigzag.Points[0], zigzag.Points[^1]);
    }

    [Theory]
    [InlineData("0,1,0,0, 0.5,1,0,0, 0.5,0,0,1, 1,0,0,1, 0,1, 1,1")]
    [InlineData("0,1,0,0, 0.5,0,0,1, 1,0,0,1, 0,1, 0.5,1, 0.5,0, 1,0")]
    public void AGradientsHardEdgeStaysWithOpacityStops(string values)
    {
        string fill = "{\"ty\":\"gf\",\"t\":1,\"s\":" + Value("[0,50]") + ",\"e\":" + Value("[100,50]") + ",\"g\":{\"p\":" + (values.StartsWith("0,1,0,0, 0.5,1", StringComparison.Ordinal) ? 4 : 3) + ",\"k\":" + Value("[" + values + "]") + "},\"o\":" + Value("100") + "}";
        LottieAnimation animation = Load("{\"ty\":4,\"ip\":0,\"op\":10,\"st\":0,\"ks\":{},\"shapes\":[{\"ty\":\"rc\",\"p\":" + Value("[50,50]") + ",\"s\":" + Value("[100,100]") + ",\"r\":" + Value("0") + "}," + fill + "]}");

        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        if (values.StartsWith("0,1,0,0, 0.5,1", StringComparison.Ordinal))
        {
            // Red up to the middle and blue from it.
            Assert.True(raster.GetPixel(55, 50).B > 240, $"{raster.GetPixel(55, 50)}");
            Assert.True(raster.GetPixel(45, 50).R > 240, $"{raster.GetPixel(45, 50)}");
        }
        else
        {
            // Opaque up to the middle and clear from it: two opacity stops at one offset.
            Assert.True(raster.GetPixel(55, 50).A < 10, $"{raster.GetPixel(55, 50)}");
            Assert.True(raster.GetPixel(45, 50).A > 240, $"{raster.GetPixel(45, 50)}");
        }
    }

    [Fact]
    public void TrackingSpreadsRightToLeftLettersAsTheyStand()
    {
        FontCollection fonts = new();
        fonts.AddFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf"));
        TextSources sources = new() { Collection = fonts };

        TextSetting setting = TextSetting.Of(new TextDocument { Text = "אבג", Size = 100, Tracking = 50 }, sources, (_, _) => Egami.Drawing.Path.Empty);

        TextLetter[] across = [.. setting.Letters.OrderBy(l => l.X)];
        Assert.Equal("ג", across[0].Text);
        for (int i = 1; i < across.Length; i++)
        {
            Assert.Equal(across[i - 1].Advance + 50, across[i].X - across[i - 1].X, 0.01f);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyGroupsCostNoMoreThanTheirOutlines()
    {
        const string Group = "{\"ty\":\"gr\",\"it\":[{\"ty\":\"sh\",\"ks\":{\"a\":0,\"k\":{\"c\":false,\"v\":[[0,0],[1,1]],\"i\":[[0,0],[0,0]],\"o\":[[0,0],[0,0]]}}}]}";
        string fills = string.Join(",", Enumerable.Repeat("{\"ty\":\"fl\",\"c\":" + Value("[1,0,0]") + ",\"o\":" + Value("100") + "}", 6));
        LottieAnimation animation = Load("{\"ty\":4,\"ip\":0,\"op\":10,\"st\":0,\"ks\":{},\"shapes\":[" + string.Join(",", Enumerable.Repeat(Group, 40_000)) + "," + fills + "]}");

        long start = Stopwatch.GetTimestamp();
        using Raster<Rgba8> raster = animation.Rasterize<Rgba8>();

        Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(4), $"{Stopwatch.GetElapsedTime(start)}");
    }
}
