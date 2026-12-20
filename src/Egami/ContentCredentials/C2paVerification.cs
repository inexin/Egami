namespace Egami.ContentCredentials;

/// <summary>How far the active manifest can be relied on (C2PA 13.3), each state including the ones before it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
/// </example>
public enum C2paValidationState
{
    /// <summary>The manifest breaks a requirement of the specification, or there is none to check.</summary>
    Invalid,

    /// <summary>The manifest, its assertions and its ingredients meet the specification's requirements.</summary>
    WellFormed,

    /// <summary>And the claim is the one that was signed, by a certificate that was valid at the time and not revoked.</summary>
    Valid,

    /// <summary>And that certificate is trusted.</summary>
    Trusted,
}

/// <summary>What checking found about one ingredient that the ingredient assertion does not already record (C2PA 14.2).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
/// </example>
public sealed class C2paIngredientDelta
{
    internal C2paIngredientDelta(string assertionUri, IReadOnlyList<C2paStatus> status)
    {
        AssertionUri = assertionUri;
        Status = status;
    }

    /// <summary>Gets the URI of the ingredient assertion.</summary>
    public string AssertionUri { get; }

    /// <summary>Gets the codes that differ from the ones the assertion records.</summary>
    public IReadOnlyList<C2paStatus> Status { get; }
}

/// <summary>
/// The result of validating a file's Content Credentials (C2PA specification, clause 14): the active manifest, its
/// ingredients, and whether the file is still the one the manifest describes.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="content"/>
/// </example>
public sealed class C2paVerification
{
    internal C2paVerification(
        C2paManifestStore store, DateTimeOffset time, IReadOnlyList<C2paStatus> status, IReadOnlyList<C2paIngredientDelta> deltas,
        IReadOnlyList<C2paSignatureVerification> signatures, IReadOnlyDictionary<C2paManifest, IReadOnlyList<C2paStatus>> manifests,
        C2paValidationState state)
    {
        Store = store;
        Time = time;
        Status = status;
        IngredientDeltas = deltas;
        Signatures = signatures;
        ManifestStatus = manifests;
        State = state;
    }

    /// <summary>Gets the manifest store that was validated.</summary>
    public C2paManifestStore Store { get; }

    /// <summary>Gets the state of the active manifest.</summary>
    public C2paValidationState State { get; }

    /// <summary>
    /// Gets the status codes of the active manifest and of the file's content (<c>activeManifest</c> in 14.2), in the order of
    /// the checks.
    /// </summary>
    public IReadOnlyList<C2paStatus> Status { get; }

    /// <summary>Gets, for each ingredient whose manifest was checked, what differs from what the ingredient assertion records.</summary>
    public IReadOnlyList<C2paIngredientDelta> IngredientDeltas { get; }

    /// <summary>Gets the signature results, one for each manifest of the store, in its order.</summary>
    public IReadOnlyList<C2paSignatureVerification> Signatures { get; }

    /// <summary>Gets the time the validation was made at.</summary>
    public DateTimeOffset Time { get; }

    /// <summary>
    /// Gets whether the content the hard binding covers is unchanged: a content hash matched and none failed. It says nothing
    /// of who made the manifest; see <see cref="State"/>.
    /// </summary>
    public bool IsContentValid =>
        Status.Any(s => s.Code is "assertion.dataHash.match" or "assertion.boxesHash.match" or "assertion.bmffHash.match"
            or "assertion.collectionHash.match" or "assertion.multiAssetHash.match")
        && !Status.Any(s => s.Kind == C2paStatusKind.Failure && IsContentCode(s.Code));

    /// <summary>Gets whether the file as a whole is valid (13.3.3): its content is unchanged and the manifest is at least valid.</summary>
    public bool IsAssetValid => IsContentValid && State >= C2paValidationState.Valid;

    /// <summary>The codes computed for each manifest that was checked.</summary>
    internal IReadOnlyDictionary<C2paManifest, IReadOnlyList<C2paStatus>> ManifestStatus { get; }

    /// <summary>
    /// Writes the result in the crJSON form (Content Credentials JSON) that C2PA defines for reports: each manifest with its
    /// claim, assertions, signature and validation results.
    /// </summary>
    /// <returns>The JSON.</returns>
    public string ToJson() => CrJson.Write(this);

    internal static bool IsContentCode(string code) =>
        code.StartsWith("assertion.dataHash.", StringComparison.Ordinal) || code.StartsWith("assertion.boxesHash.", StringComparison.Ordinal)
        || code.StartsWith("assertion.bmffHash.", StringComparison.Ordinal) || code.StartsWith("assertion.collectionHash.", StringComparison.Ordinal)
        || code.StartsWith("assertion.multiAssetHash.", StringComparison.Ordinal) || code.StartsWith("assertion.segmentHash.", StringComparison.Ordinal)
        || code == "claim.hardBindings.missing";
}
