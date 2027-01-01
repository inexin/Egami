using System.Security.Cryptography;

using Egami.ContentCredentials;
using Egami.Formats.Ico;
using Egami.Formats.Tga;
using Egami.Metadata;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

namespace Egami.Tests.Credentials;

/// <summary>The rules of the C2PA specification for claim generators that signing once left open (spec-checklist.md).</summary>
public class C2paSpecGapTests
{
    private static byte[] Encoded(Egami.Formats.FormatInfo format)
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(16, 16);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                image.Frames[0].Plane.Row(y)[x] = new Rgb8((byte)(x * 9), (byte)(y * 15), (byte)(x ^ y));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, format);
        return stream.ToArray();
    }

    // ---- 16.5.5: dc:format is the IANA media type ----

    [Theory]
    [InlineData("image/x-icon,image/vnd.microsoft.icon", "image/vnd.microsoft.icon")]
    [InlineData("image/x-bmp,image/bmp", "image/bmp")]
    [InlineData("image/jpeg", "image/jpeg")]
    [InlineData("image/x-exr", null)]
    [InlineData("image/x-tga,image/x-targa", null)]
    [InlineData("image/qoi,image/x-portable-anymap", null)]
    [InlineData("", null)]
    public void OnlyARegisteredMediaTypeIsRecorded(string types, string? expected) =>
        Assert.Equal(expected, Raster.RegisteredMediaType(types.Length == 0 ? [] : types.Split(',')));

    [Fact]
    public void AnIngredientWithoutARegisteredTypeRecordsNone()
    {
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(Encoded(TgaFormat.Info), title: "a.tga"));
        manifest.Ingredients.Add(C2paIngredient.FromData(Encoded(IcoFormat.Info), title: "b.ico"));
        manifest.Ingredients.Add(C2paIngredient.FromData(Image(false), title: "c.png"));
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paManifest active = Verify(file).Store.ActiveManifest!;
        Assert.Null(((C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__1")!).Format);
        Assert.Equal("image/vnd.microsoft.icon", ((C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__2")!).Format);
        Assert.Equal("image/png", ((C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__3")!).Format);
    }

    // ---- 16.5.3, 16.4.1.4.8: c2pa.placed ----

    [Fact]
    public void AComponentAnotherActionNamesIsStillPlaced()
    {
        C2paIngredient component = C2paIngredient.FromData(Image(false), title: "stamp.png");
        C2paManifestBuilder manifest = new();
        C2paActionEntry crop = new(C2paActionName.Cropped);
        crop.Ingredients.Add(component);
        manifest.Actions.Add(crop);
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(Verify(file).Store.ActiveManifest!.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.cropped", "c2pa.placed"], actions.Actions.Select(a => a.Action));
        Assert.Equal("self#jumbf=c2pa.assertions/c2pa.ingredient.v3__1", actions.Actions[2].Ingredients[0].Url);
    }

    [Fact]
    public void ABarePlacedActionNamesTheComponentsNobodyElsePlaces()
    {
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(Image(false), title: "one.png"));
        manifest.Ingredients.Add(C2paIngredient.FromData(Image(false, shade: 9), title: "two.png"));
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Placed));
        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        C2paVerification verification = Verify(file);
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(verification.Store.ActiveManifest!.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.placed"], actions.Actions.Select(a => a.Action));
        Assert.Equal(2, actions.Actions[1].Ingredients.Count);
        Assert.DoesNotContain("assertion.action.ingredientLocationMismatch", Codes(verification));
    }

    [Fact]
    public void APlacedActionThatPlacesNothingIsRefused()
    {
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Placed));
        ArgumentException error = Assert.Throws<ArgumentException>(() => Sign(Image(true), manifest: manifest));
        Assert.Contains("c2pa.placed", error.Message);
    }

    // ---- 11.5.3.4: boxes to maintain ----

    [Theory]
    [InlineData(3, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void ABoxWithBothTogglesSurvivesAResign(int toggles, bool kept)
    {
        byte[] extra = C2paBuilder.Box("jumb", C2paBuilder.Box("jumd", C2paBuilder.Uuid("zzzz"), [(byte)toggles], "com.example.keep"u8.ToArray(), [0]), C2paBuilder.Box("free", [1, 2, 3]));
        byte[] source = PngWith(length => [Manifest(Label, [Created(), DataHash(Header.Length, length, SHA256.HashData([.. Header, .. C2paSigned.Image]))]), extra]);
        (byte[] signed, _) = Sign(source);
        C2paVerification verification = Verify(signed);
        Assert.Empty(Failures(verification));
        Assert.Equal(kept ? 1 : 0, verification.Store.KeptBoxes.Count);
        if (kept)
        {
            Assert.True(verification.Store.KeptBoxes[0].Span.SequenceEqual(extra));
        }
    }

    // A box whose length is 0 runs to the end of its store; where it is kept, it has to end before what follows it.
    [Fact]
    public void AKeptBoxThatRanToTheEndOfItsStoreIsGivenItsLength()
    {
        byte[] extra = C2paBuilder.Box("jumb", C2paBuilder.Box("jumd", C2paBuilder.Uuid("zzzz"), [3], "com.example.keep"u8.ToArray(), [0]), C2paBuilder.Box("free", [1, 2, 3]));
        byte[] open = [0, 0, 0, 0, .. extra[4..]];
        byte[] source = PngWith(length => [Manifest(Label, [Created(), DataHash(Header.Length, length, SHA256.HashData([.. Header, .. C2paSigned.Image]))]), open]);

        (byte[] signed, C2paSigningResult result) = Sign(source);
        C2paVerification verification = Verify(signed);

        Assert.Empty(Failures(verification));
        Assert.Equal(result.ManifestLabel, verification.Store.ActiveManifest!.Label);
        Assert.Equal(extra, Assert.Single(verification.Store.KeptBoxes).ToArray());

        byte[] update = C2paBuilder.Store(Manifest("urn:c2pa:later", [Created()]));
        byte[] original = C2paBuilder.Store(Manifest(Label, [Created()]), extra);
        C2paManifestStore both = ContentCredentialsParser.Read(new ContentCredentialsLocator.Found(original, update), SafetyLimits.Default);
        Assert.Equal(extra, Assert.Single(both.KeptBoxes).ToArray());
    }

    // ---- 16.5.13.1: manifests that differ by redaction ----

    private static (string Label, byte[] Box)[] Assertions() =>
    [
        Created(),
        Assertion("com.example.note", ("text", "private")),
        Assertion("com.example.other", ("text", "public")),
    ];

    // A manifest as a claim generator that redacted assertions leaves it: the claim still lists them, the store no longer holds them.
    private static byte[] Redacted(string label, (string Label, byte[] Box)[] assertions, params string[] dropped) =>
        Manifest(label, assertions, redacted: dropped);

    // A file whose store holds a manifest, and the manifest that says which of its assertions were redacted.
    private static byte[] WithManifests(params byte[][] manifests) =>
        PngWith(_ => manifests);

    private static byte[] Redactor(string label, params string[] redacted) =>
        Manifest(
            "urn:c2pa:redactor",
            [Created()],
            claim: map => map["redacted_assertions"] = redacted.Select(r => (object)("self#jumbf=/c2pa/" + label + "/c2pa.assertions/" + r)).ToArray());

    private static C2paManifestStore Signed(params byte[][] ingredients)
    {
        C2paManifestBuilder manifest = new();
        foreach (byte[] ingredient in ingredients)
        {
            manifest.Ingredients.Add(C2paIngredient.FromData(ingredient));
        }

        (byte[] file, _) = Sign(Image(true), manifest: manifest);
        return Verify(file).Store;
    }

    [Fact]
    public void AManifestThatIsRedactedInTheIngredientReplacesTheOneAlreadyThere()
    {
        (string, byte[])[] assertions = Assertions();
        byte[] whole = Manifest("urn:c2pa:orig", assertions);
        byte[] redacted = Redacted("urn:c2pa:orig", assertions, "com.example.note");
        byte[] first = WithManifests(whole);
        byte[] second = WithManifests(redacted, Redactor("urn:c2pa:orig", "com.example.note"));

        C2paManifestStore store = Signed(first, second);
        C2paManifest[] kept = [.. store.Manifests.Where(m => m.Label == "urn:c2pa:orig")];
        Assert.Single(kept);
        Assert.Null(kept[0].FindAssertion("com.example.note"));
        Assert.NotNull(kept[0].FindAssertion("com.example.other"));
        Assert.Equal(3, store.Manifests.Count);
    }

    [Fact]
    public void AManifestRedactedAlreadyIsNotReplacedByTheWholeOne()
    {
        (string, byte[])[] assertions = Assertions();
        byte[] whole = Manifest("urn:c2pa:orig", assertions);
        byte[] redacted = Redacted("urn:c2pa:orig", assertions, "com.example.note");
        byte[] first = WithManifests(redacted, Redactor("urn:c2pa:orig", "com.example.note"));
        byte[] second = WithManifests(whole);

        C2paManifestStore store = Signed(first, second);
        C2paManifest[] kept = [.. store.Manifests.Where(m => m.Label == "urn:c2pa:orig")];
        Assert.Single(kept);
        Assert.Null(kept[0].FindAssertion("com.example.note"));
        Assert.Equal(3, store.Manifests.Count);
    }

    [Fact]
    public void DifferentRedactionsOfOneManifestAreUnited()
    {
        (string, byte[])[] assertions = Assertions();
        byte[] first = WithManifests(Redacted("urn:c2pa:orig", assertions, "com.example.note"), Redactor("urn:c2pa:orig", "com.example.note"));
        byte[] second = WithManifests(Redacted("urn:c2pa:orig", assertions, "com.example.other"), Redactor("urn:c2pa:orig", "com.example.other"));

        C2paManifestStore store = Signed(first, second);
        C2paManifest[] kept = [.. store.Manifests.Where(m => m.Label == "urn:c2pa:orig")];
        Assert.Single(kept);
        Assert.Null(kept[0].FindAssertion("com.example.note"));
        Assert.Null(kept[0].FindAssertion("com.example.other"));
        Assert.NotNull(kept[0].FindAssertion("c2pa.actions.v2"));
    }

    [Fact]
    public void ADifferenceThatIsNotARedactionGetsALabelOfItsOwn()
    {
        (string, byte[])[] assertions = Assertions();
        byte[] first = WithManifests(Manifest("urn:c2pa:orig", assertions));

        // Fewer assertions, but nobody says they were redacted.
        byte[] second = WithManifests(Redacted("urn:c2pa:orig", assertions, "com.example.note"));
        C2paManifestStore store = Signed(first, second);
        Assert.Equal(3, store.Manifests.Count(m => m.Label.StartsWith("urn:c2pa:orig", StringComparison.Ordinal)) + 1);
    }

    // ---- 16.5.13.4.3: delta validation results ----

    [Fact]
    public void EveryIngredientAssertionOfTheHistoryGetsADelta()
    {
        (byte[] inner, _) = Sign(Image(false, shade: 3));
        C2paManifestBuilder middle = new();
        middle.Ingredients.Add(C2paIngredient.FromData(inner));
        (byte[] outer, _) = Sign(Image(true), manifest: middle);
        C2paManifestBuilder top = new();
        top.Ingredients.Add(C2paIngredient.FromData(outer));
        (byte[] file, _) = Sign(Image(true, shade: 5), manifest: top);

        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));

        // One for the ingredient assertion of the new manifest and one for that of the ingredient's own manifest.
        Assert.Equal(2, verification.IngredientDeltas.Count);
        Assert.All(verification.IngredientDeltas, d => Assert.Contains("/c2pa.assertions/c2pa.ingredient.v3", d.AssertionUri, StringComparison.Ordinal));
        Assert.Equal(2, verification.IngredientDeltas.Select(d => d.AssertionUri).Distinct().Count());

        // What the new manifest's ingredient records is the same: the results of the ingredient, and the deltas of its history.
        C2paIngredientAssertion recorded = (C2paIngredientAssertion)verification.Store.ActiveManifest!.FindAssertion("c2pa.ingredient.v3__1")!;
        Assert.NotNull(recorded.ActiveManifest);
        Assert.Contains("ingredientDeltas", recorded.Value.GetProperty("validationResults").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void ADeltaHoldsOnlyWhatTheCurrentCheckFindsThatTheAssertionDidNotRecord()
    {
        (byte[] inner, _) = Sign(Image(false, shade: 3));
        C2paManifestBuilder middle = new();
        middle.Ingredients.Add(C2paIngredient.FromData(inner));
        (byte[] outer, _) = Sign(Image(true), manifest: middle);
        C2paVerification check = Verify(outer);

        // What the ingredient assertion recorded is left out of its delta: the results of the earlier manifest are not repeated.
        C2paIngredientDelta delta = Assert.Single(check.IngredientDeltas, d => d.AssertionUri.Contains(Verify(outer).Store.ActiveManifest!.Label, StringComparison.Ordinal));
        Assert.DoesNotContain(delta.Status, s => s.Code is "claimSignature.validated" or "claimSignature.insideValidity");
        Assert.Contains(delta.Status, s => s.Code == "ingredient.claimSignature.validated");
    }

    // ---- 9.3: XMP identifiers ----

    private static byte[] WithXmpIds(byte[] file, string? instance, string? document)
    {
        using MemoryStream output = new();
        Raster.EditMetadata(new MemoryStream(file, false), output, m =>
        {
            m.XmpData ??= new XmpData();
            if (instance is not null)
            {
                m.XmpData.Set(new XmpName(XmpNamespaces.XmpMediaManagement, "InstanceID"), instance);
            }

            if (document is not null)
            {
                m.XmpData.Set(new XmpName(XmpNamespaces.XmpMediaManagement, "DocumentID"), document);
            }
        });
        return output.ToArray();
    }

    [Fact]
    public void TheXmpIdentifiersOfAFileAreItsIdentifiers()
    {
        byte[] ingredient = WithXmpIds(Image(false), "xmp.iid:ingredient-1", "xmp.did:ingredient-1");
        byte[] source = WithXmpIds(Image(true), "xmp.iid:asset-1", null);
        C2paManifestBuilder manifest = new();
        manifest.Ingredients.Add(C2paIngredient.FromData(ingredient));
        (byte[] file, _) = Sign(source, manifest: manifest);

        C2paManifest active = Verify(file).Store.ActiveManifest!;
        Assert.Equal("xmp.iid:asset-1", active.Claim!.InstanceId);
        Assert.Equal("xmp.iid:ingredient-1", ((C2paIngredientAssertion)active.FindAssertion("c2pa.ingredient.v3__1")!).InstanceId);
    }

    [Fact]
    public void AFileWithoutXmpGetsAnIdentifierOfItsOwn()
    {
        (byte[] file, _) = Sign(Image(true));
        string? id = Verify(file).Store.ActiveManifest!.Claim!.InstanceId;
        Assert.StartsWith("xmp:iid:", id, StringComparison.Ordinal);
        (byte[] again, _) = Sign(Image(true));
        Assert.NotEqual(id, Verify(again).Store.ActiveManifest!.Claim!.InstanceId);
    }
}
