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
        Assert.Equal(new ColorCodePoints(1, 13, 1, true), sdr.Metadata.CodePoints);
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
}
