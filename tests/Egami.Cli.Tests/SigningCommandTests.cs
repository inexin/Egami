using Egami.Cli.Commands;
using Egami.ContentCredentials;

namespace Egami.Cli.Tests;

/// <summary><c>egami credentials sign</c> and <c>update</c>, and <c>--sign</c> on the metadata commands.</summary>
public sealed class SigningCommandTests : IDisposable
{
    private const string Png = "pngsuite/basn6a08.png";
    private const string Jpeg = "jpeg/duck-420.jpg";

    private readonly Tool _tool = new();
    private readonly SigningFiles _files;

    public SigningCommandTests() => _files = new SigningFiles(_tool);

    public void Dispose() => _tool.Dispose();

    // The authority's certificate is the trust list, so a file signed with the test key is trusted.
    private ToolRun Verify(string image) => _tool.Run("credentials", "verify", image, "--trust", SigningFiles.Root);

    private void AssertTrusted(string image)
    {
        ToolRun verify = Verify(image);
        Assert.True(verify.Code == 0, verify.Text + verify.Error);
        Assert.Contains(": trusted; content matches", verify.Text, StringComparison.Ordinal);
    }

    private ToolRun Sign(params string[] args) => _tool.Run(["credentials", "sign", .. args]);

    [Theory]
    [InlineData(Png, "signed.png")]
    [InlineData(Jpeg, "signed.jpg")]
    public void SignedFilesVerifyAsTrustedAndTheOriginalIsLeftAlone(string image, string output)
    {
        string name = _tool.Copy(image);
        byte[] before = File.ReadAllBytes(_tool.PathOf(name));
        ToolRun run = Sign(name, "-o", output, "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.Contains("signed; manifest", run.Text, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));
        AssertTrusted(output);

        // The pixels are those of the original.
        using Raster original = Raster.Load(_tool.PathOf(name));
        using Raster signed = Raster.Load(_tool.PathOf(output));
        Assert.Equal(original.Width, signed.Width);
        Assert.Equal(original.Height, signed.Height);
    }

    [Fact]
    public void DisposingTheIdentityReleasesTheKey()
    {
        string name = _tool.Copy(Png);
        SigningIdentity identity = SigningIdentity.Load(_tool.PathOf(SigningFiles.Pfx), null, SigningFiles.Password, _ => null);
        identity.Dispose();
        using FileStream source = File.OpenRead(_tool.PathOf(name));
        using MemoryStream destination = new();
        Assert.Throws<ObjectDisposedException>(() => Raster.SignContentCredentials(source, destination, identity.Signer));
    }

    [Fact]
    public void TheManifestSaysWhatWasGiven()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(
            name, "-o", "out.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key, "--digital-source-type", "trainedAlgorithmicMedia",
            "--title", "A made-up picture", "--claim-generator", "MyApp/2.1", "--action", "c2pa.edited");
        Assert.True(run.Code == 0, run.Text + run.Error);
        ToolRun shown = _tool.Run("credentials", "show", "out.png");
        Assert.Contains("Title: A made-up picture", shown.Text, StringComparison.Ordinal);
        Assert.Contains("Made with: MyApp 2.1", shown.Text, StringComparison.Ordinal);
        Assert.Contains("source trainedAlgorithmicMedia", shown.Text, StringComparison.Ordinal);
        Assert.Contains("c2pa.edited", shown.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownSourceTypeNamesTheOnesThereAre()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key, "--digital-source-type", "magic");
        Assert.Equal(2, run.Code);
        Assert.Contains("trainedAlgorithmicMedia", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Theory]
    [InlineData(SigningFiles.Pfx, null, true)]
    [InlineData(SigningFiles.PfxWithoutPassword, null, false)]
    [InlineData(SigningFiles.Bundle, null, false)]
    [InlineData(SigningFiles.Chain, SigningFiles.EncryptedKey, true)]
    [InlineData(SigningFiles.Chain, SigningFiles.Key, false)]
    [InlineData(SigningFiles.Leaf, SigningFiles.Key, false)]
    public void EveryFormOfKeyFileSigns(string cert, string? key, bool password)
    {
        string name = _tool.Copy(Png);
        _tool.Environment["EGAMI_TEST_PASSWORD"] = SigningFiles.Password;
        List<string> args = [name, "-o", "out.png", "--cert", cert];
        if (key is not null)
        {
            args.AddRange(["--key", key]);
        }

        if (password)
        {
            args.AddRange(["--password-env", "EGAMI_TEST_PASSWORD"]);
        }

        ToolRun run = Sign([.. args]);
        Assert.True(run.Code == 0, run.Text + run.Error);

        AssertTrusted("out.png");
    }

    [Fact]
    public void ARootIsLeftOutOfTheSignatureAndTheChainCanComeInAnyOrder()
    {
        string name = _tool.Copy(Png);
        File.WriteAllText(_tool.PathOf("backwards.pem"), File.ReadAllText(_tool.PathOf(SigningFiles.Root)) + File.ReadAllText(_tool.PathOf(SigningFiles.Leaf)));
        ToolRun run = _tool.Run("credentials", "sign", name, "-o", "out.png", "--cert", "backwards.pem", "--key", SigningFiles.Key, "--verbose");
        Assert.True(run.Code == 0, run.Text + run.Error);
        AssertTrusted("out.png");
        C2paSignatureVerification signature = Raster.ReadContentCredentials(_tool.PathOf("out.png"))!.VerifySignatures()[0];
        Assert.Single(signature.Certificates);
    }

    [Fact]
    public void ACertificateFileMaySayWhatItHoldsAtAnyLength()
    {
        string name = _tool.Copy(Png);
        File.WriteAllText(_tool.PathOf("described.pem"), new string('x', 8000) + "\n" + File.ReadAllText(_tool.PathOf(SigningFiles.Chain)));
        ToolRun run = _tool.Run("credentials", "sign", name, "-o", "out.png", "--cert", "described.pem", "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
    }

    [Fact]
    public void ACertificateThatIsNotInTheChainIsRefused()
    {
        string name = _tool.Copy(Png);
        using System.Security.Cryptography.ECDsa stranger = System.Security.Cryptography.ECDsa.Create();
        System.Security.Cryptography.X509Certificates.CertificateRequest request = new("CN=Stranger", stranger, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using System.Security.Cryptography.X509Certificates.X509Certificate2 other = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        File.WriteAllText(_tool.PathOf("odd.pem"), File.ReadAllText(_tool.PathOf(SigningFiles.Chain)) + other.ExportCertificatePem());
        ToolRun run = Sign(name, "-o", "out.png", "--cert", "odd.pem", "--key", SigningFiles.Key);
        Assert.Equal(2, run.Code);
        Assert.Contains("not part of the signer's chain", run.Error, StringComparison.Ordinal);
        Assert.Contains("CN=Stranger", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public void AKeyThatIsNotTheCertificatesIsRefused()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.OtherKey);
        Assert.Equal(2, run.Code);
        Assert.Contains("is not the key of any certificate", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Theory]
    [InlineData(SigningFiles.Pfx)]
    [InlineData(SigningFiles.EncryptedKey)]
    public void AWrongPasswordIsRefusedWithoutSayingIt(string file)
    {
        string name = _tool.Copy(Png);
        _tool.Environment["EGAMI_TEST_PASSWORD"] = "not-the-password";
        string[] cert = file == SigningFiles.Pfx ? ["--cert", file] : ["--cert", SigningFiles.Chain, "--key", file];
        ToolRun run = Sign([name, "-o", "out.png", .. cert, "--password-env", "EGAMI_TEST_PASSWORD"]);
        Assert.Equal(2, run.Code);
        Assert.DoesNotContain("not-the-password", run.Error + run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(SigningFiles.Password, run.Error + run.Text, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public void AnUnsetPasswordVariableIsNamed()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Pfx, "--password-env", "EGAMI_NOT_SET");
        Assert.Equal(2, run.Code);
        Assert.Contains("EGAMI_NOT_SET", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutATerminalAPasswordThatIsNeededIsAskedForByName()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Pfx);
        Assert.Equal(2, run.Code);
        Assert.Contains("--password-env", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ATerminalAsksForThePasswordWithoutShowingIt()
    {
        string name = _tool.Copy(Png);
        FakeTerminal terminal = new() { Reply = SigningFiles.Password + "\r" };
        _tool.Terminal = terminal;

        // The terminal types the password back when anything is sent to it; here it is there from the start.
        terminal.Send(string.Empty);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Pfx);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.DoesNotContain(SigningFiles.Password, run.Text + run.Error + terminal.Sent, StringComparison.Ordinal);
        Assert.Contains("Password for", run.Error, StringComparison.Ordinal);
        AssertTrusted("out.png");
    }

    [Fact]
    public void APasswordIsNeverTakenFromTheCommandLine()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.png", "--cert", SigningFiles.Pfx, "--password", SigningFiles.Password);
        Assert.Equal(2, run.Code);
        Assert.False(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public void ACertificateIsNeededAndAPfxTakesNoKey()
    {
        string name = _tool.Copy(Png);
        ToolRun none = Sign(name, "-o", "out.png");
        Assert.Equal(2, none.Code);
        Assert.Contains("--cert", none.Error, StringComparison.Ordinal);

        ToolRun both = Sign(name, "-o", "out.png", "--cert", SigningFiles.PfxWithoutPassword, "--key", SigningFiles.Key);
        Assert.Equal(2, both.Code);
        Assert.Contains("holds its own key", both.Error, StringComparison.Ordinal);

        ToolRun noKey = Sign(name, "-o", "out.png", "--cert", SigningFiles.Chain);
        Assert.Equal(2, noKey.Code);
        Assert.Contains("--key", noKey.Error, StringComparison.Ordinal);

        ToolRun missing = Sign(name, "-o", "out.png", "--cert", "nope.pem");
        Assert.Equal(2, missing.Code);
        Assert.Contains("nope.pem", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void InPlaceReplacesTheFileAndLeavesNothingBeside()
    {
        string name = _tool.Copy(Jpeg);
        ToolRun run = Sign(name, "--in-place", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.Contains("replaced the file", run.Text, StringComparison.Ordinal);
        AssertTrusted(name);
        Assert.DoesNotContain(Directory.GetFiles(_tool.Folder), f => f.EndsWith(".tmp", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith('.'));
    }

    [Fact]
    public void WithoutOutputOrInPlaceNothingIsReplaced()
    {
        string name = _tool.Copy(Png);
        byte[] before = File.ReadAllBytes(_tool.PathOf(name));
        ToolRun run = Sign(name, "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, run.Code);
        Assert.Contains("No output", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));

        // The same file named as the output is the same file.
        ToolRun same = Sign(name, "-o", name, "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, same.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));
    }

    [Fact]
    public void ASignedFileKeepsItsCredentialsAsTheParent()
    {
        string name = _tool.Copy("c2pa/signed.png");
        ToolRun run = Sign(name, "-o", "again.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        AssertTrusted("again.png");
        ToolRun shown = _tool.Run("credentials", "show", "again.png");
        Assert.Contains("with credentials", shown.Text, StringComparison.Ordinal);
        Assert.True(Raster.ReadContentCredentials(_tool.PathOf("again.png"))!.Manifests.Count >= 2);
    }

    [Fact]
    public void ABrokenParentIsWarnedAboutOrRefused()
    {
        string name = _tool.Copy("c2pa/signed.png");
        byte[] data = File.ReadAllBytes(_tool.PathOf(name));
        data[^17] ^= 1;
        File.WriteAllBytes(_tool.PathOf("broken.png"), data);

        ToolRun signed = Sign("broken.png", "-o", "again.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(signed.Code == 0, signed.Text + signed.Error);
        Assert.Contains("Signing.ParentInvalid", signed.Error, StringComparison.Ordinal);

        ToolRun refused = Sign("broken.png", "-o", "refused.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key, "--require-valid-parent");
        Assert.Equal(1, refused.Code);
        Assert.False(File.Exists(_tool.PathOf("refused.png")));
    }

    [Fact]
    public void ASidecarLeavesTheImageAsItIs()
    {
        string name = _tool.Copy("tiff/gray12-lzw.tif", "scan.tif");
        byte[] before = File.ReadAllBytes(_tool.PathOf(name));
        ToolRun run = Sign(name, "--sidecar", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));
        Assert.True(File.Exists(_tool.PathOf("scan.tif.c2pa")), run.Text);
        Assert.Contains("sidecar", run.Text, StringComparison.Ordinal);

        ToolRun inPlace = Sign(name, "--sidecar", "--in-place", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, inPlace.Code);
    }

    [Theory]
    [InlineData("scan.tif")]
    [InlineData("{name}.{ext}")]
    public void ASidecarDoesNotReplaceTheImage(string output)
    {
        string name = _tool.Copy("tiff/gray12-lzw.tif", "scan.tif");
        byte[] before = File.ReadAllBytes(_tool.PathOf(name));

        ToolRun run = Sign(name, "--sidecar", "-o", output, "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf(name)));
    }

    [Fact]
    public void StandardInputToStandardOutput()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Tool.Images, Png));
        ToolRun run = _tool.Run(["credentials", "sign", "-", "-o", "-", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key], data);
        Assert.True(run.Code == 0, run.Error);
        Assert.True(run.Bytes.Length > data.Length);
        File.WriteAllBytes(_tool.PathOf("piped.png"), run.Bytes);
        AssertTrusted("piped.png");
    }

    [Fact]
    public void SeveralFilesAreEachSigned()
    {
        _tool.Copy(Png, "a.png");
        _tool.Copy(Jpeg, "b.jpg");
        ToolRun run = Sign("a.png", "b.jpg", "-o", "out/{name}.{ext}", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        AssertTrusted("out/a.png");
        AssertTrusted("out/b.jpg");
    }

    [Fact]
    public void AFormatThatCannotHoldTheStoreSaysSoAndWritesNothing()
    {
        string name = _tool.Copy("pnm/rgb.ppm", "plain.ppm");
        ToolRun run = Sign(name, "-o", "out.ppm", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(1, run.Code);
        Assert.False(File.Exists(_tool.PathOf("out.ppm")));

        // A sidecar can sign any format.
        ToolRun sidecar = Sign(name, "--sidecar", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(sidecar.Code == 0, sidecar.Text + sidecar.Error);
        Assert.True(File.Exists(_tool.PathOf("plain.ppm.c2pa")));
    }

    [Fact]
    public void AConvertingOutputIsRefused()
    {
        string name = _tool.Copy(Png);
        ToolRun run = Sign(name, "-o", "out.jpg", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, run.Code);
        Assert.Contains("does not convert", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.jpg")));
    }

    [Fact]
    public void AnExpiredCertificateIsWarnedAbout()
    {
        string name = _tool.Copy(Png);
        using System.Security.Cryptography.ECDsa key = System.Security.Cryptography.ECDsa.Create();
        System.Security.Cryptography.X509Certificates.CertificateRequest request = new("CN=Old Signer", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using System.Security.Cryptography.X509Certificates.X509Certificate2 old = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-3), DateTimeOffset.UtcNow.AddYears(-1));
        File.WriteAllText(_tool.PathOf("old.pem"), old.ExportCertificatePem());
        File.WriteAllText(_tool.PathOf("old-key.pem"), key.ExportPkcs8PrivateKeyPem());
        ToolRun run = Sign(name, "-o", "out.png", "--cert", "old.pem", "--key", "old-key.pem");
        Assert.Contains("expired on", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUpdateAddsAManifestToFilesSignedWithRoom()
    {
        string name = _tool.Copy(Png);
        ToolRun first = Sign(name, "-o", "room.png", "--update-room", "12000", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(first.Code == 0, first.Text + first.Error);
        ToolRun update = _tool.Run("credentials", "update", "room.png", "--in-place", "--action", "c2pa.published", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(update.Code == 0, update.Text + update.Error);
        Assert.Contains("updated; manifest", update.Text, StringComparison.Ordinal);
        AssertTrusted("room.png");
        Assert.Contains("c2pa.published", _tool.Run("credentials", "show", "room.png").Text, StringComparison.Ordinal);
        Assert.Equal(2, Raster.ReadContentCredentials(_tool.PathOf("room.png"))!.Manifests.Count);

        // To another file as well.
        ToolRun elsewhere = _tool.Run("credentials", "update", "room.png", "-o", "second.png", "--action", "c2pa.edited.metadata", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(elsewhere.Code == 0, elsewhere.Text + elsewhere.Error);
        AssertTrusted("second.png");
    }

    [Fact]
    public void AnUpdateWithoutRoomSaysHowToLeaveIt()
    {
        string name = _tool.Copy(Png);
        Assert.Equal(0, Sign(name, "-o", "tight.png", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key).Code);
        byte[] before = File.ReadAllBytes(_tool.PathOf("tight.png"));
        ToolRun run = _tool.Run("credentials", "update", "tight.png", "--in-place", "--action", "c2pa.published", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(1, run.Code);
        Assert.Contains("--update-room", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("C2paSigningOptions", run.Error, StringComparison.Ordinal);
        Assert.Contains("the update needs", run.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("tight.png")));
    }

    [Fact]
    public void AnUpdateNeedsAnActionAndCredentials()
    {
        string name = _tool.Copy(Png);
        ToolRun noAction = _tool.Run("credentials", "update", name, "--in-place", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, noAction.Code);

        ToolRun none = _tool.Run("credentials", "update", name, "--in-place", "--action", "c2pa.published", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.NotEqual(0, none.Code);
    }

    [Theory]
    [InlineData("set", new[] { "--copyright", "Ada" })]
    [InlineData("strip", new string[0])]
    public void MetadataEditsSignTheirResult(string command, string[] extra)
    {
        string name = _tool.Copy(Jpeg);
        ToolRun run = _tool.Run(["metadata", command, name, "-o", "out.jpg", .. extra, "--sign", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key]);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.Contains("signed with Content Credentials", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("removed Content Credentials", run.Text, StringComparison.Ordinal);
        AssertTrusted("out.jpg");
        Assert.Contains("c2pa.edited.metadata", _tool.Run("credentials", "show", "out.jpg").Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataCopySignsAndAnEditOfSignedFilesKeepsTheirParent()
    {
        string donor = _tool.Copy(Jpeg, "donor.jpg");
        string name = _tool.Copy("c2pa/signed.jpg");
        ToolRun run = _tool.Run("metadata", "copy", name, "--from", donor, "-o", "out.jpg", "--sign", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        AssertTrusted("out.jpg");
        Assert.True(Raster.ReadContentCredentials(_tool.PathOf("out.jpg"))!.Manifests.Count >= 2);
    }

    [Fact]
    public void AnInPlaceEditThatChangesNothingIsStillSigned()
    {
        string name = _tool.Copy(Jpeg);
        ToolRun run = _tool.Run("metadata", "strip", name, "--in-place", "--sign", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.True(run.Code == 0, run.Text + run.Error);
        Assert.DoesNotContain("nothing to change", run.Text, StringComparison.Ordinal);
        AssertTrusted(name);
    }

    [Fact]
    public void AnEditThatWouldWriteTheImageAgainIsRefusedNotLeftUnsigned()
    {
        string name = _tool.Copy(Jpeg);
        string[] sign = ["--sign", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key];

        ToolRun reencode = _tool.Run(["metadata", "strip", name, "-o", "out.jpg", "--reencode", .. sign]);
        Assert.Equal(2, reencode.Code);
        Assert.False(File.Exists(_tool.PathOf("out.jpg")));

        ToolRun converts = _tool.Run(["metadata", "strip", name, "-o", "out.png", .. sign]);
        Assert.NotEqual(0, converts.Code);
        Assert.False(File.Exists(_tool.PathOf("out.png")));

        ToolRun setting = _tool.Run(["metadata", "strip", name, "-o", "out.jpg", "--quality", "50", .. sign]);
        Assert.Equal(2, setting.Code);
        Assert.False(File.Exists(_tool.PathOf("out.jpg")));

        string ppm = _tool.Copy("pnm/rgb.ppm", "plain.ppm");
        ToolRun other = _tool.Run(["metadata", "strip", ppm, "-o", "out.ppm", .. sign]);
        Assert.Equal(2, other.Code);
        Assert.Contains("--sign", other.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.ppm")));
    }

    [Fact]
    public void SigningOptionsNeedSignAndSignExcludesRemovingCredentials()
    {
        string name = _tool.Copy(Jpeg);
        ToolRun stray = _tool.Run("metadata", "strip", name, "-o", "out.jpg", "--cert", SigningFiles.Chain);
        Assert.Equal(2, stray.Code);
        Assert.Contains("--cert only goes with --sign", stray.Error, StringComparison.Ordinal);

        ToolRun both = _tool.Run("metadata", "strip", name, "-o", "out.jpg", "--sign", "--remove-credentials", "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
        Assert.Equal(2, both.Code);
        Assert.False(File.Exists(_tool.PathOf("out.jpg")));

        ToolRun noKey = _tool.Run("metadata", "set", name, "-o", "out.jpg", "--copyright", "x", "--sign");
        Assert.Equal(2, noKey.Code);
        Assert.Contains("--cert", noKey.Error, StringComparison.Ordinal);
    }

    // The command lines of the signing section of docs/articles/guides/content-credentials.md, marked cli-sample, run as shown.
    [Fact]
    public void TheCommandLinesOfTheGuideRun()
    {
        string page = Path.Combine(Path.GetDirectoryName(Tool.Images)!, "..", "docs", "articles", "guides", "content-credentials.md");
        string markdown = File.ReadAllText(page).ReplaceLineEndings("\n");
        int marker = markdown.IndexOf("<!-- cli-sample: signing -->\n```sh\n", StringComparison.Ordinal);
        Assert.True(marker >= 0, "the guide has no signing sample");
        int start = markdown.IndexOf("```sh\n", marker, StringComparison.Ordinal) + 6;
        string block = markdown[start..markdown.IndexOf("```", start, StringComparison.Ordinal)];

        _tool.Copy(Jpeg, "photo.jpg");
        _tool.Environment["SIGNER_PASSWORD"] = SigningFiles.Password;
        int count = 0;
        foreach (string line in GuideTests.CommandLines("```sh\n" + block + "```"))
        {
            ToolRun run = _tool.Run([.. GuideTests.Split(line).Skip(1)]);
            Assert.True(run.Code == 0, $"{line}\nexit {run.Code}\n{run.Error}{run.Text}");
            count++;
        }

        Assert.True(count >= 5, $"the sample has only {count} command lines");
    }

    // The CLI path holds no more of the picture than the library does: signing a file with 16 MiB more in it allocates the same.
    [Fact]
    [Trait("Category", "Allocation")]
    public void SigningAllocatesTheSameForABigFile()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        string sample = _tool.Copy(Png);
        byte[] png = File.ReadAllBytes(_tool.PathOf(sample));

        long Allocated(string name, int padding)
        {
            // An extra IDAT chunk of zeros before IEND: the file is bigger and decodes the same, and nothing here decodes it.
            byte[] chunk = new byte[12 + padding];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk, padding);
            "IDAT"u8.CopyTo(chunk.AsSpan(4));
            uint crc = uint.MaxValue;
            foreach (byte value in chunk.AsSpan(4, 4 + padding))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }

            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + padding), ~crc);
            File.WriteAllBytes(_tool.PathOf(name), [.. png.AsSpan(0, png.Length - 12), .. chunk, .. png.AsSpan(png.Length - 12)]);
            long fewest = long.MaxValue;
            for (int i = 0; i < 6; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                ToolRun run = Sign(name, "-o", "out-" + name, "--cert", SigningFiles.Chain, "--key", SigningFiles.Key);
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
                Assert.True(run.Code == 0, run.Text + run.Error);
                File.Delete(_tool.PathOf("out-" + name));
            }

            return fewest;
        }

        long small = Allocated("small.png", 100);
        long large = Allocated("large.png", 16 * 1024 * 1024);
        TestContext.Current.TestOutputHelper?.WriteLine($"{small:N0} bytes; with 16 MiB more: {large:N0} bytes");
        Assert.True(large < small + 64_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }

    [Fact]
    public void TheHelpDoesNotOfferAPasswordOption()
    {
        ToolRun help = _tool.Run("credentials", "sign", "--help");
        Assert.Equal(0, help.Code);
        Assert.Contains("--password-env", help.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("--password ", help.Text, StringComparison.Ordinal);
        Assert.Contains("--update-room", help.Text, StringComparison.Ordinal);
    }
}
