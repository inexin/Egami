namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// A colour layer of a page, bottom row first: the background or foreground image, each sample covering <see cref="Unit"/> by
/// <see cref="Unit"/> page pixels (the layer's subsampling, times the scale it was rebuilt at).
/// </summary>
internal sealed class LayerImage(byte[] pixels, int width, int height, int channels, int unit)
{
    public byte[] Pixels { get; } = pixels;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public int Channels { get; } = channels;

    public int Unit { get; } = unit;

    /// <summary>Returns the layer with three channels, a gray one's sample repeated.</summary>
    public LayerImage ToRgb(DjVuBudget budget)
    {
        if (Channels == 3)
        {
            return this;
        }

        budget.Take(Pixels.Length * 3L);
        byte[] rgb = new byte[Pixels.Length * 3L];
        for (int i = 0; i < Pixels.Length; i++)
        {
            byte v = Pixels[i];
            rgb[3 * i] = v;
            rgb[(3 * i) + 1] = v;
            rgb[(3 * i) + 2] = v;
        }

        budget.Release(Pixels.Length);
        return new LayerImage(rgb, Width, Height, 3, Unit);
    }
}

/// <summary>
/// Paints a compound page a row at a time (DjVu v3 specification, 7.1.3): the background upscaled to the page, then the
/// foreground through the mask, wherever the mask is black, then the page's gamma correction. At full size the result is
/// ddjvu's, found by running it as a black box: the background is interpolated in sixteenths, a pass down the columns and then
/// one along the rows, each rounded, in coordinates from the page's bottom; the foreground is taken from its nearest sample.
/// Reduced, each output pixel covers <c>scale</c> by <c>scale</c> page pixels: the mask's black ones count as foreground and
/// the rest as background, sampled at the pixel's centre.
/// </summary>
internal sealed class DjVuCompositor
{
    private readonly int _pageWidth;
    private readonly int _pageHeight;
    private readonly int _scale;
    private readonly int _channels;
    private readonly LayerImage? _background;
    private readonly LayerImage? _foreground;
    private readonly byte[]? _mask;
    private readonly ushort[]? _ink;
    private readonly byte[]? _palette;
    private readonly byte[]? _gamma;

    // Per output column: the background's two samples and the sixteenths between them, and the foreground's sample.
    private readonly int[] _left;
    private readonly int[] _right;
    private readonly byte[] _fraction;
    private readonly int[] _foregroundColumn;
    private readonly int[] _row;

    /// <summary>Sets up a page's layers for compositing, <paramref name="scale"/> times smaller than the page.</summary>
    /// <param name="pageWidth">The page's width.</param>
    /// <param name="pageHeight">The page's height.</param>
    /// <param name="scale">The reduction, 1 for full size.</param>
    /// <param name="channels">1 for gray output, 3 for RGB; every layer and the palette have as many.</param>
    /// <param name="background">The background, or null for white.</param>
    /// <param name="foreground">The foreground image, or null for black (or the palette's colours).</param>
    /// <param name="mask">The mask, top row first, 1 for black; null for none.</param>
    /// <param name="ink">Each mask pixel's palette entry plus 1, or null without a palette.</param>
    /// <param name="palette">The palette's colours, <paramref name="channels"/> bytes each.</param>
    /// <param name="gamma">The page's gamma correction, or null for none.</param>
    public DjVuCompositor(int pageWidth, int pageHeight, int scale, int channels, LayerImage? background, LayerImage? foreground, byte[]? mask, ushort[]? ink, byte[]? palette, byte[]? gamma)
    {
        _pageWidth = pageWidth;
        _pageHeight = pageHeight;
        _scale = scale;
        _channels = channels;
        _background = background;
        _foreground = foreground;
        _mask = mask;
        _ink = ink;
        _palette = palette;
        _gamma = gamma;
        Width = (pageWidth + scale - 1) / scale;
        Height = (pageHeight + scale - 1) / scale;
        _left = background is null ? [] : new int[Width];
        _right = background is null ? [] : new int[Width];
        _fraction = background is null ? [] : new byte[Width];
        _foregroundColumn = foreground is null ? [] : new int[Width];
        _row = background is null ? [] : new int[background.Width * channels];
        for (int x = 0; x < Width; x++)
        {
            int centre = Centre(x, pageWidth);
            if (background is not null)
            {
                (_left[x], _right[x], _fraction[x]) = Position(scale == 1 ? x : -1, centre, background.Unit, background.Width);
            }

            if (foreground is not null)
            {
                _foregroundColumn[x] = Math.Min((centre >> 1) / foreground.Unit, foreground.Width - 1);
            }
        }
    }

    /// <summary>Gets the output width.</summary>
    public int Width { get; }

    /// <summary>Gets the output height.</summary>
    public int Height { get; }

    /// <summary>Paints output row <paramref name="y"/>, top first, into <paramref name="target"/>.</summary>
    public void Row(int y, Span<byte> target)
    {
        int channels = _channels;
        int top = y * _scale;
        int bottom = Math.Min(_pageHeight, top + _scale);

        // A bilevel page at full size: black where the mask is set, white elsewhere (0 - 1 wraps to 255).
        if (_scale == 1 && channels == 1 && _background is null && _foreground is null && _palette is null && _ink is null && _mask is not null && _gamma is null)
        {
            ReadOnlySpan<byte> mask = _mask.AsSpan(top * _pageWidth, _pageWidth);
            Span<byte> output = target[..Width];
            mask.CopyTo(output);
            for (int x = 0; x < output.Length; x++)
            {
                output[x]--;
            }

            return;
        }

        // Twice the row's centre, measured from the page's bottom.
        int centre = (2 * _pageHeight) - top - bottom;
        Background(y, centre, target);
        if (_mask is not null)
        {
            int foregroundRow = _foreground is null ? 0 : Math.Min((centre >> 1) / _foreground.Unit, _foreground.Height - 1);
            if (_scale == 1)
            {
                Overlay(top, foregroundRow, target);
            }
            else
            {
                Blend(top, bottom, foregroundRow, target);
            }
        }

        if (_gamma is byte[] gamma)
        {
            for (int i = 0; i < Width * channels; i++)
            {
                target[i] = gamma[target[i]];
            }
        }
    }

    /// <summary>Returns twice the centre of output pixel <paramref name="x"/>'s page pixels, from the left.</summary>
    private int Centre(int x, int pageWidth)
    {
        int left = x * _scale;
        return left + Math.Min(pageWidth, left + _scale);
    }

    /// <summary>
    /// Returns where a page pixel falls between a layer's samples: the two samples and the sixteenths from the first. At full
    /// size (<paramref name="index"/> the page pixel) it is ddjvu's arithmetic; reduced, the centre's.
    /// </summary>
    private static (int First, int Second, byte Fraction) Position(int index, int centre, int unit, int samples)
    {
        int position = index >= 0
            ? (((16 * index) + (unit / 2)) / unit) - 8 + ((8 + (unit / 2)) / unit)
            : (int)Math.Floor(8.0 * (centre - unit) / unit);
        if (position < 0)
        {
            return (0, 0, 0);
        }

        int first = Math.Min(position >> 4, samples - 1);
        return (first, Math.Min(first + 1, samples - 1), (byte)(position & 15));
    }

    private void Background(int y, int centre, Span<byte> target)
    {
        int channels = _channels;
        int width = Width * channels;
        if (_background is not LayerImage layer)
        {
            target[..width].Fill(255);
            return;
        }

        // Down the columns first: the two rows' samples, in sixteenths, rounded.
        (int first, int second, byte f) = Position(_scale == 1 ? _pageHeight - 1 - y : -1, centre, layer.Unit, layer.Height);
        int rowLength = layer.Width * channels;
        ReadOnlySpan<byte> a = layer.Pixels.AsSpan(first * rowLength, rowLength);
        ReadOnlySpan<byte> b = layer.Pixels.AsSpan(second * rowLength, rowLength);
        Span<int> row = _row;
        int g = 16 - f;
        for (int i = 0; i < rowLength; i++)
        {
            row[i] = ((a[i] * g) + (b[i] * f) + 8) >> 4;
        }

        // Then along the row.
        if (channels == 1)
        {
            for (int x = 0; x < Width; x++)
            {
                int fx = _fraction[x];
                target[x] = (byte)(((row[_left[x]] * (16 - fx)) + (row[_right[x]] * fx) + 8) >> 4);
            }

            return;
        }

        for (int x = 0, o = 0; x < Width; x++, o += 3)
        {
            int fx = _fraction[x];
            int gx = 16 - fx;
            int l = _left[x] * 3;
            int r = _right[x] * 3;
            target[o] = (byte)(((row[l] * gx) + (row[r] * fx) + 8) >> 4);
            target[o + 1] = (byte)(((row[l + 1] * gx) + (row[r + 1] * fx) + 8) >> 4);
            target[o + 2] = (byte)(((row[l + 2] * gx) + (row[r + 2] * fx) + 8) >> 4);
        }
    }

    /// <summary>At full size: the foreground's colour wherever the mask is black.</summary>
    private void Overlay(int y, int foregroundRow, Span<byte> target)
    {
        int channels = _channels;
        ReadOnlySpan<byte> mask = _mask.AsSpan(y * _pageWidth, _pageWidth);
        int x = mask.IndexOf((byte)1);
        if (x < 0)
        {
            return;
        }

        ReadOnlySpan<ushort> ink = _ink is null ? default : _ink.AsSpan(y * _pageWidth, _pageWidth);
        for (; x < mask.Length; x++)
        {
            if (mask[x] == 0)
            {
                continue;
            }

            ReadOnlySpan<byte> colour = Ink(ink.IsEmpty ? (ushort)0 : ink[x], foregroundRow, _foreground is null ? 0 : _foregroundColumn[x]);
            colour.CopyTo(target.Slice(x * channels, channels));
        }
    }

    /// <summary>Reduced: each output pixel the mean of its page pixels, foreground where the mask is black.</summary>
    private void Blend(int top, int bottom, int foregroundRow, Span<byte> target)
    {
        int channels = _channels;
        Span<int> sum = stackalloc int[3];
        for (int x = 0; x < Width; x++)
        {
            int left = x * _scale;
            int right = Math.Min(_pageWidth, left + _scale);
            int black = 0;
            sum.Clear();
            for (int py = top; py < bottom; py++)
            {
                int row = py * _pageWidth;
                for (int px = left; px < right; px++)
                {
                    if (_mask![row + px] == 0)
                    {
                        continue;
                    }

                    black++;
                    ReadOnlySpan<byte> colour = Ink(_ink is null ? (ushort)0 : _ink[row + px], foregroundRow, _foreground is null ? 0 : _foregroundColumn[x]);
                    for (int c = 0; c < channels; c++)
                    {
                        sum[c] += colour[c];
                    }
                }
            }

            if (black == 0)
            {
                continue;
            }

            int area = (bottom - top) * (right - left);
            Span<byte> pixel = target.Slice(x * channels, channels);
            for (int c = 0; c < channels; c++)
            {
                pixel[c] = (byte)((sum[c] + (pixel[c] * (area - black)) + (area / 2)) / area);
            }
        }
    }

    /// <summary>Returns the colour of a black mask pixel: its palette entry, the foreground image's sample, or black.</summary>
    private ReadOnlySpan<byte> Ink(ushort entry, int foregroundRow, int foregroundColumn)
    {
        if (entry > 0)
        {
            return _palette.AsSpan((entry - 1) * _channels, _channels);
        }

        if (_foreground is LayerImage layer)
        {
            return layer.Pixels.AsSpan(((foregroundRow * layer.Width) + foregroundColumn) * _channels, _channels);
        }

        if (_palette is byte[] palette)
        {
            // A shape without a colour of its own takes the palette's first.
            return palette.AsSpan(0, _channels);
        }

        return _channels == 1 ? [0] : [0, 0, 0];
    }
}
