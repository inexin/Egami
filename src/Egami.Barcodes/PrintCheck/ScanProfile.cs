namespace Egami.Barcodes.PrintCheck;

/// <summary>A reflectance profile along one scan line, cut into bars and spaces at one threshold.</summary>
internal sealed class ScanProfile
{
    /// <summary>Gets or sets the reflectance samples, in percent, evenly spaced.</summary>
    public required float[] Samples;

    public int Count;

    /// <summary>The lightest and darkest reflectance, in percent.</summary>
    public float Lightest, Darkest;

    /// <summary>Where the reflectance crosses the threshold, in samples; a falling edge first, so dark runs start at even places.</summary>
    public readonly List<float> Edges = [];

    public float Threshold => Darkest + ((Lightest - Darkest) / 2);

    /// <summary>
    /// Cuts the samples from <paramref name="from"/> up to <paramref name="to"/> at the threshold halfway between their lightest
    /// and darkest, interpolating each crossing. Dark runs that touch either end are left out.
    /// </summary>
    public void Cut(int from, int to)
    {
        from = Math.Clamp(from, 0, Count);
        to = Math.Clamp(to, from, Count);
        Edges.Clear();
        ReadOnlySpan<float> samples = Samples.AsSpan(from, to - from);
        if (samples.IsEmpty)
        {
            Lightest = Darkest = 0;
            return;
        }

        float lightest = samples[0], darkest = samples[0];
        foreach (float s in samples)
        {
            lightest = MathF.Max(lightest, s);
            darkest = MathF.Min(darkest, s);
        }

        (Lightest, Darkest) = (lightest, darkest);
        if (lightest - darkest < 1)
        {
            return;
        }

        float threshold = Threshold;
        bool dark = samples[0] < threshold, skip = dark;
        for (int i = 1; i < samples.Length; i++)
        {
            bool now = samples[i] < threshold;
            if (now == dark)
            {
                continue;
            }

            dark = now;
            if (skip)
            {
                skip = false;
                continue;
            }

            Edges.Add(from + i - 1 + ((threshold - samples[i - 1]) / (samples[i] - samples[i - 1])));
        }

        if (Edges.Count % 2 == 1)
        {
            Edges.RemoveAt(Edges.Count - 1);
        }
    }

    /// <summary>The darkest sample of a run.</summary>
    public float Lowest(float from, float to)
    {
        float lowest = float.MaxValue;
        for (int i = Math.Max(0, (int)MathF.Ceiling(from)); i < Count && i <= to; i++)
        {
            lowest = MathF.Min(lowest, Samples[i]);
        }

        return lowest == float.MaxValue ? Samples[Math.Clamp((int)from, 0, Count - 1)] : lowest;
    }

    /// <summary>The lightest sample of a run.</summary>
    public float Highest(float from, float to)
    {
        float highest = float.MinValue;
        for (int i = Math.Max(0, (int)MathF.Ceiling(from)); i < Count && i <= to; i++)
        {
            highest = MathF.Max(highest, Samples[i]);
        }

        return highest == float.MinValue ? Samples[Math.Clamp((int)from, 0, Count - 1)] : highest;
    }

    /// <summary>
    /// The non-uniformity of one element or quiet zone: its highest peak minus its lowest valley, a peak being a point with
    /// lower reflectance on either side and a valley one with higher; 0 when it has no peak or no valley.
    /// </summary>
    public float NonUniformity(float from, float to)
    {
        int first = Math.Max(0, (int)MathF.Ceiling(from)), last = Math.Min(Count - 1, (int)MathF.Floor(to));
        float peak = float.MinValue, valley = float.MaxValue;
        int direction = 0;
        for (int i = first + 1; i <= last; i++)
        {
            float step = Samples[i] - Samples[i - 1];

            // Steps of less than a thousandth of a percent are rounding, not a turn.
            int now = step > 0.001f ? 1 : step < -0.001f ? -1 : 0;
            if (now == 0)
            {
                continue;
            }

            if (direction > 0 && now < 0)
            {
                peak = MathF.Max(peak, Samples[i - 1]);
            }
            else if (direction < 0 && now > 0)
            {
                valley = MathF.Min(valley, Samples[i - 1]);
            }

            direction = now;
        }

        return peak == float.MinValue || valley == float.MaxValue ? 0 : MathF.Max(0, peak - valley);
    }
}
