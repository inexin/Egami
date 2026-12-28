using Egami.ContentCredentials;
using Egami.Formats;

namespace Egami;

public abstract partial class Raster
{
    /// <summary>
    /// Validates the C2PA manifest store (Content Credentials) of an image file against the file (C2PA 2.5, clause 14): the
    /// signatures and trust of every manifest, the assertions and ingredients, and the hard binding to the content. No pixel
    /// is decoded, and the content check reads only the bytes the hard binding covers.
    /// </summary>
    /// <remarks>
    /// Nothing is fetched except revocation responses, and those only when
    /// <see cref="ContentCredentialsOptions.Http"/> is set. Without trust anchors in <paramref name="options"/> no signer is
    /// trusted. A file whose store is elsewhere (<c>dcterms:provenance</c>) gets a <c>manifest.inaccessible</c> status. When
    /// the stream is itself a <c>.c2pa</c> sidecar there is no content to check, other than the files of a collection hash.
    /// </remarks>
    /// <param name="stream">The file. It is read from its current position and left open; a stream that cannot seek is buffered.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context whose limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The result, or <see langword="null"/> when the file has no Content Credentials.</returns>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="CorruptDataException">The store or the file is built to exhaust resources.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The stream cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
    /// </example>
    public static C2paVerification? VerifyContentCredentials(
        Stream stream, ContentCredentialsOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EgamiContext used = context ?? EgamiContext.Default;
        using MemoryStream? buffered = stream.CanSeek ? null : Buffered(stream, used);
        return Verify(buffered ?? stream, path: null, options ?? new ContentCredentialsOptions(), used);
    }

    /// <summary>
    /// Validates the Content Credentials of an image file, or of the <c>.c2pa</c> sidecar beside it when the file holds none.
    /// The files of a collection hash are looked for beside it, and a file verified through its sidecar has to be one of
    /// them. See
    /// <see cref="VerifyContentCredentials(Stream, ContentCredentialsOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The result, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="CorruptDataException">The store or the file is built to exhaust resources.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
    /// </example>
    public static C2paVerification? VerifyContentCredentials(
        string path, ContentCredentialsOptions? options = null, EgamiContext? context = null)
    {
        using FileStream stream = OpenRead(path);
        return Verify(stream, path, options ?? new ContentCredentialsOptions(), context ?? EgamiContext.Default);
    }

    /// <summary>Validates the Content Credentials of a file in memory. See
    /// <see cref="VerifyContentCredentials(Stream, ContentCredentialsOptions?, EgamiContext?)"/>.</summary>
    /// <param name="data">The file.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The result, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="CorruptDataException">The store or the file is built to exhaust resources.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
    /// </example>
    public static C2paVerification? VerifyContentCredentials(
        ReadOnlyMemory<byte> data, ContentCredentialsOptions? options = null, EgamiContext? context = null)
    {
        using MemoryStream stream = AsStream(data);
        return VerifyContentCredentials(stream, options, context);
    }

    /// <summary>
    /// Validates the Content Credentials of a file after reading the stream asynchronously; revocation queries do not block.
    /// See <see cref="VerifyContentCredentials(Stream, ContentCredentialsOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and the queries.</param>
    /// <returns>The result, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="CorruptDataException">The store or the file is built to exhaust resources.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The stream cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
    /// </example>
    public static async Task<C2paVerification?> VerifyContentCredentialsAsync(
        Stream stream, ContentCredentialsOptions? options = null, EgamiContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EgamiContext used = context ?? EgamiContext.Default;
        using MemoryStream memory = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            CheckTotal(memory.Length + read, used);
            memory.Write(buffer, 0, read);
        }

        memory.Position = 0;
        return await VerifyAsync(memory, null, options ?? new ContentCredentialsOptions(), used, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Validates the Content Credentials of a file asynchronously. See
    /// <see cref="VerifyContentCredentials(string, ContentCredentialsOptions?, EgamiContext?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels reading and the queries.</param>
    /// <returns>The result, or <see langword="null"/>.</returns>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="CorruptDataException">The store or the file is built to exhaust resources.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
    /// </example>
    public static async Task<C2paVerification?> VerifyContentCredentialsAsync(
        string path, ContentCredentialsOptions? options = null, EgamiContext? context = null,
        CancellationToken cancellationToken = default)
    {
        FileStream stream = OpenRead(path, async: true);
        await using (stream.ConfigureAwait(false))
        {
            return await VerifyAsync(
                stream, path, options ?? new ContentCredentialsOptions(), context ?? EgamiContext.Default, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static void CheckTotal(long bytes, EgamiContext context)
    {
        if (bytes > context.Limits.MaxTotalBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, bytes);
        }
    }

    private static MemoryStream Buffered(Stream stream, EgamiContext context)
    {
        MemoryStream memory = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            CheckTotal(memory.Length + read, context);
            memory.Write(buffer, 0, read);
        }

        memory.Position = 0;
        return memory;
    }

    // The store of a file, and where the file carries it.
    private static (C2paManifestStore? Store, ContentCredentialsLocator.Found? Found) Locate(
        Stream stream, string? path, EgamiContext context)
    {
        long start = stream.Position;
        ContentCredentialsLocator.Found? found = ContentCredentialsLocator.Find(stream, context.Limits);
        C2paManifestStore? store = null;
        if (found is { } here)
        {
            store = ContentCredentialsParser.Read(here, context.Limits);
        }
        else
        {
            stream.Position = start;
            if (RemoteUriOf(stream, context) is string uri)
            {
                store = ContentCredentialsParser.Remote(uri);
            }
        }

        stream.Position = start;
        return (path is null ? store : OrSidecar(path, store, context), found);
    }

    private static C2paVerification? Verify(Stream stream, string? path, ContentCredentialsOptions options, EgamiContext context)
    {
        (C2paManifestStore? store, ContentCredentialsLocator.Found? found) = Locate(stream, path, context);
        return store is null ? null : Verified(store, store.VerifySignatures(options), found, stream, path, options, context);
    }

    private static async Task<C2paVerification?> VerifyAsync(
        Stream stream, string? path, ContentCredentialsOptions options, EgamiContext context, CancellationToken cancellationToken)
    {
        (C2paManifestStore? store, ContentCredentialsLocator.Found? found) = Locate(stream, path, context);
        if (store is null)
        {
            return null;
        }

        IReadOnlyList<C2paSignatureVerification> signatures =
            await store.VerifySignaturesAsync(options, cancellationToken).ConfigureAwait(false);
        return Verified(store, signatures, found, stream, path, options, context);
    }

    private static C2paVerification Verified(
        C2paManifestStore store, IReadOnlyList<C2paSignatureVerification> signatures, ContentCredentialsLocator.Found? found,
        Stream stream, string? path, ContentCredentialsOptions options, EgamiContext context)
    {
        string? directory = path is null ? null : Path.GetDirectoryName(Path.GetFullPath(path));
        return ContentVerifier.Verify(store, signatures, stream, found, directory, context.Limits, options.Time ?? DateTimeOffset.UtcNow);
    }
}
