using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>The thumbnails of a signed manifest (C2PA 16.6.1).</summary>
public class C2paThumbnailSigningTests
{
    private static C2paSigningOptions Thumbnails() => new() { Time = Pki.Now, Thumbnails = true };

    private static C2paEmbeddedDataAssertion Embedded(C2paManifest manifest, string label) =>
        Assert.IsType<C2paEmbeddedDataAssertion>(manifest.FindAssertion(label));

    private static (int Width, int Height) Size(ReadOnlyMemory<byte> jpeg)
    {
        RasterInfo info = Raster.Probe(jpeg);
        Assert.Equal("JPEG", info.Format.Name);
        return (info.Width, info.Height);
    }

    [Fact]
    public void ASignedFileCarriesAThumbnailOfItselfAndOneOfItsParent()
    {
        byte[] original = Image(true, 60, 40);
        byte[] first = Sign(original).File;
        (byte[] file, C2paSigningResult result) = Sign(first, options: Thumbnails());

        Assert.DoesNotContain(result.Warnings, w => w.Id == "Signing.ThumbnailFailed");
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);

        C2paManifest active = verification.Store.ActiveManifest!;
        C2paEmbeddedDataAssertion claim = Embedded(active, "c2pa.thumbnail.claim");
        Assert.Equal("image/jpeg", claim.MediaType);
        Assert.Equal((60, 40), Size(claim.Data));
        C2paEmbeddedDataAssertion ingredient = Embedded(active, "c2pa.thumbnail.ingredient");
        Assert.Equal("image/jpeg", ingredient.MediaType);

        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("self#jumbf=c2pa.assertions/c2pa.thumbnail.ingredient", parent.Thumbnail!.Url);
        Assert.Contains("c2pa.thumbnail.ingredient", parent.Value.GetProperty("relatedAssertions")[0].GetProperty("url").GetString());
    }

    [Fact]
    public void ALongPictureIsScaledToAThousandAndTwentyFourOnItsLongSide()
    {
        (byte[] file, _) = Sign(Image(false, 2000, 1000), options: Thumbnails());
        C2paManifest active = Verify(file).Store.ActiveManifest!;
        Assert.Equal((1024, 512), Size(Embedded(active, "c2pa.thumbnail.claim").Data));
        Assert.Equal((1024, 512), Size(Embedded(active, "c2pa.thumbnail.ingredient").Data));
    }

    [Fact]
    public void ThumbnailsAreOffByDefault()
    {
        (byte[] file, _) = Sign(Image(true));
        C2paManifest active = Verify(file).Store.ActiveManifest!;
        Assert.Null(active.FindAssertion("c2pa.thumbnail.claim"));
        Assert.Null(active.FindAssertion("c2pa.thumbnail.ingredient"));
    }

    [Fact]
    public void ANewCreationHasNoParentToMakeAThumbnailOf()
    {
        C2paManifestBuilder manifest = new() { DigitalSourceType = C2paDigitalSourceType.DigitalCreation };
        (byte[] file, _) = Sign(Image(true), manifest: manifest, options: Thumbnails());
        C2paManifest active = Verify(file).Store.ActiveManifest!;
        Assert.NotNull(active.FindAssertion("c2pa.thumbnail.claim"));
        Assert.Null(active.FindAssertion("c2pa.thumbnail.ingredient"));
    }

    [Fact]
    public void AFileThatCannotBeDecodedGetsNoThumbnailAndAWarning()
    {
        byte[] odd = [.. "not a picture at all"u8.ToArray(), .. new byte[40]];
        C2paSigningOptions options = new() { Time = Pki.Now, Thumbnails = true, Sidecar = true };
        (byte[] sidecar, C2paSigningResult result) = Sign(odd, options: options);

        Assert.Contains(result.Warnings, w => w.Id == "Signing.ThumbnailFailed");
        Assert.NotEmpty(sidecar);
    }

    [Theory]
    [InlineData("tiff/pages3.tif")]
    [InlineData("gif/colors-2.gif")]
    [InlineData("webp/lossless-colors-16.webp")]
    [InlineData("jxl/duck-12bit-lossless.jxl")]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("mpf/uhdr-default.jpg")]
    public void EveryFormatGetsThumbnails(string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));
        (byte[] file, C2paSigningResult result) = Sign(source, options: Thumbnails());

        Assert.DoesNotContain(result.Warnings, w => w.Id == "Signing.ThumbnailFailed");
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        (int width, int height) = Size(Embedded(verification.Store.ActiveManifest!, "c2pa.thumbnail.claim").Data);
        Assert.InRange(Math.Max(width, height), 1, 1024);
    }

    [Fact]
    public void ThePicturesOfAnEditedFileAndItsSourceAreTheOnesRecorded()
    {
        byte[] original = Sign(Image(true, 60, 40)).File;
        using MemoryStream edited = new();
        Raster.EditMetadata(new MemoryStream(original, false), edited, m => m.XmpData = new Egami.Metadata.XmpData { Rights = "Ada" },
            new Egami.Metadata.MetadataEditOptions { Sign = new Egami.Metadata.MetadataEditSigning(EcSigner()) { Options = Thumbnails() } });

        C2paVerification verification = Verify(edited.ToArray());
        Assert.Empty(Failures(verification));
        Assert.NotNull(verification.Store.ActiveManifest!.FindAssertion("c2pa.thumbnail.claim"));
        Assert.NotNull(verification.Store.ActiveManifest.FindAssertion("c2pa.thumbnail.ingredient"));
    }
}
