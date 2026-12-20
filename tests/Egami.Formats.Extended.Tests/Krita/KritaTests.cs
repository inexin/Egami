using System.Text;

using Egami.Formats.Extended.Krita;
using Egami.Formats.Extended.Layers;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Krita;

public class KritaTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    // Stored pixels are BGRA.
    private static readonly byte[] Red = KraFile.Bytes(0, 0, 255, 255), Green = KraFile.Bytes(0, 255, 0, 255), Blue = KraFile.Bytes(255, 0, 0, 255);

    private static Raster<Rgba8> Load(byte[] file) => Raster.Load<Rgba8>(new MemoryStream(file), Context, Strict);

    private static LayeredDocument Layers(byte[] file, ReaderOptions? options = null) => LayeredImage.ReadLayers(new MemoryStream(file), options ?? Strict, Context);

    private static (string, byte[])[] Fill(string file, byte[] color, int width = 8, int height = 8) => KraFile.Paint(file, width, height, color.Length, (_, _) => color);

    private static Rgba8 Pixel(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x];

    public static TheoryData<string, bool> Spaces()
    {
        TheoryData<string, bool> data = [];
        foreach (string space in (string[])["RGBA", "RGBA16", "RGBAF16", "RGBAF32", "GRAYA", "GRAYA16", "GRAYAF16", "GRAYAF32"])
        {
            data.Add(space, true);
            data.Add(space, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Spaces))]
    public void EveryColorSpaceReadsItsValues(string space, bool compress)
    {
        bool gray = space.StartsWith("GRAY", StringComparison.Ordinal);
        byte[] Stored(int x, int y)
        {
            int r = (x * 3) % 256, g = (y * 5) % 256, b = (x + y) % 256;
            return space switch
            {
                "RGBA" => KraFile.Bytes((byte)b, (byte)g, (byte)r, 255),
                "RGBA16" => KraFile.Words((ushort)(b * 257), (ushort)(g * 257), (ushort)(r * 257), 65535),
                "RGBAF16" => KraFile.Halves(r / 256f, g / 256f, b / 256f, 1),
                "RGBAF32" => KraFile.Floats(r / 256f, g / 256f, b / 256f, 1),
                "GRAYA" => KraFile.Bytes((byte)r, 255),
                "GRAYA16" => KraFile.Words((ushort)(r * 257), 65535),
                "GRAYAF16" => KraFile.Halves(r / 256f, 1),
                _ => KraFile.Floats(r / 256f, 1),
            };
        }

        byte[] file = KraFile.Create(70, 66, KraFile.Layer("layer2"), KraFile.Paint("layer2", 70, 66, Stored(0, 0).Length, Stored, compress: compress), space);

        using Raster flat = Raster.Load(new MemoryStream(file), Context, Strict);
        using Raster<RgbaF32> values = flat.As<RgbaF32>();

        Assert.Empty(flat.Metadata.Warnings);
        Assert.Equal(300, flat.Metadata.Resolution!.Value.X);
        float scale = space.Contains('F') ? 256 : 255;
        for (int y = 0; y < 66; y += 5)
        {
            for (int x = 0; x < 70; x++)
            {
                RgbaF32 p = values.Row(y)[x];
                Assert.Equal((x * 3) % 256 / scale, p.R, 4);
                Assert.Equal((gray ? (x * 3) % 256 : (y * 5) % 256) / scale, p.G, 4);
                Assert.Equal(1, p.A, 4);
            }
        }

        using LayeredDocument document = Layers(file);
        using Raster again = document.Flatten();
        Assert.Equal(flat.Layout, again.Layout);
    }

    [Fact]
    public void LoadGivesTheStoredPictureAndFlattensWithoutOne()
    {
        using Raster<Rgba8> stored = Raster.Create<Rgba8>(8, 8);
        stored.Row(0)[0] = new Rgba8(1, 2, 3, 255);
        MemoryStream png = new();
        stored.Save(png, Formats.Png.PngFormat.Info);
        byte[] with = KraFile.Create(8, 8, KraFile.Layer("a"), [.. Fill("a", Red), ("mergedimage.png", png.ToArray())]);
        byte[] damaged = KraFile.Create(8, 8, KraFile.Layer("a"), [.. Fill("a", Red), ("mergedimage.png", [1, 2, 3])]);

        using Raster<Rgba8> picture = Load(with);
        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(damaged), Context);

        Assert.Equal(new Rgba8(1, 2, 3, 255), Pixel(picture, 0, 0));
        Assert.Equal("Krita", picture.Metadata.FormatName);
        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.MergedImageSkipped");

        RasterInfo info = Raster.Probe(new MemoryStream(with), Context);
        Assert.Equal(("Krita", 8, 8), (info.Format.Name, info.Width, info.Height));
        RasterInfo without = Raster.Probe(new MemoryStream(KraFile.Create(9, 7, "", [], "GRAYA16")), Context);
        Assert.Equal((9, 7, GrayAlpha16.Layout), (without.Width, without.Height, without.Layout));
    }

    [Fact]
    public void OffsetsDefaultPixelsOrderAndVisibilityApply()
    {
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("hidden", attributes: "visible=\"0\"") + KraFile.Layer("top", attributes: "x=\"6\" y=\"-2\"") + KraFile.Layer("far", attributes: "x=\"2000000000\"")
                + KraFile.Layer("background"),
            [.. Fill("hidden", Green), .. Fill("top", Red, 4, 4), .. Fill("far", Green), .. KraFile.Paint("background", 0, 0, 4, (_, _) => Blue, blank: Blue)]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(new Rgba8(0, 0, 255, 255), Pixel(flat, 0, 0));
        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 6, 1));
        Assert.Equal(new Rgba8(0, 0, 255, 255), Pixel(flat, 6, 2));

        using LayeredDocument document = Layers(file);
        Assert.Equal(["background", "far", "top", "hidden"], document.Layers.Select(l => l.Info.Name));
        Assert.Equal((0, 0, 8, 8), (document.Layers[0].X, document.Layers[0].Y, document.Layers[0].Pixels!.Width, document.Layers[0].Pixels!.Height));
        Assert.Equal((6, -2, 64, 64), (document.Layers[2].X, document.Layers[2].Y, document.Layers[2].Pixels!.Width, document.Layers[2].Pixels!.Height));
    }

    [Fact]
    public void GroupsHaveOpacityAndCanPassThrough()
    {
        foreach (bool passThrough in (bool[])[false, true])
        {
            byte[] file = KraFile.Create(
                8,
                8,
                KraFile.Group(KraFile.Layer("red", attributes: "compositeop=\"multiply\""), $"opacity=\"128\" passthrough=\"{(passThrough ? 1 : 0)}\"") + KraFile.Layer("blue"),
                [.. Fill("red", Red), .. Fill("blue", Blue)]);

            using Raster<Rgba8> flat = Load(file);

            // Multiply reaches the blue under the group only when it passes through; alone in its group it is plain red.
            Rgba8 expected = passThrough ? new Rgba8(0, 0, 127, 255) : new Rgba8(128, 0, 127, 255);
            Assert.Equal(expected, Pixel(flat, 3, 3));

            using LayeredDocument document = Layers(file);
            Assert.Equal(LayeredLayerKind.Group, document.Layers[2].Info.Kind);
            Assert.Equal(passThrough, document.Layers[2].Info.IsPassThrough);
            Assert.Equal(2, document.Layers[1].ParentIndex);
            using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();
            Assert.Equal(expected, Pixel(again, 3, 3));
        }
    }

    [Fact]
    public void APassThroughGroupGivesEachLayerItsOpacityAndNoMask()
    {
        // As Krita draws it: green at half over blue, then red at half over that. A mask that hides all does nothing.
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("group", "grouplayer", "opacity=\"128\" passthrough=\"1\"", $"<layers>{KraFile.Layer("red")}{KraFile.Layer("green")}</layers>{KraFile.Masks(KraFile.Mask("m", "transparencymask"))}")
                + KraFile.Layer("blue"),
            [
                .. Fill("red", Red),
                .. Fill("green", Green),
                .. Fill("blue", Blue),
                (KraFile.Path("m.pixelselection"), KraFile.Tiles(1, [])),
                (KraFile.Path("m.pixelselection.defaultpixel"), [0]),
            ]);

        using Raster<Rgba8> flat = Load(file);
        Assert.Equal(new Rgba8(128, 64, 63, 255), Pixel(flat, 3, 3));

        using LayeredDocument document = Layers(file);
        using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();
        Assert.Equal(new Rgba8(128, 64, 63, 255), Pixel(again, 3, 3));
    }

    [Fact]
    public void APassThroughGroupThatInheritsAlphaClipsItsLayers()
    {
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Group(KraFile.Layer("red"), "passthrough=\"1\" channelflags=\"1110\"") + KraFile.Layer("blue"),
            [.. Fill("red", Red), .. Fill("blue", Blue, 4, 4)]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
        Assert.Equal(0, Pixel(flat, 6, 6).A);
    }

    [Fact]
    public void DarkerColorWeighsColorsAsVideoDoes()
    {
        // Darker by Rec. 601's weights (0.299, 0.587, 0.114), lighter by the W3C's (0.3, 0.59, 0.11).
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("top", attributes: "compositeop=\"darker color\"") + KraFile.Layer("bottom"),
            [.. Fill("top", KraFile.Bytes(39, 12, 243, 255)), .. Fill("bottom", KraFile.Bytes(232, 54, 88, 255))]);

        using Raster<Rgba8> flat = Load(file);
        Assert.Equal(new Rgba8(243, 12, 39, 255), Pixel(flat, 3, 3));

        using LayeredDocument document = Layers(file);
        using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();
        Assert.Equal(new Rgba8(243, 12, 39, 255), Pixel(again, 3, 3));
    }

    [Fact]
    public void SubtractInAFloatDocumentGoesBelowZeroBeforeItIsComposited()
    {
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("top", attributes: "compositeop=\"subtract\" opacity=\"128\"") + KraFile.Layer("bottom"),
            [.. Fill("top", KraFile.Floats(0.6f, 0.6f, 0.6f, 1)), .. Fill("bottom", KraFile.Floats(0.4f, 0.4f, 0.4f, 1))],
            "RGBAF32");

        using Raster flat = Raster.Load(new MemoryStream(file), Context, Strict);
        using Raster<RgbaF32> values = flat.As<RgbaF32>();

        // 0.4 - (128 / 255) * 0.6; a subtraction cut off at 0 would give 0.199.
        Assert.Equal(0.0988f, values.Row(3)[3].R, 0.001f);
    }

    [Fact]
    public void InheritAlphaClipsToAllThatIsUnderInTheGroup()
    {
        // Two separate squares, then a layer that inherits alpha: it draws over both, not only the upper one.
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("paint", attributes: "channelflags=\"1110\"") + KraFile.Layer("right", attributes: "x=\"4\"") + KraFile.Layer("left"),
            [.. Fill("paint", Green), .. Fill("right", Blue, 4, 4), .. Fill("left", Red, 2, 2)]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(new Rgba8(0, 255, 0, 255), Pixel(flat, 0, 0));
        Assert.Equal(new Rgba8(0, 255, 0, 255), Pixel(flat, 5, 1));
        Assert.Equal(0, Pixel(flat, 3, 0).A);
        Assert.Equal(0, Pixel(flat, 0, 5).A);

        using LayeredDocument document = Layers(file);
        Assert.True(document.Layers[2].Info.IsClipped);
        using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();
        Assert.Equal(flat.Row(0).ToArray(), again.Row(0).ToArray());
    }

    [Theory]
    [InlineData("paintlayer")]
    [InlineData("grouplayer")]
    public void TransparencyMasksHideTheirLayer(string type)
    {
        string masks = KraFile.Masks(KraFile.Mask("m1", "transparencymask"), KraFile.Mask("off", "transparencymask", "visible=\"0\""));
        string layer = type == "grouplayer"
            ? KraFile.Layer("group", "grouplayer", content: $"<layers>{KraFile.Layer("red")}</layers>{masks}")
            : KraFile.Layer("red", content: masks);
        byte[] file = KraFile.Create(
            8,
            8,
            layer,
            [
                .. Fill("red", Red),
                (KraFile.Path("m1.pixelselection"), KraFile.Tiles(1, [(0, 0, Enumerable.Range(0, 4096).Select(i => (byte)(i % 64 < 4 ? 128 : 0)).ToArray())])),
                (KraFile.Path("m1.pixelselection.defaultpixel"), [0]),
                (KraFile.Path("off.pixelselection"), KraFile.Tiles(1, [])),
                (KraFile.Path("off.pixelselection.defaultpixel"), [0]),
            ]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(128, Pixel(flat, 0, 0).A);
        Assert.Equal(0, Pixel(flat, 5, 0).A);

        using LayeredDocument document = Layers(file);
        Assert.NotNull(document.Layers[^1].Mask);
        using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();
        Assert.Equal(128, Pixel(again, 0, 0).A);
        Assert.Equal(0, Pixel(again, 5, 0).A);
    }

    [Theory]
    [InlineData("multiply", 100, 200, 78)]
    [InlineData("allanon", 100, 200, 150)]
    [InlineData("grain_merge", 100, 200, 172)]
    [InlineData("grain_extract", 100, 200, 228)]
    [InlineData("geometric_mean", 100, 200, 141)]
    [InlineData("soft_light", 100, 200, 191)]
    [InlineData("add", 100, 200, 255)]
    [InlineData("hard_mix_photoshop", 40, 215, 0)]
    [InlineData("hard_mix_photoshop", 41, 215, 255)]
    public void CompositeOpsBlend(string op, byte source, byte backdrop, int expected)
    {
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("top", attributes: $"compositeop=\"{op}\"") + KraFile.Layer("bottom"),
            [.. Fill("top", KraFile.Bytes(source, source, source, 255)), .. Fill("bottom", KraFile.Bytes(backdrop, backdrop, backdrop, 255))]);

        using Raster<Rgba8> flat = Load(file);
        using LayeredDocument document = Layers(file);
        using Raster<Rgba8> again = (Raster<Rgba8>)document.Flatten();

        Assert.Empty(flat.Metadata.Warnings);
        Assert.InRange(Pixel(flat, 1, 1).R, expected - 1, expected + 1);
        Assert.Equal(Pixel(flat, 1, 1), Pixel(again, 1, 1));
        Assert.Equal(op, document.Layers[1].Info.BlendModeName);
    }

    [Fact]
    public void AnUnknownCompositeOpDrawsNormalAndIsNamed()
    {
        byte[] file = KraFile.Create(8, 8, KraFile.Layer("top", attributes: "compositeop=\"bumpmap\"") + KraFile.Layer("bottom"), [.. Fill("top", Red), .. Fill("bottom", Blue)]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Layers.BlendModeUnknown" && w.Message.Contains("bumpmap", StringComparison.Ordinal));
    }

    public static TheoryData<string, string, int, int, int> FilterResults() => new()
    {
        { "invert", "", 55, 155, 205 },
        { "desaturate", "type=3", 117, 117, 117 },
        { "desaturate", "type=5", 200, 200, 200 },
        { "levels", "mode=channels|channel_0=0;0.5;1;0;1|channel_2=0;1;1;1;0", 255, 100, 205 },
        { "perchannel", "curve0=0,1;1,0;|curve1=0,0;1,1;", 55, 155, 205 },
        { "hsvadjustment", "type=0|h=180", 50, 150, 200 },
        { "hsvadjustment", "type=1|s=-100", 125, 125, 125 },
    };

    [Theory]
    [MemberData(nameof(FilterResults))]
    public void AFilterMaskChangesItsLayer(string filter, string settings, int red, int green, int blue)
    {
        byte[] file = Filtered(filter, settings, asLayer: false);

        using Raster<Rgba8> flat = Load(file);
        using LayeredDocument document = Layers(file);
        using Raster again = document.Flatten();

        Assert.Equal(new Rgba8((byte)red, (byte)green, (byte)blue, 255), Pixel(flat, 0, 0));
        Assert.Equal(Pixel(flat, 0, 0), Pixel(Assert.IsType<Raster<Rgba8>>(again), 0, 0));
        Assert.DoesNotContain(flat.Metadata.Warnings, w => w.Id == "Krita.FiltersNotApplied");
    }

    [Fact]
    public void AFilterLayerChangesWhatIsUnderItWhereItsSelectionIs()
    {
        byte[] selection = KraFile.Tiles(1, [(0, 0, [.. Enumerable.Range(0, 64 * 64).Select(i => i % 64 < 4 ? (byte)255 : (byte)0)])]);
        byte[] file = Filtered("invert", "", asLayer: true, (KraFile.Path("adjust.pixelselection"), selection), (KraFile.Path("adjust.pixelselection.defaultpixel"), [0]));

        using Raster<Rgba8> flat = Load(file);
        using LayeredDocument document = Layers(file);
        using Raster again = document.Flatten();

        Assert.Equal((new Rgba8(55, 155, 205, 255), new Rgba8(200, 100, 50, 255)), (Pixel(flat, 0, 0), Pixel(flat, 5, 0)));
        Assert.Equal((Pixel(flat, 0, 0), Pixel(flat, 5, 0)), (Pixel(Assert.IsType<Raster<Rgba8>>(again), 0, 0), Pixel((Raster<Rgba8>)again, 5, 0)));
    }

    [Fact]
    public void ABlurAndLightnessLevelsAreApplied()
    {
        using Raster<Rgba8> blurred = Load(Filtered("gaussian blur", "horizRadius=3|vertRadius=3", asLayer: false));
        using Raster<Rgba8> darker = Load(Filtered("levels", "mode=lightness|lightness=0;1;1;0;0", asLayer: false));

        // A blur of one color is that color. Lightness brought to nothing keeps the color's a* and b*, which leaves a dark red.
        Assert.Equal(new Rgba8(200, 100, 50, 255), Pixel(blurred, 4, 4));
        Assert.Equal(new Rgba8(58, 0, 0, 255), Pixel(darker, 0, 0));
    }

    private static byte[] Filtered(string filter, string settings, bool asLayer, params (string, byte[])[] more)
    {
        string parameters = string.Concat(settings.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=', 2)).Select(s => $"""<param name="{s[0]}">{s[1]}</param>"""));
        byte[] config = Encoding.UTF8.GetBytes($"""<!DOCTYPE params><params version="1">{parameters}</params>""");
        string attributes = $"filtername=\"{filter}\"";
        string layers = asLayer
            ? KraFile.Layer("adjust", "adjustmentlayer", attributes + " compositeop=\"copy\"") + KraFile.Layer("paint")
            : KraFile.Layer("paint", content: KraFile.Masks(KraFile.Mask("adjust", "filtermask", attributes)));
        return KraFile.Create(8, 8, layers, [.. Fill("paint", KraFile.Bytes(50, 100, 200, 255)), (KraFile.Path("adjust.filterconfig"), config), .. more]);
    }

    [Fact]
    public void FiltersEgamiDoesNotApplyAreKeptWithTheirSettingsAndNamed()
    {
        byte[] config = Encoding.UTF8.GetBytes("""<!DOCTYPE params><params version="1"><param name="brightness"><![CDATA[12]]></param><param name="mode">soft</param></params>""");
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("adjust", "adjustmentlayer", "filtername=\"brightnesscontrast\" filterversion=\"2\"")
                + KraFile.Layer("red", content: KraFile.Masks(KraFile.Mask("blurmask", "filtermask", "filtername=\"blur\""))),
            [.. Fill("red", Red), (KraFile.Path("adjust.filterconfig"), config)]);

        using Raster<Rgba8> flat = Load(file);
        using LayeredDocument document = Layers(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
        Assert.Equal(2, flat.Metadata.Warnings.Count(w => w.Id == "Krita.FiltersNotApplied"));
        Assert.Contains(document.Metadata.Warnings, w => w.Message.Contains("brightnesscontrast", StringComparison.Ordinal));
        Assert.Equal("blur", Assert.Single(document.Layers[0].Filters).Operation);
        LayeredFilter filter = Assert.Single(document.Layers[1].Filters);
        Assert.Equal((LayeredLayerKind.Filter, "brightnesscontrast", "2"), (document.Layers[1].Info.Kind, filter.Operation, filter.OperationVersion));
        Assert.Equal("12", filter.Settings["brightness"]);
        Assert.Equal("soft", filter.Settings["mode"]);
    }

    [Fact]
    public void LayersEgamiDoesNotDrawAreNamed()
    {
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("fill", "generatorlayer") + KraFile.Layer("shapes", "shapelayer") + KraFile.Layer("clone", "clonelayer") + KraFile.Layer("linked", "filelayer")
                + KraFile.Layer("inks", space: "CMYKA") + KraFile.Layer("red", content: KraFile.Masks(KraFile.Mask("turn", "transformmask"))),
            Fill("red", Red));

        using Raster<Rgba8> flat = Load(file);
        using LayeredDocument document = Layers(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
        foreach (string name in (string[])["fill", "shapes", "clone", "linked", "turn"])
        {
            Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.LayerSkipped" && w.Message.Contains($"\"{name}\"", StringComparison.Ordinal));
        }

        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.ColorModelSkipped");
        Assert.Equal(
            [LayeredLayerKind.Layer, LayeredLayerKind.Layer, LayeredLayerKind.Layer, LayeredLayerKind.Layer, LayeredLayerKind.Vector, LayeredLayerKind.Fill],
            document.Layers.Select(l => l.Info.Kind));
    }

    [Fact]
    public void ADocumentOfAnotherColorModelNeedsItsStoredPicture()
    {
        byte[] file = KraFile.Create(8, 8, KraFile.Layer("inks"), [], "CMYKAU16");

        Assert.Throws<UnsupportedFormatException>(() => Load(file));
        using LayeredDocument document = Layers(file);
        Assert.Null(Assert.Single(document.Layers).Pixels);
        Assert.Contains(document.Metadata.Warnings, w => w.Id == "Krita.ColorModelSkipped");
    }

    [Fact]
    public void AnAnimatedLayerGivesItsFirstFrame()
    {
        byte[] keyframes = Encoding.UTF8.GetBytes("""
            <keyframes xmlns="http://www.calligra.org/DTD/krita-keyframes"><channel name="content">
             <keyframe frame="a.f2" time="1"><offset x="0" y="0" type="point"/></keyframe>
             <keyframe frame="a" time="0"><offset x="2" y="0" type="point"/></keyframe>
            </channel></keyframes>
            """);
        byte[] file = KraFile.Create(8, 8, KraFile.Layer("a", attributes: "keyframes=\"a.keyframes.xml\""), [.. Fill("a", Red), .. Fill("a.f2", Green), (KraFile.Path("a.keyframes.xml"), keyframes)]);

        using Raster<Rgba8> flat = Load(file);

        Assert.Equal(0, Pixel(flat, 1, 0).A);
        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 2, 0));
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.AnimationFirstFrame");
    }

    [Fact]
    public void DamagedLayersAreSkippedLenientlyAndThrowStrictly()
    {
        foreach (byte[] data in (byte[][])
        [
            [],
            "VERSION 1\n"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 9\nDATA 0\n"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 100000\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 0\n"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 9\n"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 1\n0,0,LZF,500\n"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 1\n0,0,ZIP,1\nx"u8.ToArray(),
            "VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE 4\nDATA 1\n0,0,LZF,3\n\u0001\u0000x"u8.ToArray(),
        ])
        {
            byte[] file = KraFile.Create(8, 8, KraFile.Layer("bad") + KraFile.Layer("red"), [.. Fill("red", Red), (KraFile.Path("bad"), data)]);

            using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Context);

            Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(flat, 0, 0));
            Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.LayerSkipped");
            Exception e = Assert.ThrowsAny<EgamiException>(() => Load(file));
            Assert.True(e is CorruptDataException or UnsupportedFormatException, e.Message);
        }
    }

    [Fact]
    public void DeepNestingFarTilesAndHugeSizesAreRefused()
    {
        string deep = KraFile.Layer("x");
        for (int i = 0; i < 70; i++)
        {
            deep = KraFile.Group(deep);
        }

        Assert.Throws<CorruptDataException>(() => Load(KraFile.Create(8, 8, deep, [])));
        Assert.Throws<LimitExceededException>(() => Load(KraFile.Create(1_000_000, 1_000_000, "", [])));
        byte[] spread = KraFile.Create(8, 8, KraFile.Layer("a"), [(KraFile.Path("a"), KraFile.Tiles(4, [(-16_000_000, 0, new byte[16384]), (16_000_000, 16_000_000, new byte[16384])]))]);
        using Raster<Rgba8> flat = Load(spread);
        Assert.Throws<LimitExceededException>(() => Layers(spread));
    }

    [Fact]
    public void DamagedFilesThrowOnlyEgamiExceptions()
    {
        byte[] file = KraFile.Create(
            70,
            70,
            KraFile.Group(KraFile.Layer("a", attributes: "compositeop=\"allanon\"")) + KraFile.Layer("b", content: KraFile.Masks(KraFile.Mask("m", "transparencymask"))),
            [.. Fill("a", Red, 70, 70), .. Fill("b", Blue, 70, 70), (KraFile.Path("m.pixelselection"), KraFile.Tiles(1, [(0, 0, new byte[4096])]))]);
        Random random = new(7);
        for (int i = 0; i < 1500; i++)
        {
            byte[] copy = i % 2 == 0 ? file.AsSpan(0, random.Next(file.Length)).ToArray() : [.. file];
            for (int k = 0; k < 1 + (i % 5) && copy.Length > 0; k++)
            {
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
            }

            try
            {
                using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(copy), context: Context);
                using Raster flat = document.Flatten();
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abababababababababababababababababababababab")]
    [InlineData("the quick brown fox jumps over the lazy dog, the quick brown fox jumps")]
    public void LzfRoundTrips(string text)
    {
        byte[] data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(text, 7)));
        byte[] output = new byte[data.Length];

        Assert.True(KritaTiles.Decompress(KraFile.Lzf(data), output));
        Assert.Equal(data, output);
    }

    [Theory]
    [InlineData(new byte[] { 0, 65, 0x20, 0 }, 4, "AAAA")] // A literal, then a reference one back that overlaps.
    [InlineData(new byte[] { 0, 65, 0xE0, 3, 0 }, 13, "AAAAAAAAAAAAA")] // The long form.
    [InlineData(new byte[] { 0x20, 0 }, 3, null)] // A reference before anything is written.
    [InlineData(new byte[] { 3, 65 }, 4, null)] // Literals past the input's end.
    [InlineData(new byte[] { 0, 65 }, 2, null)] // Too little output.
    [InlineData(new byte[] { 1, 65, 66 }, 1, null)] // Too much.
    [InlineData(new byte[] { 0, 65, 0xE0 }, 16, null)] // A long reference cut off.
    public void LzfFollowsTheFormat(byte[] input, int length, string? expected)
    {
        byte[] output = new byte[length];

        Assert.Equal(expected is not null, KritaTiles.Decompress(input, output));
        if (expected is not null)
        {
            Assert.Equal(expected, Encoding.ASCII.GetString(output));
        }
    }

    [Theory]
    [InlineData("two.kra")]
    [InlineData("modes.kra")]
    [InlineData("groups.kra")]
    [InlineData("rgba16.krz")]
    [InlineData("rgbaf16.krz")]
    [InlineData("rgbaf32.krz")]
    [InlineData("graya.krz")]
    public void TheFuzzSeedsLoadStrictly(string name)
    {
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "images", "krita", name);

        using Raster flat = Raster.Load(path, Context, Strict);
        using LayeredDocument document = LayeredImage.ReadLayers(path, Strict, Context);
        using Raster again = document.Flatten();

        Assert.Equal((16, 12), (flat.Width, flat.Height));
        Assert.DoesNotContain(flat.Metadata.Warnings, w => w.Id is "Krita.LayerSkipped" && !w.Message.Contains("fill", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSignatureNeedsKritasMimetype()
    {
        Assert.False(KritaFormat.Info.Matches(KraFile.Create(8, 8, "", [], mimetype: "application/x-zzzz")));
        Assert.True(KritaFormat.Info.Matches(KraFile.Create(8, 8, "", [])));
    }
}
