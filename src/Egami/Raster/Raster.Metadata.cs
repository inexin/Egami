using Egami.Formats;
using Egami.Metadata;

namespace Egami;

public abstract partial class Raster
{
    /// <summary>
    /// Reads an image file's metadata without decoding any pixel: resolution, EXIF, XMP, IPTC, ICC profile, text and color tags.
    /// Details that only decoding finds, such as some formats' comments, may be missing.
    /// </summary>
    /// <param name="stream">The encoded image. It is read from its current position and left open.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>. Metadata is read whatever <see cref="ReaderOptions.ReadMetadata"/> says.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or its metadata cannot be read without decoding the image.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="read"/>
    /// </example>
    public static RasterMetadata ReadMetadata(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return ReadMetadata(stream, context ?? EgamiContext.Default, options ?? ReaderOptions.Default, CancellationToken.None);
    }

    /// <summary>Reads an image file's metadata without decoding any pixel. See <see cref="ReadMetadata(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or its metadata cannot be read without decoding the image.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="read"/>
    /// </example>
    public static RasterMetadata ReadMetadata(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        RasterMetadata metadata;
        using (FileStream stream = OpenRead(path))
        {
            metadata = ReadMetadata(stream, context, options);
        }

        WorldFileSidecar.Attach(path, metadata, context, options);
        return metadata;
    }

    /// <summary>Reads the metadata of an image in memory without decoding any pixel. See <see cref="ReadMetadata(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or its metadata cannot be read without decoding the image.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="read"/>
    /// </example>
    public static RasterMetadata ReadMetadata(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using MemoryStream stream = AsStream(data);
        return ReadMetadata(stream, context, options);
    }

    /// <summary>
    /// Reads an image's metadata after reading the stream asynchronously. See <see cref="ReadMetadata(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    /// <param name="stream">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or its metadata cannot be read without decoding the image.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="read-async"/>
    /// </example>
    public static Task<RasterMetadata> ReadMetadataAsync(Stream stream, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EgamiContext used = context ?? EgamiContext.Default;
        return FormatPipeline.RunBufferedAsync(stream, used, s => ReadMetadata(s, used, options ?? ReaderOptions.Default, cancellationToken), cancellationToken);
    }

    /// <summary>Reads an image file's metadata asynchronously. See <see cref="ReadMetadata(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or its metadata cannot be read without decoding the image.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="read-async"/>
    /// </example>
    public static async Task<RasterMetadata> ReadMetadataAsync(string path, EgamiContext? context = null, ReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            RasterMetadata metadata = await ReadMetadataAsync(stream, context, options, cancellationToken).ConfigureAwait(false);
            WorldFileSidecar.Attach(path, metadata, context, options);
            return metadata;
        }
    }

    /// <summary>
    /// Changes an image file's metadata without decoding or re-encoding its pixels. Blocks the edit leaves alone keep their exact
    /// bytes, and a block set to <see langword="null"/> or empty is removed. The result is written to a temporary file beside
    /// <paramref name="path"/>, which then replaces it in one step; when nothing changes, the file is left as it is. JPEG, PNG and APNG,
    /// WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and JPEG XL files can be edited; a block the format has no place for is reported in the result's warnings.
    /// </summary>
    /// <param name="path">The file to edit.</param>
    /// <param name="edit">Changes the metadata read from the file.</param>
    /// <param name="options">What may change, or <see langword="null"/> for everything.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What changed, the sizes before and after, and warnings.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or editing its metadata is not supported.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="InvalidOperationException">A block is too big for the format, such as an EXIF block over 64 KB in a JPEG.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="edit"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read or replaced.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="edit-file"/>
    /// </example>
    public static MetadataEditResult EditMetadata(string path, Action<RasterMetadata> edit, MetadataEditOptions? options = null, EgamiContext? context = null)
    {
        return MetadataEditor.EditFile(path, edit, options ?? new MetadataEditOptions(), context ?? EgamiContext.Default);
    }

    /// <summary>
    /// Copies an image from one stream to another with its metadata changed, without decoding or re-encoding its pixels. See
    /// <see cref="EditMetadata(string, Action{RasterMetadata}, MetadataEditOptions?, EgamiContext?)"/>. On an exception, discard what
    /// <paramref name="destination"/> received.
    /// </summary>
    /// <param name="source">The encoded image, read to its end.</param>
    /// <param name="destination">Where to write. It must not be the source.</param>
    /// <param name="edit">Changes the metadata read from the source.</param>
    /// <param name="options">What may change, or <see langword="null"/> for everything.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What changed, the sizes before and after, and warnings.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or editing its metadata is not supported.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="InvalidOperationException">A block is too big for the format, such as an EXIF block over 64 KB in a JPEG.</exception>
    /// <exception cref="ArgumentNullException">A stream or <paramref name="edit"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is <paramref name="source"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="edit-stream"/>
    /// </example>
    public static MetadataEditResult EditMetadata(Stream source, Stream destination, Action<RasterMetadata> edit, MetadataEditOptions? options = null, EgamiContext? context = null)
    {
        return MetadataEditor.Edit(source, destination, MetadataEditor.Apply(edit), options ?? new MetadataEditOptions(), context ?? EgamiContext.Default);
    }

    /// <summary>
    /// Copies an image from one stream to another with the metadata of <paramref name="metadata"/>, without decoding or
    /// re-encoding its pixels. Each block <see cref="MetadataEditOptions.Blocks"/> selects becomes what
    /// <paramref name="metadata"/> holds, so one it lacks is removed; the other blocks keep their bytes.
    /// </summary>
    /// <param name="source">The encoded image, read to its end.</param>
    /// <param name="destination">Where to write. It must not be the source.</param>
    /// <param name="metadata">The metadata to write. It is not changed.</param>
    /// <param name="options">What may change, or <see langword="null"/> for everything.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What changed, the sizes before and after, and warnings.</returns>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data, or editing its metadata is not supported.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a safety limit, such as the metadata size.</exception>
    /// <exception cref="InvalidOperationException">A block is too big for the format, such as an EXIF block over 64 KB in a JPEG.</exception>
    /// <exception cref="ArgumentNullException">A stream or <paramref name="metadata"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is <paramref name="source"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/MetadataEditing.cs" region="copy-metadata"/>
    /// </example>
    public static MetadataEditResult EditMetadata(Stream source, Stream destination, RasterMetadata metadata, MetadataEditOptions? options = null, EgamiContext? context = null)
    {
        return MetadataEditor.Edit(source, destination, MetadataEditor.Given(metadata), options ?? new MetadataEditOptions(), context ?? EgamiContext.Default);
    }

    private static RasterMetadata ReadMetadata(Stream stream, EgamiContext context, ReaderOptions options, CancellationToken cancellationToken)
    {
        ReaderOptions read = options.ReadMetadata ? options : options with { ReadMetadata = true };
        return FormatPipeline.Run(stream, context, read, (format, input) =>
        {
            if (format.Reader is not IMetadataReader reader)
            {
                throw new UnsupportedFormatException($"Reading {format.Name} metadata without decoding the image is not supported; load the image instead.");
            }

            RasterMetadata metadata = reader.ReadMetadata(input, read);
            metadata.FormatName = format.Name;
            return input.Watch(metadata);
        }, cancellationToken);
    }
}
