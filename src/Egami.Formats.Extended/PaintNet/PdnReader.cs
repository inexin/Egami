using System.Buffers;

using Egami.Formats.Extended.Layers;
using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.PaintNet;

/// <summary>Reads .pdn files: a load flattens the layers. The file is held in memory while it is read.</summary>
internal sealed class PdnReader : IFormatReader
{
    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        byte[] data = InputData.ReadToEnd(input, Array.MaxLength, out int length);
        (int width, int height, int? layers) = PdnDocument.ReadSize(data.AsMemory(0, length), input.Context);
        return new RasterInfo
        {
            Format = PdnFormat.Info,
            Width = width,
            Height = height,
            Layout = Rgba8.Layout,
            FrameCount = 1,
            LayerCount = layers,
            EstimatedBytes = 4L * width * height,
            Access = RasterAccess.Buffered,
            WorkingBytes = StackFlattener.WorkingBytes(width, height, 0),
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
        byte[] data = InputData.RentToEnd(input, out int length);
        try
        {
            return Flatten(input, data.AsMemory(0, length), options);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(data);
        }
    }

    private static Raster Flatten(EgamiInput input, ReadOnlyMemory<byte> file, ReaderOptions options)
    {
        PdnDocument document = PdnDocument.Read(file, input.Context, options.Recovery == RecoveryMode.Lenient);
        WarningList warnings = new();

        // Bottom to top, each layer decoded when the flattening reaches it.
        List<LayerNode> nodes = [];
        foreach (PdnLayer layer in document.Layers)
        {
            nodes.Add(new LayerNode(layer.Settings(), null, () => Pixels(input, file, document, layer, options, warnings), true, 0, 0));
        }

        Raster flat = LayerStack.Flatten(document.Width, document.Height, 8, nodes, input.Context, warnings, cancellationToken: input.CancellationToken);
        flat.Metadata.WarningList.AddRange(warnings);
        return flat;
    }

    /// <summary>Reads every layer with its pixels.</summary>
    public static LayeredDocument ReadLayers(EgamiInput input, ReadOnlyMemory<byte> file, ReaderOptions options)
    {
        EgamiContext context = input.Context;
        PdnDocument document = PdnDocument.Read(file, context, options.Recovery == RecoveryMode.Lenient);
        long bytes = 4L * document.Width * document.Height * document.Layers.Count;
        if (bytes > context.Limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, bytes);
        }

        WarningList warnings = new();
        LayeredLayer[] layers = new LayeredLayer[document.Layers.Count];
        try
        {
            for (int i = 0; i < layers.Length; i++)
            {
                PdnLayer layer = document.Layers[i];
                LayeredLayerInfo info = new(layer.Name, layer.Opacity / 255f, layer.BlendMode, layer.ModeName, layer.IsVisible, LayeredLayerKind.Layer);
                layers[i] = new LayeredLayer(info, i, Pixels(input, file, document, layer, options, warnings), 0, 0, null) { Compositing = layer.Compositing };
            }
        }
        catch
        {
            foreach (LayeredLayer? layer in layers)
            {
                layer?.Pixels?.Dispose();
            }

            throw;
        }

        RasterMetadata metadata = new();
        metadata.WarningList.AddRange(warnings);
        return new LayeredDocument(document.Width, document.Height, PdnFormat.Info, metadata, layers, context, null) { OutputDepth = 8 };
    }

    /// <summary>Returns a layer's pixels, or <see langword="null"/> for a lenient read's damaged one.</summary>
    private static Raster<Rgba8>? Pixels(EgamiInput input, ReadOnlyMemory<byte> file, PdnDocument document, PdnLayer layer, ReaderOptions options, WarningList warnings)
    {
        bool lenient = options.Recovery == RecoveryMode.Lenient;
        string? problem = layer.Problem;
        if (layer.Block is PdnBlock block)
        {
            Raster<Rgba8> raster = input.CreateRaster<Rgba8>(document.Width, document.Height);
            try
            {
                PdnDocument.Decode(file, block, raster, input.CancellationToken);
                return raster;
            }
            catch (CorruptDataException e) when (lenient)
            {
                raster.Dispose();
                problem = e.Message;
            }
            catch
            {
                raster.Dispose();
                throw;
            }
        }

        if (!lenient)
        {
            throw new CorruptDataException(NrbfReader.Format, -1, $"The layer \"{layer.Name}\" cannot be read. {problem}");
        }

        warnings.Add("PaintNet.LayerSkipped", $"The layer \"{layer.Name}\" cannot be read and was not drawn. {problem}");
        return null;
    }
}
