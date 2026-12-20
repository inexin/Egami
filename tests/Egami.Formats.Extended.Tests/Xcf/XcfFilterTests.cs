using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.Layers;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Xcf;

/// <summary>GIMP's filters applied by a flattening, on files small enough to work the pixels out by hand.</summary>
public class XcfFilterTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();

    public static TheoryData<string, string, int, int, int> Colors() => new()
    {
        { "gegl:invert-gamma", "", 55, 155, 205 },

        // In linear light: 1 - x there.
        { "gegl:invert-linear", "", 174, 240, 251 },
        { "gimp:desaturate", "mode=2", 117, 117, 117 },
        { "gimp:desaturate", "mode=0", 125, 125, 125 },
        { "gimp:levels", "(trc non-linear)(channel value)(low-output 0.5)(channel red)(high-input 0.5)", 255, 178, 153 },
        { "gimp:curves", "(trc perceptual)(channel value)(curve (samples 3 1 0.5 0))", 55, 155, 205 },
        { "gimp:hue-saturation", "(range all)(hue 1)(saturation 0)(lightness 0)", 50, 150, 200 },
        { "gimp:hue-saturation", "(range red)(hue 0)(saturation -1)(lightness 0)(range yellow)(saturation 0)(overlap 0)", 125, 125, 125 },
        { "gimp:brightness-contrast", "(brightness 1)(contrast 0)", 230, 198, 190 },
    };

    [Theory]
    [MemberData(nameof(Colors))]
    public void AColorFilterChangesTheLayer(string operation, string settings, int red, int green, int blue)
    {
        XcfEffect effect = settings.StartsWith("mode=", StringComparison.Ordinal)
            ? Effect(operation, ("mode", 1, XcfFile.Be((uint)(settings[^1] - '0'))))
            : settings.Length > 0 ? Effect(operation, ("config", 8, Config(settings))) : Effect(operation);

        Assert.Equal(new Rgba8((byte)red, (byte)green, (byte)blue, 255), Flattened(1, Layer(1, new Rgba8(200, 100, 50, 255), effect))[0]);
    }

    [Fact]
    public void FiltersApplyInGimpsOrderWithTheirOpacityAndSelection()
    {
        // The file lists the last applied first: invert, then halve toward white.
        XcfEffect lighten = Effect("gimp:levels", ("config", 8, Config("(trc non-linear)(channel value)(low-output 0.5)")));
        Assert.Equal(new Rgba8(155, 205, 230, 255), Flattened(1, Layer(1, new Rgba8(200, 100, 50, 255), lighten, Effect("gegl:invert-gamma")))[0]);

        XcfEffect half = Effect("gegl:invert-gamma") with { Opacity = 0 };
        Assert.Equal(new Rgba8(200, 100, 50, 255), Flattened(1, Layer(1, new Rgba8(200, 100, 50, 255), half))[0]);

        XcfEffect selected = Effect("gegl:invert-gamma") with { Selection = (2, 1, [255, 0]) };
        Rgba8[] flat = Flattened(2, Layer(2, new Rgba8(200, 100, 50, 255), selected));
        Assert.Equal((new Rgba8(55, 155, 205, 255), new Rgba8(200, 100, 50, 255)), (flat[0], flat[1]));

        // An empty selection is what GIMP keeps when nothing was selected.
        XcfEffect everywhere = Effect("gegl:invert-gamma") with { Selection = (2, 1, [0, 0]) };
        Assert.Equal(new Rgba8(55, 155, 205, 255), Flattened(2, Layer(2, new Rgba8(200, 100, 50, 255), everywhere))[1]);
    }

    [Fact]
    public void ABlurSpreadsThePixelsInLinearLight()
    {
        XcfEntry layer = Layer(3, default, Effect("gegl:gaussian-blur", ("std-dev-x", 3, XcfFile.Be(1f)), ("std-dev-y", 3, XcfFile.Be(0f))));
        layer.Pixels = [0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 255];

        Rgba8[] flat = Flattened(3, layer);

        Assert.Equal(flat[0], flat[2]);
        Assert.InRange(flat[1].R, 168, 172);
        Assert.InRange(flat[0].R, 131, 135);
    }

    [Fact]
    public void ADropShadowIsDrawnUnderTheLayer()
    {
        XcfEntry layer = Layer(1, new Rgba8(200, 100, 50, 255), Effect(
            "gegl:dropshadow", ("x", 3, XcfFile.Be(1f)), ("y", 3, XcfFile.Be(0f)), ("radius", 3, XcfFile.Be(0f)), ("opacity", 3, XcfFile.Be(1f))));

        Rgba8[] flat = Flattened(3, layer);

        Assert.Equal([new Rgba8(200, 100, 50, 255), new Rgba8(0, 0, 0, 255), default], flat);
    }

    [Fact]
    public void AGroupsFilterChangesWhatIsInItAndAGroupNeedsNoPath()
    {
        XcfEntry group = new() { Name = "group", Width = 1, Height = 1, Group = true };
        group.Effects.Add(Effect("gegl:invert-gamma"));
        XcfEntry inside = Layer(1, new Rgba8(200, 100, 50, 255));
        inside.Path = [0, 0];
        XcfFile file = new(1, 1) { Version = 22 };
        file.Layers.AddRange([group, inside]);

        Assert.Equal(new Rgba8(55, 155, 205, 255), Both(file.Build())[0]);
    }

    [Fact]
    public void AFilterEgamiDoesNotApplyIsNamed()
    {
        XcfEntry layer = Layer(1, new Rgba8(200, 100, 50, 255), Effect("gegl:pixelize"), Effect("gegl:invert-gamma") with { Mode = 30 });
        XcfFile file = new(1, 1) { Version = 22 };
        file.Layers.Add(layer);

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file.Build()), Context);

        Assert.Equal(new Rgba8(200, 100, 50, 255), flat.Row(0)[0]);
        string message = flat.Metadata.Warnings.Single(w => w.Id == "Xcf.FiltersNotApplied").Message;
        Assert.Contains("gegl:pixelize on 'layer'", message);
        Assert.Contains("gegl:invert-gamma on 'layer'", message);
    }

    [Theory]
    [InlineData("gimp:levels", "((((((((((((((((((((((")]
    [InlineData("gimp:levels", ")")]
    [InlineData("gimp:levels", "(channel nothing)")]
    [InlineData("gimp:curves", "(curve (samples 1 0))")]
    [InlineData("gimp:hue-saturation", "(range nowhere)")]
    public void SettingsThatCannotBeReadLeaveTheFilterOut(string operation, string settings)
    {
        XcfFile file = new(1, 1) { Version = 22 };
        file.Layers.Add(Layer(1, new Rgba8(200, 100, 50, 255), Effect(operation, ("config", 8, Config(settings)))));

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file.Build()), Context);

        Assert.Equal(new Rgba8(200, 100, 50, 255), flat.Row(0)[0]);
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Xcf.FiltersNotApplied");
    }

    private static XcfEffect Effect(string operation, params (string Key, uint Type, byte[] Value)[] settings) =>
        new(operation, operation, true, settings) { Opacity = 1 };

    private static byte[] Config(string text)
    {
        byte[] data = new byte[4 + Encoding.UTF8.GetByteCount(text)];
        BinaryPrimitives.WriteInt32BigEndian(data, data.Length - 4);
        Encoding.UTF8.GetBytes(text, data.AsSpan(4));
        return data;
    }

    private static XcfEntry Layer(int width, Rgba8 color, params XcfEffect[] effects)
    {
        XcfEntry layer = new() { Width = width, Height = 1, Pixels = [.. Enumerable.Range(0, width).SelectMany(_ => new[] { color.R, color.G, color.B, color.A })] };
        layer.Effects.AddRange(effects);
        return layer;
    }

    private static Rgba8[] Flattened(int width, XcfEntry layer)
    {
        XcfFile file = new(width, 1) { Version = 22 };
        file.Layers.Add(layer);
        return Both(file.Build());
    }

    /// <summary>Returns the row a flattening Load gives, having checked that reading the layers and flattening gives it too.</summary>
    private static Rgba8[] Both(byte[] data)
    {
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(new MemoryStream(data), Context);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), context: Context);
        using Raster flat = document.Flatten();
        using Raster<Rgba8> typed = flat.As<Rgba8>();
        Assert.Equal(loaded.Row(0).ToArray(), typed.Row(0).ToArray());
        return loaded.Row(0).ToArray();
    }
}
