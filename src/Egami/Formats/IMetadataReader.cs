using Egami.Metadata;

namespace Egami.Formats;

/// <summary>
/// A reader that can give an image's metadata without decoding a pixel, for <see cref="Raster.ReadMetadata(Stream, EgamiContext?, ReaderOptions?)"/>.
/// </summary>
internal interface IMetadataReader
{
    /// <summary>Returns what <see cref="IFormatReader.Read(EgamiInput, ReaderOptions)"/> would put in the metadata, pixel-derived values and gain maps aside.</summary>
    RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options);
}
