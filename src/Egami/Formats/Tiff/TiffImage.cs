using Egami.Pixels;

namespace Egami.Formats.Tiff;

/// <summary>
/// Reads and writes the bands of a multi-band TIFF, such as a GeoTIFF of several spectral bands, an elevation model of signed
/// samples or any page whose samples are data rather than color: one gray raster for each band, holding the values as stored.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
/// </example>
public static class TiffImage
{
    /// <summary>
    /// Reads one band, one sample of every pixel, of the page Load reads into a gray raster: the values as stored, not scaled, so a
    /// signed 16-bit -12 reads as -12.0 and an 8-bit 200 as 200.0. Floats are read as they are (64-bit ones narrowed to 32-bit);
    /// 32-bit integers above 2²⁴ in magnitude round to the nearest float. The raster carries the page's metadata, its
    /// <see cref="Metadata.GeoReference"/> and <see cref="TiffDetails"/> included, so saving it keeps its place.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="band">The band, 0 for the first (GDAL's band 1), up to <see cref="TiffDetails.BandCount"/> − 1.</param>
    /// <param name="options">The page to read (<see cref="TiffReaderOptions.Page"/>) and the general options; the region and minimum size are ignored.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The band's values. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The page has no band <paramref name="band"/>, or the file has no such page.</exception>
    /// <exception cref="NotSupportedException">The page's strips or tiles are JPEG, WebP or JPEG XL streams, subsampled YCbCr or SGILog, whose samples are not stored as values.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules, including data of another format.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
    /// </example>
    public static Raster<GrayF32> ReadBand(string path, int band, ReaderOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = File.OpenRead(path);
        return ReadBand(stream, band, options, context);
    }

    /// <summary>Reads one band from a stream; see <see cref="ReadBand(string, int, ReaderOptions?, EgamiContext?)"/>.</summary>
    /// <param name="stream">The file's data, from its start.</param>
    /// <param name="band">The band, 0 for the first (GDAL's band 1), up to <see cref="TiffDetails.BandCount"/> − 1.</param>
    /// <param name="options">The page to read (<see cref="TiffReaderOptions.Page"/>) and the general options; the region and minimum size are ignored.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The band's values. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The page has no band <paramref name="band"/>, or the file has no such page.</exception>
    /// <exception cref="NotSupportedException">The page's strips or tiles are JPEG, WebP or JPEG XL streams, subsampled YCbCr or SGILog, whose samples are not stored as values.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules, including data of another format.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
    /// </example>
    public static Raster<GrayF32> ReadBand(Stream stream, int band, ReaderOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(band);
        ReaderOptions read = (options ?? ReaderOptions.Default) with { Format = TiffFormat.Info };
        return FormatPipeline.Run(stream, context ?? EgamiContext.Default, read, (_, input) => TiffBands.Read(input, read, band), CancellationToken.None);
    }

    /// <summary>
    /// Checks whether a file is laid out as a Cloud Optimized GeoTIFF, as GDAL's validate_cloud_optimized_geotiff.py does: the
    /// image tiled; its overviews after it in the main chain of IFDs, each smaller than the one before; every IFD before the pixel
    /// data; the smallest overview's data first and the full image's last, each level's tiles in row order; and, where GDAL's
    /// structural metadata after the header declares them, each tile's byte count before it and its last 4 bytes after it. A
    /// file without that metadata, or larger than 512 pixels without overviews, gets a warning. Reads the IFDs and 8 bytes around
    /// each tile, never the pixels.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>The errors and warnings found; <see cref="CloudOptimizedCheck.IsCloudOptimized"/> when there are no errors.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The file is not TIFF, or its header or first IFD is damaged.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/MapImages.cs" region="map-cog"/>
    /// </example>
    public static CloudOptimizedCheck CheckCloudOptimized(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream stream = File.OpenRead(path);
        return CheckCloudOptimized(stream);
    }

    /// <summary>Checks whether a stream holds a Cloud Optimized GeoTIFF; see <see cref="CheckCloudOptimized(string)"/>.</summary>
    /// <param name="stream">The file's data, from its start.</param>
    /// <returns>The errors and warnings found; <see cref="CloudOptimizedCheck.IsCloudOptimized"/> when there are no errors.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="CorruptDataException">The data is not TIFF, or its header or first IFD is damaged.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/MapImages.cs" region="map-cog"/>
    /// </example>
    public static CloudOptimizedCheck CheckCloudOptimized(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ReaderOptions read = ReaderOptions.Default with { Format = TiffFormat.Info };
        return FormatPipeline.Run(stream, EgamiContext.Default, read, (_, input) =>
        {
            using TiffContainer image = TiffContainer.Open(input, read);
            return TiffCogCheck.Check(image);
        }, CancellationToken.None);
    }

    /// <summary>
    /// Writes gray rasters as the bands of one page: a gray (BlackIsZero) page of as many samples as there are bands, every one
    /// past the first an extra sample of unspecified meaning, as GDAL writes a multi-band GeoTIFF. Each value is stored as
    /// <paramref name="type"/> says, rounded to the nearest integer (halves away from zero) and clamped to the type's range for the
    /// integer types, NaN as 0. The first band's metadata gives the page's <see cref="Metadata.GeoReference"/> (with its no-data
    /// value and GDAL metadata), resolution and other tags.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="bands">The bands, in order, all the same size.</param>
    /// <param name="type">
    /// How the values are stored, or <see langword="null"/> for the first band's <see cref="TiffDetails"/> when it came from a TIFF of
    /// integer or float samples of 8, 16 or 32 bits, else <see cref="TiffBandType.Float32"/>.
    /// </param>
    /// <param name="options">
    /// The compression, predictor, tiles and layout, or <see langword="null"/> for the defaults. Compressions that keep values
    /// exactly are taken: none, LZW, Deflate, Zstandard, LZMA and PackBits.
    /// </param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="bands"/> is <see langword="null"/>, or holds <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="bands"/> is empty, holds more than 65,535 bands or bands of different sizes, or the options ask for a
    /// compression that does not keep values exactly.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined type.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
    /// </example>
    public static void WriteBands(string path, IReadOnlyList<Raster<GrayF32>> bands, TiffBandType? type = null, TiffWriterOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        TiffBands.Check(bands, type, options);
        using FileStream stream = File.Create(path);
        TiffBands.Write(stream, bands, type, options ?? TiffWriterOptions.Default, context ?? EgamiContext.Default);
    }

    /// <summary>Writes gray rasters as the bands of one page to a stream; see <see cref="WriteBands(string, IReadOnlyList{Raster{GrayF32}}, TiffBandType?, TiffWriterOptions?, EgamiContext?)"/>.</summary>
    /// <param name="stream">Where to write the file.</param>
    /// <param name="bands">The bands, in order, all the same size.</param>
    /// <param name="type">
    /// How the values are stored, or <see langword="null"/> for the first band's <see cref="TiffDetails"/> when it came from a TIFF of
    /// integer or float samples of 8, 16 or 32 bits, else <see cref="TiffBandType.Float32"/>.
    /// </param>
    /// <param name="options">
    /// The compression, predictor, tiles and layout, or <see langword="null"/> for the defaults. Compressions that keep values
    /// exactly are taken: none, LZW, Deflate, Zstandard, LZMA and PackBits.
    /// </param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="bands"/> is <see langword="null"/>, or holds <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="bands"/> is empty, holds more than 65,535 bands or bands of different sizes, or the options ask for a
    /// compression that does not keep values exactly.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a defined type.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
    /// </example>
    public static void WriteBands(Stream stream, IReadOnlyList<Raster<GrayF32>> bands, TiffBandType? type = null, TiffWriterOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        TiffBands.Check(bands, type, options);
        TiffBands.Write(stream, bands, type, options ?? TiffWriterOptions.Default, context ?? EgamiContext.Default);
    }
}

/// <summary>How <see cref="TiffImage.WriteBands(string, IReadOnlyList{Raster{GrayF32}}, TiffBandType?, TiffWriterOptions?, EgamiContext?)"/> stores each value.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Tiff.cs" region="tiff-bands"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "These are the stored types, by GDAL's and .NET's names.")]
public enum TiffBandType
{
    /// <summary>Unsigned 8-bit integers, 0 to 255 (GDAL's Byte).</summary>
    UInt8,

    /// <summary>Signed 8-bit integers, -128 to 127 (GDAL's Int8).</summary>
    Int8,

    /// <summary>Unsigned 16-bit integers, 0 to 65,535 (GDAL's UInt16).</summary>
    UInt16,

    /// <summary>Signed 16-bit integers, -32,768 to 32,767 (GDAL's Int16).</summary>
    Int16,

    /// <summary>Unsigned 32-bit integers, 0 to 4,294,967,295 (GDAL's UInt32).</summary>
    UInt32,

    /// <summary>Signed 32-bit integers, -2,147,483,648 to 2,147,483,647 (GDAL's Int32).</summary>
    Int32,

    /// <summary>32-bit IEEE floats, every value as it is (GDAL's Float32).</summary>
    Float32,
}
