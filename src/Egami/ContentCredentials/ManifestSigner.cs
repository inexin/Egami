using System.Security.Cryptography;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>A file used as an ingredient, with what checking its Content Credentials found.</summary>
internal sealed class IngredientInput
{
    internal required C2paIngredient Source { get; init; }

    internal required C2paVerification? Verification { get; init; }

    internal string? MediaType { get; init; }

    /// <summary>Gets the identifier the ingredient's XMP gives it (9.3), when it has no manifest.</summary>
    internal string? InstanceId { get; init; }
}

/// <summary>What the signing of a file needs, gathered before the engine starts.</summary>
internal sealed class SigningRequest
{
    internal required Stream Source { get; init; }

    internal required long Start { get; init; }

    internal required long Length { get; init; }

    /// <summary>Where the store goes in the file, or <see langword="null"/> for a sidecar.</summary>
    internal required StoreEmbedding? Layout { get; init; }

    /// <summary>What checking the file's own Content Credentials found, or <see langword="null"/> when it has none.</summary>
    internal required C2paVerification? Parent { get; init; }

    internal string? ParentFormat { get; init; }

    internal string? ParentName { get; init; }

    /// <summary>Gets the identifier of the parent, from its XMP (9.3), when it holds no manifest.</summary>
    internal string? ParentInstanceId { get; init; }

    /// <summary>Gets the identifier of the signed asset, from its XMP (10.2.2), when it is not one that holds Content Credentials.</summary>
    internal string? InstanceId { get; init; }

    internal required IReadOnlyList<IngredientInput> Ingredients { get; init; }

    internal required C2paManifestBuilder Builder { get; init; }

    internal required C2paSigner Signer { get; init; }

    internal required C2paSigningOptions Options { get; init; }

    internal required WarningList Warnings { get; init; }

    internal required DateTimeOffset Time { get; init; }

    /// <summary>Gets whether the manifest is an update manifest (C2PA 11.3.3): no hard binding, the file's own credentials as its parent.</summary>
    internal bool Update { get; init; }

    /// <summary>Gets the length the store of an update has to have so that the file's bytes stay where they are, or 0 for any.</summary>
    internal int TargetLength { get; init; }

    /// <summary>
    /// Gets whether the store of an update is written as a box of its own after the file's (A.5.2), so that it holds the update manifest
    /// and the manifests of an earlier update box (<see cref="UpdateLabels"/>), and not the manifests of the store it adds to.
    /// </summary>
    internal bool UpdateBox { get; init; }

    /// <summary>Gets the labels of the manifests an update box the file has holds, which the new update box holds again.</summary>
    internal IReadOnlyCollection<string> UpdateLabels { get; init; } = [];

    /// <summary>Gets the boxes of the update box that is written again which it has to keep (11.5.3.4).</summary>
    internal IReadOnlyList<ReadOnlyMemory<byte>> UpdateKeptBoxes { get; init; } = [];

    /// <summary>Gets a JPEG of the signed file for the claim thumbnail, or <see langword="null"/> for none.</summary>
    internal byte[]? ClaimThumbnail { get; init; }

    /// <summary>Gets a JPEG of the parent for the ingredient thumbnail, or <see langword="null"/> for none.</summary>
    internal byte[]? ParentThumbnail { get; init; }
}

/// <summary>
/// Builds a manifest store with a new manifest that is signed (C2PA 11.7): everything is laid out with the signature's room
/// reserved, so that the length of the store, where the hard binding leaves it out and the hash of the rest of the file are
/// known before the claim is signed, and the signature then fills the room it has reserved.
/// </summary>
internal sealed class ManifestSigner
{
    private const string SpecVersion = "2.5.0";
    private const string ActionsLabel = "c2pa.actions.v2";
    private const string IngredientLabel = "c2pa.ingredient.v3";
    private const int PlaceholderStore = 64; // any store is longer; only the number of ranges matters
    private const string ThumbnailClaimLabel = "c2pa.thumbnail.claim";
    private const string ThumbnailIngredientLabel = "c2pa.thumbnail.ingredient";
    private const string DataHashLabel = "c2pa.hash.data";
    private const string BmffHashLabel = "c2pa.hash.bmff.v3";
    private const int PlaceholderPad = 16;
    private const int DefaultSlack = 1024;
    private const int TimeStampSlack = 10 * 1024; // a time stamp token with the authority's certificates takes a few kilobytes

    private readonly SigningRequest _request;
    private readonly List<(string Label, byte[] Box)> _assertions = [];
    private readonly List<byte[]> _copied = [];
    private readonly Dictionary<string, byte[]> _copiedByLabel = new(StringComparer.Ordinal);
    private readonly Dictionary<C2paManifest, (string Label, byte[] Box)> _placed = [];
    private readonly Dictionary<string, List<C2paManifest>> _owners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _redactions = new(StringComparer.Ordinal);
    private byte[]? _wholeHash;
    private byte[]? _layoutHash;
    private int _layoutHashFor = -1;
    private readonly long? _issuedAt;
    private readonly byte[] _protected;
    private int _relabelled;
    private int _room;
    private byte[] _entries = [];
    private int _entryCount;

    internal ManifestSigner(SigningRequest request)
    {
        _request = request;
        ManifestLabel = "urn:c2pa:" + Guid.NewGuid().ToString("D");
        _issuedAt = request.Options.ClaimedTime ? request.Time.ToUnixTimeSeconds() : null;
        _protected = CoseWriter.Protected(request.Signer.CoseNumber, request.Signer.Chain, _issuedAt);
        _room = request.Update ? 0 : Math.Max(request.Options.UpdateRoom, 0);
        BuildAssertions();
        WarnOfCredential();
    }

    /// <summary>Gets the label of the new manifest.</summary>
    internal string ManifestLabel { get; }

    /// <summary>Gets the length of the store the last layout made.</summary>
    internal int StoreLength { get; private set; }

    /// <summary>Gets the end of the signing certificate's validity, which a signature without a time stamp stops verifying at.</summary>
    internal DateTimeOffset SignerExpires => Certificate.TryRead(_request.Signer.Chain[0].ToArray())!.NotAfter;

    /// <summary>Gets whether the signature carries revocation values (<c>rVals</c>).</summary>
    internal bool HasRevocation => _entryCount > 0;

    /// <summary>
    /// Sets the OCSP responses to staple in the unprotected header <c>rVals</c> (13.5.2), known before the claim is signed. They
    /// take room in the signature structure, so this is called before the first layout; an empty list takes them out again.
    /// </summary>
    internal void SetRevocation(IReadOnlyList<byte[]> responses)
    {
        if (responses.Count == 0)
        {
            _entries = [];
            _entryCount = 0;
            return;
        }

        CborMap values = new();
        values.Add("ocspVals", responses.Select(r => (object)r).ToArray());
        _entries = CoseWriter.Entry("rVals", values);
        _entryCount = 1;
    }

    /// <summary>Returns the number of bytes to reserve for the signature when the options leave it open.</summary>
    internal int DefaultReserve() =>
        CoseWriter.UnpaddedSize(_protected.Length, _request.Signer.SignatureSize, _entries.Length)
        + (_request.Options.TimeStampUrl is null ? 0 : TimeStampSlack) + DefaultSlack;

    /// <summary>Lays out the store with <paramref name="reserve"/> bytes for the signature and returns what is to be signed.</summary>
    internal Attempt Layout(int reserve)
    {
        SigningRequest request = _request;
        if (request.Update)
        {
            return LayoutUpdate(reserve);
        }

        int unpadded = CoseWriter.UnpaddedSize(_protected.Length, request.Signer.SignatureSize, _entries.Length);
        int extra = CoseWriter.Extra(Math.Max(reserve - unpadded, 0));
        int signatureSize = unpadded + extra;

        // The hard binding is the one thing whose size depends on the store's: its length goes in as a number, so its box is
        // laid out with the longest form of the numbers and filled up again with padding (11.7.4). A BMFF hash has the same size
        // whatever the store's length is, and only its value depends on it.
        StoreEmbedding? layout = request.Layout;
        string label = layout is { IsBmff: true } ? BmffHashLabel : DataHashLabel;
        byte[] placeholderHash = new byte[32];
        byte[] cborWide = layout is { IsBmff: true }
            ? BmffHashCbor(placeholderHash)
            : DataHashCbor(layout?.Exclusions(PlaceholderStore), layout is null ? WholeHash() : placeholderHash, wide: true, target: 0, layout?.SourceLength ?? 0);
        byte[] hashBox0 = JumbfWriter.CborAssertion(label, cborWide);
        int target = cborWide.Length;

        byte[] zeroSignature = JumbfWriter.Super(Jumbf.Signature, "c2pa.signature", JumbfWriter.CborBox(new byte[signatureSize]));
        List<(string Label, byte[] Box)> placeholder = [.. _assertions, (label, hashBox0)];
        byte[] claim0 = ClaimBox(placeholder);
        byte[] store0 = Store(placeholder, claim0, zeroSignature);
        int storeLength = store0.Length;

        byte[] hashBox;
        if (layout is not null)
        {
            byte[] hash = FileHash(layout, storeLength);
            byte[] cbor = layout.IsBmff
                ? BmffHashCbor(hash)
                : DataHashCbor(layout.Exclusions(storeLength), hash, wide: false, target, layout.SourceLength);
            hashBox = JumbfWriter.CborAssertion(label, cbor);
            if (hashBox.Length != hashBox0.Length)
            {
                throw new InvalidOperationException("The hard binding could not be fitted to the room reserved for it.");
            }
        }
        else
        {
            hashBox = hashBox0;
        }

        List<(string Label, byte[] Box)> final = [.. _assertions, (label, hashBox)];
        byte[] claim = ClaimBox(final);
        StoreLength = storeLength;
        return new Attempt(this, final, claim, storeLength, signatureSize, extra, unpadded);
    }

    // An update manifest has no hard binding to lay out. Its store has to be as long as the one it replaces, so that nothing the
    // file's own hard binding covers moves: what is left over is padded with a free box, or with the signature's own padding.
    private Attempt LayoutUpdate(int reserve)
    {
        SigningRequest request = _request;
        int unpadded = CoseWriter.UnpaddedSize(_protected.Length, request.Signer.SignatureSize, _entries.Length);
        for (int step = 0; ; step++)
        {
            int extra = CoseWriter.Extra(Math.Max(reserve - unpadded, 0) + step);
            int signatureSize = unpadded + extra;
            _room = 0;
            byte[] zeroSignature = JumbfWriter.Super(Jumbf.Signature, "c2pa.signature", JumbfWriter.CborBox(new byte[signatureSize]));
            byte[] claim = ClaimBox(_assertions);
            int length = Store(_assertions, claim, zeroSignature).Length;
            int target = request.TargetLength;
            if (target <= 0 || length == target)
            {
                StoreLength = length;
                return new Attempt(this, _assertions, claim, length, signatureSize, extra, unpadded);
            }

            if (length > target)
            {
                throw new InvalidOperationException(
                    $"The update manifest does not fit in the {target} bytes of the credentials it adds to ({length} are needed), so the bytes that the file's hard binding covers would move. Sign with C2paSigningOptions.UpdateRoom to leave room, or sign a new standard manifest instead.");
            }

            if (target - length >= 8)
            {
                _room = target - length;
                StoreLength = target;
                return new Attempt(this, _assertions, claim, target, signatureSize, extra, unpadded);
            }

            if (step > 32)
            {
                throw new InvalidOperationException("The update manifest could not be padded to the length of the store it replaces.");
            }
        }
    }

    internal sealed class Attempt
    {
        private readonly ManifestSigner _owner;
        private readonly List<(string Label, byte[] Box)> _assertions;
        private readonly byte[] _claimBox;
        private readonly int _storeLength;
        private readonly int _signatureSize;
        private readonly int _extra;
        private readonly int _unpadded;

        internal Attempt(
            ManifestSigner owner, List<(string Label, byte[] Box)> assertions, byte[] claimBox, int storeLength, int signatureSize,
            int extra, int unpadded)
        {
            _owner = owner;
            _assertions = assertions;
            _claimBox = claimBox;
            _storeLength = storeLength;
            _signatureSize = signatureSize;
            _extra = extra;
            _unpadded = unpadded;
            ToBeSigned = CoseWriter.ToBeSigned(owner._protected, claimBox.AsSpan(ClaimPayloadStart(claimBox)));
        }

        /// <summary>Gets the bytes the signature covers.</summary>
        internal byte[] ToBeSigned { get; }

        /// <summary>Gets the length of the store when this attempt succeeds.</summary>
        internal int StoreLength => _storeLength;

        /// <summary>
        /// Returns what a time stamp of <paramref name="signature"/> is over (C2PA 10.3.2.5.3): the ToBeSigned value with the
        /// context <c>CounterSignature</c> and the signature field, head included, as its payload.
        /// </summary>
        internal byte[] ToBeTimeStamped(byte[] signature)
        {
            CborWriter encoded = new();
            encoded.WriteBytes(signature);
            return CoseWriter.ToBeSigned(_owner._protected, encoded.Written, "CounterSignature");
        }

        /// <summary>
        /// Completes the store with the signature and returns it, or returns <see langword="null"/> and the room to reserve when
        /// the signature does not fit the room that was reserved (it is then signed again). <paramref name="stamp"/> is the
        /// unprotected header entry of the time stamp (see <see cref="TimeStampEntry"/>), when there is one.
        /// </summary>
        internal byte[]? Finish(byte[] signature, ReadOnlySpan<byte> stamp, out int retryReserve)
        {
            retryReserve = 0;
            int unpadded = CoseWriter.UnpaddedSize(_owner._protected.Length, signature.Length, _owner._entries.Length + stamp.Length);
            int extra = _signatureSize - unpadded;
            if (extra < 0 || (extra != 0 && CoseWriter.PadLength(extra) < 0))
            {
                retryReserve = extra < 0 ? unpadded + DefaultSlack : _signatureSize + 1;
                return null;
            }

            if (!_owner._request.Signer.AcceptsSignatureLength(signature.Length))
            {
                throw new InvalidOperationException($"The signer returned {signature.Length} bytes, which {_owner._request.Signer.Algorithm} does not sign with: ECDSA signatures are the two integers r and s side by side, not a DER sequence.");
            }

            _owner.CheckSignature(ToBeSigned, signature);
            byte[] entries = [.. _owner._entries, .. stamp];
            byte[] cose = CoseWriter.Sign1(_owner._protected, entries, _owner._entryCount + (stamp.IsEmpty ? 0 : 1), extra, signature);
            byte[] box = JumbfWriter.Super(Jumbf.Signature, "c2pa.signature", JumbfWriter.CborBox(cose));
            byte[] store = _owner.Store(_assertions, _claimBox, box);
            if (store.Length != _storeLength)
            {
                throw new InvalidOperationException("The manifest store changed its size while it was being signed.");
            }

            return store;
        }
    }

    /// <summary>Returns the unprotected header entry <c>sigTst2</c> for a time stamp token (C2PA 10.3.2.5.4).</summary>
    internal static byte[] TimeStampEntry(byte[] token)
    {
        CborMap holder = new();
        holder.Add("val", token);
        CborMap container = new();
        container.Add("tstTokens", new object[] { holder });
        return CoseWriter.Entry("sigTst2", container);
    }

    private static int ClaimPayloadStart(byte[] claimBox)
    {
        // The claim's CBOR is the payload of the one cbor box after the description box.
        int description = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(claimBox.AsSpan(8));
        return 8 + description + 8;
    }

    // The hash of the signed file less what the hard binding leaves out.
    private byte[] FileHash(StoreEmbedding layout, int storeLength)
    {
        if (_layoutHash is not null && (!layout.HashDependsOnStoreLength || _layoutHashFor == storeLength))
        {
            return _layoutHash;
        }

        _layoutHashFor = storeLength;
        return _layoutHash = layout.Hash(_request.Source, _request.Start, storeLength);
    }

    // The hash of the whole file, for a sidecar.
    private byte[] WholeHash()
    {
        if (_wholeHash is not null)
        {
            return _wholeHash;
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            _request.Source.Position = _request.Start;
            long left = _request.Length;
            while (left > 0)
            {
                int read = _request.Source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (read <= 0)
                {
                    throw new EndOfStreamException("The file ended while it was being signed.");
                }

                hash.AppendData(buffer.AsSpan(0, read));
                left -= read;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }

        return _wholeHash = hash.GetHashAndReset();
    }

    // The BMFF hash (16.3.2, A.5.5): the c2pa box, which is left out whole, and the boxes of a fragmented file's index.
    private static byte[] BmffHashCbor(byte[] hash)
    {
        CborMap box = new();
        box.Add("xpath", "/uuid");
        CborMap type = new();
        type.Add("offset", 8);
        type.Add("value", C2paUserType);
        box.Add("data", new object[] { type });
        CborMap index = new();
        index.Add("xpath", "/mfra");
        CborMap map = new();
        map.Add("exclusions", new object[] { box, index });
        map.Add("hash", hash);
        return CborWriter.Encode(map);
    }

    internal static readonly byte[] C2paUserType = [0xD8, 0xFE, 0xC3, 0xD6, 0x1B, 0x0E, 0x48, 0x3C, 0x92, 0x97, 0x58, 0x28, 0x87, 0x7E, 0xC4, 0x81];

    // The hard binding as CBOR. With wide numbers it is as long as it can get; filled up to a target length it is as long as that.
    private static byte[] DataHashCbor(List<(long Start, long Length)>? exclusions, byte[] hash, bool wide, int target, long sourceLength)
    {
        CborMap map = new();
        if (exclusions is not null)
        {
            int startWidth = sourceLength > 0xF000_0000L ? 8 : 4;
            List<object> ranges = [];
            foreach ((long start, long length) in exclusions)
            {
                CborMap range = new();
                range.Add("start", wide ? new WideNumber((ulong)start, startWidth) : (object)start);
                range.Add("length", wide ? new WideNumber((ulong)length, 4) : (object)length);
                ranges.Add(range);
            }

            map.Add("exclusions", ranges.ToArray());
        }

        map.Add("hash", hash);
        if (exclusions is null)
        {
            map.Add("pad", Array.Empty<byte>());
            return CborWriter.Encode(map);
        }

        if (wide)
        {
            map.Add("pad", new byte[PlaceholderPad]);
            return CborWriter.Encode(map);
        }

        // Fill up to the length the wide form had, with pad and where a length cannot be filled with one string alone, pad2 (11.7.4).
        map.Add("pad", Array.Empty<byte>());
        int need = target - CborWriter.Encode(map).Length + 1; // what the pad's own byte string may take up
        int pad = CoseWriter.Fill(need);
        if (pad >= 0)
        {
            map = Replace(map, "pad", new byte[pad]);
            return CborWriter.Encode(map);
        }

        for (int second = 0; second < 300; second++)
        {
            int rest = need - 5 - CborWriter.BytesSize(second);
            pad = rest > 0 ? CoseWriter.Fill(rest) : -1;
            if (pad >= 0)
            {
                map = Replace(map, "pad", new byte[pad]);
                map.Add("pad2", new byte[second]);
                return CborWriter.Encode(map);
            }
        }

        throw new InvalidOperationException("The hard binding could not be padded to the room reserved for it.");
    }

    private static CborMap Replace(CborMap map, string key, object? value)
    {
        CborMap result = new();
        foreach ((object k, object? v) in map.Entries)
        {
            result.Add(k, k is string text && text == key ? value : v);
        }

        return result;
    }

    // The claim (C2PA 10.3, claim v2) as the box a manifest holds.
    private byte[] ClaimBox(List<(string Label, byte[] Box)> assertions)
    {
        C2paManifestBuilder builder = _request.Builder;
        CborMap map = new();
        map.Add("instanceID", _request.InstanceId ?? "xmp:iid:" + Guid.NewGuid().ToString("D"));
        map.Add("claim_generator_info", GeneratorInfo(builder.Generator ?? EgamiGenerator(), required: true));
        map.Add("signature", "self#jumbf=c2pa.signature");
        map.Add("created_assertions", assertions.Select(a => HashedUri("self#jumbf=c2pa.assertions/" + a.Label, JumbfWriter.Content(a.Box).Span)).ToArray());
        map.Add("alg", "sha256");
        if (builder.Title is { Length: > 0 } title)
        {
            map.Add("dc:title", title);
        }

        return JumbfWriter.Super(Jumbf.Claim, "c2pa.claim.v2", JumbfWriter.CborBox(CborWriter.Encode(map)));
    }

    private byte[] Store(List<(string Label, byte[] Box)> assertions, byte[] claim, byte[] signature)
    {
        byte[] assertionStore = JumbfWriter.Super(Jumbf.AssertionStore, "c2pa.assertions", [.. assertions.Select(a => (ReadOnlyMemory<byte>)a.Box)]);
        byte[] manifest = JumbfWriter.Super(_request.Update ? Jumbf.UpdateManifest : Jumbf.StandardManifest, ManifestLabel, assertionStore, claim, signature);
        // 11.5.3.4: the boxes that have to be maintained go with the manifests copied from their store. Those of the file's own
        // store stay there when an update box is written.
        IEnumerable<ReadOnlyMemory<byte>> before = _copied.Select(c => (ReadOnlyMemory<byte>)c)
            .Concat(_request.UpdateBox ? _request.UpdateKeptBoxes : _request.Parent?.Store.KeptBoxes ?? []);
        ReadOnlyMemory<byte>[] parts = _room >= 8
            ? [.. before, manifest, JumbfWriter.Box(Jumbf.Free, new byte[_room - 8])]
            : [.. before, manifest];
        return JumbfWriter.Super(Jumbf.Store, "c2pa", parts);
    }

    private static C2paGenerator EgamiGenerator() => new()
    {
        Name = "Egami",
        Version = typeof(ManifestSigner).Assembly.GetName().Version?.ToString(3),
    };

    private static CborMap GeneratorInfo(C2paGenerator generator, bool required)
    {
        if (required && string.IsNullOrEmpty(generator.Name))
        {
            throw new ArgumentException("The claim generator needs a name.", nameof(generator));
        }

        CborMap map = new();
        map.Add("name", generator.Name ?? "");
        if (generator.Version is not null)
        {
            map.Add("version", generator.Version);
        }

        if (generator.OperatingSystem is not null)
        {
            map.Add("operating_system", generator.OperatingSystem);
        }

        if (required)
        {
            map.Add("specVersion", generator.SpecVersion ?? SpecVersion);
        }
        else if (generator.SpecVersion is not null)
        {
            map.Add("specVersion", generator.SpecVersion);
        }

        return map;
    }

    private static CborMap HashedUri(string url, ReadOnlySpan<byte> content)
    {
        CborMap map = new();
        map.Add("url", url);
        map.Add("hash", SHA256.HashData(content));
        return map;
    }

    // ---- assertions ----------------------------------------------------------------------------------------------------------

    private void BuildAssertions()
    {
        SigningRequest request = _request;
        C2paManifestBuilder builder = request.Builder;
        if (request.Update)
        {
            CheckUpdate();
        }

        bool created = builder.DigitalSourceType is not null;
        if (created && request.Parent is not null)
        {
            throw new InvalidOperationException("The file holds Content Credentials, so it is not a new creation: leave out the digital source type.");
        }

        if (request.Parent is { } parent && request.Parent.Store.Manifests.Count == 0 && parent.Store.Location == C2paStoreLocation.Embedded)
        {
            throw new CorruptDataException("C2PA", 0, "The file's Content Credentials cannot be read, so they cannot be kept: " + string.Join(' ', parent.Store.Status.Select(s => s.Explanation)));
        }

        List<(string Label, byte[] Box)> ingredients = [];
        List<(string Label, byte[] Box, C2paIngredient? Source)> components = [];
        int count = 0;

        string NextIngredientLabel() => count++ == 0 ? IngredientLabel : IngredientLabel + "__" + (count - 1);

        // The manifests of every ingredient are copied first: which of two that differ by redaction is kept is settled by then, and
        // the ingredient assertions hash what the store finally holds.
        if (!created && request.Parent is { Store.Manifests.Count: > 0 } parentCheck)
        {
            Place(parentCheck.Store);
        }

        foreach (IngredientInput input in request.Ingredients)
        {
            if (input.Verification is { Store.Manifests.Count: > 0 } check)
            {
                Place(check.Store);
            }
        }

        (string Label, byte[] Box)? parentIngredient = null;
        (string Label, byte[] Box)? parentThumbnail = null;
        if (!created)
        {
            string label = NextIngredientLabel();
            if (request.ParentThumbnail is { } picture)
            {
                parentThumbnail = (ThumbnailIngredientLabel, JumbfWriter.EmbeddedAssertion(ThumbnailIngredientLabel, "image/jpeg", picture));
            }

            byte[] cbor = IngredientCbor(
                builder.ParentTitle ?? request.ParentName, request.ParentFormat, "parentOf", request.Parent, parentThumbnail, request.ParentInstanceId);
            parentIngredient = (label, JumbfWriter.CborAssertion(label, cbor));
            ingredients.Add(parentIngredient.Value);
        }

        Dictionary<C2paIngredient, string> labels = [];
        foreach (IngredientInput input in request.Ingredients)
        {
            string label = NextIngredientLabel();
            string relationship = input.Source.Relationship == C2paRelationship.InputTo ? "inputTo" : "componentOf";
            byte[] cbor = IngredientCbor(input.Source.Title, input.MediaType, relationship, input.Verification, null, input.InstanceId);
            byte[] box = JumbfWriter.CborAssertion(label, cbor);
            ingredients.Add((label, box));
            labels[input.Source] = label;
            components.Add((label, box, input.Source));
        }

        // The actions: what opened or created the asset, then what the caller did, then the placing of components nobody mentioned.
        List<object> actions = [];
        if (created)
        {
            CborMap first = new();
            first.Add("action", C2paActionName.Created);
            first.Add("digitalSourceType", builder.DigitalSourceType);
            actions.Add(first);
        }
        else
        {
            CborMap first = new();
            first.Add("action", C2paActionName.Opened);
            CborMap parameters = new();
            parameters.Add("ingredients", new object[] { HashedUri("self#jumbf=c2pa.assertions/" + parentIngredient!.Value.Label, JumbfWriter.Content(parentIngredient.Value.Box).Span) });
            first.Add("parameters", parameters);
            actions.Add(first);
        }

        // 16.5.3: a component is placed by a c2pa.placed action, and no other action stands for that. 16.4.1.4.8: a c2pa.placed
        // action names the ingredients it places, so one the caller left bare places the components no other placed action names.
        HashSet<C2paIngredient> placed = [.. builder.Actions.Where(a => a.Action == C2paActionName.Placed).SelectMany(a => a.Ingredients)];
        List<C2paIngredient> unplaced = [.. components.Select(c => c.Source!).Where(s => s.Relationship == C2paRelationship.ComponentOf && !placed.Contains(s))];
        foreach (C2paActionEntry action in builder.Actions)
        {
            if (action.Action is C2paActionName.Created or C2paActionName.Opened)
            {
                throw new ArgumentException($"\"{action.Action}\" is added by Egami: say what the file is with the digital source type or its Content Credentials.");
            }

            IList<C2paIngredient> listed = action.Ingredients;
            if (action.Action == C2paActionName.Placed && listed.Count == 0
                && action.Parameters?.ContainsKey("ingredients") != true && action.Parameters?.ContainsKey("ingredient") != true)
            {
                if (unplaced.Count == 0)
                {
                    throw new ArgumentException("A \"c2pa.placed\" action names the ingredients it places (C2paActionEntry.Ingredients), and there are no component ingredients left for it.");
                }

                listed = [.. unplaced];
                unplaced.Clear();
            }

            actions.Add(ActionMap(action, listed.Select(i => (i, labels[i], components.First(c => c.Source == i).Box)).ToList()));
        }

        foreach ((string label, byte[] box, C2paIngredient? source) in components)
        {
            if (source!.Relationship == C2paRelationship.ComponentOf && unplaced.Contains(source))
            {
                CborMap place = new();
                place.Add("action", C2paActionName.Placed);
                CborMap parameters = new();
                parameters.Add("ingredients", new object[] { HashedUri("self#jumbf=c2pa.assertions/" + label, JumbfWriter.Content(box).Span) });
                place.Add("parameters", parameters);
                actions.Add(place);
            }
        }

        CborMap assertion = new();
        assertion.Add("actions", actions.ToArray());
        assertion.Add("allActionsIncluded", builder.AllActionsIncluded || builder.Actions.Count == 0);
        _assertions.Add((ActionsLabel, JumbfWriter.CborAssertion(ActionsLabel, CborWriter.Encode(assertion))));
        _assertions.AddRange(ingredients);
        if (parentThumbnail is { } thumbnail)
        {
            _assertions.Add(thumbnail);
        }

        if (request.ClaimThumbnail is { } claimPicture)
        {
            _assertions.Add((ThumbnailClaimLabel, JumbfWriter.EmbeddedAssertion(ThumbnailClaimLabel, "image/jpeg", claimPicture)));
        }

        HashSet<string> used = [.. _assertions.Select(a => a.Label), DataHashLabel, BmffHashLabel];
        foreach ((string label, bool isJson, byte[] data) in builder.CustomAssertions)
        {
            string unique = label;
            for (int i = 1; !used.Add(unique); i++)
            {
                unique = label + "__" + i;
            }

            _assertions.Add((unique, isJson ? JumbfWriter.JsonAssertion(unique, data) : JumbfWriter.CborAssertion(unique, data)));
        }
    }

    private static CborMap ActionMap(C2paActionEntry action, List<(C2paIngredient Ingredient, string Label, byte[] Box)> ingredients)
    {
        CborMap map = new();
        map.Add("action", action.Action);
        if (action.When is { } when)
        {
            map.Add("when", when.ToUniversalTime());
        }

        if (action.SoftwareAgent is { } agent)
        {
            map.Add("softwareAgent", GeneratorInfo(agent, required: false));
        }

        if (action.Description is not null)
        {
            map.Add("description", action.Description);
        }

        if (action.DigitalSourceType is not null)
        {
            map.Add("digitalSourceType", action.DigitalSourceType);
        }

        if (action.Reason is not null)
        {
            map.Add("reason", action.Reason);
        }

        if (action.Parameters is { Count: > 0 } || ingredients.Count > 0)
        {
            CborMap parameters = new();
            foreach (KeyValuePair<string, object?> pair in action.Parameters ?? new Dictionary<string, object?>())
            {
                if (pair.Key == "ingredients" && ingredients.Count > 0)
                {
                    throw new ArgumentException("An action's parameters name no ingredients when the action lists them.");
                }

                parameters.Add(pair.Key, pair.Value);
            }

            if (ingredients.Count > 0)
            {
                parameters.Add("ingredients", ingredients.Select(i => (object)HashedUri("self#jumbf=c2pa.assertions/" + i.Label, JumbfWriter.Content(i.Box).Span)).ToArray());
            }

            map.Add("parameters", parameters);
        }

        return map;
    }

    // An ingredient assertion (16.5.13): the file, how it relates to the new asset and, when it holds Content Credentials, what
    // checking them found, with its manifests copied into the new store.
    private byte[] IngredientCbor(
        string? title, string? format, string relationship, C2paVerification? verification, (string Label, byte[] Box)? thumbnail,
        string? instanceId)
    {
        CborMap map = new();
        if (title is not null)
        {
            map.Add("dc:title", title);
        }

        if (format is not null)
        {
            map.Add("dc:format", format);
        }

        map.Add("relationship", relationship);
        if (instanceId is not null)
        {
            map.Add("instanceID", instanceId);
        }

        // 16.5.13 and 16.6.1.1.2: the thumbnail is referenced by the ingredient and is one of its related assertions.
        if (thumbnail is { } picture)
        {
            CborMap reference = HashedUri("self#jumbf=c2pa.assertions/" + picture.Label, JumbfWriter.Content(picture.Box).Span);
            map.Add("thumbnail", reference);
            map.Add("relatedAssertions", new object[] { reference });
        }

        if (verification is null)
        {
            return CborWriter.Encode(map);
        }

        // A manifest that took another label in the new store is named by it in what is recorded about it.
        Dictionary<string, string> renamed = [];
        foreach (C2paManifest manifest in verification.Store.Manifests)
        {
            if (_placed.TryGetValue(manifest, out (string Label, byte[] Box) placed) && placed.Label != manifest.Label)
            {
                renamed[manifest.Label] = placed.Label;
            }
        }

        CborMap results = new();
        results.Add("activeManifest", StatusMap(verification.Status, renamed));
        if (verification.IngredientDeltas.Count > 0)
        {
            results.Add("ingredientDeltas", verification.IngredientDeltas.Select(d =>
            {
                CborMap delta = new();
                delta.Add("ingredientAssertionURI", Renamed(d.AssertionUri, renamed)!);
                delta.Add("validationDeltas", StatusMap(d.Status, renamed));
                return (object)delta;
            }).ToArray());
        }

        results.Add("specVersion", SpecVersion);
        map.Add("validationResults", results);

        if (verification.Store.Manifests.Count > 0 && verification.Store.ActiveManifest is { } active)
        {
            Place(verification.Store);
            (string label, byte[] box) = _placed[active];
            map.Add("activeManifest", HashedUri("self#jumbf=/c2pa/" + label, JumbfWriter.Content(box).Span));
            if (!active.SignatureBoxData.IsEmpty)
            {
                map.Add("claimSignature", HashedUri("self#jumbf=/c2pa/" + label + "/c2pa.signature", active.SignatureBoxData.Span));
            }
        }

        return CborWriter.Encode(map);
    }

    // The URI with the label of a manifest that was relabeled replaced by its new one.
    private static string? Renamed(string? uri, Dictionary<string, string> renamed)
    {
        const string prefix = "self#jumbf=/c2pa/";
        if (renamed.Count == 0 || uri is null || !uri.StartsWith(prefix, StringComparison.Ordinal))
        {
            return uri;
        }

        int end = uri.IndexOf('/', prefix.Length);
        string label = end < 0 ? uri[prefix.Length..] : uri[prefix.Length..end];
        return renamed.TryGetValue(label, out string? changed) ? prefix + changed + (end < 0 ? "" : uri[end..]) : uri;
    }

    private static CborMap StatusMap(IEnumerable<C2paStatus> statuses, Dictionary<string, string> renamed)
    {
        List<object> success = [];
        List<object> informational = [];
        List<object> failure = [];
        HashSet<(string, string?)> seen = [];
        foreach (C2paStatus status in statuses)
        {
            string? uri = Renamed(status.Uri, renamed);
            if (!seen.Add((status.Code, uri)))
            {
                continue;
            }

            CborMap item = new();
            item.Add("code", status.Code);
            if (uri is not null)
            {
                item.Add("url", uri);
            }

            if (status.Explanation.Length > 0)
            {
                item.Add("explanation", status.Explanation);
            }

            (status.Kind switch
            {
                C2paStatusKind.Success => success,
                C2paStatusKind.Informational => informational,
                _ => failure,
            }).Add(item);
        }

        CborMap map = new();
        map.Add("success", success.ToArray());
        map.Add("informational", informational.ToArray());
        map.Add("failure", failure.ToArray());
        return map;
    }

    // 11.3.3: what an update manifest may hold. The file's own credentials are its one ingredient, so there is nothing else to record.
    private void CheckUpdate()
    {
        SigningRequest request = _request;
        C2paManifestBuilder builder = request.Builder;
        if (request.Parent is not { Store.Manifests.Count: > 0 })
        {
            throw new InvalidOperationException("The file holds no Content Credentials to add an update manifest to.");
        }

        if (builder.DigitalSourceType is not null || request.Ingredients.Count > 0)
        {
            throw new ArgumentException("An update manifest has the file's own credentials as its one ingredient and records no new creation or ingredient (C2PA 11.3.3).");
        }

        foreach (C2paActionEntry action in builder.Actions)
        {
            if (action.Action is not (C2paActionName.EditedMetadata or C2paActionName.Published or C2paActionName.Redacted))
            {
                throw new ArgumentException($"An update manifest may only say \"{C2paActionName.EditedMetadata}\", \"{C2paActionName.Published}\" or \"{C2paActionName.Redacted}\" (and Egami adds \"{C2paActionName.Opened}\"), not \"{action.Action}\", which would change the content (C2PA 11.3.3).");
            }
        }

        foreach ((string label, _, _) in builder.CustomAssertions)
        {
            if (label.StartsWith("c2pa.hash.", StringComparison.Ordinal) || label.StartsWith("c2pa.thumbnail", StringComparison.Ordinal))
            {
                throw new ArgumentException($"An update manifest may not hold the assertion \"{label}\", a content binding or a thumbnail (C2PA 11.3.3).");
            }
        }
    }

    // ---- manifests copied ----------------------------------------------------------------------------------------------------

    // Copies the manifests of a store into the new one (16.5.13.1). A manifest the new store holds already is not copied again; one
    // that differs only by redaction is kept, replaced or cut down to the union of the redactions; a label already taken by a
    // different manifest gets a new one (9.2).
    private void Place(C2paManifestStore store)
    {
        HashSet<string>? redactions = null;
        foreach (C2paManifest manifest in store.Manifests)
        {
            if (_placed.ContainsKey(manifest))
            {
                continue;
            }

            redactions ??= RedactionsOf(store);
            byte[] box = JumbfWriter.Box(Jumbf.Superbox, manifest.Data);
            if (_request.UpdateBox)
            {
                // The manifests of the file's own store stay where they are; those of its update box are written again.
                _placed[manifest] = (manifest.Label, box);
                if (_request.UpdateLabels.Contains(manifest.Label))
                {
                    _copiedByLabel[manifest.Label] = box;
                    _copied.Add(box);
                }

                Own(manifest.Label, manifest, redactions);
                continue;
            }

            string label = manifest.Label;
            if (_copiedByLabel.TryGetValue(label, out byte[]? existing))
            {
                byte[]? kept = existing.AsSpan().SequenceEqual(box) ? existing
                    : manifest.IsCompressed ? null : Reconcile(label, existing, box, redactions);
                if (kept is not null)
                {
                    if (!ReferenceEquals(kept, existing))
                    {
                        _copied[_copied.IndexOf(existing)] = kept;
                        _copiedByLabel[label] = kept;
                        foreach (C2paManifest owner in _owners[label])
                        {
                            _placed[owner] = (label, kept);
                        }
                    }

                    _placed[manifest] = (label, kept);
                    Own(label, manifest, redactions);
                    continue;
                }

                if (manifest.IsCompressed)
                {
                    throw new InvalidOperationException($"Two different manifests are labeled {label} and one is compressed, so it cannot be relabeled.");
                }

                do
                {
                    label = Relabel(manifest.Label, ++_relabelled);
                }
                while (_copiedByLabel.ContainsKey(label));
                box = Relabeled(box, label);
            }

            _copiedByLabel[label] = box;
            _copied.Add(box);
            _placed[manifest] = (label, box);
            Own(label, manifest, redactions);
        }
    }

    private void Own(string label, C2paManifest manifest, HashSet<string> redactions)
    {
        if (!_owners.TryGetValue(label, out List<C2paManifest>? owners))
        {
            _owners[label] = owners = [];
            _redactions[label] = [];
        }

        owners.Add(manifest);
        _redactions[label].UnionWith(redactions);
    }

    // The URIs of the assertions the manifests of a store redact.
    private static HashSet<string> RedactionsOf(C2paManifestStore store)
    {
        HashSet<string> urls = new(StringComparer.Ordinal);
        foreach (C2paManifest manifest in store.Manifests)
        {
            foreach (string redacted in manifest.Claim?.RedactedAssertions ?? [])
            {
                urls.Add(ManifestValidator.Absolute(manifest, redacted));
            }
        }

        return urls;
    }

    private sealed record BoxPart(byte[] Bytes, byte[]? Description, List<(string Label, byte[] Box)>? Assertions);

    // The boxes inside a manifest box, with the assertions of the assertion store told apart; null when it cannot be read.
    private static List<BoxPart>? Split(byte[] box)
    {
        ReadOnlySpan<byte> all = box;
        List<BoxPart> parts = [];
        int position = 8;
        while (position < box.Length)
        {
            if (!Jumbf.TryReadBox(all, position, box.Length, out Box child))
            {
                return null;
            }

            byte[] bytes = box[child.Start..child.End];
            if (child.Type == Jumbf.Superbox && Jumbf.TryReadSuperbox(all, child, out JumbfDescription description, out int content)
                && description.Type == Jumbf.AssertionStore)
            {
                List<(string Label, byte[] Box)> assertions = [];
                for (int at = content; at < child.End;)
                {
                    if (!Jumbf.TryReadBox(all, at, child.End, out Box assertion)
                        || !Jumbf.TryReadSuperbox(all, assertion, out JumbfDescription named, out _) || named.Label is null)
                    {
                        return null;
                    }

                    assertions.Add((named.Label, box[assertion.Start..assertion.End]));
                    at = assertion.End;
                }

                parts.Add(new BoxPart(bytes, box[child.PayloadStart..content], assertions));
            }
            else
            {
                parts.Add(new BoxPart(bytes, null, null));
            }

            position = child.End;
        }

        return parts;
    }

    // 16.5.13.1 step 2.1.2.1: when two manifests of one label differ only by assertions that were redacted, returns the manifest to
    // keep under the label: the one already there when the redactions were applied to it, the incoming one when they were applied
    // to that, and when each has redactions the other lacks, the one there cut down to the union of both. Returns null when the
    // difference is not redaction (the incoming manifest then gets a label of its own).
    private byte[]? Reconcile(string label, byte[] existing, byte[] incoming, HashSet<string> incomingRedactions)
    {
        if (Split(existing) is not { } have || Split(incoming) is not { } added || have.Count != added.Count)
        {
            return null;
        }

        int store = -1;
        for (int i = 0; i < have.Count; i++)
        {
            if ((have[i].Assertions is null) != (added[i].Assertions is null))
            {
                return null;
            }

            if (have[i].Assertions is null)
            {
                if (!have[i].Bytes.AsSpan().SequenceEqual(added[i].Bytes))
                {
                    return null;
                }
            }
            else if (store >= 0 || !have[i].Description.AsSpan().SequenceEqual(added[i].Description))
            {
                return null;
            }
            else
            {
                store = i;
            }
        }

        if (store < 0)
        {
            return null;
        }

        Dictionary<string, byte[]> there = [];
        Dictionary<string, byte[]> coming = [];
        foreach ((string name, byte[] bytes) in have[store].Assertions!)
        {
            if (!there.TryAdd(name, bytes))
            {
                return null;
            }
        }

        foreach ((string name, byte[] bytes) in added[store].Assertions!)
        {
            if (!coming.TryAdd(name, bytes) || (there.TryGetValue(name, out byte[]? other) && !other.AsSpan().SequenceEqual(bytes)))
            {
                return null;
            }
        }

        List<string> redactedThere = [.. coming.Keys.Where(k => !there.ContainsKey(k))];
        List<string> redactedComing = [.. there.Keys.Where(k => !coming.ContainsKey(k))];
        string Uri(string name) => "self#jumbf=/c2pa/" + label + "/c2pa.assertions/" + name;
        if (redactedThere.Count + redactedComing.Count == 0
            || !redactedThere.All(n => _redactions[label].Contains(Uri(n))) || !redactedComing.All(n => incomingRedactions.Contains(Uri(n))))
        {
            return null;
        }

        if (redactedComing.Count == 0)
        {
            return existing;
        }

        if (redactedThere.Count == 0)
        {
            return incoming;
        }

        ReadOnlyMemory<byte>[] remaining =
        [
            have[store].Description!,
            .. have[store].Assertions!.Where(a => !redactedComing.Contains(a.Label)).Select(a => (ReadOnlyMemory<byte>)a.Box),
        ];
        ReadOnlyMemory<byte>[] parts = [.. have.Select((p, i) => (ReadOnlyMemory<byte>)(i == store ? JumbfWriter.Box(Jumbf.Superbox, remaining) : p.Bytes))];
        return JumbfWriter.Box(Jumbf.Superbox, parts);
    }

    // 9.2: the generator part is kept (or made empty), then ":", the count and "_1" for a conflict.
    internal static string Relabel(string label, int count)
    {
        const string prefix = "urn:c2pa:";
        if (!label.StartsWith(prefix, StringComparison.Ordinal))
        {
            return $"{label}::{count}_1";
        }

        string[] parts = label[prefix.Length..].Split(':');
        string generator = parts.Length > 1 ? parts[1] : "";
        return $"{prefix}{parts[0]}:{generator}:{count}_1";
    }

    // The manifest box with the label in its description box replaced; nothing else in it changes.
    internal static byte[] Relabeled(byte[] box, string label)
    {
        // The boxes may give their lengths in 8 bytes or as running to the end.
        if (!Jumbf.TryReadBox(box, 0, box.Length, out Box manifest) || !Jumbf.TryReadBox(box, manifest.PayloadStart, manifest.End, out Box jumd))
        {
            throw new CorruptDataException("C2PA", 0, "A manifest box has no description box.");
        }

        ReadOnlySpan<byte> payload = box.AsSpan(jumd.PayloadStart, jumd.End - jumd.PayloadStart);
        int end = 17;
        while (end < payload.Length && payload[end] != 0)
        {
            end++;
        }

        byte[] text = Encoding.UTF8.GetBytes(label);
        byte[] changed = new byte[17 + text.Length + (payload.Length - end)];
        payload[..17].CopyTo(changed);
        text.CopyTo(changed, 17);
        payload[end..].CopyTo(changed.AsSpan(17 + text.Length));
        byte[] newDescription = JumbfWriter.Box(Jumbf.Description, changed);
        return JumbfWriter.Box(Jumbf.Superbox, newDescription, box.AsMemory(jumd.End, manifest.End - jumd.End));
    }

    // ---- checks --------------------------------------------------------------------------------------------------------------

    // 12.3.5: a credential that would not verify is a reason to say so, not to refuse: the signer may know better.
    private void WarnOfCredential()
    {
        SigningRequest request = _request;
        IReadOnlyList<ReadOnlyMemory<byte>> chain = request.Signer.Chain;
        Certificate leaf = Certificate.TryRead(chain[0].ToArray())!;
        List<string> problems = [];
        if (CertificateProfile.CheckEndEntity(leaf, CertificatePurpose.ClaimSigning) is string end)
        {
            problems.Add(end);
        }

        for (int i = 1; i < chain.Count; i++)
        {
            if (Certificate.TryRead(chain[i].ToArray()) is { } authority && CertificateProfile.CheckAuthority(authority) is string text)
            {
                problems.Add(text);
            }
        }

        DateTimeOffset time = request.Time;
        foreach (ReadOnlyMemory<byte> data in chain)
        {
            Certificate certificate = Certificate.TryRead(data.ToArray())!;
            if (time < certificate.NotBefore || time > certificate.NotAfter)
            {
                problems.Add($"The certificate of {certificate.Subject} is not valid on {time:yyyy-MM-dd}.");
            }
        }

        if (problems.Count > 0)
        {
            request.Warnings.Add("Signing.CredentialInvalid", "The signing credential does not meet the C2PA certificate profile, so validators may reject the signature: " + string.Join(' ', problems));
        }

        if (request.Options.TimeStampUrl is null)
        {
            WarnOfNoTimeStamp();
        }

        if (request.Parent is { } parent && !parent.IsAssetValid)
        {
            request.Warnings.Add("Signing.ParentInvalid", "The file's own Content Credentials do not verify; what was found is recorded in the new manifest.");
        }
    }

    /// <summary>Warns that the signature has no time stamp and stops verifying when the signing certificate expires (14.8.2).</summary>
    internal void WarnOfNoTimeStamp() => _request.Warnings.Add(
        "Signing.NoTimeStamp",
        $"The signature has no time stamp from a time stamping authority, so it stops verifying once the signing certificate expires on {SignerExpires:yyyy-MM-dd}.");

    // A signature that does not verify with the first certificate means the key is not the certificate's.
    private void CheckSignature(byte[] toBeSigned, byte[] signature)
    {
        Certificate leaf = Certificate.TryRead(_request.Signer.Chain[0].ToArray())!;
        if (CoseAlgorithm.Find(_request.Signer.CoseNumber) is not { } algorithm || !algorithm.Verify(leaf, toBeSigned, signature))
        {
            throw new InvalidOperationException("The signature does not verify with the first certificate of the chain: the key does not belong to the certificate, or the signer returned the wrong signature format.");
        }
    }
}

/// <summary>An unsigned integer written with a fixed number of bytes, as the placeholder of a number that is shortened later.</summary>
internal sealed record WideNumber(ulong Value, int Width);
