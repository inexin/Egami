using System.Buffers.Binary;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Egami.ContentCredentials;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using B = Egami.Tests.Credentials.C2paBuilder;

namespace Egami.Tests.Credentials;

/// <summary>What reading, verifying and signing do with stores and files that ask for far more work than any real one.</summary>
public sealed class ContentLimitTests
{
    private static byte[] Actions(params (string Key, object Value)[] entries) => B.Store(B.Manifest(
        "urn:c2pa:test", B.Assertion("c2pa.actions.v2", Map(entries))));

    [Fact]
    public void TheEntriesOfAStoreAreLimited()
    {
        object[] actions = [.. Enumerable.Range(0, DecodeBudget.MaxEntries + 1).Select(_ => (object)Map())];
        Assert.Throws<CorruptDataException>(() => C2paManifestStore.Parse(Actions(("actions", actions))));
    }

    [Theory]
    [InlineData(200, 1, typeof(LimitExceededException))]
    [InlineData(1, 101, typeof(CorruptDataException))]
    public void WhatTemplatesRepeatInActionsIsLimited(int actions, int templates, Type refused)
    {
        object template = Map(("action", "*"), ("templateParameters", Map(("x", new string('x', 100_000 / templates)))));
        byte[] store = Actions(
            ("templates", Enumerable.Repeat(template, templates).ToArray()),
            ("actions", Enumerable.Range(0, actions).Select(_ => (object)Map(("action", "c2pa.edited"))).ToArray()));
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 4_000_000 } };
        Assert.Throws(refused, () => C2paManifestStore.Parse(store, small));
    }

    [Fact]
    public void KeysThatHoldKeysStayShort()
    {
        // Twenty maps, each the key of the next.
        byte[] data = [.. Enumerable.Repeat((byte)0xA1, 20), 0x61, (byte)'x', .. new byte[21]];
        Assert.True(Cbor.ToJson(data).GetRawText().Length < 1_000);
    }

    [Fact]
    public void WhatABrokenCompressedManifestGaveCountsTowardsTheLimit()
    {
        // A stream that gives all its bytes and then goes wrong.
        byte[] packed = new byte[4096];
        using BrotliEncoder encoder = new(quality: 5, window: 10);
        encoder.Compress(new byte[40_000], packed, out _, out int length, isFinalBlock: false);
        encoder.Flush(packed.AsSpan(length), out int flushed);
        byte[] Broken(string label) => B.Super("c2cm", label, B.Box("brob", [.. packed[..(length + flushed)], 0xFF, 0xFF, 0xFF, 0xFF]));
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 50_000 } };
        Assert.Throws<LimitExceededException>(() => C2paManifestStore.Parse(B.Store(Broken("a"), Broken("b"), Broken("c")), small));
    }

    [Fact]
    public void ALongHistoryIsFollowedOnASmallStack()
    {
        const int count = 3_000;
        List<byte[]> manifests = [];
        for (int i = 0; i < count; i++)
        {
            (string, byte[])[] assertions = i == 0 ? [Created()] :
            [
                Assertion("c2pa.ingredient.v3", ("relationship", "parentOf"),
                    ("activeManifest", Reference("self#jumbf=/c2pa/m" + (i - 1), manifests[^1]))),
            ];
            manifests.Add(Unsigned("m" + i, assertions));
        }

        byte[] file = PngWith(_ => [.. manifests]);
        Exception? failed = null;
        int checkedManifests = 0;
        Thread thread = new(
            () =>
            {
                try
                {
                    checkedManifests = Verify(file).ManifestStatus.Count;
                }
                catch (Exception e)
                {
                    failed = e;
                }
            },
            512 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failed);
        Assert.True(checkedManifests > 0);
    }

    [Fact]
    public void TheCodesOfIngredientsAreLimited()
    {
        byte[] parent = Unsigned("urn:c2pa:parent", [Created()], claim => claim["created_assertions"] =
            Enumerable.Range(0, 700).Select(i => (object)Reference("self#jumbf=c2pa.assertions/n" + i, new byte[8])).ToArray());
        byte[] signature = B.Signature();
        (string, byte[])[] ingredients =
        [
            .. Enumerable.Range(0, 750).Select(i => Assertion(
                "c2pa.ingredient.v3__" + i,
                ("relationship", "componentOf"),
                ("activeManifest", Reference("self#jumbf=/c2pa/urn:c2pa:parent", parent)),
                ("claimSignature", Reference("self#jumbf=/c2pa/urn:c2pa:parent/c2pa.signature", signature)))),
        ];
        Assert.Throws<CorruptDataException>(() => Verify(PngWith(_ => [parent, Unsigned(Label, ingredients)])));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ABoxNamedByManyReferencesIsHashedOnce()
    {
        (string Label, byte[] Box) large = Assertion("org.example.large", ("d", new byte[4_000_000]));
        byte[] manifest = Unsigned(Label, [Created(), large], claim =>
        {
            claim["alg"] = "sha512";
            claim["created_assertions"] = ((object[])claim["created_assertions"])
                .Concat(Enumerable.Repeat((object)Reference("self#jumbf=c2pa.assertions/org.example.large", large.Box), 4_000)).ToArray();
        });
        byte[] file = PngWith(_ => [manifest]);
        long start = Environment.TickCount64;
        Verify(file);
        Assert.InRange(Environment.TickCount64 - start, 0, 5_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyFailuresOfOneClaimAreReportedQuickly()
    {
        byte[] file = PngWith(_ => [Unsigned(Label, [Created()], claim => claim["created_assertions"] =
            Enumerable.Range(0, 90_000).Select(i => (object)Map(("url", "x" + i))).ToArray())]);
        long start = Environment.TickCount64;
        Assert.Contains("assertion.outsideManifest", Failures(Verify(file)));
        Assert.InRange(Environment.TickCount64 - start, 0, 5_000);
    }

    [Fact]
    public void TheIngredientsOfActionsAreLookedUpOnce()
    {
        (string, byte[])[] notes = [.. Enumerable.Range(0, 200).Select(i => Assertion("org.example.n" + i, ("a", 1)))];
        (string Label, byte[] Box) ingredient = Assertion("c2pa.ingredient.v3", ("relationship", "componentOf"));
        object reference = Reference("self#jumbf=c2pa.assertions/c2pa.ingredient.v3", ingredient.Box);
        (string Label, byte[] Box) actions = Assertion("c2pa.actions.v2__1", ("actions", new object[]
        {
            Map(("action", "c2pa.placed"), ("parameters", Map(("ingredients", Enumerable.Repeat(reference, 2_000).ToArray())))),
        }));
        byte[] file = PngWith(_ => [Unsigned(Label, [Created(), .. notes, ingredient, actions])]);
        Verify(file);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Verify(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
    }

    [Theory]
    [InlineData(0xFF, "DQT")]
    [InlineData(0, null)]
    public void FillBytesOfAJpegBelongToABox(int fill, string? next)
    {
        byte[] jpeg = C2paSigningTests.Image(true);
        if (fill != 0)
        {
            int at = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDB]);
            jpeg = [.. jpeg[..at], 0xFF, 0xFF, 0xFF, .. jpeg[at..]];
        }

        List<AssetBox> boxes = Boxes(jpeg);
        Assert.All(boxes.Zip(boxes.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));
        if (next is not null)
        {
            Assert.Equal(0xFF, jpeg[boxes.First(b => b.Name == next).Start]);
            Assert.Equal(0xFF, jpeg[boxes.First(b => b.Name == next).Start + 1]);
        }
    }

    [Fact]
    public void BytesBetweenRiffChunksOfTwoFilesBelongToABox()
    {
        static byte[] Riff(int extra) => [.. "RIFF"u8, .. BitConverter.GetBytes(16 + extra), .. "WEBP"u8, .. "VP8 "u8, .. BitConverter.GetBytes(4), 1, 2, 3, 4, .. new byte[extra]];
        List<AssetBox> boxes = Boxes([.. Riff(4), .. Riff(0)]);
        Assert.Equal(4, boxes.Count);
        Assert.All(boxes.Zip(boxes.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));
    }

    [Fact]
    public void TheBoxHashOfAPartReachesItsEnd()
    {
        byte[] part = [.. Header, .. C2paSigned.Image];
        JsonElement value = Cbor.ToJson(B.Cbor(Map(("alg", "sha256"), ("boxes", new object[]
        {
            Map(("names", new object[] { "PNGh", "IHDR", "IDAT", "IEND" }), ("hash", SHA256.HashData(part))),
        }))));
        bool? Check(byte[] bytes)
        {
            AssetReader asset = new(new MemoryStream(bytes), SafetyLimits.Default);
            return ByteHashes.Boxes(value, asset, AssetBoxes.Read(asset, null), wholeAsset: false, new BindingScope("x", null, []));
        }

        Assert.True(Check(part));
        Assert.Null(Check([.. part, 1, 2, 3]));
    }

    [Theory]
    [InlineData(101, 1, 1)]
    [InlineData(1, 100, 11_000)]
    public void TheExclusionsOfABmffHashAreLimited(int exclusions, int subsets, int boxes)
    {
        object exclusion = subsets == 1
            ? Map(("xpath", "/free"))
            : Map(("xpath", "/free"), ("subset", Enumerable.Range(0, subsets).Select(i => (object)Map(("offset", i), ("length", 1))).ToArray()));
        byte[] free = [.. Enumerable.Range(0, boxes).SelectMany(_ => B.Box("free", new byte[100]))];
        byte[] file = BmffHashTests.File(
            _ => Assertion("c2pa.hash.bmff.v3", ("exclusions", Enumerable.Repeat(exclusion, exclusions).ToArray()), ("hash", new byte[32])),
            free);
        Assert.Contains("assertion.bmffHash.malformed", Failures(Verify(file)));
    }

    [Fact]
    public void AMerkleTreeThatIsNoMapIsMalformed()
    {
        byte[] file = BmffHashTests.File(
            _ => Assertion("c2pa.hash.bmff.v3", ("exclusions", new object[] { Map(("xpath", "/free")) }), ("merkle", new object[] { 1 })),
            B.Box("mdat", new byte[32]));
        Assert.Contains("assertion.bmffHash.malformed", Failures(Verify(file)));
    }

    [Fact]
    public void ExtentsWithoutBytesAreNotListedOneByOne()
    {
        // Extents with neither an offset nor a length take no bytes in the box.
        const int items = 300;
        byte[] locations = [0, 0, 0, 0, 0, 0, (byte)(items >> 8), unchecked((byte)items), .. Enumerable.Range(1, items)
            .SelectMany(i => new byte[] { (byte)(i >> 8), (byte)i, 0, 0, 0xFF, 0xFF })];
        byte[] file =
        [
            .. B.Box("ftyp", "heic"u8.ToArray(), new byte[4]), .. B.Box("meta", new byte[4], B.Box("iloc", locations)),
            .. B.Box("mdat", new byte[16]),
        ];
        long before = GC.GetAllocatedBytesForCurrentThread();
        Sign(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
    }

    [Fact]
    public void AMultiAssetHashHasALimitedNumberOfParts()
    {
        (string Label, byte[] Box) hash = Assertion("c2pa.hash.data.part", ("hash", SHA256.HashData([])));
        object Part(int offset, int length) => Map(
            ("location", Map(("byteOffset", offset), ("length", length))),
            ("hashAssertion", Reference("self#jumbf=c2pa.assertions/c2pa.hash.data.part", hash.Box)));
        byte[] file = Png([hash, Assertion("c2pa.hash.multi-asset", ("parts", Enumerable.Repeat(Part(0, 0), 1_001).ToArray()))]);
        file[^20] ^= 1;
        C2paVerification result = Verify(file);
        Assert.Contains(result.Status, s => s.Code == "assertion.multiAssetHash.malformed" && s.Explanation.Contains("more than", StringComparison.Ordinal));
    }

    [Fact]
    public void ACollectionHashInAnEmbeddedStoreDoesNotMatch()
    {
        string folder = Directory.CreateTempSubdirectory("egami-c2pa").FullName;
        System.IO.File.WriteAllBytes(Path.Combine(folder, "a.txt"), [1, 2, 3]);
        string path = Path.Combine(folder, "a.png");
        System.IO.File.WriteAllBytes(path, PngWith(_ => [Manifest(Label,
        [
            Created(),
            Assertion("c2pa.hash.collection.data", ("alg", "sha256"), ("uris", new object[]
            {
                Map(("uri", "a.txt"), ("hash", SHA256.HashData(new byte[] { 1, 2, 3 }))),
            })),
        ])]));
        C2paVerification result = Raster.VerifyContentCredentials(path, Options())!;
        Assert.Contains("assertion.collectionHash.mismatch", Failures(result));
        Assert.False(result.IsAssetValid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExclusionMayTakeInAFreeBoxOfZeros(bool filled)
    {
        // A JPEG XL container. The exclusion takes in the store and the free box after it, or starts in a free box before it
        // that is not empty.
        byte[] signature = B.Box("JXL ", [13, 10, 0x87, 10]);
        byte[] type = B.Box("ftyp", "jxl "u8.ToArray(), new byte[4], "jxl "u8.ToArray());
        byte[] free = B.Box("free", filled ? [1, 2, 3, 4] : new byte[4]);
        byte[] code = B.Box("jxlc", [0xFF, 0x0A, 1, 2]);
        byte[] head = [.. signature, .. type];
        byte[] asset = filled ? [.. head, .. free[..8], .. code] : [.. head, .. code];
        byte[] jumb = [];
        int length = 0;
        while (true)
        {
            int start = head.Length + (filled ? 8 : 0);
            int excluded = length + (filled ? 4 : free.Length);
            jumb = B.Store(Manifest(Label, [Created(), DataHash(start, excluded, SHA256.HashData(asset))]));
            if (jumb.Length == length)
            {
                break;
            }

            length = jumb.Length;
        }

        byte[] file = filled ? [.. head, .. free, .. jumb, .. code] : [.. head, .. jumb, .. free, .. code];
        C2paVerification result = Verify(file);
        Assert.Contains(filled ? "assertion.dataHash.mismatch" : "assertion.dataHash.match", Codes(result));
    }

    [Fact]
    public void AJpegWithNoBoxInstanceNumberLeftCannotBeSigned()
    {
        byte[] jpeg = C2paSigningTests.Image(true);
        byte[] segments =
        [
            .. Enumerable.Range(0, 65_536).SelectMany(i => new byte[] { 0xFF, 0xEB, 0, 10, (byte)'J', (byte)'P', (byte)(i >> 8), (byte)i, 9, 9, 9, 9 }),
        ];
        Assert.Throws<CorruptDataException>(() => Sign([.. jpeg[..2], .. segments, .. jpeg[2..]]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverlappingTiffDirectoriesAreReadOnce(bool signing)
    {
        // Directories that share their bytes: together they hold far more entries than the file could.
        const int directories = 200;
        const int table = 2 + (65_535 * 12);
        byte[] file = new byte[8 + table + (4 * directories) + 16];
        file.AsSpan().Fill(0xFF);
        "II*\0"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 8);
        for (int i = 0; i < directories; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8 + (4 * i) + table), i + 1 < directories ? (uint)(8 + (4 * (i + 1))) : 0);
        }

        Counting stream = new(file);
        if (signing)
        {
            Assert.Throws<CorruptDataException>(() => Raster.SignContentCredentials(stream, new MemoryStream(), EcSigner(), null, Now()));
        }
        else
        {
            Assert.Null(Raster.VerifyContentCredentials(stream, Options()));
        }

        Assert.InRange(stream.Reads, 1, 300_000);
    }

    [Fact]
    public void ABigTiffEntryCountPastTheSignBitIsRefused()
    {
        byte[] file = new byte[200];
        "II+\0"u8.CopyTo(file);
        file[4] = 8;
        file[8] = 100;
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(100), 0xFFFF_FFFF_FFFF_FFFC);
        Assert.Throws<CorruptDataException>(() => Sign(file));
    }

    [Theory]
    [InlineData(new byte[] { 0x30, 3, 2, 1, 1 })]
    [InlineData(new byte[] { 0x30, 10, 0xA2, 8, 2, 6, 0xFF, 0, 0, 0, 0, 0 })]
    public void SignatureParametersThatCannotBeReadMakeTheCredentialInvalid(byte[] parameters)
    {
        AsnReader certificate = new AsnReader(Leaf.Data, AsnEncodingRules.DER).ReadSequence();
        AsnReader signed = certificate.ReadSequence();
        AsnWriter writer = new(AsnEncodingRules.DER);
        static void Algorithm(AsnWriter writer, byte[] parameters)
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
                writer.WriteEncodedValue(parameters);
            }
        }

        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(signed.ReadEncodedValue().Span);
                writer.WriteEncodedValue(signed.ReadEncodedValue().Span);
                signed.ReadEncodedValue();
                Algorithm(writer, parameters);
                while (signed.HasData)
                {
                    writer.WriteEncodedValue(signed.ReadEncodedValue().Span);
                }
            }

            Algorithm(writer, parameters);
            writer.WriteBitString(new byte[256]);
        }

        (string Label, byte[] Box)[] assertions = [Created(), DataHash(0, 1, new byte[32])];
        Dictionary<string, object> claim = ClaimOf(assertions);
        byte[] cose = TestPki.Sign(B.Cbor(claim), Leaf.Key, [(1, Leaf.Key.CoseAlgorithm), (33, writer.Encode())]);
        byte[] manifest = B.Super("c2ma", Label, B.Assertions([.. assertions.Select(a => a.Box)]), B.Claim(claim),
            B.Super("c2cs", "c2pa.signature", B.Box("cbor", cose)));
        Assert.Contains("signingCredential.invalid", Failures(Verify(PngWith(_ => [manifest]))));
    }

    [Fact]
    public void AThumbnailIsTurnedAndConvertedAsThePictureShows()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(64, 32);
        for (int y = 0; y < picture.Height; y++)
        {
            picture.Frames[0].Plane.Row(y).Fill(new Rgb8(200, 60, 40));
        }

        picture.Metadata.Exif = new ExifData();
        picture.Metadata.Exif.Set(ExifKey.Orientation, (ushort)6);
        picture.Metadata.IccProfile = Egami.Colors.ColorProfile.DisplayP3.ToIcc();
        using MemoryStream stored = new();
        picture.Save(stored, JpegFormat.Info);

        (byte[] file, _) = Sign(stored.ToArray(), options: new C2paSigningOptions { Time = TestPki.Now, Thumbnails = true });
        C2paEmbeddedDataAssertion thumbnail = Verify(file).Store.ActiveManifest!.Assertions.OfType<C2paEmbeddedDataAssertion>()
            .First(a => a.Label.StartsWith("c2pa.thumbnail.claim", StringComparison.Ordinal));
        using Raster<Rgb8> small = Raster.Load<Rgb8>(thumbnail.Data.ToArray());
        Assert.Equal((32, 64), (small.Width, small.Height));
        Assert.InRange(small.Frames[0].Plane.Row(9)[9].R, 210, 224);
    }

    private static List<AssetBox> Boxes(byte[] file) => AssetBoxes.Read(new AssetReader(new MemoryStream(file), SafetyLimits.Default), null)!;

    private static Dictionary<string, object> ClaimOf((string Label, byte[] Box)[] assertions) => Map(
        ("instanceID", "xmp:iid:1"),
        ("claim_generator_info", Map(("name", "tests"))),
        ("signature", "self#jumbf=c2pa.signature"),
        ("alg", "sha256"),
        ("created_assertions", assertions.Select(a => (object)Reference("self#jumbf=c2pa.assertions/" + a.Label, a.Box)).ToArray()));

    // A manifest whose signature is no signature, for what is checked whether or not it verifies.
    private static byte[] Unsigned(string label, (string Label, byte[] Box)[] assertions, Action<Dictionary<string, object>>? change = null)
    {
        Dictionary<string, object> claim = ClaimOf(assertions);
        change?.Invoke(claim);
        return B.Super("c2ma", label, B.Assertions([.. assertions.Select(a => a.Box)]), B.Claim(claim), B.Signature());
    }

    private sealed class Counting(byte[] data) : MemoryStream(data, writable: false)
    {
        internal long Reads { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }
    }
}
