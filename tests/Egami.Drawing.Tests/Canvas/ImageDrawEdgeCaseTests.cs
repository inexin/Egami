using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Drawing images that share their target's pixels, parts of images, and pictures at their scale.</summary>
public class ImageDrawEdgeCaseTests
{
    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    public void ARasterDrawsOntoItselfAsItWas(int dx, int dy)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(20, 20);
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                image.Row(y)[x] = new Rgba8((byte)(x * 10), (byte)(y * 10), 0, 255);
            }
        }

        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawImage(image, new Vector2(dx, dy));
        }

        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                (int sx, int sy) = (x >= dx ? x - dx : x, y >= dy ? y - dy : y);
                Assert.Equal(new Rgba8((byte)(sx * 10), (byte)(sy * 10), 0, 255), image.Row(y)[x]);
            }
        }
    }

    [Theory]
    [InlineData(InkDepth.Unorm8)]
    [InlineData(InkDepth.Unorm16)]
    public void AnInkRasterDrawsOntoItselfAsItWas(InkDepth depth)
    {
        using InkRaster raster = new(InkSet.FromProfile(ColorProfile.Fogra39), 8, 64, depth);
        for (int y = 0; y < 64; y++)
        {
            Fill(raster.Plates[3], y, y * 3);
            Fill(raster.Alpha, y, 255);
        }

        using (InkCanvas canvas = new(raster))
        {
            canvas.DrawImage(raster, new RectF(0, 1, 8, 64), new SamplingOptions { Filter = ResampleFilter.Nearest });
        }

        for (int y = 1; y < 64; y++)
        {
            Assert.Equal((y - 1) * 3, Read(raster.Plates[3], y));
        }

        static void Fill(InkPlate plate, int y, int value)
        {
            if (plate.Depth == InkDepth.Unorm8)
            {
                plate.Row8(y).Fill((byte)value);
            }
            else
            {
                plate.Row16(y).Fill((ushort)(value * 257));
            }
        }

        static int Read(InkPlate plate, int y) => plate.Depth == InkDepth.Unorm8 ? plate.Row8(y)[4] : (plate.Row16(y)[4] + 128) / 257;
    }

    [Theory]
    [InlineData(ResampleFilter.Bicubic, false)]
    [InlineData(ResampleFilter.Bilinear, true)]
    public void APartOfAnImageReadsOnlyItsPixelsInAKnockoutLayer(ResampleFilter filter, bool fractional)
    {
        using Raster<Rgba8> atlas = Raster.Create(8, 4, new Rgba8(0, 0, 255, 255));
        for (int y = 0; y < 4; y++)
        {
            atlas.Row(y)[..4].Fill(new Rgba8(255, 0, 0, 255));
        }

        using Raster<Rgba8> image = Raster.Create<Rgba8>(40, 40);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.SaveLayer(new LayerOptions { Knockout = true });
            RectF source = fractional ? new RectF(0.5f, 0, 3.5f, 4) : new RectF(0, 0, 4, 4);
            canvas.DrawImage(atlas, source, new RectF(0, 0, 40, 40), new SamplingOptions { Filter = filter });
            canvas.Restore();
        }

        Assert.Equal(new Rgba8(255, 0, 0, 255), image.Row(20)[39]);
    }

    [Fact]
    public void APictureIsRenderedAtExactlyItsScale()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 10.5f, 10.5f));
        recorder.FillRect(new RectF(5, 0, 5, 10), new SolidPaint(Rgba8.Black));
        Picture picture = recorder.Finish();
        using Raster<Rgba8> image = picture.ToRaster<Rgba8>();
        Assert.Equal(11, image.Width);
        Assert.Equal(0, image.Row(5)[4].A);
        Assert.Equal(255, image.Row(5)[5].A);
        Assert.Equal(255, image.Row(5)[9].A);
        Assert.Equal(0, image.Row(5)[10].A);
    }
}
