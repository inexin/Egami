using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The exact Gaussian of an opaque image at a large σ, at a reduced size: the image is scaled down as for the fast blur, filtered
/// there by Deriche's fourth-order recursive filter (R. Deriche, "Recursively implementing the Gaussian and its derivatives",
/// INRIA report 1893, 1993) and scaled back up, so the cost per pixel does not grow with σ. The filter is in its parallel form,
/// two complex one-pole sections run forwards and backwards in float. Each section also takes out the value that falls past the
/// kernel's radius, so the response ends where the sampled kernel does: an endless one differs from it by more than a level. Each
/// line starts in the steady state of its end value, which is the edge repeated for ever. The result stays within a level of the
/// sampled kernel from <see cref="RecursiveFrom"/> up (measured on encoded values; linear blurs keep the kernel). Every row and
/// every column is filtered on its own, so the result is the same at any thread count.
/// </summary>
internal static partial class ByteBlur
{
    /// <summary>The σ from which <see cref="ConvolutionOperation"/> runs the recursive filter.</summary>
    internal const float RecursiveFrom = 8;

    /// <summary>The vectors of columns a vertical step filters side by side: a strip of several cache lines a row.</summary>
    private const int Columns = 32;

    /// <summary>
    /// Returns the factor the image is scaled down by for a Gaussian of <paramref name="sigma"/> from <see cref="RecursiveFrom"/>
    /// up: 2, 4 or 8. Each starts above the σ from which it is measured to stay within a level of the kernel.
    /// </summary>
    internal static int RecursiveFactor(double sigma) => sigma >= 40 ? 8 : sigma >= 16 ? 4 : 2;

    /// <summary>Returns how far past a pixel the recursive filter reads: its cut radius in small pixels, and the resampling.</summary>
    internal static int RecursiveReach(double sigma)
    {
        int factor = RecursiveFactor(sigma);
        return ((int)Math.Round(Radius(sigma) / (double)factor) + 3) * factor;
    }

    /// <summary>
    /// Blurs <paramref name="source"/> into <paramref name="destination"/> with a Gaussian of <paramref name="sigma"/>, or returns
    /// <see langword="false"/> having written nothing: for a type that is not whole straight bytes, or an image with transparency,
    /// which keep the kernel.
    /// </summary>
    internal static bool TryRunRecursive<TPixel>(
        PixelPlane<TPixel> source, PixelPlane<TPixel> destination, float sigma, IPixelMemorySource memory, int maxParallelism,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int channels = Unsafe.SizeOf<TPixel>(), alpha = StoredRows<TPixel>.AlphaByte;
        if (!Supports<TPixel>() || channels > 4)
        {
            return false;
        }

        for (int v = 0; v < source.Height && alpha >= 0; v++)
        {
            if (!Opaque(MemoryMarshal.AsBytes(source.Row(v)), channels, alpha))
            {
                return false;
            }
        }

        int factor = RecursiveFactor(sigma);
        RunReduced(source, destination, sigma, sigma, factor, factor, curve: null, memory, maxParallelism, cancellationToken, recursive: true);
        return true;
    }

    /// <summary>The kernel's radius for <paramref name="sigma"/>, as <see cref="ConvolutionOperation.GaussianWeights"/>.</summary>
    private static int Radius(double sigma) => (int)Math.Ceiling(3 * sigma);

    /// <summary>
    /// Filters a float plane of one value per pixel in place, <paramref name="x"/> across and <paramref name="y"/> down, its ends
    /// repeated for ever, keeping the values within 0..255.
    /// </summary>
    private static void RecursePlane(PixelPlane<GrayF32> plane, Recursion x, Recursion y, int maxParallelism, CancellationToken cancellationToken)
    {
        int width = plane.Width, height = plane.Height;
        long bytes = (long)width * height * 4;
        Chunks.Run((height + PlaneBand - 1) / PlaneBand, bytes, maxParallelism, (start, end) =>
        {
            float[] scratch = ArrayPool<float>.Shared.Rent(PlaneBand * width);
            float[] columns = ArrayPool<float>.Shared.Rent(PlaneBand * (width + 8));
            float[] causal = ArrayPool<float>.Shared.Rent(PlaneBand * (width + 8));
            try
            {
                for (int b = start; b < end; b++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RecursePlaneAcross(x, plane, b * PlaneBand, scratch, columns, causal);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(scratch);
                ArrayPool<float>.Shared.Return(columns);
                ArrayPool<float>.Shared.Return(causal);
            }
        }, cancellationToken);

        int strip = Columns * Vector<float>.Count;
        Chunks.Run((width + strip - 1) / strip, bytes, maxParallelism, (start, end) =>
        {
            float[] causal = ArrayPool<float>.Shared.Rent(height * strip);
            try
            {
                for (int s = start; s < end; s++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RecursePlaneDown(y, plane, s * strip, Math.Min(strip, width - (s * strip)), causal);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(causal);
            }
        }, cancellationToken);
    }

    /// <summary>Filters the band of rows from <paramref name="y0"/> across, turned so that a column's values are side by side.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RecursePlaneAcross(
        in Recursion recursion, PixelPlane<GrayF32> plane, int y0, float[] scratch, float[] columns, float[] causal)
    {
        int width = plane.Width, rows = Math.Min(PlaneBand, plane.Height - y0), lanes = Vector<float>.Count;
        Rows<GrayF32> access = new(plane);
        Span<float> band = MemoryMarshal.Cast<byte, float>(rows == PlaneBand ? access.Band(y0, PlaneBand) : default);
        bool direct = !band.IsEmpty;
        if (!direct)
        {
            band = scratch.AsSpan(0, PlaneBand * width);
            for (int j = 0; j < PlaneBand; j++)
            {
                MemoryMarshal.Cast<byte, float>(access[y0 + Math.Min(j, rows - 1)]).CopyTo(band[(j * width)..]);
            }
        }

        // Column i, row j at i × PlaneBand + j.
        for (int x0 = 0; x0 < width; x0 += 8)
        {
            TransposeColumns(band, width, x0, Math.Min(8, width - x0), columns.AsSpan(x0 * PlaneBand, 8 * PlaneBand), load: true);
        }

        ref float values = ref MemoryMarshal.GetArrayDataReference(columns);
        ref float forward = ref MemoryMarshal.GetArrayDataReference(causal);
        int groups = PlaneBand / lanes;
        Span<Section> states = stackalloc Section[PlaneBand / 4];
        for (int g = 0; g < groups; g++)
        {
            states[g] = recursion.Forwards(Vector.LoadUnsafe(ref values, (nuint)(g * lanes)));
        }

        int radius = recursion.Radius;
        for (int x = 0; x < width; x++)
        {
            nuint leaving = (nuint)(Math.Max(0, x - radius - 1) * PlaneBand);
            for (int g = 0; g < groups; g++)
            {
                nuint at = (nuint)((x * PlaneBand) + (g * lanes));
                recursion.Forward(ref states[g], Vector.LoadUnsafe(ref values, at), Vector.LoadUnsafe(ref values, leaving + (nuint)(g * lanes))).StoreUnsafe(ref forward, at);
            }
        }

        for (int g = 0; g < groups; g++)
        {
            states[g] = recursion.Backwards(Vector.LoadUnsafe(ref values, (nuint)(((width - 1) * PlaneBand) + (g * lanes))));
        }

        for (int x = width - 1; x >= 0; x--)
        {
            nuint leaving = (nuint)(Math.Min(width - 1, x + radius) * PlaneBand);
            for (int g = 0; g < groups; g++)
            {
                nuint at = (nuint)((x * PlaneBand) + (g * lanes));
                Vector<float> behind = recursion.Backward(ref states[g], Vector.LoadUnsafe(ref values, at), Vector.LoadUnsafe(ref values, leaving + (nuint)(g * lanes)));
                ((Vector.LoadUnsafe(ref forward, at) + behind) * recursion.Norm).StoreUnsafe(ref forward, at);
            }
        }

        for (int x0 = 0; x0 < width; x0 += 8)
        {
            TransposeColumns(band, width, x0, Math.Min(8, width - x0), causal.AsSpan(x0 * PlaneBand, 8 * PlaneBand), load: false);
        }

        if (!direct)
        {
            for (int j = 0; j < rows; j++)
            {
                band.Slice(j * width, width).CopyTo(MemoryMarshal.Cast<byte, float>(access[y0 + j]));
            }
        }
    }

    /// <summary>Filters <paramref name="count"/> columns of the plane from <paramref name="x0"/> down, in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RecursePlaneDown(in Recursion recursion, PixelPlane<GrayF32> plane, int x0, int count, float[] causal)
    {
        int height = plane.Height, lanes = Vector<float>.Count, strip = Columns * lanes, radius = recursion.Radius;
        ref float forward = ref MemoryMarshal.GetArrayDataReference(causal);

        // A strip short of columns at the right edge goes through padded copies.
        Span<float> padded = stackalloc float[strip];
        Span<float> behindPadded = stackalloc float[strip];
        padded.Clear();
        behindPadded.Clear();
        Span<Section> states = stackalloc Section[Columns];
        ref float line = ref Strip(plane, 0, x0, count, padded);
        for (int k = 0; k < Columns; k++)
        {
            states[k] = recursion.Forwards(Vector.LoadUnsafe(ref line, (nuint)(k * lanes)));
        }

        for (int y = 0; y < height; y++)
        {
            line = ref Strip(plane, y, x0, count, padded);
            ref float past = ref Strip(plane, Math.Max(0, y - radius - 1), x0, count, behindPadded);
            for (int k = 0; k < Columns; k++)
            {
                recursion.Forward(ref states[k], Vector.LoadUnsafe(ref line, (nuint)(k * lanes)), Vector.LoadUnsafe(ref past, (nuint)(k * lanes)))
                    .StoreUnsafe(ref forward, (nuint)((y * strip) + (k * lanes)));
            }
        }

        line = ref Strip(plane, height - 1, x0, count, padded);
        for (int k = 0; k < Columns; k++)
        {
            states[k] = recursion.Backwards(Vector.LoadUnsafe(ref line, (nuint)(k * lanes)));
        }

        // The sums go where the forwards ones were: the plane is still read, a radius behind.
        Vector<float> most = new(255);
        for (int y = height - 1; y >= 0; y--)
        {
            line = ref Strip(plane, y, x0, count, padded);
            ref float past = ref Strip(plane, Math.Min(height - 1, y + radius), x0, count, behindPadded);
            for (int k = 0; k < Columns; k++)
            {
                nuint at = (nuint)((y * strip) + (k * lanes));
                Vector<float> behind = recursion.Backward(ref states[k], Vector.LoadUnsafe(ref line, (nuint)(k * lanes)), Vector.LoadUnsafe(ref past, (nuint)(k * lanes)));
                Vector<float> value = (Vector.LoadUnsafe(ref forward, at) + behind) * recursion.Norm;
                Vector.Min(Vector.Max(value, Vector<float>.Zero), most).StoreUnsafe(ref forward, at);
            }
        }

        for (int y = 0; y < height; y++)
        {
            causal.AsSpan(y * strip, count).CopyTo(MemoryMarshal.Cast<GrayF32, float>(plane.Row(y)).Slice(x0, count));
        }
    }

    /// <summary>Returns the strip's values in row <paramref name="y"/>: the row itself, or a copy in <paramref name="padded"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref float Strip(PixelPlane<GrayF32> plane, int y, int x0, int count, Span<float> padded)
    {
        Span<float> row = MemoryMarshal.Cast<GrayF32, float>(plane.Row(y)).Slice(x0, count);
        if (count == padded.Length)
        {
            return ref MemoryMarshal.GetReference(row);
        }

        row.CopyTo(padded);
        return ref MemoryMarshal.GetReference(padded);
    }

    /// <summary>The two sections' states, real and imaginary parts.</summary>
    private struct Section
    {
        internal Vector<float> R0, I0, R1, I1;
    }

    /// <summary>
    /// Deriche's fit of the Gaussian, k(n) = Σ Re(α z^|n|) over two complex pairs, cut at a radius R: forwards
    /// y[n] = α x[n] + z y[n−1] − α z^(R+1) x[n−R−1], backwards u[n] = z (α x[n+1] + u[n+1]) − α z^(R+1) x[n+R+1].
    /// </summary>
    private readonly struct Recursion
    {
        private readonly Vector<float> _alpha0Real, _alpha0Imaginary, _pole0Real, _pole0Imaginary, _tail0Real, _tail0Imaginary;
        private readonly Vector<float> _alpha1Real, _alpha1Imaginary, _pole1Real, _pole1Imaginary, _tail1Real, _tail1Imaginary;

        // The states per unit of an end pixel repeated for ever: α (1 − z^(R+1)) / (1 − z) forwards, α (z − z^(R+1)) / (1 − z)
        // backwards.
        private readonly Vector<float> _start0Real, _start0Imaginary, _start1Real, _start1Imaginary;
        private readonly Vector<float> _end0Real, _end0Imaginary, _end1Real, _end1Imaginary;

        internal Recursion(double sigma, int radius)
        {
            Radius = radius;
            Complex alpha0 = new(1.68, -3.735), alpha1 = new(-0.6803, 0.2598);
            Complex rate0 = new Complex(-1.783, 0.6318) / sigma, rate1 = new Complex(-1.723, 1.997) / sigma;
            Complex pole0 = Complex.Exp(rate0), pole1 = Complex.Exp(rate1);
            Complex last0 = Complex.Exp(rate0 * (radius + 1)), last1 = Complex.Exp(rate1 * (radius + 1));
            Complex tail0 = -alpha0 * last0, tail1 = -alpha1 * last1;
            Complex start0 = alpha0 * (1 - last0) / (1 - pole0), start1 = alpha1 * (1 - last1) / (1 - pole1);
            Complex end0 = start0 - alpha0, end1 = start1 - alpha1;
            Norm = new((float)(1 / (start0.Real + start1.Real + end0.Real + end1.Real)));
            (_alpha0Real, _alpha0Imaginary, _pole0Real, _pole0Imaginary) = (Of(alpha0.Real), Of(alpha0.Imaginary), Of(pole0.Real), Of(pole0.Imaginary));
            (_alpha1Real, _alpha1Imaginary, _pole1Real, _pole1Imaginary) = (Of(alpha1.Real), Of(alpha1.Imaginary), Of(pole1.Real), Of(pole1.Imaginary));
            (_tail0Real, _tail0Imaginary, _tail1Real, _tail1Imaginary) = (Of(tail0.Real), Of(tail0.Imaginary), Of(tail1.Real), Of(tail1.Imaginary));
            (_start0Real, _start0Imaginary, _start1Real, _start1Imaginary) = (Of(start0.Real), Of(start0.Imaginary), Of(start1.Real), Of(start1.Imaginary));
            (_end0Real, _end0Imaginary, _end1Real, _end1Imaginary) = (Of(end0.Real), Of(end0.Imaginary), Of(end1.Real), Of(end1.Imaginary));

            static Vector<float> Of(double value) => new((float)value);
        }

        /// <summary>Gets the farthest pixel on each side that weighs in.</summary>
        internal int Radius { get; }

        /// <summary>Gets what the two directions' sum is multiplied by for the weights to add to 1.</summary>
        internal Vector<float> Norm { get; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Section Forwards(Vector<float> edge) => new()
        {
            R0 = edge * _start0Real,
            I0 = edge * _start0Imaginary,
            R1 = edge * _start1Real,
            I1 = edge * _start1Imaginary,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Section Backwards(Vector<float> edge) => new()
        {
            R0 = edge * _end0Real,
            I0 = edge * _end0Imaginary,
            R1 = edge * _end1Real,
            I1 = edge * _end1Imaginary,
        };

        /// <summary>
        /// Takes in <paramref name="x"/>, takes out <paramref name="past"/> (R + 1 pixels back), and returns the forwards sum up
        /// to <paramref name="x"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector<float> Forward(ref Section s, Vector<float> x, Vector<float> past)
        {
            Vector<float> r0 = Vector.FusedMultiplyAdd(x, _alpha0Real, Vector.FusedMultiplyAdd(past, _tail0Real, Vector.FusedMultiplyAdd(s.R0, _pole0Real, -(s.I0 * _pole0Imaginary))));
            s.I0 = Vector.FusedMultiplyAdd(x, _alpha0Imaginary, Vector.FusedMultiplyAdd(past, _tail0Imaginary, Vector.FusedMultiplyAdd(s.R0, _pole0Imaginary, s.I0 * _pole0Real)));
            s.R0 = r0;
            Vector<float> r1 = Vector.FusedMultiplyAdd(x, _alpha1Real, Vector.FusedMultiplyAdd(past, _tail1Real, Vector.FusedMultiplyAdd(s.R1, _pole1Real, -(s.I1 * _pole1Imaginary))));
            s.I1 = Vector.FusedMultiplyAdd(x, _alpha1Imaginary, Vector.FusedMultiplyAdd(past, _tail1Imaginary, Vector.FusedMultiplyAdd(s.R1, _pole1Imaginary, s.I1 * _pole1Real)));
            s.R1 = r1;
            return r0 + r1;
        }

        /// <summary>
        /// Returns the backwards sum of what came after <paramref name="x"/>, then takes it in and takes out
        /// <paramref name="past"/> (R pixels after it).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector<float> Backward(ref Section s, Vector<float> x, Vector<float> past)
        {
            Vector<float> after = s.R0 + s.R1;
            Vector<float> v0 = Vector.FusedMultiplyAdd(x, _alpha0Real, s.R0), w0 = Vector.FusedMultiplyAdd(x, _alpha0Imaginary, s.I0);
            Vector<float> v1 = Vector.FusedMultiplyAdd(x, _alpha1Real, s.R1), w1 = Vector.FusedMultiplyAdd(x, _alpha1Imaginary, s.I1);
            s.R0 = Vector.FusedMultiplyAdd(past, _tail0Real, Vector.FusedMultiplyAdd(v0, _pole0Real, -(w0 * _pole0Imaginary)));
            s.I0 = Vector.FusedMultiplyAdd(past, _tail0Imaginary, Vector.FusedMultiplyAdd(v0, _pole0Imaginary, w0 * _pole0Real));
            s.R1 = Vector.FusedMultiplyAdd(past, _tail1Real, Vector.FusedMultiplyAdd(v1, _pole1Real, -(w1 * _pole1Imaginary)));
            s.I1 = Vector.FusedMultiplyAdd(past, _tail1Imaginary, Vector.FusedMultiplyAdd(v1, _pole1Imaginary, w1 * _pole1Real));
            return after;
        }
    }
}
