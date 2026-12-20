using System.Globalization;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.PaintNet;
using Egami.Operations;
using Egami.Pixels;

using Xunit;

namespace Egami.Formats.Extended.Tests.PaintNet;

/// <summary>Against pypdn's test files (MIT, see tests/images/pdn/LICENSE): files and flattened pictures made with Paint.NET.</summary>
public class PdnTests
{
    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "images", "pdn", name);

    public static TheoryData<int, string> Modes() => new()
    {
        { 1, "flattenMultiplyTest.png" },
        { 2, "FlattenAdditiveTest.png" },
        { 3, "FlattenColorBurnTest.png" },
        { 4, "FlattenColorDodgeTest.png" },
        { 5, "FlattenReflectTest.png" },
        { 6, "FlattenGlowTest.png" },
        { 7, "FlattenOverlayTest.png" },
        { 8, "FlattenDifferenceTest.png" },
        { 9, "FlattenNegationTest.png" },
        { 10, "FlattenLightenTest.png" },
        { 11, "FlattenDarkenTest.png" },
        { 12, "FlattenScreenTest.png" },
        { 13, "FlattenXORTest.png" },
    };

    [Theory]
    [MemberData(nameof(Modes))]
    public void FlattensEachBlendModeAsPaintNetDid(int layer, string truth)
    {
        using LayeredDocument document = LayeredImage.ReadLayers(Data("FlattenBlendTest.pdn"));
        Assert.Equal(14, document.Layers.Count);
        for (int i = 1; i < document.Layers.Count; i++)
        {
            document.Layers[i].Info = document.Layers[i].Info with { IsVisible = i == layer };
        }

        using Raster flat = document.Flatten();

        AssertClose(truth, flat);
    }

    [Theory]
    [InlineData("Untitled2.pdn", "flattenNormalTest.png")]
    [InlineData("oldPDN3510.pdn", "oldPDN3510.png")]
    public void LoadsAsTheFlattenedLayers(string file, string truth)
    {
        using Raster image = Raster.Load(Data(file), EgamiContext.Default.WithPaintNet());

        AssertClose(truth, image);
    }

    [Fact]
    public void ReadsTheLayersAndTheirSettings()
    {
        using LayeredDocument document = LayeredImage.ReadLayers(Data("Untitled3.pdn"));

        Assert.Equal((800, 600, PdnFormat.Info), (document.Width, document.Height, document.Format));
        Assert.Equal(["Background", "Layer 2"], document.Layers.Select(l => l.Info.Name));
        Assert.Equal(["Normal", "Additive"], document.Layers.Select(l => l.Info.BlendModeName));
        Assert.Equal(BlendMode.Add, document.Layers[1].Info.BlendMode);
        Assert.Equal(161 / 255f, document.Layers[1].Info.Opacity);
        AssertClose("layerVisibleTest1.png", document.Layers[0].Pixels!);
    }

    [Fact]
    public void ProbeReadsTheHeader()
    {
        RasterInfo info = Raster.Probe(Data("Untitled.pdn"), EgamiContext.Default.WithPaintNet());

        Assert.Equal((800, 600, "Paint.NET"), (info.Width, info.Height, info.Format.Name));
    }

    [Fact]
    public void ACutFileThrowsAndALenientReadKeepsTheWholeLayers()
    {
        byte[] data = File.ReadAllBytes(Data("Untitled2.pdn"));
        byte[] cut = data[..^20];
        EgamiContext context = EgamiContext.Default.WithPaintNet();
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };

        Assert.Throws<CorruptDataException>(() => LayeredImage.ReadLayers(new MemoryStream(cut), strict, context));
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(cut), null, context);

        Assert.NotNull(document.Layers[0].Pixels);
        Assert.Null(document.Layers[1].Pixels);
        Assert.Contains(document.Metadata.Warnings, w => w.Id == "PaintNet.LayerSkipped");
    }

    [Fact]
    public void DamagedFilesFailAsCorrupt()
    {
        byte[] data = File.ReadAllBytes(Data("Untitled.pdn"));
        EgamiContext context = EgamiContext.Default.WithPaintNet();
        Random random = new(1);
        for (int i = 0; i < 300; i++)
        {
            byte[] damaged = i < 100 ? data[..(7 + (i * data.Length / 101))] : [.. data];
            if (i >= 100)
            {
                damaged[random.Next(4, damaged.Length)] ^= (byte)(1 << random.Next(8));
            }

            try
            {
                using Raster image = Raster.Load(damaged, context);
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void KeepsToThePixelLimit()
    {
        EgamiContext context = EgamiContext.Default.WithPaintNet();
        context = context with { Limits = context.Limits with { MaxPixels = 1000 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(Data("Untitled.pdn"), context));
    }

    [Fact]
    public void ReadsChunksInAnyOrderPackedOrNot()
    {
        byte[] pixels = new byte[13 * 7 * 4];
        new Random(2).NextBytes(pixels);
        foreach ((bool compressed, bool reversed) in new[] { (true, false), (false, true), (true, true) })
        {
            // A chunk size that splits rows and pixels.
            PdnFile file = new(13, 7) { ChunkSize = 37, Compressed = compressed, Reversed = reversed };
            file.Layers.Add(new PdnEntry { Pixels = pixels });

            using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(file.Build()));

            using Raster<Rgba8> layer = document.Layers[0].Pixels!.As<Rgba8>();
            Assert.Equal(new Rgba8(pixels[2], pixels[1], pixels[0], pixels[3]), layer.Row(0)[0]);
            Assert.Equal(new Rgba8(pixels[^2], pixels[^3], pixels[^4], pixels[^1]), layer.Row(6)[12]);
        }
    }

    [Fact]
    public void ReadsOlderFilesBlendOperationsAndWarnsOfUnknownModes()
    {
        PdnFile file = new(2, 2);
        file.Layers.Add(new PdnEntry { Name = "old", Operation = "Glow", Pixels = new byte[16] });
        file.Layers.Add(new PdnEntry { Name = "new", Mode = 99, Pixels = new byte[16] });
        byte[] data = file.Build();

        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(data));
        using Raster flat = document.Flatten();

        Assert.Equal(["Glow", "mode 99"], document.Layers.Select(l => l.Info.BlendModeName));
        Assert.All(document.Layers, l => Assert.Null(l.Info.BlendMode));
        Assert.Contains("new (mode 99)", Assert.Single(flat.Metadata.Warnings, w => w.Id == "Layers.BlendModeUnknown").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFuzzSeedsLoadStrictly()
    {
        string[] seeds = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "images", "pdn-seeds"));
        Assert.NotEmpty(seeds);
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };
        foreach (string seed in seeds)
        {
            using LayeredDocument document = LayeredImage.ReadLayers(seed, strict);
            using Raster flat = document.Flatten();

            Assert.All(document.Layers, l => Assert.NotNull(l.Pixels));
        }
    }

    /// <summary>Compares at 8 bits a channel; colors where both are transparent do not matter.</summary>
    private static void AssertClose(string truth, Raster actual)
    {
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(Data(truth));
        using Raster<Rgba8> found = actual.As<Rgba8>();
        Assert.Equal((expected.Width, expected.Height), (found.Width, found.Height));
        int worst = 0, over = 0;
        for (int y = 0; y < expected.Height; y++)
        {
            ReadOnlySpan<Rgba8> a = expected.Row(y), b = found.Row(y);
            for (int x = 0; x < a.Length; x++)
            {
                int difference = a[x].A == 0 && b[x].A == 0
                    ? 0
                    : Math.Max(Math.Max(Math.Abs(a[x].R - b[x].R), Math.Abs(a[x].G - b[x].G)), Math.Max(Math.Abs(a[x].B - b[x].B), Math.Abs(a[x].A - b[x].A)));
                worst = Math.Max(worst, difference);
                over += difference > 1 ? 1 : 0;
            }
        }

        Assert.True(worst <= 1, string.Create(CultureInfo.InvariantCulture, $"{truth}: worst difference {worst}, {over} pixels off by more than 1."));
    }
}
