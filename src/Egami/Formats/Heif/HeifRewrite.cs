using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Avif;
using Egami.Formats.Iso;
using Egami.Metadata;

namespace Egami.Formats.Heif;

/// <summary>
/// Rewrites the Exif and XMP items and the ICC and orientation properties of a HEIF file (ISO/IEC 14496-12 and 23008-12: HEIF,
/// HEIC, AVIF) without touching coded data. The meta box is built again; new item data goes in an mdat box at the end, old data
/// is zeroed, and offsets that point past the meta box are moved by as much as it grew.
/// </summary>
internal sealed class HeifRewrite : MetadataRewrite
{
    private const string XmpType = "application/rdf+xml";

    private static readonly uint Moov = IsoTypes.Of("moov");
    private static readonly uint Moof = IsoTypes.Of("moof");
    private static readonly uint Trak = IsoTypes.Of("trak");
    private static readonly uint Mdia = IsoTypes.Of("mdia");
    private static readonly uint Minf = IsoTypes.Of("minf");
    private static readonly uint Stbl = IsoTypes.Of("stbl");
    private static readonly uint Stco = IsoTypes.Of("stco");
    private static readonly uint Co64 = IsoTypes.Of("co64");
    private static readonly uint Saio = IsoTypes.Of("saio");
    private static readonly uint Mdat = IsoTypes.Of("mdat");
    private static readonly uint Free = IsoTypes.Of("free");
    private static readonly uint Skip = IsoTypes.Of("skip");
    private static readonly uint Uuid = IsoTypes.Of("uuid");
    private static readonly uint Meco = IsoTypes.Of("meco");
    private static readonly uint Thmb = IsoTypes.Of("thmb");
    private static readonly uint Imda = IsoTypes.Of("imda");
    private static readonly uint Dinf = IsoTypes.Of("dinf");
    private static readonly uint Dref = IsoTypes.Of("dref");
    private static readonly uint Url = IsoTypes.Of("url ");
    private static readonly uint Urn = IsoTypes.Of("urn ");
    private static readonly HashSet<uint> DescriptiveTypes =
    [
        AvifProperties.Ispe, AvifProperties.Pixi, AvifProperties.Colr, AvifProperties.Pasp, AvifProperties.Av1C, Heic.HeicFile.HvcC,
        AvifProperties.AuxC, AvifProperties.Clli, AvifProperties.Mdcv, AvifProperties.Cclv, AvifProperties.Amve,
    ];
    private static readonly Guid ContentCredentials = new("d8fec3d6-1b0e-483c-9297-5828877ec481");

    private readonly HeifFile _heif;
    private readonly HeifImage? _image;

    /// <summary>Starts a rewrite of <paramref name="heif"/>; <paramref name="image"/> is its still image, or null for a sequence.</summary>
    internal HeifRewrite(HeifFile heif, HeifImage? image, RasterMetadata metadata)
        : base(WithStoredXmp(heif, metadata))
    {
        if (heif.Expanded)
        {
            throw new UnsupportedFormatException($"Editing the metadata of a {heif.FormatName} file with a mini box is not supported.");
        }

        if (heif.PrimaryItem is null)
        {
            throw new UnsupportedFormatException($"Editing the metadata of a {heif.FormatName} file without a primary image item is not supported.");
        }

        _heif = heif;
        _image = image;
    }

    // XMP that cannot be decoded loads as none. An edit sees its stored bytes instead, so that removing or setting XMP is a
    // change that acts on the item, and leaving it alone keeps the item as it is.
    private static RasterMetadata WithStoredXmp(HeifFile heif, RasterMetadata metadata)
    {
        if (metadata.Xmp.IsEmpty && heif.Items.FirstOrDefault(i => i.Type == IsoTypes.Mime && i.ContentType == XmpType && i.UnsupportedEssential == 0
            && Array.IndexOf(i.ReferencesOf(HeifImage.Cdsc), heif.PrimaryItemId) >= 0) is HeifItem item)
        {
            metadata.Xmp = heif.ItemData(item).ToArray();
        }

        return metadata;
    }

    // A sequence's color profile is in its track, which is not rewritten.
    internal override MetadataBlocks Supported => _image is null
        ? MetadataBlocks.Exif | MetadataBlocks.Xmp
        : MetadataBlocks.Exif | MetadataBlocks.Xmp | MetadataBlocks.Icc;

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        List<HeifItem> stores = RemoveContentCredentials ? [.. _heif.Items.Where(IsContentCredentialsItem)] : [];
        if (changed == MetadataBlocks.None && stores.Count == 0)
        {
            // Only the store's boxes go, if any: each becomes a free box of its size, so nothing else moves.
            int copied = 0;
            foreach (IsoBox box in _heif.Boxes)
            {
                if (RemoveContentCredentials && IsContentCredentialsBox(box))
                {
                    destination.Write(file[copied..box.StartIndex]);
                    WriteFree(destination, box.EndIndex - box.StartIndex);
                    copied = box.EndIndex;
                    RemovedContentCredentials = true;
                }
            }

            destination.Write(file[copied..]);
            return (file.Length, file.Length);
        }

        HeifItem primary = _heif.PrimaryItem!;
        Meta meta = ReadMeta();
        Edit edit = new(primary.Id, NextId(meta));

        if ((changed & MetadataBlocks.Exif) != 0)
        {
            ReadOnlyMemory<byte> tiff = MetadataSnapshot.ExifBytes(target.Exif);
            byte[]? item = null;
            if (!tiff.IsEmpty)
            {
                // An Exif item starts with the offset of the TIFF header from the end of these 4 bytes (23008-12 A.2.1).
                item = new byte[4 + tiff.Length];
                tiff.Span.CopyTo(item.AsSpan(4));
            }

            Replace(edit, ItemsOf(HeifImage.Exif, null), item, HeifImage.Exif, null);
        }

        if ((changed & MetadataBlocks.Xmp) != 0)
        {
            byte[]? item = target.Xmp.IsEmpty ? null : target.Xmp.ToArray();
            Replace(edit, ItemsOf(IsoTypes.Mime, XmpType), item, IsoTypes.Mime, XmpType);
        }

        foreach (HeifItem store in stores)
        {
            edit.Dead.Add(store.Id);
            edit.Removed.Add(store.Id);
            RemovedContentCredentials = true;
        }

        byte[]? properties = Properties(meta, edit, target, changed);
        Ranges dead = DeadRanges(meta, edit, warnings);

        // Where the meta box was: with a free box after it, when that lets the rest of the file stay where it is.
        // Data a meta box sized to the end of the file took in stays last, after the new mdat box.
        int boxesEnd = meta.Box.EndIndex > meta.End ? meta.End : _heif.Boxes[^1].EndIndex;
        int regionEnd = meta.End;
        int metaLength = BuildMeta(meta, edit, properties, dead, null).Length;
        int metaIndex = _heif.Boxes.FindIndex(b => b.Type == IsoTypes.Meta);
        int padding = 0;
        if (metaLength != regionEnd - meta.Box.StartIndex && metaIndex + 1 < _heif.Boxes.Count)
        {
            IsoBox next = _heif.Boxes[metaIndex + 1];
            if ((next.Type == Free || next.Type == Skip) && next.StartIndex == regionEnd && !dead.Live.Overlaps(next.Start, next.End))
            {
                regionEnd = next.EndIndex;
            }
        }

        int spare = regionEnd - meta.Box.StartIndex - metaLength;
        if (spare >= 8)
        {
            padding = spare;
        }

        int metaDelta = metaLength + padding - (regionEnd - meta.Box.StartIndex);

        // A last mdat box whose data is all dead, as an earlier edit leaves it, is dropped, so editing again does not grow the file.
        IsoBox last = _heif.Boxes[^1];
        IsoBox? dropped = last.Type == Mdat && last.StartIndex >= regionEnd && dead.Covers(last) ? last : null;

        int dataLength = edit.Data.Sum(d => d.Bytes.Length);
        int droppedLength = dropped is null ? 0 : (int)dropped.Value.Size;
        long dataStart = boxesEnd + metaDelta - droppedLength + 8;
        foreach (NewData data in edit.Data)
        {
            data.Offset = dataStart;
            dataStart += data.Bytes.Length;
        }

        if (metaDelta != 0)
        {
            CheckMovable(meta, edit);
        }

        // Data kept in the meta box, but not in its idat box, would move with the boxes around it.
        if (meta.Locations.Any(l => !edit.Dead.Contains(l.Id) && l.Method == 0 && l.Reference == 0
            && l.Extents.Any(e => e.Offset >= meta.Box.StartIndex && e.Offset < meta.End)))
        {
            throw new UnsupportedFormatException($"Editing the metadata of a {_heif.FormatName} file that keeps item data among the meta box's boxes is not supported.");
        }

        Offsets offsets = new(regionEnd, metaDelta, boxesEnd, (dataLength > 0 ? dataLength + 8 : 0) - droppedLength);
        byte[] newMeta = BuildMeta(meta, edit, properties, dead, offsets);

        long written = 0;
        int at = 0;
        Span<byte> header = stackalloc byte[8];
        foreach (IsoBox box in _heif.Boxes)
        {
            if (box.StartIndex < at || box == dropped)
            {
                continue;
            }

            if (box.StartIndex == meta.Box.StartIndex)
            {
                destination.Write(newMeta);
                WriteFree(destination, padding);
                written += newMeta.Length + padding;
                at = regionEnd;
                continue;
            }

            int end = box.EndIndex;
            if (RemoveContentCredentials && IsContentCredentialsBox(box))
            {
                WriteFree(destination, end - box.StartIndex);
                written += end - box.StartIndex;
                RemovedContentCredentials = true;
                continue;
            }

            byte[]? patched = box.Type == Moov && metaDelta != 0 ? MoveChunkOffsets(box, offsets) : null;
            if (patched is not null)
            {
                destination.Write(patched);
            }
            else if (box.StartIndex == last.StartIndex && dataLength > 0 && BinaryPrimitives.ReadUInt32BigEndian(file[box.StartIndex..]) == 0)
            {
                // A box that runs to the end of the file gets a size, as data now follows it.
                BinaryPrimitives.WriteUInt32BigEndian(header, (uint)box.Size);
                destination.Write(header[..4]);
                dead.Copy(destination, file, box.StartIndex + 4, end);
            }
            else
            {
                dead.Copy(destination, file, box.StartIndex, end);
            }

            written += end - box.StartIndex;
        }

        if (dataLength > 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(dataLength + 8));
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], Mdat);
            destination.Write(header);
            foreach (NewData data in edit.Data)
            {
                destination.Write(data.Bytes);
            }

            written += dataLength + 8;
        }

        // What follows the boxes, such as appended data that is not a box, stays at the end.
        destination.Write(file[boxesEnd..]);
        written += file.Length - boxesEnd;

        if (changed != MetadataBlocks.None)
        {
            WarnOfStaleData(target, changed, HasContentCredentials(), HasOtherImages(), warnings);
        }

        return (file.Length, written);
    }

    private static void WriteFree(Stream destination, int length)
    {
        if (length == 0)
        {
            return;
        }

        byte[] free = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(free, (uint)length);
        BinaryPrimitives.WriteUInt32BigEndian(free.AsSpan(4), Free);
        destination.Write(free);
    }

    // The items that describe the primary image, as the reader finds them.
    private List<HeifItem> ItemsOf(uint type, string? contentType) =>
        [.. _heif.Items.Where(i => i.Type == type && (contentType is null || i.ContentType == contentType)
            && Array.IndexOf(i.ReferencesOf(HeifImage.Cdsc), _heif.PrimaryItemId) >= 0)];

    // The first old item keeps its id and gets the new data; the others, and all of them when there is none, are removed.
    private static void Replace(Edit edit, List<HeifItem> old, byte[]? data, uint type, string? contentType)
    {
        foreach (HeifItem item in old)
        {
            edit.Dead.Add(item.Id);
        }

        uint id = 0;
        if (data is not null)
        {
            HeifItem? kept = old.Find(i => i.ProtectionIndex == 0 && i.UnsupportedEssential == 0);
            id = kept?.Id ?? edit.NextId++;
            if (kept is null || kept.ContentEncoding is not null)
            {
                edit.Entries[id] = ItemEntry(id, type, contentType, kept);
            }

            if (kept is null)
            {
                edit.Added.Add(id);
            }

            edit.Data.Add(new NewData(id, data));
        }

        foreach (HeifItem item in old)
        {
            if (item.Id != id)
            {
                edit.Removed.Add(item.Id);
            }
        }
    }

    private static byte[] ItemEntry(uint id, uint type, string? contentType, HeifItem? old)
    {
        BoxWriter entry = new();
        bool wide = id > ushort.MaxValue;
        int box = entry.Begin(IsoTypes.Infe, wide ? 3 : 2, old is { Hidden: true } ? 1 : 0);
        entry.Number(id, wide ? 4 : 2);
        entry.Number(0, 2);
        entry.Number(type, 4);
        entry.Text(old?.Name ?? "");
        if (contentType is not null)
        {
            entry.Text(contentType);
        }

        entry.End(box);
        return entry.ToArray();
    }

    private Meta ReadMeta()
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        IsoBox box = _heif.Boxes.First(b => b.Type == IsoTypes.Meta);
        Meta meta = new() { Box = box, End = box.ContentIndex + 4 };
        IsoBoxReader children = new(file, box.ContentIndex + 4, box.EndIndex, _heif.FormatName);
        while (true)
        {
            IsoBox child;
            try
            {
                if (!children.Next(out child))
                {
                    break;
                }
            }
            catch (CorruptDataException) when (box.EndIndex == file.Length)
            {
                // A meta box sized to the end of the file takes in data appended to it; that stays outside the new box.
                break;
            }

            meta.Children.Add(child);
            meta.End = child.EndIndex;
            if (child.Type == IsoTypes.Iloc)
            {
                ReadLocations(meta, child);
            }
            else if (child.Type == IsoTypes.Iinf)
            {
                // Entries of versions the reader skips still hold their ids.
                int version = file[child.ContentIndex];
                IsoBoxReader entries = new(file, child.ContentIndex + 4 + (version == 0 ? 2 : 4), child.EndIndex, _heif.FormatName);
                while (entries.Next(out IsoBox entry))
                {
                    ReadOnlySpan<byte> content = entry.Content(file);
                    if (entry.Type == IsoTypes.Infe && content.Length >= 6 && content[0] < 2)
                    {
                        meta.LastEntryId = Math.Max(meta.LastEntryId, BinaryPrimitives.ReadUInt16BigEndian(content[4..]));
                    }
                }
            }
        }

        return meta;
    }

    private static void ReadLocations(Meta meta, ReadOnlySpan<byte> content)
    {
        meta.Version = content[0];
        int at = 4;
        int sizes = (int)Number(content, ref at, 2);
        meta.OffsetSize = sizes >> 12;
        meta.LengthSize = (sizes >> 8) & 15;
        int baseSize = (sizes >> 4) & 15;
        meta.IndexSize = meta.Version > 0 ? sizes & 15 : 0;
        meta.OffsetSize = Math.Max(meta.OffsetSize, baseSize);
        uint count = (uint)Number(content, ref at, meta.Version < 2 ? 2 : 4);
        for (uint i = 0; i < count; i++)
        {
            uint id = (uint)Number(content, ref at, meta.Version < 2 ? 2 : 4);
            int method = meta.Version > 0 ? (int)Number(content, ref at, 2) & 15 : 0;
            int reference = (int)Number(content, ref at, 2);
            long origin = (long)Number(content, ref at, baseSize);
            HeifExtent[] extents = new HeifExtent[(int)Number(content, ref at, 2)];

            for (int e = 0; e < extents.Length; e++)
            {
                ulong index = Number(content, ref at, meta.IndexSize);
                long offset = origin + (long)Number(content, ref at, sizes >> 12);
                extents[e] = new HeifExtent(offset, (long)Number(content, ref at, meta.LengthSize), index);
            }

            meta.Locations.Add(new Location(id, method, reference, extents));
        }
    }

    private void ReadLocations(Meta meta, IsoBox iloc) => ReadLocations(meta, iloc.Content(_heif.Bytes.Span));

    private static ulong Number(ReadOnlySpan<byte> data, ref int at, int size)
    {
        ulong value = 0;
        for (int i = 0; i < size; i++)
        {
            value = (value << 8) | data[at++];
        }

        return value;
    }

    private uint NextId(Meta meta)
    {
        uint max = 0;
        foreach (uint id in _heif.Items.Select(i => i.Id).Concat(_heif.UnlistedItemIds).Concat(_heif.Groups.Select(g => g.Id))
            .Concat(_heif.Groups.SelectMany(g => g.Entities)).Concat(HeifTracks.Read(_heif).Select(t => t.Id))
            .Concat(meta.Locations.Select(l => l.Id)).Append(meta.LastEntryId))
        {
            max = Math.Max(max, id);
        }

        return max < uint.MaxValue - 2 ? max + 1 : throw new UnsupportedFormatException($"The {_heif.FormatName} file has no item id left for new metadata.");
    }

    // The bytes the old items held that nothing else points at, and what the rest of the file still uses.
    private Ranges DeadRanges(Meta meta, Edit edit, WarningList warnings)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        IsoBox? idat = null;
        foreach (IsoBox child in meta.Children)
        {
            if (child.Type == IsoTypes.Idat)
            {
                idat = child;
            }
        }

        Spans live = new(), dead = new();
        foreach (Location location in meta.Locations)
        {
            if (location.Method > 1 || (location.Method == 1 && location.Reference != 0))
            {
                continue;
            }

            (long origin, long end) = location.Method == 0 ? (0L, (long)file.Length)
                : idat is IsoBox box ? (box.ContentStart, box.End) : (0L, 0L);
            foreach (HeifExtent extent in location.Extents)
            {
                long start = Math.Min(origin + extent.Offset, end);
                long stop = extent.Length == 0 || extent.Length > end - start ? end : start + extent.Length;
                // A data reference may name this very file, so what it points at counts as used and is never zeroed.
                (location.Reference == 0 && edit.Dead.Contains(location.Id) ? dead : live).Add(start, stop);
            }
        }

        foreach (HeifTrack track in HeifTracks.Read(_heif))
        {
            foreach (HeifSample sample in track.Samples)
            {
                live.Add(sample.Offset, sample.Offset + sample.Size);
            }
        }

        // Only data in an mdat or idat box is zeroed; an extent that points anywhere else is left alone.
        Spans data = new();
        foreach (IsoBox box in _heif.Boxes)
        {
            if (box.Type == Mdat)
            {
                data.Add(box.ContentStart, box.End);
            }
        }

        if (idat is IsoBox inner)
        {
            data.Add(inner.ContentStart, inner.End);
        }

        Ranges ranges = new(dead, live, data);
        if (!ranges.AllZeroable || meta.Locations.Any(l => edit.Dead.Contains(l.Id) && (l.Reference != 0 || l.Method > 1)))
        {
            warnings.Add("Metadata.OldDataKept", "Some old metadata is shared with other data or held elsewhere; it was unlinked but not erased.");
        }

        return ranges;
    }

    // The new iprp box, or null when the old one stays.
    private byte[]? Properties(Meta meta, Edit edit, RasterMetadata target, MetadataBlocks changed)
    {
        ImageOrientation? orientation = _image is not null && (changed & MetadataBlocks.Exif) != 0 && target.Exif is { } exif
            && exif.TryGet(ExifKey.Orientation, out _) && exif.Orientation is >= ImageOrientation.Normal and <= (ImageOrientation)8
            && exif.Orientation != _image.Orientation ? exif.Orientation : null;
        bool profile = (changed & MetadataBlocks.Icc) != 0;
        bool orphans = _heif.Items.Any(i => edit.Removed.Contains(i.Id) && i.Associations.Count > 0);
        if (!profile && orientation is null && !orphans)
        {
            return null;
        }

        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        List<byte[]> properties = [.. _heif.Properties.Select(p => _heif.Bytes[p.Box.StartIndex..p.Box.EndIndex].ToArray())];
        foreach (byte[] property in properties)
        {
            SetSizeIfOpen(property);
        }
        SortedDictionary<uint, List<HeifAssociation>> items = [];
        foreach (HeifItem item in _heif.Items)
        {
            if (item.Associations.Count > 0 && !edit.Removed.Contains(item.Id))
            {
                items[item.Id] = [.. item.Associations];
            }
        }

        foreach (HeifEntityGroup group in _heif.Groups)
        {
            if (_heif.OtherAssociations.TryGetValue(group.Id, out List<HeifAssociation>? associations))
            {
                items[group.Id] = [.. associations];
            }
        }

        if (profile)
        {
            SetProfile(properties, items, target.IccProfile);
        }

        if (orientation is ImageOrientation turned)
        {
            SetOrientation(properties, items, turned);
        }

        return BuildProperties(properties, items);
    }

    private void SetProfile(List<byte[]> properties, SortedDictionary<uint, List<HeifAssociation>> items, ReadOnlyMemory<byte> profile)
    {
        // The profiles of the primary item, and of the cells a grid takes its color from.
        HashSet<int> old = [];
        foreach (HeifItem item in _image!.Cells.Prepend(_image.Primary))
        {
            foreach (HeifAssociation association in item.Associations)
            {
                if (IsColorType(association.Index, "prof"u8) || IsColorType(association.Index, "rICC"u8))
                {
                    old.Add(association.Index);
                }
            }
        }

        byte[]? colr = null;
        if (!profile.IsEmpty)
        {
            BoxWriter box = new();
            int start = box.Begin(AvifProperties.Colr);
            box.Bytes("prof"u8);
            box.Bytes(profile.Span);
            box.End(start);
            colr = box.ToArray();
        }

        // The images the profile belongs to; another image that shares the property keeps it as it was.
        HashSet<uint> family = [_image.Primary.Id, .. _image.Cells.Select(c => c.Id)];
        family.UnionWith(_heif.Items.Where(i => i.ReferencesOf(Thmb).Contains(_image.Primary.Id)).Select(i => i.Id));
        HashSet<int> shared = [.. items.Where(i => !family.Contains(i.Key)).SelectMany(i => i.Value).Select(a => a.Index).Where(old.Contains)];

        // The new box is stored once, in the place of the first old one that only the family used, if there is one; the others
        // become free boxes, which keep the other properties' indexes (23008-12 9.3.1).
        int now = 0;
        if (colr is not null)
        {
            int place = old.FirstOrDefault(index => !shared.Contains(index));
            if (place != 0)
            {
                properties[place - 1] = colr;
                now = place;
            }
            else
            {
                now = Added(properties, colr);
            }
        }

        foreach (int index in old)
        {
            if (index != now && !shared.Contains(index))
            {
                properties[index - 1] = [0, 0, 0, 8, (byte)'f', (byte)'r', (byte)'e', (byte)'e'];
            }
        }

        foreach ((uint id, List<HeifAssociation> associations) in items)
        {
            bool member = family.Contains(id);
            int kept = 0;
            bool stored = false;
            for (int i = 0; i < associations.Count; i++)
            {
                HeifAssociation association = associations[i], next = association;
                if (old.Contains(association.Index) && (member || !shared.Contains(association.Index)))
                {
                    if (colr is null)
                    {
                        continue;
                    }

                    next = association with { Index = now };
                }

                // Two old profiles of one item become one association.
                if (colr is not null && next.Index == now)
                {
                    if (stored)
                    {
                        continue;
                    }

                    stored = true;
                }

                associations[kept++] = next;
            }

            associations.RemoveRange(kept, associations.Count - kept);
        }

        if (colr is not null)
        {
            Describe(properties, items, old, now);
            LeaveColorToTheProfile(properties, items, colr);
        }
    }

    // Beside a profile, an nclx box leaves primaries and transfer unspecified (23008-12 6.5.5). Matrix and range stay, and so
    // do the primaries of a matrix that is worked out from them.
    private static void LeaveColorToTheProfile(List<byte[]> properties, SortedDictionary<uint, List<HeifAssociation>> items, byte[] colr)
    {
        // The boxes that hold the profile are found once: a grid's many cells name the same one.
        HashSet<int> profiles = [.. Enumerable.Range(1, properties.Count).Where(i => properties[i - 1].AsSpan().SequenceEqual(colr))];
        foreach (List<HeifAssociation> associations in items.Values)
        {
            if (!associations.Any(a => profiles.Contains(a.Index)))
            {
                continue;
            }

            for (int i = 0; i < associations.Count; i++)
            {
                // size, "colr", "nclx", primaries, transfer, matrix, full_range
                byte[] property = properties[associations[i].Index - 1];
                if (property.Length < 19 || !property.AsSpan(4, 8).SequenceEqual("colrnclx"u8)
                    || BinaryPrimitives.ReadUInt16BigEndian(property.AsSpan(16)) is 12 or 13)
                {
                    continue;
                }

                byte[] unspecified = [.. property];
                BinaryPrimitives.WriteUInt16BigEndian(unspecified.AsSpan(12), 2);
                BinaryPrimitives.WriteUInt16BigEndian(unspecified.AsSpan(14), 2);
                associations[i] = new HeifAssociation(Added(properties, unspecified), associations[i].Essential);
            }
        }
    }

    // The index of the property box, added when the container lacks it.
    private static int Added(List<byte[]> properties, byte[] box)
    {
        int at = properties.FindIndex(p => p.AsSpan().SequenceEqual(box));
        if (at >= 0)
        {
            return at + 1;
        }

        properties.Add(box);
        return properties.Count;
    }

    // Gives the primary item the new profile where the reader would not otherwise find it: it takes a grid's or overlay's
    // color from the first cell only when the primary item has none of its own. A later cell's profile is one the reader
    // does not look at.
    private void Describe(List<byte[]> properties, SortedDictionary<uint, List<HeifAssociation>> items, HashSet<int> old, int index)
    {
        HeifItem primary = _image!.Primary;
        bool described = primary.Associations.Any(a => IsColorType(a.Index, "nclx"u8));
        if (primary.Associations.Any(a => old.Contains(a.Index)) || (!described && _image.Cells[0].Associations.Any(a => old.Contains(a.Index))))
        {
            return;
        }

        if (!items.TryGetValue(primary.Id, out List<HeifAssociation>? associations))
        {
            items[primary.Id] = associations = [];
        }

        // A reader ignores descriptive properties after the first transform or property it does not know (23008-12 6.5.1).
        int at = associations.FindIndex(a => !IsDescriptive(properties[a.Index - 1]));
        at = at < 0 ? associations.Count : at;

        // With a color of its own, the primary item no longer takes the cell's, so it gets the cell's code points too.
        if (!described)
        {
            foreach (HeifAssociation association in _image.Cells[0].Associations)
            {
                if (IsColorType(association.Index, "nclx"u8))
                {
                    associations.Insert(at++, association);
                    break;
                }
            }
        }

        associations.Insert(at, new HeifAssociation(index, false));
    }

    private bool IsColorType(int index, ReadOnlySpan<byte> type)
    {
        HeifProperty property = _heif.Properties[index - 1];
        return property.Type == AvifProperties.Colr && _heif.Content(property).StartsWith(type);
    }

    // The descriptive properties every reader of these files knows.
    private static bool IsDescriptive(byte[] property) => DescriptiveTypes.Contains(BinaryPrimitives.ReadUInt32BigEndian(property.AsSpan(4)));

    private void SetOrientation(List<byte[]> properties, SortedDictionary<uint, List<HeifAssociation>> items, ImageOrientation orientation)
    {
        // The primary image and what is shown with it: its thumbnails, auxiliary images, tone map and gain map, and a sample
        // transform over it with its inputs and their auxiliary images.
        HeifItem primary = _image!.Primary;
        HashSet<uint> turned = [primary.Id], images = [primary.Id];
        foreach (HeifItem item in _heif.Items)
        {
            if ((item.Type == HeifImage.Tmap || item.Type == HeifImage.Sato) && item.ReferencesOf(HeifImage.Dimg) is { } inputs
                && inputs.Contains(primary.Id))
            {
                turned.Add(item.Id);
                turned.UnionWith(inputs);
                if (item.Type == HeifImage.Sato)
                {
                    images.UnionWith(inputs);
                }
            }
        }

        foreach (HeifItem item in _heif.Items)
        {
            if (item.ReferencesOf(Thmb).Contains(primary.Id) || item.ReferencesOf(HeifImage.Auxl).Any(images.Contains))
            {
                turned.Add(item.Id);
            }
        }

        foreach (uint id in turned)
        {
            if (_heif.Item(id) is not HeifItem item || !(IsImage(item) || id == primary.Id))
            {
                continue;
            }

            // An item stored turned otherwise than the primary image (a gain map or thumbnail) keeps that difference: its own
            // turn, then the primary's old one undone, then the new one.
            // A tone map or sample transform is made from items that carry their turn already: stored otherwise, it stays.
            ImageOrientation own = _image.OrientationOf(item);
            if (own != _image.Orientation && (item.Type == HeifImage.Tmap || item.Type == HeifImage.Sato))
            {
                continue;
            }

            ImageOrientation next = own == _image.Orientation
                ? orientation
                : HeifImage.Combine(HeifImage.Combine(own, HeifImageReader.Inverse(_image.Orientation)), orientation);
            (int turns, int? mirror) = Transform(next);
            List<HeifAssociation> added = [];
            if (turns != 0)
            {
                added.Add(new HeifAssociation(Property(properties, AvifProperties.Irot, (byte)turns), true));
            }

            if (mirror is int axis)
            {
                added.Add(new HeifAssociation(Property(properties, AvifProperties.Imir, (byte)axis), true));
            }

            if (!items.TryGetValue(id, out List<HeifAssociation>? associations))
            {
                items[id] = associations = [];
            }

            associations.RemoveAll(a => _heif.Properties.Count >= a.Index
                && (_heif.Properties[a.Index - 1].Type == AvifProperties.Irot || _heif.Properties[a.Index - 1].Type == AvifProperties.Imir));
            associations.AddRange(added);
        }

        static bool IsImage(HeifItem item) => item.Type != HeifImage.Exif && item.Type != IsoTypes.Mime;
    }

    private static (int Turns, int? Mirror) Transform(ImageOrientation orientation)
    {
        for (int turns = 0; turns < 4; turns++)
        {
            foreach (int? mirror in (ReadOnlySpan<int?>)[null, 0, 1])
            {
                if (HeifImage.Orient(turns, mirror) == orientation)
                {
                    return (turns, mirror);
                }
            }
        }

        return (0, null);
    }

    // The index of a one-byte property box, added when the container lacks it.
    private static int Property(List<byte[]> properties, uint type, byte value)
    {
        byte[] box = new byte[9];
        box[3] = 9;
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(4), type);
        box[8] = value;
        return Added(properties, box);
    }

    private static byte[] BuildProperties(List<byte[]> properties, SortedDictionary<uint, List<HeifAssociation>> items)
    {
        if (properties.Count > 0x7FFF)
        {
            throw new InvalidOperationException("The file would have more properties than HEIF can number.");
        }

        BoxWriter output = new();
        int iprp = output.Begin(IsoTypes.Iprp);
        int ipco = output.Begin(IsoTypes.Ipco);
        foreach (byte[] property in properties)
        {
            output.Bytes(property);
        }

        output.End(ipco);
        bool wideIds = items.Count > 0 && items.Keys.Last() > ushort.MaxValue;
        bool wideIndexes = properties.Count > 127;
        int ipma = output.Begin(IsoTypes.Ipma, wideIds ? 1 : 0, wideIndexes ? 1 : 0);
        output.Number((uint)items.Count, 4);
        foreach ((uint id, List<HeifAssociation> associations) in items)
        {
            if (associations.Count > byte.MaxValue)
            {
                throw new InvalidOperationException("An item would have more properties than HEIF can list.");
            }

            output.Number(id, wideIds ? 4 : 2);
            output.Number((uint)associations.Count, 1);
            foreach (HeifAssociation association in associations)
            {
                uint essential = association.Essential ? (wideIndexes ? 0x8000u : 0x80u) : 0;
                output.Number(essential | (uint)association.Index, wideIndexes ? 2 : 1);
            }
        }

        output.End(ipma);
        output.End(iprp);
        return output.ToArray();
    }

    // The new meta box. Its length does not depend on the offsets, so it is built once to measure and again with them.
    private byte[] BuildMeta(Meta meta, Edit edit, byte[]? properties, Ranges dead, Offsets? offsets)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        BoxWriter output = new();
        int box = output.Begin(IsoTypes.Meta, 0, 0);
        bool references = false;
        foreach (IsoBox child in meta.Children)
        {
            if (child.Type == IsoTypes.Iinf)
            {
                WriteItemInfo(output, child, edit);
            }
            else if (child.Type == IsoTypes.Iloc)
            {
                WriteLocations(output, meta, edit, offsets);
            }
            else if (child.Type == IsoTypes.Iref)
            {
                WriteReferences(output, child, edit);
                references = true;
            }
            else if (child.Type == IsoTypes.Grpl && _heif.Groups.Any(g => g.Entities.Any(edit.Removed.Contains)))
            {
                WriteGroups(output, child, edit);
            }
            else if (child.Type == IsoTypes.Iprp && properties is not null)
            {
                output.Bytes(properties);
            }
            else
            {
                int start = (int)output.Length;
                output.Append(dead, file, child.StartIndex, child.EndIndex);
                SetSizeIfOpen(output.Written(start));
            }
        }

        if (!meta.Children.Any(c => c.Type == IsoTypes.Iinf) || !meta.Children.Any(c => c.Type == IsoTypes.Iloc))
        {
            throw new CorruptDataException(_heif.FormatName, meta.Box.Start, "The meta box lacks an iinf or iloc box.");
        }

        if (properties is not null && !meta.Children.Any(c => c.Type == IsoTypes.Iprp))
        {
            output.Bytes(properties);
        }

        if (!references && edit.Added.Count > 0)
        {
            WriteReferences(output, null, edit);
        }

        output.End(box);
        return output.ToArray();
    }

    // The entity groups without the items that are gone (14496-12 8.15): an id left behind could come to mean something else.
    private void WriteGroups(BoxWriter output, IsoBox grpl, Edit edit)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        int box = output.Begin(IsoTypes.Grpl);
        IsoBoxReader groups = new(file, grpl.ContentIndex, grpl.EndIndex, _heif.FormatName);
        while (groups.Next(out IsoBox group))
        {
            // version and flags, group_id, num_entities_in_group, the ids, then whatever the grouping type adds.
            ReadOnlySpan<byte> content = group.Content(file);
            int count = (int)BinaryPrimitives.ReadUInt32BigEndian(content[8..]);
            List<uint> kept = [];
            for (int i = 0; i < count; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32BigEndian(content[(12 + (4 * i))..]);
                if (!edit.Removed.Contains(id))
                {
                    kept.Add(id);
                }
            }

            if (kept.Count == 0 && count > 0)
            {
                continue;
            }

            int start = output.Begin(group.Type);
            output.Bytes(content[..8]);
            output.Number((uint)kept.Count, 4);
            foreach (uint id in kept)
            {
                output.Number(id, 4);
            }

            output.Bytes(content[(12 + (4 * count))..]);
            output.End(start);
        }

        output.End(box);
    }

    private void WriteItemInfo(BoxWriter output, IsoBox iinf, Edit edit)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        int version = file[iinf.ContentIndex];
        List<Range> entries = [];
        List<uint> ids = [];
        int others = 0;
        IsoBoxReader children = new(file, iinf.ContentIndex + 4 + (version == 0 ? 2 : 4), iinf.EndIndex, _heif.FormatName);
        while (children.Next(out IsoBox entry))
        {
            ReadOnlySpan<byte> content = entry.Content(file);
            uint id = 0;
            if (entry.Type == IsoTypes.Infe && content.Length >= 8)
            {
                id = content[0] == 3 ? BinaryPrimitives.ReadUInt32BigEndian(content[4..]) : BinaryPrimitives.ReadUInt16BigEndian(content[4..]);
                if (edit.Removed.Contains(id))
                {
                    continue;
                }
            }

            entries.Add(entry.StartIndex..entry.EndIndex);
            ids.Add(id);
            others += entry.Type == IsoTypes.Infe ? 0 : 1;
        }

        int count = entries.Count - others + edit.Added.Count;
        bool wide = version > 0 || count > ushort.MaxValue;
        int box = output.Begin(IsoTypes.Iinf, wide ? 1 : 0, 0);
        output.Number((uint)count, wide ? 4 : 2);
        for (int i = 0; i < entries.Count; i++)
        {
            int start = (int)output.Length;
            output.Bytes(edit.Entries.TryGetValue(ids[i], out byte[]? replaced) ? replaced : file[entries[i]]);
            SetSizeIfOpen(output.Written(start));
        }

        foreach (uint id in edit.Added)
        {
            output.Bytes(edit.Entries[id]);
        }

        output.End(box);
    }

    private void WriteLocations(BoxWriter output, Meta meta, Edit edit, Offsets? offsets)
    {
        List<Location> locations = [];
        foreach (Location location in meta.Locations)
        {
            if (!edit.Dead.Contains(location.Id))
            {
                locations.Add(location);
            }
        }

        // The new data's locations come last, and are already where they belong in the new file.
        int old = locations.Count;
        foreach (NewData data in edit.Data)
        {
            locations.Add(new Location(data.Id, 0, 0, [new HeifExtent(data.Offset, data.Bytes.Length, 0)]));
        }

        bool wide = locations.Count > ushort.MaxValue || locations.Any(l => l.Id > ushort.MaxValue);
        int version = wide ? 2 : locations.Any(l => l.Method != 0) ? Math.Max(meta.Version, 1) : meta.Version;
        // A base offset and an offset of 4 bytes each may add up to more than 4 bytes hold.
        bool large = meta.Locations.Any(l => l.Extents.Any(e => e.Offset > int.MaxValue || e.Length > int.MaxValue));
        int offsetSize = meta.OffsetSize > 4 || large ? 8 : 4;
        int lengthSize = meta.LengthSize > 4 || large ? 8 : 4;
        int indexSize = version > 0 ? meta.IndexSize : 0;
        int box = output.Begin(IsoTypes.Iloc, version, 0);
        output.Number((uint)((offsetSize << 12) | (lengthSize << 8) | indexSize), 2);
        output.Number((uint)locations.Count, version < 2 ? 2 : 4);
        for (int i = 0; i < locations.Count; i++)
        {
            Location location = locations[i];
            output.Number(location.Id, version < 2 ? 2 : 4);
            if (version > 0)
            {
                output.Number((uint)location.Method, 2);
            }

            output.Number((uint)location.Reference, 2);
            output.Number((uint)location.Extents.Length, 2);
            bool moves = i < old && location.Method == 0 && location.Reference == 0;
            foreach (HeifExtent extent in location.Extents)
            {
                long offset = extent.Offset, length = extent.Length;
                if (moves)
                {
                    // A length of 0 runs to the end of the file, which now holds more.
                    length = length == 0 ? Math.Max(0, _heif.Bytes.Length - offset) : length;
                    offset = offsets?.Move(offset) ?? offset;
                }

                output.Number(extent.Index, indexSize);
                output.Number((ulong)offset, offsetSize);
                output.Number((ulong)length, lengthSize);
            }
        }

        output.End(box);
    }

    private void WriteReferences(BoxWriter output, IsoBox? iref, Edit edit)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        List<(uint Type, uint From, List<uint> To)> references = [];
        int version = 0;
        if (iref is IsoBox old)
        {
            version = file[old.ContentIndex];
            int size = version == 0 ? 2 : 4;
            IsoBoxReader children = new(file, old.ContentIndex + 4, old.EndIndex, _heif.FormatName);
            while (children.Next(out IsoBox reference))
            {
                ReadOnlySpan<byte> content = reference.Content(file);
                int at = 0;
                uint from = (uint)Number(content, ref at, size);
                int count = (int)Number(content, ref at, 2);
                List<uint> to = [];
                for (int i = 0; i < count; i++)
                {
                    uint id = (uint)Number(content, ref at, size);
                    if (!edit.Removed.Contains(id))
                    {
                        to.Add(id);
                    }
                }

                if (!edit.Removed.Contains(from) && to.Count > 0)
                {
                    references.Add((reference.Type, from, to));
                }
            }
        }

        foreach (uint id in edit.Added)
        {
            references.Add((HeifImage.Cdsc, id, [edit.Primary]));
        }

        if (references.Count == 0)
        {
            return;
        }

        if (references.Any(r => r.From > ushort.MaxValue || r.To.Any(t => t > ushort.MaxValue)))
        {
            version = 1;
        }

        int ids = version == 0 ? 2 : 4;
        int box = output.Begin(IsoTypes.Iref, version, 0);
        foreach ((uint type, uint from, List<uint> to) in references)
        {
            int child = output.Begin(type);
            output.Number(from, ids);
            output.Number((uint)to.Count, 2);
            foreach (uint id in to)
            {
                output.Number(id, ids);
            }

            output.End(child);
        }

        output.End(box);
    }

    // Data can move only when every offset into the file is one this rewrite knows.
    private void CheckMovable(Meta meta, Edit edit)
    {
        // A data reference may name this very file, and then its offsets move too, which is not followed.
        if (meta.Locations.Any(l => l.Reference != 0 && l.Method == 0 && !edit.Removed.Contains(l.Id)))
        {
            throw new UnsupportedFormatException(
                $"Editing the metadata of a {_heif.FormatName} file with compressed boxes or data referred to from elsewhere is not supported.");
        }

        bool movie = _heif.Boxes.Any(b => b.Type == Moov);
        foreach (IsoBox box in _heif.Boxes)
        {
            // Offsets inside a compressed box are not seen (14496-12 8.16); chunk offsets may count from an imda box (8.7.5);
            // a data reference other than "this file" says the offsets are into something else.
            if ((box.Type >> 24) == '!' || (box.Type == Imda && movie) || (box.Type == Moov && HasOtherDataEntries(box)))
            {
                throw new UnsupportedFormatException(
                    $"Editing the metadata of a {_heif.FormatName} file with compressed boxes or data referred to from elsewhere is not supported.");
            }

            if (box.Type == Moof || (box.Type == Moov && Contains(box, Saio, IsoTypes.Iloc))
                || (box.Type == Meco && Contains(box, IsoTypes.Iloc, IsoTypes.Iloc))
                || (box.Type == IsoTypes.Meta && box.StartIndex != meta.Box.StartIndex))
            {
                throw new UnsupportedFormatException(
                    $"Editing the metadata of a {_heif.FormatName} file with movie fragments, auxiliary sample data or more than one meta box is not supported.");
            }
        }
    }

    // Whether a track of the moov box has a data entry other than a url or urn flagged as this file (14496-12 8.7.2).
    private bool HasOtherDataEntries(IsoBox moov)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        Stack<(int Start, int End)> open = new();
        open.Push((moov.ContentIndex, moov.EndIndex));
        while (open.TryPop(out (int Start, int End) range))
        {
            IsoBoxReader children = new(file, range.Start, range.End, _heif.FormatName);
            while (children.Next(out IsoBox child))
            {
                if (child.Type == Trak || child.Type == Mdia || child.Type == Minf || child.Type == Dinf)
                {
                    open.Push((child.ContentIndex, child.EndIndex));
                }
                else if (child.Type == Dref && child.ContentLength >= 8)
                {
                    IsoBoxReader entries = new(file, child.ContentIndex + 8, child.EndIndex, _heif.FormatName);
                    while (entries.Next(out IsoBox entry))
                    {
                        if ((entry.Type != Url && entry.Type != Urn) || entry.ContentLength < 4 || (file[entry.ContentIndex + 3] & 1) == 0)
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private bool Contains(IsoBox parent, uint first, uint second)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        Stack<(int Start, int End)> open = new();
        open.Push((parent.ContentIndex, parent.EndIndex));
        while (open.TryPop(out (int Start, int End) range))
        {
            IsoBoxReader children = new(file, range.Start, range.End, _heif.FormatName);
            while (children.Next(out IsoBox child))
            {
                if (child.Type == first || child.Type == second)
                {
                    return true;
                }

                if (child.Type == Trak || child.Type == Mdia || child.Type == Minf || child.Type == Stbl)
                {
                    open.Push((child.ContentIndex, child.EndIndex));
                }
                else if (child.Type == IsoTypes.Meta && child.ContentLength >= 4)
                {
                    open.Push((child.ContentIndex + 4, child.EndIndex));
                }
            }
        }

        return false;
    }

    // A copy of moov with the sample chunk offsets moved (14496-12 8.7.5).
    private byte[] MoveChunkOffsets(IsoBox moov, Offsets offsets)
    {
        ReadOnlySpan<byte> file = _heif.Bytes.Span;
        byte[] copy = file[moov.StartIndex..moov.EndIndex].ToArray();
        Stack<(int Start, int End)> open = new();
        open.Push((moov.ContentIndex, moov.EndIndex));
        while (open.TryPop(out (int Start, int End) range))
        {
            IsoBoxReader children = new(file, range.Start, range.End, _heif.FormatName);
            while (children.Next(out IsoBox child))
            {
                if (child.Type == Trak || child.Type == Mdia || child.Type == Minf || child.Type == Stbl)
                {
                    open.Push((child.ContentIndex, child.EndIndex));
                }
                else if ((child.Type == Stco || child.Type == Co64) && child.ContentLength >= 8)
                {
                    int size = child.Type == Stco ? 4 : 8;
                    int at = child.ContentIndex + 8;
                    uint count = BinaryPrimitives.ReadUInt32BigEndian(file[(at - 4)..]);
                    for (uint i = 0; i < count && at + size <= child.EndIndex; i++, at += size)
                    {
                        int read = at;
                        long offset = offsets.Move((long)Number(file, ref read, size));
                        Span<byte> target = copy.AsSpan(at - moov.StartIndex, size);
                        if (size == 4)
                        {
                            BinaryPrimitives.WriteUInt32BigEndian(target, (uint)Math.Clamp(offset, 0, uint.MaxValue));
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt64BigEndian(target, (ulong)offset);
                        }
                    }
                }
            }
        }

        SetSizeIfOpen(copy);
        return copy;
    }

    // A box of size 0 runs to the end of what holds it; where more may follow, it gets its size.
    private static void SetSizeIfOpen(Span<byte> box)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(box) == 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        }
    }

    private bool HasContentCredentials() =>
        _heif.Boxes.Any(IsContentCredentialsBox) || _heif.Items.Any(IsContentCredentialsItem);

    private static bool IsContentCredentialsBox(IsoBox box) => box.Type == Uuid && box.UserType == ContentCredentials;

    private static bool IsContentCredentialsItem(HeifItem item) => item.ContentType == "application/c2pa" || item.Name == "c2pa";

    private bool HasOtherImages() => _image is null
        || _image.ToneMap is not null || _image.AppleGainMap is not null
        || _heif.Items.Any(i => i.ReferencesOf(Thmb).Length > 0
            || ((i.Type == HeifImage.Exif || i.ContentType == XmpType) && !i.ReferencesOf(HeifImage.Cdsc).Contains(_heif.PrimaryItemId)));

    private sealed class Meta
    {
        internal IsoBox Box;
        internal int End;
        internal int Version;
        internal int OffsetSize;
        internal int LengthSize;
        internal int IndexSize;
        internal uint LastEntryId;

        internal List<IsoBox> Children { get; } = [];

        internal List<Location> Locations { get; } = [];
    }

    private readonly record struct Location(uint Id, int Method, int Reference, HeifExtent[] Extents);

    private sealed class NewData(uint id, byte[] bytes)
    {
        internal uint Id { get; } = id;

        internal byte[] Bytes { get; } = bytes;

        internal long Offset { get; set; }
    }

    private sealed class Edit(uint primary, uint nextId)
    {
        internal uint Primary { get; } = primary;

        internal uint NextId { get; set; } = nextId;

        /// <summary>Gets the items whose old data goes, kept ones included.</summary>
        internal HashSet<uint> Dead { get; } = [];

        internal HashSet<uint> Removed { get; } = [];

        internal List<uint> Added { get; } = [];

        internal Dictionary<uint, byte[]> Entries { get; } = [];

        internal List<NewData> Data { get; } = [];
    }

    // Where an offset of the old file is in the new one.
    private sealed record Offsets(long MetaEnd, long MetaDelta, long BoxesEnd, long EndDelta)
    {
        internal long Move(long offset) => offset + (offset >= MetaEnd ? MetaDelta : 0) + (offset >= BoxesEnd ? EndDelta : 0);
    }

    /// <summary>Ranges of the file, sorted and joined when first asked about.</summary>
    private sealed class Spans
    {
        private readonly List<(long Start, long End)> _ranges = [];
        private bool _sorted;

        internal List<(long Start, long End)> Joined
        {
            get
            {
                if (!_sorted)
                {
                    _ranges.Sort();
                    int at = 0;
                    for (int i = 1; i < _ranges.Count; i++)
                    {
                        if (_ranges[i].Start <= _ranges[at].End)
                        {
                            _ranges[at] = (_ranges[at].Start, Math.Max(_ranges[at].End, _ranges[i].End));
                        }
                        else
                        {
                            _ranges[++at] = _ranges[i];
                        }
                    }

                    if (_ranges.Count > 0)
                    {
                        _ranges.RemoveRange(at + 1, _ranges.Count - at - 1);
                    }

                    _sorted = true;
                }

                return _ranges;
            }
        }

        internal void Add(long start, long end)
        {
            if (end > start)
            {
                _ranges.Add((start, end));
                _sorted = false;
            }
        }

        internal bool Overlaps(long start, long end) => Joined.Any(r => r.Start < end && start < r.End);
    }

    /// <summary>The bytes to zero: the dead ones in data boxes that nothing live uses.</summary>
    private sealed class Ranges
    {
        private readonly Spans _zero = new();

        internal Ranges(Spans dead, Spans live, Spans data)
        {
            Live = live;
            // One pass over the three sorted lists: a hostile file can make each long.
            List<(long Start, long End)> boxes = data.Joined, used = live.Joined;
            int box = 0, next = 0;
            long wanted = 0, found = 0;
            foreach ((long start, long end) in dead.Joined)
            {
                wanted += end - start;
                while (box < boxes.Count && boxes[box].End <= start)
                {
                    box++;
                }

                for (int i = box; i < boxes.Count && boxes[i].Start < end; i++)
                {
                    long at = Math.Max(start, boxes[i].Start), stop = Math.Min(end, boxes[i].End);
                    while (next < used.Count && used[next].End <= at)
                    {
                        next++;
                    }

                    for (int j = next; j < used.Count && used[j].Start < stop; j++)
                    {
                        _zero.Add(at, used[j].Start);
                        found += Math.Max(0, used[j].Start - at);
                        at = used[j].End;
                    }

                    _zero.Add(at, stop);
                    found += Math.Max(0, stop - at);
                }
            }

            AllZeroable = found == wanted;
        }

        internal Spans Live { get; }

        internal bool AllZeroable { get; }

        /// <summary>Gets whether every byte of a box's contents is dead or zero already, and nothing live points into it.</summary>
        internal bool Covers(IsoBox box) =>
            !Live.Overlaps(box.Start, box.End) && _zero.Overlaps(box.ContentStart, box.End) && _zero.Joined.Any(r => r.Start <= box.ContentStart && r.End >= box.End);

        /// <summary>Copies the file from <paramref name="start"/> to <paramref name="end"/>, writing zeros over the dead bytes.</summary>
        internal void Copy(Stream destination, ReadOnlySpan<byte> file, int start, int end)
        {
            Span<byte> zeros = stackalloc byte[512];
            zeros.Clear();
            List<(long Start, long End)> ranges = _zero.Joined;
            int first = 0, past = ranges.Count;
            while (first < past)
            {
                int middle = (first + past) / 2;
                (first, past) = ranges[middle].End <= start ? (middle + 1, past) : (first, middle);
            }

            int at = start;
            for (int i = first; i < ranges.Count && ranges[i].Start < end; i++)
            {
                int low = (int)Math.Clamp(ranges[i].Start, at, end), high = (int)Math.Clamp(ranges[i].End, at, end);
                if (high <= low)
                {
                    continue;
                }

                destination.Write(file[at..low]);
                for (int left = high - low; left > 0; left -= zeros.Length)
                {
                    destination.Write(zeros[..Math.Min(left, zeros.Length)]);
                }

                at = high;
            }

            destination.Write(file[at..end]);
        }
    }

    /// <summary>Builds boxes in memory, giving each its size when it ends.</summary>
    private sealed class BoxWriter : MemoryStream
    {
        internal int Begin(uint type)
        {
            int start = (int)Length;
            Number(0, 4);
            Number(type, 4);
            return start;
        }

        internal int Begin(uint type, int version, int flags)
        {
            int start = Begin(type);
            Number((uint)((version << 24) | flags), 4);
            return start;
        }

        internal void End(int start) => BinaryPrimitives.WriteUInt32BigEndian(GetBuffer().AsSpan(start), (uint)(Length - start));

        internal void Number(ulong value, int size)
        {
            for (int shift = (size - 1) * 8; shift >= 0; shift -= 8)
            {
                WriteByte((byte)(value >> shift));
            }
        }

        internal void Text(string text)
        {
            Write(Encoding.UTF8.GetBytes(text));
            WriteByte(0);
        }

        internal void Bytes(ReadOnlySpan<byte> bytes) => Write(bytes);

        internal void Append(Ranges dead, ReadOnlySpan<byte> file, int start, int end) => dead.Copy(this, file, start, end);

        /// <summary>Gets what was written from <paramref name="start"/> on.</summary>
        internal Span<byte> Written(int start) => GetBuffer().AsSpan(start, (int)Length - start);
    }
}
