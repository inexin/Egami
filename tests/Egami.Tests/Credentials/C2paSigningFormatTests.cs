using System.Buffers.Binary;

using Egami.ContentCredentials;
using Egami.Formats.Heif;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

namespace Egami.Tests.Credentials;

/// <summary>Signing the formats that keep a manifest store in the file, and checking what comes out.</summary>
public class C2paSigningFormatTests
{
    public static TheoryData<string> Files =>
    [
        "tiff/bilevel-packbits.tif",
        "tiff/pages3.tif",
        "tiff/pages3-bigtiff-be.tif",
        "tiff/rgb8-bigtiff.tif",
        "gif/colors-2.gif",
        "gif/comment.gif",
        "webp/anim-lossy.webp",
        "webp/lossless-colors-16.webp",
        "jxl/duck-12bit-lossless.jxl",
        "heic/odd-31x17.heic",
        "heic/overlay-hm.heic",
        "avif/duck-420-q60.avif",
        "mpf/uhdr-default.jpg",
        "mpf/stereo-be.jpg",
        "gainmap/uhdr-default.jpg",
        "jpeg/duck-411.jpg",
    ];

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));

    [Theory]
    [MemberData(nameof(Files))]
    public void ASignedFileVerifiesAndKeepsItsSize(string name)
    {
        byte[] source = Read(name);
        (byte[] file, C2paSigningResult _) = Sign(source);
        C2paVerification result = Verify(file);
        Assert.Empty(Failures(result));
        Assert.Equal(C2paValidationState.Trusted, result.State);
        Assert.Contains(Codes(result), c => c is "assertion.dataHash.match" or "assertion.bmffHash.match");
        Assert.Equal(Raster.Probe(source).FrameCount, Raster.Probe(file).FrameCount);
    }

    // Found by the c2pa-sign fuzz target: a store put where the locator does not look would leave a file with no credentials,
    // so a file whose layout has no place for one is refused.
    public static TheoryData<string> DamagedFiles()
    {
        byte[] jpeg = Read("jpeg/duck-411.jpg");
        byte[] gif = Read("gif/colors-2.gif");
        byte[] webp = Read("webp/lossless-colors-16.webp");
        byte[] badRiff = [.. webp];
        BinaryPrimitives.WriteUInt32LittleEndian(badRiff.AsSpan(4), BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(4)) - 3);
        byte[] badVersion = [.. gif];
        badVersion[5] = (byte)'V';
        return new TheoryData<string>
        {
            { Convert.ToBase64String(jpeg[..30]) },
            { Convert.ToBase64String(gif[..14]) },
            { Convert.ToBase64String(badVersion) },
            { Convert.ToBase64String(badRiff) },
            { Convert.ToBase64String([0, 0, 0, 0, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'a', (byte)'v', (byte)'i', (byte)'f', 0, 0, 0, 0, (byte)'a', (byte)'v', (byte)'i', (byte)'f', (byte)'m', (byte)'i', (byte)'f', (byte)'1']) },
            { Convert.ToBase64String([0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 13, 10, 0x87, 10, 0, 0, 0, 16, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'j', (byte)'x', (byte)'l', (byte)' ', 0, 0, 0, 0, (byte)'j', (byte)'x', (byte)'l', (byte)' ']) },
        };
    }

    [Theory]
    [MemberData(nameof(DamagedFiles))]
    public void AFileWithNoPlaceForTheStoreIsRefused(string base64)
    {
        byte[] file = Convert.FromBase64String(base64);
        Assert.IsAssignableFrom<EgamiException>(Assert.ThrowsAny<Exception>(() => Sign(file)));
    }

    [Theory]
    [InlineData("tiff/bilevel-packbits.tif", 259, 1536)]
    [InlineData("tiff/pages3.tif", 262, 42)]
    public void ATiffNoReaderReadsHasNoCredentialsInsteadOfFailing(string name, int tag, int value)
    {
        byte[] tiff = [.. Read(name)];
        bool little = tiff[0] == 'I';
        int ReadU16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(at));
        int ifd = (int)(little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(4)));
        int count = ReadU16(ifd);
        bool patched = false;
        for (int i = 0; i < count; i++)
        {
            int entry = ifd + 2 + (i * 12);
            if (ReadU16(entry) == tag)
            {
                if (little)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 8), (ushort)value);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(entry + 8), (ushort)value);
                }

                patched = true;
            }
        }

        Assert.True(patched);
        Assert.Null(Raster.ReadContentCredentials(tiff));
        Exception? thrown = Record.Exception(() => Sign(tiff));
        Assert.True(thrown is null or EgamiException, thrown?.ToString());
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void ChangingTheLastByteBreaksTheHash(string name)
    {
        byte[] file = Sign(Read(name)).File;
        // The store is at the end of these files: the last byte of the picture is the one before it.
        byte[] source = Read(name);
        byte[] changed = [.. file];
        bool storeAtEnd = name.EndsWith(".tif", StringComparison.Ordinal) || name.EndsWith(".webp", StringComparison.Ordinal);
        changed[storeAtEnd ? source.Length - 1 : changed.Length - 1] ^= 0x55;
        string[] failures = Failures(Verify(changed));
        Assert.True(failures.Contains("assertion.dataHash.mismatch") || failures.Contains("assertion.bmffHash.mismatch"), string.Join(",", failures));
    }

    [Theory]
    [InlineData("mpf/uhdr-default.jpg")]
    [InlineData("mpf/stereo-be.jpg")]
    [InlineData("mpf/stereo-le.jpg")]
    [InlineData("gainmap/apple-gainmap-new.jpg")]
    public void TheMultiPictureOffsetsStillFindEachPicture(string name)
    {
        byte[] source = Read(name);
        byte[] file = Sign(source).File;
        Assert.Equal(Pictures(source).Count, Pictures(file).Count);
        foreach ((long at, long size) in Pictures(file))
        {
            Assert.True(at + size <= file.Length);
            Assert.Equal(0xFF, file[at]);
            Assert.Equal(0xD8, file[at + 1]);
            if (at != 0)
            {
                Assert.Equal(0xD9, file[at + size - 1]);
            }
        }
    }

    // The pictures an MP Entry table (CIPA DC-007) lists: where each one is in the file, and how long.
    private static List<(long At, long Size)> Pictures(byte[] file)
    {
        List<(long, long)> pictures = [];
        for (int i = 2; i + 8 < file.Length && file[i] == 0xFF;)
        {
            int marker = file[i + 1];
            int length = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(i + 2));
            if (marker == 0xE2 && file.AsSpan(i + 4, 4).SequenceEqual("MPF\0"u8))
            {
                int header = i + 8;
                bool little = file[header] == 'I';
                ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
                uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
                int ifd = header + (int)U32(header + 4);
                int count = U16(ifd);
                for (int e = 0; e < count; e++)
                {
                    int entry = ifd + 2 + (e * 12);
                    if (U16(entry) == 0xB002)
                    {
                        int table = header + (int)U32(entry + 8);
                        for (int n = 0; n < U32(entry + 4) / 16; n++)
                        {
                            long size = U32(table + (n * 16) + 4);
                            long offset = U32(table + (n * 16) + 8);
                            pictures.Add((n == 0 ? 0 : header + offset, size));
                        }
                    }
                }

                return pictures;
            }

            i += 2 + length;
        }

        return pictures;
    }

    [Theory]
    [InlineData("heic/odd-31x17.heic")]
    [InlineData("heic/overlay-hm.heic")]
    [InlineData("heic/pan-sequence.heic")]
    [InlineData("avif/duck-420-q60.avif")]
    public void EveryItemOfAHeifFileKeepsItsBytes(string name)
    {
        byte[] source = Read(name);
        byte[] file = Sign(source).File;
        HeifFile before = HeifFile.Parse(source, "HEIF");
        HeifFile after = HeifFile.Parse(file, "HEIF");
        Assert.Equal(before.Items.Count, after.Items.Count);
        Assert.NotEmpty(before.Items);
        foreach (HeifItem item in before.Items)
        {
            Assert.True(before.ItemData(item).Span.SequenceEqual(after.ItemData(after.Item(item.Id)!).Span), $"item {item.Id}");
        }
    }

    [Theory]
    [InlineData("c2pa/signed.avif")]
    [InlineData("c2pa/signed.gif")]
    [InlineData("c2pa/signed.jxl")]
    [InlineData("c2pa/signed.tif")]
    [InlineData("c2pa/signed.webp")]
    [InlineData("c2pa/signed.jpg")]
    [InlineData("c2pa/signed.png")]
    public void SigningASignedFileMakesTheOldManifestItsParent(string name)
    {
        byte[] source = Read(name);
        (byte[] file, C2paSigningResult _) = Sign(source, manifest: new C2paManifestBuilder { Title = "Again" }, options: Now());
        C2paVerification result = Verify(file);
        Assert.Empty(Failures(result));
        C2paManifest active = result.Store.ActiveManifest!;
        C2paIngredientAssertion parent = Assert.IsType<C2paIngredientAssertion>(active.FindAssertion("c2pa.ingredient.v3"));
        Assert.Equal("parentOf", parent.Relationship);
        Assert.NotNull(parent.ActiveManifest);
        Assert.True(result.Store.Manifests.Count >= 2);
    }

    public static TheoryData<string, string> EveryAlgorithmInEveryFormat()
    {
        TheoryData<string, string> data = [];
        foreach (string file in new[]
        {
            "tiff/bilevel-packbits.tif", "tiff/rgb8-bigtiff.tif", "gif/colors-2.gif", "webp/lossless-colors-16.webp", "jxl/duck-12bit-lossless.jxl",
            "heic/odd-31x17.heic", "avif/duck-420-q60.avif", "mpf/uhdr-default.jpg",
        })
        {
            foreach (string algorithm in new[]
            {
                "ES256", "ES384", "ES512", "ESP256", "PS256", "PS384", "PS512", "EdDSA", "ML-DSA-44", "ML-DSA-65", "ML-DSA-87",
            })
            {
                data.Add(file, algorithm);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryAlgorithmInEveryFormat))]
    public void EveryAlgorithmSignsAndVerifiesInEveryFormat(string name, string algorithm)
    {
        (C2paSigner signer, _) = C2paSigningCaseTests.SignerFor(algorithm);
        byte[] file = Sign(Read(name), signer).File;

        C2paVerification verification = Verify(file);
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        Assert.Contains("claimSignature.validated", Codes(verification));
    }

    // ---- offsets of a file with a movie ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("heic/pan-sequence.heic")]
    [InlineData("heic/pan-sequence-intra.heic")]
    public void TheChunkOffsetsOfAnImageSequenceStillFindTheirSamples(string name)
    {
        byte[] source = Read(name);
        byte[] file = Sign(source).File;

        List<long> before = ChunkOffsets(source);
        List<long> after = ChunkOffsets(file);
        Assert.NotEmpty(before);
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            Assert.True(
                source.AsSpan((int)before[i], 16).SequenceEqual(file.AsSpan((int)after[i], 16)), $"chunk {i} is not where its offset says");
        }

        Assert.NotEqual(before, after);
    }

    private static List<long> ChunkOffsets(byte[] file)
    {
        List<long> offsets = [];
        Walk(file, 0, file.Length, offsets);
        return offsets;

        static void Walk(byte[] file, long from, long to, List<long> offsets)
        {
            for (long at = from; at + 8 <= to;)
            {
                long size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at));
                string type = System.Text.Encoding.ASCII.GetString(file, (int)at + 4, 4);
                if (size == 0)
                {
                    size = to - at;
                }

                if (size < 8 || at + size > to)
                {
                    return;
                }

                switch (type)
                {
                    case "moov" or "trak" or "mdia" or "minf" or "stbl":
                        Walk(file, at + 8, at + size, offsets);
                        break;
                    case "stco":
                        for (int i = 0; i < BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at + 12)); i++)
                        {
                            offsets.Add(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at + 16 + (i * 4))));
                        }

                        break;
                    case "co64":
                        for (int i = 0; i < BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at + 12)); i++)
                        {
                            offsets.Add((long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan((int)at + 16 + (i * 8))));
                        }

                        break;
                }

                at += size;
            }
        }
    }

    // ---- what a hash covers ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("heic/odd-31x17.heic")]
    [InlineData("avif/duck-420-q60.avif")]
    public void ABoxHashFilesLeavesTheStoreBoxOutAndNothingElse(string name)
    {
        byte[] file = Sign(Read(name)).File;
        C2paVerification verification = Verify(file);
        Assert.Contains(verification.Status, s => s.Code == "assertion.bmffHash.match");

        // The store is one uuid box after ftyp, with the purpose "manifest".
        long ftyp = BinaryPrimitives.ReadUInt32BigEndian(file);
        Assert.Equal("uuid", System.Text.Encoding.ASCII.GetString(file, (int)ftyp + 4, 4));
        Assert.Equal("manifest", System.Text.Encoding.ASCII.GetString(file, (int)ftyp + 28, 8));

        // Changing the offset an item is found at breaks the hash, which holds the offsets (16.3.2).
        string[] failures = Failures(Verify(Changed(file, ftyp)));
        Assert.NotEmpty(failures);
    }

    private static byte[] Changed(byte[] file, long storeBox)
    {
        byte[] copy = [.. file];
        // The last byte before the store's end is part of the store: the signature fails, not the hash. A byte after it is the file's.
        long after = storeBox + BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)storeBox));
        copy[after + 12] ^= 0x01;
        return copy;
    }

    // ---- allocation --------------------------------------------------------------------------------------------------------------

    // The files already hold credentials, so the check of what the file holds finds the store and never looks for a remote one in
    // the XMP, which reads the whole file in some formats.
    [Theory]
    [InlineData("c2pa/signed.tif")]
    [InlineData("c2pa/signed.gif")]
    [InlineData("c2pa/signed.webp")]
    [InlineData("c2pa/signed.jxl")]
    [InlineData("c2pa/signed.avif")]
    [Trait("Category", "Allocation")]
    public void SigningAllocatesNothingThatGrowsWithTheFile(string name)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        C2paSigner signer = EcSigner();
        long Allocated(int padding)
        {
            byte[] file = Padded(name, Read(name), padding);
            using MemoryStream source = new(file, false);
            using MemoryStream destination = new(file.Length + 65536);
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                source.Position = 0;
                destination.SetLength(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.SignContentCredentials(source, destination, signer, null, Now());
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return fewest;
        }

        long small = Allocated(100);
        long large = Allocated(16 * 1024 * 1024);
        TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {small:N0} bytes; with 16 MiB more: {large:N0} bytes");
        Assert.True(large < small + 2_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }

    // The file with more bytes in a place that carries no image: a trailing box, chunk, comment or unused space.
    private static byte[] Padded(string name, byte[] file, int padding)
    {
        byte[] zeros = new byte[padding];
        switch (Path.GetExtension(name))
        {
            case ".tif":
                return [.. file, .. zeros];
            case ".heic" or ".avif" or ".jxl":
                byte[] box = new byte[8 + padding];
                BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
                "mdat"u8.CopyTo(box.AsSpan(4));
                return [.. file, .. box];
            case ".webp":
                byte[] chunk = new byte[8 + padding];
                "JUNK"u8.CopyTo(chunk);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), (uint)padding);
                byte[] riff = [.. file, .. chunk];
                BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(4), (uint)(riff.Length - 8));
                return riff;
            default:
                // A GIF: bytes after its trailer.
                return [.. file, .. zeros];
        }
    }
}
