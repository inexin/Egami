using System.Diagnostics;
using System.Reflection;

using Egami.Formats.Jxl;

namespace Egami.Tests.Formats.Jxl;

public class JxlUpsamplingTests
{
    [Theory]
    [InlineData(1, 1, 1, 2)]
    [InlineData(3, 2, 3, 4)]
    [InlineData(5, 40, 9, 8)]
    [InlineData(16, 17, 16, 2)]
    [InlineData(31, 35, 40, 4)]
    [InlineData(33, 50, 33, 8)]
    public void MatchesTheSampleBySampleDefinition(int width, int height, int stride, int factor)
    {
        Random random = new(777);
        float[] plane = new float[stride * height];
        float[] odd = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, -0f, 0f];
        for (int i = 0; i < plane.Length; i++)
        {
            plane[i] = random.Next(40) == 0 ? odd[random.Next(odd.Length)] : (random.NextSingle() * 3) - 1;
        }

        float[] expected = Reference(plane, width, height, stride, factor);
        foreach (int threads in (int[])[1, 4])
        {
            float[] actual = JxlFilters.Upsample(plane, width, height, stride, factor, new JxlImageHeader(), new JxlParallel(threads, CancellationToken.None));
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.True(expected[i].Equals(actual[i]), $"Sample {i}: {actual[i]}, not {expected[i]}.");
            }
        }
    }

    /// <summary>Found by the png fuzz target (#777): 68 bytes whose cropped frame is upsampled 8× to 840 × 2928.</summary>
    [Fact]
    [Trait("Category", "Timing")]
    public void SmallFileWithAnUpsampledFrameLoadsQuickly()
    {
        Assert.SkipWhen(typeof(Raster).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true,
            "The time limit is for a Release build.");
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "fuzz", "jxl", "upsampling-8x-1.jxl"));
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };
        double best = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            Stopwatch watch = Stopwatch.StartNew();
            using Raster raster = Raster.Load(data, context);
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        Assert.True(best < 250, $"The load took {best:F0} ms.");
    }

    // The upsampling as K.2 states it, one output sample at a time: the 5 × 5 window with mirrored edges, the kernel of the
    // sample's place (flipped for the far half), and the result clamped to the window's range.
    private static float[] Reference(float[] plane, int width, int height, int stride, int factor)
    {
        float[] kernels = Kernels(factor);
        float[] output = new float[width * factor * height * factor];
        for (int y = 0; y < height * factor; y++)
        {
            for (int x = 0; x < width * factor; x++)
            {
                int place = ((y % factor) * factor) + (x % factor);
                float sum = 0;
                float min = float.PositiveInfinity;
                float max = float.NegativeInfinity;
                for (int i = 0; i < 25; i++)
                {
                    int sy = JxlFilters.Mirror((y / factor) + (i / 5) - 2, height);
                    int sx = JxlFilters.Mirror((x / factor) + (i % 5) - 2, width);
                    float sample = plane[(sy * stride) + sx];
                    sum += kernels[(place * 25) + i] * sample;
                    min = MathF.Min(min, sample);
                    max = MathF.Max(max, sample);
                }

                output[(y * width * factor) + x] = float.IsFinite(min) ? Math.Clamp(sum, min, max) : float.NaN;
            }
        }

        return output;
    }

    // The header's weights are the upper triangle of a symmetric matrix, whose 5 × 5 blocks are the kernels of the places in
    // the near quarter; the other places mirror them.
    private static float[] Kernels(int factor)
    {
        float[] weights = factor switch { 2 => JxlFilters.Up2, 4 => JxlFilters.Up4, _ => JxlFilters.Up8 };
        int half = factor / 2;
        int size = 5 * half;
        float[,] matrix = new float[size, size];
        int next = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = y; x < size; x++)
            {
                matrix[y, x] = matrix[x, y] = weights[next++];
            }
        }

        float[] kernels = new float[factor * factor * 25];
        for (int i = 0; i < kernels.Length; i++)
        {
            int oy = i / 25 / factor, ox = i / 25 % factor, ky = i % 25 / 5, kx = i % 5;
            (int my, ky) = oy < half ? (oy, ky) : (factor - oy - 1, 4 - ky);
            (int mx, kx) = ox < half ? (ox, kx) : (factor - ox - 1, 4 - kx);
            kernels[i] = matrix[(5 * my) + ky, (5 * mx) + kx];
        }

        return kernels;
    }
}
