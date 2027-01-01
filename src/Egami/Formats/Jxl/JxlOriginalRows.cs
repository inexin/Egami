using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Formats.Jxl;

/// <summary>
/// Fills <see cref="JxlLinearImage"/> row by row for the lossy modes without XYB (<see cref="JxlLossyMode.Rgb"/> and
/// <see cref="JxlLossyMode.Modular"/>): each sample as it is in the raster's own color space, 0 to 1 (floats keep their range);
/// gray in all three planes, CMYK as 1 − C, 1 − M and 1 − Y with 1 − K as black, as JPEG XL stores ink. Narrow-range gray is
/// expanded, as the file names a gray space full range.
/// </summary>
internal sealed class JxlOriginalRows
{
    private readonly int _width;
    private readonly bool _cmyk;
    private readonly ColorTransform? _fullSignal;

    internal JxlOriginalRows(int width, int height, ColorProfile profile, PixelLayoutInfo layout)
    {
        _width = width;
        _cmyk = profile.Model == ColorModel.Cmyk;
        bool gray = !_cmyk && (layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha || profile.Model == ColorModel.Gray);
        _fullSignal = JxlWriter.ExpandsGray(gray, profile) ? ColorTransform.Create(profile, profile.FullRange) : null;
        if (profile.IsHdr && profile.Transfer is TransferFunction transfer)
        {
            IntensityTarget = transfer.Equals(TransferFunction.Pq) ? 10000 : 1000;
        }

        int count = width * height;
        Image = new JxlLinearImage(width, height, [new float[count], new float[count], new float[count]], gray, _cmyk ? new float[count] : null);
    }

    /// <summary>Gets whether the rows carry a black ink.</summary>
    internal bool HasBlack => _cmyk;

    /// <summary>Gets the image the rows are written into.</summary>
    internal JxlLinearImage Image { get; }

    /// <summary>Gets the cd/m² the image header names: 10,000 for PQ, 1,000 for HLG, else 255.</summary>
    internal float IntensityTarget { get; } = 255;

    /// <summary>Copies row <paramref name="y"/> into the planes.</summary>
    internal void Add<TPixel>(ReadOnlySpan<TPixel> row, int y)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int at = y * _width;
        float[][] color = Image.Color;
        if (_cmyk)
        {
            Cmyk16[] inks = ArrayPool<Cmyk16>.Shared.Rent(_width);
            PixelConvert.Convert(row, inks.AsSpan(0, _width));
            float[] black = Image.Black!;
            for (int x = 0; x < _width; x++)
            {
                Cmyk16 p = inks[x];
                color[0][at + x] = 1 - (p.C / 65535f);
                color[1][at + x] = 1 - (p.M / 65535f);
                color[2][at + x] = 1 - (p.Y / 65535f);
                black[at + x] = 1 - (p.K / 65535f);
            }

            ArrayPool<Cmyk16>.Shared.Return(inks);
            return;
        }

        if (Image.IsGray)
        {
            GrayF32[] gray = ArrayPool<GrayF32>.Shared.Rent(_width);
            if (_fullSignal is null)
            {
                PixelConvert.Convert(row, gray.AsSpan(0, _width));
            }
            else
            {
                _fullSignal.Apply<TPixel, GrayF32>(row, gray.AsSpan(0, _width));
            }

            for (int x = 0; x < _width; x++)
            {
                float l = gray[x].L;
                (color[0][at + x], color[1][at + x], color[2][at + x]) = (l, l, l);
            }

            ArrayPool<GrayF32>.Shared.Return(gray);
            JxlLinearRows.MakeFinite<TPixel>(color, at, _width, 1);
            return;
        }

        if (typeof(TPixel) == typeof(Rgb8) || typeof(TPixel) == typeof(Rgba8))
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(row);
            int step = typeof(TPixel) == typeof(Rgb8) ? 3 : 4;
            for (int x = 0; x < _width; x++)
            {
                color[0][at + x] = bytes[x * step] * (1 / 255f);
                color[1][at + x] = bytes[(x * step) + 1] * (1 / 255f);
                color[2][at + x] = bytes[(x * step) + 2] * (1 / 255f);
            }

            return;
        }

        RgbaF32[] pooled = ArrayPool<RgbaF32>.Shared.Rent(_width);
        Span<RgbaF32> rgb = pooled.AsSpan(0, _width);
        PixelConvert.Convert(row, rgb);
        for (int x = 0; x < _width; x++)
        {
            (color[0][at + x], color[1][at + x], color[2][at + x]) = (rgb[x].R, rgb[x].G, rgb[x].B);
        }

        ArrayPool<RgbaF32>.Shared.Return(pooled);
        JxlLinearRows.MakeFinite<TPixel>(color, at, _width, 1);
    }
}
