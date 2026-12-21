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
        for (int i = 2; i + 8 < file.Length && file[i] == 0xFF; )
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
}
