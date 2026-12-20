using Egami.Formats.Extended.Layers.Filters;
using Egami.Formats.Extended.Krita;
using Egami.Formats.Extended.OpenRaster;
using Egami.Formats.Layers;
using Egami.Formats.Psd;
using Egami.Metadata;

namespace Egami.Formats.Extended.Layers;

/// <summary>Options for <see cref="LayeredDocument.Flatten"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public sealed record LayeredFlattenOptions
{
    /// <summary>Gets the default options.</summary>
    public static LayeredFlattenOptions Default { get; } = new();

    /// <summary>Gets whether adjustment layers Egami knows change the layers under them (PSD). On by default.</summary>
    public bool ApplyAdjustments { get; init; } = true;

    /// <summary>Gets whether layer effects are drawn (PSD). On by default.</summary>
    public bool ApplyEffects { get; init; } = true;
}

/// <summary>A layered file's layers with their pixels, from <see cref="LayeredImage.ReadLayers(string, ReaderOptions?, EgamiContext?)"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public sealed class LayeredDocument : IDisposable
{
    private readonly LayeredLayer[] _layers;
    private readonly PsdDocument? _psd;
    private Func<Raster?>? _readMerged;
    private Raster? _merged;
    private bool _disposed;

    internal LayeredDocument(int width, int height, FormatInfo format, RasterMetadata metadata, LayeredLayer[] layers, EgamiContext context, Func<Raster?>? readMerged, PsdDocument? psd = null)
    {
        (Width, Height, Format, Metadata, _layers, Context) = (width, height, format, metadata, layers, context);
        (_readMerged, _psd) = (readMerged, psd);
    }

    /// <summary>Gets the canvas width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the canvas height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the file's format.</summary>
    public FormatInfo Format { get; }

    /// <summary>Gets the document's metadata: resolution, color profile, and the warnings reading it raised.</summary>
    public RasterMetadata Metadata { get; }

    /// <summary>
    /// Gets the layers and groups, bottom to top; a group comes after its contents, which name it in
    /// <see cref="LayeredLayer.ParentIndex"/>.
    /// </summary>
    public IReadOnlyList<LayeredLayer> Layers => _layers;

    /// <summary>Gets the context the layers were read with.</summary>
    public EgamiContext Context { get; }

    /// <summary>
    /// Gets the picture the file's app stored of the whole document (OpenRaster's <c>mergedimage.png</c>, a PSD's composite), or
    /// <see langword="null"/> when the file has none or it cannot be read. It is decoded on first use; the document owns it.
    /// </summary>
    /// <exception cref="LimitExceededException">The picture breaks a safety limit.</exception>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    public Raster? Merged
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_readMerged is Func<Raster?> read)
            {
                _merged = read();
                _readMerged = null;
            }

            return _merged;
        }
    }

    /// <summary>Gets the bits a channel the flattening gives (8, 16 or 32), or 0 for what the layers have.</summary>
    internal int OutputDepth { get; init; }

    /// <summary>Gets whether the flattening gives gray and alpha.</summary>
    internal bool IsGray { get; init; }

    /// <summary>Gets whether the layers store linear light.</summary>
    internal bool IsLinear { get; init; }

    /// <summary>Gets whether a clipped layer is clipped to all under it in its group (Krita's inherit alpha).</summary>
    internal bool ClipsToBackdrop { get; init; }

    /// <summary>Gets whether a pass-through group's opacity goes to each layer in it, as OpenRaster says and Krita draws.</summary>
    internal bool SharesGroupOpacity { get; init; }

    /// <summary>Gets how to apply one of the file's filters, giving <see langword="null"/> for one Egami does not apply.</summary>
    internal Func<LayeredFilter, LayerFilter?>? Apply { get; init; }

    /// <summary>
    /// Composites the layers, with each layer's <see cref="LayeredLayer.Info"/> as it is now. A PSD flattens as
    /// <see cref="PsdDocument.Flatten"/> does. Other formats composite on their stored values by the W3C compositing model, onto
    /// a transparent canvas, and give <see cref="Pixels.Rgba8"/>, or <see cref="Pixels.Rgba16"/> when a layer has 16 bits a
    /// channel. XCF flattens with GIMP's layer modes, spaces and composite modes, and gives the image's own depth and color
    /// model with alpha. The filters in <see cref="LayeredLayer.Filters"/> that <see cref="LayeredFilter"/>
    /// names are applied.
    /// </summary>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The flattened image at the canvas's size, with the document's metadata and the flattening's warnings. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">The document is of a PSD color mode Egami does not flatten.</exception>
    /// <exception cref="LimitExceededException">The canvases the flattening needs break <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <exception cref="ObjectDisposedException">The document has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
    /// </example>
    public Raster Flatten(LayeredFlattenOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= LayeredFlattenOptions.Default;
        if (_psd is not null)
        {
            return FlattenPsd(options);
        }

        WarningList warnings = new();
        Raster flat = LayerStack.Flatten(Width, Height, OutputDepth > 0 ? OutputDepth : Depth(), Nodes(), Context, warnings, IsGray, IsLinear);
        flat.Metadata.ReplaceWith(Metadata);
        flat.Metadata.WarningList.AddRange(warnings);
        return flat;
    }

    /// <summary>Disposes every layer's pixels and mask, and <see cref="Merged"/>.</summary>
    public void Dispose()
    {
        _disposed = true;
        _readMerged = null;
        _merged?.Dispose();
        if (_psd is not null)
        {
            _psd.Dispose();
            return;
        }

        foreach (LayeredLayer layer in _layers)
        {
            layer.Pixels?.Dispose();
            layer.Mask?.Pixels.Dispose();
            foreach (LayeredFilter filter in layer.Filters)
            {
                filter.Region?.Pixels.Dispose();
            }
        }
    }

    private Raster FlattenPsd(LayeredFlattenOptions options)
    {
        for (int i = 0; i < _layers.Length; i++)
        {
            _psd!.Layers[i].Info = Changed(_psd.Layers[i], _layers[i]);
        }

        return _psd!.Flatten(new PsdFlattenOptions { ApplyAdjustments = options.ApplyAdjustments, ApplyEffects = options.ApplyEffects });
    }

    /// <summary>Returns the PSD layer's record with what the caller changed in the layer's settings, or the file's record.</summary>
    private static PsdLayer Changed(PsdLayerImage psd, LayeredLayer layer)
    {
        PsdLayer record = psd.Record.Info;
        LayeredLayerInfo info = layer.Info;
        if (info == layer.Original)
        {
            return record;
        }

        string key = info.IsPassThrough ? "pass" : record.BlendModeKey == "pass" ? "norm" : record.BlendModeKey;
        Operations.BlendMode? mode = info.BlendMode ?? (record.BlendModeKey == "pass" && !info.IsPassThrough ? Operations.BlendMode.SourceOver : null);
        return record with { Name = info.Name, Opacity = info.Opacity, IsVisible = info.IsVisible, IsClipped = info.IsClipped, BlendModeKey = key, BlendMode = mode };
    }

    private int Depth() => _layers.Any(l => l.Pixels is Raster pixels && LayerStack.Is16Bit(pixels)) ? 16 : 8;

    /// <summary>Returns the top level's layers as a stack, bottom to top.</summary>
    private List<LayerNode> Nodes()
    {
        List<LayerNode> root = [];
        Dictionary<int, List<LayerNode>> children = [];
        foreach (LayeredLayer layer in _layers)
        {
            LayeredLayerInfo info = layer.Info;
            List<LayerNode>? inside = null;
            if (info.Kind == LayeredLayerKind.Group)
            {
                inside = children.TryGetValue(layer.Index, out List<LayerNode>? list) ? list : [];
            }

            StackMask? mask = layer.Mask is { IsDisabled: false } m ? new StackMask(m.Pixels, m.Bounds, m.DefaultValue / 255f) : null;
            StackLayer settings = new(info.Name, Math.Clamp(float.IsNaN(info.Opacity) ? 1 : info.Opacity, 0, 1), info.BlendMode, info.IsVisible, info.IsClipped, info.IsPassThrough, info.BlendModeName,
                info.BlendMode == layer.Original.BlendMode && info.BlendModeName == layer.Original.BlendModeName ? layer.Compositing : null,
                info.BlendMode == layer.Original.BlendMode && info.BlendModeName == layer.Original.BlendModeName ? layer.Formula : null, info.IsClipped && ClipsToBackdrop)
            {
                // A group given a mask by hand in a document that has none for groups keeps it.
                SharesOpacity = ClipsToBackdrop || (SharesGroupOpacity && mask is null),
                VideoLuma = ClipsToBackdrop ? KritaModes.UsesVideoLuma(info.BlendModeName) : OraStack.UsesVideoLuma(info.BlendModeName),
            };
            // A filter layer changes what is under it; its opacity is how much of the change shows.
            bool adjusts = info.Kind == LayeredLayerKind.Filter;
            List<LayerFilter> filters = [];
            foreach (LayeredFilter filter in adjusts ? layer.Filters.Take(1) : layer.Filters)
            {
                if (filter.IsVisible && Apply?.Invoke(filter) is LayerFilter made)
                {
                    made = made with { Region = filter.Region };
                    filters.Add(adjusts ? made with { Opacity = settings.Opacity } : made);
                }
            }

            LayerNode node = new(settings, inside, layer.Pixels is null ? null : () => layer.Pixels, false, layer.X, layer.Y, mask)
            {
                Filters = filters,
                MaskFirst = layer.MaskBeforeFilters,
                Adjusts = adjusts,
            };
            if (layer.ParentIndex < 0)
            {
                root.Add(node);
                continue;
            }

            if (!children.TryGetValue(layer.ParentIndex, out List<LayerNode>? siblings))
            {
                children[layer.ParentIndex] = siblings = [];
            }

            siblings.Add(node);
        }

        return root;
    }
}
