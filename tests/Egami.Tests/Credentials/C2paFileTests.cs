using System.Buffers.Binary;
using System.Text;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paBuilder;

namespace Egami.Tests.Credentials;

public class C2paFileTests
{
    private const string Malformed = "manifest.inaccessible.malformed";

    private static readonly byte[] Data = Simple();

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "images", "c2pa");

    private static byte[] Be32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Le32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static void Found(byte[] file)
    {
        C2paManifestStore store = Raster.ReadContentCredentials(file)!;
        Assert.Empty(store.Status);
        Assert.Equal(Data, store.Data.ToArray());
    }

    private static void Nothing(byte[] file) => Assert.Null(Raster.ReadContentCredentials(file));

    private static void Broken(byte[] file)
    {
        C2paManifestStore store = Raster.ReadContentCredentials(file)!;
        Assert.Empty(store.Manifests);
        Assert.Equal(Malformed, Assert.Single(store.Status).Code);
    }

    [Theory]
    [InlineData("signed.jpg")]
    [InlineData("signed.png")]
    [InlineData("signed.gif")]
    [InlineData("signed.webp")]
    [InlineData("signed.tif")]
    [InlineData("signed.avif")]
    [InlineData("signed.jxl")]
    [InlineData("v1.jpg")]
    public void ReadsWhatC2patoolSigned(string name)
    {
        string path = Path.Combine(Folder, name);
        C2paManifestStore store = Raster.ReadContentCredentials(path)!;

        Assert.Empty(store.Status);
        C2paManifest manifest = Assert.Single(store.Manifests);
        Assert.Empty(manifest.Status);
        Assert.False(manifest.SignatureData.IsEmpty);
        foreach (C2paHashedUri reference in manifest.Claim!.CreatedAssertions.Concat(manifest.Claim.GatheredAssertions))
        {
            Assert.IsAssignableFrom<C2paAssertion>(store.Resolve(manifest, reference.Url));
        }

        C2paActionsAssertion actions = manifest.Assertions.OfType<C2paActionsAssertion>().Single();
        Assert.NotEmpty(actions.Actions);
    }

    [Fact]
    public void ReadsIngredientsAndUpdates()
    {
        C2paManifestStore chain = Raster.ReadContentCredentials(Path.Combine(Folder, "chain.jpg"))!;
        C2paManifestStore update = Raster.ReadContentCredentials(Path.Combine(Folder, "update.jpg"))!;

        Assert.Same(chain.Manifests[0], chain.ActiveManifest!.Assertions.OfType<C2paIngredientAssertion>().Single().Manifest);
        Assert.Equal(C2paManifestKind.Update, update.ActiveManifest!.Kind);
        Assert.Same(update.Manifests[0], update.ActiveManifest.Assertions.OfType<C2paIngredientAssertion>().Single().Manifest);
    }

    [Fact]
    public async Task ReadsStreamsMemoryAndPathsAlike()
    {
        string path = Path.Combine(Folder, "signed.png");
        byte[] file = File.ReadAllBytes(path);
        string label = Raster.ReadContentCredentials(path)!.ActiveManifest!.Label;
        using MemoryStream offset = new([1, 2, 3, .. file]) { Position = 3 };
        using OneWayStream forward = new(file);
        using OneWayStream forwardAsync = new(file);
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.Equal(label, Raster.ReadContentCredentials(offset)!.ActiveManifest!.Label);
        Assert.Equal(label, Raster.ReadContentCredentials(forward)!.ActiveManifest!.Label);
        Assert.Equal(label, (await Raster.ReadContentCredentialsAsync(forwardAsync, cancellationToken: ct))!.ActiveManifest!.Label);
        Assert.Equal(label, (await Raster.ReadContentCredentialsAsync(path, cancellationToken: ct))!.ActiveManifest!.Label);
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 100 } };
        using OneWayStream tooBig = new(file);
        Assert.Throws<LimitExceededException>(() => Raster.ReadContentCredentials(tooBig, small));
    }

    [Fact]
    public void ReadsSidecarsAndReportsRemoteStores()
    {
        C2paManifestStore beside = Raster.ReadContentCredentials(Path.Combine(Folder, "sidecar.jpg"))!;
        C2paManifestStore alone = Raster.ReadContentCredentials(Path.Combine(Folder, "sidecar.c2pa"))!;
        C2paManifestStore remote = Raster.ReadContentCredentials(File.ReadAllBytes(Path.Combine(Folder, "remote.jpg")))!;
        C2paManifestStore nearRemote = Raster.ReadContentCredentials(Path.Combine(Folder, "remote.jpg"))!;

        Assert.Equal(C2paStoreLocation.Sidecar, beside.Location);
        Assert.Equal(C2paStoreLocation.Sidecar, alone.Location);
        Assert.Equal(beside.ActiveManifest!.Label, alone.ActiveManifest!.Label);
        Assert.Equal(C2paStoreLocation.Remote, remote.Location);
        Assert.Equal("https://example.com/m.c2pa", remote.RemoteUri);
        Assert.Equal("manifest.inaccessible", Assert.Single(remote.Status).Code);
        Assert.Empty(remote.Manifests);
        Assert.Equal(C2paStoreLocation.Remote, nearRemote.Location);
    }

    [Fact]
    public void FindsASidecarByEitherName()
    {
        string folder = Directory.CreateTempSubdirectory("egami-c2pa").FullName;
        try
        {
            string path = Path.Combine(folder, "a.jpg");
            File.Copy(Path.Combine(Folder, "remote.jpg"), path);
            Assert.Equal(C2paStoreLocation.Remote, Raster.ReadContentCredentials(path)!.Location);

            File.WriteAllBytes(Path.Combine(folder, "a.c2pa"), Data);
            C2paManifestStore store = Raster.ReadContentCredentials(path)!;
            Assert.Equal((C2paStoreLocation.Sidecar, "https://example.com/m.c2pa"), (store.Location, store.RemoteUri));

            File.WriteAllBytes(path + ".c2pa", [1, 2, 3]);
            Assert.Equal(Malformed, Assert.Single(Raster.ReadContentCredentials(path)!.Status).Code);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // --- JPEG

    private static byte[] Segment(byte marker, byte[] content) =>
        [0xFF, marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2), .. content];

    private static byte[] App11(uint sequence, byte[] part, ushort instance = 1, byte[]? store = null)
    {
        store ??= Data;
        return Segment(0xEB, [(byte)'J', (byte)'P', (byte)(instance >> 8), (byte)instance, .. Be32(sequence), .. store[..8], .. part]);
    }

    private static byte[] Jpeg(params byte[][] segments) => [0xFF, 0xD8, .. segments.SelectMany(s => s), 0xFF, 0xD9];

    [Fact]
    public void FindsTheStoreInAJpeg()
    {
        byte[] body = Data[8..];
        byte[] one = App11(1, body[..100]);
        byte[] two = App11(2, body[100..]);
        byte[] other = App11(1, "\0\0\0\x20jumdsomething else entirely"u8.ToArray(), instance: 2);
        byte[] app0 = Segment(0xE0, "JFIF\0"u8.ToArray());

        Found(Jpeg(App11(1, body)));
        Found(Jpeg(app0, one, two, other, [0xFF], [0xFF, 0x01], app0));
        Nothing(Jpeg(app0));
        Nothing(Jpeg(other));
        Nothing(Jpeg(App11(1, body), App11(1, body, instance: 3)));
        Nothing(Jpeg(Segment(0xDA, [0]), App11(1, body)));
        Broken(Jpeg(one, app0, two));
        Broken(Jpeg(one, App11(3, body[100..])));
        Broken(Jpeg(one));
        Nothing([0xFF, 0xD8, 0x00, 0x00]);
        Nothing([0xFF, 0xD8, 0xFF, 0xE0, 0, 1]);
    }

    [Fact]
    public void ChecksTheSizeOfAStoreBeforeReadingIt()
    {
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 100 } };

        Assert.Throws<LimitExceededException>(() => Raster.ReadContentCredentials(Jpeg(App11(1, Data[8..])), small));
    }

    // --- PNG

    private static byte[] Chunk(string type, byte[] data) => [.. Be32((uint)data.Length), .. Encoding.ASCII.GetBytes(type), .. data, 0, 0, 0, 0];

    private static byte[] Png(params byte[][] chunks) => [137, 80, 78, 71, 13, 10, 26, 10, .. chunks.SelectMany(c => c)];

    [Fact]
    public void FindsTheStoreInAPng()
    {
        byte[] cabx = Chunk("caBX", Data);
        byte[] idat = Chunk("IDAT", [0]);

        Found(Png(cabx, idat, Chunk("IEND", [])));
        Nothing(Png(idat, cabx));
        Nothing(Png(cabx, cabx, idat));
        Nothing(Png(idat));
        Broken(Png(cabx)[..40]);
    }

    // --- GIF

    private static byte[] SubBlocks(byte[] data) =>
        [.. data.Chunk(255).SelectMany(c => (byte[])[(byte)c.Length, .. c]), 0];

    private static byte[] Gif(params byte[][] blocks) =>
        [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255, .. blocks.SelectMany(b => b), 0x3B];

    private static byte[] Extension(byte major, byte[] data) => [0x21, 0xFF, 11, .. "C2PA_GIF"u8, major, 0, 0, .. SubBlocks(data)];

    [Fact]
    public void FindsTheStoreInAGif()
    {
        byte[] store = Extension(1, Data);
        byte[] image = [0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0x80, 0, 0, 0, 255, 255, 255, 2, 2, 0x44, 1, 0];
        byte[] comment = [0x21, 0xFE, .. SubBlocks("hi"u8.ToArray())];

        Found(Gif(comment, store, image));
        Nothing(Gif(image, store));
        Nothing(Gif(store, store, image));
        Nothing(Gif(store, image, store));
        Nothing(Gif(comment, image));
        Nothing(Gif([0x99]));
        Broken(Gif(Extension(2, Data), image));
        Broken(Gif(store)[..60]);
    }

    // --- WebP

    private static byte[] RiffChunk(string type, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(type), .. Le32((uint)data.Length), .. data, .. new byte[data.Length & 1]];

    private static byte[] Webp(params byte[][] chunks)
    {
        byte[] body = [.. "WEBP"u8, .. chunks.SelectMany(c => c)];
        return [.. "RIFF"u8, .. Le32((uint)body.Length), .. body];
    }

    [Fact]
    public void FindsTheStoreInAWebp()
    {
        byte[] store = RiffChunk("C2PA", Data);
        byte[] other = RiffChunk("VP8 ", [1, 2, 3]);

        Found(Webp(other, store));

        // Not last, as A.3.9 asks: still read, so that verifying the changed file says what happened.
        Found(Webp(store, other));
        Nothing(Webp(store, store));
        Nothing(Webp(other));
        Broken(Webp(other, store)[..^20]);
    }

    // --- TIFF

    private static byte[] Number(ulong value, int size, bool little)
    {
        byte[] bytes = new byte[size];
        for (int i = 0; i < size; i++)
        {
            bytes[little ? i : size - 1 - i] = (byte)(value >> (8 * i));
        }

        return bytes;
    }

    // A TIFF whose IFDs hold one entry each: the store's tag where asked, a width elsewhere. The store follows the header.
    private static byte[] Tiff(bool little, bool big, params bool[] ifds)
    {
        int word = big ? 8 : 4;
        int header = big ? 16 : 8;
        int ifdSize = (big ? 8 : 2) + (4 + (2 * word)) + word;
        int first = header + Data.Length;
        List<byte> file = [.. little ? "II"u8 : "MM"u8, .. Number(big ? 43u : 42u, 2, little)];
        if (big)
        {
            file.AddRange([.. Number(8, 2, little), 0, 0]);
        }

        file.AddRange(Number((ulong)first, word, little));
        file.AddRange(Data);
        for (int i = 0; i < ifds.Length; i++)
        {
            file.AddRange(Number(1, big ? 8 : 2, little));
            file.AddRange(Number(ifds[i] ? 0xCD41u : 256u, 2, little));
            file.AddRange(Number(7, 2, little));
            file.AddRange(Number(ifds[i] ? (ulong)Data.Length : 1, word, little));
            file.AddRange(Number((ulong)header, word, little));
            file.AddRange(Number(i == ifds.Length - 1 ? 0 : (ulong)(first + ((i + 1) * ifdSize)), word, little));
        }

        return [.. file];
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FindsTheStoreInATiff(bool little, bool big)
    {
        Found(Tiff(little, big, true));
        Found(Tiff(little, big, false, true));
        Found(Tiff(little, big, true, false));
        Found(Tiff(little, big, false, false, true));
        Nothing(Tiff(little, big, true, true));
        Nothing(Tiff(little, big, false, true, false));
        Nothing(Tiff(little, big, false));
        Nothing(Tiff(little, big, true)[..20]);
    }

    [Fact]
    public void StopsInTiffFilesThatLoop()
    {
        byte[] file = Tiff(true, false, true);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(file.Length - 4), (uint)(8 + Data.Length));

        Found(file);
    }

    // --- BMFF

    private static readonly byte[] BmffUuid = Convert.FromHexString("d8fec3d61b0e483c92975828877ec481");

    private static byte[] Provenance(string purpose, byte[] store, int padding = 0) =>
        Box("uuid", BmffUuid, [0, 0, 0, 0], Encoding.ASCII.GetBytes(purpose + "\0"), purpose == "update" ? [] : new byte[8], store, new byte[padding]);

    private static byte[] Heif(params byte[][] boxes) => [.. Box("ftyp", "heic"u8.ToArray(), new byte[4]), .. boxes.SelectMany(b => b)];

    [Fact]
    public void FindsTheStoreInABmffFile()
    {
        byte[] manifest = Provenance("manifest", Data, padding: 7);
        byte[] merkle = Provenance("merkle", [1, 2, 3]);
        byte[] other = Box("uuid", new byte[16], new byte[40]);
        byte[] large = [0, 0, 0, 1, .. "mdat"u8, 0, 0, 0, 0, 0, 0, 0, 20, 1, 2, 3, 4];

        Found(Heif(other, large, manifest, merkle));
        Nothing(Heif(manifest, manifest));
        Nothing(Heif(other));
        Nothing(Heif(merkle));
        Nothing(Heif(Provenance("update", Data)));
        Broken(Heif(manifest)[..^100]);
    }

    [Fact]
    public void AddsTheManifestsOfAnUpdateStore()
    {
        byte[] update = Store(Super("c2um", "later", Assertions(), Claim(ClaimV2()), Signature()));
        byte[] file = Heif(Provenance("original", Data), Provenance("update", update));

        C2paManifestStore store = Raster.ReadContentCredentials(file)!;

        Assert.Equal(["urn:c2pa:test", "later"], store.Manifests.Select(m => m.Label));
        Assert.Equal(update, store.Data.ToArray());
        Nothing(Heif(Provenance("original", Data), Provenance("update", update), Provenance("update", update)));
        Broken(Heif(Provenance("original", Data), Provenance("update", [1, 2, 3, 4, 5, 6, 7, 8, 9])));
    }

    // --- JPEG XL

    private static byte[] Jxl(params byte[][] boxes) =>
        [0, 0, 0, 12, .. "JXL "u8, 13, 10, 0x87, 10, .. Box("ftyp", "jxl "u8.ToArray(), new byte[4]), .. boxes.SelectMany(b => b)];

    [Fact]
    public void FindsTheStoreInAJpegXl()
    {
        byte[] codestream = Box("jxlc", [0xFF, 0x0A, 0]);

        Found(Jxl(Data, codestream));
        Nothing(Jxl(codestream, Box("brob", "jumb"u8.ToArray(), [1, 2, 3])));
        Nothing(Jxl(Data, Data));
        Nothing(Jxl(Super("zzzz", "other"), codestream));
        Nothing([0xFF, 0x0A, 0, 0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("BM123456789012345678901234567890")]
    [InlineData("II*\0")]
    [InlineData("GIF89a")]
    [InlineData("RIFF\0\0\0\0WEBP")]
    public void FindsNothingElsewhere(string start) => Nothing(Encoding.ASCII.GetBytes(start));

    private sealed class OneWayStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public void ReadsALargeStoreWithoutCopyingItOverAndOver()
    {
        byte[] thumbnail = Super(
            "bfdb",
            "c2pa.thumbnail.claim",
            Box("bfdb", [0, .. "image/jpeg"u8.ToArray(), 0]),
            Box("bidb", new byte[4 << 20]));
        byte[] store = Store(Manifest("urn:c2pa:test", thumbnail));
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            C2paManifestStore.Parse(store);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The parsed store keeps one copy of the data; nothing is allocated per byte beyond that.
        long budget = store.Length + (64 * 1024);
        Assert.True(allocated < budget, $"{allocated:N0} bytes allocated; the budget is {budget:N0}");
    }

    // An APP11 segment too short for the 64-bit box length it announces.
    [Fact]
    public void SkipsAShortApp11SegmentWithAnExtendedBoxLength()
    {
        // "JP", box instance 1, sequence 1, LBox 1, TBox "jumb", then what there is of the XLBox and the data.
        byte[] payload = [(byte)'J', (byte)'P', 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, (byte)'j', (byte)'u', (byte)'m', (byte)'b', .. new byte[16]];
        for (int length = 18; length <= 32; length++)
        {
            byte[] file = [0xFF, 0xD8, 0xFF, 0xEB, 0, (byte)length, .. payload.AsSpan(0, length - 2), 0xFF, 0xD9];
            Assert.Null(Raster.ReadContentCredentials(file));
            for (int cut = 2; cut < file.Length; cut++)
            {
                Assert.Null(Raster.ReadContentCredentials(file.AsMemory(0, cut)));
            }
        }
    }

    // Every format's locator reads fixed offsets: a file cut anywhere must give a store, none, or an EgamiException.
    [Theory]
    [InlineData("signed.jpg")]
    [InlineData("signed.png")]
    [InlineData("signed.gif")]
    [InlineData("signed.webp")]
    [InlineData("signed.tif")]
    [InlineData("signed.avif")]
    [InlineData("signed.jxl")]
    [InlineData("sidecar.c2pa")]
    public void ReadsCutFilesWithoutFailingOtherwise(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, name));
        for (int cut = 0; cut < data.Length; cut += cut < 2048 ? 1 : 251)
        {
            try
            {
                Raster.ReadContentCredentials(data.AsMemory(0, cut));
            }
            catch (EgamiException)
            {
            }
        }
    }

    // A store whose superbox has a 64-bit length (LBox 1), so its header takes 16 bytes.
    private static byte[] WithExtendedLength()
    {
        byte[] length = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(length, (ulong)Data.Length + 8);
        return [.. Be32(1), .. Data.AsSpan(4, 4), .. length, .. Data.AsSpan(8)];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void ReadsAStoreWithAnExtendedBoxLength(int segments)
    {
        byte[] store = WithExtendedLength();
        List<byte> file = [0xFF, 0xD8];
        int room = (store.Length - 16 + segments - 1) / segments;
        for (int i = 0; i < segments; i++)
        {
            // Each segment repeats the box header before its part of the box.
            byte[] data = store[(16 + (i * room))..Math.Min(store.Length, 16 + ((i + 1) * room))];
            byte[] payload = [(byte)'J', (byte)'P', 0, 1, .. Be32((uint)i + 1), .. store.AsSpan(0, 16), .. data];
            file.AddRange([0xFF, 0xEB, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload]);
        }

        file.AddRange([0xFF, 0xD9]);
        foreach (byte[] input in (byte[][])[[.. file], store])
        {
            C2paManifestStore? read = Raster.ReadContentCredentials(input);
            Assert.NotNull(read);
            Assert.Equal("urn:c2pa:test", Assert.Single(read.Manifests).Label);
        }
    }
}
