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

        // Probe reads the headers only.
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

    [Fact]
    public void Components()
    {
        using SampleFiles files = new();

        #region jpegxr-options
        // Color (the default) makes gray, RGB or CMYK pixels; Raw returns the channels as the file stores them.
        using Raster stored = Raster.Load("photo.jxr", options: new JpegXrReaderOptions { Components = JpegXrComponents.Raw });
        #endregion

        Assert.Equal(Rgb8.Layout, stored.Layout);
    }
}
