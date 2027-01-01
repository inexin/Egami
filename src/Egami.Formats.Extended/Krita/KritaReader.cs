using System.Buffers;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Xml;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Extended.Layers.Filters;
using Egami.Formats.Extended.Shared;
using Egami.Formats.Layers;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Krita;

/// <summary>
/// Reads Krita's .kra and .krz. A load gives <c>mergedimage.png</c>, the picture Krita stored, and flattens the layers when the
/// file has none. The file is held in memory while it is read; entries are read by the names <c>maindoc.xml</c> gives.
/// </summary>
internal sealed class KritaReader : IFormatReader
{
    private const string Merged = "mergedimage.png";
    private const long MaxXmlBytes = 16 << 20;

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        byte[] data = InputData.ReadToEnd(input, Array.MaxLength, out int length);
        using ZipPackage package = ZipPackage.Open(data, length, input.Context, "Krita");
        using (Stream? merged = package.Open(Merged))
        {
            if (merged is not null)
            {
                try
                {
                    RasterInfo png = Raster.Probe(merged, input.Context, PngOptions(options));
                    return png with { Format = KritaFormat.Info, Access = RasterAccess.Buffered, LayerCount = LayerCount(package, input.Context) };
                }
                catch (Exception e) when (Skippable(e, options))
                {
                    // Load flattens the layers instead.
                }
            }
        }

        KritaDocument document = Document(package, input.Context);
        PixelLayoutInfo layout = KritaPixels.Layout(document.ColorSpace);
        return new RasterInfo
        {
            Format = KritaFormat.Info,
            Width = document.Width,
            Height = document.Height,
            Layout = layout,
            FrameCount = 1,
            LayerCount = Count(document.Layers),
            EstimatedBytes = (long)document.Width * document.Height * layout.BytesPerPixel,
            Access = RasterAccess.Buffered,
            WorkingBytes = StackFlattener.WorkingBytes(document.Width, document.Height, document.Depth),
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
        using ZipPackage package = ZipPackage.Open(data, length, input.Context, "Krita");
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
                    warnings.Add("Krita.MergedImageSkipped", $"mergedimage.png cannot be read, so the layers were flattened. {e.Message}");
                }
            }
        }

        KritaDocument document = Document(package, input.Context);
        KritaColorSpace space = document.ColorSpace;
        if (!space.IsSupported)
        {
            throw new UnsupportedFormatException($"Egami does not flatten {document.ColorSpaceName} Krita documents, and this one has no mergedimage.png it can read.");
        }

        // Read before the layers, so a profile that cannot be read fails the load before they are decoded.
        RasterMetadata metadata = MetadataOf(package, document, options, warnings);
        Reading reading = new(package, document, input.Context, options, warnings, input.CancellationToken);
        Raster flat;
        try
        {
            List<LayerNode> nodes = reading.Nodes(document.Layers);
            flat = LayerStack.Flatten(document.Width, document.Height, space.OutputDepth, nodes, input.Context, warnings, space.IsGray, held: reading.HeldBytes, cancellationToken: input.CancellationToken);
        }
        finally
        {
            foreach (Raster held in reading.Held)
            {
                held.Dispose();
            }
        }

        flat.Metadata.ReplaceWith(metadata);
        flat.Metadata.WarningList.AddRange(warnings);
        return flat;
    }

    /// <summary>Reads the file's layers with their pixels, for <see cref="LayeredImage"/>.</summary>
    public static LayeredDocument ReadLayers(byte[] data, int length, ReaderOptions options, EgamiContext context)
    {
        using ZipPackage package = ZipPackage.Open(data, length, context, "Krita");
        KritaDocument document = Document(package, context);
        WarningList warnings = new();
        RasterMetadata metadata = MetadataOf(package, document, options, warnings);
        Reading reading = new(package, document, context, options, warnings);
        List<LayeredLayer> layers = [];
        byte[]? merged = null;
        try
        {
            reading.Layers(document.Layers, layers);
            try
            {
                merged = package.Read(Merged, Array.MaxLength);
            }
            catch (Exception e) when (Skippable(e, options))
            {
                warnings.Add("Krita.MergedImageSkipped", $"mergedimage.png cannot be read. {e.Message}");
            }
        }
        catch
        {
            foreach (LayeredLayer layer in layers)
            {
                layer.Pixels?.Dispose();
                layer.Mask?.Pixels.Dispose();
                foreach (LayeredFilter filter in layer.Filters)
                {
                    filter.Region?.Pixels.Dispose();
                }
            }

            throw;
        }

        metadata.WarningList.AddRange(warnings);
        Func<Raster?>? readMerged = merged is null ? null : () =>
        {
            try
            {
                return Raster.Load(new MemoryStream(merged, writable: false), context, PngOptions(options));
            }
            catch (Exception e) when (Skippable(e, options))
            {
                metadata.WarningList.Add("Krita.MergedImageSkipped", $"mergedimage.png cannot be read. {e.Message}");
                return null;
            }
        };
        return new LayeredDocument(document.Width, document.Height, KritaFormat.Info, metadata, [.. layers], context, readMerged)
        {
            OutputDepth = document.ColorSpace.OutputDepth,
            IsGray = document.ColorSpace.IsGray,
            ClipsToBackdrop = true,
            Apply = reading.FilterCache.Filter,
        };
    }

    private static int Count(List<KritaNode> nodes) => nodes.Sum(n => 1 + Count(n.Children));

    // A maindoc.xml that cannot be read says nothing about the picture beside it.
    private static int? LayerCount(ZipPackage package, EgamiContext context)
    {
        try
        {
            return Count(Document(package, context).Layers);
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException or InvalidDataException)
        {
            return null;
        }
    }

    private static KritaDocument Document(ZipPackage package, EgamiContext context) =>
        KritaDocument.Parse(package.Read("maindoc.xml", MaxXmlBytes) ?? throw KritaDocument.Corrupt("the file has no maindoc.xml."), context);

    /// <summary>
    /// Gives the stored picture the document's format name, and its resolution when the PNG has none. A maindoc.xml that cannot
    /// be read leaves a lenient load with the picture as it is.
    /// </summary>
    private static Raster Named(Raster raster, ZipPackage package, EgamiContext context, ReaderOptions options)
    {
        raster.Metadata.FormatName = KritaFormat.Info.Name;
        if (raster.Metadata.Resolution is null)
        {
            try
            {
                raster.Metadata.Resolution = ResolutionOf(Document(package, context));
            }
            catch (Exception e) when (Skippable(e, options))
            {
            }
        }

        return raster;
    }

    private static Resolution? ResolutionOf(KritaDocument document) => document.XResolution > 0 && document.YResolution > 0
        ? new Resolution(document.XResolution, document.YResolution, ResolutionUnit.PerInch)
        : null;

    private static RasterMetadata MetadataOf(ZipPackage package, KritaDocument document, ReaderOptions options, WarningList warnings)
    {
        ReadOnlyMemory<byte> profile = default;
        try
        {
            profile = package.Read($"{document.Name}/annotations/icc", MaxXmlBytes) ?? default(ReadOnlyMemory<byte>);
        }
        catch (Exception e) when (Skippable(e, options))
        {
            warnings.Add("Krita.ProfileSkipped", $"The image's color profile cannot be read. {e.Message}");
        }

        return new RasterMetadata { FormatName = KritaFormat.Info.Name, Resolution = ResolutionOf(document), IccProfile = profile };
    }

    private static ReaderOptions PngOptions(ReaderOptions options) => new() { Format = PngFormat.Info, Recovery = options.Recovery };

    /// <summary>Returns whether a lenient read goes on without the part that threw.</summary>
    private static bool Skippable(Exception e, ReaderOptions options) =>
        options.Recovery == RecoveryMode.Lenient && e is CorruptDataException or UnsupportedFormatException or InvalidDataException;

    /// <summary>One reading of a document's layers.</summary>
    private sealed class Reading(ZipPackage package, KritaDocument document, EgamiContext context, ReaderOptions options, WarningList warnings, CancellationToken cancellationToken = default)
    {
        // The canvases masks are worked out over: a file can list any number of masks.
        private readonly LayerWork _masks = LayerWork.Decoding(context.Limits, cancellationToken);
        private long _bytes;
        private Dictionary<string, string>? _byFile;

        // The settings files read so far: any number of filters can name one.
        private readonly Dictionary<string, (IReadOnlyDictionary<string, object> Settings, string? Error)> _settings = new(StringComparer.Ordinal);

        /// <summary>Gets the document's filters.</summary>
        public KritaFilterCache FilterCache { get; } = new(document.ColorSpace.IsGray, document.ColorSpace.OutputDepth == 32, context.Limits.MaxTotalBytes);

        /// <summary>Gets the masks and selections the stack of <see cref="Nodes"/> draws with, the caller's to dispose.</summary>
        public List<Raster> Held { get; } = [];

        /// <summary>Gets the bytes of <see cref="Held"/>.</summary>
        public long HeldBytes => Held.Sum(r => (long)r.Width * r.Height * r.Layout.BytesPerPixel);

        /// <summary>Returns a group's layers as a stack, bottom to top, each layer decoded when the flattening reaches it.</summary>
        public List<LayerNode> Nodes(List<KritaNode> elements)
        {
            List<LayerNode> result = [];
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                KritaNode element = elements[i];
                LayeredLayerKind kind = KindOf(element);
                List<LayeredFilter> own = Filters(element);
                Held.AddRange(own.Where(f => f.Region is not null).Select(f => f.Region!.Pixels));
                Note(element, kind, own);
                if (kind is not (LayeredLayerKind.Layer or LayeredLayerKind.Group or LayeredLayerKind.Filter) || (kind != LayeredLayerKind.Filter && !IsPixels(element)))
                {
                    continue;
                }

                (var mode, var formula) = KritaModes.Of(element.CompositeOp, document.ColorSpace.OutputDepth == 32);
                StackLayer settings = new(element.Name, element.Opacity, mode, element.IsVisible, element.InheritsAlpha, element.IsPassThrough, element.CompositeOp, Formula: formula, ClipsToBackdrop: element.InheritsAlpha)
                {
                    SharesOpacity = true,
                    VideoLuma = KritaModes.UsesVideoLuma(element.CompositeOp),
                };
                List<LayerFilter> filters = [];
                foreach (LayeredFilter filter in kind == LayeredLayerKind.Filter ? own.Take(1) : own)
                {
                    if (element.IsVisible && filter.IsVisible && Filter(filter) is LayerFilter made)
                    {
                        made = made with { Region = filter.Region };
                        filters.Add(kind == LayeredLayerKind.Filter ? made with { Opacity = element.Opacity } : made);
                    }
                }

                StackMask? mask = null;
                if (element.IsVisible && (kind != LayeredLayerKind.Layer || filters.Count > 0) && Mask(element) is (Raster pixels, bool disabled))
                {
                    if (disabled)
                    {
                        pixels.Dispose();
                    }
                    else
                    {
                        mask = new StackMask(pixels, new Rect(0, 0, document.Width, document.Height), 1);
                        Held.Add(pixels);
                    }
                }

                bool maskFirst = MaskFirst(element);
                result.Add(kind switch
                {
                    LayeredLayerKind.Filter => new LayerNode(settings, null, null, false, 0, 0, mask) { Filters = filters, Adjusts = true },
                    LayeredLayerKind.Group => new LayerNode(settings, Nodes(element.Children), null, false, 0, 0, mask) { Filters = filters, MaskFirst = maskFirst },

                    // Decoded over the whole canvas; a mask of a layer without filters goes straight into its alpha.
                    _ => new LayerNode(settings, null, () => Flat(element, masked: filters.Count == 0), true, 0, 0, mask) { Filters = filters, MaskFirst = maskFirst },
                });
            }

            return result;
        }

        /// <summary>Adds a group's layers to <paramref name="layers"/>, bottom to top, a group after its contents.</summary>
        public List<int> Layers(List<KritaNode> elements, List<LayeredLayer> layers)
        {
            List<int> added = [];
            for (int i = elements.Count - 1; i >= 0; i--)
            {
                KritaNode element = elements[i];
                LayeredLayerKind kind = KindOf(element);
                List<LayeredFilter> own = Filters(element);
                (var mode, var formula) = KritaModes.Of(element.CompositeOp, document.ColorSpace.OutputDepth == 32);
                LayeredLayerInfo info = new(element.Name, element.Opacity, mode, element.CompositeOp, element.IsVisible, kind)
                {
                    IsClipped = element.InheritsAlpha,
                    IsPassThrough = element.IsPassThrough,
                };

                List<int> inside = [];
                Raster? pixels = null;
                int x = 0, y = 0;
                LayeredMask? mask = null;
                try
                {
                    Note(element, kind, own);
                    CountTables(kind, own);
                    if (kind == LayeredLayerKind.Group)
                    {
                        inside = Layers(element.Children, layers);
                    }
                    if (kind == LayeredLayerKind.Layer && IsPixels(element))
                    {
                        (pixels, x, y) = Own(element);
                    }

                    if (Mask(element) is (Raster coverage, bool disabled))
                    {
                        mask = new LayeredMask(coverage, new Rect(0, 0, document.Width, document.Height), 255, disabled);
                    }
                }
                catch
                {
                    pixels?.Dispose();
                    DisposeRegions(own);
                    throw;
                }

                LayeredLayer layer = new(info, layers.Count, pixels, x, y, mask) { Formula = formula, Filters = own, MaskBeforeFilters = MaskFirst(element) };
                layers.Add(layer);
                foreach (int child in inside)
                {
                    layers[child].ParentIndex = layer.Index;
                }

                added.Add(layer.Index);
            }

            return added;
        }

        private static void DisposeRegions(List<LayeredFilter> filters)
        {
            foreach (LayeredFilter filter in filters)
            {
                filter.Region?.Pixels.Dispose();
            }
        }

        private static LayeredLayerKind KindOf(KritaNode element) => element.Type switch
        {
            "grouplayer" => LayeredLayerKind.Group,
            "adjustmentlayer" => LayeredLayerKind.Filter,
            "generatorlayer" => LayeredLayerKind.Fill,
            "shapelayer" => LayeredLayerKind.Vector,
            _ => LayeredLayerKind.Layer,
        };

        /// <summary>Returns whether the element is one Egami draws: a group, or a paint layer.</summary>
        private static bool IsPixels(KritaNode element) => element.Type is "paintlayer" or "grouplayer";

        /// <summary>Adds the warnings for what an element has that is not drawn.</summary>
        private void Note(KritaNode element, LayeredLayerKind kind, List<LayeredFilter> filters)
        {
            if (kind == LayeredLayerKind.Filter)
            {
                if (element.IsVisible && (!Replaces(element.CompositeOp) || Filter(filters[0]) is null))
                {
                    warnings.Add("Krita.FiltersNotApplied", $"The filter layer \"{element.Name}\" ({element.FilterName}) was not applied.");
                }
            }
            else if (!IsPixels(element))
            {
                warnings.Add("Krita.LayerSkipped", $"The layer \"{element.Name}\" ({element.Type}) was not drawn.");
            }

            foreach (KritaNode mask in element.Masks.Where(m => m.IsVisible))
            {
                if (mask.Type == "filtermask")
                {
                    if (filters.Any(f => f.Operation == mask.FilterName && f.Name == mask.Name && Filter(f) is not null))
                    {
                        continue;
                    }

                    warnings.Add("Krita.FiltersNotApplied", $"The filter mask \"{mask.Name}\" ({mask.FilterName}) of \"{element.Name}\" was not applied.");
                }
                else if (mask.Type is "transformmask" or "colorizemask")
                {
                    string what = mask.Type == "transformmask" ? "transform" : "colorize";
                    warnings.Add("Krita.LayerSkipped", $"The {what} mask \"{mask.Name}\" of \"{element.Name}\" was not applied.");
                }
            }
        }

        /// <summary>Returns the filters of a filter layer, or of a layer's filter masks, bottom mask first.</summary>
        private List<LayeredFilter> Filters(KritaNode element)
        {
            List<LayeredFilter> filters = [];
            try
            {
                if (element.Type == "adjustmentlayer")
                {
                    filters.Add(Settings(element) with { IsBlended = !Replaces(element.CompositeOp) });
                }

                for (int i = element.Masks.Count - 1; i >= 0; i--)
                {
                    if (element.Masks[i].Type == "filtermask")
                    {
                        filters.Add(Settings(element.Masks[i]));
                    }
                }
            }
            catch
            {
                DisposeRegions(filters);
                throw;
            }

            return filters;
        }

        /// <summary>Returns how to apply a filter, or <see langword="null"/> for one Egami does not apply.</summary>
        private LayerFilter? Filter(LayeredFilter filter)
        {
            LayerFilter? made = FilterCache.Filter(filter, out long tables);
            Count(tables);
            return made;
        }

        /// <summary>
        /// Makes every filter a flatten of the layers can, a hidden layer's too since a caller can show it, so the tables
        /// then held are counted by the load: the warnings make only as many as they ask about.
        /// </summary>
        private void CountTables(LayeredLayerKind kind, List<LayeredFilter> filters)
        {
            foreach (LayeredFilter filter in kind == LayeredLayerKind.Filter ? filters.Take(1) : filters)
            {
                if (filter.IsVisible)
                {
                    Filter(filter);
                }
            }
        }

        /// <summary>Returns whether a filter layer's mode puts the filtered picture in place of what is under it.</summary>
        private static bool Replaces(string compositeOp) => compositeOp is "copy" or "normal";

        /// <summary>Returns whether a transparency mask is under the lowest filter mask, so the filters see what it leaves.</summary>
        private static bool MaskFirst(KritaNode element)
        {
            for (int i = element.Masks.Count - 1; i >= 0; i--)
            {
                if (element.Masks[i] is { IsVisible: true, Type: "transparencymask" or "filtermask" } mask)
                {
                    return mask.Type == "transparencymask";
                }
            }

            return false;
        }

        /// <summary>Returns where a filter layer or mask applies, or <see langword="null"/> when that is everywhere.</summary>
        private FilterRegion? Region(KritaNode node)
        {
            if (Path(node.FileName + ".pixelselection") is null)
            {
                return null;
            }

            Count((long)document.Width * document.Height);
            Raster<Gray8> coverage = Raster.Create<Gray8>(document.Width, document.Height, context);
            try
            {
                for (int y = 0; y < coverage.Height; y++)
                {
                    MemoryMarshal.AsBytes(coverage.Row(y)).Fill(255);
                }

                Multiply(coverage, node);
                for (int y = 0; y < coverage.Height; y++)
                {
                    if (MemoryMarshal.AsBytes(coverage.Row(y)).ContainsAnyExcept((byte)255))
                    {
                        return new FilterRegion(coverage, new Rect(0, 0, document.Width, document.Height), 1);
                    }
                }

                coverage.Dispose();
                return null;
            }
            catch
            {
                coverage.Dispose();
                throw;
            }
        }

        private LayeredFilter Settings(KritaNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyDictionary<string, object> settings = ReadOnlyDictionary<string, object>.Empty;
            if (Path(node.FileName + ".filterconfig") is string path)
            {
                if (!_settings.TryGetValue(path, out var read))
                {
                    _settings.Add(path, read = ReadSettings(path));
                }

                settings = read.Settings;
                if (read.Error is string error)
                {
                    if (options.Recovery != RecoveryMode.Lenient)
                    {
                        throw KritaDocument.Corrupt($"the settings of \"{node.Name}\" cannot be read. {error}");
                    }

                    warnings.Add("Krita.FilterSettingsSkipped", $"The settings of \"{node.Name}\" cannot be read. {error}");
                }
            }

            return new LayeredFilter(node.FilterName, node.Name) { OperationVersion = node.FilterVersion, IsVisible = node.IsVisible, Settings = settings, Region = Region(node) };
        }

        /// <summary>Returns the <c>param</c> elements of a settings file, and why it could not be read to its end, if so.</summary>
        private (IReadOnlyDictionary<string, object>, string?) ReadSettings(string path)
        {
            Dictionary<string, object> settings = new(StringComparer.Ordinal);
            string? error = null;
            long length = 0;
            try
            {
                if (package.Read(path, 1 << 20) is byte[] xml)
                {
                    length = xml.Length;
                    using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), KritaDocument.XmlSettings);
                    reader.MoveToContent();
                    while (!reader.EOF)
                    {
                        if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "param" && reader.GetAttribute("name") is string name && settings.Count < 1000)
                        {
                            settings[name] = reader.ReadElementContentAsString();
                        }
                        else
                        {
                            reader.Read();
                        }
                    }
                }
            }
            catch (Exception e) when (e is XmlException || Skippable(e, options))
            {
                error = e.Message;
            }

            // Kept for the whole load, or as long as the layers are: text takes two bytes a character, and each entry some more.
            Count((2 * length) + (64L * settings.Count));
            return (settings.AsReadOnly(), error);
        }

        /// <summary>Returns a paint layer's pixels over the canvas with its mask applied, or <see langword="null"/>.</summary>
        private Raster? Flat(KritaNode element, bool masked)
        {
            (Raster? pixels, _, _) = Pixels(element, canvasOnly: true);
            if (pixels is null)
            {
                return null;
            }

            try
            {
                if (masked && Mask(element) is (Raster mask, bool disabled))
                {
                    using (mask)
                    {
                        if (!disabled)
                        {
                            Apply((Raster<Gray8>)mask, pixels);
                        }
                    }

                    // Freed with its layer, so it does not add up with the next one's.
                    _bytes -= (long)document.Width * document.Height;
                }
            }
            catch
            {
                pixels.Dispose();
                throw;
            }

            return pixels;
        }

        /// <summary>Returns a paint layer's pixels as they are kept, and where.</summary>
        private (Raster?, int, int) Own(KritaNode element) => Pixels(element, canvasOnly: false);

        private (Raster?, int, int) Pixels(KritaNode element, bool canvasOnly)
        {
            KritaColorSpace space = KritaColorSpace.Parse(element.ColorSpace.Length > 0 ? element.ColorSpace : document.ColorSpaceName);
            if (!space.IsSupported)
            {
                warnings.Add("Krita.ColorModelSkipped", $"The layer \"{element.Name}\" is {element.ColorSpace}, which Egami does not read, and was not drawn.");
                return default;
            }

            byte[]? data = null;
            try
            {
                (string file, int offsetX, int offsetY) = Frame(element);
                string path = Path(file) ?? throw KritaDocument.Corrupt($"the layer \"{element.Name}\" has no file in the archive.");
                data = package.Rent(path, Array.MaxLength, out int length)!;
                KritaTiles tiles = KritaTiles.Parse(data, length, space.PixelSize);
                byte[] blank = package.Read(path + ".defaultpixel", 64) is byte[] d && d.Length == space.PixelSize ? d : new byte[space.PixelSize];
                long shiftX = (long)element.X + offsetX, shiftY = (long)element.Y + offsetY;
                bool filled = blank.AsSpan().ContainsAnyExcept((byte)0);
                long x0 = 0, y0 = 0, x1 = document.Width, y1 = document.Height;
                if (!canvasOnly)
                {
                    if (tiles.IsEmpty && !filled)
                    {
                        return default;
                    }

                    var bounds = tiles.Bounds();
                    (x0, y0, x1, y1) = (bounds.X0 + shiftX, bounds.Y0 + shiftY, bounds.X1 + shiftX, bounds.Y1 + shiftY);
                    if (filled)
                    {
                        // The default pixel shows wherever there is no tile, so the layer covers the canvas at least.
                        (x0, y0, x1, y1) = tiles.IsEmpty
                            ? (0, 0, document.Width, document.Height)
                            : (Math.Min(x0, 0), Math.Min(y0, 0), Math.Max(x1, document.Width), Math.Max(y1, document.Height));
                    }
                }

                int width = (int)Math.Min(x1 - x0, int.MaxValue), height = (int)Math.Min(y1 - y0, int.MaxValue);
                context.Limits.CheckFrameSize(width, height);
                if (!canvasOnly)
                {
                    // The layers all stay in memory.
                    Count((long)width * height * KritaPixels.Layout(space).BytesPerPixel);
                }

                Raster raster = KritaPixels.Create(space, width, height, context);
                try
                {
                    if (filled)
                    {
                        Fill(raster, space, blank);
                    }

                    tiles.Read((int)(shiftX - x0), (int)(shiftY - y0), width, height, package.Decompressed, (y, x, stored) => KritaPixels.Write(raster, space, y, x, stored));
                }
                catch
                {
                    raster.Dispose();
                    throw;
                }

                return (raster, (int)x0, (int)y0);
            }
            catch (Exception e) when (Skippable(e, options))
            {
                warnings.Add("Krita.LayerSkipped", $"The layer \"{element.Name}\" cannot be read and was not drawn. {e.Message}");
                return default;
            }
            finally
            {
                if (data is not null)
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
        }

        /// <summary>
        /// Returns the visible transparency masks of an element as one coverage over the canvas, and whether they are all hidden
        /// (then it is the hidden ones'); <see langword="null"/> when it has none.
        /// </summary>
        private (Raster, bool)? Mask(KritaNode element)
        {
            List<KritaNode> masks = element.Masks.Where(m => m.Type == "transparencymask").ToList();
            if (masks.Count == 0)
            {
                return null;
            }

            bool disabled = masks.TrueForAll(m => !m.IsVisible);
            Count((long)document.Width * document.Height);
            Raster<Gray8> coverage = Raster.Create<Gray8>(document.Width, document.Height, context);
            for (int y = 0; y < coverage.Height; y++)
            {
                MemoryMarshal.AsBytes(coverage.Row(y)).Fill(255);
            }

            try
            {
                foreach (KritaNode mask in masks.Where(m => disabled || m.IsVisible))
                {
                    Multiply(coverage, mask);
                }
            }
            catch
            {
                coverage.Dispose();
                throw;
            }

            return (coverage, disabled);
        }

        private void Multiply(Raster<Gray8> coverage, KritaNode mask)
        {
            byte[]? data = null;
            try
            {
                string path = Path(mask.FileName + ".pixelselection") ?? Path(mask.FileName)
                    ?? throw KritaDocument.Corrupt($"the mask \"{mask.Name}\" has no file in the archive.");
                data = package.Rent(path, Array.MaxLength, out int length)!;
                KritaTiles tiles = KritaTiles.Parse(data, length, 1);
                byte blank = package.Read(path + ".defaultpixel", 64) is [byte d] ? d : (byte)255;
                if (tiles.IsEmpty && blank == 255)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return; // Such a mask hides nothing.
                }

                _masks.Add((long)coverage.Width * coverage.Height);
                using Raster<Gray8> own = Raster.Create<Gray8>(coverage.Width, coverage.Height, context);
                for (int y = 0; y < own.Height; y++)
                {
                    MemoryMarshal.AsBytes(own.Row(y)).Fill(blank);
                }

                tiles.Read(mask.X, mask.Y, own.Width, own.Height, package.Decompressed, (y, x, stored) => stored.CopyTo(MemoryMarshal.AsBytes(own.Row(y))[x..]));
                for (int y = 0; y < coverage.Height; y++)
                {
                    Span<byte> into = MemoryMarshal.AsBytes(coverage.Row(y));
                    ReadOnlySpan<byte> from = MemoryMarshal.AsBytes(own.Row(y));
                    for (int x = 0; x < into.Length; x++)
                    {
                        into[x] = (byte)(((into[x] * from[x]) + 127) / 255);
                    }
                }
            }
            catch (Exception e) when (Skippable(e, options))
            {
                warnings.Add("Krita.MaskSkipped", $"The mask \"{mask.Name}\" cannot be read and was not applied. {e.Message}");
            }
            finally
            {
                if (data is not null)
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
        }

        /// <summary>Returns the file a layer draws from: its own, or an animated layer's first frame, and that frame's offset.</summary>
        private (string File, int X, int Y) Frame(KritaNode element)
        {
            if (element.Keyframes.Length == 0 || Path(element.Keyframes) is not string path || package.Read(path, MaxXmlBytes) is not byte[] xml)
            {
                return (element.FileName, 0, 0);
            }

            (string File, int X, int Y) first = (element.FileName, 0, 0);
            int earliest = int.MaxValue, frames = 0;
            try
            {
                using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), KritaDocument.XmlSettings);
                bool content = false, current = false;
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element)
                    {
                        continue;
                    }

                    if (reader.LocalName == "channel")
                    {
                        content = reader.GetAttribute("name") == "content";
                    }
                    else if (content && reader.LocalName == "keyframe")
                    {
                        frames++;
                        int time = KritaDocument.Coordinate(reader, "time");
                        current = time < earliest && reader.GetAttribute("frame") is { Length: > 0 };
                        if (current)
                        {
                            (earliest, first) = (time, (reader.GetAttribute("frame")!, 0, 0));
                        }
                    }
                    else if (content && current && reader.LocalName == "offset")
                    {
                        first = (first.File, KritaDocument.Coordinate(reader, "x"), KritaDocument.Coordinate(reader, "y"));
                    }
                }
            }
            catch (XmlException e)
            {
                throw KritaDocument.Corrupt($"the keyframes of \"{element.Name}\" are not well-formed XML. {e.Message}");
            }

            if (frames > 1)
            {
                warnings.Add("Krita.AnimationFirstFrame", $"Only the first frame of the animated layer \"{element.Name}\" was read.");
            }

            return first;
        }

        /// <summary>Returns the entry of a layer's file, in the image's folder or, failing that, any folder's <c>layers</c>.</summary>
        private string? Path(string file)
        {
            string path = $"{document.Name}/layers/{file}";
            if (package.Has(path))
            {
                return path;
            }

            if (_byFile is null)
            {
                _byFile = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string name in package.Names)
                {
                    int at = name.IndexOf("/layers/", StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        _byFile.TryAdd(name[(at + 8)..], name);
                    }
                }
            }

            return _byFile.GetValueOrDefault(file);
        }

        private void Count(long bytes)
        {
            _bytes += bytes;
            if (_bytes > context.Limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, _bytes);
            }
        }

        private static void Fill(Raster raster, KritaColorSpace space, byte[] pixel)
        {
            byte[] row = new byte[raster.Width * space.PixelSize];
            for (int i = 0; i < row.Length; i += pixel.Length)
            {
                pixel.CopyTo(row, i);
            }

            for (int y = 0; y < raster.Height; y++)
            {
                KritaPixels.Write(raster, space, y, 0, row);
            }
        }

        /// <summary>Multiplies the alpha of a layer the canvas's size by the mask's coverage.</summary>
        private static void Apply(Raster<Gray8> mask, Raster pixels)
        {
            for (int y = 0; y < mask.Height; y++)
            {
                ReadOnlySpan<byte> m = MemoryMarshal.AsBytes(mask.Row(y));
                switch (pixels)
                {
                    case Raster<Rgba8> rgba8:
                        Bytes(MemoryMarshal.AsBytes(rgba8.Row(y)), 4, m);
                        break;
                    case Raster<GrayAlpha8> gray8:
                        Bytes(MemoryMarshal.AsBytes(gray8.Row(y)), 2, m);
                        break;
                    case Raster<Rgba16> rgba16:
                        Words(MemoryMarshal.Cast<Rgba16, ushort>(rgba16.Row(y)), 4, m);
                        break;
                    case Raster<GrayAlpha16> gray16:
                        Words(MemoryMarshal.Cast<GrayAlpha16, ushort>(gray16.Row(y)), 2, m);
                        break;
                    case Raster<RgbaF32> floats:
                        Span<float> f = MemoryMarshal.Cast<RgbaF32, float>(floats.Row(y));
                        for (int x = 0; x < m.Length; x++)
                        {
                            f[(4 * x) + 3] *= m[x] / 255f;
                        }

                        break;
                }
            }

            static void Bytes(Span<byte> row, int channels, ReadOnlySpan<byte> mask)
            {
                for (int x = 0, at = channels - 1; x < mask.Length; x++, at += channels)
                {
                    row[at] = (byte)(((row[at] * mask[x]) + 127) / 255);
                }
            }

            static void Words(Span<ushort> row, int channels, ReadOnlySpan<byte> mask)
            {
                for (int x = 0, at = channels - 1; x < mask.Length; x++, at += channels)
                {
                    row[at] = (ushort)(((row[at] * mask[x]) + 127) / 255);
                }
            }
        }
    }
}
