using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.OpenRaster;
using Egami.Formats.Psd;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.OpenRaster;

public class OpenRasterTests
{
    private const int W = 16, H = 12;

    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();

    public static TheoryData<string> Ops() =>
    [
        "svg:src-over", "svg:multiply", "svg:screen", "svg:overlay", "svg:darken", "svg:lighten", "svg:color-dodge",
        "svg:color-burn", "svg:hard-light", "svg:soft-light", "svg:difference", "svg:exclusion", "svg:hue", "svg:saturation",
        "svg:color", "svg:luminosity", "svg:plus", "svg:plus-lighter", "svg:dst-in", "svg:dst-out", "svg:src-atop", "svg:dst-atop",
    ];

    [Theory]
    [MemberData(nameof(Ops))]
    public void EveryCompositeOpMatchesTheSpecification(string op)
    {
        using Raster<Rgba8> bottom = OraFile.Pattern(W, H, 1), top = OraFile.Pattern(10, 8, 2);
        byte[] file = OraFile.Create(
            W,
            H,
            $"""<layer src="data/top.png" x="3" y="2" opacity="0.75" composite-op="{op}"/><layer src="data/bottom.png"/>""",
            [("data/top.png", OraFile.PngOf(top)), ("data/bottom.png", OraFile.PngOf(bottom))]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);

        Assert.Empty(flat.Metadata.Warnings);
        Compare(flat, (x, y) => W3C.Composite(op, At(bottom, x, y), At(top, x - 3, y - 2, 0.75)));
    }

    [Theory]
    [InlineData("isolate")]
    [InlineData("auto")]
    public void StacksAreIsolatedUnlessTheySayAuto(string isolation)
    {
        using Raster<Rgba8> bottom = OraFile.Pattern(W, H, 3), lower = OraFile.Pattern(W, H, 4), upper = OraFile.Pattern(W, H, 5);
        byte[] file = OraFile.Create(
            W,
            H,
            $"""
            <stack name="group" isolation="{isolation}" composite-op="svg:screen">
              <layer src="data/upper.png" composite-op="svg:multiply"/>
              <layer src="data/lower.png"/>
            </stack>
            <layer src="data/bottom.png"/>
            """,
            [("data/bottom.png", OraFile.PngOf(bottom)), ("data/lower.png", OraFile.PngOf(lower)), ("data/upper.png", OraFile.PngOf(upper))]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);

        Compare(flat, (x, y) =>
        {
            if (isolation == "auto")
            {
                // The group is as if it were not there: each layer blends with its own op, the group's is ignored.
                return W3C.Composite("svg:multiply", W3C.Composite("svg:src-over", At(bottom, x, y), At(lower, x, y)), At(upper, x, y));
            }

            (double R, double G, double B, double A) group = W3C.Composite("svg:multiply", W3C.Composite("svg:src-over", default, At(lower, x, y)), At(upper, x, y));
            return W3C.Composite("svg:screen", At(bottom, x, y), group);
        });
    }

    [Fact]
    public void AStackThatSaysAutoGivesEachLayerItsOpacity()
    {
        byte[] file = OraFile.Create(
            4,
            4,
            """
            <stack isolation="auto" opacity="0.5"><layer src="red.png"/><layer src="green.png"/></stack>
            <layer src="blue.png"/>
            """,
            [("red.png", OraFile.Png(4, 4, new Rgba8(255, 0, 0, 255))), ("green.png", OraFile.Png(4, 4, new Rgba8(0, 255, 0, 255))), ("blue.png", OraFile.Png(4, 4, new Rgba8(0, 0, 255, 255)))]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file));
        using Raster again = document.Flatten();

        Assert.Equal(new Rgba8(128, 64, 64, 255), ((Raster<Rgba8>)flat).Pixel(1, 1));
        Assert.Equal(new Rgba8(128, 64, 64, 255), ((Raster<Rgba8>)again).Pixel(1, 1));
    }

    [Theory]
    [InlineData("krita:behind", 0, 0, 255)]
    [InlineData("krita:allanon", 128, 0, 128)]
    [InlineData("krita:darker color", 0, 0, 255)]
    public void KritasOwnModesAreRead(string op, byte r, byte g, byte b)
    {
        byte[] file = OraFile.Create(
            4,
            4,
            $"""<layer src="red.png" composite-op="{op}"/><layer src="blue.png"/>""",
            [("red.png", OraFile.Png(4, 4, new Rgba8(255, 0, 0, 255))), ("blue.png", OraFile.Png(4, 4, new Rgba8(0, 0, 255, 255)))]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);

        Assert.Equal(new Rgba8(r, g, b, 255), ((Raster<Rgba8>)flat).Pixel(1, 1));
        Assert.Empty(flat.Metadata.Warnings);
    }

    [Fact]
    public void HiddenLayersOffsetsAndGroupOpacityApply()
    {
        byte[] red = OraFile.Png(4, 4, new Rgba8(255, 0, 0, 255)), blue = OraFile.Png(4, 4, new Rgba8(0, 0, 255, 255));
        byte[] file = OraFile.Create(
            8,
            8,
            """
            <layer src="b.png" visibility="hidden"/>
            <stack visibility="hidden"><layer src="b.png"/></stack>
            <layer src="b.png" x="2000000000" y="-2000000000"/>
            <stack opacity="0.5"><stack><layer src="r.png" x="-2" y="6"/></stack></stack>
            <layer src="b.png" x="6" y="-2"/>
            """,
            [("r.png", red), ("b.png", blue)]);

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Context);

        Assert.Equal(new Rgba8(255, 0, 0, 128), flat.Pixel(0, 7));
        Assert.Equal(new Rgba8(255, 0, 0, 128), flat.Pixel(1, 6));
        Assert.Equal(default, flat.Pixel(2, 6));
        Assert.Equal(new Rgba8(0, 0, 255, 255), flat.Pixel(7, 0));
        Assert.Equal(new Rgba8(0, 0, 255, 255), flat.Pixel(6, 1));
        Assert.Equal(default, flat.Pixel(5, 0));
        Assert.Equal(default, flat.Pixel(3, 3));
    }

    [Fact]
    public void LoadAndProbeGiveTheStoredPicture()
    {
        byte[] file = OraFile.Create(
            8,
            6,
            """<layer src="l.png"/>""",
            [("l.png", OraFile.Png(8, 6, new Rgba8(255, 0, 0, 255))), ("mergedimage.png", OraFile.Png(8, 6, new Rgb8(1, 2, 3)))],
            """ xres="300" yres="150" """);

        using Raster loaded = Raster.Load(new MemoryStream(file), Context);
        RasterInfo info = Raster.Probe(new MemoryStream(file), Context);

        Assert.Equal(new Rgb8(1, 2, 3), Assert.IsType<Raster<Rgb8>>(loaded).Pixel(0, 0));
        Assert.Equal("OpenRaster", loaded.Metadata.FormatName);
        Assert.Equal(("OpenRaster", 8, 6, loaded.Layout), (info.Format.Name, info.Width, info.Height, info.Layout));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutAStoredPictureTheLayersFlatten(bool deep)
    {
        byte[] layer = deep ? OraFile.Png(3, 3, new Rgba16(1000, 2000, 3000, 65535)) : OraFile.Png(3, 3, new Rgba8(10, 20, 30, 255));
        byte[] file = OraFile.Create(3, 3, """<layer src="l.png"/>""", [("l.png", layer)], """ xres="300" yres="150" """);

        using Raster loaded = Raster.Load(new MemoryStream(file), Context);
        RasterInfo info = Raster.Probe(new MemoryStream(file), Context);

        if (deep)
        {
            Assert.Equal(new Rgba16(1000, 2000, 3000, 65535), Assert.IsType<Raster<Rgba16>>(loaded).Pixel(1, 1));
        }
        else
        {
            Assert.Equal(new Rgba8(10, 20, 30, 255), Assert.IsType<Raster<Rgba8>>(loaded).Pixel(1, 1));
        }

        Assert.Equal((3, 3, loaded.Layout), (info.Width, info.Height, info.Layout));
        Assert.Equal(new(300, 150, Metadata.ResolutionUnit.PerInch), loaded.Metadata.Resolution);
    }

    [Fact]
    public void ReadLayersGivesTheStackBottomToTop()
    {
        byte[] file = OraFile.Create(
            8,
            8,
            """
            <layer name="top" src="a.png" x="1" y="2" opacity="0.25" composite-op="svg:multiply" visibility="hidden"/>
            <stack name="group" isolation="auto"><layer name="inner" src="a.png"/></stack>
            <layer name="bottom" src="a.png"/>
            """,
            [("a.png", OraFile.Png(2, 3, new Rgba8(200, 100, 50, 255)))]);

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file));

        Assert.Equal((8, 8, "OpenRaster"), (document.Width, document.Height, document.Format.Name));
        Assert.Equal(["bottom", "inner", "group", "top"], document.Layers.Select(l => l.Info.Name));
        Assert.Equal([-1, 2, -1, -1], document.Layers.Select(l => l.ParentIndex));
        LayeredLayer top = document.Layers[3];
        Assert.Equal(new LayeredLayerInfo("top", 0.25f, BlendMode.Multiply, "svg:multiply", false, LayeredLayerKind.Layer), top.Info);
        Assert.Equal((1, 2, 2, 3), (top.X, top.Y, top.Pixels!.Width, top.Pixels.Height));
        Assert.True(document.Layers[2].Info.IsPassThrough);
        Assert.Null(document.Merged);

        using Raster before = document.Flatten();
        using Raster loaded = Raster.Load(new MemoryStream(file), Context);
        Assert.Equal(Bytes(loaded), Bytes(before));

        top.Info = top.Info with { IsVisible = true, Opacity = 1, BlendMode = BlendMode.SourceOver };
        using Raster after = document.Flatten();
        Assert.Equal(new Rgba8(200, 100, 50, 255), ((Raster<Rgba8>)after).Pixel(2, 4));
        Assert.Equal(default, ((Raster<Rgba8>)before).Pixel(2, 4));
    }

    [Fact]
    public void AClippedLayerDrawsOnlyWhereItsBaseIs()
    {
        byte[] file = OraFile.Create(
            4,
            1,
            """<layer src="wide.png"/><layer src="narrow.png"/>""",
            [("wide.png", OraFile.Png(4, 1, new Rgba8(0, 255, 0, 255))), ("narrow.png", OraFile.Png(2, 1, new Rgba8(255, 0, 0, 255)))]);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file));
        document.Layers[1].Info = document.Layers[1].Info with { IsClipped = true };

        using Raster flat = document.Flatten();

        Assert.Equal([new Rgba8(0, 255, 0, 255), new Rgba8(0, 255, 0, 255), default, default], ((Raster<Rgba8>)flat).Row(0).ToArray());
    }

    [Fact]
    public void ReadLayersFlattensAPsdAsPsdImageDoes()
    {
        foreach (string name in new[] { "layered-rgb8.psd", "layered-clip.psd", "layered-fill.psd", "layered-gray16.psd" })
        {
            string path = Path.Combine(AppContext.BaseDirectory, "images", "psd", name);
            using LayeredDocument document = LayeredImage.ReadLayers(path);
            using PsdDocument psd = PsdImage.ReadLayers(path);
            using Raster mine = document.Flatten(), theirs = psd.Flatten();

            Assert.Equal(Bytes(theirs), Bytes(mine));
            Assert.Equal(psd.Layers.Select(l => (l.Info.Name, l.ParentIndex)), document.Layers.Select(l => (l.Info.Name, l.ParentIndex)));
            using Raster stored = Raster.Load(path, EgamiContext.Default, new PsdReaderOptions { Composite = PsdComposite.Stored });
            Assert.Equal(Bytes(stored), Bytes(document.Merged!));

            foreach (LayeredLayer layer in document.Layers)
            {
                layer.Info = layer.Info with { IsVisible = false };
            }

            foreach (PsdLayerImage layer in psd.Layers)
            {
                layer.Info = layer.Info with { IsVisible = false };
            }

            using Raster hidden = document.Flatten(), hiddenPsd = psd.Flatten();
            Assert.Equal(Bytes(hiddenPsd), Bytes(hidden));
        }
    }

    [Fact]
    public void WhatCannotBeReadIsSkippedWithAWarning()
    {
        byte[] file = OraFile.Create(
            4,
            4,
            """
            <layer name="odd" src="a.png" composite-op="krita:parallel"/>
            <layer name="gone" src="nowhere.png"/>
            <layer name="broken" src="broken.png"/>
            <layer name="drawing" src="a.svg"/>
            <text name="words"/>
            <filter name="blur"/>
            <thing/>
            <layer src="a.png"/>
            """,
            [("a.png", OraFile.Png(4, 4, new Rgba8(9, 9, 9, 255))), ("broken.png", [1, 2, 3]), ("a.svg", [60])]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file));

        Assert.Equal(new Rgba8(9, 9, 9, 255), ((Raster<Rgba8>)flat).Pixel(0, 0));
        string warnings = string.Join('\n', flat.Metadata.Warnings.Select(w => w.Message));
        foreach (string expected in new[] { "krita:parallel", "\"gone\"", "\"broken\"", "\"drawing\"", "\"words\"", "\"blur\"", "thing" })
        {
            Assert.Contains(expected, warnings);
        }

        Assert.Null(document.Layers.Single(l => l.Info.Name == "odd").Info.BlendMode);
        Assert.Equal(LayeredLayerKind.Vector, document.Layers.Single(l => l.Info.Name == "drawing").Info.Kind);
        Assert.Equal(LayeredLayerKind.Text, document.Layers.Single(l => l.Info.Name == "words").Info.Kind);
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };
        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(OraFile.Create(4, 4, """<layer src="nowhere.png"/>""", [])), Context, strict));
    }

    [Fact]
    public void ABrokenStoredPictureFallsBackToTheLayers()
    {
        byte[] file = OraFile.Create(2, 2, """<layer src="a.png"/>""", [("a.png", OraFile.Png(2, 2, new Rgba8(7, 8, 9, 255))), ("mergedimage.png", [1, 2, 3])]);

        using Raster flat = Raster.Load(new MemoryStream(file), Context);
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file));

        Assert.Equal(new Rgba8(7, 8, 9, 255), ((Raster<Rgba8>)flat).Pixel(0, 0));
        Assert.Contains(flat.Metadata.Warnings, w => w.Id == "OpenRaster.MergedImageSkipped");
        Assert.Null(document.Merged);
        Assert.Contains(document.Metadata.Warnings, w => w.Id == "OpenRaster.MergedImageSkipped");
    }

    [Theory]
    [InlineData("a.png")]
    [InlineData("mergedimage.png")]
    public void DamagedCompressedDataIsAnEgamiError(string entry)
    {
        byte[] png = OraFile.Png(2, 2, new Rgba8(7, 8, 9, 255));
        byte[] file = OraFile.Create(2, 2, """<layer src="a.png"/>""", [("a.png", png), ("mergedimage.png", png)]);

        // The first byte of the entry's deflate data, after its local header: a block type that does not exist.
        int name = file.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(entry));
        file[name + entry.Length] = 0xFF;
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };

        Assert.Throws<CorruptDataException>(() =>
        {
            using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file), strict);
            _ = document.Merged;
        });
    }

    [Theory]
    [InlineData("""<image w="100000000" h="100000000"><stack/></image>""", typeof(LimitExceededException))]
    [InlineData("""<image w="0" h="4"><stack/></image>""", typeof(CorruptDataException))]
    [InlineData("""<image w="4" h="4"/>""", typeof(CorruptDataException))]
    [InlineData("""<!DOCTYPE image [<!ENTITY a "a">]><image w="4" h="4"><stack/></image>""", typeof(CorruptDataException))]
    [InlineData("""<image w="4" h="4"><stack>""", typeof(CorruptDataException))]
    [InlineData("""<picture/>""", typeof(CorruptDataException))]
    public void ABadStackIsRefused(string xml, Type exception)
    {
        byte[] file = OraFile.Zip([("stack.xml", System.Text.Encoding.UTF8.GetBytes(xml))]);

        Assert.Throws(exception, () => Raster.Load(new MemoryStream(file), Context));
    }

    [Fact]
    public void DeepNestingAndLargeLayersAreRefused()
    {
        byte[] deep = OraFile.Create(4, 4, string.Concat(Enumerable.Repeat("<stack>", 100)) + string.Concat(Enumerable.Repeat("</stack>", 100)), []);
        Assert.Throws<CorruptDataException>(() => Raster.Load(new MemoryStream(deep), Context));

        byte[] large = OraFile.Create(4, 4, """<layer src="a.png"/>""", [("a.png", OraFile.Png(600, 600, new Rgba8(1, 1, 1, 1)))]);
        EgamiContext small = Context with { Limits = Context.Limits with { MaxTotalBytes = 1 << 20 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(large), small));
        Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(large), context: small));

        Assert.Throws<CorruptDataException>(() => LayeredImage.ReadLayers(new MemoryStream(OraFile.Zip([]))));
        Assert.Throws<UnsupportedFormatException>(() => LayeredImage.ReadLayers(new MemoryStream(OraFile.Zip([], "application/zip"))));
    }

    [Fact]
    public void TheFormatIsRegisteredWithTheExtendedFormats()
    {
        Assert.Contains(OpenRasterFormat.Info, Context.Formats);
        Assert.DoesNotContain(OpenRasterFormat.Info, EgamiContext.Default.Formats);
    }

    private static byte[] Bytes(Raster raster)
    {
        using Raster<RgbaF32> floats = raster.As<RgbaF32>();
        byte[] bytes = new byte[floats.Width * floats.Height * 16];
        for (int y = 0; y < floats.Height; y++)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(floats.Row(y)).CopyTo(bytes.AsSpan(y * floats.Width * 16));
        }

        return bytes;
    }

    private static (double R, double G, double B, double A) At(Raster<Rgba8> raster, int x, int y, double opacity = 1)
    {
        if (x < 0 || y < 0 || x >= raster.Width || y >= raster.Height)
        {
            return default;
        }

        Rgba8 p = raster.Pixel(x, y);
        return (p.R / 255d, p.G / 255d, p.B / 255d, p.A / 255d * opacity);
    }

    /// <summary>Compares premultiplied values within a level: the straight color of a nearly clear pixel is not defined better.</summary>
    private static void Compare(Raster flat, Func<int, int, (double R, double G, double B, double A)> expected)
    {
        Raster<Rgba8> actual = Assert.IsType<Raster<Rgba8>>(flat);
        for (int y = 0; y < flat.Height; y++)
        {
            for (int x = 0; x < flat.Width; x++)
            {
                (double r, double g, double b, double a) = expected(x, y);
                Rgba8 p = actual.Pixel(x, y);
                double worst = new[]
                {
                    Math.Abs(p.A - (a * 255)),
                    Math.Abs((p.R * p.A / 255d) - (r * a * 255)),
                    Math.Abs((p.G * p.A / 255d) - (g * a * 255)),
                    Math.Abs((p.B * p.A / 255d) - (b * a * 255)),
                }.Max();
                Assert.True(worst <= 1.01, $"({x}, {y}): {p} against ({r * 255:F1}, {g * 255:F1}, {b * 255:F1}, {a * 255:F1}).");
            }
        }
    }
}
