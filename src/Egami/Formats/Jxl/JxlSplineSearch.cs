namespace Egami.Formats.Jxl;

/// <summary>
/// The lossy encoder's spline search (effort 8 and up): thin curvilinear features (hair, wires, strokes of line art) found
/// in the Y plane as ridges and valleys of the Hessian (Steger, "An unbiased detector of curvilinear structures", 1998),
/// linked into curves, each laid through integer control points as the centripetal Catmull-Rom spline that K.4 draws, with its
/// X, Y and B intensity along the curve fitted by least squares to the DCT32 the spline carries and its width chosen from a
/// few constant sigmas. A curve is kept when the drawn spline explains most of the line, and the encoder takes the kept
/// splines out of the image before VarDCT (the decoder draws them back after the restoration filters).
/// </summary>
internal static class JxlSplineSearch
{
    // The decoder's weights (RenderSplines): X, Y and B intensity and sigma per quantized step at a quantization adjustment of 0.
    private static readonly float[] Weights = [0.0042f, 0.075f, 0.07f, 0.3333f];

    // The scale of the Gaussian derivatives, and the line strength (largest Hessian eigenvalue of Y) that starts and continues a curve.
    private const float Scale = 1.0f;
    private const float HighStrength = 0.03f;
    private const float LowStrength = 0.012f;

    // How far from the pixel's center the line's center may be found (a little over half a pixel, so that a line between two
    // rows or columns is found in both).
    private const float MaxOffset = 0.6f;

    // Curves shorter than this (pixels) are left to VarDCT, and longer ones split.
    private const int MinLength = 12;
    private const int MaxLength = 256;

    // The arc length between control points.
    private const float Spacing = 8;

    // How much further off than without it the spline may leave any pixel in X and in Y (B, which the eye forgives most, is not
    // held to a bound).
    private const float MaxWorseX = 0.012f;
    private const float MaxWorseY = 0.3f;

    // The quantization adjustment: 8 halves the steps of the intensities and sigma.
    private const int QuantAdjust = 8;

    // The step of X, Y, B and sigma at the quantization adjustment, as the decoder scales them.
    private static float Step(int c) => Weights[c] / (1 + (QuantAdjust / 8f));

    // The widths tried, in steps of sigma: about 1/3, 1/2, 2/3, 1 and 4/3 pixel.
    private static readonly int[] Sigmas = [2, 3, 4, 6, 8];

    // A width is tried only if the drawn spline takes out at least half the line's energy in Y.
    private const float GainRatio = 0.5f;

    // The estimated saving, in bits per pixel of the frame, below which no spline is drawn: a few splines in a photo save too
    // little for the estimate to be trusted.
    private const float MinGain = 0.05f;

    // The fit's resolution: the falloff by distance in steps of 1/16 pixel, the place along the curve (0 to 31) in 128 bins.
    private const int FalloffSteps = 16;
    private const int Bins = 128;

    /// <summary>A line point: where the line's center is in the pixel, its normal, its strength and whether it is darker than around it.</summary>
    private struct LinePoint
    {
        internal float X;
        internal float Y;
        internal float Nx;
        internal float Ny;
        internal float Strength;
        internal bool Dark;
        internal bool Valid;
    }

    /// <summary>
    /// Finds the splines worth drawing in the XYB planes (<paramref name="stride"/> floats a row) of a frame of
    /// <paramref name="width"/> × <paramref name="height"/>, with the default chroma from luma (X 0, B 1), or null if none is.
    /// </summary>
    internal static JxlSplines? Find(float[][] xyb, int stride, int width, int height, float[] field, float[] qmMul, ParallelOptions parallel)
    {
        if (width < 16 || height < 16)
        {
            return null;
        }

        LinePoint[] points = Detect(xyb[1], stride, width, height, parallel);
        List<List<(float X, float Y)>> curves = Link(points, width, height);
        if (curves.Count == 0)
        {
            return null;
        }

        // Each curve is fitted to what the splines before it left, so a line found twice is drawn once.
        float[][] work = [.. xyb.Select(p => (float[])p.Clone())];
        List<JxlQuantSpline> kept = [];
        float saved = 0;
        long pixels = (long)width * height;
        long length = curves.Sum(c => (long)c.Count), done = 0;
        foreach (List<(float X, float Y)> curve in curves)
        {
            // The strongest curves come first: when they save too little, the rest will not make up for it.
            if (done > length / 16 && saved < MinGain * pixels * done / length / 2)
            {
                return null;
            }

            done += curve.Count;

            if (Fit(curve, work, stride, width, height, field, qmMul) is ({ } spline, int[] touched, float[][] model, float gain))
            {
                kept.Add(spline);
                saved += gain;
                for (int c = 0; c < 3; c++)
                {
                    for (int i = 0; i < touched.Length; i++)
                    {
                        work[c][touched[i]] -= model[c][i];
                    }
                }
            }
        }

        if (kept.Count == 0 || saved < MinGain * pixels)
        {
            return null;
        }

        // The decoder's limits: fewer splines than a quarter of the pixels, control points at most half of them, and the level 10 area.
        kept = [.. kept.Take((int)Math.Min(kept.Count, (pixels / 4) - 1))];
        long total = 0;
        int count = 0;
        while (count < kept.Count && total + kept[count].Points.Length - 1 <= Math.Min(1 << 20, pixels / 2))
        {
            total += kept[count].Points.Length - 1;
            count++;
        }

        kept = kept[..count];
        while (kept.Count > 0 && !JxlFeatures.SplineAreaFits(new JxlSplines([.. kept], QuantAdjust), 0, 1, pixels))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return kept.Count == 0 ? null : new JxlSplines([.. kept], QuantAdjust);
    }

    /// <summary>Writes the splines (K.4) as <see cref="JxlFeatures.ReadSplines"/> reads them, in six contexts.</summary>
    internal static void Write(JxlBitWriter w, JxlSplines splines)
    {
        List<JxlToken> tokens = [new JxlToken(2, (uint)(splines.Splines.Length - 1))];
        for (int s = 0; s < splines.Splines.Length; s++)
        {
            (long x, long y) = splines.Splines[s].Points[0];
            if (s == 0)
            {
                tokens.Add(new JxlToken(1, (uint)x));
                tokens.Add(new JxlToken(1, (uint)y));
            }
            else
            {
                (long px, long py) = splines.Splines[s - 1].Points[0];
                tokens.Add(new JxlToken(1, JxlTreeLearner.PackSigned((int)(x - px))));
                tokens.Add(new JxlToken(1, JxlTreeLearner.PackSigned((int)(y - py))));
            }
        }

        tokens.Add(new JxlToken(0, JxlTreeLearner.PackSigned(splines.QuantAdjust)));
        foreach (JxlQuantSpline spline in splines.Splines)
        {
            (long X, long Y)[] p = spline.Points;
            tokens.Add(new JxlToken(3, (uint)(p.Length - 1)));
            long dx = 0, dy = 0;
            for (int i = 1; i < p.Length; i++)
            {
                long nx = p[i].X - p[i - 1].X, ny = p[i].Y - p[i - 1].Y;
                tokens.Add(new JxlToken(4, JxlTreeLearner.PackSigned((int)(nx - dx))));
                tokens.Add(new JxlToken(4, JxlTreeLearner.PackSigned((int)(ny - dy))));
                (dx, dy) = (nx, ny);
            }

            foreach (int[] channel in spline.Xyb)
            {
                foreach (int q in channel)
                {
                    tokens.Add(new JxlToken(5, JxlTreeLearner.PackSigned(q)));
                }
            }

            foreach (int q in spline.Sigma)
            {
                tokens.Add(new JxlToken(5, JxlTreeLearner.PackSigned(q)));
            }
        }

        List<List<JxlToken>> streams = [tokens];
        JxlEntropyCode code = JxlEntropyCode.Write(w, new JxlHistogramParams { Rle = true }, 6, streams);
        code.WriteTokens(w, streams[0]);
    }

    /// <summary>
    /// Finds the line points of <paramref name="plane"/> (Steger): with Gaussian derivatives at <see cref="Scale"/>, where the
    /// second derivative across the line (the Hessian's eigenvalue of largest magnitude) is strong and the first derivative
    /// along its eigenvector vanishes within the pixel.
    /// </summary>
    private static LinePoint[] Detect(float[] plane, int stride, int width, int height, ParallelOptions parallel)
    {
        int radius = (int)MathF.Ceiling(3 * Scale);
        int size = (2 * radius) + 1;
        float[] g = new float[size], g1 = new float[size], g2 = new float[size];
        float sum = 0;
        for (int k = -radius; k <= radius; k++)
        {
            g[k + radius] = MathF.Exp(-k * k / (2 * Scale * Scale));
            sum += g[k + radius];
        }

        float m1 = 0, m2 = 0, mean2 = 0;
        for (int k = -radius; k <= radius; k++)
        {
            g[k + radius] /= sum;
            g1[k + radius] = -k / (Scale * Scale) * g[k + radius];
            g2[k + radius] = ((k * k / (Scale * Scale * Scale * Scale)) - (1 / (Scale * Scale))) * g[k + radius];
            mean2 += g2[k + radius];
        }

        for (int k = -radius; k <= radius; k++)
        {
            g2[k + radius] -= mean2 / size;
            // (f * g')(x) for f(x) = x is −Σ k g'(k), and (f * g'')(x) for f(x) = x² / 2 is Σ k² g''(k) / 2: both must be 1.
            m1 -= k * g1[k + radius];
            m2 += k * k * g2[k + radius] / 2;
        }

        for (int k = 0; k < size; k++)
        {
            g1[k] /= m1;
            g2[k] /= m2;
        }

        int n = width * height;
        float[] r0 = new float[n], r1 = new float[n], r2 = new float[n];
        Parallel.For(0, height, parallel, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float a = 0, b = 0, c = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    float v = plane[(y * stride) + Math.Clamp(x - k, 0, width - 1)];
                    a += v * g[k + radius];
                    b += v * g1[k + radius];
                    c += v * g2[k + radius];
                }

                (r0[(y * width) + x], r1[(y * width) + x], r2[(y * width) + x]) = (a, b, c);
            }
        });

        LinePoint[] points = new LinePoint[n];
        Parallel.For(0, height, parallel, y =>
        {
            for (int x = 0; x < width; x++)
            {
                float rx = 0, ry = 0, rxx = 0, ryy = 0, rxy = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int at = (Math.Clamp(y - k, 0, height - 1) * width) + x;
                    rx += r1[at] * g[k + radius];
                    rxx += r2[at] * g[k + radius];
                    ry += r0[at] * g1[k + radius];
                    ryy += r0[at] * g2[k + radius];
                    rxy += r1[at] * g1[k + radius];
                }

                float mean = (rxx + ryy) / 2;
                float d = MathF.Sqrt((((rxx - ryy) / 2) * ((rxx - ryy) / 2)) + (rxy * rxy));
                float lambda = MathF.Abs(mean + d) >= MathF.Abs(mean - d) ? mean + d : mean - d;
                if (MathF.Abs(lambda) < LowStrength)
                {
                    continue;
                }

                // The eigenvector of lambda, from whichever row of H − λI is better conditioned.
                float ex = rxy, ey = lambda - rxx;
                float fx = lambda - ryy, fy = rxy;
                if ((fx * fx) + (fy * fy) > (ex * ex) + (ey * ey))
                {
                    (ex, ey) = (fx, fy);
                }

                float norm = MathF.Sqrt((ex * ex) + (ey * ey));
                if (norm < 1e-12f)
                {
                    continue;
                }

                ex /= norm;
                ey /= norm;
                float t = -((rx * ex) + (ry * ey)) / lambda;
                if (MathF.Abs(t * ex) > MaxOffset || MathF.Abs(t * ey) > MaxOffset)
                {
                    continue;
                }

                points[(y * width) + x] = new LinePoint
                {
                    // Within the frame, so that the control points rounded from it are too (the first is coded unsigned).
                    X = Math.Clamp(x + (t * ex), 0, width - 1),
                    Y = Math.Clamp(y + (t * ey), 0, height - 1),
                    Nx = ex,
                    Ny = ey,
                    Strength = MathF.Abs(lambda),
                    Dark = lambda > 0,
                    Valid = true,
                };
            }
        });

        return points;
    }

    private static readonly (int Dx, int Dy)[] Neighbours = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    /// <summary>
    /// Links line points into curves (Steger's linking): from the strongest unused point, both ways along the line, each step to
    /// whichever of the three neighbours ahead is a line point of the same polarity at the least distance plus normal turn.
    /// </summary>
    private static List<List<(float X, float Y)>> Link(LinePoint[] points, int width, int height)
    {
        bool[] used = new bool[points.Length];
        List<int> seeds = [];
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i].Valid && points[i].Strength >= HighStrength)
            {
                seeds.Add(i);
            }
        }

        seeds.Sort((a, b) => points[b].Strength.CompareTo(points[a].Strength) is int c && c != 0 ? c : a.CompareTo(b));
        List<List<(float X, float Y)>> curves = [];
        foreach (int seed in seeds)
        {
            if (used[seed])
            {
                continue;
            }

            used[seed] = true;
            List<int> forward = Follow(points, used, width, height, seed, 1);
            List<int> backward = Follow(points, used, width, height, seed, -1);
            backward.Reverse();
            List<int> chain = [.. backward, seed, .. forward];

            // The pixels beside the curve belong to it.
            foreach (int at in chain)
            {
                LinePoint p = points[at];
                for (int side = -1; side <= 1; side += 2)
                {
                    int sx = (int)MathF.Round(p.X + (side * p.Nx)), sy = (int)MathF.Round(p.Y + (side * p.Ny));
                    if (sx >= 0 && sx < width && sy >= 0 && sy < height)
                    {
                        used[(sy * width) + sx] = true;
                    }
                }
            }

            for (int pos = 0; pos < chain.Count;)
            {
                int length = Math.Min(MaxLength, chain.Count - pos);
                if (chain.Count - pos - length < MinLength)
                {
                    length = chain.Count - pos;
                }

                if (length >= MinLength)
                {
                    curves.Add([.. chain.Skip(pos).Take(length).Select(i => (points[i].X, points[i].Y))]);
                }

                pos += length;
            }
        }

        return curves;
    }

    private static List<int> Follow(LinePoint[] points, bool[] used, int width, int height, int seed, int sign)
    {
        List<int> chain = [];
        int at = seed;
        float dx = -points[seed].Ny * sign, dy = points[seed].Nx * sign;
        while (chain.Count < 4 * MaxLength)
        {
            LinePoint p = points[at];
            int x = at % width, y = at / width;
            int octant = ((int)MathF.Round(MathF.Atan2(dy, dx) / (MathF.PI / 4)) + 8) % 8;
            int best = -1;
            float bestCost = float.MaxValue;
            // The three neighbours ahead, else (across a gap of one pixel) the three pixels two steps ahead.
            for (int ring = 1; ring <= 2 && best < 0; ring++)
            {
                for (int k = -1; k <= 1; k++)
                {
                    (int ox, int oy) = Neighbours[(octant + k + 8) % 8];
                    if (ring == 2)
                    {
                        (int ax, int ay) = Neighbours[octant];
                        (ox, oy) = (ox + ax, oy + ay);
                    }

                    int nx = x + ox, ny = y + oy;
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    int next = (ny * width) + nx;
                    LinePoint q = points[next];
                    if (!q.Valid || used[next] || q.Dark != p.Dark)
                    {
                        continue;
                    }

                    float turn = MathF.Acos(MathF.Min(1, MathF.Abs((p.Nx * q.Nx) + (p.Ny * q.Ny))));
                    float cost = MathF.Sqrt(((q.X - p.X) * (q.X - p.X)) + ((q.Y - p.Y) * (q.Y - p.Y))) + turn;
                    if (cost < bestCost)
                    {
                        (best, bestCost) = (next, cost);
                    }
                }
            }

            if (best < 0)
            {
                break;
            }

            LinePoint b = points[best];
            float ndx = -b.Ny, ndy = b.Nx;
            if ((ndx * dx) + (ndy * dy) < 0)
            {
                (ndx, ndy) = (-ndx, -ndy);
            }

            (dx, dy) = (ndx, ndy);
            used[best] = true;
            chain.Add(best);
            at = best;
        }

        return chain;
    }

    /// <summary>
    /// Lays the spline through <paramref name="curve"/> and fits its intensity and width; gives it quantized as the decoder
    /// reads it, or null when it explains too little of the line.
    /// </summary>
    private static (JxlQuantSpline Spline, int[] Pixels, float[][] Model, float Gain)? Fit(List<(float X, float Y)> curve, float[][] xyb, int stride, int width, int height, float[] field, float[] qmMul)
    {
        (long X, long Y)[] control = ControlPoints(curve);
        if (control.Length < 2)
        {
            return null;
        }

        List<(float X, float Y, float Length)> samples = JxlFeatures.Samples(JxlFeatures.Upsampled(control));
        float arclength = samples.Count - 2 + samples[^1].Length;
        if (arclength < MinLength / 2)
        {
            return null;
        }

        int terms = Math.Clamp((int)MathF.Round(arclength / 12), 1, 16);
        (JxlQuantSpline Spline, int[] Pixels, float[][] Model, float Gain)? best = null;
        float bestGain = 0;
        Dictionary<int, float> beforeBits = [];
        int bestSigma = 0;
        void Try(int sq)
        {
            (JxlQuantSpline spline, int[] pixels, float[][] model, float before, float after) = FitSigma(control, samples, arclength, sq * Step(3), sq, terms, xyb, stride, width, height);
            if (after > before * GainRatio)
            {
                return;
            }

            // What the VarDCT blocks under the spline would save, less what the spline costs.
            float gain = BlockBits(xyb, stride, pixels, model, field, qmMul, beforeBits) - SplineBits(spline);
            if (gain > bestGain)
            {
                (best, bestGain, bestSigma) = ((spline, pixels, model, gain), gain, sq);
            }
        }

        // A thin and a wide sigma, then the neighbours of the better one.
        Try(Sigmas[1]);
        Try(Sigmas[3]);
        if (bestSigma == Sigmas[1])
        {
            Try(Sigmas[0]);
            Try(Sigmas[2]);
        }
        else if (bestSigma == Sigmas[3])
        {
            Try(Sigmas[2]);
            Try(Sigmas[4]);
        }

        return best;
    }

    /// <summary>A rough count of the bits a spline takes: its place and length, the second differences of its control points, and its coefficients.</summary>
    private static float SplineBits(JxlQuantSpline spline)
    {
        float bits = 16;
        long dx = 0, dy = 0;
        for (int i = 1; i < spline.Points.Length; i++)
        {
            long nx = spline.Points[i].X - spline.Points[i - 1].X, ny = spline.Points[i].Y - spline.Points[i - 1].Y;
            bits += 2 + (2 * MathF.Log2(1 + Math.Abs(nx - dx))) + (2 * MathF.Log2(1 + Math.Abs(ny - dy)));
            (dx, dy) = (nx, ny);
        }

        foreach (int[] channel in spline.Xyb.Append(spline.Sigma))
        {
            foreach (int q in channel)
            {
                bits += q == 0 ? 0.1f : 2 + (2 * MathF.Log2(1 + Math.Abs(q)));
            }
        }

        return bits;
    }

    /// <summary>
    /// A rough count of the bits the 8×8 blocks under a drawn spline save when it is taken out: each block's DCT8 coefficients
    /// (X, Y and B less Y) quantized by the block's adaptive quantization value and the default matrices, before and after.
    /// </summary>
    private static float BlockBits(float[][] xyb, int stride, int[] pixels, float[][] model, float[] field, float[] qmMul, Dictionary<int, float> beforeBits)
    {
        int blocksX = stride / 8;
        Dictionary<int, float[]> deltas = [];
        for (int i = 0; i < pixels.Length; i++)
        {
            int x = pixels[i] % stride, y = pixels[i] / stride;
            int block = ((y / 8) * blocksX) + (x / 8);
            if (!deltas.TryGetValue(block, out float[]? d))
            {
                d = new float[3 * 64];
                deltas[block] = d;
            }

            int local = ((y % 8) * 8) + (x % 8);
            for (int c = 0; c < 3; c++)
            {
                d[(c * 64) + local] = model[c][i];
            }
        }

        JxlDequantMatrices matrices = JxlDequantMatrices.Defaults;
        Span<float> before = stackalloc float[64];
        Span<float> after = stackalloc float[64];
        Span<float> coeffs = stackalloc float[64];
        float saved = 0;
        foreach ((int block, float[] d) in deltas)
        {
            int bx = block % blocksX, by = block / blocksX;
            int origin = (by * 8 * stride) + (bx * 8);
            float scale = field[block];
            // The block as it is costs the same for every width tried.
            bool known = beforeBits.TryGetValue(block, out float cached);
            if (known)
            {
                saved += cached;
            }

            for (int c = 0; c < 3; c++)
            {
                float[] qm = matrices.GetWide(c, JxlTransformType.Dct8);
                for (int pass = known ? 1 : 0; pass < 2; pass++)
                {
                    Span<float> values = pass == 0 ? before : after;
                    for (int y = 0; y < 8; y++)
                    {
                        for (int x = 0; x < 8; x++)
                        {
                            int at = origin + (y * stride) + x;
                            int local = (y * 8) + x;
                            float v = xyb[c][at] - (pass == 1 ? d[(c * 64) + local] : 0);
                            if (c == 2)
                            {
                                v -= xyb[1][at] - (pass == 1 ? d[64 + local] : 0);
                            }

                            values[local] = v;
                        }
                    }

                    JxlForwardDct.Forward(JxlTransformType.Dct8, values, 8, coeffs);
                    float bits = 0;
                    for (int k = 1; k < 64; k++)
                    {
                        float q = MathF.Abs(coeffs[k]) * scale * qmMul[c] / qm[k];
                        if (q >= 0.6f)
                        {
                            bits += 3 + (2 * MathF.Log2(MathF.Round(q)));
                        }
                    }

                    saved += pass == 0 ? bits : -bits;
                    if (pass == 0)
                    {
                        beforeBits[block] = beforeBits.GetValueOrDefault(block) + bits;
                    }
                }
            }
        }

        return saved;
    }

    /// <summary>
    /// Control points along <paramref name="curve"/> about <see cref="Spacing"/> apart, each the lattice point nearest the curve in
    /// a window around its place, the ends rounded.
    /// </summary>
    private static (long X, long Y)[] ControlPoints(List<(float X, float Y)> curve)
    {
        float[] along = new float[curve.Count];
        for (int i = 1; i < curve.Count; i++)
        {
            float dx = curve[i].X - curve[i - 1].X, dy = curve[i].Y - curve[i - 1].Y;
            along[i] = along[i - 1] + MathF.Sqrt((dx * dx) + (dy * dy));
        }

        float total = along[^1];
        int segments = Math.Max(1, (int)MathF.Round(total / Spacing));
        List<(long X, long Y)> points = [Round(curve[0])];
        int from = 0;
        for (int s = 1; s < segments; s++)
        {
            float target = total * s / segments, window = total / segments / 3;
            int bestAt = -1;
            float bestOff = float.MaxValue;
            for (int i = from; i < curve.Count && along[i] <= target + window; i++)
            {
                if (along[i] < target - window)
                {
                    continue;
                }

                (long rx, long ry) = Round(curve[i]);
                float off = ((rx - curve[i].X) * (rx - curve[i].X)) + ((ry - curve[i].Y) * (ry - curve[i].Y));
                if (off < bestOff)
                {
                    (bestAt, bestOff) = (i, off);
                }
            }

            if (bestAt >= 0)
            {
                points.Add(Round(curve[bestAt]));
                from = bestAt + 1;
            }
        }

        points.Add(Round(curve[^1]));
        List<(long X, long Y)> distinct = [points[0]];
        foreach ((long X, long Y) p in points.Skip(1))
        {
            if (p != distinct[^1])
            {
                distinct.Add(p);
            }
        }

        return [.. distinct];
    }

    private static (long X, long Y) Round((float X, float Y) p) => ((long)MathF.Round(p.X), (long)MathF.Round(p.Y));

    /// <summary>
    /// Fits the spline's X, Y and B DCT32 coefficients (the first <paramref name="terms"/>) at a constant sigma by least squares
    /// against the image less the background beside the curve; gives the quantized spline and the Y energy of the line before
    /// and after the drawn spline is taken out.
    /// </summary>
    private static (JxlQuantSpline Spline, int[] Pixels, float[][] Model, float Before, float After) FitSigma((long X, long Y)[] control, List<(float X, float Y, float Length)> samples, float arclength, float sigma, int sigmaQuant, int terms, float[][] xyb, int stride, int width, int height)
    {
        int radius = (int)MathF.Ceiling((3 * sigma) + 1);
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach ((float sx, float sy, _) in samples)
        {
            (minX, maxX, minY, maxY) = (MathF.Min(minX, sx), MathF.Max(maxX, sx), MathF.Min(minY, sy), MathF.Max(maxY, sy));
        }

        int bx0 = Math.Max(0, (int)MathF.Floor(minX) - radius), bx1 = Math.Min(width, (int)MathF.Ceiling(maxX) + radius + 1);
        int by0 = Math.Max(0, (int)MathF.Floor(minY) - radius), by1 = Math.Min(height, (int)MathF.Ceiling(maxY) + radius + 1);
        int bw = bx1 - bx0, bh = by1 - by0;
        // Per pixel of the box: the summed weight of the samples that reach it, the weighted mean of their place along the curve,
        // and the nearest sample. The intensity varies slowly along the curve, so the pixel's share of each DCT term is taken at
        // that mean.
        float[] weight = new float[bw * bh];
        float[] along = new float[bw * bh];
        float[] nearestWeight = new float[bw * bh];
        int[] nearestAt = new int[bw * bh];
        // The squared falloff of a sample (RenderSplines) by distance, in 1/16 pixel steps.
        float[] falloff = new float[(int)((radius + 1) * 1.5f * FalloffSteps) + 2];
        for (int i = 0; i < falloff.Length; i++)
        {
            float distance = (i + 0.5f) / FalloffSteps;
            const float Sqrt0125 = 0.35355338f;
            float factor = JxlFeatures.Erf(((0.5f * distance) + Sqrt0125) / sigma) - JxlFeatures.Erf(((0.5f * distance) - Sqrt0125) / sigma);
            falloff[i] = factor * factor;
        }

        for (int i = 0; i < samples.Count; i++)
        {
            (float px, float py, float length) = samples[i];
            float t = 31 * MathF.Min(1, i / arclength);
            int x0 = Math.Max(bx0, (int)MathF.Floor(px - radius + 0.5f)), x1 = Math.Min(bx1, (int)MathF.Floor(px + radius + 1.5f));
            int y0 = Math.Max(by0, (int)MathF.Floor(py - radius + 0.5f)), y1 = Math.Min(by1, (int)MathF.Floor(py + radius + 1.5f));
            float scale = 0.25f * sigma * length;
            for (int y = y0; y < y1; y++)
            {
                float dy = y - py;
                int row = (y - by0) * bw;
                for (int x = x0; x < x1; x++)
                {
                    float dx = x - px;
                    float w = scale * falloff[(int)(MathF.Sqrt((dx * dx) + (dy * dy)) * FalloffSteps)];
                    int local = row + x - bx0;
                    weight[local] += w;
                    along[local] += w * t;
                    if (w > nearestWeight[local])
                    {
                        nearestWeight[local] = w;
                        nearestAt[local] = i;
                    }
                }
            }
        }

        int n = 0;
        for (int local = 0; local < weight.Length; local++)
        {
            n += weight[local] >= 1e-5f ? 1 : 0;
        }

        int[] pixels = new int[n];
        int[] nearest = new int[n];
        float[] pixelWeight = new float[n];
        int[] pixelBin = new int[n];
        for (int local = 0, p = 0; local < weight.Length; local++)
        {
            float wsum = weight[local];
            if (wsum < 1e-5f)
            {
                continue;
            }

            pixels[p] = ((by0 + (local / bw)) * stride) + bx0 + (local % bw);
            nearest[p] = nearestAt[local];
            pixelWeight[p] = wsum;
            pixelBin[p] = Math.Min(Bins - 1, (int)(along[local] / wsum * (Bins / 32f)));
            p++;
        }

        // Each DCT term at the middle of each bin of the place along the curve.
        float[] basis = new float[Bins * terms];
        for (int b = 0; b < Bins; b++)
        {
            // cos(kθ) by the recurrence cos(kθ) = 2 cos θ cos((k − 1)θ) − cos((k − 2)θ).
            float theta = (MathF.PI / 32) * (((b + 0.5f) * (32f / Bins)) + 0.5f);
            float c1 = MathF.Cos(theta), previous = 1, current = c1;
            basis[b * terms] = 1;
            for (int k = 1; k < terms; k++)
            {
                basis[(b * terms) + k] = MathF.Sqrt(2) * current;
                (previous, current) = (current, (2 * c1 * current) - previous);
            }
        }

        // The background at each sample: the mean of the image a little beyond the line on either side, smoothed along the curve.
        int count = samples.Count;
        float[][] background = [new float[count], new float[count], new float[count]];
        float reach = radius + 1;
        for (int i = 0; i < count; i++)
        {
            int a = Math.Max(0, i - 1), b = Math.Min(count - 1, i + 1);
            float tx = samples[b].X - samples[a].X, ty = samples[b].Y - samples[a].Y;
            float tn = MathF.Sqrt((tx * tx) + (ty * ty));
            (float nx, float ny) = tn > 0 ? (-ty / tn, tx / tn) : (0f, 1f);
            for (int c = 0; c < 3; c++)
            {
                float left = Bilinear(xyb[c], stride, width, height, samples[i].X + (nx * reach), samples[i].Y + (ny * reach));
                float right = Bilinear(xyb[c], stride, width, height, samples[i].X - (nx * reach), samples[i].Y - (ny * reach));
                background[c][i] = (left + right) / 2;
            }
        }

        for (int c = 0; c < 3; c++)
        {
            float[] smooth = new float[count];
            for (int i = 0; i < count; i++)
            {
                float s = 0;
                int m = 0;
                for (int j = Math.Max(0, i - 3); j <= Math.Min(count - 1, i + 3); j++)
                {
                    s += background[c][j];
                    m++;
                }

                smooth[i] = s / m;
            }

            background[c] = smooth;
        }

        // Least squares per channel: (BᵀB + εI) a = Bᵀ target, B a pixel's weight times its bin's terms, summed by bin.
        double[,] normal = new double[terms, terms];
        double[][] rhs = [new double[terms], new double[terms], new double[terms]];
        float[][] target = [new float[n], new float[n], new float[n]];
        double[] binWeight = new double[Bins];
        double[][] binTarget = [new double[Bins], new double[Bins], new double[Bins]];
        for (int p = 0; p < n; p++)
        {
            float w = pixelWeight[p];
            binWeight[pixelBin[p]] += w * w;
            for (int c = 0; c < 3; c++)
            {
                target[c][p] = xyb[c][pixels[p]] - background[c][nearest[p]];
                binTarget[c][pixelBin[p]] += w * target[c][p];
            }
        }

        for (int b = 0; b < Bins; b++)
        {
            if (binWeight[b] == 0 && binTarget[0][b] == 0 && binTarget[1][b] == 0 && binTarget[2][b] == 0)
            {
                continue;
            }

            for (int k = 0; k < terms; k++)
            {
                double bk = basis[(b * terms) + k];
                for (int l = k; l < terms; l++)
                {
                    normal[k, l] += binWeight[b] * bk * basis[(b * terms) + l];
                }

                for (int c = 0; c < 3; c++)
                {
                    rhs[c][k] += bk * binTarget[c][b];
                }
            }
        }

        for (int k = 0; k < terms; k++)
        {
            for (int l = 0; l < k; l++)
            {
                normal[k, l] = normal[l, k];
            }

            normal[k, k] += 1e-6 + (normal[k, k] * 1e-3);
        }

        double[][] solved = [.. rhs.Select(r => Solve((double[,])normal.Clone(), r))];

        // Quantized: Y first, then X, then B less the Y it gets from the chroma from luma.
        int[][] q = [new int[32], new int[32], new int[32]];
        float[][] dequant = [new float[terms], new float[terms], new float[terms]];
        foreach (int c in (ReadOnlySpan<int>)[1, 0, 2])
        {
            for (int k = 0; k < terms; k++)
            {
                double v = solved[c][k] - (c == 2 ? dequant[1][k] : 0);
                q[c][k] = (int)Math.Round(v / Step(c), MidpointRounding.AwayFromZero);
                dequant[c][k] = (q[c][k] * Step(c)) + (c == 2 ? dequant[1][k] : 0);
            }
        }

        // The drawn intensity at each bin, then at each pixel.
        float[][] profile = [new float[Bins], new float[Bins], new float[Bins]];
        for (int c = 0; c < 3; c++)
        {
            for (int b = 0; b < Bins; b++)
            {
                float m = 0;
                for (int k = 0; k < terms; k++)
                {
                    m += basis[(b * terms) + k] * dequant[c][k];
                }

                profile[c][b] = m;
            }
        }

        float before = 0, after = 0, worse = 0;
        float[][] drawn = [new float[n], new float[n], new float[n]];
        for (int p = 0; p < n; p++)
        {
            for (int c = 0; c < 3; c++)
            {
                drawn[c][p] = pixelWeight[p] * profile[c][pixelBin[p]];
            }

            before += target[1][p] * target[1][p];
            after += (target[1][p] - drawn[1][p]) * (target[1][p] - drawn[1][p]);
            worse = MathF.Max(worse, (MathF.Abs(target[0][p] - drawn[0][p]) - MathF.Abs(target[0][p])) / MaxWorseX);
            worse = MathF.Max(worse, (MathF.Abs(target[1][p] - drawn[1][p]) - MathF.Abs(target[1][p])) / MaxWorseY);
        }

        if (worse > 1)
        {
            // The spline would leave a pixel much further off than the image without it: a visible blemish.
            after = float.MaxValue;
        }

        int[] sigmaQ = new int[32];
        sigmaQ[0] = sigmaQuant;
        long manhattan = 0;
        long ddx = 0, ddy = 0;
        for (int i = 1; i < control.Length; i++)
        {
            ddx = control[i].X - control[i - 1].X;
            ddy = control[i].Y - control[i - 1].Y;
            manhattan += Math.Abs(ddx) + Math.Abs(ddy);
        }

        return (new JxlQuantSpline(control, manhattan, q, sigmaQ), pixels, drawn, before, after);
    }

    private static float Bilinear(float[] plane, int stride, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int x0 = Math.Min((int)x, width - 2), y0 = Math.Min((int)y, height - 2);
        float fx = x - x0, fy = y - y0;
        int at = (y0 * stride) + x0;
        float top = plane[at] + ((plane[at + 1] - plane[at]) * fx);
        float bottom = plane[at + stride] + ((plane[at + stride + 1] - plane[at + stride]) * fx);
        return top + ((bottom - top) * fy);
    }

    /// <summary>Solves the symmetric positive definite system by Cholesky.</summary>
    private static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int j = 0; j < n; j++)
        {
            double d = a[j, j];
            for (int k = 0; k < j; k++)
            {
                d -= a[j, k] * a[j, k];
            }

            d = Math.Sqrt(Math.Max(d, 1e-12));
            a[j, j] = d;
            for (int i = j + 1; i < n; i++)
            {
                double s = a[i, j];
                for (int k = 0; k < j; k++)
                {
                    s -= a[i, k] * a[j, k];
                }

                a[i, j] = s / d;
            }
        }

        double[] x = (double[])b.Clone();
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < i; k++)
            {
                x[i] -= a[i, k] * x[k];
            }

            x[i] /= a[i, i];
        }

        for (int i = n - 1; i >= 0; i--)
        {
            for (int k = i + 1; k < n; k++)
            {
                x[i] -= a[k, i] * x[k];
            }

            x[i] /= a[i, i];
        }

        return x;
    }
}
