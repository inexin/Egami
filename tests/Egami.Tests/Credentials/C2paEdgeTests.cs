using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using B = Egami.Tests.Credentials.C2paBuilder;

namespace Egami.Tests.Credentials;

/// <summary>Files at the edges of what signing and checking take: large counts, long numbers and unusual layouts.</summary>
public sealed class C2paEdgeTests
{
    private static readonly string[] Store = ["C2PA"];
    private static readonly byte[] UserType = Convert.FromHexString("d8fec3d61b0e483c92975828877ec481");
    private static readonly byte[] FileType = B.Box("ftyp", "isom"u8.ToArray(), new byte[4]);

    private static readonly Dictionary<string, object> ManifestBox = Map(
        ("xpath", "/uuid"), ("data", new object[] { Map(("offset", 8), ("value", UserType)) }));

    // ---- reading ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(50_000)]
    [InlineData(120_000)]
    public void AJpegWithManyRestartMarkersIsReadOnce(int restarts)
    {
        List<byte> file = [0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0];
        for (int i = 0; i < restarts; i++)
        {
            file.AddRange([0xFF, (byte)(0xD0 + (i & 7)), 0]);
        }

        file.AddRange([0xFF, 0xD9]);
        using CountingStream stream = new([.. file]);
        List<AssetBox> boxes = AssetBoxes.Read(new AssetReader(stream, SafetyLimits.Default), null)!;

        Assert.Equal(restarts + 3, boxes.Count);
        Assert.True(stream.Total < 8L * file.Count, $"{stream.Total:N0} bytes read of a file of {file.Count:N0}");
    }

    [Fact]
    public void TheInitializationPartOfAFragmentedFileIsHashedOnce()
    {
        byte[] movie = B.Box("moov", new byte[1_000_000]);
        byte[] proof = Proof(1, 1, 0, []);
        object tree = Map(("uniqueId", 1), ("localId", 1), ("count", 1), ("initHash", new byte[] { 0 }), ("hashes", new object[] { new byte[32] }));
        byte[] file = BmffHashTests.File(
            _ => Merkle(Enumerable.Repeat(tree, 50).ToArray()),
            movie, proof, B.Box("moof", [1]), B.Box("mdat", [1]));

        using CountingStream stream = new(file);
        C2paVerification result = Raster.VerifyContentCredentials(stream, Options())!;

        Assert.Contains("assertion.bmffHash.mismatch", Codes(result));
        Assert.True(stream.Total < 4L * file.Length, $"{stream.Total:N0} bytes read of a file of {file.Length:N0}");
    }

    [Fact]
    public void ACompressedManifestOpensUnderTheLargestLimit()
    {
        byte[] inner = Manifest("m", [Assertion("c2pa.test", ("pad", new byte[100_000]))]);
        byte[] packed = new byte[inner.Length + 64];
        Assert.True(BrotliEncoder.TryCompress(inner, packed, out int length));
        byte[] store = B.Store(B.Super("c2cm", "m", B.Box("brob", packed[..length])));
        EgamiContext open = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = long.MaxValue } };

        C2paManifest manifest = Assert.Single(C2paManifestStore.Parse(store, open).Manifests);

        Assert.True(manifest.IsCompressed);
        Assert.NotEmpty(manifest.Assertions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AManifestWithLongBoxLengthsIsRelabeled(bool toEnd)
    {
        byte[] content = B.Box("free", [1, 2, 3]);
        byte[] plain = B.Super("c2ma", "one", content);
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(8));
        byte[] payload = plain[16..(8 + length)];

        // The description box with its length in 8 bytes, or the manifest's as running to the end.
        byte[] description = toEnd ? plain[8..(8 + length)] : [0, 0, 0, 1, .. "jumd"u8, .. Be64(16 + payload.Length), .. payload];
        byte[] box = [.. Be32(toEnd ? 0 : 8 + description.Length + content.Length), .. "jumb"u8, .. description, .. content];

        Assert.Equal(B.Super("c2ma", "two", content), ManifestSigner.Relabeled(box, "two"));
    }

    // ---- certificates ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ANameWithSeparatorsInAValueIsNotTwoValues()
    {
        byte[] one = Name(UniversalTagNumber.UTF8String, ("2.5.4.10", "b+2.5.4.3=a"));
        byte[] two = Name(UniversalTagNumber.UTF8String, ("2.5.4.10", "b"), ("2.5.4.3", "a"));
        Assert.False(Certificate.SameName(one, two));

        AsnWriter lines = new(AsnEncodingRules.DER);
        using (lines.PushSequence())
        {
            Relative(lines, UniversalTagNumber.UTF8String, ("2.5.4.10", "a"));
            Relative(lines, UniversalTagNumber.UTF8String, ("2.5.4.3", "b"));
        }

        byte[] joined = Name(UniversalTagNumber.UTF8String, ("2.5.4.10", "a\n2.5.4.3=b"));
        Assert.False(Certificate.SameName(joined, lines.Encode()));
    }

    [Fact]
    public void ATeletexNameIsRead()
    {
        byte[] teletex = Name(UniversalTagNumber.T61String, ("2.5.4.10", "Test"));
        Assert.True(Certificate.SameName(teletex, Name(UniversalTagNumber.UTF8String, ("2.5.4.10", "Test"))));
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void ASerialNumberHasABoundedLength(int bytes, bool read)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        X500DistinguishedName name = new("CN=Serial");
        CertificateRequest request = new(name, key, HashAlgorithmName.SHA256);
        using X509Certificate2 certificate = request.CreateSelfSigned(TestPki.Now.AddDays(-1), TestPki.Now.AddDays(1));

        Assert.Equal(read, Certificate.TryRead(WithSerialNumber(certificate.RawData, bytes)) is not null);
    }

    // The certificate with a serial number of this many bytes, written by hand: CertificateRequest loads what it builds into
    // the platform's certificate type, and Apple's refuses a serial number this long. The signature is not checked on reading.
    private static byte[] WithSerialNumber(byte[] certificate, int bytes)
    {
        AsnReader whole = new AsnReader(certificate, AsnEncodingRules.DER).ReadSequence();
        AsnReader signed = whole.ReadSequence();
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(signed.ReadEncodedValue().Span); // the version
                signed.ReadEncodedValue(); // the serial number being replaced
                writer.WriteInteger(Enumerable.Repeat((byte)0x11, bytes).ToArray());
                while (signed.HasData)
                {
                    writer.WriteEncodedValue(signed.ReadEncodedValue().Span);
                }
            }

            while (whole.HasData)
            {
                writer.WriteEncodedValue(whole.ReadEncodedValue().Span);
            }
        }

        return writer.Encode();
    }

    // ---- signing over what is there --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SigningAPngLeavesOneStoreChunk(bool before, bool after)
    {
        byte[] source = Image(jpeg: false);
        int data = source.AsSpan().IndexOf("IDAT"u8) - 4;
        int end = source.Length - 12;
        byte[] stray = Chunk("caBX", [1, 2, 3]);
        byte[] early = before ? [.. stray, .. stray] : [];
        byte[] late = after || !before ? stray : [];
        byte[] file = Sign([.. source[..data], .. early, .. source[data..end], .. late, .. source[end..]]).File;

        Assert.Empty(Failures(Verify(file)));
        Assert.Equal(file.AsSpan().IndexOf("caBX"u8), file.AsSpan().LastIndexOf("caBX"u8));
    }

    // Canon's CR3 names top-level boxes by offset in the CTBO box of a uuid box in moov: they move with the boxes.
    [Fact]
    public void SigningACr3MovesTheOffsetsOfItsCanonBox()
    {
        byte[] ftyp = B.Box("ftyp", "crx "u8.ToArray(), new byte[4]);
        byte[] named = B.Box("uuid", Convert.FromHexString("be7acfcb97a942e89c71999491e3afac"), "<x/>"u8.ToArray());
        byte[] Movie(long offset)
        {
            byte[] table = new byte[4 + (2 * 20)];
            BinaryPrimitives.WriteUInt32BigEndian(table, 2);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), 1);
            BinaryPrimitives.WriteInt64BigEndian(table.AsSpan(8), offset);
            BinaryPrimitives.WriteInt64BigEndian(table.AsSpan(16), named.Length);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(24), 2);
            return B.Box("moov", B.Box("uuid", Convert.FromHexString("85c0b687820f11e08111f4ce462b6a48"), B.Box("CTBO", table)));
        }

        byte[] movie = Movie(ftyp.Length + Movie(0).Length);
        byte[] file = Sign([.. ftyp, .. movie, .. named]).File;

        int at = file.AsSpan().IndexOf("CTBO"u8) + 4;
        int moved = checked((int)BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(at + 8)));
        Assert.Equal(file.AsSpan().IndexOf(named), moved);
        Assert.Equal(0, BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(at + 28)));
        Assert.Empty(Failures(Verify(file)));
    }

    [Fact]
    public void SigningAWebpLeavesOneStoreChunk()
    {
        byte[] source = Read("webp/lossless-colors-16.webp");
        byte[] stray = [.. "C2PA"u8, 4, 0, 0, 0, 1, 2, 3, 4];
        byte[] file = Sign(Riff([.. source[8..], .. stray, .. stray])).File;

        Assert.Empty(Failures(Verify(file)));
        Assert.Equal(file.AsSpan().IndexOf("C2PA"u8), file.AsSpan().LastIndexOf("C2PA"u8));
    }

    [Fact]
    public void SigningAWebpThatLacksItsLastPadByteAddsIt()
    {
        byte[] source = Read("webp/lossless-colors-16.webp");
        byte[] file = Sign(Riff([.. source[8..], .. "XMP "u8, 3, 0, 0, 0, 1, 2, 3])).File;

        Assert.Empty(Failures(Verify(file)));
        Assert.Equal(file.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4)));
    }

    [Fact]
    public void SigningAJpegXlLeavesOneStoreBox()
    {
        byte[] signed = Sign(Read("jxl/duck-12bit-lossless.jxl")).File;
        int at = signed.AsSpan().IndexOf("jumb"u8) - 4;
        int size = BinaryPrimitives.ReadInt32BigEndian(signed.AsSpan(at));
        byte[] file = Sign([.. signed, .. signed.AsSpan(at, size)]).File;

        Assert.Empty(Failures(Verify(file)));
        Assert.Equal(file.AsSpan().IndexOf("jumdc2pa"u8), file.AsSpan().LastIndexOf("jumdc2pa"u8));
    }

    // ---- work that grows with the counts in a file -----------------------------------------------------------------------------

    [Fact]
    [Trait("Category", "Timing")]
    public void SigningAFileOfManyBoxesAndOffsetsStaysQuick()
    {
        const int offsets = 200_000;
        byte[] table = new byte[8 + (4 * offsets)];
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(4), offsets);
        for (int i = 0; i < offsets; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8 + (4 * i)), (uint)FileType.Length);
        }

        byte[] movie = B.Box("moov", B.Box("trak", B.Box("mdia", B.Box("minf", B.Box("stbl", B.Box("stco", table))))));
        byte[] free = B.Box("free");
        byte[] source = [.. FileType, .. Enumerable.Range(0, 20_000).SelectMany(_ => free), .. movie];

        Quickly(() => Assert.True(Sign(source).File.Length > source.Length));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyMerkleTreesAreCheckedQuickly()
    {
        const int count = 25_000;
        byte[] media = B.Box("mdat", [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        byte[] leaf = SHA256.HashData(media.AsSpan(16));
        object[] trees = [.. Enumerable.Range(0, count).Select(i => (object)Map(
            ("uniqueId", 1), ("localId", i), ("count", 1), ("hashes", new object[] { leaf })))];
        byte[] file = BmffHashTests.File(
            after => Merkle(trees, Hashed(after, media, count)), [.. Enumerable.Repeat(media, count)]);

        Quickly(() => Assert.Contains("assertion.bmffHash.match", Codes(Verify(file))));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyMerkleProofsAreCheckedQuickly()
    {
        const int blocks = 100_000;
        const int proofs = 60_000;
        byte[] media = B.Box("mdat", new byte[8 + blocks]);
        object tree = Map(("uniqueId", 1), ("localId", 1), ("count", blocks), ("fixedBlockSize", 1), ("hashes", new object[] { new byte[32] }));
        byte[] proof = Proof(1, 1, 10_000_000, []);
        byte[] file = BmffHashTests.File(after => Merkle([tree], Hashed(after, media, 1)), [media, .. Enumerable.Repeat(proof, proofs)]);

        Quickly(() => Assert.Contains("assertion.bmffHash.mismatch", Codes(Verify(file))));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyFragmentsAreCheckedQuickly()
    {
        const int count = 40_000;
        object tree = Map(("uniqueId", 1), ("localId", 1), ("count", count), ("initHash", new byte[32]), ("hashes", new object[] { new byte[32] }));
        byte[] fragment = B.Box("moof");
        byte[][] rest = [.. Enumerable.Range(0, count).SelectMany(i => new[] { Proof(1, 1, i, []), fragment })];
        byte[] file = BmffHashTests.File(_ => Merkle([tree]), rest);

        Quickly(() => Assert.Contains("assertion.bmffHash.mismatch", Codes(Verify(file))));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ADataHashOfManyExclusionsIsCheckedQuickly()
    {
        const int count = 50_000;
        using MemoryStream stream = new(new byte[count * 2]);
        List<ByteHashes.Range> padding = [.. Enumerable.Range(0, count).Select(i => new ByteHashes.Range(i * 2, 1))];
        JsonElement value = JsonSerializer.SerializeToElement(new
        {
            exclusions = Enumerable.Range(0, count).Select(i => new { start = (i * 2) + 1, length = 1 }),
            hash = new byte[32],
        });
        BindingScope scope = new("self", "sha256", []);

        Quickly(() => ByteHashes.Data(value, new AssetReader(stream, SafetyLimits.Default), [(0, count * 2)], padding, false, false, scope));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ABoxHashOfManyStoreEntriesIsCheckedQuickly()
    {
        const int count = 60_000;
        using MemoryStream stream = new(new byte[count]);
        List<AssetBox> boxes = [.. Enumerable.Range(0, count).Select(i => new AssetBox("free", i, 1))];
        JsonElement value = JsonSerializer.SerializeToElement(new
        {
            boxes = Enumerable.Repeat(Store, count)
                .Append([.. Enumerable.Repeat("free", count)])
                .Select(names => new { names, hash = new byte[32] }),
        });
        BindingScope scope = new("self", "sha256", []);

        Quickly(() => ByteHashes.Boxes(value, new AssetReader(stream, SafetyLimits.Default), boxes, false, scope));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------

    private static void Quickly(Action action)
    {
        long from = Stopwatch.GetTimestamp();
        action();
        TimeSpan taken = Stopwatch.GetElapsedTime(from);
        Assert.True(taken < TimeSpan.FromSeconds(5), $"took {taken}");
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));

    private static byte[] Riff(byte[] body)
    {
        byte[] head = [.. "RIFF"u8, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), body.Length);
        return [.. head, .. body];
    }

    private static byte[] Be32(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Be64(long value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Proof(int unique, int local, int location, object[] hashes) =>
        B.Box("uuid", UserType, new byte[4], Encoding.ASCII.GetBytes("merkle\0"),
            B.Cbor(Map(("uniqueId", unique), ("localId", local), ("location", location), ("hashes", hashes))));

    // The hash of the file type box and of the first 16 bytes of each mdat box, with the offset of each (16.3.2.2).
    private static byte[] Hashed(long after, byte[] mdat, int count)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Be64(0));
        hash.AppendData(FileType);
        for (int i = 0; i < count; i++)
        {
            hash.AppendData(Be64(after + (i * (long)mdat.Length)));
            hash.AppendData(mdat.AsSpan(0, 16));
        }

        return hash.GetHashAndReset();
    }

    private static (string Label, byte[] Box) Merkle(object[] trees, byte[]? hash = null) => hash is not null
        ? Assertion("c2pa.hash.bmff.v3",
            ("exclusions", new object[]
            {
                ManifestBox,
                Map(("xpath", "/mdat"), ("subset", new object[] { Map(("offset", 16), ("length", 0)) })),
            }),
            ("hash", hash),
            ("merkle", trees))
        : Assertion("c2pa.hash.bmff.v3", ("exclusions", new object[] { ManifestBox }), ("merkle", trees));

    private static byte[] Name(UniversalTagNumber type, params (string Oid, string Value)[] attributes)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            Relative(writer, type, attributes);
        }

        return writer.Encode();
    }

    private static void Relative(AsnWriter writer, UniversalTagNumber type, params (string Oid, string Value)[] attributes)
    {
        using (writer.PushSetOf())
        {
            foreach ((string oid, string value) in attributes)
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(oid);
                    if (type == UniversalTagNumber.T61String)
                    {
                        byte[] text = Encoding.Latin1.GetBytes(value);
                        writer.WriteEncodedValue([(byte)type, (byte)text.Length, .. text]);
                    }
                    else
                    {
                        writer.WriteCharacterString(type, value);
                    }
                }
            }
        }
    }

    private sealed class CountingStream(byte[] data) : MemoryStream(data, false)
    {
        internal long Total { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Count(base.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Count(base.Read(buffer));

        private int Count(int read)
        {
            Total += read;
            return read;
        }
    }
}
