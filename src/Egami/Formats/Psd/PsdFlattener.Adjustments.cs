using Egami.Operations;
using Egami.Operations.Compose;

namespace Egami.Formats.Psd;

/// <summary>The flattener's vector masks and adjustment layers.</summary>
internal sealed partial class PsdFlattener
{
    private PsdLayerRecord? _vectorFor;
    private float[]? _vectorPlane;

    /// <summary>
    /// Multiplies a row of coverage from canvas column <paramref name="x0"/> by the layer's vector mask, thinned by its density
    /// and blurred by its feather; or, when the user mask in <paramref name="shape"/> was rendered from the
    /// vector mask (<paramref name="sameEdge"/>), takes the lesser of the two, so the shape's edge is not counted twice.
    /// </summary>
    private void VectorRow(PsdLayerRecord record, int y, int x0, Span<float> shape, bool sameEdge = false)
    {
        if (!ReferenceEquals(_vectorFor, record))
        {
            ReleaseVector();
            _vectorFor = record;
            _vectorPlane = null;
            if (record.Blocks.TryGetValue("vmsk", out byte[]? data) || record.Blocks.TryGetValue("vsms", out data))
            {
                _vectorPlane = PsdVectorMask.Rasterize(data, _width, _height, Charge, _context.Limits.MaxTotalBytes);
            }
            if (_vectorPlane is not null && record.VectorMaskFeather > 0)
            {
                Charge((long)_width * _height);
                Blur(_vectorPlane, _width, _height, record.VectorMaskFeather * FeatherSigma);
            }
        }

        if (_vectorPlane is not float[] plane)
        {
            return;
        }

        float density = record.VectorMaskDensity / 255f;
        int at = (y * _width) + x0;
        for (int i = 0; i < shape.Length; i++)
        {
            float v = 1 - (density * (1 - plane[at + i]));
            shape[i] = sameEdge ? Math.Min(shape[i], v) : shape[i] * v;
        }
    }

    /// <summary>Returns the last vector mask's coverage to the pool.</summary>
    private void ReleaseVector()
    {
        if (_vectorPlane is not null)
        {
            System.Buffers.ArrayPool<float>.Shared.Return(_vectorPlane);
            _vectorPlane = null;
        }

        _vectorFor = null;
    }

    /// <summary>
    /// Adjusts one premultiplied encoded Lab pixel through sRGB: the adjusted color goes back to Lab, blends there with the
    /// layer's mode over the color under it and mixes in by <paramref name="t"/>.
    /// </summary>
    private void LabAdjust(PsdAdjustment adjustment, BlendMode mode, float fill, uint[]? ranges, float[] target, int at, float a, float t, int x, int y)
    {
        float l = target[at] / a, la = target[at + 1] / a, lb = target[at + 2] / a;
        (double sr, double sg, double sb) = SrgbOf(l, la, lb);
        float r = (float)sr, g = (float)sg, b = (float)sb;
        adjustment.Apply(ref r, ref g, ref b);
        (float al, float aa, float ab) = LabOf(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
        if (ranges is not null)
        {
            t *= RangeWeight(ranges, al, aa, ab, target.AsSpan(at, _stride));
        }

        if (IsLabNonSeparable(mode))
        {
            Span<float> under = [l, la, lb];
            LabBlend(mode, under, [al, aa, ab], LabCenter);
            (al, aa, ab) = (under[0], under[1], under[2]);
        }
        else if (mode != BlendMode.SourceOver)
        {
            (al, aa, ab) = BlendAdjusted(mode, fill, (al, aa, ab), (l, la, lb), x, y);
        }

        target[at] = (l + ((al - l) * t)) * a;
        target[at + 1] = (la + ((aa - la) * t)) * a;
        target[at + 2] = (lb + ((ab - lb) * t)) * a;
    }

    /// <summary>Returns how much of an adjusted color the layer's blending ranges let through over the premultiplied pixel under it.</summary>
    private float RangeWeight(uint[] ranges, float r, float g, float b, ReadOnlySpan<float> under)
    {
        Span<float> source = stackalloc float[5];
        (source[0], source[1], source[2]) = (r, g, b);
        if (_channels == 4)
        {
            // The adjusted color as inks, the black under it kept.
            (source[0], source[1], source[2]) = (1 - Math.Clamp(r, 0, 1), 1 - Math.Clamp(g, 0, 1), 1 - Math.Clamp(b, 0, 1));
            source[3] = under[3] / under[4];
        }

        source[_channels] = 1;
        BlendIf(ranges, source[.._stride], under);
        return source[_channels];
    }

    /// <summary>Blends an adjusted color with the color under it as a pixel layer's mode does.</summary>
    private static (float, float, float) BlendAdjusted(BlendMode mode, float fill, (float R, float G, float B) s, (float R, float G, float B) d, int x, int y)
    {
        if (IsSpecial(mode) && (fill < 1 || mode is BlendMode.HardMix or BlendMode.VividLight))
        {
            return (SpecialBlend(mode, d.R, s.R, fill), SpecialBlend(mode, d.G, s.G, fill), SpecialBlend(mode, d.B, s.B, fill));
        }

        if (mode == BlendMode.SoftLight)
        {
            Span<float> source = [s.R, s.G, s.B, 1], under = [d.R, d.G, d.B, 1];
            SoftLight(source, under, 1);
            return (under[0], under[1], under[2]);
        }

        (double R, double G, double B, double A) m = BlendReference.Blend(mode, (s.R, s.G, s.B, 1), (d.R, d.G, d.B, 1), 1, x, y);
        return ((float)m.R, (float)m.G, (float)m.B);
    }

    /// <summary>Applies an adjustment layer to the canvas under it, or to its clipping base's content when it is clipped.</summary>
    /// <remarks>
    /// The adjusted color is the source of a blend with the layer's mode over the color under it, taken as opaque, through the
    /// layer's masks, opacity and fill opacity; alpha does not change.
    /// </remarks>
    private void Adjust(PsdLayer info, PsdLayerRecord record, PsdMask? mask, PsdPending? basis, PsdFrame frame)
    {
        if (!_options.ApplyAdjustments)
        {
            return;
        }

        if (PsdAdjustment.Of(record, IsGray(_file), _context, IsFloating) is not PsdAdjustment adjustment)
        {
            Skip("Psd.AdjustmentSkipped", info.Name);
            return;
        }

        float[] target = basis?.Buffer ?? frame.Canvas;
        // Where the canvas holds nothing there is nothing to adjust.
        Rect area = basis?.Area ?? frame.Content;
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        Charge((long)area.Width * area.Height);
        BlendMode mode = ModeOf(info);
        // The special modes take fill opacity into their formula; the others just multiply it in.
        float opacity = info.Opacity * (IsSpecial(mode) ? 1 : info.FillOpacity);
        float fill = info.FillOpacity;
        uint[]? ranges = HasRanges(record.BlendRanges) ? record.BlendRanges : null;
        bool gray = IsGray(_file);
        Span<float> shape = (_shape ??= new float[_width]).AsSpan(0, area.Width);
        for (int y = area.Y; y < area.Bottom; y++)
        {
            MaskRow(record, mask, y, area.X, shape);
            for (int x = 0; x < area.Width; x++)
            {
                int at = _stride * ((y * _width) + area.X + x);
                float a = target[at + _channels], t = shape[x] * opacity;
                if (a <= 0 || t <= 0)
                {
                    continue;
                }

                float r, g, b;
                if (_channels == 4)
                {
                    // CMYK adjusts through RGB by the plain formula, black kept.
                    (r, g, b) = (1 - Math.Clamp(target[at] / a, 0, 1), 1 - Math.Clamp(target[at + 1] / a, 0, 1), 1 - Math.Clamp(target[at + 2] / a, 0, 1));
                }
                else if (_lab)
                {
                    LabAdjust(adjustment, mode, fill, ranges, target, at, a, t, area.X + x, y);
                    continue;
                }
                else
                {
                    (r, g, b) = (target[at] / a, target[at + 1] / a, target[at + 2] / a);
                }

                float ar = r, ag = g, ab = b;
                adjustment.Apply(ref ar, ref ag, ref ab);
                if (gray)
                {
                    ar = ag = ab = (0.3f * ar) + (0.59f * ag) + (0.11f * ab);
                }

                if (ranges is not null)
                {
                    t *= RangeWeight(ranges, ar, ag, ab, target.AsSpan(at, _stride));
                }

                if (mode != BlendMode.SourceOver)
                {
                    (ar, ag, ab) = BlendAdjusted(mode, fill, (ar, ag, ab), (r, g, b), area.X + x, y);
                }

                (ar, ag, ab) = (r + ((ar - r) * t), g + ((ag - g) * t), b + ((ab - b) * t));
                if (_channels == 4)
                {
                    (ar, ag, ab) = (1 - Math.Clamp(ar, 0, 1), 1 - Math.Clamp(ag, 0, 1), 1 - Math.Clamp(ab, 0, 1));
                }

                target[at] = ar * a;
                target[at + 1] = ag * a;
                target[at + 2] = ab * a;
            }
        }
    }
}
