using Egami.ContentCredentials;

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
