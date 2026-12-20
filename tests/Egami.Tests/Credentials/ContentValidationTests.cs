using System.Security.Cryptography;
using System.Text.Json;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;

namespace Egami.Tests.Credentials;

/// <summary>Verification against the content (C2PA clauses 14.10 to 14.12), on files built and signed here.</summary>
public sealed class ContentValidationTests
{
    [Fact]
    public void AnUnchangedFileIsTrustedAndItsContentValid()
    {
        C2paVerification result = Verify(Png());
        Assert.Empty(Failures(result));
        Assert.Equal(C2paValidationState.Trusted, result.State);
        Assert.True(result.IsContentValid);
        Assert.True(result.IsAssetValid);
        Assert.Contains("assertion.dataHash.match", Codes(result));
        Assert.DoesNotContain("assertion.dataHash.additionalExclusionsPresent", Codes(result));
    }

    [Fact]
    public void WithoutAnchorsTheManifestIsValidButNotTrusted()
    {
        C2paVerification result = Verify(Png(), new ContentCredentialsOptions { Time = TestPki.Now });
        Assert.Equal(C2paValidationState.Valid, result.State);
        Assert.True(result.IsAssetValid);
    }

    [Fact]
    public void AChangedPixelByteFailsTheContentOnly()
    {
        byte[] file = Png();
        file[^20] ^= 1;
        C2paVerification result = Verify(file);
        Assert.Equal(["assertion.dataHash.mismatch"], Failures(result));
        Assert.Equal(C2paValidationState.Trusted, result.State);
        Assert.False(result.IsContentValid);
        Assert.False(result.IsAssetValid);
    }

    [Fact]
    public void AChangedSignatureIsNotValid()
    {
        byte[] file = Png();
        byte[] signature = Verify(file).Store.ActiveManifest!.SignatureData.ToArray();
        file[file.AsSpan().IndexOf(signature) + signature.Length - 1] ^= 1;
        C2paVerification result = Verify(file);
        Assert.Equal(C2paValidationState.WellFormed, result.State);
        Assert.Contains("claimSignature.mismatch", Failures(result));
        Assert.True(result.IsContentValid);
        Assert.False(result.IsAssetValid);
    }

    [Theory]
    [InlineData("signed.jpg", "assertion.dataHash")]
    [InlineData("signed.png", "assertion.dataHash")]
    [InlineData("signed.gif", "assertion.dataHash")]
    [InlineData("signed.tif", "assertion.dataHash")]
    [InlineData("signed.webp", "assertion.dataHash")]
    [InlineData("signed.avif", "assertion.bmffHash")]
    [InlineData("signed.jxl", "assertion.dataHash")]
    public void FilesOfC2patoolMatchTheirContent(string name, string code)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "images", "c2pa", name);
        C2paVerification result = Raster.VerifyContentCredentials(path)!;
        Assert.Contains(code + ".match", Codes(result));
        Assert.True(result.IsContentValid);
    }

    [Fact]
    public void AFileWithoutCredentialsGivesNull() =>
        Assert.Null(Raster.VerifyContentCredentials((ReadOnlyMemory<byte>)(byte[])[.. Header, .. Image]));

    [Fact]
    public async Task TheAsyncOverloadsGiveTheSameResult()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        byte[] file = Png();
        using MemoryStream stream = new(file);
        C2paVerification result = (await Raster.VerifyContentCredentialsAsync(stream, Options(), cancellationToken: token))!;
        Assert.Equal(C2paValidationState.Trusted, result.State);
        string path = Path.Combine(Directory.CreateTempSubdirectory("egami-c2pa").FullName, "a.png");
        await File.WriteAllBytesAsync(path, file, token);
        Assert.True((await Raster.VerifyContentCredentialsAsync(path, Options(), cancellationToken: token))!.IsAssetValid);
        Assert.True(Raster.VerifyContentCredentials(path, Options())!.IsAssetValid);
    }

    [Theory]
    [InlineData("c2pa.cloud-data", """{"label":"a.b"}""", "assertion.cloud-data.malformed")]
    [InlineData("c2pa.cloud-data", """{"label":"c2pa.hash.data","size":1,"location":{}}""", "assertion.cloud-data.hardBinding")]
    [InlineData("c2pa.cloud-data", """{"label":"c2pa.ingredient","size":1,"location":{}}""", "assertion.cloud-data.malformed")]
    [InlineData("c2pa.external-reference", "{}", "assertion.external-reference.malformed")]
    [InlineData(
        "c2pa.external-reference", """{"location":{"url":"https://a.example/","alg":"sha256"}}""",
        "assertion.external-reference.malformed")]
    [InlineData(
        "c2pa.external-reference", """{"label":"c2pa.actions","location":{"url":"https://a.example/"}}""",
        "assertion.external-reference.malformed")]
    [InlineData("c2pa.linked-resource-integrity", """{"resources":{}}""", "assertion.linkedResourceIntegrity.malformed")]
    [InlineData(
        "c2pa.metadata-test", """{"metadata":{"processStart":"2026-02-02T00:00:00Z","processEnd":"2026-01-01T00:00:00Z"}}""",
        "assertion.metadata.malformed")]
    [InlineData("c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.created"}]}""", "assertion.action.malformed")]
    [InlineData("c2pa.actions.v2__1", """{}""", "assertion.action.malformed")]
    [InlineData(
        "c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.edited","when":"2026-01-01T00:00:00Z","whenEnd":"2026-01-01T00:00:00Z"}]}""",
        "assertion.action.malformed")]
    [InlineData("c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.placed"}]}""", "assertion.action.ingredientMismatch")]
    [InlineData(
        "c2pa.actions.v2__1",
        """{"actions":[{"action":"c2pa.removed","parameters":{"ingredients":[{"url":"self#jumbf=c2pa.assertions/c2pa.actions.v2"}]}}]}""",
        "assertion.action.ingredientMismatch")]
    [InlineData("c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.redacted"}]}""", "assertion.action.redactionMismatch")]
    [InlineData("c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.watermarked"}]}""", "assertion.action.softBindingMissing")]
    [InlineData(
        "c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.edited","parameters":{"relatedAssertions":[]}}]}""",
        "assertion.action.malformed")]
    [InlineData("c2pa.ingredient.v3", """{"relationship":"child"}""", "assertion.ingredient.malformed")]
    [InlineData(
        "c2pa.ingredient.v3", """{"relationship":"inputTo","relatedAssertions":[{"url":"self#jumbf=c2pa.assertions/c2pa.actions.v2"}]}""",
        "assertion.ingredient.malformed")]
    [InlineData(
        "c2pa.thumbnail-reference", """{"thumbnail":{"url":"self#jumbf=c2pa.assertions/none","hash":"AAAA"}}""", "hashedURI.missing")]
    [InlineData(
        "c2pa.thumbnail-reference", """{"thumbnail":{"url":"self#jumbf=c2pa.assertions/c2pa.actions.v2","hash":"AAAA"}}""",
        "hashedURI.mismatch")]
    public void AssertionsThatBreakARuleAreReported(string label, string json, string code)
    {
        (string, byte[]) assertion = (label, C2paBuilder.Assertion(label, ToCbor(JsonDocument.Parse(json).RootElement)));
        C2paVerification result = Verify(Png([assertion]));
        Assert.Contains(code, Failures(result));
        Assert.Equal(C2paValidationState.Invalid, result.State);
    }

    [Theory]
    [InlineData("c2pa.external-reference", """{"location":{"url":"https://a.example/"}}""")]
    [InlineData("c2pa.cloud-data", """{"label":"a.b","size":1,"location":{"url":"https://a.example/","alg":"sha256","hash":"AAAA"}}""")]
    [InlineData("c2pa.ingredient.v3", """{"relationship":"inputTo"}""")]
    [InlineData("c2pa.actions.v2__1", """{"actions":[{"action":"c2pa.edited"}]}""")]
    public void AssertionsThatKeepTheRulesAreNot(string label, string json)
    {
        (string, byte[]) assertion = (label, C2paBuilder.Assertion(label, ToCbor(JsonDocument.Parse(json).RootElement)));
        Assert.Empty(Failures(Verify(Png([assertion]))));
    }

    [Fact]
    public void LinkedResourcesAreReportedAsSkipped()
    {
        C2paVerification result = Verify(Png(
        [
            Assertion("c2pa.linked-resource-integrity", ("resources", Map(("externalResources", new object[]
            {
                Map(("url", "https://a.example/x"), ("alg", "sha256"), ("hash", new byte[32])),
            })))),
        ]));
        C2paStatus skipped = Assert.Single(result.Status, s => s.Code == "assertion.linkedResourceIntegrity.skipped");
        Assert.Equal("https://a.example/x", skipped.ResourceUrl);
        Assert.Null(skipped.Uri);
        Assert.Equal(C2paValidationState.Trusted, result.State);
    }

    [Fact]
    public void TheClaimsReferencesMustMatchTheStore()
    {
        (string Label, byte[] Box) extra = Assertion("org.example.note", ("a", 1));
        Assert.Contains("assertion.undeclared", Failures(Verify(Png([extra], claim => Trim(claim, 2)))));
        Assert.Contains("assertion.missing", Failures(Verify(Png(
            claim: claim => Add(claim, Map(("url", "self#jumbf=c2pa.assertions/none"), ("hash", new byte[32])))))));
        Assert.Contains("assertion.outsideManifest", Failures(Verify(Png(
            claim: claim => Add(claim, Map(("url", "self#jumbf=/c2pa/other/c2pa.assertions/x"), ("hash", new byte[32])))))));
        Assert.Contains("assertion.hashedURI.mismatch", Failures(Verify(Png(
            claim: claim => Add(claim, Map(("url", "self#jumbf=c2pa.assertions/c2pa.actions.v2"), ("hash", new byte[32])))))));
        Assert.Contains("algorithm.unsupported", Failures(Verify(Png(claim: claim => claim["alg"] = "md5"))));
        Assert.Contains("assertion.selfRedacted", Failures(Verify(Png(
            claim: claim => claim["redacted_assertions"] = new object[] { "self#jumbf=/c2pa/" + Label + "/c2pa.assertions/x" }))));
    }

    [Fact]
    public void TheClaimGeneratorsIconIsAReference() => Assert.Contains("hashedURI.missing", Failures(Verify(Png(
        claim: claim => claim["claim_generator_info"] = Map(
            ("name", "tests"), ("icon", Map(("url", "self#jumbf=c2pa.databoxes/none"), ("hash", new byte[32]))))))));

    [Fact]
    public void AStandardManifestNeedsOneHardBindingAndActions()
    {
        C2paVerification none = Verify(PngWith(_ => [Manifest(Label, [Created()])]));
        Assert.Contains("claim.hardBindings.missing", Failures(none));
        Assert.False(none.IsContentValid);
        Assert.Contains("claim.actions.missing", Failures(Verify(PngWith(
            length => [Manifest(Label, [DataHash(Header.Length, length, new byte[32])])]))));
        Assert.Contains("assertion.multipleHardBindings", Failures(Verify(Png(
            [DataHash(0, 1, new byte[32], "c2pa.hash.data__1")]))));
        Assert.Contains("assertion.alternativeContentRepresentation.malformed", Failures(Verify(Png(
        [
            Assertion("c2pa.alternative-content-representation", ("type", "exif.originalPreservationImage"), ("parameters", Map())),
        ]))));
    }

    [Theory]
    [InlineData(0, 100, "assertion.dataHash.mismatch")]
    [InlineData(-1, 0, "assertion.dataHash.mismatch")]
    public void AnExclusionOfTheStoreMayTakeInNothingElse(int start, int more, string code)
    {
        byte[] file = PngWith(length =>
            [Manifest(Label, [Created(), DataHash(Header.Length + start, length + more - start, new byte[32])])]);
        Assert.Contains(code, Failures(Verify(file)));
    }

    [Fact]
    public void ABoxHashListsEveryChunk()
    {
        byte[] head = SHA256.HashData(Header);
        byte[] tail = SHA256.HashData(Image);

        byte[] File(object[] first, byte[]? after = null) => PngWith(
            _ =>
            [
                Manifest(Label,
                [
                    Created(),
                    Assertion("c2pa.hash.boxes", ("boxes", new object[]
                    {
                        Map(("names", first), ("hash", head)),
                        Map(("names", new object[] { "C2PA" }), ("hash", new byte[1])),
                        Map(("names", new object[] { "IDAT", "IEND" }), ("hash", tail)),
                    })),
                ]),
            ],
            after);

        C2paVerification result = Verify(File(["PNGh", "IHDR"]));
        Assert.Empty(Failures(result));
        Assert.Contains("assertion.boxesHash.match", Codes(result));
        Assert.Contains("assertion.boxesHash.unknownBox", Failures(Verify(File(["PNGh", "IHDR"], after: [1, 2, 3]))));
        Assert.Contains("assertion.boxesHash.mismatch", Failures(Verify(File(["IHDR", "PNGh"]))));
    }

    [Fact]
    public void AMultiAssetHashAllowsAMissingOptionalPart()
    {
        byte[] extra = [9, 9, 9, 9];
        byte[] asset = [.. Header, .. Image];
        byte[] whole = SHA256.HashData((byte[])[.. asset, .. extra]);
        byte[] Build(bool optional) => PngWith(
            length =>
            {
                (string Label, byte[] Box) first = DataHash(Header.Length, length, SHA256.HashData(asset), "c2pa.hash.data.part");
                (string Label, byte[] Box) second = Assertion("c2pa.hash.data.part__1", ("hash", SHA256.HashData(extra)));
                (string Label, byte[] Box) parts = Assertion("c2pa.hash.multi-asset", ("parts", new object[]
                {
                    Map(
                        ("location", Map(("byteOffset", 0), ("length", asset.Length + length))),
                        ("hashAssertion", Reference("self#jumbf=c2pa.assertions/c2pa.hash.data.part", first.Box))),
                    Map(
                        ("location", Map(("byteOffset", asset.Length + length), ("length", extra.Length))),
                        ("hashAssertion", Reference("self#jumbf=c2pa.assertions/c2pa.hash.data.part__1", second.Box))),
                }.Select((p, i) => (object)(i == 1 ? With((Dictionary<string, object>)p, "optional", optional) : p)).ToArray()));
                return [Manifest(Label, [Created(), DataHash(Header.Length, length, whole), first, second, parts])];
            },
            extra);

        byte[] file = Build(optional: true);
        Assert.Contains("assertion.dataHash.match", Codes(Verify(file)));
        C2paVerification shortened = Verify(file[..^extra.Length]);
        Assert.Contains("assertion.multiAssetHash.match", Codes(shortened));
        Assert.True(shortened.IsContentValid);
        Assert.Contains("assertion.multiAssetHash.missingPart", Failures(Verify(Build(optional: false)[..^extra.Length])));
    }

    [Fact]
    public void ACollectionHashChecksTheFilesBesideTheManifest()
    {
        string folder = Directory.CreateTempSubdirectory("egami-c2pa").FullName;
        File.WriteAllBytes(Path.Combine(folder, "a.txt"), [1, 2, 3]);
        string sidecar = Path.Combine(folder, "set.c2pa");

        C2paVerification Check(string uri)
        {
            File.WriteAllBytes(sidecar, C2paBuilder.Store(Manifest(Label,
            [
                Created(),
                Assertion("c2pa.hash.collection.data", ("alg", "sha256"), ("uris", new object[]
                {
                    Map(("uri", uri), ("hash", SHA256.HashData(new byte[] { 1, 2, 3 }))),
                })),
            ])));
            return Raster.VerifyContentCredentials(sidecar, Options())!;
        }

        Assert.Contains("assertion.collectionHash.match", Codes(Check("a.txt")));
        Assert.Contains("assertion.collectionHash.incorrectFileCount", Failures(Check("b.txt")));
        Assert.Contains("assertion.collectionHash.invalidURI", Failures(Check("../a.txt")));
        Assert.Contains("assertion.collectionHash.incorrectFileCount", Failures(Check("a%00.txt")));
        Assert.Contains("assertion.collectionHash.incorrectFileCount", Failures(Check("..%20/a.txt")));
        File.WriteAllBytes(Path.Combine(folder, "a.txt"), [1, 2, 4]);
        Assert.Contains("assertion.collectionHash.mismatch", Failures(Check("a.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnIngredientsManifestIsValidatedToo(bool intact)
    {
        byte[] parent = Manifest("urn:c2pa:parent", [Created(), DataHash(0, 1, new byte[32])]);
        byte[] signatureBox = parent[^SignatureBoxLength(parent)..];
        byte[] referenced = intact ? parent : (byte[])parent.Clone();
        byte[] hash = BoxHash(referenced);
        hash[0] ^= (byte)(intact ? 0 : 1);
        (string Label, byte[] Box) ingredient = Assertion(
            "c2pa.ingredient.v3",
            ("relationship", "parentOf"),
            ("activeManifest", Map(("url", "self#jumbf=/c2pa/urn:c2pa:parent"), ("hash", hash))),
            ("claimSignature", Reference("self#jumbf=/c2pa/urn:c2pa:parent/c2pa.signature", signatureBox)),
            ("validationResults", Map(("activeManifest", Map()))));
        (string Label, byte[] Box) actions = Assertion("c2pa.actions.v2", ("actions", new object[]
        {
            Map(
                ("action", "c2pa.opened"),
                ("parameters", Map(("ingredients", new object[]
                {
                    Reference("self#jumbf=c2pa.assertions/c2pa.ingredient.v3", ingredient.Box),
                })))),
        }));
        byte[] asset = [.. Header, .. Image];
        C2paVerification result = Verify(PngWith(length =>
            [parent, Manifest(Label, [actions, ingredient, DataHash(Header.Length, length, SHA256.HashData(asset))])]));
        Assert.Empty(Failures(result));
        Assert.Equal(C2paValidationState.Trusted, result.State);
        C2paIngredientDelta delta = Assert.Single(result.IngredientDeltas);
        Assert.EndsWith("c2pa.ingredient.v3", delta.AssertionUri, StringComparison.Ordinal);
        Assert.Contains(delta.Status, s => s.Code == "ingredient.claimSignature.validated");
        Assert.Equal(2, result.Signatures.Count);
    }

    [Fact]
    public void AnUpdateManifestRestsOnItsParentsBinding()
    {
        byte[] asset = [.. Header, .. Image];
        byte[] Build(string action, bool thumbnail) => PngWith(length =>
        {
            // The parent was hashed with a store that held it alone.
            byte[] parent = Manifest("urn:c2pa:parent", [Created(), DataHash(Header.Length, 500, SHA256.HashData(asset))]);
            (string Label, byte[] Box) ingredient = Assertion(
                "c2pa.ingredient.v3",
                ("relationship", "parentOf"),
                ("activeManifest", Map(("url", "self#jumbf=/c2pa/urn:c2pa:parent"), ("hash", BoxHash(parent)))),
                ("claimSignature", Reference(
                    "self#jumbf=/c2pa/urn:c2pa:parent/c2pa.signature", parent[^SignatureBoxLength(parent)..])),
                ("validationResults", Map(("activeManifest", Map()))));
            (string Label, byte[] Box) actions = Assertion(
                "c2pa.actions.v2", ("actions", new object[] { Map(("action", action)) }));
            (string Label, byte[] Box)[] more = thumbnail ? [Assertion("c2pa.thumbnail.ingredient", ("a", 1))] : [];
            return [parent, Manifest(Label, [ingredient, actions, .. more], update: true)];
        });

        C2paVerification result = Verify(Build("c2pa.published", thumbnail: false));
        Assert.Empty(Failures(result));
        Assert.Contains("assertion.dataHash.match", Codes(result));
        Assert.Contains("manifest.update.invalid", Failures(Verify(Build("c2pa.edited", thumbnail: false))));
        Assert.Contains("manifest.update.invalid", Failures(Verify(Build("c2pa.published", thumbnail: true))));
    }

    [Fact]
    public void TheResultIsWrittenAsCrJson()
    {
        C2paVerification result = Verify(Png());
        using JsonDocument json = JsonDocument.Parse(result.ToJson());
        JsonElement manifest = json.RootElement.GetProperty("manifests")[0];
        Assert.Equal(Label, manifest.GetProperty("label").GetString());
        Assert.False(manifest.GetProperty("isUpdateManifest").GetBoolean());
        Assert.StartsWith(
            "b64'", manifest.GetProperty("assertions").GetProperty("c2pa.hash.data").GetProperty("hash").GetString(),
            StringComparison.Ordinal);
        Assert.Empty(manifest.GetProperty("claim.v2").GetProperty("gathered_assertions").EnumerateArray());
        Assert.Equal("Signer", manifest.GetProperty("signature").GetProperty("certificateInfo").GetProperty("subject")
            .GetProperty("CN").GetString());
        Assert.NotEmpty(manifest.GetProperty("validationResults").GetProperty("success").EnumerateArray());
        Assert.Equal("Egami", json.RootElement.GetProperty("jsonGenerator").GetProperty("name").GetString());
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void VerifyingAllocatesNothingThatGrowsWithTheFile()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        static long Allocated(int image)
        {
            byte[] data = Chunk("IDAT", new byte[image]);
            byte[] hash = SHA256.HashData((byte[])[.. Header, .. data]);
            byte[] file = [.. PngWith(length => [Manifest(Label, [Created(), DataHash(Header.Length, length, hash)])])];

            // The fixed image chunks of the sample give way to one of the size asked for.
            using MemoryStream stream = new([.. file.AsSpan(0, file.Length - Image.Length), .. data]);
            ContentCredentialsOptions options = Options();
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                stream.Position = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                C2paVerification result = Raster.VerifyContentCredentials(stream, options)!;
                long used = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.True(result.IsAssetValid);
                fewest = Math.Min(fewest, used);
            }

            return fewest;
        }

        long small = Allocated(100);
        long large = Allocated(16 * 1024 * 1024);
        TestContext.Current.TestOutputHelper?.WriteLine($"100 B of image: {small:N0} bytes; 16 MiB: {large:N0} bytes");
        Assert.True(large < small + 1_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }

    [Theory]
    [InlineData(new byte[] { 0x7B, 0x22, 0xD4, 0x22, 0x3A, 0x31, 0x7D })]
    [InlineData(new byte[] { 0x7B, 0x22, 0x61, 0x22, 0x3A, 0x22, 0x5C, 0x75, 0x64, 0x38, 0x30, 0x30, 0x22, 0x7D })]
    public void JsonThatIsNoTextIsInvalid(byte[] json)
    {
        byte[] box = C2paBuilder.Super("json", "c2pa.metadata", C2paBuilder.Box("json", json));
        C2paVerification result = Verify(Png([("c2pa.metadata", box)]));
        Assert.Contains(result.Store.ActiveManifest!.Status, s => s.Code == "assertion.json.invalid");
        Assert.NotEmpty(result.ToJson());
    }

    [Fact]
    public void ACertificateNameThatCannotBeReadIsLeftEmpty()
    {
        byte[] file = Png();
        for (int at = 0, found; (found = file.AsSpan(at).IndexOf("Egami Tests"u8)) >= 0; at += found + 1)
        {
            file[at + found] = 0xD4;
        }

        C2paVerification result = Verify(file);
        using JsonDocument json = JsonDocument.Parse(result.ToJson());
        Assert.NotEmpty(Failures(result));
        Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
    }

    private static Dictionary<string, object> With(Dictionary<string, object> map, string key, object value)
    {
        map[key] = value;
        return map;
    }

    private static int SignatureBoxLength(byte[] manifest)
    {
        // The signature box is the manifest's last.
        C2paManifest read = C2paManifestStore.Parse(C2paBuilder.Store(manifest)).Manifests[0];
        return read.SignatureBoxData.Length + 8;
    }

    private static void Trim(Dictionary<string, object> claim, int count) =>
        claim["created_assertions"] = ((object[])claim["created_assertions"])[..count];

    private static void Add(Dictionary<string, object> claim, object reference) =>
        claim["created_assertions"] = ((object[])claim["created_assertions"]).Append(reference).ToArray();

    private static object ToCbor(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => p.Name == "hash"
            ? (object)p.Value.GetBytesFromBase64()
            : ToCbor(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().Select(ToCbor).ToArray(),
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number => value.GetInt32(),
        _ => value.GetBoolean(),
    };
}
