using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>A signature algorithm C2PA allows for claim signatures (C2PA 12.3.1), named as COSE names it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-callback"/>
/// </example>
public enum C2paSignatureAlgorithm
{
    /// <summary>ECDSA with SHA-256 on P-256 (COSE <c>ES256</c>).</summary>
    Es256,

    /// <summary>ECDSA with SHA-384 on P-384 (COSE <c>ES384</c>).</summary>
    Es384,

    /// <summary>ECDSA with SHA-512 on P-521 (COSE <c>ES512</c>).</summary>
    Es512,

    /// <summary>ECDSA with SHA-256 on P-256, the fully specified form (COSE <c>ESP256</c>).</summary>
    Esp256,

    /// <summary>ECDSA with SHA-384 on P-384, the fully specified form (COSE <c>ESP384</c>).</summary>
    Esp384,

    /// <summary>ECDSA with SHA-512 on P-521, the fully specified form (COSE <c>ESP512</c>).</summary>
    Esp512,

    /// <summary>RSASSA-PSS with SHA-256 and a salt as long as the hash (COSE <c>PS256</c>).</summary>
    Ps256,

    /// <summary>RSASSA-PSS with SHA-384 and a salt as long as the hash (COSE <c>PS384</c>).</summary>
    Ps384,

    /// <summary>RSASSA-PSS with SHA-512 and a salt as long as the hash (COSE <c>PS512</c>).</summary>
    Ps512,

    /// <summary>Ed25519 (COSE <c>EdDSA</c>). Egami has no signing code for it: sign with <see cref="C2paSigner.FromCallback(C2paSignatureAlgorithm, IReadOnlyList{ReadOnlyMemory{byte}}, Func{ReadOnlyMemory{byte}, byte[]})"/>.</summary>
    EdDsa,

    /// <summary>ML-DSA-44 (COSE <c>ML-DSA-44</c>).</summary>
    MlDsa44,

    /// <summary>ML-DSA-65 (COSE <c>ML-DSA-65</c>).</summary>
    MlDsa65,

    /// <summary>ML-DSA-87 (COSE <c>ML-DSA-87</c>).</summary>
    MlDsa87,
}

/// <summary>
/// The key and certificate chain that sign a claim. Egami does no private-key arithmetic of its own: a signer holds the key
/// object you give it (an <see cref="ECDsa"/>, <see cref="RSA"/> or <see cref="MLDsa"/> key, or a callback that signs
/// elsewhere, such as in a hardware module or a cloud vault) and never exports it or disposes it.
/// </summary>
/// <remarks>
/// The chain starts with the signer's own certificate and holds every intermediate authority after it. The trust anchor
/// (the root) belongs to the validator and is left out when the chain ends with a self-signed certificate after others
/// (C2PA 13.5).
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
/// </example>
public sealed class C2paSigner
{
    private const int MaxChain = 16;

    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> _sign;

    private C2paSigner(
        C2paSignatureAlgorithm algorithm, IReadOnlyList<ReadOnlyMemory<byte>> chain, int signatureSize,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> sign, bool synchronous)
    {
        Algorithm = algorithm;
        Chain = chain;
        SignatureSize = signatureSize;
        IsSynchronous = synchronous;
        _sign = sign;
    }

    /// <summary>Gets the algorithm of the signatures.</summary>
    public C2paSignatureAlgorithm Algorithm { get; }

    /// <summary>Gets the certificates of the chain as written into the signature, the signer's own first. Each is DER encoded.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Chain { get; }

    /// <summary>The length of a signature, or what it is expected to be for a callback.</summary>
    internal int SignatureSize { get; }

    /// <summary>Whether the signature is made without waiting for anything.</summary>
    internal bool IsSynchronous { get; }

    /// <summary>The COSE algorithm number of <see cref="Algorithm"/>.</summary>
    internal int CoseNumber => CoseNumberOf(Algorithm);

    /// <summary>Creates a signer for an ECDSA key. The algorithm follows from the curve: P-256, P-384 or P-521 sign with SHA-256, SHA-384 or SHA-512.</summary>
    /// <param name="key">The key. It must be on P-256, P-384 or P-521. The signer does not dispose it.</param>
    /// <param name="chain">The DER certificates, the one that holds the key's public half first.</param>
    /// <param name="fullySpecified"><see langword="true"/> to name the algorithm <c>ESP256</c>, <c>ESP384</c> or <c>ESP512</c> (RFC 9864) instead of <c>ES256</c>, <c>ES384</c> or <c>ES512</c>.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The key is on another curve, or the chain is empty or has a certificate that cannot be read.</exception>
    public static C2paSigner Create(ECDsa key, IReadOnlyList<ReadOnlyMemory<byte>> chain, bool fullySpecified = false)
    {
        ArgumentNullException.ThrowIfNull(key);
        ECParameters parameters = key.ExportParameters(includePrivateParameters: false);
        (C2paSignatureAlgorithm algorithm, HashAlgorithmName hash, int size) = parameters.Curve.Oid.Value switch
        {
            "1.2.840.10045.3.1.7" => (fullySpecified ? C2paSignatureAlgorithm.Esp256 : C2paSignatureAlgorithm.Es256, HashAlgorithmName.SHA256, 64),
            "1.3.132.0.34" => (fullySpecified ? C2paSignatureAlgorithm.Esp384 : C2paSignatureAlgorithm.Es384, HashAlgorithmName.SHA384, 96),
            "1.3.132.0.35" => (fullySpecified ? C2paSignatureAlgorithm.Esp512 : C2paSignatureAlgorithm.Es512, HashAlgorithmName.SHA512, 132),
            _ => throw new ArgumentException("The key must be on the P-256, P-384 or P-521 curve.", nameof(key)),
        };
        return new C2paSigner(
            algorithm, Checked(chain), size,
            (data, _) => ValueTask.FromResult(key.SignData(data.Span, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            synchronous: true);
    }

    /// <summary>Creates a signer for an RSA key, with RSASSA-PSS and a salt as long as the hash (RFC 8230).</summary>
    /// <param name="key">The key, at least 2048 bits long. The signer does not dispose it.</param>
    /// <param name="chain">The DER certificates, the one that holds the key's public half first.</param>
    /// <param name="algorithm"><see cref="C2paSignatureAlgorithm.Ps256"/>, <see cref="C2paSignatureAlgorithm.Ps384"/> or <see cref="C2paSignatureAlgorithm.Ps512"/>.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The algorithm is not a PSS one, the key is shorter than 2048 bits, or the chain is empty or has a certificate that cannot be read.</exception>
    public static C2paSigner Create(RSA key, IReadOnlyList<ReadOnlyMemory<byte>> chain, C2paSignatureAlgorithm algorithm = C2paSignatureAlgorithm.Ps256)
    {
        ArgumentNullException.ThrowIfNull(key);
        HashAlgorithmName hash = algorithm switch
        {
            C2paSignatureAlgorithm.Ps256 => HashAlgorithmName.SHA256,
            C2paSignatureAlgorithm.Ps384 => HashAlgorithmName.SHA384,
            C2paSignatureAlgorithm.Ps512 => HashAlgorithmName.SHA512,
            _ => throw new ArgumentException("An RSA key signs with PS256, PS384 or PS512.", nameof(algorithm)),
        };
        if (key.KeySize < 2048)
        {
            throw new ArgumentException("An RSA key must be at least 2048 bits long.", nameof(key));
        }

        return new C2paSigner(
            algorithm, Checked(chain), (key.KeySize + 7) / 8,
            (data, _) => ValueTask.FromResult(key.SignData(data.Span, hash, RSASignaturePadding.Pss)),
            synchronous: true);
    }

    /// <summary>Creates a signer for an ML-DSA key. The algorithm follows from the key's parameter set.</summary>
    /// <param name="key">The key. The signer does not dispose it.</param>
    /// <param name="chain">The DER certificates, the one that holds the key's public half first.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The chain is empty or has a certificate that cannot be read.</exception>
    /// <exception cref="PlatformNotSupportedException">The operating system has no ML-DSA (see <see cref="MLDsa.IsSupported"/>).</exception>
    public static C2paSigner Create(MLDsa key, IReadOnlyList<ReadOnlyMemory<byte>> chain)
    {
        ArgumentNullException.ThrowIfNull(key);
        MLDsaAlgorithm parameters = key.Algorithm;
        C2paSignatureAlgorithm algorithm = parameters == MLDsaAlgorithm.MLDsa44 ? C2paSignatureAlgorithm.MlDsa44
            : parameters == MLDsaAlgorithm.MLDsa65 ? C2paSignatureAlgorithm.MlDsa65
            : C2paSignatureAlgorithm.MlDsa87;
        return new C2paSigner(
            algorithm, Checked(chain), parameters.SignatureSizeInBytes,
            (data, _) => ValueTask.FromResult(key.SignData(data.ToArray())),
            synchronous: true);
    }

    /// <summary>
    /// Creates a signer whose signatures come from your own code, for keys Egami cannot use directly: Ed25519, a hardware
    /// module, a cloud vault.
    /// </summary>
    /// <param name="algorithm">The algorithm the callback signs with. The callback must return signatures in the form COSE gives it: for ECDSA the two integers <c>r</c> and <c>s</c> side by side, each as long as the curve's order (RFC 9053, 2.1), not a DER sequence.</param>
    /// <param name="chain">The DER certificates, the one that holds the key's public half first.</param>
    /// <param name="sign">Signs the bytes it is given (the <c>Sig_structure</c> of RFC 9052, 4.4) and returns the signature.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The chain is empty or has a certificate that cannot be read.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-callback"/>
    /// </example>
    public static C2paSigner FromCallback(
        C2paSignatureAlgorithm algorithm, IReadOnlyList<ReadOnlyMemory<byte>> chain, Func<ReadOnlyMemory<byte>, byte[]> sign)
    {
        ArgumentNullException.ThrowIfNull(sign);
        return new C2paSigner(
            algorithm, Checked(chain), ExpectedSize(algorithm),
            (data, _) => ValueTask.FromResult(sign(data)),
            synchronous: true);
    }

    /// <summary>
    /// Creates a signer whose signatures come from your own asynchronous code, such as a call to a signing service. Use it
    /// with the asynchronous signing methods: the synchronous ones wait for it to finish.
    /// </summary>
    /// <param name="algorithm">The algorithm the callback signs with, see <see cref="FromCallback(C2paSignatureAlgorithm, IReadOnlyList{ReadOnlyMemory{byte}}, Func{ReadOnlyMemory{byte}, byte[]})"/>.</param>
    /// <param name="chain">The DER certificates, the one that holds the key's public half first.</param>
    /// <param name="sign">Signs the bytes it is given and returns the signature.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The chain is empty or has a certificate that cannot be read.</exception>
    public static C2paSigner FromCallback(
        C2paSignatureAlgorithm algorithm, IReadOnlyList<ReadOnlyMemory<byte>> chain,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<byte[]>> sign)
    {
        ArgumentNullException.ThrowIfNull(sign);
        return new C2paSigner(algorithm, Checked(chain), ExpectedSize(algorithm), sign, synchronous: false);
    }

    /// <summary>Whether a signature of this length can be one: the algorithms with a fixed size sign with exactly that, and RSA with at least the shortest key.</summary>
    internal bool AcceptsSignatureLength(int length) =>
        Algorithm is C2paSignatureAlgorithm.Ps256 or C2paSignatureAlgorithm.Ps384 or C2paSignatureAlgorithm.Ps512
            ? length >= 256
            : length == ExpectedSize(Algorithm);

    internal ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => _sign(data, cancellationToken);

    internal byte[] Sign(ReadOnlyMemory<byte> data)
    {
        ValueTask<byte[]> task = _sign(data, CancellationToken.None);
        return task.IsCompletedSuccessfully ? task.Result : task.AsTask().GetAwaiter().GetResult();
    }

    internal static int CoseNumberOf(C2paSignatureAlgorithm algorithm) => algorithm switch
    {
        C2paSignatureAlgorithm.Es256 => -7,
        C2paSignatureAlgorithm.Es384 => -35,
        C2paSignatureAlgorithm.Es512 => -36,
        C2paSignatureAlgorithm.Esp256 => -9,
        C2paSignatureAlgorithm.Esp384 => -51,
        C2paSignatureAlgorithm.Esp512 => -52,
        C2paSignatureAlgorithm.Ps256 => -37,
        C2paSignatureAlgorithm.Ps384 => -38,
        C2paSignatureAlgorithm.Ps512 => -39,
        C2paSignatureAlgorithm.EdDsa => -8,
        C2paSignatureAlgorithm.MlDsa44 => -48,
        C2paSignatureAlgorithm.MlDsa65 => -49,
        _ => -50,
    };

    // What a callback signature takes up, when the algorithm fixes it; a callback for RSA is assumed to hold a 4096 bit key.
    private static int ExpectedSize(C2paSignatureAlgorithm algorithm) => algorithm switch
    {
        C2paSignatureAlgorithm.Es256 or C2paSignatureAlgorithm.Esp256 or C2paSignatureAlgorithm.EdDsa => 64,
        C2paSignatureAlgorithm.Es384 or C2paSignatureAlgorithm.Esp384 => 96,
        C2paSignatureAlgorithm.Es512 or C2paSignatureAlgorithm.Esp512 => 132,
        C2paSignatureAlgorithm.MlDsa44 => 2420,
        C2paSignatureAlgorithm.MlDsa65 => 3309,
        C2paSignatureAlgorithm.MlDsa87 => 4627,
        _ => 512,
    };

    // The chain as written: each certificate must read, and a self-signed root after others is left out (13.5).
    private static List<ReadOnlyMemory<byte>> Checked(IReadOnlyList<ReadOnlyMemory<byte>> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count == 0 || chain.Count > MaxChain)
        {
            throw new ArgumentException($"The chain must hold between 1 and {MaxChain} certificates.", nameof(chain));
        }

        List<ReadOnlyMemory<byte>> copy = [];
        foreach (ReadOnlyMemory<byte> certificate in chain)
        {
            byte[] bytes = certificate.ToArray();
            if (Certificate.TryRead(bytes) is null)
            {
                throw new ArgumentException("A certificate of the chain is not a DER encoded X.509 certificate.", nameof(chain));
            }

            copy.Add(bytes);
        }

        if (copy.Count > 1 && Certificate.TryRead(copy[^1])!.IsSelfIssued)
        {
            copy.RemoveAt(copy.Count - 1);
        }

        return copy;
    }
}
