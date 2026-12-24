using System.Buffers.Binary;
using System.Security.Cryptography;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;

namespace Egami.Tests.Credentials;

/// <summary>The BMFF hash and its Merkle trees (C2PA 14.12.2, A.5), on files built here.</summary>
public sealed class BmffHashTests
{
    private static readonly byte[] UserType = Convert.FromHexString("d8fec3d61b0e483c92975828877ec481");
    private static readonly byte[] FileType = C2paBuilder.Box("ftyp", "isom"u8.ToArray(), new byte[4]);

    private static readonly Dictionary<string, object> ManifestBox = Map(
        ("xpath", "/uuid"), ("data", new object[] { Map(("offset", 8), ("value", UserType)) }));

    private static byte[] Provenance(string purpose, byte[] content) =>
        C2paBuilder.Box("uuid", UserType, new byte[4], System.Text.Encoding.ASCII.GetBytes(purpose + "\0"),
            purpose == "merkle" ? [] : new byte[8], content);

    // SHA-256 of the parts, each with whether the offset of a top-level box precedes it (16.3.2.2).
    private static byte[] Hash(params (long? Offset, byte[] Bytes)[] parts)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] mark = new byte[8];
        foreach ((long? offset, byte[] bytes) in parts)
        {
            if (offset is long at)
            {
                BinaryPrimitives.WriteInt64BigEndian(mark, at);
                hash.AppendData(mark);
            }

            hash.AppendData(bytes);
        }

        return hash.GetHashAndReset();
    }

    // The file type box, the manifest's box and what follows; the store is rebuilt until it states where the rest lies.
    internal static byte[] File(Func<long, (string Label, byte[] Box)> binding, params byte[][] rest)
    {
        int length = 0;
        while (true)
        {
            byte[] box = Provenance("manifest", C2paBuilder.Store(Manifest(Label, [Created(), binding(FileType.Length + length)])));
            if (box.Length == length)
            {
                return [.. FileType, .. box, .. rest.SelectMany(b => b)];
            }

            length = box.Length;
        }
    }

    private static string[] Check(byte[] file) => Codes(Verify(file));

    [Theory]
    [InlineData(null)]
    [InlineData("/free")]
    [InlineData("/ftyp")]
    public void TheHashStatesTheOffsetOfEachBox(string? more)
    {
        byte[] media = C2paBuilder.Box("mdat", [1, 2, 3, 4, 5, 6, 7, 8]);
        object[] exclusions = more is null ? [ManifestBox] : [ManifestBox, Map(("xpath", more))];
        byte[] file = File(
            after => Assertion("c2pa.hash.bmff.v3", ("exclusions", exclusions),
                ("hash", more == "/ftyp" ? Hash((after, media)) : Hash((0, FileType), (after, media)))),
            media);

        string[] codes = Check(file);
        Assert.Contains("assertion.bmffHash.match", codes);
        Assert.Equal(more == "/ftyp", codes.Contains("assertion.bmffHash.additionalExclusionsPresent"));
        file[^1] ^= 1;
        Assert.Contains("assertion.bmffHash.mismatch", Check(file));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(100)]
    public void AMerkleTreeCoversTheBlocksOfMdat(int block)
    {
        byte[] media = C2paBuilder.Box("mdat", [.. Enumerable.Range(0, 30).Select(i => (byte)i)]);
        byte[][] leaves = [.. media.Skip(16).Chunk(block).Select(c => SHA256.HashData(c))];
        byte[] file = File(
            after => Assertion("c2pa.hash.bmff.v3",
                ("exclusions", new object[]
                {
                    ManifestBox,
                    Map(("xpath", "/mdat"), ("subset", new object[] { Map(("offset", 16), ("length", 0)) })),
                }),
                ("hash", Hash((0, FileType), (after, media[..16]))),
                ("merkle", new object[]
                {
                    Map(("uniqueId", 1), ("localId", 0), ("count", leaves.Length), ("fixedBlockSize", block),
                        ("hashes", leaves.Cast<object>().ToArray())),
                })),
            media);

        Assert.Contains("assertion.bmffHash.match", Check(file));
        file[^1] ^= 1;
        Assert.Contains("assertion.bmffHash.mismatch", Check(file));
    }

    [Theory]
    [InlineData("c2pa.hash.bmff.v2")]
    [InlineData("c2pa.hash.bmff.v3")]
    public void AnUnfragmentedFileNeedsAHashOfTheWholeFile(string label)
    {
        byte[] media = C2paBuilder.Box("mdat", [.. Enumerable.Range(0, 30).Select(i => (byte)i)]);
        byte[] file = File(
            _ => Assertion(label,
                ("exclusions", new object[] { ManifestBox }),
                ("merkle", new object[]
                {
                    Map(("uniqueId", 1), ("localId", 0), ("count", 1), ("hashes", new object[] { SHA256.HashData(media.AsSpan(16)) })),
                })),
            media);

        C2paVerification result = Verify(file);
        Assert.Contains(result.Status, s => s.Code == "assertion.bmffHash.mismatch"
            && s.Explanation.Contains("whole file", StringComparison.Ordinal));
        Assert.False(result.IsContentValid);
    }

    [Theory]
    [InlineData("c2pa.hash.bmff.v2")]
    [InlineData("c2pa.hash.bmff.v3")]
    public void AMerkleTreeThatIsNoMapIsMalformed(string label)
    {
        byte[] media = C2paBuilder.Box("mdat", new byte[32]);
        byte[] file = File(
            after => Assertion(label,
                ("exclusions", new object[]
                {
                    ManifestBox,
                    Map(("xpath", "/mdat"), ("subset", new object[] { Map(("offset", 16), ("length", 0)) })),
                }),
                ("hash", Hash((0, FileType), (after, media[..16]))),
                ("merkle", new object[] { 1 })),
            media);

        Assert.Contains("assertion.bmffHash.malformed", Failures(Verify(file)));
    }

    [Fact]
    public void FragmentsAreProvedByTheirBoxes()
    {
        byte[] movie = C2paBuilder.Box("moov", new byte[12]);
        byte[] Fragment(byte value) => [.. C2paBuilder.Box("moof", [value]), .. C2paBuilder.Box("mdat", [value, value, value])];
        byte[] first = Fragment(1);
        byte[] second = Fragment(2);

        // The hash of a fragment states the offsets of its two boxes; the proof box after it is left out.
        static byte[] Leaf(byte[] fragment, long at) => Hash((at, fragment[..9]), (at + 9, fragment[9..]));

        byte[] Build(int count)
        {
            byte[] Proof(int location, byte[] sibling) => Provenance("merkle", C2paBuilder.Cbor(
                Map(("uniqueId", 1), ("localId", 1), ("location", location), ("hashes", new object[] { sibling }))));
            int proofLength = Proof(0, new byte[32]).Length;
            byte[] one = [];
            byte[] two = [];
            File(
                after =>
                {
                    long firstAt = after + movie.Length + proofLength;
                    long secondAt = firstAt + first.Length + proofLength;
                    one = Leaf(first, firstAt);
                    two = Leaf(second, secondAt);
                    return Assertion("c2pa.hash.bmff.v3",
                        ("exclusions", new object[] { ManifestBox }),
                        ("merkle", new object[]
                        {
                            Map(("uniqueId", 1), ("localId", 1), ("count", count),
                                ("initHash", Hash((0, FileType), (after, movie))),
                                ("hashes", new object[] { SHA256.HashData((byte[])[.. one, .. two]) })),
                        }));
                },
                movie, new byte[proofLength], first, new byte[proofLength], second);
            return File(
                after => Assertion("c2pa.hash.bmff.v3",
                    ("exclusions", new object[] { ManifestBox }),
                    ("merkle", new object[]
                    {
                        Map(("uniqueId", 1), ("localId", 1), ("count", count),
                            ("initHash", Hash((0, FileType), (after, movie))),
                            ("hashes", new object[] { SHA256.HashData((byte[])[.. one, .. two]) })),
                    })),
                movie, Proof(0, two), first, Proof(1, one), second);
        }

        byte[] file = Build(count: 2);
        Assert.Contains("assertion.bmffHash.match", Check(file));
        Assert.Contains("assertion.bmffHash.mismatch", Check(file[..^(second.Length + 1)]));
        file[^1] ^= 1;
        Assert.Contains("assertion.bmffHash.mismatch", Check(file));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("path")]
    [InlineData("subset")]
    public void ABadAssertionIsMalformed(string fault)
    {
        object[] exclusions = fault switch
        {
            "path" => [Map(("length", 1))],
            "subset" => [Map(("xpath", "/free"), ("subset", new object[] { Map(("offset", 4), ("length", 0)), Map(("offset", 8), ("length", 1)) }))],
            _ => [],
        };
        byte[] file = File(_ => Assertion("c2pa.hash.bmff.v3", ("exclusions", exclusions), ("hash", new byte[32])));
        Assert.Contains("assertion.bmffHash.malformed", Failures(Verify(file)));
    }
}
