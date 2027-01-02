using System.Buffers.Binary;

using Egami.Metadata;

namespace Egami.Formats.Tiff;

/// <summary>
/// Edits a TIFF's metadata without moving any data: the page's changed IFD (and EXIF, GPS and Interoperability IFDs) and their
/// new values go at the end of the file, the link to the IFD is patched, and what the old ones held is zeroed unless something
/// else points at it. Everything else keeps its offset, so strips, tiles, SubIFDs and maker notes are untouched. Zeros that
/// reach the end of the file are cut off instead, so editing a file again and again does not keep growing it.
/// </summary>
internal sealed class TiffRewrite : RangeRewrite
{
    private const ushort PsResolutionId = 1005;
    private const ushort PsIccId = 1039;
    private const ushort PsExifId = 1058;
    private const ushort PsXmpId = 1060;

    private const int DngVersionTag = 50706;
    private const int DngPrivateData = 50740;
    private const int MakerNote = 0x927C;

    /// <summary>The C2PA manifest store's tag (C2PA specification, "Embedding manifests into TIFF").</summary>
    internal const int C2paTag = 0xCD41;

    private readonly TiffContainer _image;
    private readonly TiffFile _file;
    private readonly int _index;
    private readonly ExifData? _exif;
    private readonly bool _dng;

    private TiffRewrite(EgamiInput input, TiffContainer image, int index, RasterMetadata metadata, bool dng)
        : base(input, metadata)
    {
        _image = image;
        _file = image.File;
        _index = index;
        _dng = dng;

        // What the file holds, to compare with: the caller may change the metadata in place.
        _exif = metadata.Exif?.Copy();
    }

    internal override MetadataBlocks Supported =>
        MetadataBlocks.Exif | MetadataBlocks.Xmp | MetadataBlocks.Iptc | MetadataBlocks.Icc | MetadataBlocks.Resolution;

    private int CountSize => _file.Big ? 8 : 2;

    private int EntrySize => _file.Big ? 20 : 12;

    /// <summary>
    /// Opens the page a load reads, or IFD0 of a DNG, whose metadata is there whichever image a load takes. The source must be
    /// able to seek.
    /// </summary>
    internal static TiffRewrite Open(EgamiInput input, ReaderOptions options)
    {
        // Nothing is rented for a source that seeks, so the container stays usable after it is disposed.
        using TiffContainer image = TiffContainer.Open(input, options);
        if (!image.Chain[0].Has(DngVersionTag))
        {
            (int index, int sub) = image.PageToLoad(options);
            if (sub >= 0)
            {
                throw new UnsupportedFormatException("Editing the metadata of a SubIFD without re-encoding is not supported; edit the page that holds it.");
            }

            return new TiffRewrite(input, image, index, image.Metadata(image.Page(index, sub), options), dng: false);
        }

        // Only the blocks are read: IFD0 of a DNG may hold the raw image, which the TIFF reader does not decode.
        RasterMetadata metadata = new() { FormatName = TiffFormat.Info.Name, FormatDetails = new TiffDetails() };
        metadata.ColorSpace = ColorSpaceHint.Srgb;
        TiffMetadata.ReadBlocks(image.File, image.Chain[0], metadata);
        metadata.WarningList.AddRange(image.Warnings);
        return new TiffRewrite(input, image, 0, metadata, dng: true);
    }

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        Table page = ReadTable(_image.Chain[_index].Offset);
        IfdEdit edit = new(page);
        if ((changed & MetadataBlocks.Exif) != 0)
        {
            EditExif(edit, target.Exif);
        }

        if ((changed & MetadataBlocks.Resolution) != 0)
        {
            EditResolution(edit, target.Resolution, warnings);
        }

        if ((changed & MetadataBlocks.Xmp) != 0)
        {
            edit.Set(TiffTags.Xmp, 1, target.Xmp);
        }

        if ((changed & MetadataBlocks.Icc) != 0)
        {
            edit.Set(TiffTags.IccProfile, 7, target.IccProfile);
        }

        EditPhotoshop(edit, target, changed, warnings);
        edit.Prune();
        List<(long Offset, byte[] Bytes)> removed = [];
        if (RemoveContentCredentials)
        {
            RemoveStore(edit, removed);
        }

        List<Part> parts = !edit.IsEmpty ? Plan(edit, removed, warnings)
            : removed.Count > 0 ? Patched(removed, SourceLength)
            : [Part.Source(0, SourceLength)];
        if (changed != MetadataBlocks.None)
        {
            bool others = _image.Chain.Count > 1 || page.Find(TiffTags.SubIfds) is not null;
            bool credentials = _image.Chain.Any(ifd => ReadTable(ifd.Offset).Find(C2paTag) is not null);
            WarnOfStaleData(target, changed, credentials, others, warnings);
        }

        return (SourceLength, WriteParts(destination, parts));
    }

    private void EditExif(IfdEdit page, ExifData? after)
    {
        Diff(page, ExifIfd.Primary, after);
        EditSubIfd(page, TiffTags.ExifIfd, ExifIfd.Exif, after);
        EditSubIfd(page, TiffTags.GpsIfd, ExifIfd.Gps, after);
    }

    // Changes, adds or removes the sub-IFD that the parent's tag points at, and Interoperability's below the EXIF IFD.
    private void EditSubIfd(IfdEdit parent, int pointer, ExifIfd ifd, ExifData? after)
    {
        Table? old = SubTable(parent.Old, pointer);
        bool Holds(ExifData? exif) => exif is not null
            && exif.Entries.Any(e => e.Key.Ifd == ifd || (ifd == ExifIfd.Exif && e.Key.Ifd == ExifIfd.Interoperability));
        if (!Holds(after) && (Holds(_exif) || after is null))
        {
            parent.Remove(pointer, old);
            return;
        }

        IfdEdit child = new(old);
        Diff(child, ifd, after);
        if (ifd == ExifIfd.Exif)
        {
            EditSubIfd(child, TiffTags.InteroperabilityIfd, ExifIfd.Interoperability, after);
        }

        child.Prune();
        if (!child.IsEmpty)
        {
            parent.Children[pointer] = child;
        }
    }

    // Sets what differs from what was read and removes what is gone. Tags that were not read are left alone.
    private void Diff(IfdEdit edit, ExifIfd ifd, ExifData? after)
    {
        Dictionary<int, Value> before = Values(_exif, ifd);
        Dictionary<int, Value> now = Values(after, ifd);
        foreach ((int tag, Value value) in now)
        {
            if (!(before.TryGetValue(tag, out Value was) && was.Matches(value)) && !(edit.Old?.Find(tag) is Entry held && Holds(held, value)))
            {
                edit.Changes[tag] = value;
            }
        }

        foreach (int tag in before.Keys)
        {
            if (!now.ContainsKey(tag) && !SaysHowToShow(tag))
            {
                edit.Changes[tag] = null;
            }
        }

        // Removing the whole block takes what reading it left out too: an empty Artist or Copyright.
        if (ifd == ExifIfd.Primary && after is null)
        {
            foreach (Entry entry in edit.Old!.Entries)
            {
                if (TiffExif.IsPrimary(entry.Tag) && IsEditable(entry.Tag) && !SaysHowToShow(entry.Tag))
                {
                    edit.Changes[entry.Tag] = null;
                }
            }
        }
    }

    // Orientation and resolution are the TIFF's own too (and DNG requires Orientation): removing the EXIF block leaves them.
    // Resolution goes with RasterMetadata.Resolution.
    private static bool SaysHowToShow(int tag) =>
        tag is TiffTags.Orientation or TiffTags.XResolution or TiffTags.YResolution or TiffTags.ResolutionUnit;

    // The values of one of the EXIF block's IFDs that an edit may write, in the file's byte order.
    private Dictionary<int, Value> Values(ExifData? exif, ExifIfd ifd)
    {
        Dictionary<int, Value> values = [];
        foreach (ExifEntry entry in exif?.Entries ?? [])
        {
            int tag = entry.Key.Tag;
            if (entry.Key.Ifd != ifd || tag == TiffTags.InteroperabilityIfd || (ifd == ExifIfd.Primary && !IsEditable(tag)))
            {
                continue;
            }

            values[tag] = new Value((int)entry.Type, entry.Count, FileOrder(entry));
        }

        return values;
    }

    // IFD0 tags that say how the pixels are stored, or where other data is, are not EXIF's to change.
    private static bool IsEditable(int tag) => tag is TiffTags.Orientation or TiffTags.XResolution or TiffTags.YResolution or TiffTags.ResolutionUnit
        || (!TiffTags.IsLayout(tag) && !TiffGeo.IsGeoTag(tag) && tag is not (C2paTag or TiffTags.ExifIfd or TiffTags.GpsIfd));

    private ReadOnlyMemory<byte> FileOrder(ExifEntry entry)
    {
        int size = (int)entry.Type is 5 or 10 ? 4 : TiffEntry.Size((int)entry.Type);
        if (entry.IsBigEndian == _file.BigEndian || size < 2)
        {
            return entry.RawValue;
        }

        byte[] bytes = entry.RawValue.ToArray();
        TiffFile.Swap(bytes, size);
        return bytes;
    }

    private void EditResolution(IfdEdit page, Resolution? resolution, WarningList warnings)
    {
        ReadOnlySpan<int> tags = [TiffTags.XResolution, TiffTags.YResolution, TiffTags.ResolutionUnit];
        foreach (int tag in tags)
        {
            page.Changes.Remove(tag);
        }

        if (resolution is null)
        {
            foreach (int tag in tags)
            {
                page.Changes[tag] = null;
            }

            return;
        }

        ExifData exif = new();
        SetExifResolution(exif, resolution);
        foreach (ExifEntry entry in exif.Entries)
        {
            page.Changes[entry.Key.Tag] = new Value((int)entry.Type, entry.Count, FileOrder(entry));
        }

        if (resolution.Value.Unit == ResolutionUnit.PerMeter)
        {
            warnings.Add("Metadata.ResolutionRounded", "TIFF has no pixels-per-meter unit; the resolution was stored per centimeter.");
        }
    }

    // IPTC lies in its own tag, in the Photoshop block, or both; the block may hold copies of the other blocks too.
    private void EditPhotoshop(IfdEdit page, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        Entry? held = page.Old!.Find(TiffTags.Photoshop);
        byte[]? block = held is Entry entry && entry.ValueAt >= 0 ? ReadRange(entry.ValueAt, entry.ByteCount) : null;
        byte[]? edited = block;
        if ((changed & MetadataBlocks.Iptc) != 0)
        {
            ReadOnlyMemory<byte> iim = target.IptcBytes;
            bool inBlock = block is not null && !PhotoshopResources.FindIptc(block, null).IsEmpty;
            if (iim.IsEmpty)
            {
                page.Changes[TiffTags.Iptc] = null;
            }
            else if (!inBlock || page.Old.Find(TiffTags.Iptc) is not null)
            {
                SetStream(page, TiffTags.Iptc, 7, iim);
            }

            if (inBlock)
            {
                edited = PhotoshopResources.WithIptc(edited!, iim.Span);
            }
        }

        if (edited is null)
        {
            return;
        }

        if ((changed & MetadataBlocks.Resolution) != 0)
        {
            edited = PhotoshopResources.With(edited, PsResolutionId, data => PhotoshopResources.ResolutionInfo(data, target.Resolution));
        }

        if ((changed & MetadataBlocks.Xmp) != 0)
        {
            edited = PhotoshopResources.With(edited, PsXmpId, _ => target.Xmp);
        }

        if ((changed & MetadataBlocks.Icc) != 0)
        {
            edited = PhotoshopResources.With(edited, PsIccId, _ => target.IccProfile);
        }

        if ((changed & MetadataBlocks.Exif) != 0)
        {
            edited = PhotoshopResources.With(edited, PsExifId, _ => MetadataSnapshot.ExifBytes(target.Exif));
        }

        if (!edited.AsSpan().SequenceEqual(block))
        {
            SetStream(page, TiffTags.Photoshop, 1, edited);
        }
        else if ((changed & MetadataBlocks.Iptc) != 0 && !PhotoshopResources.TryWalk(block, []))
        {
            warnings.Add("Metadata.PhotoshopBlockKept", "The Photoshop resource block is damaged and was kept as it was, with what it held before.");
        }
    }

    // IPTC and the Photoshop block are byte streams that some writers store as LONG: they stay so, padded with zeros.
    private static void SetStream(IfdEdit page, int tag, int type, ReadOnlyMemory<byte> bytes)
    {
        int held = page.Old!.Find(tag)?.Type ?? 0;
        if (held == 4 && !bytes.IsEmpty)
        {
            byte[] padded = new byte[(bytes.Length + 3) & ~3];
            bytes.CopyTo(padded);
            page.Set(tag, held, padded);
            return;
        }

        page.Set(tag, held is 1 or 7 ? held : type, bytes);
    }

    private List<Part> Plan(IfdEdit edit, List<(long Offset, byte[] Bytes)> removed, WarningList warnings)
    {
        Ranges dead = DeadRanges(edit);

        // An IFD0 far into the file is not one a DNG is recognized by anyway.
        long? place = _dng && edit.Old!.Offset < 1024 ? PlaceAtStart(edit, ref dead, warnings) : null;
        if (place is long reused)
        {
            dead.Subtract(reused, TableLength(edit));
        }

        // Zeros at the end of the file are left out; what is appended takes their place.
        long end = SourceLength;
        while (dead.Items.Count > 0)
        {
            (long start, long stop) = dead.Items[^1];
            if (stop != end && !(stop + 1 == end && (stop & 1) != 0 && ByteAt(stop) == 0))
            {
                break;
            }

            end = start;
            dead.Items.RemoveAt(dead.Items.Count - 1);
        }

        MemoryStream appended = new();
        long at = end + (end & 1);
        byte[]? table = null;
        long ifd;
        if (place is long inPlace)
        {
            ifd = inPlace;
            using MemoryStream bytes = new();
            Append(appended, at, edit, bytes);
            table = bytes.ToArray();
        }
        else
        {
            ifd = Append(appended, at, edit);
        }
        if (!_file.Big && at + appended.Length > uint.MaxValue)
        {
            throw new InvalidOperationException("The edited TIFF would pass 4 GB, the most a classic TIFF holds; save it as BigTIFF.");
        }

        // What points at the edited IFD: the header, or the nearest IFD before it that is still in the chain.
        List<(long Offset, byte[] Bytes)> patches = [];
        if (_index > 0)
        {
            SetLink(removed, ReadTable(_image.Chain[Linked(_index - 1)].Offset), (ulong)ifd);
        }
        else
        {
            byte[] pointer = new byte[_file.OffsetSize];
            Put(pointer, (ulong)ifd);
            patches.Add((_file.Big ? 8 : 4, pointer));
        }

        patches.AddRange(removed);
        if (table is not null)
        {
            patches.Add((ifd, table));
        }
        foreach ((long start, long stop) in dead.Items)
        {
            patches.Add((start, new byte[stop - start]));
        }

        if (_image.CloudOptimized)
        {
            MarkEdited(patches);
            warnings.Add("Metadata.CloudOptimizedLayoutLost", "The file was a Cloud Optimized GeoTIFF; its changed IFD is now at the end, so readers see it as a plain TIFF.");
        }

        List<Part> parts = Patched(patches, end);
        if (at > end)
        {
            parts.Add(Part.New(new byte[at - end]));
        }

        parts.Add(Part.New(appended.GetBuffer().AsMemory(0, (int)appended.Length)));
        return parts;
    }

    // The source up to end, with the patches written over it.
    private static List<Part> Patched(List<(long Offset, byte[] Bytes)> patches, long end)
    {
        List<Part> parts = [];
        long from = 0;
        foreach ((long offset, byte[] bytes) in patches.OrderBy(p => p.Offset))
        {
            if (offset > from)
            {
                parts.Add(Part.Source(from, offset - from));
            }

            // Two patches may cover the same bytes, such as a store two IFDs share; each byte is written once.
            long covered = Math.Max(0, from - offset);
            if (covered < bytes.Length)
            {
                parts.Add(Part.New(bytes.AsMemory((int)covered)));
                from = offset + bytes.Length;
            }
        }

        if (end > from)
        {
            parts.Add(Part.Source(from, end - from));
        }

        return parts;
    }

    // The chain indexes of the IFDs that removing a store takes out of the chain.
    private readonly HashSet<int> _unlinked = [];

    // The store is the value of tag 0xCD41 in the first or last IFD (C2PA, A.3.8). The edited page's IFD is written anew without
    // it. Another IFD is closed up where it is, or unlinked when the store was all it held. Either way its bytes are zeroed.
    private void RemoveStore(IfdEdit edit, List<(long Offset, byte[] Bytes)> patches)
    {
        if (edit.Old!.Find(C2paTag) is not null)
        {
            edit.Changes[C2paTag] = null;
            RemovedContentCredentials = true;
        }

        // Where each IFD that stays must now point, when the ones after it are unlinked.
        Dictionary<int, ulong> links = [];
        for (int i = 0; i < _image.Chain.Count; i++)
        {
            if (i == _index || ReadTable(_image.Chain[i].Offset) is not Table table || table.Find(C2paTag) is not Entry store)
            {
                continue;
            }

            RemovedContentCredentials = true;
            if (store.OutOfLine)
            {
                patches.Add((store.ValueAt, new byte[store.ByteCount]));
            }

            byte[] bytes = new byte[table.Length];
            patches.Add((table.Offset, bytes));
            if (table.Entries.Count == 1 && i > 0)
            {
                // An IFD with no entry is not allowed, so the nearest one before it that stays now points past it.
                _unlinked.Add(i);
                links[Linked(i - 1)] = table.Next;
                continue;
            }

            if (CountSize == 8)
            {
                Put(bytes.AsSpan(0, 8), (ulong)(table.Entries.Count - 1));
            }
            else if (_file.BigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)(table.Entries.Count - 1));
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)(table.Entries.Count - 1));
            }

            int at = CountSize;
            foreach (Entry entry in table.Entries)
            {
                if (entry.Tag != C2paTag)
                {
                    entry.Record.CopyTo(bytes, at);
                    at += EntrySize;
                }
            }

            Put(bytes.AsSpan(at, _file.OffsetSize), table.Next);
        }

        foreach ((int from, ulong next) in links)
        {
            if (from == _index && !edit.IsEmpty)
            {
                edit.Next = next;
            }
            else
            {
                SetLink(patches, ReadTable(_image.Chain[from].Offset), next);
            }
        }
    }

    // The nearest IFD of the chain at or before index that stays in it.
    private int Linked(int index)
    {
        while (_unlinked.Contains(index))
        {
            index--;
        }

        return index;
    }

    // Points table's link at target, within the patches made so far where they cover it.
    private void SetLink(List<(long Offset, byte[] Bytes)> patches, Table table, ulong target)
    {
        byte[] pointer = new byte[_file.OffsetSize];
        Put(pointer, target);
        long link = table.Offset + CountSize + ((long)table.Entries.Count * EntrySize);
        int closed = patches.FindIndex(p => p.Offset == table.Offset);
        int earlier = patches.FindIndex(p => p.Offset == link);
        if (closed >= 0)
        {
            // A table that lost its store entry has its link one entry earlier.
            pointer.CopyTo(patches[closed].Bytes.AsSpan((int)(link - table.Offset) - EntrySize));
        }
        else if (earlier >= 0)
        {
            patches[earlier] = (link, pointer);
        }
        else
        {
            patches.Add((link, pointer));
        }
    }

    // What the edit stops using and nothing else points at.
    private Ranges DeadRanges(IfdEdit edit)
    {
        Ranges dead = new();
        Replaced(edit, dead);
        Referenced(edit, dead);
        dead.Normalize(_file.Big ? 16 : 8, SourceLength);
        return dead;
    }

    private long TableLength(IfdEdit edit)
    {
        HashSet<int> tags = [.. edit.Children.Keys];
        tags.UnionWith(edit.Changes.Where(c => c.Value is not null).Select(c => c.Key));
        tags.UnionWith(edit.Old!.Entries.Where(e => !edit.Changes.ContainsKey(e.Tag)).Select(e => e.Tag));
        return CountSize + ((long)tags.Count * EntrySize) + _file.OffsetSize;
    }

    // A DNG is known by the DNGVersion in an IFD0 near the start of the file, so its IFD0 stays where it is. Where it has grown,
    // what follows it (values and the IFDs below it) moves to the end until it fits; maker notes and private data stay.
    private long? PlaceAtStart(IfdEdit edit, ref Ranges dead, WarningList warnings)
    {
        long start = edit.Old!.Offset;
        long need = TableLength(edit);
        long free = FreeEnd(start, dead);
        while (free - start < need)
        {
            Input.CancellationToken.ThrowIfCancellationRequested();
            if (MoveAway(edit, free, depth: 0))
            {
                dead = DeadRanges(edit);
                long reached = FreeEnd(start, dead);
                if (reached > free)
                {
                    free = reached;
                    continue;
                }
            }

            // Pixel data, a value that must stay, or bytes that something else points at too.
            warnings.Add("Metadata.DngIfdMoved", "The DNG's IFD0 did not fit where it was and is now at the end of the file, where not every reader recognizes a DNG.");
            return null;
        }

        return start;
    }

    // How far the bytes from the start are free: dead, or the padding between what is dead.
    private static long FreeEnd(long start, Ranges dead)
    {
        long end = start;
        foreach ((long from, long to) in dead.Items)
        {
            if (to <= end)
            {
                continue;
            }

            if (from > end && !IsPadding(end, from))
            {
                break;
            }

            end = to;
        }

        return end;
    }

    // Too few bytes to hold a value or an IFD: what writers leave to start the next one on a word boundary, not always zero.
    private static bool IsPadding(long from, long to) => to - from <= 3;

    // Moves the value or IFD that starts where the free bytes end; false when nothing there may move.
    private bool MoveAway(IfdEdit edit, long free, int depth)
    {
        // An IFD the edit adds has nothing in the file to move.
        if (edit.Old is not Table old)
        {
            return false;
        }

        bool Starts(long at) => at >= free && IsPadding(free, at);
        foreach (Entry entry in old.Entries)
        {
            if (entry.OutOfLine && Starts(entry.ValueAt) && entry.Tag is not (DngPrivateData or MakerNote)
                && !edit.Changes.ContainsKey(entry.Tag) && !(entry.Tag == TiffTags.SubIfds && edit.SubIfds.Count > 0))
            {
                edit.Changes[entry.Tag] = new Value(entry.Type, entry.Count, ReadRange(entry.ValueAt, entry.ByteCount));
                edit.Relocated.Add(entry.Tag);
                return true;
            }
        }

        // A file whose IFDs point back at each other ends here.
        if (depth == 3)
        {
            return false;
        }

        ReadOnlySpan<int> pointers = [TiffTags.ExifIfd, TiffTags.GpsIfd, TiffTags.InteroperabilityIfd];
        foreach (int pointer in pointers)
        {
            if (edit.Changes.ContainsKey(pointer))
            {
                continue;
            }

            if (edit.Children.TryGetValue(pointer, out IfdEdit? child))
            {
                if (MoveAway(child, free, depth + 1))
                {
                    return true;
                }
            }
            else if (SubTable(old, pointer) is Table table)
            {
                child = new IfdEdit(table);
                if (Starts(table.Offset) || MoveAway(child, free, depth + 1))
                {
                    edit.Children[pointer] = child;
                    return true;
                }
            }
        }

        if (old.Find(TiffTags.SubIfds) is not { Type: 4 or 13 or 16 or 18, ValueAt: >= 0 } subs
            || (edit.Changes.ContainsKey(TiffTags.SubIfds) && !edit.Relocated.Contains(TiffTags.SubIfds)))
        {
            return false;
        }

        int index = 0;
        foreach (ulong offset in _file.Integers(subs.AsTiffEntry(), 65536))
        {
            if (edit.SubIfds.TryGetValue(index, out IfdEdit? child))
            {
                if (MoveAway(child, free, depth + 1))
                {
                    return true;
                }
            }
            else if (TryReadTable((long)offset) is Table table && table.Offset != old.Offset)
            {
                child = new IfdEdit(table);
                if (Starts(table.Offset) || MoveAway(child, free, depth + 1))
                {
                    // The pointers are written anew, wherever their array was to go.
                    edit.SubIfds[index] = child;
                    edit.Changes.Remove(TiffTags.SubIfds);
                    edit.Relocated.Remove(TiffTags.SubIfds);
                    return true;
                }
            }

            index++;
        }

        return false;
    }

    // GDAL's ghost area asks an editor that breaks the layout to say so (GDAL's COG driver documentation, "Ghost area").
    private void MarkEdited(List<(long Offset, byte[] Bytes)> patches)
    {
        long header = _file.Big ? 16 : 8;
        byte[] ghost = ReadRange(header, Math.Min(512, SourceLength - header));
        int at = ghost.AsSpan().IndexOf("KNOWN_INCOMPATIBLE_EDITION=NO "u8);
        if (at >= 0)
        {
            patches.Add((header + at + "KNOWN_INCOMPATIBLE_EDITION="u8.Length, "YES"u8.ToArray()));
        }
    }

    // What the edit stops using: the old IFDs it replaces and the values it changes or removes.
    private void Replaced(IfdEdit edit, Ranges dead)
    {
        if (edit.Old is Table old)
        {
            dead.Add(old.Offset, old.Length);
            foreach (Entry entry in old.Entries)
            {
                if (entry.OutOfLine && (edit.Changes.ContainsKey(entry.Tag) || edit.Children.ContainsKey(entry.Tag)
                    || (entry.Tag == TiffTags.SubIfds && edit.SubIfds.Count > 0)))
                {
                    dead.Add(entry.ValueAt, entry.ByteCount);
                }
            }
        }

        foreach (IfdEdit child in edit.Below)
        {
            Replaced(child, dead);
        }

        HashSet<long> visited = [];
        foreach (Table dropped in edit.Dropped)
        {
            Dropped(dropped, dead, visited);
        }
    }

    // IFDs that point at each other are visited once.
    private void Dropped(Table table, Ranges dead, HashSet<long> visited)
    {
        if (!visited.Add(table.Offset))
        {
            return;
        }

        dead.Add(table.Offset, table.Length);
        foreach (Entry entry in table.Entries)
        {
            if (entry.OutOfLine)
            {
                dead.Add(entry.ValueAt, entry.ByteCount);
            }
        }

        if (SubTable(table, TiffTags.InteroperabilityIfd) is Table interop && interop.Offset != table.Offset)
        {
            Dropped(interop, dead, visited);
        }
    }

    // Takes out of the dead ranges whatever the edited file still points at.
    private void Referenced(IfdEdit edit, Ranges dead)
    {
        PointerWalk walk = new((2 * SourceLength) + (1 << 20));
        for (int i = 0; i < _image.Chain.Count; i++)
        {
            if (i != _index)
            {
                walk.Push(_image.Chain[i].Offset);
            }
        }

        // The edited IFDs first: what they keep, and the IFDs they keep pointing at.
        Kept(edit, dead, walk);
        while (walk.TryPop(out long offset))
        {
            Input.CancellationToken.ThrowIfCancellationRequested();
            if (TryReadTable(offset) is not Table table)
            {
                continue;
            }

            Spend(walk, offset, table.Length);
            dead.Subtract(table.Offset, table.Length);
            foreach (Entry entry in table.Entries)
            {
                Reference(table, entry, dead, walk);
            }
        }
    }

    private void Spend(PointerWalk walk, long at, long bytes)
    {
        if (!walk.Spend(bytes))
        {
            throw Input.Corrupt(at, "The IFDs and their arrays overlap: together they are longer than the file.");
        }
    }

    private void Kept(IfdEdit edit, Ranges dead, PointerWalk walk)
    {
        foreach (Entry entry in edit.Old?.Entries ?? [])
        {
            if (entry.Tag == TiffTags.SubIfds && edit.SubIfds.Count > 0)
            {
                int index = 0;
                foreach (ulong offset in _file.Integers(entry.AsTiffEntry(), 65536))
                {
                    if (!edit.SubIfds.ContainsKey(index++))
                    {
                        walk.Push((long)offset);
                    }
                }
            }
            else if (edit.Relocated.Contains(entry.Tag))
            {
                // The value moves; what it points at stays.
                Reference(edit.Old!, entry, dead, walk, moved: true);
            }
            else if (!edit.Changes.ContainsKey(entry.Tag) && !edit.Children.ContainsKey(entry.Tag))
            {
                Reference(edit.Old!, entry, dead, walk);
            }
        }

        foreach (IfdEdit child in edit.Below)
        {
            Kept(child, dead, walk);
        }
    }

    // A value out of line, the pixel data an offset tag points at, and the IFDs a pointer tag names.
    private void Reference(Table table, Entry entry, Ranges dead, PointerWalk walk, bool moved = false)
    {
        if (entry.OutOfLine && !moved)
        {
            dead.Subtract(entry.ValueAt, entry.ByteCount);
        }

        if (entry.ValueAt < 0)
        {
            return;
        }

        if (entry.Tag is TiffTags.SubIfds or TiffTags.ExifIfd or TiffTags.GpsIfd or TiffTags.InteroperabilityIfd || entry.Type is 13 or 18)
        {
            if (walk.First(new ArrayKey(entry.ValueAt, entry.Count, entry.Type, -1, 0, 0, 0, Pointers: true)))
            {
                Spend(walk, entry.ValueAt, entry.OutOfLine ? entry.ByteCount : 0);
                foreach (ulong offset in _file.Integers(entry.AsTiffEntry(), 65536))
                {
                    walk.Push((long)offset);
                }
            }

            return;
        }

        int lengths = entry.Tag switch
        {
            TiffTags.StripOffsets => TiffTags.StripByteCounts,
            TiffTags.TileOffsets => TiffTags.TileByteCounts,
            TiffTags.JpegInterchangeFormat => TiffTags.JpegInterchangeFormatLength,
            _ => 0,
        };

        // Old-style JPEG's tables have no byte counts: a quantization table takes 64 bytes, a Huffman table at most 272.
        long fixedLength = entry.Tag switch { 519 => 64, 520 or 521 => 272, _ => 0 };
        if (dead.Empty || (lengths == 0 && fixedLength == 0))
        {
            return;
        }

        Entry? found = table.Find(lengths) is Entry count && count.ValueAt >= 0 ? count : null;
        if (!walk.First(new ArrayKey(entry.ValueAt, entry.Count, entry.Type, found?.ValueAt ?? -1, found?.Count ?? 0, found?.Type ?? 0, fixedLength, Pointers: false)))
        {
            return;
        }

        Spend(walk, entry.ValueAt, entry.OutOfLine ? entry.ByteCount : 0);
        TiffArray offsets = new(_file, entry.AsTiffEntry());
        TiffArray? counts = found is Entry sizes ? new TiffArray(_file, sizes.AsTiffEntry()) : null;
        for (long i = 0; i < offsets.Count; i++)
        {
            if ((i & 4095) == 0)
            {
                Input.CancellationToken.ThrowIfCancellationRequested();
            }

            ulong start = offsets[i];
            ulong length = fixedLength > 0 ? (ulong)fixedLength : counts?[i] ?? 0;
            if (start < (ulong)SourceLength)
            {
                dead.Subtract((long)start, (long)Math.Min(length, (ulong)SourceLength - start));
            }
        }
    }

    // Appends the edited IFD after its values and the IFDs below it; returns where it starts. With a stream of its own, the IFD
    // is written there instead.
    private long Append(MemoryStream stream, long at, IfdEdit edit, MemoryStream? own = null)
    {
        int offsetSize = _file.OffsetSize;
        SortedDictionary<int, byte[]> records = [];
        foreach (Entry entry in edit.Old?.Entries ?? [])
        {
            if (!edit.Changes.ContainsKey(entry.Tag) && !edit.Children.ContainsKey(entry.Tag))
            {
                records.TryAdd(entry.Tag, entry.Record);
            }
        }

        if (edit.SubIfds.Count > 0)
        {
            Entry subs = edit.Old!.Find(TiffTags.SubIfds)!.Value;
            int size = TiffEntry.Size(subs.Type);
            byte[] pointers = new byte[subs.Count * size];
            int index = 0;
            foreach (ulong offset in _file.Integers(subs.AsTiffEntry(), 65536))
            {
                Put(pointers.AsSpan(index * size, size), edit.SubIfds.TryGetValue(index, out IfdEdit? sub) ? (ulong)Append(stream, at, sub) : offset);
                index++;
            }

            records[TiffTags.SubIfds] = Store(stream, at, TiffTags.SubIfds, new Value(subs.Type, subs.Count, pointers));
        }

        foreach ((int tag, IfdEdit child) in edit.Children)
        {
            byte[] offset = new byte[offsetSize];
            ulong where = (ulong)Append(stream, at, child);
            int held = edit.Old?.Find(tag)?.Type ?? 0;
            // A held type of 8 bytes does not fit a classic TIFF's 4-byte field.
            int type = held is 4 or 13 or 16 or 18 && TiffEntry.Size(held) <= offsetSize ? held : _file.Big ? 18 : 4;
            if (type is 4 or 13 && where > uint.MaxValue)
            {
                type = 18;
            }

            // The pointer is as wide as its type, at the start of the field, so a 4-byte one in a BigTIFF has its own 4 bytes.
            Put(offset.AsSpan(0, TiffEntry.Size(type)), where);
            records[tag] = Record(tag, type, 1, offset);
        }

        foreach ((int tag, Value? change) in edit.Changes)
        {
            if (change is Value value)
            {
                records[tag] = Store(stream, at, tag, value);
            }
        }

        long start = own is null ? Align(stream, at) : 0;
        stream = own ?? stream;
        Span<byte> number = stackalloc byte[8];
        if (_file.Big)
        {
            Put(number, (ulong)records.Count);
        }
        else
        {
            Put16(number, records.Count);
        }

        stream.Write(number[..CountSize]);
        foreach (byte[] record in records.Values)
        {
            stream.Write(record);
        }

        number.Clear();
        Put(number[..offsetSize], edit.Next ?? (edit.Old is Table old ? old.Next : 0));
        stream.Write(number[..offsetSize]);
        return start;
    }

    // The entry of a value, which goes into the stream when it does not fit in the entry.
    private byte[] Store(MemoryStream stream, long at, int tag, Value value)
    {
        byte[] field = new byte[_file.OffsetSize];
        if (value.Bytes.Length <= field.Length)
        {
            value.Bytes.Span.CopyTo(field);
        }
        else
        {
            Put(field, (ulong)Align(stream, at));
            stream.Write(value.Bytes.Span);
        }

        return Record(tag, value.Type, value.Count, field);
    }

    // Values and IFDs start on a word boundary (TIFF 6.0).
    private static long Align(MemoryStream stream, long at)
    {
        if ((stream.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }

        return at + stream.Length;
    }

    private byte[] Record(int tag, int type, long count, ReadOnlySpan<byte> field)
    {
        byte[] record = new byte[EntrySize];
        Put16(record, tag);
        Put16(record.AsSpan(2), type);
        Put(record.AsSpan(4, _file.OffsetSize), (ulong)count);
        field.CopyTo(record.AsSpan(4 + _file.OffsetSize));
        return record;
    }

    private void Put16(Span<byte> at, int value)
    {
        if (_file.BigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(at, (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)value);
        }
    }

    // A count or an offset, as wide as the span: 4 bytes in classic TIFF, 8 in BigTIFF.
    private void Put(Span<byte> at, ulong value)
    {
        if (at.Length == 8)
        {
            if (_file.BigEndian)
            {
                BinaryPrimitives.WriteUInt64BigEndian(at, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt64LittleEndian(at, value);
            }
        }
        else if (_file.BigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(at, (uint)value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)value);
        }
    }

    // Every entry of an IFD as stored, unknown types too: the reader's TiffIfd leaves those out.
    private Table ReadTable(long offset) => TryReadTable(offset) ?? throw Input.Corrupt(offset, $"The IFD at {offset} cannot be read.");

    private Table? TryReadTable(long offset)
    {
        Span<byte> head = stackalloc byte[8];
        head.Clear();
        if (!TryPeek(offset, head[..CountSize]))
        {
            return null;
        }

        ulong count = _file.Big ? _file.U64(head) : _file.U16(head);
        long length = CountSize + ((long)Math.Min(count, ushort.MaxValue) * EntrySize) + _file.OffsetSize;
        if (count > ushort.MaxValue || length - _file.OffsetSize > SourceLength - offset)
        {
            return null;
        }

        byte[] bytes = ReadRange(offset, Math.Min(length, SourceLength - offset));
        List<Entry> entries = new((int)count);
        for (int i = 0; i < (int)count; i++)
        {
            int at = CountSize + (i * EntrySize);
            byte[] record = bytes.AsSpan(at, EntrySize).ToArray();
            int type = _file.U16(record.AsSpan(2));
            ulong n = _file.Big ? _file.U64(record.AsSpan(4)) : _file.U32(record.AsSpan(4));
            int size = TiffEntry.Size(type);
            long byteCount = size == 0 || n > (ulong)SourceLength ? 0 : (long)n * size;
            long valueAt = offset + at + 4 + _file.OffsetSize;
            if (byteCount > _file.OffsetSize)
            {
                ReadOnlySpan<byte> field = record.AsSpan(4 + _file.OffsetSize);
                ulong pointer = _file.Big ? _file.U64(field) : _file.U32(field);
                valueAt = pointer <= (ulong)SourceLength && (long)pointer <= SourceLength - byteCount ? (long)pointer : -1;
            }

            entries.Add(new Entry(_file.U16(record), type, byteCount == 0 ? 0 : (long)n, byteCount == 0 ? -1 : valueAt, byteCount, byteCount > _file.OffsetSize && valueAt >= 0, record));
        }

        ulong next = 0;
        if (bytes.Length == length)
        {
            ReadOnlySpan<byte> link = bytes.AsSpan(bytes.Length - _file.OffsetSize);
            next = _file.Big ? _file.U64(link) : _file.U32(link);
        }

        return new Table(offset, bytes.Length, entries, next);
    }

    private Table? SubTable(Table? parent, int pointer)
    {
        if (parent?.Find(pointer) is not Entry entry || entry.ValueAt < 0)
        {
            return null;
        }

        long offset = (long)_file.Integer(entry.AsTiffEntry(), 0);
        return offset == parent.Offset ? null : TryReadTable(offset);
    }

    private bool Holds(Entry entry, Value value) => entry.Type == value.Type && entry.Count == value.Count && entry.ValueAt >= 0
        && ReadRange(entry.ValueAt, entry.ByteCount).AsSpan().SequenceEqual(value.Bytes.Span);

    private readonly record struct Value(int Type, long Count, ReadOnlyMemory<byte> Bytes)
    {
        public bool Matches(Value other) => Type == other.Type && Count == other.Count && Bytes.Span.SequenceEqual(other.Bytes.Span);
    }

    private readonly record struct Entry(int Tag, int Type, long Count, long ValueAt, long ByteCount, bool OutOfLine, byte[] Record)
    {
        public TiffEntry AsTiffEntry() => new(Tag, Type, Count, ValueAt);
    }

    // An array of offsets as walked: where it lies and what goes with it.
    private readonly record struct ArrayKey(long At, long Count, int Type, long SizesAt, long SizesCount, int SizesType, long FixedLength, bool Pointers);

    // What following the edited file's pointers has seen. Each IFD is read once and each array walked once, and what is read
    // is held to twice the file's size and some: in a sound file none of it overlaps, and a stray pointer or two is allowed for.
    private sealed class PointerWalk(long budget)
    {
        private readonly HashSet<long> _seen = [];
        private readonly HashSet<ArrayKey> _arrays = [];
        private readonly Stack<long> _next = new();
        private long _left = budget;

        public void Push(long offset)
        {
            // No IFD lies in the header, so an offset of 0 or a few names none.
            if (offset >= 8 && _seen.Add(offset))
            {
                _next.Push(offset);
            }
        }

        public bool TryPop(out long offset) => _next.TryPop(out offset);

        public bool First(ArrayKey array) => _arrays.Add(array);

        public bool Spend(long bytes)
        {
            _left -= bytes;
            return _left >= 0;
        }
    }

    private sealed record Table(long Offset, long Length, List<Entry> Entries, ulong Next)
    {
        public Entry? Find(int tag)
        {
            foreach (Entry entry in Entries)
            {
                if (entry.Tag == tag)
                {
                    return entry;
                }
            }

            return null;
        }
    }

    private sealed class IfdEdit(Table? old)
    {
        public Table? Old { get; } = old;

        /// <summary>Gets or sets where the IFD's link is to point, when not where it did.</summary>
        public ulong? Next { get; set; }

        /// <summary>Gets the tags to set, or to remove where the value is null.</summary>
        public Dictionary<int, Value?> Changes { get; } = [];

        public Dictionary<int, IfdEdit> Children { get; } = [];

        /// <summary>Gets the SubIFDs that move, by their place in the SubIFDs tag.</summary>
        public Dictionary<int, IfdEdit> SubIfds { get; } = [];

        /// <summary>Gets the changed tags whose value only moves.</summary>
        public HashSet<int> Relocated { get; } = [];

        public IEnumerable<IfdEdit> Below => Children.Values.Concat(SubIfds.Values);

        /// <summary>Gets the IFDs removed with their pointers.</summary>
        public List<Table> Dropped { get; } = [];

        public bool IsEmpty => Changes.Count == 0 && Children.Count == 0 && SubIfds.Count == 0;

        public void Set(int tag, int type, ReadOnlyMemory<byte> bytes) =>
            Changes[tag] = bytes.IsEmpty ? null : new Value(type, bytes.Length / TiffEntry.Size(type), bytes);

        public void Remove(int pointer, Table? child)
        {
            Changes[pointer] = null;
            if (child is not null)
            {
                Dropped.Add(child);
            }
        }

        // Removing a tag the IFD does not have changes nothing.
        public void Prune()
        {
            foreach (int tag in Changes.Where(c => c.Value is null && Old?.Find(c.Key) is null).Select(c => c.Key).ToList())
            {
                Changes.Remove(tag);
            }
        }
    }

    // Byte ranges, few of them.
    private sealed class Ranges
    {
        private readonly List<(long Start, long End)> _items = [];

        // What was subtracted and is not yet taken out of the items: applied in one pass, however many there are.
        private readonly List<(long Start, long End)> _cuts = [];

        public List<(long Start, long End)> Items
        {
            get
            {
                Apply();
                return _items;
            }
        }

        /// <summary>Gets whether no range was added, or a pass over them left none.</summary>
        public bool Empty => _items.Count == 0;

        public void Add(long start, long length)
        {
            if (length > 0)
            {
                Items.Add((start, start + length));
            }
        }

        public void Subtract(long start, long length)
        {
            if (length > 0 && _items.Count > 0)
            {
                _cuts.Add((start, start + length));
                if (_cuts.Count >= Math.Max(1 << 16, 4 * _items.Count))
                {
                    Apply();
                }
            }
        }

        private void Apply()
        {
            if (_cuts.Count == 0)
            {
                return;
            }

            // The cuts, sorted and merged, so that both their starts and their ends ascend.
            _cuts.Sort();
            int merged = 0;
            for (int i = 1; i < _cuts.Count; i++)
            {
                if (_cuts[i].Start <= _cuts[merged].End)
                {
                    _cuts[merged] = (_cuts[merged].Start, Math.Max(_cuts[merged].End, _cuts[i].End));
                }
                else
                {
                    _cuts[++merged] = _cuts[i];
                }
            }

            int count = merged + 1;
            List<(long Start, long End)> left = new(_items.Count);
            foreach ((long start, long end) in _items)
            {
                // The first cut that ends past the range's start.
                int low = 0;
                int high = count;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (_cuts[middle].End <= start)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle;
                    }
                }

                long from = start;
                for (; low < count && _cuts[low].Start < end; low++)
                {
                    if (_cuts[low].Start > from)
                    {
                        left.Add((from, _cuts[low].Start));
                    }

                    from = _cuts[low].End;
                }

                if (from < end)
                {
                    left.Add((from, end));
                }
            }

            _cuts.Clear();
            _items.Clear();
            _items.AddRange(left);
        }

        // Sorted, merged and inside the file. A lone byte between two ranges is padding before a word boundary.
        public void Normalize(long first, long length)
        {
            Items.Sort();
            List<(long Start, long End)> merged = [];
            foreach ((long from, long to) in Items)
            {
                long start = Math.Max(from, first);
                long end = Math.Min(to, length);
                if (end <= start)
                {
                    continue;
                }

                if (merged.Count > 0 && start <= merged[^1].End)
                {
                    merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
                }
                else
                {
                    merged.Add((start, end));
                }
            }

            Items.Clear();
            Items.AddRange(merged);
        }
    }
}
