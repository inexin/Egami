namespace Egami.Video.Containers;

/// <summary>
/// Picks the variant stream an <see cref="HlsFormat"/> reader reads from a multivariant playlist. The default,
/// <see cref="HighestBandwidth"/>, takes the best quality.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-variant"/>
/// </example>
public sealed class HlsVariantSelector
{
    private readonly Func<IReadOnlyList<HlsVariant>, int> _select;
    private readonly string _description;

    private HlsVariantSelector(Func<IReadOnlyList<HlsVariant>, int> select, string description)
    {
        _select = select;
        _description = description;
    }

    /// <summary>
    /// Gets the selector that takes the variant with the highest BANDWIDTH; of equal ones, the one with the most pixels, then
    /// the first.
    /// </summary>
    public static HlsVariantSelector HighestBandwidth { get; } = new(v => Best(v, _ => true), "highest bandwidth");

    /// <summary>Returns a selector that takes the variant at <paramref name="index"/>, counted from 0 in playlist order.</summary>
    /// <param name="index">The index. Opening a playlist with fewer variants throws <see cref="ArgumentOutOfRangeException"/>.</param>
    /// <returns>The selector.</returns>
    public static HlsVariantSelector Index(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return new(v => index < v.Count ? index : throw new ArgumentOutOfRangeException(nameof(index), index, $"The playlist has {v.Count} variant streams."), $"variant {index}");
    }

    /// <summary>
    /// Returns a selector that takes the highest-bandwidth variant at most <paramref name="height"/> pixels tall (one without a
    /// RESOLUTION counts as fitting), or the lowest-bandwidth variant when none fits.
    /// </summary>
    /// <param name="height">The tallest picture wanted, such as 720.</param>
    /// <returns>The selector.</returns>
    public static HlsVariantSelector MaxHeight(int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new(v => Fitting(v, x => x.Height is not { } h || h <= height), $"at most {height} pixels tall");
    }

    /// <summary>
    /// Returns a selector that takes the highest-bandwidth variant whose BANDWIDTH is at most <paramref name="bitsPerSecond"/>,
    /// or the lowest-bandwidth variant when none fits.
    /// </summary>
    /// <param name="bitsPerSecond">The highest peak bit rate wanted.</param>
    /// <returns>The selector.</returns>
    public static HlsVariantSelector MaxBandwidth(long bitsPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bitsPerSecond);
        return new(v => Fitting(v, x => x.Bandwidth <= bitsPerSecond), $"at most {bitsPerSecond} bits per second");
    }

    /// <summary>Returns a selector that lets <paramref name="choose"/> pick from the variants.</summary>
    /// <param name="choose">Given the variants in playlist order, returns one of them.</param>
    /// <returns>The selector.</returns>
    public static HlsVariantSelector Custom(Func<IReadOnlyList<HlsVariant>, HlsVariant> choose)
    {
        ArgumentNullException.ThrowIfNull(choose);
        return new(v =>
        {
            HlsVariant chosen = choose(v);
            for (int i = 0; i < v.Count; i++)
            {
                if (ReferenceEquals(v[i], chosen))
                {
                    return i;
                }
            }

            throw new ArgumentException("The callback returned a variant that is not one of those it was given.", nameof(choose));
        }, "custom");
    }

    /// <summary>Picks a variant.</summary>
    /// <param name="variants">The variants, in playlist order; at least one.</param>
    /// <returns>The index of the chosen variant.</returns>
    public int Select(IReadOnlyList<HlsVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
        {
            throw new ArgumentException("There are no variants to choose from.", nameof(variants));
        }

        return _select(variants);
    }

    /// <inheritdoc/>
    public override string ToString() => _description;

    private static int Fitting(IReadOnlyList<HlsVariant> variants, Func<HlsVariant, bool> fits)
    {
        int best = Best(variants, fits);
        if (best >= 0)
        {
            return best;
        }

        int lowest = 0;
        for (int i = 1; i < variants.Count; i++)
        {
            if (variants[i].Bandwidth < variants[lowest].Bandwidth)
            {
                lowest = i;
            }
        }

        return lowest;
    }

    private static int Best(IReadOnlyList<HlsVariant> variants, Func<HlsVariant, bool> fits)
    {
        int best = -1;
        for (int i = 0; i < variants.Count; i++)
        {
            HlsVariant v = variants[i];
            if (!fits(v))
            {
                continue;
            }

            if (best < 0 || v.Bandwidth > variants[best].Bandwidth || (v.Bandwidth == variants[best].Bandwidth && Pixels(v) > Pixels(variants[best])))
            {
                best = i;
            }
        }

        return best;
    }

    private static long Pixels(HlsVariant v) => (long)(v.Width ?? 0) * (v.Height ?? 0);
}
