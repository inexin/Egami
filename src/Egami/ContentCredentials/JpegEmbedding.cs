using System.Buffers.Binary;

namespace Egami.ContentCredentials;

/// <summary>
/// A manifest store in a JPEG file (C2PA A.3.1): APP11 segments after the leading APP0 and APP1 segments, each repeating the
/// box's length and type (ISO 19566-5, D.2). In a Multi-Picture Format file the store goes in the first image, and the sizes and
/// offsets of the pictures that the MPF segment lists are corrected for the bytes that came and went.
/// </summary>
internal sealed class JpegEmbedding : StoreEmbedding
{
    private const int SegmentData = 65_517; // 65,535 less the length field, "JP", the instance and sequence, and the box header
    private const int SegmentOverhead = 4 + 2 + 2 + 4 + 8; // marker, length, "JP", instance, sequence, LBox and TBox

    private readonly List<(long Offset, long Length)> _removed;
    private readonly List<(long Offset, long Length)> _kept;
    private readonly long _insertAt;
    private readonly ushort _instance;
    private readonly MpfSegment? _mpf;

    private JpegEmbedding(
        long length, List<(long Offset, long Length)> removed, long insertAt, ushort instance, MpfSegment? mpf)
        : base(length)
    {
        _removed = removed;
        _kept = Kept(length, removed);
        _insertAt = insertAt;
        _instance = instance;
        _mpf = mpf;
    }

    internal override bool HashDependsOnStoreLength => _mpf is not null;

    internal override long WrappedLength(int storeLength) => ((long)Segments(storeLength) * SegmentOverhead) + (storeLength - 8);

    internal override IReadOnlyList<Part> Parts(int storeLength)
    {
        IReadOnlyList<Patch>? patches = _mpf?.Patches(new Remap(_removed, _insertAt, WrappedLength(storeLength)), SourceLength);
        return Splice(_kept, _insertAt, parts => parts.Add(Part.Wrapped(WrappedLength(storeLength))), patches);
    }

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store)
    {
        // A.3.1: APP11 segments in order and contiguous.
        ReadOnlySpan<byte> payload = store[8..];
        int segments = Segments(store.Length);
        Span<byte> segment = stackalloc byte[SegmentOverhead];
        for (int i = 0; i < segments; i++)
        {
            ReadOnlySpan<byte> part = payload.Slice(i * SegmentData, Math.Min(SegmentData, payload.Length - (i * SegmentData)));
            segment[0] = 0xFF;
            segment[1] = 0xEB;
            BinaryPrimitives.WriteUInt16BigEndian(segment[2..], (ushort)(SegmentOverhead - 2 + part.Length));
            segment[4] = (byte)'J';
            segment[5] = (byte)'P';
            BinaryPrimitives.WriteUInt16BigEndian(segment[6..], _instance);
            BinaryPrimitives.WriteUInt32BigEndian(segment[8..], (uint)(i + 1));
            store[..8].CopyTo(segment[12..]);
            destination.Write(segment);
            destination.Write(part);
        }
    }

    private static int Segments(int storeLength) => Math.Max(1, (storeLength - 8 + SegmentData - 1) / SegmentData);

    internal static new JpegEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        List<(long Offset, long Length)> removed = old is { Ranges.Count: > 0 } found ? [.. found.Ranges] : [];
        HashSet<ushort> instances = [];
        int stores = 0;
        long position = 2;
        long leading = 2;
        bool inLeadingRun = true;
        MpfSegment? mpf = null;
        Span<byte> head = stackalloc byte[12];
        while (ReadAt(stream, start, length, position, head[..4]) == 4)
        {
            if (head[0] != 0xFF)
            {
                break;
            }

            byte code = head[1];
            if (code == 0xFF)
            {
                position++;
                inLeadingRun = false;
                continue;
            }

            if (code is 0xDA or 0xD9)
            {
                break;
            }

            if (code is (>= 0xD0 and <= 0xD7) or 0x01)
            {
                position += 2;
                inLeadingRun = false;
                continue;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(head[2..]);
            if (size < 2)
            {
                break;
            }

            if (position + 2 + size > length)
            {
                // A store put after the end of the file, or inside the segment, would not be found again.
                throw new CorruptDataException("JPEG", position, "The file ends inside a segment.");
            }

            if (code == 0xEB && ReadAt(stream, start, length, position + 4, head[..8]) == 8 && head[0] == (byte)'J' && head[1] == (byte)'P')
            {
                instances.Add(BinaryPrimitives.ReadUInt16BigEndian(head[2..]));
                if (BinaryPrimitives.ReadUInt32BigEndian(head[4..]) == 1 && IsStoreSegment(stream, start, length, position))
                {
                    stores++;
                }
            }
            else if (code == 0xE2 && mpf is null && size >= 2 + 4 + 8 + 2)
            {
                mpf = MpfSegment.TryRead(stream, start, length, position, size);
            }

            position += 2 + size;
            inLeadingRun &= code is 0xE0 or 0xE1;
            if (inLeadingRun)
            {
                leading = position;
            }
        }

        if (stores > 1 || (stores == 1 && removed.Count == 0))
        {
            throw new CorruptDataException("JPEG", 0, "The JPEG holds Content Credentials that are not one manifest store, so they cannot be kept.");
        }

        // The instance of the old store is free again once the store is gone.
        foreach ((long offset, _) in removed)
        {
            if (ReadAt(stream, start, length, offset + 6, head[..2]) == 2)
            {
                instances.Remove(BinaryPrimitives.ReadUInt16BigEndian(head));
            }
        }

        int free = 1;
        while (free <= ushort.MaxValue && instances.Contains((ushort)free))
        {
            free++;
        }

        if (free > ushort.MaxValue)
        {
            throw new CorruptDataException("JPEG", 0, "Every box instance number of the JPEG's APP11 segments is taken.");
        }

        ushort instance = (ushort)free;

        long insertAt = removed.Count > 0 ? removed.Min(r => r.Offset) : leading;
        return new JpegEmbedding(length, removed, insertAt, instance, mpf);
    }

    // The first APP11 segment of a box that is a C2PA store: marker, length, "JP", instance, sequence, box header, then jumb.
    private static bool IsStoreSegment(Stream stream, long start, long length, long position)
    {
        Span<byte> bytes = stackalloc byte[40];
        int read = ReadAt(stream, start, length, position + 4 + 8, bytes);
        if (read < 8)
        {
            return false;
        }

        int header = BinaryPrimitives.ReadUInt32BigEndian(bytes) == 1 ? 16 : 8;
        return read >= header + 24 && BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]) == Jumbf.Superbox
            && ContentCredentialsLocator.IsStoreDescription(bytes[header..read]);
    }

    /// <summary>
    /// The Multi-Picture Format segment of the first image (CIPA DC-007): an APP2 segment that lists the pictures of the file by size
    /// and by offset from the segment's own header. What comes before that header and inside the first picture moves it and the
    /// pictures after it together; the first picture's size and the offsets change with what comes or goes after it.
    /// </summary>
    private sealed class MpfSegment
    {
        private readonly long _header;
        private readonly bool _little;
        private readonly List<(long Entry, long Size, long Offset)> _entries;

        private MpfSegment(long header, bool little, List<(long, long, long)> entries)
        {
            _header = header;
            _little = little;
            _entries = entries;
        }

        internal static MpfSegment? TryRead(Stream stream, long start, long length, long position, int size)
        {
            Span<byte> head = stackalloc byte[8];
            if (ReadAt(stream, start, length, position + 4, head[..4]) != 4 || !head[..4].SequenceEqual("MPF\0"u8))
            {
                return null;
            }

            byte[] data = ReadBytes(stream, start, length, position + 8, size - 6);
            bool little = data.Length > 8 && data[0] == 'I' && data[1] == 'I';
            if (data.Length < 8 || !(little || (data[0] == 'M' && data[1] == 'M')))
            {
                return null;
            }

            uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            long ifd = U32(4);
            if (ifd < 8 || ifd + 2 > data.Length)
            {
                return null;
            }

            int count = U16((int)ifd);
            for (int i = 0; i < count && ifd + 2 + ((i + 1) * 12L) <= data.Length; i++)
            {
                int at = (int)ifd + 2 + (i * 12);
                if (U16(at) != 0xB002)
                {
                    continue;
                }

                long entries = U32(at + 4) / 16;
                long offset = U32(at + 8);
                if (entries is < 1 or > 256 || offset < 8 || offset + (entries * 16) > data.Length)
                {
                    return null;
                }

                List<(long, long, long)> list = [];
                for (int e = 0; e < entries; e++)
                {
                    // Entry: attribute, size, offset (from the header), two dependent image numbers.
                    long entry = position + 8 + offset + (e * 16L);
                    list.Add((entry, U32((int)offset + (e * 16) + 4), U32((int)offset + (e * 16) + 8)));
                }

                return new MpfSegment(position + 8, little, list);
            }

            return null;
        }

        internal List<Patch> Patches(Remap map, long fileLength)
        {
            List<Patch> patches = [];
            long header = map[_header];
            for (int i = 0; i < _entries.Count; i++)
            {
                (long entry, long size, long offset) = _entries[i];
                long from = i == 0 ? 0 : _header + offset;
                long to = from + size;
                long newFrom = i == 0 ? 0 : map[from];
                long newTo = map[Math.Min(to, fileLength)];
                byte[] sizeBytes = new byte[4];
                byte[] offsetBytes = new byte[4];
                Put(sizeBytes, (uint)Math.Max(0, newTo - newFrom));
                Put(offsetBytes, i == 0 ? 0 : (uint)Math.Max(0, newFrom - header));
                patches.Add(new Patch(entry + 4, sizeBytes));
                patches.Add(new Patch(entry + 8, offsetBytes));
            }

            patches.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            return patches;
        }

        private void Put(byte[] bytes, uint value)
        {
            if (_little)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            }
        }
    }
}
