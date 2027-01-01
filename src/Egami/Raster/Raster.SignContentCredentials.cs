using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Metadata;

namespace Egami;

public abstract partial class Raster
{
    /// <summary>
    /// Signs an image file in place with Content Credentials (C2PA 2.5): a new manifest that records what was done to it,
    /// signed with your key, written into the file (JPEG, PNG, TIFF, DNG, GIF, WebP, JPEG XL, HEIF, HEIC and AVIF) or to a <c>.c2pa</c> sidecar beside it (any format, see
    /// <see cref="C2paSigningOptions.Sidecar"/>). No pixel is decoded or changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Content Credentials the file already holds are checked first and kept: the file becomes the new manifest's parent
    /// ingredient, with what the check found. Credentials whose signature or hash no longer matches, as after an edit that
    /// kept them, are kept and recorded as failures. <see cref="C2paSigningOptions.RequireValidParent"/> refuses them instead.
    /// </para>
    /// <para>
    /// Signing a file does not make its credentials trusted: the signer's certificate must chain to a trust anchor the
    /// viewer holds. Egami checks the certificate against the C2PA certificate profile and warns (<c>Signing.CredentialInvalid</c>)
    /// when it does not meet it, and warns (<c>Signing.NoTimeStamp</c>) that the signature has no time stamp. The key stays in
    /// your object or your service: Egami asks it to sign and nothing else.
    /// </para>
    /// <para>The file is replaced only once the new one is complete.</para>
    /// </remarks>
    /// <param name="path">The file. With <see cref="C2paSigningOptions.Sidecar"/> it is left as it is and <c>path.c2pa</c> is written.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/> for a file that was opened and saved again.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context whose limits and diagnostics apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The manifest holds something that cannot be written, such as an action called <c>c2pa.opened</c>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is in a format that cannot hold the store (or is a fragmented HEIF file) and <see cref="C2paSigningOptions.Sidecar"/> is not set.</exception>
    /// <exception cref="CorruptDataException">The file's Content Credentials cannot be read so as to keep them, or do not verify and <see cref="C2paSigningOptions.RequireValidParent"/> is set.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="InvalidOperationException">The manifest declares a new creation of a file that holds credentials, or the signature does not verify with the certificate (the key belongs to another one).</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return SignInPlaceAsync(path, signer, manifest, options, context, sync: true, null, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Signs an image file in place with Content Credentials, awaiting the signer and any revocation queries. See
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <remarks>The file itself is read and written synchronously: only the signer's callback and the queries are awaited.</remarks>
    /// <param name="path">The file.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing before the file is replaced.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is in a format that cannot hold the store (or is a fragmented HEIF file) and <see cref="C2paSigningOptions.Sidecar"/> is not set.</exception>
    /// <exception cref="CorruptDataException">The file's Content Credentials cannot be read so as to keep them.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
    /// </example>
    public static Task<C2paSigningResult> SignContentCredentialsAsync(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return SignInPlaceAsync(path, signer, manifest, options, context, sync: false, null, cancellationToken);
    }

    /// <summary>
    /// Signs an image file with Content Credentials and writes the result to another file, or with
    /// <see cref="C2paSigningOptions.Sidecar"/> writes the <c>.c2pa</c> sidecar to it. See
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="sourcePath">The file to sign. It is not changed.</param>
    /// <param name="destinationPath">The signed file, or the sidecar. It is replaced if it exists.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is in a format that cannot hold the store (or is a fragmented HEIF file) and <see cref="C2paSigningOptions.Sidecar"/> is not set.</exception>
    /// <exception cref="CorruptDataException">The file's Content Credentials cannot be read so as to keep them.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-streams"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        string sourcePath, string destinationPath, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        return SignToPathAsync(sourcePath, destinationPath, signer, manifest, options, context, sync: true, null, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    /// <summary>
    /// Signs an image file with Content Credentials and writes the result to another file, awaiting the signer. See
    /// <see cref="SignContentCredentials(string, string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="sourcePath">The file to sign.</param>
    /// <param name="destinationPath">The signed file, or the sidecar.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing before the destination is replaced.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-streams"/>
    /// </example>
    public static Task<C2paSigningResult> SignContentCredentialsAsync(
        string sourcePath, string destinationPath, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        return SignToPathAsync(sourcePath, destinationPath, signer, manifest, options, context, sync: false, null, cancellationToken);
    }

    /// <summary>
    /// Signs an image file in a stream with Content Credentials and writes the signed file to another stream, or with
    /// <see cref="C2paSigningOptions.Sidecar"/> the <c>.c2pa</c> sidecar. See
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="source">The file, from its current position. A stream that cannot seek is buffered. It is left open.</param>
    /// <param name="destination">Where the signed file, or the sidecar, is written. It is left open.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The file is in a format that cannot hold the store (or is a fragmented HEIF file) and <see cref="C2paSigningOptions.Sidecar"/> is not set.</exception>
    /// <exception cref="CorruptDataException">The file's Content Credentials cannot be read so as to keep them.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit of the context.</exception>
    /// <exception cref="IOException">A stream cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-streams"/>
    /// </example>
    public static C2paSigningResult SignContentCredentials(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return SignStreamsAsync(source, null, destination, signer, manifest, options, context, sync: true, CancellationToken.None)
            .GetAwaiter().GetResult().Result;
    }

    /// <summary>
    /// Signs an image file in a stream with Content Credentials, awaiting the signer. See
    /// <see cref="SignContentCredentials(Stream, Stream, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="destination">Where the signed file, or the sidecar, is written.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record, or <see langword="null"/>.</param>
    /// <param name="options">How to sign, or <see langword="null"/>.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the signing.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">A stream cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-streams"/>
    /// </example>
    public static async Task<C2paSigningResult> SignContentCredentialsAsync(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return (await SignStreamsAsync(source, null, destination, signer, manifest, options, context, sync: false, cancellationToken)
            .ConfigureAwait(false)).Result;
    }

    /// <summary>
    /// Adds an update manifest (C2PA 11.3.3) to the Content Credentials of a file, in place: a signed record of something that
    /// changed no pixel and no byte the file's hard binding covers, such as that the file was published
    /// (<see cref="C2paActionName.Published"/>) or that its metadata was edited (<see cref="C2paActionName.EditedMetadata"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The update manifest has no hard binding and no thumbnail, and the file's own credentials as its one parent ingredient. The store
    /// stays where it is in the file, and every byte outside it is unchanged, which is what keeps the earlier manifests valid: for
    /// that, the store has to keep its length. Sign the file with
    /// <see cref="C2paSigningOptions.UpdateRoom"/> to leave room for it. When the covered bytes would change, nothing is written
    /// and <see cref="InvalidOperationException"/> says why; sign a new standard manifest with
    /// <see cref="SignContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/> then.
    /// </para>
    /// <para>The file is replaced only once the new one is complete and has been checked.</para>
    /// </remarks>
    /// <param name="path">The file, which holds Content Credentials.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record: actions of <see cref="C2paActionName.EditedMetadata"/>, <see cref="C2paActionName.Published"/> or <see cref="C2paActionName.Redacted"/>, and custom assertions that are not bindings or thumbnails.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context whose limits and diagnostics apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The manifest holds what an update manifest may not (an action that changes content, an ingredient, a thumbnail), or the options ask for a sidecar.</exception>
    /// <exception cref="InvalidOperationException">The file holds no Content Credentials, or the update would change bytes that the hard binding covers.</exception>
    /// <exception cref="UnsupportedFormatException">The file is in a format that cannot hold the store.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="update"/>
    /// </example>
    public static C2paSigningResult UpdateContentCredentials(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return UpdateInPlaceAsync(path, signer, manifest, options, context, sync: true, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Adds an update manifest to the Content Credentials of a file in place, awaiting the signer and any queries. See
    /// <see cref="UpdateContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="path">The file, which holds Content Credentials.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the update before the file is replaced.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The manifest holds what an update manifest may not, or the options ask for a sidecar.</exception>
    /// <exception cref="InvalidOperationException">The file holds no Content Credentials, or the update would change bytes that the hard binding covers.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="update"/>
    /// </example>
    public static Task<C2paSigningResult> UpdateContentCredentialsAsync(
        string path, C2paSigner signer, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return UpdateInPlaceAsync(path, signer, manifest, options, context, sync: false, cancellationToken);
    }

    /// <summary>
    /// Adds an update manifest to the Content Credentials of a file in a stream and writes the result to another stream. See
    /// <see cref="UpdateContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="source">The file, from its current position. A stream that cannot seek is buffered. It is left open.</param>
    /// <param name="destination">Where the updated file is written. It is left open, and holds nothing of the file when the update is refused.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The manifest holds what an update manifest may not, or the options ask for a sidecar.</exception>
    /// <exception cref="InvalidOperationException">The file holds no Content Credentials, or the update would change bytes that the hard binding covers.</exception>
    /// <exception cref="IOException">A stream cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="update"/>
    /// </example>
    public static C2paSigningResult UpdateContentCredentials(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return SignFileAsync(source, null, null, destination, signer, manifest, options, context, sync: true, null, null, CancellationToken.None, update: true)
            .GetAwaiter().GetResult().Result;
    }

    /// <summary>
    /// Adds an update manifest to the Content Credentials of a file in a stream, awaiting the signer. See
    /// <see cref="UpdateContentCredentials(Stream, Stream, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>.
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="destination">Where the updated file is written.</param>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="manifest">What to record.</param>
    /// <param name="options">How to sign, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <returns>What was written and what the signing noticed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The manifest holds what an update manifest may not, or the options ask for a sidecar.</exception>
    /// <exception cref="InvalidOperationException">The file holds no Content Credentials, or the update would change bytes that the hard binding covers.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="IOException">A stream cannot be read or written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="update"/>
    /// </example>
    public static async Task<C2paSigningResult> UpdateContentCredentialsAsync(
        Stream source, Stream destination, C2paSigner signer, C2paManifestBuilder? manifest = null,
        C2paSigningOptions? options = null, EgamiContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return (await SignFileAsync(source, null, null, destination, signer, manifest, options, context, sync: false, null, null, cancellationToken, update: true)
            .ConfigureAwait(false)).Result;
    }

    // ---- the work --------------------------------------------------------------------------------------------------------------

    private static async Task<C2paSigningResult> UpdateInPlaceAsync(
        string path, C2paSigner signer, C2paManifestBuilder? manifest, C2paSigningOptions? options, EgamiContext? context, bool sync,
        CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        C2paSigningResult result;
        try
        {
            using FileStream source = OpenRead(path);
            using (FileStream destination = ReplacementFile.Create(temporary, full, 81920))
            {
                (result, _) = await SignFileAsync(
                    source, null, Path.GetFileName(path), destination, signer, manifest, options, context, sync, null, null, cancellationToken, update: true)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        // The source is closed: it is the file replaced.
        ReplaceWithTemporary(temporary, full);
        return result;
    }

    internal static async Task<C2paSigningResult> SignInPlaceAsync(
        string path, C2paSigner signer, C2paManifestBuilder? manifest, C2paSigningOptions? options, EgamiContext? context, bool sync,
        SigningFormat? format, CancellationToken cancellationToken)
    {
        bool sidecar = options?.Sidecar == true;
        return await SignToPathAsync(path, sidecar ? path + ".c2pa" : path, signer, manifest, options, context, sync, format, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<C2paSigningResult> SignToPathAsync(
        string sourcePath, string destinationPath, C2paSigner signer, C2paManifestBuilder? manifest, C2paSigningOptions? options,
        EgamiContext? context, bool sync, SigningFormat? format, CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(destinationPath);
        string temporary = TemporaryBeside(full);
        C2paSigningResult result;
        try
        {
            using FileStream source = OpenRead(sourcePath);
            using (FileStream destination = ReplacementFile.Create(temporary, full, 81920))
            {
                (result, _) = await SignFileAsync(
                    source, null, Path.GetFileName(sourcePath), destination, signer, manifest, options, context, sync, null, format, cancellationToken,
                    sidecarOf: sourcePath)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        // The source is closed: the destination may be the source itself.
        ReplaceWithTemporary(temporary, full);
        return options?.Sidecar == true ? result.WithSidecar(full) : result;
    }

    /// <summary>How a format other than the core's own is checked and written, for the packages that add one.</summary>
    internal sealed class SigningFormat
    {
        /// <summary>Gets the media type the parent ingredient records.</summary>
        internal required string MediaType { get; init; }

        /// <summary>Gets the check of the file's own credentials, with the stream at its start and left there.</summary>
        internal required Func<Stream, ContentCredentialsOptions, EgamiContext, bool, CancellationToken,
            ValueTask<(C2paVerification? Verification, ContentCredentialsLocator.Found? Found)>> Check
        { get; init; }

        /// <summary>Gets where a store goes in the file, given what the check found.</summary>
        internal required Func<Stream, long, long, ContentCredentialsLocator.Found?, StoreEmbedding?> Plan { get; init; }
    }

    /// <summary>Gives a stream that can seek: the stream itself, or what it held, read into memory within the context's limits.</summary>
    internal static MemoryStream? BufferedIfNeeded(Stream stream, EgamiContext context) => stream.CanSeek ? null : Buffered(stream, context);

    private static async Task<(C2paSigningResult Result, long Written)> SignStreamsAsync(
        Stream stream, string? name, Stream destination, C2paSigner? signer, C2paManifestBuilder? manifest, C2paSigningOptions? options,
        EgamiContext? context, bool sync, CancellationToken cancellationToken)
        => await SignFileAsync(stream, null, name, destination, signer, manifest, options, context, sync, null, null, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Signs the file in <paramref name="stream"/>. <paramref name="parent"/>, when given, is the file the credentials come from
    /// (the file before an edit that <paramref name="stream"/> holds the result of); <paramref name="format"/> replaces the core's
    /// own formats. <paramref name="pixels"/>, when given, is the raster <paramref name="stream"/> was encoded from: the claim
    /// thumbnail is made of it rather than of a decode of the file.
    /// </summary>
    internal static async Task<(C2paSigningResult Result, long Written)> SignFileAsync(
        Stream stream, Stream? parent, string? name, Stream destination, C2paSigner? signer, C2paManifestBuilder? manifest,
        C2paSigningOptions? options, EgamiContext? context, bool sync, Raster? pixels, SigningFormat? format, CancellationToken cancellationToken,
        bool update = false, string? sidecarOf = null)
    {
        ArgumentNullException.ThrowIfNull(signer);
        EgamiContext used = context ?? EgamiContext.Default;
        manifest ??= new C2paManifestBuilder();
        options ??= new C2paSigningOptions();
        if (update && options.Sidecar)
        {
            throw new ArgumentException("A sidecar holds no bytes that credentials bind to: sign it again rather than update it.", nameof(options));
        }

        ContentCredentialsOptions validation = options.Validation ?? new ContentCredentialsOptions();
        DateTimeOffset time = options.Time ?? DateTimeOffset.UtcNow;
        if ((options.TimeStampUrl is not null || options.StapleOcsp) && options.Http is null)
        {
            throw new ArgumentException("A time stamp authority or an OCSP responder is asked through the client in C2paSigningOptions.Http: nothing is fetched without one.", nameof(options));
        }

        if (options.TimeStampUrl is { IsAbsoluteUri: false } || options.TimeStampUrl is { Scheme: not ("http" or "https") })
        {
            throw new ArgumentException("The time stamp authority's address must be an http or https URL.", nameof(options));
        }

        if (options.RequireTimeStamp && options.TimeStampUrl is null)
        {
            throw new ArgumentException("A required time stamp needs an authority to ask: set C2paSigningOptions.TimeStampUrl.", nameof(options));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The layout reads the file in several places: a stream that cannot seek is held in memory.
        using MemoryStream? buffered = stream.CanSeek ? null : Buffered(stream, used);
        Stream source = buffered ?? stream;
        long start = source.Position;
        long length = source.Length - start;
        CheckTotal(length, used);

        Stream parentStream = parent ?? source;
        long parentStart = parentStream.Position;
        (C2paVerification? parentCheck, ContentCredentialsLocator.Found? found) = format is null
            ? await CheckAsync(parentStream, validation, used, sync, cancellationToken).ConfigureAwait(false)
            : await format.Check(parentStream, validation, used, sync, cancellationToken).ConfigureAwait(false);
        if (parent is not null && format is null)
        {
            // What the edited file still carries of its own, which the new store replaces.
            found = ContentCredentialsLocator.Find(source, used.Limits);
            source.Position = start;
        }

        StoreEmbedding? layout = null;
        if (!options.Sidecar)
        {
            layout = (format is null ? StoreEmbedding.Plan(source, start, length, found) : format.Plan(source, start, length, found))
                ?? throw new UnsupportedFormatException(
                    "Content Credentials are not written into this format. Sign it with a sidecar (C2paSigningOptions.Sidecar).");
        }

        // A.5.2: an update of a BMFF file adds a box with the update manifest and keeps the file's own store as it is.
        bool updateBox = update && layout is BmffEmbedding;
        string[] updateLabels = [];
        IReadOnlyList<ReadOnlyMemory<byte>> updateKept = [];
        if (updateBox)
        {
            ((BmffEmbedding)layout!).UseUpdateBox();
            if (found?.Update is { } earlier)
            {
                // The update box is written again: its own manifests, and the boxes it has to keep.
                C2paManifestStore previous = C2paManifestStore.Parse(earlier, used);
                updateLabels = [.. previous.Manifests.Select(m => m.Label)];
                updateKept = previous.KeptBoxes;
            }
        }

        RequireValid(options, parentCheck);

        if (update && parentCheck is not { Store.Manifests.Count: > 0 })
        {
            throw new InvalidOperationException("The file holds no Content Credentials to add an update manifest to.");
        }

        // A file whose credentials are in the sidecar beside it: signing it again keeps them as its parent's.
        if (sidecarOf is not null && found is null && options.Sidecar && parent is null && OrSidecar(sidecarOf, null, used) is { } beside)
        {
            parentStream.Position = parentStart;
            IReadOnlyList<C2paSignatureVerification> signatures = sync
                ? beside.VerifySignatures(validation)
                : await beside.VerifySignaturesAsync(validation, cancellationToken).ConfigureAwait(false);
            parentCheck = Verified(beside, signatures, null, parentStream, sidecarOf, validation, used);
            RequireValid(options, parentCheck);
        }

        parentStream.Position = parentStart;
        string? parentFormat = format?.MediaType ?? MediaTypeOf(parentStream, used);

        // 9.3: the identifiers the XMP of a file without Content Credentials gives it.
        string? parentXmpId = format is null && parentCheck is not { Store.Manifests.Count: > 0 } ? XmpIdOf(parentStream, used) : null;
        source.Position = start;
        string? sourceXmpId = format is null && parentCheck is not { Store.Manifests.Count: > 0 } ? XmpIdOf(source, used) : null;
        parentStream.Position = parentStart;
        source.Position = start;
        List<IngredientInput> ingredients = [];
        foreach (C2paIngredient ingredient in manifest.AllIngredients())
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] data = ingredient.Path is { } path ? ReadIngredient(path, used) : ingredient.Data.ToArray();
            CheckTotal(data.Length, used);
            using MemoryStream memory = new(data, writable: false);
            (C2paVerification? check, _) = await CheckAsync(memory, validation, used, sync, cancellationToken).ConfigureAwait(false);
            memory.Position = 0;
            string? mediaType = MediaTypeOf(memory, used);
            memory.Position = 0;
            ingredients.Add(new IngredientInput
            {
                Source = ingredient,
                Verification = check,
                MediaType = mediaType,
                InstanceId = check is { Store.Manifests.Count: > 0 } ? null : XmpIdOf(memory, used),
            });
        }

        source.Position = start;
        WarningList warnings = new();
        byte[]? claimThumbnail = null;
        byte[]? parentThumbnail = null;
        if (options.Thumbnails && !update)
        {
            cancellationToken.ThrowIfCancellationRequested();
            claimThumbnail = pixels is not null
                ? SigningThumbnails.FromRaster(pixels)
                : SigningThumbnails.FromStream(source, used, warnings, "the signed file");
            if (manifest.DigitalSourceType is null)
            {
                parentThumbnail = ReferenceEquals(parentStream, source) && pixels is null
                    ? claimThumbnail
                    : SigningThumbnails.FromStream(parentStream, used, warnings, "the parent");
            }
        }

        source.Position = start;
        SigningRequest request = new()
        {
            Source = source,
            Start = start,
            Length = length,
            Layout = layout,
            Parent = parentCheck,
            ParentFormat = parentFormat,
            ParentInstanceId = parentCheck is { Store.Manifests.Count: > 0 } || format is not null ? null : parentXmpId,
            InstanceId = parentCheck is { Store.Manifests.Count: > 0 } || format is not null ? null : sourceXmpId,
            ParentName = name,
            Ingredients = ingredients,
            Builder = manifest,
            Signer = signer,
            Options = options,
            Warnings = warnings,
            Time = time,
            ClaimThumbnail = claimThumbnail,
            ParentThumbnail = parentThumbnail,
            Update = update,
            TargetLength = update && !updateBox ? parentCheck!.Store.Data.Length : 0,
            UpdateBox = updateBox,
            UpdateLabels = updateLabels,
            UpdateKeptBoxes = updateKept,
        };
        ManifestSigner engine = new(request);
        if (options.StapleOcsp && options.TimeStampUrl is null)
        {
            // 10.3.2.6: revocation values go with a trusted time stamp, so without an authority to ask none are stored.
            warnings.Add("Signing.OcspNeedsTimeStamp", "No OCSP response was stapled: revocation values are stored only with a time stamp (C2PA 10.3.2.6), and the options name no time stamp authority.");
        }
        else if (options.StapleOcsp)
        {
            engine.SetRevocation(await SigningNetwork.StapleAsync(signer.Chain, options.Http!, warnings, sync, cancellationToken).ConfigureAwait(false));
        }

        // 13.5.2: a certificate with an AIA extension has its revocation information stored, which only the OCSP stapling does.
        if (!engine.HasRevocation && Certificate.TryRead(signer.Chain[0].ToArray()) is { OcspUrls.Count: > 0 } named
            && !options.StapleOcsp)
        {
            warnings.Add("Signing.NoRevocationValues", $"The certificate of {named.Subject} names an OCSP responder, but no revocation values are stored in the signature (C2PA 13.5.2): set StapleOcsp, with a time stamp authority.");
        }

        bool stampFailed = false;
        int reserve = options.ReservedSignatureBytes > 0 ? options.ReservedSignatureBytes : engine.DefaultReserve();
        byte[]? store = null;
        for (int attempts = 0; store is null; attempts++)
        {
            if (attempts == 4)
            {
                throw new InvalidOperationException("The signature does not fit the room that was reserved for it, however much is reserved.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            ManifestSigner.Attempt attempt = engine.Layout(reserve);
            byte[] signature = sync
                ? signer.Sign(attempt.ToBeSigned)
                : await signer.SignAsync(attempt.ToBeSigned, cancellationToken).ConfigureAwait(false);
            if (signature is null || signature.Length == 0)
            {
                throw new InvalidOperationException("The signer returned no signature.");
            }

            byte[] stamp = [];
            if (options.TimeStampUrl is { } authority && !stampFailed)
            {
                (byte[]? token, string? problem) = await SigningNetwork.TimeStampAsync(
                    options.Http!, authority, SigningNetwork.ImprintHash(signer.Algorithm), attempt.ToBeTimeStamped(signature), validation, sync,
                    cancellationToken).ConfigureAwait(false);
                if (token is not null)
                {
                    stamp = ManifestSigner.TimeStampEntry(token);
                }
                else if (options.RequireTimeStamp)
                {
                    throw new InvalidOperationException("The time stamp that was required could not be had. " + problem);
                }
                else
                {
                    stampFailed = true;
                    warnings.Add("Signing.TimeStampFailed", "No time stamp was added to the signature. " + problem);
                    engine.WarnOfNoTimeStamp();
                    if (engine.HasRevocation)
                    {
                        // 10.3.2.6: stapled revocation values need a trusted time stamp after them; without one they are left out.
                        engine.SetRevocation([]);
                        warnings.Add("Signing.OcspDropped", "The OCSP responses are not stored: they need the time stamp that could not be had (C2PA 10.3.2.6).");
                    }
                }
            }

            store = attempt.Finish(signature, stamp, out reserve);
        }

        if (layout is null)
        {
            destination.Write(store);
        }
        else if (update)
        {
            await WriteUpdateAsync(layout, source, start, destination, store, parentCheck!, validation, used, sync, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            layout.Write(source, start, destination, store);
        }

        destination.Flush();
        if (used.Diagnostics is Action<EgamiDiagnostic> handler)
        {
            warnings.Bind(handler);
            warnings.Flush();
        }

        C2paSigningResult result = new(
            engine.ManifestLabel, parentCheck?.State, parentCheck?.Status ?? [], [.. warnings], store.Length, null);
        return (result, store.Length);
    }

    /// <summary>Encodes with <paramref name="encode"/> into memory, then signs the file as <paramref name="signing"/> says and writes it to <paramref name="destination"/>.</summary>
    /// <remarks><paramref name="pixels"/>, when given, is what the claim thumbnail is made of (the first image of several).</remarks>
    internal static async Task SaveSignedAsync(
        Raster? pixels, EgamiContext context, Stream destination, C2paSaveSigning signing, Func<Stream, Task> encode, bool sync,
        CancellationToken cancellationToken)
    {
        C2paSigningOptions options = signing.Options ?? new C2paSigningOptions();
        if (options.Sidecar)
        {
            throw new ArgumentException("The store of a file that is signed as it is saved goes in the file: a sidecar is not written.", nameof(signing));
        }

        if (signing.ParentPath is null && signing.ParentStream is null && signing.Manifest?.DigitalSourceType is null)
        {
            throw new ArgumentException("A file that is signed as it is saved either names the file it was made from, or declares a new creation with the manifest's DigitalSourceType.", nameof(signing));
        }

        using MemoryStream encoded = new();
        await encode(encoded).ConfigureAwait(false);
        encoded.Position = 0;
        FileStream? parentFile = signing.ParentPath is { } path ? OpenRead(path) : null;
        using MemoryStream? held = signing.ParentStream is { } given ? BufferedIfNeeded(given, context) : null;
        try
        {
            Stream? parent = parentFile ?? held ?? signing.ParentStream;
            long parentPosition = parent?.Position ?? 0;
            string? name = signing.ParentPath is { } named ? Path.GetFileName(named) : null;
            await SignFileAsync(
                encoded, parent, name, destination, signing.Signer, signing.Manifest, options, context, sync, pixels, null, cancellationToken)
                .ConfigureAwait(false);
            if (parent is not null && parent.CanSeek)
            {
                parent.Position = parentPosition;
            }
        }
        finally
        {
            parentFile?.Dispose();
        }
    }

    // 11.3.3: an update leaves every byte that the hard binding covers as it was. The file is made, and checked, before it is written.
    private static async Task WriteUpdateAsync(
        StoreEmbedding layout, Stream source, long start, Stream destination, byte[] store, C2paVerification before,
        ContentCredentialsOptions validation, EgamiContext context, bool sync, CancellationToken cancellationToken)
    {
        using MemoryStream made = new();
        layout.Write(source, start, made, store);
        made.Position = 0;
        (C2paVerification? after, _) = await CheckAsync(made, validation, context, sync, cancellationToken).ConfigureAwait(false);
        static bool IsBinding(C2paStatus s) => s.Kind == C2paStatusKind.Failure && s.Code.Contains("Hash.", StringComparison.Ordinal);
        C2paStatus? broken = after?.Status.FirstOrDefault(s => IsBinding(s) && !before.Status.Any(b => b.Code == s.Code && b.Uri == s.Uri));
        if (after is null || broken is not null)
        {
            throw new InvalidOperationException(
                "The update would change bytes that the file's hard binding covers" + (broken is null ? "." : $" ({broken.Code}: {broken.Explanation})")
                + " Sign with C2paSigningOptions.UpdateRoom to leave room for updates, or sign a new standard manifest instead.");
        }

        made.Position = 0;
        made.CopyTo(destination);
    }

    // RequireValidParent, held to wherever the parent's check came from: the file's own store or the sidecar beside it.
    private static void RequireValid(C2paSigningOptions options, C2paVerification? parent)
    {
        if (options.RequireValidParent && parent is { IsAssetValid: false })
        {
            throw new CorruptDataException("C2PA", 0, "The file's Content Credentials do not verify, and the options refuse to sign a file like that.");
        }
    }

    // The file's own Content Credentials as the check finds them, and where it found them.
    private static async ValueTask<(C2paVerification? Verification, ContentCredentialsLocator.Found? Found)> CheckAsync(
        Stream stream, ContentCredentialsOptions options, EgamiContext context, bool sync, CancellationToken cancellationToken)
    {
        long start = stream.Position;
        (C2paManifestStore? store, ContentCredentialsLocator.Found? found) = Locate(stream, null, context);
        if (store is null)
        {
            return (null, found);
        }

        IReadOnlyList<C2paSignatureVerification> signatures = sync
            ? store.VerifySignatures(options)
            : await store.VerifySignaturesAsync(options, cancellationToken).ConfigureAwait(false);
        C2paVerification verification = Verified(store, signatures, found, stream, null, options, context);
        stream.Position = start;
        return (verification, found);
    }

    private static string? MediaTypeOf(Stream stream, EgamiContext context)
    {
        long start = stream.Position;
        try
        {
            // The brand of an ISO base media file names it: probing reads such a file whole, which signing has no need for.
            Span<byte> head = stackalloc byte[12];
            if (stream.Read(head) == 12 && head[4..8].SequenceEqual("ftyp"u8))
            {
                ReadOnlySpan<byte> brand = head[8..];
                if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
                {
                    return "image/avif";
                }

                if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("heim"u8)
                    || brand.SequenceEqual("heis"u8) || brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("hevx"u8))
                {
                    return "image/heic";
                }
            }

            stream.Position = start;
            return RegisteredMediaType(Probe(stream, context).Format.MimeTypes);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException)
        {
            // Probing reads a TIFF's description of its pixels, and says NotSupportedException for one it does not read.
            return null;
        }
        finally
        {
            stream.Position = start;
        }
    }

    // 9.3: xmpMM:InstanceID of the file's XMP, or failing that xmpMM:DocumentID; null when it has no XMP or is not read without decoding.
    private static string? XmpIdOf(Stream stream, EgamiContext context)
    {
        long start = stream.Position;
        try
        {
            XmpData? xmp = ReadMetadata(stream, context, ReaderOptions.Default, CancellationToken.None).XmpData;
            string? id = xmp?.GetText(new XmpName(XmpNamespaces.XmpMediaManagement, "InstanceID"));
            id ??= xmp?.GetText(new XmpName(XmpNamespaces.XmpMediaManagement, "DocumentID"));
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
        finally
        {
            stream.Position = start;
        }
    }

    // The media types of the formats Egami reads that the IANA registry lists (16.5.5 wants the IANA media type, not an x- name).
    private static readonly HashSet<string> RegisteredTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/dicom", "application/fits", "application/postscript",
        "application/vnd.oasis.opendocument.graphics", "application/vnd.oasis.opendocument.graphics-template",
        "image/avif", "image/bmp", "image/cgm", "image/emf", "image/fits", "image/g3fax", "image/gif", "image/heic",
        "image/heic-sequence", "image/heif", "image/heif-sequence", "image/j2c", "image/jls", "image/jp2", "image/jpeg",
        "image/jph", "image/jphc", "image/jpx", "image/jxl", "image/jxr", "image/ktx", "image/ktx2", "image/png",
        "image/svg+xml", "image/tiff", "image/vnd.adobe.photoshop", "image/vnd.djvu", "image/vnd.microsoft.icon",
        "image/vnd.radiance", "image/vnd.wap.wbmp", "image/vnd.zbrush.pcx", "image/webp", "image/wmf", "image/x-emf",
        "image/x-wmf", "video/lottie+json",
    };

    // The first of a format's media types that is registered, or null for a format that has none (EXR, TGA, PNM, QOI, DDS,
    // raw camera files and others): an ingredient with no registered type records none rather than an invented one.
    internal static string? RegisteredMediaType(IReadOnlyList<string> types)
    {
        foreach (string type in types)
        {
            if (RegisteredTypes.Contains(type))
            {
                return type;
            }
        }

        return null;
    }

    private static byte[] ReadIngredient(string path, EgamiContext context)
    {
        using FileStream file = OpenRead(path);
        CheckTotal(file.Length, context);
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }
}
