using Egami.Operations;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Tensors
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Classify()
    {
        using SampleFiles files = new();

        #region classify
        // An ImageNet classifier: the shorter side to 224, cut at the center, RGB planes with ImageNet's mean and std.
        using Raster<Rgb8> photo = Raster.Load<Rgb8>("duck.png");
        using Raster<Rgb8> square = photo.Derive(o => o.Cover(224, 224), Ct);
        float[] input = new float[TensorOptions.ImageNet.LengthFor(224, 224)];
        square.CopyToTensor(input, TensorOptions.ImageNet);
        long[] shape = [1, 3, 224, 224];
        #endregion

        Assert.Equal(shape.Aggregate(1L, (a, b) => a * b), input.Length);
        Assert.Contains(input, v => v != 0);
    }

    [Fact]
    public void Options()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region options
        // A preset, changed where a model differs: here interleaved BGR from -1 to 1.
        TensorOptions options = TensorOptions.MinusOneToOne with { Layout = TensorLayout.Hwc, Channels = TensorChannels.Bgr };

        // A mean and std of your own, one per channel.
        TensorOptions custom = TensorOptions.Default with
        {
            Mean = new float[] { 0.5f, 0.4f, 0.3f },
            Std = new float[] { 0.25f, 0.25f, 0.25f },
        };
        #endregion

        float[] tensor = new float[custom.LengthFor(photo.Width, photo.Height)];
        photo.CopyToTensor(tensor, options);
        photo.CopyToTensor(tensor, custom);
        Assert.Contains(tensor, v => v != 0);
    }

    [Fact]
    public void Layouts()
    {
        using Raster<Rgb8> pixel = Raster.Create(1, 2, new Rgb8(255, 0, 0));

        #region layouts
        // Two red pixels, one above the other. Planes: R R G G B B. Interleaved: R G B R G B.
        float[] planes = new float[6], interleaved = new float[6];
        pixel.CopyToTensor(planes, new TensorOptions { Layout = TensorLayout.Chw });
        pixel.CopyToTensor(interleaved, new TensorOptions { Layout = TensorLayout.Hwc, Channels = TensorChannels.Rgb });
        #endregion

        Assert.Equal([1f, 1, 0, 0, 0, 0], planes);
        Assert.Equal([1f, 0, 0, 1, 0, 0], interleaved);
    }

    [Fact]
    public void Letterbox()
    {
        using SampleFiles files = new();

        #region letterbox
        // YOLO: the whole picture fitted into 640 × 640, the rest gray 114, values from 0 to 1.
        using Raster<Rgb8> photo = Raster.Load<Rgb8>("duck.png");
        using Raster<Rgb8> boxed = photo.Derive(o => o.Fit(640, 640), Ct);
        int width = boxed.Width, height = boxed.Height;
        boxed.Apply(o => o.Pad(640, 640, new Rgba8(114, 114, 114, 255)), Ct);
        float[] input = new float[TensorOptions.Default.LengthFor(640, 640)];
        boxed.CopyToTensor(input);

        // A box the model reports in its 640 × 640 input, mapped back to the photo. Pad centers, rounding toward the top left.
        (float x, float y, float boxWidth, float boxHeight) = (320f, 320f, 100f, 50f);
        int left = (640 - width) / 2, top = (640 - height) / 2;
        float scaleX = (float)photo.Width / width, scaleY = (float)photo.Height / height;
        (float x, float y, float width, float height) inPhoto =
            ((x - left) * scaleX, (y - top) * scaleY, boxWidth * scaleX, boxHeight * scaleY);
        #endregion

        // The center of the input is the center of the photo.
        Assert.Equal(photo.Width / 2f, inPhoto.x, 1f);
        Assert.Equal(photo.Height / 2f, inPhoto.y, 1f);
        Assert.Equal(114 / 255f, input[0], 1e-6f);
    }

    [Fact]
    public void Segment()
    {
        const int Classes = 3, Width = 4, Height = 2;
        float[] scores = new float[Classes * Width * Height];
        scores.AsSpan(2 * Width * Height, Width * Height).Fill(1);

        #region segment
        // A segmentation model's scores, classes × height × width, become a picture of class numbers.
        using Raster map = Raster.FromClassScores(scores, Classes, Width, Height);

        // Each class in a color of its own, for a look at the result.
        using Raster<Rgb8> view = map.As<Rgb8>();
        view.Apply(o => o.Posterize(Classes), Ct);
        #endregion

        Assert.Equal(new Gray8(2), ((Raster<Gray8>)map).Row(0)[0]);
    }

    [Fact]
    public void Upscale()
    {
        using SampleFiles files = new();
        using Raster<Rgb8> photo = Raster.Load<Rgb8>("duck.png");
        int width = photo.Width, height = photo.Height;
        float[] output = new float[TensorOptions.Default.LengthFor(width, height)];
        photo.CopyToTensor(output);

        #region upscale
        // An upscaler's or style model's output, in the scaling its input had: the same options turn it into pixels.
        using Raster<Rgb8> result = Raster.FromTensor<Rgb8>(output, width, height, TensorOptions.Default);
        result.Save("result.png");

        // A depth or saliency model gives one plane: keep its values as floats.
        float[] depth = new float[width * height];
        using Raster<GrayF32> plane = Raster.FromTensor<GrayF32>(depth, width, height, TensorOptions.Default with { Channels = TensorChannels.Gray });
        #endregion

        Assert.Equal(photo.Row(0)[0], result.Row(0)[0]);
    }

    [Fact]
    public void Batch()
    {
        using SampleFiles files = new();
        string[] paths = ["duck.png", "egret.png"];

        #region batch
        // N pictures of one size fill an N × 3 × 224 × 224 tensor. The list may mix pixel types.
        List<Raster> batch = [];
        foreach (string path in paths)
        {
            using Raster photo = Raster.Load(path);
            batch.Add(photo.Derive(o => o.Cover(224, 224), Ct));
        }

        float[] input = new float[batch.Count * TensorOptions.ImageNet.LengthFor(224, 224)];
        Raster.CopyToTensor(batch, input, TensorOptions.ImageNet);
        batch.ForEach(picture => picture.Dispose());
        #endregion

        Assert.Equal(2 * 3 * 224 * 224, input.Length);
    }

    [Fact]
    public void HalfPrecision()
    {
        using SampleFiles files = new();
        using Raster photo = Raster.Load("duck.png");

        #region half
        // A half-precision model takes 16-bit floats.
        Half[] input = new Half[TensorOptions.ImageNet.LengthFor(photo.Width, photo.Height)];
        photo.CopyToTensor(input, TensorOptions.ImageNet);
        #endregion

        Assert.Contains(input, v => v != Half.Zero);
    }
}
