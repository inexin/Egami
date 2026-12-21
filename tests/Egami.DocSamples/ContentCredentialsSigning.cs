using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.ContentCredentials;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class ContentCredentialsSigning
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Stands for what a certificate authority issues an app: the signing key, its certificate and the authority's own. A real
    // app loads them from a certificate store, a file or a key vault.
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
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();

        #region sign
        // The key stays in your object. The chain starts with the certificate that holds the key's public half.
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        // What was done, besides the opening of the file, which Egami records.
        C2paManifestBuilder manifest = new() { Title = "duck.jpg" };
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Cropped)
        {
            When = DateTimeOffset.UtcNow,
            Description = "Cropped to the bird.",
        });

        // The file is replaced once the new one is complete. Pixels are not decoded or changed.
        C2paSigningResult result = Raster.SignContentCredentials("duck.jpg", signer, manifest);
        foreach (EgamiDiagnostic warning in result.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }
        #endregion

        ContentCredentialsOptions options = new() { TrustAnchors = { new C2paTrustAnchor(authority) } };
        C2paVerification verified = Raster.VerifyContentCredentials("duck.jpg", options)!;
        Assert.Equal(C2paValidationState.Trusted, verified.State);
        Assert.True(verified.IsAssetValid);
        Assert.Equal(result.ManifestLabel, verified.Store.ActiveManifest!.Label);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        key.Dispose();
    }

    [Fact]
    public void SignWithKeyFiles()
    {
        using SampleFiles files = new();
        (ECDsa made, byte[] leaf, byte[] authority) = Credential();
        File.WriteAllText("chain.pem", PemEncoding.WriteString("CERTIFICATE", leaf) + "\n" + PemEncoding.WriteString("CERTIFICATE", authority) + "\n");
        File.WriteAllText("key.pem", made.ExportPkcs8PrivateKeyPem());
        File.WriteAllText("key-encrypted.pem", made.ExportEncryptedPkcs8PrivateKeyPem("a password", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2000)));
        using (X509Certificate2 own = X509CertificateLoader.LoadCertificate(leaf).CopyWithPrivateKey(made))
        {
            X509Certificate2Collection both = [own, X509CertificateLoader.LoadCertificate(authority)];
            File.WriteAllBytes("signer.pfx", both.Export(X509ContentType.Pfx, "a password")!);
        }

        #region sign-from-pem
        // A PEM file with the certificates, the signer's first, and one with the key. .NET reads both; the password of an
        // encrypted key is passed to it, from where your app keeps it (an environment variable, a secret store), never from code.
        using X509Certificate2 certificate = X509Certificate2.CreateFromEncryptedPemFile("chain.pem", "a password", "key-encrypted.pem");
        X509Certificate2Collection chain = [];
        chain.ImportFromPemFile("chain.pem");
        using ECDsa key = certificate.GetECDsaPrivateKey()!;
        C2paSigner fromPem = C2paSigner.Create(key, [.. chain.Select(c => (ReadOnlyMemory<byte>)c.RawData)]);
        Raster.SignContentCredentials("duck.jpg", fromPem);
        #endregion

        ContentCredentialsOptions options = new() { TrustAnchors = { new C2paTrustAnchor(authority) } };
        Assert.Equal(C2paValidationState.Trusted, Raster.VerifyContentCredentials("duck.jpg", options)!.State);

        #region sign-from-pfx
        // A PKCS #12 file holds the key and the whole chain.
        X509Certificate2Collection all = X509CertificateLoader.LoadPkcs12CollectionFromFile("signer.pfx", "a password");
        X509Certificate2 signing = all.First(c => c.HasPrivateKey);
        using ECDsa pfxKey = signing.GetECDsaPrivateKey()!;
        C2paSigner fromPfx = C2paSigner.Create(
            pfxKey, [(ReadOnlyMemory<byte>)signing.RawData, .. all.Where(c => !c.HasPrivateKey).Select(c => (ReadOnlyMemory<byte>)c.RawData)]);
        Raster.SignContentCredentials("duck.png", fromPfx);
        #endregion

        Assert.Equal(C2paValidationState.Trusted, Raster.VerifyContentCredentials("duck.png", options)!.State);
        made.Dispose();
    }

    [Fact]
    public async Task SignWithAService()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();

        // Stands for a hardware module or a cloud key vault, which signs and never gives the key out.
        async ValueTask<byte[]> VaultSignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return key.SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        #region sign-callback
        // For ECDSA the callback returns the two integers r and s side by side, not a DER sequence. Ed25519 keys, which .NET
        // has no type for, sign this way too, with C2paSignatureAlgorithm.EdDsa.
        C2paSigner signer = C2paSigner.FromCallback(C2paSignatureAlgorithm.Es256, [leaf, authority], VaultSignAsync);
        C2paSigningResult result = await Raster.SignContentCredentialsAsync("duck.png", signer, cancellationToken: Ct);
        Console.WriteLine($"{result.ManifestLabel}: {result.StoreLength} bytes");
        #endregion

        ContentCredentialsOptions options = new() { TrustAnchors = { new C2paTrustAnchor(authority) } };
        Assert.True(Raster.VerifyContentCredentials("duck.png", options)!.IsAssetValid);
        key.Dispose();
    }

    [Fact]
    public void SignANewCreation()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-created
        // A picture that did not start as another file: said by its source type, which is also what `c2pa.created` carries.
        C2paManifestBuilder manifest = new()
        {
            Title = "Pond at dawn",
            DigitalSourceType = C2paDigitalSourceType.DigitalCapture,
            Generator = new C2paGenerator { Name = "Fabrikam Camera", Version = "2.1" },
        };
        manifest.AddAssertion("com.fabrikam.lens", new Dictionary<string, object?> { ["focalLength"] = 35, ["aperture"] = 1.8 });
        Raster.SignContentCredentials("duck.png", signer, manifest);
        #endregion

        C2paManifest active = Raster.ReadContentCredentials("duck.png")!.ActiveManifest!;
        Assert.Equal("c2pa.created", active.Assertions.OfType<C2paActionsAssertion>().Single().Actions[0].Action);
        Assert.Equal(35, active.FindAssertion("com.fabrikam.lens")!.Value.GetProperty("focalLength").GetInt32());
        key.Dispose();
    }

    [Fact]
    public void SignAFileThatHasCredentials()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-ingredient
        // signed.jpg has Content Credentials: they are checked, kept, and recorded as the parent's.
        C2paManifestBuilder manifest = new();

        // Another file that went into the picture. Its credentials, if it has any, are checked and kept too.
        manifest.Ingredients.Add(C2paIngredient.FromFile("egret.png"));

        C2paSigningResult result = Raster.SignContentCredentials("signed.jpg", signer, manifest);
        Console.WriteLine($"The file's own credentials were {result.ParentState}.");
        foreach (C2paStatus status in result.ParentStatus.Where(s => s.Kind == C2paStatusKind.Failure))
        {
            Console.WriteLine($"{status.Code}: {status.Explanation}");
        }
        #endregion

        C2paVerification verified = Raster.VerifyContentCredentials("signed.jpg")!;
        Assert.True(verified.Store.Manifests.Count >= 2);
        Assert.NotNull(result.ParentState);
        Assert.Equal(result.ManifestLabel, verified.Store.ActiveManifest!.Label);
        Assert.True(verified.IsContentValid);
        key.Dispose();
    }

    [Fact]
    public void SignWithASidecar()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);
        byte[] before = File.ReadAllBytes("scan.tif");

        #region sign-sidecar
        // Any format can be signed with a .c2pa file beside it. The picture is not touched, and the credentials hold only for
        // these exact bytes: scan.tif.c2pa has to travel with the file.
        C2paSigningResult result = Raster.SignContentCredentials(
            "scan.tif", signer, options: new C2paSigningOptions { Sidecar = true });
        Console.WriteLine(result.SidecarPath);

        // Verifying the path finds the sidecar.
        C2paVerification? check = Raster.VerifyContentCredentials("scan.tif");
        #endregion

        Assert.Equal(before, File.ReadAllBytes("scan.tif"));
        Assert.Equal(Path.GetFullPath("scan.tif.c2pa"), Path.GetFullPath(result.SidecarPath!));
        Assert.True(check!.IsContentValid);
        key.Dispose();
    }

    [Fact]
    public void SignToAnotherFileOrAStream()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-streams
        // The source stays as it is. Put a relationship on an ingredient to say it was placed into the picture (componentOf, the
        // default) or only used as input (inputTo).
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromFile("egret.png", C2paRelationship.InputTo));
        C2paSigningResult toFile = Raster.SignContentCredentials("duck.jpg", "duck-signed.jpg", signer, manifest);

        using FileStream source = File.OpenRead("duck.png");
        using FileStream destination = File.Create("duck-signed.png");
        C2paSigningResult toStream = Raster.SignContentCredentials(source, destination, signer);
        #endregion

        Assert.True(Raster.VerifyContentCredentials("duck-signed.jpg")!.IsContentValid);
        Assert.NotEqual(toFile.ManifestLabel, toStream.ManifestLabel);
        key.Dispose();
    }

    [Fact]
    public void SignAfterAnEdit()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-after-edit
        // An edit invalidates the credentials the file had. Sign afterwards and the new manifest keeps the old one as the
        // parent, with what the check found: the history stays, and says the file changed.
        Raster.EditMetadata("signed.jpg", m => m.XmpData = new XmpData { Rights = "Ada Lovelace" });
        C2paSigningResult result = Raster.SignContentCredentials(
            "signed.jpg", signer, new C2paManifestBuilder(), new C2paSigningOptions { RequireValidParent = false });
        Console.WriteLine(result.Warnings.Any(w => w.Id == "Signing.ParentInvalid"));
        #endregion

        Assert.Contains(result.Warnings, w => w.Id == "Signing.ParentInvalid");
        Assert.True(Raster.VerifyContentCredentials("signed.jpg")!.IsContentValid);
        key.Dispose();
    }

    [Fact]
    public void SignWhileEditingMetadata()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region edit-sign
        // The metadata is written once and the manifest once, from the same pass: no pixel is decoded. The file's own credentials are
        // checked first and kept as the parent, and the new manifest records the edit as c2pa.edited.metadata.
        MetadataEditOptions options = new() { Sign = new MetadataEditSigning(signer) };
        MetadataEditResult result = Raster.EditMetadata(
            "signed.jpg", m => m.XmpData = new XmpData { Rights = "Ada Lovelace" }, options);
        Console.WriteLine($"{result.Signing!.ManifestLabel}: the file's own credentials were {result.Signing.ParentState}.");
        #endregion

        C2paVerification verified = Raster.VerifyContentCredentials("signed.jpg")!;
        Assert.True(verified.IsContentValid);
        Assert.True(verified.Store.Manifests.Count >= 2);
        Assert.DoesNotContain(result.Warnings, w => w.Id == "Metadata.ContentCredentialsInvalid");
        Assert.Equal(["c2pa.opened", "c2pa.edited.metadata"], verified.Store.ActiveManifest!.Assertions.OfType<C2paActionsAssertion>().Single().Actions.Select(a => a.Action));
        key.Dispose();
    }

    [Fact]
    public void SignAHeifFile()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-formats
        // The same call for every format that can hold a store: JPEG (also with Ultra HDR and other extra pictures), PNG, TIFF
        // and DNG, GIF, WebP, JPEG XL, HEIF, HEIC and AVIF. A bare JPEG XL codestream is put in a container first.
        foreach (string path in new[] { "photo.heic", "duck.avif", "duck.jxl", "pan.gif", "scan.tif" })
        {
            Raster.SignContentCredentials(path, signer);
        }
        #endregion

        foreach (string path in new[] { "photo.heic", "duck.avif", "duck.jxl", "pan.gif", "scan.tif" })
        {
            Assert.True(Raster.VerifyContentCredentials(path)!.IsContentValid, path);
        }

        key.Dispose();
    }

    // A time stamp authority that is down: the sample's own stand-in, so that no sample asks a server on the internet.
    private sealed class Unavailable : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(System.Net.HttpStatusCode.ServiceUnavailable);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    [Fact]
    public void SignWithATimeStamp()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);
        using HttpClient http = new(new Unavailable());

        #region time-stamp
        // Nothing is fetched unless you pass a client and an address: here, the signature is sent to a time stamp authority
        // (RFC 3161), and the certificate chain of the signer is sent to the OCSP responders its certificates name.
        C2paSigningOptions options = new()
        {
            Http = http,
            TimeStampUrl = new Uri("http://timestamp.example/tsa"),
            StapleOcsp = true,
        };
        C2paSigningResult result = Raster.SignContentCredentials("duck.jpg", signer, options: options);

        // An authority that does not answer is a warning, and the file is signed without a time stamp. Set RequireTimeStamp
        // to refuse to sign instead.
        foreach (EgamiDiagnostic warning in result.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }
        #endregion

        Assert.Contains(result.Warnings, w => w.Id == "Signing.TimeStampFailed");
        Assert.Contains(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        Assert.True(Raster.VerifyContentCredentials("duck.jpg")!.IsContentValid);
        key.Dispose();
    }

    [Fact]
    public void SignWithThumbnails()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region thumbnails
        // A JPEG of the file (1024 pixels on its long side at most) and one of the file it was made from go in the manifest.
        Raster.SignContentCredentials("signed.jpg", signer, options: new C2paSigningOptions { Thumbnails = true });
        C2paManifest active = Raster.ReadContentCredentials("signed.jpg")!.ActiveManifest!;
        Console.WriteLine(active.FindAssertion("c2pa.thumbnail.claim")?.Data.Length);
        #endregion

        Assert.NotNull(active.FindAssertion("c2pa.thumbnail.claim"));
        Assert.NotNull(active.FindAssertion("c2pa.thumbnail.ingredient"));
        key.Dispose();
    }

    [Fact]
    public void UpdateTheCredentialsOfAFile()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region update
        // Leave room in the store when you sign, for the updates that may come.
        Raster.SignContentCredentials("duck.jpg", signer, options: new C2paSigningOptions { UpdateRoom = 8000 });

        // Later, say that the file was published. No pixel and no byte outside the store changes, so the manifest that was
        // signed first still verifies, and the new one, an update manifest, has it as its parent.
        C2paManifestBuilder published = new();
        published.Actions.Add(new C2paActionEntry(C2paActionName.Published));
        Raster.UpdateContentCredentials("duck.jpg", signer, published);

        // Without the room, or with an update that says more than the room holds, InvalidOperationException says so and the
        // file is left as it was.
        #endregion

        C2paVerification verified = Raster.VerifyContentCredentials("duck.jpg")!;
        Assert.True(verified.IsContentValid);
        Assert.Equal(C2paManifestKind.Update, verified.Store.ActiveManifest!.Kind);
        key.Dispose();
    }

    [Fact]
    public void SignWhileSaving()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region sign-on-save
        // The raster is encoded as usual, and the file that reaches the disk is signed. The file it was loaded from is the
        // parent: its credentials, if it has any, are checked and kept.
        using Raster<Rgb8> raster = Raster.Load<Rgb8>("duck.jpg");
        raster.Apply(o => o.Resize(200, 0));
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Resized));
        raster.Save("small.jpg", new JpegWriterOptions
        {
            ContentCredentials = new C2paSaveSigning(signer, "duck.jpg") { Manifest = manifest },
        });
        #endregion

        C2paVerification verified = Raster.VerifyContentCredentials("small.jpg")!;
        Assert.True(verified.IsContentValid);
        Assert.Equal(["c2pa.opened", "c2pa.resized"], verified.Store.ActiveManifest!.Assertions.OfType<C2paActionsAssertion>().Single().Actions.Select(a => a.Action));
        key.Dispose();
    }

    [Fact]
    public void RecordWhatAModelDidAndWhatMayBeDoneWithTheFile()
    {
        using SampleFiles files = new();
        (ECDsa key, byte[] leaf, byte[] authority) = Credential();
        C2paSigner signer = C2paSigner.Create(key, [leaf, authority]);

        #region assertion-builders
        C2paManifestBuilder manifest = new();

        // c2pa.ai-disclosure: the model, how a person took part, and the field of science.
        manifest.AddAiDisclosure(
            "c2pa.types.model.pytorch", modelName: "Painter", humanOversightLevel: C2paOversightLevel.HumanValidated,
            scientificDomains: ["cs.CV"]);

        // What the owner allows done with the file (cawg.training-mining).
        manifest.AddTrainingMining(
        [
            new C2paTrainingMiningEntry(C2paTrainingUse.AiGenerativeTraining, C2paTrainingUse.NotAllowed, null),
            new C2paTrainingMiningEntry(C2paTrainingUse.DataMining, C2paTrainingUse.Allowed, null),
        ]);

        // c2pa.metadata: XMP values you vouch for, as JSON-LD. The @context is written from the prefixes.
        manifest.AddMetadata(new Dictionary<string, object?> { ["tiff:Make"] = "Acme", ["exif:FNumber"] = 4.0 });

        Raster.SignContentCredentials("duck.jpg", signer, manifest);
        #endregion

        C2paManifest active = Raster.ReadContentCredentials("duck.jpg")!.ActiveManifest!;
        Assert.NotNull(active.FindAssertion("c2pa.ai-disclosure"));
        Assert.NotNull(active.FindAssertion("cawg.training-mining"));
        Assert.NotNull(active.FindAssertion("c2pa.metadata"));
        key.Dispose();
    }
}
