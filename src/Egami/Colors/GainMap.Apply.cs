using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Colors;

/// <content>Applying a gain map: the HDR rendition of a base image at a display headroom.</content>
public sealed partial class GainMap
{
    /// <summary>Entries of the gain factor table over the map's 0 to 1 range; values in between are interpolated.</summary>
    private const int FactorSteps = 4096;

    /// <summary>
    /// The largest log2 gain applied either way: a factor of 65,536 is past what the rendition's half floats hold, and files
    /// may state any number.
    /// </summary>
    private const double MaxAppliedLogGain = 16;

    /// <summary>
    /// Returns the rendition of <paramref name="baseImage"/> for a display with <paramref name="headroom"/> (its peak over SDR
    /// white, linear; <see langword="null"/> for the map's full HDR capacity): linear <see cref="RgbaF16"/> with 1.0 as SDR white
    /// (203 cd/m²), in the base image's primaries, with the base image's alpha where it has one and with
    /// <see cref="HdrMetadata.MaxContentLightLevel"/> set from the map's largest boost. A map that applies in the alternate
    /// rendition's color space (<see cref="GainMapInfo.UseBaseColorSpace"/> false) does so when
    /// <see cref="GainMapInfo.AlternateProfile"/> gives its primaries; colors outside the base primaries then have components
    /// below 0. The map is upsampled bilinearly row by row, so no full-size copy of it is made.
    /// </summary>
    /// <param name="baseImage">The base image, in its own encoding (usually sRGB), the size the map was made for (it may differ by scale).</param>
    /// <param name="headroom">The display headroom, 1 or more, or <see langword="null"/> for full HDR.</param>
    /// <returns>The rendition. The caller disposes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="baseImage"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="headroom"/> is below 1.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Hdr.cs" region="gain-map"/>
    /// </example>
    public Raster<RgbaF16> Apply(Raster baseImage, double? headroom = null)
    {
        ArgumentNullException.ThrowIfNull(baseImage);
        if (headroom is double h && !(h >= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(headroom), h, "The headroom is 1 (SDR) or more.");
        }

        ColorProfile profile = baseImage.Metadata.GetColorProfile();
        using Raster<Rgba16>? expanded = profile.IsNarrowRange ? baseImage.ConvertColor<Rgba16>(profile.FullRange) : null;
        TransferFunction transfer = profile.Transfer ?? TransferFunction.Srgb;
        Raster<RgbaF16> result = Raster.Create<RgbaF16>(baseImage.Width, baseImage.Height, baseImage.Context);
        try
        {
            double weight = Info.Weight(headroom ?? Math.Pow(2, Math.Max(Info.HdrCapacityMax, Info.HdrCapacityMin)));
            float[][] factors = [Factors(0, weight), Factors(1, weight), Factors(2, weight)];
            float[] toLinear = new float[256];
            for (int i = 0; i < 256; i++)
            {
                toLinear[i] = (float)transfer.ToLinear(i / 255.0);
            }

            ApplyRows(expanded ?? baseImage, result, factors, toLinear, transfer, WorkingSpace(profile));
            RasterMetadata metadata = result.Metadata;
            metadata.ColorSpace = ColorSpaceHint.Linear;
            metadata.Primaries = profile.Primaries is { } p && !p.IsCloseTo(ColorPrimaries.Rec709) ? p : null;
            double maxBoost = Math.Max(Info.GainMapMax.Red, Math.Max(Info.GainMapMax.Green, Info.GainMapMax.Blue));
            double minBoost = Math.Min(Info.GainMapMin.Red, Math.Min(Info.GainMapMin.Green, Info.GainMapMin.Blue));
            // An HDR base already holds the largest boost; the weight (−1 to 0) takes part of it away.
            double reach = Info.BaseRenditionIsHdr ? 1 + weight : weight;
            double peak = Math.Pow(2, Math.Min(Math.Max(maxBoost * reach, minBoost * reach), MaxAppliedLogGain));
            metadata.Hdr = new HdrMetadata { MaxContentLightLevel = 203 * Math.Max(1, peak) };
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The gain factor of channel <paramref name="c"/> at <see cref="FactorSteps"/> map values: 2^(lerp(min, max, g^(1/gamma)) × weight).
    /// </summary>
    private float[] Factors(int c, double weight)
    {
        float[] table = new float[FactorSteps + 1];
        double min = Info.GainMapMin[c], max = Info.GainMapMax[c], gamma = Info.Gamma[c];
        for (int i = 0; i <= FactorSteps; i++)
        {
            double g = i / (double)FactorSteps;
            if (gamma != 1)
            {
                g = Math.Pow(g, 1 / gamma);
            }

            table[i] = (float)Math.Pow(2, Math.Clamp(((min * (1 - g)) + (max * g)) * weight, -MaxAppliedLogGain, MaxAppliedLogGain));
        }

        return table;
    }

    // The matrices from linear base to linear working primaries and back, or null when the map applies in the base's.
    private (float[] To, float[] Back)? WorkingSpace(ColorProfile profile)
    {
        ColorPrimaries primaries = profile.Primaries ?? ColorPrimaries.Rec709;
        if (Info.UseBaseColorSpace || Info.AlternateProfile?.Primaries is not ColorPrimaries alternate || alternate.IsCloseTo(primaries))
        {
            return null;
        }

        ColorProfile from = ColorProfile.Create(primaries, TransferFunction.Linear), to = ColorProfile.Create(alternate, TransferFunction.Linear);
        Matrix3d m = ColorPipeline.Create(from, to, RenderingIntent.RelativeColorimetric, false).GetLinearForm()!.Matrix;
        return (Flat(m), Flat(m.Inverse()));

        static float[] Flat(Matrix3d m) => [(float)m[0, 0], (float)m[0, 1], (float)m[0, 2], (float)m[1, 0], (float)m[1, 1], (float)m[1, 2], (float)m[2, 0], (float)m[2, 1], (float)m[2, 2]];
    }

    private static void Transform(float[] m, ref float r, ref float g, ref float b) =>
        (r, g, b) = ((m[0] * r) + (m[1] * g) + (m[2] * b), (m[3] * r) + (m[4] * g) + (m[5] * b), (m[6] * r) + (m[7] * g) + (m[8] * b));

    private static readonly Half Opaque = (Half)1f;

    private static readonly Half[] HalfOf = [.. Enumerable.Range(0, 256).Select(i => (Half)(i / 255f))];

    private void ApplyRows(Raster baseImage, Raster<RgbaF16> result, float[][] factors, float[] toLinear, TransferFunction transfer, (float[] To, float[] Back)? working)
    {
        bool alpha = baseImage.Layout.HasAlpha;
        int width = baseImage.Width, height = baseImage.Height;
        int mapW = Width, mapH = Height, channels = Channels;
        byte[] pixels = Pixels;
        float offsetSdrR = (float)Info.OffsetSdr.Red, offsetSdrG = (float)Info.OffsetSdr.Green, offsetSdrB = (float)Info.OffsetSdr.Blue;
        float offsetHdrR = (float)Info.OffsetHdr.Red, offsetHdrG = (float)Info.OffsetHdr.Green, offsetHdrB = (float)Info.OffsetHdr.Blue;
        bool eightBit = baseImage.Layout.ChannelType == PixelChannelType.Unorm8;

        // Each output column's two map columns and weight. Map pixel n covers base pixel n × scale onward, as libultrahdr samples
        // when it makes the map and when it applies it, so the corners line up rather than the pixel centers.
        int[] x0 = new int[width], x1 = new int[width];
        float[] fx = new float[width];
        for (int x = 0; x < width; x++)
        {
            double mx = (double)x * mapW / width;
            Corners(mx, mapW, out x0[x], out x1[x], out fx[x]);
        }

        // Bands of rows run in parallel; each has its own row buffers.
        const int Band = 32;
        int bands = (height + Band - 1) / Band;
        int threads = (long)width * height < 256 * 1024 ? 1 : Math.Max(1, Math.Min(baseImage.Context.MaxParallelism, bands));
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = threads }, band =>
        {
            // A base with alpha is read with it, one row of one of these four.
            Rgb8[] rgb8 = eightBit && !alpha ? ArrayPool<Rgb8>.Shared.Rent(width) : [];
            RgbF32[] rgbF = !eightBit && !alpha ? ArrayPool<RgbF32>.Shared.Rent(width) : [];
            Rgba8[] rgba8 = eightBit && alpha ? ArrayPool<Rgba8>.Shared.Rent(width) : [];
            RgbaF32[] rgbaF = !eightBit && alpha ? ArrayPool<RgbaF32>.Shared.Rent(width) : [];
            float[] line = ArrayPool<float>.Shared.Rent(mapW * channels);
            try
            {
                for (int y = band * Band; y < Math.Min(height, (band + 1) * Band); y++)
                {
                    double my = (double)y * mapH / height;
                    Corners(my, mapH, out int y0, out int y1, out float fy);

                    // The map row at this height, interpolated between its two rows, as 0 to 1.
                    Span<float> mapLine = line.AsSpan(0, mapW * channels);
                    ReadOnlySpan<byte> a = pixels.AsSpan(y0 * mapW * channels, mapW * channels), b = pixels.AsSpan(y1 * mapW * channels, mapW * channels);
                    for (int i = 0; i < mapLine.Length; i++)
                    {
                        mapLine[i] = ((a[i] * (1 - fy)) + (b[i] * fy)) * (1f / 255);
                    }

                    Span<RgbaF16> output = result.Row(y);
                    if (rgb8.Length > 0)
                    {
                        baseImage.ReadRow(y, 0, rgb8.AsSpan(0, width));
                    }
                    else if (rgba8.Length > 0)
                    {
                        baseImage.ReadRow(y, 0, rgba8.AsSpan(0, width));
                    }
                    else if (rgbF.Length > 0)
                    {
                        baseImage.ReadRow(y, 0, rgbF.AsSpan(0, width));
                    }
                    else
                    {
                        baseImage.ReadRow(y, 0, rgbaF.AsSpan(0, width));
                    }

                    for (int x = 0; x < width; x++)
                    {
                        float r, g, bl;
                        Half opacity = Opaque;
                        if (eightBit)
                        {
                            Rgb8 p;
                            if (alpha)
                            {
                                Rgba8 q = rgba8[x];
                                p = new Rgb8(q.R, q.G, q.B);
                                opacity = HalfOf[q.A];
                            }
                            else
                            {
                                p = rgb8[x];
                            }

                            r = toLinear[p.R];
                            g = toLinear[p.G];
                            bl = toLinear[p.B];
                        }
                        else
                        {
                            RgbF32 p;
                            if (alpha)
                            {
                                RgbaF32 q = rgbaF[x];
                                p = new RgbF32(q.R, q.G, q.B);
                                opacity = (Half)q.A;
                            }
                            else
                            {
                                p = rgbF[x];
                            }

                            r = (float)transfer.ToLinear(p.R);
                            g = (float)transfer.ToLinear(p.G);
                            bl = (float)transfer.ToLinear(p.B);
                        }

                        if (working is { } space)
                        {
                            Transform(space.To, ref r, ref g, ref bl);
                        }

                        float wx = fx[x];
                        int i0 = x0[x] * channels, i1 = x1[x] * channels;
                        float gr = (mapLine[i0] * (1 - wx)) + (mapLine[i1] * wx);
                        float gg = gr, gb = gr;
                        if (channels == 3)
                        {
                            gg = (mapLine[i0 + 1] * (1 - wx)) + (mapLine[i1 + 1] * wx);
                            gb = (mapLine[i0 + 2] * (1 - wx)) + (mapLine[i1 + 2] * wx);
                        }

                        float hr = ((r + offsetSdrR) * Lookup(factors[0], gr)) - offsetHdrR;
                        float hg = ((g + offsetSdrG) * Lookup(factors[1], gg)) - offsetHdrG;
                        float hb = ((bl + offsetSdrB) * Lookup(factors[2], gb)) - offsetHdrB;
                        (hr, hg, hb) = (MathF.Max(hr, 0), MathF.Max(hg, 0), MathF.Max(hb, 0));
                        if (working is { } back)
                        {
                            Transform(back.Back, ref hr, ref hg, ref hb);
                        }

                        output[x] = new RgbaF16((Half)hr, (Half)hg, (Half)hb, opacity);
                    }
                }
            }
            finally
            {
                if (rgb8.Length > 0)
                {
                    ArrayPool<Rgb8>.Shared.Return(rgb8);
                }

                if (rgbF.Length > 0)
                {
                    ArrayPool<RgbF32>.Shared.Return(rgbF);
                }

                if (rgba8.Length > 0)
                {
                    ArrayPool<Rgba8>.Shared.Return(rgba8);
                }

                if (rgbaF.Length > 0)
                {
                    ArrayPool<RgbaF32>.Shared.Return(rgbaF);
                }

                ArrayPool<float>.Shared.Return(line);
            }
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Lookup(float[] table, float g)
    {
        float position = Math.Clamp(g, 0, 1) * FactorSteps;
        int i = Math.Min((int)position, FactorSteps - 1);
        float t = position - i;
        return table[i] + ((table[i + 1] - table[i]) * t);
    }

    /// <summary>The two samples around position <paramref name="m"/> and the weight of the second, clamped at the edges.</summary>
    private static void Corners(double m, int size, out int lower, out int upper, out float weight)
    {
        if (m <= 0)
        {
            lower = upper = 0;
            weight = 0;
            return;
        }

        lower = Math.Min((int)m, size - 1);
        upper = Math.Min(lower + 1, size - 1);
        weight = (float)(m - lower);
    }
}
