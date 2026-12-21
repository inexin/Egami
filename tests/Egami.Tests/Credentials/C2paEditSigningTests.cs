using Egami.ContentCredentials;
using Egami.Metadata;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

namespace Egami.Tests.Credentials;

/// <summary>A metadata edit that signs the file it writes.</summary>
public class C2paEditSigningTests
{
    private static MetadataEditOptions Signing(C2paManifestBuilder? manifest = null) => new()
    {
        Sign = new MetadataEditSigning(EcSigner()) { Manifest = manifest, Options = Now() },
    };

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));

    private static (byte[] File, MetadataEditResult Result) Edit(byte[] source, MetadataEditOptions options, Stream? input = null)
    {
        using MemoryStream output = new();
        MetadataEditResult result = Raster.EditMetadata(
            input ?? new MemoryStream(source, false), output, m => m.XmpData = new XmpData { Rights = "Ada" }, options);
        return (output.ToArray(), result);
    }

    [Theory]
    [InlineData("c2pa/signed.jpg")]
    [InlineData("c2pa/signed.png")]
    [InlineData("c2pa/signed.webp")]
    [InlineData("c2pa/signed.tif")]
    [InlineData("c2pa/signed.gif")]
    [InlineData("c2pa/signed.jxl")]
    [InlineData("c2pa/signed.avif")]
    public void AnEditOfASignedFileLeavesItVerifyingWithTheOldManifestAsParent(string name)
    {
        byte[] source = Read(name);
        (byte[] file, MetadataEditResult result) = Edit(source, Signing());

        Assert.NotNull(result.Signing);
        Assert.DoesNotContain(result.Warnings, w => w.Id == "Metadata.ContentCredentialsInvalid");
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        C2paManifest active = verification.Store.ActiveManifest!;
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(active.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.edited.metadata"], actions.Actions.Select(a => a.Action));
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.Manifest);
        Assert.Equal(2, verification.Store.Manifests.Count);

        // The old manifest is the one the source held, and it is not an update manifest.
        Assert.Equal(Verify(source).Store.ActiveManifest!.Label, parent.Manifest!.Label);
        Assert.Equal(C2paManifestKind.Standard, active.Kind);
        Assert.Equal("Ada", Raster.ReadMetadata(new MemoryStream(file)).XmpData?.Rights);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEditOfAnUnsignedFileSignsIt(bool jpeg)
    {
        (byte[] file, MetadataEditResult result) = Edit(Image(jpeg), Signing());

        Assert.NotNull(result.Signing);
        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Single(verification.Store.Manifests);
    }

    [Fact]
    public void TheCallersActionsComeBeforeTheEdit()
    {
        C2paManifestBuilder manifest = new() { Title = "Retitled" };
        manifest.Actions.Add(new C2paActionEntry(C2paActionName.Cropped));
        (byte[] file, _) = Edit(Image(jpeg: true), Signing(manifest));

        C2paManifest active = Verify(file).Store.ActiveManifest!;
        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(active.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.cropped", "c2pa.edited.metadata"], actions.Actions.Select(a => a.Action));

        // The builder the caller gave is as it was.
        Assert.Single(manifest.Actions);
    }

    [Fact]
    public void ASourceThatCannotSeekIsSignedToo()
    {
        byte[] source = Read("c2pa/signed.jpg");
        (byte[] file, MetadataEditResult result) = Edit(source, Signing(), new ForwardOnly(source));

        Assert.NotNull(result.Signing);
        Assert.Empty(Failures(Verify(file)));
    }

    [Theory]
    [InlineData("c2pa/signed.jpg")]
    [InlineData("c2pa/signed.png")]
    [InlineData("c2pa/signed.avif")]
    [InlineData("c2pa/signed.tif")]
    [InlineData("c2pa/signed.gif")]
    [InlineData("c2pa/signed.webp")]
    [InlineData("c2pa/signed.jxl")]
    public void ADestinationThatCannotSeekIsToldTheLengthItGot(string name)
    {
        byte[] source = Read(name);
        using MemoryStream sink = new();
        MetadataEditResult result = Raster.EditMetadata(
            new MemoryStream(source, false), new WriteOnly(sink), m => m.XmpData = new XmpData { Rights = "Ada" }, Signing());

        Assert.Equal(sink.Length, result.BytesAfter);
        Assert.Empty(Failures(Verify(sink.ToArray())));
    }

    [Fact]
    public void AnEditThatChangesNothingStillSigns()
    {
        byte[] source = Read("c2pa/signed.jpg");
        using MemoryStream output = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source, false), output, _ => { }, Signing());

        Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
        Assert.NotNull(result.Signing);
        Assert.Equal(2, Verify(output.ToArray()).Store.Manifests.Count);
    }

    [Fact]
    public void AFileEditThatSignsReplacesTheFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(path, Read("c2pa/signed.jpg"));
        try
        {
            MetadataEditResult result = Raster.EditMetadata(path, m => m.XmpData = new XmpData { Rights = "Ada" }, Signing());
            Assert.NotNull(result.Signing);
            Assert.Empty(Failures(Verify(File.ReadAllBytes(path))));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AFileEditThatChangesNothingStillReplacesTheFileWithTheSignedOne()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-{Guid.NewGuid():N}.jpg");
        byte[] original = Image(jpeg: true);
        File.WriteAllBytes(path, original);
        try
        {
            MetadataEditResult result = Raster.EditMetadata(path, _ => { }, Signing());
            Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
            Assert.NotNull(result.Signing);
            byte[] after = File.ReadAllBytes(path);
            Assert.NotEqual(original.Length, after.Length);
            Assert.Empty(Failures(Verify(after)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ASidecarIsRefused()
    {
        MetadataEditOptions options = new() { Sign = new MetadataEditSigning(EcSigner()) { Options = new C2paSigningOptions { Sidecar = true } } };
        Assert.Throws<ArgumentException>(() => Edit(Image(jpeg: true), options));
    }

    [Fact]
    public void ASourceWhoseCredentialsFailIsRecordedAsSuch()
    {
        byte[] source = Read("c2pa/signed.jpg");
        source[source.Length / 3] ^= 0x40;
        (byte[] file, MetadataEditResult result) = Edit(source, Signing());

        Assert.NotNull(result.Signing);
        Assert.NotEqual(C2paValidationState.Trusted, result.Signing.ParentState);
    }

    private sealed class WriteOnly(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    private sealed class ForwardOnly(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data, false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
