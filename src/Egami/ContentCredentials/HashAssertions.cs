using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>What a hard binding assertion is checked with: where its codes go and the algorithm its claim names.</summary>
internal sealed class BindingScope(string uri, string? claimAlgorithm, List<C2paStatus> status)
{
    internal string? ClaimAlgorithm { get; } = claimAlgorithm;

    internal void Add(string code, string explanation) => status.Add(new C2paStatus(code, uri, explanation));

    // 14.4: the nearest identifier, else the claim's; only the allowed list of 12.1.
    internal HashAlgorithmName? Algorithm(string? own, string? enclosing = null)
    {
        HashAlgorithmName? hash = (own ?? enclosing ?? ClaimAlgorithm) switch
        {
            "sha256" => HashAlgorithmName.SHA256,
            "sha384" => HashAlgorithmName.SHA384,
            "sha512" => HashAlgorithmName.SHA512,
            _ => null,
        };
        if (hash is null)
        {
            Add("algorithm.unsupported", "No hash algorithm that C2PA allows is named.");
        }

        return hash;
    }
}

/// <summary>Reads the fields of hash assertions from their JSON form, where byte strings are Base64 text.</summary>
internal static class HashFields
{
    internal static byte[]? Bytes(JsonElement map, string name)
    {
        if (map.ValueKind != JsonValueKind.Object || !map.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        byte[] bytes = new byte[(value.GetString()!.Length / 4 * 3) + 3];
        return Convert.TryFromBase64String(value.GetString()!, bytes, out int written) ? bytes[..written] : null;
    }

    internal static long? Unsigned(JsonElement map, string name) =>
        map.ValueKind == JsonValueKind.Object && map.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) && number >= 0
            ? number
            : null;

    internal static JsonElement[]? Entries(JsonElement map, string name) =>
        map.ValueKind == JsonValueKind.Object && map.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
        && value.GetArrayLength() > 0
            ? [.. value.EnumerateArray()]
            : null;
}

/// <summary>The data hash and the general box hash (C2PA 14.12.1 and 14.12.3).</summary>
internal static class ByteHashes
{
    /// <summary>A range of the asset.</summary>
    internal readonly record struct Range(long Start, long Length)
    {
        internal long End => Start + Length;
    }

    /// <summary>
    /// Checks a data hash and returns whether the content matched; a mismatch that another part assertion may still answer is
    /// not recorded, so that the caller can.
    /// </summary>
    /// <param name="value">The assertion.</param>
    /// <param name="asset">The asset.</param>
    /// <param name="store">The ranges that carry the manifest store.</param>
    /// <param name="padding">
    /// The headers of free boxes, which an exclusion may take in beside the store; their content must then be zero.
    /// </param>
    /// <param name="updated">Whether update manifests have grown the store since the hash was made.</param>
    /// <param name="exactLength">Whether the exclusion of the store must be exactly its length (JPEG).</param>
    /// <param name="scope">Where the codes go.</param>
    internal static bool? Data(
        JsonElement value, AssetReader asset, IReadOnlyList<(long Offset, long Length)> store, IReadOnlyList<Range> padding,
        bool updated, bool exactLength, BindingScope scope)
    {
        List<Range> exclusions = [];
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("exclusions", out JsonElement list))
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                scope.Add("assertion.dataHash.malformed", "The exclusions are not a list.");
                return false;
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (HashFields.Unsigned(item, "start") is not long start || HashFields.Unsigned(item, "length") is not long length
                    || length > long.MaxValue - start || (exclusions.Count > 0 && exclusions[^1].End > start))
                {
                    scope.Add("assertion.dataHash.malformed", "The exclusions are not ordered ranges that do not overlap.");
                    return false;
                }

                exclusions.Add(new Range(start, length));
            }
        }

        List<Range> carried = Merge(store);
        if (updated && carried.Count > 0)
        {
            Range main = carried.MaxBy(r => r.Length);
            long shift = 0;
            for (int i = 0; i < exclusions.Count; i++)
            {
                Range one = exclusions[i];
                if (shift == 0 && one.Start == main.Start)
                {
                    exclusions[i] = one with { Length = main.Length };
                    shift = main.Length - one.Length;
                }
                else if (shift != 0)
                {
                    exclusions[i] = one with { Start = Math.Max(0, one.Start + shift) };
                }
            }
        }

        if (scope.Algorithm(AssertionDecoder.Text(value, "alg")) is not HashAlgorithmName algorithm)
        {
            return false;
        }

        if (HashFields.Bytes(value, "hash") is not byte[] expected)
        {
            scope.Add("assertion.dataHash.mismatch", "The data hash assertion has no hash.");
            return false;
        }

        bool additional = false;
        Range? largest = carried.Count > 0 ? carried.MaxBy(r => r.Length) : null;
        foreach (Range exclusion in exclusions)
        {
            if (!asset.Fits(exclusion.Start, exclusion.Length))
            {
                return null;
            }

            List<Range> inside = [.. carried.Where(c => c.Start < exclusion.End && exclusion.Start < c.End)];
            // 14.12.1.1: anything but the store and its padding is reported, TIFF's count field of the store among it.
            additional |= inside.Count == 0 || (inside.Count == 1 && inside[0] != largest);
            if (inside.Count > 0 && !OnlyStore(asset, exclusion, inside, padding, exactLength))
            {
                scope.Add("assertion.dataHash.mismatch", "The exclusion of the manifest store takes in other data.");
                return false;
            }
        }

        if (additional)
        {
            scope.Add("assertion.dataHash.additionalExclusionsPresent", "The hash leaves out more than the manifest store.");
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(algorithm);
        long position = 0;
        foreach (Range exclusion in exclusions)
        {
            if (!asset.Append(hash, position, exclusion.Start - position))
            {
                return null;
            }

            position = exclusion.End;
        }

        return asset.Append(hash, position, asset.Length - position) && hash.GetHashAndReset().AsSpan().SequenceEqual(expected) ? true : null;
    }

    private static List<Range> Merge(IReadOnlyList<(long Offset, long Length)> ranges)
    {
        List<Range> merged = [];
        foreach ((long offset, long length) in ranges.OrderBy(r => r.Offset))
        {
            if (merged.Count > 0 && merged[^1].End >= offset)
            {
                merged[^1] = merged[^1] with { Length = Math.Max(merged[^1].End, offset + length) - merged[^1].Start };
            }
            else
            {
                merged.Add(new Range(offset, length));
            }
        }

        return merged;
    }

    private static bool OnlyStore(AssetReader asset, Range exclusion, List<Range> store, IReadOnlyList<Range> padding, bool exactLength)
    {
        if (exactLength)
        {
            return store.Count == 1 && exclusion == store[0];
        }

        long position = exclusion.Start;
        foreach (Range allowed in store.Concat(Overlapping(padding, exclusion)).OrderBy(r => r.Start))
        {
            if (allowed.Start > position && !asset.IsZero(position, allowed.Start - position))
            {
                return false;
            }

            position = Math.Max(position, allowed.End);
        }

        return position >= exclusion.End || asset.IsZero(position, exclusion.End - position);
    }

    // The ranges that overlap one, of ranges in order that do not overlap each other.
    private static IEnumerable<Range> Overlapping(IReadOnlyList<Range> ranges, Range other)
    {
        int low = 0, high = ranges.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (ranges[middle].End <= other.Start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int i = low; i < ranges.Count && ranges[i].Start < other.End; i++)
        {
            yield return ranges[i];
        }
    }

    /// <summary>Checks a general box hash; see <see cref="Data"/> for the result.</summary>
    internal static bool? Boxes(JsonElement value, AssetReader asset, List<AssetBox>? found, bool wholeAsset, BindingScope scope)
    {
        if (HashFields.Entries(value, "boxes") is not JsonElement[] entries)
        {
            scope.Add("assertion.boxesHash.malformed", "The box hash assertion lists no boxes.");
            return false;
        }

        if (found is null)
        {
            return null;
        }

        List<AssetBox> boxes = [.. found];
        long covered = boxes.Count > 0 ? boxes.Max(b => b.End) : 0;

        // A part has no c2pa.after box, so its boxes must reach its end.
        if (!wholeAsset && asset.Length > covered)
        {
            return null;
        }

        if (wholeAsset && asset.Length > covered)
        {
            boxes.Add(new AssetBox(AssetBoxes.After, covered, asset.Length - covered));
        }

        List<string[]> names = [];
        foreach (JsonElement entry in entries)
        {
            JsonElement[] listed = [.. AssertionDecoder.Array(entry, "names")];
            if (listed.Length == 0 || listed.Any(n => n.ValueKind != JsonValueKind.String)
                || (listed.Length > 1 && listed.Any(n => n.GetString() == AssetBoxes.Store)))
            {
                scope.Add("assertion.boxesHash.malformed", "A box hash entry has no usable list of names.");
                return false;
            }

            names.Add([.. listed.Select(n => n.GetString()!)]);
        }

        // A box more often in the file than in the list is one the hash does not cover; anything else out of place is a change.
        Dictionary<string, int> counts = new(StringComparer.Ordinal);
        foreach (string name in names.SelectMany(n => n))
        {
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        foreach (AssetBox box in boxes)
        {
            counts[box.Name] = counts.GetValueOrDefault(box.Name) - 1;
            if (counts[box.Name] < 0)
            {
                scope.Add("assertion.boxesHash.unknownBox", $"The file has a box {box.Name} that the hash does not list.");
                return false;
            }
        }

        bool matched = true;
        bool additional = false;
        bool hasStore = boxes.Exists(b => b.Name == AssetBoxes.Store);
        int at = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            JsonElement entry = entries[i];

            // A file whose store is elsewhere has no box of that name.
            if (names[i] is [AssetBoxes.Store] && !hasStore)
            {
                continue;
            }

            int first = at;
            foreach (string name in names[i])
            {
                if (at >= boxes.Count || boxes[at].Name != name)
                {
                    scope.Add("assertion.boxesHash.mismatch", "The boxes are not in the order the hash lists them.");
                    return false;
                }

                at++;
            }

            bool excluded = entry.TryGetProperty("excluded", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
            if (names[i] is [AssetBoxes.Store] || excluded)
            {
                additional |= names[i] is not [AssetBoxes.Store];
                continue;
            }

            List<Range> exclusions = [];
            if (entry.TryGetProperty("exclusions", out JsonElement list))
            {
                if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                {
                    scope.Add("assertion.boxesHash.malformed", "The exclusions are not a list with an entry.");
                    return false;
                }

                foreach (JsonElement item in list.EnumerateArray())
                {
                    long? index = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("boxIndex", out _)
                        ? HashFields.Unsigned(item, "boxIndex")
                        : names[i].Length == 1 ? 0 : null;
                    if (HashFields.Unsigned(item, "start") is not long start || HashFields.Unsigned(item, "length") is not long length
                        || index is not long box || box >= names[i].Length || length > long.MaxValue / 2 || start > long.MaxValue / 2)
                    {
                        scope.Add("assertion.boxesHash.malformed", "An exclusion does not name a range of a box of its entry.");
                        return false;
                    }

                    AssetBox inside = boxes[first + (int)box];
                    Range range = new(inside.Start + start, length);
                    if (exclusions.Count > 0 && exclusions[^1].End > range.Start)
                    {
                        scope.Add("assertion.boxesHash.malformed", "The exclusions are not ordered ranges that do not overlap.");
                        return false;
                    }

                    // Only asset metadata, and never a box's header, may be left out (16.3.3.1, 14.12.3).
                    if (start + length > inside.Length || inside.Skip == 0 || start < inside.Skip)
                    {
                        scope.Add("assertion.boxesHash.mismatch", "An exclusion leaves out data that a box hash may not.");
                        return false;
                    }

                    exclusions.Add(range);
                }

                additional = true;
            }

            if (scope.Algorithm(AssertionDecoder.Text(entry, "alg"), AssertionDecoder.Text(value, "alg")) is not HashAlgorithmName algorithm)
            {
                return false;
            }

            using IncrementalHash hash = IncrementalHash.CreateHash(algorithm);
            long position = boxes[first].Start;
            bool read = true;
            foreach (Range exclusion in exclusions)
            {
                read = read && asset.Append(hash, position, exclusion.Start - position);
                position = exclusion.End;
            }

            matched &= read && asset.Append(hash, position, boxes[at - 1].End - position)
                && HashFields.Bytes(entry, "hash") is byte[] expected && hash.GetHashAndReset().AsSpan().SequenceEqual(expected);
        }

        if (at != boxes.Count)
        {
            scope.Add("assertion.boxesHash.mismatch", "The hash does not list every box of the file.");
            return false;
        }

        if (additional)
        {
            scope.Add("assertion.boxesHash.additionalExclusionsPresent", "The hash leaves out more than the manifest store.");
        }

        return matched ? true : null;
    }
}
