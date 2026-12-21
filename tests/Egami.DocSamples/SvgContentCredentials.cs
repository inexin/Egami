using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.ContentCredentials;
using Egami.Svg;

namespace Egami.DocSamples;

[Collection("Samples")]
public class SvgContentCredentials
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Logo = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"32\" height=\"32\"><circle cx=\"16\" cy=\"16\" r=\"12\" fill=\"teal\"/></svg>\n";

    // Stands for what a certificate authority issues an app.
    private static (ECDsa Key, byte[] Leaf, byte[] Authority) Credential()
    {
        using ECDsa authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest authority = new("CN=Sample Authority, O=Egami Samples", authorityKey, HashAlgorithmName.SHA256);
        authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authority.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        authority.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(authority.PublicKey, false));
        using X509Certificate2 root = authority.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest leaf = new("CN=Sample Signer, O=Egami Samples", key, HashAlgorithmName.SHA256);
        leaf.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        leaf.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ContentCredentialsOptions.ClaimSigningPurpose)], false));
        leaf.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leaf.PublicKey, false));
        leaf.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using X509Certificate2 certificate = leaf.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), [1, 2, 3, 4]);
        return (key, certificate.RawData, root.RawData);
    }

    [Fact]
    public void Sign()
    {
        using SampleFiles files = new();
        File.WriteAllText("logo.svg", Logo);
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();

        #region sign
        // Sign the finished file: the store goes in as the Base64 text of a c2pa:manifest element in the metadata element, and every
        // other byte stays as it was. Changing the file afterwards, even its whitespace, breaks the hard binding.
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);
        C2paSigningResult result = SvgDocument.SignContentCredentials("logo.svg", signer, new C2paManifestBuilder { Title = "logo.svg" });
        Console.WriteLine($"{result.ManifestLabel}: {result.StoreLength} bytes");
        #endregion

        #region verify
        // Checks the signatures and that the file matches its hard binding. The reader that only parses the store is
        // SvgDocument.ReadContentCredentials.
        C2paVerification? verification = SvgDocument.VerifyContentCredentials("logo.svg");
        Console.WriteLine(verification?.IsContentValid);
        #endregion

        Assert.True(verification!.IsContentValid);
        Assert.Single(SvgDocument.Load("logo.svg").ReadContentCredentials()!.Manifests);
        key.Dispose();
    }

    [Fact]
    public async Task SignStreams()
    {
        using SampleFiles files = new();
        File.WriteAllText("logo.svg", Logo);
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-streams
        // To another file, or from one stream to another. Neither changes the source.
        SvgDocument.SignContentCredentials("logo.svg", "logo-signed.svg", signer);

        using FileStream source = File.OpenRead("logo.svg");
        using FileStream destination = File.Create("logo-signed-2.svg");
        await SvgDocument.SignContentCredentialsAsync(source, destination, signer, cancellationToken: Ct);
        #endregion

        destination.Close();
        Assert.True(SvgDocument.VerifyContentCredentials("logo-signed.svg")!.IsContentValid);
        Assert.True(SvgDocument.VerifyContentCredentials("logo-signed-2.svg")!.IsContentValid);
        Assert.Equal(Logo, File.ReadAllText("logo.svg"));
        key.Dispose();
    }
}
