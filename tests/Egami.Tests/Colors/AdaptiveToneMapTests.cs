using System.Globalization;

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>
/// SMPTE ST 2094-50:2026. Every expected value here is worked out by hand from the standard's text: clause 6 (the maths),
/// Annex C (the bytes, their limits, the ready-made curve and the automatic slopes).
/// </summary>
public class AdaptiveToneMapTests
{
    // A picture of headroom 2 (0x4E20), one SDR alternate (0x0000) mixed with the largest channel (00), two points with
    // stored slopes (0x08): X 1 and 4, Y 0 and 2 (stored as sizes), slopes 0 and -1 (theta 18000 and 9000).
    private const string OneAlternate = "0040" + "4E20" + "10" + "0000" + "00" + "08" + "03E8" + "0FA0" + "0000" + "4E20" + "4650" + "2328";

    private static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

    private static AdaptiveToneMap Parse(string hex)
    {
        Assert.True(AdaptiveToneMap.TryParse(Hex(hex), out AdaptiveToneMap? toneMap), hex);
        return toneMap;
    }

    private static void Rejected(string hex) => Assert.False(AdaptiveToneMap.TryParse(Hex(hex), out _), hex);

    // Left of its one point a curve keeps its value, so a point at the largest X makes it flat for the colors used here.
    private static GainCurve Flat(double y) => new([new GainCurvePoint(64, y, 0)]);

    private static GainCurve Line(double slope, double width) =>
        new([new GainCurvePoint(0, 0, slope), new GainCurvePoint(width, slope * width, slope)]);

    private static void Near(double expected, double actual, double tolerance = 1e-12) =>
        Assert.InRange(actual, expected - tolerance, expected + tolerance);

    [Fact]
    public void ReadsACurve()
    {
        AdaptiveToneMap toneMap = Parse(OneAlternate);
        Assert.Equal(203, toneMap.ReferenceWhite);
        HeadroomCurve curve = toneMap.Curve!;
        Assert.Equal(2, curve.BaselineHeadroom);
        Assert.Equal(ColorPrimaries.Rec709, curve.Primaries);
        Assert.False(curve.IsStandard);
        HeadroomAlternate alternate = Assert.Single(curve.Alternates);
        Assert.Equal(0, alternate.Headroom);
        Assert.Equal(ComponentMix.Largest, alternate.Mix);
        Assert.False(alternate.Gain.HasAutomaticSlopes);
        Assert.Equal(2, alternate.Gain.Points.Count);
        Assert.Equal(new GainCurvePoint(1, 0, 0), alternate.Gain.Points[0]);
        Assert.Equal((4.0, -2.0), (alternate.Gain.Points[1].X, alternate.Gain.Points[1].Y));
        Near(-1, alternate.Gain.Points[1].Slope);
    }

    [Fact]
    public void WritesTheSameBytes() => Assert.Equal(Hex(OneAlternate), Parse(OneAlternate).ToBytes().ToArray());

    [Theory]
    [InlineData("0000", 203)] // no flag: 203
    [InlineData("008003E8", 200)] // 1000 / 5
    [InlineData("00800000", 0.2)] // clamped to 1
    [InlineData("0080FFFF", 10000)] // clamped to 50000
    public void ReferenceWhite(string hex, double expected)
    {
        AdaptiveToneMap toneMap = Parse(hex);
        Assert.Equal(expected, toneMap.ReferenceWhite);
        Assert.Null(toneMap.Curve);
    }

    [Theory]
    [InlineData(203, "0000")]
    [InlineData(203.05, "0000")] // rounds to 203
    [InlineData(100, "008001F4")]
    [InlineData(0.01, "00800001")]
    [InlineData(10000, "0080C350")]
    public void WritesReferenceWhite(double white, string hex) =>
        Assert.Equal(Hex(hex), new AdaptiveToneMap(referenceWhite: white).ToBytes().ToArray());

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10000.1)]
    [InlineData(double.NaN)]
    public void ReferenceWhiteLimits(double white) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptiveToneMap(referenceWhite: white));

    // application_version u(3), minimum_application_version u(3), reserved u(2).
    [Theory]
    [InlineData("2000")] // application version 1, minimum 0: still read
    [InlineData("E000")]
    [InlineData("0300")] // reserved bits are not checked
    [InlineData("003F")]
    [InlineData("0000FFFFFF")] // bytes after the structure are ignored
    public void Reads(string hex) => Assert.Equal(203, Parse(hex).ReferenceWhite);

    [Theory]
    [InlineData("0400")] // minimum version 1
    [InlineData("1C00")] // minimum version 7
    [InlineData("")]
    [InlineData("00")]
    public void Ignores(string hex) => Rejected(hex);

    [Fact]
    public void CutShortIsIgnored()
    {
        byte[] bytes = Hex(OneAlternate);
        for (int length = 0; length < bytes.Length; length++)
        {
            Assert.False(AdaptiveToneMap.TryParse(bytes.AsSpan(0, length), out _), $"{length} bytes");
        }

        Assert.True(AdaptiveToneMap.TryParse([.. bytes, 0xAB], out _));
    }

    [Fact]
    public void HeadroomsAreClampedToSix()
    {
        // 60001 and 65535 are read as 60000.
        Assert.Equal(6, Parse("0040 EA61 80").Curve!.BaselineHeadroom);
        Assert.Equal(6, Parse("0040 0000 10 FFFF 00 04 0000 0000").Curve!.Alternates[0].Headroom);
    }

    // gain_application_space_chromaticities_mode, with no alternate images.
    [Fact]
    public void ChromaticityModes()
    {
        Assert.Equal(ColorPrimaries.Rec709, Parse("0040 2710 00").Curve!.Primaries);
        Assert.Equal(ColorPrimaries.DisplayP3, Parse("0040 2710 04").Curve!.Primaries);
        Assert.Equal(ColorPrimaries.Rec2020, Parse("0040 2710 08").Curve!.Primaries);

        // Mode 3: eight values over 50000, in red, green, blue, white order; above 50000 reads as 50000 (here red x).
        HeadroomCurve curve = Parse("0040 2710 0C FFFF 0000 0000 C350 0000 0000 3D13 4042").Curve!;
        Assert.Equal(new Chromaticity(1, 0), curve.Primaries.Red);
        Assert.Equal(new Chromaticity(0, 1), curve.Primaries.Green);
        Assert.Equal(new Chromaticity(0, 0), curve.Primaries.Blue);
        Assert.Equal(new Chromaticity(0.3127, 0.329), curve.Primaries.White);
    }

    [Theory]
    [InlineData("0040 2710 0C 7D00 4074 3A98 7530 1D4C 0BB8 FFFF FFFF")] // white at (1, 1), outside
    [InlineData("0040 2710 0C 0000 0000 C350 0000 0000 C350 61A8 0000")] // white on an edge
    [InlineData("0040 2710 0C 0000 0000 2710 2710 4E20 4E20 2710 2710")] // primaries on a line
    public void PrimariesThatAreNoTriangleAroundTheWhiteAreIgnored(string hex) => Rejected(hex);

    [Fact]
    public void WritesOwnPrimaries()
    {
        var curve = new HeadroomCurve(1, [], ColorPrimaries.AdobeRgb);
        Assert.Equal(Hex("0040 2710 0C 7D00 4074 2904 8AAC 1D4C 0BB8 3D13 4042"), new AdaptiveToneMap(curve).ToBytes().ToArray());
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(1, [], new ColorPrimaries(new(0.6, 0.3), new(0.3, 0.6), new(0.1, 0.1), new(0.9, 0.05))));
    }

    // component_mixing_type 0, 1 and 2 (C.3.6).
    [Theory]
    [InlineData("00", 0, 0, 0, 1, 0, 0)]
    [InlineData("40", 0, 0, 0, 0, 0, 1)]
    [InlineData("80", 1.0 / 6, 1.0 / 6, 1.0 / 6, 0.5, 0, 0)]
    public void MixTypes(string mix, double red, double green, double blue, double max, double min, double component)
    {
        string hex = "0040 4E20 10 0000" + mix + "04 03E8 0000";
        Assert.Equal(new ComponentMix(red, green, blue, max, min, component), Parse(hex).Curve!.Alternates[0].Mix);
        Assert.Equal(Hex(hex), Parse(hex).ToBytes().ToArray());
    }

    [Fact]
    public void MixWeights()
    {
        // Type 3 with all six flags: red, green, blue, max, min, component, each over 50000; FFFF reads as 50000.
        ComponentMix mix = Parse("0040 4E20 10 0000 FF 2710 1388 09C4 FFFF 61A8 0001 04 03E8 0000").Curve!.Alternates[0].Mix;
        Assert.Equal(new ComponentMix(0.2, 0.1, 0.05, 1, 0.5, 0.00002), mix);

        // Only the green (second) and component (sixth) flags: the others are 0.
        const string Two = "0040 4E20 10 0000 D1 C350 61A8 04 03E8 0000";
        Assert.Equal(new ComponentMix(0, 1, 0, 0, 0, 0.5), Parse(Two).Curve!.Alternates[0].Mix);
        Assert.Equal(Hex(Two), Parse(Two).ToBytes().ToArray());

        // The six weights' sum must be above 0: no flag, or flags with zeroes.
        Rejected("0040 4E20 10 0000 C0 04 03E8 0000");
        Rejected("0040 4E20 10 0000 E0 0000 04 03E8 0000");
    }

    [Fact]
    public void TinyWeightsKeepTheirRatio()
    {
        var mix = new ComponentMix(1e-9, 3e-9, 0, 0, 0, 0);
        var curve = new HeadroomCurve(1, [new HeadroomAlternate(0, Flat(-1), mix)]);
        ComponentMix read = Parse(Convert.ToHexString(new AdaptiveToneMap(curve).ToBytes().Span)).Curve!.Alternates[0].Mix;
        Near(1.0 / 3, read.Red, 1e-4);
        Assert.Equal(1, read.Green);
    }

    [Theory]
    [InlineData(-0.1, 0, 0, 1, 0, 0)]
    [InlineData(1.1, 0, 0, 0, 0, 0)]
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(0, 0, 0, 0, 0, double.NaN)]
    public void MixLimits(double red, double green, double blue, double max, double min, double component) =>
        Assert.Throws<ArgumentException>(() => new HeadroomAlternate(0, Flat(0), new ComponentMix(red, green, blue, max, min, component)));

    [Fact]
    public void SharedMixAndCurve()
    {
        // Two alternates (0 and 1) below a picture of headroom 2, with common mix (PerChannel) and common curve: the second
        // holds only its headroom and Y values. Both below the picture, so their Y are negative.
        const string Shared = "0040 4E20 23 0000 40 0C 03E8 0FA0 0000 4E20 2710 0000 2710";
        HeadroomCurve curve = Parse(Shared).Curve!;
        Assert.Equal(2, curve.Alternates.Count);
        Assert.Equal(ComponentMix.PerChannel, curve.Alternates[1].Mix);
        Assert.Equal(new[] { (1.0, 0.0), (4.0, -2.0) }, curve.Alternates[0].Gain.Points.Select(p => (p.X, p.Y)));
        Assert.Equal(new[] { (1.0, 0.0), (4.0, -1.0) }, curve.Alternates[1].Gain.Points.Select(p => (p.X, p.Y)));
        Assert.True(curve.Alternates[1].Gain.HasAutomaticSlopes);
        Assert.Equal(Hex(Shared), Parse(Shared).ToBytes().ToArray());
    }

    [Fact]
    public void YTakesItsSignFromTheHeadrooms()
    {
        // Picture 1, alternates 0 (below: negative) and 2 (above: positive), each one point with Y size 1.
        HeadroomCurve curve = Parse("0040 2710 20 0000 00 04 03E8 2710 4E20 00 04 03E8 2710").Curve!;
        Assert.Equal(-1, curve.Alternates[0].Gain.Points[0].Y);
        Assert.Equal(1, curve.Alternates[1].Gain.Points[0].Y);

        Assert.Throws<ArgumentException>(() => new HeadroomCurve(1, [new HeadroomAlternate(0, Flat(0.5))]));
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(1, [new HeadroomAlternate(2, Flat(-0.5))]));
    }

    [Fact]
    public void MoreThanFourAlternatesReadAsFour()
    {
        // num_alternate_images 7: four are read (headrooms 1 to 4 over a picture of 0).
        string four = "0040 0000 70 2710 00 04 03E8 0000 4E20 00 04 03E8 0000 7530 00 04 03E8 0000 9C40 00 04 03E8 0000";
        Assert.Equal(4, Parse(four).Curve!.Alternates.Count);
        var alternates = Enumerable.Range(1, 5).Select(h => new HeadroomAlternate(h, Flat(0))).ToArray();
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(0, alternates));
    }

    [Theory]
    [InlineData("0040 4E20 10 4E20 00 04 03E8 0000")] // an alternate with the picture's headroom
    [InlineData("0040 0000 20 4E20 00 04 03E8 0000 2710 00 04 03E8 0000")] // headrooms falling
    [InlineData("0040 0000 20 2710 00 04 03E8 0000 2710 00 04 03E8 0000")] // headrooms equal
    public void AlternateHeadroomRules(string hex) => Rejected(hex);

    [Fact]
    public void AlternateHeadroomsDifferInTheBytes()
    {
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(2, [new HeadroomAlternate(2.00004, Flat(0))]));
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(0, [new HeadroomAlternate(1, Flat(0)), new HeadroomAlternate(1.00004, Flat(0))]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeadroomAlternate(6.1, Flat(0)));
        Assert.Throws<ArgumentException>(() => new HeadroomCurve(6.1, []));
    }

    [Fact]
    public void ControlPointLimits()
    {
        // X 65535 reads as 64, Y 65535 as 6, theta 0 as 1 and 65535 as 35999.
        GainCurve gain = Parse("0040 0000 10 EA60 00 08 0000 FFFF FFFF FFFF 0000 FFFF").Curve!.Alternates[0].Gain;
        Assert.Equal((64.0, 6.0), (gain.Points[1].X, gain.Points[1].Y));
        Near(Math.Tan(-17999 * Math.PI / 36000), gain.Points[0].Slope, 1e-6);
        Near(Math.Tan(17999 * Math.PI / 36000), gain.Points[1].Slope, 1e-6);

        Assert.Throws<ArgumentException>(() => new GainCurve([]));
        Assert.Throws<ArgumentException>(() => new GainCurve(Enumerable.Range(0, 33).Select(i => new GainCurvePoint(i, 0, 0)).ToArray()));
        Assert.Equal(32, new GainCurve(Enumerable.Range(0, 32).Select(i => new GainCurvePoint(i, 0, 0)).ToArray()).Points.Count);
        foreach (GainCurvePoint bad in (GainCurvePoint[])[new(-0.1, 0, 0), new(64.1, 0, 0), new(1, 6.1, 0), new(1, -6.1, 0), new(1, 0, double.NaN), new(1, 0, double.PositiveInfinity)])
        {
            Assert.Throws<ArgumentException>(() => new GainCurve([bad]));
        }
    }

    [Fact]
    public void ThirtyTwoPoints()
    {
        string x = string.Concat(Enumerable.Range(0, 32).Select(i => (i * 1000).ToString("X4", CultureInfo.InvariantCulture)));
        string y = string.Concat(Enumerable.Repeat("0000", 32));
        Assert.Equal(32, Parse("0040 0000 10 2710 00 FC" + x + y).Curve!.Alternates[0].Gain.Points.Count);
    }

    [Fact]
    public void XNeverFallsAndRepeatsOnlyWithOneY()
    {
        Rejected("0040 0000 10 2710 00 0C 0FA0 03E8 0000 0000"); // X 4 then 1
        Rejected("0040 0000 10 2710 00 0C 03E8 03E8 0000 2710"); // X 1 twice, Y 0 and 1
        Assert.Equal(2, Parse("0040 0000 10 2710 00 0C 03E8 03E8 2710 2710").Curve!.Alternates[0].Gain.Points.Count);
        Assert.Throws<ArgumentException>(() => new GainCurve([new(4, 0, 0), new(1, 0, 0)]));
        Assert.Throws<ArgumentException>(() => GainCurve.WithAutomaticSlopes([(1, 0), (1, 1)]));

        var close = new HeadroomCurve(0, [new HeadroomAlternate(1, GainCurve.WithAutomaticSlopes([(1, 0), (1.0001, 1)]))]);
        Assert.Throws<InvalidOperationException>(() => new AdaptiveToneMap(close).ToBytes());
    }

    // Formula (11).
    [Fact]
    public void CubicBetweenPoints()
    {
        // h = 2, t = 0.5. Flat ends: c3 = -2, c2 = 3, so f = -2/8 + 3/4.
        Near(0.5, new GainCurve([new(1, 0, 0), new(3, 1, 0)]).Evaluate(2));

        // Slopes 1 and -1: m0 = 2, m1 = -2, c3 = -2, c2 = 1, c1 = 2, so f = -2/8 + 1/4 + 1.
        Near(1, new GainCurve([new(1, 0, 1), new(3, 1, -1)]).Evaluate(2));

        // The third of three pieces is found.
        var three = new GainCurve([new(0, 0, 0), new(1, 1, 0), new(2, 2, 0), new(4, 3, 0)]);
        Near(2.5, three.Evaluate(3));
    }

    // Formula (12).
    [Fact]
    public void OutsideThePoints()
    {
        var gain = new GainCurve([new(1, -1, 5), new(4, -2, 5)]);
        Assert.Equal(-1, gain.Evaluate(-3));
        Assert.Equal(-1, gain.Evaluate(0));
        Assert.Equal(-1, gain.Evaluate(1));
        Assert.Equal(-2, gain.Evaluate(4));
        Near(-3, gain.Evaluate(8)); // -2 + log2(4 / 8)
        Near(-4, gain.Evaluate(16));
        Assert.Equal(double.NegativeInfinity, new GainCurve([new(0, -1, 0)]).Evaluate(1));
        Assert.Equal(-1, new GainCurve([new(0, -1, 0)]).Evaluate(0));
    }

    public static TheoryData<double[], double[], double[]> AutomaticSlopes => new()
    {
        // h = 1, 2; s = 1, 0.5. Left (C.9): (4 - 0.5) / 3. Interior (C.8): 4.5 / 6.5. Right (C.10): (2.5 - 2) / 3.
        { [0, 1, 3], [0, 1, 2], [7.0 / 6, 9.0 / 13, 1.0 / 6] },

        // s changes sign: 0 inside. Ends: (3 + 1) / 2, under the limit of 3 |s|.
        { [0, 1, 2], [0, 1, 0], [2, 0, -2] },

        // Left end (0.3 + 2.1) / 2 = 1.2 is over 3 s = 0.3 with s changing sign. Right end: (3 * -2.1 - 0.1) / 2.
        { [0, 1, 2], [0, 0.1, -2], [0.3, 0, -3.2] },

        // Left end (0.3 - 1.9) / 2 has the wrong sign: 0. Interior: 6 * 0.19 / (3 * 2). Right: (5.7 - 0.1) / 2.
        { [0, 1, 2], [0, 0.1, 2], [0, 0.19, 2.8] },

        // Two points: the two-point difference at both.
        { [0, 2], [0, 1], [0.5, 0.5] },

        // One point, and two at one X: 0.
        { [2], [1], [0] },
        { [2, 2], [1, 1], [0, 0] },

        // A repeated X splits the curve: each side is a two-point piece.
        { [0, 1, 1, 2], [0, 1, 1, 1.5], [1, 1, 0.5, 0.5] },

        // Level: all 0.
        { [0, 1, 2], [1, 1, 1], [0, 0, 0] },
    };

    // C.3.9.
    [Theory]
    [MemberData(nameof(AutomaticSlopes))]
    public void SlopesFromThePoints(double[] x, double[] y, double[] slopes)
    {
        GainCurve gain = GainCurve.WithAutomaticSlopes(x.Zip(y).ToArray());
        for (int i = 0; i < x.Length; i++)
        {
            Near(slopes[i], gain.Points[i].Slope);
        }
    }

    // C.3.8 and formulas (C.1) to (C.6), at headroom 3: above log2(1000/203), so H_alt1 = log2(8/3) and y_white0 = 0.5.
    [Fact]
    public void StandardCurve()
    {
        HeadroomCurve curve = Parse("0040 7530 80").Curve!;
        Assert.Equal(HeadroomCurve.Standard(3), curve);
        Assert.Equal(Hex("0040 7530 80"), new AdaptiveToneMap(curve).ToBytes().ToArray());
        Assert.True(curve.IsStandard);
        Assert.Equal(ColorPrimaries.Rec2020, curve.Primaries);
        Assert.Equal(2, curve.Alternates.Count);
        Assert.Equal(0, curve.Alternates[0].Headroom);
        Near(Math.Log2(8.0 / 3), curve.Alternates[1].Headroom);
        Assert.All(curve.Alternates, a => Assert.Equal(ComponentMix.Largest, a.Mix));
        Assert.All(curve.Alternates, a => Assert.Equal(8, a.Gain.Points.Count));

        // SDR curve: knee (1, 0.5), end (8, 1), middle control point (1.65, 0.825).
        GainCurvePoint first = curve.Alternates[0].Gain.Points[0], last = curve.Alternates[0].Gain.Points[7];
        Assert.Equal((1.0, -1.0), (first.X, first.Y));
        Near(0, first.Slope); // (1 * 0.5 - 0.5) / (ln 2 * 0.5)
        Assert.Equal((8.0, -3.0), (last.X, last.Y));
        Near(((8 * (0.175 / 6.35)) - 1) / (Math.Log(2) * 8), last.Slope);

        // t = 3/7: x = 16/49 + 24/49 * 1.65 + 9/49 * 8.
        GainCurvePoint point = curve.Alternates[0].Gain.Points[3];
        double x = (16 + (24 * 1.65) + (9 * 8)) / 49, y = ((16 * 0.5) + (24 * 0.825) + 9) / 49;
        double m = ((4 * 0.325) + (3 * 0.175)) / ((4 * 0.65) + (3 * 6.35));
        Near(x, point.X);
        Near(Math.Log2(y / x), point.Y);
        Near(((x * m) - y) / (Math.Log(2) * x * y), point.Slope);

        // The other: knee (1, 1), end (8, 8/3), middle point on the line y = x.
        first = curve.Alternates[1].Gain.Points[0];
        last = curve.Alternates[1].Gain.Points[7];
        Assert.Equal((1.0, 0.0), (first.X, first.Y));
        Near(8, last.X);
        Near(Math.Log2(1.0 / 3), last.Y);

        // The picture's brightest value becomes SDR white.
        Near(1, curve.ToneMap(new RgbaF32(8, 8, 8, 1), 0).R, 1e-6);
    }

    [Fact]
    public void StandardCurveOfLowHeadroom()
    {
        // Below log2(1000/203) both H_alt1 and y_white0 scale with the headroom.
        double part = 1 / Math.Log2(1000.0 / 203);
        HeadroomCurve curve = HeadroomCurve.Standard(1);
        Near(Math.Log2(8.0 / 3) * part, curve.Alternates[1].Headroom);
        Near(Math.Log2(1 - (0.5 * part)), curve.Alternates[0].Gain.Points[0].Y);
        Near(-1, curve.Alternates[0].Gain.Points[7].Y);
    }

    [Fact]
    public void StandardCurveAtTheEnds()
    {
        Assert.Empty(HeadroomCurve.Standard(0).Alternates);
        Assert.Equal(Hex("0040 0000 80"), new AdaptiveToneMap(HeadroomCurve.Standard(0.00001)).ToBytes().ToArray());

        GainCurvePoint last = HeadroomCurve.Standard(6).Alternates[0].Gain.Points[7];
        Assert.Equal((64.0, -6.0), (last.X, last.Y));

        // Every headroom the bytes can hold makes a curve within the limits.
        for (int i = 1; i <= 60000; i++)
        {
            HeadroomCurve.Standard(i / 10000.0);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => HeadroomCurve.Standard(6.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HeadroomCurve.Standard(-1));
    }

    // 6.2.5, formulas (2) to (5): alternates at 0 (gain -2), 1 (-1) and 4 (+1) around a picture at 2.
    [Theory]
    [InlineData(0, -2)]
    [InlineData(0.25, -1.75)]
    [InlineData(0.5, -1.5)]
    [InlineData(1, -1)]
    [InlineData(1.5, -0.5)]
    [InlineData(2, 0)]
    [InlineData(3, 0.5)]
    [InlineData(4, 1)]
    [InlineData(100, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void BlendsTheTwoNearest(double headroom, double gain)
    {
        var curve = new HeadroomCurve(2, [new(0, Flat(-2)), new(1, Flat(-1)), new(4, Flat(1))]);
        RgbaF32 mapped = curve.ToneMap(new RgbaF32(0.5f, 1, 2, 0.25f), headroom);
        double scale = Math.Pow(2, gain);
        Assert.Equal(new RgbaF32((float)(0.5 * scale), (float)scale, (float)(2 * scale), 0.25f), mapped);
    }

    [Fact]
    public void ClampsToTheListsEnds()
    {
        // Only an alternate above: at headroom 0 the picture stays as it is.
        var curve = new HeadroomCurve(1, [new(3, Flat(1))]);
        Assert.Equal(4, curve.ToneMap(new RgbaF32(4, 4, 4, 1), 0).R);
        Assert.Equal(8, curve.ToneMap(new RgbaF32(4, 4, 4, 1), 9).R);

        // No alternates (B.4): the identity.
        Assert.Equal(new RgbaF32(5, 6, 7, 1), new HeadroomCurve(3, []).ToneMap(new RgbaF32(5, 6, 7, 1), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => curve.ToneMap(default, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => curve.ToneMap(default, double.NaN));
    }

    // Formulas (9) and (10): weights summing to 2 around the color (0.5, 1, 2). The common part is
    // 0.2 + 0.2 + 0.4 + 2 * 0.8 + 0.5 * 0.2 = 2.5, so M = (c * 0.2 + 2.5) / 2 = (1.3, 1.35, 1.45).
    [Fact]
    public void MixesTheChannels()
    {
        var mix = new ComponentMix(0.4, 0.2, 0.2, 0.8, 0.2, 0.2);
        var curve = new HeadroomCurve(2, [new HeadroomAlternate(0, Line(-1, 4), mix)]);
        RgbaF32 mapped = curve.ToneMap(new RgbaF32(0.5f, 1, 2, 1), 0);
        Near(0.5 * Math.Pow(2, -1.3), mapped.R, 1e-6);
        Near(1 * Math.Pow(2, -1.35), mapped.G, 1e-6);
        Near(2 * Math.Pow(2, -1.45), mapped.B, 1e-6);
    }

    // The note under 6.4.1: a grey keeps its value whatever the weights.
    [Fact]
    public void GreysAreNotChangedByTheMix()
    {
        var mix = new ComponentMix(0.3, 0.6, 0.1, 0.7, 0.4, 0.5);
        var curve = new HeadroomCurve(2, [new HeadroomAlternate(0, Line(-1, 4), mix)]);
        Near(1.5 * Math.Pow(2, -1.5), curve.ToneMap(new RgbaF32(1.5f, 1.5f, 1.5f, 1), 0).G, 1e-6);
    }

    // Formula (5) is C times 2 to the G: a channel at 0 stays 0 whatever the gain. Here f at the middle of the piece is
    // 64 * (11000 + 11000) / 8 stops, past what a number holds.
    [Fact]
    public void ZeroStaysZeroUnderAnyGain()
    {
        var steep = new GainCurve([new(0, 0, 11000), new(64, 0, -11000)]);
        var curve = new HeadroomCurve(0, [new HeadroomAlternate(1, steep)]);
        Assert.Equal(new RgbaF32(float.PositiveInfinity, 0, 0, 1), curve.ToneMap(new RgbaF32(32, 0, 0, 1), 1));
    }

    [Fact]
    public void Equality()
    {
        Assert.Equal(Parse(OneAlternate), Parse(OneAlternate));
        Assert.Equal(Parse(OneAlternate).GetHashCode(), Parse(OneAlternate).GetHashCode());
        Assert.NotEqual(Parse(OneAlternate), Parse("0000"));
        Assert.NotEqual(new AdaptiveToneMap(), new AdaptiveToneMap(referenceWhite: 100));
        Assert.Equal(new HdrMetadata { AdaptiveToneMap = Parse(OneAlternate) }, new HdrMetadata { AdaptiveToneMap = Parse(OneAlternate) });
    }

    // What is read is written back to bytes that read the same, whatever the input.
    [Fact]
    public void RandomBytesRoundTrip()
    {
        var random = new Random(2094);
        byte[] bytes = new byte[96];
        int read = 0;
        for (int i = 0; i < 200_000; i++)
        {
            random.NextBytes(bytes);
            bytes[0] = 0;
            bytes[1] = (byte)(0x40 | (bytes[1] & 0x80));
            if (!AdaptiveToneMap.TryParse(bytes, out AdaptiveToneMap? first))
            {
                continue;
            }

            read++;
            Assert.True(AdaptiveToneMap.TryParse(first.ToBytes().Span, out AdaptiveToneMap? second));
            Assert.Equal(first, second);
        }

        Assert.True(read > 100);
    }
}
