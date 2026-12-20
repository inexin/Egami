using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using Egami.ContentCredentials;
using Egami.Metadata;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Metadata edits of signed files, and the trust list in JSON.</summary>
public class C2paEditTests
{
    private const string Stale = "Metadata.ContentCredentialsInvalid";

    private static readonly MetadataEditOptions Remove = new() { ContentCredentials = ContentCredentialsEdit.Remove };

    private static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "c2pa", name));

    private static (byte[] File, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, MetadataEditOptions? options = null)
    {
        using MemoryStream output = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source, false), output, edit, options);
        return (output.ToArray(), result);
    }

    private static void SamePixels(byte[] before, byte[] after)
    {
        using Raster<Rgba8> was = Raster.Load<Rgba8>(before);
        using Raster<Rgba8> now = Raster.Load<Rgba8>(after);
        Assert.Equal((was.Width, was.Height), (now.Width, now.Height));
        for (int y = 0; y < was.Height; y++)
        {
            Assert.True(was.Frames[0].Plane.Row(y).SequenceEqual(now.Frames[0].Plane.Row(y)));
        }
    }

    [Theory]
    [InlineData("signed.jpg")]
    [InlineData("signed.png")]
    [InlineData("signed.gif")]
    [InlineData("signed.webp")]
    [InlineData("signed.tif")]
    [InlineData("signed.avif")]
    [InlineData("signed.jxl")]
    [InlineData("update.jpg")]
    public void RemoveTakesTheStoreOut(string name)
    {
        byte[] source = Sample(name);
        foreach (Action<RasterMetadata> edit in new Action<RasterMetadata>[] { _ => { }, m => m.XmpData = new XmpData { Rights = "Ada" } })
        {
            (byte[] file, MetadataEditResult result) = Edit(source, edit, Remove);
            Assert.True(result.RemovedContentCredentials);
            Assert.DoesNotContain(result.Warnings, w => w.Id == Stale);
            Assert.Null(Raster.ReadContentCredentials(file));
            Assert.True(file.AsSpan().IndexOf("c2pa.claim"u8) < 0);
            SamePixels(source, file);

            // A second time there is nothing to take out.
            (byte[] again, MetadataEditResult second) = Edit(file, _ => { }, Remove);
            Assert.False(second.RemovedContentCredentials);
            Assert.Equal(file, again);
        }
    }

    [Fact]
    public void RemoveReplacesAFileThatOnlyLosesItsStore()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-c2pa-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, Sample("signed.png"));
        try
        {
            MetadataEditResult result = Raster.EditMetadata(path, _ => { }, Remove);
            Assert.True(result.RemovedContentCredentials);
            Assert.Equal(MetadataBlocks.None, result.ChangedBlocks);
            Assert.Null(Raster.ReadContentCredentials(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("signed.jpg")]
    [InlineData("signed.png")]
    [InlineData("signed.webp")]
    [InlineData("signed.tif")]
    [InlineData("signed.avif")]
    public void KeepSaysWhatTheCredentialsWereBefore(string name)
    {
        byte[] source = Sample(name);
        (byte[] file, MetadataEditResult result) = Edit(source, m => m.XmpData = new XmpData { Rights = "Ada" });
        Assert.False(result.RemovedContentCredentials);
        Assert.Contains("Before the edit they were valid", Assert.Single(result.Warnings, w => w.Id == Stale).Message, StringComparison.Ordinal);

        // The edited file no longer matches, so a second edit finds it so.
        (_, MetadataEditResult second) = Edit(file, m => m.XmpData = new XmpData { Rights = "Grace" });
        Assert.Contains("did not verify either", Assert.Single(second.Warnings, w => w.Id == Stale).Message, StringComparison.Ordinal);

        // Nothing changes, nothing to warn of.
        (byte[] same, MetadataEditResult none) = Edit(source, _ => { });
        Assert.Empty(none.Warnings);
        Assert.Equal(source, same);
    }

    [Fact]
    public void KeepDoesNotCheckASourceItCannotReadAgain()
    {
        using MemoryStream output = new();
        MetadataEditResult result = Raster.EditMetadata(new Forward(Sample("signed.jpg")), output, m => m.XmpData = new XmpData { Rights = "Ada" });
        Assert.Contains("was not checked", Assert.Single(result.Warnings, w => w.Id == Stale).Message, StringComparison.Ordinal);
    }

    // Neither the check of what the credentials were nor taking them out may hold the file.
    [Theory]
    [InlineData(ContentCredentialsEdit.Keep)]
    [InlineData(ContentCredentialsEdit.Remove)]
    [Trait("Category", "Allocation")]
    public void EditingAllocatesNothingThatGrowsWithTheFile(ContentCredentialsEdit credentials)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        long Allocated(int padding)
        {
            byte[] sample = Sample("signed.png");

            // More image data, of the size asked for, before IEND.
            byte[] file = [.. sample.AsSpan(0, sample.Length - 12), .. WithCrc(Chunk("IDAT", new byte[padding])), .. sample.AsSpan(sample.Length - 12)];
            MetadataEditOptions options = new() { ContentCredentials = credentials };
            using MemoryStream source = new(file, false);
            using MemoryStream destination = new(file.Length + 65536);
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                source.Position = 0;
                destination.SetLength(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.EditMetadata(source, destination, m => m.XmpData = new XmpData { Rights = "Ada" }, options);
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return fewest;
        }

        long small = Allocated(100);
        long large = Allocated(16 * 1024 * 1024);
        TestContext.Current.TestOutputHelper?.WriteLine($"{credentials}: {small:N0} bytes; with 16 MiB more: {large:N0} bytes");
        Assert.True(large < small + 1_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }

    // The CRC a PNG chunk ends with, over its type and data.
    private static byte[] WithCrc(byte[] chunk)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in chunk.AsSpan(4, chunk.Length - 8))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), ~crc);
        return chunk;
    }

    // The store of a multi-page TIFF may be in its last IFD (A.3.8), which an edit of the first page does not rewrite.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemoveTakesTheStoreFromTheLastIfd(bool alsoEdit)
    {
        byte[] store = C2paBuilder.Store(Manifest(Label, [Created()]));
        byte[] source = TwoPages(store);
        Assert.NotNull(Raster.ReadContentCredentials(source));

        (byte[] file, MetadataEditResult result) = Edit(source, alsoEdit ? m => m.XmpData = new XmpData { Rights = "Ada" } : _ => { }, Remove);
        Assert.True(result.RemovedContentCredentials);
        Assert.Null(Raster.ReadContentCredentials(file));
        Assert.True(file.AsSpan().IndexOf(store.AsSpan(0, 32)) < 0);
        Assert.Equal(Raster.Probe(source).FrameCount, Raster.Probe(file).FrameCount);
        SamePixels(source, file);
    }

    private static byte[] TwoPages(byte[] store)
    {
        MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(8);
        const int First = 8, Entries = 8, Length = 2 + (Entries * 12) + 4;
        const int Second = First + Length, Pixel = Second + Length + 12, Store = Pixel + 2;
        Page(Second, 0);
        Page(0, store.Length);
        writer.Write((byte)0x55);
        writer.Write((byte)0);
        writer.Write(store);
        writer.Flush();
        return file.ToArray();

        void Page(int next, int storeLength)
        {
            writer.Write((short)(storeLength == 0 ? Entries : Entries + 1));
            Entry(256, 3, 1, 1);
            Entry(257, 3, 1, 1);
            Entry(258, 3, 1, 8);
            Entry(259, 3, 1, 1);
            Entry(262, 3, 1, 1);
            Entry(273, 4, 1, Pixel);
            Entry(278, 3, 1, 1);
            Entry(279, 4, 1, 1);
            if (storeLength != 0)
            {
                Entry(0xCD41, 7, storeLength, Store);
            }

            writer.Write(next);
        }

        void Entry(int tag, int type, int count, int value)
        {
            writer.Write((ushort)tag);
            writer.Write((ushort)type);
            writer.Write(count);
            writer.Write(value);
        }
    }

    private static string List(params string[] services) =>
        "{\"LoTE\":{\"TrustedEntitiesList\":[{\"TrustedEntityServices\":[" + string.Join(',', services) + "]}]}}";

    private static string State(string status, string from, bool certificate = true) =>
        $"{{\"ServiceStatus\":\"http://c2pa.org/conformance/trust-list/{status}\",\"StatusStartingTime\":\"{from}\""
        + (certificate ? $",\"ServiceDigitalIdentity\":{{\"X509Certificates\":[{{\"val\":\"{Convert.ToBase64String(Root.Data)}\"}}]}}}}" : "}");

    [Fact]
    public void ReadJsonTrustsAnAuthorityForThePeriodsTheListGives()
    {
        string current = "{\"ServiceInformation\":" + State("trusted", "2026-05-01T00:00:00Z") + "}";
        C2paTrustAnchor anchor = Assert.Single(C2paTrustAnchor.ReadJson(List(current)));
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), anchor.NotBefore);
        Assert.Null(anchor.NotAfter);

        // Withdrawn since: trusted between the two dates only.
        string withdrawn = "{\"ServiceInformation\":" + State("untrusted", "2026-11-20T09:09:13Z")
            + ",\"ServiceHistory\":[" + State("trusted", "2026-05-15T01:46:50Z", certificate: false) + "]}";
        anchor = Assert.Single(C2paTrustAnchor.ReadJson("\uFEFF" + List(withdrawn)));
        Assert.Equal(new DateTimeOffset(2026, 5, 15, 1, 46, 50, TimeSpan.Zero), anchor.NotBefore);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 9, 9, 13, TimeSpan.Zero), anchor.NotAfter);

        Assert.Empty(C2paTrustAnchor.ReadJson(List("{\"ServiceInformation\":" + State("untrusted", "2026-01-01T00:00:00Z") + "}")));
    }

    [Fact]
    public void AListSignsOffWhatItListsNowOnly()
    {
        ContentCredentialsOptions options = new() { Time = Pki.Now };
        string from = Pki.Now.AddDays(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        options.TrustAnchors.Add(Assert.Single(C2paTrustAnchor.ReadJson(List("{\"ServiceInformation\":" + State("trusted", from) + "}"))));
        Assert.Equal(C2paValidationState.Trusted, Verify(Png(), options).State);
        options.Time = Pki.Now.AddDays(-2);
        Assert.NotEqual(C2paValidationState.Trusted, Verify(Png(), options).State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"LoTE\":{}}")]
    [InlineData("{\"LoTE\":{\"TrustedEntitiesList\":1}}")]
    public void ReadJsonRefusesWhatIsNoList(string json) => Assert.Throws<FormatException>(() => C2paTrustAnchor.ReadJson(json));

    // A stream that only reads forward.
    private sealed class Forward(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Length => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
