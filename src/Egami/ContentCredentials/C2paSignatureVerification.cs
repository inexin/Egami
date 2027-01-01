namespace Egami.ContentCredentials;

/// <summary>Which of the specification's three lists a status code belongs to (C2PA 14.2 and appendix D).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
/// </example>
public enum C2paStatusKind
{
    /// <summary>A check passed.</summary>
    Success,

    /// <summary>Something to know that does not by itself reject the manifest.</summary>
    Informational,

    /// <summary>A check failed.</summary>
    Failure,
}

/// <summary>
/// The result of checking one manifest's claim signature, signing credential, time stamp and revocation. It says nothing of
/// the manifest's assertions or of the file's content: those hashes are not checked.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
/// </example>
public sealed class C2paSignatureVerification
{
    internal C2paSignatureVerification(C2paManifest manifest, IReadOnlyList<C2paStatus> status)
    {
        Manifest = manifest;
        Status = status;
    }

    /// <summary>Gets the manifest.</summary>
    public C2paManifest Manifest { get; }

    /// <summary>Gets the specification's status codes for what was checked, in the order of the checks.</summary>
    public IReadOnlyList<C2paStatus> Status { get; }

    /// <summary>Gets whether the claim is the one that was signed (<c>claimSignature.validated</c>).</summary>
    public bool IsSignatureValid => Has("claimSignature.validated");

    /// <summary>Gets whether the signing credential chains to a trust anchor or is in the private store (<c>signingCredential.trusted</c>).</summary>
    public bool IsSignerTrusted => Has("signingCredential.trusted");

    /// <summary>
    /// Gets whether no check failed. Together with <see cref="IsSignerTrusted"/> this says who signed the claim; it does not
    /// say that the file is the one the claim describes. It is <see langword="false"/> for a manifest with no claim that can be
    /// read, as there is nothing signed to check; <see cref="C2paManifest.Status"/> says what is wrong with it.
    /// </summary>
    public bool HasNoFailure => Manifest.Claim is not null && Status.All(s => s.Kind != C2paStatusKind.Failure);

    /// <summary>Gets the signature algorithm, such as <c>ES256</c>, or <see langword="null"/> when it could not be read.</summary>
    public string? Algorithm { get; internal init; }

    /// <summary>Gets the signing certificate's subject name, or <see langword="null"/>.</summary>
    public string? SignerSubject { get; internal init; }

    /// <summary>Gets the signing certificate's issuer name, or <see langword="null"/>.</summary>
    public string? SignerIssuer { get; internal init; }

    /// <summary>Gets the signing certificate's serial number in decimal, or <see langword="null"/>.</summary>
    public string? SignerSerialNumber { get; internal init; }

    /// <summary>Gets the certificates the signature carries (x5chain), DER encoded, the signer's first.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Certificates { get; internal init; } = [];

    /// <summary>Gets the time a trusted time stamp attests, or <see langword="null"/> when there is no such stamp.</summary>
    public DateTimeOffset? TimeStamp { get; internal init; }

    /// <summary>Gets the subject name of the time stamping authority of <see cref="TimeStamp"/>, or <see langword="null"/>.</summary>
    public string? TimeStampAuthority { get; internal init; }

    /// <summary>The time stamp authority's certificate, in DER.</summary>
    internal ReadOnlyMemory<byte> TimeStampCertificate { get; init; }

    /// <summary>Gets the time the signer says it signed at (<c>iat</c>). Nothing vouches for it.</summary>
    public DateTimeOffset? ClaimedSigningTime { get; internal init; }

    private bool Has(string code) => Status.Any(s => s.Code == code);
}
