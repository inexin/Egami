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
    public void Partial()
    {
        using SampleFiles files = new();

        #region jpegxr-partial
        // The right half at a quarter of the size: only the tiles it touches are parsed, and only their DC and lowpass bands.
        RasterInfo info = Raster.Probe("photo.jxr");
        Rect half = new(info.Width / 2, 0, info.Width - (info.Width / 2), info.Height);
        using Raster preview = Raster.Load("photo.jxr", options: new ReaderOptions { Region = half, MinimumSize = new Size(half.Width / 4, half.Height / 4) });

        // At full size, the highpass band can be left out: softer, and quicker to decode.
        using Raster soft = Raster.Load("photo.jxr", options: new JpegXrReaderOptions { Bands = JpegXrBands.NoHighpass });
        #endregion

        Assert.Equal((half.Width / 4, half.Height / 4), (preview.Width, preview.Height));
        Assert.Equal((info.Width, info.Height), (soft.Width, soft.Height));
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
