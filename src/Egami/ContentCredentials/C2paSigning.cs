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
    /// certificate expires, <c>Signing.CredentialInvalid</c> when the certificate would not verify (C2PA 12.3.5), and
    /// <c>Signing.ParentInvalid</c> when the file's own Content Credentials did not verify.
    /// </summary>
    public IReadOnlyList<EgamiDiagnostic> Warnings { get; }

    /// <summary>Gets the size in bytes of the manifest store written.</summary>
    public long StoreLength { get; }

    /// <summary>Gets the path of the sidecar file written, when signing a path with <see cref="C2paSigningOptions.Sidecar"/>.</summary>
    public string? SidecarPath { get; }
}
