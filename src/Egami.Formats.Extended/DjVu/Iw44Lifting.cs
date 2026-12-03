namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// The inverse of IW44's interpolating wavelet (DjVu v3 specification, appendix 1, 10.5), one scale at a time: on the samples
/// every <c>step</c>th row and column, first an update of the even samples from the odd, then a prediction of the odd from the
/// even. Two corrections to the appendix make files decode as ddjvu renders them: the four-tap prediction divides by 16, not
/// 32, and in the rows (not the columns) a missing right-hand tap 5 or 7 of the update takes the row's last odd sample.
/// </summary>
internal static class Iw44Lifting
{
    /// <summary>Lifts the columns of the samples <paramref name="step"/> apart, a row of them at a time.</summary>
    public static void Columns(int[] plane, int width, int height, int step)
    {
        int count = (height + step - 1) / step;
        if (count < 2)
        {
            return;
        }

        int stride = width * step;

        // Update: c[k] -= (9 (c[k-1] + c[k+1]) - (c[k-3] + c[k+3]) + 16) >> 5, taps outside the column 0.
        for (int k = 0; k < count; k += 2)
        {
            Span<int> row = plane.AsSpan(k * stride, width);
            ReadOnlySpan<int> m1 = k >= 1 ? plane.AsSpan((k - 1) * stride, width) : default;
            ReadOnlySpan<int> p1 = k + 1 < count ? plane.AsSpan((k + 1) * stride, width) : default;
            ReadOnlySpan<int> m3 = k >= 3 ? plane.AsSpan((k - 3) * stride, width) : default;
            ReadOnlySpan<int> p3 = k + 3 < count ? plane.AsSpan((k + 3) * stride, width) : default;
            if (!m1.IsEmpty && !p1.IsEmpty && !m3.IsEmpty && !p3.IsEmpty)
            {
                for (int x = 0; x < width; x += step)
                {
                    row[x] -= ((9 * (m1[x] + p1[x])) - (m3[x] + p3[x]) + 16) >> 5;
                }
            }
            else
            {
                for (int x = 0; x < width; x += step)
                {
                    int a = m1.IsEmpty ? 0 : m1[x];
                    int b = p1.IsEmpty ? 0 : p1[x];
                    int c = m3.IsEmpty ? 0 : m3[x];
                    int d = p3.IsEmpty ? 0 : p3[x];
                    row[x] -= ((9 * (a + b)) - (c + d) + 16) >> 5;
                }
            }
        }

        // Prediction: four taps where all four exist, two where the next exists, else the sample before.
        for (int k = 1; k < count; k += 2)
        {
            Span<int> row = plane.AsSpan(k * stride, width);
            ReadOnlySpan<int> m1 = plane.AsSpan((k - 1) * stride, width);
            if (k >= 3 && k + 3 < count)
            {
                ReadOnlySpan<int> p1 = plane.AsSpan((k + 1) * stride, width);
                ReadOnlySpan<int> m3 = plane.AsSpan((k - 3) * stride, width);
                ReadOnlySpan<int> p3 = plane.AsSpan((k + 3) * stride, width);
                for (int x = 0; x < width; x += step)
                {
                    row[x] += ((9 * (m1[x] + p1[x])) - (m3[x] + p3[x]) + 8) >> 4;
                }
            }
            else if (k + 1 < count)
            {
                ReadOnlySpan<int> p1 = plane.AsSpan((k + 1) * stride, width);
                for (int x = 0; x < width; x += step)
                {
                    row[x] += (m1[x] + p1[x] + 1) >> 1;
                }
            }
            else
            {
                for (int x = 0; x < width; x += step)
                {
                    row[x] += m1[x];
                }
            }
        }
    }

    /// <summary>Lifts every <paramref name="step"/>th row along its samples <paramref name="step"/> apart.</summary>
    public static void Rows(int[] plane, int width, int height, int step)
    {
        int count = (width + step - 1) / step;
        if (count < 2)
        {
            return;
        }

        int[]? gathered = step == 1 ? null : new int[count];
        for (int y = 0; y < height; y += step)
        {
            Span<int> row = plane.AsSpan(y * width, width);
            if (gathered is null)
            {
                Lift(row);
                continue;
            }

            for (int k = 0; k < count; k++)
            {
                gathered[k] = row[k * step];
            }

            Lift(gathered);
            for (int k = 0; k < count; k++)
            {
                row[k * step] = gathered[k];
            }
        }
    }

    /// <summary>Lifts one row of samples.</summary>
    private static void Lift(Span<int> c)
    {
        int n = c.Length;
        int last = n - 1;
        int lastOdd = (last & 1) != 0 ? last : last - 1;

        // Update. Interior samples have all four taps; the first two and the last few go by Tap.
        int k = 0;
        for (; k < n && k < 3; k += 2)
        {
            c[k] -= ((9 * (Tap(c, k - 1, lastOdd) + Tap(c, k + 1, lastOdd))) - (Tap(c, k - 3, lastOdd) + Tap(c, k + 3, lastOdd)) + 16) >> 5;
        }

        for (; k + 3 < n; k += 2)
        {
            c[k] -= ((9 * (c[k - 1] + c[k + 1])) - (c[k - 3] + c[k + 3]) + 16) >> 5;
        }

        for (; k < n; k += 2)
        {
            c[k] -= ((9 * (Tap(c, k - 1, lastOdd) + Tap(c, k + 1, lastOdd))) - (Tap(c, k - 3, lastOdd) + Tap(c, k + 3, lastOdd)) + 16) >> 5;
        }

        // Prediction.
        k = 1;
        if (n > 1)
        {
            c[1] += k + 1 < n ? (c[0] + c[2] + 1) >> 1 : c[0];
        }

        for (k = 3; k + 3 < n; k += 2)
        {
            c[k] += ((9 * (c[k - 1] + c[k + 1])) - (c[k - 3] + c[k + 3]) + 8) >> 4;
        }

        for (; k < n; k += 2)
        {
            c[k] += k + 1 < n ? (c[k - 1] + c[k + 1] + 1) >> 1 : c[k - 1];
        }
    }

    /// <summary>
    /// A row's update tap: 0 outside the row, except that a missing tap 5 or 7 takes the last odd sample when there are at least
    /// two odd samples (found against ddjvu; columns have no such rule).
    /// </summary>
    private static int Tap(Span<int> c, int index, int lastOdd)
    {
        if (index < 0)
        {
            return 0;
        }

        if (index < c.Length)
        {
            return c[index];
        }

        return index is 5 or 7 && lastOdd >= 3 ? c[lastOdd] : 0;
    }
}
