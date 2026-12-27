using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Tests.Krita;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>Krita files whose layers are flattened: masks, filters, memory and damaged parts.</summary>
public class KritaLayerStackTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    // Stored pixels are BGRA.
    private static readonly byte[] Red = KraFile.Bytes(0, 0, 255, 255);

    [Fact]
    public void ADamagedProfileIsSkippedLenientlyAndThrowsStrictlyWithNothingLeftHeld()
    {
        byte[] file = KraFile.Create(8, 8, KraFile.Layer("red"), [.. Fill("red", Red), ("Unnamed/annotations/icc", new byte[2000])]);
        Damage(file, "Unnamed/annotations/icc");

        WatchedMemory memory = new();
        EgamiContext context = Context with { Memory = memory };
        using (Raster flat = Raster.Load(new MemoryStream(file), context))
        {
            Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.ProfileSkipped");
        }

        using (LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file), context: context))
        {
            Assert.True(document.Metadata.IccProfile.IsEmpty);
            Assert.Contains(document.Metadata.Warnings, w => w.Id == "Krita.ProfileSkipped");
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(file), context, Strict));
        Assert.Throws<CorruptDataException>(() => LayeredImage.ReadLayers(new MemoryStream(file), Strict, context));
        Assert.Equal(0, memory.Held);
    }

    [Fact]
    public void AHiddenMaskLeavesNothingHeld()
    {
        string masks = KraFile.Masks(KraFile.Mask("off", "transparencymask", "visible=\"0\""));
        byte[] file = KraFile.Create(
            8,
            8,
            KraFile.Layer("group", "grouplayer", content: $"<layers>{KraFile.Layer("red")}</layers>{masks}"),
            [.. Fill("red", Red), .. MaskOf("off", 0)]);
        WatchedMemory memory = new();

        Raster.Load(new MemoryStream(file), Context with { Memory = memory }).Dispose();

        Assert.Equal(0, memory.Held);
    }

    [Fact]
    public void ALaterDamagedLayerLeavesNoSelectionHeld()
    {
        byte[] damaged = Encoding.UTF8.GetBytes("<params>");
        static string Filtered(string name) => KraFile.Layer(name, content: KraFile.Masks(KraFile.Mask(name + "-filter", "filtermask", "filtername=\"invert\"")));
        byte[] file = KraFile.Create(
            8,
            8,
            Filtered("bad") + Filtered("good"),
            [
                .. Fill("good", Red), .. Fill("bad", Red),
                (KraFile.Path("good-filter.pixelselection"), KraFile.Tiles(1, [(0, 0, new byte[4096])])),
                (KraFile.Path("good-filter.pixelselection.defaultpixel"), [0]),
                (KraFile.Path("bad-filter.filterconfig"), damaged),
            ]);
        WatchedMemory memory = new();

        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(file), Context with { Memory = memory }, Strict));
        Assert.Throws<CorruptDataException>(() => LayeredImage.ReadLayers(new MemoryStream(file), Strict, Context with { Memory = memory }));
        Assert.Equal(0, memory.Held);
    }

    [Fact]
    public void MasksThatAreFreedAfterTheirLayerDoNotAddUp()
    {
        const int Layers = 80;
        string layers = string.Concat(Enumerable.Range(0, Layers).Select(i => KraFile.Layer($"l{i}", content: KraFile.Masks(KraFile.Mask($"m{i}", "transparencymask")))));
        byte[] file = KraFile.Create(64, 64, layers, Enumerable.Range(0, Layers).SelectMany(i => (IEnumerable<(string, byte[])>)[.. Fill($"l{i}", Red), .. MaskOf($"m{i}", 255, 128)]));

        // Eighty masks of 4 KB each are more than the limit, one at a time with the canvases far less.
        using Raster flat = Raster.Load(new MemoryStream(file), Context with { Limits = Context.Limits with { MaxTotalBytes = 250_000 } });

        Assert.Equal(64, flat.Width);
    }

    [Fact]
    public void AGroupsMaskUnderItsFilterIsAppliedBeforeTheFilter()
    {
        string masks = KraFile.Masks(
            KraFile.Mask("blur", "filtermask", "filtername=\"gaussian blur\""),
            KraFile.Mask("half", "transparencymask"));
        byte[] half = KraFile.Tiles(1, [(0, 0, [.. Enumerable.Range(0, 4096).Select(i => (byte)(i % 64 < 8 ? 255 : 0))])]);
        byte[] file = KraFile.Create(
            16,
            16,
            KraFile.Layer("group", "grouplayer", content: $"<layers>{KraFile.Layer("red")}</layers>{masks}"),
            [
                .. Fill("red", Red, 16, 16),
                (KraFile.Path("blur.filterconfig"), Config(("horizRadius", "3"), ("vertRadius", "3"))),
                (KraFile.Path("half.pixelselection"), half),
                (KraFile.Path("half.pixelselection.defaultpixel"), [0]),
            ]);

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Context, Strict);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file), Strict, Context);
        using Raster again = document.Flatten();

        // The blur spreads the shape the mask left, so the edge is soft on both sides.
        Assert.InRange(flat.Row(8)[8].A, 1, 254);
        Assert.InRange(flat.Row(8)[7].A, 1, 254);
        Assert.Equal(flat.Row(8).ToArray(), Assert.IsType<Raster<Rgba8>>(again).Row(8).ToArray());
    }

    [Fact]
    public void ACurveWithACornerPointIsNotAppliedAndIsNamed()
    {
        byte[] file = Adjusted("perchannel", [.. Fill("paint", KraFile.Bytes(50, 100, 200, 255))], "RGBA", ("curve0", "0,0;0.5,0.2,is_corner;1,1;"));

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Context, Strict);

        Assert.Equal(new Rgba8(200, 100, 50, 255), flat.Row(0)[0]);
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "Krita.FiltersNotApplied");
    }

    [Theory]
    [InlineData("0,0,is_corner;0.5,0.75;1,1,is_corner;")] // Corners at the ends change nothing.
    [InlineData("0,0;0.5,0.5,is_corner;1,1;")] // Nor does one on a straight line.
    public void ACornerThatChangesNothingKeepsTheCurve(string curve)
    {
        byte[] file = Adjusted("perchannel", [.. Fill("paint", KraFile.Bytes(50, 100, 200, 255))], "RGBA", ("curve0", curve));

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Context, Strict);

        Assert.DoesNotContain(flat.Metadata.Warnings, w => w.Id == "Krita.FiltersNotApplied");
    }

    [Fact]
    public void DarkeningValuesAboveOneInHslGivesNumbers()
    {
        byte[][] pixels = [KraFile.Floats(3, 3, 3, 1), KraFile.Floats(3, 2.9f, 3, 1)];
        byte[] file = Adjusted("hsvadjustment", KraFile.Paint("paint", 2, 1, 16, (x, _) => pixels[x]), "RGBAF32", ("type", "1"), ("v", "-10"));

        using Raster flat = Raster.Load(new MemoryStream(file), Context, Strict);
        using Raster<RgbaF32> values = flat.As<RgbaF32>();

        RgbaF32 gray = values.Row(0)[0], colored = values.Row(0)[1];
        Assert.Equal(2.7f, gray.R, 1e-4f);
        Assert.Equal(2.7f, gray.G, 1e-4f);
        Assert.Equal(2.7f, colored.R, 1e-4f);
        Assert.Equal(2.61f, colored.G, 1e-4f);
    }

    /// <summary>A paint layer under a filter layer, on a canvas of 2×1.</summary>
    private static byte[] Adjusted(string filter, IEnumerable<(string, byte[])> paint, string space, params (string Name, string Value)[] settings) =>
        KraFile.Create(
            2,
            1,
            KraFile.Layer("adjust", "adjustmentlayer", $"filtername=\"{filter}\" compositeop=\"copy\"") + KraFile.Layer("paint"),
            [.. paint, (KraFile.Path("adjust.filterconfig"), Config(settings))],
            space);

    private static byte[] Config(params (string Name, string Value)[] settings) => Encoding.UTF8.GetBytes(
        $"""<!DOCTYPE params><params version="1">{string.Concat(settings.Select(s => $"""<param name="{s.Name}">{s.Value}</param>"""))}</params>""");

    private static (string, byte[])[] Fill(string file, byte[] color, int width = 8, int height = 8) => KraFile.Paint(file, width, height, color.Length, (_, _) => color);

    private static (string, byte[])[] MaskOf(string name, byte value, byte blank = 0) =>
    [
        (KraFile.Path(name + ".pixelselection"), KraFile.Tiles(1, [(0, 0, [.. Enumerable.Repeat(value, 4096)])])),
        (KraFile.Path(name + ".pixelselection.defaultpixel"), [blank]),
    ];

    /// <summary>Makes an entry's deflate data start with a block of the reserved type.</summary>
    private static void Damage(byte[] zip, string entry)
    {
        byte[] name = Encoding.ASCII.GetBytes(entry);
        int at = zip.AsSpan().IndexOf(name) - 30;
        Assert.Equal(0x04034B50u, BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(at)));
        zip[at + 30 + name.Length + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 28))] = 0x07;
    }
}
