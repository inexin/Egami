using Egami.ContentCredentials;

namespace Egami.Fuzz;

/// <summary>
/// The c2pa fuzz target. The input is read both as a file with <see cref="Raster.ReadContentCredentials(ReadOnlyMemory{byte}, EgamiContext?)"/>
/// and as a manifest store with <see cref="C2paManifestStore.Parse"/>, which may fail only with an <see cref="EgamiException"/>.
/// Every reference a claim makes is then resolved.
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
        }
        catch (EgamiException)
        {
        }
    }
}
