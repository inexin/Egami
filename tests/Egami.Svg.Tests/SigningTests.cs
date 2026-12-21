using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

using Egami.ContentCredentials;

namespace Egami.Svg.Tests;

/// <summary>Signing an SVG file with Content Credentials and checking it again.</summary>
public class SigningTests
{
    private const string Plain = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\"><rect width=\"16\" height=\"16\" fill=\"teal\"/></svg>\n";

    private static C2paSigner Signer()
    {
        using ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest rootRequest = new("CN=Svg Test Root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        using X509Certificate2 root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(1));

        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest leaf = new("CN=Svg Test Signer", key, HashAlgorithmName.SHA256);
        leaf.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        leaf.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ContentCredentialsOptions.ClaimSigningPurpose)], false));
        leaf.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leaf.PublicKey, false));
        leaf.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
        using X509Certificate2 certificate = leaf.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), [1, 2, 3, 4]);
        return C2paSigner.Create(key, [certificate.RawData, root.RawData]);
    }

    private static string Sign(string svg, C2paSigningOptions? options = null)
    {
        using MemoryStream output = new();
        SvgDocument.SignContentCredentials(new MemoryStream(Encoding.UTF8.GetBytes(svg), false), output, Signer(), null, options);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static C2paVerification Verify(string svg) =>
        SvgDocument.VerifyContentCredentials(new MemoryStream(Encoding.UTF8.GetBytes(svg), false))!;

    // The test signer chains to a root nobody trusts: that is no failure of the file.
    private static string[] Failures(C2paVerification verification) =>
        [.. verification.Status.Where(s => s.Kind == C2paStatusKind.Failure && s.Code != "signingCredential.untrusted").Select(s => s.Code).Distinct()];

    public static TheoryData<string> Documents =>
    [
        Plain,
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"/>",
        "<svg xmlns=\"http://www.w3.org/2000/svg\"><metadata/><rect width=\"1\" height=\"1\"/></svg>",
        "<svg xmlns=\"http://www.w3.org/2000/svg\"><metadata><title>x</title></metadata><rect/></svg>",
        "<svg xmlns=\"http://www.w3.org/2000/svg\"><metadata id='m'></metadata></svg>",
        "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:c2pa=\"http://c2pa.org/manifest\"><rect/></svg>",
        "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:c2pa=\"urn:other\"><rect/></svg>",
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- a <svg> comment -->\n<!DOCTYPE svg [ <!ENTITY a \"b>\"> ]>\n<svg xmlns=\"http://www.w3.org/2000/svg\"><desc>a > b</desc><rect/></svg>",
        "<svg:svg xmlns:svg=\"http://www.w3.org/2000/svg\"><svg:rect/></svg:svg>",
        "\uFEFF<svg xmlns=\"http://www.w3.org/2000/svg\"><text>é ü 日本</text></svg>",
    ];

    [Theory]
    [MemberData(nameof(Documents))]
    public void ASignedDocumentVerifiesAndStillParses(string svg)
    {
        string signed = Sign(svg);

        C2paVerification verification = Verify(signed);
        Assert.Empty(Failures(verification));
        Assert.Contains(verification.Status, s => s.Code == "assertion.dataHash.match");
        SvgDocument document = SvgDocument.Parse(signed.TrimStart('\uFEFF'));
        Assert.Single(document.ReadContentCredentials()!.Manifests);
        Assert.Equal(1, Count(signed, "</c2pa:manifest>"));
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void EverythingButTheStoreIsKept(string svg)
    {
        string signed = Sign(svg);
        int open = signed.IndexOf(":manifest", StringComparison.Ordinal);
        int from = signed.IndexOf('>', open) + 1;
        int to = signed.IndexOf("</", from, StringComparison.Ordinal);
        string without = signed.Remove(from, to - from);

        // The file less the Base64 text is the source with a metadata element, a namespace declaration, or both put in.
        Assert.True(without.Length >= svg.Length);
        Assert.Contains("<c2pa:manifest", without.Replace("<svg:c2pa", "<c2pa", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void ChangingAnyByteBreaksTheHash(string svg)
    {
        string signed = Sign(svg);
        int at = signed.IndexOf("<rect", StringComparison.Ordinal);
        at = at < 0 ? signed.IndexOf("<text", StringComparison.Ordinal) : at;
        at = at < 0 ? signed.IndexOf("width=\"1\"", StringComparison.Ordinal) : at;
        at = at < 0 ? signed.IndexOf("<svg", StringComparison.Ordinal) : at;
        string changed = signed.Remove(at, 1).Insert(at, "<<"[..1]) + " ";

        Assert.Contains("assertion.dataHash.mismatch", Failures(Verify(changed)));
    }

    [Fact]
    public void SigningASignedFileKeepsTheOldManifestAsParent()
    {
        string once = Sign(Plain);
        string twice = Sign(once);

        C2paVerification verification = Verify(twice);
        Assert.Empty(Failures(verification));
        Assert.Equal(2, verification.Store.Manifests.Count);
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(verification.Store.ActiveManifest!.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.Manifest);
        Assert.Equal("image/svg+xml", parent.Format);
        Assert.Equal(1, Count(twice, "</c2pa:manifest>"));
    }

    [Fact]
    public void WhatC2patoolSignedIsKept()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "images", "c2pa", "signed.svg");
        string signed = Sign(File.ReadAllText(path));

        C2paVerification verification = Verify(signed);
        Assert.Empty(Failures(verification));
        Assert.Equal(2, verification.Store.Manifests.Count);
        Assert.Empty(Failures(SvgDocument.VerifyContentCredentials(path)!));
    }

    [Fact]
    public void ASidecarLeavesTheFileAsItIs()
    {
        string folder = Directory.CreateTempSubdirectory("egami-svg-").FullName;
        try
        {
            string path = Path.Combine(folder, "a.svg");
            File.WriteAllText(path, Plain);
            C2paSigningResult result = SvgDocument.SignContentCredentials(path, Signer(), null, new C2paSigningOptions { Sidecar = true });

            Assert.Equal(Plain, File.ReadAllText(path));
            Assert.True(File.Exists(path + ".c2pa"));
            Assert.Equal(path + ".c2pa", result.SidecarPath);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task APathIsSignedInPlaceAndToAnotherFile()
    {
        string folder = Directory.CreateTempSubdirectory("egami-svg-").FullName;
        try
        {
            string source = Path.Combine(folder, "a.svg");
            string copy = Path.Combine(folder, "b.svg");
            File.WriteAllText(source, Plain);
            await SvgDocument.SignContentCredentialsAsync(source, copy, Signer(), cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(Plain, File.ReadAllText(source));
            Assert.Empty(Failures(SvgDocument.VerifyContentCredentials(copy)!));

            SvgDocument.SignContentCredentials(source, Signer());
            Assert.Empty(Failures(SvgDocument.VerifyContentCredentials(source)!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("<html/>")]
    [InlineData("not xml")]
    public void ADocumentThatIsNotAnSvgIsRefused(string text) =>
        Assert.ThrowsAny<EgamiException>(() => Sign(text));

    [Fact]
    public void UtfSixteenIsRefused()
    {
        using MemoryStream output = new();
        Assert.Throws<UnsupportedFormatException>(() => SvgDocument.SignContentCredentials(
            new MemoryStream(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Plain)).ToArray()), output, Signer()));
    }

    [Fact]
    public void ADocumentWithTwoManifestsIsRefused()
    {
        string two = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:c2pa=\"http://c2pa.org/manifest\"><metadata><c2pa:manifest>AAAA</c2pa:manifest><c2pa:manifest>AAAA</c2pa:manifest></metadata></svg>";
        Assert.Throws<CorruptDataException>(() => Sign(two));
    }

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
