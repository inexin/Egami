using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Operations.Color;

/// <summary>
/// Tone maps linear HDR pixels (reference white 1.0) into 0..1 on max(R, G, B). Recorded unbound; the pipeline binds it to the
/// raster's <see cref="HdrMetadata"/> for the source peak when none was given.
/// </summary>
internal sealed class ToneMapOperation(ColorTransformOptions options, HdrMetadata? hdr = null, ColorProfile? source = null) : IRasterOperation, IUpdatesColor
{
    private const double ReferenceWhite = 203;

    public ToneMapOperation Bind(HdrMetadata? metadata, ColorProfile? profile) => new(options, metadata, profile);

    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (ColorTransform.ModelOf<TPixel>() is not ColorModel model || model == ColorModel.Cmyk)
        {
            if (!input.IsInPlace)
            {
                input.ForEachBand((start, end) =>
                {
                    for (int y = start; y < end; y++)
                    {
                        input.Source.Row(y).CopyTo(input.Destination.Row(y));
                    }
                });
            }

            return;
        }

        bool gray = model == ColorModel.Gray;
        if (CurveFor(gray) is CompiledTransform curve)
        {
            Follow(input, curve, gray);
            return;
        }

        double target = Math.Pow(2, options.TargetHeadroom ?? 0);
        ToneTable table = ToneTable.For(options.ToneMapping, options.PeakFor(hdr) / ReferenceWhite, target);
        PixelPlane<TPixel> src = input.Source, dst = input.Destination;
        input.ForEachBand((start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                Span<TPixel> from = src.Row(y), to = dst.Row(y);
                for (int x = 0; x < from.Length; x++)
                {
                    Vector4 v = Finite(from[x].ToScaled());
                    float max = gray ? v.X : MathF.Max(v.X, MathF.Max(v.Y, v.Z));
                    float ratio = table.Ratio(max);

                    // The result lies in 0..1: a channel below 0, as a color outside the gamut has, becomes 0.
                    Vector4 mapped = new(v.X * ratio, v.Y * ratio, v.Z * ratio, v.W);
                    to[x] = TPixel.FromScaled(Vector4.Max(mapped, new Vector4(0, 0, 0, float.NegativeInfinity)));
                }
            }
        });
    }

    public void UpdateMetadata(RasterMetadata metadata, ColorModel? pixels) => metadata.Hdr = null;

    // An infinite highlight is mapped as the brightest finite one, so it comes out at the target's peak. Alpha is left as it is.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Finite(Vector4 v)
    {
        const float Most = 1e30f;

        // The limit comes first, so NaN passes through as before.
        Vector128<float> high = Vector128.Create(Most, Most, Most, float.PositiveInfinity);
        Vector128<float> low = Vector128.Create(-Most, -Most, -Most, float.NegativeInfinity);
        return Vector128.MaxNative(low, Vector128.MinNative(high, v.AsVector128())).AsVector4();
    }

    // The file's curve, for pixels that are linear light in the raster's primaries, 1 being the curve's reference white.
    private CompiledTransform? CurveFor(bool gray)
    {
        if (source?.Transfer is not { IsLinear: true } || hdr?.AdaptiveToneMap is not AdaptiveToneMap toneMap)
        {
            return null;
        }

        ColorProfile linear = gray ? ColorProfile.GrayLinear
            : source.Primaries is ColorPrimaries primaries ? ColorProfile.Create(primaries, TransferFunction.Linear) : ColorProfile.LinearSrgb;
        if (!HeadroomPlan.Follows(toneMap, linear, options))
        {
            return null;
        }

        var plan = new HeadroomPlan(toneMap.Curve!, toneMap.ReferenceWhite, options.TargetHeadroom ?? 0);
        return HeadroomTransform.Create(plan, linear, linear, options);
    }

    private static void Follow<TPixel>(OperationInput<TPixel> input, CompiledTransform curve, bool gray)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        PixelPlane<TPixel> src = input.Source, dst = input.Destination;
        int channels = gray ? 1 : 3;
        input.ForEachBand((start, end) =>
        {
            const int Count = 256;
            Span<float> colors = stackalloc float[Count * 3];
            Span<float> mapped = stackalloc float[Count * 3];
            Span<float> alpha = stackalloc float[Count];
            for (int y = start; y < end; y++)
            {
                Span<TPixel> from = src.Row(y), to = dst.Row(y);
                for (int x = 0; x < from.Length; x += Count)
                {
                    int n = Math.Min(Count, from.Length - x);
                    for (int i = 0; i < n; i++)
                    {
                        Vector4 v = Finite(from[x + i].ToScaled());
                        alpha[i] = v.W;
                        colors[i * channels] = v.X;
                        if (!gray)
                        {
                            (colors[(i * 3) + 1], colors[(i * 3) + 2]) = (v.Y, v.Z);
                        }
                    }

                    curve.Apply(colors[..(n * channels)], mapped[..(n * channels)], n);
                    for (int i = 0; i < n; i++)
                    {
                        float r = mapped[i * channels];
                        to[x + i] = TPixel.FromScaled(gray ? new Vector4(r, r, r, alpha[i]) : new Vector4(r, mapped[(i * 3) + 1], mapped[(i * 3) + 2], alpha[i]));
                    }
                }
            }
        });
    }
}
