using Egami.Pixels;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// Estimates the as-shot white balance of a file that records none (ERF, MEF) from its embedded preview. The preview is the
/// camera's own developed image, whose neutral pixels (red, green and blue about equal) are gray under the light the camera
/// balanced for. The mosaic's samples under those pixels, less black, say how the sensor answers to gray: the means of red and
/// blue over the mean of green are AsShotNeutral. Without enough neutral pixels, or with an answer no sensor gives, the balance
/// falls back to daylight (D65) and the load warns.
/// </summary>
internal static class RawWhiteEstimate
{
    private const int MinimumPixels = 200;

    /// <summary>Fixes the frame's white balance from <paramref name="pixels"/> and its preview, once, when it asks for one.</summary>
    public static void Apply(RawFile file, RawFrame frame, RawPixels pixels, EgamiInput input, RawWarnings warnings)
    {
        if (!frame.EstimateWhite || frame.AsShotNeutral is not null)
        {
            return;
        }

        frame.EstimateWhite = false;
        double[]? neutral = null;
        try
        {
            neutral = FromPreview(file, frame, pixels, input);
        }
        catch (Exception e) when (e is EgamiException or InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            // A preview that cannot be read is no reason to fail the develop.
        }

        if (neutral is not null)
        {
            frame.AsShotNeutral = neutral;
            return;
        }

        frame.AsShotWhite = (0.3127, 0.3290);
        warnings.Add("WhiteBalanceDaylight", "The file records no white balance and its preview gave none; daylight (D65) is used.");
    }

    // Whether no pixel has more than one level between its channels while their lightness varies, as in a picture made black and
    // white. A preview of one gray all over is a gray subject.
    private static bool IsMonochrome(Raster<Rgb8> preview)
    {
        int darkest = 255, lightest = 0;
        for (int y = 0; y < preview.Height; y++)
        {
            foreach (Rgb8 c in preview.Row(y))
            {
                if (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 1)
                {
                    return false;
                }

                darkest = Math.Min(darkest, c.G);
                lightest = Math.Max(lightest, c.G);
            }
        }

        return lightest - darkest > 16;
    }

    private static double[]? FromPreview(RawFile file, RawFrame frame, RawPixels pixels, EgamiInput input)
    {
        if (frame.Cfa is not { Rows: 2, Columns: 2 } cfa || pixels.Samples != 1 || pixels.IsFloat)
        {
            return null;
        }

        (double X, double Y, double Width, double Height) crop = frame.Crop;
        double aspect = crop.Width / crop.Height;
        RawPreviewSource? source = null;
        foreach (RawPreviewSource p in file.Previews)
        {
            // The largest preview that shows the cropped picture whole.
            if (p.Width >= 64 && p.Height >= 64 && Math.Abs(((double)p.Width / p.Height / aspect) - 1) < 0.03 && (source is null || p.Width > source.Width))
            {
                source = p;
            }
        }

        if (source is null)
        {
            return null;
        }

        using Raster<Rgb8> preview = RawReader.PreviewRgb8(file, source, input);
        int width = preview.Width, height = preview.Height;
        double scaleX = crop.Width / width, scaleY = crop.Height / height;
        int originX = frame.Active.X + (int)crop.X, originY = frame.Active.Y + (int)crop.Y;
        double[] black = frame.Black.Length == frame.BlackRows * frame.BlackColumns && frame.Black.Length > 0 ? frame.Black : [0];
        int blackRows = Math.Max(1, frame.BlackRows), blackColumns = Math.Max(1, frame.BlackColumns);
        double white = frame.White is { Length: > 0 } w ? w[0] : 65535;
        Span<double> sum = stackalloc double[3];
        Span<long> count = stackalloc long[3];
        long neutralPixels = 0;
        Span<double> block = stackalloc double[3];
        Span<long> blockCount = stackalloc long[3];
        if (IsMonochrome(preview))
        {
            // A black and white preview is neutral everywhere, whatever the light: its pixels say nothing of the balance.
            return null;
        }

        for (int py = 0; py < height; py++)
        {
            ReadOnlySpan<Rgb8> row = preview.Row(py);
            int y0 = originY + (int)(py * scaleY), y1 = Math.Min(pixels.Height, originY + (int)((py + 1) * scaleY));
            for (int px = 0; px < width; px++)
            {
                Rgb8 c = row[px];
                int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
                if (max < 60 || max > 235 || max - min > 10 + (max >> 5))
                {
                    continue;
                }

                int x0 = originX + (int)(px * scaleX), x1 = Math.Min(pixels.Width, originX + (int)((px + 1) * scaleX));
                bool clipped = false;
                block.Clear();
                blockCount.Clear();
                for (int y = y0; y < y1 && !clipped; y++)
                {
                    ReadOnlySpan<ushort> samples = pixels.U16Row(y);
                    for (int x = x0; x < x1; x++)
                    {
                        double value = samples[x];
                        if (value >= white * 0.97)
                        {
                            clipped = true;
                            break;
                        }

                        int channel = cfa.Colors[((y & 1) * 2) + (x & 1)];
                        // The black pattern repeats from the active area's corner, as the develop takes it.
                        int blackRow = (((y - frame.Active.Y) % blackRows) + blackRows) % blackRows;
                        int blackColumn = (((x - frame.Active.X) % blackColumns) + blackColumns) % blackColumns;
                        block[channel] += Math.Max(0, value - black[(blackRow * blackColumns) + blackColumn]);
                        blockCount[channel]++;
                    }
                }

                if (clipped || blockCount[0] == 0 || blockCount[1] == 0 || blockCount[2] == 0)
                {
                    continue;
                }

                for (int k = 0; k < 3; k++)
                {
                    sum[k] += block[k];
                    count[k] += blockCount[k];
                }

                neutralPixels++;
            }
        }

        if (neutralPixels < MinimumPixels || sum[0] <= 0 || sum[1] <= 0 || sum[2] <= 0)
        {
            return null;
        }

        double r = sum[0] / count[0], g = sum[1] / count[1], b = sum[2] / count[2];
        double[] neutral = [r / g, 1, b / g];
        return neutral[0] is > 0.12 and < 1.6 && neutral[2] is > 0.12 and < 1.6 ? neutral : null;
    }
}
