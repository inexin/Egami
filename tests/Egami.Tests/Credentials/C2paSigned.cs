using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using Egami.ContentCredentials;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Builds signed stores with true hashes, and files that carry them.</summary>
internal static class C2paSigned
{
    internal const string Label = "urn:c2pa:active";

    internal static readonly TestCertificate Root = Pki.Issue("Root", null, CertificateShape.Ca);
    internal static readonly TestCertificate Leaf = Pki.Issue("Signer", Root, new CertificateShape());

    internal static ContentCredentialsOptions Options() => new()
    {
        TrustAnchors = { new C2paTrustAnchor(Root.Data) },
        Time = Pki.Now,
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Signatures = new();

    internal static Dictionary<string, object> Map(params (string Key, object Value)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Value);

    /// <summary>The hash a hashed URI of a box holds: of its content, without its header.</summary>
    internal static byte[] BoxHash(byte[] box) => SHA256.HashData(box.AsSpan(8));

    internal static Dictionary<string, object> Reference(string url, byte[] box) => Map(("url", url), ("hash", BoxHash(box)));

    internal static (string Label, byte[] Box) Assertion(string label, params (string Key, object Value)[] entries) =>
        (label, C2paBuilder.Assertion(label, Map(entries)));

    internal static (string Label, byte[] Box) Created() =>
        ("c2pa.actions.v2", C2paBuilder.Assertion("c2pa.actions.v2", C2paBuilder.Actions("c2pa.created")));

    /// <summary>
    /// A signed manifest whose claim refers to every assertion; <paramref name="claim"/> may change the claim. The assertions named in
    /// <paramref name="redacted"/> are left out of the store, as a redaction does, and the claim still lists them.
    /// </summary>
    internal static byte[] Manifest(
        string label, (string Label, byte[] Box)[] assertions, Action<Dictionary<string, object>>? claim = null, bool update = false,
        string[]? redacted = null, byte[]? signatureBox = null)
    {
        Dictionary<string, object> map = Map(
            ("instanceID", "xmp:iid:1"),
            ("claim_generator_info", Map(("name", "tests"))),
            ("signature", "self#jumbf=c2pa.signature"),
            ("alg", "sha256"),
            ("created_assertions", assertions.Select(a => (object)Reference("self#jumbf=c2pa.assertions/" + a.Label, a.Box)).ToArray()));
        claim?.Invoke(map);
        byte[] payload = C2paBuilder.Cbor(map);

        // The same claim is signed once, so that a manifest with assertions redacted keeps the signature of the whole one.
        string key = Convert.ToHexString(payload);
        if (!Signatures.TryGetValue(key, out byte[]? signature))
        {
            Signatures[key] = signature = Pki.Sign(payload, Leaf.Key, [(1, Leaf.Key.CoseAlgorithm), (33, Pki.Chain(Leaf))], _ => []);
        }

        return C2paBuilder.Super(
            update ? "c2um" : "c2ma",
            label,
            C2paBuilder.Assertions([.. assertions.Where(a => redacted?.Contains(a.Label) != true).Select(a => a.Box)]),
            C2paBuilder.Claim(map),
            signatureBox ?? C2paBuilder.Super("c2cs", "c2pa.signature", C2paBuilder.Box("cbor", signature)));
    }

    // PNG.
    internal static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    internal static byte[] Chunk(string type, byte[] data)
    {
        byte[] chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        return chunk;
    }

    internal static readonly byte[] Header = [.. PngSignature, .. Chunk("IHDR", new byte[13])];

    internal static readonly byte[] Image = [.. Chunk("IDAT", [1, 2, 3, 4, 5, 6, 7, 8]), .. Chunk("IEND", [])];

    /// <summary>A PNG with a data hash that leaves the store's chunk out.</summary>
    internal static byte[] Png(
        (string Label, byte[] Box)[]? more = null, Action<Dictionary<string, object>>? claim = null, byte[]? after = null)
    {
        byte[] hash = SHA256.HashData((byte[])[.. Header, .. Image, .. after ?? []]);
        return PngWith(
            length => [Manifest(Label, [Created(), DataHash(Header.Length, length, hash), .. more ?? []], claim)], after);
    }

    internal static (string Label, byte[] Box) DataHash(long start, long length, byte[] hash, string label = "c2pa.hash.data") =>
        Assertion(label, ("exclusions", new object[] { Map(("start", (int)start), ("length", (int)length)) }), ("hash", hash));

    /// <summary>A PNG around a store that states the length of its own chunk.</summary>
    internal static byte[] PngWith(Func<int, byte[][]> manifests, byte[]? after = null)
    {
        int length = 0;
        while (true)
        {
            byte[] chunk = Chunk("caBX", C2paBuilder.Store(manifests(length)));
            if (chunk.Length == length)
            {
                return [.. Header, .. chunk, .. Image, .. after ?? []];
            }

            length = chunk.Length;
        }
    }

    internal static C2paVerification Verify(byte[] file, ContentCredentialsOptions? options = null) =>
        Raster.VerifyContentCredentials((ReadOnlyMemory<byte>)file, options ?? Options())!;

    internal static string[] Codes(C2paVerification result) => [.. result.Status.Select(s => s.Code)];

    internal static string[] Failures(C2paVerification result) =>
        [.. result.Status.Where(s => s.Kind == C2paStatusKind.Failure).Select(s => s.Code).Distinct()];
}
