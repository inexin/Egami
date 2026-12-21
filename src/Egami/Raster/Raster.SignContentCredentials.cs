using Egami.ContentCredentials;
using Egami.Formats;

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

    // ---- the work --------------------------------------------------------------------------------------------------------------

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
        string temporary = Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        C2paSigningResult result;
        try
        {
            using FileStream source = OpenRead(sourcePath);
            using (FileStream destination = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920))
            {
                (result, _) = await SignFileAsync(
                    source, null, Path.GetFileName(sourcePath), destination, signer, manifest, options, context, sync, null, format, cancellationToken)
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
        if (File.Exists(full))
        {
            File.Replace(temporary, full, null);
        }
        else
        {
            File.Move(temporary, full);
        }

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
        C2paSigningOptions? options, EgamiContext? context, bool sync, Raster? pixels, SigningFormat? format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(signer);
        EgamiContext used = context ?? EgamiContext.Default;
        manifest ??= new C2paManifestBuilder();
        options ??= new C2paSigningOptions();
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

        if (options.RequireValidParent && parentCheck is { IsAssetValid: false })
        {
            throw new CorruptDataException("C2PA", 0, "The file's Content Credentials do not verify, and the options refuse to sign a file like that.");
        }

        parentStream.Position = parentStart;
        string? parentFormat = format?.MediaType ?? MediaTypeOf(parentStream, used);
        List<IngredientInput> ingredients = [];
        foreach (C2paIngredient ingredient in manifest.AllIngredients())
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] data = ingredient.Path is { } path ? ReadIngredient(path, used) : ingredient.Data.ToArray();
            CheckTotal(data.Length, used);
            using MemoryStream memory = new(data, writable: false);
            (C2paVerification? check, _) = await CheckAsync(memory, validation, used, sync, cancellationToken).ConfigureAwait(false);
            memory.Position = 0;
            ingredients.Add(new IngredientInput { Source = ingredient, Verification = check, MediaType = MediaTypeOf(memory, used) });
        }

        source.Position = start;
        WarningList warnings = new();
        byte[]? claimThumbnail = null;
        byte[]? parentThumbnail = null;
        if (options.Thumbnails)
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
            ParentName = name,
            Ingredients = ingredients,
            Builder = manifest,
            Signer = signer,
            Options = options,
            Warnings = warnings,
            Time = time,
            ClaimThumbnail = claimThumbnail,
            ParentThumbnail = parentThumbnail,
        };
        ManifestSigner engine = new(request);
        if (options.StapleOcsp)
        {
            engine.SetRevocation(await SigningNetwork.StapleAsync(signer.Chain, options.Http!, warnings, sync, cancellationToken).ConfigureAwait(false));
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
                }
            }

            store = attempt.Finish(signature, stamp, out reserve);
        }

        if (layout is null)
        {
            destination.Write(store);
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
            return Probe(stream, context).Format.MimeTypes is [string first, ..] ? first : null;
        }
        catch (EgamiException)
        {
            return null;
        }
        finally
        {
            stream.Position = start;
        }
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
