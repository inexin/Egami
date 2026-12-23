using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Barcodes.PrintCheck;

/// <summary>
/// The red channel of a picture, and the reflectance each of its values stands for: retail scanners read with red light
/// (660 nm). Pixel x, y covers the square from (x, y) to (x + 1, y + 1).
/// </summary>
internal sealed class ReflectanceImage
{
    private readonly byte[] _red;
    private readonly float[] _reflectance;
    private double[] _sums = [0];

    private ReflectanceImage(byte[] red, int width, int height, float[] reflectance)
    {
        _red = red;
        Width = width;
        Height = height;
        _reflectance = reflectance;
    }

    public int Width { get; }

    public int Height { get; }

    public static ReflectanceImage From<TPixel>(Raster<TPixel> raster, BarcodePrintCalibration? calibration)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = raster.Width, height = raster.Height;
        byte[] red = new byte[checked(width * height)];
        Rgba8[]? row = typeof(TPixel) == typeof(Gray8) ? null : new Rgba8[width];
        for (int y = 0; y < height; y++)
        {
            Span<byte> target = red.AsSpan(y * width, width);
            if (row is null)
            {
                MemoryMarshal.AsBytes(raster.Row(y)).CopyTo(target);
                continue;
            }

            PixelConvert.Convert<TPixel, Rgba8>(raster.Row(y), row);
            for (int x = 0; x < width; x++)
            {
                target[x] = row[x].R;
            }
        }

        return new ReflectanceImage(red, width, height, Table(raster.Metadata.ColorSpace == ColorSpaceHint.Linear, calibration));
    }

    private static float[] Table(bool linear, BarcodePrintCalibration? calibration)
    {
        float[] table = new float[256];
        for (int v = 0; v < 256; v++)
        {
            table[v] = (float)Linear(v, linear);
        }

        if (calibration is BarcodePrintCalibration c)
        {
            double white = Linear(c.WhiteValue, linear), black = Linear(c.BlackValue, linear);
            double scale = (c.WhiteReflectance - c.BlackReflectance) / (white - black);
            for (int v = 0; v < 256; v++)
            {
                table[v] = (float)Math.Clamp(c.BlackReflectance + ((table[v] - black) * scale), 0, 1);
            }
        }

        return table;
    }

    /// <summary>A picture value as linear light, from 0 to 1 (the sRGB transfer function, IEC 61966-2-1).</summary>
    private static double Linear(int value, bool linear)
    {
        double s = value / 255.0;
        return linear ? s : s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    public bool Contains(Vector2 point) => point.X >= 0 && point.Y >= 0 && point.X < Width && point.Y < Height;

    /// <summary>The value of the pixel under a point; a point outside takes the nearest pixel.</summary>
    public byte Value(Vector2 point) =>
        _red[(Math.Clamp((int)point.Y, 0, Height - 1) * Width) + Math.Clamp((int)point.X, 0, Width - 1)];

    /// <summary>The reflectance at a point, between the four nearest pixel centers.</summary>
    public float At(Vector2 point)
    {
        float x = point.X - 0.5f, y = point.Y - 0.5f;
        float left = MathF.Floor(x), top = MathF.Floor(y);
        float fx = x - left, fy = y - top;
        int x0 = Math.Clamp((int)left, 0, Width - 1), x1 = Math.Clamp((int)left + 1, 0, Width - 1);
        int y0 = Math.Clamp((int)top, 0, Height - 1) * Width, y1 = Math.Clamp((int)top + 1, 0, Height - 1) * Width;
        float above = _reflectance[_red[y0 + x0]] + (fx * (_reflectance[_red[y0 + x1]] - _reflectance[_red[y0 + x0]]));
        float below = _reflectance[_red[y1 + x0]] + (fx * (_reflectance[_red[y1 + x1]] - _reflectance[_red[y1 + x0]]));
        return above + (fy * (below - above));
    }

    /// <summary>
    /// What a round measuring spot sees with its center at each of <paramref name="samples"/>.Length places, <paramref
    /// name="step"/> pixels apart from <paramref name="start"/> in the direction <paramref name="along"/>, as reflectance in
    /// percent. The disk is cut into rows along the line, each the average of its chord, weighted by the chord's length.
    /// </summary>
    public void Spot(Vector2 start, Vector2 along, float step, double diameter, Span<float> samples)
    {
        var across = new Vector2(-along.Y, along.X);
        int rows = Math.Clamp((int)Math.Ceiling(diameter * 4), 5, 16);
        double radius = diameter / 2;
        int pad = (int)Math.Ceiling(radius / step) + 1, count = samples.Length + (2 * pad);
        if (_sums.Length <= count)
        {
            _sums = new double[count + 1];
        }

        double[] sums = _sums;
        double total = 0;
        samples.Clear();
        for (int j = 0; j < rows; j++)
        {
            double offset = ((j + 0.5) / rows * diameter) - radius;
            double half = Math.Sqrt(Math.Max(0, (radius * radius) - (offset * offset))) / step;
            total += 2 * half;
            Vector2 row = start + (across * (float)offset) - (along * (pad * step));
            for (int i = 0; i < count; i++)
            {
                sums[i + 1] = sums[i] + _reflectance[Value(row + (along * (i * step)))];
            }

            // Sample i covers half a step on either side of its place, so place p lies at p + 0.5 in the running sums.
            for (int i = 0; i < samples.Length; i++)
            {
                double center = i + pad + 0.5;
                samples[i] += (float)(Sum(sums, center + half) - Sum(sums, center - half));
            }
        }

        float scale = (float)(100 / total);
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] *= scale;
        }
    }

    /// <summary>
    /// What a round measuring spot sees with its center at a point, as reflectance in percent: rows across the disk, each the
    /// average of its chord over the pixels it crosses, weighted by the chord's length.
    /// </summary>
    public float Disk(Vector2 center, double diameter)
    {
        int rows = Math.Clamp((int)Math.Ceiling(diameter * 4), 5, 16);
        double radius = diameter / 2, sum = 0, total = 0;
        for (int j = 0; j < rows; j++)
        {
            double offset = ((j + 0.5) / rows * diameter) - radius;
            double half = Math.Sqrt(Math.Max(0, (radius * radius) - (offset * offset)));
            double from = center.X - half, to = center.X + half;
            int y = Math.Clamp((int)Math.Floor(center.Y + offset), 0, Height - 1) * Width;
            for (int x = (int)Math.Floor(from); x < to; x++)
            {
                double cover = Math.Min(x + 1, to) - Math.Max(x, from);
                sum += cover * _reflectance[_red[y + Math.Clamp(x, 0, Width - 1)]];
            }

            total += 2 * half;
        }

        return total > 0 ? (float)(sum / total * 100) : At(center) * 100;
    }

    private static double Sum(double[] sums, double at)
    {
        int whole = (int)at;
        return sums[whole] + ((at - whole) * (sums[whole + 1] - sums[whole]));
    }
}
