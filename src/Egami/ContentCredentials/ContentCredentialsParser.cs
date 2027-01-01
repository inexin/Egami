using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Unicode;

namespace Egami.ContentCredentials;

/// <summary>
/// Reads a manifest store's JUMBF boxes into the model. Anything wrong with the store as a whole leaves no manifests and a
/// <c>manifest.inaccessible.malformed</c> status (C2PA specification 14.5.2.1); what is wrong with one manifest is in its
/// status. Data built to exhaust resources throws.
/// </summary>
internal sealed class ContentCredentialsParser
{
    private const string Malformed = "manifest.inaccessible.malformed";

    /// <summary>The most manifests one store may hold.</summary>
    internal const int MaxManifests = 10_000;

    private readonly long _maxBytes;
    private readonly DecodeBudget _budget;
    private long _decompressed;
    private int _boxes;

    private ContentCredentialsParser(long maxBytes)
    {
        // No array is longer, and the arithmetic on the limit must not overflow.
        _maxBytes = Math.Min(maxBytes, Array.MaxLength);
        _budget = new DecodeBudget(maxBytes);
    }

    internal static C2paManifestStore Parse(ReadOnlyMemory<byte> data, SafetyLimits limits, C2paStoreLocation location)
    {
        limits.CheckMetadataBytes(data.Length);
        return new ContentCredentialsParser(limits.MaxMetadataBytes).ParseStore(data, location);
    }

    /// <summary>The store for what the locator found.</summary>
    internal static C2paManifestStore Read(ContentCredentialsLocator.Found found, SafetyLimits limits)
    {
        C2paStoreLocation location = found.Sidecar ? C2paStoreLocation.Sidecar : C2paStoreLocation.Embedded;
        if (found.Problem is not null)
        {
            return Broken(found.Store, location, found.Problem);
        }

        C2paManifestStore store = Parse(found.Store, limits, location);
        if (found.Update is null || store.Manifests.Count == 0)
        {
            return store;
        }

        // An update store's manifests come after the original store's, so the last of them is the active one.
        C2paManifestStore update = Parse(found.Update, limits, location);
        if (update.Manifests.Count == 0)
        {
            return update;
        }

        C2paManifestStore both = new(update.Data, [.. store.Manifests, .. update.Manifests], [], location)
        {
            KeptBoxes = [.. store.KeptBoxes, .. update.KeptBoxes],
        };
        Link(both);
        return both;
    }

    /// <summary>The store of a file that only names a remote one.</summary>
    internal static C2paManifestStore Remote(string uri) =>
        new(default, [], [new C2paStatus("manifest.inaccessible", null, "The manifest store is remote and is not fetched.")], C2paStoreLocation.Remote)
        {
            RemoteUri = uri,
        };

    internal static C2paManifestStore Broken(ReadOnlyMemory<byte> data, C2paStoreLocation location, string explanation) =>
        new(data, [], [new C2paStatus(Malformed, null, explanation)], location);

    private C2paManifestStore ParseStore(ReadOnlyMemory<byte> data, C2paStoreLocation location)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        if (!Jumbf.TryReadBox(bytes, 0, bytes.Length, out Box store)
            || !Jumbf.TryReadSuperbox(bytes, store, out JumbfDescription description, out int position)
            || description.Type != Jumbf.Store || description.Label != "c2pa")
        {
            return Broken(data, location, "The data does not start with a C2PA manifest store box.");
        }

        data = data[..store.End];
        List<C2paManifest> manifests = [];
        List<ReadOnlyMemory<byte>> kept = [];
        while (position < store.End)
        {
            if (!TryNext(bytes, ref position, store.End, out Box box))
            {
                return Broken(data, location, "A box in the manifest store does not fit it.");
            }

            // Boxes that are not superboxes of a known type are skipped (11.5.3.1).
            if (box.Type != Jumbf.Superbox || !Jumbf.TryReadSuperbox(bytes, box, out JumbfDescription manifest, out int content))
            {
                if (box.Type == Jumbf.Superbox)
                {
                    return Broken(data, location, "A superbox in the manifest store has no readable description box.");
                }

                continue;
            }

            if (!IsManifest(manifest.Type))
            {
                // 11.5.3.4: a box that is Requestable and has a label is kept in a store that is updated.
                if ((manifest.Toggles & 0x03) == 0x03)
                {
                    // A length of 0 runs to the end of the store, which would take in whatever is written after the box.
                    kept.Add(BinaryPrimitives.ReadUInt32BigEndian(data.Span[box.Start..]) == 0
                        ? JumbfWriter.Box(Jumbf.Superbox, data[box.PayloadStart..box.End])
                        : data[box.Start..box.End]);
                }

                continue;
            }

            if (manifest.Label is null)
            {
                return Broken(data, location, "A manifest has no label.");
            }

            if (manifests.Count == MaxManifests)
            {
                throw new CorruptDataException("C2PA", box.Start, $"The store holds more than {MaxManifests} manifests.");
            }

            ReadOnlyMemory<byte> boxData = data[box.PayloadStart..box.End];
            C2paManifest? read = manifest.Type == Jumbf.CompressedManifest
                ? ReadCompressed(data, box, manifest.Label, content, boxData)
                : ReadManifest(data, box, manifest, content, boxData, compressed: false);
            if (read is null)
            {
                return Broken(data, location, $"The manifest {manifest.Label} cannot be read.");
            }

            manifests.Add(read);
        }

        if (manifests.Count == 0)
        {
            return Broken(data, location, "The manifest store holds no manifest.");
        }

        C2paManifestStore result = new(data, manifests, [], location) { KeptBoxes = kept };
        Link(result);
        return result;
    }

    private static bool IsManifest(Guid type) =>
        type == Jumbf.StandardManifest || type == Jumbf.UpdateManifest || type == Jumbf.CompressedManifest
        || type == Jumbf.DeprecatedManifest;

    private static void Link(C2paManifestStore store)
    {
        foreach (C2paManifest manifest in store.Manifests)
        {
            foreach (C2paAssertion assertion in manifest.Assertions)
            {
                if (assertion is C2paIngredientAssertion { ActiveManifest: { } reference } ingredient)
                {
                    ingredient.Manifest = store.Resolve(manifest, reference.Url) as C2paManifest;
                }
            }
        }
    }

    private bool TryNext(ReadOnlySpan<byte> bytes, ref int position, int end, out Box box)
    {
        if (++_boxes > Jumbf.MaxBoxes)
        {
            throw new CorruptDataException("C2PA", position, $"The store holds more than {Jumbf.MaxBoxes} boxes.");
        }

        if (!Jumbf.TryReadBox(bytes, position, end, out box))
        {
            return false;
        }

        position = box.End;
        return true;
    }

    // A compressed manifest is a c2cm superbox whose brob box holds a whole standard or update manifest superbox (11.5.2).
    private C2paManifest? ReadCompressed(ReadOnlyMemory<byte> data, Box box, string label, int position, ReadOnlyMemory<byte> boxData)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        Box? brotli = null;
        while (position < box.End)
        {
            if (!TryNext(bytes, ref position, box.End, out Box child))
            {
                return null;
            }

            if (child.Type == Jumbf.Brotli)
            {
                brotli = child;
            }
        }

        byte[]? opened = brotli is Box b ? Decompress(bytes[b.PayloadStart..b.End]) : null;
        if (opened is not null && Jumbf.TryReadBox(opened, 0, opened.Length, out Box inner) && inner.End == opened.Length
            && Jumbf.TryReadSuperbox(opened, inner, out JumbfDescription description, out int content)
            && (description.Type == Jumbf.StandardManifest || description.Type == Jumbf.UpdateManifest
                || description.Type == Jumbf.DeprecatedManifest)
            && description.Label == label
            && ReadManifest(opened, inner, description, content, boxData, compressed: true) is C2paManifest manifest)
        {
            return manifest;
        }

        return new C2paManifest(
            label, C2paManifestKind.Standard, true, null, [], default, boxData,
            [new C2paStatus("manifest.compressed.invalid", ManifestUri(label), "The compressed manifest does not hold a manifest.")]);
    }

    private byte[]? Decompress(ReadOnlySpan<byte> compressed)
    {
        using BrotliDecoder decoder = default;
        byte[] output = new byte[Math.Min(Math.Max(compressed.Length * 4L, 4096), Math.Min(_maxBytes + 1, Array.MaxLength))];
        int written = 0;
        while (true)
        {
            System.Buffers.OperationStatus status = decoder.Decompress(compressed, output.AsSpan(written), out int consumed, out int produced);
            compressed = compressed[consumed..];
            written += produced;
            if (_decompressed + written > _maxBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxMetadataBytes), _maxBytes, _decompressed + written);
            }

            switch (status)
            {
                case System.Buffers.OperationStatus.Done:
                    _decompressed += written;
                    System.Array.Resize(ref output, written);
                    return output;
                case System.Buffers.OperationStatus.DestinationTooSmall:
                    int larger = (int)Math.Min(Math.Min(output.Length * 2L, _maxBytes + 1), Array.MaxLength);
                    if (larger <= output.Length)
                    {
                        throw new LimitExceededException(nameof(SafetyLimits.MaxMetadataBytes), _maxBytes, _decompressed + written + 1);
                    }

                    System.Array.Resize(ref output, larger);
                    break;
                default:
                    // What a broken stream gave up to here was still decompressed.
                    _decompressed += written;
                    return null;
            }
        }
    }

    private static string ManifestUri(string label) => "self#jumbf=/c2pa/" + label;

    private C2paManifest? ReadManifest(
        ReadOnlyMemory<byte> data, Box box, JumbfDescription description, int position, ReadOnlyMemory<byte> boxData, bool compressed)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        string label = description.Label!;
        string uri = ManifestUri(label);
        List<C2paStatus> status = [];
        List<C2paAssertion> assertions = [];
        List<(Box Box, JumbfDescription Description, int Content)> claims = [];
        ReadOnlyMemory<byte> signature = default;
        ReadOnlyMemory<byte> signatureBox = default;
        Dictionary<string, ReadOnlyMemory<byte>> dataBoxes = new(StringComparer.Ordinal);
        int signatures = 0;
        int stores = 0;
        while (position < box.End)
        {
            if (!TryNext(bytes, ref position, box.End, out Box child))
            {
                return null;
            }

            if (child.Type != Jumbf.Superbox)
            {
                continue;
            }

            if (!Jumbf.TryReadSuperbox(bytes, child, out JumbfDescription part, out int content))
            {
                return null;
            }

            if (part.Type == Jumbf.AssertionStore && part.Label == "c2pa.assertions")
            {
                stores++;
                if (!ReadAssertions(data, child, content, uri, assertions, status))
                {
                    return null;
                }
            }
            else if (part.Type == Jumbf.Claim && part.Label is "c2pa.claim" or "c2pa.claim.v2")
            {
                claims.Add((child, part, content));
            }
            else if (part.Type == Jumbf.Signature && part.Label == "c2pa.signature")
            {
                signatures++;
                signature = Content(data, child, content, Jumbf.Cbor);
                signatureBox = data[child.PayloadStart..child.End];
            }
            else if (part.Label == "c2pa.databoxes" && !ReadDataBoxes(data, child, content, dataBoxes))
            {
                return null;
            }
        }

        if (stores != 1)
        {
            status.Add(new C2paStatus(Malformed, uri, $"The manifest holds {stores} assertion stores, not one."));
        }

        C2paClaim? claim = null;
        if (claims.Count == 1)
        {
            claim = ReadClaim(data, claims[0].Box, claims[0].Description.Label!, claims[0].Content, uri, status);
        }
        else
        {
            status.Add(claims.Count == 0
                ? new C2paStatus("claim.missing", uri, "The manifest has no claim.")
                : new C2paStatus("claim.multiple", uri, "The manifest has more than one claim."));
        }

        if (signatures == 0 || signature.IsEmpty)
        {
            status.Add(new C2paStatus("claimSignature.missing", uri + "/c2pa.signature", "The manifest has no claim signature."));
        }
        else if (signatures > 1)
        {
            status.Add(new C2paStatus(Malformed, uri, "The manifest has more than one claim signature."));
        }

        C2paManifestKind kind = description.Type == Jumbf.UpdateManifest ? C2paManifestKind.Update : C2paManifestKind.Standard;
        return new C2paManifest(label, kind, compressed, claim, assertions, signature, boxData, status)
        {
            SignatureBoxData = signatureBox,
            DataBoxes = dataBoxes,
        };
    }

    // The payload of the first content box of a type, or empty when there is none.
    private static ReadOnlyMemory<byte> Content(ReadOnlyMemory<byte> data, Box box, int position, uint type)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        while (Jumbf.TryReadBox(bytes, position, box.End, out Box child))
        {
            if (child.Type == type)
            {
                return data[child.PayloadStart..child.End];
            }

            position = child.End;
        }

        return default;
    }

    // Older manifests keep icons and thumbnails in a data box store beside the assertions.
    private bool ReadDataBoxes(ReadOnlyMemory<byte> data, Box box, int position, Dictionary<string, ReadOnlyMemory<byte>> boxes)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        while (position < box.End)
        {
            if (!TryNext(bytes, ref position, box.End, out Box child))
            {
                return false;
            }

            if (child.Type == Jumbf.Superbox && Jumbf.TryReadSuperbox(bytes, child, out JumbfDescription description, out _)
                && description.Label is not null)
            {
                boxes[description.Label] = data[child.PayloadStart..child.End];
            }
        }

        return true;
    }

    private bool ReadAssertions(
        ReadOnlyMemory<byte> data, Box box, int position, string manifestUri, List<C2paAssertion> assertions, List<C2paStatus> status)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        while (position < box.End)
        {
            if (!TryNext(bytes, ref position, box.End, out Box child))
            {
                return false;
            }

            if (child.Type != Jumbf.Superbox)
            {
                continue;
            }

            if (!Jumbf.TryReadSuperbox(bytes, child, out JumbfDescription description, out int content) || description.Label is null)
            {
                return false;
            }

            assertions.Add(ReadAssertion(data, child, description.Label, content, manifestUri, status));
        }

        return true;
    }

    private C2paAssertion ReadAssertion(
        ReadOnlyMemory<byte> data, Box box, string label, int position, string manifestUri, List<C2paStatus> status)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        ReadOnlyMemory<byte> boxData = data[box.PayloadStart..box.End];
        string uri = manifestUri + "/c2pa.assertions/" + label;
        ReadOnlyMemory<byte> payload = default;
        ReadOnlyMemory<byte> fileDescription = default;
        C2paContentType type = C2paContentType.Other;
        while (Jumbf.TryReadBox(bytes, position, box.End, out Box child))
        {
            position = child.End;
            ReadOnlyMemory<byte> content = data[child.PayloadStart..child.End];
            if (child.Type == Jumbf.FileDescription)
            {
                fileDescription = content;
                continue;
            }

            C2paContentType found = child.Type switch
            {
                Jumbf.Cbor => C2paContentType.Cbor,
                Jumbf.Json => C2paContentType.Json,
                Jumbf.BinaryData => C2paContentType.EmbeddedFile,
                Jumbf.UuidContent => C2paContentType.Uuid,
                _ => C2paContentType.Other,
            };
            if (found != C2paContentType.Other && type == C2paContentType.Other)
            {
                type = found;
                payload = content;
            }
        }

        JsonElement value = default;
        if (type == C2paContentType.Cbor)
        {
            if (Cbor.IsWellFormed(payload.Span))
            {
                value = Cbor.ToJson(payload.Span);
            }
            else
            {
                status.Add(new C2paStatus("assertion.cbor.invalid", uri, "The assertion is not well-formed CBOR."));
            }
        }
        else if (type == C2paContentType.Json)
        {
            if (!TryParseJson(payload, out value))
            {
                status.Add(new C2paStatus("assertion.json.invalid", uri, "The assertion is not valid JSON."));
            }
        }

        C2paAssertionContent parts = new(label, type, payload, boxData, value);
        if (type == C2paContentType.EmbeddedFile)
        {
            (string? media, string? name) = ReadFileDescription(fileDescription.Span);
            return new C2paEmbeddedDataAssertion(parts) { MediaType = media, FileName = name };
        }

        C2paAssertion assertion = AssertionDecoder.Decode(parts, _budget);
        if (value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)
            && assertion.Type is "c2pa.actions" or "c2pa.ingredient")
        {
            string code = assertion.Type == "c2pa.actions" ? "assertion.action.malformed" : "assertion.ingredient.malformed";
            status.Add(new C2paStatus(code, uri, "The assertion is not a map."));
        }

        return assertion;
    }

    private static bool TryParseJson(ReadOnlyMemory<byte> utf8, out JsonElement value)
    {
        ReadOnlySpan<byte> text = utf8.Span;
        if (text.StartsWith("\uFEFF"u8))
        {
            text = text[3..];
        }

        try
        {
            Utf8JsonReader reader = new(text, new JsonReaderOptions { MaxDepth = Cbor.MaxDepth });
            value = JsonElement.ParseValue(ref reader);
            if (!reader.Read() && IsText(text))
            {
                return true;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
        }

        value = default;
        return false;
    }

    // The reader takes bytes that are no UTF-8 and escapes of half a surrogate pair; reading such a string as text throws.
    private static bool IsText(ReadOnlySpan<byte> json)
    {
        if (!Utf8.IsValid(json))
        {
            return false;
        }

        Utf8JsonReader reader = new(json, new JsonReaderOptions { MaxDepth = Cbor.MaxDepth });
        while (reader.Read())
        {
            if (reader.ValueIsEscaped)
            {
                reader.GetString();
            }
        }

        return true;
    }

    // The embedded file description box: toggles, the media type, and the file name when bit 0 is set.
    private static (string? MediaType, string? FileName) ReadFileDescription(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
        {
            return (null, null);
        }

        byte toggles = payload[0];
        ReadOnlySpan<byte> rest = payload[1..];
        int end = rest.IndexOf((byte)0);
        if (end < 0)
        {
            return (null, null);
        }

        string media = System.Text.Encoding.UTF8.GetString(rest[..end]);
        string? name = null;
        rest = rest[(end + 1)..];
        if ((toggles & 1) != 0 && rest.IndexOf((byte)0) is int length and >= 0)
        {
            name = System.Text.Encoding.UTF8.GetString(rest[..length]);
        }

        return (media, name);
    }

    private C2paClaim? ReadClaim(
        ReadOnlyMemory<byte> data, Box box, string label, int position, string manifestUri, List<C2paStatus> status)
    {
        string uri = manifestUri + "/" + label;
        ReadOnlyMemory<byte> cbor = Content(data, box, position, Jumbf.Cbor);
        if (cbor.IsEmpty || !Cbor.IsWellFormed(cbor.Span))
        {
            status.Add(new C2paStatus("claim.cbor.invalid", uri, "The claim is not well-formed CBOR."));
            return null;
        }

        JsonElement value = Cbor.ToJson(cbor.Span);
        if (value.ValueKind != JsonValueKind.Object)
        {
            status.Add(new C2paStatus("claim.malformed", uri, "The claim is not a map."));
            return null;
        }

        int version = label == "c2pa.claim.v2" ? 2 : 1;
        List<C2paGenerator> generators = [];
        if (value.TryGetProperty("claim_generator_info", out JsonElement info))
        {
            if (info.ValueKind == JsonValueKind.Object)
            {
                generators.Add(AssertionDecoder.Generator(info));
            }
            else if (info.ValueKind == JsonValueKind.Array)
            {
                _budget.Take(info.GetArrayLength());
                foreach (JsonElement one in info.EnumerateArray())
                {
                    generators.Add(AssertionDecoder.Generator(one));
                }
            }
        }

        List<string> redacted = [];
        foreach (JsonElement item in AssertionDecoder.List(value, "redacted_assertions", _budget))
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                redacted.Add(item.GetString()!);
            }
        }

        C2paClaim claim = new(version, value, cbor)
        {
            InstanceId = AssertionDecoder.Text(value, "instanceID"),
            Title = AssertionDecoder.Text(value, "dc:title"),
            Format = AssertionDecoder.Text(value, "dc:format"),
            ClaimGenerator = AssertionDecoder.Text(value, "claim_generator"),
            GeneratorInfo = generators,
            SignatureUri = AssertionDecoder.Text(value, "signature"),
            Algorithm = AssertionDecoder.Text(value, "alg"),
            SoftBindingAlgorithm = AssertionDecoder.Text(value, "alg_soft"),
            CreatedAssertions = References(value, version == 2 ? "created_assertions" : "assertions"),
            GatheredAssertions = References(value, "gathered_assertions"),
            RedactedAssertions = redacted,
        };

        // 14.6.2 names the fields that must not be absent (an empty list is present); version 1 needs the same parts it had.
        string assertionsField = version == 2 ? "created_assertions" : "assertions";
        string? missing = claim.InstanceId is null ? "instanceID"
            : claim.SignatureUri is null ? "signature"
            : !value.TryGetProperty(assertionsField, out _) ? assertionsField
            : version == 2 && (generators.Count != 1 || info.ValueKind != JsonValueKind.Object) ? "claim_generator_info"
            : version == 2 && generators[0].Name is null ? "claim_generator_info.name"
            : null;
        if (missing is not null)
        {
            status.Add(new C2paStatus("claim.malformed", uri, $"The claim has no {missing}."));
        }

        return claim;
    }

    private C2paHashedUri[] References(JsonElement value, string name)
    {
        List<C2paHashedUri> list = [];
        foreach (JsonElement item in AssertionDecoder.List(value, name, _budget))
        {
            if (AssertionDecoder.HashedUri(item) is C2paHashedUri reference)
            {
                list.Add(reference);
            }
        }

        return CollectionsMarshal.AsSpan(list).ToArray();
    }
}
