using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Pixels;
using Egami.Tests.Memory;

namespace Egami.Tests.Tensors;

/// <summary>
/// <see cref="Raster.CopyToTensor(Span{float}, TensorOptions?, int)"/> against the formula computed pixel by pixel here, on
/// every fast-path pixel type and a few that are converted first, at widths that reach every vector tail and with every vector
/// width the kernels take.
/// </summary>
public class TensorExportTests
{
    private const int Height = 3;

    private static readonly int[] Widths = [1, 15, 16, 17, 1001];

    private static readonly int[] VectorWidths = [0, 128, 256, 512];

    public static TheoryData<string> Types() =>
    [
        nameof(Rgba8), nameof(Bgra8), nameof(Rgb8), nameof(Bgr8), nameof(Gray8), nameof(Rgba16), nameof(Rgb16), nameof(Gray16),
        nameof(RgbaF32), nameof(RgbF32), nameof(GrayF32), nameof(Cmyk8), nameof(GrayAlpha8), nameof(PremulRgba8), nameof(Alpha8),
        nameof(Bgr565),
    ];

    [Theory]
    [MemberData(nameof(Types))]
    public void MatchesTheFormula(string type)
    {
        switch (type)
        {
            case nameof(Rgba8): Check<Rgba8>(); break;
            case nameof(Bgra8): Check<Bgra8>(); break;
            case nameof(Rgb8): Check<Rgb8>(); break;
            case nameof(Bgr8): Check<Bgr8>(); break;
            case nameof(Gray8): Check<Gray8>(); break;
            case nameof(Rgba16): Check<Rgba16>(); break;
            case nameof(Rgb16): Check<Rgb16>(); break;
            case nameof(Gray16): Check<Gray16>(); break;
            case nameof(RgbaF32): Check<RgbaF32>(); break;
            case nameof(RgbF32): Check<RgbF32>(); break;
            case nameof(GrayF32): Check<GrayF32>(); break;
            case nameof(Cmyk8): Check<Cmyk8>(); break;
            case nameof(GrayAlpha8): Check<GrayAlpha8>(); break;
            case nameof(PremulRgba8): Check<PremulRgba8>(); break;
            case nameof(Alpha8): Check<Alpha8>(); break;
            default: Check<Bgr565>(); break;
        }
    }

    [Fact]
    public void ParallelRowsGiveTheSameTensor()
    {
        Check<Rgb8>(Height: 400);
        Check<Cmyk8>(Height: 400);

        static void Check<TPixel>(int Height)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            using Raster<TPixel> one = Random<TPixel>(513, Height, new EgamiContext { MaxParallelism = 1 });
            using Raster<TPixel> many = Raster.Wrap(Pixels(one).AsMemory(), 513, Height, context: new EgamiContext { MaxParallelism = 4 });
            foreach (TensorLayout layout in Enum.GetValues<TensorLayout>())
            {
                TensorOptions options = TensorOptions.ImageNet with { Layout = layout };
                float[] expected = new float[options.LengthFor(513, Height)], actual = new float[expected.Length];
                one.CopyToTensor(expected, options);
                many.CopyToTensor(actual, options);
                Assert.Equal(expected, actual);

                Half[] halves = new Half[expected.Length];
                many.CopyToTensor(halves, options);
                Assert.Equal(expected.Select(v => (Half)v), halves);
            }
        }
    }

    [Fact]
    public void WritesTheAskedFrame()
    {
        using Raster<Rgb8> raster = Raster.Create(2, 2, new Rgb8(10, 20, 30));
        using Raster<Rgb8> second = Raster.Create(2, 2, new Rgb8(40, 50, 60));
        raster.Frames.Add(second.Frames[0]);
        float[] tensor = new float[12];

        raster.CopyToTensor(tensor, frame: 1);

        Assert.Equal(40 / 255f, tensor[0], 1e-6f);
        Assert.Throws<ArgumentOutOfRangeException>("frame", () => raster.CopyToTensor(tensor, frame: 2));
        Assert.Throws<ArgumentOutOfRangeException>("frame", () => raster.CopyToTensor(tensor, frame: -1));
    }

    [Fact]
    public void ABatchHoldsEveryImageInTurn()
    {
        using Raster<Rgb8> first = Random<Rgb8>(19, 7);
        using Raster<Gray16> second = Random<Gray16>(19, 7);
        using Raster<Cmyk8> third = Random<Cmyk8>(19, 7);
        Raster[] batch = [first, second, third];
        foreach (TensorOptions options in new[] { TensorOptions.ImageNet, TensorOptions.Caffe with { Layout = TensorLayout.Hwc } })
        {
            int length = options.LengthFor(19, 7);
            float[] all = new float[3 * length], one = new float[length];

            Raster.CopyToTensor(batch, all, options);

            for (int i = 0; i < batch.Length; i++)
            {
                batch[i].CopyToTensor(one, options);
                Assert.Equal(one, all.AsSpan(i * length, length));
            }
        }
    }

    [Fact]
    public void WrongLengthsAndOptionsAreRefused()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 2);
        using Raster<Rgb8> other = Raster.Create<Rgb8>(4, 3);
        float[] tensor = new float[24];

        ArgumentException wrong = Assert.Throws<ArgumentException>("destination", () => raster.CopyToTensor(new float[23]));
        Assert.Contains("1×3×2×4", wrong.Message, StringComparison.Ordinal);
        Assert.Contains("24", wrong.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>("destination", () => raster.CopyToTensor(new float[25]));
        Assert.Throws<ArgumentException>("destination", () => raster.CopyToTensor(new Half[23]));
        ArgumentException hwc = Assert.Throws<ArgumentException>(() => raster.CopyToTensor(new float[8], TensorOptions.Default with { Layout = TensorLayout.Hwc }));
        Assert.Contains("1×2×4×3", hwc.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>("batch", () => Raster.CopyToTensor([], tensor));
        Assert.Throws<ArgumentNullException>("batch", () => Raster.CopyToTensor(null!, tensor));
        Assert.Throws<ArgumentNullException>("batch", () => Raster.CopyToTensor([raster, null!], new float[48]));
        ArgumentException mixed = Assert.Throws<ArgumentException>("batch", () => Raster.CopyToTensor([raster, other], new float[60]));
        Assert.Contains("4×3", mixed.Message, StringComparison.Ordinal);
        ArgumentException shortBatch = Assert.Throws<ArgumentException>("destination", () => Raster.CopyToTensor([raster, raster], tensor));
        Assert.Contains("2×3×2×4", shortBatch.Message, StringComparison.Ordinal);

        TensorOptions[] bad =
        [
            TensorOptions.Default with { Mean = new float[] { 1, 2 } },
            TensorOptions.Default with { Std = new float[] { 1, 2, 3, 4 } },
            TensorOptions.Default with { Std = new float[] { 0 } },
            TensorOptions.Default with { Std = new float[] { float.NaN } },
            TensorOptions.Default with { Mean = new float[] { float.PositiveInfinity } },
            TensorOptions.Default with { Scale = 0 },
            TensorOptions.Default with { Layout = (TensorLayout)7 },
            TensorOptions.Default with { Channels = (TensorChannels)7 },
            TensorOptions.ImageNet with { Channels = TensorChannels.Gray },
        ];
        foreach (TensorOptions options in bad)
        {
            Assert.Throws<ArgumentException>("options", () => raster.CopyToTensor(tensor, options));
        }
    }

    [Fact]
    public void ADisposedRasterThrows()
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(1, 1);
        Raster<Cmyk8> converted = Raster.Create<Cmyk8>(1, 1);
        raster.Dispose();
        converted.Dispose();

        Assert.Throws<ObjectDisposedException>(() => raster.CopyToTensor(new float[3]));
        Assert.Throws<ObjectDisposedException>(() => converted.CopyToTensor(new float[3]));
    }

    [Trait("Category", AllocationMeter.Category)]
    [Fact]
    public void FastPathsAllocateNothing()
    {
        AllocationMeter.SkipUnlessOnDemand();
        EgamiContext single = new() { MaxParallelism = 1 };
        using Raster<Rgb8> small = Raster.Create<Rgb8>(224, 224, single);
        using Raster<Rgba8> large = Raster.Create<Rgba8>(1920, 1080, single);
        float[] smallTensor = new float[3 * 224 * 224];
        float[] largeTensor = new float[3 * 1920 * 1080];
        Half[] halves = new Half[3 * 224 * 224];
        foreach (TensorLayout layout in Enum.GetValues<TensorLayout>())
        {
            TensorOptions options = TensorOptions.ImageNet with { Layout = layout };
            Assert.Equal(0, AllocationMeter.Fewest(() => small.CopyToTensor(smallTensor, options)));
            Assert.Equal(0, AllocationMeter.Fewest(() => large.CopyToTensor(largeTensor, options)));
            Assert.Equal(0, AllocationMeter.Fewest(() => small.CopyToTensor(halves, options)));
        }
    }

    private static void Check<TPixel>()
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        foreach (int width in Widths)
        {
            using Raster<TPixel> raster = Random<TPixel>(width, Height);
            foreach (TensorOptions options in EveryOption())
            {
                float[] expected = Formula(raster, options);
                float[] actual = new float[expected.Length];
                foreach (int bits in VectorWidths)
                {
                    actual.AsSpan().Fill(float.NaN);
                    raster.ExportTensor<float>(actual, options, 0, bits);
                    AssertClose(expected, actual, options, $"{typeof(TPixel).Name} {width}, {bits}-bit, {options.Layout} {options.Channels} scale {options.Scale}");
                }

                // Half is the float result rounded, on every width.
                Half[] halves = new Half[expected.Length];
                foreach (int bits in VectorWidths)
                {
                    raster.ExportTensor<float>(actual, options, 0, bits);
                    raster.ExportTensor<Half>(halves, options, 0, bits);
                    for (int i = 0; i < halves.Length; i++)
                    {
                        Assert.Equal((Half)actual[i], halves[i]);
                    }
                }
            }
        }
    }

    /// <summary>Every preset in every layout and channel order, its mean and std fitted to the channel count.</summary>
    internal static IEnumerable<TensorOptions> EveryOption()
    {
        foreach (TensorOptions preset in new[] { TensorOptions.Default, TensorOptions.ImageNet, TensorOptions.Clip, TensorOptions.MinusOneToOne, TensorOptions.Caffe })
        {
            foreach (TensorChannels channels in Enum.GetValues<TensorChannels>())
            {
                TensorOptions options = preset with { Channels = channels };
                options = options with { Mean = Fit(preset.Mean, options.ChannelCount, 0.25f), Std = Fit(preset.Std, options.ChannelCount, 0.5f) };
                foreach (TensorLayout layout in Enum.GetValues<TensorLayout>())
                {
                    yield return options with { Layout = layout };
                }
            }
        }

        static ReadOnlyMemory<float> Fit(ReadOnlyMemory<float> values, int channels, float fourth) => values.Length switch
        {
            0 or 1 => values,
            _ when channels == 1 => values[..1],
            _ when channels == 4 => (float[])[.. values.Span, fourth],
            _ => values,
        };
    }

    internal static Raster<TPixel> Random<TPixel>(int width, int height, EgamiContext? context = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Random random = new(width + (height * 1009));
        Raster<TPixel> raster = Raster.Create<TPixel>(width, height, context);
        for (int y = 0; y < height; y++)
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(raster.Row(y));
            if (TPixel.Layout.ChannelType == PixelChannelType.Float32)
            {
                Span<float> values = MemoryMarshal.Cast<byte, float>(bytes);
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = (random.NextSingle() * 2) - 0.5f;
                }
            }
            else
            {
                random.NextBytes(bytes);
            }
        }

        return raster;
    }

    internal static TPixel[] Pixels<TPixel>(Raster<TPixel> raster)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        TPixel[] pixels = new TPixel[raster.Width * raster.Height];
        raster.CopyPixelsTo(pixels);
        return pixels;
    }

    private static float[] Formula<TPixel>(Raster<TPixel> raster, TensorOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        bool gray = TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha;
        int width = raster.Width, height = raster.Height, channels = options.ChannelCount;
        float[] tensor = new float[options.LengthFor(width, height)];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Vector4 v = raster.Row(y)[x].ToScaled();
                for (int c = 0; c < channels; c++)
                {
                    double value = options.Channels switch
                    {
                        TensorChannels.Gray => gray ? v.X : (0.299 * v.X) + (0.587 * v.Y) + (0.114 * v.Z),
                        TensorChannels.Rgb or TensorChannels.Rgba => v[c],
                        _ => v[c < 3 ? 2 - c : 3],
                    };
                    int index = options.Layout == TensorLayout.Chw ? (c * width * height) + (y * width) + x : (((y * width) + x) * channels) + c;
                    tensor[index] = (float)(((value * options.Scale) - options.MeanOf(c)) / options.StdOf(c));
                }
            }
        }

        return tensor;
    }

    private static void AssertClose(float[] expected, float[] actual, TensorOptions options, string what)
    {
        // 1e-6, except where float cannot do that: Caffe's values are near 255, where one step is 1.5e-5.
        float magnitude = 1;
        for (int c = 0; c < options.ChannelCount; c++)
        {
            magnitude = Math.Max(magnitude, Math.Max(Math.Abs(options.Scale), Math.Abs(options.MeanOf(c))) / Math.Abs(options.StdOf(c)));
        }

        float tolerance = magnitude <= 8 ? 2e-6f : magnitude * 2.5e-7f;
        for (int i = 0; i < expected.Length; i++)
        {
            if (!(Math.Abs(expected[i] - actual[i]) <= tolerance))
            {
                Assert.Fail($"{what}: value {i} is {actual[i]:R}, the formula gives {expected[i]:R}.");
            }
        }
    }
}
