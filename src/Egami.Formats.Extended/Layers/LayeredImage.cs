using Egami.Formats.Extended.Krita;
using Egami.Formats.Extended.OpenRaster;
using Egami.Formats.Extended.PaintNet;
using Egami.Formats.Extended.Xcf;
using Egami.Formats.Psd;

namespace Egami.Formats.Extended.Layers;

/// <summary>Reads the layers of layered image files: OpenRaster (.ora), Krita (.kra, .krz), GIMP's XCF (also .xcf.gz and .xcf.xz), Paint.NET (.pdn), PSD and PSB.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
/// </example>
public static class LayeredImage
{
    /// <summary>
    /// Reads every layer with its pixels, for editors and for flattening. The format is told by the file's content; it need not
    /// be registered with the context.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">The general options; the format and frame range are ignored.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The document. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">The data is of no layered format Egami reads.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">A layer, or the layers together, break a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
    /// </example>
    public static LayeredDocument ReadLayers(string path, ReaderOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = File.OpenRead(path);
        return ReadLayers(stream, options, context);
    }

    /// <summary>Reads every layer with its pixels from a stream; see <see cref="ReadLayers(string, ReaderOptions?, EgamiContext?)"/>.</summary>
    /// <param name="stream">The file's data, from its start. It need not seek.</param>
    /// <param name="options">The general options; the format and frame range are ignored.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The document. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">The data is of no layered format Egami reads.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">A layer, or the layers together, break a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="layered-read"/>
    /// </example>
    public static LayeredDocument ReadLayers(Stream stream, ReaderOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ReaderOptions read = options ?? ReaderOptions.Default;
        EgamiContext used = context ?? EgamiContext.Default;
        using EgamiInput input = new(stream, used, default);
        byte[] data = InputData.ReadToEnd(input, Array.MaxLength, out int length);
        ReadOnlySpan<byte> header = data.AsSpan(0, Math.Min(length, 512));
        if (PsdFormat.Info.Matches(header))
        {
            return ReadPsd(data, length, read, used);
        }

        if (OpenRasterFormat.Matches(header))
        {
            return OraReader.ReadLayers(data, length, read, used);
        }

        if (KritaFormat.Matches(header))
        {
            return KritaReader.ReadLayers(data, length, read, used);
        }

        if (PdnFormat.Matches(header))
        {
            return PdnReader.ReadLayers(input, data.AsMemory(0, length), read);
        }

        if (!XcfFormat.Matches(header))
        {
            throw new UnsupportedFormatException("The data is not a PSD, PSB, OpenRaster, Krita, XCF or Paint.NET file.");
        }

        using XcfSource source = XcfSource.Open(input, data, length);
        return XcfReader.ReadLayers(input, source, read);
    }

    private static LayeredDocument ReadPsd(byte[] data, int length, ReaderOptions options, EgamiContext context)
    {
        PsdDocument psd = PsdImage.ReadLayers(new MemoryStream(data, 0, length, writable: false), options, context);
        LayeredLayer[] layers = new LayeredLayer[psd.Layers.Count];
        for (int i = 0; i < layers.Length; i++)
        {
            PsdLayerImage source = psd.Layers[i];
            PsdLayer record = source.Info;
            LayeredLayerInfo info = new(record.Name, record.Opacity, record.BlendMode, record.BlendModeKey, record.IsVisible, KindOf(record))
            {
                IsClipped = record.IsClipped,
                IsPassThrough = record.BlendModeKey == "pass",
            };
            LayeredMask? mask = source.Mask is PsdMask m ? new LayeredMask(m.Pixels, m.Bounds, m.DefaultColor, m.IsDisabled) : null;
            layers[i] = new LayeredLayer(info, i, source.Pixels, source.X, source.Y, mask) { ParentIndex = source.ParentIndex };
        }

        bool stored = !psd.Metadata.Warnings.Any(w => w.Id == "Psd.NoComposite");
        Func<Raster?>? merged = stored
            ? () => Raster.Load(new MemoryStream(data, 0, length, writable: false), context, new PsdReaderOptions { Format = PsdFormat.Info, Composite = PsdComposite.Stored, Recovery = options.Recovery })
            : null;
        return new LayeredDocument(psd.Width, psd.Height, PsdFormat.Info, psd.Metadata, layers, context, merged, psd);
    }

    private static LayeredLayerKind KindOf(PsdLayer record) => record.Kind != PsdLayerKind.Layer
        ? LayeredLayerKind.Group
        : record.LayerType switch
        {
            PsdLayerType.Text => LayeredLayerKind.Text,
            PsdLayerType.Shape => LayeredLayerKind.Vector,
            PsdLayerType.Fill => LayeredLayerKind.Fill,
            PsdLayerType.Adjustment => LayeredLayerKind.Filter,
            _ => LayeredLayerKind.Layer,
        };
}
