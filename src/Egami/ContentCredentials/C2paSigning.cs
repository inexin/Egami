namespace Egami.ContentCredentials;

/// <summary>How a file is signed with Content Credentials.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-sidecar"/>
/// </example>
public sealed class C2paSigningOptions
{
    /// <summary>
    /// Gets whether to leave the file as it is and write the manifest store to a <c>.c2pa</c> file beside it instead (C2PA
    /// 11.8), with a hash over the whole file. Any file format can be signed this way. For a path the sidecar is the path with
    /// <c>.c2pa</c> added; for a stream it is what is written to the destination.
    /// </summary>
    public bool Sidecar { get; init; }

    /// <summary>
    /// Gets whether to refuse a file whose Content Credentials do not verify. By default such a file is signed and its
    /// failures are recorded in the new manifest's parent ingredient (C2PA 16.5.13.4) and reported as a warning.
    /// </summary>
    public bool RequireValidParent { get; init; }

    /// <summary>
    /// Gets what the parent's Content Credentials are checked against: trust anchors, the time, and the client for revocation
    /// queries. <see langword="null"/> trusts nobody, so the parent's state is at most <see cref="C2paValidationState.Valid"/>.
    /// </summary>
    public ContentCredentialsOptions? Validation { get; init; }

    /// <summary>Gets the time of signing, which the claimed time of signing and the check of the signing certificate use, or <see langword="null"/> for the current time.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>
    /// Gets whether to add the claimed time of signing (<c>iat</c>, C2PA 12.3.4) to the signature. Without a time stamp
    /// authority it is the only time the manifest carries, and it is not trusted: it is the claim generator's word.
    /// </summary>
    public bool ClaimedTime { get; init; } = true;

    /// <summary>
    /// Gets the number of bytes to reserve for the signature while the manifest's place in the file is worked out
    /// (C2PA 11.7.2), or 0 for the room the signer's signature and chain need plus a little. A signer that signs elsewhere
    /// may need more: when the signature does not fit, the signing is repeated with twice the room.
    /// </summary>
    public int ReservedSignatureBytes { get; init; }

    /// <summary>
    /// Gets the client that signing fetches with, or <see langword="null"/> (the default) to fetch nothing. It is used for
    /// <see cref="TimeStampUrl"/> and <see cref="StapleOcsp"/> and for nothing else: a request tells the server that a file is
    /// being signed, and an OCSP request which certificate signs it. A request, with the reading of its answer, is held to the
    /// client's <see cref="HttpClient.Timeout"/>, or to 100 seconds (the default of <see cref="HttpClient"/>) when that is
    /// <see cref="Timeout.InfiniteTimeSpan"/>: an authority that stalls costs a warning (<see cref="RequireTimeStamp"/>: a
    /// refusal) once the time is up, never a hang.
    /// </summary>
    public HttpClient? Http { get; init; }

    /// <summary>
    /// Gets the address of an RFC 3161 time stamping authority, or <see langword="null"/> (the default) for no time stamp. A
    /// time stamp of the signature (C2PA 10.3.2.5, <c>sigTst2</c>) lets the manifest keep verifying after the signing
    /// certificate expires. The request carries a hash of the signature and nothing of the file. Needs <see cref="Http"/>.
    /// </summary>
    public Uri? TimeStampUrl { get; init; }

    /// <summary>
    /// Gets whether to refuse to sign when <see cref="TimeStampUrl"/> gives no valid time stamp. By default the file is signed
    /// without one and the result says so (<c>Signing.TimeStampFailed</c>, <c>Signing.NoTimeStamp</c>). Signing with it set and no <see cref="TimeStampUrl"/> throws
    /// <see cref="ArgumentException"/>.
    /// </summary>
    public bool RequireTimeStamp { get; init; }

    /// <summary>
    /// Gets whether to ask the OCSP responder of the signing certificate, and of each intermediate authority in the chain, that
    /// names one, and store the responses in the signature (C2PA 13.5.2, <c>rVals</c>), so that a validator can check
    /// revocation offline. Certificate revocation lists are never used. A responder that fails is reported
    /// (<c>Signing.OcspFailed</c>). Needs <see cref="Http"/> and <see cref="TimeStampUrl"/>: revocation values are kept only with a
    /// time stamp (C2PA 10.3.2.6), so without one nothing is asked (<c>Signing.OcspNeedsTimeStamp</c>), and when the time stamp
    /// cannot be had the responses are left out again (<c>Signing.OcspDropped</c>).
    /// </summary>
    public bool StapleOcsp { get; init; }

    /// <summary>
    /// Gets whether to add thumbnails to the manifest (C2PA 16.6.1): a JPEG of the signed file, at most 1024 pixels on its long
    /// side at quality 80, as <c>c2pa.thumbnail.claim</c>, and one of the file it was made from as the thumbnail of the parent
    /// ingredient, <c>c2pa.thumbnail.ingredient</c>. Off by default: the file is decoded once for each thumbnail (when signing
    /// as part of saving a raster, the raster is used and the signed file is not decoded). A file that cannot be decoded gets no
    /// thumbnail and the result says so (<c>Signing.ThumbnailFailed</c>).
    /// </summary>
    public bool Thumbnails { get; init; }

    /// <summary>
    /// Gets how many bytes of padding to leave inside the store, so that <see cref="Raster.UpdateContentCredentials(string, C2paSigner, C2paManifestBuilder?, C2paSigningOptions?, EgamiContext?)"/>
    /// can later add an update manifest without changing the length of the store (and so without moving a byte that the hard
    /// binding covers). It does not apply to an ISO base media file (AVIF, HEIC): its update manifest goes in a box of its own at
    /// the end of the file (C2PA A.5.2). Defaults to 0: the store is as small as it can be. About 10000 bytes hold an update manifest that
    /// records one action, signed with an ES256 key and a one-certificate chain (it takes about 9000); a longer chain, a bigger
    /// key or a time stamp need more.
    /// </summary>
    public int UpdateRoom { get; init; }
}

/// <summary>What signing a file did.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
/// </example>
public sealed class C2paSigningResult
{
    internal C2paSigningResult(
        string label, C2paValidationState? parentState, IReadOnlyList<C2paStatus> parentStatus, IReadOnlyList<EgamiDiagnostic> warnings,
        long storeLength, string? sidecarPath)
    {
        ManifestLabel = label;
        ParentState = parentState;
        ParentStatus = parentStatus;
        Warnings = warnings;
        StoreLength = storeLength;
        SidecarPath = sidecarPath;
    }

    internal C2paSigningResult WithSidecar(string path) => new(ManifestLabel, ParentState, ParentStatus, Warnings, StoreLength, path);

    /// <summary>Gets the label of the new manifest, <c>urn:c2pa:</c> and a random UUID.</summary>
    public string ManifestLabel { get; }

    /// <summary>Gets how far the file's own Content Credentials could be relied on before signing, or <see langword="null"/> when it had none.</summary>
    public C2paValidationState? ParentState { get; }

    /// <summary>Gets the statuses the check of the file's Content Credentials found, which the new manifest records.</summary>
    public IReadOnlyList<C2paStatus> ParentStatus { get; }

    /// <summary>
    /// Gets what the signing noticed: <c>Signing.NoTimeStamp</c> when the signature has no time stamp and stops verifying when the signing
    /// certificate expires (with <see cref="C2paSigningOptions.TimeStampUrl"/> only when the authority gave none, and then
    /// <c>Signing.TimeStampFailed</c> says why), <c>Signing.ThumbnailFailed</c>, <c>Signing.OcspFailed</c>, <c>Signing.OcspSkipped</c>, <c>Signing.OcspNeedsTimeStamp</c>, <c>Signing.OcspDropped</c> and <c>Signing.CertificateRevoked</c>
    /// for <see cref="C2paSigningOptions.StapleOcsp"/>, <c>Signing.NoRevocationValues</c> when a certificate with an OCSP address was signed
    /// without revocation values (C2PA 13.5.2), <c>Signing.CredentialInvalid</c> when the certificate would not verify (C2PA 12.3.5), and
    /// <c>Signing.ParentInvalid</c> when the file's own Content Credentials did not verify.
    /// </summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings { get; }

    /// <summary>Gets the size in bytes of the manifest store written.</summary>
    public long StoreLength { get; }

    /// <summary>Gets the path of the sidecar file written, when signing a path with <see cref="C2paSigningOptions.Sidecar"/>.</summary>
    public string? SidecarPath { get; }
}

/// <summary>
/// Signs a file with Content Credentials as it is saved: a raster that was edited is written already signed, with a manifest
/// that opens the file it came from (<c>c2pa.opened</c>, the parent ingredient) and records what you say you did. See
/// <see cref="Formats.WriterOptions.ContentCredentials"/>.
/// </summary>
/// <remarks>
/// The raster is encoded once, as it would be without signing, and the credentials are added to the encoded file without
/// decoding it again; with <see cref="C2paSigningOptions.Thumbnails"/>, the raster itself is the picture the claim thumbnail is
/// made of. The format has to be one that holds the store (JPEG, PNG, TIFF, GIF, WebP, JPEG XL, HEIF, HEIC and AVIF).
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-on-save"/>
/// </example>
public sealed class C2paSaveSigning
{
    /// <summary>
    /// Initializes a new instance of the <see cref="C2paSaveSigning"/> class for a file made from <paramref name="parentPath"/>.
    /// </summary>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="parentPath">The file the raster was loaded from, whose Content Credentials, if it has any, are checked and kept.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public C2paSaveSigning(C2paSigner signer, string parentPath)
    {
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(parentPath);
        Signer = signer;
        ParentPath = parentPath;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="C2paSaveSigning"/> class for a file made from the file in
    /// <paramref name="parent"/>.
    /// </summary>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <param name="parent">The file the raster was loaded from, read from its current position and left open. A stream that cannot seek is buffered.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public C2paSaveSigning(C2paSigner signer, Stream parent)
    {
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(parent);
        Signer = signer;
        ParentStream = parent;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="C2paSaveSigning"/> class for a new creation, which has no parent: set
    /// <see cref="C2paManifestBuilder.DigitalSourceType"/> in <see cref="Manifest"/>.
    /// </summary>
    /// <param name="signer">The key and certificates to sign with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="signer"/> is <see langword="null"/>.</exception>
    public C2paSaveSigning(C2paSigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        Signer = signer;
    }

    /// <summary>Gets the key and certificates to sign with.</summary>
    public C2paSigner Signer { get; }

    /// <summary>Gets the path of the file the raster was made from, or <see langword="null"/>.</summary>
    public string? ParentPath { get; }

    /// <summary>Gets the stream of the file the raster was made from, or <see langword="null"/>.</summary>
    public Stream? ParentStream { get; }

    /// <summary>
    /// Gets what to record: the actions you took, a title, assertions of your own. The file's opening is added for you; a new
    /// creation (no parent) needs <see cref="C2paManifestBuilder.DigitalSourceType"/>.
    /// </summary>
    public C2paManifestBuilder? Manifest { get; init; }

    /// <summary>Gets how to sign, or <see langword="null"/> for the defaults. A sidecar is not written: the store goes in the file.</summary>
    public C2paSigningOptions? Options { get; init; }
}
