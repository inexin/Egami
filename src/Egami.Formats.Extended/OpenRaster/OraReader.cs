using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Shared;
using Egami.Formats.Layers;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.OpenRaster;

/// <summary>
/// Reads OpenRaster (file layout and layer stack specifications 0.0.6). A load gives <c>mergedimage.png</c>, the picture the
/// app stored, and flattens the layers when the file has none. The file is held in memory while it is read.
/// </summary>
internal sealed class OraReader : IFormatReader
{
    private const string Merged = "mergedimage.png";
    private const long MaxStackBytes = 16 << 20;

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        byte[] data = InputData.ReadToEnd(input, Array.MaxLength, out int length);
        using ZipPackage package = ZipPackage.Open(data, length, input.Context, "OpenRaster");
        using (Stream? merged = package.Open(Merged))
        {
            if (merged is not null)
            {
                try
                {
                    RasterInfo png = Raster.Probe(merged, input.Context, PngOptions(options));
                    return png with { Format = OpenRasterFormat.Info, Access = RasterAccess.Buffered, LayerCount = LayerCount(package, input.Context) };
                }
                catch (Exception e) when (Skippable(e, options))
                {
                    // Load flattens the layers instead.
                }
            }
        }

        OraStack stack = Stack(package, input.Context);
        PixelLayoutInfo layout = Depth(package, stack.Layers) == 16 ? Rgba16.Layout : Rgba8.Layout;
        return new RasterInfo
        {
            Format = OpenRasterFormat.Info,
            Width = stack.Width,
            Height = stack.Height,
            Layout = layout,
            FrameCount = 1,
            LayerCount = Count(stack.Layers),
            EstimatedBytes = (long)stack.Width * stack.Height * layout.BytesPerPixel,
            Access = RasterAccess.Buffered,
            WorkingBytes = StackFlattener.WorkingBytes(stack.Width, stack.Height, stack.Depth),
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
        byte[] data = InputData.ReadToEnd(input, Array.MaxLength, out int length);
        using ZipPackage package = ZipPackage.Open(data, length, input.Context, "OpenRaster");
        WarningList warnings = new();
        using (Stream? merged = package.Open(Merged))
        {
            if (merged is not null)
            {
                try
                {
                    return Named(FormatPipeline.Load(merged, input.Context, PngOptions(options), input.CancellationToken), package, input.Context, options);
                }
                catch (Exception e) when (Skippable(e, options))
                {
                    warnings.Add("OpenRaster.MergedImageSkipped", $"mergedimage.png cannot be read, so the layers were flattened. {e.Message}");
                }
            }
        }

        OraStack stack = Stack(package, input.Context);
        Warn(stack, warnings);
        int depth = Depth(package, stack.Layers);
        ReadOnlyMemory<byte> profile = default;
        LayerWork decoded = LayerWork.Decoding(input.Context.Limits, input.CancellationToken);
        List<LayerNode> nodes = Nodes(stack.Layers);
        Raster flat = LayerStack.Flatten(stack.Width, stack.Height, depth, nodes, input.Context, warnings, cancellationToken: input.CancellationToken);
        flat.Metadata.ReplaceWith(MetadataOf(stack, profile));
        flat.Metadata.WarningList.AddRange(warnings);
        return flat;

        // Bottom to top, each layer decoded when the flattening reaches it.
        List<LayerNode> Nodes(List<OraElement> elements)
        {
            List<LayerNode> result = [];
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                OraElement element = elements[i];
                StackLayer settings = new(element.Name, element.Opacity, OraStack.ModeOf(element.CompositeOp), element.IsVisible, IsPassThrough: element.IsPassThrough, ModeName: element.CompositeOp, Formula: OraStack.FormulaOf(element.CompositeOp))
                {
                    SharesOpacity = true,
                    VideoLuma = OraStack.UsesVideoLuma(element.CompositeOp),
                };
                result.Add(element.Kind == LayeredLayerKind.Group
                    ? new LayerNode(settings, Nodes(element.Children), null, false, 0, 0)
                    : new LayerNode(settings, null, () => Decode(element), true, element.X, element.Y));
            }

            return result;
        }

        Raster? Decode(OraElement element)
        {
            // A file can name one picture for many layers: what they decode to counts, shown or not.
            if (element.Kind == LayeredLayerKind.Layer)
            {
                decoded.Add(DecodedPixels(package, element, input.Context, options));
            }

            Raster? pixels = Pixels(package, element, input.Context, options, warnings, input.CancellationToken);
            if (profile.IsEmpty && pixels is not null)
            {
                profile = pixels.Metadata.IccProfile;
            }

            return pixels;
        }
    }

    /// <summary>
    /// Gives the stored picture the document's format name, and its resolution when the PNG has none. A stack.xml that cannot
    /// be read leaves a lenient load with the picture as it is.
    /// </summary>
    private static Raster Named(Raster raster, ZipPackage package, EgamiContext context, ReaderOptions options)
    {
        raster.Metadata.FormatName = OpenRasterFormat.Info.Name;
        if (raster.Metadata.Resolution is null)
        {
            try
            {
                OraStack stack = Stack(package, context);
                raster.Metadata.Resolution = new Resolution(stack.XResolution, stack.YResolution, ResolutionUnit.PerInch);
            }
            catch (Exception e) when (Skippable(e, options))
            {
            }
        }

        return raster;
    }

    /// <summary>Reads the file's layers with their pixels, for <see cref="LayeredImage"/>.</summary>
    public static LayeredDocument ReadLayers(byte[] data, int length, ReaderOptions options, EgamiContext context)
    {
        using ZipPackage package = ZipPackage.Open(data, length, context, "OpenRaster");
        OraStack stack = Stack(package, context);
        WarningList warnings = new();
        Warn(stack, warnings);
        List<LayeredLayer> layers = [];
        ReadOnlyMemory<byte> profile = default;
        long total = 0;
        byte[]? merged = null;
        try
        {
            Add(stack.Layers);
            try
            {
                merged = package.Read(Merged, Array.MaxLength);
            }
            catch (Exception e) when (Skippable(e, options))
            {
                warnings.Add("OpenRaster.MergedImageSkipped", $"mergedimage.png cannot be read. {e.Message}");
            }
        }
        catch
        {
            foreach (LayeredLayer layer in layers)
            {
                layer.Pixels?.Dispose();
            }

            throw;
        }

        RasterMetadata metadata = MetadataOf(stack, profile);
        metadata.WarningList.AddRange(warnings);
        Func<Raster?>? readMerged = merged is null ? null : () =>
        {
            try
            {
                return Raster.Load(new MemoryStream(merged, writable: false), context, PngOptions(options));
            }
            catch (Exception e) when (Skippable(e, options))
            {
                metadata.WarningList.Add("OpenRaster.MergedImageSkipped", $"mergedimage.png cannot be read. {e.Message}");
                return null;
            }
        };
        return new LayeredDocument(stack.Width, stack.Height, OpenRasterFormat.Info, metadata, [.. layers], context, readMerged) { SharesGroupOpacity = true };

        // Bottom to top, a group after its contents.
        List<int> Add(List<OraElement> elements)
        {
            List<int> added = [];
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                OraElement element = elements[i];
                List<int> inside = element.Kind == LayeredLayerKind.Group ? Add(element.Children) : [];
                if (element.Kind == LayeredLayerKind.Layer)
                {
                    // Every layer stays in memory, so their sum is checked from the headers before each is decoded.
                    Keep(DecodedBytes(package, element, context, options));
                }

                Raster? pixels = element.Kind == LayeredLayerKind.Group ? null : Pixels(package, element, context, options, warnings);
                if (pixels is not null)
                {
                    if (profile.IsEmpty)
                    {
                        profile = pixels.Metadata.IccProfile;
                    }

                    try
                    {
                        Keep(MetadataBytes(pixels.Metadata));
                    }
                    catch
                    {
                        pixels.Dispose();
                        throw;
                    }
                }

                LayeredLayerInfo info = new(element.Name, element.Opacity, OraStack.ModeOf(element.CompositeOp), element.CompositeOp, element.IsVisible, element.Kind)
                {
                    IsPassThrough = element.IsPassThrough,
                };
                LayeredLayer layer = new(info, layers.Count, pixels, element.X, element.Y, null) { Formula = OraStack.FormulaOf(element.CompositeOp) };
                layers.Add(layer);

                foreach (int child in inside)
                {
                    layers[child].ParentIndex = layer.Index;
                }

                added.Add(layer.Index);
            }

            return added;
        }

        void Keep(long bytes)
        {
            total += bytes;
            if (total > context.Limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, total);
            }
        }
    }

    /// <summary>Returns about what a layer's metadata holds in memory.</summary>
    private static long MetadataBytes(RasterMetadata metadata) =>
        metadata.Text.Sum(t => 2L * (t.Key.Length + t.Value.Length + (t.Language?.Length ?? 0)))
        + metadata.IccProfile.Length + metadata.Xmp.Length + (metadata.Exif?.ToBytes().Length ?? 0);

    private static int Count(List<OraElement> elements) => elements.Sum(e => 1 + Count(e.Children));

    // A stack.xml that cannot be read says nothing about the picture beside it.
    private static int? LayerCount(ZipPackage package, EgamiContext context)
    {
        try
        {
            return Count(Stack(package, context).Layers);
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException or InvalidDataException)
        {
            return null;
        }
    }

    private static OraStack Stack(ZipPackage package, EgamiContext context) =>
        OraStack.Parse(package.Read("stack.xml", MaxStackBytes) ?? throw new CorruptDataException("OpenRaster", -1, $"the file has no stack.xml."), context);

    private static void Warn(OraStack stack, WarningList warnings)
    {
        if (stack.Skipped.Count > 0)
        {
            warnings.Add("OpenRaster.ElementSkipped", $"Elements of stack.xml that OpenRaster's baseline does not have were left out: {string.Join(", ", stack.Skipped.Distinct().Take(10))}.");
        }
    }

    private static RasterMetadata MetadataOf(OraStack stack, ReadOnlyMemory<byte> profile) => new()
    {
        FormatName = OpenRasterFormat.Info.Name,
        Resolution = new Resolution(stack.XResolution, stack.YResolution, ResolutionUnit.PerInch),
        IccProfile = profile,
    };

    private static ReaderOptions PngOptions(ReaderOptions options) => new() { Format = PngFormat.Info, Recovery = options.Recovery };

    /// <summary>Returns whether a lenient read goes on without the part that threw.</summary>
    private static bool Skippable(Exception e, ReaderOptions options) =>
        options.Recovery == RecoveryMode.Lenient && e is CorruptDataException or UnsupportedFormatException or InvalidDataException;

    /// <summary>Returns 16 when a shown layer's PNG has 16 bits a channel, else 8.</summary>
    private static int Depth(ZipPackage package, List<OraElement> elements)
    {
        // The PNG signature and IHDR, up to its bit depth.
        Span<byte> header = stackalloc byte[25];
        foreach (OraElement element in elements)
        {
            if (element.Kind == LayeredLayerKind.Group)
            {
                if (Depth(package, element.Children) == 16)
                {
                    return 16;
                }

                continue;
            }

            if (element.Kind != LayeredLayerKind.Layer || element.Source is null)
            {
                continue;
            }

            try
            {
                using Stream? png = package.Open(element.Source);
                if (png is not null && png.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && header[24] == 16)
                {
                    return 16;
                }
            }
            catch (Exception e) when (e is CorruptDataException or InvalidDataException)
            {
                // The layer's decoding reports it.
            }
        }

        return 8;
    }

    /// <summary>Returns what a layer's PNG takes decoded, from its header; 0 when it cannot be read, which decoding reports.</summary>
    private static long DecodedBytes(ZipPackage package, OraElement element, EgamiContext context, ReaderOptions options) =>
        Probe(package, element, context, options)?.EstimatedBytes ?? 0;

    /// <summary>Returns the pixels of a layer's PNG, from its header, as <see cref="DecodedBytes"/> does its bytes.</summary>
    private static long DecodedPixels(ZipPackage package, OraElement element, EgamiContext context, ReaderOptions options) =>
        Probe(package, element, context, options) is RasterInfo info ? (long)info.Width * info.Height : 0;

    private static RasterInfo? Probe(ZipPackage package, OraElement element, EgamiContext context, ReaderOptions options)
    {
        try
        {
            using Stream? stream = element.Source is null ? null : package.Open(element.Source);
            return stream is null ? null : Raster.Probe(stream, context, PngOptions(options));
        }
        catch (Exception e) when (Skippable(e, options))
        {
            return null;
        }
    }

    /// <summary>Decodes a layer's PNG; returns <see langword="null"/>, with a warning, for a layer without pixels Egami reads.</summary>
    private static Raster? Pixels(ZipPackage package, OraElement element, EgamiContext context, ReaderOptions options, WarningList warnings, CancellationToken cancellationToken = default)
    {
        if (element.Kind != LayeredLayerKind.Layer)
        {
            warnings.Add("OpenRaster.LayerSkipped", $"The {element.Kind.ToString().ToLowerInvariant()} layer \"{element.Name}\" is not part of OpenRaster's baseline and was not drawn.");
            return null;
        }

        try
        {
            using Stream stream = (element.Source is null ? null : package.Open(element.Source))
                ?? throw new CorruptDataException("OpenRaster", -1, $"the layer \"{element.Name}\" names no file in the archive.");
            return FormatPipeline.Load(stream, context, PngOptions(options), cancellationToken);
        }
        catch (Exception e) when (Skippable(e, options))
        {
            warnings.Add("OpenRaster.LayerSkipped", $"The layer \"{element.Name}\" cannot be read and was not drawn. {e.Message}");
            return null;
        }
    }
}
