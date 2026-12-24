using Egami.Colors;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What the JPEG XL writer keeps of a raster's color tags, alpha and lossy mode.</summary>
public class JxlWriteColorTests
{
    [Theory]
    [InlineData(12, 13, true)]
    [InlineData(12, 13, false)]
    [InlineData(9, 14, true)]
    [InlineData(1, 4, true)]
    public void CodePointsAreKept(int primaries, int transfer, bool lossless)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16, new Rgb8(200, 50, 50));
        raster.Metadata.CodePoints = new ColorCodePoints((byte)primaries, (byte)transfer, 0, true);

        using Raster loaded = Raster.Load(Save(raster, lossless));

        AssertSameSpace(raster.Metadata.GetColorProfile(), loaded.Metadata.GetColorProfile());
        using Raster<Rgb8> back = loaded.As<Rgb8>();
        Assert.InRange(back.GetPixel(3, 3).R, 197, 203);
        Assert.InRange(back.GetPixel(3, 3).G, 47, 53);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinearPrimariesAreKept(bool lossless)
    {
        using Raster<RgbF32> raster = Raster.Create<RgbF32>(16, 16, new RgbF32(0.5f, 0.1f, 0.1f));
        raster.Metadata.ColorSpace = ColorSpaceHint.Linear;
        raster.Metadata.Primaries = ColorPrimaries.Rec2020;

        using Raster loaded = Raster.Load(Save(raster, lossless));

        AssertSameSpace(raster.Metadata.GetColorProfile(), loaded.Metadata.GetColorProfile());
        using Raster<RgbF32> back = loaded.As<RgbF32>();
        Assert.InRange(back.GetPixel(3, 3).R, 0.48f, 0.52f);
        Assert.InRange(back.GetPixel(3, 3).G, 0.09f, 0.11f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GammaAndCustomPrimariesAreKept(bool gray)
    {
        using Raster raster = gray ? Raster.Create<Gray8>(16, 16, new Gray8(100)) : Raster.Create<Rgb8>(16, 16, new Rgb8(100, 150, 60));
        raster.Metadata.ColorSpace = ColorSpaceHint.Gamma;
        raster.Metadata.Gamma = 1.8;
        raster.Metadata.Primaries = gray ? null : ColorPrimaries.AdobeRgb;

        using Raster loaded = Raster.Load(Save(raster, lossless: true));

        ColorProfile profile = loaded.Metadata.GetColorProfile();
        if (gray)
        {
            Assert.True(profile.IsEquivalentTo(ColorProfile.CreateGray(TransferFunction.Gamma(1.8), Chromaticity.D65)), profile.Name);
        }
        else
        {
            AssertSameSpace(raster.Metadata.GetColorProfile(), profile);
        }
    }

    [Theory]
    [InlineData(true, JxlLossyMode.Perceptual)]
    [InlineData(false, JxlLossyMode.Modular)]
    public void PremultipliedRastersLoadBackWithTheirColor(bool lossless, JxlLossyMode mode)
    {
        using Raster<PremulRgba8> raster = Raster.Create<PremulRgba8>(16, 16, new PremulRgba8(100, 50, 25, 128));
        using Raster<Rgba8> straight = raster.As<Rgba8>();

        using Raster loaded = Raster.Load(Save(raster, new JxlWriterOptions { Lossless = lossless, LossyMode = mode }));

        using Raster<Rgba8> back = loaded.As<Rgba8>();
        Rgba8 want = straight.GetPixel(3, 3), got = back.GetPixel(3, 3);
        int tolerance = lossless ? 0 : 6;
        Assert.InRange(got.R, want.R - tolerance, want.R + tolerance);
        Assert.InRange(got.G, want.G - tolerance, want.G + tolerance);
        Assert.InRange(got.A, want.A - tolerance, want.A + tolerance);
    }

    [Fact]
    public void LayersInTheRgbLossyModeLoadBack()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(64, 48, new Rgb8(200, 120, 40));
        using MemoryStream file = new();
        JxlImage.WriteLayers(file, 64, 48, [new JxlLayer(raster)], new JxlWriterOptions { Distance = 1, LossyMode = JxlLossyMode.Rgb });

        using Raster loaded = Raster.Load(file.ToArray());

        using Raster<Rgb8> back = loaded.As<Rgb8>();
        Assert.InRange(back.GetPixel(10, 10).R, 196, 204);
        Assert.InRange(back.GetPixel(10, 10).B, 36, 44);
    }

    [Fact]
    public void ALongThinImageSavesInTheModularLossyMode()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(20_000, 8, new Rgb8(30, 60, 90));

        using Raster loaded = Raster.Load(Save(raster, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular }));

        Assert.Equal((20_000, 8), (loaded.Width, loaded.Height));
    }

    private static void AssertSameSpace(ColorProfile want, ColorProfile got)
    {
        // Within what JPEG XL's millionths and the written ICC profile's fixed point keep.
        Assert.True(want.Primaries!.IsCloseTo(got.Primaries!, 1e-3), $"{want.Name} came back as {got.Name}");
        foreach (float v in (ReadOnlySpan<float>)[0.1f, 0.5f, 0.9f])
        {
            Assert.InRange(got.Transfer!.ToLinear(v), want.Transfer!.ToLinear(v) - 0.002f, want.Transfer.ToLinear(v) + 0.002f);
        }
    }

    private static byte[] Save(Raster raster, bool lossless) => Save(raster, new JxlWriterOptions { Lossless = lossless });

    private static byte[] Save(Raster raster, JxlWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, options);
        return stream.ToArray();
    }
}
