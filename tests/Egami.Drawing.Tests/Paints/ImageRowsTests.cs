using System.Numerics;

using Egami.Drawing.Rasterization;
using Egami.Drawing.Shading;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Paints;

/// <summary>
/// An image paint that reads its image's rows as it shades them, instead of converting the whole image first, gives the same pixels,
/// and does so only when the image is not the pixels being drawn.
/// </summary>
public class ImageRowsTests
{
    public static TheoryData<ResampleFilter, TileMode, ColorSpace> Cases()
    {
        TheoryData<ResampleFilter, TileMode, ColorSpace> data = [];
        foreach (ResampleFilter filter in Enum.GetValues<ResampleFilter>())
        {
            data.Add(filter, TileMode.Clamp, ColorSpace.Encoded);
            data.Add(filter, TileMode.Decal, ColorSpace.Encoded);
        }

        data.Add(ResampleFilter.GdiPlusBilinear, TileMode.Repeat, ColorSpace.Linear);
        data.Add(ResampleFilter.Lanczos3, TileMode.Mirror, ColorSpace.Linear);
        data.Add(ResampleFilter.GdiPlusHighQualityBicubic, TileMode.Mirror, ColorSpace.Encoded);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void RowsShadeAsTheConvertedImage(ResampleFilter filter, TileMode tile, ColorSpace colorSpace)
    {
        using Raster<Rgba8> source = Noise(150, 120);
        using Raster<PremulRgba8> pixels = Raster.Create<PremulRgba8>(300, 200);
        using RasterTarget<PremulRgba8> target = new(pixels.Frames[0].Plane);
        ImagePaint paint = new(source, tile, tile, new SamplingOptions { Filter = filter, ColorSpace = colorSpace });

        // Enlarged and flipped, and shrunk; rows are shaded in a shuffled order, past the image, in runs up to one chunk (the longest a shader is given).
        Matrix3x2[] mappings = [Matrix3x2.CreateScale(-0.61f, 0.47f) * Matrix3x2.CreateTranslation(140.3f, -9.6f), Matrix3x2.CreateScale(1.7f, 1.3f) * Matrix3x2.CreateTranslation(-20.2f, 3.1f)];
        int[] rows = [.. Enumerable.Range(-10, 220).OrderBy(y => (y * 7919) % 220)];
        foreach (Matrix3x2 inverse in mappings)
        {
            ImageShader converted = ImageShader.Create(paint, inverse);
            ImageShader read = ImageShader.Create(paint, inverse, target);
            Assert.False(converted.ReadsInPlace);
            Assert.True(read.ReadsInPlace);
            foreach (int y in rows)
            {
                foreach (int length in new[] { 37, Shader.Chunk })
                {
                    PremulRgbaF32[] expected = new PremulRgbaF32[length], actual = new PremulRgbaF32[length];
                    converted.Shade(y, -17, expected);
                    read.Shade(y, -17, actual);
                    Assert.Equal(expected, actual);
                }
            }
        }
    }

    [Fact]
    public void AnImageIsConvertedWhenItIsThePixelsDrawn()
    {
        using Raster<Rgba8> source = Noise(150, 120);
        using RasterTarget<Rgba8> itself = new(source.Frames[0].Plane);
        using Raster<Rgba8> other = Raster.Create<Rgba8>(150, 120);
        using RasterTarget<Rgba8> elsewhere = new(other.Frames[0].Plane);
        ImagePaint paint = new(source, sampling: new SamplingOptions { Filter = ResampleFilter.GdiPlusBilinear });
        Matrix3x2 inverse = Matrix3x2.CreateScale(0.5f);
        Assert.False(ImageShader.Create(paint, inverse, itself).ReadsInPlace);
        Assert.True(ImageShader.Create(paint, inverse, elsewhere).ReadsInPlace);
    }

    [Fact]
    public void DrawingAnImageOntoItselfReadsWhatTheDrawStartedWith()
    {
        using Raster<Rgba8> drawn = Noise(150, 120);
        using Raster<Rgba8> copy = Noise(150, 120);
        static Paint Shrunk(Raster image) => new ImagePaint(image, sampling: new SamplingOptions { Filter = ResampleFilter.GdiPlusBicubic })
        {
            LocalMatrix = Matrix3x2.CreateScale(0.8f, 0.9f) * Matrix3x2.CreateTranslation(5, 3),
        };

        using (RasterCanvas<Rgba8> canvas = drawn.CreateCanvas())
        {
            canvas.FillRect(new RectF(0, 0, 150, 120), Shrunk(drawn));
        }

        using Raster<Rgba8> expected = Noise(150, 120);
        using (RasterCanvas<Rgba8> canvas = expected.CreateCanvas())
        {
            canvas.FillRect(new RectF(0, 0, 150, 120), Shrunk(copy));
        }

        for (int y = 0; y < 120; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(drawn.Row(y)), $"row {y}");
        }
    }

    [Theory]
    [InlineData(TileMode.Clamp)]
    [InlineData(TileMode.Decal)]
    [InlineData(TileMode.Repeat)]
    [InlineData(TileMode.Mirror)]
    public void RowsCopyAsTheConvertedImage(TileMode tile)
    {
        using Raster<Rgba8> same = Noise(150, 120);
        using Raster<PremulBgra8> other = same.As<PremulBgra8>();
        using Raster<RgbaF32> large = Noise(1100, 1000).As<RgbaF32>();
        foreach (Raster source in new Raster[] { same, other, large })
        {
            using Raster<Rgba8> pixels = Raster.Create<Rgba8>(1, 1);
            using RasterTarget<Rgba8> target = new(pixels.Frames[0].Plane);
            ImagePaint paint = new(source, tile, tile);
            Matrix3x2 inverse = Matrix3x2.CreateTranslation(-40, 7);
            ImageCopyShader<Rgba8> converted = new(paint, inverse);
            ImageCopyShader<Rgba8> read = new(paint, inverse, target);
            foreach (int y in new[] { -130, -8, 0, 57, 119, 250, 1004 })
            {
                Rgba8[] expected = new Rgba8[2500], actual = new Rgba8[2500];
                converted.Shade(y, -700, expected);
                read.Shade(y, -700, actual);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData(1, TileMode.Repeat)]
    [InlineData(1, TileMode.Clamp)]
    [InlineData(0.9f, TileMode.Repeat)]
    public void ASmallFillDoesNotCopyALargeImage(float scale, TileMode tile)
    {
        using Raster<Rgba8> source = Raster.Create(1024, 1024, new Rgba8(10, 20, 30, 255));
        ImagePaint paint = new(source, tile, tile) { LocalMatrix = Matrix3x2.CreateScale(scale) };
        Assert.InRange(AllocatedByASmallFill(paint), 0, 1 << 20);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public void FillsAfterTheFirstDoNotConvertThePictureTileAgain(float degrees)
    {
        PictureRecorder recorder = new(new RectF(0, 0, 1, 1));
        recorder.FillRect(new RectF(0, 0, 0.5f, 0.5f), new Rgba8(200, 20, 30, 255));
        PicturePaint paint = new(recorder.Finish())
        {
            LocalMatrix = Matrix3x2.CreateScale(1024) * Matrix3x2.CreateRotation(float.DegreesToRadians(degrees)),
        };

        Assert.InRange(AllocatedByASmallFill(paint), 0, 1 << 20);
    }

    [Fact]
    public void KeptTexelsDoNotTakeTheRoomOfAnotherPicturesRendering()
    {
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 80 << 20 } };
        PictureCacheBudget budget = new(context);
        RectF area = new(0, 0, 1, 1);
        Picture first = new(area, [], context, budget), second = new(area, [], context, budget);
        Raster<RgbaF32> tile = first.Cached(area, 1024, 1024)!;
        Assert.NotNull(first.TileTexels(tile, 0, ColorSpace.Encoded));
        Assert.NotNull(second.Cached(area, 1024, 1024));
    }

    [Fact]
    public void DroppedRenderingsGiveBackTheRoomOfTheirTexels()
    {
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 80 << 20 } };
        RectF area = new(0, 0, 1, 1);
        Picture picture = new(area, [], context, new PictureCacheBudget(context));
        Assert.NotNull(picture.TileTexels(picture.Cached(area, 1024, 1024)!, 0, ColorSpace.Encoded));

        // A rendering that does not fit beside the first drops what is kept.
        Assert.NotNull(picture.Cached(area, 2048, 1024));
        Assert.NotNull(picture.TileTexels(picture.Cached(area, 1024, 1024)!, 0, ColorSpace.Encoded));
    }

    // What the second of two small fills allocates on this thread.
    private static long AllocatedByASmallFill(Paint paint)
    {
        using Raster<Rgba8> drawn = Raster.Create<Rgba8>(64, 64);
        using RasterCanvas<Rgba8> canvas = drawn.CreateCanvas();
        canvas.FillRect(new RectF(5, 5, 10, 10), paint);
        long before = GC.GetAllocatedBytesForCurrentThread();
        canvas.FillRect(new RectF(5, 5, 10, 10), paint);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static Raster<Rgba8> Noise(int width, int height)
    {
        Random random = new(11);
        Raster<Rgba8> raster = Raster.Create(width, height, Rgba8.Transparent);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            }
        }

        return raster;
    }
}
