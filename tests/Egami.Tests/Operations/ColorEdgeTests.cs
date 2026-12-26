using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

public class ColorEdgeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void OpacityLeavesNoAlphaBehindOnTypesWithoutAlpha()
    {
        using Raster<Rgb8> rgb = Raster.Create(4, 4, new Rgb8(10, 20, 30));
        rgb.Apply(o => o.Opacity(0.5f).AlphaToGray(), Ct);
        Assert.Equal(new Rgb8(255, 255, 255), rgb.GetPixel(1, 1));

        using Raster<Gray8> gray = Raster.Create(4, 4, new Gray8(10));
        gray.Apply(o => o.Opacity(0.5f).AlphaToGray(), Ct);
        Assert.Equal((byte)255, gray.GetPixel(1, 1).L);

        using Raster<Rgb16> wide = Raster.Create(4, 4, new Rgb16(10, 20, 30));
        wide.Apply(o => o.Opacity(0.5f).Gamma(2f).AlphaToGray(), Ct);
        Assert.Equal(new Rgb16(65535, 65535, 65535), wide.GetPixel(1, 1));

        using Raster<Rgba8> rgba = Raster.Create(4, 4, new Rgba8(10, 20, 30, 255));
        rgba.Apply(o => o.Opacity(0.5f).AlphaToGray(), Ct);
        Assert.InRange(rgba.GetPixel(1, 1).R, (byte)127, (byte)128);
    }

    [Fact]
    public void ConvertColorDerivesAnAlphaMaskAsItIs()
    {
        using Raster<Alpha8> mask = Raster.Create(32, 32, new Alpha8(200));
        using Raster<Alpha8> derived = mask.Derive(o => o.ConvertColor(ColorProfile.DisplayP3), Ct);
        for (int y = 0; y < derived.Height; y++)
        {
            foreach (Alpha8 p in derived.Row(y))
            {
                Assert.Equal((byte)200, p.A);
            }
        }
    }

    [Fact]
    public void GrayPixelsConvertedToAnRgbTargetRecordAGrayProfile()
    {
        using Raster<Gray8> inPlace = Raster.Create(4, 4, new Gray8(100));
        inPlace.Apply(o => o.ConvertColor(ColorProfile.DisplayP3), Ct);
        AssertGray(inPlace.Metadata.IccProfile);

        using Raster<Gray8> source = Raster.Create(4, 4, new Gray8(100));
        using Raster<Gray8> converted = source.ConvertColor<Gray8>(ColorProfile.DisplayP3);
        AssertGray(converted.Metadata.IccProfile);

        using MemoryStream png = new();
        source.Save(png, Egami.Formats.Png.PngFormat.Info);
        png.Position = 0;
        using Raster<Gray8> loaded = Raster.Load<Gray8>(png, options: new Egami.Formats.ReaderOptions { ConvertColorTo = ColorProfile.DisplayP3 });
        AssertGray(loaded.Metadata.IccProfile);

        static void AssertGray(ReadOnlyMemory<byte> icc)
        {
            Assert.False(icc.IsEmpty);
            Assert.Equal(ColorModel.Gray, ColorProfile.FromIcc(icc.Span).Model);
        }
    }

    [Theory]
    [InlineData(ToneMapping.Bt2390)]
    [InlineData(ToneMapping.Reinhard)]
    [InlineData(ToneMapping.Clip)]
    public void ToneMapShowsAnInfiniteHighlightAtThePeak(ToneMapping method)
    {
        using Raster<RgbaF32> raster = Raster.Create(2, 1, new RgbaF32(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 1));
        raster.Row(0)[1] = new RgbaF32(float.PositiveInfinity, 0.5f, float.NegativeInfinity, 1);
        raster.Apply(o => o.ToneMap(method), Ct);
        RgbaF32 white = raster.GetPixel(0, 0), red = raster.GetPixel(1, 0);
        Assert.InRange(white.R, 0.99f, 1.001f);
        Assert.InRange(white.G, 0.99f, 1.001f);
        Assert.InRange(red.R, 0.99f, 1.001f);
        Assert.InRange(red.G, 0f, 0.001f);
        Assert.False(float.IsNaN(red.B));
    }
}
