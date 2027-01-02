using Egami.Operations.Filters;

namespace Egami.Operations;

/// <summary>
/// A point spread function: where the light of one point lands once a picture is blurred, as shares of the point's light around
/// it that add up to 1. <see cref="RasterOps.Deblur(PointSpread, DeblurOptions?)"/> undoes the blur it describes. Make one for
/// the blur a picture went through: <see cref="Gaussian(float)"/> for soft focus, <see cref="Disc(float, int, float)"/> for an
/// out-of-focus lens, <see cref="Motion(float, float)"/> for camera shake along a line, or <see cref="FromMotionBlur"/> and
/// <see cref="FromKernel(ConvolutionKernel)"/> for exactly what Egami's own <c>MotionBlur</c> and <c>Convolve</c> did.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="deblur"/>
/// </example>
public sealed class PointSpread
{
    /// <summary>How far, in pixels across or down, a point may spread: <see cref="Radius"/> is at most this.</summary>
    public const int MaxRadius = 40;

    private readonly float[] _cells;

    private PointSpread(int radius, float[] cells)
    {
        Radius = radius;
        _cells = cells;
    }

    /// <summary>Gets how far from the point its light reaches, in pixels across or down; the spread fits a (2 · radius + 1) square.</summary>
    public int Radius { get; }

    /// <summary>Gets whether all the light stays on the point, so there is no blur to undo.</summary>
    internal bool IsPoint => Radius == 0;

    /// <summary>Gets the shares row by row, (2 · radius + 1) on a side, the point in the middle.</summary>
    internal ReadOnlySpan<float> Cells => _cells;

    /// <summary>Gets the share of the point's light that lands <paramref name="x"/> pixels right of it and <paramref name="y"/> pixels below it.</summary>
    /// <param name="x">The offset across, positive to the right.</param>
    /// <param name="y">The offset down, positive downward.</param>
    /// <returns>The share, 0 beyond <see cref="Radius"/>.</returns>
    public float this[int x, int y]
    {
        get
        {
            if (x < -Radius || x > Radius || y < -Radius || y > Radius)
            {
                return 0;
            }

            return _cells[((y + Radius) * ((2 * Radius) + 1)) + x + Radius];
        }
    }

    /// <summary>
    /// The spread of a Gaussian blur of standard deviation <paramref name="sigma"/> pixels: the same weights, to 3σ, that
    /// <c>RasterOps.Blur(sigma)</c> uses, so a picture blurred with <c>Blur</c> is undone with this.
    /// </summary>
    /// <param name="sigma">The standard deviation in pixels, above 0 and at most 13 (3σ within <see cref="MaxRadius"/>).</param>
    /// <returns>The spread.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sigma"/> is not above 0 or is above 13.</exception>
    public static PointSpread Gaussian(float sigma)
    {
        if (!(sigma > 0 && sigma <= 13))
        {
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "Sigma must be above 0 and at most 13.");
        }

        float[] weights = ConvolutionOperation.GaussianWeights(sigma);
        int r = weights.Length / 2, side = weights.Length;
        float[] cells = new float[side * side];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                cells[(y * side) + x] = weights[y] * weights[x];
            }
        }

        return Normalized(r, cells);
    }

    /// <summary>
    /// The spread of an out-of-focus lens: an antialiased disc, or a regular polygon of 5 to 12 blades, of radius
    /// <paramref name="radius"/> pixels, the same aperture <c>RasterOps.LensBlur</c> uses.
    /// </summary>
    /// <param name="radius">The aperture's radius in pixels, above 0 and at most 40.</param>
    /// <param name="blades">0 for a disc, or 5 to 12 for a polygon.</param>
    /// <param name="rotation">The polygon's turn in degrees, clockwise; at 0 one corner points straight up.</param>
    /// <returns>The spread.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The radius is not above 0 or is above 40, the blades are not 0 or 5 to 12, or the rotation is not finite.</exception>
    public static PointSpread Disc(float radius, int blades = 0, float rotation = 0)
    {
        if (!(radius > 0 && radius <= MaxRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The radius must be above 0 and at most 40.");
        }

        if (blades != 0 && (blades < 5 || blades > 12))
        {
            throw new ArgumentOutOfRangeException(nameof(blades), blades, "Blades must be 0 (round) or 5 to 12.");
        }

        if (!float.IsFinite(rotation))
        {
            throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "The rotation must be finite.");
        }

        float[,] aperture = LensBlurOperation.Aperture(radius, blades, rotation);
        int side = aperture.GetLength(0);
        float[] cells = new float[side * side];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                cells[(y * side) + x] = aperture[y, x];
            }
        }

        return Normalized(side / 2, cells);
    }

    /// <summary>
    /// The spread of a camera moving in a straight line during the exposure: a streak <paramref name="length"/> pixels long
    /// through the point, centered on it, along <paramref name="angle"/>, its light spread evenly and antialiased.
    /// </summary>
    /// <param name="length">The streak's length in pixels, from 0 (no blur) to 80.</param>
    /// <param name="angle">The direction in degrees, clockwise from the x axis (y points down), as <c>RasterOps.MotionBlur</c> takes it.</param>
    /// <returns>The spread.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The length is negative or above 80, or the angle is not finite.</exception>
    public static PointSpread Motion(float length, float angle)
    {
        if (!(length >= 0 && length <= 2 * MaxRadius))
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length must be from 0 to 80.");
        }

        if (!float.IsFinite(angle))
        {
            throw new ArgumentOutOfRangeException(nameof(angle), angle, "The angle must be finite.");
        }

        // Even samples along the streak, eight to a pixel, each split bilinearly over the four pixels around it.
        double radians = angle * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians);
        int samples = Math.Max(1, (int)Math.Ceiling(8 * length));
        int r = (int)Math.Ceiling((length / 2) + 1);
        r = Math.Min(r, MaxRadius);
        int side = (2 * r) + 1;
        double[] sums = new double[side * side];
        for (int i = 0; i < samples; i++)
        {
            double t = (((i + 0.5) / samples) - 0.5) * length;
            double u = t * cos, v = t * sin;
            int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
            double fx = u - x0, fy = v - y0;
            Splat(sums, side, r, x0, y0, (1 - fx) * (1 - fy));
            Splat(sums, side, r, x0 + 1, y0, fx * (1 - fy));
            Splat(sums, side, r, x0, y0 + 1, (1 - fx) * fy);
            Splat(sums, side, r, x0 + 1, y0 + 1, fx * fy);
        }

        return Normalized(r, [.. sums.Select(s => (float)s)]);

        static void Splat(double[] sums, int side, int r, int x, int y, double w)
        {
            if (Math.Abs(x) <= r && Math.Abs(y) <= r)
            {
                sums[((y + r) * side) + x + r] += w;
            }
        }
    }

    /// <summary>
    /// The spread of <c>RasterOps.MotionBlur(radius, sigma, angle, centered)</c>: the same samples and weights, so Egami can undo
    /// its own motion blur. Its streak, 2⌈radius⌉ pixels long, must stay within <see cref="MaxRadius"/> of the point.
    /// </summary>
    /// <param name="radius">MotionBlur's radius: half the streak's length in pixels, from 0 (no blur).</param>
    /// <param name="sigma">How fast the weights fall along the streak, above 0.</param>
    /// <param name="angle">The direction in degrees, clockwise from the x axis (y points down).</param>
    /// <param name="centered">Whether the streak runs both ways from the pixel.</param>
    /// <returns>The spread.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An argument is not finite or out of range, or the streak reaches past 40 pixels.</exception>
    public static PointSpread FromMotionBlur(float radius, float sigma, float angle, bool centered = false)
    {
        if (!(radius >= 0 && radius <= 127))
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The radius must be from 0 to 127.");
        }

        if (!(sigma > 0) || !float.IsFinite(sigma))
        {
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "Sigma must be above 0 and finite.");
        }

        if (!float.IsFinite(angle))
        {
            throw new ArgumentOutOfRangeException(nameof(angle), angle, "The angle must be finite.");
        }

        if (radius == 0)
        {
            return Normalized(0, [1]);
        }

        // MotionBlur reads the pixel at +d with weight w, so the light of a point lands at −d.
        (int Dx, int Dy, float Weight)[] taps = DirectionalBlurOperation.Motion(radius, sigma, angle, centered).Taps;
        int r = taps.Max(t => Math.Max(Math.Abs(t.Dx), Math.Abs(t.Dy)));
        if (r > MaxRadius)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The streak must stay within 40 pixels of the point.");
        }

        int side = (2 * r) + 1;
        float[] cells = new float[side * side];
        foreach ((int dx, int dy, float weight) in taps)
        {
            cells[((r - dy) * side) + r - dx] += weight;
        }

        return Normalized(r, cells);
    }

    /// <summary>
    /// The spread of <c>RasterOps.Convolve(kernel)</c>: each weight divided by the kernel's divisor, so Egami can undo a blur
    /// it applied with a kernel. The weights must not be negative; they are scaled to add up to 1, so a kernel that also brightens
    /// or darkens is undone as a blur only. The kernel's offset is ignored.
    /// </summary>
    /// <param name="kernel">The kernel, at most 81 on a side.</param>
    /// <returns>The spread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kernel"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The kernel is wider or taller than 81, or a weight over the divisor is negative or not finite, or they add up to 0.</exception>
    public static PointSpread FromKernel(ConvolutionKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        if (kernel.Width > (2 * MaxRadius) + 1 || kernel.Height > (2 * MaxRadius) + 1)
        {
            throw new ArgumentException("The kernel must be at most 81 on a side.", nameof(kernel));
        }

        int r = Math.Max(kernel.Width, kernel.Height) / 2, side = (2 * r) + 1;
        int cx = kernel.Width / 2, cy = kernel.Height / 2;
        float[] cells = new float[side * side];
        double sum = 0;
        for (int y = 0; y < kernel.Height; y++)
        {
            for (int x = 0; x < kernel.Width; x++)
            {
                float w = kernel[x, y] / kernel.Divisor;
                if (!(w >= 0 && float.IsFinite(w)))
                {
                    throw new ArgumentException("A point spread's weights over the divisor must be finite and not negative.", nameof(kernel));
                }

                // The weight at offset d reads the pixel at +d, so a point's light lands at −d.
                cells[((r - (y - cy)) * side) + r - (x - cx)] = w;
                sum += w;
            }
        }

        if (!(sum > 0))
        {
            throw new ArgumentException("A point spread's weights must add up to more than 0.", nameof(kernel));
        }

        return Normalized(r, cells);
    }

    /// <summary>Scales the shares to add up to 1 and trims rows and columns of zeros from the outside.</summary>
    private static PointSpread Normalized(int r, float[] cells)
    {
        int side = (2 * r) + 1, reach = 0;
        double sum = 0;
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                float c = cells[(y * side) + x];
                sum += c;
                if (c > 0)
                {
                    reach = Math.Max(reach, Math.Max(Math.Abs(x - r), Math.Abs(y - r)));
                }
            }
        }

        int trimmed = (2 * reach) + 1;
        float[] result = new float[trimmed * trimmed];
        for (int y = 0; y < trimmed; y++)
        {
            for (int x = 0; x < trimmed; x++)
            {
                result[(y * trimmed) + x] = (float)(cells[((y + r - reach) * side) + x + r - reach] / sum);
            }
        }

        return new PointSpread(reach, result);
    }
}
