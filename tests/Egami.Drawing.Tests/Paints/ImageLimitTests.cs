using System.Numerics;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Paints;

/// <summary>Cached picture images, images on canvases without alpha, box sampling and mip levels.</summary>
public class ImageLimitTests
{
    private static readonly SolidPaint Black = new(new Rgba8(0, 0, 0, 255));

    [Theory]
    [InlineData(10000, 100)]
    [InlineData(10.5f, 10.5f)]
    public void ACachedPictureCoversExactlyItsBounds(float width, float height)
    {
        Picture picture = Record(new RectF(0, 0, width, height), c => c.FillRect(new RectF(width - 1, 0, 1, height), Black));

        Assert.Equal(new RectF(0, 0, width, height), picture.CachedImage(1).Destination);
    }

    [Fact]
    public void APictureTooLargeToKeepIsReplayed()
    {
        Picture picture = Loaded(Record(new RectF(0, 0, 1000, 1000), c => c.FillRect(new RectF(2, 2, 5, 5), Black)), maxTotalBytes: 8 << 20);

        Assert.Null(picture.CachedImage(1).Image);

        using Raster<Rgba8> image = Raster.Create(16, 16, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawPicture(picture, cacheAsImage: true);
        }

        Assert.Equal(Rgba8.Black, image.GetPixel(4, 4));
        Assert.Equal(Rgba8.White, image.GetPixel(9, 9));
    }

    [Fact]
    public void ThePicturesOfOneFileShareWhatTheyMayKeep()
    {
        PictureRecorder outer = new(new RectF(0, 0, 600, 600));
        outer.DrawPicture(Record(new RectF(0, 0, 600, 600), c => c.FillRect(new RectF(0, 0, 1, 1), Black)));
        outer.DrawPicture(Record(new RectF(0, 0, 600, 600), c => c.FillRect(new RectF(1, 1, 1, 1), Black)));

        // Half of 16 MiB holds one 600 × 600 float image (5.5 MiB), not two.
        Picture loaded = Loaded(outer.Finish(), maxTotalBytes: 16 << 20);
        Picture[] inner = [.. loaded.Calls.ToArray().OfType<Recording.DrawPictureCall>().Select(c => c.Picture)];

        Assert.NotNull(inner[0].CachedImage(1).Image);
        Assert.Null(inner[1].CachedImage(1).Image);
    }

    [Fact]
    public void APicturePatternTooLargeToKeepIsDrawnCoarser()
    {
        Picture picture = Loaded(Record(new RectF(0, 0, 2000, 2000), c => c.FillRect(new RectF(0, 0, 1000, 2000), Black)), maxTotalBytes: 8 << 20);
        using Raster<Rgba8> image = Raster.Create(32, 32, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.Scale(0.5f);
            canvas.FillRect(new RectF(0, 0, 64, 64), new PicturePaint(picture));
        }

        Assert.Equal(Rgba8.Black, image.GetPixel(10, 10));
    }

    [Fact]
    public void APicturePatternScaledPastFiniteNumbersDoesNotThrow()
    {
        Picture picture = Record(new RectF(0, 0, 10, 10), c => c.FillRect(new RectF(0, 0, 5, 10), Black));
        using Raster<Rgba8> image = Raster.Create(8, 8, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();

        canvas.FillRect(new RectF(0, 0, 8, 8), new PicturePaint(picture) { LocalMatrix = Matrix3x2.CreateScale(1e30f) });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2.5f)]
    public void TransparentImagesStayTransparentOnCanvasesWithoutAlpha(float scale)
    {
        OnWhite(new Rgb8(255, 255, 255), new Rgb8(255, 127, 127), scale);
        OnWhite(new Bgr8(255, 255, 255), new Bgr8(127, 127, 255), scale);
        OnWhite(new Rgb16(65535, 65535, 65535), new Rgb16(65535, 32639, 32639), scale);
        OnWhite(new Gray8(255), default, scale);
    }

    private static void OnWhite<TPixel>(TPixel white, TPixel half, float scale)
        where TPixel : unmanaged, IPixelType<TPixel>, IEquatable<TPixel>
    {
        using Raster<Rgba8> clear = Raster.Create(4, 4, new Rgba8(0, 0, 0, 0));
        using Raster<Rgba8> red = Raster.Create(4, 4, new Rgba8(255, 0, 0, 128));
        using Raster<TPixel> image = Raster.Create(24, 24, white);
        using (RasterCanvas<TPixel> canvas = image.CreateCanvas())
        {
            canvas.DrawImage(clear, new RectF(1, 1, 4 * scale, 4 * scale));
            canvas.DrawImage(red, new RectF(12, 12, 4 * scale, 4 * scale));
        }

        Assert.Equal(white, image.GetPixel(3, 3));
        if (!half.Equals(default))
        {
            Assert.Equal(half, image.GetPixel(14, 14));
        }
        else
        {
            Assert.NotEqual(white, image.GetPixel(14, 14));
        }
    }

    [Fact]
    public void NestedOutlinesFillWithGdiPlusAntialiasing()
    {
        Path nested = new PathBuilder()
            .AddRect(new RectF(0, 0, 80, 80)).AddRect(new RectF(10, 10, 60, 60)).AddRect(new RectF(20, 20, 40, 40))
            .ToPath();
        using Raster<Rgba8> image = Raster.Create(90, 90, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas(new CanvasOptions { Antialiasing = Antialiasing.GdiPlus }))
        {
            canvas.FillPath(nested, Black);
        }

        Assert.Equal(Rgba8.Black, image.GetPixel(5, 40));
        Assert.Equal(Rgba8.Black, image.GetPixel(15, 40));
        Assert.Equal(Rgba8.Black, image.GetPixel(40, 40));
        Assert.Equal(Rgba8.White, image.GetPixel(85, 40));
    }

    [Theory]
    [InlineData(1f, 0.5f)]
    [InlineData(1.5f, 0f)]
    public void BoxSamplingKeepsPixelsWhoseCenterIsOnATexelBoundary(float scale, float shift)
    {
        using Raster<Rgba8> source = Raster.Create(8, 8, Rgba8.Black);
        ImagePaint paint = new(source, TileMode.Clamp, TileMode.Clamp, new SamplingOptions { Filter = ResampleFilter.Box })
        {
            LocalMatrix = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(shift, shift),
        };
        using Raster<Rgba8> image = Raster.Create(8, 8, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.FillRect(new RectF(0, 0, 8, 8), paint);
        }

        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                Assert.Equal(Rgba8.Black, image.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void SpritesOfMixedScaleShareTheMipLevels()
    {
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };
        using Raster<Rgba8> sheet = Raster.Create<Rgba8>(512, 512, context);
        using Raster<Rgba8> image = Raster.Create<Rgba8>(256, 256, context);
        SpriteTransform[] transforms = [.. Enumerable.Range(0, 40).Select(i => SpriteTransform.FromRotationScale(i % 2 == 0 ? 0.4f : 0.6f, 0, new Vector2(i, i)))];
        RectF[] sources = [.. Enumerable.Repeat(new RectF(0, 0, 512, 512), 40)];
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();

        long before = GC.GetAllocatedBytesForCurrentThread();
        canvas.DrawAtlas(sheet, transforms, sources);

        // The sheet's two levels in float take 5 MiB; converting them again for every sprite took over 100 MiB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 30_000_000);
    }

    private static Picture Record(RectF bounds, Action<Egami.Drawing.Canvas> draw)
    {
        PictureRecorder recorder = new(bounds);
        draw(recorder);
        return recorder.Finish();
    }

    private static Picture Loaded(Picture picture, long maxTotalBytes)
    {
        using MemoryStream file = new();
        picture.Save(file);
        file.Position = 0;
        return Picture.Load(file, EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = maxTotalBytes } });
    }
}
