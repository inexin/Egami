using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami;

/// <content>HDR to SDR on the planes.</content>
public abstract partial class YuvRaster
{
    /// <summary>
    /// Returns a new 8-bit raster in SDR, BT.709 primaries and the sRGB curve, coded as <see cref="YuvColor.Bt709Limited"/> at
    /// the same chroma format, from a PQ or HLG picture such as 10-bit HDR video, with no RGB raster in between. Each pixel goes
    /// the way <see cref="Raster.ConvertColor{TTo}(ColorProfile, ColorTransformOptions?)"/> to <see cref="ColorProfile.Srgb"/>
    /// takes it: decoded, tone mapped on max(R, G, B) (<see cref="ColorTransformOptions.ToneMapping"/>, BT.2390 by default, with
    /// the source peak from <paramref name="hdr"/>), converted to BT.709 with the hue-keeping gamut clip, and encoded. Chroma is
    /// upsampled by its siting and filtered back as <see cref="ToRaster{TPixel}(YuvConvertOptions?)"/> and
    /// <see cref="FromRaster(Raster, ChromaFormat, YuvColor, bool, YuvConvertOptions?)"/> do
    /// by default. The steps run through tables, eight pixels at a time, so this is several times faster than converting to RGB,
    /// converting the color and converting back, and within a level or so of it. An SDR source is converted to BT.709 and sRGB
    /// the same way, untouched by tone mapping.
    /// </summary>
    /// <param name="source">
    /// What the planes are coded in: primaries and transfer (the matrix and range come from <see cref="Color"/>), as a video
    /// track's color says, or <see langword="null"/> for <see cref="Metadata.RasterMetadata.CodePoints"/>.
    /// </param>
    /// <param name="hdr">The static HDR metadata giving the source peak, or <see langword="null"/> for <see cref="Metadata.RasterMetadata.Hdr"/> (1000 nits when neither says).</param>
    /// <param name="options">The tone curve, reference white and source peak, or <see langword="null"/> for <see cref="ColorTransformOptions.Default"/>.</param>
    /// <returns>The new raster, with a copy of the metadata. The caller must dispose it.</returns>
    /// <exception cref="ArgumentException">The code points name no primaries or transfer Egami knows, or none are given.</exception>
    /// <exception cref="NotSupportedException">The chroma format is not 4:2:0, 4:2:2 or 4:4:4.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PlanarYuv.cs" region="tone-map"/>
    /// </example>
    public YuvRaster<byte> ToneMap(ColorCodePoints? source = null, HdrMetadata? hdr = null, ColorTransformOptions? options = null) =>
        ToneMapCore(source, hdr, options);

    private protected abstract YuvRaster<byte> ToneMapCore(ColorCodePoints? source, HdrMetadata? hdr, ColorTransformOptions? options);
}

/// <content>HDR to SDR on the planes.</content>
public sealed partial class YuvRaster<TSample>
{
    /// <inheritdoc/>
    private protected override YuvRaster<byte> ToneMapCore(ColorCodePoints? source, HdrMetadata? hdr, ColorTransformOptions? options)
    {
        ThrowIfDisposed();
        if (ChromaFormat is not (ChromaFormat.Yuv420 or ChromaFormat.Yuv422 or ChromaFormat.Yuv444))
        {
            throw new NotSupportedException($"Tone mapping takes 4:2:0, 4:2:2 or 4:4:4 planes, not {ChromaFormat}.");
        }

        ColorCodePoints codes = source ?? Metadata.CodePoints ?? throw new ArgumentException("The planes' primaries and transfer are not known: pass them.", nameof(source));
        ColorProfile from = ColorProfile.FromCodePoints(codes with { MatrixCoefficients = 0, FullRange = true })
            ?? throw new ArgumentException($"Egami knows no primaries or transfer for {codes}.", nameof(source));
        hdr ??= Metadata.Hdr;
        options = (options ?? ColorTransformOptions.Default).For(hdr);
        if (options.TargetHeadroom is not null)
        {
            options = options with { TargetHeadroom = null };   // the result is SDR
        }

        ToneKernel kernel = ToneKernel.For(codes, from, options, options.PeakFor(hdr), Color, BitDepth,
            HeadroomPlan.For(hdr?.AdaptiveToneMap, from, ColorProfile.Srgb, options));
        YuvRaster<byte> result = YuvRaster<byte>.Allocate(Width, Height, ChromaFormat, 8, YuvColor.Bt709Limited, HasAlpha, Metadata.Copy(), Context, ClearMode.None);
        try
        {
            // The source's profile, tags and gain map describe the HDR picture, not this one.
            result.Metadata.Hdr = null;
            result.Metadata.GainMap = null;
            result.Metadata.SetColorProfile(ColorProfile.Srgb);
            result.Metadata.CodePoints = new ColorCodePoints(1, 13, 1, false);
            CopyAlpha(result);
            (int sx, int sy) = Subsampling(ChromaFormat);
            YuvPlane<TSample> u = U!, v = V!;
            RowRunner.Run(u.Height, (long)Width * sy * 8, Context.MaxParallelism, (start, end) =>
            {
                float[] rows = new float[sy * Width];
                float[] work = new float[6 * sy * Width];
                int[] t = new int[u.Width], cu = new int[Width], cv = new int[Width];
                byte[] lumaOut = new byte[sy * Width];
                for (int cy = start; cy < end; cy++)
                {
                    int y0 = cy * sy, lines = Math.Min(sy, Height - y0);
                    for (int l = 0; l < lines; l++)
                    {
                        Read(Y.Row(y0 + l), rows.AsSpan(l * Width, Width));
                        Upsample(u, y0 + l, t, cu);
                        Upsample(v, y0 + l, t, cv);
                        kernel.Offsets(rows.AsSpan(l * Width, Width), cu, cv, work, l * Width, sy * Width);
                    }

                    kernel.Run(rows, work, lumaOut, lines, Width, sx, u.Width, result, y0, cy);
                }
            }, CancellationToken.None);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Scales the alpha plane, if there is one, to 8 bits.</summary>
    private void CopyAlpha(YuvRaster<byte> result)
    {
        if (A is null)
        {
            return;
        }

        int max = (1 << BitDepth) - 1;
        for (int y = 0; y < Height; y++)
        {
            Span<TSample> from = A.Row(y);
            Span<byte> to = result.A!.Row(y);
            for (int x = 0; x < to.Length; x++)
            {
                to[x] = (byte)(((YuvConvert.Sample(from, x, max) * 255) + (max / 2)) / max);
            }
        }
    }

    /// <summary>
    /// Upsamples the chroma of luma row <paramref name="y"/> by the siting's bilinear weights, as <see cref="YuvRaster.ToRaster{TPixel}(YuvConvertOptions?)"/>
    /// does by default, to <paramref name="target"/> at 16 times the sample scale.
    /// </summary>
    private void Upsample(YuvPlane<TSample> plane, int y, int[] t, int[] target)
    {
        int max = (1 << BitDepth) - 1;
        (int r0, int w0, int r1, int w1) = YuvConvert.Upsample.Vertical(ChromaFormat, Color.Siting, ChromaUpsampling.Bilinear, y, plane.Height);
        ReadOnlySpan<TSample> a = plane.Row(r0);
        ReadOnlySpan<TSample> b = w1 == 0 ? a : plane.Row(r1);
        for (int i = YuvResample.Vertical(a, b, w0, w1, max, t); i < t.Length; i++)
        {
            t[i] = (w0 * YuvConvert.Sample(a, i, max)) + (w1 * YuvConvert.Sample(b, i, max));
        }

        YuvConvert.Upsample.Horizontal(t, t.Length, target, ChromaFormat, Color.Siting, ChromaUpsampling.Bilinear);
    }

    /// <summary>Reads a row of samples as floats.</summary>
    private static void Read(Span<TSample> samples, Span<float> values)
    {
        if (typeof(TSample) == typeof(byte))
        {
            Span<byte> bytes = MemoryMarshal.Cast<TSample, byte>(samples);
            for (int i = 0; i < bytes.Length; i++)
            {
                values[i] = bytes[i];
            }
        }
        else
        {
            Span<ushort> words = MemoryMarshal.Cast<TSample, ushort>(samples);
            for (int i = 0; i < words.Length; i++)
            {
                values[i] = words[i];
            }
        }
    }
}

/// <summary>
/// The per-pixel steps of <see cref="YuvRaster.ToneMap"/> as tables: decode on the encoded value, the tone ratio on the encoded
/// max(R, G, B) (the decode is monotonic, so it picks the same channel as the linear max), the pipeline's matrix and gamut
/// clip, and the target curve on the square root of linear light. The tables are fine enough to read at the nearest entry, so
/// eight pixels at a time take one gather per table. Kernels are cached by what built them.
/// </summary>
internal sealed unsafe class ToneKernel
{
    private const int Size = 65536;
    private const int Kept = 16;
    private static readonly ConcurrentDictionary<((byte, byte), ColorTransformOptions, double, YuvColor, int, HeadroomPlan?), ToneKernel> Kernels = new();

    private readonly float[] _decode = GC.AllocateArray<float>(Size + 1, pinned: true);
    private readonly float[] _ratio = GC.AllocateArray<float>(Size + 1, pinned: true);
    private readonly float[] _encode = GC.AllocateArray<float>(Size + 1, pinned: true);
    private readonly float _m0, _m1, _m2, _m3, _m4, _m5, _m6, _m7, _m8, _o0, _o1, _o2;
    private readonly bool _clip, _tone, _identity;
    private readonly float _k0, _k1, _k2;
    private readonly float _yOff, _yScale, _cOff, _cScale, _kr, _kgb, _kgr, _kb;
    private readonly CompiledTransform? _curve;   // a file's curve takes the place of the tables after the matrix

    private ToneKernel(ColorProfile from, ColorTransformOptions options, double peak, YuvColor color, int bitDepth, HeadroomPlan? curve)
    {
        _curve = curve is null ? null : HeadroomTransform.Create(curve, from, ColorProfile.Srgb, options);
        LinearForm form = ColorPipeline.Create(from, ColorProfile.Srgb, options, peak).GetLinearForm()
            ?? throw new NotSupportedException("The conversion has no matrix form.");
        TransferFunction input = form.InCurves[0], output = form.OutCurves[0];
        HdrStep hdr = form.Hdr;
        ToneTable? tone = hdr.Tone is ToneMapping method ? ToneTable.For(method, hdr.PeakRelative) : null;
        _tone = tone is not null;
        for (int i = 0; i <= Size; i++)
        {
            double e = (double)i / Size;
            float linear = (float)(input.ToLinear(e) * hdr.InScale);
            _decode[i] = linear;
            _ratio[i] = tone?.Ratio(linear) ?? 1f;
            _encode[i] = (float)output.FromLinear(e * e);
        }

        Matrix3d m = form.Matrix;
        (_m0, _m1, _m2) = ((float)m[0, 0], (float)m[0, 1], (float)m[0, 2]);
        (_m3, _m4, _m5) = ((float)m[1, 0], (float)m[1, 1], (float)m[1, 2]);
        (_m6, _m7, _m8) = ((float)m[2, 0], (float)m[2, 1], (float)m[2, 2]);
        (_o0, _o1, _o2) = ((float)form.Offset.X, (float)form.Offset.Y, (float)form.Offset.Z);
        if (form.Luminance is Vector3d l)
        {
            (_clip, _k0, _k1, _k2) = (true, (float)l.X, (float)l.Y, (float)l.Z);
        }

        bool full = color.Range == YuvRange.Full;
        double depth = 1 << (bitDepth - 8);
        _yOff = (float)(full ? 0 : 16 * depth);
        _yScale = (float)(1 / (full ? (1 << bitDepth) - 1 : 219 * depth));
        _cOff = 1 << (bitDepth - 1);
        _cScale = (float)(1 / (full ? (1 << bitDepth) - 1 : 224 * depth));
        _identity = color.Matrix == YuvMatrix.Identity;
        (double kr, double kb) = YuvCoefficients.Of(color.Matrix);
        double kg = 1 - kr - kb;
        (_kr, _kb) = ((float)(2 * (1 - kr)), (float)(2 * (1 - kb)));
        (_kgb, _kgr) = ((float)(2 * (1 - kb) * kb / kg), (float)(2 * (1 - kr) * kr / kg));
    }

    public static ToneKernel For(ColorCodePoints codes, ColorProfile from, ColorTransformOptions options, double peak, YuvColor color, int bitDepth, HeadroomPlan? curve)
    {
        // The profile is a new object each time for most code points; the primaries and transfer it was built from say the same.
        var key = ((codes.Primaries, codes.TransferCharacteristics), options, peak, color, bitDepth, curve);
        if (Kernels.TryGetValue(key, out ToneKernel? known))
        {
            return known;
        }

        if (Kernels.Count >= Kept)
        {
            Kernels.Clear();
        }

        return Kernels.GetOrAdd(key, _ => new ToneKernel(from, options, peak, color, bitDepth, curve));
    }

    /// <summary>
    /// Writes the chroma offsets of one luma row into <paramref name="work"/> at <paramref name="at"/>, in the planes of
    /// <paramref name="plane"/> floats that <see cref="Run"/> reads: R' = Y' + dv, G' = Y' - dg, B' = Y' + du. The chroma comes
    /// upsampled, at 16 times the sample scale. With the identity matrix the planes are G, B and R, each coded as luma is, so the
    /// offsets are what takes the row in <paramref name="luma"/> to the other two.
    /// </summary>
    public void Offsets(ReadOnlySpan<float> luma, int[] cb, int[] cr, float[] work, int at, int plane)
    {
        if (_identity)
        {
            Span<float> blue = work.AsSpan(at, cb.Length), red = work.AsSpan(plane + at, cb.Length);
            work.AsSpan((2 * plane) + at, cb.Length).Clear();
            for (int x = 0; x < cb.Length; x++)
            {
                float g = (luma[x] - _yOff) * _yScale;
                blue[x] = (((cb[x] / 16f) - _yOff) * _yScale) - g;
                red[x] = (((cr[x] / 16f) - _yOff) * _yScale) - g;
            }

            return;
        }

        float scale = _cScale / 16f, offset = _cOff * _cScale;
        Span<float> du = work.AsSpan(at, cb.Length), dv = work.AsSpan(plane + at, cb.Length), dg = work.AsSpan((2 * plane) + at, cb.Length);
        for (int x = 0; x < cb.Length; x++)
        {
            float u = (cb[x] * scale) - offset, v = (cr[x] * scale) - offset;
            (du[x], dv[x], dg[x]) = (_kb * u, _kr * v, (_kgb * u) + (_kgr * v));
        }
    }

    /// <summary>
    /// Maps one row of chroma cells: <paramref name="lines"/> luma rows of <paramref name="width"/> in <paramref name="luma"/>,
    /// with their chroma offsets from <see cref="Offsets"/> in <paramref name="work"/>, six planes of lines × width floats (the
    /// last three are scratch); writes luma rows from <paramref name="y0"/> and chroma row <paramref name="cy"/> of
    /// <paramref name="target"/>, each chroma sample the mean of the <paramref name="sx"/>-wide cell it covers.
    /// </summary>
    public void Run(float[] luma, float[] work, byte[] lumaOut, int lines, int width, int sx, int chromaWidth, YuvRaster<byte> target, int y0, int cy)
    {
        int plane = work.Length / 6, outs = 3 * plane;
        fixed (float* pl = luma, pw = work, decode = _decode, ratio = _ratio, encode = _encode)
        {
            for (int l = 0; l < lines; l++)
            {
                int row = l * width;
                Row(pl + row, pw + row, pw + plane + row, pw + (2 * plane) + row, pw + outs + row, pw + outs + plane + row, pw + outs + (2 * plane) + row, width, decode, ratio, encode);
            }
        }

        // Luma from the encoded result; each cell's chroma from the mean of its pixels.
        int count = lines * width;
        Span<float> ro = work.AsSpan(outs, count), go = work.AsSpan(outs + plane, count), bo = work.AsSpan(outs + (2 * plane), count);
        for (int i = 0; i < count; i++)
        {
            lumaOut[i] = (byte)((((0.2126f * ro[i]) + (0.7152f * go[i]) + (0.0722f * bo[i])) * 219f) + 16.5f);
        }

        Span<byte> tu = target.U!.Row(cy), tv = target.V!.Row(cy);
        // Chroma is linear in R'G'B', so filtering the pixels and converting once gives the filtered chroma. With BT.709's left
        // siting that is the 1-2-1 triangle across, over both rows of a 4:2:0 cell, as YuvRaster.FromRaster filters.
        float n = sx == 1 ? 1f / lines : 1f / (4 * lines);
        for (int cx = 0; cx < chromaWidth; cx++)
        {
            float sr = 0, sg = 0, sb = 0;
            for (int l = 0; l < lines; l++)
            {
                int row = l * width;
                if (sx == 1)
                {
                    (sr, sg, sb) = (sr + ro[row + cx], sg + go[row + cx], sb + bo[row + cx]);
                    continue;
                }

                int c = row + (2 * cx), left = row + Math.Max((2 * cx) - 1, 0), right = row + Math.Min((2 * cx) + 1, width - 1);
                sr += ro[left] + (2 * ro[c]) + ro[right];
                sg += go[left] + (2 * go[c]) + go[right];
                sb += bo[left] + (2 * bo[c]) + bo[right];
            }

            (sr, sg, sb) = (sr * n, sg * n, sb * n);
            float ya = (0.2126f * sr) + (0.7152f * sg) + (0.0722f * sb);
            tu[cx] = (byte)Math.Clamp(((sb - ya) / 1.8556f * 224f) + 128.5f, 0f, 255f);
            tv[cx] = (byte)Math.Clamp(((sr - ya) / 1.5748f * 224f) + 128.5f, 0f, 255f);
        }

        for (int l = 0; l < lines; l++)
        {
            lumaOut.AsSpan(l * width, width).CopyTo(target.Y.Row(y0 + l));
        }
    }

    /// <summary>As <see cref="Row"/>, through the file's curve.</summary>
    private void Curved(float* y, float* du, float* dv, float* dg, float* ro, float* go, float* bo, int width)
    {
        const int Count = 256;
        Span<float> source = stackalloc float[Count * 3];
        Span<float> mapped = stackalloc float[Count * 3];
        for (int start = 0; start < width; start += Count)
        {
            int n = Math.Min(Count, width - start);
            for (int i = 0; i < n; i++)
            {
                int x = start + i;
                float yv = (y[x] - _yOff) * _yScale;
                source[i * 3] = Math.Clamp(yv + dv[x], 0f, 1f);
                source[(i * 3) + 1] = Math.Clamp(yv - dg[x], 0f, 1f);
                source[(i * 3) + 2] = Math.Clamp(yv + du[x], 0f, 1f);
            }

            _curve!.Apply(source[..(n * 3)], mapped[..(n * 3)], n);
            for (int i = 0; i < n; i++)
            {
                (ro[start + i], go[start + i], bo[start + i]) =
                    (Math.Clamp(mapped[i * 3], 0f, 1f), Math.Clamp(mapped[(i * 3) + 1], 0f, 1f), Math.Clamp(mapped[(i * 3) + 2], 0f, 1f));
            }
        }
    }

    /// <summary>Takes a row of luma with its chroma offsets to encoded sRGB.</summary>
    private void Row(float* y, float* du, float* dv, float* dg, float* ro, float* go, float* bo, int width, float* decode, float* ratio, float* encode)
    {
        if (_curve is not null)
        {
            Curved(y, du, dv, dg, ro, go, bo, width);
            return;
        }

        int x = 0;
        if (Avx2.IsSupported)
        {
            Vector256<float> zero = Vector256<float>.Zero, one = Vector256<float>.One, size = Vector256.Create((float)Size), half = Vector256.Create(0.5f);
            Vector256<float> yOff = Vector256.Create(_yOff), yScale = Vector256.Create(_yScale);
            for (; x <= width - 8; x += 8)
            {
                Vector256<float> yv = (Avx.LoadVector256(y + x) - yOff) * yScale;
                Vector256<float> r = Clamp(yv + Avx.LoadVector256(dv + x)), g = Clamp(yv - Avx.LoadVector256(dg + x)), b = Clamp(yv + Avx.LoadVector256(du + x));
                Vector256<float> k = _tone ? Gather(ratio, Avx.Max(r, Avx.Max(g, b))) : one;
                Vector256<float> lr = Gather(decode, r) * k, lg = Gather(decode, g) * k, lb = Gather(decode, b) * k;
                Vector256<float> or = (Vector256.Create(_m0) * lr) + (Vector256.Create(_m1) * lg) + (Vector256.Create(_m2) * lb) + Vector256.Create(_o0);
                Vector256<float> og = (Vector256.Create(_m3) * lr) + (Vector256.Create(_m4) * lg) + (Vector256.Create(_m5) * lb) + Vector256.Create(_o1);
                Vector256<float> ob = (Vector256.Create(_m6) * lr) + (Vector256.Create(_m7) * lg) + (Vector256.Create(_m8) * lb) + Vector256.Create(_o2);
                if (_clip)
                {
                    Vector256<float> l = Clamp((Vector256.Create(_k0) * or) + (Vector256.Create(_k1) * og) + (Vector256.Create(_k2) * ob));
                    Vector256<float> t = Limit(Limit(Limit(one, or, l), og, l), ob, l);
                    (or, og, ob) = (l + ((or - l) * t), l + ((og - l) * t), l + ((ob - l) * t));
                }

                Avx.Store(ro + x, Gather(encode, Avx.Sqrt(Clamp(or))));
                Avx.Store(go + x, Gather(encode, Avx.Sqrt(Clamp(og))));
                Avx.Store(bo + x, Gather(encode, Avx.Sqrt(Clamp(ob))));
            }

            Vector256<float> Clamp(Vector256<float> v) => Avx.Min(Avx.Max(v, zero), one);

            Vector256<float> Gather(float* table, Vector256<float> v) =>
                Avx2.GatherVector256(table, Avx.ConvertToVector256Int32WithTruncation((v * size) + half), 4);

            Vector256<float> Limit(Vector256<float> t, Vector256<float> v, Vector256<float> l)
            {
                Vector256<float> over = Avx.CompareGreaterThan(v, one), under = Avx.CompareLessThan(v, zero);
                Vector256<float> limit = Avx.BlendVariable(Avx.BlendVariable(one, l / (l - v), under), (one - l) / (v - l), over);
                return Avx.Min(t, limit);
            }
        }

        for (; x < width; x++)
        {
            float yv = (y[x] - _yOff) * _yScale;
            float r = Clamp1(yv + dv[x]), g = Clamp1(yv - dg[x]), b = Clamp1(yv + du[x]);
            float k = _tone ? ratio[Index(MathF.Max(r, MathF.Max(g, b)))] : 1f;
            float lr = decode[Index(r)] * k, lg = decode[Index(g)] * k, lb = decode[Index(b)] * k;
            float or = (_m0 * lr) + (_m1 * lg) + (_m2 * lb) + _o0;
            float og = (_m3 * lr) + (_m4 * lg) + (_m5 * lb) + _o1;
            float ob = (_m6 * lr) + (_m7 * lg) + (_m8 * lb) + _o2;
            if (_clip)
            {
                float l = Clamp1((_k0 * or) + (_k1 * og) + (_k2 * ob));
                float t = Limit1(Limit1(Limit1(1f, or, l), og, l), ob, l);
                (or, og, ob) = (l + ((or - l) * t), l + ((og - l) * t), l + ((ob - l) * t));
            }

            ro[x] = encode[Index(MathF.Sqrt(Clamp1(or)))];
            go[x] = encode[Index(MathF.Sqrt(Clamp1(og)))];
            bo[x] = encode[Index(MathF.Sqrt(Clamp1(ob)))];
        }

        static float Clamp1(float v) => MathF.Min(MathF.Max(v, 0f), 1f);

        static int Index(float v) => (int)((v * Size) + 0.5f);

        static float Limit1(float t, float v, float l) => v > 1f ? MathF.Min(t, (1f - l) / (v - l)) : v < 0f ? MathF.Min(t, l / (l - v)) : t;
    }
}
