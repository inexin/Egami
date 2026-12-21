using Egami.ContentCredentials;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Signing as a raster is saved, and the typed assertion builders.</summary>
public class C2paSaveSigningTests
{
    private static readonly string[] Creators = ["Ada"];

    private static C2paSigningOptions Options() => new() { Time = Pki.Now };

    private static Raster<Rgb8> Edited(byte[] file)
    {
        Raster<Rgb8> raster = Raster.Load<Rgb8>(file);
        raster.Frames[0].Plane.Row(0)[0] = new Rgb8(1, 2, 3);
        return raster;
    }

    [Fact]
    public void AnEditedRasterIsSavedSignedWithItsSourceAsParent()
    {
        byte[] original = Sign(Image(true, 64, 48)).File;
        using Raster<Rgb8> raster = Edited(original);
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Cropped));
        using MemoryStream output = new();
        raster.Save(output, JpegFormat.Info, new JpegWriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner(), new MemoryStream(original, false)) { Manifest = manifest, Options = Options() },
        });

        C2paVerification verification = Verify(output.ToArray());
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal(2, verification.Store.Manifests.Count);
        C2paManifest active = verification.Store.ActiveManifest!;
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(active.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.cropped"], actions.Actions.Select(a => a.Action));
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.ActiveManifest);
        Assert.Equal("image/jpeg", parent.Format);

        // What was signed is what the plain save writes.
        using MemoryStream plain = new();
        raster.Save(plain, JpegFormat.Info, new JpegWriterOptions());
        using Raster<Rgb8> signedPixels = Raster.Load<Rgb8>(output.ToArray());
        using Raster<Rgb8> plainPixels = Raster.Load<Rgb8>(plain.ToArray());
        Assert.True(signedPixels.Frames[0].Plane.Row(0).SequenceEqual(plainPixels.Frames[0].Plane.Row(0)));
    }

    [Fact]
    public void ThePathOfTheSourceCanBeNamedAndAFileSavedToAPath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "egami-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string source = Path.Combine(directory, "in.png");
            string target = Path.Combine(directory, "out.png");
            File.WriteAllBytes(source, Sign(Image(false)).File);
            using Raster<Rgb8> raster = Raster.Load<Rgb8>(source);
            raster.Save(target, new PngWriterOptions { ContentCredentials = new C2paSaveSigning(EcSigner(), source) { Options = Options() } });

            C2paVerification verification = Verify(File.ReadAllBytes(target));
            Assert.Empty(Failures(verification));
            Assert.Equal(2, verification.Store.Manifests.Count);
            C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(verification.Store.ActiveManifest!.FindAssertion("c2pa.ingredient.v3"));
            Assert.Equal("in.png", parent.Title);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task TheAsyncSaveSignsToo()
    {
        byte[] original = Image(true);
        using Raster<Rgb8> raster = Edited(original);
        using MemoryStream output = new();
        await raster.SaveAsync(output, JpegFormat.Info, new JpegWriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner(), new MemoryStream(original, false)) { Options = Options() },
        }, TestContext.Current.CancellationToken);
        Assert.Empty(Failures(Verify(output.ToArray())));
    }

    [Fact]
    public void ANewCreationNeedsNoParentButADigitalSourceType()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(32, 32);
        using MemoryStream output = new();
        C2paManifestBuilder creation = new() { DigitalSourceType = C2paDigitalSourceType.DigitalCreation };
        raster.Save(output, PngFormat.Info, new PngWriterOptions { ContentCredentials = new C2paSaveSigning(EcSigner()) { Manifest = creation, Options = Options() } });
        C2paManifest active = Verify(output.ToArray()).Store.ActiveManifest!;
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(active.FindAssertion("c2pa.actions.v2"));
        Assert.Equal("c2pa.created", Assert.Single(actions.Actions).Action);

        Assert.Throws<ArgumentException>(() => raster.Save(new MemoryStream(), PngFormat.Info,
            new PngWriterOptions { ContentCredentials = new C2paSaveSigning(EcSigner()) { Options = Options() } }));
    }

    [Fact]
    public void ThumbnailsAreMadeOfTheRasterItself()
    {
        byte[] original = Image(true, 80, 60);
        using Raster<Rgb8> raster = Edited(original);
        using MemoryStream output = new();
        raster.Save(output, JpegFormat.Info, new JpegWriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner(), new MemoryStream(original, false))
            {
                Options = new C2paSigningOptions { Time = Pki.Now, Thumbnails = true },
            },
        });
        C2paManifest active = Verify(output.ToArray()).Store.ActiveManifest!;
        Assert.NotNull(active.FindAssertion("c2pa.thumbnail.claim"));
        Assert.NotNull(active.FindAssertion("c2pa.thumbnail.ingredient"));
    }

    [Fact]
    public void ASidecarCannotBeWrittenWhileSaving()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        C2paSaveSigning signing = new(EcSigner()) { Manifest = new C2paManifestBuilder { DigitalSourceType = C2paDigitalSourceType.DigitalCreation }, Options = new C2paSigningOptions { Sidecar = true } };
        Assert.Throws<ArgumentException>(() => raster.Save(new MemoryStream(), PngFormat.Info, new PngWriterOptions { ContentCredentials = signing }));
    }

    [Fact]
    public void AFormatThatCannotHoldTheStoreIsRefused()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        C2paSaveSigning signing = new(EcSigner()) { Manifest = new C2paManifestBuilder { DigitalSourceType = C2paDigitalSourceType.DigitalCreation }, Options = Options() };
        Assert.Throws<UnsupportedFormatException>(() => raster.Save(new MemoryStream(), "bmp", new Egami.Formats.WriterOptions { ContentCredentials = signing }));
    }

    // ---- the builders ----------------------------------------------------------------------------------------------------------

    private static C2paManifest SignedWith(C2paManifestBuilder manifest) =>
        Verify(Sign(Image(true), manifest: manifest.WithCreation()).File).Store.ActiveManifest!;

    [Fact]
    public void AnAiDisclosureIsWrittenAndReadBack()
    {
        C2paManifestBuilder manifest = new();
        manifest.AddAiDisclosure(
            "c2pa.types.model.pytorch", "Painter", "pkg:huggingface/acme/painter@main", C2paOversightLevel.HumanValidated, ["cs.AI", "physics.optics"]);
        C2paAiDisclosureAssertion disclosure = Assert.IsType<C2paAiDisclosureAssertion>(SignedWith(manifest).FindAssertion("c2pa.ai-disclosure"));
        Assert.Equal("c2pa.types.model.pytorch", disclosure.ModelType);
        Assert.Equal("Painter", disclosure.ModelName);
        Assert.Equal("pkg:huggingface/acme/painter@main", disclosure.ModelIdentifier);
        Assert.Equal("human_validated", disclosure.HumanOversightLevel);
        Assert.Equal(["cs.AI", "physics.optics"], disclosure.ScientificDomains);
    }

    [Fact]
    public void AnAiDisclosureRefusesWhatTheSpecificationDoesNot()
    {
        C2paManifestBuilder manifest = new();
        Assert.Throws<ArgumentException>(() => manifest.AddAiDisclosure(""));
        Assert.Throws<ArgumentException>(() => manifest.AddAiDisclosure("m", humanOversightLevel: "mostly"));
        Assert.Throws<ArgumentException>(() => manifest.AddAiDisclosure("m", scientificDomains: ["AI"]));
    }

    [Fact]
    public void TrainingAndMiningIsWrittenAndReadBack()
    {
        C2paManifestBuilder manifest = new();
        manifest.AddTrainingMining(
        [
            new C2paTrainingMiningEntry(C2paTrainingUse.AiGenerativeTraining, C2paTrainingUse.NotAllowed, null),
            new C2paTrainingMiningEntry(C2paTrainingUse.DataMining, C2paTrainingUse.Constrained, "Only for research"),
        ]);
        C2paTrainingMiningAssertion assertion = Assert.IsType<C2paTrainingMiningAssertion>(SignedWith(manifest).FindAssertion("cawg.training-mining"));
        Assert.Equal(
            [("cawg.ai_generative_training", "notAllowed", (string?)null), ("cawg.data_mining", "constrained", "Only for research")],
            assertion.Entries.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => (e.Name, e.Use, e.ConstraintInfo)));

        C2paManifestBuilder legacy = new();
        legacy.AddTrainingMining([new C2paTrainingMiningEntry("c2pa.ai_training", C2paTrainingUse.Allowed, null)], legacyLabel: true);
        Assert.IsType<C2paTrainingMiningAssertion>(SignedWith(legacy).FindAssertion("c2pa.training-mining"));

        // CAWG 1.1, 3.2: custom uses of one's own are allowed, and constraint_info is a field of any entry.
        C2paManifestBuilder custom = new();
        custom.AddTrainingMining(
        [
            new C2paTrainingMiningEntry("com.example.summaries", C2paTrainingUse.Allowed, "Credit the author"),
            new C2paTrainingMiningEntry(C2paTrainingUse.AiTraining, C2paTrainingUse.Allowed, null),
        ]);
        C2paTrainingMiningAssertion read = Assert.IsType<C2paTrainingMiningAssertion>(SignedWith(custom).FindAssertion("cawg.training-mining"));
        Assert.Contains(read.Entries, e => e is { Name: "com.example.summaries", Use: "allowed", ConstraintInfo: "Credit the author" });
    }

    [Fact]
    public void TrainingAndMiningRefusesWhatMakesNoSense()
    {
        C2paManifestBuilder manifest = new();
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry("com.example.x", "maybe", null)]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry("com.example.x", "allowed", "")]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry("cawg.ai_painting", "allowed", null)]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry("c2pa.ai_training", "allowed", null)]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry("not a label!", "allowed", null)]));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining([new C2paTrainingMiningEntry(C2paTrainingUse.AiTraining, "allowed", null)], legacyLabel: true));
        Assert.Throws<ArgumentException>(() => manifest.AddTrainingMining(
            [new C2paTrainingMiningEntry("com.example.x", "allowed", null), new C2paTrainingMiningEntry("com.example.x", "allowed", null)]));
    }

    [Fact]
    public void AMetadataAssertionHasItsContextWrittenFromThePrefixes()
    {
        C2paManifestBuilder manifest = new();
        manifest.AddMetadata(new Dictionary<string, object?>
        {
            ["dc:creator"] = Creators,
            ["exif:FNumber"] = 4.0,
            ["tiff:Make"] = "Acme",
            ["exif:GPSAltitudeRef"] = 0,
        });
        C2paMetadataAssertion metadata = Assert.IsType<C2paMetadataAssertion>(SignedWith(manifest).FindAssertion("c2pa.metadata"));
        Assert.Equal("Acme", metadata.Value.GetProperty("tiff:Make").GetString());
        Assert.Equal("http://ns.adobe.com/exif/1.0/", metadata.Value.GetProperty("@context").GetProperty("exif").GetString());
        Assert.Equal("Ada", metadata.Value.GetProperty("dc:creator").GetProperty("@list")[0].GetString());
        Assert.False(metadata.Value.GetProperty("@context").TryGetProperty("photoshop", out _));
    }

    [Fact]
    public void AMetadataAssertionRefusesAFieldOutsideTheSchemas()
    {
        C2paManifestBuilder manifest = new();
        Assert.Throws<ArgumentException>(() => manifest.AddMetadata(new Dictionary<string, object?>()));
        Assert.Throws<ArgumentException>(() => manifest.AddMetadata(new Dictionary<string, object?> { ["Title"] = "x" }));
        Assert.Throws<ArgumentException>(() => manifest.AddMetadata(new Dictionary<string, object?> { ["acme:Title"] = "x" }));
        Assert.Throws<ArgumentException>(() => manifest.AddMetadata(new Dictionary<string, object?> { ["dc:title"] = new object() }));
    }
}

internal static class C2paSaveSigningTestExtensions
{
    internal static C2paManifestBuilder WithCreation(this C2paManifestBuilder manifest)
    {
        manifest.DigitalSourceType ??= C2paDigitalSourceType.DigitalCreation;
        return manifest;
    }
}
