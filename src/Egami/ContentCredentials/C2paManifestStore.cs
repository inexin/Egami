namespace Egami.ContentCredentials;

/// <summary>Where a manifest store was found.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public enum C2paStoreLocation
{
    /// <summary>Inside the file, in the place its format has for it, or bytes given to <see cref="C2paManifestStore.Parse"/>.</summary>
    Embedded,

    /// <summary>In a .c2pa file beside the image.</summary>
    Sidecar,

    /// <summary>Nowhere: the file only names a remote store (see <see cref="C2paManifestStore.RemoteUri"/>), which is not fetched.</summary>
    Remote,
}

/// <summary>A validation status of the C2PA specification, such as <c>claim.missing</c>, about one part of a manifest store.</summary>
/// <param name="Code">The status code, as the specification spells it.</param>
/// <param name="Uri">The JUMBF URI of the part the code is about, or <see langword="null"/>.</param>
/// <param name="Explanation">What was wrong, as a sentence.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed record C2paStatus(string Code, string? Uri, string Explanation)
{
    /// <summary>
    /// Gets, for a status about a resource outside the store, its URL as the assertion gives it; <see cref="Uri"/> is then
    /// <see langword="null"/>. Nothing is fetched.
    /// </summary>
    public string? ResourceUrl { get; init; }

    /// <summary>Gets whether the code is one of the specification's success, informational or failure codes (appendix D).</summary>
    public C2paStatusKind Kind => Code switch
    {
        "claimSignature.insideValidity" or "claimSignature.validated" or "ingredient.claimSignature.validated"
            or "ingredient.manifest.validated" or "signingCredential.ocsp.notRevoked" or "signingCredential.trusted"
            or "timeStamp.trusted" or "timeStamp.validated" or "assertion.accessible"
            or "assertion.alternativeContentRepresentation.match" or "assertion.bmffHash.match" or "assertion.boxesHash.match"
            or "assertion.collectionHash.match" or "assertion.dataHash.match" or "assertion.hashedURI.match"
            or "assertion.linkedResourceIntegrity.match" or "assertion.multiAssetHash.match"
            or "assertion.segmentHash.match" => C2paStatusKind.Success,
        "algorithm.deprecated" or "assertion.action.ingredientLocationMismatch"
            or "assertion.bmffHash.additionalExclusionsPresent" or "assertion.boxesHash.additionalExclusionsPresent"
            or "assertion.dataHash.additionalExclusionsPresent" or "assertion.linkedResourceIntegrity.formatMismatch"
            or "assertion.linkedResourceIntegrity.hashMismatch" or "assertion.linkedResourceIntegrity.inaccessible"
            or "assertion.linkedResourceIntegrity.sizeMismatch" or "assertion.linkedResourceIntegrity.skipped"
            or "assertion.redacted" or "ingredient.unknownProvenance" or "signingCredential.ocsp.inaccessible"
            or "signingCredential.ocsp.skipped" or "signingCredential.ocsp.unknown" or "timeOfSigning.insideValidity"
            or "timeOfSigning.outsideValidity" or "timeStamp.credentialInvalid" or "timeStamp.malformed"
            or "timeStamp.mismatch" or "timeStamp.outsideValidity" or "timeStamp.untrusted" => C2paStatusKind.Informational,
        _ => C2paStatusKind.Failure,
    };
}

/// <summary>
/// A C2PA manifest store (Content Credentials, C2PA specification 2.5): the manifests a file carries about how it was made and
/// changed. Reading does not check signatures, hashes or trust: the store says what the file claims, not that it is true.
/// <see cref="VerifySignatures"/> checks who signed it.
/// </summary>
/// <remarks>
/// Read one from a file with <see cref="Raster.ReadContentCredentials(string, EgamiContext?)"/>, or parse the store's own
/// bytes with <see cref="Parse"/>. A store that cannot be interpreted has no manifests and a
/// <c>manifest.inaccessible.malformed</c> status.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="read"/>
/// </example>
public sealed class C2paManifestStore
{
    internal C2paManifestStore(
        ReadOnlyMemory<byte> data, IReadOnlyList<C2paManifest> manifests, IReadOnlyList<C2paStatus> status, C2paStoreLocation location)
    {
        Data = data;
        Manifests = manifests;
        Status = status;
        Location = location;
    }

    /// <summary>Gets where the store was found.</summary>
    public C2paStoreLocation Location { get; internal set; }

    /// <summary>Gets the manifests in the order the store holds them.</summary>
    public IReadOnlyList<C2paManifest> Manifests { get; }

    /// <summary>Gets the active manifest, the last one, which describes the file as it is now, or <see langword="null"/> for an empty store.</summary>
    public C2paManifest? ActiveManifest => Manifests.Count > 0 ? Manifests[^1] : null;

    /// <summary>
    /// Gets the URI in the file's XMP <c>dcterms:provenance</c> property that says where a remote manifest store is, or
    /// <see langword="null"/>. Nothing is fetched.
    /// </summary>
    public string? RemoteUri { get; internal set; }

    /// <summary>Gets the superboxes of the store that are not manifests and have both the Requestable and Label Present toggles set (11.5.3.4), which a store made from this one keeps.</summary>
    internal IReadOnlyList<ReadOnlyMemory<byte>> KeptBoxes { get; set; } = [];

    /// <summary>Gets the statuses about the store as a whole. Each manifest has its own <see cref="C2paManifest.Status"/>.</summary>
    public IReadOnlyList<C2paStatus> Status { get; internal set; }

    /// <summary>Gets the store's bytes, a JUMBF superbox, or an empty value for a remote store.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Parses the bytes of a manifest store, such as a .c2pa file or a store taken from a format this library does not read.</summary>
    /// <param name="data">The JUMBF superbox. Bytes after it are ignored. It is used as it is, not copied, so don't change it.</param>
    /// <param name="context">The context whose limits apply, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The store. A store that cannot be interpreted has no manifests and a status saying why.</returns>
    /// <exception cref="LimitExceededException">The data, or what a compressed manifest holds, exceeds <see cref="SafetyLimits.MaxMetadataBytes"/>.</exception>
    /// <exception cref="CorruptDataException">The data is built to exhaust resources, such as by nesting too deeply.</exception>
    public static C2paManifestStore Parse(ReadOnlyMemory<byte> data, EgamiContext? context = null) =>
        ContentCredentialsParser.Parse(data, (context ?? EgamiContext.Default).Limits, C2paStoreLocation.Embedded);

    /// <summary>
    /// Checks every manifest's claim signature: the signature itself, the signing certificate against the certificate
    /// profile and the trust anchors, its time stamp and its revocation. Hashes of assertions and of the file are not
    /// checked.
    /// </summary>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing: every signer is then untrusted.</param>
    /// <returns>One result for each manifest, in the order of <see cref="Manifests"/>.</returns>
    /// <remarks>Nothing is fetched unless <see cref="ContentCredentialsOptions.Http"/> is set.</remarks>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
    /// </example>
    public IReadOnlyList<C2paSignatureVerification> VerifySignatures(ContentCredentialsOptions? options = null)
    {
        options ??= new ContentCredentialsOptions();
        Dictionary<string, OcspResponse?> answers = new(StringComparer.Ordinal);
        SignatureValidator validator = new(this, options, answers);
        List<C2paSignatureVerification> results = validator.Validate();
        if (validator.Wanted.Count == 0)
        {
            return results;
        }

        foreach (OcspQuery query in validator.Wanted)
        {
            answers[SignatureValidator.Key(query)] = OcspClient.Send(options.Http!, query);
        }

        return new SignatureValidator(this, options, answers).Validate();
    }

    /// <summary>
    /// Checks every manifest's claim signature, fetching revocation responses without blocking. See
    /// <see cref="VerifySignatures"/>.
    /// </summary>
    /// <param name="options">What to trust, or <see langword="null"/> for nothing.</param>
    /// <param name="cancellationToken">Cancels the queries.</param>
    /// <returns>One result for each manifest.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
    /// </example>
    public async Task<IReadOnlyList<C2paSignatureVerification>> VerifySignaturesAsync(
        ContentCredentialsOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ContentCredentialsOptions();
        Dictionary<string, OcspResponse?> answers = new(StringComparer.Ordinal);
        SignatureValidator validator = new(this, options, answers);
        List<C2paSignatureVerification> results = validator.Validate();
        if (validator.Wanted.Count == 0)
        {
            return results;
        }

        foreach (OcspQuery query in validator.Wanted)
        {
            answers[SignatureValidator.Key(query)] =
                await OcspClient.SendAsync(options.Http!, query, cancellationToken).ConfigureAwait(false);
        }

        return new SignatureValidator(this, options, answers).Validate();
    }

    private Dictionary<string, C2paManifest?>? _byLabel;

    /// <summary>Gets the manifest with a label, or <see langword="null"/> when there is none, or more than one (the reference is then ambiguous).</summary>
    /// <param name="label">The label, such as <c>urn:c2pa:...</c>.</param>
    /// <returns>The manifest.</returns>
    public C2paManifest? FindManifest(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (_byLabel is not { } index)
        {
            index = new Dictionary<string, C2paManifest?>(StringComparer.Ordinal);
            foreach (C2paManifest manifest in Manifests)
            {
                index[manifest.Label] = index.ContainsKey(manifest.Label) ? null : manifest;
            }

            _byLabel = index;
        }

        return index.GetValueOrDefault(label);
    }

    /// <summary>
    /// Resolves a <c>self#jumbf=</c> URI to a manifest or assertion. A URI that starts with <c>/c2pa/</c> is read from the
    /// store; any other is read from <paramref name="from"/>. Ambiguous labels and <c>..</c> resolve to nothing.
    /// </summary>
    /// <param name="from">The manifest a relative URI starts in.</param>
    /// <param name="uri">The URI.</param>
    /// <returns>The <see cref="C2paAssertion"/> or <see cref="C2paManifest"/>, or <see langword="null"/>.</returns>
    public object? Resolve(C2paManifest from, string uri)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(uri);
        const string prefix = "self#jumbf=";
        if (!uri.StartsWith(prefix, StringComparison.Ordinal) || uri.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        string path = uri[prefix.Length..];
        C2paManifest? manifest = from;
        if (path.StartsWith('/'))
        {
            string[] parts = path[1..].Split('/');
            if (parts.Length < 2 || parts[0] != "c2pa")
            {
                return null;
            }

            manifest = FindManifest(parts[1]);
            path = string.Join('/', parts, 2, parts.Length - 2);
        }

        if (manifest is null || path.Length == 0)
        {
            return manifest;
        }

        const string assertions = "c2pa.assertions/";
        return path.StartsWith(assertions, StringComparison.Ordinal) ? manifest.FindAssertion(path[assertions.Length..]) : null;
    }
}
