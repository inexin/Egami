using System.Buffers.Binary;
using System.Text;

using Egami.Metadata;

namespace Egami.Formats.Png;

/// <summary>
/// Rewrites a PNG's or APNG's metadata chunks (PNG third edition). Every other chunk, the image data and animation frames among
/// them, is copied byte for byte.
/// </summary>
internal sealed class PngRewrite : RangeRewrite
{
    private const uint ContentCredentials = 0x63614258; // caBX

    private readonly List<Chunk> _chunks;
    private readonly long _end;

    private PngRewrite(EgamiInput input, RasterMetadata metadata, Dictionary<long, PngChunkRole> roles)
        : base(input, metadata)
    {
        (_chunks, _end) = Walk(roles);
    }

    /// <summary>One chunk: where it is, its length with its header and CRC, and the metadata the reader took from it.</summary>
    private readonly record struct Chunk(uint Type, long Offset, long Length, PngChunkRole Role);

    internal static PngRewrite Open(EgamiInput input, ReaderOptions options)
    {
        // The reader says what each chunk gave, so an edit sees what a load sees.
        Dictionary<long, PngChunkRole> roles = [];
        RasterMetadata metadata = PngReader.ReadWithRoles(input, options, roles);
        return new PngRewrite(input, metadata, roles);
    }

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        bool Has(MetadataBlocks block) => (changed & block) != 0;

        // An edit can change Metadata in place, so EXIF left out of the edit comes from the file's own chunk.
        ExifData? exif = Has(MetadataBlocks.Exif) ? target.Exif : FileExif();
        bool rewriteExif = Has(MetadataBlocks.Exif);
        if (Has(MetadataBlocks.Resolution) && exif is not null && HasResolution(exif))
        {
            exif = exif.Copy();
            SetExifResolution(exif, target.Resolution);
            rewriteExif = true;
        }

        ReadOnlyMemory<byte> xmp = Has(MetadataBlocks.Xmp) ? target.Xmp : default;
        ReadOnlyMemory<byte> iptc = Has(MetadataBlocks.Iptc) ? target.IptcBytes : default;

        // What replaces a chunk in its place (an empty list drops it), and what is new: after IHDR, or just before the image data.
        Dictionary<int, List<Part>> replaced = [];
        List<Part> afterHeader = [];
        List<Part> beforeData = [];
        int data = _chunks.FindIndex(c => c.Type == PngChunkType.Idat);
        int palette = _chunks.FindIndex(c => c.Type == PngChunkType.Plte);

        // Drops the chunks of a block and puts the new one in the first's place, if that place is still a lawful one.
        void Replace(Predicate<Chunk> which, List<Part> block, int latest, List<Part> otherwise)
        {
            bool placed = false;
            for (int i = 0; i < _chunks.Count; i++)
            {
                if (!which(_chunks[i]))
                {
                    continue;
                }

                if (!placed && (latest < 0 || i < latest))
                {
                    replaced[i] = block;
                    placed = true;
                }
                else
                {
                    replaced[i] = [];
                }
            }

            if (!placed)
            {
                otherwise.AddRange(block);
            }
        }

        if (rewriteExif)
        {
            ReadOnlyMemory<byte> tiff = MetadataSnapshot.ExifBytes(exif);
            Replace(
                c => c.Type == PngChunkType.Exif || c.Role.Block == MetadataBlocks.Exif || IsProfile(c.Role.Text, MetadataBlocks.Exif),
                tiff.IsEmpty ? [] : NewChunk(PngChunkType.Exif, default, tiff),
                data,
                beforeData);
        }

        if (Has(MetadataBlocks.Icc))
        {
            ReadOnlyMemory<byte> profile = target.IccProfile;
            List<Part> block = [];
            if (!profile.IsEmpty)
            {
                string? name = (Metadata.FormatDetails as PngDetails)?.IccProfileName;
                block = NewChunk(PngChunkType.Iccp, default, PngWriter.IccData(name, profile.Span));
                if (_chunks.Exists(c => c.Type == PngChunkType.Cicp))
                {
                    warnings.Add("Metadata.IccOverridden", "The file has a cICP chunk, which readers use instead of an ICC profile.");
                }
            }

            // A save keeps the curve in the profile, so a haTM chunk would only go on saying what the curve was.
            if (target.Hdr?.AdaptiveToneMap is null || Colors.IccToneMap.Read(profile.Span) is not null)
            {
                Replace(c => c.Type == PngChunkType.Hatm, [], data, beforeData);
            }

            // A file has either an iCCP or an sRGB chunk, not both.
            Replace(c => c.Type == PngChunkType.Iccp || (c.Type == PngChunkType.Srgb && !profile.IsEmpty), block, palette >= 0 ? palette : data, afterHeader);
        }

        if (Has(MetadataBlocks.Resolution))
        {
            List<Part> block = [];
            if (target.Resolution is Resolution resolution)
            {
                Span<byte> phys = stackalloc byte[9];
                if (PngWriter.TryPhys(resolution, phys))
                {
                    block = NewChunk(PngChunkType.Phys, default, phys.ToArray());
                }
                else
                {
                    warnings.Add("Metadata.ResolutionNotStored", "A PNG holds 1 to 4,294,967,295 pixels per unit, so the resolution was not stored.");
                }
            }

            Replace(c => c.Type == PngChunkType.Phys, block, data, beforeData);
        }

        if (Has(MetadataBlocks.Xmp))
        {
            List<Part> block = xmp.IsEmpty ? [] : NewChunk(PngChunkType.Itxt, PngWriter.XmpPrefix, xmp);
            // A second packet the reader kept as text goes too, or it would go on saying the old values.
            Replace(c => c.Role.Block == MetadataBlocks.Xmp || c.Role.Text?.Key == "XML:com.adobe.xmp" || IsProfile(c.Role.Text, MetadataBlocks.Xmp), block, -1, beforeData);
        }

        if (Has(MetadataBlocks.Iptc))
        {
            List<Part> block = iptc.IsEmpty ? [] : NewChunk(PngChunkType.Ztxt, default, PngWriter.IptcData(iptc.Span));
            // A second profile the reader kept as text goes too, or the next load would read it.
            Replace(c => c.Role.Block == MetadataBlocks.Iptc || IsProfile(c.Role.Text, MetadataBlocks.Iptc), block, -1, beforeData);
        }

        if (Has(MetadataBlocks.Text))
        {
            ReplaceText(target.Text, Has(MetadataBlocks.Xmp), rewriteExif, Has(MetadataBlocks.Iptc), replaced, beforeData, warnings);
        }

        if (RemoveContentCredentials)
        {
            for (int i = 0; i < _chunks.Count; i++)
            {
                if (_chunks[i].Type == ContentCredentials)
                {
                    replaced[i] = [];
                    RemovedContentCredentials = true;
                }
            }
        }

        List<Part> output = [Part.Source(0, 8)];
        for (int i = 0; i < _chunks.Count; i++)
        {
            if (i == data)
            {
                output.AddRange(beforeData);
            }

            if (replaced.TryGetValue(i, out List<Part>? parts))
            {
                output.AddRange(parts);
            }
            else
            {
                output.Add(Part.Source(_chunks[i].Offset, _chunks[i].Length));
            }

            if (i == 0)
            {
                output.AddRange(afterHeader);
            }
        }

        if (_end < SourceLength)
        {
            output.Add(Part.Source(_end, SourceLength - _end));
        }

        if (changed != MetadataBlocks.None)
        {
            WarnOfStaleData(target, changed, _chunks.Exists(c => c.Type == ContentCredentials), otherImages: false, warnings);
        }

        return (SourceLength, WriteParts(destination, output));
    }

    private static bool IsTextChunk(uint type) => type is PngChunkType.Text or PngChunkType.Ztxt or PngChunkType.Itxt;

    // A chunk as parts, so its data is not copied: length, type and prefix, the data, then the CRC.
    private static List<Part> NewChunk(uint type, ReadOnlyMemory<byte> prefix, ReadOnlyMemory<byte> data)
    {
        byte[] head = new byte[8 + prefix.Length];
        BinaryPrimitives.WriteUInt32BigEndian(head, checked((uint)(prefix.Length + data.Length)));
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), type);
        prefix.Span.CopyTo(head.AsSpan(8));
        byte[] tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, Crc32.Update(Crc32.Update(0, head.AsSpan(4)), data.Span));
        return data.IsEmpty ? [Part.New(head), Part.New(tail)] : [Part.New(head), Part.New(data), Part.New(tail)];
    }

    // An entry that stays keeps its chunk's bytes; a changed one takes the place of the old chunk with its key.
    private void ReplaceText(IList<TextEntry> text, bool newXmp, bool newExif, bool newIptc, Dictionary<int, List<Part>> replaced, List<Part> beforeData, WarningList warnings)
    {
        List<TextEntry?> wanted = [.. text.Where(t => !(newXmp && (t.Key == "XML:com.adobe.xmp" || IsProfile(t, MetadataBlocks.Xmp)))
            && !(newExif && IsProfile(t, MetadataBlocks.Exif)) && !(newIptc && IsProfile(t, MetadataBlocks.Iptc)))];
        // The wanted entries by entry and by key, each in their order, and the place of each key's first chunk among the text
        // chunks: a file may hold very many, so none of these is found by looking through them all.
        Dictionary<TextEntry, Queue<int>> byEntry = [];
        for (int j = 0; j < wanted.Count; j++)
        {
            Queue(byEntry, wanted[j]!, j);
        }

        Dictionary<string, int> firstByKey = new(StringComparer.Ordinal);
        for (int i = 0, n = 0; i < _chunks.Count; i++)
        {
            if (_chunks[i].Role.Text is TextEntry old)
            {
                firstByKey.TryAdd(old.Key, n++);
            }
        }

        List<int> unmatched = [];
        for (int i = 0; i < _chunks.Count; i++)
        {
            // Chunks the reader could not read are not the edit's to drop.
            if (replaced.ContainsKey(i) || _chunks[i].Role.Text is not TextEntry old)
            {
                continue;
            }

            if (byEntry.TryGetValue(old, out Queue<int>? places) && places.TryDequeue(out int same))
            {
                wanted[same] = null;
            }
            else
            {
                unmatched.Add(i);
            }
        }

        PngDetails? details = Metadata.FormatDetails as PngDetails;
        List<Part> Encode(TextEntry entry)
        {
            int at = firstByKey.GetValueOrDefault(entry.Key, -1);

            TextEntry? writable = PngWriter.Repaired(entry, details, out string? problem);
            if (problem is not null)
            {
                warnings.Add("Save.MetadataDropped", problem);
            }

            if (writable is null)
            {
                return [];
            }

            using MemoryStream chunk = new();
            PngWriter.WriteTextChunk(chunk, writable, details is not null && at >= 0 && at < details.TextSources.Count ? details.TextSources[at] : null);
            return [Part.New(chunk.ToArray())];
        }

        Dictionary<string, Queue<int>> byKey = new(StringComparer.Ordinal);
        for (int j = 0; j < wanted.Count; j++)
        {
            if (wanted[j] is TextEntry entry)
            {
                Queue(byKey, entry.Key, j);
            }
        }

        foreach (int i in unmatched)
        {
            int same = byKey.TryGetValue(_chunks[i].Role.Text!.Key, out Queue<int>? places) && places.TryDequeue(out int place) ? place : -1;
            replaced[i] = same >= 0 ? Encode(wanted[same]!) : [];
            if (same >= 0)
            {
                wanted[same] = null;
            }
        }

        foreach (TextEntry? entry in wanted)
        {
            if (entry is not null)
            {
                beforeData.AddRange(Encode(entry));
            }
        }
    }

    private static void Queue<TKey>(Dictionary<TKey, Queue<int>> queues, TKey key, int place)
        where TKey : notnull
    {
        if (!queues.TryGetValue(key, out Queue<int>? places))
        {
            queues.Add(key, places = new Queue<int>());
        }

        places.Enqueue(place);
    }

    // Whether a text entry is a legacy "Raw profile type" copy of a metadata block.
    private static bool IsProfile(TextEntry? entry, MetadataBlocks block) =>
        entry is not null && RawProfiles.Kind(entry.Key) switch
        {
            "exif" or "APP1" => block == MetadataBlocks.Exif,
            "iptc" => block == MetadataBlocks.Iptc,
            "xmp" => block == MetadataBlocks.Xmp,
            _ => false,
        };

    private static bool HasResolution(ExifData exif) => exif.TryGet(ExifKey.XResolution, out _) || exif.TryGet(ExifKey.YResolution, out _);

    private ExifData? FileExif()
    {
        int at = _chunks.FindIndex(c => c.Type == PngChunkType.Exif);
        return at < 0 ? null : ExifData.Parse(ReadRange(_chunks[at].Offset + 8, Math.Max(0, _chunks[at].Length - 12)), Input.Limits.MaxMetadataBytes);
    }

    // The chunks up to IEND, and where they end.
    private (List<Chunk> Chunks, long End) Walk(Dictionary<long, PngChunkRole> roles)
    {
        List<Chunk> chunks = [];
        long at = 8;
        Span<byte> header = stackalloc byte[8];
        while (TryPeek(at, header))
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            long total = Math.Min(12L + length, SourceLength - at);
            chunks.Add(new Chunk(type, at, total, roles.GetValueOrDefault(at)));
            at += total;
            if (type == PngChunkType.Iend)
            {
                break;
            }
        }

        return (chunks, at);
    }
}
