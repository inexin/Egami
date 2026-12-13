using Egami.Formats;
using Egami.Formats.JpegXr;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class JpegXr
{
    [Fact]
    public void Load()
    {
        using SampleFiles files = new();

        #region jpegxr-load
        // JXR, WDP and HDP files are detected like any other format.
        using Raster photo = Raster.Load("photo.jxr");

        // Probe reads the headers only, and tells the pixel format also of the images Egami cannot decode yet.
        RasterInfo info = Raster.Probe("photo.jxr");
        #endregion

        Assert.Equal(Rgb8.Layout, photo.Layout);
        Assert.Equal(photo.Width, info.Width);
    }

    [Fact]
    public void Details()
    {
        using SampleFiles files = new();

        #region jpegxr-details
        using Raster photo = Raster.Load("photo.jxr");
        if (photo.Metadata.FormatDetails is JpegXrDetails details)
        {
            Console.WriteLine($"{details.PixelFormat}, {details.ColorCoding}, overlap {details.Overlap}, {details.TileColumns} x {details.TileRows} tiles");
        }
        #endregion

        Assert.Equal("24bppRGB", ((JpegXrDetails)photo.Metadata.FormatDetails!).PixelFormat);
    }
}
