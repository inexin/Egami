using System.Numerics;
using System.Text;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Layers.Filters;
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

    [Fact]
    public void KritaFiltersThatNameOneSettingsFileShareIt()
    {
        byte[] data = KritaFilterMasks(3, _ => "m", [("m", "0;1;1.2;0;1")]);

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data), context: EgamiContext.Default.WithExtendedFormats());
        IReadOnlyList<LayeredFilter> filters = document.Layers[0].Filters;
        Assert.Equal(3, filters.Count);
        Assert.All(filters, f => Assert.Same(filters[0].Settings, f.Settings));
        Assert.Equal("0;1;1.2;0;1", filters[0].Settings["lightness"]);
    }

    [Fact]
    public void KritaFilterSettingsCountAgainstTheByteLimit()
    {
        string padded = "0;1;1.2;0;1" + new string(' ', 100_000);
        byte[] data = KritaFilterMasks(20, i => $"m{i}", Enumerable.Range(0, 20).Select(i => ($"m{i}", padded)));
        SafetyLimits limits = new() { MaxTotalBytes = 1 << 20 };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(data, limits));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        e = Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(data), context: EgamiContext.Default.WithExtendedFormats() with { Limits = limits }).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);

        // One file that every mask names is read and counted once.
        Load(KritaFilterMasks(20, _ => "m0", [("m0", padded)]), limits);
    }

    [Fact]
    public void KritaFiltersWithTheSameLevelsShareOneGrid()
    {
        byte[] data = KritaFilterMasks(100, i => $"m{i % 2}", [("m0", "0;1;1.2;0;1"), ("m1", "0;1;1.2;0;1")]);
        Load(data, SafetyLimits.Default);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Load(data, SafetyLimits.Default);

        // A grid is 431 KB, so one each would take 43 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8 << 20);
    }

    [Fact]
    public void KritaLightnessGridsCountAsFilterWork()
    {
        byte[] data = KritaFilterMasks(20, i => $"m{i}", Enumerable.Range(0, 20).Select(i => ($"m{i}", $"0;1;1.{i + 1:00};0;1")));

        // 20 different grids of 35,937 colors; 64 times MaxPixels is 64,000.
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(data, new SafetyLimits { MaxPixels = 1_000 }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
        Load(data, SafetyLimits.Default);
    }

    [Fact]
    public void KritaCurveTablesCountAgainstTheByteLimit()
    {
        // Five curves are 5 tables of 4,097 values, 82 KB a filter: 8 MB for 100 that differ, 82 KB for 100 alike.
        static byte[] Curves(Func<int, string> file, string? name = null, string layer = "", params (string, byte[])[] more)
        {
            string masks = KraFile.Masks(Enumerable.Range(0, 100).Select(i => KraFile.Mask(file(i), "filtermask", "filtername=\"perchannel\"")
                .Replace($" name=\"{file(i)}\"", $" name=\"{name ?? file(i)}\"", StringComparison.Ordinal)).ToArray());
            return KraFile.Create(
                1,
                1,
                KraFile.Layer("p", attributes: layer, content: masks),
                [
                    .. KraFile.Paint("p", 1, 1, 4, (_, _) => [10, 100, 200, 255]),
                    .. Enumerable.Range(0, 100).Select(file).Distinct().Select((name, n) => (KraFile.Path(name + ".filterconfig"), Encoding.UTF8.GetBytes(
                        $"""<params version="1">{string.Concat(Enumerable.Range(0, 5).Select(c => $"<param name=\"curve{c}\">0,0;0.5,0.{n + 100};1,1;</param>"))}</params>"""))),
                    .. more,
                ]);
        }

        SafetyLimits limits = new() { MaxTotalBytes = 1 << 20 };
        byte[] different = Curves(i => $"m{i}");

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Load(different, limits));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        e = Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(different), context: EgamiContext.Default.WithExtendedFormats() with { Limits = limits }).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);

        // Masks of one name are counted too.
        e = Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(Curves(i => $"m{i}", "m")), context: EgamiContext.Default.WithExtendedFormats() with { Limits = limits }).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);

        // A hidden layer's too: a caller can show it and flatten.
        e = Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(Curves(i => $"m{i}", layer: "visible=\"0\"")), context: EgamiContext.Default.WithExtendedFormats() with { Limits = limits }).Dispose());
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);

        // A mask's selection, already read when the tables pass the limit, is released.
        WatchedMemory memory = new();
        byte[] selected = Curves(i => $"m{i}", more: [(KraFile.Path("m0.pixelselection"), KraFile.Tiles(1, [])), (KraFile.Path("m0.pixelselection.defaultpixel"), [0])]);
        Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(selected), context: EgamiContext.Default.WithExtendedFormats() with { Limits = limits, Memory = memory }).Dispose());
        Assert.Equal(0, memory.Held);

        Load(different, SafetyLimits.Default);
        Load(Curves(_ => "m"), limits);
    }

    [Theory]
    [InlineData(1L << 30, true)]
    [InlineData(1L << 10, false)]
    public void KritaLightnessGridsAreKeptOnlyWithinTheByteLimit(long maxBytes, bool kept)
    {
        KritaFilterCache cache = new(gray: false, floating: false, maxBytes);

        Vector3[] first = cache.LightnessGrid((0, 1, 2, 0, 1), null, work: null);

        Assert.Equal(kept, ReferenceEquals(first, cache.LightnessGrid((0, 1, 2, 0, 1), null, work: null)));
    }

    /// <summary>A layer with levels masks, mask <c>i</c> named <paramref name="file"/><c>(i)</c>, and their settings files.</summary>
    private static byte[] KritaFilterMasks(int count, Func<int, string> file, IEnumerable<(string File, string Lightness)> settings)
    {
        string masks = KraFile.Masks(Enumerable.Range(0, count).Select(i => KraFile.Mask(file(i), "filtermask", "filtername=\"levels\"")).ToArray());
        return KraFile.Create(
            1,
            1,
            KraFile.Layer("p", content: masks),
            [
                .. KraFile.Paint("p", 1, 1, 4, (_, _) => [10, 100, 200, 255]),
                .. settings.Select(s => (KraFile.Path(s.File + ".filterconfig"), Encoding.UTF8.GetBytes($"""<params version="1"><param name="lightness">{s.Lightness}</param></params>"""))),
            ]);
    }

    [Fact]
    public void FilterBuffersUseWhatTheCanvasesKeptForReuseHeld()
    {
        byte[] data = KraFile.Create(
            256,
            256,
            KraFile.Layer("adjust", "adjustmentlayer", "filtername=\"invert\" compositeop=\"copy\"") + KraFile.Layer("paint"),
            KraFile.Paint("paint", 256, 256, 4, (_, _) => [1, 2, 3, 255]));

        // The root canvas and the filter's buffer take 32 bytes a pixel; a canvas kept for reuse would be 16 more.
        Load(data, new SafetyLimits { MaxTotalBytes = 40 * 256 * 256 });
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
