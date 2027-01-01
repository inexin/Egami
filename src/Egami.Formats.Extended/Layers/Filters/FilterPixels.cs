using System.Numerics;

using Egami.Operations.Filters;

namespace Egami.Formats.Extended.Layers.Filters;

/// <summary>
/// The pixels a filter works on: premultiplied RGBA floats of the file's stored values, <see cref="Width"/> by
/// <see cref="Height"/>.
/// </summary>
/// <remarks>
/// A load counts a filter's work as the pixels it covers, about what a map of their colors takes. A filter that does much
/// more for a pixel, as a blur's taps or the rows of a grown shape, counts the rest in <see cref="Work"/> as it goes.
/// </remarks>
internal readonly struct FilterPixels(float[] data, int width, int height)
{
    /// <summary>Above this σ a Gaussian is run as three box blurs, so its cost stops growing.</summary>
    private const float ExactSigma = 32;

    // A Gaussian's taps, and the steps of a box blur's running sum, that take about as long as one pixel's color map.
    private const int TapsPerPixel = 16, BoxStepsPerPixel = 4;

    public float[] Data { get; } = data;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public int Length => Width * Height * 4;

    /// <summary>Gets where the filters' work beyond a pixel each is counted, or null.</summary>
    public LayerWork? Work { get; init; }

    public static float Decode(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);

    public static float Encode(float v) => v <= 0.0031308f ? v * 12.92f : (1.055f * MathF.Pow(v, 1 / 2.4f)) - 0.055f;

    /// <summary>Replaces every visible pixel's color, straight, with what <paramref name="map"/> gives.</summary>
    public void MapColors(Func<Vector3, Vector3> map)
    {
        float[] data = Data;
        for (int i = 0; i < Length; i += 4)
        {
            float a = data[i + 3];
            if (a <= 0)
            {
                continue;
            }

            Vector3 c = map(new Vector3(data[i], data[i + 1], data[i + 2]) / a) * a;
            (data[i], data[i + 1], data[i + 2]) = (c.X, c.Y, c.Z);
        }
    }

    /// <summary>
    /// Replaces every pixel's alpha with what <paramref name="map"/> gives, the straight color kept; a pixel that was
    /// transparent has none, and becomes black where the map makes it show.
    /// </summary>
    public void MapAlpha(Func<float, float> map)
    {
        float[] data = Data;
        float empty = Math.Clamp(map(0), 0, 1);
        for (int i = 0; i < Length; i += 4)
        {
            float a = data[i + 3];
            if (a <= 0)
            {
                (data[i], data[i + 1], data[i + 2], data[i + 3]) = (0, 0, 0, empty);
                continue;
            }

            float next = Math.Clamp(map(a), 0, 1), scale = next / a;
            data[i] *= scale;
            data[i + 1] *= scale;
            data[i + 2] *= scale;
            data[i + 3] = next;
        }
    }

    /// <summary>Converts the colors between encoded (sRGB) and linear light, keeping them premultiplied.</summary>
    public void Convert(bool toLinear) => MapColors(toLinear
        ? static c => new Vector3(Decode(c.X), Decode(c.Y), Decode(c.Z))
        : static c => new Vector3(Encode(c.X), Encode(c.Y), Encode(c.Z)));

    /// <summary>Stops the colors at 0 and 1, as an integer image does.</summary>
    public void Clamp()
    {
        float[] data = Data;
        for (int i = 0; i < Length; i += 4)
        {
            float a = data[i + 3];
            data[i] = Stop(data[i], a);
            data[i + 1] = Stop(data[i + 1], a);
            data[i + 2] = Stop(data[i + 2], a);
        }

        // Not a number stops at 0 too: settings far out of range can make one.
        static float Stop(float v, float a) => v > 0 ? Math.Min(v, a) : 0;
    }

    /// <summary>
    /// Blurs with a Gaussian of the given standard deviations. Beyond an edge the edge pixel repeats, or there is nothing
    /// when <paramref name="clamp"/> is false.
    /// </summary>
    public void Blur(float sigmaX, float sigmaY, bool clamp)
    {
        if (sigmaX > 0)
        {
            Pass(sigmaX, clamp, Width, Height, 4, Width * 4);
        }

        if (sigmaY > 0)
        {
            Pass(sigmaY, clamp, Height, Width, Width * 4, 4);
        }
    }

    /// <summary>Blurs each of the <paramref name="lines"/> lines of <paramref name="count"/> pixels.</summary>
    private void Pass(float sigma, bool clamp, int count, int lines, int step, int lineStep)
    {
        float[] data = Data;
        if (sigma > ExactSigma)
        {
            // Three boxes of the width whose variance adds up to σ².
            int radius = (int)MathF.Round((MathF.Sqrt((4 * sigma * sigma) + 1) - 1) / 2);
            for (int pass = 0; pass < 3; pass++)
            {
                Box(radius, clamp, count, lines, step, lineStep);
            }

            return;
        }

        float[] weights = ConvolutionOperation.GaussianWeights(sigma);
        int reach = weights.Length / 2;
        Vector4[] source = new Vector4[count + (2 * reach)];
        long taps = (source.Length + ((long)count * weights.Length)) / TapsPerPixel;
        for (int line = 0; line < lines; line++)
        {
            Work?.Add(taps);
            int start = line * lineStep;
            for (int i = 0; i < source.Length; i++)
            {
                int at = i - reach;
                source[i] = at >= 0 && at < count || clamp ? new Vector4(data.AsSpan(start + (Math.Clamp(at, 0, count - 1) * step), 4)) : default;
            }

            for (int i = 0; i < count; i++)
            {
                Vector4 sum = default;
                for (int k = 0; k < weights.Length; k++)
                {
                    sum += source[i + k] * weights[k];
                }

                sum.CopyTo(data.AsSpan(start + (i * step), 4));
            }
        }
    }

    private void Box(int radius, bool clamp, int count, int lines, int step, int lineStep)
    {
        float[] data = Data;
        Vector4[] source = new Vector4[count];
        float scale = 1f / ((2 * radius) + 1);
        // Counted for all the lines at once: a box's cost is the same for each, whatever the radius.
        Work?.Add(((2L * count) + (2 * radius) + 1) / BoxStepsPerPixel * lines);
        for (int line = 0; line < lines; line++)
        {
            int start = line * lineStep;
            for (int i = 0; i < count; i++)
            {
                source[i] = new Vector4(data.AsSpan(start + (i * step), 4));
            }

            Vector4 sum = default;
            for (int k = -radius; k <= radius; k++)
            {
                sum += At(k);
            }

            for (int i = 0; i < count; i++)
            {
                (sum * scale).CopyTo(data.AsSpan(start + (i * step), 4));
                sum += At(i + radius + 1) - At(i - radius);
            }
        }

        Vector4 At(int i) => i >= 0 && i < count || clamp ? source[Math.Clamp(i, 0, count - 1)] : default;
    }
}
