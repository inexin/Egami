using Egami.ContentCredentials;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

namespace Egami.Tests.Credentials;

/// <summary>Signing as a file is saved over the file it was made from: the original stays until the signed file is whole.</summary>
public sealed class C2paSaveInPlaceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "egami-inplace-" + Guid.NewGuid().ToString("N"));

    public C2paSaveInPlaceTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, true);

    private static C2paSigningOptions Options() => new() { Time = TestPki.Now };

    private string Original(string name = "photo.jpg")
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, Sign(Image(true, 64, 48)).File);
        return path;
    }

    private static C2paManifestBuilder Edit()
    {
        C2paManifestBuilder manifest = new();
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Cropped));
        return manifest;
    }

    private static JpegWriterOptions Over(string parent, C2paSigner? signer = null) => new JpegWriterOptions
    {
        ContentCredentials = new C2paSaveSigning(signer ?? EcSigner(), parent) { Manifest = Edit(), Options = Options() },
    };

    private static void AssertSignedOverItsParent(string path)
    {
        C2paVerification verification = Verify(File.ReadAllBytes(path));
        Assert.Empty(Failures(verification));
        Assert.Equal(2, verification.Store.Manifests.Count);
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(verification.Store.ActiveManifest!.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.ActiveManifest);
    }

    private void AssertNothingLeftBeside(string path) =>
        Assert.Equal([path], Directory.GetFiles(_directory));

    public static TheoryData<string> EntryPoints() => ["save", "save-progress", "save-async", "save-async-progress", "save-all", "save-all-progress", "yuv"];

    private static async Task Run(string entry, Raster<Rgb8> raster, string path, WriterOptions options)
    {
        switch (entry)
        {
            case "save": raster.Save(path, options); break;
            case "save-progress": raster.Save(path, options, null, CancellationToken.None); break;
            case "save-async": await raster.SaveAsync(path, options, TestContext.Current.CancellationToken); break;
            case "save-async-progress": await raster.SaveAsync(path, options, null, TestContext.Current.CancellationToken); break;
            case "save-all": Raster.SaveAll([raster], path, options); break;
            case "save-all-progress": Raster.SaveAll([raster], path, options, null, CancellationToken.None); break;
            case "yuv":
                using (YuvRaster yuv = YuvRaster.FromRaster(raster, ChromaFormat.Yuv420, YuvColor.Jpeg))
                {
                    yuv.Save(path, options);
                }

                break;
            default: throw new ArgumentOutOfRangeException(nameof(entry));
        }
    }

    [Theory]
    [MemberData(nameof(EntryPoints))]
    public async Task SavingOverTheParentSignsItWithTheOldFileAsParent(string entry)
    {
        string path = Original();
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(path);
        await Run(entry, raster, path, Over(path));
        AssertSignedOverItsParent(path);
        AssertNothingLeftBeside(path);
    }

    [Fact]
    public void TheSamePathInAnotherSpellingIsTheSameFile()
    {
        string path = Original();
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, path);
        string dotted = Path.Combine(_directory, ".", "photo.jpg");
        string detour = Path.Combine(_directory, "nowhere", "..", "photo.jpg");
        Directory.CreateDirectory(Path.Combine(_directory, "nowhere"));
        List<(string Save, string Parent)> spellings =
        [
            (path, relative), (relative, path), (dotted, path), (path, dotted), (detour, path), (path, detour),
        ];
        if (OperatingSystem.IsWindows())
        {
            spellings.Add((path.ToUpperInvariant(), path));
            spellings.Add((path, path.ToUpperInvariant()));
        }

        foreach ((string save, string parent) in spellings)
        {
            Original();
            using Raster<Rgb8> raster = Raster.Load<Rgb8>(path);
            raster.Save(save, Over(parent));
            AssertSignedOverItsParent(path);
        }

        Assert.Equal([path], Directory.GetFiles(_directory));
    }

    [Fact]
    public void SeveralImagesSavedOverTheirParentKeepTheParent()
    {
        string path = Path.Combine(_directory, "pages.tif");
        using Raster<Rgb8> first = Raster.Create<Rgb8>(40, 30);
        using Raster<Rgb8> second = Raster.Create<Rgb8>(20, 10);
        Raster.SaveAll([first, second], path, new WriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner())
            {
                Manifest = new C2paManifestBuilder { DigitalSourceType = C2paDigitalSourceType.DigitalCreation },
                Options = Options(),
            },
        });
        Raster.SaveAll([first, second], path, new WriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner(), path) { Manifest = Edit(), Options = Options() },
        });
        AssertSignedOverItsParent(path);
        Assert.Equal(2, Raster.LoadAll(path).Count);
    }

    public static TheoryData<string> FailingEntryPoints() => ["save", "save-async", "save-all", "yuv"];

    [Theory]
    [MemberData(nameof(FailingEntryPoints))]
    public async Task ASigningThatFailsLeavesTheOriginalAsItWas(string entry)
    {
        string path = Original();
        byte[] before = File.ReadAllBytes(path);
        C2paSigner failing = C2paSigner.FromCallback(EcSigner().Algorithm, EcSigner().Chain, _ => throw new IOException("The key is gone."));
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(path);
        await Assert.ThrowsAnyAsync<IOException>(() => Run(entry, raster, path, Over(path, failing)));
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNothingLeftBeside(path);
    }

    [Theory]
    [MemberData(nameof(FailingEntryPoints))]
    public async Task ASigningThatIsRefusedLeavesTheOriginalAsItWas(string entry)
    {
        string path = Original();
        byte[] before = File.ReadAllBytes(path);
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(path);
        WriterOptions sidecar = new JpegWriterOptions
        {
            ContentCredentials = new C2paSaveSigning(EcSigner(), path) { Manifest = Edit(), Options = new C2paSigningOptions { Time = TestPki.Now, Sidecar = true } },
        };
        await Assert.ThrowsAsync<ArgumentException>(() => Run(entry, raster, path, sidecar));
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNothingLeftBeside(path);
    }

    [Fact]
    public void ACanceledSaveLeavesTheOriginalAsItWas()
    {
        string path = Original();
        byte[] before = File.ReadAllBytes(path);
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(path);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => raster.Save(path, Over(path), null, canceled.Token));
        Assert.Equal(before, File.ReadAllBytes(path));
        AssertNothingLeftBeside(path);
    }

    [Fact]
    public void ASignedSaveToANewPathLeavesNothingBesideItAndTheParentUntouched()
    {
        string parent = Original();
        byte[] before = File.ReadAllBytes(parent);
        string target = Path.Combine(_directory, "edited.jpg");
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(parent);
        raster.Save(target, Over(parent));
        Assert.Equal(before, File.ReadAllBytes(parent));
        AssertSignedOverItsParent(target);
        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    [Fact]
    public void AFailedSignedSaveToANewPathLeavesNoFile()
    {
        string parent = Original();
        string target = Path.Combine(_directory, "edited.jpg");
        C2paSigner failing = C2paSigner.FromCallback(EcSigner().Algorithm, EcSigner().Chain, _ => throw new IOException("The key is gone."));
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(parent);
        Assert.Throws<IOException>(() => raster.Save(target, Over(parent, failing)));
        Assert.Equal([parent], Directory.GetFiles(_directory));
    }
}
