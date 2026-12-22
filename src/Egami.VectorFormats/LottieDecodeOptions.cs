using Egami.Formats;

namespace Egami.VectorFormats;

/// <summary>Options for reading Lottie through <see cref="VectorFormat.Lottie"/> with <c>Raster.Load</c> and <c>Raster.Probe</c>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-format"/>
/// </example>
public sealed record LottieDecodeOptions : ReaderOptions
{
    /// <summary>Gets how many raster pixels each of the animation's pixels becomes. Defaults to 1.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive and finite.</exception>
    public float Scale
    {
        get;
        init => field = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The scale must be positive and finite.");
    } = 1;

    /// <summary>
    /// Gets the frame rate the animation is loaded at, or <see langword="null"/> (the default) for the file's, at most 30.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive, or is more than 1000.</exception>
    public double? AnimationFrameRate
    {
        get;
        init => field = value is null || (value > 0 && value <= 1000) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The frame rate must be more than 0 and at most 1000.");
    }

    /// <summary>
    /// Gets the moment to load as one frame, or <see langword="null"/> (the default) for the whole animation. With
    /// <see cref="AnimationFrameRate"/> it is the moment the first frame shows.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan? Time
    {
        get;
        init => field = value is null || value.Value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The time must not be negative.");
    }

    /// <summary>Gets the animation of a .lottie package, as <see cref="LottieLoadOptions.AnimationId"/> does.</summary>
    public string? AnimationId { get; init; }

    /// <summary>Gets the theme of a .lottie package, as <see cref="LottieLoadOptions.ThemeId"/> does.</summary>
    public string? ThemeId { get; init; }

    /// <summary>Gets values for the animation's slots, as <see cref="LottieLoadOptions.Slots"/> does.</summary>
    public IReadOnlyDictionary<string, LottieSlotValue>? Slots { get; init; }
}
