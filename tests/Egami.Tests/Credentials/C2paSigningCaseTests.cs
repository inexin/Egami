using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

using Egami.ContentCredentials;
using Egami.Formats.Bmp;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

#pragma warning disable SYSLIB5006 // .NET's ML-DSA is only used to sign with, where the operating system has it.

/// <summary>An ML-DSA key (FIPS 204) for the certificates and signatures of the tests.</summary>
internal sealed class MlDsaTestKey : TestKey
{
    private readonly MLDsa _key;
    private readonly string _oid;

    internal MlDsaTestKey(MLDsaAlgorithm algorithm, int number, string oid)
    {
        _key = MLDsa.GenerateKey(algorithm);
        CoseAlgorithm = number;
        _oid = oid;
    }

    internal MLDsa Key => _key;

    internal override int CoseAlgorithm { get; }

    internal override PublicKey Public => new(new Oid(_oid), null!, new AsnEncodedData(_key.ExportMLDsaPublicKey()));

    internal override byte[] Sign(byte[] data, int algorithm) => _key.SignData(data);
}

/// <summary>Signing files: every algorithm, tampering, parents and ingredients, sidecars, and the room the signature takes.</summary>
public class C2paSigningCaseTests
{
    private static readonly TestCertificate Weak = Pki.Issue("No purpose", Root, new CertificateShape { Purposes = [] });

    internal static (C2paSigner Signer, TestCertificate Certificate) SignerFor(string name)
    {
        switch (name)
        {
            case "ES256" or "ESP256":
                TestCertificate p256 = Pki.Issue(name, Root, new CertificateShape(), TestKey.Ec(System.Security.Cryptography.ECCurve.NamedCurves.nistP256));
                return (C2paSigner.Create((ECDsa)p256.Key.Native!, [p256.Data], name == "ESP256"), p256);
            case "ES384":
                TestCertificate p384 = Pki.Issue(name, Root, new CertificateShape(), TestKey.Ec(System.Security.Cryptography.ECCurve.NamedCurves.nistP384));
                return (C2paSigner.Create((ECDsa)p384.Key.Native!, [p384.Data]), p384);
            case "ES512":
                TestCertificate p521 = Pki.Issue(name, Root, new CertificateShape(), TestKey.Ec(System.Security.Cryptography.ECCurve.NamedCurves.nistP521));
                return (C2paSigner.Create((ECDsa)p521.Key.Native!, [p521.Data]), p521);
            case "PS256" or "PS384" or "PS512":
                TestCertificate rsa = Pki.Issue(name, Root, new CertificateShape(), TestKey.Rsa());
                C2paSignatureAlgorithm algorithm = Enum.Parse<C2paSignatureAlgorithm>(name, ignoreCase: true);
                return (C2paSigner.Create((RSA)rsa.Key.Native!, [rsa.Data], algorithm), rsa);
            case "EdDSA":
                TestKey ed = TestKey.Edwards(SHA256.HashData("seed"u8));
                TestCertificate edCertificate = Pki.Issue(name, Root, new CertificateShape(), ed);
                return (C2paSigner.FromCallback(C2paSignatureAlgorithm.EdDsa, [edCertificate.Data], data => ed.Sign(data.ToArray(), -8)), edCertificate);
            default:
                Assert.SkipUnless(MLDsa.IsSupported, "The operating system has no ML-DSA.");
                (MLDsaAlgorithm parameters, int number, string oid) = name switch
                {
                    "ML-DSA-44" => (MLDsaAlgorithm.MLDsa44, -48, "2.16.840.1.101.3.4.3.17"),
                    "ML-DSA-65" => (MLDsaAlgorithm.MLDsa65, -49, "2.16.840.1.101.3.4.3.18"),
                    _ => (MLDsaAlgorithm.MLDsa87, -50, "2.16.840.1.101.3.4.3.19"),
                };
                MlDsaTestKey key = new(parameters, number, oid);
                TestCertificate certificate = Pki.Issue(name, Root, new CertificateShape(), key);
                return (C2paSigner.Create(key.Key, [certificate.Data]), certificate);
        }
    }

    [Theory]
    [InlineData("ES256", true)]
    [InlineData("ES384", false)]
    [InlineData("ES512", true)]
    [InlineData("ESP256", false)]
    [InlineData("PS256", true)]
    [InlineData("PS384", false)]
    [InlineData("PS512", true)]
    [InlineData("EdDSA", false)]
    [InlineData("ML-DSA-44", true)]
    [InlineData("ML-DSA-65", false)]
    [InlineData("ML-DSA-87", true)]
    public void EveryAlgorithmSignsAndVerifies(string name, bool jpeg)
    {
        (C2paSigner signer, _) = SignerFor(name);
        byte[] source = Image(jpeg);
        (byte[] file, C2paSigningResult result) = Sign(source, signer);
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Contains("claimSignature.validated", Codes(verification));
        Assert.DoesNotContain(result.Warnings, w => w.Id == "Signing.CredentialInvalid");
        SamePixels(source, file);
    }

    private static void SamePixels(byte[] before, byte[] after)
    {
        using Raster<Egami.Pixels.Rgba8> was = Raster.Load<Egami.Pixels.Rgba8>(before);
        using Raster<Egami.Pixels.Rgba8> now = Raster.Load<Egami.Pixels.Rgba8>(after);
        for (int y = 0; y < was.Height; y++)
        {
            Assert.True(was.Frames[0].Plane.Row(y).SequenceEqual(now.Frames[0].Plane.Row(y)));
        }
    }

    // ---- tampering -------------------------------------------------------------------------------------------------------------

    private static byte[] Changed(byte[] file, int index)
    {
        byte[] copy = [.. file];
        copy[index] ^= 0x01;
        return copy;
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 17)]
    public void AChangedPixelByteBreaksTheHardBinding(bool jpeg, int fromEnd)
    {
        (byte[] file, _) = Sign(Image(jpeg));
        C2paVerification verification = Verify(Changed(file, file.Length - fromEnd));
        Assert.Contains("assertion.dataHash.mismatch", Failures(verification));
        Assert.False(verification.IsContentValid);
        Assert.False(verification.IsAssetValid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChangedClaimBreaksTheSignature(bool jpeg)
    {
        (byte[] file, _) = Sign(Image(jpeg));
        int at = file.AsSpan().IndexOf("xmp:iid:"u8) + 10;
        Assert.Contains("claimSignature.mismatch", Failures(Verify(Changed(file, at))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChangedAssertionBreaksItsHash(bool jpeg)
    {
        (byte[] file, _) = Sign(Image(jpeg));
        int at = file.AsSpan().IndexOf("c2pa.opened"u8) + 7;
        Assert.Contains("assertion.hashedURI.mismatch", Failures(Verify(Changed(file, at))));
    }

    [Fact]
    public void AChangedSignatureIsRejected()
    {
        (byte[] file, _) = Sign(Image(false));
        C2paManifest active = Active(file);
        int at = file.AsSpan().IndexOf(active.SignatureData.Span) + active.SignatureData.Length - 3;
        Assert.Contains("claimSignature.mismatch", Failures(Verify(Changed(file, at))));
    }

    private static C2paManifest Active(byte[] file) => Verify(file).Store.ActiveManifest!;

    // ---- the hard binding ------------------------------------------------------------------------------------------------------

    private static (long Start, long Length, int Pad) HardBinding(byte[] file)
    {
        JsonElement value = Active(file).FindAssertion("c2pa.hash.data")!.Value;
        JsonElement range = value.GetProperty("exclusions")[0];
        return (range.GetProperty("start").GetInt64(), range.GetProperty("length").GetInt64(), value.GetProperty("pad").GetString()!.Length);
    }

    [Fact]
    public void ThePngExclusionCoversTheWholeChunk()
    {
        (byte[] file, C2paSigningResult result) = Sign(Image(false));
        (long start, long length, _) = HardBinding(file);
        Assert.Equal(result.StoreLength + 12, length);
        Assert.Equal("caBX"u8.ToArray(), file.AsSpan((int)start + 4, 4).ToArray());
        Assert.Equal((uint)result.StoreLength, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)start)));

        // The CRC of the chunk is the real one.
        uint crc = Egami.Formats.Crc32.Update(0, file.AsSpan((int)start + 4, (int)result.StoreLength + 4));
        Assert.Equal(crc, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)(start + length - 4))));
        Assert.True(file.AsSpan(8).IndexOf("IDAT"u8) > (int)start - 8);
    }

    [Fact]
    public void TheJpegExclusionCoversEverySegmentWhole()
    {
        (byte[] file, C2paSigningResult result) = Sign(Image(true));
        (long start, long length, _) = HardBinding(file);
        Assert.Equal(0xFF, file[start]);
        Assert.Equal(0xEB, file[start + 1]);
        Assert.Equal(result.StoreLength - 8 + 20, length);
        Assert.Equal((byte)'J', file[start + 4]);
        Assert.Equal((byte)'P', file[start + 5]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)start + 8)));

        // Each segment repeats the length and type of the box, and the segment ends where the exclusion does.
        Assert.Equal((uint)result.StoreLength, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)start + 12)));
        Assert.Equal(0xFF, file[start + length]);
    }

    [Fact]
    public void AStoreOverSixtyFourKilobytesIsSplitIntoSegments()
    {
        C2paManifestBuilder manifest = new();
        manifest.AddAssertion("com.fabrikam.big", new Dictionary<string, object?> { ["data"] = new byte[150_000] });
        (byte[] file, C2paSigningResult result) = Sign(Image(true), manifest: manifest);
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);
        (long start, long length, _) = HardBinding(file);
        int segments = (int)((result.StoreLength - 8 + 65_516) / 65_517);
        Assert.Equal(3, segments);
        Assert.Equal((segments * 20) + result.StoreLength - 8, length);
        int at = (int)start;
        for (int i = 1; i <= segments; i++)
        {
            Assert.Equal(0xFF, file[at]);
            Assert.Equal(0xEB, file[at + 1]);
            Assert.Equal((uint)i, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8)));
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
        }

        Assert.Equal(start + length, at);
    }

    [Fact]
    public void TheStoreGoesAfterTheLeadingApplicationSegments()
    {
        byte[] source = Image(true);
        (byte[] file, _) = Sign(source);
        (long start, _, _) = HardBinding(file);
        int at = 2;
        while (at < start)
        {
            Assert.Equal(0xFF, source[at]);
            Assert.True(source[at + 1] is 0xE0 or 0xE1);
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(at + 2));
        }

        Assert.Equal(start, at);
    }

    // A.3.1: the instance number ties the segments of one box together, so a box that is not ours keeps its number.
    [Fact]
    public void TheStoreTakesAnInstanceNumberOtherJumbfBoxesLeaveFree()
    {
        byte[] source = Image(true);
        byte[] other =
        [
            0xFF, 0xEB, 0, 22, (byte)'J', (byte)'P', 0, 1, 0, 0, 0, 1, 0, 0, 0, 12, (byte)'f', (byte)'r', (byte)'e', (byte)'e', 1, 2, 3, 4,
        ];
        int at = 2;
        while (source[at + 1] == 0xE0)
        {
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(at + 2));
        }

        byte[] tagged = [.. source.AsSpan(0, at), .. other, .. source.AsSpan(at)];
        (byte[] file, _) = Sign(tagged);
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);
        (long start, _, _) = HardBinding(file);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan((int)start + 6)));
        Assert.True(file.AsSpan().IndexOf(other) >= 0);
    }

    [Fact]
    public void ThePngStoreComesBeforeTheFirstImageChunk()
    {
        (byte[] file, _) = Sign(Image(false));
        Assert.True(file.AsSpan().IndexOf("caBX"u8) < file.AsSpan().IndexOf("IDAT"u8));
    }

    // ---- parents ---------------------------------------------------------------------------------------------------------------

    private static C2paSigningOptions Trusting() => new() { Time = Pki.Now, Validation = Options() };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASignedFileKeepsItsHistoryAsTheParent(bool jpeg)
    {
        (byte[] one, C2paSigningResult first) = Sign(Image(jpeg), options: Trusting());
        (byte[] two, C2paSigningResult second) = Sign(one, options: Trusting());
        C2paVerification verification = Verify(two);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal(2, verification.Store.Manifests.Count);
        Assert.Equal(first.ManifestLabel, verification.Store.Manifests[0].Label);
        Assert.Equal(second.ManifestLabel, verification.Store.Manifests[1].Label);
        Assert.Equal(Active(one).Data.ToArray(), verification.Store.Manifests[0].Data.ToArray());
        Assert.Equal(C2paValidationState.Trusted, second.ParentState);
        Assert.DoesNotContain(second.Warnings, w => w.Id == "Signing.ParentInvalid");

        C2paManifest active = verification.Store.ActiveManifest!;
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.Equal("self#jumbf=/c2pa/" + first.ManifestLabel, parent.ActiveManifest!.Url);
        Assert.Equal("self#jumbf=/c2pa/" + first.ManifestLabel + "/c2pa.signature", parent.ClaimSignature!.Url);
        Assert.Same(verification.Store.Manifests[0], parent.Manifest);
        Assert.True(parent.Value.GetProperty("validationResults").GetProperty("activeManifest").GetProperty("success").GetArrayLength() > 0);
        Assert.Equal("c2pa.opened", Actions(active).Actions[0].Action);

        // One store only: the old one was replaced.
        Assert.Equal(jpeg ? 1 : 1, CountOf(two, jpeg ? "c2pa.claim.v2"u8 : "caBX"u8, jpeg ? 2 : 1));
    }

    private static int CountOf(byte[] file, ReadOnlySpan<byte> text, int perStore)
    {
        int count = 0;
        for (int at = 0; (at = file.AsSpan(at).IndexOf(text) is int found and >= 0 ? at + found + 1 : -1) > 0;)
        {
            count++;
        }

        return count / perStore;
    }

    private static C2paActionsAssertion Actions(C2paManifest manifest) =>
        Assert.IsType<C2paActionsAssertion>(manifest.FindAssertion("c2pa.actions.v2"));

    [Fact]
    public void AnEditedParentIsKeptAndItsFailuresAreRecorded()
    {
        (byte[] signed, _) = Sign(Image(false), options: Trusting());
        byte[] edited = Changed(signed, signed.Length - 17);
        (byte[] file, C2paSigningResult result) = Sign(edited, options: Trusting());
        Assert.Equal(C2paValidationState.Trusted, result.ParentState); // its signature is sound; it is the file that no longer matches
        Assert.Contains(result.ParentStatus, s => s.Code == "assertion.dataHash.mismatch");
        Assert.Contains(result.Warnings, w => w.Id == "Signing.ParentInvalid");

        // The new manifest is sound for the file it is in, and says what was found when the parent was opened.
        C2paVerification verification = Verify(file);
        Assert.True(verification.IsContentValid);
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        C2paIngredientAssertion parent = (C2paIngredientAssertion)verification.Store.ActiveManifest!.FindAssertion("c2pa.ingredient.v3")!;
        JsonElement failures = parent.Value.GetProperty("validationResults").GetProperty("activeManifest").GetProperty("failure");
        Assert.Contains(failures.EnumerateArray(), f => f.GetProperty("code").GetString() == "assertion.dataHash.mismatch");
        Assert.Equal(2, verification.Store.Manifests.Count);
    }

    [Fact]
    public void ARequiredValidParentRefusesAnEditedFileAndAcceptsAGoodOne()
    {
        (byte[] signed, _) = Sign(Image(true), options: Trusting());
        C2paSigningOptions strict = new() { Time = Pki.Now, Validation = Options(), RequireValidParent = true };
        Assert.Throws<CorruptDataException>(() => Sign(Changed(signed, signed.Length - 4), options: strict));
        (byte[] file, _) = Sign(signed, options: strict);
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);
    }

    [Fact]
    public void WithoutTrustAnchorsTheParentIsValidButNotTrusted()
    {
        (byte[] signed, _) = Sign(Image(true));
        (_, C2paSigningResult result) = Sign(signed, options: new C2paSigningOptions { Time = Pki.Now, Validation = new ContentCredentialsOptions { Time = Pki.Now } });
        Assert.Equal(C2paValidationState.Valid, result.ParentState);
    }

    [Fact]
    public void ARemoteStoreIsRecordedAsAnUnreachableParent()
    {
        // A JPEG whose XMP points at a manifest store elsewhere.
        byte[] source = Image(true);
        byte[] xmp = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:dcterms=\"http://purl.org/dc/terms/\" dcterms:provenance=\"https://example.com/c2pa/manifest\"/></rdf:RDF></x:xmpmeta>");
        byte[] header = [.. "http://ns.adobe.com/xap/1.0/\0"u8.ToArray(), .. xmp];
        byte[] segment = [0xFF, 0xE1, (byte)((header.Length + 2) >> 8), (byte)(header.Length + 2), .. header];
        int at = 2;
        while (source[at + 1] == 0xE0)
        {
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(at + 2));
        }

        byte[] remote = [.. source.AsSpan(0, at), .. segment, .. source.AsSpan(at)];
        Assert.Equal(C2paStoreLocation.Remote, Raster.VerifyContentCredentials(remote)?.Store.Location);
        (byte[] file, C2paSigningResult result) = Sign(remote);
        Assert.Contains(result.ParentStatus, s => s.Code == "manifest.inaccessible");
        C2paIngredientAssertion parent = (C2paIngredientAssertion)Active(file).FindAssertion("c2pa.ingredient.v3")!;
        Assert.Null(parent.ActiveManifest);
        Assert.Contains(parent.Value.GetProperty("validationResults").GetProperty("activeManifest").GetProperty("failure").EnumerateArray(),
            f => f.GetProperty("code").GetString() == "manifest.inaccessible");
    }

    [Fact]
    public void ABrokenStoreCannotBeKept()
    {
        byte[] source = Image(false);
        int idat = source.AsSpan().IndexOf("IDAT"u8) - 4;
        byte[] broken = [.. source.AsSpan(0, idat), .. Chunk("caBX", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), .. source.AsSpan(idat)];
        Assert.NotNull(Raster.VerifyContentCredentials(broken));
        Assert.Throws<CorruptDataException>(() => Sign(broken));
    }

    // ---- what the caller says --------------------------------------------------------------------------------------------------

    [Fact]
    public void ANewCreationIsDeclaredWithItsSourceType()
    {
        C2paManifestBuilder manifest = new() { DigitalSourceType = C2paDigitalSourceType.DigitalCapture, Title = "Sunrise" };
        (byte[] file, C2paSigningResult result) = Sign(Image(true), manifest: manifest);
        C2paVerification verification = Verify(file);
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        C2paManifest active = verification.Store.ActiveManifest!;
        C2paAction created = Assert.Single(Actions(active).Actions);
        Assert.Equal("c2pa.created", created.Action);
        Assert.Equal(C2paDigitalSourceType.DigitalCapture, created.DigitalSourceType);
        Assert.Null(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("Sunrise", active.Claim!.Title);
        Assert.Null(result.ParentState);

        // A file that has credentials is not a new creation.
        Assert.Throws<InvalidOperationException>(() => Sign(file, manifest: manifest));
    }

    [Fact]
    public void TheActionsTheCallerListsFollowTheOneThatOpensTheFile()
    {
        DateTimeOffset when = new(2026, 5, 31, 10, 30, 0, TimeSpan.Zero);
        C2paManifestBuilder manifest = new() { ParentTitle = "original.jpg" };
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Cropped)
        {
            When = when,
            SoftwareAgent = new C2paGenerator { Name = "Fabrikam Photo", Version = "4.1" },
            Description = "Cropped to the face.",
            Parameters = new Dictionary<string, object?> { ["com.fabrikam.rect"] = new object[] { 1, 2, 30, 40 } },
        });
        manifest.Actions.Add(new C2paActionEntry("com.fabrikam.sharpen") { Reason = "c2pa.PII.present" });
        (byte[] file, _) = Sign(Image(false), manifest: manifest);
        C2paManifest active = Active(file);
        C2paActionsAssertion actions = Actions(active);
        Assert.Equal(["c2pa.opened", "c2pa.cropped", "com.fabrikam.sharpen"], actions.Actions.Select(a => a.Action));
        Assert.False(actions.AllActionsIncluded);
        C2paAction cropped = actions.Actions[1];
        Assert.Equal(when, cropped.When);
        Assert.Equal("Fabrikam Photo", cropped.SoftwareAgent!.Name);
        Assert.Equal("Cropped to the face.", cropped.Description);
        Assert.Equal(40, cropped.Parameters.GetProperty("com.fabrikam.rect")[3].GetInt32());
        Assert.Equal("c2pa.PII.present", actions.Actions[2].Reason);
        Assert.Equal("original.jpg", ((C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3")!).Title);
        Assert.Equal(C2paValidationState.Trusted, Verify(file).State);

        manifest.AllActionsIncluded = true;
        (byte[] complete, _) = Sign(Image(false), manifest: manifest);
        Assert.True(Actions(Active(complete)).AllActionsIncluded);
    }

    [Theory]
    [InlineData("c2pa.opened")]
    [InlineData("c2pa.created")]
    public void TheActionThatOpensTheFileIsEgamisToAdd(string name)
    {
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntry(name));
        Assert.Throws<ArgumentException>(() => Sign(Image(true), manifest: manifest));
    }

    [Fact]
    public void ACustomGeneratorReplacesEgami()
    {
        C2paManifestBuilder manifest = new() { Generator = new C2paGenerator { Name = "Fabrikam", Version = "9", OperatingSystem = "Windows 11" } };
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paGenerator generator = Active(file).Claim!.GeneratorInfo[0];
        Assert.Equal(("Fabrikam", "9", "Windows 11", "2.5.0"), (generator.Name, generator.Version, generator.OperatingSystem, generator.SpecVersion));
        Assert.Throws<ArgumentException>(() => Sign(Image(true), manifest: new C2paManifestBuilder { Generator = new C2paGenerator() }));
    }

    [Fact]
    public void AssertionsOfTheCallersOwnAreKept()
    {
        C2paManifestBuilder manifest = new();
        manifest.AddAssertion("com.fabrikam.review", new Dictionary<string, object?> { ["by"] = "Ada", ["score"] = 4 });
        manifest.AddAssertion("com.fabrikam.review", CborWriter.Encode(new Dictionary<string, object?> { ["by"] = "Grace" }));
        manifest.AddJsonAssertion("com.fabrikam.notes", "{\"text\":\"fine\"}");
        (byte[] file, _) = Sign(Image(false), manifest: manifest);
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        C2paManifest active = verification.Store.ActiveManifest!;
        Assert.Equal("Ada", active.FindAssertion("com.fabrikam.review")!.Value.GetProperty("by").GetString());
        Assert.Equal("Grace", active.FindAssertion("com.fabrikam.review__1")!.Value.GetProperty("by").GetString());
        Assert.Equal("fine", active.FindAssertion("com.fabrikam.notes")!.Value.GetProperty("text").GetString());
        Assert.Equal(C2paContentType.Json, active.FindAssertion("com.fabrikam.notes")!.ContentType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData("c2pa.actions.v2")]
    [InlineData("c2pa.ingredient.v3")]
    [InlineData("c2pa.hash.data")]
    public void AssertionsEgamiWritesAndBadLabelsAreRefused(string label)
    {
        C2paManifestBuilder manifest = new();
        Assert.Throws<ArgumentException>(() => manifest.AddAssertion(label, new Dictionary<string, object?>()));
        Assert.Throws<ArgumentException>(() => manifest.AddJsonAssertion(label, "{}"));
    }

    [Fact]
    public void BadAssertionDataIsRefused()
    {
        C2paManifestBuilder manifest = new();
        Assert.Throws<ArgumentException>(() => manifest.AddAssertion("com.x.a", (ReadOnlyMemory<byte>)new byte[] { 0xA1 }));
        Assert.Throws<ArgumentException>(() => manifest.AddJsonAssertion("com.x.a", "{"));
        Assert.Throws<ArgumentException>(() => manifest.AddAssertion("com.x.a", new Dictionary<string, object?> { ["x"] = new object() }));
    }

    // ---- ingredients -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void AComponentCarriesItsManifestsAndItsCheckIntoTheNewStore()
    {
        (byte[] component, C2paSigningResult made) = Sign(Image(false, shade: 40), options: Trusting());
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(component, title: "logo.png"));
        manifest.Ingredients.Add(C2paIngredient.FromData(Image(true), C2paRelationship.InputTo, "prompt.jpg"));
        (byte[] file, C2paSigningResult result) = Sign(Image(true), manifest: manifest, options: Trusting());
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal([made.ManifestLabel, result.ManifestLabel], verification.Store.Manifests.Select(m => m.Label));

        C2paManifest active = verification.Store.ActiveManifest!;
        C2paIngredientAssertion placed = (C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__1")!;
        Assert.Equal("componentOf", placed.Relationship);
        Assert.Equal("logo.png", placed.Title);
        Assert.Equal("image/png", placed.Format);
        Assert.Same(verification.Store.Manifests[0], placed.Manifest);
        C2paIngredientAssertion input = (C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__2")!;
        Assert.Equal("inputTo", input.Relationship);
        Assert.Null(input.Manifest);

        // The component was placed: the actions say so, and point at its assertion.
        C2paActionsAssertion actions = Actions(active);
        Assert.Equal(["c2pa.opened", "c2pa.placed"], actions.Actions.Select(a => a.Action));
        Assert.Equal("self#jumbf=c2pa.assertions/c2pa.ingredient.v3__1", actions.Actions[1].Ingredients[0].Url);
        Assert.DoesNotContain("assertion.action.ingredientLocationMismatch", Codes(verification));
    }

    [Fact]
    public void AnIngredientAnActionNamesIsPlacedByThatActionOnly()
    {
        C2paIngredient ingredient = C2paIngredient.FromData(Image(false), title: "stamp.png");
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntryHolder(ingredient).Action);
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paManifest active = Active(file);
        C2paActionsAssertion actions = Actions(active);
        Assert.Equal(["c2pa.opened", "c2pa.placed"], actions.Actions.Select(a => a.Action));
        Assert.Equal("self#jumbf=c2pa.assertions/c2pa.ingredient.v3__1", actions.Actions[1].Ingredients[0].Url);
        Assert.Empty(Failures(Verify(file)));
    }

    private sealed class C2paActionEntryHolder
    {
        internal C2paActionEntryHolder(C2paIngredient ingredient)
        {
            Action = new C2paActionEntry(C2paActionName.Placed);
            Action.Ingredients.Add(ingredient);
        }

        internal C2paActionEntry Action { get; }
    }

    [Fact]
    public void AnIngredientFileIsReadFromItsPath()
    {
        string folder = Directory.CreateTempSubdirectory("egami-sign-").FullName;
        try
        {
            string path = Path.Combine(folder, "layer.png");
            File.WriteAllBytes(path, Image(false));
            C2paManifestBuilder manifest = new();
            manifest.Ingredients.Add(C2paIngredient.FromFile(path));
            (byte[] file, _) = Sign(Image(true), manifest: manifest);
            C2paIngredientAssertion ingredient = (C2paIngredientAssertion)Active(file).FindAssertion("c2pa.ingredient.v3__1")!;
            Assert.Equal("layer.png", ingredient.Title);
            Assert.Equal("image/png", ingredient.Format);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheSameManifestInTwoIngredientsIsStoredOnce()
    {
        (byte[] component, _) = Sign(Image(false, shade: 7));
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(component));
        manifest.Ingredients.Add(C2paIngredient.FromData(component));
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paVerification verification = Verify(file);
        Assert.Equal(2, verification.Store.Manifests.Count);
        Assert.Empty(Failures(verification));
    }

    // 9.2: a label taken by a different manifest.
    [Fact]
    public void AManifestThatClashesWithAnotherIsRelabeled()
    {
        byte[] a = Png();
        byte[] b = Png(claim: claim => claim["dc:title"] = "another claim");
        Assert.Equal(Active(a).Label, Active(b).Label);
        Assert.NotEqual(Active(a).Data.ToArray(), Active(b).Data.ToArray());
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(a, title: "a"));
        manifest.Ingredients.Add(C2paIngredient.FromData(b, title: "b"));
        (byte[] file, C2paSigningResult result) = Sign(Image(true), manifest: manifest);
        C2paVerification verification = Verify(file);
        Assert.Equal(3, verification.Store.Manifests.Count);
        string[] labels = [.. verification.Store.Manifests.Select(m => m.Label)];
        Assert.Equal([Label, Label + "::1_1", result.ManifestLabel], labels);
        C2paManifest active = verification.Store.ActiveManifest!;
        C2paIngredientAssertion one = (C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__1")!;
        C2paIngredientAssertion two = (C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__2")!;
        Assert.Same(verification.Store.Manifests[0], one.Manifest);
        Assert.Same(verification.Store.Manifests[1], two.Manifest);
        Assert.DoesNotContain("ingredient.manifest.mismatch", Codes(verification));
        Assert.DoesNotContain("ingredient.manifest.missing", Codes(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
    }

    [Theory]
    [InlineData("urn:c2pa:0b1c", 1, "urn:c2pa:0b1c::1_1")]
    [InlineData("urn:c2pa:0b1c", 2, "urn:c2pa:0b1c::2_1")]
    [InlineData("urn:c2pa:0b1c:fabrikam", 1, "urn:c2pa:0b1c:fabrikam:1_1")]
    [InlineData("urn:c2pa:0b1c:fabrikam:1_1", 2, "urn:c2pa:0b1c:fabrikam:2_1")]
    [InlineData("plain", 1, "plain::1_1")]
    public void RelabelingFollowsSection92(string label, int count, string expected) =>
        Assert.Equal(expected, ManifestSigner.Relabel(label, count));

    // ---- sidecars, paths and streams --------------------------------------------------------------------------------------------

    private static string Folder() => Directory.CreateTempSubdirectory("egami-sign-").FullName;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASidecarLeavesTheFileAsItIsAndHashesAllOfIt(bool jpeg)
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, jpeg ? "photo.jpg" : "photo.png");
            byte[] source = Image(jpeg);
            File.WriteAllBytes(path, source);
            C2paSigningResult result = Raster.SignContentCredentials(path, EcSigner(), options: new C2paSigningOptions { Time = Pki.Now, Sidecar = true });
            Assert.Equal(source, File.ReadAllBytes(path));
            Assert.Equal(path + ".c2pa", result.SidecarPath);
            Assert.Equal([Path.GetFileName(path), Path.GetFileName(path) + ".c2pa"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
            C2paVerification verification = Raster.VerifyContentCredentials(path, Options())!;
            Assert.Equal(C2paStoreLocation.Sidecar, verification.Store.Location);
            Assert.Empty(Failures(verification));
            Assert.Equal(C2paValidationState.Trusted, verification.State);
            Assert.Contains("assertion.dataHash.match", Codes(verification));
            JsonElement binding = verification.Store.ActiveManifest!.FindAssertion("c2pa.hash.data")!.Value;
            Assert.False(binding.TryGetProperty("exclusions", out _));
            Assert.Equal(result.StoreLength, new FileInfo(path + ".c2pa").Length);

            // The file changes: the sidecar says so.
            File.WriteAllBytes(path, Changed(source, source.Length - 4));
            Assert.Contains("assertion.dataHash.mismatch", Failures(Raster.VerifyContentCredentials(path, Options())!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ARequiredValidParentAlsoHoldsForASidecar()
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, "photo.png");
            byte[] source = Image(false);
            File.WriteAllBytes(path, source);
            C2paSigningOptions strict = new() { Time = Pki.Now, Sidecar = true, Validation = Options(), RequireValidParent = true };
            Raster.SignContentCredentials(path, EcSigner(), options: strict);
            File.WriteAllBytes(path, Changed(source, source.Length - 4));
            byte[] sidecar = File.ReadAllBytes(path + ".c2pa");

            Assert.Throws<CorruptDataException>(() => Raster.SignContentCredentials(path, EcSigner(), options: strict));

            Assert.Equal(sidecar, File.ReadAllBytes(path + ".c2pa"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ASidecarSignsAnyFormat()
    {
        using Raster<Egami.Pixels.Rgb8> image = Raster.Create<Egami.Pixels.Rgb8>(8, 8);
        using MemoryStream bmp = new();
        image.Save(bmp, BmpFormat.Info);
        Assert.Throws<UnsupportedFormatException>(() => Sign(bmp.ToArray()));
        Assert.Throws<UnsupportedFormatException>(() => Sign(Encoding.ASCII.GetBytes("not an image at all")));

        using MemoryStream sidecar = new();
        C2paSigningResult result = Raster.SignContentCredentials(
            new MemoryStream(bmp.ToArray(), false), sidecar, EcSigner(), options: new C2paSigningOptions { Time = Pki.Now, Sidecar = true });
        Assert.Equal(result.StoreLength, sidecar.Length);
        C2paManifestStore store = C2paManifestStore.Parse(sidecar.ToArray());
        Assert.Equal(result.ManifestLabel, store.ActiveManifest!.Label);
        Assert.Equal("image/bmp", ((C2paIngredientAssertion)store.ActiveManifest.FindAssertion("c2pa.ingredient.v3")!).Format);
    }

    [Fact]
    public void ASidecarOfASignedFileKeepsItsManifests()
    {
        string folder = Folder();
        try
        {
            (byte[] signed, C2paSigningResult first) = Sign(Image(false));
            string path = Path.Combine(folder, "a.png");
            File.WriteAllBytes(path, signed);
            C2paSigningResult second = Raster.SignContentCredentials(path, EcSigner(), options: new C2paSigningOptions { Time = Pki.Now, Sidecar = true });
            C2paManifestStore sidecar = C2paManifestStore.Parse(File.ReadAllBytes(path + ".c2pa"));
            Assert.Equal([first.ManifestLabel, second.ManifestLabel], sidecar.Manifests.Select(m => m.Label));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ANamedFileIsReplacedOnlyOnceTheNewOneIsDone()
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, "photo.jpg");
            byte[] source = Image(true);
            File.WriteAllBytes(path, source);
            C2paSigningResult result = Raster.SignContentCredentials(path, EcSigner(), options: Now());
            Assert.Equal(Path.GetFileName(path), Assert.Single(Directory.GetFiles(folder).Select(Path.GetFileName)));
            C2paVerification verification = Raster.VerifyContentCredentials(path, Options())!;
            Assert.Equal(C2paValidationState.Trusted, verification.State);
            Assert.Equal(result.ManifestLabel, verification.Store.ActiveManifest!.Label);
            Assert.Equal("photo.jpg", ((C2paIngredientAssertion)verification.Store.ActiveManifest.FindAssertion("c2pa.ingredient.v3")!).Title);

            // A failure leaves the file as it was.
            byte[] before = File.ReadAllBytes(path);
            C2paSigner wrong = C2paSigner.Create(ECDsa.Create(ECCurve.NamedCurves.nistP256), [Leaf.Data]);
            Assert.Throws<InvalidOperationException>(() => Raster.SignContentCredentials(path, wrong, options: Now()));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ASourceFileCanBeSignedToAnotherPath()
    {
        string folder = Folder();
        try
        {
            string from = Path.Combine(folder, "in.png");
            string to = Path.Combine(folder, "out.png");
            byte[] source = Image(false);
            File.WriteAllBytes(from, source);
            Raster.SignContentCredentials(from, to, EcSigner(), options: Now());
            Assert.Equal(source, File.ReadAllBytes(from));
            Assert.Equal(C2paValidationState.Trusted, Raster.VerifyContentCredentials(to, Options())!.State);
            Assert.Throws<FileNotFoundException>(() => Raster.SignContentCredentials(Path.Combine(folder, "none.png"), to, EcSigner()));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class OneWay(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data, false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void AStreamThatCannotSeekIsBuffered()
    {
        byte[] source = Image(true);
        using MemoryStream output = new();
        Raster.SignContentCredentials(new OneWay(source), output, EcSigner(), options: Now());
        Assert.Equal(C2paValidationState.Trusted, Verify(output.ToArray()).State);
    }

    [Fact]
    public void ASourceStreamIsSignedFromWhereItStands()
    {
        byte[] source = Image(false);
        byte[] padded = [.. new byte[100], .. source];
        using MemoryStream input = new(padded, false) { Position = 100 };
        using MemoryStream output = new();
        Raster.SignContentCredentials(input, output, EcSigner(), options: Now());
        Assert.Equal(C2paValidationState.Trusted, Verify(output.ToArray()).State);
    }

    [Fact]
    public void ALimitOfTheContextApplies()
    {
        EgamiContext small = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 100 } };
        Assert.Throws<LimitExceededException>(() => Sign(Image(true), context: small));
    }

    [Fact]
    public void APngWithNoImageDataCannotHoldAStore()
    {
        byte[] header = Header;
        byte[] png = [.. header, .. Chunk("IEND", [])];
        Assert.ThrowsAny<EgamiException>(() => Sign(png));
    }

    // ---- async ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASignerThatAwaitsSignsAsynchronously()
    {
        int calls = 0;
        ECDsa key = (ECDsa)Leaf.Key.Native!;
        C2paSigner signer = C2paSigner.FromCallback(
            C2paSignatureAlgorithm.Es256, [Leaf.Data],
            async (data, token) =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(5, token);
                return key.SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            });
        using MemoryStream output = new();
        C2paSigningResult result = await Raster.SignContentCredentialsAsync(
            new MemoryStream(Image(true), false), output, signer, null, Now(), null, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        C2paVerification verification = Verify(output.ToArray());
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal(result.ManifestLabel, verification.Store.ActiveManifest!.Label);
    }

    [Fact]
    public async Task APathIsSignedAsynchronouslyAndCanBeCanceled()
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, "a.png");
            byte[] source = Image(false);
            File.WriteAllBytes(path, source);
            using CancellationTokenSource canceled = new();
            await canceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.SignContentCredentialsAsync(path, EcSigner(), null, Now(), null, canceled.Token));
            Assert.Equal(source, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(folder));
            await Raster.SignContentCredentialsAsync(path, EcSigner(), null, Now(), null, TestContext.Current.CancellationToken);
            Assert.Equal(C2paValidationState.Trusted, Raster.VerifyContentCredentials(path, Options())!.State);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---- the credential ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ACredentialThatWouldNotVerifyIsWarnedOfAndStillSigns()
    {
        C2paSigner signer = C2paSigner.Create((ECDsa)Weak.Key.Native!, [Weak.Data]);
        (byte[] file, C2paSigningResult result) = Sign(Image(true), signer);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.CredentialInvalid");
        C2paVerification verification = Verify(file);
        Assert.NotEmpty(Failures(verification));
        Assert.NotEqual(C2paValidationState.Trusted, verification.State);
    }

    [Fact]
    public void AnExpiredCertificateIsWarnedOf()
    {
        TestCertificate old = Pki.Issue("Old", Root, new CertificateShape { NotBefore = Pki.Start, NotAfter = Pki.Start.AddMonths(2) });
        (_, C2paSigningResult result) = Sign(Image(true), EcSigner(old));
        EgamiDiagnostic warning = Assert.Single(result.Warnings, w => w.Id == "Signing.CredentialInvalid");
        Assert.Contains("not valid", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AKeyThatIsNotTheCertificatesIsRefused()
    {
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        C2paSigner signer = C2paSigner.Create(other, [Leaf.Data]);
        Assert.Throws<InvalidOperationException>(() => Sign(Image(true), signer));
    }

    [Fact]
    public void ASignerChecksItsArguments()
    {
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa secp256k1 = new Secp256k1Key();
        Assert.Throws<ArgumentNullException>(() => C2paSigner.Create((ECDsa)null!, [Leaf.Data]));
        Assert.Throws<ArgumentException>(() => C2paSigner.Create(p256, []));
        Assert.Throws<ArgumentException>(() => C2paSigner.Create(p256, [new byte[] { 1, 2, 3 }]));
        Assert.Throws<ArgumentException>(() => C2paSigner.Create(secp256k1, [Leaf.Data]));
        using RSA small = RSA.Create(1024);
        Assert.Throws<ArgumentException>(() => C2paSigner.Create(small, [Leaf.Data]));
        using RSA rsa = RSA.Create(2048);
        Assert.Throws<ArgumentException>(() => C2paSigner.Create(rsa, [Leaf.Data], C2paSignatureAlgorithm.Es256));
        Assert.Equal(C2paSignatureAlgorithm.Es256, C2paSigner.Create(p256, [Leaf.Data]).Algorithm);
        Assert.Equal(C2paSignatureAlgorithm.Esp256, C2paSigner.Create(p256, [Leaf.Data], fullySpecified: true).Algorithm);
    }

    // ---- the room the signature takes --------------------------------------------------------------------------------------------

    // 11.7: every size of reservation works, including the ones a byte string cannot fill alone.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryReservationLeavesAFileThatVerifies(bool jpeg)
    {
        byte[] source = Image(jpeg);
        for (int reserve = 1; reserve <= 340; reserve += (reserve < 130 ? 1 : 7))
        {
            (byte[] file, _) = Sign(source, options: new C2paSigningOptions { Time = Pki.Now, ReservedSignatureBytes = reserve });
            C2paVerification verification = Verify(file);
            Assert.True(verification.State == C2paValidationState.Trusted && verification.IsContentValid, $"reserve {reserve}: {string.Join(", ", Failures(verification))}");
        }

        foreach (int reserve in (int[])[1000, 4096, 70_000])
        {
            (byte[] file, C2paSigningResult result) = Sign(source, options: new C2paSigningOptions { Time = Pki.Now, ReservedSignatureBytes = reserve });
            Assert.Equal(C2paValidationState.Trusted, Verify(file).State);
            Assert.True(result.StoreLength > reserve);
        }
    }

    [Fact]
    public void ASignatureLargerThanExpectedIsSignedAgainWithMoreRoom()
    {
        int calls = 0;
        C2paSigner signer = C2paSigner.FromCallback(C2paSignatureAlgorithm.Es256, [Leaf.Data], data =>
        {
            calls++;
            return new byte[200];
        });

        // With only the room an ES256 signature takes, 200 bytes do not fit, so the signer is asked again: the signature is not
        // one, and that is refused. With the usual room they fit and the first answer is refused.
        C2paSigningOptions tight = new() { Time = Pki.Now, ReservedSignatureBytes = 1 };
        Assert.Throws<InvalidOperationException>(() => Sign(Image(true), signer, options: tight));
        Assert.Equal(2, calls);
        calls = 0;
        Assert.Throws<InvalidOperationException>(() => Sign(Image(true), signer));
        Assert.Equal(1, calls);
        C2paSigner nothing = C2paSigner.FromCallback(C2paSignatureAlgorithm.Es256, [Leaf.Data], data => []);
        Assert.Throws<InvalidOperationException>(() => Sign(Image(true), nothing));
    }

    [Fact]
    public void ASignerThatReturnsTheWrongFormatIsRefused()
    {
        ECDsa key = (ECDsa)Leaf.Key.Native!;
        C2paSigner der = C2paSigner.FromCallback(C2paSignatureAlgorithm.Es256, [Leaf.Data], data => key.SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.Throws<InvalidOperationException>(() => Sign(Image(true), der));
    }

    // ---- the memory it takes ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Allocation")]
    public void SigningAllocatesNothingThatGrowsWithTheFile(bool sidecar)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        C2paSigner signer = EcSigner();
        C2paSigningOptions options = new() { Time = Pki.Now, Sidecar = sidecar };
        long Allocated(int padding)
        {
            byte[] sample = Image(false);

            // More image data, of the size asked for, before IEND.
            byte[] file = [.. sample.AsSpan(0, sample.Length - 12), .. Chunk("IDAT", new byte[padding]), .. sample.AsSpan(sample.Length - 12)];
            using MemoryStream source = new(file, false);
            using MemoryStream destination = new(file.Length + 65536);
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                source.Position = 0;
                destination.SetLength(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.SignContentCredentials(source, destination, signer, null, options);
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return fewest;
        }

        long small = Allocated(100);
        long large = Allocated(16 * 1024 * 1024);
        TestContext.Current.TestOutputHelper?.WriteLine($"sidecar {sidecar}: {small:N0} bytes; with 16 MiB more: {large:N0} bytes");
        Assert.True(large < small + 4_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }

    // A key on secp256k1, which C2PA does not allow and macOS cannot make: the signer only asks which curve it is on.
    private sealed class Secp256k1Key : ECDsa
    {
        public override ECParameters ExportParameters(bool includePrivateParameters) =>
            new() { Curve = ECCurve.CreateFromValue("1.3.132.0.10") };

        public override byte[] SignHash(byte[] hash) => throw new NotSupportedException();

        public override bool VerifyHash(byte[] hash, byte[] signature) => throw new NotSupportedException();
    }
}
