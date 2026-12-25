using System.Buffers.Binary;

using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>Color data at and past the edges of its ranges: profiles, headroom curves and gain maps.</summary>
public class ColorInputTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ACurveWithPrimariesNoProfileCanHaveIsLeftOut()
    {
        ColorPrimaries primaries = new(new(0.70, 0.35), new(0.17, 0.797), new(0.131, 0.046), Chromaticity.D65);
        Assert.False(primaries.IsValid);
        HeadroomCurve curve = new(2, [new HeadroomAlternate(0, new GainCurve([new GainCurvePoint(1, -1, 0)]))], primaries);
        using Raster<RgbaF32> pq = Raster.Create(4, 4, new RgbaF32(0.5f, 0.4f, 0.3f, 1));
        pq.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        using Raster<RgbaF32> plain = pq.ConvertColor<RgbaF32>(ColorProfile.Srgb);
        pq.Metadata.Hdr = new HdrMetadata { AdaptiveToneMap = new AdaptiveToneMap(curve) };
        using Raster<RgbaF32> mapped = pq.ConvertColor<RgbaF32>(ColorProfile.Srgb);
        Assert.Equal(plain.Row(0)[0], mapped.Row(0)[0]);
    }

    [Fact]
    public void AGainCurveOfOnePointPassesNaNThrough() =>
        Assert.True(double.IsNaN(new GainCurve([new GainCurvePoint(1, 0, 0)]).Evaluate(double.NaN)));

    [Fact]
    public void AGainMapWithAnEnormousBoostStaysFinite()
    {
        using Raster<Rgb8> image = Raster.Create(8, 8, new Rgb8(128, 128, 128));
        using Raster<Gray8> map = Raster.Create(8, 8, new Gray8(255));
        GainMap gain = new(new GainMapInfo { GainMapMax = new(2000), HdrCapacityMax = 2000 }, map);
        using Raster<RgbaF16> hdr = gain.Apply(image);
        Assert.True(double.IsFinite(hdr.Metadata.Hdr!.MaxContentLightLevel!.Value));
        Assert.True(float.IsFinite((float)hdr.Row(0)[0].R));
        hdr.Apply(ops => ops.ToneMap(), Ct);
        Assert.True(float.IsFinite((float)hdr.Row(0)[0].R));
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e300)]
    public void ToneMappingTakesAnyStatedPeak(double peak)
    {
        using Raster<RgbaF32> raster = Raster.Create(4, 4, new RgbaF32(2, 1, 0.5f, 1));
        raster.Metadata.CodePoints = new ColorCodePoints(1, 8, 0, true);
        raster.Metadata.Hdr = new HdrMetadata { MaxContentLightLevel = peak };
        raster.Apply(ops => ops.ToneMap(), Ct);
        Assert.InRange(raster.Row(0)[0].R, 0, 1.001f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGainMapOfAnHdrEncodedPictureHoldsItsHighlights(bool hlg)
    {
        using Raster<Rgb16> hdr = Raster.Create(16, 16, new Rgb16(62000, 62000, 62000));
        hdr.Metadata.CodePoints = hlg ? ColorCodePoints.Rec2100Hlg : ColorCodePoints.Rec2100Pq;
        GainMap map = GainMap.Create(hdr);
        Assert.True(map.Info.GainMapMax.Red > 0.5, $"The largest log2 boost is {map.Info.GainMapMax.Red}.");
    }

    [Fact]
    public void OnlyTheFirstTagsOfAProfileAreRead()
    {
        (string, byte[])[] tags = [.. Enumerable.Range(0, 3000).Select(i => ($"{i:x4}", new byte[8]))];
        IccData icc = IccData.Parse(IccBuilder.Build("mntr", "RGB ", "XYZ ", 0x04400000, tags));
        Assert.Equal(1024, icc.Tags.Count);
        Assert.Contains(icc.Warnings, w => w.Contains("1024", StringComparison.Ordinal));
    }

    [Fact]
    public void ALookupTableLargerThanItsTagIsRefused()
    {
        byte[] tag = new byte[100];
        "mft2"u8.CopyTo(tag);
        (tag[8], tag[9], tag[10]) = (8, 3, 255);
        BinaryPrimitives.WriteUInt16BigEndian(tag.AsSpan(48), 2);
        BinaryPrimitives.WriteUInt16BigEndian(tag.AsSpan(50), 2);
        byte[] profile = IccBuilder.Build("prtr", "8CLR", "XYZ ", 0x04400000, ("A2B0", tag));
        Assert.Throws<CorruptDataException>(() => ColorProfile.FromIcc(profile));
    }

    [Fact]
    public void ALookupTableWithMoreCellsThanANumberHoldsIsRefused()
    {
        const int Inputs = 10, ClutAt = 32 + (3 * 12) + (Inputs * 12);
        byte[] tag = new byte[ClutAt + 20];
        "mAB "u8.CopyTo(tag);
        (tag[8], tag[9]) = (Inputs, 3);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(24), ClutAt);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(28), 32 + (3 * 12));
        for (int i = 0; i < 3 + Inputs; i++)
        {
            "curv"u8.CopyTo(tag.AsSpan(32 + (i * 12)));
        }

        tag.AsSpan(ClutAt, Inputs).Fill(128);
        tag[ClutAt + 16] = 2;
        byte[] profile = IccBuilder.Build("prtr", "ACLR", "Lab ", 0x04400000, ("A2B0", tag));
        Assert.Throws<CorruptDataException>(() => ColorProfile.FromIcc(profile));
    }
}
