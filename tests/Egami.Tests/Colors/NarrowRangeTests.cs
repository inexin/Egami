using Egami.Colors;
using Egami.Formats.Exr;
using Egami.Formats.Jxl;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Tests.Colors;

/// <summary>Narrow-range (video range) RGB: color conversion expands it, and loading and saving keep the samples.</summary>
public class NarrowRangeTests
{
    private static readonly ColorCodePoints NarrowSrgb = new(1, 13, 0, false);

    private static readonly ColorCodePoints NarrowPq = new(9, 16, 0, false);

    private static Raster<TPixel> Row<TPixel>(ColorCodePoints codes, params TPixel[] pixels)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Raster.Create<TPixel>(pixels.Length, 1);
        pixels.CopyTo(raster.Row(0));
        raster.Metadata.CodePoints = codes;
        return raster;
    }

    private static Raster<Rgb8> BlackGrayWhite() => Row(NarrowSrgb, new Rgb8(16, 16, 16), new Rgb8(126, 126, 126), new Rgb8(235, 235, 235));

    [Fact]
    public void CodePointsWithoutFullRangeGiveANarrowProfile()
    {
        ColorProfile narrow = ColorProfile.FromCodePoints(NarrowSrgb)!;
        Assert.True(narrow.IsNarrowRange);
        Assert.False(ColorProfile.Srgb.IsNarrowRange);
        Assert.False(narrow.IsEquivalentTo(ColorProfile.Srgb));
        Assert.Equal(NarrowSrgb, narrow.ToCodePoints());

        // An ICC profile written for it says so too.
        ColorProfile read = ColorProfile.FromIcc(narrow.ToIcc());
        Assert.True(read.IsNarrowRange);
        Assert.True(read.IsEquivalentTo(narrow));
    }

    [Fact]
    public void ConversionExpandsEightBitSamples()
    {
        using Raster<Rgb8> source = BlackGrayWhite();
        using Raster<Rgb8> converted = source.ConvertColor<Rgb8>(ColorProfile.Srgb);
        Assert.Equal(new Rgb8(0, 0, 0), converted.Row(0)[0]);
        Assert.Equal(new Rgb8(128, 128, 128), converted.Row(0)[1]);
        Assert.Equal(new Rgb8(255, 255, 255), converted.Row(0)[2]);
        Assert.Null(converted.Metadata.CodePoints);

        // Converted again, the samples are not expanded again.
        using Raster<Rgb8> again = converted.ConvertColor<Rgb8>(ColorProfile.Srgb);
        Assert.Equal(converted.Row(0).ToArray(), again.Row(0).ToArray());

        // In place, too.
        source.Apply(ops => ops.ConvertColor(ColorProfile.Srgb), TestContext.Current.CancellationToken);
        Assert.Equal(converted.Row(0).ToArray(), source.Row(0).ToArray());
        Assert.Null(source.Metadata.CodePoints);
    }

    [Fact]
    public void ConversionExpandsSixteenBitSamples()
    {
        using Raster<Rgb16> source = Row(NarrowSrgb, new Rgb16(4096, 4096, 4096), new Rgb16(60160, 60160, 60160));
        using Raster<Rgb16> converted = source.ConvertColor<Rgb16>(ColorProfile.Srgb);
        Assert.Equal(new Rgb16(0, 0, 0), converted.Row(0)[0]);
        Assert.Equal(new Rgb16(65535, 65535, 65535), converted.Row(0)[1]);
    }

    [Fact]
    public void ConversionIntoANarrowProfileCompresses()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(2, 1);
        source.Row(0)[1] = new Rgb8(255, 255, 255);
        using Raster<Rgb8> narrow = source.ConvertColor<Rgb8>(ColorProfile.FromCodePoints(NarrowSrgb)!);
        Assert.Equal(new Rgb8(16, 16, 16), narrow.Row(0)[0]);
        Assert.Equal(new Rgb8(235, 235, 235), narrow.Row(0)[1]);
        Assert.Equal(NarrowSrgb, narrow.Metadata.CodePoints);
    }

    [Fact]
    public void BetweenTheSameNarrowEncodingsNothingChanges()
    {
        using Raster<Rgb8> source = Row(NarrowSrgb, new Rgb8(0, 8, 255), new Rgb8(16, 126, 235));
        using Raster<Rgb8> same = source.ConvertColor<Rgb8>(ColorProfile.FromCodePoints(NarrowSrgb)!);
        Assert.Equal(source.Row(0).ToArray(), same.Row(0).ToArray());

        // At another depth the codes are the same levels of the new depth.
        using Raster<Rgb16> wide = source.ConvertColor<Rgb16>(ColorProfile.FromCodePoints(NarrowSrgb)!);
        Assert.Equal(new Rgb16(4096, 32256, 60160), wide.Row(0)[1]);
    }

    [Fact]
    public void FloatValuesAreExpandedAsSixteenBitOnes()
    {
        ColorTransform transform = ColorTransform.Create(ColorProfile.FromCodePoints(NarrowSrgb)!, ColorProfile.Srgb);
        Assert.False(transform.IsIdentity);
        float[] converted = new float[3];
        float[] levels = [4096 / 65535f, 60160 / 65535f, 32128 / 65535f];
        transform.Apply(levels.AsSpan(), converted.AsSpan());
        Assert.Equal(0f, converted[0], 1e-5f);
        Assert.Equal(1f, converted[1], 1e-5f);
        Assert.Equal(0.5f, converted[2], 1e-5f);
    }

    [Fact]
    public void GrayPixelsOfANarrowEncodingAreExpanded()
    {
        using Raster<Gray8> source = Row(NarrowSrgb, new Gray8(16), new Gray8(235));
        using Raster<Gray8> converted = source.ConvertColor<Gray8>(ColorProfile.Srgb);
        Assert.Equal(new Gray8(0), converted.Row(0)[0]);
        Assert.Equal(new Gray8(255), converted.Row(0)[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PngAndJpegXlKeepTheSamplesAndTheRange(bool jxl)
    {
        using Raster<Rgb8> source = BlackGrayWhite();
        using MemoryStream file = new();
        if (jxl)
        {
            source.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true });
        }
        else
        {
            source.Save(file, PngFormat.Info);
        }

        file.Position = 0;
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.Equal(source.Row(0).ToArray(), loaded.Row(0).ToArray());
        Assert.True(loaded.Metadata.GetColorProfile().IsNarrowRange);
    }

    [Fact]
    public void ExrOfNarrowLinearSamplesHoldsTheExpandedLight()
    {
        using Raster<Rgb16> source = Row(new ColorCodePoints(1, 8, 0, false), new Rgb16(4096, 4096, 4096), new Rgb16(60160, 60160, 60160));
        using MemoryStream file = new();
        source.Save(file, ExrFormat.Info);
        file.Position = 0;
        using Raster<RgbF32> loaded = Raster.Load<RgbF32>(file);
        Assert.Equal(0f, loaded.Row(0)[0].R, 1e-4f);
        Assert.Equal(1f, loaded.Row(0)[1].R, 1e-4f);
    }

    [Fact]
    public void GrayPixelsConvertedIntoANarrowIccProfileStaySaidToBeNarrow()
    {
        ColorProfile target = ColorProfile.FromIcc(ColorProfile.FromCodePoints(NarrowSrgb)!.ToIcc());
        using Raster<Gray8> source = Raster.Create<Gray8>(1, 1);
        using Raster<Gray8> converted = source.ConvertColor<Gray8>(target);
        Assert.Equal(new Gray8(16), converted.Row(0)[0]);
        Assert.True(converted.Metadata.GetColorProfile().IsNarrowRange);
    }

    [Fact]
    public void LossyJpegXlKeepsTheColors()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(16, 16);
        for (int y = 0; y < 16; y++)
        {
            source.Row(y).Fill(new Rgb8(126, 126, 126));
        }

        source.Metadata.CodePoints = NarrowSrgb;
        using MemoryStream file = new();
        source.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = false });
        file.Position = 0;
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        using Raster<Rgb8> shown = loaded.ConvertColor<Rgb8>(ColorProfile.Srgb);
        Assert.InRange(shown.Row(8)[8].G, 127, 129); // 126 of the narrow range is 128 of the full one
    }

    [Fact]
    public void GainMapOfANarrowHdrImageSeesItsBlackAsBlack()
    {
        // PQ black and about 1,000 cd/m2, at narrow and at full range: the same picture, so the same rendition.
        using Raster<Rgb16> narrow = Row(NarrowPq, new Rgb16(4096, 4096, 4096), new Rgb16(46221, 46221, 46221));
        using Raster<Rgb16> full = Row(ColorCodePoints.Rec2100Pq, new Rgb16(0, 0, 0), new Rgb16(49241, 49241, 49241));
        using Raster<Rgb8> fromNarrow = GainMap.Encode(narrow, null, GainMapOptions.Default).Base;
        using Raster<Rgb8> fromFull = GainMap.Encode(full, null, GainMapOptions.Default).Base;
        Assert.Equal(fromFull.Row(0)[0], fromNarrow.Row(0)[0]);
        Assert.InRange(fromNarrow.Row(0)[1].G - fromFull.Row(0)[1].G, -1, 1);
    }

    [Fact]
    public void GainMapAppliesToANarrowBaseAsToItsFullRangeCopy()
    {
        using Raster<Rgb8> map = Raster.Create<Rgb8>(1, 1);
        map.Row(0)[0] = new Rgb8(255, 255, 255);
        GainMap gain = new(new GainMapInfo { GainMapMax = new(1), OffsetSdr = new(0), OffsetHdr = new(0) }, map);
        using Raster<Rgb8> source = BlackGrayWhite();
        using Raster<RgbaF16> hdr = gain.Apply(source);
        Assert.Equal(0f, (float)hdr.Row(0)[0].R, 1e-4f);
        Assert.Equal(2f, (float)hdr.Row(0)[2].R, 1e-2f);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(11)]
    [InlineData(22)]
    public void NarrowRangeIsKeptForEveryNamedPrimaries(byte primaries)
    {
        ColorProfile narrow = ColorProfile.FromCodePoints(new ColorCodePoints(primaries, 6, 0, false))!;

        Assert.Equal(new ColorCodePoints(primaries, 1, 0, false), narrow.ToCodePoints());
        Assert.True(ColorProfile.FromIcc(narrow.ToIcc()).IsNarrowRange);

        using Raster<Rgb8> raster = Row(NarrowSrgb, new Rgb8(16, 16, 16), new Rgb8(235, 235, 235));
        raster.ConvertColor<Rgb8>(narrow);
        Assert.True(raster.Metadata.GetColorProfile().IsNarrowRange);
    }
}
