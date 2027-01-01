using System.Text;

using Egami.Pixels;

namespace Egami.VectorFormats.Tests;

/// <summary>A drop shadow's layer reads past the picture, but its effects count the work of what the picture shows.</summary>
public class LottieShadowLayerWorkTests
{
    private static string Value(string value) => $$$$"""{"a":0,"k":{{{{value}}}}}""";

    private static string Effect(string name, params string?[] values) =>
        "{\"mn\":\"" + name + "\",\"ty\":5,\"en\":1,\"ef\":[" + string.Join(",", values.Select(v => v is null ? "{}" : "{\"v\":" + Value(v) + "}")) + "]}";

    [Fact]
    public void EffectsInsideAFarShadowCountTheWorkOfWhatThePictureShows()
    {
        string solid = $$$$"""{"ty":1,"ip":0,"op":100,"st":0,"sw":2200,"sh":2200,"sc":"#ff0000","ks":{},"ef":[{{{{Effect("ADBE Fill", null, null, "[1,0,0,1]", null, null, null, "1")}}}}]}""";
        string shadow = Effect("ADBE Drop Shadow", "[0,0,0,1]", "255", "135", "1200", "0", "0");
        string nested = $$$$"""{"ty":0,"refId":"p","w":2200,"h":2200,"ip":0,"op":100,"st":0,"ks":{"p":{{{{Value("[-1000,-1000]")}}}}},"ef":[{{{{shadow}}}}]}""";
        string layers = string.Join(",", Enumerable.Repeat(solid, 1000));
        string json = $$$$"""{"v":"5.7.0","w":200,"h":200,"fr":10,"ip":0,"op":100,"layers":[{{{{nested}}}}],"assets":[{"id":"p","layers":[{{{{layers}}}}]}]}""";

        using Raster<Rgba8> raster = LottieAnimation.Load(Encoding.UTF8.GetBytes(json)).Rasterize<Rgba8>(TimeSpan.Zero);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(100, 100));
    }
}
