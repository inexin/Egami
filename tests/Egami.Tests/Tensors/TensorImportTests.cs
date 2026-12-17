using System.Numerics;

using Egami.Pixels;

namespace Egami.Tests.Tensors;

/// <summary><see cref="Raster.FromTensor{TPixel}"/> and <see cref="Raster.FromClassScores"/>.</summary>
public class TensorImportTests
{
    [Fact]
    public void ExportAndBackGivesTheSameEightBitPixels()
    {
        using Raster<Rgb8> rgb = TensorExportTests.Random<Rgb8>(61, 33);
        using Raster<Rgba8> rgba = TensorExportTests.Random<Rgba8>(61, 33);
        using Raster<Gray8> gray = TensorExportTests.Random<Gray8>(61, 33);
        using Raster<Bgr8> bgr = TensorExportTests.Random<Bgr8>(61, 33);
        foreach (TensorOptions options in TensorExportTests.EveryOption())
        {
            if (options.ChannelCount == 1)
            {
                RoundTrip(gray, options);
            }
            else if (options.ChannelCount == 4)
            {
                RoundTrip(rgba, options);
            }
            else
            {
                RoundTrip(rgb, options);
                RoundTrip(bgr, options);
            }
        }
    }

    [Fact]
    public void SixteenBitPixelsComeBack()
    {
        using Raster<Rgb16> raster = TensorExportTests.Random<Rgb16>(61, 33);
        RoundTrip(raster, TensorOptions.Default);
        RoundTrip(raster, TensorOptions.MinusOneToOne);
    }

    [Fact]
    public void IntegerTypesClampAndRoundFloatTypesKeep()
    {
        float[] values = [-0.5f, 1.5f, 0.5f];

        using Raster<Rgb8> clamped = Raster.FromTensor<Rgb8>(values, 1, 1);
        using Raster<RgbF32> kept = Raster.FromTensor<RgbF32>(values, 1, 1);
        using Raster<GrayF32> gray = Raster.FromTensor<GrayF32>([-3.5f], 1, 1, TensorOptions.Default with { Channels = TensorChannels.Gray });

        Assert.Equal(new Rgb8(0, 255, 128), clamped.Row(0)[0]);
        Assert.Equal(new RgbF32(-0.5f, 1.5f, 0.5f), kept.Row(0)[0]);
        Assert.Equal(-3.5f, gray.Row(0)[0].L);
    }

    [Fact]
    public void OneChannelMakesAGrayPictureAndThreeAnOpaqueOne()
    {
        TensorOptions single = TensorOptions.Default with { Channels = TensorChannels.Gray };

        using Raster<Rgba8> fromGray = Raster.FromTensor<Rgba8>([100 / 255f], 1, 1, single);
        using Raster<Rgba8> fromColor = Raster.FromTensor<Rgba8>([10 / 255f, 20 / 255f, 30 / 255f], 1, 1);

        Assert.Equal(new Rgba8(100, 100, 100, 255), fromGray.Row(0)[0]);
        Assert.Equal(new Rgba8(10, 20, 30, 255), fromColor.Row(0)[0]);
    }

    [Fact]
    public void ALargeTensorComesBackOnSeveralThreads()
    {
        using Raster<Rgba8> raster = TensorExportTests.Random<Rgba8>(513, 500);
        TensorOptions options = TensorOptions.Default with { Channels = TensorChannels.Rgba, Layout = TensorLayout.Hwc };
        float[] tensor = new float[options.LengthFor(513, 500)];
        raster.CopyToTensor(tensor, options);

        using Raster<Rgba8> back = Raster.FromTensor<Rgba8>(tensor, 513, 500, options, new EgamiContext { MaxParallelism = 4 });

        Assert.Equal(TensorExportTests.Pixels(raster), TensorExportTests.Pixels(back));
    }

    [Theory]
    [InlineData(1, TensorLayout.Chw)]
    [InlineData(2, TensorLayout.Chw)]
    [InlineData(21, TensorLayout.Hwc)]
    [InlineData(256, TensorLayout.Chw)]
    [InlineData(256, TensorLayout.Hwc)]
    [InlineData(257, TensorLayout.Chw)]
    [InlineData(257, TensorLayout.Hwc)]
    public void ClassScoresGiveTheLowestBestClass(int classes, TensorLayout layout)
    {
        const int width = 67, height = 41;
        Random random = new(classes);
        float[] scores = new float[classes * width * height];
        ushort[] expected = new ushort[width * height];
        for (int p = 0; p < expected.Length; p++)
        {
            float best = float.NegativeInfinity;
            for (int c = 0; c < classes; c++)
            {
                // Few distinct scores, so there are ties.
                float score = random.Next(0, classes > 100 ? 50 : 3);
                scores[layout == TensorLayout.Chw ? (c * width * height) + p : (p * classes) + c] = score;
                if (score > best)
                {
                    best = score;
                    expected[p] = (ushort)c;
                }
            }
        }

        foreach (int parallelism in new[] { 1, 4 })
        {
            using Raster map = Raster.FromClassScores(scores, classes, width, height, layout, new EgamiContext { MaxParallelism = parallelism });

            ushort[] actual = map switch
            {
                Raster<Gray8> small => [.. TensorExportTests.Pixels(small).Select(p => (ushort)p.L)],
                Raster<Gray16> large => [.. TensorExportTests.Pixels(large).Select(p => p.L)],
                _ => [],
            };
            Assert.Equal(classes <= 256 ? typeof(Raster<Gray8>) : typeof(Raster<Gray16>), map.GetType());
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void ANaNScoreWinsAsInNumPy()
    {
        // Three classes of two pixels: the first NaN of a pixel is its class.
        float[] scores = [1, float.NaN, float.NaN, 5, 9, float.NaN];

        using Raster map = Raster.FromClassScores(scores, 3, 2, 1);

        Assert.Equal([new Gray8(1), new Gray8(0)], TensorExportTests.Pixels((Raster<Gray8>)map));
    }

    [Fact]
    public void WrongInputsAreRefused()
    {
        ArgumentException wrong = Assert.Throws<ArgumentException>("source", () => Raster.FromTensor<Rgb8>(new float[11], 2, 2));
        Assert.Contains("1×3×2×2", wrong.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => Raster.FromTensor<Rgb8>([], 0, 2));
        Assert.Throws<ArgumentException>("options", () => Raster.FromTensor<Rgb8>(new float[12], 2, 2, TensorOptions.Default with { Scale = float.NaN }));

        ArgumentException scores = Assert.Throws<ArgumentException>("scores", () => Raster.FromClassScores(new float[11], 3, 2, 2));
        Assert.Contains("1×3×2×2", scores.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>("classes", () => Raster.FromClassScores([], 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>("classes", () => Raster.FromClassScores([], 65537, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>("width", () => Raster.FromClassScores([], 2, 0, 1));
        Assert.Throws<ArgumentException>("layout", () => Raster.FromClassScores(new float[2], 2, 1, 1, (TensorLayout)9));
    }

    private static void RoundTrip<TPixel>(Raster<TPixel> raster, TensorOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        float[] tensor = new float[options.LengthFor(raster.Width, raster.Height)];
        raster.CopyToTensor(tensor, options);

        using Raster<TPixel> back = Raster.FromTensor<TPixel>(tensor, raster.Width, raster.Height, options);

        Assert.Equal(TensorExportTests.Pixels(raster), TensorExportTests.Pixels(back));
    }
}
