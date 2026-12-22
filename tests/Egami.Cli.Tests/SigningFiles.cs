using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.ContentCredentials;

namespace Egami.Cli.Tests;

/// <summary>
/// A test authority and a claim signing certificate it issued, written in the forms the signing commands read: PEM with the
/// chain, a key in PEM (plain and encrypted), and PKCS #12. Valid from a year ago for five years, so the tests do not age out.
/// </summary>
internal sealed class SigningFiles
{
    public const string Password = "test-password-1";

    /// <summary>The trust anchor file: the authority's certificate.</summary>
    public const string Root = "root.pem";

    /// <summary>The signer's certificate then the authority's.</summary>
    public const string Chain = "chain.pem";

    /// <summary>The signer's certificate alone.</summary>
    public const string Leaf = "leaf.pem";

    public const string Key = "key.pem";

    public const string EncryptedKey = "key-encrypted.pem";

    /// <summary>Certificates and key in one PEM file.</summary>
    public const string Bundle = "bundle.pem";

    /// <summary>Signer, authority and key, protected by <see cref="Password"/>.</summary>
    public const string Pfx = "signer.pfx";

    public const string PfxWithoutPassword = "signer-open.pfx";

    /// <summary>A key that belongs to no certificate here.</summary>
    public const string OtherKey = "other-key.pem";

    public SigningFiles(Tool tool, bool rsa = false)
    {
        DateTimeOffset start = DateTimeOffset.UtcNow.AddYears(-1), end = start.AddYears(6);
        using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest rootRequest = new("CN=Egami CLI Test Root, O=Egami Tests", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        using X509Certificate2 root = rootRequest.CreateSelfSigned(start.AddYears(-1), end.AddYears(1));

        AsymmetricAlgorithm key = rsa ? RSA.Create(2048) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest leafRequest = key is RSA rsaKey
            ? new("CN=Egami CLI Test Signer, O=Egami Tests", rsaKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
            : new("CN=Egami CLI Test Signer, O=Egami Tests", (ECDsa)key, HashAlgorithmName.SHA256);
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ContentCredentialsOptions.ClaimSigningPurpose)], false));
        X509SubjectKeyIdentifierExtension leafIdentifier = new(leafRequest.PublicKey, false);
        leafRequest.CertificateExtensions.Add(leafIdentifier);
        leafRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using X509Certificate2 leaf = leafRequest.Create(root, start, end, RandomNumberGenerator.GetBytes(8));

        string rootPem = root.ExportCertificatePem() + "\n", leafPem = leaf.ExportCertificatePem() + "\n";
        string keyPem = key.ExportPkcs8PrivateKeyPem() + "\n";
        File.WriteAllText(tool.PathOf(Root), rootPem);
        File.WriteAllText(tool.PathOf(Leaf), leafPem);
        File.WriteAllText(tool.PathOf(Chain), leafPem + rootPem);
        File.WriteAllText(tool.PathOf(Key), keyPem);
        File.WriteAllText(tool.PathOf(EncryptedKey), key.ExportEncryptedPkcs8PrivateKeyPem(Password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2000)));
        File.WriteAllText(tool.PathOf(Bundle), leafPem + rootPem + keyPem);
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(tool.PathOf(OtherKey), other.ExportPkcs8PrivateKeyPem());

        using X509Certificate2 withKey = key is RSA r ? leaf.CopyWithPrivateKey(r) : leaf.CopyWithPrivateKey((ECDsa)key);
        X509Certificate2Collection all = [withKey, X509CertificateLoader.LoadCertificate(root.RawData)];
        File.WriteAllBytes(tool.PathOf(Pfx), all.Export(X509ContentType.Pfx, Password)!);
        File.WriteAllBytes(tool.PathOf(PfxWithoutPassword), all.Export(X509ContentType.Pfx)!);
        key.Dispose();
    }
}
