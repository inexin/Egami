using Egami.Formats;

namespace Egami.VectorFormats;

/// <summary>
/// How <see cref="VectorFormat"/> draws a page for <c>Raster.Load</c> and sizes it for <c>Raster.Probe</c>. The page drawn is the
/// first of <see cref="ReaderOptions.Frames"/>: page 1 by default.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="format"/>
/// </example>
public sealed record VectorDecodeOptions : ReaderOptions
{
    /// <summary>Gets the resolution the page's size is drawn at; 96 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive and finite.</exception>
    public float Dpi
    {
        get;
        init => field = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Dpi must be positive and finite.");
    } = 96;

    /// <summary>Gets the password of an encrypted drawing, or <see langword="null"/>.</summary>
    public string? Password { get; init; }
}
