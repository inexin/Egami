using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;

namespace Egami.Tests.Operations.Filters;

/// <summary>
/// Blur speed round 3: from the σ of <see cref="ByteBlur.ReducedFactor"/> up, the fast blur runs on a scaled-down image, and
/// stays within a level of the same boxes at full size.
/// </summary>
public class ReducedBlurTests
{
    private const int Width = 320;
    private const int Height = 240;

    [Theory]
    [InlineData(8f, false)]
    [InlineData(9.3f, false)]
    [InlineData(12f, false)]
    [InlineData(15.9f, false)]
    [InlineData(16f, false)]
    [InlineData(20f, false)]
    [InlineData(31.9f, false)]
    [InlineData(32f, false)]
    [InlineData(60f, false)]
    [InlineData(300f, false)]
    [InlineData(24f, true)]
    [InlineData(33f, true)]
    [InlineData(47.9f, true)]
    [InlineData(48f, true)]
    [InlineData(71.9f, true)]
    [InlineData(72f, true)]
    [InlineData(100f, true)]
    public void IsWithinALevelOfTheFullSizeBoxes(float sigma, bool linear)
    {
        Assert.True(ByteBlur.ReducedFactor(sigma, linear) > 1);
        foreach (string name in Names)
        {
            using Raster<Rgba8> source = Image(name);
            int gap = Gap(source, sigma, sigma, linear);
            Assert.True(gap <= 1, $"{name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(9f, 40f)]
    [InlineData(40f, 3f)]
    public void EachAxisHasItsOwnFactor(float sigmaX, float sigmaY)
    {
        foreach (string name in new[] { "duck", "edges", "noise-alpha" })
        {
            using Raster<Rgba8> source = Image(name);
            int gap = Gap(source, sigmaX, sigmaY, linear: false);
            Assert.True(gap <= 1, $"{name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(8f, false)]
    [InlineData(20f, false)]
    [InlineData(40f, false)]
    [InlineData(30f, true)]
    [InlineData(60f, true)]
    public void EveryByteTypeIsWithinALevel(float sigma, bool linear)
    {
        using Raster<Rgba8> source = Image("noisy-alpha");
        Check<Bgra8>(source, sigma, linear);
        Check<Argb8>(source, sigma, linear);
        Check<Rgb8>(source, sigma, linear);
        Check<Gray8>(source, sigma, linear);
        Check<GrayAlpha8>(source, sigma, linear);
        Check<Alpha8>(source, sigma, linear);

        static void Check<TPixel>(Raster<Rgba8> source, float sigma, bool linear)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            using Raster<TPixel> typed = source.As<TPixel>();
            using Raster<TPixel> full = typed.Derive(o => o.Add(Full(sigma, sigma, linear)), Ct);
            using Raster<TPixel> reduced = typed.Derive(o => o.Blur(sigma, Space(linear), BlurMethod.Fast), Ct);
            using Raster<Rgba8> expected = full.As<Rgba8>();
            using Raster<Rgba8> actual = reduced.As<Rgba8>();
            int gap = PremultipliedDifference(expected, actual);
            Assert.True(gap <= 1, $"{typeof(TPixel).Name}: {gap} levels");
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 200)]
    [InlineData(200, 3)]
    [InlineData(17, 9)]
    [InlineData(64, 33)]
    public void SmallImagesAreWithinALevel(int width, int height)
    {
        foreach (float sigma in new[] { 8f, 16f, 32f, 1000f })
        {
            using Raster<Rgba8> duck = Load("duck");
            using Raster<Rgba8> source = duck.Derive(o => o.Crop(new Rect(120, 90, width, height)), Ct);
            int gap = Gap(source, sigma, sigma, linear: false);
            Assert.True(gap <= 1, $"σ {sigma}: {gap} levels");
        }
    }

    [Theory]
    [InlineData("duck", false)]
    [InlineData("noise-alpha", false)]
    [InlineData("rings", true)]
    public void SameOnOneThreadAndAll(string name, bool linear)
    {
        foreach (float sigma in new[] { 9f, 27f, 80f })
        {
            using Raster<Rgba8> source = Image(name);
            using Raster<Rgba8> all = source.Derive(o => o.Blur(sigma, Space(linear), BlurMethod.Fast), Ct);
            using Raster<Rgba8> one = Raster.Create<Rgba8>(source.Width, source.Height, EgamiContext.Default with { MaxParallelism = 1 });
            for (int y = 0; y < source.Height; y++)
            {
                source.Row(y).CopyTo(one.Row(y));
            }

            one.Apply(o => o.Blur(sigma, Space(linear), BlurMethod.Fast), Ct);
            Same(all, one);
        }
    }

    [Theory]
    [InlineData(10f, 10f)]
    [InlineData(32f, 16f)]
    public void TheDropShadowIsWithinALevelOfTheFullSizeBoxes(float sigmaX, float sigmaY)
    {
        // The shadow's alpha plane: transparent past the shape, blurred as an alpha-only image of it padded well past the blur.
        using Raster<Rgba8> source = Image("noise-alpha");
        int padX = (int)(4 * sigmaX), padY = (int)(4 * sigmaY);
        using Raster<Alpha8> alpha = Raster.Create<Alpha8>(source.Width + (2 * padX), source.Height + (2 * padY));
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                alpha.Row(y + padY)[x + padX] = new Alpha8(source.Row(y)[x].A);
            }
        }

        using Raster<Alpha8> full = alpha.Derive(o => o.Add(Full(sigmaX, sigmaY, linear: false)), Ct);
        using Raster<Rgba8> shadow = source.Derive(o => o.DropShadow(0, 0, sigmaX, new Rgba8(0, 0, 0, 255), new DropShadowOptions { SigmaY = sigmaY, ShadowOnly = true, Expand = false }), Ct);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                int expected = full.Row(y + padY)[x + padX].A, actual = shadow.Row(y)[x].A;
                Assert.True(Math.Abs(expected - actual) <= 1, $"({x}, {y}): {expected} and {actual}");
            }
        }
    }

    [Theory]
    [InlineData("duck", 10f, true)]
    [InlineData("noisy-alpha", 20f, false)]
    [InlineData("shapes", 40f, false)]
    public void TheDropShadowOfBytesIsWithinALevelOfTheFloatPath(string name, float sigma, bool shadowOnly)
    {
        // Four bytes a pixel scale the moved alpha down as it is made and up as it is composed; floats go through a plane.
        using Raster<Rgba8> source = Image(name);
        int gap = FloatGap(source, o => o.DropShadow(7.5f, -3.25f, sigma, new Rgba8(40, 90, 200, 210), new DropShadowOptions { ShadowOnly = shadowOnly }));
        Assert.True(gap <= 1, $"{gap} levels");
    }

    [Theory]
    [InlineData(5f, false, 1)]
    [InlineData(8f, false, 2)]
    [InlineData(16f, false, 4)]
    [InlineData(32f, false, 8)]
    [InlineData(23.9f, true, 1)]
    [InlineData(24f, true, 2)]
    [InlineData(48f, true, 4)]
    [InlineData(72f, true, 8)]
    public void TheFactorGrowsWithSigma(float sigma, bool linear, int factor)
    {
        Assert.Equal(factor, ByteBlur.ReducedFactor(sigma, linear));
    }

    [Theory]
    [InlineData(9f)]
    [InlineData(20f)]
    [InlineData(100f)]
    public void TheReachCoversTheReducedSize(float sigma)
    {
        // A dot just past the reported reach leaves a pixel as it is.
        OperationReach reach = RasterOps.Reach(o => o.Blur(sigma, ColorSpace.Encoded, BlurMethod.Fast))!.Value;
        for (int phase = 0; phase < 8; phase++)
        {
            int center = 1000 + phase;
            using Raster<Rgba8> source = Raster.Create<Rgba8>(2400, 1);
            source.Row(0).Fill(new Rgba8(0, 0, 0, 255));
            source.Row(0)[center + reach.X + 1] = new Rgba8(255, 255, 255, 255);
            source.Row(0)[center - reach.X - 1] = new Rgba8(255, 255, 255, 255);
            source.Apply(o => o.Blur(sigma, ColorSpace.Encoded, BlurMethod.Fast), Ct);
            Assert.Equal(0, source.Row(0)[center].R);
        }
    }

    private static readonly string[] Names =
        ["duck", "egret", "shapes", "zone", "edges", "noise", "rings", "lines", "blocks", "noisy", "edges-alpha", "noise-alpha", "noisy-alpha", "veil"];

    private static ColorSpace Space(bool linear) => linear ? ColorSpace.Linear : ColorSpace.Encoded;

    /// <summary>The same three boxes at full size, as the fast blur ran before it scaled images down.</summary>
    private static FastBlurOperation Full(float sigmaX, float sigmaY, bool linear) =>
        new(BoxCascade.For(sigmaX), BoxCascade.For(sigmaY), linear, FastBlur.Strip);

    private static int Gap(Raster<Rgba8> source, float sigmaX, float sigmaY, bool linear)
    {
        using Raster<Rgba8> full = source.Derive(o => o.Add(Full(sigmaX, sigmaY, linear)), Ct);
        using Raster<Rgba8> reduced = source.Derive(o => o.Add(new FastBlurOperation(sigmaX, sigmaY, linear)), Ct);
        return PremultipliedDifference(full, reduced);
    }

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
                    "veil" => edges with { A = (byte)(x / 40 % 2 == 0 ? 64 : y / 60 % 2 == 0 ? 200 : 8) },
                    "edges-alpha" => edges with { A = (byte)(y > 100 ? 255 : x > 150 ? 128 : 0) },
                    "noise-alpha" => binary with { A = Step((noise[3] & 1) == 1) },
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
