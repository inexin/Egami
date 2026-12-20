using System.Buffers.Binary;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.Xcf;

/// <summary>
/// Reads GIMP's XCF, versions 0 to 26, from the XCF specification. An XCF file stores no picture of the whole, so a load
/// flattens the layers.
/// </summary>
internal sealed class XcfReader : IFormatReader
{
    private const int PassThrough = 61;

    /// <summary>The layer modes by the file's number: GIMP's name, how it composites and Egami's mode of the same formula.</summary>
    private static readonly (string Name, LayerMode Mode, BlendMode? Egami)[] Modes =
    [
        ("normal-legacy", LayerMode.Normal, BlendMode.SourceOver),
        ("dissolve", LayerMode.Dissolve, BlendMode.Dissolve),
        ("behind-legacy", LayerMode.Behind, BlendMode.DestinationOver),
        ("multiply-legacy", LayerMode.Multiply, BlendMode.Multiply),
        ("screen-legacy", LayerMode.Screen, BlendMode.Screen),
        ("overlay-legacy", LayerMode.SoftLight, null),
        ("difference-legacy", LayerMode.Difference, BlendMode.Difference),
        ("addition-legacy", LayerMode.Addition, BlendMode.Add),
        ("subtract-legacy", LayerMode.Subtract, BlendMode.Subtract),
        ("darken-only-legacy", LayerMode.Darken, BlendMode.Darken),
        ("lighten-only-legacy", LayerMode.Lighten, BlendMode.Lighten),
        ("hsv-hue-legacy", LayerMode.HsvHue, null),
        ("hsv-saturation-legacy", LayerMode.HsvSaturation, null),
        ("hsl-color-legacy", LayerMode.HslColor, null),
        ("hsv-value-legacy", LayerMode.HsvValue, null),
        ("divide-legacy", LayerMode.Divide, BlendMode.Divide),
        ("dodge-legacy", LayerMode.Dodge, BlendMode.ColorDodge),
        ("burn-legacy", LayerMode.Burn, BlendMode.ColorBurn),
        ("hardlight-legacy", LayerMode.HardLight, BlendMode.HardLight),
        ("softlight-legacy", LayerMode.SoftLight, null),
        ("grain-extract-legacy", LayerMode.GrainExtract, null),
        ("grain-merge-legacy", LayerMode.GrainMerge, null),
        ("color-erase-legacy", LayerMode.ColorErase, null),
        ("overlay", LayerMode.Overlay, BlendMode.Overlay),
        ("lch-hue", LayerMode.LchHue, null),
        ("lch-chroma", LayerMode.LchChroma, null),
        ("lch-color", LayerMode.LchColor, null),
        ("lch-lightness", LayerMode.LchLightness, null),
        ("normal", LayerMode.Normal, BlendMode.SourceOver),
        ("behind", LayerMode.Behind, BlendMode.DestinationOver),
        ("multiply", LayerMode.Multiply, BlendMode.Multiply),
        ("screen", LayerMode.Screen, BlendMode.Screen),
        ("difference", LayerMode.Difference, BlendMode.Difference),
        ("addition", LayerMode.Addition, BlendMode.Add),
        ("subtract", LayerMode.Subtract, BlendMode.Subtract),
        ("darken-only", LayerMode.Darken, BlendMode.Darken),
        ("lighten-only", LayerMode.Lighten, BlendMode.Lighten),
        ("hsv-hue", LayerMode.HsvHue, null),
        ("hsv-saturation", LayerMode.HsvSaturation, null),
        ("hsl-color", LayerMode.HslColor, null),
        ("hsv-value", LayerMode.HsvValue, null),
        ("divide", LayerMode.Divide, BlendMode.Divide),
        ("dodge", LayerMode.Dodge, BlendMode.ColorDodge),
        ("burn", LayerMode.Burn, BlendMode.ColorBurn),
        ("hardlight", LayerMode.HardLight, BlendMode.HardLight),
        ("softlight", LayerMode.SoftLight, null),
        ("grain-extract", LayerMode.GrainExtract, null),
        ("grain-merge", LayerMode.GrainMerge, null),
        ("vivid-light", LayerMode.VividLight, BlendMode.VividLight),
        ("pin-light", LayerMode.PinLight, BlendMode.PinLight),
        ("linear-light", LayerMode.LinearLight, BlendMode.LinearLight),
        ("hard-mix", LayerMode.HardMix, BlendMode.HardMix),
        ("exclusion", LayerMode.Exclusion, BlendMode.Exclusion),
        ("linear-burn", LayerMode.LinearBurn, BlendMode.LinearBurn),
        ("luma-darken-only", LayerMode.LumaDarken, null),
        ("luma-lighten-only", LayerMode.LumaLighten, null),
        ("luminance", LayerMode.Luminance, null),
        ("color-erase", LayerMode.ColorErase, null),
        ("erase", LayerMode.Erase, BlendMode.DestinationOut),
        ("merge", LayerMode.Merge, null),
        ("split", LayerMode.Split, null),
    ];

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        using XcfSource source = XcfSource.Open(input);
        XcfDocument document = XcfDocument.Read(source, input.Context, options.Recovery == RecoveryMode.Lenient, layers: false);
        PixelLayoutInfo layout = Flattened(document);
        return new RasterInfo
        {
            Format = XcfFormat.Info,
            Width = document.Width,
            Height = document.Height,
            Layout = layout,
            FrameCount = 1,
            EstimatedBytes = (long)document.Width * document.Height * layout.BytesPerPixel,
            Access = RasterAccess.Buffered,
            WorkingBytes = StackFlattener.WorkingBytes(document.Width, document.Height, document.LayerCount > 1 ? 1 : 0),
        };
    }

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster raster = Read(input, options);
        if (raster is Raster<TPixel> typed)
        {
            return typed;
        }

        using (raster)
        {
            return raster.As<TPixel>();
        }
    }

    public Raster Read(EgamiInput input, ReaderOptions options)
    {
        using XcfSource source = XcfSource.Open(input);
        XcfDocument document = XcfDocument.Read(source, input.Context, options.Recovery == RecoveryMode.Lenient);
        WarningList warnings = new();
        Warn(document, warnings);
        List<Raster> masks = [];
        try
        {
            List<LayerNode> nodes = Nodes(document.Layers);
            Raster flat = LayerStack.Flatten(document.Width, document.Height, Depth(document), nodes, input.Context, warnings, document.BaseType == XcfBaseType.Gray, document.Precision.IsLinear);
            flat.Metadata.ReplaceWith(MetadataOf(document));
            flat.Metadata.WarningList.AddRange(warnings);
            return flat;
        }
        finally
        {
            foreach (Raster mask in masks)
            {
                mask.Dispose();
            }
        }

        // Bottom to top, each layer decoded when the flattening reaches it.
        List<LayerNode> Nodes(List<XcfLayer> layers)
        {
            List<LayerNode> result = [];
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                XcfLayer layer = layers[i];
                if (!layer.IsVisible)
                {
                    continue;
                }

                StackLayer settings = Settings(document, layer);
                StackMask? mask = null;
                if (layer.Mask != 0 && layer.ApplyMask && Mask(document, source, layer, input, options, warnings) is Raster pixels)
                {
                    masks.Add(pixels);
                    mask = new StackMask(pixels, new Rect(layer.X, layer.Y, layer.Width, layer.Height), 0);
                }

                result.Add(layer.IsGroup
                    ? new LayerNode(settings, Nodes(layer.Children), null, false, 0, 0, mask)
                    : new LayerNode(settings, null, () => Pixels(document, source, layer, input, options, warnings), true, layer.X, layer.Y, mask));
            }

            return result;
        }
    }

    /// <summary>Reads every layer with its pixels.</summary>
    public static LayeredDocument ReadLayers(EgamiInput input, XcfSource source, ReaderOptions options)
    {
        EgamiContext context = input.Context;
        XcfDocument document = XcfDocument.Read(source, context, options.Recovery == RecoveryMode.Lenient);
        WarningList warnings = new();
        Warn(document, warnings);
        List<LayeredLayer> layers = [];
        long total = 0;
        try
        {
            Add(document.Layers);
        }
        catch
        {
            foreach (LayeredLayer layer in layers)
            {
                layer.Pixels?.Dispose();
                layer.Mask?.Pixels.Dispose();
            }

            throw;
        }

        RasterMetadata metadata = MetadataOf(document);
        metadata.WarningList.AddRange(warnings);
        return new LayeredDocument(document.Width, document.Height, XcfFormat.Info, metadata, [.. layers], context, null)
        {
            OutputDepth = Depth(document),
            IsGray = document.BaseType == XcfBaseType.Gray,
            IsLinear = document.Precision.IsLinear,
        };

        // Bottom to top, a group after its contents.
        List<int> Add(List<XcfLayer> from)
        {
            List<int> added = [];
            for (int i = from.Count - 1; i >= 0; i--)
            {
                XcfLayer layer = from[i];
                List<int> inside = layer.IsGroup ? Add(layer.Children) : [];
                Raster? pixels = null;
                LayeredMask? mask = null;
                try
                {
                    // Every layer stays in memory, so their sum is checked before each is decoded.
                    long area = (long)layer.Width * layer.Height;
                    if (!layer.IsGroup)
                    {
                        Count(area * XcfPixels.Layout(document, layer.Type).BytesPerPixel);
                        pixels = Pixels(document, source, layer, input, options, warnings);
                    }

                    if (layer.Mask != 0)
                    {
                        Count(area * XcfPixels.Layout(document, 2, mask: true).BytesPerPixel);
                        if (Mask(document, source, layer, input, options, warnings) is Raster values)
                        {
                            mask = new LayeredMask(values, new Rect(layer.X, layer.Y, layer.Width, layer.Height), 0, !layer.ApplyMask);
                        }
                    }
                }
                catch
                {
                    pixels?.Dispose();
                    mask?.Pixels.Dispose();
                    throw;
                }

                StackLayer settings = Settings(document, layer);
                LayeredLayerKind kind = layer.IsGroup ? LayeredLayerKind.Group
                    : layer.IsVector ? LayeredLayerKind.Vector
                    : layer.IsText ? LayeredLayerKind.Text
                    : LayeredLayerKind.Layer;
                LayeredLayerInfo info = new(settings.Name, settings.Opacity, settings.BlendMode, settings.ModeName, settings.IsVisible, kind)
                {
                    IsPassThrough = settings.IsPassThrough,
                };
                int index = layers.Count;
                layers.Add(new LayeredLayer(info, index, pixels, layer.X, layer.Y, mask) { Compositing = settings.Compositing, Filters = layer.Filters });
                foreach (int child in inside)
                {
                    layers[child].ParentIndex = index;
                }

                added.Add(index);
            }

            return added;
        }

        void Count(long bytes)
        {
            total += bytes;
            if (total > context.Limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, total);
            }
        }
    }

    private static int Depth(XcfDocument document) => document.BaseType == XcfBaseType.Indexed ? 8 : document.Precision.Depth;

    /// <summary>Returns the pixel layout a flattening gives: always with alpha.</summary>
    private static PixelLayoutInfo Flattened(XcfDocument document) => (Depth(document), document.BaseType == XcfBaseType.Gray) switch
    {
        (8, false) => Rgba8.Layout,
        (8, true) => GrayAlpha8.Layout,
        (16, false) => Rgba16.Layout,
        (16, true) => GrayAlpha16.Layout,
        _ => RgbaF32.Layout,
    };

    /// <summary>Returns a layer's settings for flattening.</summary>
    private static StackLayer Settings(XcfDocument document, XcfLayer layer)
    {
        bool passThrough = layer.Mode == PassThrough && layer.IsGroup;
        StackLayer Plain(BlendMode? mode, string name, LayerCompositing? compositing = null) =>
            new(layer.Name, layer.Opacity, mode, layer.IsVisible, IsPassThrough: passThrough, ModeName: name, Compositing: compositing);

        if (passThrough)
        {
            return Plain(BlendMode.SourceOver, "pass-through");
        }

        if (layer.Mode >= Modes.Length)
        {
            return Plain(null, layer.Mode == PassThrough ? "pass-through" : $"mode {layer.Mode}");
        }

        (string name, LayerMode mode, BlendMode? egami) = Modes[layer.Mode];
        bool legacy = layer.Mode <= 22;
        bool over = mode is LayerMode.Normal or LayerMode.Dissolve or LayerMode.Behind || (mode == LayerMode.Merge && !legacy);
        CompositeMode composite = layer.CompositeMode switch
        {
            1 => CompositeMode.Union,
            2 => CompositeMode.ClipToBackdrop,
            3 => CompositeMode.ClipToLayer,
            4 => CompositeMode.Intersection,
            _ => over ? CompositeMode.Union : CompositeMode.ClipToBackdrop,
        };
        BlendSpace compositeIn = Space(layer.CompositeSpace, legacy ? BlendSpace.Perceptual : BlendSpace.Linear);
        BlendSpace blend = Space(layer.BlendSpace, legacy || !over ? BlendSpace.Perceptual : BlendSpace.Linear);

        // Indexed images only paint a layer over or leave it; gray ones have no hue or saturation to blend.
        bool plain = mode != LayerMode.Dissolve && (document.BaseType == XcfBaseType.Indexed
            || (document.BaseType == XcfBaseType.Gray && mode is LayerMode.HsvHue or LayerMode.HsvSaturation or LayerMode.HsvValue
                or LayerMode.HslColor or LayerMode.LchHue or LayerMode.LchChroma or LayerMode.LchColor));
        if (plain)
        {
            (mode, composite) = (LayerMode.Normal, CompositeMode.Union);
            compositeIn = document.BaseType == XcfBaseType.Indexed ? BlendSpace.Stored : compositeIn;
        }

        // Normal over in the document's own encoding is what the flattener does without help.
        BlendSpace stored = document.Precision.IsLinear ? BlendSpace.Linear : BlendSpace.Perceptual;
        if (mode == LayerMode.Normal && composite == CompositeMode.Union && (compositeIn == BlendSpace.Stored || compositeIn == stored))
        {
            return Plain(plain ? BlendMode.SourceOver : egami, name);
        }

        return Plain(egami, name, new LayerCompositing(mode, composite, blend, compositeIn, legacy));

        static BlendSpace Space(int value, BlendSpace fallback) => value switch
        {
            1 => BlendSpace.Linear,
            2 => BlendSpace.Stored,
            3 => BlendSpace.Lab,
            4 => BlendSpace.Perceptual,
            _ => fallback,
        };
    }

    /// <summary>Returns a layer's pixels, or <see langword="null"/> for a kind that is not drawn and a lenient read's damaged one.</summary>
    private static Raster? Pixels(XcfDocument document, XcfSource source, XcfLayer layer, EgamiInput input, ReaderOptions options, WarningList warnings)
    {
        if (layer.IsVector || layer.IsLink)
        {
            return null;
        }

        try
        {
            Raster pixels = XcfPixels.Read(document, source, layer, layer.Hierarchy, mask: false, input);
            if (document.Precision.IsLinear)
            {
                pixels.Metadata.ColorSpace = ColorSpaceHint.Linear;
            }

            return pixels;
        }
        catch (Exception e) when (Skippable(e, options))
        {
            warnings.Add("Xcf.LayerSkipped", $"The layer '{layer.Name}' cannot be read, so it is not drawn. {e.Message}");
            return null;
        }
    }

    private static Raster? Mask(XcfDocument document, XcfSource source, XcfLayer layer, EgamiInput input, ReaderOptions options, WarningList warnings)
    {
        try
        {
            // A mask is a channel: its size, its name, its properties, then its pixels.
            long at = layer.Mask;
            ReadOnlySpan<byte> size = source.Bytes(at, 12);
            if (BinaryPrimitives.ReadUInt32BigEndian(size) != (uint)layer.Width || BinaryPrimitives.ReadUInt32BigEndian(size[4..]) != (uint)layer.Height)
            {
                throw new CorruptDataException("XCF", at, $"the mask of '{layer.Name}' does not have the layer's size.");
            }

            at += 12 + (long)BinaryPrimitives.ReadUInt32BigEndian(size[8..]);
            while (true)
            {
                ReadOnlySpan<byte> property = source.Bytes(at, 8);
                uint type = BinaryPrimitives.ReadUInt32BigEndian(property);
                uint length = BinaryPrimitives.ReadUInt32BigEndian(property[4..]);
                at += 8 + (long)length;
                if (type == 0)
                {
                    break;
                }
            }

            int pointerSize = document.Version >= 11 ? 8 : 4;
            ReadOnlySpan<byte> pointer = source.Bytes(at, pointerSize);
            long hierarchy = pointerSize == 8 ? BinaryPrimitives.ReadInt64BigEndian(pointer) : BinaryPrimitives.ReadUInt32BigEndian(pointer);
            return XcfPixels.Read(document, source, layer, hierarchy, mask: true, input);
        }
        catch (Exception e) when (Skippable(e, options))
        {
            warnings.Add("Xcf.MaskSkipped", $"The mask of '{layer.Name}' cannot be read, so it hides nothing. {e.Message}");
            return null;
        }
    }

    /// <summary>Notes what the file holds that is not read or not drawn.</summary>
    private static void Warn(XcfDocument document, WarningList warnings)
    {
        foreach ((string id, string message) in document.Skipped)
        {
            warnings.Add(id, message);
        }

        if (document.HasChannels)
        {
            warnings.Add("Xcf.ChannelsIgnored", "The image's channels (other than layer masks) are not read.");
        }

        List<string> undrawn = [], filters = [];
        Look(document.Layers);
        if (undrawn.Count > 0)
        {
            warnings.Add("Xcf.LayerNotDrawn", $"Vector and link layers are not drawn: {string.Join(", ", undrawn)}.");
        }

        if (filters.Count > 0)
        {
            warnings.Add("Xcf.FiltersNotApplied", $"Filters are kept on their layers but not applied: {string.Join(", ", filters)}.");
        }

        void Look(List<XcfLayer> layers)
        {
            foreach (XcfLayer layer in layers)
            {
                if (!layer.IsVisible)
                {
                    continue;
                }

                if (layer.IsVector || layer.IsLink)
                {
                    undrawn.Add($"'{layer.Name}'");
                }

                foreach (LayeredFilter filter in layer.Filters)
                {
                    if (filter.IsVisible)
                    {
                        filters.Add($"{filter.Operation} on '{layer.Name}'");
                    }
                }

                Look(layer.Children);
            }
        }
    }

    private static RasterMetadata MetadataOf(XcfDocument document)
    {
        RasterMetadata metadata = new()
        {
            FormatName = XcfFormat.Info.Name,
            IccProfile = document.IccProfile,
        };
        if (document.XResolution > 0 && document.YResolution > 0 && float.IsFinite(document.XResolution) && float.IsFinite(document.YResolution))
        {
            metadata.Resolution = new Resolution(document.XResolution, document.YResolution, ResolutionUnit.PerInch);
        }

        if (document.Precision.IsLinear)
        {
            metadata.ColorSpace = ColorSpaceHint.Linear;
        }
        else if (!document.IccProfile.IsEmpty)
        {
            metadata.ColorSpace = ColorSpaceHint.EmbeddedIcc;
        }

        return metadata;
    }

    private static bool Skippable(Exception e, ReaderOptions options) =>
        options.Recovery == RecoveryMode.Lenient && e is CorruptDataException or UnsupportedFormatException;
}
