using Egami.Analysis;
using Egami.Formats.Bmp;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Palettes
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Poster()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region quantize
        // A 16-color poster with Atkinson's dither; the pixel type stays as it was.
        photo.Apply(ops => ops.Quantize(new PaletteOptions { MaxColors = 16, Dither = DitherMode.Atkinson }), Ct);
        photo.Save("poster.png");
        #endregion

        Assert.True(photo.CountColors() <= 16);
    }

    [Fact]
    public void EInk()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region remap
        // Map onto a fixed palette: here an e-ink display's six inks.
        Palette inks = Palette.FromColors([Rgba8.Black, Rgba8.White, new(255, 0, 0, 255), new(255, 255, 0, 255), new(0, 0, 255, 255), new(0, 255, 0, 255)]);
        photo.Apply(ops => ops.Remap(inks, DitherMode.FloydSteinberg), Ct);
        #endregion

        Assert.True(photo.CountColors() <= 6);
    }

    [Fact]
    public void BuildAndReuse()
    {
        using SampleFiles files = new();
        using Raster first = Raster.Load("duck.png");
        using Raster second = Raster.Load("egret.png");

        #region build
        // Build one palette from an image, polished by k-means, and use it for other images and for every GIF frame.
        Palette shared = Palette.Build(first, new PaletteOptions { MaxColors = 64, RefineIterations = 6 });
        second.Apply(ops => ops.Remap(shared), Ct);
        second.Save("egret.gif", new GifWriterOptions { Palette = new PaletteOptions { FixedPalette = shared, Dither = DitherMode.Bayer4x4 } });
        #endregion

        Assert.True(shared.Count <= 64);
    }

    [Fact]
    public void ReadyMade()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region ready-made
        // Ready-made palettes: web-safe colors, black and white, gray levels, and color cubes such as 3-3-2.
        using Raster web = photo.Derive(ops => ops.Remap(Quantization.Palettes.WebSafe, DitherMode.Ordered), Ct);
        using Raster bilevel = photo.Derive(ops => ops.Remap(Quantization.Palettes.BlackAndWhite, DitherMode.Riemersma), Ct);
        using Raster fourGrays = photo.Derive(ops => ops.Remap(Quantization.Palettes.Grayscale(4)), Ct);
        using Raster rgb332 = photo.Derive(ops => ops.Remap(Quantization.Palettes.Uniform(8, 8, 4), DitherMode.Bayer16x16), Ct);
        #endregion

        Assert.True(bilevel.CountColors() <= 2);
    }

    [Fact]
    public void CustomKernel()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region kernel
        // A custom error-diffusion kernel: half the error to the right, a quarter down and a quarter down-left, at 80% strength,
        // scanning every other row backwards.
        ErrorDiffusionKernel kernel = new(new[,] { { 0, 0, 2 }, { 1, 1, 0 } }, divisor: 4, origin: 1);
        photo.Apply(ops => ops.Quantize(new PaletteOptions { MaxColors = 8, Kernel = kernel, DitherStrength = 0.8f, Serpentine = true }), Ct);
        #endregion

        Assert.True(photo.CountColors() <= 8);
    }

    [Fact]
    public void Indexed()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region indexed
        // Indices plus palette, for a PDF indexed-color image or a format of your own.
        using IndexedImage indexed = photo.ToIndexed(new PaletteOptions { MaxColors = 64 });
        byte[] lookup = [.. indexed.Palette.Colors.SelectMany(c => new[] { c.R, c.G, c.B })];
        byte[] samples = indexed.Indices.ToArray();
        #endregion

        Assert.Equal(photo.Width * photo.Height, samples.Length);
        Assert.True(lookup.Length <= 64 * 3);
    }

    [Fact]
    public void LoadIndexed()
    {
        using SampleFiles files = new();
        using (Raster photo = Raster.Load("duck.png"))
        {
            photo.Save("logo.png", new PngWriterOptions { ColorType = PngColorType.Palette });
        }

        #region load-indexed
        // The indices and palette as the file stores them: no quantizing, no lookup back from colors.
        using IndexedImage stored = IndexedImage.Load("logo.png");
        Rgba8 topLeft = stored.Palette.Colors[stored.Row(0)[0]];
        Console.WriteLine($"{stored.Palette.Count} colors at {stored.BitsPerIndex} bits");

        // The same pixels Raster.Load gives, when you need colors after all.
        using Raster<Rgba8> colors = stored.ToRaster();
        #endregion

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>("logo.png");
        Assert.Equal(loaded.Frames[0].Row(0)[0], topLeft);
        Assert.Equal(loaded.Frames[0].Row(0)[0], colors.Frames[0].Row(0)[0]);
    }

    [Fact]
    public void CreateIndexed()
    {
        using SampleFiles files = new();

        #region create-indexed
        // Indices and a palette you made yourself: written as given, at the smallest depth that holds them.
        Palette palette = Palette.FromColors([new Rgba8(255, 255, 255, 255), new Rgba8(200, 30, 30, 255), new Rgba8(30, 30, 200, 255)]);
        byte[] indices = new byte[64 * 64];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = (byte)((i / 64 / 16) % 3);
        }

        using IndexedImage image = IndexedImage.Create(64, 64, palette, indices);
        image.Save("stripes.png");                        // 2-bit palette PNG
        image.Save("stripes.gif");                        // one frame, one global table
        image.Save("stripes.bmp", new BmpWriterOptions { PixelFormat = BmpPixelFormat.Indexed4 });
        #endregion

        using IndexedImage back = IndexedImage.Load("stripes.png");
        Assert.Equal(2, back.BitsPerIndex);
        Assert.True(back.Indices.SequenceEqual(indices));
        using IndexedImage bmp = IndexedImage.Load("stripes.bmp");
        Assert.Equal(4, bmp.BitsPerIndex);
        Assert.True(bmp.Indices.SequenceEqual(indices));
    }

    [Fact]
    public void IndexedFrames()
    {
        using SampleFiles files = new();
        using (Raster photo = Raster.Load("duck.png"))
        {
            photo.Save("spinner.gif");
        }

        #region indexed-animation
        // Every frame as stored, with its own rectangle and palette; nothing is composed onto the canvas.
        using IndexedAnimation animation = IndexedAnimation.Load("spinner.gif");
        foreach (IndexedAnimationFrame frame in animation.Frames)
        {
            Console.WriteLine($"{frame.Image.Width}×{frame.Image.Height} at {frame.X},{frame.Y}, {frame.Image.Palette.Count} colors, {frame.Duration}");
        }
        #endregion

        Assert.Single(animation.Frames);
    }

    [Fact]
    public void Dominant()
    {
        using SampleFiles files = new();
        using Raster logo = Raster.Load("duck.png");

        #region dominant
        // The main colors and how much of the picture each covers, e.g. to pick brand colors from a logo or a placeholder color.
        IReadOnlyList<WeightedColor> colors = logo.DominantColors(5);
        foreach ((Rgba8 color, double weight) in colors)
        {
            Console.WriteLine($"#{color.R:X2}{color.G:X2}{color.B:X2} covers {weight:P0}");
        }
        #endregion

        Assert.Equal(5, colors.Count);
    }
}
