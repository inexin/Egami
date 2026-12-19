using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paBuilder;

namespace Egami.Tests.Credentials;

public class C2paStoreTests
{
    private const string Malformed = "manifest.inaccessible.malformed";

    private static C2paManifestStore Parse(byte[] data) => C2paManifestStore.Parse(data);

    private static C2paManifest Only(byte[] manifest) => Assert.Single(Parse(Store(manifest)).Manifests);

    private static string[] Codes(C2paManifest manifest) => [.. manifest.Status.Select(s => s.Code)];

    private static T Read<T>(string label, object value)
        where T : C2paAssertion => Assert.IsType<T>(Only(Manifest("m", Assertion(label, value))).FindAssertion(label));

    [Fact]
    public void ReadsAStoreAndItsClaim()
    {
        byte[] data = Simple();
        C2paManifestStore store = Parse([.. data, 0, 0, 0]);

        Assert.Empty(store.Status);
        Assert.Equal(C2paStoreLocation.Embedded, store.Location);
        Assert.Equal(data.Length, store.Data.Length);
        C2paManifest manifest = store.ActiveManifest!;
        Assert.Same(manifest, store.FindManifest("urn:c2pa:test"));
        Assert.Empty(manifest.Status);
        Assert.Equal(C2paManifestKind.Standard, manifest.Kind);
        Assert.False(manifest.IsCompressed);
        Assert.False(manifest.SignatureData.IsEmpty);
        C2paClaim claim = manifest.Claim!;
        Assert.Equal(2, claim.Version);
        Assert.Equal("xmp:iid:1", claim.InstanceId);
        Assert.Equal("tests", Assert.Single(claim.GeneratorInfo).Name);
        C2paHashedUri reference = Assert.Single(claim.CreatedAssertions);
        Assert.Equal(32, reference.Hash.Length);
        Assert.Same(manifest.Assertions[0], store.Resolve(manifest, reference.Url));
        Assert.Same(manifest.Assertions[0], store.Resolve(manifest, "self#jumbf=/c2pa/urn:c2pa:test/c2pa.assertions/c2pa.actions.v2"));
        Assert.Same(manifest, store.Resolve(manifest, "self#jumbf=/c2pa/urn:c2pa:test"));
    }

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("self#jumbf=c2pa.assertions/../c2pa.claim.v2")]
    [InlineData("self#jumbf=/other/urn:c2pa:test")]
    [InlineData("self#jumbf=/c2pa/nothing/c2pa.assertions/c2pa.actions.v2")]
    [InlineData("self#jumbf=c2pa.databoxes/x")]
    [InlineData("self#jumbf=c2pa.assertions/nothing")]
    public void ResolvesNothingElse(string uri)
    {
        C2paManifestStore store = Parse(Simple());

        Assert.Null(store.Resolve(store.ActiveManifest!, uri));
    }

    [Fact]
    public void ReadsVersion1Claims()
    {
        Dictionary<string, object> claim = new()
        {
            ["instanceID"] = "xmp:iid:2",
            ["dc:title"] = "a.jpg",
            ["dc:format"] = "image/jpeg",
            ["claim_generator"] = "app/1",
            ["claim_generator_info"] = new object[] { new Dictionary<string, object> { ["name"] = "a" }, new Dictionary<string, object> { ["name"] = "b" } },
            ["signature"] = "self#jumbf=c2pa.signature",
            ["alg"] = "sha256",
            ["alg_soft"] = "x",
            ["assertions"] = new object[] { Reference("self#jumbf=c2pa.assertions/c2pa.actions") },
            ["redacted_assertions"] = new object[] { "self#jumbf=/c2pa/other/c2pa.assertions/x" },
        };
        C2paClaim read = Only(Super("c2ma", "m", Assertions(), Claim(claim, "c2pa.claim"), Signature())).Claim!;

        Assert.Equal((1, "a.jpg", "image/jpeg", "app/1", "sha256", "x"), (read.Version, read.Title, read.Format, read.ClaimGenerator, read.Algorithm, read.SoftBindingAlgorithm));
        Assert.Equal(2, read.GeneratorInfo.Count);
        Assert.Single(read.CreatedAssertions);
        Assert.Single(read.RedactedAssertions);
        Assert.Equal(JsonValueKind.Object, read.Value.ValueKind);
    }

    [Theory]
    [InlineData("instanceID")]
    [InlineData("signature")]
    [InlineData("created_assertions")]
    [InlineData("claim_generator_info")]
    public void SaysWhatAClaimLacks(string field)
    {
        Dictionary<string, object> claim = ClaimV2("x");
        claim.Remove(field);

        C2paManifest manifest = Only(Super("c2ma", "m", Assertions(), Claim(claim), Signature()));

        Assert.Equal(["claim.malformed"], Codes(manifest));
    }

    [Fact]
    public void SaysThatAGeneratorHasNoName()
    {
        Dictionary<string, object> claim = ClaimV2("x");
        claim["claim_generator_info"] = new Dictionary<string, object> { ["version"] = "1" };

        Assert.Equal(["claim.malformed"], Codes(Only(Super("c2ma", "m", Assertions(), Claim(claim), Signature()))));
    }

    [Fact]
    public void TakesAnEmptyListAsPresent()
    {
        // 14.6.2 rejects absent fields; c2patool writes an update manifest with no created assertion.
        Assert.Empty(Only(Super("c2um", "m", Assertions(), Claim(ClaimV2()), Signature())).Status);
    }

    [Fact]
    public void ReportsClaimAndSignatureFailures()
    {
        Assert.Equal(["claim.missing"], Codes(Only(Super("c2ma", "m", Assertions(), Signature()))));
        Assert.Equal(["claim.multiple"], Codes(Only(Super("c2ma", "m", Assertions(), Claim(ClaimV2("x")), Claim(ClaimV2("x"), "c2pa.claim"), Signature()))));
        Assert.Equal(["claim.cbor.invalid"], Codes(Only(Super("c2ma", "m", Assertions(), Super("c2cl", "c2pa.claim.v2", Box("cbor", [0xA1])), Signature()))));
        Assert.Equal(["claim.cbor.invalid"], Codes(Only(Super("c2ma", "m", Assertions(), Super("c2cl", "c2pa.claim.v2"), Signature()))));
        Assert.Equal(["claim.malformed"], Codes(Only(Super("c2ma", "m", Assertions(), Claim(new object[] { 1 }), Signature()))));
        Assert.Equal(["claimSignature.missing"], Codes(Only(Super("c2ma", "m", Assertions(), Claim(ClaimV2("x"))))));
        Assert.Equal([Malformed], Codes(Only(Super("c2ma", "m", Assertions(), Claim(ClaimV2("x")), Signature(), Signature()))));
        Assert.Equal([Malformed], Codes(Only(Super("c2ma", "m", Claim(ClaimV2("x")), Signature()))));
        Assert.Equal([Malformed], Codes(Only(Super("c2ma", "m", Assertions(), Assertions(), Claim(ClaimV2("x")), Signature()))));
    }

    [Fact]
    public void SkipsBoxesItDoesNotKnow()
    {
        byte[] manifest = Super(
            "c2ma", "m", Box("free", [0]), Assertions(Box("free", [0])), Claim(ClaimV2("x")), Signature(), Super("zzzz", "other"));
        C2paManifestStore store = Parse(Store(Box("free", [0]), Super("zzzz", "other"), manifest));

        Assert.Empty(store.Status);
        Assert.Empty(Assert.Single(store.Manifests).Status);
    }

    public static TheoryData<string> BrokenStores => ["empty", "not-a-store", "label", "no-manifest", "unlabelled", "cut-box", "no-description", "bad-child", "bad-assertion"];

    private static byte[] Broken(string name) => name switch
    {
        "empty" => [],
        "not-a-store" => Box("free", [1, 2, 3]),
        "label" => Super("c2pa", "other", Manifest("m")),
        "no-manifest" => Store(),
        "unlabelled" => Store(Super("c2ma", null)),
        "cut-box" => Store([0, 0, 1, 0, 1, 2, 3, 4]),
        "no-description" => Store(Box("jumb", Box("free", []))),
        "bad-child" => Store(Super("c2ma", "m", [0, 0, 1, 0, 1, 2, 3, 4])),
        _ => Store(Super("c2ma", "m", Assertions(Box("jumb", Box("free", []))))),
    };

    [Theory]
    [MemberData(nameof(BrokenStores))]
    public void ReportsAStoreItCannotRead(string name)
    {
        C2paManifestStore store = Parse(Broken(name));

        Assert.Empty(store.Manifests);
        Assert.Null(store.ActiveManifest);
        Assert.Equal(Malformed, Assert.Single(store.Status).Code);
    }

    [Fact]
    public void RefusesAmbiguousLabels()
    {
        C2paManifestStore store = Parse(Store(Manifest("m"), Manifest("m", Assertion("a", 1), Assertion("a", 2))));

        Assert.Null(store.FindManifest("m"));
        Assert.Null(store.ActiveManifest!.FindAssertion("a"));
    }

    [Fact]
    public void ReadsCompressedManifests()
    {
        byte[] inner = Manifest("m", Assertion("c2pa.actions.v2", Actions("c2pa.created")));
        byte[] packed = new byte[inner.Length + 64];
        Assert.True(BrotliEncoder.TryCompress(inner, packed, out int length));
        byte[] compressed = Super("c2cm", "m", Box("brob", packed[..length]));

        C2paManifest manifest = Only(compressed);

        Assert.True(manifest.IsCompressed);
        Assert.Empty(manifest.Status);
        Assert.IsType<C2paActionsAssertion>(Assert.Single(manifest.Assertions));
        Assert.Equal(compressed.Length - 8, manifest.Data.Length);
        Assert.Equal("manifest.compressed.invalid", Assert.Single(Only(Super("c2cm", "other", Box("brob", packed[..length]))).Status).Code);
        Assert.Equal("manifest.compressed.invalid", Assert.Single(Only(Super("c2cm", "m", Box("brob", [1, 2, 3]))).Status).Code);
        Assert.Equal("manifest.compressed.invalid", Assert.Single(Only(Super("c2cm", "m")).Status).Code);
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 300 } };
        Assert.Throws<LimitExceededException>(() => C2paManifestStore.Parse(Store(Super("c2cm", "m", Box("brob", Bomb()))), small));
    }

    private static byte[] Bomb()
    {
        byte[] packed = new byte[4096];
        Assert.True(BrotliEncoder.TryCompress(new byte[1 << 20], packed, out int length));
        return packed[..length];
    }

    [Fact]
    public void ChecksTheSizeLimit()
    {
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 16 } };

        Assert.Throws<LimitExceededException>(() => C2paManifestStore.Parse(Simple(), small));
    }

    [Fact]
    public void RefusesDataBuiltToExhaustIt()
    {
        byte[] deep = [.. Enumerable.Repeat((byte)0x81, 100), 0x00];
        byte[] many = Store([.. Enumerable.Repeat(Box("free"), 100_001).SelectMany(b => b)]);

        Assert.Throws<CorruptDataException>(() => Parse(Store(Manifest("m", Super("cbor", "a", Box("cbor", deep))))));
        Assert.Throws<CorruptDataException>(() => Parse(many));
    }

    [Fact]
    public void ReportsAssertionsThatDoNotParse()
    {
        C2paManifest manifest = Only(Manifest(
            "m",
            Super("cbor", "a.cbor", Box("cbor", [0xA1])),
            JsonAssertion("a.json", "{"),
            JsonAssertion("a.two", "{} {}"),
            JsonAssertion("a.bom", "\uFEFF{\"a\":1}"),
            Assertion("c2pa.actions.v2", 1),
            Assertion("c2pa.ingredient.v3", "x")));

        Assert.Equal(
            ["assertion.cbor.invalid", "assertion.json.invalid", "assertion.json.invalid", "assertion.action.malformed", "assertion.ingredient.malformed"],
            Codes(manifest));
        Assert.Equal(JsonValueKind.Object, manifest.FindAssertion("a.bom")!.Value.ValueKind);
        Assert.Equal(JsonValueKind.Undefined, manifest.FindAssertion("a.cbor")!.Value.ValueKind);
    }

    [Theory]
    [InlineData("c2pa.actions", "c2pa.actions", 1, 0)]
    [InlineData("c2pa.ingredient.v3__2", "c2pa.ingredient", 3, 2)]
    [InlineData("c2pa.thumbnail.ingredient__1.jpeg", "c2pa.thumbnail.ingredient.jpeg", 1, 1)]
    [InlineData("a__b", "a__b", 1, 0)]
    public void SplitsLabels(string label, string type, int version, int instance)
    {
        C2paAssertion assertion = Only(Manifest("m", Assertion(label, 1))).FindAssertion(label)!;

        Assert.Equal((type, version, instance), (assertion.Type, assertion.Version, assertion.Instance));
    }

    [Fact]
    public void ReadsContentTypes()
    {
        C2paManifest manifest = Only(Manifest(
            "m",
            Super("bfdb", "c2pa.thumbnail.claim", Box("bfdb", [1], "image/png\0"u8.ToArray(), "a.png\0"u8.ToArray()), Box("bidb", [9, 8])),
            Super("bfdb", "c2pa.icon", Box("bfdb", [0]), Box("bidb", [9])),
            Super("uuid", "u", Box("uuid", new byte[20])),
            Super("zzzz", "z", Box("zzzz", [1]))));

        var thumbnail = Assert.IsType<C2paEmbeddedDataAssertion>(manifest.Assertions[0]);
        Assert.Equal(("image/png", "a.png", true), (thumbnail.MediaType, thumbnail.FileName, thumbnail.IsThumbnail));
        Assert.Equal(new byte[] { 9, 8 }, thumbnail.Data.ToArray());
        Assert.Null(Assert.IsType<C2paEmbeddedDataAssertion>(manifest.Assertions[1]).MediaType);
        Assert.Equal(C2paContentType.Uuid, manifest.Assertions[2].ContentType);
        Assert.Equal(C2paContentType.Other, manifest.Assertions[3].ContentType);
    }

    [Fact]
    public void ReadsActionsWithTemplates()
    {
        Dictionary<string, object> map = new()
        {
            ["allActionsIncluded"] = true,
            ["softwareAgents"] = new object[] { new Dictionary<string, object> { ["name"] = "agent", ["version"] = "2" } },
            ["templates"] = new object[]
            {
                new Dictionary<string, object> { ["action"] = "*", ["softwareAgentIndex"] = 0, ["templateParameters"] = new Dictionary<string, object> { ["a"] = 1 } },
                new Dictionary<string, object> { ["action"] = "c2pa.edited", ["description"] = "from the template", ["digitalSourceType"] = "d" },
            },
            ["actions"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["action"] = "c2pa.edited",
                    ["when"] = new Tagged(0, "2026-12-19T10:00:00Z"),
                    ["description"] = "its own",
                    ["parameters"] = new Dictionary<string, object>
                    {
                        ["b"] = 2,
                        ["ingredients"] = new object[] { Reference("x") },
                        ["ingredient"] = Reference("y"),
                    },
                    ["changes"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["name"] = "n",
                            ["region"] = new object[]
                            {
                                new Dictionary<string, object>
                                {
                                    ["type"] = "spatial",
                                    ["shape"] = new Dictionary<string, object>
                                    {
                                        ["type"] = "polygon",
                                        ["unit"] = "pixel",
                                        ["origin"] = new Dictionary<string, object> { ["x"] = 1, ["y"] = 2.5 },
                                        ["width"] = 3,
                                        ["inside"] = false,
                                        ["vertices"] = new object[] { new Dictionary<string, object> { ["x"] = 4, ["y"] = 5 }, "junk" },
                                    },
                                },
                            },
                        },
                    },
                },
                new Dictionary<string, object>
                {
                    ["action"] = "c2pa.published",
                    ["softwareAgent"] = "old/1",
                    ["when"] = new Dictionary<string, object> { ["value"] = "2026-01-01T00:00:00Z" },
                    ["reason"] = "r",
                },
            },
        };

        C2paActionsAssertion actions = Read<C2paActionsAssertion>("c2pa.actions.v2", map);

        Assert.True(actions.AllActionsIncluded);
        C2paAction edited = actions.Actions[0];
        Assert.Equal(("c2pa.edited", "its own", "d", "agent"), (edited.Action, edited.Description, edited.DigitalSourceType, edited.SoftwareAgent!.Name));
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero), edited.When);
        Assert.Equal((edited.When, edited.When), (edited.WhenStart, edited.WhenEnd));
        Assert.Equal(1, edited.Parameters.GetProperty("a").GetInt32());
        Assert.Equal(2, edited.Parameters.GetProperty("b").GetInt32());
        Assert.Equal(["x", "y"], edited.Ingredients.Select(i => i.Url));
        C2paRegion region = Assert.Single(edited.Changes);
        C2paShape shape = Assert.Single(region.Ranges).Shape!;
        Assert.Equal(("polygon", "pixel", (1.0, 2.5), 3.0, false), (shape.Type, shape.Unit, shape.Origin!.Value, shape.Width!.Value, shape.Inside));
        Assert.Equal((4.0, 5.0), Assert.Single(shape.Vertices));
        C2paAction published = actions.Actions[1];
        Assert.Equal(("old/1", "r", 2026), (published.SoftwareAgent!.Name, published.Reason, published.When!.Value.Year));
    }

    [Fact]
    public void ReadsIngredientsAndFollowsThem()
    {
        byte[] ingredient = Assertion("c2pa.ingredient.v3", new Dictionary<string, object>
        {
            ["dc:title"] = "parent.jpg",
            ["dc:format"] = "image/jpeg",
            ["relationship"] = "parentOf",
            ["instanceID"] = "i",
            ["activeManifest"] = Reference("self#jumbf=/c2pa/first"),
            ["claimSignature"] = Reference("self#jumbf=/c2pa/first/c2pa.signature"),
            ["informationalURI"] = "https://example.com",
        });
        byte[] old = Assertion("c2pa.ingredient", new Dictionary<string, object>
        {
            ["c2pa_manifest"] = Reference("self#jumbf=/c2pa/first"),
            ["documentID"] = "d",
            ["thumbnail"] = Reference("t"),
            ["data"] = Reference("u"),
            ["informational_URI"] = "https://example.org",
            ["description"] = "old",
            ["digitalSourceType"] = "s",
        });
        C2paManifestStore store = Parse(Store(Manifest("first"), Manifest("second", ingredient, old)));

        var new3 = Assert.IsType<C2paIngredientAssertion>(store.ActiveManifest!.Assertions[0]);
        var version1 = Assert.IsType<C2paIngredientAssertion>(store.ActiveManifest!.Assertions[1]);
        Assert.Same(store.Manifests[0], new3.Manifest);
        Assert.Same(store.Manifests[0], version1.Manifest);
        Assert.Equal(("parent.jpg", "image/jpeg", "parentOf", "i", "https://example.com"), (new3.Title, new3.Format, new3.Relationship, new3.InstanceId, new3.InformationalUri));
        Assert.NotNull(new3.ClaimSignature);
        Assert.Equal(("d", "t", "u", "https://example.org", "old", "s"), (version1.DocumentId, version1.Thumbnail!.Url, version1.DataReference!.Url, version1.InformationalUri, version1.Description, version1.DigitalSourceType));
    }

    [Theory]
    [InlineData("c2pa.metadata")]
    [InlineData("stds.exif")]
    [InlineData("com.example.metadata")]
    public void ReadsMetadata(string label)
    {
        C2paAssertion assertion = Only(Manifest("m", JsonAssertion(label, "{\"exif:Make\":\"x\"}"))).FindAssertion(label)!;

        Assert.True(Assert.IsType<C2paMetadataAssertion>(assertion).TryGetProperty("exif:Make", out JsonElement make));
        Assert.Equal("x", make.GetString());
    }

    [Fact]
    public void ReadsTheOtherStandardAssertions()
    {
        var alternative = Read<C2paAlternativeContentAssertion>("c2pa.alternative-content-representation", new Dictionary<string, object>
        {
            ["type"] = "exif.originalPreservationImage",
            ["parameters"] = new Dictionary<string, object> { ["multiAssetPartIndex"] = 1, ["embeddedOriginalPreservationImage"] = Reference("e") },
        });
        Assert.Equal(("exif.originalPreservationImage", 1, "e"), (alternative.Representation, alternative.MultiAssetPartIndex!.Value, alternative.EmbeddedImage!.Url));

        var binding = Read<C2paSoftBindingAssertion>("c2pa.soft-binding", new Dictionary<string, object>
        {
            ["alg"] = "w",
            ["blocks"] = new object[]
            {
                new Dictionary<string, object> { ["value"] = new byte[] { 5 }, ["scope"] = new Dictionary<string, object> { ["region"] = new Dictionary<string, object> { ["name"] = "r" } } },
            },
        });
        Assert.Equal("w", binding.Algorithm);
        Assert.Equal((5, "r"), (binding.Blocks[0].Value.Span[0], binding.Blocks[0].Region!.Name));

        var stamps = Read<C2paTimeStampAssertion>("c2pa.time-stamp", new Dictionary<string, object> { ["m"] = new byte[] { 6 }, ["n"] = 1 });
        Assert.Equal(6, Assert.Single(stamps.Tokens).Value.Span[0]);

        var status = Read<C2paCertificateStatusAssertion>("c2pa.certificate-status", new Dictionary<string, object> { ["ocspVals"] = new object[] { new byte[] { 7 }, 1 } });
        Assert.Equal(7, Assert.Single(status.OcspResponses).Span[0]);

        var ai = Read<C2paAiDisclosureAssertion>("c2pa.ai-disclosure", new Dictionary<string, object>
        {
            ["modelType"] = "t",
            ["modelName"] = "n",
            ["modelIdentifier"] = "i",
            ["contentProfile"] = new Dictionary<string, object> { ["humanOversightLevel"] = "h" },
            ["scientificDomain"] = new object[] { "cs.CV" },
        });
        Assert.Equal(("t", "n", "i", "h", "cs.CV"), (ai.ModelType, ai.ModelName, ai.ModelIdentifier, ai.HumanOversightLevel, ai.ScientificDomains[0]));

        Dictionary<string, object> use = new() { ["use"] = "constrained", ["constraint_info"] = "c" };
        foreach (object map in (object[])
        [
            new Dictionary<string, object> { ["entries"] = new Dictionary<string, object> { ["c2pa.ai_training"] = use } },
            new Dictionary<string, object> { ["c2pa.ai_training"] = use, ["other"] = 1 },
        ])
        {
            var mining = Read<C2paTrainingMiningAssertion>("cawg.training-mining", map);
            Assert.Equal(new C2paTrainingMiningEntry("c2pa.ai_training", "constrained", "c"), Assert.Single(mining.Entries));
        }

        var types = Read<C2paAssetTypeAssertion>("c2pa.asset-type.v2", new Dictionary<string, object>
        {
            ["dc:format"] = "f",
            ["types"] = new object[] { new Dictionary<string, object> { ["type"] = "c2pa.types.dataset", ["version"] = "1" } },
        });
        Assert.Equal(("f", new C2paAssetType("c2pa.types.dataset", "1")), (types.Format, Assert.Single(types.Types)));
    }

    [Fact]
    public void TurnsCborIntoJson()
    {
        byte[] cbor =
        [
            0xA7,
            0x01, 0x39, 0x01, 0x00,                                  // 1: -257
            0x61, (byte)'h', 0xF9, 0x3C, 0x00,                       // half 1.0
            0x61, (byte)'n', 0xF9, 0x7E, 0x00,                       // NaN
            0x61, (byte)'s', 0x7F, 0x61, (byte)'a', 0x61, (byte)'b', 0xFF, // text in chunks
            0x61, (byte)'b', 0x5F, 0x41, 0x01, 0x41, 0x02, 0xFF,     // bytes in chunks
            0x61, (byte)'l', 0x9F, 0xF4, 0xF7, 0xD8, 0x20, 0x61, (byte)'u', 0xFF, // false, undefined, tagged
            0x61, (byte)'f', 0xFA, 0x3F, 0x80, 0x00, 0x00,           // float 1.0
        ];
        JsonElement value = Only(Manifest("m", Super("cbor", "a", Box("cbor", cbor)))).FindAssertion("a")!.Value;

        Assert.Equal(-257, value.GetProperty("1").GetInt32());
        Assert.Equal(1, value.GetProperty("h").GetDouble());
        Assert.Equal(JsonValueKind.String, value.GetProperty("n").ValueKind);
        Assert.Equal("ab", value.GetProperty("s").GetString());
        Assert.Equal(new byte[] { 1, 2 }, value.GetProperty("b").GetBytesFromBase64());
        Assert.Equal("[false,null,\"u\"]", value.GetProperty("l").GetRawText());
        Assert.Equal(1, value.GetProperty("f").GetDouble());
    }

    [Theory]
    [InlineData("")]
    [InlineData("18")]
    [InlineData("1C")]
    [InlineData("1F")]
    [InlineData("FF")]
    [InlineData("F818")]
    [InlineData("0000")]
    [InlineData("5F00FF")]
    [InlineData("62FF")]
    [InlineData("9F00")]
    [InlineData("BF00FF")]
    [InlineData("A100")]
    [InlineData("DC00")]
    [InlineData("9BFFFFFFFFFFFFFFFF")]
    public void RejectsCborThatIsNotWellFormed(string hex)
    {
        C2paManifest manifest = Only(Manifest("m", Super("cbor", "a", Box("cbor", Convert.FromHexString(hex)))));

        Assert.Equal(["assertion.cbor.invalid"], Codes(manifest));
    }

    [Fact]
    public void ReadsNothingFromTruncatedCopies()
    {
        byte[] data = Simple();
        for (int length = 0; length < data.Length; length++)
        {
            Assert.Equal(Malformed, Assert.Single(Parse(data[..length]).Status).Code);
        }

        Assert.Equal(Encoding.ASCII.GetBytes("jumb"), data[4..8]);
    }
}
