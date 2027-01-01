using Egami.Pixels;

namespace Egami.Formats.Extended.Layers.Filters;

/// <summary>A filter Egami applies, made from an app's <see cref="LayeredFilter"/>.</summary>
/// <param name="Run">Changes the pixels in place.</param>
internal sealed record LayerFilter(Action<FilterPixels> Run)
{
    /// <summary>Gets how far the filtered picture can reach past the pixels it is made from.</summary>
    public int Reach { get; init; }

    /// <summary>Gets the bytes of the lookup tables made with the filter, which it holds for as long as it lives.</summary>
    public long Tables { get; init; }

    /// <summary>Gets whether the filter needs the whole canvas, not only where the pixels are.</summary>
    public bool WholeCanvas { get; init; }

    /// <summary>Gets the bytes <see cref="Run"/> takes beside the pixels, for each of them.</summary>
    public int ScratchPerPixel { get; init; }

    /// <summary>Gets the bytes <see cref="Apply"/> takes beside the pixels, for each of them.</summary>
    public int WorkingPerPixel => ScratchPerPixel + (Opacity >= 1 && Region is null ? 0 : 16);

    /// <summary>Gets how much of the filtered picture shows.</summary>
    public float Opacity { get; init; } = 1;

    /// <summary>Gets whether the opacity and region mix in linear light, the stored values being encoded.</summary>
    public bool MixLinear { get; init; }

    /// <summary>Gets where the filter applies, or <see langword="null"/> for everywhere.</summary>
    public FilterRegion? Region { get; init; }

    /// <summary>
    /// Applies the filter to pixels whose first one is at <paramref name="left"/>, <paramref name="top"/> on the canvas.
    /// </summary>
    public void Apply(FilterPixels pixels, int left, int top)
    {
        if (Opacity >= 1 && Region is null)
        {
            Run(pixels);
            return;
        }

        float[] before = pixels.Data.AsSpan(0, pixels.Length).ToArray();
        Run(pixels);
        FilterPixels original = new(before, pixels.Width, pixels.Height);
        if (MixLinear)
        {
            original.Convert(toLinear: true);
            pixels.Convert(toLinear: true);
        }

        float[] data = pixels.Data;
        float[] row = new float[pixels.Width];
        for (int y = 0; y < pixels.Height; y++)
        {
            row.AsSpan().Fill(Opacity);
            Region?.Multiply(row, left, top + y);
            for (int x = 0; x < row.Length; x++)
            {
                int at = 4 * ((y * pixels.Width) + x);
                for (int c = 0; c < 4; c++)
                {
                    data[at + c] = before[at + c] + ((data[at + c] - before[at + c]) * row[x]);
                }
            }
        }

        if (MixLinear)
        {
            pixels.Convert(toLinear: false);
        }
    }
}

/// <summary>Where a filter applies: coverage from <paramref name="Pixels"/> at <paramref name="Bounds"/> on the canvas, and <paramref name="Outside"/> elsewhere.</summary>
internal sealed record FilterRegion(Raster Pixels, Rect Bounds, float Outside)
{
    /// <summary>Multiplies a row of weights, its first one at <paramref name="left"/> on the canvas row <paramref name="y"/>.</summary>
    public void Multiply(Span<float> row, int left, int y)
    {
        int from = Math.Clamp(Bounds.X - left, 0, row.Length), to = Math.Clamp(Bounds.Right - left, 0, row.Length);
        if (y < Bounds.Y || y >= Bounds.Bottom || from >= to)
        {
            from = to = 0;
        }

        for (int i = 0; i < row.Length; i++)
        {
            if (i < from || i >= to)
            {
                row[i] *= Outside;
            }
        }

        if (from < to)
        {
            GrayF32[] values = new GrayF32[to - from];
            Pixels.ReadRow(y - Bounds.Y, left + from - Bounds.X, values);
            for (int i = 0; i < values.Length; i++)
            {
                row[from + i] *= Math.Clamp(values[i].L, 0, 1);
            }
        }
    }
}
