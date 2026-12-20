using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Operations.Resampling;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;

namespace Egami.Tests.Operations.Filters;

/// <summary>
/// Blur speed round 3: from σ <see cref="ByteBlur.RecursiveFrom"/> up, the exact blur of an opaque image on encoded values runs
/// recursively at a reduced size, and stays within a level of the sampled kernel.
/// </summary>
public class RecursiveBlurTests
{
    private const int Width = 320;
    private const int Height = 240;

    [Theory]
    [InlineData(8f)]
    [InlineData(9.3f)]
    [InlineData(12f)]
    [InlineData(15.9f)]
    [InlineData(16f)]
    [InlineData(20f)]
    [InlineData(32f)]
    [InlineData(39.9f)]
    [InlineData(40f)]
    [InlineData(100f)]
    public void IsWithinALevelOfTheKernel(float sigma)
    {
        foreach (string name in Names)
        {
            using Raster<Rgba8> source = Image(name);
            using Raster<Rgba8> kernel = source.Derive(o => o.Add(Kernel(sigma)), Ct);
            using Raster<Rgba8> blurred = source.Derive(o => o.Blur(sigma), Ct);
            int gap = PremultipliedDifference(kernel, blurred);
            Assert.True(gap <= 1, $"{name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(8f)]
    [InlineData(27f)]
    public void EveryOpaqueByteTypeIsWithinALevel(float sigma)
    {
        using Raster<Rgba8> source = Image("noisy");
        Check<Bgra8>(source, sigma);
        Check<Argb8>(source, sigma);
        Check<Rgb8>(source, sigma);
        Check<Gray8>(source, sigma);
        Check<GrayAlpha8>(source, sigma);

        static void Check<TPixel>(Raster<Rgba8> source, float sigma)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            using Raster<TPixel> typed = source.As<TPixel>();
            using Raster<TPixel> kernel = typed.Derive(o => o.Add(Kernel(sigma)), Ct);
            using Raster<TPixel> blurred = typed.Derive(o => o.Blur(sigma), Ct);
            using Raster<Rgba8> expected = kernel.As<Rgba8>();
            using Raster<Rgba8> actual = blurred.As<Rgba8>();
            int gap = PremultipliedDifference(expected, actual);
            Assert.True(gap <= 1, $"{typeof(TPixel).Name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 200)]
    [InlineData(200, 3)]
    [InlineData(17, 9)]
    [InlineData(67, 33)]
    public void SmallImagesAreWithinALevel(int width, int height)
    {
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Rgba8> source = duck.Derive(o => o.Crop(new Rect(120, 90, width, height)), Ct);
        foreach (float sigma in new[] { 8f, 16f, 100f })
        {
            using Raster<Rgba8> kernel = source.Derive(o => o.Add(Kernel(sigma)), Ct);
            using Raster<Rgba8> blurred = source.Derive(o => o.Blur(sigma), Ct);
            int gap = PremultipliedDifference(kernel, blurred);
            Assert.True(gap <= 1, $"σ {sigma}: {gap} levels");
        }
    }

    [Theory]
    [InlineData("noisy-alpha", false)]
    [InlineData("duck", true)]
    public void TransparencyAndLinearLightKeepTheKernel(string name, bool linear)
    {
        ColorSpace space = linear ? ColorSpace.Linear : ColorSpace.Encoded;
        using Raster<Rgba8> source = Image(name);
        using Raster<Rgba8> kernel = source.Derive(o => o.Add(ConvolutionOperation.Gaussian(20, linear, kernelOnly: true)), Ct);
        using Raster<Rgba8> blurred = source.Derive(o => o.Blur(20, space), Ct);
        Same(kernel, blurred);
    }

    [Theory]
    [InlineData(8f)]
    [InlineData(50f)]
    public void SameOnOneThreadAndAll(float sigma)
    {
        using Raster<Rgba8> all = Image("noisy");
        using Raster<Rgba8> one = Raster.Create<Rgba8>(all.Width, all.Height, EgamiContext.Default with { MaxParallelism = 1 });
        for (int y = 0; y < all.Height; y++)
        {
            all.Row(y).CopyTo(one.Row(y));
        }

        all.Apply(o => o.Blur(sigma), Ct);
        one.Apply(o => o.Blur(sigma), Ct);
        Same(all, one);
    }

    [Theory]
    [InlineData(8f)]
    [InlineData(20f)]
    public void InsideAnAreaItIsTheKernel(float sigma)
    {
        // A scope cuts the image to the kernel's reach, so there the kernel runs, within a level of the whole image's blur.
        Rect area = new(40, 30, 60, 50);
        using Raster<Rgba8> source = Image("noisy");
        using Raster<Rgba8> kernel = source.Derive(o => o.Add(Kernel(sigma)), Ct);
        using Raster<Rgba8> scoped = source.Derive(o => o.Within(area, w => w.Blur(sigma)), Ct);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Assert.Equal(area.Contains(new Point(x, y)) ? kernel.Row(y)[x] : source.Row(y)[x], scoped.Row(y)[x]);
            }
        }
    }

    [Theory]
    [InlineData(8f)]
    [InlineData(13f)]
    [InlineData(24f)]
    [InlineData(32f)]
    [InlineData(48f)]
    public void LargeImagesAreWithinALevel(float sigma)
    {
        // Upscaled pictures, where an endless filter's tail shows: odd sizes, so the last blocks are part of the picture.
        foreach (string name in new[] { "duck", "blocks", "zone", "noisy" })
        {
            using Raster<Rgba8> small = Image(name);
            using Raster<Rgba8> source = small.Derive(o => o.Resize(1203, 901), Ct);
            using Raster<Rgba8> kernel = source.Derive(o => o.Add(Kernel(sigma)), Ct);
            using Raster<Rgba8> blurred = source.Derive(o => o.Blur(sigma), Ct);
            int gap = PremultipliedDifference(kernel, blurred);
            Assert.True(gap <= 1, $"{name}: {gap} levels");
        }
    }

    private static readonly string[] Names = ["duck", "egret", "zone", "edges", "noise", "rings", "lines", "blocks", "noisy"];

    private static ConvolutionOperation Kernel(float sigma) => ConvolutionOperation.Gaussian(sigma, linear: false, kernelOnly: true);

    private static Raster<Rgba8> Image(string name)
    {
        if (name is "duck" or "egret" or "shapes" or "zone")
        {
            return Load(name);
        }

        Raster<Rgba8> raster = Raster.Create<Rgba8>(Width, Height);
        Random random = new(7);
        Span<byte> noise = stackalloc byte[4];
        byte[] blocks = new byte[(Width / 8) * (Height / 8) * 3];
        random.NextBytes(blocks);
        for (int y = 0; y < Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < Width; x++)
            {
                random.NextBytes(noise);
                Rgba8 edges = new(Step(x > Width / 2), Step(y > Height / 2), Step(x + y > 250), 255);
                Rgba8 binary = new(Step((noise[0] & 1) == 1), Step((noise[1] & 1) == 1), Step((noise[2] & 1) == 1), 255);
                Rgba8 noisy = new(
                    Clamp((x * 255 / (Width - 1)) + (noise[0] % 41) - 20),
                    Clamp((y * 255 / (Height - 1)) + (noise[1] % 41) - 20),
                    Clamp((((x / 45) + (y / 45)) % 2 * 200) + (noise[2] % 41) - 20),
                    255);
                double r2 = ((x - 160.0) * (x - 160)) + ((y - 120.0) * (y - 120));
                byte ring = (byte)Math.Round(127.5 + (127.5 * Math.Cos(Math.PI * r2 / 320)));
                int block = ((((y / 8) * (Width / 8)) + (x / 8)) * 3);
                row[x] = name switch
                {
                    "edges" => edges,
                    "noise" => binary,
                    "noisy" => noisy,
                    "rings" => new Rgba8(ring, ring, ring, 255),
                    "lines" => x % 50 == 25 || y % 50 == 25 ? new Rgba8(255, 255, 255, 255) : new Rgba8(0, 0, 0, 255),
                    "blocks" => new Rgba8(blocks[block], blocks[block + 1], blocks[block + 2], 255),
                    "noisy-alpha" => noisy with { A = (byte)(x * 255 / (Width - 1)) },
                    _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such image."),
                };
            }
        }

        return raster;

        static byte Step(bool on) => on ? (byte)255 : (byte)0;

        static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
    }
}
