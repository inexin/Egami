namespace Egami.Colors;

/// <summary>What a conversion that follows a file's curve (SMPTE ST 2094-50) is made of.</summary>
/// <param name="Curve">The curve.</param>
/// <param name="CurveWhite">The curve's HDR reference white, in cd/m².</param>
/// <param name="Headroom">The targeted headroom, in stops.</param>
internal sealed record HeadroomPlan(HeadroomCurve Curve, double CurveWhite, double Headroom)
{
    /// <summary>Gets whether the curve gives no gain at this headroom.</summary>
    public bool Unchanged { get; init; }

    /// <summary>
    /// Returns how a conversion from <paramref name="from"/> to <paramref name="to"/> follows the curve of
    /// <paramref name="toneMap"/>, or <see langword="null"/> where it does not: no curve, turned off, a CMYK source, no
    /// headroom given for an HDR target or for a source that holds no light above white, or nothing for the curve to change.
    /// </summary>
    public static HeadroomPlan? For(AdaptiveToneMap? toneMap, ColorProfile from, ColorProfile to, ColorTransformOptions options)
    {
        if (!Follows(toneMap, from, options) || (options.TargetHeadroom is null && to.IsHdr))
        {
            return null;
        }

        // Without a headroom, only light above white is brought down: PQ and HLG, and linear light on its way to a coded
        // encoding where the picture says it has some. Other conversions change neither the pixels nor the curve.
        HeadroomCurve curve = toneMap!.Curve!;
        bool linearLight = from.Transfer is { IsLinear: true } && to.Transfer is not { IsLinear: true } && curve.BaselineHeadroom > 0;
        if (options.TargetHeadroom is null && !from.IsHdr && !linearLight)
        {
            return null;
        }

        double headroom = options.TargetHeadroom ?? 0;
        HeadroomCurve.Blend blend = curve.BlendFor(headroom);
        bool unchanged = blend.Low is null && blend.HighWeight == 0 && headroom >= curve.BaselineHeadroom;

        // An HDR source the curve leaves unchanged still follows it, so that it is only clipped at the headroom: a plain
        // conversion with a headroom would tone map it.
        return unchanged && !from.IsHdr ? null : new HeadroomPlan(curve, toneMap.ReferenceWhite, headroom) { Unchanged = unchanged };
    }

    /// <summary>
    /// Returns what of <paramref name="hdr"/> still describes a picture converted from <paramref name="from"/> to
    /// <paramref name="to"/> with <paramref name="options"/> (<see langword="null"/>: relabelled, not converted). A curve goes
    /// once it is applied. Otherwise it stays from SDR to SDR, to an HDR target, and from HDR to linear light that nothing
    /// was mapped or clipped to.
    /// </summary>
    public static HdrMetadata? HdrAfter(HdrMetadata hdr, ColorProfile from, ColorProfile to, ColorTransformOptions? options)
    {
        AdaptiveToneMap? toneMap = hdr.AdaptiveToneMap;
        // An HDR picture the curve left as it was, in an HDR encoding, keeps the curve.
        if (options is not null && For(toneMap, from, to, options.For(hdr)) is HeadroomPlan plan && !(plan.Unchanged && to.IsHdr))
        {
            toneMap = null;
        }

        if (to.IsHdr)
        {
            hdr = hdr with { AdaptiveToneMap = toneMap };
            return hdr == new HdrMetadata() ? null : hdr;
        }

        bool light = options is { ToneMapping: ToneMapping.Clip, TargetHeadroom: null } && to.Transfer is { IsLinear: true };
        return toneMap is not null && (!from.IsHdr || light) ? new HdrMetadata { AdaptiveToneMap = toneMap } : null;
    }

    /// <summary>
    /// Returns whether there is a curve, the options follow it, its primaries can form the color space the gains are worked out
    /// in, and pixels in <paramref name="from"/> can take it.
    /// </summary>
    public static bool Follows(AdaptiveToneMap? toneMap, ColorProfile from, ColorTransformOptions options) =>
        toneMap?.Curve is { Primaries.IsValid: true } && options.FollowHeadroomCurve && options.ToneMapping != ToneMapping.Clip
        && from.Model is ColorModel.Rgb or ColorModel.Gray;
}

/// <summary>
/// A conversion that follows a headroom-adaptive curve (SMPTE ST 2094-50 Annex A): to linear light in the curve's primaries
/// with its reference white at 1, the gains, then to the target, where what is above the targeted headroom is clipped toward
/// each color's luminance.
/// </summary>
internal sealed class HeadroomTransform : CompiledTransform
{
    private readonly CompiledTransform _toLinear;
    private readonly CompiledTransform? _toGain;   // after the HLG system gamma, which is worked out in the source's primaries
    private readonly Vector3d? _sourceLuminance;
    private readonly float _hlgWhite;
    private readonly HeadroomCurve.Blend _blend;
    private readonly float _limit;

    // Gain space to the target: a matrix, the clip and the curves; else a compiled transform for a table or CMYK target.
    private readonly LinearForm? _form;
    private readonly Vector3d _luminance;
    private readonly CompiledTransform? _toTarget;

    private HeadroomTransform(HeadroomPlan plan, ColorProfile from, ColorProfile to, ColorTransformOptions options)
        : base(Channels(from), Channels(to))
    {
        _blend = plan.Curve.BlendFor(plan.Headroom);
        _limit = (float)Math.Pow(2, plan.Headroom);
        ColorProfile gain = ColorProfile.Create(plan.Curve.Primaries, TransferFunction.Linear, "Gain application");
        ColorTransformOptions read = Plain(options, plan.CurveWhite);
        if (from.Transfer == TransferFunction.Hlg && from.Model == ColorModel.Rgb && from.Primaries is ColorPrimaries primaries)
        {
            ColorProfile linear = ColorProfile.Create(primaries, TransferFunction.Linear, "Linear source");
            _toLinear = Compile(from, linear, read, 1000);
            _toGain = Compile(linear, gain, read, 1000);
            Matrix3d xyz = from.ToXyz();
            _sourceLuminance = new Vector3d(xyz[1, 0], xyz[1, 1], xyz[1, 2]);
            _hlgWhite = (float)(plan.CurveWhite / 1000);
        }
        else
        {
            _toLinear = Compile(from, gain, read, 1000);
        }

        // An HDR source keeps its luminances in an HDR target; SDR white goes where the reference white says.
        ColorTransformOptions write = Plain(options, from.IsHdr ? plan.CurveWhite : options.ReferenceWhiteNits);
        _form = ColorPipeline.Create(gain, to, write, 1000).GetLinearForm();
        if (_form is null)
        {
            _toTarget = Compile(gain, to, write, 1000);
        }

        if (_form is null || OutputChannels == 3)
        {
            // The luminance weights the clip uses: the gain space's, or the target's where the clip is in the target, through
            // the matrix.
            Matrix3d y = gain.ToXyz();
            Vector3d row = new(y[1, 0], y[1, 1], y[1, 2]);
            if (_form is not null)
            {
                Matrix3d m = _form.Matrix.Inverse();
                row = new Vector3d(
                    (row.X * m[0, 0]) + (row.Y * m[1, 0]) + (row.Z * m[2, 0]),
                    (row.X * m[0, 1]) + (row.Y * m[1, 1]) + (row.Z * m[2, 1]),
                    (row.X * m[0, 2]) + (row.Y * m[1, 2]) + (row.Z * m[2, 2]));
            }

            _luminance = row;
        }
    }

    public static CompiledTransform Create(HeadroomPlan plan, ColorProfile from, ColorProfile to, ColorTransformOptions options) =>
        new HeadroomTransform(plan, from, to, options);

    public override void Apply(ReadOnlySpan<float> source, Span<float> destination, int count)
    {
        Span<float> first = stackalloc float[Chunk * 3];
        Span<float> second = stackalloc float[Chunk * 3];
        for (int start = 0; start < count; start += Chunk)
        {
            int n = Math.Min(Chunk, count - start);
            Run(source.Slice(start * InputChannels, n * InputChannels), destination.Slice(start * OutputChannels, n * OutputChannels), first, second, n);
        }
    }

    public override void Apply(ReadOnlySpan<byte> source, ByteLayout sourceLayout, Span<byte> destination, ByteLayout destinationLayout, int count)
    {
        int ins = InputChannels, outs = OutputChannels;
        Span<float> input = stackalloc float[Chunk * 4];
        Span<float> output = stackalloc float[Chunk * 4];
        Span<float> first = stackalloc float[Chunk * 3];
        Span<float> second = stackalloc float[Chunk * 3];
        for (int start = 0; start < count; start += Chunk)
        {
            int n = Math.Min(Chunk, count - start);
            for (int i = 0; i < n; i++)
            {
                for (int c = 0; c < ins; c++)
                {
                    input[(i * ins) + c] = source[((start + i) * sourceLayout.Stride) + Offset(sourceLayout, ins, c)] / 255f;
                }
            }

            Run(input[..(n * ins)], output[..(n * outs)], first, second, n);
            for (int i = 0; i < n; i++)
            {
                for (int c = 0; c < outs; c++)
                {
                    destination[((start + i) * destinationLayout.Stride) + Offset(destinationLayout, outs, c)] = To8(output[(i * outs) + c]);
                }
            }
        }
    }

    private static ColorTransformOptions Plain(ColorTransformOptions options, double white) => new()
    {
        Intent = options.Intent,
        BlackPointCompensation = options.BlackPointCompensation,
        ToneMapping = ToneMapping.Clip,
        ReferenceWhiteNits = white,
    };

    private void Run(ReadOnlySpan<float> source, Span<float> destination, Span<float> first, Span<float> second, int n)
    {
        Span<float> colors = first[..(n * 3)];
        _toLinear.Apply(source, colors, n);
        if (_toGain is not null)
        {
            SystemGamma(colors);
            _toGain.Apply(colors, second[..(n * 3)], n);
            colors = second[..(n * 3)];
        }

        for (int i = 0; i < colors.Length; i += 3)
        {
            HeadroomCurve.Map(_blend, ref colors[i], ref colors[i + 1], ref colors[i + 2]);
        }

        if (_form is null)
        {
            if (_limit <= 1)
            {
                Clip(colors, _luminance);
            }

            _toTarget!.Apply(colors, destination, n);
            return;
        }

        Write(colors, destination, n);
    }

    // HLG's reference OOTF (BT.2100 Table 5) works on luminance, where Egami's HLG curve applies the system gamma to each
    // channel: take the channels back to scene light and put the gamma on their luminance.
    private void SystemGamma(Span<float> colors)
    {
        Vector3d y = _sourceLuminance!.Value;
        for (int i = 0; i < colors.Length; i += 3)
        {
            float r = SceneLight(colors[i]), g = SceneLight(colors[i + 1]), b = SceneLight(colors[i + 2]);
            float luminance = (float)((y.X * r) + (y.Y * g) + (y.Z * b));
            float scale = luminance > 0 ? MathF.Pow(luminance, 0.2f) / _hlgWhite : 0;
            (colors[i], colors[i + 1], colors[i + 2]) = (r * scale, g * scale, b * scale);
        }

        float SceneLight(float v) => v > 0 ? MathF.Pow(v * _hlgWhite, 1 / 1.2f) : 0;
    }

    private void Write(ReadOnlySpan<float> colors, Span<float> destination, int n)
    {
        LinearForm form = _form!;
        Matrix3d m = form.Matrix;
        float m0 = (float)m[0, 0], m1 = (float)m[0, 1], m2 = (float)m[0, 2];
        float m3 = (float)m[1, 0], m4 = (float)m[1, 1], m5 = (float)m[1, 2];
        float m6 = (float)m[2, 0], m7 = (float)m[2, 1], m8 = (float)m[2, 2];
        float o0 = (float)form.Offset.X, o1 = (float)form.Offset.Y, o2 = (float)form.Offset.Z;
        float scale = (float)form.Hdr.OutScale;
        Span<float> planes = stackalloc float[Chunk * 3];
        Span<float> x = planes[..n], y = planes.Slice(Chunk, n), z = planes.Slice(Chunk * 2, n);
        for (int i = 0; i < n; i++)
        {
            float r = colors[i * 3], g = colors[(i * 3) + 1], b = colors[(i * 3) + 2];
            x[i] = (m0 * r) + (m1 * g) + (m2 * b) + o0;
            y[i] = (m3 * r) + (m4 * g) + (m5 * b) + o1;
            z[i] = (m6 * r) + (m7 * g) + (m8 * b) + o2;
        }

        if (OutputChannels == 1)
        {
            for (int i = 0; i < n; i++)
            {
                x[i] = MathF.Min(MathF.Max(x[i], 0), _limit) * scale;
            }

            form.OutCurves[0].FromLinear(x, destination);
            return;
        }

        for (int i = 0; i < n; i++)
        {
            (float r, float g, float b) = Clipped(x[i], y[i], z[i], _luminance, _limit);
            (x[i], y[i], z[i]) = (r * scale, g * scale, b * scale);
        }

        form.OutCurves[0].FromLinear(x, x);
        form.OutCurves[1].FromLinear(y, y);
        form.OutCurves[2].FromLinear(z, z);
        for (int i = 0; i < n; i++)
        {
            (destination[i * 3], destination[(i * 3) + 1], destination[(i * 3) + 2]) = (x[i], y[i], z[i]);
        }
    }

    private static void Clip(Span<float> colors, Vector3d luminance)
    {
        for (int i = 0; i < colors.Length; i += 3)
        {
            (colors[i], colors[i + 1], colors[i + 2]) = Clipped(colors[i], colors[i + 1], colors[i + 2], luminance, 1);
        }
    }

    // ColorPipeline's gamut clip, to 0..limit: toward the luminance, which keeps hue.
    private static (float R, float G, float B) Clipped(float r, float g, float b, Vector3d luminance, float limit)
    {
        float y = MathF.Min(MathF.Max((float)((luminance.X * r) + (luminance.Y * g) + (luminance.Z * b)), 0), limit);
        float t = Step(Step(Step(1, r), g), b);
        return t < 1 ? (y + ((r - y) * t), y + ((g - y) * t), y + ((b - y) * t)) : (r, g, b);

        float Step(float t, float v) => v > limit ? MathF.Min(t, (limit - y) / (v - y)) : v < 0 ? MathF.Min(t, y / (y - v)) : t;
    }
}
