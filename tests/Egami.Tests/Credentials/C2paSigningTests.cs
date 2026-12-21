using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Egami.ContentCredentials;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Signing files with Content Credentials, and checking them with the validator that reads them.</summary>
public class C2paSigningTests
{
    private static readonly TestCertificate Intermediate = Pki.Issue("Intermediate", Root, CertificateShape.Ca);
    private static readonly TestCertificate Signing = Pki.Issue("Signing", Intermediate, new CertificateShape());

    internal static C2paSigningOptions Now(Action<C2paSigningOptions>? change = null) => new() { Time = Pki.Now };

    internal static C2paSigner EcSigner(TestCertificate? certificate = null, bool full = false)
    {
        TestCertificate leaf = certificate ?? Leaf;
        return C2paSigner.Create((ECDsa)leaf.Key.Native!, [leaf.Data], full);
    }

    /// <summary>A plain image whose pixels differ from place to place, as a JPEG or PNG file.</summary>
    internal static byte[] Image(bool jpeg, int width = 24, int height = 16, byte shade = 0)
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image.Frames[0].Plane.Row(y)[x] = new Rgb8((byte)(x * 9 + shade), (byte)(y * 15), (byte)(x ^ y));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, jpeg ? JpegFormat.Info : Egami.Formats.Png.PngFormat.Info);
        return stream.ToArray();
    }

    internal static (byte[] File, C2paSigningResult Result) Sign(
        byte[] source, C2paSigner? signer = null, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null,
        EgamiContext? context = null)
    {
        using MemoryStream output = new();
        C2paSigningResult result = Raster.SignContentCredentials(
            new MemoryStream(source, false), output, signer ?? EcSigner(), manifest, options ?? Now(), context);
        return (output.ToArray(), result);
    }

    private static C2paManifest Active(byte[] file, ContentCredentialsOptions? options = null) =>
        Verify(file, options).Store.ActiveManifest!;

    private static void SamePixels(byte[] before, byte[] after)
    {
        using Raster<Rgba8> was = Raster.Load<Rgba8>(before);
        using Raster<Rgba8> now = Raster.Load<Rgba8>(after);
        Assert.Equal((was.Width, was.Height), (now.Width, now.Height));
        for (int y = 0; y < was.Height; y++)
        {
            Assert.True(was.Frames[0].Plane.Row(y).SequenceEqual(now.Frames[0].Plane.Row(y)));
        }
    }

    private static C2paActionsAssertion Actions(C2paManifest manifest) =>
        Assert.IsType<C2paActionsAssertion>(manifest.FindAssertion("c2pa.actions.v2"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASignedFileVerifiesAsTrusted(bool jpeg)
    {
        byte[] source = Image(jpeg);
        (byte[] file, C2paSigningResult result) = Sign(source);
        C2paVerification verification = Verify(file);
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.True(verification.IsAssetValid);
        Assert.Contains("assertion.dataHash.match", Codes(verification));
        Assert.Empty(Failures(verification));
        Assert.Equal(result.ManifestLabel, verification.Store.ActiveManifest!.Label);
        Assert.StartsWith("urn:c2pa:", result.ManifestLabel, StringComparison.Ordinal);
        Assert.Null(result.ParentState);
        SamePixels(source, file);
        Assert.Equal(file.Length - source.Length, (int)result.StoreLength + (jpeg ? (((int)result.StoreLength - 8 + 65_516) / 65_517 * 20) - 8 : 12));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheManifestOpensTheFileAndRecordsItAsTheParent(bool jpeg)
    {
        (byte[] file, _) = Sign(Image(jpeg));
        C2paManifest active = Active(file);
        C2paActionsAssertion actions = Actions(active);
        C2paAction first = Assert.Single(actions.Actions);
        Assert.Equal("c2pa.opened", first.Action);
        Assert.True(actions.AllActionsIncluded);
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.Equal(jpeg ? "image/jpeg" : "image/png", parent.Format);
        Assert.Null(parent.ActiveManifest);
        Assert.Single(first.Ingredients);
        Assert.Equal("self#jumbf=c2pa.assertions/c2pa.ingredient.v3", first.Ingredients[0].Url);
        Assert.Equal("Egami", active.Claim!.GeneratorInfo[0].Name);
        Assert.Equal("2.5.0", active.Claim.GeneratorInfo[0].SpecVersion);
        Assert.Equal(2, active.Claim.Version);
        Assert.Equal("sha256", active.Claim.Algorithm);
    }

    [Fact]
    public void TheSignatureNamesTheAlgorithmTheChainAndTheClaimedTime()
    {
        (byte[] file, _) = Sign(Image(true), EcSigner());
        CoseSignature cose = CoseSignature.TryRead(Active(file).SignatureData, out _)!;
        Assert.Equal(-7, cose.Algorithm?.Number);
        Assert.Single(cose.Chain(out _)!);
        Assert.Equal(Pki.Now.ToUnixTimeSeconds(), cose.ProtectedHeaders["iat"]?.Integer);
    }

    [Fact]
    public void AnIntermediateIsInTheChainAndTheRootIsLeftOut()
    {
        C2paSigner signer = C2paSigner.Create((ECDsa)Signing.Key.Native!, [Signing.Data, Intermediate.Data, Root.Data]);
        Assert.Equal(2, signer.Chain.Count);
        (byte[] file, C2paSigningResult result) = Sign(Image(false), signer);
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);
        Assert.DoesNotContain(result.Warnings, w => w.Id == "Signing.CredentialInvalid");
    }

    [Fact]
    public void ANewClaimIsMadeEachTime()
    {
        byte[] source = Image(true);
        (byte[] one, C2paSigningResult a) = Sign(source);
        (byte[] two, C2paSigningResult b) = Sign(source);
        Assert.NotEqual(a.ManifestLabel, b.ManifestLabel);
        Assert.NotEqual(one, two);
    }

    [Fact]
    public void SigningWithoutATimeStampIsWarnedOfWithTheEndDate()
    {
        (_, C2paSigningResult result) = Sign(Image(true));
        EgamiDiagnostic warning = Assert.Single(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        Assert.Contains("2027-01-01", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticsGetTheWarnings()
    {
        List<EgamiDiagnostic> seen = [];
        EgamiContext context = new() { Diagnostics = seen.Add };
        Sign(Image(true), context: context);
        Assert.Contains(seen, d => d.Id == "Signing.NoTimeStamp");
    }

    [Fact]
    public void TheClaimedTimeCanBeLeftOut()
    {
        (byte[] file, _) = Sign(Image(true), options: new C2paSigningOptions { Time = Pki.Now, ClaimedTime = false });
        CoseSignature cose = CoseSignature.TryRead(Active(file).SignatureData, out _)!;
        Assert.Null(cose.ProtectedHeaders["iat"]);
    }
}
