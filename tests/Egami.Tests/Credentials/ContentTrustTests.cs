using System.Security.Cryptography;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;

namespace Egami.Tests.Credentials;

/// <summary>What verification takes from manifests other than the active one must be vouched for by signatures.</summary>
public sealed class ContentTrustTests
{
    private const string Parent = "urn:c2pa:parent";

    private static readonly byte[] Asset = [.. Header, .. Image];

    private static readonly byte[] OtherImage = [.. Chunk("IDAT", [9, 9, 9, 9, 9, 9, 9, 9]), .. Chunk("IEND", [])];

    private static readonly byte[] OtherAsset = [.. Header, .. OtherImage];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARedactionCountsOnlyWithAValidSignatureBehindIt(bool resigned)
    {
        byte[] parent = Manifest(Parent, [Created(), DataHash(0, 1, new byte[32])]);
        (string Label, byte[] Box) ingredient = Ingredient(parent);
        (string Label, byte[] Box) actions = Opened(ingredient);
        int length = 0;
        byte[] active = [];
        byte[] file = PngWith(l =>
        {
            length = l;
            return [parent, active = Manifest(Label, [actions, ingredient, DataHash(Header.Length, l, SHA256.HashData(Asset))])];
        });
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);

        // The parent's claim states a redaction that its signature does not back, or that is not its to make.
        byte[] redacting = Manifest(
            Parent, [Created(), DataHash(0, 1, new byte[32])],
            claim => claim["redacted_assertions"] = new object[] { "self#jumbf=/c2pa/" + Label + "/c2pa.assertions/c2pa.hash.data" },
            signatureBox: resigned ? null : SignatureBox(parent));
        (string, byte[]) signedBinding = DataHash(Header.Length, length, SHA256.HashData(Asset));
        byte[] changed = With(PngWith(l =>
        [
            redacting,
            Manifest(
                Label, [actions, ingredient, DataHash(Header.Length, l, SHA256.HashData(OtherAsset))],
                claim => ((object[])claim["created_assertions"])[2] =
                    Reference("self#jumbf=c2pa.assertions/c2pa.hash.data", signedBinding.Item2),
                signatureBox: SignatureBox(active)),
        ]), OtherImage);

        C2paVerification result = Verify(changed);
        Assert.Contains("assertion.hashedURI.mismatch", Failures(result));
        Assert.Equal(C2paValidationState.Invalid, result.State);
        Assert.False(result.IsAssetValid);
    }

    [Fact]
    public void AnUpdateManifestMayNotRedactTheBindingItRestsOn()
    {
        byte[] file = PngWith(length =>
        {
            byte[] parent = Manifest(Parent, [Created(), DataHash(Header.Length, 500, SHA256.HashData(Asset))]);
            return [parent, Update(parent, claim => claim["redacted_assertions"] =
                new object[] { "self#jumbf=/c2pa/" + Parent + "/c2pa.assertions/c2pa.hash.data" })];
        });

        C2paVerification result = Verify(file);
        Assert.Contains("claim.hardBindings.missing", Failures(result));
        Assert.False(result.IsContentValid);
        Assert.False(result.IsAssetValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUpdateManifestRestsOnlyOnASignedParent(bool resigned)
    {
        int length = 0;
        byte[] parent = [];
        byte[] update = [];
        byte[] file = PngWith(l =>
        {
            length = l;
            parent = Manifest(Parent, [Created(), DataHash(Header.Length, 500, SHA256.HashData(Asset))]);
            return [parent, update = Update(parent)];
        });
        Assert.True(Verify(file).IsAssetValid);

        // The parent is no longer the manifest the update named, with its old signature or a new one.
        byte[] replaced = Manifest(
            Parent, [Created(), DataHash(Header.Length, 500, SHA256.HashData(OtherAsset))],
            signatureBox: resigned ? null : SignatureBox(parent));
        byte[] changed = With(PngWith(_ => [replaced, update]), OtherImage);
        Assert.Equal(length, changed.Length - OtherAsset.Length);

        C2paVerification result = Verify(changed);
        Assert.Contains("claim.hardBindings.missing", Failures(result));
        Assert.Equal(C2paValidationState.Invalid, result.State);
        Assert.False(result.IsContentValid);
        Assert.False(result.IsAssetValid);
    }

    // A file made by PngWith, with other image chunks.
    private static byte[] With(byte[] file, byte[] image) => [.. file.AsSpan(0, file.Length - Image.Length), .. image];

    private static byte[] SignatureBox(byte[] manifest)
    {
        C2paManifest read = C2paManifestStore.Parse(C2paBuilder.Store(manifest)).Manifests[0];
        return manifest[^(read.SignatureBoxData.Length + 8)..];
    }

    private static (string Label, byte[] Box) Ingredient(byte[] parent) => Assertion(
        "c2pa.ingredient.v3",
        ("relationship", "parentOf"),
        ("activeManifest", Map(("url", "self#jumbf=/c2pa/" + Parent), ("hash", BoxHash(parent)))),
        ("claimSignature", Reference("self#jumbf=/c2pa/" + Parent + "/c2pa.signature", SignatureBox(parent))),
        ("validationResults", Map(("activeManifest", Map()))));

    private static (string Label, byte[] Box) Opened((string Label, byte[] Box) ingredient) => Assertion(
        "c2pa.actions.v2",
        ("actions", new object[]
        {
            Map(
                ("action", "c2pa.opened"),
                ("parameters", Map(("ingredients", new object[]
                {
                    Reference("self#jumbf=c2pa.assertions/c2pa.ingredient.v3", ingredient.Box),
                })))),
        }));

    private static byte[] Update(byte[] parent, Action<Dictionary<string, object>>? claim = null) => Manifest(
        Label,
        [Ingredient(parent), Assertion("c2pa.actions.v2", ("actions", new object[] { Map(("action", "c2pa.published")) }))],
        claim,
        update: true);
}
