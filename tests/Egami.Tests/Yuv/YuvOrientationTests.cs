using System.Runtime.InteropServices;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary>Quarter turns, flips and AutoOrient on the planes, checked against the raster AutoOrient of each plane.</summary>
public class YuvOrientationTests
{
    public static TheoryData<ChromaFormat, ImageOrientation> ExactCases
    {
        get
        {
            TheoryData<ChromaFormat, ImageOrientation> data = [];
            foreach (ChromaFormat format in new[] { ChromaFormat.Yuv420, ChromaFormat.Yuv444, ChromaFormat.Yuv400, ChromaFormat.Yuv410 })
            {
                foreach (ImageOrientation orientation in Enum.GetValues<ImageOrientation>())
                {
                    data.Add(format, orientation);
                }
            }

            // 4:2:2 and 4:1:1 chroma turns exactly when the picture only flips.
            foreach (ChromaFormat format in new[] { ChromaFormat.Yuv422, ChromaFormat.Yuv411 })
            {
                foreach (ImageOrientation orientation in new[] { ImageOrientation.Normal, ImageOrientation.FlipHorizontal, ImageOrientation.Rotate180, ImageOrientation.FlipVertical })
                {
                    data.Add(format, orientation);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ExactCases))]
    public void EveryPlaneTurnsAsTheRasterAutoOrientDoes(ChromaFormat format, ImageOrientation orientation)
    {
        // Odd sizes larger than one tile, so edges and partial tiles are covered; 4:2:0 and 4:1:0 chroma at an odd luma size
        // still has the turned size, as ceil(h / 2) × ceil(w / 2) both ways.
        using YuvRaster<ushort> yuv = YuvRaster.Create(133, 70, format, 10, YuvColor.Bt2020Limited, alpha: true);
        YuvConversionTests.Fill(yuv, new Random(7));
        using YuvRaster<ushort> turned = yuv.AutoOrient(orientation);
        bool swaps = orientation >= ImageOrientation.Transpose;
        Assert.Equal(swaps ? (70, 133) : (133, 70), (turned.Width, turned.Height));
        Assert.Equal((format, 10, true), (turned.ChromaFormat, turned.BitDepth, turned.HasAlpha));
        Same(yuv.Y, turned.Y, orientation);
        Same(yuv.A!, turned.A!, orientation);
        if (yuv.U is not null)
        {
            Same(yuv.U, turned.U!, orientation);
            Same(yuv.V!, turned.V!, orientation);
        }
    }

    [Theory]
    [InlineData(ChromaFormat.Yuv422, ImageOrientation.Rotate90)]
    [InlineData(ChromaFormat.Yuv422, ImageOrientation.Transpose)]
    [InlineData(ChromaFormat.Yuv411, ImageOrientation.Rotate270)]
    [InlineData(ChromaFormat.Yuv411, ImageOrientation.Transverse)]
    public void SidewaysSubsampledChromaIsResampled(ChromaFormat format, ImageOrientation orientation)
    {
        using YuvRaster<byte> yuv = YuvRaster.Create(96, 40, format, YuvColor.Bt709Limited);
        YuvConversionTests.Fill(yuv, new Random(2));

        // U is flat and V ramps across the picture, so after a quarter turn V must ramp down it.
        for (int y = 0; y < yuv.U!.Height; y++)
        {
            yuv.U.Row(y).Fill(90);
            Span<byte> v = yuv.V!.Row(y);
            for (int x = 0; x < v.Length; x++)
            {
                v[x] = (byte)(40 + (160 * x / (v.Length - 1)));
            }
        }

        using YuvRaster<byte> turned = yuv.AutoOrient(orientation);
        Assert.Equal((40, 96, format), (turned.Width, turned.Height, turned.ChromaFormat));
        Assert.Equal(yuv.U.Width == 48 ? (20, 96) : (10, 96), (turned.U!.Width, turned.U.Height));
        Same(yuv.Y, turned.Y, orientation);
        for (int y = 0; y < turned.U.Height; y++)
        {
            Assert.All(turned.U.Row(y).ToArray(), u => Assert.Equal(90, u));
        }

        // The ramp runs down the turned picture, up or down as the orientation reads the source's columns.
        bool down = orientation is ImageOrientation.Transpose or ImageOrientation.Rotate90;
        int top = turned.V!.Row(0)[turned.V.Width / 2], bottom = turned.V.Row(turned.V.Height - 1)[turned.V.Width / 2];
        Assert.InRange(down ? top : bottom, 38, 44);
        Assert.InRange(down ? bottom : top, 196, 202);
        for (int y = 0; y < turned.V.Height; y++)
        {
            Span<byte> row = turned.V.Row(y);
            Assert.InRange(row[^1] - row[0], -1, 1);
        }
    }

    [Fact]
    public void RotateTurnsClockwiseByMultiplesOf90()
    {
        using YuvRaster<byte> yuv = YuvRaster.Create(37, 22, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        YuvConversionTests.Fill(yuv, new Random(4));
        using YuvRaster<byte> right = yuv.Rotate(90);
        using YuvRaster<byte> rightAgain = yuv.Rotate(-270);
        using YuvRaster<byte> left = yuv.Rotate(270);
        using YuvRaster<byte> half = yuv.Rotate(180);
        using YuvRaster<byte> none = yuv.Rotate(360);
        Assert.True(Equal(right, Oriented(yuv, ImageOrientation.Rotate90)));
        Assert.True(Equal(right, rightAgain));
        Assert.True(Equal(left, Oriented(yuv, ImageOrientation.Rotate270)));
        Assert.True(Equal(half, Oriented(yuv, ImageOrientation.Rotate180)));
        Assert.True(Equal(none, yuv));
        using YuvRaster<byte> mirrored = yuv.FlipHorizontal();
        Assert.True(Equal(mirrored, Oriented(yuv, ImageOrientation.FlipHorizontal)));
        using YuvRaster<byte> upsideDown = yuv.FlipVertical();
        Assert.True(Equal(upsideDown, Oriented(yuv, ImageOrientation.FlipVertical)));
        Assert.Throws<ArgumentException>(() => yuv.Rotate(45));
        Assert.Throws<ArgumentOutOfRangeException>(() => yuv.AutoOrient((ImageOrientation)9));

        // The base class turns the same way.
        YuvRaster untyped = yuv;
        using YuvRaster turned = untyped.Rotate(90);
        Assert.True(Equal((YuvRaster<byte>)turned, right));
    }

    [Fact]
    public void MetadataEndsUpright()
    {
        using YuvRaster<byte> yuv = YuvRaster.Create(40, 30, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        yuv.Metadata.Exif = new ExifData { Orientation = ImageOrientation.Rotate90 };
        yuv.Metadata.Exif.Set(ExifKey.PixelXDimension, (ushort)40);
        yuv.Metadata.Exif.Set(ExifKey.PixelYDimension, (ushort)30);
        using YuvRaster<byte> upright = yuv.AutoOrient(yuv.Metadata.Exif.Orientation);
        Assert.Equal(ImageOrientation.Normal, upright.Metadata.Exif!.Orientation);
        Assert.True(upright.Metadata.Exif.TryGet(ExifKey.PixelXDimension, out ExifEntry? width));
        Assert.True(upright.Metadata.Exif.TryGet(ExifKey.PixelYDimension, out ExifEntry? height));
        Assert.Equal((30, 40), (width.AsInteger(), height.AsInteger()));
        Assert.Equal(ImageOrientation.Rotate90, yuv.Metadata.Exif.Orientation);
    }

    /// <summary>Checks a plane against the raster AutoOrient of the source plane as Gray16.</summary>
    private static void Same<TSample>(YuvPlane<TSample> source, YuvPlane<TSample> actual, ImageOrientation orientation)
        where TSample : unmanaged
    {
        using Raster<Gray16> gray = Raster.Create<Gray16>(source.Width, source.Height);
        for (int y = 0; y < source.Height; y++)
        {
            Span<Gray16> row = gray.Row(y);
            Span<TSample> samples = source.Row(y);
            for (int x = 0; x < samples.Length; x++)
            {
                row[x] = new Gray16((ushort)YuvConvert.Sample<TSample>(samples, x, int.MaxValue));
            }
        }

        gray.Metadata.Exif = new ExifData { Orientation = orientation == ImageOrientation.Unknown ? ImageOrientation.Normal : orientation };
        gray.Apply(ops => ops.AutoOrient());
        Assert.Equal((gray.Width, gray.Height), (actual.Width, actual.Height));
        for (int y = 0; y < actual.Height; y++)
        {
            Span<Gray16> expected = gray.Row(y);
            Span<TSample> row = actual.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                Assert.Equal(expected[x].L, YuvConvert.Sample<TSample>(row, x, int.MaxValue));
            }
        }
    }

    private static YuvRaster<byte> Oriented(YuvRaster<byte> yuv, ImageOrientation orientation)
    {
        using YuvRaster<byte> result = yuv.AutoOrient(orientation);
        return result.Crop(new Rect(0, 0, result.Width, result.Height));
    }

    private static bool Equal(YuvRaster<byte> a, YuvRaster<byte> b)
    {
        if ((a.Width, a.Height) != (b.Width, b.Height))
        {
            return false;
        }

        return Planes(a.Y, b.Y) && Planes(a.U, b.U) && Planes(a.V, b.V);

        static bool Planes(YuvPlane<byte>? x, YuvPlane<byte>? y)
        {
            for (int row = 0; x is not null && row < x.Height; row++)
            {
                if (!x.Row(row).SequenceEqual(y!.Row(row)))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
