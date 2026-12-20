using Egami.ContentCredentials;
using Egami.Metadata;

namespace Egami.DocSamples;

[Collection("Samples")]
public class ContentCredentials
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Read()
    {
        using SampleFiles files = new();

        #region read
        // No pixel is decoded and nothing is verified: this is what the file claims about itself.
        C2paManifestStore? store = Raster.ReadContentCredentials("signed.jpg");
        C2paManifest? manifest = store?.ActiveManifest;
        Console.WriteLine(manifest?.Claim?.GeneratorInfo is [var generator, ..] ? generator.Name : "unknown");
        foreach (C2paAction action in manifest?.Assertions.OfType<C2paActionsAssertion>().SelectMany(a => a.Actions) ?? [])
        {
            Console.WriteLine($"{action.Action} {action.When:u}");
        }
        #endregion

        #region read-async
        C2paManifestStore? same = await Raster.ReadContentCredentialsAsync("signed.jpg", cancellationToken: Ct);
        #endregion

        Assert.Equal(manifest!.Label, same!.ActiveManifest!.Label);
    }

    [Fact]
    public void Verify()
    {
        using SampleFiles files = new();

        // Stands for the trust list an app keeps: here the root of the sample's own signer.
        byte[] root = Raster.ReadContentCredentials("signed.jpg")!.VerifySignatures()[0].Certificates[^1].ToArray();
        File.WriteAllText("trust-list.pem", System.Security.Cryptography.PemEncoding.WriteString("CERTIFICATE", root));

        #region verify
        // Nothing is trusted until the app says so, and nothing is fetched unless options.Http is set.
        ContentCredentialsOptions options = new();
        foreach (C2paTrustAnchor anchor in C2paTrustAnchor.ReadPem(File.ReadAllText("trust-list.pem")))
        {
            options.TrustAnchors.Add(anchor);
        }

        C2paManifestStore store = Raster.ReadContentCredentials("signed.jpg")!;
        foreach (C2paSignatureVerification result in store.VerifySignatures(options))
        {
            Console.WriteLine($"{result.SignerSubject}: signature valid {result.IsSignatureValid}, "
                + $"signer trusted {result.IsSignerTrusted}, signed at {result.TimeStamp:u}");
            foreach (C2paStatus status in result.Status.Where(s => s.Kind == C2paStatusKind.Failure))
            {
                Console.WriteLine($"{status.Code}: {status.Explanation}");
            }
        }
        #endregion

        Assert.True(store.VerifySignatures(options)[^1].IsSignatureValid);
    }

    [Fact]
    public void Content()
    {
        using SampleFiles files = new();
        ContentCredentialsOptions options = new();

        #region content
        // Signatures, the file's own bytes and every ingredient manifest. Null when the file has no credentials.
        C2paVerification? result = Raster.VerifyContentCredentials("signed.jpg", options);
        if (result is not null)
        {
            Console.WriteLine($"{result.State}; content matches: {result.IsContentValid}");
            foreach (C2paStatus status in result.Status.Where(s => s.Kind == C2paStatusKind.Failure))
            {
                Console.WriteLine($"{status.Code} {status.Uri}: {status.Explanation}");
            }

            // The same result as crJSON, for other tools.
            File.WriteAllText("signed.json", result.ToJson());
        }
        #endregion

        Assert.True(result!.IsAssetValid);
    }

    [Fact]
    public void TrustListJson()
    {
        using SampleFiles files = new();
        byte[] root = Raster.ReadContentCredentials("signed.jpg")!.VerifySignatures()[0].Certificates[^1].ToArray();

        // Stands for the file an app downloaded, such as C2PA-TRUST-LIST.json.
        File.WriteAllText("trust-list.json", "{\"LoTE\":{\"TrustedEntitiesList\":[{\"TrustedEntityServices\":[{\"ServiceInformation\":{"
            + "\"ServiceStatus\":\"http://c2pa.org/conformance/trust-list/trusted\",\"ServiceDigitalIdentity\":{\"X509Certificates\":"
            + $"[{{\"val\":\"{Convert.ToBase64String(root)}\"}}]}}}}}}]}}]}}}}");

        #region trust-json
        // The JSON form of a list says from when, and until when, each authority was trusted; the PEM form does not.
        ContentCredentialsOptions options = new();
        foreach (C2paTrustAnchor anchor in C2paTrustAnchor.ReadJson(File.ReadAllText("trust-list.json")))
        {
            // The sample's signer is an older kind of certificate, for e-mail protection. Claim signing certificates,
            // which the C2PA trust list is for, go in options.TrustAnchors.
            options.PurposeTrustAnchors.TryAdd("1.3.6.1.5.5.7.3.4", []);
            options.PurposeTrustAnchors["1.3.6.1.5.5.7.3.4"].Add(anchor);
        }
        #endregion

        Assert.Equal(C2paValidationState.Trusted, Raster.VerifyContentCredentials("signed.jpg", options)!.State);
    }

    [Fact]
    public void Edit()
    {
        using SampleFiles files = new();
        File.Copy("signed.jpg", "photo.jpg");
        File.Copy("signed.jpg", "public.jpg");

        #region edit
        // Kept by default: the store stays, stops verifying, and a warning says whether it verified before.
        MetadataEditResult kept = Raster.EditMetadata("photo.jpg", m => m.XmpData = new XmpData { Rights = "Ada Lovelace" });
        foreach (EgamiDiagnostic warning in kept.Warnings)
        {
            Console.WriteLine($"{warning.Id}: {warning.Message}");
        }

        // Taken out on purpose.
        MetadataEditOptions remove = new() { ContentCredentials = ContentCredentialsEdit.Remove };
        Raster.EditMetadata("public.jpg", _ => { }, remove);
        #endregion

        Assert.Contains(kept.Warnings, w => w.Id == "Metadata.ContentCredentialsInvalid");
        Assert.Null(Raster.ReadContentCredentials("public.jpg"));
    }

    [Fact]
    public void Assertions()
    {
        using SampleFiles files = new();

        #region assertions
        C2paManifestStore store = Raster.ReadContentCredentials("signed.jpg")!;
        C2paManifest manifest = store.ActiveManifest!;
        foreach (C2paStatus status in store.Status.Concat(manifest.Status))
        {
            Console.WriteLine($"{status.Code}: {status.Explanation}");
        }

        foreach (C2paAssertion assertion in manifest.Assertions)
        {
            switch (assertion)
            {
                case C2paEmbeddedDataAssertion { IsThumbnail: true } thumbnail:
                    using (Raster picture = Raster.Load(thumbnail.Data))
                    {
                        Console.WriteLine($"Thumbnail {picture.Width} x {picture.Height}");
                    }

                    break;
                case C2paIngredientAssertion ingredient:
                    Console.WriteLine($"Made from {ingredient.Title}, manifest {ingredient.Manifest?.Label ?? "none"}");
                    break;
                default:
                    Console.WriteLine($"{assertion.Label}: {assertion.Value}");
                    break;
            }
        }
        #endregion
    }
}
