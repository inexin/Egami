using System.Runtime.InteropServices;

using Egami.Pixels;

namespace Egami.Quantization;

/// <summary>
/// Variance-based splitting of a picture's distinct colors on their full 8-bit values, for pictures whose colors fill fewer
/// histogram cells than the palette has entries: the box of largest squared error is cut at its mean along the channel that
/// spreads most. No more than <see cref="MostColors"/> colors are held: past that the channels' lowest bits are merged.
/// </summary>
internal static class ColorSplit
{
    /// <summary>The most distinct colors held at once.</summary>
    private const int MostColors = 1 << 20;

    /// <summary>
    /// Returns up to <paramref name="count"/> colors, the weighted means of the boxes. With <paramref name="binaryAlpha"/>, pixels
    /// below <paramref name="alphaThreshold"/> are left out and the rest count as opaque.
    /// </summary>
    internal static Rgba8[] Build(int rowCount, Func<int, ReadOnlyMemory<Rgba8>> rows, bool binaryAlpha, byte alphaThreshold, int count)
    {
        (uint Color, long Weight)[] colors = Count(rowCount, rows, binaryAlpha, alphaThreshold);
        List<Box> boxes = [Box.Measure(colors, 0, colors.Length)];
        while (boxes.Count < count)
        {
            int worst = 0;
            for (int i = 1; i < boxes.Count; i++)
            {
                if (boxes[i].Error > boxes[worst].Error)
                {
                    worst = i;
                }
            }

            Box box = boxes[worst];
            if (!(box.Error > 0))
            {
                break;
            }

            int left = box.Start, right = box.End - 1;
            while (left <= right)
            {
                if ((byte)(colors[left].Color >> box.Shift) <= box.Cut)
                {
                    left++;
                }
                else
                {
                    (colors[left], colors[right]) = (colors[right], colors[left]);
                    right--;
                }
            }

            boxes[worst] = Box.Measure(colors, box.Start, left);
            boxes.Add(Box.Measure(colors, left, box.End));
        }

        return [.. boxes.Select(b => b.Mean)];
    }

    /// <summary>The distinct colors of the pixels taking part, each with the number of pixels that have it.</summary>
    internal static (uint Color, long Weight)[] Count(int rowCount, Func<int, ReadOnlyMemory<Rgba8>> rows, bool binaryAlpha, byte alphaThreshold)
    {
        Dictionary<uint, long> counts = [];
        int merged = 0;
        for (int y = 0; y < rowCount; y++)
        {
            foreach (Rgba8 p in rows(y).Span)
            {
                if (binaryAlpha && p.A < alphaThreshold)
                {
                    continue;
                }

                uint key = p.R | ((uint)p.G << 8) | ((uint)p.B << 16) | ((uint)(binaryAlpha ? (byte)255 : p.A) << 24);
                CollectionsMarshal.GetValueRefOrAddDefault(counts, Merge(key, merged), out bool exists)++;
                if (!exists && counts.Count > MostColors)
                {
                    merged++;
                    Dictionary<uint, long> coarser = [];
                    foreach ((uint color, long weight) in counts)
                    {
                        CollectionsMarshal.GetValueRefOrAddDefault(coarser, Merge(color, merged), out _) += weight;
                    }

                    counts = coarser;
                }
            }
        }

        return [.. counts.Select(c => (c.Key, c.Value))];
    }

    /// <summary>
    /// Replaces each channel's lowest <paramref name="bits"/> bits with its highest ones, so that colors differing only there
    /// count as one and 0 and 255 stay as they are.
    /// </summary>
    private static uint Merge(uint color, int bits)
    {
        if (bits == 0)
        {
            return color;
        }

        uint high = (0xFFu << bits) & 0xFF, low = (1u << bits) - 1;
        return (color & (high * 0x01010101u)) | ((color >> (8 - bits)) & (low * 0x01010101u));
    }

    /// <summary>A run of the colors: its mean, its squared error, and where its widest channel divides it.</summary>
    private readonly record struct Box(int Start, int End, Rgba8 Mean, double Error, int Shift, byte Cut)
    {
        internal static Box Measure((uint Color, long Weight)[] colors, int start, int end)
        {
            Span<double> sums = stackalloc double[4];
            Span<double> squares = stackalloc double[4];
            sums.Clear();
            squares.Clear();
            double weight = 0;
            for (int i = start; i < end; i++)
            {
                (uint color, long n) = colors[i];
                weight += n;
                for (int c = 0; c < 4; c++)
                {
                    double v = (byte)(color >> (8 * c));
                    sums[c] += v * n;
                    squares[c] += v * v * n;
                }
            }

            double error = 0, widest = 0;
            int channel = 0;
            Span<byte> mean = stackalloc byte[4];
            for (int c = 0; c < 4; c++)
            {
                mean[c] = (byte)Math.Round(sums[c] / weight);
                double spread = squares[c] - (sums[c] * sums[c] / weight);
                error += spread;
                if (spread > widest)
                {
                    widest = spread;
                    channel = c;
                }
            }

            // A single color has no error, whatever rounding says.
            return new Box(start, end, new Rgba8(mean[0], mean[1], mean[2], mean[3]), end - start > 1 ? error : 0, 8 * channel, (byte)(sums[channel] / weight));
        }
    }
}
