using Egami.Formats.Layers;
using Egami.Operations;

namespace Egami.Formats.Extended.Layers;

/// <summary>What a layer of a <see cref="LayeredDocument"/> is.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public enum LayeredLayerKind
{
    /// <summary>A layer of pixels.</summary>
    Layer,

    /// <summary>A group; the layers inside it name it in <see cref="LayeredLayer.ParentIndex"/>.</summary>
    Group,

    /// <summary>A filter or adjustment that changes the layers under it.</summary>
    Filter,

    /// <summary>A solid color, gradient or pattern fill.</summary>
    Fill,

    /// <summary>A vector layer: shapes or SVG.</summary>
    Vector,

    /// <summary>A text layer.</summary>
    Text,
}

/// <summary>A layer's settings: what flattening uses besides its pixels and mask.</summary>
/// <param name="Name">The layer's name.</param>
/// <param name="Opacity">The opacity, 0 (transparent) to 1.</param>
/// <param name="BlendMode">
/// The blend mode in Egami's terms, or <see langword="null"/> when Egami has none like it; it then draws as Normal, except in
/// a format whose own modes Egami draws (XCF, Krita, Paint.NET) while <paramref name="BlendMode"/> and <paramref name="BlendModeName"/> are
/// left as read.
/// </param>
/// <param name="BlendModeName">The blend mode as the file's app names it, such as <c>svg:multiply</c> or <c>mul </c>.</param>
/// <param name="IsVisible">Whether the layer is shown.</param>
/// <param name="Kind">What the layer is.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public sealed record LayeredLayerInfo(string Name, float Opacity, BlendMode? BlendMode, string BlendModeName, bool IsVisible, LayeredLayerKind Kind)
{
    /// <summary>
    /// Gets whether the layer is clipped to the layer below it: it draws only where that one does. For Krita's inherit alpha it
    /// is clipped to all the layers under it in its group.
    /// </summary>
    public bool IsClipped { get; init; }

    /// <summary>Gets whether a group passes through: its layers draw straight onto what is under the group.</summary>
    public bool IsPassThrough { get; init; }
}

/// <summary>A layer's mask: its value hides (0) to shows (the maximum) each pixel of the layer.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public sealed class LayeredMask
{
    internal LayeredMask(Raster pixels, Rect bounds, int defaultValue, bool isDisabled)
    {
        (Pixels, Bounds, DefaultValue, IsDisabled) = (pixels, bounds, defaultValue, isDisabled);
    }

    /// <summary>Gets the mask's gray values.</summary>
    public Raster Pixels { get; }

    /// <summary>Gets where the mask lies on the canvas.</summary>
    public Rect Bounds { get; }

    /// <summary>Gets the mask's value outside <see cref="Bounds"/>, 0 to 255.</summary>
    public int DefaultValue { get; }

    /// <summary>Gets whether the mask is turned off, so it hides nothing.</summary>
    public bool IsDisabled { get; }
}

/// <summary>One layer or group of a <see cref="LayeredDocument"/>. The document owns its pixels and mask.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public sealed class LayeredLayer
{
    private LayeredLayerInfo _info;

    internal LayeredLayer(LayeredLayerInfo info, int index, Raster? pixels, int x, int y, LayeredMask? mask)
    {
        (_info, Original) = (info, info);
        (Index, Pixels, X, Y, Mask) = (index, pixels, x, y, mask);
    }

    /// <summary>
    /// Gets or sets the layer's settings. Set a changed copy (with <c>with</c>) to flatten the document differently, for example
    /// with a layer hidden.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public LayeredLayerInfo Info
    {
        get => _info;
        set => _info = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets the layer's position in <see cref="LayeredDocument.Layers"/>.</summary>
    public int Index { get; }

    /// <summary>Gets the position in <see cref="LayeredDocument.Layers"/> of the group the layer is in, or −1 at the top level.</summary>
    public int ParentIndex { get; internal set; } = -1;

    /// <summary>
    /// Gets the layer's pixels at its own size, with straight alpha, or <see langword="null"/> for a group, a layer without
    /// pixels, one that could not be read (see the warnings) and a CMYK layer of a PSD.
    /// </summary>
    public Raster? Pixels { get; }

    /// <summary>Gets the left edge of the layer on the canvas; it can be negative or reach past the canvas.</summary>
    public int X { get; }

    /// <summary>Gets the top edge of the layer on the canvas.</summary>
    public int Y { get; }

    /// <summary>Gets the layer's mask, or <see langword="null"/>.</summary>
    public LayeredMask? Mask { get; }

    /// <summary>
    /// Gets the filters the file's app applies to the layer, in the order it applies them. A filter layer's own filter is first.
    /// </summary>
    public IReadOnlyList<LayeredFilter> Filters { get; internal init; } = [];

    /// <summary>Gets whether the mask is applied before the filters rather than after them.</summary>
    internal bool MaskBeforeFilters { get; init; }

    /// <summary>Gets the app's own separable blend mode, when Egami draws one for the layer.</summary>
    internal Func<float, float, float>? Formula { get; init; }

    /// <summary>Gets the settings as the file has them.</summary>
    internal LayeredLayerInfo Original { get; }

    /// <summary>Gets how the file's app composites the layer, when that is more than its blend mode.</summary>
    internal LayerCompositing? Compositing { get; init; }
}
