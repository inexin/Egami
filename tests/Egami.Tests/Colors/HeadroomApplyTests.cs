using Egami.Colors;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>
/// Conversions that follow a picture's ST 2094-50 curve. Expected values are worked out from Annex A of the standard: linear
/// light over HDR reference white in the curve's primaries, ToneMap, then a clip to the targeted headroom.
/// </summary>
public class HeadroomApplyTests
{
    private static readonly ColorProfile Linear2020 = ColorProfile.Create(ColorPrimaries.Rec2020, TransferFunction.Linear);

    // A grey ramp and nothing else, so no value is out of any gamut.
    private static readonly float[] Levels = [0f, 0.2f, 0.45f, 0.58f, 0.65f, 0.7f, 0.75f, 0.8f];

    private static Raster<RgbaF32> Greys(ColorCodePoints codes, HdrMetadata? hdr)
    {
        Raster<RgbaF32> raster = Raster.Create<RgbaF32>(Levels.Length, 1);
        for (int x = 0; x < Levels.Length; x++)
        {
            raster.Row(0)[x] = new RgbaF32(Levels[x], Levels[x], Levels[x], 0.5f);
        }

        raster.Metadata.CodePoints = codes;
        raster.Metadata.Hdr = hdr;
        return raster;
    }

    private static HdrMetadata With(HeadroomCurve curve, double white = 203) => new() { AdaptiveToneMap = new AdaptiveToneMap(curve, white) };

    private static void Near(double expected, float actual) => Assert.True(Math.Abs(expected - actual) <= 2e-3 * Math.Max(1, expected), $"{expected} expected, {actual} given");

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(1.8)]
    public void PqGoesAsTheCurveSays(double? target)
    {
        HeadroomCurve curve = HeadroomCurve.Standard(2.3);
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, With(curve, 100));
        using Raster<RgbaF32> mapped = pq.ConvertColor<RgbaF32>(Linear2020, new ColorTransformOptions { TargetHeadroom = target });

        for (int x = 0; x < Levels.Length; x++)
        {
            float light = (float)(TransferFunction.Pq.ToLinear(Levels[x]) * 203 / 100);
            float expected = curve.ToneMap(new RgbaF32(light, light, light, 1), target ?? 0).G;
            Near(Math.Min(expected, Math.Pow(2, target ?? 0)), mapped.Row(0)[x].G);
            Assert.Equal(0.5f, mapped.Row(0)[x].A);
        }

        Assert.Null(mapped.Metadata.Hdr);
    }

    [Fact]
    public void PipelineAndByteConversionsAgree()
    {
        HdrMetadata hdr = With(HeadroomCurve.Standard(3));
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, hdr);
        using Raster<Rgb8> direct = pq.ConvertColor<Rgb8>(ColorProfile.Srgb);
        using Raster<Rgb8> bytes = pq.As<Rgb8>();
        using Raster<Rgb8> converted = bytes.ConvertColor<Rgb8>(ColorProfile.Srgb);
        bytes.Apply(ops => ops.ConvertColor(ColorProfile.Srgb), TestContext.Current.CancellationToken);

        for (int x = 0; x < Levels.Length; x++)
        {
            Assert.Equal(converted.Row(0)[x], bytes.Row(0)[x]);
            Assert.True(Math.Abs(direct.Row(0)[x].G - bytes.Row(0)[x].G) <= 2);
        }

        Assert.Null(bytes.Metadata.Hdr);
    }

    [Theory]
    [InlineData(false, ToneMapping.Bt2390)]
    [InlineData(true, ToneMapping.Clip)]
    public void TurnedOffItIsAsWithoutACurve(bool follow, ToneMapping method)
    {
        ColorTransformOptions options = new() { FollowHeadroomCurve = follow, ToneMapping = method };
        using Raster<RgbaF32> curved = Greys(ColorCodePoints.Rec2100Pq, With(HeadroomCurve.Standard(2)));
        using Raster<RgbaF32> plain = Greys(ColorCodePoints.Rec2100Pq, null);
        using Raster<Rgb16> a = curved.ConvertColor<Rgb16>(ColorProfile.Srgb, options);
        using Raster<Rgb16> b = plain.ConvertColor<Rgb16>(ColorProfile.Srgb, options);

        Assert.Equal(b.Row(0).ToArray(), a.Row(0).ToArray());
    }

    [Fact]
    public void AnHdrTargetKeepsThePictureAndItsCurveUnlessAHeadroomIsGiven()
    {
        HeadroomCurve curve = HeadroomCurve.Standard(2);
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, With(curve));
        using Raster<RgbaF32> same = pq.ConvertColor<RgbaF32>(ColorProfile.Rec2100Pq);
        using Raster<RgbaF32> adapted = pq.ConvertColor<RgbaF32>(ColorProfile.Rec2100Pq, new ColorTransformOptions { TargetHeadroom = 1 });

        Assert.Equal(pq.Row(0).ToArray(), same.Row(0).ToArray());
        Assert.Same(curve, same.Metadata.Hdr!.AdaptiveToneMap!.Curve);
        Assert.Null(adapted.Metadata.Hdr?.AdaptiveToneMap);
        for (int x = 0; x < Levels.Length; x++)
        {
            float light = (float)TransferFunction.Pq.ToLinear(Levels[x]);
            double expected = Math.Min(curve.ToneMap(new RgbaF32(light, light, light, 1), 1).G, 2);
            Near(expected, (float)TransferFunction.Pq.ToLinear(adapted.Row(0)[x].G));
        }
    }

    [Fact]
    public void ToneMapFollowsTheCurveAfterAConversionToLinearLight()
    {
        HeadroomCurve curve = HeadroomCurve.Standard(2.3);
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, With(curve, 100));
        using Raster<RgbaF32> light = pq.ConvertColor<RgbaF32>(Linear2020, new ColorTransformOptions { ToneMapping = ToneMapping.Clip });
        float brightest = light.Row(0)[^1].G;
        Near(TransferFunction.Pq.ToLinear(0.8f) * 2.03, brightest);
        Assert.Same(curve, light.Metadata.Hdr!.AdaptiveToneMap!.Curve);

        using Raster<RgbaF32> chained = Greys(ColorCodePoints.Rec2100Pq, With(curve, 100));
        chained.Apply(ops => ops.ConvertColor(Linear2020, new ColorTransformOptions { ToneMapping = ToneMapping.Clip }).ToneMap(), TestContext.Current.CancellationToken);
        light.Apply(ops => ops.ToneMap(), TestContext.Current.CancellationToken);

        for (int x = 0; x < Levels.Length; x++)
        {
            float value = (float)(TransferFunction.Pq.ToLinear(Levels[x]) * 2.03);
            double expected = Math.Min(curve.ToneMap(new RgbaF32(value, value, value, 1), 0).G, 1);
            Near(expected, light.Row(0)[x].G);
            Near(expected, chained.Row(0)[x].G);
        }

        Assert.Null(light.Metadata.Hdr);
    }

    [Fact]
    public void AnSdrPictureStaysAsItIsUntilMoreHeadroomIsAskedFor()
    {
        HeadroomCurve curve = new(0, [new HeadroomAlternate(1, new GainCurve([new GainCurvePoint(0, 1, 0), new GainCurvePoint(1, 1, 0)]))], ColorPrimaries.Rec709);
        using Raster<Rgb8> photo = Raster.Create<Rgb8>(4, 1, new Rgb8(188, 188, 188));
        photo.Metadata.Hdr = With(curve);

        using Raster<Rgb8> same = photo.ConvertColor<Rgb8>(ColorProfile.Srgb);
        using Raster<RgbaF32> brighter = photo.ConvertColor<RgbaF32>(ColorProfile.LinearSrgb, new ColorTransformOptions { TargetHeadroom = 1 });

        Assert.Equal(photo.Row(0).ToArray(), same.Row(0).ToArray());
        Assert.Same(curve, same.Metadata.Hdr!.AdaptiveToneMap!.Curve);
        Near(2 * TransferFunction.Srgb.ToLinear(188 / 255.0), brighter.Row(0)[0].G);
        Assert.Null(brighter.Metadata.Hdr);
    }

    [Fact]
    public void WithoutAHeadroomOnlyLightAboveWhiteIsBroughtDown()
    {
        HeadroomCurve curve = HeadroomCurve.Standard(2);
        using Raster<Rgb8> photo = Raster.Create<Rgb8>(1, 1, new Rgb8(200, 100, 50));
        photo.Metadata.Hdr = With(curve);
        using Raster<Rgb8> p3 = photo.ConvertColor<Rgb8>(ColorProfile.DisplayP3);
        Assert.Same(curve, p3.Metadata.Hdr!.AdaptiveToneMap!.Curve);

        using Raster<RgbaF32> light = Raster.Create<RgbaF32>(1, 1, new RgbaF32(3, 3, 3, 1));
        light.Metadata.CodePoints = Linear2020.ToCodePoints();
        light.Metadata.Hdr = With(curve);
        using Raster<RgbaF32> sdr = light.ConvertColor<RgbaF32>(ColorProfile.Srgb);

        double expected = Math.Min(curve.ToneMap(new RgbaF32(3, 3, 3, 1), 0).G, 1);
        Near(TransferFunction.Srgb.FromLinear(expected), sdr.Row(0)[0].G);
        Assert.Null(sdr.Metadata.Hdr);
    }

    [Fact]
    public void HlgTakesTheSystemGammaOnLuminance()
    {
        // No alternate: the baseline is only clipped, so the light before the clip is the reference OOTF's.
        HeadroomCurve curve = new(3, []);
        using Raster<RgbaF32> hlg = Raster.Create<RgbaF32>(1, 1, new RgbaF32(0.75f, 0.5f, 0.25f, 1));
        hlg.Metadata.CodePoints = ColorCodePoints.Rec2100Hlg;
        hlg.Metadata.Hdr = With(curve);
        using Raster<RgbaF32> light = hlg.ConvertColor<RgbaF32>(Linear2020, new ColorTransformOptions { TargetHeadroom = 3 });

        // BT.2100 Table 5: scene light by the inverse OETF, then 1000 × Ys^0.2 × E.
        double r = (Math.Exp((0.75 - 0.55991073) / 0.17883277) + 0.28466892) / 12, g = 0.25 / 3, b = 0.0625 / 3;
        double gain = 1000 * Math.Pow((0.2627 * r) + (0.678 * g) + (0.0593 * b), 0.2) / 203;
        Near(r * gain, light.Row(0)[0].R);
        Near(g * gain, light.Row(0)[0].G);
        Near(b * gain, light.Row(0)[0].B);
    }

    [Fact]
    public void WithoutACurveAHeadroomIsToneMappedTo()
    {
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, new HdrMetadata { MaxContentLightLevel = 1600 });
        using Raster<RgbaF32> light = pq.ConvertColor<RgbaF32>(Linear2020, new ColorTransformOptions { TargetHeadroom = 1 });

        for (int x = 0; x < Levels.Length; x++)
        {
            double value = TransferFunction.Pq.ToLinear(Levels[x]);
            double expected = ToneCurves.Map(ToneMapping.Bt2390, value, 1600.0 / 203, 2);
            Near(expected, light.Row(0)[x].G);
            Assert.True(light.Row(0)[x].G <= 2.001f);
        }
    }

    [Theory]
    [InlineData(ToneMapping.Bt2390)]
    [InlineData(ToneMapping.Clip)]
    public void WithoutACurveTheMetadatasReferenceWhitesChangeNothing(ToneMapping method)
    {
        HdrMetadata hdr = new() { ReferenceWhiteLevel = 100, AdaptiveToneMap = new AdaptiveToneMap(null, 100) };
        using Raster<RgbaF32> tagged = Greys(ColorCodePoints.Rec2100Pq, hdr);
        using Raster<RgbaF32> plain = Greys(ColorCodePoints.Rec2100Pq, new HdrMetadata());
        ColorTransformOptions options = new() { ToneMapping = method };
        using Raster<RgbaF32> actual = tagged.ConvertColor<RgbaF32>(Linear2020, options);
        using Raster<RgbaF32> expected = plain.ConvertColor<RgbaF32>(Linear2020, options);

        for (int x = 0; x < Levels.Length; x++)
        {
            Assert.Equal(expected.Row(0)[x], actual.Row(0)[x]);
        }
    }

    [Fact]
    public void YuvToneMappingFollowsTheCurveAsRgbConversionDoes()
    {
        HdrMetadata hdr = With(HeadroomCurve.Standard(2.5));
        using Raster<RgbaF32> pq = Greys(ColorCodePoints.Rec2100Pq, hdr);
        using Raster<Rgb8> expected = pq.ConvertColor<Rgb8>(ColorProfile.Srgb);
        using YuvRaster<ushort> planes = YuvRaster.FromRaster(pq, ChromaFormat.Yuv444, 10, YuvColor.Bt2020Limited);
        using YuvRaster<byte> mapped = planes.ToneMap(ColorCodePoints.Rec2100Pq, hdr);
        using Raster<Rgb8> actual = mapped.ToRaster<Rgb8>();

        for (int x = 0; x < Levels.Length; x++)
        {
            Assert.True(Math.Abs(expected.Row(0)[x].G - actual.Row(0)[x].G) <= 2, $"{expected.Row(0)[x]} expected, {actual.Row(0)[x]} given");
        }

        Assert.Null(mapped.Metadata.Hdr);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(17.0)]
    [InlineData(double.NaN)]
    public void AHeadroomOutOfRangeIsRefused(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorTransformOptions { TargetHeadroom = value });
    }
}
