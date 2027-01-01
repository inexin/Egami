using Egami.Colors;
using Egami.Formats.Png;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>A gray raster in an RGB encoding that only a profile names keeps a gray profile, and an RGB one for RGB pixels.</summary>
public class GrayProfileFormTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Profiles() => ["AdobeRgb", "DisplayP3"];

    private static ColorProfile Profile(string name) => name == "AdobeRgb" ? ColorProfile.AdobeRgb : ColorProfile.DisplayP3;

    private static ColorModel ModelOfProfile(Raster raster) => ColorProfile.FromIcc(raster.Metadata.IccProfile.Span).Model;

    private static Raster<Gray8> Gray(string profile)
    {
        Raster<Gray8> gray = Raster.Create(8, 8, new Gray8(100));
        gray.Apply(ops => ops.ConvertColor(Profile(profile)), Ct);
        return gray;
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void RgbPixelsMadeFromGrayOnesTakeAnRgbProfile(string profile)
    {
        using Raster<Gray8> gray = Gray(profile);
        using Raster<Rgb8> rgb = gray.As<Rgb8>();
        Assert.Equal(ColorModel.Rgb, ModelOfProfile(rgb));
        Assert.Equal(ColorModel.Gray, ModelOfProfile(gray));

        // Written as gray again, it takes the gray profile.
        using var reduced = new MemoryStream();
        rgb.Save(reduced, "png", new PngWriterOptions { ColorType = PngColorType.Gray });
        using Raster loadedGray = Raster.Load(reduced.ToArray());
        Assert.Equal(ColorModel.Gray, ModelOfProfile(loadedGray));

        // And back.
        using Raster<Gray8> again = rgb.As<Gray8>();
        Assert.Equal(gray.Metadata.IccProfile.ToArray(), again.Metadata.IccProfile.ToArray());

        foreach (string format in (string[])["png", "jpeg", "tiff"])
        {
            using var file = new MemoryStream();
            rgb.Save(file, format);
            using Raster loaded = Raster.Load(file.ToArray());
            Assert.True(ColorModel.Rgb == ModelOfProfile(loaded), format);
        }
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void AGrayRasterSavedAsRgbTakesAnRgbProfile(string profile)
    {
        using Raster<Gray8> gray = Gray(profile);
        foreach (string format in (string[])["webp", "gif"])
        {
            using var file = new MemoryStream();
            gray.Save(file, format);
            using Raster loaded = Raster.Load(file.ToArray());
            Assert.True(ColorModel.Rgb == ModelOfProfile(loaded), format);
        }

        using var png = new MemoryStream();
        gray.Save(png, "png");
        using Raster still = Raster.Load(png.ToArray());
        Assert.Equal(ColorModel.Gray, ModelOfProfile(still));
    }

    [Fact]
    public void AProfileSetAfterwardsIsKept()
    {
        using Raster<Gray8> gray = Gray("AdobeRgb");
        gray.Metadata.IccProfile = ColorProfile.ProPhotoRgb.ToIcc();
        using Raster<Rgb8> rgb = gray.As<Rgb8>();
        Assert.Equal(gray.Metadata.IccProfile.ToArray(), rgb.Metadata.IccProfile.ToArray());
    }
}
