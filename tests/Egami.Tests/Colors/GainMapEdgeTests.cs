using Egami.Colors;
using Egami.Formats.Avif;
using Egami.Pixels;
using Egami.Tests.Formats.Avif;

namespace Egami.Tests.Colors;

/// <summary>Gain maps: alpha, the alternate color space, HDR bases that are PQ, and values that have no ratio.</summary>
public class GainMapEdgeTests
{
    private static GainMapInfo Info(GainMapValues max, ColorProfile? alternate = null) => new()
    {
        GainMapMin = new(0),
        GainMapMax = max,
        OffsetSdr = new(0),
        OffsetHdr = new(0),
        HdrCapacityMax = 2,
        UseBaseColorSpace = alternate is null,
        AlternateProfile = alternate,
    };

    private static GainMap Full(GainMapInfo info)
    {
        using Raster<Rgb8> map = Raster.Create<Rgb8>(2, 2);
        for (int y = 0; y < 2; y++)
        {
            map.Row(y).Fill(new Rgb8(255, 255, 255));
        }

        return new GainMap(info, map);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnOffsetThatIsNoOffsetIsRefused(double offset) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new GainMapOptions { Offset = offset });

    [Fact]
    public void AZeroOffsetIsKept() => Assert.Equal(0, new GainMapOptions { Offset = 0 }.Offset);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AlphaOfTheBaseIsKept(bool floats)
    {
        Raster source = Raster.Create<Rgba8>(2, 2);
        for (int y = 0; y < 2; y++)
        {
            ((Raster<Rgba8>)source).Row(y)[0] = new Rgba8(100, 100, 100, 51);
            ((Raster<Rgba8>)source).Row(y)[1] = new Rgba8(100, 100, 100, 255);
        }

        using Raster baseImage = floats ? source.As<RgbaF32>() : source;
        using Raster<RgbaF16> hdr = Full(Info(new(1))).Apply(baseImage);
        Assert.Equal(0.2, (float)hdr.Row(1)[0].A, 1e-3);
        Assert.Equal(1, (float)hdr.Row(1)[1].A);
        if (floats)
        {
            source.Dispose();
        }
    }

    [Fact]
    public void MapForTheAlternateColorSpaceAppliesThere()
    {
        using Raster<Rgb8> red = Raster.Create<Rgb8>(2, 2);
        for (int y = 0; y < 2; y++)
        {
            red.Row(y).Fill(new Rgb8(255, 0, 0));
        }

        // Only green is boosted, by 4: in Rec. 2020, where sRGB red holds some green.
        ColorProfile rec2020 = ColorProfile.Create(ColorPrimaries.Rec2020, TransferFunction.Linear);
        using Raster<RgbaF16> hdr = Full(Info(new(0, 2, 0), rec2020)).Apply(red);
        using Raster<RgbF32> one = Raster.Create<RgbF32>(1, 1);
        one.Row(0)[0] = new RgbF32(1, 0, 0);
        one.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        using Raster<RgbF32> wide = one.ConvertColor<RgbF32>(rec2020);
        using Raster<RgbF32> boosted = Raster.Create<RgbF32>(1, 1);
        RgbF32 w = wide.Row(0)[0];
        boosted.Row(0)[0] = new RgbF32(w.R, w.G * 4, w.B);
        boosted.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        boosted.Metadata.Primaries = ColorPrimaries.Rec2020;
        using Raster<RgbF32> back = boosted.ConvertColor<RgbF32>(ColorProfile.LinearSrgb);

        RgbaF16 p = hdr.Row(0)[0];
        RgbF32 e = back.Row(0)[0];
        Assert.Equal(e.R, (float)p.R, 2e-2);
        Assert.Equal(e.G, (float)p.G, 2e-2);
        Assert.Equal(e.B, (float)p.B, 2e-2);
        Assert.True((float)p.G > 0.1f, p.ToString());
    }

    [Fact]
    public void SdrBaseOfAPqPictureIsItsToneMappedConversion()
    {
        using Raster<RgbaF32> pq = Raster.Create<RgbaF32>(8, 1);
        for (int x = 0; x < 8; x++)
        {
            float v = x / 7f;
            pq.Row(0)[x] = new RgbaF32(v, v, v, 1);
        }

        pq.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        pq.Metadata.Hdr = new HdrMetadata { MaxContentLightLevel = 4000 };
        (Raster<Rgb8> rendition, GainMap _) = GainMap.Encode(pq, null, GainMapOptions.Default);
        using (rendition)
        {
            using Raster<RgbaF32> converted = pq.ConvertColor<RgbaF32>(ColorProfile.DisplayP3);
            using Raster<Rgb8> expected = converted.As<Rgb8>();
            for (int x = 0; x < 8; x++)
            {
                Assert.Equal(expected.Row(0)[x], rendition.Row(0)[x]);
            }
        }
    }

    [Theory]
    [InlineData(float.NaN, 1.0 / 64)]
    [InlineData(0f, 0.0)]
    public void SamplesWithNoRatioDoNotSpoilTheMap(float sample, double offset)
    {
        using Raster<RgbF32> hdr = Raster.Create<RgbF32>(4, 4);
        using Raster<RgbF32> sdr = Raster.Create<RgbF32>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            hdr.Row(y).Fill(new RgbF32(2, 2, 2));
            sdr.Row(y).Fill(new RgbF32(0.5f, 0.5f, 0.5f));
        }

        hdr.Row(1)[1] = new RgbF32(sample, sample, sample);
        sdr.Row(1)[1] = new RgbF32(0, 0, 0);
        hdr.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        sdr.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        GainMap map = GainMap.Create(hdr, sdr, new GainMapOptions { Offset = offset });
        Assert.True(double.IsFinite(map.Info.GainMapMin.Red));
        Assert.True(double.IsFinite(map.Info.GainMapMax.Red));
        Assert.True(double.IsFinite(map.Info.HdrCapacityMax));
        Assert.True(map.Pixels.Max() > 0);
    }

    [Fact]
    public void AvifGivesTheAlternateColorOfAMapThatAppliesThere()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(16, 16);
        source.Metadata.GainMap = Full(Info(new(1), ColorProfile.Create(ColorPrimaries.Rec2020, TransferFunction.Linear)));
        byte[] file = AvifWriterTests.Save(source, new AvifWriterOptions());

        // The writer describes the alternate with the base's primaries (BT.709) and PQ: say BT.2020.
        int at = file.AsSpan().IndexOf((ReadOnlySpan<byte>)[(byte)'n', (byte)'c', (byte)'l', (byte)'x', 0, 1, 0, 16]);
        Assert.True(at > 0);
        file[at + 5] = 9;

        using Raster loaded = Raster.Load(file);
        GainMapInfo info = loaded.Metadata.GainMap!.Info;
        Assert.False(info.UseBaseColorSpace);
        Assert.True(info.AlternateProfile!.Primaries!.IsCloseTo(ColorPrimaries.Rec2020));
    }
}
