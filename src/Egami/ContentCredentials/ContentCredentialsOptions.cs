namespace Egami.ContentCredentials;

/// <summary>A trust anchor for Content Credentials: a root or intermediate certificate, and when it is trusted (C2PA 13.4).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
/// </example>
public sealed class C2paTrustAnchor
{
    private const string Begin = "-----BEGIN CERTIFICATE-----";
    private const string End = "-----END CERTIFICATE-----";

    /// <summary>Creates a trust anchor from a certificate.</summary>
    /// <param name="certificate">The certificate's DER bytes.</param>
    /// <exception cref="ArgumentException">The bytes are not a certificate.</exception>
    public C2paTrustAnchor(ReadOnlyMemory<byte> certificate)
    {
        byte[] copy = certificate.ToArray();
        Parsed = ContentCredentials.Certificate.TryRead(copy)
            ?? throw new ArgumentException("The bytes are not an X.509 certificate.", nameof(certificate));
        Certificate = copy;
    }

    /// <summary>Gets the certificate's DER bytes.</summary>
    public ReadOnlyMemory<byte> Certificate { get; }

    /// <summary>Gets the time before which the anchor is not used, or <see langword="null"/> for no such time.</summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>Gets the time after which the anchor is not used, or <see langword="null"/> for no such time.</summary>
    public DateTimeOffset? NotAfter { get; init; }

    internal Certificate Parsed { get; }

    /// <summary>
    /// Reads the certificates of PEM text, such as the C2PA trust lists (<c>C2PA-TRUST-LIST.pem</c>). Text outside the
    /// certificate blocks is ignored.
    /// </summary>
    /// <param name="pem">The text.</param>
    /// <returns>One anchor for each certificate, in order.</returns>
    /// <exception cref="ArgumentException">A certificate block does not hold a certificate.</exception>
    /// <exception cref="FormatException">A certificate block is not Base64.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
    /// </example>
    public static IReadOnlyList<C2paTrustAnchor> ReadPem(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);
        List<C2paTrustAnchor> anchors = [];
        for (int start = pem.IndexOf(Begin, StringComparison.Ordinal); start >= 0;)
        {
            start += Begin.Length;
            int end = pem.IndexOf(End, start, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            anchors.Add(new C2paTrustAnchor(Convert.FromBase64String(pem[start..end])));
            start = pem.IndexOf(Begin, end, StringComparison.Ordinal);
        }

        return anchors;
    }
}

/// <summary>
/// What claim signatures are checked against. Nothing is trusted and the network is not used until an application says so:
/// no trust list comes with Egami, and the operating system's certificate stores are never read.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="verify"/>
/// </example>
public sealed class ContentCredentialsOptions
{
    /// <summary>The extended key usage of C2PA claim signing certificates, <c>c2pa-kp-claimSigning</c>.</summary>
    public const string ClaimSigningPurpose = "1.3.6.1.4.1.62558.2.1";

    /// <summary>
    /// Gets the signer trust anchors for <see cref="ClaimSigningPurpose"/>, such as the C2PA trust list. They apply to
    /// certificates that have that extended key usage.
    /// </summary>
    public IList<C2paTrustAnchor> TrustAnchors { get; } = [];

    /// <summary>
    /// Gets signer trust anchors for other extended key usages, by object identifier, such as
    /// <c>1.3.6.1.5.5.7.3.4</c> (e-mail protection) or <c>1.3.6.1.5.5.7.3.36</c> (document signing).
    /// </summary>
    public IDictionary<string, IList<C2paTrustAnchor>> PurposeTrustAnchors { get; } =
        new Dictionary<string, IList<C2paTrustAnchor>>(StringComparer.Ordinal);

    /// <summary>Gets the trust anchors of time stamping authorities, a list of their own (13.4.2).</summary>
    public IList<C2paTrustAnchor> TimeStampTrustAnchors { get; } = [];

    /// <summary>
    /// Gets signing certificates, DER encoded, that are trusted as they are (13.4.3). Such a certificate is not held to the
    /// certificate profile, and issues nothing.
    /// </summary>
    public IList<ReadOnlyMemory<byte>> PrivateCredentials { get; } = [];

    /// <summary>
    /// Gets or sets the client for online revocation (OCSP) checks of trusted certificates. It is <see langword="null"/> by
    /// default: nothing is fetched. A query tells the certificate's authority which credential is being checked.
    /// </summary>
    public HttpClient? Http { get; set; }

    /// <summary>Gets or sets the time to validate at, or <see langword="null"/> for the current time.</summary>
    public DateTimeOffset? Time { get; set; }
}
