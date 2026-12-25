using Egami.Colors;
using Egami.Formats;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Tests.Colors;

namespace Egami.Tests.Yuv;

/// <summary>What goes with a YUV picture into an AVIF file.</summary>
public class YuvAvifMetadataTests
{
    private static YuvRaster Loaded()
    {
        using Raster<Rgb8> picture = Raster.Create(32, 32, new Rgb8(200, 100, 50));
        picture.Metadata.IccProfile = File.ReadAllBytes(Path.Combine(IccReferences.Images, "compact", "DisplayP3-v4.icc"));
        picture.Metadata.Exif = new ExifData { Orientation = ImageOrientation.Rotate90 };
        picture.Metadata.Xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"></x:xmpmeta>"u8.ToArray();
        picture.Metadata.Hdr = new HdrMetadata { MaxContentLightLevel = 1000, MaxFrameAverageLightLevel = 400 };
        using MemoryStream jpeg = new();
        picture.Save(jpeg, "jpg");
        YuvRaster yuv = YuvRaster.Load(jpeg.ToArray());
        yuv.Metadata.Hdr = picture.Metadata.Hdr;
        return yuv;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetadataGoesWithTheImageUnlessStripped(bool strip)
    {
        using YuvRaster yuv = Loaded();
        Assert.False(yuv.Metadata.IccProfile.IsEmpty);
        using MemoryStream avif = new();
        yuv.Save(avif, "avif", strip ? new WriterOptions { StripMetadata = true } : null);
        avif.Position = 0;
        using Raster back = Raster.Load(avif);
        Assert.Equal(!strip, back.Metadata.IccProfile.Span.SequenceEqual(yuv.Metadata.IccProfile.Span));
        Assert.Equal(!strip, !back.Metadata.Xmp.IsEmpty);
        Assert.Equal(!strip, back.Metadata.Exif is not null);
        if (!strip)
        {
            Assert.Equal(1000, back.Metadata.Hdr?.MaxContentLightLevel);
        }
    }
}
