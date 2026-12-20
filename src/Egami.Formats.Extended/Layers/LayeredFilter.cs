using Egami.Formats.Extended.Layers.Filters;

namespace Egami.Formats.Extended.Layers;

/// <summary>
/// A filter an app keeps on a layer to apply when it draws it, such as GIMP 3's non-destructive filters or Krita's filter layers and masks. Egami reads and keeps
/// them, and flattening applies these: Gaussian blur, levels, curves,
/// hue-saturation, brightness-contrast, invert, desaturate and drop shadow (Krita has no brightness-contrast or drop shadow
/// filter). It warns about any other, and leaves it out.
/// </summary>
/// <param name="Operation">The app's name of the filter, such as <c>gegl:gaussian-blur</c>.</param>
/// <param name="Name">The name the filter is shown under.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="xcf"/>
/// </example>
public sealed record LayeredFilter(string Operation, string Name)
{
    /// <summary>Gets the version of the operation the settings are for, or an empty string.</summary>
    public string OperationVersion { get; init; } = "";

    /// <summary>Gets whether the filter is turned on.</summary>
    public bool IsVisible { get; init; } = true;

    /// <summary>Gets how much of the filtered picture shows, 0 to 1.</summary>
    public float Opacity { get; init; } = 1;

    /// <summary>
    /// Gets the filter's settings by the app's names. A value is an <see cref="int"/>, <see cref="uint"/>, <see cref="bool"/>,
    /// <see cref="float"/> or <see cref="string"/>, or the file's bytes (a <c>byte[]</c>) for a color or another object.
    /// </summary>
    public IReadOnlyDictionary<string, object> Settings { get; init; } = new Dictionary<string, object>();

    /// <summary>Gets where the filter applies (the app's selection when it was added), or <see langword="null"/> for everywhere.</summary>
    internal FilterRegion? Region { get; init; }

    /// <summary>Gets whether the filter blends its result over the pixels by a mode, which Egami does not apply.</summary>
    internal bool IsBlended { get; init; }

    /// <summary>Gets where an XCF file has the filter's selection, or 0.</summary>
    internal long RegionAt { get; init; }
}
