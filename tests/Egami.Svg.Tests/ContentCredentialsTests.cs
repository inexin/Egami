using Egami.ContentCredentials;

namespace Egami.Svg.Tests;

public class ContentCredentialsTests
{
    private static C2paManifestStore? Read(string metadata) =>
        SvgDocument.Parse($"<svg xmlns='http://www.w3.org/2000/svg' xmlns:c2pa='http://c2pa.org/manifest' width='1' height='1'>{metadata}</svg>")
            .ReadContentCredentials();

    [Fact]
    public void ReadsWhatC2patoolSigned()
    {
        SvgDocument document = SvgDocument.Load(Path.Combine(AppContext.BaseDirectory, "images", "c2pa", "signed.svg"));

        C2paManifestStore store = document.ReadContentCredentials()!;

        Assert.Empty(store.Status);
        Assert.Empty(Assert.Single(store.Manifests).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<metadata/>")]
    [InlineData("<metadata><c2pa:manifest>AAAA</c2pa:manifest><c2pa:manifest>AAAA</c2pa:manifest></metadata>")]
    public void ReadsNothingWithoutOneManifestElement(string metadata) => Assert.Null(Read(metadata));

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    public void ReportsTextThatIsNoStore(string text)
    {
        C2paManifestStore store = Read($"<metadata><c2pa:manifest>{text}</c2pa:manifest></metadata>")!;

        Assert.Empty(store.Manifests);
        Assert.Equal("manifest.inaccessible.malformed", Assert.Single(store.Status).Code);
    }
}
