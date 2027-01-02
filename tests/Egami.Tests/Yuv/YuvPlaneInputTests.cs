using Egami.Colors;
using Egami.Formats.Avif;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary>What plane operations keep: chroma position, alpha, metadata and writer options.</summary>
public class YuvPlaneInputTests
{
    [Fact]
    public void JpegBackgroundFillsTransparentPixels()
    {
        using Raster<Rgba8> clear = Raster.Create(16, 16, new Rgba8(0, 0, 0, 0));
        using YuvRaster<byte> planes = YuvRaster.FromRaster(clear, ChromaFormat.Yuv420, YuvColor.Jpeg, alpha: true);
        using MemoryStream file = new();
        planes.Save(file, JpegFormat.Info, new JpegWriterOptions { Background = Rgba8.White });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file.ToArray());
        Assert.True(back.Row(8)[8].R > 250);
    }

    [Fact]
    public void ToneMapKeepsAlphaAndDropsTheHdrDescriptions()
    {
        using YuvRaster<ushort> hdr = YuvRaster.Create(8, 8, ChromaFormat.Yuv444, 10, YuvColor.Bt709Limited, alpha: true);
        for (int y = 0; y < 8; y++)
        {
            hdr.Y.Row(y).Fill(500);
            hdr.U!.Row(y).Fill(512);
            hdr.V!.Row(y).Fill(512);
            hdr.A!.Row(y).Fill(y < 4 ? (ushort)0 : (ushort)1023);
        }

        using Raster<Gray8> map = Raster.Create(8, 8, new Gray8(128));
        hdr.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        hdr.Metadata.IccProfile = ColorProfile.Rec2100Pq.ToIcc();
        using YuvRaster<byte> sdr = hdr.ToneMap(new ColorCodePoints(9, 16, 9, false));
        Assert.Equal(0, sdr.A!.Row(0)[0]);
        Assert.Equal(255, sdr.A!.Row(7)[7]);
        Assert.Null(sdr.Metadata.GainMap);
        Assert.True(sdr.Metadata.IccProfile.IsEmpty);
        Assert.Equal(new ColorCodePoints(1, 13, 1, false), sdr.Metadata.CodePoints);
    }

    [Fact]
    public void ToneMapReadsIdentityPlanesAsGbr()
    {
        using YuvRaster<byte> gbr = YuvRaster.Create(8, 8, ChromaFormat.Yuv444, new YuvColor(YuvMatrix.Identity, YuvRange.Full, ChromaSiting.Center));
        for (int y = 0; y < 8; y++)
        {
            gbr.Y.Row(y).Fill(128);
            gbr.U!.Row(y).Fill(128);
            gbr.V!.Row(y).Fill(128);
        }

        using YuvRaster<byte> sdr = gbr.ToneMap(new ColorCodePoints(1, 13, 0, true));
        using Raster<Rgb8> back = sdr.ToRaster<Rgb8>();
        Rgb8 gray = back.Row(4)[4];
        Assert.InRange(gray.R, 126, 130);
        Assert.InRange(gray.G, 126, 130);
        Assert.InRange(gray.B, 126, 130);
    }

    [Fact]
    public void CropAndResizeMoveTheGainMapAndSubject()
    {
        using YuvRaster<byte> planes = YuvRaster.Create(32, 16, ChromaFormat.Yuv420, YuvColor.Jpeg);
        using Raster<Gray8> map = Raster.Create(32, 16, new Gray8(10));
        planes.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        planes.Metadata.Exif = new ExifData();
        ExifKey subject = new(0xA214, ExifIfd.Exif);
        planes.Metadata.Exif.Set(subject, ExifType.Short, [20, 0, 8, 0]);
        using YuvRaster<byte> right = planes.Crop(new Rect(16, 0, 16, 16));
        Assert.Equal(16, right.Metadata.GainMap!.Width);
        Assert.True(right.Metadata.Exif!.TryGet(subject, out ExifEntry? entry));
        Assert.Equal(4, entry.AsInteger(0));
        using YuvRaster<byte> small = planes.Resize(16, 8);
        Assert.True(small.Metadata.Exif!.TryGet(subject, out ExifEntry? moved));
        Assert.InRange(moved.AsInteger(0), 9, 10);
    }

    [Fact]
    public void AvifGridTileSizeIsHonoredForPlanes()
    {
        using YuvRaster<byte> planes = YuvRaster.Create(128, 128, ChromaFormat.Yuv420, YuvColor.Jpeg);
        using MemoryStream file = new();
        planes.Save(file, AvifFormat.Info, new AvifWriterOptions { GridTileSize = new Size(64, 64), Effort = 0 });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file.ToArray());
        AvifDetails details = Assert.IsType<AvifDetails>(back.Metadata.FormatDetails);
        Assert.Equal((2, 2), (details.GridColumns, details.GridRows));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AvifGainMapNamesTheAlternatePrimaries(bool fromPlanes)
    {
        using Raster<Rgb8> picture = Raster.Create(32, 32, new Rgb8(100, 120, 140));
        using Raster<Gray8> map = Raster.Create(32, 32, new Gray8(128));
        picture.Metadata.GainMap = new GainMap(new GainMapInfo { UseBaseColorSpace = false, AlternateProfile = ColorProfile.DisplayP3, HdrCapacityMax = 2 }, map);
        using MemoryStream file = new();
        if (fromPlanes)
        {
            using YuvRaster<byte> planes = YuvRaster.FromRaster(picture, ChromaFormat.Yuv420, YuvColor.Jpeg);
            planes.Save(file, AvifFormat.Info, new AvifWriterOptions { Effort = 0 });
        }
        else
        {
            picture.Save(file, AvifFormat.Info, new AvifWriterOptions { Effort = 0 });
        }

        using Raster<Rgb8> back = Raster.Load<Rgb8>(file.ToArray());
        Assert.Equal(ColorPrimaries.DisplayP3, back.Metadata.GainMap!.Info.AlternateProfile!.Primaries);
    }

    private static YuvRaster<byte> Noise(int spread = 110)
    {
        YuvRaster<byte> planes = YuvRaster.Create(128, 128, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        Random random = new(7);
        for (int y = 0; y < 128; y++)
        {
            foreach (ref byte sample in planes.Y.Row(y))
            {
                sample = (byte)(126 + random.Next(-spread, spread));
            }
        }

        for (int y = 0; y < 64; y++)
        {
            planes.U!.Row(y).Fill(110);
            planes.V!.Row(y).Fill(150);
        }

        return planes;
    }

    private static (AvifDetails Details, int Length) SaveAvif(YuvRaster<byte> planes, AvifWriterOptions options)
    {
        using MemoryStream file = new();
        planes.Save(file, AvifFormat.Info, options);
        using Raster loaded = Raster.Load(file.ToArray());
        return (Assert.IsType<AvifDetails>(loaded.Metadata.FormatDetails), (int)file.Length);
    }

    [Fact]
    public void AvifSavesFromPlanesHonorATargetSize()
    {
        using YuvRaster<byte> planes = Noise();
        int straight = SaveAvif(planes, new AvifWriterOptions { Effort = 0, Quality = 90 }).Length;
        int target = straight / 2;
        (AvifDetails details, int length) = SaveAvif(planes, new AvifWriterOptions { Effort = 0, Quality = 90, TargetSize = target });
        Assert.InRange(length, 1, target);
        Assert.Equal(ChromaFormat.Yuv420, details.Chroma);
    }

    [Fact]
    public void AvifSavesFromPlanesHonorOtherShapes()
    {
        using YuvRaster<byte> planes = Noise();
        Assert.Equal(10, SaveAvif(planes, new AvifWriterOptions { Effort = 0, BitDepth = 10 }).Details.BitDepth);
        Assert.Equal(ChromaFormat.Yuv444, SaveAvif(planes, new AvifWriterOptions { Effort = 0, Chroma = ChromaFormat.Yuv444 }).Details.Chroma);
        Assert.True(SaveAvif(planes, new AvifWriterOptions { Effort = 0, Progressive = true }).Details.IsProgressive);
        Assert.True(SaveAvif(planes, new AvifWriterOptions { Effort = 0, Layers = [new AvifLayer { Quality = 10, Scale = 0.5 }, new AvifLayer { Quality = 60 }] }).Details.IsProgressive);

        // Film grain is measured on flat areas with a little noise.
        using YuvRaster<byte> grainy = Noise(4);
        Assert.True(SaveAvif(grainy, new AvifWriterOptions { Effort = 0, FilmGrainDenoise = 25 }).Details.HasFilmGrain);
    }

    [Fact]
    public void AvifSavesFromPlanesStayStraightWhenTheOptionsAskForTheirShape()
    {
        using YuvRaster<byte> planes = Noise();
        AvifDetails details = SaveAvif(planes, new AvifWriterOptions { Effort = 0, BitDepth = 8, Chroma = ChromaFormat.Yuv420 }).Details;
        Assert.False(details.CodePoints.FullRange);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AvifSavesFromGrayPlanesThroughPixelsStayGray(bool alpha)
    {
        using Raster<GrayAlpha8> source = Raster.Create(32, 32, new GrayAlpha8(120, (byte)(alpha ? 128 : 255)));
        using YuvRaster<byte> planes = YuvRaster.FromRaster(source, ChromaFormat.Yuv400, YuvColor.Jpeg, alpha: alpha);
        using MemoryStream file = new();
        planes.Save(file, AvifFormat.Info, new AvifWriterOptions { Effort = 0, BitDepth = 10 });
        using Raster loaded = Raster.Load(file.ToArray());
        AvifDetails details = Assert.IsType<AvifDetails>(loaded.Metadata.FormatDetails);
        Assert.Equal((ChromaFormat.Yuv400, 10, alpha), (details.Chroma, details.BitDepth, details.HasAlpha));
    }
}
