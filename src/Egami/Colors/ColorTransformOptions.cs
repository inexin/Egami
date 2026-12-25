namespace Egami.Colors;

/// <summary>
/// How a color conversion maps colors: the rendering intent, black point compensation, and for HDR sources, tone mapping, the
/// source peak and reference white.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="transform"/>
/// </example>
public sealed record ColorTransformOptions
{
    private readonly double? _sourcePeakNits;
    private readonly double? _referenceWhiteNits;
    private readonly double? _targetHeadroom;

    /// <summary>Gets the defaults: perceptual, without black point compensation, as Little CMS and Pillow default to; BT.2390 for HDR.</summary>
    public static ColorTransformOptions Default { get; } = new();

    /// <summary>Gets the rendering intent. Defaults to <see cref="RenderingIntent.Perceptual"/>.</summary>
    public RenderingIntent Intent { get; init; } = RenderingIntent.Perceptual;

    /// <summary>
    /// Gets a value indicating whether to map the source's black to the target's (Adobe's black point compensation), which keeps
    /// shadow detail when converting between devices with different blacks. Defaults to <see langword="false"/>. Perceptual and
    /// saturation conversions into a version 4 ICC profile always compensate, as ICC requires.
    /// </summary>
    public bool BlackPointCompensation { get; init; }

    /// <summary>
    /// Gets how a conversion from an HDR encoding (PQ or HLG) to an SDR one brings highlights into range, then clips what is still
    /// out of the target's gamut toward each pixel's luminance, which keeps hue. Defaults to <see cref="ToneMapping.Bt2390"/>;
    /// <see cref="ToneMapping.Clip"/> turns it off. HDR to HDR and SDR conversions never tone map, except as
    /// <see cref="TargetHeadroom"/> and <see cref="FollowHeadroomCurve"/> say.
    /// </summary>
    public ToneMapping ToneMapping { get; init; } = ToneMapping.Bt2390;

    /// <summary>
    /// Gets the brightest light in the source, in cd/m², or <see langword="null"/> to take it from the raster's
    /// <see cref="Metadata.RasterMetadata.Hdr"/> (MaxCLL, then the mastering display's peak), else 1,000 cd/m².
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is not a positive finite number.</exception>
    public double? SourcePeakNits
    {
        get => _sourcePeakNits;
        init => _sourcePeakNits = value is null || (double.IsFinite(value.Value) && value > 0) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The peak must be a positive finite number.");
    }

    /// <summary>
    /// Gets the headroom to convert for, in stops above reference white (the log2 of the brightest value over white: 0 is SDR,
    /// 3 is eight times white), or <see langword="null"/>: 0 for an SDR target, and an HDR target as the picture is stored. A
    /// picture with a curve gets what the curve says for that headroom; an HDR one without is tone mapped to it with
    /// <see cref="ToneMapping"/>. Highlights above it are clipped.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is negative, above 16 or not a number.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="follow-headroom-curve"/>
    /// </example>
    public double? TargetHeadroom
    {
        get => _targetHeadroom;
        init => _targetHeadroom = value is null or (>= 0 and <= 16) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A headroom is from 0 to 16.");
    }

    /// <summary>
    /// Gets a value indicating whether a picture's own headroom-adaptive curve (SMPTE ST 2094-50,
    /// <see cref="HdrMetadata.AdaptiveToneMap"/>) says how it is brought to <see cref="TargetHeadroom"/>, in place of
    /// <see cref="ToneMapping"/>. Defaults to <see langword="true"/>. <see cref="ToneMapping.Clip"/> turns it off too.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="follow-headroom-curve"/>
    /// </example>
    public bool FollowHeadroomCurve { get; init; } = true;

    /// <summary>
    /// Gets the luminance an HDR encoding's reference white has, in cd/m², which becomes 1.0 in linear light and SDR white.
    /// Defaults to 203, as ITU-R BT.2408 recommends. When not set, a picture with a curve that is followed
    /// (<see cref="HdrMetadata.AdaptiveToneMap"/>) takes the curve's reference white. A curve is always applied around its own
    /// reference white. PNG's <see cref="HdrMetadata.ReferenceWhiteLevel"/> is not applied: set it here to use it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is not a positive finite number.</exception>
    public double ReferenceWhiteNits
    {
        get => _referenceWhiteNits ?? 203;
        init => _referenceWhiteNits = double.IsFinite(value) && value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The reference white must be a positive finite number.");
    }

    /// <summary>
    /// Returns these options with the reference white of a picture with <paramref name="hdr"/>: the one set here, else that of
    /// its curve where it is followed, else 203.
    /// </summary>
    internal ColorTransformOptions For(HdrMetadata? hdr)
    {
        // Clip keeps the curve's white as 1.0 too: the curve stays with linear light, for a later ToneMap to apply.
        double white = _referenceWhiteNits ?? (FollowHeadroomCurve && hdr?.AdaptiveToneMap is { Curve: not null } toneMap ? toneMap.ReferenceWhite : 203);
        return white == ReferenceWhiteNits ? this : this with { ReferenceWhiteNits = white };
    }

    /// <summary>The source peak to use: the option, else the metadata's where it is a finite number, else 1,000 cd/m².</summary>
    internal double PeakFor(HdrMetadata? hdr) => SourcePeakNits
        ?? (hdr?.MaxContentLightLevel is > 0 and < double.PositiveInfinity and double cll ? cll
            : hdr?.MasteringMaxLuminance is > 0 and < double.PositiveInfinity and double max ? max : 1000);
}
