using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;

namespace Egami.Tests.Operations.Filters;

/// <summary>
/// Blur speed round 3: the exact blur of an opaque image on encoded values runs its kernel in 16-bit fixed point, and stays
/// within a level of the float kernel.
/// </summary>
public class FixedBlurTests
{
    private const int Width = 320;
    private const int Height = 240;

    [Theory]
    [InlineData(0.3f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(3.7f)]
    [InlineData(5f)]
    [InlineData(7.9f)]
    public void IsWithinALevelOfTheFloatKernel(float sigma)
    {
        foreach (string name in Names)
        {
            using Raster<Rgba8> source = Image(name);
            using Raster<Rgba8> expected = source.Derive(o => o.Add(Float(sigma)), Ct);
            using Raster<Rgba8> actual = source.Derive(o => o.Blur(sigma), Ct);
            int gap = PremultipliedDifference(expected, actual);
            Assert.True(gap <= 1, $"{name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(6f)]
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
            using Raster<TPixel> kernel = typed.Derive(o => o.Add(Float(sigma)), Ct);
            using Raster<TPixel> blurred = typed.Derive(o => o.Blur(sigma), Ct);
            using Raster<Rgba8> expected = kernel.As<Rgba8>();
            using Raster<Rgba8> actual = blurred.As<Rgba8>();
            int gap = PremultipliedDifference(expected, actual);
            Assert.True(gap <= 1, $"{typeof(TPixel).Name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 100)]
    [InlineData(100, 1)]
    [InlineData(3, 3)]
    [InlineData(17, 9)]
    [InlineData(67, 33)]
    public void SmallImagesAreWithinALevel(int width, int height)
    {
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Rgba8> source = duck.Derive(o => o.Crop(new Rect(120, 90, width, height)), Ct);
        foreach (float sigma in new[] { 0.5f, 2f, 7.9f })
        {
            using Raster<Rgba8> expected = source.Derive(o => o.Add(Float(sigma)), Ct);
            using Raster<Rgba8> actual = source.Derive(o => o.Blur(sigma), Ct);
            int gap = PremultipliedDifference(expected, actual);
            Assert.True(gap <= 1, $"σ {sigma}: {gap} levels");
        }
    }

    [Theory]
    [InlineData("noisy-alpha", false)]
    [InlineData("duck", true)]
    public void TransparencyAndLinearLightKeepTheFloatKernel(string name, bool linear)
    {
        ColorSpace space = linear ? ColorSpace.Linear : ColorSpace.Encoded;
        using Raster<Rgba8> source = Image(name);
        using Raster<Rgba8> expected = source.Derive(o => o.Add(ConvolutionOperation.Gaussian(3, linear, kernelOnly: true)), Ct);
        using Raster<Rgba8> actual = source.Derive(o => o.Blur(3, space), Ct);
        Same(expected, actual);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(5f)]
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

    private static readonly string[] Names = ["duck", "egret", "zone", "edges", "noise", "lines", "noisy"];

    private static ConvolutionOperation Float(float sigma) => ConvolutionOperation.Gaussian(sigma, linear: false, kernelOnly: true);

    private static Raster<Rgba8> Image(string name)
    {
        if (name is "duck" or "egret" or "zone")
        {
            return Load(name);
        }

        Raster<Rgba8> raster = Raster.Create<Rgba8>(Width, Height);
        Random random = new(7);
        Span<byte> noise = stackalloc byte[4];
        for (int y = 0; y < Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < Width; x++)
            {
                random.NextBytes(noise);
                Rgba8 edges = new(Step(x > Width / 2), Step(y > Height / 2), Step(x + y > 250), 255);
                Rgba8 noisy = new(
                    Clamp((x * 255 / (Width - 1)) + (noise[0] % 41) - 20),
                    Clamp((y * 255 / (Height - 1)) + (noise[1] % 41) - 20),
                    Clamp((((x / 45) + (y / 45)) % 2 * 200) + (noise[2] % 41) - 20),
                    255);
                row[x] = name switch
                {
                    "edges" => edges,
                    "noise" => new Rgba8(Step((noise[0] & 1) == 1), Step((noise[1] & 1) == 1), Step((noise[2] & 1) == 1), 255),
                    "noisy" => noisy,
                    "lines" => x % 50 == 25 || y % 50 == 25 ? new Rgba8(255, 255, 255, 255) : new Rgba8(0, 0, 0, 255),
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
