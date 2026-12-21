using Egami;
using Egami.Formats.Extended.MacGraphics;
using Egami.Pixels;

using Xunit;

namespace Egami.Formats.Extended.Tests.Pict;

public sealed class RgbaBitmapTests
{
    [Fact]
    public void AsRaster_shares_the_bitmaps_pixels()
    {
        var bitmap = new RgbaBitmap(3, 2);
        bitmap[2, 1] = new RgbaColor(10, 20, 30, 40);

        using (Raster<Rgba8> raster = bitmap.AsRaster())
        {
            Assert.Equal((3, 2), (raster.Width, raster.Height));
            Assert.Equal(new Rgba8(10, 20, 30, 40), raster.Row(1)[2]);

            raster.Row(0)[1] = new Rgba8(1, 2, 3, 4);
        }

        // Written through the raster, and still there once it is disposed.
        Assert.Equal(new RgbaColor(1, 2, 3, 4), bitmap[1, 0]);
        Assert.Equal(new RgbaColor(10, 20, 30, 40), bitmap[2, 1]);
    }

    [Fact]
    public void FromRaster_copies_and_converts_to_rgba()
    {
        using var rgba = Raster.Create(2, 1, new Rgba8(1, 2, 3, 4));
        var copy = RgbaBitmap.FromRaster(rgba);
        rgba.Row(0)[0] = default;
        Assert.Equal(new RgbaColor(1, 2, 3, 4), copy[0, 0]);

        using var rgb = Raster.Create(1, 2, new Rgb8(10, 20, 30));
        var opaque = RgbaBitmap.FromRaster(rgb);
        Assert.Equal((1, 2), (opaque.Width, opaque.Height));
        Assert.Equal(new RgbaColor(10, 20, 30, 255), opaque[0, 1]);
    }
}
