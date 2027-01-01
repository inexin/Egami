using System.Text;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Tests.Krita;
using Egami.Formats.Extended.Tests.OpenRaster;
using Egami.Formats.Extended.Tests.Xcf;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>What XCF, OpenRaster and Krita files may ask of a load: layers, filters and masks are counted against the limits.</summary>
public class LayeredLimitTests
{
    [Fact]
    public void FiltersCountThePixelsTheyWorkThrough()
    {
        XcfEntry layer = XcfLayer(100);
        layer.Effects.AddRange(Enumerable.Repeat(new XcfEffect("f", "gegl:invert-gamma"), 100));

        // 100 filters over 10,000 pixels; 64 times MaxPixels is 640,000.
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(Xcf(100, layer), new SafetyLimits { MaxPixels = 10_000 }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);

        Load(Xcf(100, layer), SafetyLimits.Default);
    }

    [Fact]
    public void TheFiltersOfAllLayersCountTogether()
    {
        XcfFile file = new(1, 1) { Version = 22 };
        for (int i = 0; i < 2; i++)
        {
            XcfEntry layer = XcfLayer(1);
            layer.Effects.AddRange(Enumerable.Repeat(new XcfEffect("f", "gegl:invert-gamma"), 4));
            file.Layers.Add(layer);
        }

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(file.Build(), new SafetyLimits { MaxFrames = 5 }));
        Assert.Equal(nameof(SafetyLimits.MaxFrames), e.LimitName);
    }

    [Fact]
    public void ALayerIsReadOnce()
    {
        XcfFile file = new(1, 1) { Repeats = 3 };
        file.Layers.Add(XcfLayer(1));
        byte[] data = file.Build();

        Assert.Throws<CorruptDataException>(() => LayeredImage.ReadLayers(new MemoryStream(data), new ReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), new ReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Single(document.Layers);
        Assert.Contains(document.Metadata.Warnings, w => w.Id == "Xcf.LayerSkipped");
    }

    [Fact]
    public void XcfLayersCountThePixelsTheyDecode()
    {
        XcfFile file = new(1, 1);
        for (int i = 0; i < 300; i++)
        {
            file.Layers.Add(XcfLayer(100));
        }

        // 3,000,000 pixels on a canvas of one; 256 times MaxPixels is 2,560,000.
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(file.Build(), new SafetyLimits { MaxPixels = 10_000 }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Fact]
    public void OpenRasterLayersCountThePixelsTheyDecode()
    {
        byte[] data = OraFile.Create(1, 1, OraLayers(300), [("data/a.png", OraFile.Png(100, 100, new Rgba8(1, 2, 3, 255)))]);

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(data, new SafetyLimits { MaxPixels = 10_000 }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }

    [Fact]
    public void TheMetadataLayersKeepCountsWithTheirPixels()
    {
        using Raster<Rgba8> picture = OraFile.Raster(10, 10, (_, _) => new Rgba8(1, 2, 3, 255));
        picture.Metadata.Text.Add(new TextEntry("Comment", new string('a', 100_000)));
        byte[] data = OraFile.Create(10, 10, OraLayers(20), [("data/a.png", OraFile.PngOf(picture))]);
        EgamiContext context = EgamiContext.Default.WithExtendedFormats() with { Limits = new SafetyLimits { MaxTotalBytes = 1 << 20 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(data), context: context).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Fact]
    public void KritaMasksCountTheCanvasesTheyCover()
    {
        byte[] Document(byte blank, bool tiles)
        {
            (string, byte[])[] mask = tiles
                ? KraFile.Paint("m", 64, 64, 1, (_, _) => [blank], [blank])
                : [(KraFile.Path("m"), KraFile.Tiles(1, [])), (KraFile.Path("m") + ".defaultpixel", [blank])];
            string masks = KraFile.Masks(Enumerable.Repeat(KraFile.Mask("m", "transparencymask"), 300).ToArray());
            return KraFile.Create(64, 64, KraFile.Layer("p", content: masks), [.. KraFile.Paint("p", 64, 64, 4, (_, _) => [1, 2, 3, 255]), .. mask]);
        }

        // 300 masks over 4,096 pixels; 256 times MaxPixels is 1,048,576.
        SafetyLimits tight = new() { MaxPixels = 4096 };
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(Document(254, true), tight));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);

        // Masks that hide nothing cost nothing.
        Load(Document(255, false), tight);
    }

    [Theory]
    [InlineData("gegl:dropshadow", "grow-radius", 100f, 1, 300_000)]
    [InlineData("gegl:gaussian-blur", "std-dev-x", 32f, 4, 50_000)]
    public void AFilterCountsWhatItCostsNotOnlyItsPixels(string operation, string property, float value, int filters, int maxPixels)
    {
        XcfEntry layer = XcfLayer(200);
        XcfEffect effect = new("f", operation, true, (property, 3, XcfFile.Be(value)), ("std-dev-y", 3, XcfFile.Be(value))) { Opacity = 1 };
        layer.Effects.AddRange(Enumerable.Repeat(effect, filters));
        byte[] data = Xcf(200, layer);

        // Every buffer is within MaxPixels, and the buffers together are within 64 times MaxPixels.
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(data, new SafetyLimits { MaxPixels = maxPixels }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
        Load(data, new SafetyLimits());
    }

    private static XcfEntry XcfLayer(int side) => new() { Width = side, Height = side, Pixels = new byte[side * side * 4] };

    private static byte[] Xcf(int side, XcfEntry layer)
    {
        XcfFile file = new(side, side) { Version = 22 };
        file.Layers.Add(layer);
        return file.Build();
    }

    private static string OraLayers(int count)
    {
        StringBuilder layers = new();
        for (int i = 0; i < count; i++)
        {
            layers.Append("""<layer src="data/a.png"/>""");
        }

        return layers.ToString();
    }

    private static void Load(byte[] data, SafetyLimits limits)
    {
        EgamiContext context = EgamiContext.Default.WithExtendedFormats() with { Limits = limits };
        using Raster raster = Raster.Load(new MemoryStream(data), context);
    }
}
