using System.Buffers.Binary;

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>Color spaces and conversions at their edges: imaginary primaries, source-only profiles, HDR limits and shadows.</summary>
public class ColorEdgeTests
{
    private static readonly ColorPrimaries Ap0 = new(new(0.7347, 0.2653), new(0, 1), new(0.0001, -0.077), new(0.32168, 0.33767));

    [Theory]
    [InlineData(0.7347, 0.2653, 0.0, 1.0, 0.0001, -0.077, 0.32168, 0.33767)]    // ACES AP0
    [InlineData(0.6840, 0.3130, 0.2210, 0.8480, 0.0861, -0.1020, 0.3127, 0.3290)] // ARRI Wide Gamut 3
    [InlineData(0.730, 0.280, 0.140, 0.855, 0.100, -0.050, 0.3127, 0.3290)]     // S-Gamut3
    public void ImaginaryPrimariesFormAColorSpace(double rx, double ry, double gx, double gy, double bx, double by, double wx, double wy)
    {
        ColorPrimaries primaries = new(new(rx, ry), new(gx, gy), new(bx, by), new(wx, wy));
        Assert.True(primaries.IsValid);

        // Written to an ICC profile and read back, the primaries are the same.
        ColorProfile read = ColorProfile.FromIcc(ColorProfile.Create(primaries, TransferFunction.Linear).ToIcc());
        Assert.NotNull(read.Primaries);
        Assert.True(read.Primaries.IsCloseTo(primaries, 2e-3), read.Primaries.ToString());
    }

    [Fact]
    public void Aces2065ToSrgbKeepsWhite()
    {
        ColorProfile aces = ColorProfile.Create(Ap0, TransferFunction.Linear);
        using Raster<RgbF32> white = Raster.Create<RgbF32>(1, 1);
        white.Row(0)[0] = new RgbF32(1, 1, 1);
        white.Metadata.Primaries = Ap0;
        white.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        Assert.True(white.Metadata.GetColorProfile().Primaries!.IsCloseTo(Ap0));
        using Raster<RgbF32> converted = white.ConvertColor<RgbF32>(ColorProfile.LinearSrgb);
        Assert.Equal(1, converted.Row(0)[0].R, 1e-3);
        Assert.Equal(1, converted.Row(0)[0].B, 1e-3);
        Assert.NotNull(aces.ToIcc());
    }

    [Theory]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0.5, 0.0)]
    [InlineData(5.0, 0.5)]
    public void UnusablePrimaryIsStillRefused(double x, double y) =>
        Assert.False((ColorPrimaries.Rec709 with { Blue = new(x, y) }).IsValid);

    [Fact]
    public void ColorantsWithNoChromaticityConvertThroughTheirMatrix()
    {
        // Colorants that are the XYZ axes, whose chromaticities have y = 0.
        byte[] icc = ColorProfile.Create(ColorPrimaries.Rec709, TransferFunction.Linear).ToIcc();
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(icc.AsSpan(128));
        for (int i = 0; i < count; i++)
        {
            Span<byte> entry = icc.AsSpan(132 + (i * 12), 12);
            string tag = System.Text.Encoding.ASCII.GetString(entry[..4]);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            int axis = tag switch { "rXYZ" => 0, "gXYZ" => 1, "bXYZ" => 2, _ => -1 };
            if (axis >= 0)
            {
                for (int c = 0; c < 3; c++)
                {
                    BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(offset + 8 + (c * 4)), c == axis ? 65536 : 0);
                }
            }
            else if (tag == "chad")
            {
                "xxxx"u8.CopyTo(entry);
            }
        }

        ColorProfile xyz = ColorProfile.FromIcc(icc);
        Assert.Null(xyz.Primaries);
        ColorTransform transform = ColorTransform.Create(xyz, xyz);
        ColorTransform toSrgb = ColorTransform.Create(xyz, ColorProfile.LinearSrgb);
        Assert.NotNull(toSrgb);
    }

    // Fogra39 with its B2A tags renamed away, so that it can only be converted from.
    private static ColorProfile SourceOnlyCmyk()
    {
        byte[] icc = ColorProfile.Fogra39.ToIcc();
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(icc.AsSpan(128));
        for (int i = 0; i < count; i++)
        {
            Span<byte> tag = icc.AsSpan(132 + (i * 12), 4);
            if (tag[..3].SequenceEqual("B2A"u8))
            {
                tag[0] = (byte)'x';
            }
        }

        return ColorProfile.FromIcc(icc);
    }

    [Fact]
    public void SourceOnlyCmykConvertsWithBlackPointCompensation()
    {
        ColorProfile cmyk = SourceOnlyCmyk();
        ColorTransformOptions options = new() { Intent = RenderingIntent.RelativeColorimetric, BlackPointCompensation = true };
        ColorTransform transform = ColorTransform.Create(cmyk, ColorProfile.Srgb, options);
        using Raster<Cmyk8> source = Raster.Create<Cmyk8>(1, 1);
        source.Row(0)[0] = new Cmyk8(0, 0, 0, 0);
        using Raster<Rgb8> rgb = source.ConvertColor<Rgb8>(ColorProfile.Srgb, options);
        Assert.True(rgb.Row(0)[0].R > 240, rgb.Row(0)[0].ToString());
    }

    [Fact]
    public void HdrHighlightsToGrayKeepTheHeadroomAsked()
    {
        // PQ white of 800 cd/m², nearly four times reference white, into gray targets with a stop of headroom.
        float signal = (float)TransferFunction.Pq.FromLinear(800 / 203.0);
        float[] source = [signal, signal, signal];
        float[] color = new float[3], gray = new float[1];
        ColorTransformOptions options = new() { TargetHeadroom = 2 };
        CompiledTransform.Compile(ColorProfile.Rec2100Pq, ColorProfile.CreateGray(TransferFunction.Pq), options, 1000).Apply(source, gray, 1);
        CompiledTransform.Compile(ColorProfile.Rec2100Pq, ColorProfile.Rec2100Pq, options, 1000).Apply(source, color, 1);
        Assert.Equal(color[1], gray[0], 2e-3);
        CompiledTransform.Compile(ColorProfile.Rec2100Pq, ColorProfile.GrayLinear, options, 1000).Apply(source, gray, 1);
        Assert.InRange(gray[0], 1.5f, 4.01f);
    }

    [Theory]
    [InlineData(0.0144f)]    // sRGB 32
    [InlineData(0.0030f)]
    [InlineData(0.2f)]
    public void LinearLightReachesCmykAsItsSrgbEncodingDoes(float light)
    {
        float encoded = (float)TransferFunction.Srgb.FromLinear(light);
        float[] fromLinear = new float[4], fromSrgb = new float[4];
        CompiledTransform.Compile(ColorProfile.LinearSrgb, ColorProfile.Fogra39, RenderingIntent.RelativeColorimetric, false)
            .Apply([light, light, light], fromLinear, 1);
        CompiledTransform.Compile(ColorProfile.Srgb, ColorProfile.Fogra39, RenderingIntent.RelativeColorimetric, false)
            .Apply([encoded, encoded, encoded], fromSrgb, 1);
        for (int c = 0; c < 4; c++)
        {
            Assert.True(Math.Abs(fromLinear[c] - fromSrgb[c]) < 0.025, $"channel {c}: {fromLinear[c]} against {fromSrgb[c]}");
        }

        byte[] bytes = new byte[4];
        CompiledTransform.Compile(ColorProfile.LinearSrgb, ColorProfile.Fogra39, RenderingIntent.RelativeColorimetric, false)
            .Apply(new byte[] { (byte)Math.Round(light * 255), (byte)Math.Round(light * 255), (byte)Math.Round(light * 255) }, new ByteLayout(3, false), bytes, new ByteLayout(4, false), 1);
        float[] rounded = new float[4];
        float level = (float)(Math.Round(light * 255) / 255);
        CompiledTransform.Compile(ColorProfile.LinearSrgb, ColorProfile.Fogra39, RenderingIntent.RelativeColorimetric, false)
            .Apply([level, level, level], rounded, 1);
        for (int c = 0; c < 4; c++)
        {
            Assert.Equal(rounded[c] * 255, bytes[c], 1.0);
        }
    }

    [Theory]
    [InlineData(1.8)]
    [InlineData(2.2)]
    [InlineData(2.4)]
    [InlineData(2.8)]
    public void EveryByteSurvivesLinearLightUnderAPureGamma(double gamma)
    {
        LinearCurve curve = LinearCurve.For(TransferFunction.Gamma(gamma));
        for (int b = 0; b < 256; b++)
        {
            Assert.Equal((byte)b, curve.FromLinearTo8(curve.LinearFrom8[b]));
        }

        // And between the bytes it is the curve's nearest.
        for (int i = 0; i < 4000; i++)
        {
            float linear = i / 400_000f;
            Assert.Equal(Math.Round(TransferFunction.Gamma(gamma).FromLinear(linear) * 255), curve.FromLinearTo8(linear), 1.0);
        }
    }

    [Theory]
    [InlineData(20000, 64.0)]
    [InlineData(20000, 50.0)]
    public void Bt2390WithBothPeaksAtTheTopOfPqIsFinite(double sourceNits, double target)
    {
        double peak = sourceNits / 203;
        foreach (double value in (double[])[0.5, 10, 49.26, 60, 100])
        {
            double mapped = ToneCurves.Map(ToneMapping.Bt2390, value, peak, Math.Min(target, peak * 0.75));
            Assert.True(double.IsFinite(mapped), $"{value}: {mapped}");
        }
    }

    [Theory]
    [InlineData(0.5, 0.05)]
    [InlineData(0.0, 0.0)]
    public void ParametricInverseMeetsItsSegmentsWhereTheyDo(double slopeOffset, double f)
    {
        // Continuous at d with e ≠ f: (a·d)² + e = c·d + f.
        TransferFunction curve = slopeOffset > 0 ? TransferFunction.Parametric(2, 1, 0, 0.4, 0.5, 0, 0.05) : TransferFunction.Parametric(2, 1, 0, 0.5, 0.5, f, 0);
        foreach (double x in (double[])[0.1, 0.49, 0.5, 0.52, 0.56, 0.9])
        {
            Assert.Equal(x, curve.FromLinear(curve.ToLinear(x)), 1e-6);
        }

        // The same curve read from an ICC profile, as a conversion's target.
        ColorProfile profile = ColorProfile.FromIcc(ColorProfile.Create(ColorPrimaries.Rec709, curve).ToIcc());
        ColorPipeline pipeline = ColorPipeline.Create(ColorProfile.LinearSrgb, profile, RenderingIntent.RelativeColorimetric, false);
        double[] device = new double[3];
        pipeline.Evaluate([0.27, 0.27, 0.27], device);
        Assert.Equal(curve.FromLinear(0.27), device[1], 2e-3);
    }

    private static Raster<RgbaF32> Pq(float r, float g, float b, HdrMetadata? hdr)
    {
        Raster<RgbaF32> raster = Raster.Create<RgbaF32>(1, 1);
        raster.Row(0)[0] = new RgbaF32(r, g, b, 1);
        raster.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        raster.Metadata.Hdr = hdr;
        return raster;
    }

    [Fact]
    public void CurveThatChangesNothingDoesNotToneMapAnHdrTarget()
    {
        HdrMetadata hdr = new() { AdaptiveToneMap = new AdaptiveToneMap(HeadroomCurve.Standard(1), 203) };
        float signal = (float)TransferFunction.Pq.FromLinear(406 / 203.0);
        using Raster<RgbaF32> source = Pq(signal, signal, signal, hdr);
        using Raster<RgbaF32> converted = source.ConvertColor<RgbaF32>(ColorProfile.Rec2100Pq, new ColorTransformOptions { TargetHeadroom = 1 });
        Assert.Equal(signal, converted.Row(0)[0].G, 2e-3);
        Assert.NotNull(converted.Metadata.Hdr?.AdaptiveToneMap);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurveToCmykKeepsSaturatedColorsFromTurningBlack(bool p3)
    {
        HeadroomCurve curve = new(1, HeadroomCurve.Standard(1).Alternates, p3 ? ColorPrimaries.DisplayP3 : ColorPrimaries.Rec709);
        HdrMetadata hdr = new() { AdaptiveToneMap = new AdaptiveToneMap(curve, 203) };

        // Rec. 2020 green at half of reference white: red is negative in the curve's primaries.
        using Raster<RgbaF32> source = Pq(0, (float)TransferFunction.Pq.FromLinear(0.5), 0, hdr);
        using Raster<Cmyk8> cmyk = source.ConvertColor<Cmyk8>(ColorProfile.Fogra39);
        Cmyk8 p = cmyk.Row(0)[0];
        Assert.True(p.K < 128 && p.C + p.M + p.Y + p.K < 600, p.ToString());
    }
}
