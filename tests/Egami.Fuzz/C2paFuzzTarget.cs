using Egami.ContentCredentials;

namespace Egami.Fuzz;

/// <summary>
/// The c2pa fuzz target. The input is read both as a file with <see cref="Raster.ReadContentCredentials(ReadOnlyMemory{byte}, EgamiContext?)"/>
/// and as a manifest store with <see cref="C2paManifestStore.Parse"/>, which may fail only with an <see cref="EgamiException"/>.
/// Every reference a claim makes is then resolved and every signature checked. The input is also given to the parsers of
/// what a signature holds: COSE, X.509, time-stamp tokens and OCSP responses; to the box lists that hard bindings walk; and
/// verified as a file against its own credentials, with the report written as crJSON.
/// </summary>
internal static class C2paFuzzTarget
{
    private static readonly EgamiContext s_context = EgamiContext.Default with
    {
        Limits = SafetyLimits.Default with { MaxTotalBytes = 64L * 1024 * 1024, MaxMetadataBytes = 4 * 1024 * 1024 },
    };

    public static void Run(byte[] data)
    {
        Walk(() => Raster.ReadContentCredentials(data, s_context));
        Walk(() => C2paManifestStore.Parse(data, s_context));
        CoseSignature.TryRead(data, out _)?.Chain(out _);
        Certificate.TryRead(data);
        TimeStampToken.TryRead(data);
        TimeStampToken.TryReadResponse(data);
        OcspResponse.TryRead(data);
        Verify(data);
    }

    private static void Verify(byte[] data)
    {
        try
        {
            AssetReader asset = new(new MemoryStream(data), s_context.Limits);
            AssetBoxes.Read(asset, null);
            BmffBoxes.Read(asset);
            Raster.VerifyContentCredentials((ReadOnlyMemory<byte>)data, context: s_context)?.ToJson();
        }
        catch (EgamiException)
        {
        }
    }

    // Checked once to find the certificates, then with the last of each chain as a trust anchor, so paths are built.
    private static void Check(C2paManifestStore store)
    {
        ContentCredentialsOptions options = new();
        foreach (C2paSignatureVerification result in store.VerifySignatures())
        {
            if (result.Certificates.Count > 0 && Certificate.TryRead(result.Certificates[^1]) is not null)
            {
                options.TrustAnchors.Add(new C2paTrustAnchor(result.Certificates[^1]));
                options.TimeStampTrustAnchors.Add(new C2paTrustAnchor(result.Certificates[^1]));
            }
        }

        store.VerifySignatures(options);
    }

    private static void Walk(Func<C2paManifestStore?> read)
    {
        try
        {
            C2paManifestStore? store = read();
            foreach (C2paManifest manifest in store?.Manifests ?? [])
            {
                foreach (C2paHashedUri reference in manifest.Claim?.CreatedAssertions ?? [])
                {
                    store!.Resolve(manifest, reference.Url);
                }

                foreach (C2paAssertion assertion in manifest.Assertions)
                {
                    _ = assertion.Value.ValueKind;
                }
            }

            if (store is not null)
            {
                Check(store);
            }
        }
        catch (EgamiException)
        {
        }
    }
}
