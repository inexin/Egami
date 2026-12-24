using System.Buffers.Binary;

namespace Egami.ContentCredentials;

/// <summary>
/// Finds the manifest store in the place each format has for it (C2PA specification, Appendix A), reading only the headers of
/// what it passes. A file that holds more stores than its format allows, or a store in the wrong place, has none
/// (14.5.1, 14.5.2); a store that is there but cannot be read is reported as broken. Offsets count from where the stream stands.
/// </summary>
internal sealed class ContentCredentialsLocator
{
    private const uint Jp = 0x4A50;
    private const uint CaBx = 0x63614258;
    private const uint Idat = 0x49444154;
    private const uint Iend = 0x49454E44;
    private const uint Riff = 0x52494646;
    private const uint Webp = 0x57454250;
    private const uint C2paChunk = 0x43325041;
    private const uint Ftyp = 0x66747970;
    private const ushort TiffTag = 0xCD41;
    private const int MaxIfds = 65_536;

    private static readonly Guid BmffUuid = new("d8fec3d6-1b0e-483c-9297-5828877ec481");

    private readonly Stream _stream;
    private readonly SafetyLimits _limits;
    private readonly long _start;
    private readonly long _length;

    private ContentCredentialsLocator(Stream stream, SafetyLimits limits)
    {
        _stream = stream;
        _limits = limits;
        _start = stream.Position;
        _length = Math.Max(0, stream.Length - _start);
    }

    /// <summary>
    /// What a file holds: one store, two for a BMFF file with an update store, or a store that cannot be read.
    /// <see cref="Ranges"/> are the bytes of the file that carry the store and nothing else, in the form that hashes leave
    /// out: whole segments, chunks or boxes, and the fields that hold only their size. A sidecar has none.
    /// </summary>
    internal readonly record struct Found(byte[] Store, byte[]? Update = null, string? Problem = null, bool Sidecar = false)
    {
        internal IReadOnlyList<(long Offset, long Length)> Ranges { get; init; } = [];
    }

    /// <summary>Looks for the store in a seekable stream, from its current position.</summary>
    internal static Found? Find(Stream stream, SafetyLimits limits)
    {
        ContentCredentialsLocator locator = new(stream, limits);
        Span<byte> head = stackalloc byte[40];
        head = head[..locator.ReadSome(0, head)];
        return head switch
        {
            [0xFF, 0xD8, ..] => locator.Jpeg(),
            [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, ..] => locator.Png(),
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..] => locator.Gif(),
            [(byte)'I', (byte)'I', 42 or 43 or 0x55, 0, ..] or [(byte)'M', (byte)'M', 0, 42 or 43, ..]
                or [(byte)'I', (byte)'I', 0x52, 0x4F or 0x53, ..] or [(byte)'M', (byte)'M', 0x4F, 0x52, ..] => locator.Tiff(),
            [0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 13, 10, 0x87, 10, ..] => locator.Jxl(),
            _ when head.Length >= 12 && U32(head) == Riff && U32(head[8..]) == Webp => locator.WebpFile(),
            _ when head.Length >= 12 && U32(head[4..]) == Ftyp => locator.Bmff(),
            _ => locator.Sidecar(head),
        };
    }

    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);

    /// <summary>Whether bytes start with the description box of a C2PA manifest store.</summary>
    internal static bool IsStoreDescription(ReadOnlySpan<byte> jumd) =>
        jumd.Length >= 24 && U32(jumd[4..]) == Jumbf.Description && new Guid(jumd.Slice(8, 16), bigEndian: true) == Jumbf.Store;

    private static Found Broken(string problem) => new([], Problem: problem);

    private int ReadSome(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= _length)
        {
            return 0;
        }

        _stream.Position = _start + offset;
        return _stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
    }

    private bool TryRead(long offset, Span<byte> buffer) => ReadSome(offset, buffer) == buffer.Length;

    private bool Fits(long offset, long count) => offset >= 0 && count >= 0 && offset <= _length && count <= _length - offset;

    // The bytes of a store, checked against the limit before anything is allocated.
    private byte[]? ReadStore(long offset, long count)
    {
        _limits.CheckMetadataBytes(count);
        if (!Fits(offset, count))
        {
            return null;
        }

        byte[] bytes = new byte[count];
        return TryRead(offset, bytes) ? bytes : null;
    }

    private Found ReadWhole(long offset, long count) =>
        ReadStore(offset, count) is byte[] bytes ? new Found(bytes) : Broken("The manifest store is cut off.");

    private Found? Sidecar(ReadOnlySpan<byte> head)
    {
        // A box length of 1 means that a 64-bit length follows the type.
        int header = head.Length >= 4 && U32(head) == 1 ? 16 : 8;
        if (head.Length < header + 24 || U32(head[4..]) != Jumbf.Superbox || !IsStoreDescription(head[header..]))
        {
            return null;
        }

        long size = header == 8 ? U32(head) : (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(head[8..]), long.MaxValue);
        return ReadStore(0, size >= header && size <= _length ? size : _length) is byte[] bytes
            ? new Found(bytes, Sidecar: true)
            : Broken("The manifest store is cut off.");
    }

    // A.1: APP11 marker segments in the JPEG XT form: "JP", box instance, sequence number, box length and type, then data.
    // Only the first image of a multi-picture file is looked at (A.1.2), and its markers before the scan.
    private Found? Jpeg()
    {
        List<(int Marker, ushort Instance, uint Sequence, ulong BoxLength, int Header, long Data, int Length)> parts = [];
        List<ushort> stores = [];
        Span<byte> head = stackalloc byte[48];
        Span<byte> two = stackalloc byte[2];
        long position = 2;
        for (int marker = 0; position < _length; marker++)
        {
            if (!TryRead(position, two) || two[0] != 0xFF)
            {
                break;
            }

            byte code = two[1];
            if (code == 0xFF)
            {
                position++;
                continue;
            }

            if (code is 0xDA or 0xD9)
            {
                break;
            }

            if (code is (>= 0xD0 and <= 0xD7) or 0x01)
            {
                position += 2;
                continue;
            }

            if (!TryRead(position + 2, two))
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(two);
            if (length < 2)
            {
                break;
            }

            if (code == 0xEB && length >= 18)
            {
                Span<byte> segment = head[..ReadSome(position + 4, head[..Math.Min(48, length - 2)])];
                if (segment.Length >= 16 && BinaryPrimitives.ReadUInt16BigEndian(segment) == Jp)
                {
                    ushort instance = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]);
                    uint sequence = U32(segment[4..]);
                    ulong boxLength = U32(segment[8..]);
                    int header = 8;
                    if (boxLength == 1)
                    {
                        if (segment.Length < 24)
                        {
                            position += 2 + length;
                            continue;
                        }

                        boxLength = BinaryPrimitives.ReadUInt64BigEndian(segment[16..]);
                        header = 16;
                    }

                    if (U32(segment[12..]) == Jumbf.Superbox && segment.Length >= 8 + header)
                    {
                        parts.Add((marker, instance, sequence, boxLength, header, position + 4 + 8 + header, length - 2 - 8 - header));
                        if (sequence == 1 && IsStoreDescription(segment[(8 + header)..]))
                        {
                            stores.Add(instance);
                        }
                    }
                }
            }

            position += 2 + length;
        }

        if (stores.Count != 1)
        {
            return null;
        }

        var group = parts.FindAll(p => p.Instance == stores[0]);
        var first = group[0];
        long total = first.Header;
        for (int i = 0; i < group.Count; i++)
        {
            var part = group[i];
            if (part.Sequence != i + 1 || part.Marker != first.Marker + i || part.BoxLength != first.BoxLength
                || part.Header != first.Header || part.Length < 0)
            {
                return Broken("The APP11 segments of the manifest store are not one contiguous, numbered run.");
            }

            total += part.Length;
        }

        if ((ulong)total != first.BoxLength)
        {
            return Broken("The APP11 segments do not add up to the manifest store's length.");
        }

        _limits.CheckMetadataBytes(total);
        byte[] store = new byte[total];

        // The box header is repeated in every segment: take it once, from the first.
        int written = first.Header;
        if (!TryRead(first.Data - first.Header, store.AsSpan(0, written)))
        {
            return Broken("The manifest store is cut off.");
        }

        foreach (var part in group)
        {
            if (!TryRead(part.Data, store.AsSpan(written, part.Length)))
            {
                return Broken("The manifest store is cut off.");
            }

            written += part.Length;
        }

        // Marker, length, "JP", instance, sequence number and box header come before each segment's part of the store.
        return new Found(store)
        {
            Ranges = [.. group.Select(p => (p.Data - p.Header - 12, p.Length + p.Header + 12L))],
        };
    }

    // A.3.2: one caBX chunk, before the first IDAT.
    private Found? Png()
    {
        Span<byte> head = stackalloc byte[8];
        long position = 8;
        long data = 0;
        long size = 0;
        int count = 0;
        bool afterData = false;
        bool early = false;
        while (TryRead(position, head))
        {
            uint length = U32(head);
            uint type = U32(head[4..]);
            if (type == CaBx)
            {
                count++;
                early = !afterData;
                data = position + 8;
                size = length;
            }

            afterData |= type == Idat;
            if (type == Iend)
            {
                break;
            }

            position += 12L + length;
        }

        return count == 1 && early ? ReadWhole(data, size) with { Ranges = [(data - 8, size + 12)] } : null;
    }

    /// <summary>The most entries read over all of a TIFF's directories.</summary>
    internal const long MaxTiffEntries = 4_000_000;

    // A.3.8: tag 0xCD41 in the first or the last IFD of the main chain (14.5.2.7).
    private Found? Tiff()
    {
        Span<byte> head = stackalloc byte[16];
        if (!TryRead(0, head[..8]))
        {
            return null;
        }

        bool little = head[0] == 'I';
        bool big = (little ? head[2] : head[3]) == 43;
        if (big && !TryRead(0, head))
        {
            return null;
        }

        ulong next = big ? Number(head[8..], 8, little) : Number(head[4..], 4, little);
        HashSet<ulong> visited = [];
        (long Offset, long Count, long Field)? first = null;
        (long Offset, long Count, long Field)? last = null;
        int ifds = 0;
        Span<byte> entry = stackalloc byte[20];
        int entrySize = big ? 20 : 12;
        int word = big ? 8 : 4;

        // Directories that do not overlap hold no more entries than fit the file.
        ulong entriesLeft = (ulong)Math.Min(_length / entrySize, MaxTiffEntries);
        while (next != 0 && next < (ulong)_length && visited.Add(next) && ifds < MaxIfds)
        {
            long position = (long)next;
            int countSize = big ? 8 : 2;
            if (!TryRead(position, entry[..countSize]))
            {
                break;
            }

            ulong entries = Number(entry, countSize, little);
            position += countSize;
            if (entries > (ulong)((_length - position) / entrySize) || entries > entriesLeft)
            {
                break;
            }

            entriesLeft -= entries;

            (long, long, long)? found = null;
            for (ulong i = 0; i < entries; i++, position += entrySize)
            {
                if (!TryRead(position, entry[..entrySize]))
                {
                    return null;
                }

                if (Number(entry, 2, little) != TiffTag || Number(entry[2..], 2, little) is not (1 or 7))
                {
                    continue;
                }

                ulong size = Number(entry[4..], word, little);
                ulong offset = size <= (ulong)word ? (ulong)(position + 4 + word) : Number(entry[(4 + word)..], word, little);
                found = ((long)Math.Min(offset, long.MaxValue), (long)Math.Min(size, long.MaxValue), position + 4);
            }

            last = found;
            if (ifds++ == 0)
            {
                first = found;
            }

            if (!TryRead(position, entry[..word]))
            {
                break;
            }

            next = Number(entry, word, little);
        }

        if (ifds > 1 && first is not null && last is not null)
        {
            return null;
        }

        // The entry's count field changes with the store's size, so a data hash leaves it out too (16.3.1.5).
        return (last ?? first) is (long at, long count, long field)
            ? ReadWhole(at, count) with { Ranges = [(at, count), (field, word)] }
            : null;
    }

    private static ulong Number(ReadOnlySpan<byte> bytes, int size, bool little)
    {
        ulong value = 0;
        for (int i = 0; i < size; i++)
        {
            value = (value << 8) | bytes[little ? size - 1 - i : i];
        }

        return value;
    }

    // A.3.3: an application extension "C2PA_GIF" with authentication code 1.0.0, before the first image.
    private Found? Gif()
    {
        Span<byte> head = stackalloc byte[13];
        if (!TryRead(0, head))
        {
            return null;
        }

        long position = 13 + ((head[10] & 0x80) != 0 ? 3L << ((head[10] & 7) + 1) : 0);
        (long Position, byte Major, long Block)? found = null;
        int count = 0;
        bool image = false;
        Span<byte> block = stackalloc byte[14];
        while (TryRead(position, block[..1]))
        {
            if (block[0] == 0x2C)
            {
                if (!TryRead(position + 1, block[..9]))
                {
                    break;
                }

                long table = (block[8] & 0x80) != 0 ? 3L << ((block[8] & 7) + 1) : 0;
                position = SkipBlocks(position + 11 + table);
                image = true;
            }
            else if (block[0] == 0x21 && TryRead(position + 1, block[..1]))
            {
                byte label = block[0];
                if (label == 0xFF && TryRead(position + 2, block[..12]) && block[0] == 11 && block[1..9].SequenceEqual("C2PA_GIF"u8))
                {
                    count++;
                    if (!image)
                    {
                        found = (position + 14, block[9], position);
                    }
                }

                position = SkipBlocks(position + 2);
            }
            else
            {
                break;
            }
        }

        if (count != 1 || found is not (long at, byte major, long start))
        {
            return null;
        }

        return major == 1
            ? SubBlocks(at) with { Ranges = [(start, SkipBlocks(at) - start)] }
            : Broken($"The GIF manifest store has version {major}, which is not known.");
    }

    private long SkipBlocks(long position)
    {
        Span<byte> size = stackalloc byte[1];
        while (TryRead(position, size))
        {
            position += 1 + size[0];
            if (size[0] == 0)
            {
                return position;
            }
        }

        return _length;
    }

    private Found SubBlocks(long position)
    {
        long total = 0;
        Span<byte> size = stackalloc byte[1];
        long at = position;
        while (true)
        {
            if (!TryRead(at, size))
            {
                return Broken("The manifest store is cut off.");
            }

            if (size[0] == 0)
            {
                break;
            }

            total += size[0];
            _limits.CheckMetadataBytes(total);
            at += 1 + size[0];
        }

        byte[] store = new byte[total];
        int written = 0;
        while (written < store.Length && TryRead(position, size) && TryRead(position + 1, store.AsSpan(written, size[0])))
        {
            written += size[0];
            position += 1 + size[0];
        }

        return written == store.Length ? new Found(store) : Broken("The manifest store is cut off.");
    }

    // A.3.6: one "C2PA" chunk, the last of the RIFF.
    private Found? WebpFile()
    {
        Span<byte> head = stackalloc byte[8];
        if (!TryRead(0, head))
        {
            return null;
        }

        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        long position = 12;
        long data = 0;
        long size = 0;
        int count = 0;
        while (position + 8 <= end && TryRead(position, head))
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            long next = position + 8 + length + (length & 1);
            if (U32(head) == C2paChunk)
            {
                count++;
                data = position + 8;
                size = length;
            }

            position = next;
        }

        // Writers put the chunk last (A.3.9). One that is not, as after another tool added chunks, is still read, so that
        // checking the file reports the change instead of finding no credentials. The RIFF size field changes with the store's
        // size (16.3.1.6).
        return count == 1 ? ReadWhole(data, size) with { Ranges = [(4, 4), (data - 8, size + 8 + (size & 1))] } : null;
    }

    private bool TryReadBoxHead(long position, out uint type, out long payload, out long end)
    {
        Span<byte> head = stackalloc byte[16];
        type = 0;
        payload = end = 0;
        if (!TryRead(position, head[..8]))
        {
            return false;
        }

        long size = U32(head);
        type = U32(head[4..]);
        int header = 8;
        if (size == 1)
        {
            if (!TryRead(position + 8, head[8..]))
            {
                return false;
            }

            size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(head[8..]), long.MaxValue / 2);
            header = 16;
        }
        else if (size == 0)
        {
            size = _length - position;
        }

        if (size < header)
        {
            return false;
        }

        payload = position + header;
        end = position + size;
        return true;
    }

    // A.5: top-level "uuid" boxes: a full box, the purpose, an offset for "manifest" and "original", then the store.
    private Found? Bmff()
    {
        List<(long At, long Size)> manifests = [];
        List<(long At, long Size)> originals = [];
        List<(long At, long Size)> updates = [];
        List<(long At, long Size)> boxes = [];
        Span<byte> head = stackalloc byte[32];
        long position = 0;
        while (TryReadBoxHead(position, out uint type, out long payload, out long end))
        {
            if (type == Jumbf.UuidContent)
            {
                Span<byte> box = head[..ReadSome(payload, head[..(int)Math.Min(32, end - payload)])];
                if (box.Length > 20 && new Guid(box[..16], bigEndian: true) == BmffUuid)
                {
                    ReadOnlySpan<byte> purpose = box[20..];
                    (List<(long, long)>? list, int skip) =
                        purpose.StartsWith("manifest\0"u8) ? (manifests, 9 + 8)
                        : purpose.StartsWith("original\0"u8) ? (originals, 9 + 8)
                        : purpose.StartsWith("update\0"u8) ? (updates, 7)
                        : ((List<(long, long)>?)null, 0);
                    long at = payload + 20 + skip;
                    list?.Add((at, end - at));
                    if (list is not null)
                    {
                        boxes.Add((position, end - position));
                    }
                }
            }

            position = end;
        }

        if (manifests.Count + originals.Count != 1 || updates.Count > 1)
        {
            return null;
        }

        (long At, long Size) main = manifests.Count == 1 ? manifests[0] : originals[0];
        if (ReadBoxStore(main.At, main.Size) is not byte[] store)
        {
            return Broken("The manifest store is cut off.");
        }

        if (updates.Count == 0)
        {
            return new Found(store) { Ranges = boxes };
        }

        return ReadBoxStore(updates[0].At, updates[0].Size) is byte[] update
            ? new Found(store, update) { Ranges = boxes }
            : Broken("The update manifest store is cut off.");
    }

    // The store's own box length leaves out the padding after it.
    private byte[]? ReadBoxStore(long at, long room)
    {
        Span<byte> head = stackalloc byte[4];
        if (room < 8 || !TryRead(at, head))
        {
            return null;
        }

        long size = U32(head);
        return ReadStore(at, size >= 8 && size <= room ? size : room);
    }

    // A.3.7: a top-level "jumb" box; one compressed in a "brob" box, or in the codestream, does not count.
    private Found? Jxl()
    {
        long data = 0;
        long size = 0;
        int count = 0;
        Span<byte> description = stackalloc byte[24];
        long position = 0;
        while (TryReadBoxHead(position, out uint type, out long payload, out long end))
        {
            if (type == Jumbf.Superbox && TryRead(payload, description) && IsStoreDescription(description))
            {
                count++;
                data = position;
                size = end - position;
            }

            position = end;
        }

        return count == 1 ? ReadWhole(data, size) with { Ranges = [(data, size)] } : null;
    }
}
