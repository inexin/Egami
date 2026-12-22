using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Metadata;

namespace Egami;

public abstract partial class Raster
{
    private const string ProvenanceNamespace = "http://purl.org/dc/terms/";

    /// <summary>
    /// Reads the C2PA manifest store (Content Credentials) of an image file, without decoding any pixel and without using the
    /// network. Nothing about it is verified: see <see cref="C2paManifestStore"/>.
    /// </summary>
    /// <remarks>
    /// The store is found in JPEG, PNG, TIFF and DNG, GIF, WebP, HEIF, HEIC, AVIF and JPEG XL files, and .c2pa sidecar data is
    /// read too. When a file has no store but its XMP names one elsewhere (<c>dcterms:provenance</c>), the result has that
    /// URI in <see cref="C2paManifestStore.RemoteUri"/>, no manifests and a <c>manifest.inaccessible</c> status.
    /// </remarks>
    /// <param name="stream">The file. It is read from its current position and left open.</param>
    /// <param name="context">The context whose limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The store, or <see langword="null"/> when the file has none where its format keeps it.</returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The stream cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read"/>
    /// </example>
    public static C2paManifestStore? ReadContentCredentials(Stream stream, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EgamiContext used = context ?? EgamiContext.Default;
        if (stream.CanSeek)
        {
            return ReadStore(stream, used);
        }

        using MemoryStream memory = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (memory.Length + read > used.Limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), used.Limits.MaxTotalBytes, memory.Length + read);
            }

            memory.Write(buffer, 0, read);
        }

        memory.Position = 0;
        return ReadStore(memory, used);
    }

    /// <summary>
    /// Reads the C2PA manifest store of an image file. When the file holds none, a sidecar file beside it is read:
    /// <paramref name="path"/> with <c>.c2pa</c> added, or with its extension replaced by it.
    /// See <see cref="ReadContentCredentials(Stream, EgamiContext?)"/>.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The store, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read"/>
    /// </example>
    public static C2paManifestStore? ReadContentCredentials(string path, EgamiContext? context = null)
    {
        C2paManifestStore? store;
        using (FileStream stream = OpenRead(path))
        {
            store = ReadContentCredentials(stream, context);
        }

        return OrSidecar(path, store, context);
    }

    /// <summary>Reads the C2PA manifest store of a file in memory. See <see cref="ReadContentCredentials(Stream, EgamiContext?)"/>.</summary>
    /// <param name="data">The file.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The store, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read"/>
    /// </example>
    public static C2paManifestStore? ReadContentCredentials(ReadOnlyMemory<byte> data, EgamiContext? context = null)
    {
        using MemoryStream stream = AsStream(data);
        return ReadContentCredentials(stream, context);
    }

    /// <summary>
    /// Reads the C2PA manifest store after reading the stream asynchronously. See
    /// <see cref="ReadContentCredentials(Stream, EgamiContext?)"/>.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The store, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The stream cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read-async"/>
    /// </example>
    public static Task<C2paManifestStore?> ReadContentCredentialsAsync(
        Stream stream, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EgamiContext used = context ?? EgamiContext.Default;
        return FormatPipeline.RunBufferedAsync(stream, used, s => ReadContentCredentials(s, used), cancellationToken);
    }

    /// <summary>Reads the C2PA manifest store of a file asynchronously. See <see cref="ReadContentCredentials(string, EgamiContext?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The store, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The store breaks <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The store is built to exhaust resources, such as by nesting too deeply.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read-async"/>
    /// </example>
    public static async Task<C2paManifestStore?> ReadContentCredentialsAsync(
        string path, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        C2paManifestStore? store;
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            store = await ReadContentCredentialsAsync(stream, context, cancellationToken).ConfigureAwait(false);
        }

        return OrSidecar(path, store, context);
    }

    private static C2paManifestStore? ReadStore(Stream stream, EgamiContext context)
    {
        long start = stream.Position;
        if (ContentCredentialsLocator.Find(stream, context.Limits) is { } found)
        {
            return ContentCredentialsParser.Read(found, context.Limits);
        }

        stream.Position = start;
        return RemoteUriOf(stream, context) is string uri ? ContentCredentialsParser.Remote(uri) : null;
    }

    private static string? RemoteUriOf(Stream stream, EgamiContext context)
    {
        try
        {
            XmpData? xmp = ReadMetadata(stream, context).XmpData;
            string? uri = xmp?.GetText(new XmpName(ProvenanceNamespace, "provenance"));
            return string.IsNullOrWhiteSpace(uri) || uri.StartsWith("self#jumbf", StringComparison.Ordinal) ? null : uri;
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException or NotSupportedException)
        {
            // The question is only what the file says about a remote store; a file that cannot be read says nothing (a TIFF
            // whose compression or samples no reader reads says NotSupportedException).
            return null;
        }
    }

    private static C2paManifestStore? OrSidecar(string path, C2paManifestStore? store, EgamiContext? context)
    {
        if (store is not null && store.Location != C2paStoreLocation.Remote)
        {
            return store;
        }

        SafetyLimits limits = (context ?? EgamiContext.Default).Limits;
        foreach (string candidate in (string[])[path + ".c2pa", Path.ChangeExtension(path, ".c2pa")])
        {
            FileInfo file = new(candidate);
            if (!file.Exists)
            {
                continue;
            }

            limits.CheckMetadataBytes(file.Length);
            C2paManifestStore sidecar = ContentCredentialsParser.Parse(File.ReadAllBytes(candidate), limits, C2paStoreLocation.Sidecar);
            sidecar.RemoteUri = store?.RemoteUri;
            return sidecar;
        }

        return store;
    }
}
