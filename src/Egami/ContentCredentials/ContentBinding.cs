using System.Security.Cryptography;
using System.Text.Json;

using Range = Egami.ContentCredentials.ByteHashes.Range;

namespace Egami.ContentCredentials;

/// <summary>Checks the asset against the hard binding of a standard manifest (C2PA 14.12).</summary>
internal sealed class ContentBinding(
    C2paManifest manifest, AssetReader asset, ContentCredentialsLocator.Found? found, bool updated, string? directory,
    List<C2paStatus> status)
{
    private const string MultiAsset = "c2pa.hash.multi-asset";

    // A file of several parts has one for each of its images or tracks.
    private const int MaxParts = 1_000;

    private readonly IReadOnlyList<(long Offset, long Length)> _store = found?.Ranges ?? [];

    /// <summary>Returns whether an assertion binds a manifest to content. Version 1 BMFF hashes are ignored (16.3.2).</summary>
    internal static bool IsHardBinding(C2paAssertion assertion) =>
        assertion.Type is "c2pa.hash.data" or "c2pa.hash.boxes" or "c2pa.hash.collection.data" or "c2pa.hash.segment"
        || (assertion.Type == "c2pa.hash.bmff" && assertion.Version >= 2);

    /// <summary>
    /// Returns whether an assertion matches a hash the manifest's claim holds of it. Content is judged only by such assertions.
    /// </summary>
    internal static bool IsHeld(C2paManifest manifest, C2paAssertion assertion)
    {
        string url = "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/" + assertion.Label;
        C2paClaim claim = manifest.Claim!;
        BoxHashes hashes = new();
        return claim.CreatedAssertions.Any(r => ManifestValidator.Absolute(manifest, r.Url) == url
            && ManifestValidator.Hash(r.Algorithm ?? claim.Algorithm) is HashAlgorithmName algorithm
            && hashes.Matches(algorithm, assertion.BoxData, r.Hash));
    }

    internal void Check(C2paAssertion binding)
    {
        BindingScope scope = Scope(binding);
        if (binding.Type == "c2pa.hash.collection.data")
        {
            Collection(binding.Value, scope);
            return;
        }

        if (binding.Type == "c2pa.hash.segment")
        {
            scope.Add("assertion.segmentHash.mismatch", "Segment hashes are for text files, which are not read here.");
            return;
        }

        bool? result = Apply(binding, binding.Value, asset, _store, updated, wholeAsset: true, scope);
        string name = Name(binding.Type);
        if (result == true)
        {
            scope.Add($"assertion.{name}.match", "The content matches the hash.");
        }
        else if (result is null)
        {
            C2paAssertion[] parts = [.. Created().Where(a => a.Type == MultiAsset)];
            if (parts.Length == 0)
            {
                scope.Add($"assertion.{name}.mismatch", "The content does not match the hash.");
            }
            else if (parts.Length > 1)
            {
                Scope(parts[1]).Add("assertion.multiAssetHash.malformed", "The manifest has more than one multi-asset hash.");
            }
            else if (!IsHeld(manifest, parts[0]))
            {
                Scope(parts[0]).Add("assertion.multiAssetHash.mismatch", "The multi-asset hash does not match the hash the claim holds of it.");
            }
            else
            {
                Parts(parts[0]);
            }
        }
    }

    private static string Name(string type) => type switch
    {
        "c2pa.hash.data" or "c2pa.hash.data.part" => "dataHash",
        "c2pa.hash.boxes" or "c2pa.hash.boxes.part" => "boxesHash",
        _ => "bmffHash",
    };

    private BindingScope Scope(C2paAssertion assertion) =>
        new("self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/" + assertion.Label, manifest.Claim?.Algorithm, status);

    private IEnumerable<C2paAssertion> Created() =>
        manifest.Claim!.CreatedAssertions.Select(r => Resolve(r.Url)).OfType<C2paAssertion>();

    private C2paAssertion? Resolve(string url)
    {
        const string relative = "self#jumbf=c2pa.assertions/";
        string absolute = "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/";
        string? label = url.StartsWith(relative, StringComparison.Ordinal) ? url[relative.Length..]
            : url.StartsWith(absolute, StringComparison.Ordinal) ? url[absolute.Length..]
            : null;
        return label is null ? null : manifest.FindAssertion(label);
    }

    private bool? Apply(
        C2paAssertion binding, JsonElement value, AssetReader of, IReadOnlyList<(long Offset, long Length)> store, bool grown,
        bool wholeAsset, BindingScope scope)
    {
        if (binding.Type.StartsWith("c2pa.hash.boxes", StringComparison.Ordinal))
        {
            ContentCredentialsLocator.Found here = new([]) { Ranges = store };
            return ByteHashes.Boxes(value, of, AssetBoxes.Read(of, here), wholeAsset, scope);
        }

        if (binding.Type.StartsWith("c2pa.hash.bmff", StringComparison.Ordinal))
        {
            return BmffHash.Check(value, of, scope);
        }

        Span<byte> head = stackalloc byte[12];
        head = head[..of.Read(0, head)];
        bool jpeg = head is [0xFF, 0xD8, ..];
        List<Range> padding = [];
        if (head is [0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', ..] || head is [_, _, _, _, (byte)'f', (byte)'t', (byte)'y', (byte)'p', ..])
        {
            padding.AddRange(BmffBoxes.Read(of).Where(b => b.Type is "free" or "skip").Select(b => new Range(b.Offset, b.Header)));
        }

        return ByteHashes.Data(value, of, store, padding, grown, jpeg, scope);
    }

    // 14.12.4: each part of the file has its own hash, and together they cover it.
    private void Parts(C2paAssertion assertion)
    {
        BindingScope scope = Scope(assertion);
        void Malformed(string explanation) => scope.Add("assertion.multiAssetHash.malformed", explanation);
        if (HashFields.Entries(assertion.Value, "parts") is not JsonElement[] parts)
        {
            Malformed("The assertion lists no parts.");
            return;
        }

        if (parts.Length > MaxParts)
        {
            Malformed($"The assertion lists more than {MaxParts} parts.");
            return;
        }

        // Parts may name one hash assertion, and one tree of boxes; each is read once.
        BoxHashes hashes = new();
        List<BmffBox>? tree = null;
        List<(Range Range, C2paAssertion Hash, bool Truncated)> located = [];
        foreach (JsonElement part in parts)
        {
            if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("location", out JsonElement location)
                || location.ValueKind != JsonValueKind.Object || !part.TryGetProperty("hashAssertion", out JsonElement reference)
                || AssertionDecoder.HashedUri(reference) is not C2paHashedUri uri)
            {
                Malformed("A part has no locator or no reference to its hash.");
                return;
            }

            if (Resolve(uri.Url) is not C2paAssertion hash)
            {
                scope.Add("hashedURI.missing", "A part's hash assertion is not in the manifest.");
                return;
            }

            if (scope.Algorithm(uri.Algorithm) is not HashAlgorithmName algorithm)
            {
                return;
            }

            if (!hashes.Matches(algorithm, hash.BoxData, uri.Hash))
            {
                scope.Add("hashedURI.mismatch", "A part's hash assertion does not match its reference.");
                return;
            }

            if (hash.Type is not ("c2pa.hash.data.part" or "c2pa.hash.boxes.part" or "c2pa.hash.bmff.v3.part" or "c2pa.hash.bmff.part"
                or "c2pa.hash.data" or "c2pa.hash.boxes" or "c2pa.hash.bmff"))
            {
                Malformed("A part refers to an assertion that is not a hash.");
                return;
            }

            long offset;
            long length;
            if (location.TryGetProperty("bmffBox", out JsonElement path))
            {
                if (path.ValueKind != JsonValueKind.String || BmffBoxes.Find(tree ??= BmffBoxes.Read(asset), path.GetString()!) is not [var box, ..])
                {
                    Malformed("A part's box is not in the file.");
                    return;
                }

                (offset, length) = (box.Offset + box.Header, box.Size - box.Header);
            }
            else if (HashFields.Unsigned(location, "byteOffset") is long at && HashFields.Unsigned(location, "length") is long size)
            {
                (offset, length) = (at, size);
            }
            else
            {
                Malformed("A part's locator has no usable offset and length.");
                return;
            }

            if (offset >= asset.Length)
            {
                if (part.TryGetProperty("optional", out JsonElement optional) && optional.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                scope.Add("assertion.multiAssetHash.missingPart", "A part of the asset is missing.");
                return;
            }

            bool truncated = length > asset.Length - offset;
            located.Add((new Range(offset, truncated ? asset.Length - offset : length), hash, truncated));
        }

        long covered = 0;
        foreach ((Range range, _, _) in located.OrderBy(p => p.Range.Start))
        {
            if (range.Start != covered)
            {
                Malformed("The parts overlap or leave bytes of the asset out.");
                return;
            }

            covered = range.End;
        }

        if (covered != asset.Length)
        {
            Malformed("The parts do not cover every byte of the asset.");
            return;
        }

        foreach ((Range range, C2paAssertion hash, bool truncated) in located)
        {
            List<C2paStatus> own = [];
            BindingScope part = new(
                "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/" + hash.Label, manifest.Claim?.Algorithm, own);

            // The store's place, counted from the part's start, when it lies in this part.
            List<(long, long)> store =
                [.. _store.Where(s => s.Offset >= range.Start && s.Offset + s.Length <= range.End).Select(s => (s.Offset - range.Start, s.Length))];
            if (truncated || Apply(hash, hash.Value, asset.Part(range.Start, range.Length), store, grown: false, wholeAsset: false, part) != true)
            {
                status.AddRange(own.Where(s => s.Code == "algorithm.unsupported"));
                scope.Add("assertion.multiAssetHash.mismatch", "A part of the asset does not match its hash.");
                return;
            }
        }

        scope.Add("assertion.multiAssetHash.match", "Every part of the asset matches its hash.");
    }

    // 14.12.5: the files a collection lists, found beside the manifest.
    private void Collection(JsonElement value, BindingScope scope)
    {
        if (HashFields.Entries(value, "uris") is not JsonElement[] uris)
        {
            scope.Add("assertion.collectionHash.malformed", "The assertion lists no files.");
            return;
        }

        if (scope.Algorithm(AssertionDecoder.Text(value, "alg")) is not HashAlgorithmName algorithm)
        {
            return;
        }

        // The files a collection lists do not include the one that carries the store, so only a sidecar can rest on it.
        if (found is { Sidecar: false })
        {
            scope.Add("assertion.collectionHash.mismatch", "A collection hash in an embedded store does not cover the file that holds it.");
            return;
        }

        // Without a store of its own, the verified file has its sidecar beside it: it has to be one of the files listed.
        byte[]? own = null;
        if (found is null)
        {
            using IncrementalHash whole = IncrementalHash.CreateHash(algorithm);
            own = asset.Append(whole, 0, asset.Length) ? whole.GetHashAndReset() : [];
        }

        bool listed = own is null;
        bool matched = true;
        foreach (JsonElement item in uris)
        {
            if (AssertionDecoder.Text(item, "uri") is not string uri || HashFields.Bytes(item, "hash") is not byte[] expected)
            {
                scope.Add("assertion.collectionHash.malformed", "A file of the collection has no URI or no hash.");
                return;
            }

            int fragment = uri.IndexOf('#', StringComparison.Ordinal);
            string path = Uri.UnescapeDataString(fragment < 0 ? uri : uri[..fragment]);
            string[] segments = path.Split('/', '\\');
            if (segments.Any(s => s is "." or "..") || path.Contains('?', StringComparison.Ordinal))
            {
                scope.Add("assertion.collectionHash.invalidURI", $"The URI {uri} is not allowed.");
                return;
            }

            if (Find(path, segments) is not FileInfo file)
            {
                scope.Add("assertion.collectionHash.incorrectFileCount", $"The file {uri} of the collection was not found.");
                matched = false;
                continue;
            }

            using FileStream stream = file.OpenRead();
            using IncrementalHash hash = IncrementalHash.CreateHash(algorithm);
            AssetReader member = new(stream, asset.Limits);
            if (!member.Append(hash, 0, member.Length) || !hash.GetHashAndReset().AsSpan().SequenceEqual(expected))
            {
                scope.Add("assertion.collectionHash.mismatch", $"The file {uri} of the collection does not match its hash.");
                matched = false;
            }
            else
            {
                listed |= own is not null && expected.AsSpan().SequenceEqual(own);
            }
        }

        if (matched && !listed)
        {
            scope.Add("assertion.collectionHash.mismatch", "The file is not one the collection lists.");
        }
        else if (matched)
        {
            scope.Add("assertion.collectionHash.match", "Every file of the collection matches its hash.");
        }
    }

    // Only a relative path below the manifest's folder is followed. Windows drops dots and spaces at the end of a name, which
    // would make another name of ".. ", so such names are not looked up.
    private FileInfo? Find(string path, string[] segments)
    {
        if (directory is null || path.Length == 0 || Path.IsPathRooted(path) || path.Contains(':', StringComparison.Ordinal)
            || segments.Any(s => s.Length == 0 || s.Contains('\0', StringComparison.Ordinal) || s[^1] is '.' or ' '))
        {
            return null;
        }

        FileInfo file = new(Path.Combine([directory, .. segments]));
        return file.Exists ? file : null;
    }
}
