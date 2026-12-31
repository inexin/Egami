using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Egami.Formats.Jxl;

/// <summary>
/// The restoration filters (Annex J) and the non-separable upsampling (K.2), on float planes with mirrored edges: Gaborish,
/// the edge-preserving filter's up to three steps, and 2×, 4× and 8× upsampling. Ported from jxl-oxide's jxl-render.
/// </summary>
internal static class JxlFilters
{
    internal static readonly float[] Up2 =
    [
        -0.01716200f, -0.03452303f, -0.04022174f, -0.02921014f, -0.00624645f, 0.14111091f, 0.28896755f, 0.00278718f,
        -0.01610267f, 0.56661550f, 0.03777607f, -0.01986694f, -0.03144731f, -0.01185068f, -0.00213539f,
    ];

    internal static readonly float[] Up4 =
    [
        -0.02419067f, -0.03491987f, -0.03693351f, -0.03094285f, -0.00529785f, -0.01663432f, -0.03556863f, -0.03888905f,
        -0.03516850f, -0.00989469f, 0.23651958f, 0.33392945f, -0.01073543f, -0.01313181f, -0.03556694f, 0.13048175f,
        0.40103025f, 0.03951150f, -0.02077584f, 0.46914198f, -0.00209270f, -0.01484589f, -0.04064806f, 0.18942530f,
        0.56279892f, 0.06674400f, -0.02335494f, -0.03551682f, -0.00754830f, -0.02267919f, -0.02363578f, 0.00315804f,
        -0.03399098f, -0.01359519f, -0.00091653f, -0.00335467f, -0.01163294f, -0.01610294f, -0.00974088f, -0.00191622f,
        -0.01095446f, -0.03198464f, -0.04455121f, -0.02799790f, -0.00645912f, 0.06390599f, 0.22963888f, 0.00630981f,
        -0.01897349f, 0.67537268f, 0.08483369f, -0.02534994f, -0.02205197f, -0.01667999f, -0.00384443f,
    ];

    internal static readonly float[] Up8 =
    [
        -0.02928613f, -0.03706353f, -0.03783812f, -0.03324558f, -0.00447632f, -0.02519406f, -0.03752601f, -0.03901508f,
        -0.03663285f, -0.00646649f, -0.02066407f, -0.03838633f, -0.04002101f, -0.03900035f, -0.00901973f, -0.01626393f,
        -0.03954148f, -0.04046620f, -0.03979621f, -0.01224485f, 0.29895328f, 0.35757708f, -0.02447552f, -0.01081748f,
        -0.04314594f, 0.23903219f, 0.41119301f, -0.00573046f, -0.01450239f, -0.04246845f, 0.17567618f, 0.45220643f,
        0.02287757f, -0.01936783f, -0.03583255f, 0.11572472f, 0.47416733f, 0.06284440f, -0.02685066f, 0.42720050f,
        -0.02248939f, -0.01155273f, -0.04562755f, 0.28689496f, 0.49093869f, -0.00007891f, -0.01545926f, -0.04562659f,
        0.21238920f, 0.53980934f, 0.03369474f, -0.02070211f, -0.03866988f, 0.14229550f, 0.56593398f, 0.08045181f,
        -0.02888298f, -0.03680918f, -0.00542229f, -0.02920477f, -0.02788574f, -0.02118180f, -0.03942402f, -0.00775547f,
        -0.02433614f, -0.03193943f, -0.02030828f, -0.04044014f, -0.01074016f, -0.01930822f, -0.03620399f, -0.01974125f,
        -0.03919545f, -0.01456093f, -0.00045072f, -0.00360110f, -0.01020207f, -0.01231907f, -0.00638988f, -0.00071592f,
        -0.00279122f, -0.00957115f, -0.01288327f, -0.00730937f, -0.00107783f, -0.00210156f, -0.00890705f, -0.01317668f,
        -0.00813895f, -0.00153491f, -0.02128481f, -0.04173044f, -0.04831487f, -0.03293190f, -0.00525260f, -0.01720322f,
        -0.04052736f, -0.05045706f, -0.03607317f, -0.00738030f, -0.01341764f, -0.03965629f, -0.05151616f, -0.03814886f,
        -0.01005819f, 0.18968273f, 0.33063684f, -0.01300105f, -0.01372950f, -0.04017465f, 0.13727832f, 0.36402234f,
        0.01027890f, -0.01832107f, -0.03365072f, 0.08734506f, 0.38194295f, 0.04338228f, -0.02525993f, 0.56408126f,
        0.00458352f, -0.01648227f, -0.04887868f, 0.24585519f, 0.62026135f, 0.04314807f, -0.02213737f, -0.04158014f,
        0.16637289f, 0.65027023f, 0.09621636f, -0.03101388f, -0.04082742f, -0.00904519f, -0.02790922f, -0.02117818f,
        0.00798662f, -0.03995711f, -0.01243427f, -0.02231705f, -0.02946266f, 0.00992055f, -0.03600283f, -0.01684920f,
        -0.00111684f, -0.00411204f, -0.01297130f, -0.01723725f, -0.01022545f, -0.00165306f, -0.00313110f, -0.01218016f,
        -0.01763266f, -0.01125620f, -0.00231663f, -0.01374149f, -0.03797620f, -0.05142937f, -0.03117307f, -0.00581914f,
        -0.01064003f, -0.03608089f, -0.05272168f, -0.03375670f, -0.00795586f, 0.09628104f, 0.27129991f, -0.00353779f,
        -0.01734151f, -0.03153981f, 0.05686230f, 0.28500998f, 0.02230594f, -0.02374955f, 0.68214326f, 0.05018048f,
        -0.02320852f, -0.04383616f, 0.18459474f, 0.71517975f, 0.10805613f, -0.03263677f, -0.03637639f, -0.01394373f,
        -0.02511203f, -0.01728636f, 0.05407331f, -0.02867568f, -0.01893131f, -0.00240854f, -0.00446511f, -0.01636187f,
        -0.02377053f, -0.01522848f, -0.00333334f, -0.00819975f, -0.02964169f, -0.04499287f, -0.02745350f, -0.00612408f,
        0.02727416f, 0.19446600f, 0.00159832f, -0.02232473f, 0.74982506f, 0.11452620f, -0.03348048f, -0.01605681f,
        -0.02070339f, -0.00458223f,
    ];

    /// <summary>Mirrors an index into 0 to <paramref name="length"/> - 1 (-1 is 0, -2 is 1, length is length - 1).</summary>
    internal static int Mirror(int i, int length)
    {
        while (true)
        {
            if (i < 0)
            {
                i = -(i + 1);
            }
            else if (i >= length)
            {
                i = (2 * length) - i - 1;
            }
            else
            {
                return i;
            }
        }
    }

    /// <summary>Gaborish (J.2): a 3×3 convolution of each plane with its own side and diagonal weights, normalized.</summary>
    internal static void Gaborish(float[][] planes, int width, int height, int stride, float[] weights, JxlParallel parallel)
    {
        // One new plane: each channel's result takes its place, and the plane it replaces holds the next channel's result.
        float[] output = new float[planes[0].Length];
        for (int c = 0; c < 3; c++)
        {
            float w0 = weights[2 * c];
            float w1 = weights[(2 * c) + 1];
            float norm = 1 / (1 + (4 * w0) + (4 * w1));
            float[] p = planes[c];
            parallel.For(height, y =>
            {
                int up = Mirror(y - 1, height) * stride;
                int row = y * stride;
                int down = Mirror(y + 1, height) * stride;
                int x0 = 0;
                if (Vector.IsHardwareAccelerated && width > Vector<float>.Count + 2)
                {
                    // The same additions in the same order as below, several pixels at a time.
                    Vector<float> vw0 = new(w0);
                    Vector<float> vw1 = new(w1);
                    Vector<float> vnorm = new(norm);
                    int lanes = Vector<float>.Count;
                    int end = 1 + ((width - 2) / lanes * lanes);
                    for (int x = 1; x < end; x += lanes)
                    {
                        Vector<float> side = new Vector<float>(p, up + x) + new Vector<float>(p, down + x) + new Vector<float>(p, row + x - 1) + new Vector<float>(p, row + x + 1);
                        Vector<float> diag = new Vector<float>(p, up + x - 1) + new Vector<float>(p, up + x + 1) + new Vector<float>(p, down + x - 1) + new Vector<float>(p, down + x + 1);
                        (MulAdd(diag, vw1, MulAdd(side, vw0, new Vector<float>(p, row + x))) * vnorm).CopyTo(output, row + x);
                    }

                    GaborishPixel(p, output, 0, up, row, down, width, w0, w1, norm);
                    x0 = end;
                }

                for (int x = x0; x < width; x++)
                {
                    int l = Mirror(x - 1, width);
                    int r = Mirror(x + 1, width);
                    float side = p[up + x] + p[down + x] + p[row + l] + p[row + r];
                    float diag = p[up + l] + p[up + r] + p[down + l] + p[down + r];
                    output[row + x] = MulAdd(diag, w1, MulAdd(side, w0, p[row + x])) * norm;
                }
            }, minimumPerThread: 16);

            (planes[c], output) = (output, p);
        }
    }

    /// <summary>a · b + c, fused where the processor has FMA (as <see cref="MulAdd(Vector{float}, Vector{float}, Vector{float})"/> is), so every filter path agrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float MulAdd(float a, float b, float c) => System.Runtime.Intrinsics.X86.Fma.IsSupported ? MathF.FusedMultiplyAdd(a, b, c) : (a * b) + c;

    /// <summary>a · b + c, fused where the processor has FMA.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector<float> MulAdd(Vector<float> a, Vector<float> b, Vector<float> c) =>
        System.Runtime.Intrinsics.X86.Fma.IsSupported && Vector<float>.Count == 8
            ? System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(a.AsVector256(), b.AsVector256(), c.AsVector256()).AsVector()
            : (a * b) + c;

    /// <summary>max(0, v) as the processor computes it (NaN gives 0, in lanes the callers do not choose).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector<float> MaxZero(Vector<float> v) =>
        System.Runtime.Intrinsics.X86.Avx.IsSupported && Vector<float>.Count == 8
            ? System.Runtime.Intrinsics.X86.Avx.Max(v.AsVector256(), System.Runtime.Intrinsics.Vector256<float>.Zero).AsVector()
            : Vector.Max(Vector<float>.Zero, v);

    private static void GaborishPixel(float[] p, float[] output, int x, int up, int row, int down, int width, float w0, float w1, float norm)
    {
        int l = Mirror(x - 1, width);
        int r = Mirror(x + 1, width);
        float side = p[up + x] + p[down + x] + p[row + l] + p[row + r];
        float diag = p[up + l] + p[up + r] + p[down + l] + p[down + r];
        output[row + x] = MulAdd(diag, w1, MulAdd(side, w0, p[row + x])) * norm;
    }

    /// <summary>
    /// The edge-preserving filter (J.3): steps 0 (only with 3 iterations), 1 and 2 (with 2 or 3), each a weighted mean over a
    /// small kernel whose weights fall with the summed absolute differences of the surrounding patches.
    /// </summary>
    internal static void Epf(float[][] planes, int width, int height, int stride, JxlLoopFilter lf, Func<int, int, float> sigmaOfBlock, JxlParallel parallel)
    {
        // Uninitialized, as pooled arrays were (the steps write every sample they read back), and of the planes' exact size.
        int length = planes[0].Length;
        float[][] scratch = [GC.AllocateUninitializedArray<float>(length), GC.AllocateUninitializedArray<float>(length), GC.AllocateUninitializedArray<float>(length)];
        if (lf.EpfIterations == 3)
        {
            EpfStep(0, planes, scratch, width, height, stride, lf, sigmaOfBlock, parallel);
            Swap(planes, scratch);
        }

        EpfStep(1, planes, scratch, width, height, stride, lf, sigmaOfBlock, parallel);
        Swap(planes, scratch);
        if (lf.EpfIterations >= 2)
        {
            EpfStep(2, planes, scratch, width, height, stride, lf, sigmaOfBlock, parallel);
            Swap(planes, scratch);
        }
    }

    /// <summary>Upsamples a plane by 2, 4 or 8 with the 5×5 kernels of the image header (or their defaults), clamped to the window's range.</summary>
    internal static float[] Upsample(float[] plane, int width, int height, int stride, int factor, JxlImageHeader image, JxlParallel parallel)
    {
        float[] weights = factor switch
        {
            2 => image.Upsampling2Weights ?? Up2,
            4 => image.Upsampling4Weights ?? Up4,
            _ => image.Upsampling8Weights ?? Up8,
        };
        int matN = factor / 2;
        float[] kernels = new float[matN * matN * 25];
        int wi = 0;
        for (int y = 0; y < 5 * matN; y++)
        {
            int my = y / 5;
            int ky = y % 5;
            for (int x = y; x < 5 * matN; x++)
            {
                int mx = x / 5;
                int kx = x % 5;
                float w = weights[wi++];
                kernels[(((my * matN) + mx) * 25) + (ky * 5) + kx] = w;
                kernels[(((mx * matN) + my) * 25) + (kx * 5) + ky] = w;
            }
        }

        int outWidth = width * factor;
        int outHeight = height * factor;
        float[] output = new float[(long)outWidth * outHeight];

        // The weights of each of the factor² output places of one input sample, in the order of its 5 × 5 window.
        float[] taps = ArrayPool<float>.Shared.Rent(factor * factor * 25);
        for (int place = 0; place < factor * factor; place++)
        {
            int oy = place / factor;
            int ox = place % factor;
            int kernel = ((Math.Min(oy, factor - oy - 1) * matN) + Math.Min(ox, factor - ox - 1)) * 25;
            for (int i = 0; i < 25; i++)
            {
                int ky = oy >= matN ? 4 - (i / 5) : i / 5;
                int kx = ox >= matN ? 4 - (i % 5) : i % 5;
                taps[(place * 25) + i] = kernels[kernel + (ky * 5) + kx];
            }
        }

        // A file a few dozen bytes long can ask for millions of pixels of this (#777), so a vector of input samples is worked
        // at a time, from a copy of the band's rows with their mirrored edges, and their window's range is found once for all
        // of their output places.
        int lanes = Vector<float>.Count;
        int padded = (width + lanes - 1) / lanes * lanes;
        int rowLength = padded + 4;
        parallel.Rows(height, (top, bottom) =>
        {
            ArrayPool<float> pool = ArrayPool<float>.Shared;
            float[] window = pool.Rent((bottom - top + 4) * rowLength);
            float[] low = pool.Rent(padded);
            float[] high = pool.Rent(padded);
            float[] values = pool.Rent(padded);
            try
            {
                for (int y = top - 2; y < bottom + 2; y++)
                {
                    Span<float> row = window.AsSpan((y - top + 2) * rowLength, rowLength);
                    ReadOnlySpan<float> source = plane.AsSpan(Mirror(y, height) * stride, width);
                    source.CopyTo(row[2..]);
                    row[0] = source[Mirror(-2, width)];
                    row[1] = source[Mirror(-1, width)];
                    for (int x = width; x < rowLength - 2; x++)
                    {
                        row[x + 2] = source[Mirror(x, width)];
                    }
                }

                for (int y = top; y < bottom; y++)
                {
                    int first = (y - top) * rowLength;
                    for (int x = 0; x < padded; x += lanes)
                    {
                        Vector<float> min = new(float.PositiveInfinity);
                        Vector<float> max = new(float.NegativeInfinity);
                        for (int i = 0; i < 25; i++)
                        {
                            Vector<float> sample = new(window, first + (i / 5 * rowLength) + x + (i % 5));
                            min = Vector.Min(min, sample);
                            max = Vector.Max(max, sample);
                        }

                        min.CopyTo(low, x);
                        max.CopyTo(high, x);
                    }

                    for (int place = 0; place < factor * factor; place++)
                    {
                        ReadOnlySpan<float> weights = taps.AsSpan(place * 25, 25);
                        for (int x = 0; x < padded; x += lanes)
                        {
                            Vector<float> sum = Vector<float>.Zero;
                            for (int i = 0; i < 25; i++)
                            {
                                sum += new Vector<float>(window, first + (i / 5 * rowLength) + x + (i % 5)) * weights[i];
                            }

                            // Clamped to the window's range, or NaN where the window's minimum is not finite.
                            Vector<float> min = new(low, x);
                            Vector<float> max = new(high, x);
                            Vector<float> clamped = Vector.ConditionalSelect(Vector.LessThan(sum, min), min,
                                Vector.ConditionalSelect(Vector.GreaterThan(sum, max), max, sum));
                            Vector<int> finite = Vector.LessThan(Vector.Abs(min), new Vector<float>(float.PositiveInfinity));
                            Vector.ConditionalSelect(finite, clamped, new Vector<float>(float.NaN)).CopyTo(values, x);
                        }

                        long at = ((((long)y * factor) + (place / factor)) * outWidth) + (place % factor);
                        for (int x = 0; x < width; x++)
                        {
                            output[at + ((long)x * factor)] = values[x];
                        }
                    }
                }
            }
            finally
            {
                pool.Return(window);
                pool.Return(low);
                pool.Return(high);
                pool.Return(values);
            }
        }, band: 16);

        ArrayPool<float>.Shared.Return(taps);
        return output;
    }

    private static void Swap(float[][] a, float[][] b)
    {
        for (int c = 0; c < 3; c++)
        {
            (a[c], b[c]) = (b[c], a[c]);
        }
    }

    private static void EpfStep(int step, float[][] input, float[][] output, int width, int height, int stride, JxlLoopFilter lf, Func<int, int, float> sigmaOfBlock, JxlParallel parallel)
    {
        int[] kernel = step == 0 ? EpfKernel0 : EpfKernel12;
        int[] dist = step switch { 0 => EpfDistance0, 1 => EpfDistance1, _ => EpfDistance2 };
        float stepMultiplier = step == 0 ? lf.Pass0SigmaScale : step == 2 ? lf.Pass2SigmaScale : 1;
        float border = lf.BorderSadMul;
        float[] scale = lf.ChannelScale;
        int reachY = dist.Where((_, i) => i % 2 == 1).Max(Math.Abs);
        int reachX = dist.Where((_, i) => i % 2 == 0).Max(Math.Abs);
        int taps = kernel.Length / 2;

        // A band of rows at a time: the weighted patch difference |p(z + tap) − p(z)| of the three channels is worked out once
        // for each tap and each place the band's patches cover (libjxl's way), then each pixel sums its patches for every tap
        // in one pass, in the taps' order.
        parallel.Rows(height, (top, bottom) =>
        {
            int rows = bottom - top;
            int wRows = rows + (2 * reachY);
            int wWidth = width + (2 * reachX);
            int plane = wRows * wWidth;
            ArrayPool<float> pool = ArrayPool<float>.Shared;
            float[] factor = pool.Rent(rows * width);
            float[] w = pool.Rent(plane * taps);
            try
            {
                float scaleFactor = 6.6f * (MathF.Sqrt(0.5f) - 1);
                float inner = stepMultiplier;
                float edge = stepMultiplier * border;
                for (int y = top; y < bottom; y++)
                {
                    bool yBorder = ((y + 1) & 6) == 0;
                    int b = (y - top) * width;
                    for (int bx = 0; bx * 8 < width; bx++)
                    {
                        // The same value as 6.6 (√0.5 − 1) / sigma · sm, worked out once a block.
                        float sigma = sigmaOfBlock(bx, y / 8);
                        float t = scaleFactor / sigma;
                        float fi = sigma < 0.3f ? float.NaN : t * (yBorder ? edge : inner);
                        float fe = sigma < 0.3f ? float.NaN : t * edge;
                        int x0 = bx * 8;
                        int x1 = Math.Min(width, x0 + 8);
                        for (int x = x0; x < x1; x++)
                        {
                            factor[b + x] = (x & 7) is 0 or 7 ? fe : fi;
                        }
                    }
                }

                for (int k = 0; k < taps; k++)
                {
                    for (int r = 0; r < wRows; r++)
                    {
                        EpfDifferences(input, w.AsSpan((k * plane) + (r * wWidth), wWidth), top - reachY + r, kernel[2 * k], kernel[(2 * k) + 1], reachX, width, height, stride, scale);
                    }
                }

                for (int y = top; y < bottom; y++)
                {
                    EpfRow(input, output, w, plane, wWidth, reachX, reachY, y - top, y, kernel, dist, width, height, stride, factor.AsSpan((y - top) * width, width));
                }
            }
            finally
            {
                pool.Return(factor);
                pool.Return(w);
            }
        }, band: 8);
    }

    /// <summary>
    /// Writes the weighted three-channel difference |p(z + tap) − p(z)| for row <paramref name="r"/> and every z from −reach to
    /// width + reach − 1, mirroring each sample's place at the edges as the patch sums need.
    /// </summary>
    private static void EpfDifferences(float[][] input, Span<float> w, int r, int tx, int ty, int reachX, int width, int height, int stride, float[] scale)
    {
        int rowB = Mirror(r, height) * stride;
        int rowA = Mirror(r + ty, height) * stride;
        float[] p0 = input[0];
        float[] p1 = input[1];
        float[] p2 = input[2];
        float k0 = scale[0];
        float k1 = scale[1];
        float k2 = scale[2];

        // Where neither z nor z + tap leaves the row, no place is mirrored.
        int lo = Math.Max(0, -tx);
        int hi = Math.Min(width, width - tx);
        int z = -reachX;
        for (; z < lo; z++)
        {
            w[z + reachX] = EpfDifference(p0, p1, p2, rowA + Mirror(z + tx, width), rowB + Mirror(z, width), k0, k1, k2);
        }

        if (Vector.IsHardwareAccelerated)
        {
            ref float r0 = ref MemoryMarshal.GetArrayDataReference(p0);
            ref float r1 = ref MemoryMarshal.GetArrayDataReference(p1);
            ref float r2 = ref MemoryMarshal.GetArrayDataReference(p2);
            ref float wr = ref MemoryMarshal.GetReference(w);
            Vector<float> v0 = new(k0);
            Vector<float> v1 = new(k1);
            Vector<float> v2 = new(k2);
            int lanes = Vector<float>.Count;
            for (; z + lanes <= hi; z += lanes)
            {
                int a = rowA + z + tx;
                int b = rowB + z;
                Vector<float> d = MulAdd(v2, Vector.Abs(Load(ref r2, a) - Load(ref r2, b)), MulAdd(v1, Vector.Abs(Load(ref r1, a) - Load(ref r1, b)), v0 * Vector.Abs(Load(ref r0, a) - Load(ref r0, b))));
                Unsafe.WriteUnaligned(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref wr, z + reachX)), d);
            }
        }

        for (; z < hi; z++)
        {
            w[z + reachX] = EpfDifference(p0, p1, p2, rowA + z + tx, rowB + z, k0, k1, k2);
        }

        for (; z < width + reachX; z++)
        {
            w[z + reachX] = EpfDifference(p0, p1, p2, rowA + Mirror(z + tx, width), rowB + Mirror(z, width), k0, k1, k2);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float EpfDifference(float[] p0, float[] p1, float[] p2, int a, int b, float k0, float k1, float k2)
    {
        return MulAdd(k2, MathF.Abs(p2[a] - p2[b]), MulAdd(k1, MathF.Abs(p1[a] - p1[b]), k0 * MathF.Abs(p0[a] - p0[b])));
    }

    /// <summary>Filters row <paramref name="y"/>: for each pixel and tap, the patch sum, its weight and the weighted sample, then the mean.</summary>
    private static void EpfRow(float[][] input, float[][] output, float[] w, int plane, int wWidth, int reachX, int reachY, int row, int y, int[] kernel, int[] dist,
        int width, int height, int stride, Span<float> factor)
    {
        int taps = kernel.Length / 2;
        int n = dist.Length / 2;
        Span<int> around = stackalloc int[n * taps];
        Span<int> tapRows = stackalloc int[taps];
        for (int k = 0; k < taps; k++)
        {
            for (int i = 0; i < n; i++)
            {
                around[(k * n) + i] = (k * plane) + ((row + reachY + dist[(2 * i) + 1]) * wWidth) + reachX + dist[2 * i];
            }

            tapRows[k] = Mirror(y + kernel[(2 * k) + 1], height) * stride;
        }

        // The pixels whose taps all stay inside the row need no mirroring.
        int reach = kernel.Where((_, i) => i % 2 == 0).Max(Math.Abs);
        int lo = Math.Min(width, reach);
        int hi = Math.Max(lo, width - reach);
        int at = y * stride;
        int x = 0;
        for (; x < lo; x++)
        {
            EpfRowPixel(input, output, w, around, tapRows, kernel, n, x, at, width, factor[x]);
        }

        if (Vector.IsHardwareAccelerated)
        {
            ref float wr = ref MemoryMarshal.GetArrayDataReference(w);
            ref float r0 = ref MemoryMarshal.GetArrayDataReference(input[0]);
            ref float r1 = ref MemoryMarshal.GetArrayDataReference(input[1]);
            ref float r2 = ref MemoryMarshal.GetArrayDataReference(input[2]);
            int lanes = Vector<float>.Count;
            for (; x + lanes <= hi; x += lanes)
            {
                Vector<float> f = new(factor[x..]);
                Vector<float> c0 = Load(ref r0, at + x);
                Vector<float> c1 = Load(ref r1, at + x);
                Vector<float> c2 = Load(ref r2, at + x);
                Vector<float> s0 = c0;
                Vector<float> s1 = c1;
                Vector<float> s2 = c2;
                Vector<float> sumW = Vector<float>.One;
                for (int k = 0; k < taps; k++)
                {
                    int o = k * n;
                    Vector<float> d = Load(ref wr, around[o] + x);
                    for (int i = 1; i < n; i++)
                    {
                        d += Load(ref wr, around[o + i] + x);
                    }

                    Vector<float> weight = MaxZero(MulAdd(d, f, Vector<float>.One));
                    int t = tapRows[k] + x + kernel[2 * k];
                    sumW += weight;
                    s0 = MulAdd(weight, Load(ref r0, t), s0);
                    s1 = MulAdd(weight, Load(ref r1, t), s1);
                    s2 = MulAdd(weight, Load(ref r2, t), s2);
                }

                // Pixels the filter leaves as they are (a NaN factor) keep their input.
                Vector<int> filtered = Vector.Equals(f, f);
                Vector<float> inverse = Vector<float>.One / sumW;
                Vector.ConditionalSelect(filtered, s0 * inverse, c0).CopyTo(output[0], at + x);
                Vector.ConditionalSelect(filtered, s1 * inverse, c1).CopyTo(output[1], at + x);
                Vector.ConditionalSelect(filtered, s2 * inverse, c2).CopyTo(output[2], at + x);
            }
        }

        for (; x < width; x++)
        {
            EpfRowPixel(input, output, w, around, tapRows, kernel, n, x, at, width, factor[x]);
        }
    }

    private static void EpfRowPixel(float[][] input, float[][] output, float[] w, ReadOnlySpan<int> around, ReadOnlySpan<int> tapRows, int[] kernel, int n, int x, int at, int width, float factor)
    {
        float[] p0 = input[0];
        float[] p1 = input[1];
        float[] p2 = input[2];
        if (float.IsNaN(factor))
        {
            output[0][at + x] = p0[at + x];
            output[1][at + x] = p1[at + x];
            output[2][at + x] = p2[at + x];
            return;
        }

        float s0 = p0[at + x];
        float s1 = p1[at + x];
        float s2 = p2[at + x];
        float sumW = 1;
        for (int k = 0; k < tapRows.Length; k++)
        {
            int o = k * n;
            float d = w[around[o] + x];
            for (int i = 1; i < n; i++)
            {
                d += w[around[o + i] + x];
            }

            float weight = MathF.Max(0, MulAdd(d, factor, 1));
            int t = tapRows[k] + Mirror(x + kernel[2 * k], width);
            sumW += weight;
            s0 = MulAdd(weight, p0[t], s0);
            s1 = MulAdd(weight, p1[t], s1);
            s2 = MulAdd(weight, p2[t], s2);
        }

        float inverse = 1 / sumW;
        output[0][at + x] = s0 * inverse;
        output[1][at + x] = s1 * inverse;
        output[2][at + x] = s2 * inverse;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<float> Load(ref float origin, int at) => Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref origin, at)));

    private static readonly int[] EpfKernel0 = [0, -2, -1, -1, 0, -1, 1, -1, -2, 0, -1, 0, 1, 0, 2, 0, -1, 1, 0, 1, 1, 1, 0, 2];
    private static readonly int[] EpfKernel12 = [0, -1, 0, 1, -1, 0, 1, 0];
    private static readonly int[] EpfDistance0 = [0, -1, 1, 0, 0, 0, -1, 0, 0, 1];
    private static readonly int[] EpfDistance1 = [0, -1, 0, 0, 0, 1, -1, 0, 1, 0];
    private static readonly int[] EpfDistance2 = [0, 0];
}
