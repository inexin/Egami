using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

using Range = Egami.ContentCredentials.ByteHashes.Range;

namespace Egami.ContentCredentials;

/// <summary>
/// The BMFF hash, versions 2 and 3 (C2PA 14.12.2, 16.3.2 and A.5): the whole file less the boxes its exclusions name, each
/// top-level box preceded by its offset, and Merkle trees over fragments or over the blocks of <c>mdat</c>.
/// </summary>
internal sealed class BmffHash
{
    // The c2pa user type of a uuid box (A.5.1).
    private static readonly byte[] UserType = [0xD8, 0xFE, 0xC3, 0xD6, 0x1B, 0x0E, 0x48, 0x3C, 0x92, 0x97, 0x58, 0x28, 0x87, 0x7E, 0xC4, 0x81];

    // A Merkle proof box holds a few hashes; a tree has at most this many leaves here.
    private const long MaxLeaves = 1_000_000;

    // Claim generators write a handful of exclusions, each for a few boxes.
    private const int MaxExclusions = 100;
    private const int MaxExcludedRanges = 1_000_000;
    private const int MaxProofBytes = 65_536;

    private readonly AssetReader _asset;
    private readonly BindingScope _scope;
    private readonly List<BmffBox> _roots;
    private readonly List<Range> _excluded = [];
    private readonly HashSet<long> _wholeRoots = [];
    private long[]? _reach;   // for each exclusion in order, the furthest end of it and those before it
    private bool _additional;

    private BmffHash(AssetReader asset, BindingScope scope)
    {
        _asset = asset;
        _scope = scope;
        _roots = BmffBoxes.Read(asset);
    }

    /// <summary>Checks the hash; see <see cref="ByteHashes.Data"/> for the result.</summary>
    internal static bool? Check(JsonElement value, AssetReader asset, BindingScope scope) => new BmffHash(asset, scope).Run(value);

    private bool? Malformed(string explanation)
    {
        _scope.Add("assertion.bmffHash.malformed", explanation);
        return false;
    }

    private bool? Run(JsonElement value)
    {
        if (HashFields.Entries(value, "exclusions") is not JsonElement[] exclusions)
        {
            return Malformed("The assertion has no list of exclusions.");
        }

        byte[]? whole = HashFields.Bytes(value, "hash");
        JsonElement[]? trees = HashFields.Entries(value, "merkle");
        bool fragmented = _roots.Exists(b => b.Type == "moof");
        if (fragmented && whole is not null && trees is not null)
        {
            return Malformed("A fragmented file has both a hash and Merkle trees.");
        }

        if (exclusions.Length > MaxExclusions)
        {
            return Malformed($"The assertion has more than {MaxExclusions} exclusions.");
        }

        foreach (JsonElement exclusion in exclusions)
        {
            if (!Exclude(exclusion, whole is not null && trees is not null))
            {
                return false;
            }
        }

        if (_additional)
        {
            _scope.Add("assertion.bmffHash.additionalExclusionsPresent", "The hash leaves out more than the required boxes.");
        }

        string? algorithm = AssertionDecoder.Text(value, "alg");
        if (whole is null && trees is null)
        {
            _scope.Add("assertion.bmffHash.mismatch", "The assertion holds neither a hash nor Merkle trees.");
            return false;
        }

        // Merkle trees alone cover the payload of each mdat box, not the boxes that say what it is.
        if (whole is null && !fragmented)
        {
            _scope.Add("assertion.bmffHash.mismatch", "A file that is not fragmented needs a hash of the whole file.");
            return false;
        }

        _excluded.Sort((a, b) => a.Start.CompareTo(b.Start));
        if (whole is not null)
        {
            if (_scope.Algorithm(algorithm) is not HashAlgorithmName hash)
            {
                return false;
            }

            if (!Hash(hash, 0, _asset.Length).AsSpan().SequenceEqual(whole))
            {
                return null;
            }
        }

        if (trees is null)
        {
            return true;
        }

        return fragmented ? Fragments(trees, algorithm) : Blocks(trees, algorithm);
    }

    // One entry of the exclusion list (16.3.2): the boxes of a path that match its conditions, whole or in part.
    private bool Exclude(JsonElement exclusion, bool both)
    {
        if (AssertionDecoder.Text(exclusion, "xpath") is not string path)
        {
            Malformed("An exclusion has no path.");
            return false;
        }

        List<Range> subsets = [];
        if (exclusion.TryGetProperty("subset", out _))
        {
            if (HashFields.Entries(exclusion, "subset") is not JsonElement[] items)
            {
                Malformed("A subset is not a list with an entry.");
                return false;
            }

            for (int i = 0; i < items.Length; i++)
            {
                if (HashFields.Unsigned(items[i], "offset") is not long offset || HashFields.Unsigned(items[i], "length") is not long length
                    || offset > long.MaxValue / 4 || length > long.MaxValue / 4
                    || (subsets.Count > 0 && (subsets[^1].Length == 0 || subsets[^1].End > offset)))
                {
                    Malformed("The subsets of an exclusion are not ordered ranges that do not overlap.");
                    return false;
                }

                subsets.Add(new Range(offset, length));
            }
        }

        _additional |= !Required(exclusion, path, subsets, both);
        foreach (BmffBox box in BmffBoxes.Find(_roots, path))
        {
            if (!Matches(box, exclusion))
            {
                continue;
            }

            if (_excluded.Count + Math.Max(1, subsets.Count) > MaxExcludedRanges)
            {
                Malformed($"The exclusions leave out more than {MaxExcludedRanges} ranges.");
                return false;
            }

            if (subsets.Count == 0)
            {
                _excluded.Add(new Range(box.Offset, box.Size));
                _wholeRoots.Add(box.Offset);
                continue;
            }

            foreach (Range subset in subsets)
            {
                if (subset.Start < box.Size)
                {
                    long length = subset.Length == 0 ? box.Size - subset.Start : Math.Min(subset.Length, box.Size - subset.Start);
                    _excluded.Add(new Range(box.Offset + subset.Start, length));
                }
            }
        }

        return true;
    }

    // The exclusions of A.5.5, and free and skip boxes.
    private static bool Required(JsonElement exclusion, string path, List<Range> subsets, bool both) => path switch
    {
        "/free" or "/skip" or "/mfra" => true,
        "/uuid" => HashFields.Entries(exclusion, "data") is [var one] && HashFields.Unsigned(one, "offset") == 8
            && HashFields.Bytes(one, "value") is byte[] type && type.AsSpan().SequenceEqual(UserType),
        "/mdat" => both && subsets is [{ Start: 16, Length: 0 }],
        _ => false,
    };

    private bool Matches(BmffBox box, JsonElement exclusion)
    {
        if (exclusion.TryGetProperty("length", out _) && HashFields.Unsigned(exclusion, "length") != box.Size)
        {
            return false;
        }

        // Version and flags follow the header of a full box, and the user type of a uuid box.
        bool hasVersion = exclusion.TryGetProperty("version", out _);
        bool hasFlags = exclusion.TryGetProperty("flags", out _);
        if (hasVersion || hasFlags)
        {
            Span<byte> full = stackalloc byte[4];
            long at = box.Offset + box.Header + (box.Type == "uuid" ? 16 : 0);
            if (at + 4 > box.End || !_asset.TryRead(at, full))
            {
                return false;
            }

            if (hasVersion && HashFields.Unsigned(exclusion, "version") != full[0])
            {
                return false;
            }

            if (hasFlags)
            {
                if (HashFields.Bytes(exclusion, "flags") is not [var high, var middle, var low])
                {
                    return false;
                }

                int wanted = (high << 16) | (middle << 8) | low;
                int flags = (full[1] << 16) | (full[2] << 8) | full[3];
                bool exact = !exclusion.TryGetProperty("exact", out JsonElement only) || only.ValueKind != JsonValueKind.False;
                if (exact ? flags != wanted : (flags & wanted) != wanted)
                {
                    return false;
                }
            }
        }

        if (!exclusion.TryGetProperty("data", out _))
        {
            return true;
        }

        if (HashFields.Entries(exclusion, "data") is not JsonElement[] matches)
        {
            return false;
        }

        foreach (JsonElement match in matches)
        {
            if (HashFields.Unsigned(match, "offset") is not long offset || HashFields.Bytes(match, "value") is not byte[] bytes
                || offset > box.Size || bytes.Length > box.Size - offset)
            {
                return false;
            }

            byte[] there = new byte[bytes.Length];
            if (!_asset.TryRead(box.Offset + offset, there) || !there.AsSpan().SequenceEqual(bytes))
            {
                return false;
            }
        }

        return true;
    }

    // The hash of part of the file less the exclusions, with the offset of each top-level box that begins in it and is not
    // wholly left out (16.3.2.2).
    private byte[] Hash(HashAlgorithmName algorithm, long start, long end)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(algorithm);
        // The boxes are in the order of their offsets, so those of the range are found without going through the others.
        List<long> marks = [];
        for (int i = First(_roots.Count, i => _roots[i].Offset >= start); i < _roots.Count && _roots[i].Offset < end; i++)
        {
            if (!_wholeRoots.Contains(_roots[i].Offset))
            {
                marks.Add(_roots[i].Offset);
            }
        }

        int mark = 0;
        long position = start;
        byte[] offset = new byte[8];
        void To(long until)
        {
            while (position < until)
            {
                long next = mark < marks.Count && marks[mark] < until ? marks[mark] : until;
                _asset.Append(hash, position, next - position);
                position = next;
                if (mark < marks.Count && marks[mark] == position)
                {
                    BinaryPrimitives.WriteInt64BigEndian(offset, position);
                    hash.AppendData(offset);
                    mark++;
                }
            }
        }

        if (_reach is null)
        {
            _reach = new long[_excluded.Count];
            for (int i = 0; i < _reach.Length; i++)
            {
                _reach[i] = Math.Max(i == 0 ? 0 : _reach[i - 1], _excluded[i].End);
            }
        }

        // The exclusions before the first that reaches past the start end before it.
        for (int i = First(_excluded.Count, i => _reach[i] > start); i < _excluded.Count; i++)
        {
            Range exclusion = _excluded[i];
            if (exclusion.End <= position)
            {
                continue;
            }

            To(Math.Min(exclusion.Start, end));
            if (exclusion.Start >= end)
            {
                break;
            }

            // A box that is partly left out still states its offset, before the bytes that stay.
            while (mark < marks.Count && marks[mark] < exclusion.End && marks[mark] < end)
            {
                BinaryPrimitives.WriteInt64BigEndian(offset, marks[mark]);
                hash.AppendData(offset);
                mark++;
            }

            position = Math.Max(position, Math.Min(exclusion.End, end));
        }

        To(end);
        return hash.GetHashAndReset();
    }

    // The first index for which a test that only turns from false to true holds, or the count.
    private static int First(int count, Func<int, bool> holds)
    {
        int low = 0, high = count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (holds(middle))
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    private bool? Blocks(JsonElement[] trees, string? enclosing)
    {
        List<BmffBox> media = [.. _roots.Where(b => b.Type == "mdat")];
        if (media.Count != trees.Length)
        {
            return null;
        }

        // The proofs of each tree by the leaf each is for; the first of a leaf counts.
        Dictionary<(long?, long?), Dictionary<long, Proof>> proofs = [];
        foreach (Proof one in Proofs())
        {
            if (!proofs.TryGetValue((one.Unique, one.Local), out Dictionary<long, Proof>? leaves))
            {
                proofs.Add((one.Unique, one.Local), leaves = []);
            }

            leaves.TryAdd(one.Location, one);
        }

        Dictionary<long, JsonElement> byLocal = [];
        foreach (JsonElement one in trees)
        {
            if (HashFields.Unsigned(one, "localId") is long local)
            {
                byLocal.TryAdd(local, one);
            }
        }

        bool matched = true;
        for (int i = 0; i < trees.Length; i++)
        {
            JsonElement tree = byLocal.TryGetValue(i, out JsonElement named) ? named : trees[i];
            if (tree.ValueKind != JsonValueKind.Object)
            {
                return Malformed("A Merkle tree is not a map.");
            }

            if (tree.TryGetProperty("initHash", out _))
            {
                return Malformed("A file that is not fragmented has an initialization hash.");
            }

            if (HashFields.Unsigned(tree, "count") is not long count || count is < 1 or > MaxLeaves
                || HashFields.Entries(tree, "hashes") is not JsonElement[] row)
            {
                return Malformed("A Merkle tree has no usable count and hashes.");
            }

            // The first 16 bytes of an mdat box are hashed with the file (A.5.5); the tree covers the rest.
            long begin = media[i].Offset + Math.Min(16, media[i].Size);
            long size = media[i].End - begin;
            List<Range> blocks = [];
            bool isFixed = tree.TryGetProperty("fixedBlockSize", out _);
            bool isVariable = tree.TryGetProperty("variableBlockSizes", out _);
            if (isFixed && isVariable)
            {
                return Malformed("A Merkle tree has fixed and variable block sizes.");
            }
            else if (isFixed)
            {
                if (HashFields.Unsigned(tree, "fixedBlockSize") is not long block || block < 1 || (size + block - 1) / block > MaxLeaves)
                {
                    return Malformed("The block size is not usable.");
                }

                for (long at = 0; at < size; at += block)
                {
                    blocks.Add(new Range(begin + at, Math.Min(block, size - at)));
                }
            }
            else if (isVariable)
            {
                if (HashFields.Entries(tree, "variableBlockSizes") is not JsonElement[] sizes || sizes.Length != count)
                {
                    return Malformed("The block sizes are not one for each leaf.");
                }

                long at = 0;
                foreach (JsonElement one in sizes)
                {
                    if (one.ValueKind != JsonValueKind.Number || !one.TryGetInt64(out long length) || length < 0 || length > size - at)
                    {
                        return Malformed("The block sizes do not add up to the mdat payload.");
                    }

                    blocks.Add(new Range(begin + at, length));
                    at += length;
                }

                if (at != size)
                {
                    return Malformed("The block sizes do not add up to the mdat payload.");
                }
            }
            else
            {
                blocks.Add(new Range(begin, size));
            }

            if (blocks.Count > count || row.Length > count)
            {
                return Malformed("A Merkle tree holds more leaves than its count says.");
            }

            if (_scope.Algorithm(AssertionDecoder.Text(tree, "alg"), enclosing) is not HashAlgorithmName algorithm)
            {
                return false;
            }

            Dictionary<long, Proof>? own = proofs.GetValueOrDefault((HashFields.Unsigned(tree, "uniqueId"), HashFields.Unsigned(tree, "localId")));
            if (row.Length < count && own is null)
            {
                return Malformed("The tree needs proof boxes that the file does not have.");
            }

            matched &= blocks.Count == count;
            for (int leaf = 0; leaf < blocks.Count; leaf++)
            {
                using IncrementalHash hash = IncrementalHash.CreateHash(algorithm);
                _asset.Append(hash, blocks[leaf].Start, blocks[leaf].Length);
                Proof? proof = row.Length < count ? own!.GetValueOrDefault(leaf) : null;
                matched &= (row.Length == count || proof is not null)
                    && Verify(algorithm, hash.GetHashAndReset(), leaf, count, row, proof?.Hashes ?? []);
            }
        }

        return matched ? true : null;
    }

    // 16.3.2.6: each fragment has a box before its moof that names its tree and leaf, and proves the leaf.
    private bool? Fragments(JsonElement[] trees, string? enclosing)
    {
        List<Proof> proofs = Proofs();
        List<long> starts = [.. _roots.Where(b => b.Type == "moof").Select(b => b.Offset)];
        if (proofs.Count == 0)
        {
            return Malformed("A fragmented file has no proof boxes.");
        }

        Dictionary<(long?, long?), long> seen = [];
        Dictionary<HashAlgorithmName, byte[]> initialization = [];
        bool matched = true;
        foreach (JsonElement tree in trees)
        {
            if (HashFields.Bytes(tree, "initHash") is not byte[] initial)
            {
                return null;
            }

            if (_scope.Algorithm(AssertionDecoder.Text(tree, "alg"), enclosing) is not HashAlgorithmName algorithm)
            {
                return false;
            }

            if (!initialization.TryGetValue(algorithm, out byte[]? hashed))
            {
                initialization.Add(algorithm, hashed = Hash(algorithm, 0, starts[0]));
            }

            matched &= hashed.AsSpan().SequenceEqual(initial);
        }

        Dictionary<(long?, long?), JsonElement> named = [];
        foreach (JsonElement tree in trees)
        {
            named.TryAdd((HashFields.Unsigned(tree, "uniqueId"), HashFields.Unsigned(tree, "localId")), tree);
        }

        // Each tree's count and row, read once however many fragments it has.
        Dictionary<(long?, long?), (long? Count, JsonElement[]? Row)> read = [];
        int next = 0;

        for (int i = 0; i < starts.Count; i++)
        {
            long previous = i == 0 ? 0 : starts[i - 1];
            // The proofs are in file order: the last before this moof is the one, if it is after the one before.
            while (next < proofs.Count && proofs[next].At < starts[i])
            {
                next++;
            }

            if (next == 0 || proofs[next - 1].At <= previous || proofs[next - 1] is not Proof proof)
            {
                return Malformed("A fragment has no proof box.");
            }

            if (!named.TryGetValue((proof.Unique, proof.Local), out JsonElement tree) || tree.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!read.TryGetValue((proof.Unique, proof.Local), out (long? Count, JsonElement[]? Row) held))
            {
                read.Add((proof.Unique, proof.Local), held = (HashFields.Unsigned(tree, "count"), HashFields.Entries(tree, "hashes")));
            }

            if (held.Count is not long count || count is < 1 or > MaxLeaves || held.Row is not JsonElement[] row || row.Length > count)
            {
                return Malformed("A Merkle tree has no usable count and hashes.");
            }

            long expected = seen.GetValueOrDefault((proof.Unique, proof.Local));
            seen[(proof.Unique, proof.Local)] = expected + 1;
            HashAlgorithmName algorithm = _scope.Algorithm(AssertionDecoder.Text(tree, "alg"), enclosing)!.Value;
            long end = i + 1 < starts.Count ? starts[i + 1] : _asset.Length;
            matched &= proof.Location == expected && Verify(algorithm, Hash(algorithm, starts[i], end), proof.Location, count, row, proof.Hashes);
        }

        // Fewer fragments than a tree's count: content is missing.
        matched &= trees.All(t => seen.GetValueOrDefault((HashFields.Unsigned(t, "uniqueId"), HashFields.Unsigned(t, "localId")))
            == (HashFields.Unsigned(t, "count") ?? -1));
        return matched ? true : null;
    }

    private sealed record Proof(long At, long? Unique, long? Local, long Location, byte[][] Hashes);

    // The auxiliary uuid boxes with box_purpose "merkle" (A.5.3).
    private List<Proof> Proofs()
    {
        List<Proof> proofs = [];
        Span<byte> head = stackalloc byte[27];
        foreach (BmffBox box in _roots)
        {
            if (box.Type != "uuid" || !_asset.TryRead(box.Offset + box.Header, head) || !head[..16].SequenceEqual(UserType)
                || !head[20..].SequenceEqual("merkle\0"u8))
            {
                continue;
            }

            long start = box.Offset + box.Header + 27;
            byte[] bytes = new byte[Math.Clamp(box.End - start, 0, MaxProofBytes)];
            if (!_asset.TryRead(start, bytes))
            {
                continue;
            }

            // Padding follows the map.
            if (!Cbor.TryGetLength(bytes, out int length))
            {
                continue;
            }

            JsonElement map = Cbor.ToJson(bytes.AsSpan(0, length));
            if (HashFields.Unsigned(map, "location") is not long location)
            {
                continue;
            }

            byte[][] hashes = [];
            if (HashFields.Entries(map, "hashes") is JsonElement[] items)
            {
                hashes = [.. items.Select(h => h.ValueKind == JsonValueKind.String && h.TryGetBytesFromBase64(out byte[]? one) ? one : [])];
            }

            proofs.Add(new Proof(box.Offset, HashFields.Unsigned(map, "uniqueId"), HashFields.Unsigned(map, "localId"), location, hashes));
        }

        return proofs;
    }

    // A tree whose last node without a pair moves up unchanged; the row may be any layer of it.
    private static bool Verify(HashAlgorithmName algorithm, byte[] hash, long location, long count, JsonElement[] row, byte[][] proof)
    {
        if (location < 0 || location >= count)
        {
            return false;
        }

        long index = location;
        int used = 0;
        for (long layer = count; layer != row.Length; layer = (layer + 1) / 2)
        {
            if (layer < row.Length || layer == 1)
            {
                return false;
            }

            bool right = index % 2 == 1;
            if (right || index + 1 < layer)
            {
                if (used == proof.Length)
                {
                    return false;
                }

                byte[] other = proof[used++];
                hash = CryptographicOperations.HashData(algorithm, right ? [.. other, .. hash] : [.. hash, .. other]);
            }

            index /= 2;
        }

        return row[(int)index].ValueKind == JsonValueKind.String && row[(int)index].TryGetBytesFromBase64(out byte[]? expected)
            && hash.AsSpan().SequenceEqual(expected);
    }
}
