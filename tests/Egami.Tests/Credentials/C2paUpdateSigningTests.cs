using System.Buffers.Binary;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Update manifests (C2PA 11.3.3).</summary>
public class C2paUpdateSigningTests
{
    private static C2paManifestBuilder Published() => new()
    {
        Actions = { new C2paActionEntry(C2paActionName.Published) },
    };

    private static (byte[] File, C2paSigningResult Result) Update(
        byte[] file, C2paManifestBuilder? manifest = null, C2paSigningOptions? options = null)
    {
        using MemoryStream output = new();
        C2paSigningResult result = Raster.UpdateContentCredentials(
            new MemoryStream(file, false), output, EcSigner(), manifest ?? Published(), options ?? new C2paSigningOptions { Time = Pki.Now });
        return (output.ToArray(), result);
    }

    private static byte[] SignedWithRoom(byte[] source, int room = 8000) =>
        Sign(source, options: new C2paSigningOptions { Time = Pki.Now, UpdateRoom = room }).File;

    [Fact]
    public void AnUpdateAddsAManifestAndKeepsEveryByteOutsideTheStore()
    {
        byte[] signed = SignedWithRoom(Image(true));
        (byte[] updated, C2paSigningResult result) = Update(signed);

        Assert.Equal(signed.Length, updated.Length);
        C2paVerification verification = Verify(updated);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal(2, verification.Store.Manifests.Count);
        C2paManifest active = verification.Store.ActiveManifest!;
        Assert.Equal(C2paManifestKind.Update, active.Kind);
        Assert.Equal(result.ManifestLabel, active.Label);

        C2paActionsAssertion actions = Assert.IsType<C2paActionsAssertion>(active.FindAssertion("c2pa.actions.v2"));
        Assert.Equal(["c2pa.opened", "c2pa.published"], actions.Actions.Select(a => a.Action));
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.ActiveManifest);
        Assert.NotNull(parent.ClaimSignature);
        Assert.DoesNotContain(active.Assertions, a => a.Type.StartsWith("c2pa.hash.", StringComparison.Ordinal));

        // The pixels, and so every covered byte: the file's hard binding still holds.
        Assert.Contains(verification.Status, s => s.Code == "assertion.dataHash.match");
    }

    [Fact]
    public void AnUpdateIsRefusedWhenTheStoreHasNoRoomForIt()
    {
        byte[] signed = Sign(Image(true)).File;
        using MemoryStream output = new();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Raster.UpdateContentCredentials(
            new MemoryStream(signed, false), output, EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now }));
        Assert.Contains("UpdateRoom", error.Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void AFileWithoutCredentialsCannotBeUpdated()
    {
        using MemoryStream output = new();
        Assert.Throws<InvalidOperationException>(() => Raster.UpdateContentCredentials(
            new MemoryStream(Image(true), false), output, EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now }));
    }

    [Fact]
    public void AnUpdateMayNotChangeTheContent()
    {
        byte[] signed = SignedWithRoom(Image(true));
        C2paManifestBuilder edits = new() { Actions = { new C2paActionEntry(C2paActionName.Cropped) } };
        Assert.Throws<ArgumentException>(() => Update(signed, edits));

        C2paManifestBuilder creation = new() { DigitalSourceType = C2paDigitalSourceType.DigitalCreation };
        Assert.Throws<ArgumentException>(() => Update(signed, creation));

        C2paManifestBuilder thumbnail = new();
        thumbnail.AddAssertion("c2pa.thumbnail.claim", new byte[] { 0xA0 });
        Assert.Throws<ArgumentException>(() => Update(signed, thumbnail));
    }

    [Fact]
    public void AnUpdateOfAnUpdateKeepsBothManifests()
    {
        byte[] signed = SignedWithRoom(Image(true), 24000);
        (byte[] once, _) = Update(signed);
        (byte[] twice, _) = Update(once, new C2paManifestBuilder { Actions = { new C2paActionEntry(C2paActionName.EditedMetadata) } });

        Assert.Equal(signed.Length, twice.Length);
        C2paVerification verification = Verify(twice);
        Assert.Empty(Failures(verification));
        Assert.Equal(3, verification.Store.Manifests.Count);
    }

    [Fact]
    public void AnUpdateCanSayThatTheCertificateStatusChanged()
    {
        byte[] signed = SignedWithRoom(Image(true));
        C2paManifestBuilder manifest = Published();
        manifest.AddJsonAssertion("com.example.note", "{\"note\":\"re-signed\"}");
        (byte[] updated, _) = Update(signed, manifest);
        Assert.NotNull(Verify(updated).Store.ActiveManifest!.FindAssertion("com.example.note"));
    }

    [Fact]
    public void ThePaddingIsFilledToTheLengthOfTheOldStore()
    {
        // Rooms of every residue: the free box and the signature's own padding make up what is left.
        for (int room = 6000; room < 6040; room++)
        {
            byte[] signed = SignedWithRoom(Image(true), room);
            (byte[] updated, _) = Update(signed);
            Assert.Equal(signed.Length, updated.Length);
            Assert.Empty(Failures(Verify(updated)));
        }
    }

    [Theory]
    [InlineData("tiff/pages3.tif")]
    [InlineData("gif/colors-2.gif")]
    [InlineData("webp/lossless-colors-16.webp")]
    [InlineData("jxl/duck-12bit-lossless.jxl")]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("mpf/uhdr-default.jpg")]
    public void EveryFormatCanBeUpdated(string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));
        byte[] signed = SignedWithRoom(source);
        (byte[] updated, _) = Update(signed);

        C2paVerification verification = Verify(updated);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paManifestKind.Update, verification.Store.ActiveManifest!.Kind);
    }

    // A.5.2: the box that holds the store is kept as the original, and the update manifest is in a box of its own at the end.
    [Theory]
    [InlineData("avif/duck-420-q60.avif")]
    public void AnUpdateOfAnIsoBaseMediaFileAddsAnUpdateBox(string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));
        byte[] signed = Sign(source).File;
        Assert.Equal(["manifest"], Purposes(signed));

        (byte[] updated, C2paSigningResult result) = Update(signed);
        Assert.Equal(["original", "update"], Purposes(updated));
        Assert.True(updated.Length > signed.Length);
        C2paVerification verification = Verify(updated);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Equal(2, verification.Store.Manifests.Count);
        Assert.Equal(result.ManifestLabel, verification.Store.ActiveManifest!.Label);
        Assert.Contains(verification.Status, s => s.Code == "assertion.bmffHash.match");

        // Another update replaces the update box, which stays the last of the file, and holds both update manifests.
        (byte[] twice, C2paSigningResult second) = Update(updated);
        Assert.Equal(["original", "update"], Purposes(twice));
        C2paVerification again = Verify(twice);
        Assert.Empty(Failures(again));
        Assert.Equal(3, again.Store.Manifests.Count);
        Assert.Equal(second.ManifestLabel, again.Store.ActiveManifest!.Label);
        Assert.Equal(result.ManifestLabel, again.Store.Manifests[1].Label);
    }

    // 11.5.3.4: a box to maintain in the store of an update box is still there when the update box is written again.
    [Fact]
    public void AnotherUpdateKeepsTheBoxesOfTheUpdateBox()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "avif/duck-420-q60.avif"));
        byte[] updated = Update(Sign(source).File).File;
        byte[] extra = C2paBuilder.Box("jumb", C2paBuilder.Box("jumd", C2paBuilder.Uuid("zzzz"), [3], "com.example.keep"u8.ToArray(), [0]), C2paBuilder.Box("free", [1, 2, 3]));

        // The update box is the last of the file: its 35 bytes of headers, then the store, whose description comes first.
        int box = updated.AsSpan().LastIndexOf(ManifestSigner.C2paUserType) - 8;
        int store = box + 35;
        int at = store + 8 + BinaryPrimitives.ReadInt32BigEndian(updated.AsSpan(store + 8));
        byte[] file = [.. updated[..at], .. extra, .. updated[at..]];
        foreach (int length in (int[])[box, store])
        {
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(length), BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(length)) + extra.Length);
        }

        Assert.Equal(extra, Assert.Single(Verify(file).Store.KeptBoxes).ToArray());

        C2paVerification verification = Verify(Update(file).File);

        Assert.Empty(Failures(verification));
        Assert.Equal(extra, Assert.Single(verification.Store.KeptBoxes).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileThatCannotBeReplacedLeavesNoCopyBesideIt(bool update)
    {
        string folder = Directory.CreateTempSubdirectory("egami-sign").FullName;
        string path = Path.Combine(folder, "picture.png");
        try
        {
            File.WriteAllBytes(path, update ? SignedWithRoom(Image(false)) : Image(false));
            File.SetAttributes(path, FileAttributes.ReadOnly);

            // Windows refuses to replace a read-only file; other systems replace it.
            Record.Exception(() => _ = update
                ? Raster.UpdateContentCredentials(path, EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now })
                : Raster.SignContentCredentials(path, EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now }));

            Assert.Equal(path, Assert.Single(Directory.GetFiles(folder)));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
    }

    // The purposes of the top-level C2PA boxes of an ISO base media file, in order.
    private static string[] Purposes(byte[] file)
    {
        List<string> purposes = [];
        for (int position = 0; position + 8 <= file.Length;)
        {
            uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
            if (System.Text.Encoding.ASCII.GetString(file, position + 4, 4) == "uuid"
                && file.AsSpan(position + 8, 16).SequenceEqual(ManifestSigner.C2paUserType))
            {
                ReadOnlySpan<byte> purpose = file.AsSpan(position + 28, 9);
                purposes.Add(System.Text.Encoding.ASCII.GetString(purpose[..purpose.IndexOf((byte)0)]));
            }

            position += (int)size;
        }

        return [.. purposes];
    }

    [Fact]
    public void ThePngAndTheFileOnDiskAreUpdatedInPlace()
    {
        byte[] signed = SignedWithRoom(Image(false));
        string path = Path.Combine(Path.GetTempPath(), "egami-update-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            File.WriteAllBytes(path, signed);
            Raster.UpdateContentCredentials(path, EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now });
            Assert.Empty(Failures(Verify(File.ReadAllBytes(path))));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TheAsyncUpdateCanBeCanceled()
    {
        byte[] signed = SignedWithRoom(Image(true));
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.UpdateContentCredentialsAsync(
            new MemoryStream(signed, false), new MemoryStream(), EcSigner(), Published(), new C2paSigningOptions { Time = Pki.Now },
            cancellationToken: cancel.Token));
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void AnUpdateHoldsTheFileOnceAndAllocatesNothingElseThatGrows()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        C2paSigner signer = EcSigner();
        (long Length, long Allocated) Measure(int side)
        {
            byte[] file = SignedWithRoom(Image(false, side, side));
            using MemoryStream source = new(file, false);
            using MemoryStream destination = new(file.Length + 65536);
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                source.Position = 0;
                destination.SetLength(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.UpdateContentCredentials(source, destination, signer, Published(), new C2paSigningOptions { Time = Pki.Now });
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return (file.Length, fewest);
        }

        (long smallLength, long small) = Measure(24);
        (long largeLength, long large) = Measure(1500);
        TestContext.Current.TestOutputHelper?.WriteLine($"{small:N0} bytes for {smallLength:N0}; {large:N0} bytes for {largeLength:N0}");

        // The updated file is made in memory to be checked before it is written: once, and a little for the check.
        Assert.True(large - small < 3 * (largeLength - smallLength) + 4_000, $"{large:N0} bytes for {largeLength:N0}, {small:N0} for {smallLength:N0}.");
    }
}
