using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary><see cref="YuvRaster.Fit"/> and <see cref="YuvRaster.FitSize"/>.</summary>
public class YuvFitTests
{
    [Theory]
    [InlineData(1920, 1080, 640, 640, true)]
    [InlineData(1080, 1920, 1280, 720, true)]
    [InlineData(333, 77, 100, 100, true)]
    [InlineData(77, 333, 100, 100, true)]
    [InlineData(320, 240, 1280, 720, true)]
    [InlineData(320, 240, 1280, 720, false)]
    [InlineData(3000, 7, 50, 50, true)]
    [InlineData(1, 1, 9, 5, true)]
    public void TheSizeIsTheRasterFitsSize(int sourceWidth, int sourceHeight, int width, int height, bool enlarge)
    {
        using Raster<Gray8> gray = Raster.Create<Gray8>(sourceWidth, sourceHeight);
        using Raster fitted = gray.Derive(ops => ops.Fit(width, height, enlarge: enlarge), TestContext.Current.CancellationToken);
        Assert.Equal(new Size(fitted.Width, fitted.Height), YuvRaster.FitSize(new Size(sourceWidth, sourceHeight), width, height, enlarge));
    }

    [Theory]
    [InlineData(1920, 1080, 640, 640, true, 2, 640, 360)]
    [InlineData(1080, 1920, 1280, 720, true, 2, 406, 720)]
    [InlineData(1080, 1920, 1280, 720, true, 16, 400, 720)]
    [InlineData(321, 241, 1280, 720, false, 2, 320, 240)]
    [InlineData(320, 240, 1280, 720, false, 16, 320, 240)]
    [InlineData(1000, 3, 101, 101, true, 2, 100, 2)]
    [InlineData(1, 1, 9, 5, false, 4, 4, 4)]
    [InlineData(1279, 719, 1280, 720, true, 8, 1280, 720)]
    public void SidesAreMultiplesInsideTheBox(int sourceWidth, int sourceHeight, int width, int height, bool enlarge, int divisibleBy, int expectedWidth, int expectedHeight)
    {
        Size size = YuvRaster.FitSize(new Size(sourceWidth, sourceHeight), width, height, enlarge, divisibleBy);
        Assert.Equal(new Size(expectedWidth, expectedHeight), size);
        Assert.Equal(0, size.Width % divisibleBy);
        Assert.Equal(0, size.Height % divisibleBy);
        Assert.InRange(size.Width, divisibleBy, width);
        Assert.InRange(size.Height, divisibleBy, height);
    }

    [Fact]
    public void FitResizesThePlanesOrCopiesThemExactly()
    {
        using YuvRaster<ushort> yuv = YuvRaster.Create(301, 170, ChromaFormat.Yuv420, 10, YuvColor.Bt2020Limited, alpha: true);
        YuvConversionTests.Fill(yuv, new Random(5));
        using YuvRaster<ushort> fitted = yuv.Fit(128, 128, ResampleFilter.Lanczos3, divisibleBy: 2);
        using YuvRaster<ushort> resized = yuv.Resize(128, 72, ResampleFilter.Lanczos3);
        Assert.Equal((128, 72), (fitted.Width, fitted.Height));
        Assert.True(Same(fitted, resized));

        // Already inside the box and on the multiple: an exact copy.
        using YuvRaster<ushort> kept = yuv.Fit(1000, 1000, enlarge: false);
        Assert.True(Same(kept, yuv));
        Assert.NotSame(kept, yuv);

        // The base class fits the same way.
        YuvRaster untyped = yuv;
        using YuvRaster again = untyped.Fit(128, 128, ResampleFilter.Lanczos3, divisibleBy: 2);
        Assert.True(Same((YuvRaster<ushort>)again, resized));
    }

    [Fact]
    public void BadArgumentsThrow()
    {
        using YuvRaster<byte> yuv = YuvRaster.Create(16, 16, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        Assert.Throws<ArgumentOutOfRangeException>(() => yuv.Fit(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => yuv.Fit(10, 10, divisibleBy: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => yuv.Fit(10, 3, divisibleBy: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => YuvRaster.FitSize(new Size(0, 10), 10, 10));
    }

    private static bool Same(YuvRaster<ushort> a, YuvRaster<ushort> b)
    {
        return (a.Width, a.Height) == (b.Width, b.Height) && Planes(a.Y, b.Y) && Planes(a.U, b.U) && Planes(a.V, b.V) && Planes(a.A, b.A);

        static bool Planes(YuvPlane<ushort>? x, YuvPlane<ushort>? y)
        {
            for (int row = 0; x is not null && row < x.Height; row++)
            {
                if (!x.Row(row).SequenceEqual(y!.Row(row)))
                {
                    return false;
                }
            }

            return (x is null) == (y is null);
        }
    }
}
