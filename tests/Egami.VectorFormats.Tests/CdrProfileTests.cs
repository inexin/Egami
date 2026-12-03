using Egami.Colors;
using Egami.Pixels;
using Egami.VectorFormats.Cdr;
using Egami.VectorFormats.Odg;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>A CMYK profile the file embeds converts its CMYK colours, whatever order the records come in.</summary>
public class CdrProfileTests
{
    private static readonly byte[] s_profile = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "images", "icc", "synthetic", "cmyk-lut16-v2.icc"));

    [Fact]
    public void SettingTheProfileDropsColoursConvertedBefore()
    {
        ColorProfile profile = ColorProfile.FromIcc(s_profile);
        CdrColor cyan = new(2, 0, 100);
        CdrColors colors = new(new OdgReport(), EgamiContext.Default);
        RgbaF32 fogra = colors.ToRgb(cyan);
        colors.CmykProfile = profile;
        RgbaF32 converted = colors.ToRgb(cyan);

        RgbaF32 expected = new CdrColors(new OdgReport(), EgamiContext.Default) { CmykProfile = profile }.ToRgb(cyan);
        Assert.Equal(expected, converted);
        Assert.NotEqual(fogra, converted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmbeddedProfileConvertsCmyk(bool zip)
    {
        CdrFiles w = new(zip ? 1400 : 1300);
        byte[][] resources = [w.Uniform(1, Cmyk(100, 0, 0, 0)), .. zip ? Array.Empty<byte[]>() : [Chunk("iccd", s_profile)]];
        byte[] riff = w.Document(10, 5, resources, [Page([Layer([Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1))])])]);
        byte[] file = zip ? ZipX4(riff, ("color/profiles/cmyk/synthetic.icc", s_profile)) : riff;

        using Raster<Rgba8> raster = CdrDrawTests.Draw(file);
        using Raster<Rgba8> fogra = CdrDrawTests.Draw(zip ? ZipX4(riff) : w.Document(10, 5, resources[..1], [Page([Layer([Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1))])])]));
        RgbaF32 expected = new CdrColors(new OdgReport(), EgamiContext.Default) { CmykProfile = ColorProfile.FromIcc(s_profile) }.ToRgb(new CdrColor(2, 0, 100));
        Rgba8 pixel = raster.GetPixel(50, 25);
        Assert.True(CdrDrawTests.Near(pixel, (int)(expected.R * 255), (int)(expected.G * 255), (int)(expected.B * 255), 3), $"{pixel}, expected {expected}");
        Assert.NotEqual(fogra.GetPixel(50, 25), pixel);
    }
}
