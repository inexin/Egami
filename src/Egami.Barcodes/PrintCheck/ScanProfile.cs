namespace Egami.Barcodes.PrintCheck;

/// <summary>A reflectance profile along one scan line, cut into bars and spaces at one threshold.</summary>
internal sealed class ScanProfile
{
    /// <summary>Gets or sets the reflectance samples, in percent, evenly spaced.</summary>
    public required float[] Samples;

    public int Count;

    /// <summary>Whose rules say what the lightest, darkest and threshold are.</summary>
    public BarcodePrintEdition Edition;

    private float[] _sorted = [];

    /// <summary>The lightest and darkest reflectance, in percent.</summary>
    public float Lightest, Darkest;

    /// <summary>Where the reflectance crosses the threshold, in samples; a falling edge first, so dark runs start at even places.</summary>
    public readonly List<float> Edges = [];

    public float Threshold { get; private set; }

    /// <summary>
    /// Cuts the samples from <paramref name="from"/> up to <paramref name="to"/> at their threshold, interpolating each
    /// crossing. Dark runs that touch either end are left out. In the 2016 edition the lightest and darkest are the two extreme
    /// samples and the threshold lies halfway between them; in 2025 see <see cref="Separate"/>.
    /// </summary>
    public void Cut(int from, int to)
    {
        from = Math.Clamp(from, 0, Count);
        to = Math.Clamp(to, from, Count);
        Edges.Clear();
        ReadOnlySpan<float> samples = Samples.AsSpan(from, to - from);
        if (samples.IsEmpty)
        {
            Lightest = Darkest = Threshold = 0;
            return;
        }

        if (Edition == BarcodePrintEdition.Edition2025)
        {
            Separate(samples);
        }
        else
        {
            float lightest = samples[0], darkest = samples[0];
            foreach (float s in samples)
            {
                lightest = MathF.Max(lightest, s);
                darkest = MathF.Min(darkest, s);
            }

            (Lightest, Darkest) = (lightest, darkest);
            Threshold = darkest + ((lightest - darkest) / 2);
        }

        if (Lightest - Darkest < 1)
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

    /// <summary>
    /// The 2025 rules: the lightest and darkest are the averages of the highest and lowest 3% of the samples, and the threshold
    /// is the one that leaves the least variance within the light and the dark samples, each weighted by their number.
    /// </summary>
    private void Separate(ReadOnlySpan<float> samples)
    {
        if (_sorted.Length < samples.Length)
        {
            _sorted = new float[Samples.Length];
        }

        Span<float> sorted = _sorted.AsSpan(0, samples.Length);
        samples.CopyTo(sorted);
        sorted.Sort();

        int extreme = Math.Max(1, (int)Math.Round(sorted.Length * PrintLimits.ExtremeShare));
        double total = 0, low = 0, high = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            total += sorted[i];
            low += i < extreme ? sorted[i] : 0;
            high += i >= sorted.Length - extreme ? sorted[i] : 0;
        }

        (Darkest, Lightest) = ((float)(low / extreme), (float)(high / extreme));

        // Least variance within the two groups is most variance between their means.
        double below = 0, best = -1;
        Threshold = sorted[0];
        for (int i = 1; i < sorted.Length; i++)
        {
            below += sorted[i - 1];
            if (sorted[i] == sorted[i - 1])
            {
                continue;
            }

            double difference = ((total - below) / (sorted.Length - i)) - (below / i);
            double between = (double)i * (sorted.Length - i) * difference * difference;
            if (between > best)
            {
                best = between;
                Threshold = (sorted[i - 1] + sorted[i]) / 2;
            }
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
